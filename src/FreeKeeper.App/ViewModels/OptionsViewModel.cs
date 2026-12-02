using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Cleaning;
using FreeKeeper.Core.Themes;
using FreeKeeper.Core.Util;
using Microsoft.Win32;

namespace FreeKeeper.App.ViewModels;

public sealed class ThemeCard : ObservableObject
{
    public required ThemeDef Def { get; init; }
    public string Id => Def.Id;
    public string Name => Def.Name;
    public string Note => Def.Note;
    public bool Light => Def.Light;
    /// <summary>bg, panel, accent, text — the four swatches.</summary>
    public Brush[] Swatches => new[] { "bg", "panel", "accent", "text" }.Select(k => (Brush)ThemeManager.SolidBrush(Def.Colors[k])).ToArray();

    bool _current;
    public bool IsCurrent { get => _current; set => Set(ref _current, value); }
}

public sealed class OptionsViewModel : PageViewModel, IDevRun
{
    public override string NavLabel => "Options";
    public override string Title => "Options";
    public override string Subtitle => "Make FreeKeeper yours. Themes change the look only — every button stays exactly where it is.";
    public override ImageSource Icon => Icons.Options;

    readonly CleanerViewModel _cleaner;

    public List<ThemeCard> ClassicThemes { get; }
    public List<ThemeCard> FunThemes { get; }
    public ICommand ApplyThemeCommand { get; }

    public bool ConfirmBeforeCleaning
    {
        get => !Settings.Current.SkipCleanConfirm;
        set { Settings.Current.SkipCleanConfirm = !value; Settings.Current.Save(); OnPropertyChanged(); }
    }

    // ---------- scheduled clean ----------
    public string[] Frequencies { get; } = ["Off", "Every day", "Every week", "Every month"];
    public string[] Days { get; } = Enum.GetNames<DayOfWeek>().Skip(1).Append("Sunday").ToArray();
    public int[] MonthDays { get; } = Enumerable.Range(1, 28).ToArray();
    public string[] Times { get; } = Enumerable.Range(0, 48).Select(i => $"{i / 2:00}:{(i % 2) * 30:00}").ToArray();

    string _freq = "Off", _day = "Sunday", _time = "03:00", _scheduleText = "Checking…";
    int _monthDay = 1;
    public string Frequency { get => _freq; set { if (Set(ref _freq, value)) { OnPropertyChanged(nameof(ShowDay)); OnPropertyChanged(nameof(ShowMonthDay)); OnPropertyChanged(nameof(ShowTime)); ScheduleDirty = true; } } }
    public string Day { get => _day; set { if (Set(ref _day, value)) ScheduleDirty = true; } }
    public int MonthDay { get => _monthDay; set { if (Set(ref _monthDay, value)) ScheduleDirty = true; } }
    public string Time { get => _time; set { if (Set(ref _time, value)) ScheduleDirty = true; } }
    public bool ShowDay => Frequency == "Every week";
    public bool ShowMonthDay => Frequency == "Every month";
    public bool ShowTime => Frequency != "Off";
    public string ScheduleText { get => _scheduleText; set => Set(ref _scheduleText, value); }
    bool _scheduleDirty;
    public bool ScheduleDirty { get => _scheduleDirty; set => Set(ref _scheduleDirty, value); }
    public ICommand SaveScheduleCommand { get; }
    public ICommand RunScheduleNowCommand { get; }

    // ---------- cookie keep-list ----------
    public ObservableCollection<string> CookieKeep { get; } = [];
    string _newDomain = "";
    public string NewDomain { get => _newDomain; set => Set(ref _newDomain, value); }
    string? _selectedDomain;
    public string? SelectedDomain { get => _selectedDomain; set => Set(ref _selectedDomain, value); }
    public ICommand AddDomainCommand { get; }
    public ICommand RemoveDomainCommand { get; }
    public ICommand PickDomainsCommand { get; }

    // ---------- community rules ----------
    public bool UseWinApp2
    {
        get => Settings.Current.UseWinApp2;
        set { Settings.Current.UseWinApp2 = value; Settings.Current.Save(); OnPropertyChanged(); _cleaner.RebuildRules(); }
    }
    string _winApp2Text = "";
    public string WinApp2Text { get => _winApp2Text; set => Set(ref _winApp2Text, value); }
    public bool WinApp2Installed => WinApp2.Installed;
    public ICommand DownloadWinApp2Command { get; }
    public ICommand ImportWinApp2Command { get; }
    public ICommand RemoveWinApp2Command { get; }

    public string AboutTitle => $"{AppInfo.Name} {AppInfo.Version}";
    public ICommand OpenSiteCommand { get; } = new RelayCommand(() => Shell.OpenUrl(AppInfo.Website));
    public ICommand OpenSourceCommand { get; } = new RelayCommand(() => Shell.OpenUrl(AppInfo.SourceUrl));

    public OptionsViewModel(CleanerViewModel cleaner)
    {
        _cleaner = cleaner;
        var cards = ThemeCatalog.All.Select(t => new ThemeCard { Def = t }).ToList();
        ClassicThemes = cards.Where(c => c.Def.Group != "fun").ToList();
        FunThemes = cards.Where(c => c.Def.Group == "fun").ToList();
        ApplyThemeCommand = new RelayCommand(p =>
        {
            if (p is not string id) return;
            ThemeManager.Apply(id);
            Settings.Current.Theme = id;
            Settings.Current.Save();
        });
        ThemeManager.Changed += Refresh;

        SaveScheduleCommand = new RelayCommand(SaveSchedule, () => ScheduleDirty && !IsBusy);
        RunScheduleNowCommand = new RelayCommand(() =>
        {
            var r = Shell.Run(Shell.SystemTool("schtasks.exe"), $"/Run /TN \"{CleanScheduler.TaskName}\"");
            Status = r.ExitCode == 0 ? "Scheduled clean started in the background." : "Task Scheduler couldn't start it.";
        }, () => !ScheduleDirty && Frequency != "Off" && !IsBusy);

        foreach (var d in Settings.Current.CookieKeep ?? []) CookieKeep.Add(d);
        AddDomainCommand = new RelayCommand(() => AddDomains([NewDomain]), () => NewDomain.Trim().Length > 0);
        RemoveDomainCommand = new RelayCommand(() => { CookieKeep.Remove(SelectedDomain!); SaveKeep(); }, () => SelectedDomain != null);
        PickDomainsCommand = new RelayCommand(PickDomains, () => !IsBusy);

        DownloadWinApp2Command = new RelayCommand(DownloadWinApp2, () => !IsBusy);
        ImportWinApp2Command = new RelayCommand(ImportWinApp2, () => !IsBusy);
        RemoveWinApp2Command = new RelayCommand(() =>
        {
            if (!Dialogs.Confirm("Remove the community rules from the Cleaner?", "Remove", "Cancel")) return;
            WinApp2.Remove();
            AfterWinApp2Change();
        }, () => !IsBusy && WinApp2.Installed);
        Refresh();
        DescribeWinApp2();
    }

    void Refresh()
    {
        foreach (var c in ClassicThemes.Concat(FunThemes)) c.IsCurrent = c.Id == ThemeManager.CurrentId;
        Status = $"Theme: {ThemeCatalog.Get(ThemeManager.CurrentId).Name}";
    }

    /// <summary>Dev aid: scrolls to the cleaning settings.</summary>
    public event Action? ScrollToEnd;
    public void DevRun(string? arg) => ScrollToEnd?.Invoke();

    public override void OnShown()
    {
        OnPropertyChanged(nameof(ConfirmBeforeCleaning));
        Refresh();
        LoadSchedule();
    }

    // ---------- schedule ----------

    void LoadSchedule() => Fire(async () =>
    {
        var s = await Task.Run(() => CleanScheduler.Get());
        _freq = s == null ? "Off" : s.Frequency switch { ScheduleFrequency.Daily => "Every day", ScheduleFrequency.Weekly => "Every week", _ => "Every month" };
        if (s != null)
        {
            _day = s.Day.ToString();
            _monthDay = s.DayOfMonth;
            _time = $"{s.Time.Hours:00}:{(s.Time.Minutes >= 30 ? 30 : 0):00}";
        }
        foreach (var p in new[] { nameof(Frequency), nameof(Day), nameof(MonthDay), nameof(Time), nameof(ShowDay), nameof(ShowMonthDay), nameof(ShowTime) }) OnPropertyChanged(p);
        ScheduleDirty = false;
        ScheduleText = s == null ? "No scheduled clean." : $"{s.Describe()} · next run {CleanScheduler.NextRun(s):ddd d MMM, HH:mm}";
    });

    void SaveSchedule() => Guard(async () =>
    {
        if (!Shell.IsAdmin) { Dialogs.Warn("Setting up a scheduled clean needs FreeKeeper to run as administrator."); return; }
        if (Frequency == "Off")
        {
            await Task.Run(CleanScheduler.Remove);
        }
        else
        {
            _cleaner.SaveSelection();
            var t = TimeSpan.Parse(Time);
            var freq = Frequency switch { "Every day" => ScheduleFrequency.Daily, "Every week" => ScheduleFrequency.Weekly, _ => ScheduleFrequency.Monthly };
            var s = new CleanSchedule(freq, Enum.Parse<DayOfWeek>(Day), MonthDay, t);
            var exe = Environment.ProcessPath!;
            await Task.Run(() => CleanScheduler.Set(s, exe));
        }
        LoadSchedule();
        Status = Frequency == "Off" ? "Scheduled clean turned off." : "Scheduled clean saved.";
    });

    // ---------- cookies ----------

    void AddDomains(IEnumerable<string> raw)
    {
        foreach (var r in raw)
            if (CookieCleaner.NormalizeDomain(r) is { } d && !CookieKeep.Contains(d)) CookieKeep.Add(d);
        var sorted = CookieKeep.Order().ToList();
        CookieKeep.Clear();
        foreach (var d in sorted) CookieKeep.Add(d);
        NewDomain = "";
        SaveKeep();
    }

    void SaveKeep()
    {
        Settings.Current.CookieKeep = [.. CookieKeep];
        Settings.Current.Save();
        CookieCleaner.KeepList = Settings.Current.CookieKeep;
    }

    void PickDomains() => Guard(async () =>
    {
        Status = "Reading cookie lists…";
        var (domains, locked) = await Task.Run(() =>
        {
            var all = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var busy = new List<string>();
            foreach (var (browser, dbs, store) in RuleCatalog.CookieDatabases())
            {
                var found = dbs.SelectMany(Core.Cleaning.PathExpander.Expand).Where(File.Exists).ToList();
                if (found.Count == 0) continue;
                var d = CookieCleaner.Domains(found, store);
                if (d.Count == 0) busy.Add(browser);
                foreach (var kv in d) all[kv.Key] = all.GetValueOrDefault(kv.Key) + kv.Value;
            }
            return (all, busy);
        });
        Status = "";
        if (domains.Count == 0)
        {
            Dialogs.Info(locked.Count > 0 ? $"Close {string.Join(" and ", locked)} first — browsers lock their cookie list while they're open." : "No cookies found.");
            return;
        }
        var items = domains.Where(kv => !CookieKeep.Contains(kv.Key)).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key)
            .Select(kv => (kv.Key, $"{kv.Key}   ({kv.Value} cookie{(kv.Value == 1 ? "" : "s")})"));
        var note = locked.Count > 0 ? $"\n(Close {string.Join(" and ", locked)} to see its cookies too.)" : "";
        var picked = RegDialogs.PickMany("Cookies to keep", "Tick the sites you want to stay signed in to. Sites with the most cookies are at the top." + note, items);
        if (picked != null) AddDomains(picked);
    });

    // ---------- community rules ----------

    void DescribeWinApp2()
    {
        if (!WinApp2.Installed) WinApp2Text = "Not added. Community rules cover thousands of extra programs (the winapp2.ini format CCleaner uses).";
        else
        {
            var rules = WinApp2.Load();
            int found = rules.Count(r => r.IsDetected());
            WinApp2Text = $"{rules.Count:N0} rules, {found:N0} for programs on this PC · updated {File.GetLastWriteTime(WinApp2.FilePath):d MMM yyyy}. They show up unticked in the Cleaner's Applications tab.";
        }
        OnPropertyChanged(nameof(WinApp2Installed));
    }

    void AfterWinApp2Change()
    {
        DescribeWinApp2();
        _cleaner.RebuildRules();
    }

    void DownloadWinApp2() => Guard(async () =>
    {
        if (!Dialogs.Confirm($"Download the latest community rules?\n\nFreeKeeper fetches winapp2.ini once from GitHub ({new Uri(WinApp2.DownloadUrl).Host}). Rules start unticked, " +
                             "registry parts are ignored and FreeKeeper never lets a rule sweep a whole system or profile folder.", "Download", "Cancel")) return;
        Status = "Downloading winapp2.ini…";
        var n = await WinApp2.DownloadAsync(CancellationToken.None);
        AfterWinApp2Change();
        Status = $"Community rules added: {n:N0}.";
    });

    void ImportWinApp2()
    {
        var dlg = new OpenFileDialog { Title = "Choose a winapp2.ini", Filter = "winapp2.ini|*.ini|All files|*.*" };
        if (dlg.ShowDialog() != true) return;
        Guard(async () =>
        {
            var text = await File.ReadAllTextAsync(dlg.FileName);
            var n = await Task.Run(() => WinApp2.Import(text));
            AfterWinApp2Change();
            Status = $"Community rules added: {n:N0}.";
        });
    }
}
