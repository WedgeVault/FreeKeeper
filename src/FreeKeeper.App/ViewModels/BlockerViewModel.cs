using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Blocking;
using Microsoft.Win32;

namespace FreeKeeper.App.ViewModels;

public sealed class BlockedApp : ObservableObject
{
    public string Value { get; init; } = "";
    public string Display { get; init; } = "";
    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
    string _note = "";
    /// <summary>Shown when the firewall rule has gone missing (e.g. removed in Windows Firewall settings).</summary>
    public string Note { get => _note; set => Set(ref _note, value); }
    public bool Missing => _note.Length > 0;
    public void SetMissing(bool missing) { Note = missing ? "Rule missing — press Re-apply" : ""; OnPropertyChanged(nameof(Missing)); }
}

public sealed class BlockerViewModel : PageViewModel
{
    public override string NavLabel => "Blocker";
    public override string Title => "Blocker";
    public override string Subtitle => "Stop programs from starting, or from reaching the internet. Everything here can be switched back with one click.";
    public override ImageSource Icon => Icons.Blocker;

    public ObservableCollection<BlockedApp> LaunchBlocks { get; } = [];
    public ObservableCollection<BlockedApp> NetBlocks { get; } = [];

    BlockedApp? _selLaunch, _selNet;
    public BlockedApp? SelectedLaunch { get => _selLaunch; set => Set(ref _selLaunch, value); }
    public BlockedApp? SelectedNet { get => _selNet; set => Set(ref _selNet, value); }

    public ICommand AddLaunchCommand { get; }
    public ICommand RemoveLaunchCommand { get; }
    public ICommand AddNetCommand { get; }
    public ICommand AddNetFolderCommand { get; }
    public ICommand RemoveNetCommand { get; }
    public ICommand ReapplyCommand { get; }

    bool _dirty = true;
    public void MarkDirty() => _dirty = true;

    public BlockerViewModel()
    {
        AddLaunchCommand = new RelayCommand(AddLaunch);
        RemoveLaunchCommand = new RelayCommand(RemoveLaunch, () => SelectedLaunch != null);
        AddNetCommand = new RelayCommand(AddNet);
        AddNetFolderCommand = new RelayCommand(AddNetFolder, () => !IsBusy);
        RemoveNetCommand = new RelayCommand(RemoveNet, () => SelectedNet != null);
        ReapplyCommand = new RelayCommand(Reapply, () => NetBlocks.Any(b => b.Missing) && !IsBusy);
    }

    public override void OnShown()
    {
        if (_dirty) Refresh();
    }

    void Refresh()
    {
        _dirty = false;
        LaunchBlocks.Clear();
        foreach (var exe in LaunchBlocker.List()) LaunchBlocks.Add(new BlockedApp { Value = exe, Display = exe });
        NetBlocks.Clear();
        foreach (var path in NetBlocker.List())
        {
            var item = new BlockedApp { Value = path, Display = path };
            IconLoader.Request(path, img => item.Icon = img);
            NetBlocks.Add(item);
        }
        UpdateStatus();
        // Check the firewall in the background: rules can be removed outside FreeKeeper.
        var items = NetBlocks.ToList();
        Fire(async () =>
        {
            var missing = await Task.Run(() => items.Where(i => !NetBlocker.IsActive(i.Value)).Select(i => i.Value).ToHashSet(StringComparer.OrdinalIgnoreCase));
            foreach (var i in items) i.SetMissing(missing.Contains(i.Value));
            UpdateStatus();
            CommandManager.InvalidateRequerySuggested();
        });
    }

    void UpdateStatus()
    {
        int missing = NetBlocks.Count(b => b.Missing);
        Status = $"{LaunchBlocks.Count} blocked from running · {NetBlocks.Count} blocked from the internet" +
                 (missing > 0 ? $" · {missing} firewall rule{(missing == 1 ? "" : "s")} missing" : "");
    }

    static string? PickExe(string title)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    void AddLaunch()
    {
        if (PickExe("Choose a program to block from running") is not { } path) return;
        Fire(() => { LaunchBlocker.Block(Path.GetFileName(path)); Refresh(); return Task.CompletedTask; });
    }

    void RemoveLaunch()
    {
        if (SelectedLaunch is not { } b) return;
        Fire(() => { LaunchBlocker.Unblock(b.Value); Refresh(); return Task.CompletedTask; });
    }

    void AddNet()
    {
        if (PickExe("Choose a program to cut off from the internet") is not { } path) return;
        Fire(async () => { await Task.Run(() => NetBlocker.Block(path)); Refresh(); });
    }

    /// <summary>Blocks every program in a folder, e.g. all of an app's updaters and helpers at once.</summary>
    void AddNetFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder: every program inside it will be cut off from the internet" };
        if (dlg.ShowDialog() != true) return;
        var folder = dlg.FolderName;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (FreeKeeper.Core.Util.SafePaths.IsProtected(folder) || FreeKeeper.Core.Util.SafePaths.IsUnder(folder, win))
        {
            Dialogs.Warn("That folder is too broad (or part of Windows). Pick the folder of one program, for example C:\\Program Files\\SomeApp.");
            return;
        }
        Guard(async () =>
        {
            var exes = await Task.Run(() => NetBlocker.ProgramsIn(folder));
            var already = NetBlocker.List().ToHashSet(StringComparer.OrdinalIgnoreCase);
            exes = exes.Where(e => !already.Contains(e)).ToList();
            if (exes.Count == 0) { Dialogs.Info("There are no (new) programs in that folder to block."); return; }
            var names = string.Join("\n", exes.Take(12).Select(Path.GetFileName)) + (exes.Count > 12 ? $"\n…and {exes.Count - 12} more" : "");
            if (!Dialogs.Confirm($"Block {exes.Count} program{(exes.Count == 1 ? "" : "s")} in this folder from the internet?\n\n{names}", "Block all", "Cancel")) return;
            Status = $"Adding firewall rules for {exes.Count} programs…";
            await Task.Run(() => { foreach (var e in exes) NetBlocker.Block(e); });
            Refresh();
        });
    }

    void RemoveNet()
    {
        if (SelectedNet is not { } b) return;
        Fire(async () => { await Task.Run(() => NetBlocker.Unblock(b.Value)); Refresh(); });
    }

    void Reapply()
    {
        var missing = NetBlocks.Where(b => b.Missing).Select(b => b.Value).ToList();
        Guard(async () =>
        {
            await Task.Run(() => { foreach (var p in missing) NetBlocker.Block(p); });
            Refresh();
        });
    }
}
