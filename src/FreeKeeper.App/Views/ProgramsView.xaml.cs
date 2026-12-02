using System.Windows.Controls;
using System.Windows.Input;
using FreeKeeper.App.ViewModels;

namespace FreeKeeper.App.Views;

public partial class ProgramsView : UserControl
{
    public ProgramsView() => InitializeComponent();

    void Item_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ProgramsViewModel vm && vm.UninstallCommand.CanExecute(null)) vm.UninstallCommand.Execute(null);
    }
}
