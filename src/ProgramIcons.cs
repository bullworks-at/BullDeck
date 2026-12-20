using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>
/// Programmsymbole für „Icon aus Programm …“: Symbol direkt aus der .exe lesen (lokal, zur Laufzeit) und als PNG liefern.
/// Die Bilder landen in icons\programme\ (bin\ ist nicht im Repo) – Microsoft- und andere Programmsymbole bleiben lokal.
/// </summary>
public static class ProgramIcons
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, IntPtr[]? ids, uint n, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO info);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetObjectW(IntPtr h, int size, out BITMAP bmp);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);

    [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int x, y; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int type, width, height, widthBytes; public ushort planes, bitsPixel; public IntPtr bits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public ushort biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public int pad0, pad1, pad2, pad3;
    }

    /// <summary>Laufende Programme mit Fenster (je .exe einmal): Anzeigename und Pfad, sortiert nach Name.</summary>
    public static List<(string name, string path)> Running()
    {
        var list = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero || p.MainModule?.FileName is not { } exe || list.ContainsKey(exe)) continue;
                    string name;
                    try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() ?? ""; } catch { name = ""; }
                    if (name.Length == 0) name = p.ProcessName;
                    list[exe] = name;
                }
                catch (Exception) { }   // fremde/geschützte Prozesse
            }
        return list.Select(kv => (kv.Value, kv.Key)).OrderBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Programmsymbol als PNG in der gewünschten Größe (null, wenn nicht lesbar).</summary>
    public static byte[]? Png(string exe, int size)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var icons = new IntPtr[1];
        if (PrivateExtractIconsW(exe, 0, size, size, icons, null, 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
        try { return ToPng(icons[0]); }
        finally { DestroyIcon(icons[0]); }
    }

    static byte[]? ToPng(IntPtr icon)
    {
        if (!GetIconInfo(icon, out var ii)) return null;
        try
        {
            if (ii.hbmColor == IntPtr.Zero) return null;
            GetObjectW(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out var bm);
            int w = bm.width, h = bm.height;
            var bgra = Bits(ii.hbmColor, w, h);
            if (bgra == null) return null;
            bool hasAlpha = false;
            for (int i = 3; i < bgra.Length; i += 4) if (bgra[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha)
            {
                var mask = ii.hbmMask != IntPtr.Zero ? Bits(ii.hbmMask, w, h) : null;
                for (int i = 0; i < bgra.Length; i += 4) bgra[i + 3] = (byte)(mask != null && mask[i] != 0 ? 0 : 255);
            }
            for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);   // BGRA → RGBA
            return IconFiles.EncodePng(w, h, bgra);
        }
        finally
        {
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
        }
    }

    static byte[]? Bits(IntPtr bmp, int w, int h)
    {
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var buf = new byte[w * h * 4];
        var dc = CreateCompatibleDC(IntPtr.Zero);
        try { return GetDIBits(dc, bmp, 0, (uint)h, buf, ref bi, 0) == h ? buf : null; }
        finally { DeleteDC(dc); }
    }
}
