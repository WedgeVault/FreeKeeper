using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Services;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class ServiceRow : ObservableObject
{
    public ServiceInfo Info { get; }
    public ServiceRow(ServiceInfo info) { Info = info; }

    public string DisplayName => Info.DisplayName;
    public string Name => Info.Name;
    public string State => Info.State;
    public bool IsRunning => Info.IsRunning;
    public string StartText => ServiceManager.Describe(Info.Start) + (Info.TriggerStart && Info.Start is ServiceStart.Manual or ServiceStart.Automatic or ServiceStart.AutomaticDelayed ? " (trigger)" : "");
    public int StartOrder => (int)Info.Start;
    public string Company => Info.Company;
    public string Description => Info.Description;
    public string AdviceLevel => Info.Advice.LevelText;
    public int AdviceOrder => Info.Advice.Level switch { FreeKeeper.Core.Services.AdviceLevel.Safe => 0, FreeKeeper.Core.Services.AdviceLevel.Optional => 1, FreeKeeper.Core.Services.AdviceLevel.None => 2, FreeKeeper.Core.Services.AdviceLevel.Keep => 3, _ => 4 };
    public string AdviceText => Info.Advice.Text;
    public string Binary => Info.Binary ?? Info.ImagePath;
    public bool IsSafe => Info.Advice.Level == FreeKeeper.Core.Services.AdviceLevel.Safe;
    public bool IsEssential => Info.Advice.Level == FreeKeeper.Core.Services.AdviceLevel.Essential;

    public void Changed()
    {
        foreach (var p in new[] { nameof(State), nameof(IsRunning), nameof(StartText), nameof(StartOrder) }) OnPropertyChanged(p);
    }
}

public sealed class ServicesViewModel : PageViewModel
{
    public override string NavLabel => "Services";
    public override string Title => "Services";
    public override string Subtitle => "Background parts of Windows and your programs. The Advice column says what's safe to turn off; FreeKeeper won't touch the essential ones.";
    public override ImageSource Icon => Icons.Services;

    public ObservableCollection<ServiceRow> Items { get; } = [];
    public ICollectionView View { get; }

    public string[] Filters { get; } = ["All services", "Running", "Automatic", "Disabled", "Safe to disable"];
    string _filter = "All services";
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) View.Refresh(); } }

    bool _hideMicrosoft;
    public bool HideMicrosoft { get => _hideMicrosoft; set { if (Set(ref _hideMicrosoft, value)) View.Refresh(); } }

    string _search = "";
    public string Search { get => _search; set { if (Set(ref _search, value)) View.Refresh(); } }

    ServiceRow? _selected;
    public ServiceRow? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RestartCommand { get; }
    public ICommand StartTypeCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand CopyNameCommand { get; }
    public ICommand RefreshCommand { get; }

    bool _loaded;

    public ServicesViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = Matches;
        View.SortDescriptions.Add(new SortDescription(nameof(ServiceRow.DisplayName), ListSortDirection.Ascending));

        StartCommand = new RelayCommand(() => Control("start"), () => Selected is { IsRunning: false } && !IsBusy);
        StopCommand = new RelayCommand(() => Control("stop"), () => Selected is { IsRunning: true } && !IsBusy);
        RestartCommand = new RelayCommand(() => Control("restart"), () => Selected is { IsRunning: true } && !IsBusy);
        StartTypeCommand = new RelayCommand(p => SetStart(p as string), _ => Selected != null && !IsBusy);
        OpenLocationCommand = new RelayCommand(() => { if (Selected?.Info.Binary is { } f) Shell.OpenInExplorer(f); },
            () => Selected?.Info.Binary is { } f && File.Exists(f));
        CopyNameCommand = new RelayCommand(() => { if (Selected != null) System.Windows.Clipboard.SetText(Selected.Name); }, () => Selected != null);
        RefreshCommand = new RelayCommand(Load, () => !IsBusy);
    }

    bool Matches(object o)
    {
        if (o is not ServiceRow r) return false;
        if (_hideMicrosoft && r.Info.IsMicrosoft) return false;
        var ok = _filter switch
        {
            "Running" => r.IsRunning,
            "Automatic" => r.Info.Start is ServiceStart.Automatic or ServiceStart.AutomaticDelayed,
            "Disabled" => r.Info.Start == ServiceStart.Disabled,
            "Safe to disable" => r.IsSafe,
            _ => true,
        };
        if (!ok) return false;
        if (_search.Length == 0) return true;
        return r.DisplayName.Contains(_search, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
               r.Company.Contains(_search, StringComparison.OrdinalIgnoreCase) || r.Description.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    public override void OnShown()
    {
        if (!_loaded) Load();
    }

    void Load() => Guard(async () =>
    {
        _loaded = true;
        Status = "Reading services…";
        var list = await Task.Run(ServiceManager.LoadAll);
        var keep = Selected?.Name;
        Items.Clear();
        foreach (var s in list) Items.Add(new ServiceRow(s));
        Selected = Items.FirstOrDefault(i => i.Name == keep);
        UpdateStatus();
    });

    void UpdateStatus()
    {
        int running = Items.Count(i => i.IsRunning);
        int disabled = Items.Count(i => i.Info.Start == ServiceStart.Disabled);
        int third = Items.Count(i => !i.Info.IsMicrosoft);
        Status = $"{Items.Count} services · {running} running · {disabled} disabled · {third} not from Microsoft";
    }

    void Control(string what)
    {
        if (Selected is not { } row) return;
        if (what != "start" && row.IsEssential)
        {
            Dialogs.Warn($"FreeKeeper won't stop \"{row.DisplayName}\".\n\n{row.AdviceText}");
            return;
        }
        if (what == "stop" && row.Info.Advice.Level == FreeKeeper.Core.Services.AdviceLevel.Keep &&
            !Dialogs.Confirm($"Stop \"{row.DisplayName}\"?\n\n{row.AdviceText}\n\nIt starts again next time Windows (or something that needs it) starts it.", "Stop", "Cancel", kind: DialogKind.Warning))
            return;
        Guard(async () =>
        {
            Status = what switch { "start" => "Starting", "stop" => "Stopping", _ => "Restarting" } + $" {row.DisplayName}…";
            try
            {
                await Task.Run(() =>
                {
                    if (what == "start") ServiceManager.Start(row.Info);
                    else if (what == "stop") ServiceManager.Stop(row.Info);
                    else ServiceManager.Restart(row.Info);
                });
            }
            finally
            {
                await Task.Run(() => ServiceManager.Refresh(row.Info));
                row.Changed();
                UpdateStatus();
            }
        });
    }

    void SetStart(string? which)
    {
        if (Selected is not { } row || !Enum.TryParse<ServiceStart>(which, out var start)) return;
        if (start == row.Info.Start) return;
        if (start is ServiceStart.Disabled or ServiceStart.Manual && row.IsEssential)
        {
            Dialogs.Warn($"FreeKeeper won't change \"{row.DisplayName}\" to {ServiceManager.Describe(start)}.\n\n{row.AdviceText}");
            return;
        }
        if (start == ServiceStart.Disabled)
        {
            var advice = row.AdviceText.Length > 0 ? row.AdviceText + "\n\n" : row.Info.IsMicrosoft ? "This is a Windows service FreeKeeper has no advice for. Only disable it if you know what it does.\n\n" : "";
            if (!Dialogs.Confirm($"Disable \"{row.DisplayName}\"?\n\n{advice}The old setting is saved, so you can switch it back here or from History.",
                    "Disable", "Cancel", kind: row.IsSafe ? DialogKind.Question : DialogKind.Warning))
                return;
        }
        Guard(async () =>
        {
            await Task.Run(() => ServiceManager.SetStartType(row.Info, start));
            if (start == ServiceStart.Disabled && row.IsRunning &&
                Dialogs.Confirm($"\"{row.DisplayName}\" is disabled but still running. Stop it now too?", "Stop now", "Leave it running"))
            {
                try { await Task.Run(() => ServiceManager.Stop(row.Info)); }
                catch (Exception ex) { Dialogs.Error(ex.Message); }
            }
            await Task.Run(() => ServiceManager.Refresh(row.Info));
            row.Changed();
            UpdateStatus();
        });
    }
}
