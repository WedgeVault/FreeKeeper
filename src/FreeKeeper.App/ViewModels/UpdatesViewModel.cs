using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Programs;
using FreeKeeper.Core.Updates;

namespace FreeKeeper.App.ViewModels;

public sealed class UpdateRow : ObservableObject
{
    public WingetPackage Package { get; }
    public UpdateRow(WingetPackage p, bool ignored) { Package = p; _ignored = ignored; _checked = !ignored && !p.ExplicitOnly && !p.Truncated; }

    public string Name => Package.Name;
    public string Id => Package.Id;
    public string Version => Package.Version;
    public string Available => Package.Available;
    public string Source => Package.Source;
    public string Note => Package.Truncated ? "winget cut the Id short — update it from the program itself"
        : Package.ExplicitOnly ? "Only updated when picked on its own" : Package.Version == "Unknown" ? "Installed version unknown" : "";

    bool _checked, _ignored;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public bool IsIgnored { get => _ignored; set { if (Set(ref _ignored, value)) OnPropertyChanged(nameof(StatusText)); } }

    string _status = "";
    /// <summary>"", "Waiting", "Updating…", "Updated", or a failure reason.</summary>
    public string Status { get => _status; set { if (Set(ref _status, value)) OnPropertyChanged(nameof(StatusText)); } }
    public string StatusText => Status.Length > 0 ? Status : IsIgnored ? "Ignored" : Note;
    public bool Done => Status == "Updated";
    bool _failed;
    public bool Failed { get => _failed; set => Set(ref _failed, value); }

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }
}

public sealed class UpdatesViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Updates";
    public override string Title => "Software Updater";
    public override string Subtitle => "Finds programs with newer versions and updates them quietly, using Windows' own package manager (winget). Free — no Pro needed.";
    public override ImageSource Icon => Icons.Updates;

    public ObservableCollection<UpdateRow> Items { get; } = [];
    public ICollectionView View { get; }

    bool _showIgnored;
    public bool ShowIgnored { get => _showIgnored; set { if (Set(ref _showIgnored, value)) View.Refresh(); } }

    UpdateRow? _selected;
    public UpdateRow? Selected { get => _selected; set => Set(ref _selected, value); }

    string _headline = "Press \"Check for updates\" to see which programs are out of date.";
    public string Headline { get => _headline; set => Set(ref _headline, value); }
    string _detail = "FreeKeeper asks winget, which contacts the internet only when you press the button.";
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    string _live = "";
    public string Live { get => _live; set => Set(ref _live, value); }
    double _progress;
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    bool _updating;
    public bool Updating { get => _updating; set => Set(ref _updating, value); }
    public bool HasItems => Items.Count > 0;
    public bool WingetMissing { get; } = Winget.Exe == null;

    public ICommand CheckCommand { get; }
    public ICommand UpdateSelectedCommand { get; }
    public ICommand UpdateAllCommand { get; }
    public ICommand IgnoreCommand { get; }
    public ICommand UnignoreCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand TickAllCommand { get; }
    public ICommand TickNoneCommand { get; }
    public ICommand CopyIdCommand { get; }
    public ICommand GetWingetCommand { get; }

    CancellationTokenSource? _cts;

    public UpdatesViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is UpdateRow r && (ShowIgnored || !r.IsIgnored);
        View.SortDescriptions.Add(new SortDescription(nameof(UpdateRow.Name), ListSortDirection.Ascending));
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasItems));

        CheckCommand = new RelayCommand(Check, () => !IsBusy && !WingetMissing);
        UpdateSelectedCommand = new RelayCommand(() => Update(Items.Where(r => r.IsChecked && !r.IsIgnored && !r.Done && !r.Package.Truncated).ToList()),
            () => !IsBusy && Items.Any(r => r.IsChecked && !r.IsIgnored && !r.Done));
        UpdateAllCommand = new RelayCommand(() => Update(Items.Where(r => !r.IsIgnored && !r.Done && !r.Package.ExplicitOnly && !r.Package.Truncated).ToList()),
            () => !IsBusy && Items.Any(r => !r.IsIgnored && !r.Done));
        IgnoreCommand = new RelayCommand(() => SetIgnored(Selected!, true), () => Selected is { IsIgnored: false } && !IsBusy);
        UnignoreCommand = new RelayCommand(() => SetIgnored(Selected!, false), () => Selected is { IsIgnored: true } && !IsBusy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        TickAllCommand = new RelayCommand(() => { foreach (var r in Items.Where(r => !r.IsIgnored)) r.IsChecked = true; }, () => !IsBusy);
        TickNoneCommand = new RelayCommand(() => { foreach (var r in Items) r.IsChecked = false; }, () => !IsBusy);
        CopyIdCommand = new RelayCommand(() => Clipboard.SetText(Selected!.Id), () => Selected != null);
        GetWingetCommand = new RelayCommand(() => Core.Util.Shell.OpenUrl("ms-windows-store://pdp/?ProductId=9NBLGGH4NNS1"));

        if (WingetMissing)
        {
            Headline = "Windows' package manager (winget) isn't installed.";
            Detail = "It comes with \"App Installer\" from the Microsoft Store. Install it, then come back here.";
        }
    }

    void SetIgnored(UpdateRow row, bool ignored)
    {
        var list = Settings.Current.UpdateIgnore ??= [];
        list.RemoveAll(i => i.Equals(row.Id, StringComparison.OrdinalIgnoreCase));
        if (ignored) list.Add(row.Id);
        Settings.Current.Save();
        row.IsIgnored = ignored;
        if (ignored) row.IsChecked = false;
        View.Refresh();
        Summarize();
    }

    void Check() => Guard(async () =>
    {
        Status = "Checking for updates…";
        Headline = "Checking for updates…";
        Detail = "winget is looking up the latest versions. This usually takes a few seconds.";
        _cts = new CancellationTokenSource();
        var list = await Winget.ListUpgradesAsync(_cts.Token);
        var ignored = (Settings.Current.UpdateIgnore ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Items.Clear();
        foreach (var p in list) Items.Add(new UpdateRow(p, ignored.Contains(p.Id)));
        Settings.Current.LastUpdateCheck = DateTime.Now;
        Settings.Current.LastUpdateCount = Items.Count(r => !r.IsIgnored);
        Settings.Current.Save();
        Summarize();
        LoadIcons();
    });

    void Summarize()
    {
        int n = Items.Count(r => !r.IsIgnored && !r.Done);
        int ign = Items.Count(r => r.IsIgnored);
        Headline = n == 0 ? "Everything is up to date." : n == 1 ? "1 program can be updated." : $"{n} programs can be updated.";
        Detail = (ign > 0 ? $"{ign} ignored. " : "") + (n > 0 ? "Tick the ones you want and press Update — installers run quietly in the background." : "Nice and tidy.");
        Status = Headline;
        Settings.Current.LastUpdateCount = n;
    }

    /// <summary>Borrow icons from the installed-programs list by matching names.</summary>
    void LoadIcons() => Fire(async () =>
    {
        var programs = await Task.Run(() => { try { return ProgramInventory.LoadWin32(); } catch { return []; } });
        foreach (var row in Items)
        {
            var match = programs.FirstOrDefault(p => p.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))
                     ?? programs.FirstOrDefault(p => p.Name.StartsWith(row.Name, StringComparison.OrdinalIgnoreCase) || row.Name.StartsWith(p.Name, StringComparison.OrdinalIgnoreCase));
            if (match?.IconSource != null) IconLoader.Request(match.IconSource, img => row.Icon = img);
        }
    });

    void Update(List<UpdateRow> rows)
    {
        if (rows.Count == 0) { Dialogs.Info("Tick at least one program to update."); return; }
        var names = string.Join("\n", rows.Take(12).Select(r => $"•  {r.Name}  ({r.Version} → {r.Available})")) + (rows.Count > 12 ? $"\n…and {rows.Count - 12} more" : "");
        if (!Dialogs.Confirm($"Update {(rows.Count == 1 ? "this program" : $"these {rows.Count} programs")}?\n\n{names}\n\n" +
                             "Installers run quietly. A program that's open may need closing first, and a few installers still show a window of their own.",
                             "Update", "Cancel")) return;

        Guard(async () =>
        {
            Updating = true;
            _cts = new CancellationTokenSource();
            foreach (var r in rows) { r.Status = "Waiting"; r.Failed = false; }
            int done = 0, ok = 0;
            try
            {
                foreach (var row in rows)
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    row.Status = "Updating…";
                    Selected = row;
                    Headline = $"Updating {row.Name} ({done + 1} of {rows.Count})";
                    Status = Headline;
                    Live = "";
                    var log = new Progress<string>(line => Live = line);
                    WingetResult result;
                    try { result = await Winget.UpgradeAsync(row.Package, log, _cts.Token); }
                    catch (OperationCanceledException) { row.Status = "Stopped"; throw; }
                    row.Status = result.Message;
                    row.Failed = !result.Ok;
                    if (result.Ok)
                    {
                        ok++;
                        row.IsChecked = false;
                        ActionLog.Add("Updates", $"Updated {row.Name} {row.Version} → {row.Available}");
                    }
                    done++;
                    Progress = done * 100.0 / rows.Count;
                }
            }
            finally
            {
                foreach (var r in rows.Where(r => r.Status == "Waiting")) r.Status = "";
                Updating = false;
                Live = "";
                Summarize();
                if (done > 0) Headline = ok == done ? $"Updated {ok} program{(ok == 1 ? "" : "s")}." : $"Updated {ok} of {done}. The rest say why in the Status column.";
                Status = Headline;
            }
        });
    }

    public override void OnShown()
    {
        OnPropertyChanged(nameof(HasItems));
    }

    /// <summary>Dev aid: lists updates (read-only).</summary>
    public void DevRun(string? arg) => CheckCommand.Execute(null);
}
