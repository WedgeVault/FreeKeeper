using System.Windows.Controls;
using FreeKeeper.App.ViewModels;

namespace FreeKeeper.App.Views;

public partial class OptionsView : UserControl
{
    public OptionsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is OptionsViewModel vm) vm.ScrollToEnd += () => Scroller.ScrollToEnd();
        };
    }
}
