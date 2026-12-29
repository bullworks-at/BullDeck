using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BullDeck;

/// <summary>
/// Windows-Icons (.ico) für die Tasten: die größte und farbtiefste Größe wird als PNG im Cache abgelegt,
/// weil GDI+ bei .ico-Dateien sonst oft nur die erste (kleine) Größe lädt.
/// </summary>
public static class IconFiles
{
    /// <summary>Dateiendungen, die als Tasten-Icon gewählt werden können.</summary>
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".svg", ".xml"];

    /// <summary>
    /// Android-Vektorgrafik (.xml) als SVG-Datei daneben ablegen (gleicher Name, „.svg“, nicht überschreiben).
    /// Rückgabe: Pfad der SVG-Datei oder null, wenn die XML-Datei keine Vektorgrafik ist.
    /// </summary>
    public static string? XmlToSvgFile(string xmlPath, byte[]? content = null)
    {
        var text = content != null ? Encoding.UTF8.GetString(content) : File.ReadAllText(xmlPath);
        if (VectorDrawable.ToSvg(text) is not { } svg) return null;
        var dir = Path.GetDirectoryName(xmlPath)!;
        var baseName = Path.GetFileNameWithoutExtension(xmlPath);
        var target = Path.Combine(dir, baseName + ".svg");
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{baseName} {i}.svg");
        Directory.CreateDirectory(dir);
        File.WriteAllText(target, svg);
        return target;
    }

    /// <summary>PNG-Datei für ein .ico (aus dem Cache oder neu erzeugt). null, wenn die Datei kein gültiges Icon ist.</summary>
    public static string? IcoAsPng(string icoPath, string cacheDir)
    {
        try
        {
            var info = new FileInfo(icoPath);
            if (!info.Exists) return null;
            var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..24];
            var png = Path.Combine(cacheDir, "ico-" + key + ".png");
            if (!File.Exists(png))
            {
                var bytes = BestImageAsPng(File.ReadAllBytes(icoPath));
                if (bytes == null) return null;
                Directory.CreateDirectory(cacheDir);
                File.WriteAllBytes(png, bytes);
            }
            return png;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException)
        {
            Log.Warn($"Icon nicht lesbar: {icoPath}: {e.Message}");
            return null;
        }
    }

    /// <summary>Größtes Bild eines .ico als PNG. PNG-Einträge werden unverändert übernommen, Bitmap-Einträge umgewandelt.</summary>
    public static byte[]? BestImageAsPng(byte[] ico)
    {
        var s = ico.AsSpan();
        if (s.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(s[2..]) != 1) return null;   // Typ 1 = Icon
        int count = BinaryPrimitives.ReadUInt16LittleEndian(s[4..]);
        int best = -1; long bestScore = -1;
        for (int i = 0; i < count; i++)
        {
            int e = 6 + i * 16;
            if (e + 16 > s.Length) break;
            int w = s[e] == 0 ? 256 : s[e];
            int bpp = BinaryPrimitives.ReadUInt16LittleEndian(s[(e + 6)..]);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(e + 8)..]);
            int off = (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(e + 12)..]);
            if (off < 0 || size <= 0 || off + size > s.Length) continue;
            if (IsPng(s.Slice(off, size))) bpp = 32;
            long score = (long)w * 1000 + bpp;
            if (score > bestScore) { bestScore = score; best = i; }
        }
        if (best < 0) return null;
        int be = 6 + best * 16;
        var data = s.Slice((int)BinaryPrimitives.ReadUInt32LittleEndian(s[(be + 12)..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(be + 8)..]));
        if (IsPng(data)) return data.ToArray();
        return DibToPng(data);
    }

    static bool IsPng(ReadOnlySpan<byte> d) => d.Length > 8 && d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G';

    /// <summary>Icon-Bitmap (BITMAPINFOHEADER, Farbbild + 1-Bit-Maske, von unten nach oben) in RGBA umwandeln.</summary>
    static byte[]? DibToPng(ReadOnlySpan<byte> d)
    {
        if (d.Length < 40) return null;
        int hdr = (int)BinaryPrimitives.ReadUInt32LittleEndian(d);
        int w = BinaryPrimitives.ReadInt32LittleEndian(d[4..]);
        int h = BinaryPrimitives.ReadInt32LittleEndian(d[8..]) / 2;          // Höhe enthält Farbbild + Maske
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(d[14..]);
        int clrUsed = (int)BinaryPrimitives.ReadUInt32LittleEndian(d[32..]);
        if (w <= 0 || h <= 0 || w > 1024 || h > 1024 || bpp is not (1 or 4 or 8 or 24 or 32)) return null;
        int palCount = bpp <= 8 ? (clrUsed > 0 ? clrUsed : 1 << bpp) : 0;
        int pal = hdr, pix = hdr + palCount * 4;
        int stride = (w * bpp + 31) / 32 * 4, maskStride = (w + 31) / 32 * 4;
        int mask = pix + stride * h;
        bool hasMask = mask + maskStride * h <= d.Length;
        if (pix + stride * h > d.Length) return null;

        var rgba = new byte[w * h * 4];
        bool anyAlpha = false;
        for (int y = 0; y < h; y++)
        {
            int row = pix + (h - 1 - y) * stride;
            for (int x = 0; x < w; x++)
            {
                byte r, g, b, a = 255;
                switch (bpp)
                {
                    case 32: b = d[row + x * 4]; g = d[row + x * 4 + 1]; r = d[row + x * 4 + 2]; a = d[row + x * 4 + 3]; if (a != 0) anyAlpha = true; break;
                    case 24: b = d[row + x * 3]; g = d[row + x * 3 + 1]; r = d[row + x * 3 + 2]; break;
                    default:
                    {
                        int bitPos = x * bpp, idx = (d[row + bitPos / 8] >> (8 - bpp - bitPos % 8)) & ((1 << bpp) - 1);
                        int p = pal + idx * 4;
                        b = d[p]; g = d[p + 1]; r = d[p + 2];
                        break;
                    }
                }
                int o = (y * w + x) * 4;
                rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = a;
            }
        }
        // Ohne eigenen Alphakanal bestimmt die 1-Bit-Maske die Transparenz (1 = durchsichtig)
        if (!anyAlpha && hasMask)
            for (int y = 0; y < h; y++)
            {
                int row = mask + (h - 1 - y) * maskStride;
                for (int x = 0; x < w; x++)
                    rgba[(y * w + x) * 4 + 3] = ((d[row + x / 8] >> (7 - x % 8)) & 1) == 1 ? (byte)0 : (byte)255;
            }
        return EncodePng(w, h, rgba);
    }

    /// <summary>Einfacher PNG-Encoder (RGBA, 8 Bit, ohne Filter).</summary>
    public static byte[] EncodePng(int w, int h, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 6;                     // 8 Bit, RGBA
        Chunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
                for (int y = 0; y < h; y++)
                {
                    z.WriteByte(0);                        // Filter: keiner
                    z.Write(rgba, y * w * 4, w * 4);
                }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var td = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, td);
        data.CopyTo(td, 4);
        s.Write(td);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc32(td));
        s.Write(len);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
