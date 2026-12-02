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

public sealed class DiskItem : ObservableObject
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public long Size { get; init; }
    public bool IsFolder { get; init; }
    public DirNode? Node { get; init; }
    public long Files { get; init; }
    public DateTime? Modified { get; init; }
    public double Percent { get; init; }
    public int ColorIndex { get; init; }

    public string SizeText => Format.Bytes(Size);
    public string PercentText => Percent >= 0.05 ? $"{Percent:0.0} %" : "";
    public double BarWidth => Math.Max(Percent > 0 ? 1 : 0, Percent * 0.6);
    public string FilesText => IsFolder ? Files.ToString("N0") : "";
    public string ModifiedText => Modified?.ToString("dd/MM/yyyy HH:mm") ?? "";
    public string Folder => Path.GetDirectoryName(FullPath) ?? "";

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    public void LoadIcon() => IconLoader.Request(FullPath, img => Icon = img);
}

public sealed class TypeRow
{
    public required string Name { get; init; }
    public string Category { get; init; } = "";
    public long Size { get; init; }
    public long Count { get; init; }
    public double Percent { get; init; }
    public string SizeText => Format.Bytes(Size);
    public string CountText => Count.ToString("N0");
    public string PercentText => $"{Percent:0.0} %";
    public double BarWidth => Math.Max(Percent > 0 ? 1 : 0, Percent * 0.6);
}

public sealed record DriveChoice(string Root, string Label)
{
    public override string ToString() => Label;
}

public sealed class DiskViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Disk Analyzer";
    public override string Title => "Disk Analyzer";
    public override string Subtitle => "See what's taking up space. Bigger tiles are bigger folders — double-click one to look inside.";
    public override ImageSource Icon => Icons.Disk;

    public ObservableCollection<DriveChoice> Drives { get; } = [];
    DriveChoice? _drive;
    public DriveChoice? SelectedDrive { get => _drive; set => Set(ref _drive, value); }

    public ObservableCollection<DiskItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }
    public ObservableCollection<DirNode> Crumbs { get; } = [];
    public ObservableCollection<TypeRow> Categories { get; } = [];
    public ObservableCollection<TypeRow> Types { get; } = [];
    public ObservableCollection<DiskItem> Largest { get; } = [];

    DiskItem? _selected;
    public DiskItem? Selected { get => _selected; set => Set(ref _selected, value); }
    DiskItem? _selectedLarge;
    public DiskItem? SelectedLarge { get => _selectedLarge; set => Set(ref _selectedLarge, value); }

    DirNode? _current;
    public DirNode? CurrentNode { get => _current; private set { if (Set(ref _current, value)) OnPropertyChanged(nameof(HasResult)); } }
    public bool HasResult => _current != null;

    bool _scanning;
    public bool IsScanning { get => _scanning; set { if (Set(ref _scanning, value)) { OnPropertyChanged(nameof(AnalyzeText)); CommandManager.InvalidateRequerySuggested(); } } }
    public string AnalyzeText => _scanning ? "Stop" : "Analyze";

    double _progress;
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    bool _indeterminate;
    public bool Indeterminate { get => _indeterminate; set => Set(ref _indeterminate, value); }
    string _progressText = "Pick a drive and press Analyze.";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }

    public ICommand AnalyzeCommand { get; }
    public ICommand ChooseFolderCommand { get; }
    public ICommand WipeCommand { get; }
    public ICommand OpenNodeCommand { get; }
    public ICommand OpenSelectedCommand { get; }
    public ICommand UpCommand { get; }
    public ICommand ExplorerCommand { get; }
    public ICommand RecycleCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand LargeExplorerCommand { get; }
    public ICommand LargeRecycleCommand { get; }

    CancellationTokenSource? _cts;
    DiskScanResult? _result;
    long _driveUsed;

    public DiskViewModel()
    {
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.SortDescriptions.Add(new SortDescription(nameof(DiskItem.Size), ListSortDirection.Descending));

        AnalyzeCommand = new RelayCommand(() => { if (IsScanning) _cts?.Cancel(); else if (SelectedDrive != null) Analyze(SelectedDrive.Root); },
            () => IsScanning || SelectedDrive != null);
        ChooseFolderCommand = new RelayCommand(ChooseFolder, () => !IsScanning);
        WipeCommand = new RelayCommand(() => new FreeKeeper.App.Windows.WipeWindow(SelectedDrive?.Root) { Owner = System.Windows.Application.Current.MainWindow }.ShowDialog(), () => !IsScanning);
        OpenNodeCommand = new RelayCommand(p => { if (p is DirNode n) ShowNode(n); }, _ => !IsScanning);
        OpenSelectedCommand = new RelayCommand(OpenSelected, () => Selected != null && !IsScanning);
        UpCommand = new RelayCommand(() => { if (CurrentNode?.Parent is { } p) ShowNode(p); }, () => CurrentNode?.Parent != null && !IsScanning);
        ExplorerCommand = new RelayCommand(() => { if (Selected != null) Shell.OpenInExplorer(Selected.FullPath); }, () => Selected != null);
        RecycleCommand = new RelayCommand(() => Recycle(Selected), () => Selected != null && !IsScanning);
        CopyPathCommand = new RelayCommand(() => { if (Selected != null) System.Windows.Clipboard.SetText(Selected.FullPath); }, () => Selected != null);
        LargeExplorerCommand = new RelayCommand(() => { if (SelectedLarge != null) Shell.OpenInExplorer(SelectedLarge.FullPath); }, () => SelectedLarge != null);
        LargeRecycleCommand = new RelayCommand(() => Recycle(SelectedLarge), () => SelectedLarge != null && !IsScanning);
    }

    public override void OnShown()
    {
        if (Drives.Count > 0) return;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (d.DriveType == DriveType.Removable ? "Removable Disk" : "Local Disk") : d.VolumeLabel;
                Drives.Add(new DriveChoice(d.RootDirectory.FullName,
                    $"{label} ({d.Name.TrimEnd('\\')})  —  {Format.Bytes(d.TotalSize - d.TotalFreeSpace)} used of {Format.Bytes(d.TotalSize)}"));
            }
            catch { }
        }
        SelectedDrive = Drives.FirstOrDefault();
    }

    public void DevRun(string? arg)
    {
        OnShown();
        if (arg == "wipe") { new FreeKeeper.App.Windows.WipeWindow(SelectedDrive?.Root) { Owner = System.Windows.Application.Current.MainWindow }.Show(); return; }
        Analyze(arg ?? SelectedDrive?.Root ?? "C:\\");
    }

    void ChooseFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to analyze" };
        if (dlg.ShowDialog() == true) Analyze(dlg.FolderName);
    }

    void Analyze(string root)
    {
        if (IsScanning) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var progress = new DiskScanProgress();
        _driveUsed = 0;
        bool wholeDrive = root.Length <= 3;
        if (wholeDrive)
        {
            try { var di = new DriveInfo(root); _driveUsed = di.TotalSize - di.TotalFreeSpace; } catch { }
        }
        Indeterminate = !wholeDrive || _driveUsed <= 0;
        Progress = 0;
        IsScanning = true;
        Status = $"Analyzing {root}…";

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            ProgressText = $"{progress.Files:N0} files · {Format.Bytes(progress.Bytes)} · {progress.Current}";
            if (!Indeterminate) Progress = Math.Min(99, progress.Bytes * 100.0 / _driveUsed);
        };
        timer.Start();

        Fire(async () =>
        {
            try
            {
                _result = await Task.Run(() => DiskScanner.Scan(root, progress, ct), ct);
                Progress = 100;
                Indeterminate = false;
                ShowResult(_result);
            }
            catch (OperationCanceledException)
            {
                ProgressText = "Stopped.";
                Status = "Analysis stopped.";
                Progress = 0;
                Indeterminate = false;
            }
            finally
            {
                timer.Stop();
                IsScanning = false;
            }
        });
    }

    void ShowResult(DiskScanResult r)
    {
        var parts = new List<string> { $"{r.Files:N0} files in {r.Folders:N0} folders", Format.Bytes(r.Root.Size), $"{r.Elapsed.TotalSeconds:0.0} s" };
        if (r.DeniedFolders > 0) parts.Add($"{r.DeniedFolders:N0} folders couldn't be read");
        if (r.CloudOnlyFiles > 0) parts.Add($"{r.CloudOnlyFiles:N0} cloud-only files (not on this PC) counted as 0");
        ProgressText = string.Join(" · ", parts);
        Status = $"Analyzed {r.Root.FullPath}: {Format.Bytes(r.Root.Size)} in {r.Files:N0} files";

        long total = Math.Max(1, r.Types.Sum(t => t.Size));
        Categories.Clear();
        foreach (var g in r.Types.GroupBy(t => t.Category).Select(g => (Name: g.Key, Size: g.Sum(x => x.Size), Count: g.Sum(x => x.Count))).OrderByDescending(g => g.Size))
            Categories.Add(new TypeRow { Name = g.Name, Size = g.Size, Count = g.Count, Percent = g.Size * 100.0 / total });
        Types.Clear();
        foreach (var t in r.Types.Take(400))
            Types.Add(new TypeRow { Name = t.Extension.Length == 0 ? "(none)" : t.Extension, Category = t.Category, Size = t.Size, Count = t.Count, Percent = t.Size * 100.0 / total });

        Largest.Clear();
        foreach (var f in r.Largest)
        {
            var item = new DiskItem { Name = Path.GetFileName(f.Path), FullPath = f.Path, Size = f.Size, Modified = f.Modified, Percent = f.Size * 100.0 / Math.Max(1, r.Root.Size) };
            item.LoadIcon();
            Largest.Add(item);
        }
        ShowNode(r.Root);
    }

    void ShowNode(DirNode node)
    {
        CurrentNode = node;
        Crumbs.Clear();
        for (var n = node; n != null; n = n.Parent) Crumbs.Insert(0, n);

        Items.Clear();
        long parent = Math.Max(1, node.Size);
        int color = 0;
        foreach (var c in node.Children)
        {
            if (c.Size <= 0 && c.TotalFiles == 0 && !c.Denied) continue;
            var item = new DiskItem
            {
                Name = c.Name + (c.Denied ? "  (no access)" : ""), FullPath = c.FullPath, Size = c.Size, IsFolder = true, Node = c, Files = c.TotalFiles,
                Percent = c.Size * 100.0 / parent, ColorIndex = color++,
            };
            item.LoadIcon();
            Items.Add(item);
        }
        if (node.OwnFileCount > 0)
        {
            // Files aren't kept by the scan; read this folder's own files now (quick: one directory).
            foreach (var f in DiskScanner.FilesIn(node.FullPath).OrderByDescending(f => f.Size).Take(2000))
            {
                var item = new DiskItem { Name = Path.GetFileName(f.Path), FullPath = f.Path, Size = f.Size, Modified = f.Modified, Percent = f.Size * 100.0 / parent };
                item.LoadIcon();
                Items.Add(item);
            }
        }
        Selected = null;
    }

    void OpenSelected()
    {
        if (Selected is { Node: { } n }) ShowNode(n);
        else if (Selected != null) Shell.OpenInExplorer(Selected.FullPath);
    }

    void Recycle(DiskItem? item)
    {
        if (item == null) return;
        var path = item.FullPath;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (SafePaths.IsProtected(path) || SafePaths.IsUnder(path, win) || path.Equals(win, StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Warn($"FreeKeeper won't remove this — Windows or your user profile needs it.\n\n{path}");
            return;
        }
        var programs = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath);
        var note = programs.Any(p => SafePaths.IsUnder(path, p))
            ? "\n\nThis is inside Program Files. To remove a program, use the Programs page instead so it uninstalls properly."
            : "";
        if (!Dialogs.Confirm($"Send this {(item.IsFolder ? "folder" : "file")} to the Recycle Bin?\n\n{path}\n{Format.Bytes(item.Size)}{note}",
                "Recycle", "Cancel", kind: note.Length > 0 ? DialogKind.Warning : DialogKind.Question))
            return;
        Fire(async () =>
        {
            if (!await Task.Run(() => Shell.Recycle([path]))) { Dialogs.Error("Windows couldn't move it to the Recycle Bin. It may be in use."); return; }
            ActionLog.Add("Disk Analyzer", $"Sent {path} ({Format.Bytes(item.Size)}) to the Recycle Bin");

            // Keep the tree's numbers right without a rescan.
            var owner = item.Node?.Parent ?? FindNode(Path.GetDirectoryName(path));
            if (owner != null)
            {
                owner.Subtract(item.Size, item.IsFolder ? item.Files : 1);
                if (item.Node != null) owner.Children.Remove(item.Node);
                else { owner.OwnFilesSize -= item.Size; owner.OwnFileCount--; }
            }
            foreach (var gone in Largest.Where(l => l.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase) || SafePaths.IsUnder(l.FullPath, path)).ToList())
                Largest.Remove(gone);
            if (CurrentNode != null) ShowNode(CurrentNode);
            Status = $"Recycled {Format.Bytes(item.Size)}";
        });
    }

    DirNode? FindNode(string? path)
    {
        if (path == null || _result == null) return null;
        var root = _result.Root;
        if (path.Equals(root.FullPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || path.Equals(root.FullPath, StringComparison.OrdinalIgnoreCase)) return root;
        if (!SafePaths.IsUnder(path, root.FullPath)) return null;
        var rel = Path.GetRelativePath(root.FullPath, path).Split('\\');
        var n = root;
        foreach (var part in rel)
        {
            n = n.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (n == null) return null;
        }
        return n;
    }
}
