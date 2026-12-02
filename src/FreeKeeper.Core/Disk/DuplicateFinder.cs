using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FreeKeeper.Core.Util;
using Microsoft.Win32.SafeHandles;

namespace FreeKeeper.Core.Disk;

public sealed record DupFile(string Path, long Size, DateTime Modified);

public sealed class DupGroup
{
    public required long Size { get; init; }
    public required List<DupFile> Files { get; init; }
    public long Wasted => Size * (Files.Count - 1);
}

public sealed class DupOptions
{
    public List<string> Folders { get; init; } = [];
    public long MinSize { get; init; } = 1024 * 1024;
    public bool IncludeHidden { get; init; }
    /// <summary>Off by default: Windows and Program Files are full of identical files that must stay where they are.</summary>
    public bool IncludeSystemFolders { get; init; }
}

public sealed class DupProgress
{
    public volatile string Stage = "";
    public long FilesSeen;
    public long BytesToHash;
    public long BytesHashed;
}

/// <summary>
/// Finds files with identical contents: group by size → compare the first and last 64 KB → full SHA-256 of what's left.
/// Hard links (the same file under two names) and cloud-only OneDrive files (reading them would download them) are skipped.
/// </summary>
public static class DuplicateFinder
{
    const int Chunk = 64 * 1024;
    const FileAttributes CloudOnly = (FileAttributes)0x400000 | (FileAttributes)0x40000 | FileAttributes.Offline;

    public static List<DupGroup> Find(DupOptions opt, DupProgress progress, CancellationToken ct)
    {
        // 1. Collect candidate files.
        progress.Stage = "Looking at files";
        string[] excluded = opt.IncludeSystemFolders ? [] : new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
        }.Where(p => p.Length > 0).Select(SafePaths.Normalize).ToArray();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<DupFile>();
        var skip = FileAttributes.ReparsePoint | (opt.IncludeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System);
        foreach (var folder in opt.Folders.Select(SafePaths.Normalize).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            var root = folder.Length == 2 ? folder + "\\" : folder;
            var e = new FileSystemEnumerable<DupFile>(root,
                (ref FileSystemEntry fe) => new DupFile(fe.ToFullPath(), fe.Length, fe.LastWriteTimeUtc.LocalDateTime),
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = skip })
            {
                ShouldIncludePredicate = (ref FileSystemEntry fe) =>
                    !fe.IsDirectory && fe.Length >= Math.Max(1, opt.MinSize) && (fe.Attributes & CloudOnly) == 0,
                ShouldRecursePredicate = (ref FileSystemEntry fe) =>
                {
                    if (excluded.Length == 0) return true;
                    var p = fe.ToFullPath();
                    foreach (var x in excluded)
                        if (p.Equals(x, StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                },
            };
            foreach (var f in e)
            {
                ct.ThrowIfCancellationRequested();
                if (seen.Add(f.Path)) files.Add(f);
                Interlocked.Increment(ref progress.FilesSeen);
            }
        }

        // 2. Same size?
        var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();

        // 3. Same first/last 64 KB?
        progress.Stage = "Comparing the start and end of each file";
        var candidates = bySize.SelectMany(g => g).ToList();
        Interlocked.Exchange(ref progress.BytesToHash, candidates.Sum(f => Math.Min(f.Size, 2L * Chunk)));
        Interlocked.Exchange(ref progress.BytesHashed, 0);
        var partial = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(candidates, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, f =>
        {
            var h = PartialHash(f, progress);
            if (h != null) partial[f.Path] = h;
        });
        var stage2 = bySize
            .SelectMany(g => g.Where(f => partial.ContainsKey(f.Path)).GroupBy(f => partial[f.Path]))
            .Where(g => g.Count() > 1)
            .Select(g => g.ToList())
            .ToList();

        // 4. Same full contents? (Small files were read whole in step 3.)
        progress.Stage = "Checking contents";
        var needFull = stage2.Where(g => g[0].Size > 2L * Chunk).SelectMany(g => g).ToList();
        Interlocked.Exchange(ref progress.BytesToHash, needFull.Sum(f => f.Size));
        Interlocked.Exchange(ref progress.BytesHashed, 0);
        var full = new System.Collections.Concurrent.ConcurrentDictionary<string, (string Hash, ulong Id)>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(stage2.SelectMany(g => g), new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 3 }, f =>
        {
            var r = f.Size > 2L * Chunk ? FullHash(f, progress, ct) : (partial[f.Path], FileId(f.Path));
            if (r != null) full[f.Path] = r.Value;
        });

        var result = new List<DupGroup>();
        foreach (var g in stage2)
        {
            foreach (var same in g.Where(f => full.ContainsKey(f.Path)).GroupBy(f => full[f.Path].Hash))
            {
                // Hard links share one file ID: they're one file, not copies.
                var distinct = same.GroupBy(f => full[f.Path].Id == 0 ? (ulong)f.Path.GetHashCode() : full[f.Path].Id).Select(x => x.First()).ToList();
                if (distinct.Count > 1)
                    result.Add(new DupGroup { Size = g[0].Size, Files = distinct.OrderBy(f => f.Modified).ToList() });
            }
        }
        progress.Stage = "Done";
        return result.OrderByDescending(r => r.Wasted).ToList();
    }

    static string? PartialHash(DupFile f, DupProgress progress)
    {
        try
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var fs = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            var buf = new byte[Chunk];
            int n = fs.ReadAtLeast(buf, (int)Math.Min(Chunk, f.Size), throwOnEndOfStream: false);
            h.AppendData(buf, 0, n);
            long read = n;
            if (f.Size > Chunk)
            {
                long tailStart = Math.Max(Chunk, f.Size - Chunk);
                fs.Position = tailStart;
                n = fs.ReadAtLeast(buf, (int)Math.Min(Chunk, f.Size - tailStart), throwOnEndOfStream: false);
                h.AppendData(buf, 0, n);
                read += n;
            }
            Interlocked.Add(ref progress.BytesHashed, read);
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch { return null; } // locked or vanished: leave it out
    }

    static (string, ulong)? FullHash(DupFile f, DupProgress progress, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            var id = FileId(fs.SafeFileHandle);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1024 * 1024];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                h.AppendData(buf, 0, n);
                Interlocked.Add(ref progress.BytesHashed, n);
            }
            return (Convert.ToHexString(h.GetHashAndReset()), id);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    static ulong FileId(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FileId(handle);
        }
        catch { return 0; }
    }

    static ulong FileId(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) return 0;
        // Volume serial mixed in so equal indexes on different drives don't collide.
        return ((ulong)info.nFileIndexHigh << 32 | info.nFileIndexLow) ^ ((ulong)info.dwVolumeSerialNumber << 47);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public uint ftCreationLow, ftCreationHigh, ftAccessLow, ftAccessHigh, ftWriteLow, ftWriteHigh; // FILETIMEs (4-byte aligned)
        public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);
}
