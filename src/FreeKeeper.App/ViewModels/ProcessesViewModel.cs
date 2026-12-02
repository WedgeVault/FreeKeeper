using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Processes;
using FreeKeeper.Core.SystemInfo;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class ProcessItem : ObservableObject
{
    public int Pid { get; init; }
    public long CreateTime { get; init; }
    public string Name { get; init; } = "";
    public string? Path { get; init; }
    public string Description { get; init; } = "";
    public string Company { get; init; } = "";
    public int SessionId { get; init; }

    double _cpu;
    public double Cpu { get => _cpu; set { if (Set(ref _cpu, value)) OnPropertyChanged(nameof(CpuText)); } }
    public string CpuText => _cpu < 0.05 ? "0" : _cpu < 10 ? _cpu.ToString("0.0") : _cpu.ToString("0");

    long _memory;
    public long Memory { get => _memory; set { if (Set(ref _memory, value)) OnPropertyChanged(nameof(MemoryText)); } }
    public string MemoryText => $"{_memory / 1048576.0:N1} MB";

    long _disk;
    public long Disk { get => _disk; set { if (Set(ref _disk, value)) OnPropertyChanged(nameof(DiskText)); } }
    public string DiskText => Format.Rate(_disk);

    string _state = "";
    public string State { get => _state; set => Set(ref _state, value); }

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
}

public sealed class ProcessesViewModel : PageViewModel
{
    public override string NavLabel => "Processes";
    public override string Title => "Processes";
    public override string Subtitle => "What's running right now. End it, pause it, or stop it from ever starting or going online.";
    public override ImageSource Icon => Icons.Processes;

    public ObservableCollection<ProcessItem> Items { get; } = [];
    public ICollectionView View { get; }

    string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }

    ProcessItem? _selected;
    public ProcessItem? Selected { get => _selected; set => Set(ref _selected, value); }

    string _footer = "";
    public string Footer { get => _footer; set => Set(ref _footer, value); }

    public ICommand EndCommand { get; }
    public ICommand EndTreeCommand { get; }
    public ICommand SuspendCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand PriorityCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand PropertiesCommand { get; }
    public ICommand BlockLaunchCommand { get; }
    public ICommand BlockNetCommand { get; }
    public ICommand SearchOnlineCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand RestartExplorerCommand { get; }

    readonly ProcessSampler _sampler = new();
    readonly DispatcherTimer _timer;
    readonly Dictionary<(int, long), ProcessItem> _byKey = new();
    readonly Dictionary<(int, long), (string? Path, string Desc, string Company)> _info = new();
    readonly HashSet<int> _suspended = [];
    bool _sampling, _visible;
    public Action? BlockListChanged { get; set; }

    public ProcessesViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => _search.Length == 0 || o is ProcessItem p &&
            (p.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
             p.Description.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
             p.Pid.ToString() == _search);
        if (View is ListCollectionView lcv)
        {
            lcv.IsLiveSorting = true;
            lcv.IsLiveFiltering = false;
        }
        GridSort.Apply(View, nameof(ProcessItem.Memory), descendingFirst: true);

        bool HasSel() => Selected != null;
        bool HasPath() => Selected?.Path != null;
        EndCommand = new RelayCommand(() => End(false), HasSel);
        EndTreeCommand = new RelayCommand(() => End(true), HasSel);
        SuspendCommand = new RelayCommand(() => SetSuspended(true), () => Selected != null && !_suspended.Contains(Selected.Pid));
        ResumeCommand = new RelayCommand(() => SetSuspended(false), () => Selected != null && _suspended.Contains(Selected.Pid));
        PriorityCommand = new RelayCommand(p => SetPriority(p as string), _ => HasSel());
        OpenLocationCommand = new RelayCommand(() => Shell.OpenInExplorer(Selected!.Path!), HasPath);
        PropertiesCommand = new RelayCommand(ShowProperties, HasPath);
        BlockLaunchCommand = new RelayCommand(BlockLaunch, HasPath);
        BlockNetCommand = new RelayCommand(BlockNet, HasPath);
        SearchOnlineCommand = new RelayCommand(() => Process.Start(new ProcessStartInfo(
            "https://www.bing.com/search?q=" + Uri.EscapeDataString($"\"{Selected!.Name}\" process")) { UseShellExecute = true }), HasSel);
        CopyPathCommand = new RelayCommand(() => Clipboard.SetText(Selected!.Path!), HasPath);
        RestartExplorerCommand = new RelayCommand(() => Fire(ProcessTools.RestartExplorerAsync));

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => Tick();
    }

    public override void OnShown()
    {
        _visible = true;
        Tick();
        _timer.Start();
    }

    public override void OnHidden()
    {
        _visible = false;
        _timer.Stop(); // nothing is sampled while you're not looking
    }

    async void Tick()
    {
        if (_sampling || !_visible) return;
        if (Application.Current.MainWindow?.WindowState == WindowState.Minimized) return;
        _sampling = true;
        try
        {
            var (samples, info, totalCpu) = await Task.Run(() =>
            {
                var s = _sampler.Sample();
                var live = new HashSet<(int, long)>();
                foreach (var p in s)
                {
                    var key = (p.Pid, p.CreateTime);
                    live.Add(key);
                    if (_info.ContainsKey(key)) continue;
                    var path = ProcessTools.GetPath(p.Pid);
                    var (desc, company) = ProcessTools.VersionInfo(path);
                    _info[key] = (path, desc, company);
                }
                foreach (var k in _info.Keys.Where(k => !live.Contains(k)).ToList()) _info.Remove(k);
                return (s, new Dictionary<(int, long), (string?, string, string)>(_info), _sampler.TotalCpu);
            });
            Apply(samples, info, totalCpu);
        }
        catch { /* a sample can fail transiently; next tick retries */ }
        finally { _sampling = false; }
    }

    void Apply(List<ProcSample> samples, Dictionary<(int, long), (string? Path, string Desc, string Company)> info, double totalCpu)
    {
        var seen = new HashSet<(int, long)>();
        foreach (var s in samples)
        {
            var key = (s.Pid, s.CreateTime);
            seen.Add(key);
            if (!_byKey.TryGetValue(key, out var item))
            {
                var meta = info.GetValueOrDefault(key);
                item = new ProcessItem
                {
                    Pid = s.Pid, CreateTime = s.CreateTime, Name = s.Name, Path = meta.Path,
                    Description = meta.Desc.Length > 0 ? meta.Desc : s.Name, Company = meta.Company, SessionId = s.SessionId,
                };
                var created = item;
                IconLoader.Request(meta.Path, img => created.Icon = img);
                _byKey[key] = item;
                Items.Add(item);
            }
            item.Cpu = Math.Round(s.Cpu, 1);
            item.Memory = s.PrivateWorkingSet;
            item.Disk = s.IoBytesPerSec;
            item.State = _suspended.Contains(s.Pid) ? "Suspended" : "";
        }

        foreach (var key in _byKey.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            Items.Remove(_byKey[key]);
            _byKey.Remove(key);
            _suspended.Remove(key.Item1);
        }

        var (total, avail) = SysInfo.Memory();
        double usedPct = total == 0 ? 0 : 100.0 * (total - avail) / total;
        Footer = $"Processes: {Items.Count}     CPU usage: {totalCpu:0}%     Physical memory: {usedPct:0}%  ({Format.Bytes((long)(total - avail))} of {Format.Bytes((long)total)})";
    }

    void End(bool tree)
    {
        if (Selected is not { } p) return;
        if (ProcessTools.Critical.Contains(p.Name))
        {
            Dialogs.Warn($"{p.Name} is a core part of Windows. Ending it would crash or restart your PC, so FreeKeeper won't do it.");
            return;
        }
        var what = tree ? $"End {p.Name} and every process it started?" : $"End {p.Name} (PID {p.Pid})?";
        if (!Dialogs.Confirm($"{what}\n\nAnything unsaved in it will be lost.", tree ? "End process tree" : "End process", "Cancel", kind: DialogKind.Warning)) return;
        Fire(async () =>
        {
            await Task.Run(() => ProcessTools.Kill(p.Pid, p.Name, tree));
            Tick();
        });
    }

    void SetSuspended(bool suspend)
    {
        if (Selected is not { } p) return;
        if (suspend && ProcessTools.Critical.Contains(p.Name)) { Dialogs.Warn($"Pausing {p.Name} would freeze Windows."); return; }
        bool ok = suspend ? ProcessTools.Suspend(p.Pid) : ProcessTools.Resume(p.Pid);
        if (!ok) { Dialogs.Error($"Couldn't {(suspend ? "suspend" : "resume")} {p.Name}. It may be protected."); return; }
        if (suspend) _suspended.Add(p.Pid); else _suspended.Remove(p.Pid);
        p.State = suspend ? "Suspended" : "";
        Status = suspend ? $"{p.Name} is paused. Resume it from the right-click menu." : $"{p.Name} resumed.";
    }

    void SetPriority(string? level)
    {
        if (Selected is not { } p || level == null) return;
        var pc = level switch
        {
            "Realtime" => ProcessPriorityClass.RealTime, "High" => ProcessPriorityClass.High, "AboveNormal" => ProcessPriorityClass.AboveNormal,
            "BelowNormal" => ProcessPriorityClass.BelowNormal, "Idle" => ProcessPriorityClass.Idle, _ => ProcessPriorityClass.Normal,
        };
        Fire(() => { ProcessTools.SetPriority(p.Pid, pc); Status = $"{p.Name} priority set to {level}."; return Task.CompletedTask; });
    }

    void ShowProperties()
    {
        var path = Selected?.Path;
        if (path == null) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "properties" });
    }

    void BlockLaunch()
    {
        if (Selected is not { Path: { } path } p) return;
        var exe = System.IO.Path.GetFileName(path);
        if (!Dialogs.Confirm($"Block {exe} from running?\n\nWindows will refuse to start any program called {exe} until you unblock it on the Blocker page. The running copy keeps going until you end it.",
                "Block it", "Cancel", kind: DialogKind.Warning)) return;
        Fire(() =>
        {
            LaunchBlocker.Block(exe);
            Status = $"{exe} is now blocked from running.";
            BlockListChanged?.Invoke();
            return Task.CompletedTask;
        });
    }

    void BlockNet()
    {
        if (Selected is not { Path: { } path }) return;
        if (!Dialogs.Confirm($"Block internet access for this program?\n\n{path}\n\nA Windows Firewall rule stops it connecting in or out. Undo it on the Blocker page.",
                "Block internet", "Cancel")) return;
        Fire(async () =>
        {
            await Task.Run(() => NetBlocker.Block(path));
            Status = $"{System.IO.Path.GetFileName(path)} can no longer go online.";
            BlockListChanged?.Invoke();
        });
    }
}
