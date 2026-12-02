using System.Windows.Controls;
using System.Windows.Input;
using FreeKeeper.App.ViewModels;

namespace FreeKeeper.App.Views;

public partial class DiskView : UserControl
{
    public DiskView() => InitializeComponent();

    void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DiskViewModel vm && vm.OpenSelectedCommand.CanExecute(null)) vm.OpenSelectedCommand.Execute(null);
    }
}
