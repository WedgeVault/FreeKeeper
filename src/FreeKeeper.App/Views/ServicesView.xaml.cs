using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FreeKeeper.App.Views;

public partial class ServicesView : UserControl
{
    public ServicesView() => InitializeComponent();

    /// <summary>The "Startup type ▾" button drops its menu down on a normal click.</summary>
    void OnStartTypeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = PlacementMode.Bottom;
        menu.DataContext = DataContext;
        menu.IsOpen = true;
    }
}
