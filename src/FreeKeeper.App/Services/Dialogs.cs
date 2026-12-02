using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FreeKeeper.App.Theme;

namespace FreeKeeper.App.Services;

public enum DialogKind { Info, Warning, Question, Error }

/// <summary>Windows 7 TaskDialog-style message boxes that match the rest of the app.</summary>
public static class Dialogs
{
    public static void Info(string message, string title = "FreeKeeper") => Show(title, message, DialogKind.Info, "OK");
    public static void Error(string message, string title = "FreeKeeper") => Show(title, message, DialogKind.Error, "OK");
    public static void Warn(string message, string title = "FreeKeeper") => Show(title, message, DialogKind.Warning, "OK");

    public static bool Confirm(string message, string yes = "OK", string no = "Cancel", string title = "FreeKeeper",
        DialogKind kind = DialogKind.Question) => Show(title, message, kind, yes, no) == 0;

    /// <summary>Shows a dialog; returns the index of the button pressed, or -1 if closed.</summary>
    public static int Show(string title, string message, DialogKind kind, params string[] buttons)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        int result = -1;

        var win = new Window
        {
            Title = title,
            Style = (Style)Application.Current!.FindResource("GlassWindow"),
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = owner is not { IsVisible: true },
            Icon = Icons.Logo,
            MaxWidth = 560,
        };
        if (owner is { IsVisible: true }) win.Owner = owner;

        var icon = kind switch
        {
            DialogKind.Warning => Icons.Warning,
            DialogKind.Error => Icons.Blocker,
            DialogKind.Question => Icons.Question,
            _ => Icons.Info,
        };

        var body = new DockPanel { LastChildFill = true };

        var footer = new Border
        {
            Style = (Style)Application.Current.FindResource("DialogFooter"),
        };
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            int idx = i;
            var b = new Button { Content = buttons[i], Margin = new Thickness(8, 0, 0, 0), IsDefault = i == 0, IsCancel = i == buttons.Length - 1 && buttons.Length > 1 };
            b.Click += (_, _) => { result = idx; win.Close(); };
            buttonRow.Children.Add(b);
        }
        footer.Child = buttonRow;
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);

        var content = new DockPanel { Margin = new Thickness(16, 16, 22, 18), MinWidth = 320 };
        var img = new Image { Source = icon, Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(img, Dock.Left);
        content.Children.Add(img);
        content.Children.Add(new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5, MaxWidth = 440,
        });
        body.Children.Add(content);

        win.Content = body;
        win.ShowDialog();
        return result;
    }
}
