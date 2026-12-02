using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Disk;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class DupRow : ObservableObject
{
    public required DupFile File { get; init; }
    public required DupGroup Group { get; init; }
    public required string GroupLabel { get; init; }
    public string Name => Path.GetFileName(File.Path);
    public string Folder => Path.GetDirectoryName(File.Path) ?? "";
    public string SizeText => Format.Bytes(File.Size);
    public string ModifiedText => File.Modified.ToString("dd/MM/yyyy HH:mm");

    bool _checked;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) CheckedChanged?.Invoke(); } }
    public Action? CheckedChanged;

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
}

public sealed class DuplicatesViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Duplicates";
    public override string Title => "Duplicate Finder";
    public override string Subtitle => "Finds files that are exact copies (same contents, not just the same name). Tick the copies you don't need; they go to the Recycle Bin.";
    public override ImageSource Icon => Icons.Duplicates;

    public ObservableCollection<string> Folders { get; } = [];
    string? _selectedFolder;
    public string? SelectedFolder { get => _selectedFolder; set => Set(ref _selectedFolder, value); }

    public string[] SizeChoices { get; } = ["Any size", "100 KB or bigger", "1 MB or bigger", "10 MB or bigger", "100 MB or bigger"];
    string _sizeChoice = "1 MB or bigger";
    public string SizeChoice { get => _sizeChoice; set => Set(ref _sizeChoice, value); }

    bool _includeHidden;
    public bool IncludeHidden { get => _includeHidden; set => Set(ref _includeHidden, value); }
    bool _includeSystem;
    public bool IncludeSystem { get => _includeSystem; set => Set(ref _includeSystem, value); }

    public ObservableCollection<DupRow> Rows { get; } = [];
    public ICollectionView RowsView { get; }
    DupRow? _selected;
    public DupRow? Selected { get => _selected; set => Set(ref _selected, value); }

    bool _searching;
    public bool IsSearching { get => _searching; set { if (Set(ref _searching, value)) { OnPropertyChanged(nameof(SearchText)); CommandManager.InvalidateRequerySuggested(); } } }
    public string SearchText => _searching ? "Stop" : "Search";

    double _progress;
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    string _progressText = "Choose where to look, then press Search.";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    string _summary = "";
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    string _checkedText = "";
    public string CheckedText { get => _checkedText; set => Set(ref _checkedText, value); }

    public ICommand SearchCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand KeepNewestCommand { get; }
    public ICommand KeepOldestCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand RecycleCommand { get; }
    public ICommand ExplorerCommand { get; }
    public ICommand OpenCommand { get; }

    CancellationTokenSource? _cts;

    public DuplicatesViewModel()
    {
        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DupRow.GroupLabel)));

        string Sf(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = Sf(Environment.SpecialFolder.UserProfile);
        foreach (var f in new[] { Sf(Environment.SpecialFolder.Desktop), Sf(Environment.SpecialFolder.MyDocuments), Path.Combine(profile, "Downloads"),
                     Sf(Environment.SpecialFolder.MyPictures), Sf(Environment.SpecialFolder.MyMusic), Sf(Environment.SpecialFolder.MyVideos) })
            if (f.Length > 0 && Directory.Exists(f) && !Folders.Contains(f, StringComparer.OrdinalIgnoreCase)) Folders.Add(f);

        SearchCommand = new RelayCommand(() => { if (IsSearching) _cts?.Cancel(); else Search(); }, () => IsSearching || Folders.Count > 0);
        AddFolderCommand = new RelayCommand(AddFolder, () => !IsSearching);
        RemoveFolderCommand = new RelayCommand(() => { if (SelectedFolder != null) Folders.Remove(SelectedFolder); }, () => SelectedFolder != null && !IsSearching);
        KeepNewestCommand = new RelayCommand(() => SelectAllBut(g => g.Files.MaxBy(f => f.Modified)!), () => Rows.Count > 0 && !IsBusy);
        KeepOldestCommand = new RelayCommand(() => SelectAllBut(g => g.Files.MinBy(f => f.Modified)!), () => Rows.Count > 0 && !IsBusy);
        ClearCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; }, () => Rows.Count > 0);
        RecycleCommand = new RelayCommand(Recycle, () => Rows.Any(r => r.IsChecked) && !IsBusy && !IsSearching);
        ExplorerCommand = new RelayCommand(() => { if (Selected != null) Shell.OpenInExplorer(Selected.File.Path); }, () => Selected != null);
        OpenCommand = new RelayCommand(() =>
        {
            if (Selected == null) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Selected.File.Path) { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }, () => Selected != null);
    }

    public void DevRun(string? arg)
    {
        if (arg != null) { Folders.Clear(); Folders.Add(arg); }
        SizeChoice = SizeChoices[0];
        Search();
    }

    long MinSize => _sizeChoice switch
    {
        "100 KB or bigger" => 100 * 1024L,
        "1 MB or bigger" => 1024 * 1024L,
        "10 MB or bigger" => 10 * 1024 * 1024L,
        "100 MB or bigger" => 100 * 1024 * 1024L,
        _ => 1,
    };

    void AddFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder to search", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        foreach (var f in dlg.FolderNames)
            if (!Folders.Contains(f, StringComparer.OrdinalIgnoreCase)) Folders.Add(f);
    }

    void Search()
    {
        if (IsSearching || Folders.Count == 0) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var opt = new DupOptions { Folders = Folders.ToList(), MinSize = MinSize, IncludeHidden = IncludeHidden, IncludeSystemFolders = IncludeSystem };
        var progress = new DupProgress();
        Rows.Clear();
        Summary = CheckedText = "";
        Progress = 0;
        IsSearching = true;
        Status = "Searching for duplicates…";

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            var total = Interlocked.Read(ref progress.BytesToHash);
            var done = Interlocked.Read(ref progress.BytesHashed);
            ProgressText = total > 0 ? $"{progress.Stage}… {Format.Bytes(done)} of {Format.Bytes(total)}" : $"{progress.Stage}… {progress.FilesSeen:N0} files";
            Progress = progress.Stage.StartsWith("Checking") && total > 0 ? 30 + 70.0 * done / total
                     : progress.Stage.StartsWith("Comparing") && total > 0 ? 5 + 25.0 * done / total : 2;
        };
        timer.Start();

        Fire(async () =>
        {
            try
            {
                var groups = await Task.Run(() => DuplicateFinder.Find(opt, progress, ct), ct);
                Show(groups, progress.FilesSeen);
            }
            catch (OperationCanceledException)
            {
                ProgressText = "Stopped.";
                Status = "Search stopped.";
            }
            finally
            {
                timer.Stop();
                Progress = 0;
                IsSearching = false;
            }
        });
    }

    void Show(List<DupGroup> groups, long seen)
    {
        int n = 0;
        var rows = new List<DupRow>();
        foreach (var g in groups)
        {
            n++;
            var label = $"Set {n}  ·  {g.Files.Count} copies of \"{Path.GetFileName(g.Files[0].Path)}\"  ·  {Format.Bytes(g.Size)} each";
            foreach (var f in g.Files)
            {
                var row = new DupRow { File = f, Group = g, GroupLabel = label, CheckedChanged = UpdateChecked };
                IconLoader.Request(f.Path, img => row.Icon = img);
                rows.Add(row);
            }
        }
        foreach (var r in rows) Rows.Add(r);
        long wasted = groups.Sum(g => g.Wasted);
        Summary = groups.Count == 0 ? "" : $"{groups.Count:N0} sets · {groups.Sum(g => g.Files.Count - 1):N0} extra copies · {Format.Bytes(wasted)} could be freed";
        ProgressText = groups.Count == 0 ? $"No duplicates among {seen:N0} files. Nice and tidy." : $"Looked at {seen:N0} files.";
        Status = groups.Count == 0 ? "No duplicates found" : Summary;
        UpdateChecked();
    }

    void SelectAllBut(Func<DupGroup, DupFile> keep)
    {
        foreach (var g in Rows.GroupBy(r => r.Group))
        {
            var k = keep(g.Key);
            foreach (var r in g) r.IsChecked = r.File != k;
        }
    }

    void UpdateChecked()
    {
        var c = Rows.Where(r => r.IsChecked).ToList();
        CheckedText = c.Count == 0 ? "Nothing ticked" : $"{c.Count:N0} ticked · {Format.Bytes(c.Sum(r => r.File.Size))}";
    }

    void Recycle()
    {
        var chosen = Rows.Where(r => r.IsChecked).ToList();
        if (chosen.Count == 0) return;
        var allGone = chosen.GroupBy(r => r.Group).Where(g => g.Count() >= g.Key.Files.Count).ToList();
        if (allGone.Count > 0)
        {
            Dialogs.Warn($"Every copy is ticked in {allGone.Count} set{(allGone.Count == 1 ? "" : "s")} (for example \"{Path.GetFileName(allGone[0].Key.Files[0].Path)}\").\n\n" +
                         "FreeKeeper always keeps at least one copy. Untick one in each set, or use \"Keep newest\".");
            return;
        }
        long bytes = chosen.Sum(r => r.File.Size);
        if (!Dialogs.Confirm($"Send {chosen.Count:N0} duplicate file{(chosen.Count == 1 ? "" : "s")} ({Format.Bytes(bytes)}) to the Recycle Bin?\n\nOne copy of each stays where it is.",
                "Recycle", "Cancel"))
            return;
        Guard(async () =>
        {
            Status = "Recycling…";
            var paths = chosen.Select(r => r.File.Path).ToList();
            bool ok = await Task.Run(() => Shell.Recycle(paths));
            var gone = chosen.Where(r => !File.Exists(r.File.Path)).ToList();
            foreach (var r in gone)
            {
                Rows.Remove(r);
                r.Group.Files.Remove(r.File);
            }
            // Sets with a single file left aren't duplicates any more.
            foreach (var single in Rows.GroupBy(r => r.Group).Where(g => g.Count() < 2).SelectMany(g => g).ToList()) Rows.Remove(single);
            long freed = gone.Sum(r => r.File.Size);
            ActionLog.Add("Duplicates", $"Sent {gone.Count:N0} duplicate files ({Format.Bytes(freed)}) to the Recycle Bin");
            Status = $"Recycled {gone.Count:N0} files · {Format.Bytes(freed)}";
            if (!ok || gone.Count < chosen.Count)
                Dialogs.Warn($"{chosen.Count - gone.Count} file(s) couldn't be moved — they may be open in another program.");
            UpdateChecked();
        });
    }
}
