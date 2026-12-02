using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FreeKeeper.App.ViewModels;

namespace FreeKeeper.App.Views;

public partial class RegistryView : UserControl
{
    public RegistryView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is RegistryViewModel old) old.Editor.RevealRequested -= OnReveal;
            if (e.NewValue is RegistryViewModel vm) vm.Editor.RevealRequested += OnReveal;
        };
    }

    RegEditorViewModel? Editor => (DataContext as RegistryViewModel)?.Editor;

    void OnReveal(RegKeyNode node) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => Reveal(node));

    /// <summary>Walks down the (virtualized) tree, creating rows as needed, and scrolls the key into view.</summary>
    void Reveal(RegKeyNode node)
    {
        var chain = new Stack<RegKeyNode>();
        for (var n = node; n != null; n = n.Parent) chain.Push(n);
        ItemsControl parent = KeyTree;
        TreeViewItem? item = null;
        foreach (var n in chain)
        {
            parent.ApplyTemplate();
            var presenter = FindChild<ItemsPresenter>(parent);
            presenter?.ApplyTemplate();
            parent.UpdateLayout();
            item = parent.ItemContainerGenerator.ContainerFromItem(n) as TreeViewItem;
            if (item == null && FindChild<VirtualizingStackPanel>(parent) is { } panel)
            {
                int index = parent.Items.IndexOf(n);
                if (index < 0) return;
                panel.BringIndexIntoViewPublic(index);
                parent.UpdateLayout();
                item = parent.ItemContainerGenerator.ContainerFromItem(n) as TreeViewItem;
            }
            if (item == null) return;
            if (n != node) item.IsExpanded = true;
            parent = item;
        }
        item?.BringIntoView();
    }

    static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (c is ItemsControl) continue; // don't descend into nested item containers
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Editor is { } ed && e.NewValue is RegKeyNode node) ed.SelectedKey = node;
    }

    /// <summary>Keeps the selected key visible when the editor jumps to it (address bar, search, "show in editor").</summary>
    void OnTreeItemSelected(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem item) item.BringIntoView();
    }

    void OnValueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Editor is { } ed && ed.ModifyCommand.CanExecute(null)) ed.ModifyCommand.Execute(null);
    }

    /// <summary>Drop-down command-bar buttons open their menu on a normal click.</summary>
    void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = PlacementMode.Bottom;
        menu.DataContext = b.DataContext;
        menu.IsOpen = true;
    }
}
