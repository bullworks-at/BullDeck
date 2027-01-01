using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>Tastenbilder zeichnen und als JPEG kodieren – über die GDI+-Flat-API (in Windows enthalten).</summary>
public static class Render
{
    const string G = "gdiplus.dll";
    const int PixelFormat32bppARGB = 0x26200A, UnitPixel = 2, FontStyleBold = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInput { public uint Version; public IntPtr Cb; public int NoThread, NoCodecs; }
    [StructLayout(LayoutKind.Sequential)]
    struct PointF { public float X, Y; public PointF(float x, float y) { X = x; Y = y; } }
    struct RectF { public float X, Y, W, H; public RectF(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; } }

    [DllImport(G)] static extern int GdiplusStartup(out IntPtr token, ref StartupInput i, IntPtr o);
    [DllImport(G)] static extern int GdipCreateBitmapFromScan0(int w, int h, int stride, int fmt, IntPtr scan0, out IntPtr bmp);
    [DllImport(G, CharSet = CharSet.Unicode)] static extern int GdipCreateBitmapFromFile(string file, out IntPtr bmp);
    [DllImport(G)] static extern int GdipGetImageGraphicsContext(IntPtr img, out IntPtr g);
    [DllImport(G)] static extern int GdipGraphicsClear(IntPtr g, uint argb);
    [DllImport(G)] static extern int GdipSetSmoothingMode(IntPtr g, int m);
    [DllImport(G)] static extern int GdipSetInterpolationMode(IntPtr g, int m);
    [DllImport(G)] static extern int GdipSetTextRenderingHint(IntPtr g, int m);
    [DllImport(G)] static extern int GdipGetImageWidth(IntPtr img, out uint w);
    [DllImport(G)] static extern int GdipGetImageHeight(IntPtr img, out uint h);
    [DllImport(G)] static extern int GdipDrawImageRectI(IntPtr g, IntPtr img, int x, int y, int w, int h);
    [DllImport(G)] static extern int GdipFillRectangleI(IntPtr g, IntPtr brush, int x, int y, int w, int h);
    [DllImport(G)] static extern int GdipFillPolygonI(IntPtr g, IntPtr brush, int[] pts, int n, int fill);
    [DllImport(G, CharSet = CharSet.Unicode)] static extern int GdipCreateFontFamilyFromName(string name, IntPtr coll, out IntPtr fam);
    [DllImport(G)] static extern int GdipCreateFont(IntPtr fam, float size, int style, int unit, out IntPtr font);
    [DllImport(G)] static extern int GdipCreateSolidFill(uint argb, out IntPtr brush);
    [DllImport(G)] static extern int GdipCreateStringFormat(int flags, int lang, out IntPtr fmt);
    [DllImport(G)] static extern int GdipSetStringFormatAlign(IntPtr fmt, int a);
    [DllImport(G)] static extern int GdipSetStringFormatLineAlign(IntPtr fmt, int a);
    [DllImport(G, CharSet = CharSet.Unicode)] static extern int GdipDrawString(IntPtr g, string s, int len, IntPtr font, ref RectF r, IntPtr fmt, IntPtr brush);
    [DllImport(G, CharSet = CharSet.Unicode)] static extern int GdipMeasureString(IntPtr g, string s, int len, IntPtr font, ref RectF layout, IntPtr fmt, out RectF box, out int chars, out int lines);
    [DllImport(G)] static extern int GdipImageRotateFlip(IntPtr img, int type);
    [DllImport(G, CharSet = CharSet.Unicode)] static extern int GdipSaveImageToFile(IntPtr img, string file, ref Guid clsid, IntPtr prms);
    [DllImport(G)] static extern int GdipCreateLineBrush(ref PointF p1, ref PointF p2, uint c1, uint c2, int wrap, out IntPtr brush);
    [DllImport(G)] static extern int GdipCreatePen1(uint argb, float width, int unit, out IntPtr pen);
    [DllImport(G)] static extern int GdipSetPenStartCap(IntPtr pen, int cap);
    [DllImport(G)] static extern int GdipSetPenEndCap(IntPtr pen, int cap);
    [DllImport(G)] static extern int GdipDrawArc(IntPtr g, IntPtr pen, float x, float y, float w, float h, float start, float sweep);
    [DllImport(G)] static extern int GdipDrawEllipse(IntPtr g, IntPtr pen, float x, float y, float w, float h);
    [DllImport(G)] static extern int GdipDeletePen(IntPtr pen);
    [DllImport(G)] static extern int GdipCreatePath(int fillMode, out IntPtr path);
    [DllImport(G)] static extern int GdipAddPathArc(IntPtr path, float x, float y, float w, float h, float start, float sweep);
    [DllImport(G)] static extern int GdipClosePathFigure(IntPtr path);
    [DllImport(G)] static extern int GdipDrawPath(IntPtr g, IntPtr pen, IntPtr path);
    [DllImport(G)] static extern int GdipDeletePath(IntPtr path);
    [DllImport(G)] static extern int GdipFillPath(IntPtr g, IntPtr brush, IntPtr path);
    [DllImport(G)] static extern int GdipSetClipPath(IntPtr g, IntPtr path, int combineMode);
    [DllImport(G)] static extern int GdipResetClip(IntPtr g);

    /// <summary>Eckendurchmesser der Tastenform (Radius 15 % der Tastengröße).</summary>
    const float CornerShare = 0.30f;

    /// <summary>Eckenradius der abgerundeten Tastenform bei <paramref name="size"/> Pixeln.</summary>
    internal static float CornerRadius(int size) => size * CornerShare / 2;

    /// <summary>Abgerundetes Rechteck (Tastenform), um <paramref name="inset"/> nach innen versetzt.</summary>
    static IntPtr RoundedPath(int size, float inset)
    {
        float d = size * CornerShare, x0 = inset, y0 = inset, x1 = size - inset - d, y1 = size - inset - d;
        GdipCreatePath(0, out var path);
        GdipAddPathArc(path, x0, y0, d, d, 180, 90);
        GdipAddPathArc(path, x1, y0, d, d, 270, 90);
        GdipAddPathArc(path, x1, y1, d, d, 0, 90);
        GdipAddPathArc(path, x0, y1, d, d, 90, 90);
        GdipClosePathFigure(path);
        return path;
    }

    /// <summary>
    /// Hintergrund nur innerhalb der abgerundeten Tastenform füllen (Ecken bleiben schwarz) und alles Weitere
    /// auf diese Form beschneiden – mit und ohne Rahmen gleich.
    /// </summary>
    static void DrawShapedKey(IntPtr g, JsonObject? spec, int size, string baseDir, float fontScale)
    {
        var path = RoundedPath(size, 0);
        try
        {
            GdipCreateSolidFill(ParseColor((string?)spec?["bg"], 0xFF000000), out var bg);
            GdipFillPath(g, bg, path);
            GdipDeleteBrush(bg);
            GdipSetClipPath(g, path, 0 /* Replace */);
            DrawKey(g, spec, size, baseDir, fontScale);
            GdipResetClip(g);
            DrawFrame(g, spec, size);
        }
        finally { GdipDeletePath(path); }
    }
    [DllImport(G)] static extern int GdipDeleteGraphics(IntPtr g);
    [DllImport(G)] static extern int GdipDisposeImage(IntPtr img);
    [DllImport(G)] static extern int GdipDeleteBrush(IntPtr b);
    [DllImport(G)] static extern int GdipDeleteFont(IntPtr f);
    [DllImport(G)] static extern int GdipDeleteFontFamily(IntPtr f);
    [DllImport(G)] static extern int GdipDeleteStringFormat(IntPtr f);

    static readonly Guid JpegEncoder = new("557CF401-1A04-11D3-9A73-0000F81EF32E");
    static readonly Guid QualityParam = new("1D5BE4B5-FA4A-452D-9CDD-5DB35105E7EB");
    static readonly string[] Fonts = ["Segoe UI", "Arial", "Tahoma", "DejaVu Sans"];
    static readonly object Lock = new();
    static bool _started;

    static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"GDI+ {what} fehlgeschlagen (Status {status})");
    }

    static void EnsureStarted()
    {
        if (_started) return;
        var i = new StartupInput { Version = 1 };
        Check(GdiplusStartup(out _, ref i, IntPtr.Zero), "Start");
        _started = true;
    }

    /// <summary>Zahl aus JSON, egal ob als int oder float abgelegt.</summary>
    static float Num(JsonNode n) => float.Parse(n.ToJsonString().Trim('"'), System.Globalization.CultureInfo.InvariantCulture);

    public static uint ParseColor(string? s, uint def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        s = s.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => $"{c}{c}"));
        var v = Convert.ToUInt32(s, 16);
        return s.Length == 8 ? v : 0xFF000000 | v;
    }

    /// <summary>
    /// Schriftgröße so weit verkleinern, dass jede Zeile in <paramref name="maxWidth"/> passt
    /// (Plugin-Titel wie „Wohnzimmer“ sollen nicht umbrechen und den Wert im Bild verdecken).
    /// </summary>
    static float FitWidth(IntPtr g, string text, float px, float maxWidth, float minPx)
    {
        IntPtr fam = IntPtr.Zero;
        foreach (var f in Fonts)
            if (GdipCreateFontFamilyFromName(f, IntPtr.Zero, out fam) == 0) break;
        if (fam == IntPtr.Zero) return px;
        GdipCreateStringFormat(0x1000 /* NoWrap */, 0, out var fmt);
        try
        {
            for (; px > minPx; px -= 0.5f)
            {
                GdipCreateFont(fam, px, FontStyleBold, UnitPixel, out var font);
                float widest = 0;
                foreach (var line in text.Split('\n'))
                {
                    var layout = new RectF(0, 0, 10000, 10000);
                    GdipMeasureString(g, line, -1, font, ref layout, fmt, out var box, out _, out _);
                    widest = Math.Max(widest, box.W);
                }
                GdipDeleteFont(font);
                if (widest <= maxWidth) break;
            }
            return Math.Max(px, minPx);
        }
        finally { GdipDeleteStringFormat(fmt); GdipDeleteFontFamily(fam); }
    }

    static void DrawText(IntPtr g, string text, float px, uint color, RectF rect, int lineAlign)
    {
        IntPtr fam = IntPtr.Zero;
        foreach (var f in Fonts)
            if (GdipCreateFontFamilyFromName(f, IntPtr.Zero, out fam) == 0) break;
        if (fam == IntPtr.Zero) return;
        GdipCreateFont(fam, px, FontStyleBold, UnitPixel, out var font);
        GdipCreateSolidFill(color, out var brush);
        GdipCreateStringFormat(0, 0, out var fmt);
        GdipSetStringFormatAlign(fmt, 1);          // horizontal zentriert
        GdipSetStringFormatLineAlign(fmt, lineAlign);
        GdipDrawString(g, text, -1, font, ref rect, fmt, brush);
        GdipDeleteStringFormat(fmt); GdipDeleteBrush(brush); GdipDeleteFont(font); GdipDeleteFontFamily(fam);
    }

    /// <summary>Zeichnet ein Tastenbild. Der Aufrufer muss das Bitmap mit Dispose() freigeben.</summary>
    static IntPtr NewCanvas(int size, uint bg, out IntPtr g)
    {
        EnsureStarted();
        Check(GdipCreateBitmapFromScan0(size, size, 0, PixelFormat32bppARGB, IntPtr.Zero, out var bmp), "Bitmap");
        GdipGetImageGraphicsContext(bmp, out g);
        GdipSetSmoothingMode(g, 4);
        GdipSetInterpolationMode(g, 7);
        GdipSetTextRenderingHint(g, 4);
        GdipGraphicsClear(g, bg);
        return bmp;
    }

    /// <param name="fontScale">Für Vorschauen in anderer Größe (Schriftgrößen in der Konfiguration gelten für das Gerät).</param>
    public static byte[] KeyJpeg(JsonObject? spec, DeviceConfig d, string baseDir, float fontScale = 1f)
    {
        lock (Lock)
        {
            int size = d.ImageSize;
            var bmp = NewCanvas(size, 0xFF000000, out var g);
            try
            {
                DrawShapedKey(g, spec, size, baseDir, fontScale);
                return Encode(bmp, d);
            }
            finally { GdipDeleteGraphics(g); GdipDisposeImage(bmp); }
        }
    }

    /// <summary>
    /// Tastenbild als Pixel (32 Bit BGRA, Zeilen von oben nach unten, <paramref name="size"/>×<paramref name="size"/>)
    /// – für die Fenster der virtuellen Decks.
    /// </summary>
    public static byte[] KeyBgra(JsonObject? spec, int size, string baseDir, float fontScale = 1f)
    {
        lock (Lock)
        {
            var bmp = NewCanvas(size, 0xFF000000, out var g);
            try
            {
                DrawShapedKey(g, spec, size, baseDir, fontScale);
                GdipFlush(g, 1);
                var rect = new RectI { W = size, H = size };
                var data = new BitmapData();
                Check(GdipBitmapLockBits(bmp, ref rect, 1 /* ImageLockModeRead */, 0x26200A /* 32bppARGB */, ref data), "Pixel lesen");
                try
                {
                    var px = new byte[size * size * 4];
                    for (int y = 0; y < size; y++)
                        Marshal.Copy(data.Scan0 + y * data.Stride, px, y * size * 4, size * 4);
                    return px;
                }
                finally { GdipBitmapUnlockBits(bmp, ref data); }
            }
            finally { GdipDeleteGraphics(g); GdipDisposeImage(bmp); }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RectI { public int X, Y, W, H; }

    [DllImport(G)] static extern int GdipCreateImageAttributes(out IntPtr attr);
    [DllImport(G)] static extern int GdipDisposeImageAttributes(IntPtr attr);
    [DllImport(G)] static extern int GdipSetImageAttributesColorMatrix(IntPtr attr, int type, bool enable, float[] matrix, IntPtr gray, int flags);
    [DllImport(G)] static extern int GdipDrawImageRectRectI(IntPtr g, IntPtr img, int dx, int dy, int dw, int dh, int sx, int sy, int sw, int sh, int unit, IntPtr attr, IntPtr cb, IntPtr cbData);

    /// <summary>Bild dunkelgrau zeichnen (Graustufen, abgedunkelt) – für Tasten, die gerade ausgeblendet sind.</summary>
    static void DrawDimmed(IntPtr g, IntPtr img, int x, int y, int dw, int dh, int w, int h)
    {
        const float k = 0.38f;   // Helligkeit
        float r = 0.299f * k, gg = 0.587f * k, b = 0.114f * k;
        var m = new float[]
        {
            r, r, r, 0, 0,
            gg, gg, gg, 0, 0,
            b, b, b, 0, 0,
            0, 0, 0, 1, 0,
            0.06f, 0.06f, 0.06f, 0, 1,
        };
        GdipCreateImageAttributes(out var attr);
        try
        {
            GdipSetImageAttributesColorMatrix(attr, 0 /* ColorAdjustTypeDefault */, true, m, IntPtr.Zero, 0);
            GdipDrawImageRectRectI(g, img, x, y, dw, dh, 0, 0, w, h, 2 /* UnitPixel */, attr, IntPtr.Zero, IntPtr.Zero);
        }
        finally { GdipDisposeImageAttributes(attr); }
    }

    static readonly Dictionary<string, bool> BlankCache = new();

    /// <summary>
    /// Ist das Bild leer (ganz durchsichtig oder fast schwarz)? So blenden Plugins Tasten aus,
    /// z. B. Teams Control außerhalb einer Besprechung. Ergebnis wird je Datei gemerkt.
    /// </summary>
    public static bool IsBlank(string path)
    {
        lock (Lock)
        {
            if (BlankCache.TryGetValue(path, out var known)) return known;
            EnsureStarted();
            bool blank = false;
            if (File.Exists(path) && GdipCreateBitmapFromFile(path, out var bmp) == 0)
            {
                try
                {
                    GdipGetImageWidth(bmp, out var w); GdipGetImageHeight(bmp, out var h);
                    var rect = new RectI { W = (int)w, H = (int)h };
                    var data = new BitmapData();
                    if (w > 0 && h > 0 && GdipBitmapLockBits(bmp, ref rect, 1, 0x26200A, ref data) == 0)
                    {
                        try
                        {
                            blank = true;
                            var row = new byte[w * 4];
                            for (int y = 0; y < h && blank; y += Math.Max(1, (int)h / 64))
                            {
                                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                                for (int i = 0; i < row.Length; i += 4)
                                    if (row[i + 3] > 24 && (row[i] > 24 || row[i + 1] > 24 || row[i + 2] > 24)) { blank = false; break; }
                            }
                        }
                        finally { GdipBitmapUnlockBits(bmp, ref data); }
                    }
                }
                finally { GdipDisposeImage(bmp); }
            }
            if (BlankCache.Count > 500) BlankCache.Clear();
            BlankCache[path] = blank;
            return blank;
        }
    }
    [StructLayout(LayoutKind.Sequential)] struct BitmapData { public int Width, Height, Stride, PixelFormat; public IntPtr Scan0, Reserved; }
    [DllImport(G)] static extern int GdipBitmapLockBits(IntPtr bmp, ref RectI rect, int flags, int format, ref BitmapData data);
    [DllImport(G)] static extern int GdipBitmapUnlockBits(IntPtr bmp, ref BitmapData data);
    [DllImport(G)] static extern int GdipFlush(IntPtr g, int intention);

    /// <summary>Inhalt einer Taste (Icon, Beschriftung) auf eine Zeichenfläche der Größe <paramref name="size"/>.</summary>
    /// <summary>Anteil der Tastengröße für Tasten, die nur ein Icon zeigen (98 von 144 px, wie die Emojis von Teams Control).</summary>
    public const float IconOnlyShare = 98f / 144f;

    static void DrawKey(IntPtr g, JsonObject? spec, int size, string baseDir, float fontScale)
    {
        var label = (string?)spec?["label"] ?? "";
        if (string.IsNullOrWhiteSpace(label)) label = "";   // nur Leerzeichen/Zeilenumbrüche = kein Anzeigetext → Icon mittig
        var icon = (string?)spec?["icon"];
        // Plugin-Tasten: Bild füllt die Taste, Titel liegt darüber (wie beim Stream Deck)
        bool overlay = spec?["title_overlay"] is JsonValue ov && ov.TryGetValue<bool>(out var ovb) && ovb;
        // Taste „Icon füllt die ganze Taste“: Icon so groß wie die Taste, ein Anzeigetext liegt darüber (wie bei Plugin-Bildern)
        if (spec?["icon_fill"] is JsonValue fv && fv.TryGetValue<bool>(out var fill) && fill && !string.IsNullOrEmpty(icon)) overlay = true;
        if (!string.IsNullOrEmpty(icon))
        {
            var p = Path.IsPathRooted(icon) ? icon : Path.Combine(baseDir, icon);
            if (File.Exists(p) && GdipCreateBitmapFromFile(p, out var ic) == 0)
            {
                GdipGetImageWidth(ic, out var w); GdipGetImageHeight(ic, out var h);
                bool small = label.Length > 0 && !overlay;
                // Nur ein Icon (ohne Text): einheitliche Größe 98/144 der Taste, wie die Emojis von Teams Control.
                // Plugin-Bilder (Titel liegt darüber) füllen weiter die ganze Taste.
                int box = small ? (int)(size * 0.68) : overlay ? size : (int)(size * IconOnlyShare);
                double s = Math.Min((double)box / w, (double)box / h);
                int dw = (int)(w * s), dh = (int)(h * s);
                if (spec?["dim"] is JsonValue dv && dv.TryGetValue<bool>(out var dim) && dim)
                    DrawDimmed(g, ic, (size - dw) / 2, small ? 2 : (size - dh) / 2, dw, dh, (int)w, (int)h);
                else GdipDrawImageRectI(g, ic, (size - dw) / 2, small ? 2 : (size - dh) / 2, dw, dh);
                GdipDisposeImage(ic);
            }
            else
            {
                Log.Warn($"Icon nicht ladbar: {p}");
                if (label.Length == 0) label = "?";
                icon = null;
            }
        }
        if (label.Length > 0)
        {
            bool hasIcon = !string.IsNullOrEmpty(icon);
            var fg = ParseColor((string?)spec?["fg"], 0xFFFFFFFF);
            if (overlay && hasIcon)
            {
                float fs = spec?["font_size"] is { } f ? Num(f) * fontScale : size / 6.5f;
                fs = FitWidth(g, label, fs, size - 6, size / 11f);
                int align = (string?)spec?["title_align"] switch { "top" => 0, "middle" => 1, _ => 2 };
                var r = new RectF(2, 2, size - 4, size - 4);
                // dunkle Kontur, damit der Titel auf jedem Bild lesbar bleibt
                foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1), (-1, 1), (1, -1) })
                    DrawText(g, label, fs, 0xE0000000, new RectF(r.X + dx, r.Y + dy, r.W, r.H), align);
                DrawText(g, label, fs, fg, r, align);
            }
            else
            {
                float fs = spec?["font_size"] is { } f ? Num(f) * fontScale : size / (hasIcon ? 7f : 5f);
                var rect = hasIcon ? new RectF(0, size * 0.66f, size, size * 0.34f - 2) : new RectF(1, 1, size - 2, size - 2);
                DrawText(g, label, fs, fg, rect, hasIcon ? 2 : 1);
            }
        }
    }

    /// <summary>
    /// Dünner Rahmen (Deck-Einstellung „Buttonrahmen anzeigen“) direkt am Rand der abgerundeten Tastenform.
    /// Farbe aus <c>frame_color</c> (#RRGGBB, Deck-Einstellung „Rahmenfarbe“), sonst dunkelgrau.
    /// </summary>
    static void DrawFrame(IntPtr g, JsonObject? spec, int size)
    {
        if (spec?["frame"] is not JsonValue fr || !fr.TryGetValue<bool>(out var frame) || !frame) return;
        float t = Math.Max(1.5f, size / 60f);   // Strichstärke (144 px → 2,4 px)
        var path = RoundedPath(size, t / 2);    // ganz am Rand, Strich liegt vollständig im Bild
        uint color = 0xFF5A5A5A;
        if ((string?)spec["frame_color"] is { Length: 7 } fc && fc[0] == '#' && uint.TryParse(fc[1..], System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            color = 0xFF000000 | rgb;
        GdipCreatePen1(color, t, 2 /* Pixel */, out var pen);
        // Runde Taste (erweiterter Game-Modus): Kreis statt abgerundetem Quadrat
        if (spec["frame_round"] is JsonValue rv && rv.TryGetValue<bool>(out var round) && round)
            GdipDrawEllipse(g, pen, t / 2, t / 2, size - t, size - t);
        else GdipDrawPath(g, pen, path);
        GdipDeletePen(pen);
        GdipDeletePath(path);
    }

    /// <summary>Kalibrierbild: Nummer, gelber Pfeil oben, rote Ecke oben links.</summary>
    public static byte[] CalibrationJpeg(int n, DeviceConfig d)
    {
        lock (Lock)
        {
            int s = d.ImageSize;
            var bmp = NewCanvas(s, 0xFF0B3D91, out var g);
            try
            {
                GdipCreateSolidFill(0xFFFFCC00, out var yellow);
                GdipFillPolygonI(g, yellow, [s / 2, 3, s / 2 - 10, 18, s / 2 + 10, 18], 3, 0);
                GdipDeleteBrush(yellow);
                GdipCreateSolidFill(0xFFFF3030, out var red);
                GdipFillRectangleI(g, red, 0, 0, 9, 9);
                GdipDeleteBrush(red);
                DrawText(g, n.ToString(), s / 2f, 0xFFFFFFFF, new RectF(0, s * 0.15f, s, s * 0.85f), 1);
                return Encode(bmp, d);
            }
            finally { GdipDeleteGraphics(g); GdipDisposeImage(bmp); }
        }
    }

    /// <summary>
    /// Startbild einer Taste: rot mit Verlauf (links oben heller), optional ein Buchstabe oder das BullDeck-Logo (♉).
    /// </summary>
    public static byte[] SplashJpeg(string? letter, bool logo, DeviceConfig d)
    {
        lock (Lock)
        {
            int s = d.ImageSize;
            var bmp = NewCanvas(s, 0xFFC8102E, out var g);
            try
            {
                var p1 = new PointF(0, 0); var p2 = new PointF(s, s);
                GdipCreateLineBrush(ref p1, ref p2, 0xFFE8475F, 0xFFB00D27, 0, out var grad);
                GdipFillRectangleI(g, grad, 0, 0, s, s);
                GdipDeleteBrush(grad);
                if (logo) DrawLogo(g, s);
                else if (!string.IsNullOrEmpty(letter)) DrawText(g, letter, s * 0.58f, 0xFFFFFFFF, new RectF(0, 0, s, s * 1.04f), 1);
                return Encode(bmp, d);
            }
            finally { GdipDeleteGraphics(g); GdipDisposeImage(bmp); }
        }
    }

    /// <summary>Das Logo aus bulldeck.ico (Stier-Zeichen ♉ als Linien), mittig auf einer Taste der Größe s.</summary>
    static void DrawLogo(IntPtr g, int s)
    {
        // Maße im 256er-Raster des Programmsymbols; das Zeichen nimmt dort 127 px Höhe ein
        float k = s * 0.64f / 127f;
        float ox = s / 2f - 128 * k, oy = s / 2f - 120.5f * k;
        GdipCreatePen1(0xFFFFFFFF, 16 * k, 2 /* Pixel */, out var pen);
        GdipSetPenStartCap(pen, 2); GdipSetPenEndCap(pen, 2);   // runde Enden
        const float hr = 54.7f, hy = 45.3f, rr = 31f, ry = 145f;
        GdipDrawArc(g, pen, ox + (128 - hr) * k, oy + (hy - hr) * k, 2 * hr * k, 2 * hr * k, 21, 138);
        GdipDrawEllipse(g, pen, ox + (128 - rr) * k, oy + (ry - rr) * k, 2 * rr * k, 2 * rr * k);
        GdipDeletePen(pen);
    }

    static byte[] Encode(IntPtr bmp, DeviceConfig d)
    {
        // Drehung im Uhrzeigersinn, dann Spiegelung (RotateFlipType-Werte von GDI+).
        int rot = ((d.Rotate % 360) + 360) % 360 / 90;
        if (rot != 0) GdipImageRotateFlip(bmp, rot);
        if (d.FlipH) GdipImageRotateFlip(bmp, 4);
        if (d.FlipV) GdipImageRotateFlip(bmp, 6);

        foreach (var q in new[] { 90, 70, 50, 30 })
        {
            var data = SaveJpeg(bmp, q);
            if (data.Length <= 60000) return data;
        }
        throw new InvalidOperationException("Bild zu groß");
    }

    /// <summary>
    /// Bild (JPEG/PNG) für die Vollbild-Anzeige am Tablet verkleinern: höchstens maxW × maxH, JPEG-Qualität 70
    /// (kleiner, damit Bluetooth nicht verstopft). null, wenn die Daten kein lesbares Bild sind.
    /// </summary>
    public static byte[]? ScaleForTablet(byte[] image, int maxW, int maxH)
    {
        lock (Lock)
        {
            EnsureStarted();
            var tmp = Path.Combine(Path.GetTempPath(), $"bulldeck_fs_{Environment.ProcessId}_{Environment.CurrentManagedThreadId}.img");
            IntPtr src = IntPtr.Zero, dst = IntPtr.Zero, g = IntPtr.Zero;
            try
            {
                File.WriteAllBytes(tmp, image);
                if (GdipCreateBitmapFromFile(tmp, out src) != 0 || src == IntPtr.Zero) return null;
                GdipGetImageWidth(src, out var w); GdipGetImageHeight(src, out var h);
                if (w == 0 || h == 0 || w > 8000 || h > 8000) return null;
                double k = Math.Min(1.0, Math.Min((double)maxW / w, (double)maxH / h));
                int nw = Math.Max(1, (int)Math.Round(w * k)), nh = Math.Max(1, (int)Math.Round(h * k));
                Check(GdipCreateBitmapFromScan0(nw, nh, 0, PixelFormat32bppARGB, IntPtr.Zero, out dst), "Bitmap");
                Check(GdipGetImageGraphicsContext(dst, out g), "Graphics");
                GdipSetInterpolationMode(g, 7 /* HighQualityBicubic */);
                GdipDrawImageRectI(g, src, 0, 0, nw, nh);
                GdipDeleteGraphics(g); g = IntPtr.Zero;
                return SaveJpeg(dst, 70);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException) { return null; }
            finally
            {
                if (g != IntPtr.Zero) GdipDeleteGraphics(g);
                if (dst != IntPtr.Zero) GdipDisposeImage(dst);
                if (src != IntPtr.Zero) GdipDisposeImage(src);
                try { File.Delete(tmp); } catch (IOException) { }
            }
        }
    }

    static byte[] SaveJpeg(IntPtr bmp, int quality)
    {
        // EncoderParameters { UINT Count; EncoderParameter { GUID; ULONG n; ULONG type; void* value } }
        int ps = 16 + 4 + 4 + IntPtr.Size;
        IntPtr prm = Marshal.AllocHGlobal(IntPtr.Size + ps), val = Marshal.AllocHGlobal(4);
        var tmp = Path.Combine(Path.GetTempPath(), $"bulldeck_{Environment.ProcessId}_{Environment.CurrentManagedThreadId}.jpg");
        try
        {
            Marshal.WriteInt32(val, quality);
            Marshal.WriteInt64(prm, 0);
            Marshal.WriteInt32(prm, 1);
            var p = prm + IntPtr.Size;               // Ausrichtung des Arrays nach UINT Count
            Marshal.StructureToPtr(QualityParam, p, false);
            Marshal.WriteInt32(p + 16, 1);
            Marshal.WriteInt32(p + 20, 4);           // EncoderParameterValueTypeLong
            Marshal.WriteIntPtr(p + 24, val);
            var clsid = JpegEncoder;
            Check(GdipSaveImageToFile(bmp, tmp, ref clsid, prm), "JPEG-Speichern");
            return File.ReadAllBytes(tmp);
        }
        finally
        {
            Marshal.FreeHGlobal(prm); Marshal.FreeHGlobal(val);
            try { File.Delete(tmp); } catch (IOException) { }
        }
    }
}
