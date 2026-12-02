using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace FreeKeeper.App.Services;

/// <summary>Click a GridView column header to sort by the property named in GridSort.Property.</summary>
public static class GridSort
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(GridSort), new PropertyMetadata(false, OnEnabledChanged));

    public static readonly DependencyProperty PropertyProperty = DependencyProperty.RegisterAttached(
        "Property", typeof(string), typeof(GridSort), new PropertyMetadata(null));

    /// <summary>Numbers (sizes, CPU) read best biggest-first on the first click.</summary>
    public static readonly DependencyProperty DescendingFirstProperty = DependencyProperty.RegisterAttached(
        "DescendingFirst", typeof(bool), typeof(GridSort), new PropertyMetadata(false));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);
    public static string? GetProperty(DependencyObject d) => (string?)d.GetValue(PropertyProperty);
    public static void SetProperty(DependencyObject d, string? v) => d.SetValue(PropertyProperty, v);
    public static bool GetDescendingFirst(DependencyObject d) => (bool)d.GetValue(DescendingFirstProperty);
    public static void SetDescendingFirst(DependencyObject d, bool v) => d.SetValue(DescendingFirstProperty, v);

    static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ListView lv && (bool)e.NewValue)
            lv.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnHeaderClick));
    }

    static void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } column }) return;
        var prop = GetProperty(column);
        if (prop == null || sender is not ListView lv || lv.ItemsSource == null) return;
        Apply(CollectionViewSource.GetDefaultView(lv.ItemsSource), prop, GetDescendingFirst(column));
    }

    public static void Apply(ICollectionView view, string prop, bool descendingFirst)
    {
        var dir = descendingFirst ? ListSortDirection.Descending : ListSortDirection.Ascending;
        if (view.SortDescriptions.Count > 0 && view.SortDescriptions[0].PropertyName == prop)
            dir = view.SortDescriptions[0].Direction == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;

        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(prop, dir));
            if (view is ListCollectionView { IsLiveSorting: true } lcv)
            {
                lcv.LiveSortingProperties.Clear();
                lcv.LiveSortingProperties.Add(prop);
            }
        }
    }
}
