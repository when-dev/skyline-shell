using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SkylineShell.Interop;

/// <summary>High quality icons (with alpha) for files and shell items via IShellItemImageFactory.</summary>
internal static class ShellIcons
{
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx, cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public BITMAP dsBm;
        public BITMAPINFOHEADER dsBmih;
        public uint bf0, bf1, bf2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    private const int SIIGBF_ICONONLY = 0x4;
    private static readonly Guid ImageFactoryId = typeof(IShellItemImageFactory).GUID;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, out DIBSECTION dib);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    /// <summary>
    /// Returns a frozen icon for a file path or shell parsing name (e.g. shell:AppsFolder\AUMID), or null.
    /// <paramref name="padFullBleed"/>: artwork that fills the whole canvas edge to edge (no margin, unlike most icons) gets
    /// a small transparent inset so it does not look cropped next to other icons (dock).
    /// </summary>
    public static BitmapSource? Get(string parsingName, int size, bool padFullBleed = false)
    {
        object? item = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            var iid = ImageFactoryId;
            if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out item) != 0) return null;
            if (((IShellItemImageFactory)item).GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY, out hbitmap) != 0) return null;
            return ToBitmapSource(hbitmap, padFullBleed);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    private static BitmapSource? ToBitmapSource(IntPtr hbitmap, bool padFullBleed)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<DIBSECTION>(), out var dib) == 0 || dib.dsBm.bmBits == IntPtr.Zero || dib.dsBm.bmBitsPixel != 32)
            return null;
        int width = dib.dsBm.bmWidth, height = Math.Abs(dib.dsBm.bmHeight), stride = dib.dsBm.bmWidthBytes;
        var pixels = new byte[stride * height];
        bool bottomUp = dib.dsBmih.biHeight > 0;
        for (int row = 0; row < height; row++)
        {
            int source = bottomUp ? height - 1 - row : row;
            Marshal.Copy(dib.dsBm.bmBits + source * stride, pixels, row * stride, stride);
        }

        // IShellItemImageFactory returns premultiplied alpha for some images and straight alpha for others (most .ico
        // based app icons). Labelling straight data as premultiplied makes anti-aliased edges too bright (a light fringe).
        // In premultiplied data no colour channel can exceed alpha, so that decides the format.
        int partial = 0, straight = 0, left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * stride + x * 4;
                byte a = pixels[i + 3];
                if (a > 16)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
                if (a == 0 || a == 255) continue;
                partial++;
                if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a) straight++;
            }
        }
        var format = straight > partial / 10 ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);

        // Every dock icon must sit on the same baseline: a non-square bitmap (rare, some shell items) is centred on a
        // square transparent canvas instead of being letterboxed by the layout.
        if (width != height)
        {
            int side = Math.Max(width, height);
            var square = new DrawingVisual();
            using (var dc = square.RenderOpen())
                dc.DrawImage(bitmap, new System.Windows.Rect((side - width) / 2.0, (side - height) / 2.0, width, height));
            var canvas = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
            canvas.Render(square);
            bitmap = canvas;
            width = height = side;
        }

        // Full-bleed artwork (opaque within 2% of every edge): inset it by about 7% so it matches padded icons.
        int edge = Math.Max(1, width / 50);
        if (padFullBleed && right >= 0 && left <= edge && top <= edge && right >= width - 1 - edge && bottom >= height - 1 - edge)
        {
            var visual = new DrawingVisual();
            double inset = Math.Round(width * 0.07);
            using (var dc = visual.RenderOpen())
            {
                RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
                dc.DrawImage(bitmap, new System.Windows.Rect(inset, inset, width - 2 * inset, height - 2 * inset));
            }
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            bitmap = target;
        }
        bitmap.Freeze();
        return bitmap;
    }
}
