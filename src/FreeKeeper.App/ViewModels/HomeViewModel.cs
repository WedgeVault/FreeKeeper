using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.Programs;
using FreeKeeper.Core.Startup;
using FreeKeeper.Core.SystemInfo;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class DriveItem
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public double UsedPercent { get; init; }
    public bool IsLow { get; init; }
}

public sealed class DiskHealthItem
{
    public required PhysicalDiskHealth Disk { get; init; }
    public string Name => Disk.Name;
    public string Health => Disk.Health;
    public bool IsBad => Disk.Health is "Warning" or "Unhealthy";
    public bool IsGood => Disk.Health == "Healthy";
    public string Detail
    {
        get
        {
            var parts = new List<string> { Disk.Kind, Format.Bytes(Disk.Size) };
            if (Disk.TemperatureC is { } t) parts.Add($"{t} °C");
            if (Disk.WearPercent is { } w && Disk.Kind.Contains("SSD")) parts.Add($"{Math.Max(0, 100 - w)}% life left");
            if (Disk.PowerOnHours is { } h && h > 0) parts.Add($"{h:N0} hours on");
            if (Disk.ReadErrors is > 0 || Disk.WriteErrors is > 0) parts.Add($"{(Disk.ReadErrors ?? 0) + (Disk.WriteErrors ?? 0)} uncorrected errors");
            if (Disk.Status.Length > 0) parts.Add(Disk.Status);
            return string.Join(" · ", parts);
        }
    }
}

public sealed class HomeViewModel : PageViewModel
{
    public override string NavLabel => "Home";
    public override string Title => Greeting();
    public override string Subtitle => "Here's how your PC is doing today.";
    public override ImageSource Icon => Icons.Home;

    public ObservableCollection<DriveItem> Drives { get; } = [];
    public ObservableCollection<DiskHealthItem> DiskHealth { get; } = [];

    public string Os { get; } = SysInfo.OsName();
    public string Cpu { get; } = SysInfo.Cpu();
    public string Gpu { get; } = SysInfo.Gpu();
    public string Ram { get; }

    string _uptime = "", _installed = "…", _startup = "…", _lastClean = "", _totalCleaned = "", _junk = "Measuring…", _updates = "", _schedule = "";
    string _healthNote = "Reading drive health…", _cpuText = "", _ramText = "";
    double _cpu, _ramPct;
    public string Uptime { get => _uptime; set => Set(ref _uptime, value); }
    public string InstalledCount { get => _installed; set => Set(ref _installed, value); }
    public string StartupCount { get => _startup; set => Set(ref _startup, value); }
    public string LastClean { get => _lastClean; set => Set(ref _lastClean, value); }
    public string TotalCleaned { get => _totalCleaned; set => Set(ref _totalCleaned, value); }
    public string JunkEstimate { get => _junk; set => Set(ref _junk, value); }
    public string UpdatesText { get => _updates; set => Set(ref _updates, value); }
    public string ScheduleText { get => _schedule; set => Set(ref _schedule, value); }
    public string HealthNote { get => _healthNote; set => Set(ref _healthNote, value); }
    public double CpuPercent { get => _cpu; set => Set(ref _cpu, value); }
    public double RamPercent { get => _ramPct; set => Set(ref _ramPct, value); }
    public string CpuText { get => _cpuText; set => Set(ref _cpuText, value); }
    public string RamText { get => _ramText; set => Set(ref _ramText, value); }

    public ICommand AnalyzeCommand { get; }
    public ICommand GoProgramsCommand { get; }
    public ICommand GoStartupCommand { get; }
    public ICommand GoUpdatesCommand { get; }
    public ICommand GoPrivacyCommand { get; }
    public ICommand GoSwatterCommand { get; }
    public ICommand GoOptionsCommand { get; }

    readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1.5) };
    bool _healthLoaded;
    DateTime _junkMeasured = DateTime.MinValue;

    public HomeViewModel(MainViewModel main)
    {
        var (total, _) = SysInfo.Memory();
        Ram = $"{total / 1073741824.0:0.0} GB RAM";
        AnalyzeCommand = new RelayCommand(() => { main.Current = main.Cleaner; main.Cleaner.AnalyzeCommand.Execute(null); });
        GoProgramsCommand = new RelayCommand(() => main.Current = main.Programs);
        GoStartupCommand = new RelayCommand(() => main.Current = main.Startup);
        GoUpdatesCommand = new RelayCommand(() => { main.Current = main.Updates; if (main.Updates.CheckCommand.CanExecute(null) && !main.Updates.HasItems) main.Updates.CheckCommand.Execute(null); });
        GoPrivacyCommand = new RelayCommand(() => main.Current = main.Privacy);
        GoSwatterCommand = new RelayCommand(() => main.Current = main.Swatter);
        GoOptionsCommand = new RelayCommand(() => main.Current = main.Options);
        _live.Tick += (_, _) => Sample();
        Health.CpuPercent();
    }

    static string Greeting()
    {
        var h = DateTime.Now.Hour;
        var part = h < 5 ? "Burning the midnight oil" : h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
        return $"{part}, {Environment.UserName}";
    }

    void Sample()
    {
        CpuPercent = Health.CpuPercent();
        CpuText = $"{CpuPercent:0}%";
        var (total, avail) = SysInfo.Memory();
        RamPercent = total == 0 ? 0 : 100.0 * (total - avail) / total;
        RamText = $"{Format.Bytes((long)(total - avail))} of {Format.Bytes((long)total)} in use";
    }

    public override void OnHidden() => _live.Stop();

    public override void OnShown()
    {
        OnPropertyChanged(nameof(Title));
        Sample();
        _live.Start();
        Drives.Clear();
        foreach (var d in SysInfo.Drives())
        {
            try
            {
                double used = d.TotalSize == 0 ? 0 : 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (d.DriveType == DriveType.Removable ? "Removable Disk" : "Local Disk") : d.VolumeLabel;
                Drives.Add(new DriveItem
                {
                    Name = $"{label} ({d.Name.TrimEnd('\\')})",
                    Detail = $"{Format.Bytes(d.AvailableFreeSpace)} free of {Format.Bytes(d.TotalSize)}",
                    UsedPercent = used,
                    IsLow = used >= 90,
                });
            }
            catch { }
        }

        Uptime = Format.Duration(SysInfo.Uptime);
        var stats = CleanStats.Load();
        LastClean = stats.LastClean is { } lc ? $"Last clean {lc:ddd d MMM, HH:mm}{(stats.LastWasScheduled ? " (scheduled)" : "")} · freed {Format.Bytes(stats.LastCleanBytes)}" : "Not cleaned yet";
        TotalCleaned = Format.Bytes(stats.TotalCleanedBytes);

        var s = Settings.Current;
        UpdatesText = s.LastUpdateCheck is { } uc
            ? (s.LastUpdateCount is > 0 ? $"{s.LastUpdateCount} program{(s.LastUpdateCount == 1 ? "" : "s")} out of date" : "Everything up to date") + $" (checked {uc:d MMM})"
            : "Not checked yet";

        Fire(async () =>
        {
            var (programs, startup, schedule) = await Task.Run(() =>
            {
                int p = 0, st = 0;
                try { p = ProgramInventory.LoadWin32().Count; } catch { }
                try { st = StartupManager.LoadAll(false).Count(e => e.Enabled && e.Kind != StartupKind.Task); } catch { }
                var sch = CleanScheduler.Get();
                return (p, st, sch);
            });
            InstalledCount = $"{programs} desktop programs";
            StartupCount = $"{startup} start with Windows";
            ScheduleText = schedule == null ? "No scheduled clean" : $"Next scheduled clean {CleanScheduler.NextRun(schedule):ddd d MMM, HH:mm}";
        });

        // A quick, read-only measure of what the Cleaner would remove right now (at most every few minutes).
        if (DateTime.Now - _junkMeasured > TimeSpan.FromMinutes(5))
        {
            _junkMeasured = DateTime.Now;
            Fire(async () =>
            {
                var o = await Task.Run(() => HeadlessClean.Run(measureOnly: true, scheduled: false, log: null));
                JunkEstimate = o.Bytes > 0 ? $"About {Format.Bytes(o.Bytes)} of junk right now" : "No junk to speak of";
            });
        }

        if (!_healthLoaded)
        {
            _healthLoaded = true;
            Fire(async () =>
            {
                var disks = await Task.Run(Health.Disks);
                DiskHealth.Clear();
                foreach (var d in disks) DiskHealth.Add(new DiskHealthItem { Disk = d });
                HealthNote = disks.Count == 0 ? "Windows didn't report any drive health."
                    : disks.Any(d => d.Health is "Warning" or "Unhealthy") ? "A drive is reporting a problem — back up what matters on it."
                    : Shell.IsAdmin ? "All drives report healthy." : "All drives report healthy. (Temperature and wear need FreeKeeper to run as administrator.)";
            });
        }
    }
}
