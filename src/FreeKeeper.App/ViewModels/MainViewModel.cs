using System.Collections.ObjectModel;
using System.ComponentModel;
using FreeKeeper.Core.SystemInfo;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public HomeViewModel Home { get; }
    public CleanerViewModel Cleaner { get; }
    public RegistryViewModel Registry { get; }
    public ProgramsViewModel Programs { get; }
    public UpdatesViewModel Updates { get; }
    public PrivacyViewModel Privacy { get; }
    public SlopSwatterViewModel Swatter { get; }
    public StartupViewModel Startup { get; }
    public ServicesViewModel Services { get; }
    public DiskViewModel Disk { get; }
    public DuplicatesViewModel Duplicates { get; }
    public ProcessesViewModel Processes { get; }
    public BlockerViewModel Blocker { get; }
    public HistoryViewModel History { get; }
    public OptionsViewModel Options { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    public string AppTitle => "FreeKeeper";
    public string VersionText { get; } = $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)} · free, forever";
    public string SystemLine { get; }
    public string ElevationText { get; } = Shell.IsAdmin ? "Running as administrator" : "Limited mode — some actions need admin";

    PageViewModel _current;
    public PageViewModel Current
    {
        get => _current;
        set
        {
            if (value == null || value == _current) return;
            var old = _current;
            _current = value;
            old.PropertyChanged -= OnPagePropertyChanged;
            old.OnHidden();
            value.PropertyChanged += OnPagePropertyChanged;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            value.OnShown();
        }
    }

    public string StatusText => string.IsNullOrEmpty(_current.Status) ? "Ready" : _current.Status;

    public MainViewModel()
    {
        Home = new HomeViewModel(this);
        Cleaner = new CleanerViewModel();
        Registry = new RegistryViewModel();
        Programs = new ProgramsViewModel();
        Updates = new UpdatesViewModel();
        Privacy = new PrivacyViewModel();
        Swatter = new SlopSwatterViewModel();
        Startup = new StartupViewModel();
        Services = new ServicesViewModel();
        Disk = new DiskViewModel();
        Duplicates = new DuplicatesViewModel();
        Processes = new ProcessesViewModel();
        Blocker = new BlockerViewModel();
        History = new HistoryViewModel();
        Options = new OptionsViewModel(Cleaner);
        Processes.BlockListChanged = Blocker.MarkDirty;
        Pages = [Home, Cleaner, Registry, Programs, Updates, Startup, Services, Processes, Blocker, Swatter, Privacy, Disk, Duplicates, History, Options];

        var (ram, _) = SysInfo.Memory();
        var gpu = SysInfo.Gpu();
        SystemLine = $"{SysInfo.OsName()}  ·  {SysInfo.Cpu()}  ·  {ram / 1073741824.0:0.0} GB RAM" + (gpu.Length > 0 ? $"  ·  {gpu}" : "");

        _current = Home;
        Home.PropertyChanged += OnPagePropertyChanged;
    }

    public void Start() => _current.OnShown();

    void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageViewModel.Status)) OnPropertyChanged(nameof(StatusText));
    }
}
