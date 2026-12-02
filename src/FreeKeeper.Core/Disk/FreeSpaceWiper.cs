using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FreeKeeper.Core.Disk;

public enum WipeMethod { Zeros, Random, ThreePass }

/// <summary>Folder is only for testing; normally the wipe files go in a hidden folder at the drive root.</summary>
public sealed record WipeOptions(WipeMethod Method, bool WipeFileNames, long MaxBytes = long.MaxValue, string? Folder = null);

public sealed class WipeProgress
{
    public long Written;
    public long Target;
    public int Pass = 1;
    public int Passes = 1;
    public volatile string Stage = "";
    public long Rate;
}

public sealed record WipeResult(long Written, int Passes, int NameRecords, TimeSpan Took);

/// <summary>
/// Drive Wiper — free space only. On a hard disk it fills the free space with junk files (one pass is enough on any
/// modern drive) and deletes them again. On an SSD overwriting can't reach every cell, so the right tool is TRIM:
/// the drive itself erases the freed blocks. Your existing files are never touched.
/// </summary>
public static class FreeSpaceWiper
{
    const int Block = 4 << 20;

    /// <summary>True for SSDs, false for spinning disks, null when Windows won't say.</summary>
    public static bool? IsSsd(string drive)
    {
        var letter = drive.TrimEnd('\\', ':');
        using var h = CreateFileW($@"\\.\{letter}:", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var query = new STORAGE_PROPERTY_QUERY { PropertyId = 7, QueryType = 0 }; // StorageDeviceSeekPenaltyProperty
        var desc = new DEVICE_SEEK_PENALTY_DESCRIPTOR();
        bool ok = DeviceIoControl(h, 0x002D1400, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
            out desc, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(), out _, IntPtr.Zero);
        return ok ? desc.IncursSeekPenalty == 0 : null;
    }

    /// <summary>Asks the drive to erase all freed blocks (defrag /L, the same as Optimize Drives → Optimize on an SSD).</summary>
    public static async Task<int> RetrimAsync(string drive, IProgress<string>? log, CancellationToken ct)
    {
        var letter = drive.TrimEnd('\\', ':');
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "defrag.exe"), $"{letter}: /L /U /V")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        try
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
                foreach (var part in line.Split('\r'))
                    if (part.Trim().Length > 0) log?.Report(part.Trim());
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return p.ExitCode;
    }

    /// <summary>Fills free space with junk, then deletes it. Files are opened delete-on-close, so even a crash leaves nothing behind.</summary>
    public static WipeResult Wipe(string driveRoot, WipeOptions opt, WipeProgress progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var root = Path.GetPathRoot(Path.GetFullPath(driveRoot))!;
        var info = new DriveInfo(root);
        bool fat = info.DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase);
        long perFile = fat ? 4_000_000_000L : 64L << 30;
        int passes = opt.Method == WipeMethod.ThreePass ? 3 : 1;
        progress.Passes = passes;
        long total = 0;
        int names = 0;

        var dir = Path.Combine(opt.Folder ?? root, $"FreeKeeper free-space wipe {Guid.NewGuid():N}"[..36]);
        Directory.CreateDirectory(dir);
        try { File.SetAttributes(dir, FileAttributes.Hidden | FileAttributes.Directory); } catch { }
        try
        {
            for (int pass = 1; pass <= passes; pass++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Pass = pass;
                progress.Written = 0;
                progress.Target = Math.Min(info.AvailableFreeSpace, opt.MaxBytes);
                byte fill = opt.Method == WipeMethod.ThreePass && pass == 2 ? (byte)0xFF : (byte)0;
                bool random = opt.Method == WipeMethod.Random || (opt.Method == WipeMethod.ThreePass && pass == 3);
                progress.Stage = random ? "Writing random data" : fill == 0 ? "Writing zeros" : "Writing ones";

                var buffer = GC.AllocateUninitializedArray<byte>(Block);
                if (random) RandomNumberGenerator.Fill(buffer); else Array.Fill(buffer, fill);

                var open = new List<FileStream>();
                try
                {
                    total += Fill(dir, buffer, perFile, opt.MaxBytes, open, progress, ct);
                    if (opt.WipeFileNames && !fat && pass == passes && opt.MaxBytes == long.MaxValue)
                    {
                        progress.Stage = "Wiping deleted file names";
                        names = FillNameRecords(dir, buffer, ct);
                    }
                }
                finally
                {
                    progress.Stage = "Removing the wipe files";
                    foreach (var f in open) { try { f.Dispose(); } catch { } }
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
        return new WipeResult(total, passes, names, sw.Elapsed);
    }

    static long Fill(string dir, byte[] buffer, long perFile, long max, List<FileStream> open, WipeProgress progress, CancellationToken ct)
    {
        long written = 0;
        int chunk = buffer.Length;
        var rateClock = Stopwatch.StartNew();
        long rateMark = 0;
        while (written < max)
        {
            FileStream fs;
            try
            {
                fs = new FileStream(Path.Combine(dir, $"wipe{open.Count:D4}.tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    0, FileOptions.DeleteOnClose | FileOptions.WriteThrough);
            }
            catch (IOException) { break; } // the drive is full: not even a new file fits
            open.Add(fs);
            long inFile = 0;
            while (inFile < perFile && written < max)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(chunk, Math.Min(perFile - inFile, max - written));
                try { fs.Write(buffer, 0, n); }
                catch (IOException ex) when (IsDiskFull(ex))
                {
                    if (chunk <= 4096) return written; // completely full
                    chunk /= 4;                         // fill the last gaps with smaller writes
                    continue;
                }
                inFile += n;
                written += n;
                progress.Written = written;
                if (rateClock.ElapsedMilliseconds >= 1000)
                {
                    progress.Rate = (long)((written - rateMark) / rateClock.Elapsed.TotalSeconds);
                    rateMark = written;
                    rateClock.Restart();
                }
            }
        }
        return written;
    }

    /// <summary>
    /// NTFS keeps tiny files and the names of deleted files inside its file table. With the drive full, new tiny files can
    /// only go into free table records — so making lots of them overwrites what was left there.
    /// </summary>
    static int FillNameRecords(string dir, byte[] buffer, CancellationToken ct)
    {
        var sub = Directory.CreateDirectory(Path.Combine(dir, "n"));
        int made = 0;
        var payload = buffer.AsSpan(0, 600).ToArray();
        try
        {
            for (; made < 2_000_000; made++)
            {
                if ((made & 255) == 0) ct.ThrowIfCancellationRequested();
                try { File.WriteAllBytes(Path.Combine(sub.FullName, made.ToString("x8").PadRight(64, 'k')), payload); }
                catch (IOException) { break; }
            }
        }
        finally
        {
            try { sub.Delete(recursive: true); } catch { }
        }
        return made;
    }

    static bool IsDiskFull(IOException ex) => (ex.HResult & 0xFFFF) is 0x70 or 0x27;

    // ----- native -----
    [StructLayout(LayoutKind.Sequential)]
    struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public byte AdditionalParameters; }

    [StructLayout(LayoutKind.Sequential)]
    struct DEVICE_SEEK_PENALTY_DESCRIPTOR { public uint Version; public uint Size; public byte IncursSeekPenalty; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref STORAGE_PROPERTY_QUERY inBuf, int inSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR outBuf, int outSize, out int returned, IntPtr overlapped);
}
