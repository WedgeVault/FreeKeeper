using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FreeKeeper.App.Services;
using FreeKeeper.Core.Disk;
using FreeKeeper.Core.History;
using FreeKeeper.Core.Util;

namespace FreeKeeper.App.Windows;

/// <summary>Drive Wiper: free space only. SSDs get TRIM, hard disks get an overwrite.</summary>
public partial class WipeWindow : Window
{
    sealed record DriveChoice(DriveInfo Drive, bool? Ssd)
    {
        public override string ToString()
        {
            var label = string.IsNullOrWhiteSpace(Drive.VolumeLabel) ? "Local Disk" : Drive.VolumeLabel;
            var kind = Ssd == true ? "SSD" : Ssd == false ? "hard disk" : Drive.DriveType == DriveType.Removable ? "removable" : "drive";
            return $"{label} ({Drive.Name.TrimEnd('\\')}) — {Format.Bytes(Drive.AvailableFreeSpace)} free · {kind} · {Drive.DriveFormat}";
        }
    }

    CancellationTokenSource? _cts;
    bool _running;

    public WipeWindow(string? preferredDrive = null)
    {
        InitializeComponent();
        Icon = Theme.Icons.Logo;
        TrimRadio.Checked += (_, _) => NamesBox.IsEnabled = false;
        foreach (var r in new[] { ZeroRadio, RandomRadio, ThreeRadio })
            r.Checked += (_, _) => NamesBox.IsEnabled = Choice?.Drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase) == true;
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && Ready(d)))
            DriveBox.Items.Add(new DriveChoice(d, SafeSsd(d.Name)));
        DriveBox.SelectedIndex = Math.Max(0, DriveBox.Items.Cast<DriveChoice>().ToList()
            .FindIndex(c => preferredDrive != null && c.Drive.Name.StartsWith(preferredDrive[..Math.Min(2, preferredDrive.Length)], StringComparison.OrdinalIgnoreCase)));
        Closing += (_, e) =>
        {
            if (!_running) return;
            if (Dialogs.Confirm("Stop wiping? The wipe files are removed straight away.", "Stop", "Keep going")) _cts?.Cancel();
            e.Cancel = true;
        };
    }

    static bool Ready(DriveInfo d) { try { return d.IsReady; } catch { return false; } }
    static bool? SafeSsd(string d) { try { return FreeSpaceWiper.IsSsd(d); } catch { return null; } }

    DriveChoice? Choice => DriveBox.SelectedItem as DriveChoice;

    void Drive_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Choice is not { } c) return;
        bool ntfs = c.Drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
        if (!ntfs) NamesBox.IsChecked = false;
        if (c.Ssd == true)
        {
            KindText.Text = "This is an SSD. Overwriting can't reach every memory cell on an SSD (it moves data around to spread wear), " +
                            "so TRIM is both more effective and kinder to the drive: Windows tells the SSD which blocks are free and it erases them.";
            TrimRadio.IsEnabled = true;
            TrimRadio.IsChecked = true;
        }
        else
        {
            KindText.Text = c.Ssd == false
                ? "This is a hard disk. One overwrite pass is enough — the old 35-pass methods were for 1990s drives."
                : "Windows didn't say what kind of drive this is, so overwriting is used.";
            TrimRadio.IsEnabled = false;
            ZeroRadio.IsChecked = true;
        }
        NamesBox.IsEnabled = ntfs && TrimRadio.IsChecked != true;
        ProgressText.Text = "";
    }

    async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running) { _cts?.Cancel(); return; }
        if (Choice is not { } c) return;
        var drive = c.Drive.Name;
        bool trim = TrimRadio.IsChecked == true;
        if (!Shell.IsAdmin)
        {
            Dialogs.Warn("The Drive Wiper needs FreeKeeper to run as administrator.");
            return;
        }
        var system = string.Equals(Path.GetPathRoot(Environment.SystemDirectory), drive, StringComparison.OrdinalIgnoreCase);
        if (!trim && !Dialogs.Confirm(
                $"Fill all {Format.Bytes(c.Drive.AvailableFreeSpace)} of free space on {drive.TrimEnd('\\')} and then delete it again?\n\n" +
                "While it runs the drive is completely full for a moment, so save your work and close programs that might be downloading or saving." +
                (system ? "\n\nThis is the Windows drive — that's fine, but leave the PC alone until it's done." : ""),
                "Wipe", "Cancel", kind: DialogKind.Warning)) return;

        _running = true;
        _cts = new CancellationTokenSource();
        StartButton.Content = "Stop";
        DriveBox.IsEnabled = false;
        Bar.Visibility = Visibility.Visible;
        try
        {
            if (trim)
            {
                Bar.IsIndeterminate = true;
                ProgressText.Text = "Asking the SSD to erase its free blocks…";
                var log = new Progress<string>(l => ProgressText.Text = l);
                int code = await FreeSpaceWiper.RetrimAsync(drive, log, _cts.Token);
                ProgressText.Text = code == 0 ? "Done. The SSD has been told to erase all free space." : $"Windows' optimizer stopped with code {code}. {ProgressText.Text}";
                if (code == 0) ActionLog.Add("Drive Wiper", $"TRIM (free-space erase) on {drive.TrimEnd('\\')}");
            }
            else
            {
                var method = ThreeRadio.IsChecked == true ? WipeMethod.ThreePass : RandomRadio.IsChecked == true ? WipeMethod.Random : WipeMethod.Zeros;
                var opt = new WipeOptions(method, NamesBox.IsChecked == true);
                var p = new WipeProgress();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                timer.Tick += (_, _) =>
                {
                    Bar.IsIndeterminate = p.Target == 0 || p.Stage.StartsWith("Wiping deleted") || p.Stage.StartsWith("Removing");
                    Bar.Value = p.Target == 0 ? 0 : 100.0 * p.Written / p.Target;
                    var pass = p.Passes > 1 ? $"Pass {p.Pass} of {p.Passes}: " : "";
                    var eta = p.Rate > 0 && p.Target > p.Written ? $" · about {Format.Duration(TimeSpan.FromSeconds((p.Target - p.Written) / (double)p.Rate))} left" : "";
                    ProgressText.Text = $"{pass}{p.Stage} — {Format.Bytes(p.Written)} of {Format.Bytes(p.Target)} · {Format.Rate(p.Rate)}{eta}";
                };
                timer.Start();
                try
                {
                    var result = await Task.Run(() => FreeSpaceWiper.Wipe(drive, opt, p, _cts.Token));
                    ProgressText.Text = $"Done. Wiped {Format.Bytes(result.Written)} of free space" +
                                        (result.NameRecords > 0 ? $" and {result.NameRecords:N0} file-table records" : "") + $" in {Format.Duration(result.Took)}.";
                    ActionLog.Add("Drive Wiper", $"Wiped free space on {drive.TrimEnd('\\')} ({method}, {Format.Bytes(result.Written)})");
                }
                finally { timer.Stop(); }
            }
            Bar.IsIndeterminate = false;
            Bar.Value = 100;
        }
        catch (OperationCanceledException)
        {
            Bar.IsIndeterminate = false;
            ProgressText.Text = "Stopped. The wipe files have been removed.";
        }
        catch (Exception ex)
        {
            Bar.IsIndeterminate = false;
            ProgressText.Text = "";
            Dialogs.Error(ex.Message);
        }
        finally
        {
            _running = false;
            StartButton.Content = "Wipe free space";
            DriveBox.IsEnabled = true;
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
