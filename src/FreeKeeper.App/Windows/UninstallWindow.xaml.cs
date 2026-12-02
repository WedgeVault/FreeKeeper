using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.App.Theme;
using FreeKeeper.App.ViewModels;
using FreeKeeper.Core.Programs;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.Windows;

public sealed class LeftoverRow : ObservableObject
{
    public Leftover Item { get; }
    public string Kind => Item.Kind;
    public string Path => Item.Path;
    public string SizeText => Item.Kind == "Folder" ? Format.Bytes(Item.Size) : "";
    bool _checked = true;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
    public LeftoverRow(Leftover item) => Item = item;
}

/// <summary>Waits for a program's uninstaller, then offers to remove anything it left behind.</summary>
public partial class UninstallWindow : Window
{
    readonly InstalledProgram _program;
    readonly IReadOnlyList<InstalledProgram> _all;
    readonly Process? _process;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DateTime _started = DateTime.Now;
    List<LeftoverRow> _rows = [];
    bool _scanning;

    public UninstallWindow(InstalledProgram program, IReadOnlyList<InstalledProgram> all, Process? process)
    {
        InitializeComponent();
        _program = program;
        _all = all;
        _process = process;
        Title = $"Uninstall – {program.Name}";
        Icon = Icons.Programs;
        Heading.Text = program.Name;
        SubHeading.Text = "Waiting for the program's uninstaller to finish…";
        FooterNote.Text = "Finish the steps in the uninstaller window. FreeKeeper carries on by itself afterwards.";
        IconLoader.Request(program.IconSource, img => AppIcon.Source = img);
        _timer.Tick += (_, _) => Poll();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    void Poll()
    {
        bool exited = _process == null || _process.HasExited;
        bool gone = !ProgramInventory.EntryExists(_program);
        if (gone && exited) { Scan(); return; }
        if (gone && (DateTime.Now - _started).TotalSeconds > 3) { Scan(); return; }
        if (exited && !gone && (DateTime.Now - _started).TotalSeconds > 8)
        {
            SubHeading.Text = $"{_program.Name} is still listed as installed.";
            FooterNote.Text = "If the uninstaller is still open, finish it. If you cancelled it, just close this window.";
        }
    }

    async void Scan()
    {
        if (_scanning) return;
        _scanning = true;
        _timer.Stop();
        ScanButton.Visibility = Visibility.Collapsed;
        SubHeading.Text = "Looking for leftover files and registry keys…";
        FooterNote.Text = "";
        try
        {
            var found = await Task.Run(() => Leftovers.Find(_program, _all));
            Busy.Visibility = Visibility.Collapsed;
            if (found.Count == 0)
            {
                SubHeading.Text = "All clean — nothing was left behind.";
                return;
            }
            _rows = found.Select(f => new LeftoverRow(f)).ToList();
            LeftoverList.ItemsSource = _rows;
            LeftoverList.Visibility = Visibility.Visible;
            RemoveButton.Visibility = Visibility.Visible;
            SubHeading.Text = $"Found {found.Count} leftover item{(found.Count == 1 ? "" : "s")}. Untick anything you'd like to keep.";
            FooterNote.Text = "Folders go to the Recycle Bin. Registry keys are backed up first (see History).";
        }
        catch (Exception ex)
        {
            Busy.Visibility = Visibility.Collapsed;
            SubHeading.Text = "Couldn't scan for leftovers: " + ex.Message;
        }
    }

    void Scan_Click(object sender, RoutedEventArgs e) => Scan();

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        var chosen = _rows.Where(r => r.IsChecked).Select(r => r.Item).ToList();
        if (chosen.Count == 0) { Close(); return; }
        RemoveButton.IsEnabled = false;
        var (ok, failed) = await Task.Run(() => Leftovers.Remove(_program.Name, chosen));
        Dialogs.Info(failed == 0 ? $"Removed {ok} leftover item{(ok == 1 ? "" : "s")}." : $"Removed {ok}. {failed} couldn't be removed (probably in use).");
        Close();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
