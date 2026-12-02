using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FreeKeeper.App.Services;

/// <summary>Renders a vector ImageSource into a multi-resolution .ico (PNG-compressed entries).</summary>
public static class IconWriter
{
    public static void Write(ImageSource source, string file)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var pngs = sizes.Select(s => Render(source, s)).ToList();

        using var fs = File.Create(file);
        using var w = new BinaryWriter(fs);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(pngs[i].Length);
            w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    static byte[] Render(ImageSource source, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // Tiny sizes get a hair of inset so the rim isn't clipped.
            double inset = size <= 24 ? 0.5 : 0;
            dc.DrawImage(source, new Rect(inset, inset, size - inset * 2, size - inset * 2));
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
