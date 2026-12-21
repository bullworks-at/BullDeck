using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BullDeck;

/// <summary>
/// Sucht beim Start von BullDeck nach neuen Versionen, höchstens einmal pro Woche, der installierten Plugins. Quelle ist das GitHub-Repository aus
/// dem Feld „URL“ im Manifest (https://github.com/owner/repo); verglichen wird mit dem neuesten Release, der eine
/// Datei „*.streamDeckPlugin“ enthält. Installiert wird nur auf Knopfdruck (<see cref="DownloadAsync"/>).
/// Ergebnis (neueste Version je Plugin) und Zeitpunkt liegen in bulldeck-data\plugin-updates.json und gelten bis zur
/// nächsten Prüfung – auch über Neustarts hinweg.
/// </summary>
public sealed class PluginUpdates
{
    static readonly TimeSpan Interval = TimeSpan.FromDays(7);
    static readonly Regex GitHubRepo = new(@"^https?://(www\.)?github\.com/(?<o>[\w.-]+)/(?<r>[\w.-]+?)(\.git)?/?(\?.*|#.*)?$", RegexOptions.IgnoreCase);

    public sealed record Info(string Version, string AssetUrl, string AssetName, string ReleaseUrl);

    readonly string _file = Path.Combine(AppPaths.DataRoot, "bulldeck-data", "plugin-updates.json");
    readonly object _lock = new();
    Dictionary<string, Info> _latest = new(StringComparer.OrdinalIgnoreCase);
    DateTime? _checked;
    public bool Checking { get; private set; }

    public PluginUpdates() => Load();

    /// <summary>„owner/repo“ aus einer GitHub-Adresse, sonst null.</summary>
    public static string? RepoOf(string? url) =>
        url != null && GitHubRepo.Match(url.Trim()) is { Success: true } m ? $"{m.Groups["o"].Value}/{m.Groups["r"].Value}" : null;

    /// <summary>Neuere Version für dieses Plugin, sonst null.</summary>
    public Info? Available(Plugin p)
    {
        lock (_lock)
            return _latest.TryGetValue(p.Uuid, out var i) && Updater.Compare(i.Version, p.Version) > 0 ? i : null;
    }

    public DateTime? CheckedAt { get { lock (_lock) return _checked; } }

    /// <summary>Nur beim Start prüfen, und nur wenn die letzte Prüfung eine Woche oder länger her ist.</summary>
    public void CheckOnStart(Func<IReadOnlyList<Plugin>> plugins, Action onChange)
    {
        if (CheckedAt is { } t && DateTime.Now - t < Interval) return;   // gemerkte Versionen gelten weiter
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            await CheckAsync(plugins());
            onChange();
        });
    }

    /// <summary>Gemerkte neueste Version auf GitHub (aus der letzten Prüfung), sonst null.</summary>
    public string? Latest(Plugin p) { lock (_lock) return _latest.TryGetValue(p.Uuid, out var i) ? i.Version : null; }

    public async Task CheckAsync(IReadOnlyList<Plugin> plugins)
    {
        Checking = true;
        try
        {
            using var http = CreateHttp();
            // Bisher gemerkte Versionen behalten, falls GitHub für ein Plugin gerade nicht antwortet
            Dictionary<string, Info> found;
            lock (_lock) found = new Dictionary<string, Info>(_latest, StringComparer.OrdinalIgnoreCase);
            foreach (var p in plugins)
            {
                if (RepoOf(p.Url) is not { } repo) continue;
                try
                {
                    using var r = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest");
                    if (!r.IsSuccessStatusCode) { Log.Debug($"Plugin-Update {p.Name}: GitHub {(int)r.StatusCode}"); continue; }
                    var j = JsonNode.Parse(await r.Content.ReadAsStringAsync());
                    var tag = ((string?)j?["tag_name"] ?? "").Trim().TrimStart('v', 'V');
                    var asset = (j?["assets"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(a => ((string?)a["name"] ?? "").EndsWith(".streamDeckPlugin", StringComparison.OrdinalIgnoreCase));
                    if (tag.Length == 0 || asset == null) continue;
                    found[p.Uuid] = new Info(tag, (string)asset["browser_download_url"]!, (string)asset["name"]!, (string?)j!["html_url"] ?? p.Url!);
                }
                catch (Exception e) { Log.Debug($"Plugin-Update {p.Name}: {e.Message}"); }
            }
            lock (_lock) { _latest = found; _checked = DateTime.Now; }
            Save();
            Log.Info($"Plugin-Updates geprüft: {found.Count} Plugins mit Release auf GitHub.");
        }
        catch (Exception e) { Log.Warn("Plugin-Updates prüfen: " + e.Message); }
        finally { Checking = false; }
    }

    /// <summary>Paket der neuen Version laden.</summary>
    public static async Task<byte[]> DownloadAsync(Info i)
    {
        using var http = CreateHttp();
        http.Timeout = TimeSpan.FromMinutes(2);
        return await http.GetByteArrayAsync(i.AssetUrl);
    }

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BullDeck", Updater.CurrentVersion));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_file)) return;
            var j = JsonNode.Parse(File.ReadAllText(_file));
            if (DateTime.TryParse((string?)j?["checked"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) _checked = t;
            if (j?["plugins"] is JsonObject ps)
                foreach (var (uuid, n) in ps)
                    if (n is JsonObject o && (string?)o["version"] is { } v && (string?)o["asset"] is { } a)
                        _latest[uuid] = new Info(v, a, (string?)o["assetName"] ?? "plugin.streamDeckPlugin", (string?)o["release"] ?? "");
        }
        catch (Exception e) { Log.Debug("plugin-updates.json: " + e.Message); }
    }

    void Save()
    {
        try
        {
            JsonObject o;
            lock (_lock)
            {
                var ps = new JsonObject();
                foreach (var (uuid, i) in _latest)
                    ps[uuid] = new JsonObject { ["version"] = i.Version, ["asset"] = i.AssetUrl, ["assetName"] = i.AssetName, ["release"] = i.ReleaseUrl };
                o = new JsonObject { ["checked"] = _checked?.ToString("o"), ["plugins"] = ps };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { Log.Debug("plugin-updates.json speichern: " + e.Message); }
    }
}
