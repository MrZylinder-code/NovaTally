using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NovaTally.Core;

/// <summary>Größtes Programmsymbol einer EXE als (Breite, Höhe, RGBA) – wie <c>art.exe_icon_rgba</c>.
/// Nur unter Windows; sonst (und wenn die Datei kein Symbol hat) null.</summary>
public static partial class ExeIcon
{
    public static (int Width, int Height, byte[] Rgba)? Extract(string path) =>
        OperatingSystem.IsWindows() ? ExtractWindows(path, Art.IconSize) : null;

    [SupportedOSPlatform("windows")]
    private static (int, int, byte[])? ExtractWindows(string path, int size)
    {
        // Größe: LOWORD = großes Symbol, HIWORD = kleines (wird nicht angefordert)
        int hr = SHDefExtractIconW(path, 0, 0, out var hicon, IntPtr.Zero, (uint)(size | (16 << 16)));
        if (hr != 0 || hicon == IntPtr.Zero)
            return null;  // S_FALSE: die Datei hat kein Symbol
        var info = default(IconInfo);
        IntPtr hdc = IntPtr.Zero;
        try
        {
            if (!GetIconInfo(hicon, out info) || info.hbmColor == IntPtr.Zero)
                return null;
            var bm = default(Bitmap);
            if (GetObjectW(info.hbmColor, Marshal.SizeOf<Bitmap>(), ref bm) == 0)
                return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (!(w > 0 && w <= 1024 && h > 0 && h <= 1024))
                return null;
            hdc = GetDC(IntPtr.Zero);

            byte[]? Bits(IntPtr hbm)
            {
                var bih = new BitmapInfoHeader
                {
                    biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32,
                };
                // Puffer großzügig: BITMAPINFO enthält bei 32 bpp keine Farbtabelle, Reserve schadet nicht
                var infoBuf = new byte[Marshal.SizeOf<BitmapInfoHeader>() + 1024];
                MemoryMarshal.Write(infoBuf, in bih);
                var buf = new byte[w * h * 4];
                return GetDIBits(hdc, hbm, 0, (uint)h, buf, infoBuf, 0) != h ? null : buf;
            }

            var color = Bits(info.hbmColor);
            if (color is null)
                return null;
            var mask = info.hbmMask != IntPtr.Zero ? Bits(info.hbmMask) : null;
            return (w, h, Art.BgraToRgba(color, mask));
        }
        finally
        {
            if (hdc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, hdc);
            if (info.hbmColor != IntPtr.Zero)
                DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero)
                DeleteObject(info.hbmMask);
            DestroyIcon(hicon);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHDefExtractIconW(string pszIconFile, int iIndex, uint uFlags, out IntPtr phiconLarge,
                                                 IntPtr phiconSmall, uint nIconSize);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(IntPtr hIcon, out IconInfo piconinfo);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    private static partial int GetObjectW(IntPtr h, int c, ref Bitmap pv);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, byte[] lpbmi, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr ho);
}
