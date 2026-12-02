using System.IO.Enumeration;

namespace FreeKeeper.Core.Disk;

/// <summary>One folder in a scan. Only folders are kept in memory; files are summed into their folder.</summary>
public sealed class DirNode
{
    public required string Name { get; init; }
    public DirNode? Parent { get; init; }
    public List<DirNode> Children { get; } = [];
    /// <summary>Everything under this folder.</summary>
    public long Size { get; set; }
    /// <summary>Files directly in this folder.</summary>
    public long OwnFilesSize { get; set; }
    public int OwnFileCount { get; set; }
    public long TotalFiles { get; set; }
    public bool Denied { get; set; }

    public string FullPath => Parent == null ? Name : Path.Join(Parent.FullPath, Name);

    /// <summary>Takes a recycled file or folder's bytes off this folder and every folder above it.</summary>
    public void Subtract(long bytes, long files)
    {
        for (var n = this; n != null; n = n.Parent) { n.Size -= bytes; n.TotalFiles -= files; }
    }
}

public sealed record FileTypeStat(string Extension, string Category, long Size, long Count);
public sealed record BigFile(string Path, long Size, DateTime Modified);

public sealed class DiskScanResult
{
    public required DirNode Root { get; init; }
    public required List<FileTypeStat> Types { get; init; }
    public required List<BigFile> Largest { get; init; }
    public long Files { get; init; }
    public long Folders { get; init; }
    public long DeniedFolders { get; init; }
    public long CloudOnlyFiles { get; init; }
    public TimeSpan Elapsed { get; init; }
}

public sealed class DiskScanProgress
{
    public long Files;
    public long Folders;
    public long Bytes;
    public volatile string Current = "";
}

/// <summary>
/// Walks a drive or folder quickly: one directory read per folder (no per-file FileInfo objects), top levels in parallel,
/// junctions/symlinks not followed (so nothing is counted twice), cloud-only (OneDrive online) files counted as 0 bytes.
/// </summary>
public static class DiskScanner
{
    const int KeepLargest = 500;
    const FileAttributes RecallOnAccess = (FileAttributes)0x400000; // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
    const FileAttributes RecallOnOpen = (FileAttributes)0x40000;    // FILE_ATTRIBUTE_RECALL_ON_OPEN

    sealed class Local
    {
        public readonly Dictionary<string, (long Size, long Count)> Types = new(StringComparer.OrdinalIgnoreCase);
        public readonly PriorityQueue<BigFile, long> Largest = new();
        public long Denied, Cloud;
    }

    readonly record struct Entry(string Name, bool IsDir, long Length, FileAttributes Attributes, DateTime Modified);

    public static DiskScanResult Scan(string rootPath, DiskScanProgress progress, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        rootPath = Path.GetFullPath(rootPath);
        var root = new DirNode { Name = rootPath.Length <= 3 ? rootPath : rootPath.TrimEnd('\\') };

        var locals = new ThreadLocal<Local>(() => new Local(), trackAllValues: true);
        Walk(root, rootPath, 0, progress, locals, ct);

        // Merge per-thread results.
        var types = new Dictionary<string, (long Size, long Count)>(StringComparer.OrdinalIgnoreCase);
        var largest = new List<BigFile>();
        long denied = 0, cloud = 0;
        foreach (var l in locals.Values)
        {
            foreach (var (ext, v) in l.Types)
            {
                types.TryGetValue(ext, out var t);
                types[ext] = (t.Size + v.Size, t.Count + v.Count);
            }
            while (l.Largest.TryDequeue(out var f, out _)) largest.Add(f);
            denied += l.Denied;
            cloud += l.Cloud;
        }
        locals.Dispose();

        return new DiskScanResult
        {
            Root = root,
            Types = types.Select(kv => new FileTypeStat(kv.Key, FileCategories.Of(kv.Key), kv.Value.Size, kv.Value.Count))
                         .OrderByDescending(t => t.Size).ToList(),
            Largest = largest.OrderByDescending(f => f.Size).Take(KeepLargest).ToList(),
            Files = progress.Files,
            Folders = progress.Folders,
            DeniedFolders = denied,
            CloudOnlyFiles = cloud,
            Elapsed = sw.Elapsed,
        };
    }

    static void Walk(DirNode node, string path, int depth, DiskScanProgress progress, ThreadLocal<Local> locals, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref progress.Folders);
        if (depth < 4) progress.Current = path;
        var local = locals.Value!;

        var subdirs = new List<(DirNode Node, string Path)>();
        try
        {
            var opts = new EnumerationOptions
            {
                IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = 0,
                ReturnSpecialDirectories = false, BufferSize = 64 * 1024,
            };
            var e = new FileSystemEnumerable<Entry>(path,
                (ref FileSystemEntry fe) => new Entry(fe.FileName.ToString(), fe.IsDirectory, fe.Length, fe.Attributes, fe.LastWriteTimeUtc.LocalDateTime), opts);

            long files = 0, bytes = 0;
            foreach (var entry in e)
            {
                if (entry.IsDir)
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue; // junctions, symlinks, mount points
                    subdirs.Add((new DirNode { Name = entry.Name, Parent = node }, Path.Join(path, entry.Name)));
                    continue;
                }
                long len = entry.Length;
                if ((entry.Attributes & (RecallOnAccess | RecallOnOpen | FileAttributes.Offline)) != 0) { local.Cloud++; len = 0; }
                files++;
                bytes += len;

                var ext = Path.GetExtension(entry.Name);
                ext = ext.Length is > 1 and <= 12 ? ext.ToLowerInvariant() : "";
                local.Types.TryGetValue(ext, out var t);
                local.Types[ext] = (t.Size + len, t.Count + 1);

                if (local.Largest.Count < KeepLargest) local.Largest.Enqueue(new BigFile(Path.Join(path, entry.Name), len, entry.Modified), len);
                else if (len > local.Largest.Peek().Size) local.Largest.EnqueueDequeue(new BigFile(Path.Join(path, entry.Name), len, entry.Modified), len);
            }
            node.OwnFileCount = (int)Math.Min(files, int.MaxValue);
            node.OwnFilesSize = bytes;
            Interlocked.Add(ref progress.Files, files);
            Interlocked.Add(ref progress.Bytes, bytes);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            node.Denied = true;
            local.Denied++;
        }

        if (subdirs.Count > 0)
        {
            if (depth < 2 && subdirs.Count > 1)
                Parallel.ForEach(subdirs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) },
                    s => Walk(s.Node, s.Path, depth + 1, progress, locals, ct));
            else
                foreach (var s in subdirs) Walk(s.Node, s.Path, depth + 1, progress, locals, ct);
        }

        long size = node.OwnFilesSize, total = node.OwnFileCount;
        foreach (var (child, _) in subdirs) { size += child.Size; total += child.TotalFiles; }
        node.Size = size;
        node.TotalFiles = total;
        node.Children.AddRange(subdirs.Select(s => s.Node).OrderByDescending(c => c.Size));
        node.Children.TrimExcess();
    }

    /// <summary>The files directly inside a folder (read live, since scans don't keep files).</summary>
    public static List<BigFile> FilesIn(string path)
    {
        var list = new List<BigFile>();
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            var e = new FileSystemEnumerable<BigFile>(path,
                (ref FileSystemEntry fe) => new BigFile(fe.ToFullPath(),
                    (fe.Attributes & (RecallOnAccess | RecallOnOpen | FileAttributes.Offline)) != 0 ? 0 : fe.Length,
                    fe.LastWriteTimeUtc.LocalDateTime), opts)
            { ShouldIncludePredicate = (ref FileSystemEntry fe) => !fe.IsDirectory };
            list.AddRange(e);
        }
        catch { }
        return list;
    }
}

public static class FileCategories
{
    static readonly Dictionary<string, string> Map = Build();

    public static string Of(string ext) => ext.Length == 0 ? "No extension" : Map.GetValueOrDefault(ext, "Other");

    static Dictionary<string, string> Build()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string cat, string exts) { foreach (var e in exts.Split(' ')) d["." + e] = cat; }
        Add("Video", "mp4 mkv avi mov wmv webm m4v mpg mpeg ts m2ts flv 3gp vob");
        Add("Audio", "mp3 flac wav m4a aac ogg opus wma aiff ape alac mid");
        Add("Pictures", "jpg jpeg png gif bmp tif tiff webp heic heif raw cr2 cr3 nef arw dng psd svg ico avif jxl");
        Add("Documents", "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf md csv epub mobi one");
        Add("Archives", "zip rar 7z tar gz bz2 xz zst cab iso img vhd vhdx wim esd");
        Add("Programs", "exe dll sys msi msix appx msixbundle appxbundle ocx drv mui");
        Add("Games & assets", "pak pck uasset ubulk utoc ucas bsa ba2 vpk gcf bundle assets resource unity3d forge big");
        Add("Code", "cs js ts py java c cpp h hpp go rs json xml yaml yml html css ps1 bat sh sql");
        Add("System & caches", "log tmp etl dmp cache db sqlite ldb pf blf regtrans-ms evtx cab dat bin");
        Add("Virtual disks", "vmdk vdi qcow2 avhdx");
        return d;
    }
}
