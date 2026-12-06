using System.IO.Compression;
using System.Text.RegularExpressions;

namespace BullDeck;

/// <summary>
/// Plugin-Pakete entpacken: „.streamDeckPlugin“ (Stream Deck/OpenDeck) und „.zip“ sind ZIP-Archive,
/// die einen Ordner „&lt;uuid&gt;.sdPlugin“ mit manifest.json enthalten.
/// </summary>
public static class PluginPackage
{
    const long MaxUnpacked = 1L << 30;      // 1 GB
    const int MaxEntries = 50_000;
    static readonly Regex FolderName = new(@"^[\w.\-]+\.sdPlugin$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Entpackt das Paket in einen neuen Ordner unter <paramref name="stagingRoot"/> und gibt den Pfad
    /// des Plugin-Ordners („…\&lt;uuid&gt;.sdPlugin“) zurück. Wirft <see cref="InvalidDataException"/> mit
    /// einer verständlichen Meldung, wenn es kein Plugin ist.
    /// </summary>
    public static string Extract(byte[] data, string fileName, string stagingRoot)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read); }
        catch (InvalidDataException) { throw new InvalidDataException("Die Datei ist kein Plugin-Paket (.streamDeckPlugin oder .zip)."); }
        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("Das Paket enthält zu viele Dateien.");
            string N(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');

            // Plugin-Ordner finden: der flachste „….sdPlugin/manifest.json“
            var manifests = zip.Entries.Select(N)
                .Where(n => n.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) || n.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase))
                .Select(n => n[..^"manifest.json".Length])
                .OrderBy(prefix => prefix.Count(c => c == '/'))
                .ToList();
            string? prefix = manifests.FirstOrDefault(m => m.Length > 0 && FolderName.IsMatch(m.TrimEnd('/').Split('/')[^1]));
            string folder;
            if (prefix != null) folder = prefix.TrimEnd('/').Split('/')[^1];
            else if (manifests.Contains(""))
            {
                // manifest.json liegt direkt im Archiv: Ordnername aus dem Dateinamen ableiten
                prefix = "";
                var stem = Path.GetFileNameWithoutExtension(fileName);
                folder = stem.EndsWith(".sdPlugin", StringComparison.OrdinalIgnoreCase) ? stem : stem + ".sdPlugin";
                if (!FolderName.IsMatch(folder)) throw new InvalidDataException("Aus dem Dateinamen lässt sich keine Plugin-Kennung ableiten.");
            }
            else throw new InvalidDataException("Im Paket ist kein Plugin (Ordner „….sdPlugin“ mit manifest.json).");

            var target = Path.Combine(stagingRoot, ".import-" + Guid.NewGuid().ToString("N")[..12], folder);
            var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(target);
            long total = 0;
            foreach (var e in zip.Entries)
            {
                var n = N(e);
                if (!n.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rel = n[prefix.Length..];
                if (rel.Length == 0) continue;
                var dest = Path.GetFullPath(Path.Combine(target, rel));
                // Schutz gegen „../“ im Archiv (Zip-Slip)
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Das Paket enthält ungültige Pfade.");
                if (rel.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
                total += e.Length;
                if (total > MaxUnpacked) throw new InvalidDataException("Das Paket ist entpackt größer als 1 GB.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, overwrite: true);
            }
            return target;
        }
    }

    /// <summary>Ordner löschen; versucht es ein paar Mal, weil beendete Prozesse ihre Dateien kurz noch sperren.</summary>
    public static bool TryDelete(string dir)
    {
        for (int i = 0; i < 12; i++)
        {
            try
            {
                if (!Directory.Exists(dir)) return true;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(dir, recursive: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        return !Directory.Exists(dir);
    }
}
