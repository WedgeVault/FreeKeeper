using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Startup;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class StartupItem : ObservableObject
{
    public StartupEntry Entry { get; }
    public string Name => Entry.Name;
    public string Publisher => Entry.Publisher;
    public string Command => Entry.Command;
    public string Location => Entry.Location;
    public string Trigger => Entry.Trigger;
    public string Kind => Entry.Kind switch { StartupKind.Task => "Scheduled task", StartupKind.Folder => "Startup folder", _ => "Registry" };

    public bool Enabled => Entry.Enabled;
    public string EnabledText => Entry.Enabled ? "Yes" : "No";
    public void Refresh() { OnPropertyChanged(nameof(Enabled)); OnPropertyChanged(nameof(EnabledText)); }

    ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    public StartupItem(StartupEntry e)
    {
        Entry = e;
        IconLoader.Request(e.FilePath, img => Icon = img);
    }
}

public sealed class StartupViewModel : PageViewModel
{
    public override string NavLabel => "Startup";
    public override string Title => "Startup";
    public override string Subtitle => "Programs that start with Windows. Disabling is harmless and works the same as Task Manager — you can switch it back any time.";
    public override ImageSource Icon => Icons.Startup;

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ICollectionView View { get; }

    public string[] Filters { get; } = ["Everything", "Windows startup", "Scheduled tasks"];
    string _filter = "Everything";
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) View.Refresh(); } }

    public bool ShowMicrosoftTasks
    {
        get => Settings.Current.ShowMicrosoftTasks;
        set { Settings.Current.ShowMicrosoftTasks = value; Settings.Current.Save(); OnPropertyChanged(); Load(); }
    }

    StartupItem? _selected;
    public StartupItem? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand EnableCommand { get; }
    public ICommand DisableCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand RefreshCommand { get; }

    bool _loaded;

    public StartupViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is StartupItem s && (_filter == "Everything" ||
                                                  (_filter == "Scheduled tasks") == (s.Entry.Kind == StartupKind.Task));
        View.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Enabled), ListSortDirection.Descending));
        View.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Name), ListSortDirection.Ascending));

        EnableCommand = new RelayCommand(() => Toggle(true), () => Selected is { Enabled: false } && !IsBusy);
        DisableCommand = new RelayCommand(() => Toggle(false), () => Selected is { Enabled: true } && !IsBusy);
        DeleteCommand = new RelayCommand(Delete, () => Selected != null && !IsBusy);
        OpenLocationCommand = new RelayCommand(() => { if (Selected?.Entry.FilePath is { } f) Shell.OpenInExplorer(f); },
            () => Selected?.Entry.FilePath != null);
        RefreshCommand = new RelayCommand(Load, () => !IsBusy);
    }

    public override void OnShown()
    {
        if (!_loaded) Load();
    }

    void Load() => Guard(async () =>
    {
        _loaded = true;
        Status = "Reading startup items…";
        var entries = await Task.Run(() => StartupManager.LoadAll(Settings.Current.ShowMicrosoftTasks));
        Items.Clear();
        foreach (var e in entries) Items.Add(new StartupItem(e));
        UpdateStatus();
    });

    void UpdateStatus()
    {
        int on = Items.Count(i => i.Enabled);
        Status = $"{Items.Count} items · {on} enabled · {Items.Count - on} disabled";
    }

    void Toggle(bool enable)
    {
        if (Selected is not { } item) return;
        Fire(async () =>
        {
            await Task.Run(() => StartupManager.SetEnabled(item.Entry, enable));
            item.Refresh();
            View.Refresh();
            Selected = item;
            UpdateStatus();
        });
    }

    void Delete()
    {
        if (Selected is not { } item) return;
        var how = item.Entry.Kind switch
        {
            StartupKind.Task => "The task is saved to a backup first, so it can be restored from History.",
            StartupKind.Folder => "The shortcut goes to the Recycle Bin.",
            _ => "The Run key is backed up first, so it can be restored from History.",
        };
        if (!Dialogs.Confirm($"Delete the startup item \"{item.Name}\"?\n\nDisabling is usually enough. {how}", "Delete", "Cancel", kind: DialogKind.Warning)) return;
        Fire(async () =>
        {
            await Task.Run(() => StartupManager.Delete(item.Entry));
            Items.Remove(item);
            UpdateStatus();
        });
    }
}
