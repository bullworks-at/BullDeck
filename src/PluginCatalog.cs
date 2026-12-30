using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BullDeck;

/// <summary>
/// Übersicht der öffentlich auf GitHub verfügbaren BullWorks-Plugins (Benutzer „bullworks-at“, Repositorys „BullDeck-…“
/// mit einem Release, das eine Datei „*.streamDeckPlugin“ enthält). Nur auf Knopfdruck abgefragt, 10 Minuten gemerkt.
/// Installiert wird nur aus genau diesen Repositorys und nur Dateien von github.com/bullworks-at/….
/// </summary>
public sealed class PluginCatalog
{
    public const string Owner = "bullworks-at";
    static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(10);
    /// <summary>Repositorys, die keine Plugins sind.</summary>
    static readonly HashSet<string> NotPlugins = new(StringComparer.OrdinalIgnoreCase) { "BullDeck", "BullDeck-tablet" };
    static readonly Regex Name = new(@"^BullDeck-[\w.-]+$", RegexOptions.IgnoreCase);

    public sealed record Entry(string Repo, string Title, string Description, string Version, string AssetUrl, string AssetName, string ReleaseUrl);

    readonly object _lock = new();
    List<Entry>? _entries;
    DateTime _at;

    /// <summary>Alle Plugins auf GitHub (aus dem Merker, falls jünger als 10 Minuten).</summary>
    public async Task<List<Entry>> GetAsync(bool refresh)
    {
        lock (_lock) if (!refresh && _entries != null && DateTime.Now - _at < CacheTime) return _entries;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BullDeck", Updater.CurrentVersion));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var rr = await http.GetAsync($"https://api.github.com/users/{Owner}/repos?per_page=100&type=owner&sort=full_name");
        if (!rr.IsSuccessStatusCode)
            throw new HttpRequestException((int)rr.StatusCode == 403 ? "GitHub hat zu viele Anfragen gemeldet – bitte in einer Stunde nochmal versuchen." : $"GitHub antwortet mit {(int)rr.StatusCode}.");
        var repos = (JsonNode.Parse(await rr.Content.ReadAsStringAsync()) as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(r => (string?)r["name"] is { } n && Name.IsMatch(n) && !NotPlugins.Contains(n)
                        && (bool?)r["private"] != true && (bool?)r["fork"] != true && (bool?)r["archived"] != true)
            .ToList();

        var list = new List<Entry>();
        foreach (var r in repos)
        {
            var name = (string)r["name"]!;
            try
            {
                using var rel = await http.GetAsync($"https://api.github.com/repos/{Owner}/{name}/releases/latest");
                if (!rel.IsSuccessStatusCode) continue;      // noch kein Release
                var j = JsonNode.Parse(await rel.Content.ReadAsStringAsync());
                var asset = (j?["assets"] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(a => ((string?)a["name"] ?? "").EndsWith(".streamDeckPlugin", StringComparison.OrdinalIgnoreCase));
                var url = (string?)asset?["browser_download_url"];
                if (asset == null || url == null || !TrustedAsset(url, name)) continue;
                var tag = ((string?)j!["tag_name"] ?? "").Trim().TrimStart('v', 'V');
                list.Add(new Entry($"{Owner}/{name}", Title(name), ((string?)r["description"] ?? "").Trim(), tag,
                    url, (string)asset["name"]!, (string?)j["html_url"] ?? $"https://github.com/{Owner}/{name}"));
            }
            catch (Exception e) { Log.Debug($"Plugin-Katalog {name}: {e.Message}"); }
        }
        lock (_lock) { _entries = list; _at = DateTime.Now; }
        Log.Info($"Plugin-Katalog: {list.Count} Plugins von {Owner} auf GitHub");
        return list;
    }

    /// <summary>Eintrag aus dem Merker (für die Installation nicht neu abfragen).</summary>
    public Entry? Find(string repo) { lock (_lock) return _entries?.FirstOrDefault(e => string.Equals(e.Repo, repo, StringComparison.OrdinalIgnoreCase)); }

    /// <summary>Nur Release-Dateien aus genau diesem Repository von bullworks-at.</summary>
    public static bool TrustedAsset(string url, string repoName) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && u.AbsolutePath.StartsWith($"/{Owner}/{repoName}/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// <summary>„BullDeck-sound-control“ → „Sound Control“.</summary>
    public static string Title(string repo)
    {
        var s = repo.StartsWith("BullDeck-", StringComparison.OrdinalIgnoreCase) ? repo[9..] : repo;
        return string.Join(' ', s.Split('-', '_').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    public static async Task<byte[]> DownloadAsync(Entry e)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BullDeck", Updater.CurrentVersion));
        return await http.GetByteArrayAsync(e.AssetUrl);
    }
}
