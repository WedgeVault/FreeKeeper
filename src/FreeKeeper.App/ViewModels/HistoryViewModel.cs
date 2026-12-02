using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Startup;

namespace FreeKeeper.App.ViewModels;

public sealed class HistoryRow
{
    public required HistoryEntry Entry { get; init; }
    public string When => Entry.When.ToString("ddd dd/MM/yyyy  HH:mm");
    public string Module => Entry.Module;
    public string Description => Entry.Description;
    public bool CanRestore => Entry.BackupFile != null && File.Exists(Entry.BackupFile);
    public string RestoreText => CanRestore ? "Backup saved" : "";
}

public sealed class HistoryViewModel : PageViewModel
{
    public override string NavLabel => "History";
    public override string Title => "History";
    public override string Subtitle => "Everything FreeKeeper has changed on this PC. Anything with a backup can be put back.";
    public override ImageSource Icon => Icons.History;

    public ObservableCollection<HistoryRow> Items { get; } = [];

    HistoryRow? _selected;
    public HistoryRow? Selected { get => _selected; set => Set(ref _selected, value); }

    public ICommand RestoreCommand { get; }
    public ICommand OpenBackupsCommand { get; }

    bool _dirty = true;

    public HistoryViewModel()
    {
        ActionLog.Changed += () => _dirty = true;
        RestoreCommand = new RelayCommand(Restore, () => Selected?.CanRestore == true);
        OpenBackupsCommand = new RelayCommand(() =>
        {
            Directory.CreateDirectory(ActionLog.BackupDir);
            Process.Start("explorer.exe", $"\"{ActionLog.BackupDir}\"");
        });
    }

    public override void OnShown()
    {
        if (!_dirty) return;
        _dirty = false;
        Items.Clear();
        foreach (var e in ActionLog.Load()) Items.Add(new HistoryRow { Entry = e });
        Status = Items.Count == 0 ? "Nothing changed yet." : $"{Items.Count} actions recorded";
    }

    void Restore()
    {
        if (Selected is not { } row || row.Entry.BackupFile is not { } file) return;
        if (!Dialogs.Confirm($"Put this back?\n\n{row.Description}", "Restore", "Cancel")) return;
        Fire(async () =>
        {
            var hint = row.Entry.RestoreHint;
            bool ok = hint != null && hint.StartsWith("file|")
                ? await Task.Run(() => FreeKeeper.Core.Privacy.HostsFile.Restore(file, hint[5..]))
                : hint != null && hint.StartsWith("service|")
                ? await Task.Run(() => FreeKeeper.Core.Services.ServiceManager.RestoreFromHint(hint))
                : file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && hint != null
                    ? await Task.Run(() => StartupManager.RestoreTask(file, hint))
                    : await Task.Run(() => RegBackup.Import(file));
            if (ok)
            {
                ActionLog.Add("History", $"Restored: {row.Description}");
                Dialogs.Info("Restored.");
                OnShown();
            }
            else Dialogs.Error("Windows couldn't restore that backup.");
        });
    }
}
