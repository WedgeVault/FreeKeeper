using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.Core.Monitor;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.App.ViewModels;

public sealed class TraceFileRow : ObservableObject
{
    public FileChange Change { get; }
    public TraceFileRow(FileChange c) { Change = c; _checked = c.Kind == "Added" && !c.Noise; }
    bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public bool CanRemove => Change.Kind == "Added";
    public string Kind => Change.Kind + (Change.IsDir ? " folder" : "");
    public string Path => Change.Path;
    public long Size => Change.Size;
    public string SizeText => Change.Size > 0 ? Format.Bytes(Change.Size) : "";
    public string FilesText => Change.IsDir ? $"{Change.Files:N0} files" : "";
    public bool Noise => Change.Noise;
    public bool Exists => File.Exists(Change.Path) || Directory.Exists(Change.Path);
}

public sealed class TraceRegRow : ObservableObject
{
    public RegItem Item { get; }
    public TraceRegRow(RegItem r) { Item = r; _checked = CanRemove && !r.Noise; }
    bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public bool CanRemove => Item.Kind is "Key added" or "Value added";
    public string Kind => Item.Kind;
    public string KeyPath => Item.KeyPath;
    public string ValueName => Item.ValueName == null ? "" : Item.ValueName.Length == 0 ? "(Default)" : Item.ValueName;
    public string Detail => Item.Detail;
    public bool Noise => Item.Noise;
}

public sealed class TraceRow
{
    public required InstallTrace Trace { get; init; }
    public string Name => Trace.Name;
    public string When => Trace.Started.ToString("ddd d MMM yyyy, HH:mm");
    public string Summary => Trace.Removed ? "Removed" :
        $"{Trace.Files.Count(f => f.Kind == "Added" && !f.Noise)} new items · {Format.Bytes(Trace.Files.Where(f => f.Kind == "Added" && !f.Noise).Sum(f => f.Size))} · {Trace.Registry.Count(r => !r.Noise)} registry";
}

/// <summary>Programs → Install Monitor tab.</summary>
public sealed class InstallMonitorViewModel : ObservableObject
{
    readonly ProgramsViewModel _page;

    bool _busy;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }

    InstallMonitor.ActiveSession? _active;
    public bool Watching => _active != null;
    public bool NotWatching => _active == null;
    public string WatchingText => _active == null ? "" : $"Watching \"{_active.Name}\" since {_active.Started:HH:mm}. Run its installer now, let it finish, then press Done.";

    string _name = "";
    public string InstallName { get => _name; set => Set(ref _name, value); }
    string _progress = "";
    public string ProgressText { get => _progress; set => Set(ref _progress, value); }

    public ObservableCollection<TraceRow> Traces { get; } = [];
    TraceRow? _selected;
    public TraceRow? Selected { get => _selected; set { if (Set(ref _selected, value)) ShowTrace(); } }

    public ObservableCollection<TraceFileRow> Files { get; } = [];
    public ObservableCollection<TraceRegRow> Registry { get; } = [];
    public ICollectionView FilesView { get; }
    public ICollectionView RegistryView { get; }

    bool _showNoise;
    public bool ShowNoise { get => _showNoise; set { if (Set(ref _showNoise, value)) { FilesView.Refresh(); RegistryView.Refresh(); } } }
    public bool HasTrace => Selected != null;
    public string TraceTitle => Selected == null ? "Pick a recorded install to see what it did." : $"What \"{Selected.Name}\" changed";

    public ICommand StartCommand { get; }
    public ICommand RunInstallerCommand { get; }
    public ICommand FinishCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand DeleteTraceCommand { get; }
    public ICommand SaveUndoCommand { get; }
    public ICommand ExplorerCommand { get; }

    TraceFileRow? _selectedFile;
    public TraceFileRow? SelectedFile { get => _selectedFile; set => Set(ref _selectedFile, value); }

    CancellationTokenSource? _cts;

    public InstallMonitorViewModel(ProgramsViewModel page)
    {
        _page = page;
        FilesView = CollectionViewSource.GetDefaultView(Files);
        FilesView.Filter = o => o is TraceFileRow r && (ShowNoise || !r.Noise);
        RegistryView = CollectionViewSource.GetDefaultView(Registry);
        RegistryView.Filter = o => o is TraceRegRow r && (ShowNoise || !r.Noise);

        StartCommand = new RelayCommand(Start, () => !IsBusy && !Watching);
        RunInstallerCommand = new RelayCommand(RunInstaller, () => !IsBusy);
        FinishCommand = new RelayCommand(Finish, () => !IsBusy && Watching);
        CancelCommand = new RelayCommand(Cancel, () => Watching || IsBusy);
        RemoveCommand = new RelayCommand(Remove, () => !IsBusy && Selected is { Trace.Removed: false } &&
            (Files.Any(f => f.IsChecked && f.CanRemove) || Registry.Any(r => r.IsChecked && r.CanRemove)));
        DeleteTraceCommand = new RelayCommand(DeleteTrace, () => !IsBusy && Selected != null);
        SaveUndoCommand = new RelayCommand(SaveUndo, () => Selected?.Trace.UndoReg is { } f && File.Exists(f));
        ExplorerCommand = new RelayCommand(() => Shell.OpenInExplorer(SelectedFile!.Exists ? SelectedFile.Path : System.IO.Path.GetDirectoryName(SelectedFile.Path)!),
            () => SelectedFile != null);
    }

    public void Load()
    {
        _active = InstallMonitor.Active();
        RaiseWatching();
        var keep = Selected?.Trace.Id;
        Traces.Clear();
        foreach (var t in InstallMonitor.List()) Traces.Add(new TraceRow { Trace = t });
        Selected = Traces.FirstOrDefault(t => t.Trace.Id == keep) ?? Traces.FirstOrDefault();
    }

    void RaiseWatching()
    {
        OnPropertyChanged(nameof(Watching));
        OnPropertyChanged(nameof(NotWatching));
        OnPropertyChanged(nameof(WatchingText));
    }

    void ShowTrace()
    {
        Files.Clear();
        Registry.Clear();
        if (Selected != null)
        {
            foreach (var f in Selected.Trace.Files.OrderBy(f => f.Kind != "Added").ThenBy(f => f.Path)) Files.Add(new TraceFileRow(f));
            foreach (var r in Selected.Trace.Registry.OrderBy(r => !r.Kind.EndsWith("added")).ThenBy(r => r.KeyPath)) Registry.Add(new TraceRegRow(r));
        }
        OnPropertyChanged(nameof(HasTrace));
        OnPropertyChanged(nameof(TraceTitle));
    }

    async Task RunBusy(string stage, Func<MonitorProgress, CancellationToken, Task> work)
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var p = new MonitorProgress { Stage = stage };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            ProgressText = p.Items > 0 ? $"{p.Stage}  {p.Items:N0} items" : p.Stage;
            _page.Status = ProgressText;
        };
        timer.Start();
        try { await work(p, _cts.Token); }
        catch (OperationCanceledException) { ProgressText = "Stopped."; }
        catch (Exception ex) { Dialogs.Error(ex.Message); ProgressText = ""; }
        finally { timer.Stop(); IsBusy = false; }
    }

    async void Start()
    {
        var name = InstallName.Trim();
        if (name.Length == 0) { Dialogs.Info("Type the name of the program you're about to install (so you can find it later)."); return; }
        if (!Shell.IsAdmin)
        {
            Dialogs.Warn("Install Monitor needs FreeKeeper to run as administrator, so it can see everything an installer touches.");
            return;
        }
        await RunBusy("Taking the \"before\" picture…", async (p, ct) =>
        {
            _active = await Task.Run(() => InstallMonitor.Start(name, p, ct), ct);
            RaiseWatching();
            ProgressText = "Ready. Run the installer now (FreeKeeper can start it for you), then press \"Done installing\".";
            _page.Status = "Install Monitor is watching.";
        });
    }

    void RunInstaller()
    {
        var dlg = new OpenFileDialog { Title = "Choose the installer", Filter = "Installers|*.exe;*.msi;*.msix;*.appx|All files|*.*" };
        if (dlg.ShowDialog() != true) return;
        if (!Watching)
        {
            InstallName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            if (!Dialogs.Confirm($"Start watching first, then run the installer?\n\nFreeKeeper takes a quick \"before\" picture (about half a minute) and then starts {System.IO.Path.GetFileName(dlg.FileName)}.",
                    "Watch and run", "Cancel")) return;
            StartThenRun(dlg.FileName);
            return;
        }
        Launch(dlg.FileName);
    }

    async void StartThenRun(string file)
    {
        Start();
        while (IsBusy) await Task.Delay(200);
        if (Watching) Launch(file);
    }

    static void Launch(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) { Dialogs.Error("Couldn't start the installer.\n\n" + ex.Message); }
    }

    async void Finish()
    {
        await RunBusy("Taking the \"after\" picture…", async (p, ct) =>
        {
            var trace = await Task.Run(() => InstallMonitor.Finish(p, ct), ct);
            _active = null;
            RaiseWatching();
            InstallName = "";
            Load();
            Selected = Traces.FirstOrDefault(t => t.Trace.Id == trace.Id);
            ProgressText = $"Recorded: {Selected?.Summary}.";
            _page.Status = ProgressText;
        });
    }

    void Cancel()
    {
        if (IsBusy) { _cts?.Cancel(); return; }
        if (!Dialogs.Confirm("Stop watching this install? The \"before\" picture is thrown away.", "Stop watching", "Keep watching")) return;
        InstallMonitor.Cancel();
        _active = null;
        RaiseWatching();
        ProgressText = "";
    }

    async void Remove()
    {
        if (Selected is not { } row) return;
        var files = Files.Where(f => f.IsChecked && f.CanRemove).Select(f => f.Change).ToList();
        var reg = Registry.Where(r => r.IsChecked && r.CanRemove).Select(r => r.Item).ToList();
        long size = files.Sum(f => f.Size);
        if (!Dialogs.Confirm($"Remove what \"{row.Name}\" added?\n\n•  {files.Count} files/folders ({Format.Bytes(size)}) go to the Recycle Bin\n" +
                             $"•  {reg.Count} registry keys/values are deleted (a .reg backup goes to History)\n\n" +
                             "Uninstall the program first if it's still installed. Changed or removed items are left alone.",
                             "Remove", "Cancel", kind: DialogKind.Warning)) return;
        await RunBusy("Removing…", async (_, _) =>
        {
            var result = await Task.Run(() => InstallMonitor.RemoveAdded(row.Trace, files, reg));
            ProgressText = $"Removed {result.Recycled} files/folders and {result.RegRemoved} registry entries" + (result.Failed > 0 ? $"; {result.Failed} couldn't be removed." : ".");
            _page.Status = ProgressText;
            Load();
        });
    }

    void DeleteTrace()
    {
        if (Selected is not { } row) return;
        if (!Dialogs.Confirm($"Forget the record of \"{row.Name}\"? This doesn't change anything on your PC.", "Forget it", "Cancel")) return;
        InstallMonitor.Delete(row.Trace);
        Load();
    }

    void SaveUndo()
    {
        if (Selected?.Trace.UndoReg is not { } file) return;
        var dlg = new SaveFileDialog { Title = "Save registry undo file", FileName = $"Undo {RegNames(Selected.Name)}.reg", Filter = "Registry files|*.reg" };
        if (dlg.ShowDialog() == true) File.Copy(file, dlg.FileName, overwrite: true);
    }

    static string RegNames(string s) => new(s.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
}
