using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Reg;

namespace FreeKeeper.App.Services;

/// <summary>Small input dialogs for the registry editor, styled like the rest of FreeKeeper.</summary>
public static class RegDialogs
{
    static Window NewWindow(string title)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
        var win = new Window
        {
            Title = title,
            Style = (Style)Application.Current!.FindResource("GlassWindow"),
            SizeToContent = SizeToContent.Height,
            Width = 470,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Icon = Icons.Logo,
        };
        if (owner is { IsVisible: true }) win.Owner = owner;
        return win;
    }

    static (DockPanel Body, StackPanel Content, Button Ok) Frame(Window win, string okText = "OK")
    {
        var body = new DockPanel();
        var footer = new Border { Style = (Style)Application.Current.FindResource("DialogFooter") };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = okText, IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), MinWidth = 80 };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        footer.Child = row;
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var content = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        body.Children.Add(content);
        win.Content = body;
        return (body, content, ok);
    }

    static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap };

    /// <summary>A tick-list picker. Returns the ticked items, or null if cancelled.</summary>
    public static List<string>? PickMany(string title, string label, IEnumerable<(string Value, string Text)> items)
    {
        var win = NewWindow(title);
        var (_, content, ok) = Frame(win, "Add ticked");
        content.Children.Add(Label(label));
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 6), Style = (Style)Application.Current.FindResource("SearchBox"), Tag = "Filter" };
        content.Children.Add(search);
        var boxes = items.Select(i => new CheckBox { Content = i.Text, Tag = i.Value, Margin = new Thickness(2, 2, 2, 2) }).ToList();
        var panel = new StackPanel();
        foreach (var b in boxes) panel.Children.Add(b);
        content.Children.Add(new ScrollViewer { Content = panel, Height = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        search.TextChanged += (_, _) =>
        {
            foreach (var b in boxes)
                b.Visibility = ((string)b.Tag).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        };
        List<string>? result = null;
        ok.Click += (_, _) => { result = boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList(); win.DialogResult = true; };
        return win.ShowDialog() == true ? result : null;
    }

    public static string? Prompt(string title, string label, string initial)
    {
        var win = NewWindow(title);
        var (_, content, ok) = Frame(win);
        content.Children.Add(Label(label));
        var box = new TextBox { Text = initial };
        content.Children.Add(box);
        string? result = null;
        ok.Click += (_, _) => { result = box.Text; win.DialogResult = true; };
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? result : null;
    }

    static readonly (int Type, string Label)[] Types =
    [
        (1, "String (REG_SZ)"), (2, "Expandable string (REG_EXPAND_SZ)"), (7, "Multi-string (REG_MULTI_SZ)"),
        (4, "DWORD, 32-bit (REG_DWORD)"), (11, "QWORD, 64-bit (REG_QWORD)"), (3, "Binary (REG_BINARY)"),
    ];

    /// <summary>Edit (name != null) or create (name == null) a value. Returns null on cancel.</summary>
    public static (string Name, int Type, byte[] Data)? EditValue(string? name, int type, byte[] data, ISet<string>? taken)
    {
        bool isNew = name == null;
        var win = NewWindow(isNew ? "New value" : "Edit value");
        var (_, content, ok) = Frame(win);

        content.Children.Add(Label("Value name"));
        var nameBox = new TextBox { Text = isNew ? "New Value #1" : (name!.Length == 0 ? "(Default)" : name), IsReadOnly = !isNew };
        content.Children.Add(nameBox);

        var typeBox = new ComboBox { Margin = new Thickness(0, 4, 0, 0), IsEnabled = isNew };
        foreach (var t in Types) typeBox.Items.Add(t.Label);
        var knownIndex = Array.FindIndex(Types, t => t.Type == type);
        if (knownIndex < 0) typeBox.Items.Add(RegValueText.TypeName(type));
        typeBox.SelectedIndex = knownIndex >= 0 ? knownIndex : Types.Length;
        content.Children.Add(new TextBlock { Text = "Type", Margin = new Thickness(0, 10, 0, 0) });
        content.Children.Add(typeBox);

        content.Children.Add(new TextBlock { Text = "Value data", Margin = new Thickness(0, 10, 0, 4) });
        var dataBox = new TextBox { FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap };
        content.Children.Add(dataBox);
        var hex = new CheckBox { Content = "Hexadecimal", Margin = new Thickness(0, 6, 0, 0), IsChecked = true };
        content.Children.Add(hex);
        var hint = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "T.Dim");
        content.Children.Add(hint);

        int CurrentType() => typeBox.SelectedIndex < Types.Length ? Types[typeBox.SelectedIndex].Type : type;

        void Layout(bool fill)
        {
            var t = CurrentType();
            bool number = t is 4 or 11;
            bool multi = t is 7;
            bool binary = !(t is 1 or 2 or 4 or 7 or 11);
            hex.Visibility = number ? Visibility.Visible : Visibility.Collapsed;
            dataBox.AcceptsReturn = multi || binary;
            dataBox.MinHeight = multi || binary ? 120 : 0;
            dataBox.MaxHeight = 260;
            dataBox.VerticalScrollBarVisibility = multi || binary ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            hint.Text = multi ? "One string per line." : binary ? "Bytes in hex, like: 01 a0 ff" : t == 2 ? "%Variables% like %SystemRoot% are expanded when read." : "";
            if (!fill) return;
            dataBox.Text = t switch
            {
                1 or 2 => data.Length == 0 ? "" : Encoding.Unicode.GetString(data).TrimEnd('\0'),
                7 => string.Join(Environment.NewLine, Encoding.Unicode.GetString(data).TrimEnd('\0').Split('\0')),
                4 => data.Length >= 4 ? BitConverter.ToUInt32(data).ToString("x") : "0",
                11 => data.Length >= 8 ? BitConverter.ToUInt64(data).ToString("x") : "0",
                _ => string.Join(" ", data.Select(b => b.ToString("x2"))),
            };
        }
        Layout(fill: true);
        typeBox.SelectionChanged += (_, _) => { data = []; Layout(fill: true); };
        hex.Checked += (_, _) => SwitchBase(true);
        hex.Unchecked += (_, _) => SwitchBase(false);
        void SwitchBase(bool toHex)
        {
            if (!ulong.TryParse(dataBox.Text.Trim(), toHex ? NumberStyles.Integer : NumberStyles.HexNumber, null, out var n)) return;
            dataBox.Text = toHex ? n.ToString("x") : n.ToString();
        }

        (string, int, byte[])? result = null;
        ok.Click += (_, _) =>
        {
            var t = CurrentType();
            var n = isNew ? nameBox.Text : name!;
            if (isNew && taken != null && taken.Contains(n)) { Dialogs.Warn($"There's already a value called \"{n}\"."); return; }
            try
            {
                result = (n, t, Parse(t, dataBox.Text, hex.IsChecked == true));
                win.DialogResult = true;
            }
            catch (FormatException ex) { Dialogs.Warn(ex.Message); }
        };
        win.Loaded += (_, _) => { (isNew ? nameBox : dataBox).Focus(); (isNew ? nameBox : dataBox).SelectAll(); };
        return win.ShowDialog() == true ? result : null;
    }

    static byte[] Parse(int type, string text, bool hex)
    {
        switch (type)
        {
            case 1 or 2:
                return Encoding.Unicode.GetBytes(text + "\0");
            case 7:
                var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0);
                return Encoding.Unicode.GetBytes(string.Concat(lines.Select(l => l + "\0")) + "\0");
            case 4:
                if (!uint.TryParse(text.Trim(), hex ? NumberStyles.HexNumber : NumberStyles.Integer, null, out var d))
                    throw new FormatException(hex ? "Enter a hex number up to ffffffff." : "Enter a whole number from 0 to 4294967295.");
                return BitConverter.GetBytes(d);
            case 11:
                if (!ulong.TryParse(text.Trim(), hex ? NumberStyles.HexNumber : NumberStyles.Integer, null, out var q))
                    throw new FormatException(hex ? "Enter a hex number up to ffffffffffffffff." : "Enter a whole number.");
                return BitConverter.GetBytes(q);
            default:
                var parts = text.Split([' ', ',', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
                var bytes = new byte[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    if (!byte.TryParse(parts[i], NumberStyles.HexNumber, null, out bytes[i]))
                        throw new FormatException($"\"{parts[i]}\" isn't a hex byte. Use pairs like 0a ff 3c.");
                return bytes;
        }
    }
}
