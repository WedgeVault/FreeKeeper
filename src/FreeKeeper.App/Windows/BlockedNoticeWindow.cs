using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using FreeKeeper.App.Theme;
using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Swatter;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.Windows;

/// <summary>
/// Shown instead of a blocked program (Windows launches "FreeKeeper.exe --blocked target.exe ...").
/// Runs without elevation. For Slop Swatter blocks it pops up in the corner like a notification and offers
/// "Allow it this time" — the elevated helper lifts the block until the program closes, then FreeKeeper starts it as asked.
/// </summary>
public sealed class BlockedNoticeWindow : Window
{
    readonly string _file, _args, _exe;
    readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    /// <param name="commandLine">Everything after "--blocked": the program and its original arguments.</param>
    public BlockedNoticeWindow(string commandLine)
    {
        (_file, _args) = CommandLine.Split(commandLine);
        _exe = Path.GetFileName(_file.Trim('"'));
        bool swatter = LaunchBlocker.IsSwatterBlock(_exe) || Environment.GetEnvironmentVariable("FREEKEEPER_PREVIEW_SWAT") == "1"; // the variable is a dev aid for screenshots
        var parent = ParentName();
        if (swatter && Environment.GetEnvironmentVariable("FREEKEEPER_PREVIEW_SWAT") != "1") Swatter.LogLaunch(_exe, parent);

        Title = swatter ? "Slop Swatter" : "FreeKeeper";
        Style = (Style)Application.Current.FindResource("GlassWindow");
        Icon = Icons.Blocker;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowActivated = true;
        MaxWidth = 470;

        var body = new DockPanel();
        var footer = new Border { Style = (Style)Application.Current.FindResource("DialogFooter") };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var manage = new Button { Content = swatter ? "Slop Swatter…" : "Manage blocks…", Margin = new Thickness(0, 0, 8, 0) };
        manage.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, swatter ? "--page slop" : "--page blocker") { UseShellExecute = true }); } catch { }
            Close();
        };
        row.Children.Add(manage);
        if (swatter)
        {
            var allow = new Button { Content = "Allow it this time", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            allow.Click += async (_, _) =>
            {
                allow.IsEnabled = false;
                await AllowOnce();
            };
            row.Children.Add(allow);
        }
        var keep = new Button { Content = swatter ? "Keep it blocked" : "OK", IsCancel = true, IsDefault = !swatter };
        keep.Click += (_, _) => Close();
        row.Children.Add(keep);
        footer.Child = row;
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);

        var content = new DockPanel { Margin = new Thickness(16, 14, 22, 16) };
        var img = new Image { Source = Icons.Blocker, Width = 40, Height = 40, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(img, Dock.Left);
        content.Children.Add(img);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = swatter ? $"Swatted: {FriendlyName()}" : $"{_exe} is blocked", FontSize = 15, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = swatter
                ? $"Something tried to start {_exe}" + (parent.Length > 0 ? $" (it was {parent})" : "") + ".\nIf you need it right now, allow it this time — it's blocked again once it closes."
                : "FreeKeeper stopped this program from starting, because you asked it to.\nYou can unblock it on FreeKeeper's Blocker page.",
            Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(_status);
        content.Children.Add(text);
        body.Children.Add(content);
        Content = body;

        if (swatter)
        {
            // Sit in the corner above the taskbar, like a notification.
            Loaded += (_, _) =>
            {
                var area = SystemParameters.WorkArea;
                Left = area.Right - ActualWidth - 12;
                Top = area.Bottom - ActualHeight - 12;
            };
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    string FriendlyName()
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(_file.Trim('"'));
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription!;
        }
        catch { }
        return _exe;
    }

    async Task AllowOnce()
    {
        Say("Letting it through…");
        if (!Swatter.RequestAllow(_exe))
        {
            Say("FreeKeeper's helper isn't set up for this account. Open FreeKeeper (as administrator) and press \"Swat\" on this item again, then try once more.");
            return;
        }
        for (int i = 0; i < 60 && LaunchBlocker.IsBlocked(_exe); i++) await Task.Delay(250);
        if (LaunchBlocker.IsBlocked(_exe)) { Say("The helper didn't answer in time. Try again in a moment."); return; }
        try
        {
            Process.Start(new ProcessStartInfo(_file.Trim('"'), _args) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory });
            Close();
        }
        catch (Exception ex) { Say("Couldn't start it: " + ex.Message); }
    }

    void Say(string text)
    {
        _status.Text = text;
        _status.Visibility = Visibility.Visible;
    }

    /// <summary>Name of the program that tried to start the blocked one (our parent process).</summary>
    static string ParentName()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            var pbi = new PROCESS_BASIC_INFORMATION();
            if (NtQueryInformationProcess(me.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out _) != 0) return "";
            using var parent = Process.GetProcessById((int)pbi.InheritedFromUniqueProcessId);
            var desc = "";
            try { desc = parent.MainModule?.FileVersionInfo.FileDescription ?? ""; } catch { }
            return desc.Length > 0 ? $"{desc} ({parent.ProcessName}.exe)" : parent.ProcessName + ".exe";
        }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr handle, int infoClass, ref PROCESS_BASIC_INFORMATION info, int size, out int returned);
}
