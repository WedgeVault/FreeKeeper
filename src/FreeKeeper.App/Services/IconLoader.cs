using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FreeKeeper.App.Services;

/// <summary>Loads small shell icons on one background STA thread and caches them.</summary>
public static partial class IconLoader
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly BlockingCollection<(string Spec, Action<ImageSource?> Done)> Queue = new();

    public static ImageSource? GenericApp { get; private set; }

    static IconLoader()
    {
        var t = new Thread(Worker) { IsBackground = true, Name = "FreeKeeper icons", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    public static void Init() => GenericApp = Load("generic.exe", generic: true);

    public static void Request(string? spec, Action<ImageSource?> done)
    {
        if (string.IsNullOrWhiteSpace(spec)) { done(GenericApp); return; }
        if (Cache.TryGetValue(spec, out var hit)) { done(hit ?? GenericApp); return; }
        Queue.Add((spec, done));
    }

    static void Worker()
    {
        foreach (var (spec, done) in Queue.GetConsumingEnumerable())
        {
            if (!Cache.TryGetValue(spec, out var img))
            {
                img = Load(spec);
                Cache[spec] = img;
            }
            var result = img ?? GenericApp;
            Application.Current?.Dispatcher.BeginInvoke(() => done(result));
        }
    }

    static ImageSource? Load(string spec, bool generic = false)
    {
        IntPtr hIcon = IntPtr.Zero;
        try
        {
            if (generic)
            {
                var sfi = new SHFILEINFO();
                SHGetFileInfoW(spec, 0x80, ref sfi, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1 | 0x10); // ICON|SMALLICON|USEFILEATTRIBUTES
                hIcon = sfi.hIcon;
            }
            else
            {
                string path = spec.Trim();
                int index = 0;
                var m = IndexSuffix().Match(path);
                bool hasIndex = m.Success;
                if (hasIndex) { path = m.Groups[1].Value; index = int.Parse(m.Groups[2].Value); }
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (!System.IO.File.Exists(path)) return null;

                if (hasIndex || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    var small = new IntPtr[1];
                    if (ExtractIconExW(path, index, null, small, 1) > 0) hIcon = small[0];
                }
                if (hIcon == IntPtr.Zero)
                {
                    var sfi = new SHFILEINFO();
                    SHGetFileInfoW(path, 0, ref sfi, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1);
                    hIcon = sfi.hIcon;
                }
            }
            if (hIcon == IntPtr.Zero) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally { if (hIcon != IntPtr.Zero) DestroyIcon(hIcon); }
    }

    [GeneratedRegex(@"^(.*?),\s*(-?\d+)$")]
    private static partial Regex IndexSuffix();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);
}
