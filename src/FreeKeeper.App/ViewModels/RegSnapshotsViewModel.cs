using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Reg;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class RootOption : ObservableObject
{
    public required string Path { get; init; }
    public required string Label { get; init; }
    bool _on;
    public bool IsOn { get => _on; set => Set(ref _on, value); }
}

public sealed class SnapshotRow
{
    public SnapshotInfo? Info { get; init; }
    public string Name => Info?.Name ?? "Right now (the live registry)";
    public string When => Info?.Taken.ToString("ddd dd/MM/yyyy  HH:mm") ?? "";
    public string KeysText => Info == null ? "" : $"{Info.Keys:N0} keys";
    public string SizeText => Info == null ? "" : Format.Bytes(Info.Bytes);
    public string Roots => Info == null ? "" : string.Join(", ", Info.Roots.Select(r => r.Replace("HKEY_LOCAL_MACHINE", "HKLM").Replace("HKEY_CURRENT_USER", "HKCU")));
    public override string ToString() => Info == null ? Name : $"{Name}  ({When})";
}

public sealed class ChangeRow
{
    public required RegChange Change { get; init; }
    public bool IsNoise { get; init; }
    public string What => Change.Kind switch
    {
        ChangeKind.KeyAdded => "Key added",
        ChangeKind.KeyRemoved => "Key removed",
        ChangeKind.ValueAdded => "Value added",
        ChangeKind.ValueRemoved => "Value removed",
        _ => "Value changed",
    };
    public int Order => (int)Change.Kind;
    public string KeyPath => Change.KeyPath;
    public string ValueName => Change.ValueName == null ? (Change.KeyValues is { Count: > 0 } kv ? $"({kv.Count} values)" : "") : Change.ValueName.Length == 0 ? "(Default)" : Change.ValueName;
    public string Before => RegSnapshot.Describe(Change.Old);
    public string After => RegSnapshot.Describe(Change.New);
}

public sealed class RegSnapshotsViewModel : ObservableObject
{
    readonly RegistryViewModel _page;

    public ObservableCollection<RootOption> Roots { get; } = [];
    public ObservableCollection<SnapshotRow> Snapshots { get; } = [];
    public ObservableCollection<SnapshotRow> AfterChoices { get; } = [];
    public ObservableCollection<ChangeRow> Changes { get; } = [];
    public ICollectionView ChangesView { get; }

    string _newName = "";
    public string NewName { get => _newName; set => Set(ref _newName, value); }

    SnapshotRow? _selected;
    public SnapshotRow? Selected { get => _selected; set => Set(ref _selected, value); }
    SnapshotRow? _before;
    public SnapshotRow? Before { get => _before; set => Set(ref _before, value); }
    SnapshotRow? _after;
    public SnapshotRow? After { get => _after; set => Set(ref _after, value); }
    ChangeRow? _selectedChange;
    public ChangeRow? SelectedChange { get => _selectedChange; set => Set(ref _selectedChange, value); }

    bool _hideNoise = true;
    public bool HideNoise { get => _hideNoise; set { if (Set(ref _hideNoise, value)) { ChangesView.Refresh(); UpdateSummary(); } } }
    bool _hideNested = true;
    public bool HideNested { get => _hideNested; set { if (Set(ref _hideNested, value)) { ChangesView.Refresh(); UpdateSummary(); } } }

    bool _busy;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }
    string _progressText = "Take a snapshot, install or change something, then compare the snapshot with \"right now\" to see exactly what changed.";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    string _summary = "";
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    string _statusText = "";
    public string StatusText { get => _statusText; set { _statusText = value; _page.SetStatus(this, value); } }

    public ICommand TakeCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand CompareCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ExportUndoCommand { get; }
    public ICommand ExportApplyCommand { get; }
    public ICommand UndoNowCommand { get; }
    public ICommand ShowInEditorCommand { get; }
    public ICommand CopyKeyCommand { get; }

    bool _loaded;
    CancellationTokenSource? _cts;
    List<RegChange> _lastChanges = [];

    public RegSnapshotsViewModel(RegistryViewModel page)
    {
        _page = page;
        ChangesView = CollectionViewSource.GetDefaultView(Changes);
        ChangesView.Filter = o => o is ChangeRow r && !(_hideNoise && r.IsNoise) && !(_hideNested && r.Change.Nested);

        var saved = Settings.Current.SnapshotRoots;
        foreach (var (path, label, on) in RegSnapshot.RootChoices)
            Roots.Add(new RootOption { Path = path, Label = label, IsOn = saved == null ? on : saved.Contains(path) });

        TakeCommand = new RelayCommand(Take, () => !IsBusy && Roots.Any(r => r.IsOn));
        DeleteCommand = new RelayCommand(Delete, () => !IsBusy && Selected?.Info != null);
        CompareCommand = new RelayCommand(Compare, () => !IsBusy && Before?.Info != null && After != null && Before != After);
        StopCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy && _cts != null);
        ExportUndoCommand = new RelayCommand(() => Export(undo: true), () => !IsBusy && _lastChanges.Count > 0);
        ExportApplyCommand = new RelayCommand(() => Export(undo: false), () => !IsBusy && _lastChanges.Count > 0);
        UndoNowCommand = new RelayCommand(UndoNow, () => !IsBusy && _lastChanges.Count > 0 && _comparedWithNow);
        ShowInEditorCommand = new RelayCommand(() => { if (SelectedChange != null) _page.ShowInEditor(SelectedChange.KeyPath, SelectedChange.Change.ValueName); },
            () => SelectedChange != null && SelectedChange.Change.Kind != ChangeKind.KeyRemoved);
        CopyKeyCommand = new RelayCommand(() => { if (SelectedChange != null) System.Windows.Clipboard.SetText(SelectedChange.KeyPath); }, () => SelectedChange != null);
        NewName = $"Snapshot {DateTime.Now:dd MMM HH:mm}";
    }

    bool _comparedWithNow;

    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        Reload();
        StatusText = Snapshots.Count == 0 ? "No snapshots yet." : $"{Snapshots.Count} snapshots";
    }

    void Reload(string? selectFile = null)
    {
        Snapshots.Clear();
        AfterChoices.Clear();
        AfterChoices.Add(new SnapshotRow());
        foreach (var s in RegSnapshot.List())
        {
            var row = new SnapshotRow { Info = s };
            Snapshots.Add(row);
            AfterChoices.Add(row);
        }
        Before = Snapshots.FirstOrDefault(s => s.Info?.File == selectFile) ?? Snapshots.FirstOrDefault();
        After = AfterChoices[0];
    }

    void Take()
    {
        var roots = Roots.Where(r => r.IsOn).Select(r => r.Path).ToList();
        Settings.Current.SnapshotRoots = roots;
        Settings.Current.Save();
        var name = string.IsNullOrWhiteSpace(NewName) ? $"Snapshot {DateTime.Now:dd MMM HH:mm}" : NewName.Trim();
        Run("Taking a snapshot", async (progress, ct) =>
        {
            var info = await Task.Run(() => RegSnapshot.Take(name, roots, progress, ct), ct);
            Reload(info.File);
            ProgressText = $"Saved \"{info.Name}\": {info.Keys:N0} keys, {info.Values:N0} values ({Format.Bytes(info.Bytes)}). Now install or change something, then press Compare.";
            StatusText = "Snapshot saved";
            NewName = $"Snapshot {DateTime.Now:dd MMM HH:mm}";
        });
    }

    void Delete()
    {
        if (Selected?.Info is not { } info) return;
        if (!Dialogs.Confirm($"Delete the snapshot \"{info.Name}\" ({info.Taken:g})?", "Delete", "Cancel")) return;
        try { RegSnapshot.Delete(info); } catch (Exception ex) { Dialogs.Error(ex.Message); }
        Reload();
    }

    void Compare()
    {
        if (Before?.Info is not { } a || After == null) return;
        var b = After.Info;
        // Compare oldest → newest so "added" means added.
        if (b != null && b.Taken < a.Taken) (a, b) = (b, a);
        _comparedWithNow = b == null;
        Changes.Clear();
        _lastChanges = [];
        Summary = "";
        Run(b == null ? "Reading the registry as it is now" : "Comparing", async (progress, ct) =>
        {
            string? temp = null;
            try
            {
                string fileB;
                if (b == null)
                {
                    temp = Path.Combine(Path.GetTempPath(), $"freekeeper-now-{Guid.NewGuid():N}.ksnap");
                    await Task.Run(() => RegSnapshot.Take("Now", a.Roots, progress, ct, temp), ct);
                    fileB = temp;
                }
                else fileB = b.File;
                ProgressText = "Comparing…";
                var changes = await Task.Run(() => RegSnapshot.Compare(a.File, fileB, ct), ct);
                _lastChanges = changes;
                foreach (var c in changes) Changes.Add(new ChangeRow { Change = c, IsNoise = RegSnapshot.IsNoise(c) });
                ProgressText = $"Compared \"{a.Name}\" ({a.Taken:g}) with {(b == null ? "the registry right now" : $"\"{b.Name}\" ({b.Taken:g})")}." +
                               (changes.Count >= 100_000 ? " Showing the first 100,000 changes." : "") +
                               (b == null && !Shell.IsAdmin ? " FreeKeeper isn't running as administrator, so keys it can't read may show as removed." : "");
                UpdateSummary();
                StatusText = Summary.Length > 0 ? Summary : "No changes";
            }
            finally
            {
                if (temp != null) { try { File.Delete(temp); File.Delete(temp + ".info"); } catch { } }
            }
        });
    }

    void UpdateSummary()
    {
        var shown = ChangesView.Cast<ChangeRow>().ToList();
        if (Changes.Count == 0) { Summary = _lastChanges.Count == 0 && ProgressText.StartsWith("Compared") ? "Nothing changed." : ""; return; }
        int Count(ChangeKind k) => shown.Count(r => r.Change.Kind == k);
        Summary = $"{Count(ChangeKind.KeyAdded):N0} keys added · {Count(ChangeKind.KeyRemoved):N0} removed · " +
                  $"{Count(ChangeKind.ValueAdded) + Count(ChangeKind.ValueRemoved) + Count(ChangeKind.ValueChanged):N0} values changed" +
                  (shown.Count < Changes.Count ? $"  ({Changes.Count - shown.Count:N0} hidden)" : "");
    }

    /// <summary>Only what's on screen (respecting the noise filter) is exported or undone.</summary>
    List<RegChange> Visible() => ChangesView.Cast<ChangeRow>().Select(r => r.Change)
        .Concat(_hideNested ? Changes.Where(r => r.Change.Nested && !(_hideNoise && r.IsNoise)).Select(r => r.Change) : [])
        .ToList();

    void Export(bool undo)
    {
        var changes = Visible();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = undo ? "Save a .reg file that undoes these changes" : "Save these changes as a .reg file",
            Filter = "Registry files (*.reg)|*.reg",
            FileName = undo ? "Undo changes.reg" : "Changes.reg",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var (text, skipped) = undo ? RegSnapshot.UndoReg(changes) : RegSnapshot.ApplyReg(changes);
            File.WriteAllText(dlg.FileName, text, new System.Text.UnicodeEncoding(false, true));
            StatusText = $"Saved {dlg.FileName}";
            if (skipped > 0) Dialogs.Info($"Saved. {skipped} large value(s) weren't stored in full in the snapshot, so they're left out of the file.");
        }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    void UndoNow()
    {
        var changes = Visible();
        if (!Dialogs.Confirm($"Put {changes.Count:N0} registry change{(changes.Count == 1 ? "" : "s")} back the way they were in the snapshot?\n\n" +
                             "FreeKeeper saves the current state first, so this can itself be undone from History. Only use this for changes you recognise — " +
                             "if a program is still installed it may stop working.", "Undo changes", "Cancel", kind: DialogKind.Warning))
            return;
        Run("Undoing changes", async (_, _) =>
        {
            var (undo, skipped) = RegSnapshot.UndoReg(changes);
            var (redo, _) = RegSnapshot.ApplyReg(changes);
            Directory.CreateDirectory(ActionLog.BackupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var undoFile = Path.Combine(ActionLog.BackupDir, $"{stamp} snapshot undo.reg");
            var redoFile = Path.Combine(ActionLog.BackupDir, $"{stamp} snapshot redo.reg");
            var enc = new System.Text.UnicodeEncoding(false, true);
            File.WriteAllText(undoFile, undo, enc);
            File.WriteAllText(redoFile, redo, enc);
            bool ok = await Task.Run(() => RegBackup.Import(undoFile));
            if (!ok) { Dialogs.Error("Windows couldn't apply all of the changes (some keys may be protected, or FreeKeeper needs administrator rights)."); return; }
            ActionLog.Add("Registry", $"Undid {changes.Count:N0} registry changes from a snapshot compare", redoFile);
            StatusText = "Changes undone";
            ProgressText = "Done. Compare again to check." + (skipped > 0 ? $" {skipped} large value(s) couldn't be restored." : "");
            Changes.Clear();
            _lastChanges = [];
            Summary = "";
        });
    }

    void Run(string what, Func<SnapProgress, CancellationToken, Task> work)
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var progress = new SnapProgress();
        IsBusy = true;
        StatusText = what + "…";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => ProgressText = $"{what}… {Interlocked.Read(ref progress.Keys):N0} keys · {progress.Current}";
        timer.Start();
        Fire(async () =>
        {
            try { await work(progress, ct); }
            catch (OperationCanceledException) { ProgressText = "Stopped."; StatusText = "Stopped"; }
            finally
            {
                timer.Stop();
                IsBusy = false;
                _cts = null;
            }
        });
    }

    static async void Fire(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}
