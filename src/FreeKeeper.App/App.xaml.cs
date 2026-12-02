using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.App.ViewModels;
using FreeKeeper.App.Windows;
using FreeKeeper.Core.Blocking;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App;

public partial class App : Application
{
    static System.Threading.Mutex? _noticeLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterWindowCommands();
        DispatcherUnhandledException += OnUnhandled;
        var args = e.Args;
        try { LegacyMigration.MoveUserData(); } catch { } // before settings are read

        // Run by the installer (elevated): carry blocks, tasks and history over from the app's earlier name, then quit.
        if (args.Contains("--migrate"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (Shell.IsAdmin) try { LegacyMigration.MoveMachineData(Environment.ProcessPath!); } catch { }
            Shutdown();
            return;
        }

        // Launched by Windows in place of a blocked program: just say so (once per program, however many times it retries).
        if (args.Length > 0 && args[0] == "--blocked")
        {
            var raw = Environment.CommandLine;
            int at = raw.IndexOf("--blocked", StringComparison.Ordinal);
            var target = at >= 0 ? raw[(at + 9)..].Trim() : "";
            var exeName = Path.GetFileName(CommandLine.Split(target).File.Trim('"'));
            _noticeLock = new System.Threading.Mutex(true, @"Local\FreeKeeperBlockedNotice_" + exeName.ToLowerInvariant(), out bool first);
            if (!first) { Shutdown(); return; }
            Theme.ThemeManager.Apply(Settings.Current.Theme);
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            var notice = new BlockedNoticeWindow(target.Length > 0 ? target : "This program");
            notice.Show();
            if (ArgValue(args, "--snap") is { } noticeSnap) Snap(notice, noticeSnap, 2500); // dev aid
            return;
        }

        // Run (elevated) by the Slop Swatter's helper task: lift requested blocks until those programs close.
        if (args.Contains("--swatter-helper"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            LaunchBlocker.DebuggerCommand = $"\"{Environment.ProcessPath}\" --blocked";
            System.Threading.Tasks.Task.Run(() => { try { FreeKeeper.Core.Swatter.Swatter.RunHelper(); } catch { } })
                .ContinueWith(_ => Dispatcher.Invoke(Shutdown));
            return;
        }

        // Build aid: writes the logo out as a multi-size .ico.
        if (ArgValue(args, "--make-icon") is { } icoFile)
        {
            IconWriter.Write(Theme.Icons.Logo, icoFile);
            Shutdown();
            return;
        }

        // Run by the "Scheduled clean" task: clean what's ticked, no window, then quit.
        if (args.Contains("--scheduled-clean"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { FreeKeeper.Core.Cleaning.HeadlessClean.Run(measureOnly: false, scheduled: true, log: null); } catch { }
            Shutdown();
            return;
        }

        MigrateStats();
        bool admin = Shell.IsAdmin;

        // Used by the uninstaller so nothing stays blocked after FreeKeeper is gone.
        if (args.Contains("--unblock-all"))
        {
            if (admin)
            {
                foreach (var exe in LaunchBlocker.List()) { try { LaunchBlocker.Unblock(exe); } catch { } }
                foreach (var path in NetBlocker.List()) { try { NetBlocker.Unblock(path); } catch { } }
                if (FreeKeeper.Core.Cleaning.CleanScheduler.Get() != null) { try { FreeKeeper.Core.Cleaning.CleanScheduler.Remove(); } catch { } }
                // Put back everything the Slop Swatter changed (services, tasks, policies, startup entries).
                try
                {
                    var state = FreeKeeper.Core.Swatter.Swatter.Load();
                    if (state.Count > 0)
                    {
                        var scan = FreeKeeper.Core.Swatter.Swatter.Scan();
                        foreach (var item in FreeKeeper.Core.Swatter.SlopCatalog.All.Where(i => state.ContainsKey(i.Id)))
                            try { FreeKeeper.Core.Swatter.Swatter.Unswat(item, scan); } catch { }
                    }
                    FreeKeeper.Core.Swatter.Swatter.RemoveHelperTask();
                }
                catch { }
            }
            Shutdown();
            return;
        }

        if (!admin && !args.Contains("--no-elevate") && TryElevate(args)) { Shutdown(); return; }

        Theme.ThemeManager.Apply(ArgValue(args, "--theme") ?? Settings.Current.Theme);
        LaunchBlocker.DebuggerCommand = $"\"{Environment.ProcessPath}\" --blocked";
        if (admin) try { LegacyMigration.MoveMachineData(Environment.ProcessPath!); } catch { }
        IconLoader.Init();

        var vm = new MainViewModel();
        var page = ArgValue(args, "--page");
        if (page != null && vm.Pages.FirstOrDefault(p => p.NavLabel.Replace(" ", "").StartsWith(page, StringComparison.OrdinalIgnoreCase)) is { } start)
            vm.Current = start;

        var window = new MainWindow(vm);
        MainWindow = window;
        window.Show();

        // Developer aids: run a (read-only) analysis, render the window to a PNG and quit.
        if (args.Contains("--analyze"))
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (vm.Current is IDevRun dev) dev.DevRun(ArgValue(args, "--analyze-arg"));
                else vm.Cleaner.AnalyzeCommand.Execute(null);
            });
        if (ArgValue(args, "--then-theme") is { } later)
        {
            var switchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
            switchTimer.Tick += (_, _) => { switchTimer.Stop(); Theme.ThemeManager.Apply(later); };
            switchTimer.Start();
        }
        if (ArgValue(args, "--snap") is { } snapFile)
            Snap(window, snapFile, int.TryParse(ArgValue(args, "--snap-delay"), out var ms) ? ms : 3500);
    }

    /// <summary>v0.2 kept cleaning totals in settings.json; they now live in stats.json so scheduled cleans can add to them.</summary>
    static void MigrateStats()
    {
        var s = Settings.Current;
        if (FreeKeeper.Core.Cleaning.CleanStats.Exists || s.LastClean == null) return;
        FreeKeeper.Core.Cleaning.CleanStats.Save(new FreeKeeper.Core.Cleaning.CleanStats
        {
            LastClean = s.LastClean, LastCleanBytes = s.LastCleanBytes, TotalCleanedBytes = s.TotalCleanedBytes,
        });
    }

    static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static bool TryElevate(string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, string.Join(" ", args.Select(a => $"\"{a}\"")))
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception)
        {
            // UAC declined: carry on in limited mode.
            return false;
        }
    }

    static void RegisterWindowCommands()
    {
        void Bind(RoutedCommand cmd, Action<Window> act) =>
            CommandManager.RegisterClassCommandBinding(typeof(Window),
                new CommandBinding(cmd, (s, _) => act((Window)s), (_, ce) => ce.CanExecute = true));
        Bind(SystemCommands.CloseWindowCommand, SystemCommands.CloseWindow);
        Bind(SystemCommands.MinimizeWindowCommand, SystemCommands.MinimizeWindow);
        Bind(SystemCommands.MaximizeWindowCommand, SystemCommands.MaximizeWindow);
        Bind(SystemCommands.RestoreWindowCommand, SystemCommands.RestoreWindow);
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try { Dialogs.Error("Something went wrong, but FreeKeeper is still running.\n\n" + e.Exception.Message); }
        catch { MessageBox.Show(e.Exception.ToString(), "FreeKeeper"); }
    }

    void Snap(Window window, string file, int delayMs)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                window = Windows.OfType<Window>().LastOrDefault(x => x.IsVisible) ?? window; // a dialog opened by --analyze, if any
                var dpi = VisualTreeHelper.GetDpi(window);
                var w = (int)(window.ActualWidth * dpi.DpiScaleX);
                var h = (int)(window.ActualHeight * dpi.DpiScaleY);
                var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                rtb.Render(window);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(file);
                enc.Save(fs);
            }
            finally { Shutdown(); }
        };
        timer.Start();
    }
}
