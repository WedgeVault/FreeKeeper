using System.ComponentModel;
using System.Windows;
using FreeKeeper.App.ViewModels;
using FreeKeeper.App.Views;

namespace FreeKeeper.App;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm;
    readonly Dictionary<PageViewModel, FrameworkElement> _views = new();

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        vm.PropertyChanged += OnVmChanged;
        ShowPage(vm.Current);
        Loaded += (_, _) => vm.Start();
        Closing += (_, _) => vm.Cleaner.SaveSelection();
        StateChanged += (_, _) =>
        {
            // Pause live views while minimized; resume on restore.
            if (WindowState == WindowState.Minimized) _vm.Current.OnHidden();
            else _vm.Current.OnShown();
        };
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Current)) ShowPage(_vm.Current);
    }

    /// <summary>Views are created once and kept, so switching pages is instant and keeps scroll/column state.</summary>
    void ShowPage(PageViewModel page)
    {
        if (!_views.TryGetValue(page, out var view))
        {
            view = page switch
            {
                HomeViewModel => new HomeView(),
                CleanerViewModel => new CleanerView(),
                RegistryViewModel => new RegistryView(),
                ProgramsViewModel => new ProgramsView(),
                UpdatesViewModel => new UpdatesView(),
                PrivacyViewModel => new PrivacyView(),
                SlopSwatterViewModel => new SlopSwatterView(),
                StartupViewModel => new StartupView(),
                ServicesViewModel => new ServicesView(),
                DiskViewModel => new DiskView(),
                DuplicatesViewModel => new DuplicatesView(),
                ProcessesViewModel => new ProcessesView(),
                BlockerViewModel => new BlockerView(),
                HistoryViewModel => new HistoryView(),
                OptionsViewModel => new OptionsView(),
                _ => throw new NotSupportedException(),
            };
            view.DataContext = page;
            _views[page] = view;
        }
        PageHost.Content = view;
    }
}
