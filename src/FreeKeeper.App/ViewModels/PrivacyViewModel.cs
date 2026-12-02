using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Privacy;
using FreeKeeper.Core.Processes;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.App.ViewModels;

public sealed class TweakRow : ObservableObject
{
    public PrivacyTweak Tweak { get; }
    readonly Action _changed;
    public TweakRow(PrivacyTweak t, Action changed) { Tweak = t; _changed = changed; Reload(); }

    public string Group => Tweak.Group;
    public string Name => Tweak.Name;
    public string Description => Tweak.Description;
    /// <summary>The exact registry values, one per line — shown under each switch.</summary>
    public string SettingsText => string.Join("\n", Tweak.Settings.Select(s => s.Display));
    public bool NeedsAdmin => Tweak.NeedsAdmin;
    public bool NeedsRestart => Tweak.NeedsRestart;
    public bool Recommended => Tweak.Recommended;

    TweakState _state;
    public TweakState State { get => _state; private set { if (Set(ref _state, value)) { OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(IsPending)); } } }
    public string StateText => IsPending ? (_want ? "Will turn on" : "Will turn off") : State switch { TweakState.On => "On", TweakState.Partly => "Partly on", _ => "Off" };

    bool _want;
    /// <summary>The switch. Differs from State until "Apply changes" is pressed.</summary>
    public bool Want
    {
        get => _want;
        set { if (Set(ref _want, value)) { OnPropertyChanged(nameof(IsPending)); OnPropertyChanged(nameof(StateText)); _changed(); } }
    }

    public bool IsPending => _want != (State == TweakState.On);

    public void Reload()
    {
        State = PrivacyTweaks.State(Tweak);
        _want = State == TweakState.On;
        OnPropertyChanged(nameof(Want));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(StateText));
    }
}

public sealed class HostsRow : ObservableObject
{
    public HostsEntry Entry { get; }
    readonly Action _changed;
    public HostsRow(HostsEntry e, Action changed) { Entry = e; _changed = changed; }

    public bool Enabled { get => Entry.Enabled; set { if (Entry.Enabled == value) return; Entry.Enabled = value; OnPropertyChanged(); _changed(); } }
    public string Address => Entry.Address;
    public string Hosts => Entry.Hosts;
    public string Comment => Entry.Comment;
    public string Kind => Entry.Address is "0.0.0.0" or "127.0.0.1" or "::" or "::1"
        ? (Entry.Hosts.Split(' ').All(h => h is "localhost" or "localhost.localdomain") ? "This PC" : "Blocked")
        : "Redirected";

    public void Changed()
    {
        foreach (var p in new[] { nameof(Enabled), nameof(Address), nameof(Hosts), nameof(Comment), nameof(Kind) }) OnPropertyChanged(p);
    }
}

public sealed class PrivacyViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Privacy";
    public override string Title => "Privacy";
    public override string Subtitle => "Switch off Windows' tracking, ads and suggestions, and block sites with the hosts file. Every switch shows exactly what it changes and can be put back.";
    public override ImageSource Icon => Icons.Privacy;

    int _tab;
    public int Tab { get => _tab; set { if (Set(ref _tab, value) && value == 1 && _hosts == null) LoadHosts(); } }

    // ---------- Windows switches ----------
    public ObservableCollection<TweakRow> Tweaks { get; } = [];
    public ICollectionView TweakView { get; }
    public string TweakSummary => $"{Tweaks.Count(t => t.State == TweakState.On)} of {Tweaks.Count} switched on" +
                                  (Pending > 0 ? $" · {Pending} change{(Pending == 1 ? "" : "s")} waiting — press Apply" : "");
    int Pending => Tweaks.Count(t => t.IsPending);

    public ICommand ApplyCommand { get; }
    public ICommand RecommendedCommand { get; }
    public ICommand UndoPendingCommand { get; }
    public ICommand AllOffCommand { get; }

    // ---------- hosts ----------
    HostsFile? _hosts;
    public ObservableCollection<HostsRow> HostEntries { get; } = [];
    HostsRow? _selectedHost;
    public HostsRow? SelectedHost { get => _selectedHost; set => Set(ref _selectedHost, value); }
    bool _hostsDirty;
    public bool HostsDirty { get => _hostsDirty; set { if (Set(ref _hostsDirty, value)) OnPropertyChanged(nameof(HostsSummary)); } }
    public string HostsSummary => _hosts == null ? "" :
        $"{HostEntries.Count(h => h.Enabled)} active entr{(HostEntries.Count(h => h.Enabled) == 1 ? "y" : "ies")}, {HostEntries.Count(h => !h.Enabled)} switched off" +
        (HostsDirty ? " · unsaved changes" : "");
    public bool HasBlockList => _hosts?.BlockListDomains.Count > 0;
    public string BlockListText => HasBlockList
        ? $"Blocklist on: {_hosts!.BlockListInfo} — {_hosts.BlockListDomains.Count:N0} domains blocked."
        : "No blocklist. Add one to block ads, trackers and malware sites for every program on this PC.";
    public string HostsPath => HostsFile.DefaultPath;

    public ICommand SaveHostsCommand { get; }
    public ICommand ReloadHostsCommand { get; }
    public ICommand AddHostCommand { get; }
    public ICommand BlockSiteCommand { get; }
    public ICommand EditHostCommand { get; }
    public ICommand DeleteHostCommand { get; }
    public ICommand AddBlockListCommand { get; }
    public ICommand BlockListFileCommand { get; }
    public ICommand RemoveBlockListCommand { get; }
    public ICommand OpenNotepadCommand { get; }

    public PrivacyViewModel()
    {
        foreach (var t in PrivacyTweaks.All) Tweaks.Add(new TweakRow(t, TweaksChanged));
        TweakView = new ListCollectionView(Tweaks);
        TweakView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TweakRow.Group)));

        ApplyCommand = new RelayCommand(ApplyTweaks, () => !IsBusy && Pending > 0);
        RecommendedCommand = new RelayCommand(() => { foreach (var t in Tweaks.Where(t => t.Recommended)) t.Want = true; }, () => !IsBusy);
        UndoPendingCommand = new RelayCommand(() => { foreach (var t in Tweaks) t.Reload(); TweaksChanged(); }, () => !IsBusy && Pending > 0);
        AllOffCommand = new RelayCommand(() => { foreach (var t in Tweaks) t.Want = false; }, () => !IsBusy);

        SaveHostsCommand = new RelayCommand(() => SaveHosts("edited entries"), () => !IsBusy && HostsDirty);
        ReloadHostsCommand = new RelayCommand(() =>
        {
            if (HostsDirty && !Dialogs.Confirm("Throw away your unsaved hosts changes?", "Throw away", "Keep editing")) return;
            LoadHosts();
        }, () => !IsBusy);
        AddHostCommand = new RelayCommand(AddHost, () => !IsBusy && _hosts != null);
        BlockSiteCommand = new RelayCommand(BlockSite, () => !IsBusy && _hosts != null);
        EditHostCommand = new RelayCommand(EditHost, () => !IsBusy && SelectedHost != null);
        DeleteHostCommand = new RelayCommand(DeleteHost, () => !IsBusy && SelectedHost != null);
        AddBlockListCommand = new RelayCommand(AddBlockList, () => !IsBusy && _hosts != null);
        BlockListFileCommand = new RelayCommand(BlockListFromFile, () => !IsBusy && _hosts != null);
        RemoveBlockListCommand = new RelayCommand(RemoveBlockList, () => !IsBusy && HasBlockList);
        OpenNotepadCommand = new RelayCommand(() => Process.Start(Shell.SystemTool("notepad.exe"), $"\"{HostsFile.DefaultPath}\""));
    }

    void TweaksChanged() => OnPropertyChanged(nameof(TweakSummary));

    public override void OnShown()
    {
        if (IsBusy) return;
        foreach (var t in Tweaks) if (!t.IsPending) t.Reload();
        TweaksChanged();
        Status = TweakSummary;
    }

    public void DevRun(string? arg)
    {
        if (arg == "hosts") Tab = 1;
        else if (arg == "recommended") RecommendedCommand.Execute(null); // only ticks the switches; nothing is applied
    }

    void ApplyTweaks() => Guard(async () =>
    {
        var on = Tweaks.Where(t => t.IsPending && t.Want).Select(t => t.Tweak).ToList();
        var off = Tweaks.Where(t => t.IsPending && !t.Want).Select(t => t.Tweak).ToList();
        if (!Shell.IsAdmin && on.Concat(off).Any(t => t.NeedsAdmin))
        {
            Dialogs.Warn("Some of these switches change settings for every user on the PC, which needs FreeKeeper to run as administrator. Restart FreeKeeper and say Yes to the Windows prompt.");
            return;
        }
        string? error = null;
        await Task.Run(() =>
        {
            try
            {
                if (on.Count > 0) PrivacyTweaks.Apply(on, true);
                if (off.Count > 0) PrivacyTweaks.Apply(off, false);
            }
            catch (Exception ex) { error = ex.Message; }
        });
        foreach (var t in Tweaks) t.Reload();
        TweaksChanged();
        Status = $"Privacy: {on.Count} switched on, {off.Count} switched off. Backup saved in History.";
        if (error != null) { Dialogs.Error(error); return; }

        if (on.Concat(off).Any(t => t.NeedsRestart) &&
            Dialogs.Confirm("Some changes show up after File Explorer restarts (your open folders will close).\n\nRestart Explorer now?", "Restart Explorer", "Later"))
            await ProcessTools.RestartExplorerAsync();
    });

    // ---------- hosts ----------

    void LoadHosts()
    {
        try
        {
            _hosts = HostsFile.Load();
            HostEntries.Clear();
            foreach (var e in _hosts.Entries) HostEntries.Add(new HostsRow(e, () => HostsDirty = true));
            HostsDirty = false;
            RefreshHosts();
        }
        catch (Exception ex) { Dialogs.Error("Couldn't read the hosts file.\n\n" + ex.Message); }
    }

    void RefreshHosts()
    {
        OnPropertyChanged(nameof(HostsSummary));
        OnPropertyChanged(nameof(HasBlockList));
        OnPropertyChanged(nameof(BlockListText));
        Status = HostsSummary;
    }

    bool CanWriteHosts()
    {
        if (Shell.IsAdmin) return true;
        Dialogs.Warn("Changing the hosts file needs FreeKeeper to run as administrator. Restart FreeKeeper and say Yes to the Windows prompt.");
        return false;
    }

    void SaveHosts(string what) => Guard(async () =>
    {
        if (_hosts == null || !CanWriteHosts()) return;
        await Task.Run(() => _hosts.Save(what));
        HostsDirty = false;
        RefreshHosts();
        Status = "Hosts file saved (old copy in History). DNS cache cleared.";
    });

    void AddHost()
    {
        var text = RegDialogs.Prompt("Add hosts entry", "Address and name, e.g.  192.168.1.20  nas.home   (or just a name to block it)", "");
        if (text == null || _hosts == null) return;
        var e = ParseUserEntry(text);
        if (e == null) { Dialogs.Warn("That isn't a valid entry. Use an IP address followed by one or more names."); return; }
        AddEntry(e);
    }

    void BlockSite()
    {
        var text = RegDialogs.Prompt("Block a website", "Website to block on this PC (e.g. ads.example.com or https://example.com):", "");
        if (text == null || _hosts == null) return;
        var host = Core.Cleaning.CookieCleaner.NormalizeDomain(text);
        if (host == null) { Dialogs.Warn("That doesn't look like a website address."); return; }
        var names = host.StartsWith("www.") ? host : $"{host} www.{host}";
        AddEntry(new HostsEntry { Address = "0.0.0.0", Hosts = names, Comment = "blocked with FreeKeeper" });
    }

    static HostsEntry? ParseUserEntry(string text)
    {
        var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && HostsFile.IsHostName(parts[0]) && parts[0].Contains('.'))
            return new HostsEntry { Address = "0.0.0.0", Hosts = parts[0].ToLowerInvariant(), Comment = "blocked with FreeKeeper" };
        return HostsFile.ParseEntry(text);
    }

    void AddEntry(HostsEntry e)
    {
        _hosts!.Lines.Add(new HostsLine { Entry = e });
        var row = new HostsRow(e, () => HostsDirty = true);
        HostEntries.Add(row);
        SelectedHost = row;
        HostsDirty = true;
    }

    void EditHost()
    {
        if (SelectedHost is not { } row) return;
        var current = $"{row.Address} {row.Hosts}" + (row.Comment.Length > 0 ? $" # {row.Comment}" : "");
        var text = RegDialogs.Prompt("Edit hosts entry", "Address, name(s) and an optional # comment:", current);
        if (text == null || text == current) return;
        var e = HostsFile.ParseEntry(text);
        if (e == null) { Dialogs.Warn("That isn't a valid entry."); return; }
        row.Entry.Address = e.Address;
        row.Entry.Hosts = e.Hosts;
        row.Entry.Comment = e.Comment;
        row.Changed();
        HostsDirty = true;
    }

    void DeleteHost()
    {
        if (SelectedHost is not { } row || _hosts == null) return;
        _hosts.Lines.RemoveAll(l => l.Entry == row.Entry);
        HostEntries.Remove(row);
        HostsDirty = true;
    }

    void AddBlockList()
    {
        if (_hosts == null || !CanWriteHosts()) return;
        var lists = HostsFile.KnownLists;
        var text = string.Join("\n\n", lists.Select(l => $"{l.Name}\n{l.Description}"));
        int pick = Dialogs.Show("Add a blocklist",
            $"Pick a list to download. FreeKeeper fetches it once now (it doesn't phone home later), puts it in its own marked section of the hosts file, and you can remove it in one click.\n\n{text}",
            DialogKind.Question, [.. lists.Select(l => l.Name), "Cancel"]);
        if (pick < 0 || pick >= lists.Length) return;
        var list = lists[pick];
        Guard(async () =>
        {
            Status = $"Downloading {list.Name}…";
            var domains = await HostsFile.DownloadAsync(list.Url, CancellationToken.None);
            ApplyBlockList($"{list.Name}, {DateTime.Now:d MMM yyyy}", domains);
            await Task.Run(() => _hosts.Save($"blocklist added ({list.Name}, {domains.Count:N0} domains)"));
            HostsDirty = false;
            RefreshHosts();
            Status = $"Blocklist added: {domains.Count:N0} domains blocked.";
        });
    }

    void BlockListFromFile()
    {
        if (_hosts == null || !CanWriteHosts()) return;
        var dlg = new OpenFileDialog { Title = "Choose a blocklist (hosts format or one domain per line)", Filter = "Blocklists|*.txt;hosts;*.hosts;*.*" };
        if (dlg.ShowDialog() != true) return;
        Guard(async () =>
        {
            var domains = await Task.Run(() => HostsFile.ParseBlockList(File.ReadAllText(dlg.FileName)));
            if (domains.Count == 0) { Dialogs.Warn("No domains found in that file."); return; }
            ApplyBlockList($"{Path.GetFileName(dlg.FileName)}, {DateTime.Now:d MMM yyyy}", domains);
            await Task.Run(() => _hosts.Save($"blocklist added from {Path.GetFileName(dlg.FileName)} ({domains.Count:N0} domains)"));
            HostsDirty = false;
            RefreshHosts();
        });
    }

    void ApplyBlockList(string info, List<string> domains)
    {
        // Don't block anything the user has already pointed somewhere on purpose.
        var own = HostEntries.Where(h => h.Kind == "Redirected").SelectMany(h => h.Hosts.Split(' ')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _hosts!.SetBlockList(info, domains.Where(d => !own.Contains(d)));
    }

    void RemoveBlockList()
    {
        if (_hosts == null || !CanWriteHosts()) return;
        if (!Dialogs.Confirm($"Remove the blocklist ({_hosts.BlockListDomains.Count:N0} domains)? Your own entries stay.", "Remove", "Cancel")) return;
        Guard(async () =>
        {
            _hosts.ClearBlockList();
            await Task.Run(() => _hosts.Save("blocklist removed"));
            HostsDirty = false;
            RefreshHosts();
        });
    }
}
