using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.App.Windows;
using FreeKeeper.Core.Programs;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class ProgramItem : ObservableObject
{
    public InstalledProgram Program { get; }
    public string Name => Program.Name;
    public string Publisher => Program.Publisher;
    public string Version => Program.Version;
    public DateTime Installed => Program.InstallDate ?? DateTime.MinValue;
    public string InstalledText => Program.InstallDate?.ToString("dd/MM/yyyy") ?? "";
    public long Size => Program.SizeBytes;
    public string SizeText => Program.SizeBytes > 0 ? Format.Bytes(Program.SizeBytes) : "";
    public string Source => Program.Source;

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    public ProgramItem(InstalledProgram p)
    {
        Program = p;
        IconLoader.Request(p.IsStore ? null : p.IconSource, img => Icon = img);
    }
}

public sealed class ProgramsViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Programs";
    public override string Title => "Programs";
    public override string Subtitle => "Everything installed on this PC. Uninstalling also offers to sweep up what the program leaves behind.";
    public override ImageSource Icon => Icons.Programs;

    public ObservableCollection<ProgramItem> Items { get; } = [];
    public ICollectionView View { get; }

    string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }

    ProgramItem? _selected;
    public ProgramItem? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand UninstallCommand { get; }
    public ICommand QuietUninstallCommand { get; }
    public ICommand ModifyCommand { get; }
    public ICommand RemoveEntryCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand RefreshCommand { get; }

    bool _loaded;

    public InstallMonitorViewModel Monitor { get; }

    int _tab;
    public int Tab { get => _tab; set { if (Set(ref _tab, value) && value == 1) Monitor.Load(); } }

    public ProgramsViewModel()
    {
        Monitor = new InstallMonitorViewModel(this);
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => _search.Length == 0 || o is ProgramItem p &&
            (p.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) || p.Publisher.Contains(_search, StringComparison.OrdinalIgnoreCase));
        View.SortDescriptions.Add(new SortDescription(nameof(ProgramItem.Name), ListSortDirection.Ascending));

        UninstallCommand = new RelayCommand(() => Uninstall(false), () => Selected != null && !IsBusy);
        QuietUninstallCommand = new RelayCommand(() => Uninstall(true), () => Selected?.Program.HasQuietUninstall == true && !IsBusy);
        ModifyCommand = new RelayCommand(Modify, () => Selected?.Program.CanModify == true && !IsBusy);
        RemoveEntryCommand = new RelayCommand(RemoveEntry, () => Selected is { Program.IsStore: false } && !IsBusy);
        OpenLocationCommand = new RelayCommand(OpenLocation, () => Selected?.Program.InstallLocation is { Length: > 0 } l && Directory.Exists(l));
        RefreshCommand = new RelayCommand(Load, () => !IsBusy);
    }

    public override void OnShown()
    {
        if (!_loaded) Load();
        if (Tab == 1 && !Monitor.IsBusy) Monitor.Load();
    }

    void Load() => Guard(async () =>
    {
        _loaded = true;
        Status = "Reading installed programs…";
        var win32 = await Task.Run(ProgramInventory.LoadWin32);
        Items.Clear();
        foreach (var p in win32) Items.Add(new ProgramItem(p));
        UpdateStatus("Loading Store apps…");

        var store = await Task.Run(ProgramInventory.LoadStore);
        foreach (var p in store) Items.Add(new ProgramItem(p));
        UpdateStatus();
    });

    void UpdateStatus(string? extra = null)
    {
        var total = Items.Sum(i => i.Size);
        Status = $"{Items.Count} programs · {Format.Bytes(total)} reported size" + (extra != null ? " · " + extra : "");
    }

    void Uninstall(bool quiet)
    {
        if (Selected is not { } item) return;
        var p = item.Program;
        if (!Dialogs.Confirm($"Uninstall {p.Name}?\n\n{(p.IsStore ? "This Store app will be removed for your account." : "Its own uninstaller will run, then FreeKeeper will look for leftovers.")}",
                "Uninstall", "Cancel")) return;

        Guard(async () =>
        {
            var proc = ProgramInventory.StartUninstall(p, quiet);
            if (p.IsStore)
            {
                Status = $"Removing {p.Name}…";
                if (proc != null) await proc.WaitForExitAsync();
                Items.Remove(item);
                FreeKeeper.Core.History.ActionLog.Add("Programs", $"Uninstalled Store app {p.Name}");
                UpdateStatus();
                return;
            }

            var all = Items.Select(i => i.Program).ToList();
            var win = new UninstallWindow(p, all, proc) { Owner = Application.Current.MainWindow };
            win.ShowDialog();
            if (!ProgramInventory.EntryExists(p)) Items.Remove(item);
            UpdateStatus();
        });
    }

    void Modify()
    {
        if (Selected is not { } item) return;
        Fire(() => { ProgramInventory.StartModify(item.Program); return Task.CompletedTask; });
    }

    void RemoveEntry()
    {
        if (Selected is not { } item) return;
        if (!Dialogs.Confirm($"Remove {item.Name} from this list without running its uninstaller?\n\nOnly do this if the program is already gone. A registry backup is saved first and can be restored from History.",
                "Remove entry", "Cancel", kind: DialogKind.Warning)) return;
        Fire(async () =>
        {
            await Task.Run(() => ProgramInventory.RemoveEntry(item.Program));
            Items.Remove(item);
            UpdateStatus();
        });
    }

    public void DevRun(string? arg)
    {
        if (arg == "monitor") Tab = 1;
    }

    void OpenLocation()
    {
        if (Selected?.Program.InstallLocation is { } l) Shell.OpenInExplorer(l);
    }
}
