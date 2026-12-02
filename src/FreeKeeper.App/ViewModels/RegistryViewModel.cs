using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Reg;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

/// <summary>The Registry page: Issues (scan + fix), Editor, Snapshots (before/after compare).</summary>
public sealed class RegistryViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Registry";
    public override string Title => "Registry";
    public override string Subtitle => "Fix entries that point at deleted programs, browse and edit the registry, and see exactly what an installer changed.";
    public override ImageSource Icon => Icons.Registry;

    public RegIssuesViewModel Issues { get; }
    public RegEditorViewModel Editor { get; }
    public RegSnapshotsViewModel Snapshots { get; }

    int _tab;
    public int Tab { get => _tab; set { if (Set(ref _tab, value)) OnTabShown(); } }

    public RegistryViewModel()
    {
        Issues = new RegIssuesViewModel(this);
        Editor = new RegEditorViewModel(this);
        Snapshots = new RegSnapshotsViewModel(this);
    }

    public override void OnShown() => OnTabShown();

    void OnTabShown()
    {
        if (_tab == 1) Editor.EnsureLoaded();
        if (_tab == 2) Snapshots.EnsureLoaded();
        Status = _tab switch { 0 => Issues.StatusText, 1 => Editor.StatusText, _ => Snapshots.StatusText };
    }

    public void SetStatus(object from, string text)
    {
        if ((_tab == 0 && from == Issues) || (_tab == 1 && from == Editor) || (_tab == 2 && from == Snapshots)) Status = text;
    }

    /// <summary>Opens the editor at a key (used by Issues and Snapshots: "show in editor").</summary>
    public void ShowInEditor(string keyPath, string? valueName = null)
    {
        Tab = 1;
        Editor.Navigate(keyPath, valueName);
    }

    public void DevRun(string? arg)
    {
        switch (arg)
        {
            case "editor": Tab = 1; Editor.Navigate(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer"); break;
            case "snapshots": Tab = 2; break;
            default: Tab = 0; Issues.ScanCommand.Execute(null); break;
        }
    }
}

public sealed class CheckOption : ObservableObject
{
    public required RegCheck Check { get; init; }
    bool _on;
    public bool IsOn { get => _on; set { if (Set(ref _on, value)) Changed?.Invoke(); } }
    public Action? Changed;
}

public sealed class IssueRow : ObservableObject
{
    public required RegIssue Issue { get; init; }
    public required string CheckName { get; init; }
    bool _checked = true;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) Changed?.Invoke(); } }
    public Action? Changed;
    public string Problem => Issue.Problem;
    public string Data => Issue.Data;
    public string Where => Issue.ValueName == null ? Issue.KeyPath : $"{Issue.KeyPath}  →  {(Issue.ValueName.Length == 0 ? "(Default)" : Issue.ValueName)}";
    public string Fix => Issue.Fix;
}

public sealed class RegIssuesViewModel : ObservableObject
{
    readonly RegistryViewModel _page;

    public ObservableCollection<CheckOption> Checks { get; } = [];
    public ObservableCollection<IssueRow> Rows { get; } = [];
    public ICollectionView RowsView { get; }

    IssueRow? _selected;
    public IssueRow? Selected { get => _selected; set => Set(ref _selected, value); }

    bool _busy;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }

    string _progressText = "FreeKeeper looks for entries that point at programs and files that no longer exist. Everything it fixes is backed up first.";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    string _statusText = "";
    public string StatusText { get => _statusText; set { _statusText = value; _page.SetStatus(this, value); } }
    string _summary = "";
    public string Summary { get => _summary; set => Set(ref _summary, value); }

    public ICommand ScanCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand IgnoreCommand { get; }
    public ICommand ClearIgnoredCommand { get; }
    public ICommand AllCommand { get; }
    public ICommand NoneCommand { get; }
    public ICommand ShowInEditorCommand { get; }
    public ICommand OpenFileLocationCommand { get; }

    public RegIssuesViewModel(RegistryViewModel page)
    {
        _page = page;
        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(IssueRow.CheckName)));

        var saved = Settings.Current.RegistryChecks;
        foreach (var c in RegistryScanner.Checks)
        {
            var opt = new CheckOption { Check = c, IsOn = saved == null ? c.DefaultOn : saved.Contains(c.Id) };
            opt.Changed = SaveChecks;
            Checks.Add(opt);
        }

        ScanCommand = new RelayCommand(Scan, () => !IsBusy && Checks.Any(c => c.IsOn));
        FixCommand = new RelayCommand(Fix, () => !IsBusy && Rows.Any(r => r.IsChecked));
        IgnoreCommand = new RelayCommand(Ignore, () => !IsBusy && Selected != null);
        ClearIgnoredCommand = new RelayCommand(() =>
        {
            Settings.Current.RegistryIgnore = null;
            Settings.Current.Save();
            Dialogs.Info("Ignored entries will show up again next scan.");
        }, () => Settings.Current.RegistryIgnore is { Count: > 0 });
        AllCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = true; }, () => Rows.Count > 0);
        NoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; }, () => Rows.Count > 0);
        ShowInEditorCommand = new RelayCommand(() => { if (Selected != null) _page.ShowInEditor(Selected.Issue.KeyPath, Selected.Issue.ValueName); }, () => Selected != null);
        OpenFileLocationCommand = new RelayCommand(() =>
        {
            if (Selected == null) return;
            var dir = Path.GetDirectoryName(Selected.Data.Trim('"'));
            while (dir != null && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
            if (dir != null) Shell.OpenInExplorer(dir);
        }, () => Selected != null);
    }

    void SaveChecks()
    {
        Settings.Current.RegistryChecks = Checks.Where(c => c.IsOn).Select(c => c.Check.Id).ToList();
        Settings.Current.Save();
    }

    void Scan()
    {
        IsBusy = true;
        Rows.Clear();
        Summary = "";
        var checks = Checks.Where(c => c.IsOn).Select(c => c.Check.Id).ToHashSet();
        var ignore = (Settings.Current.RegistryIgnore ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        StatusText = "Scanning the registry…";
        PageViewModelFire(async () =>
        {
            try
            {
                var found = await Task.Run(() => RegistryScanner.Scan(checks, s => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => ProgressText = $"Checking: {s}…"), CancellationToken.None));
                int ignored = 0;
                foreach (var i in found)
                {
                    if (ignore.Contains(i.Id)) { ignored++; continue; }
                    var row = new IssueRow { Issue = i, CheckName = RegistryScanner.Checks.First(c => c.Id == i.Check).Name, Changed = UpdateSummary };
                    Rows.Add(row);
                }
                ProgressText = Rows.Count == 0
                    ? "No problems found. Your registry's tidy."
                    : "Untick anything you want to keep. Fixing saves a backup first, so it can be undone from History.";
                if (ignored > 0) ProgressText += $" ({ignored} ignored)";
                UpdateSummary();
                StatusText = Rows.Count == 0 ? "No registry problems found" : $"{Rows.Count} registry problems found";
            }
            finally { IsBusy = false; }
        });
    }

    void UpdateSummary()
    {
        int c = Rows.Count(r => r.IsChecked);
        Summary = Rows.Count == 0 ? "" : $"{Rows.Count} problems found · {c} ticked";
    }

    void Fix()
    {
        var chosen = Rows.Where(r => r.IsChecked).ToList();
        if (chosen.Count == 0) return;
        if (!Shell.IsAdmin && chosen.Any(r => r.Issue.KeyPath.StartsWith("HKEY_LOCAL_MACHINE")))
        {
            Dialogs.Warn("Some of these are machine-wide entries, which need FreeKeeper to run as administrator. Restart FreeKeeper as administrator and scan again.");
            return;
        }
        if (!Dialogs.Confirm($"Fix {chosen.Count} registry problem{(chosen.Count == 1 ? "" : "s")}?\n\nA backup (.reg) is saved first. You can put everything back from History.", "Fix", "Cancel"))
            return;
        IsBusy = true;
        StatusText = "Fixing…";
        PageViewModelFire(async () =>
        {
            try
            {
                var (ok, failed, backup) = await Task.Run(() => RegistryScanner.Fix(chosen.Select(r => r.Issue).ToList()));
                if (backup == null) { Dialogs.Error("FreeKeeper couldn't save a backup, so nothing was changed."); return; }
                foreach (var r in chosen.Where(r => Gone(r.Issue)).ToList()) Rows.Remove(r);
                UpdateSummary();
                StatusText = $"Fixed {ok} problem{(ok == 1 ? "" : "s")}" + (failed > 0 ? $" · {failed} couldn't be changed" : "");
                ProgressText = $"Backup saved: {backup}";
                if (failed > 0) Dialogs.Warn($"{failed} entr{(failed == 1 ? "y" : "ies")} couldn't be changed (Windows protects some keys). The rest were fixed.");
            }
            finally { IsBusy = false; }
        });
    }

    static bool Gone(RegIssue i)
    {
        using var key = RegPath.Open(i.ValueName == null ? i.KeyPath : i.KeyPath);
        if (key == null) return true;
        return i.ValueName != null && RegRaw.Read(key, i.ValueName) == null;
    }

    void Ignore()
    {
        if (Selected is not { } row) return;
        var list = Settings.Current.RegistryIgnore ??= [];
        if (!list.Contains(row.Issue.Id)) list.Add(row.Issue.Id);
        Settings.Current.Save();
        Rows.Remove(row);
        UpdateSummary();
    }

    static async void PageViewModelFire(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}
