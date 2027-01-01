using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>
/// „Konfiguration auch am Tablet speichern“ (Tablet-Decks, decks[].store_on_tablet).
///
/// Jede Änderung am Deck bekommt einen Zeitstempel (decks[].config_time, Unix-ms; erkannt über config_hash der
/// Inhalte) und geht zusätzlich ans Tablet: BullDeck → Tablet {t: "cfg", time, data}. data = Raster, Seiten,
/// Startseite, Rahmen/Farben, Ausrichtung und eigene Icons (Base64, zusammen ≤ 2,5 MB, sonst ohne die größten).
/// Beim Verbinden meldet das Tablet im hello „cfgTime“: Tablet neuer → BullDeck fordert sie an ({t: "cfgGet"}) und
/// übernimmt sie (vorher Sicherung der config.json), PC neuer → BullDeck schickt seine. Es gilt die neuere Fassung.
/// </summary>
public sealed partial class DeckApp
{
    const int TabletCfgBudget = 2_500_000;
    static readonly string[] TabletCfgFields = ["rows", "cols", "key_size", "pages", "start_page", "frame", "frameColor", "keyColor", "orientation"];

    static bool StoreOnTablet(DeckDef d) => d.Type == DeckDef.Tablet && (bool?)d.Node["store_on_tablet"] == true;

    static string ContentHash(DeckDef d)
    {
        var o = new JsonObject();
        foreach (var f in TabletCfgFields) if (d.Node[f] != null) o[f] = d.Node[f]!.DeepClone();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString())))[..16];
    }

    /// <summary>Vor dem Speichern: geänderte Tablet-Decks bekommen einen neuen Zeitstempel. Liefert deren Kennungen.</summary>
    List<string> StampTabletConfigs()
    {
        var changed = new List<string>();
        foreach (var d in Cfg.Decks.Where(StoreOnTablet))
        {
            var h = ContentHash(d);
            if ((string?)d.Node["config_hash"] == h && d.Node["config_time"] != null) continue;
            d.Node["config_hash"] = h;
            d.Node["config_time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            changed.Add(d.Id);
        }
        return changed;
    }

    /// <summary>Nach dem Speichern: geänderte Decks gesammelt (1,5 s) ans Tablet schicken.</summary>
    readonly HashSet<string> _cfgPending = [];
    void ScheduleTabletPush(List<string> decks)
    {
        if (decks.Count == 0) return;
        bool start;
        lock (_cfgPending) { start = _cfgPending.Count == 0; foreach (var d in decks) _cfgPending.Add(d); }
        if (!start) return;
        Task.Delay(1500).ContinueWith(_ =>
        {
            List<string> todo;
            lock (_cfgPending) { todo = _cfgPending.ToList(); _cfgPending.Clear(); }
            foreach (var id in todo) PushTabletConfig(id);
        });
    }

    void PushTabletConfig(string deckId)
    {
        JsonObject data; long time;
        lock (_sync)
        {
            if (Cfg.FindDeck(deckId) is not { } d || !StoreOnTablet(d) || Tablets?.IsConnected(deckId) != true) return;
            time = (long?)d.Node["config_time"] ?? 0;
            if (time == 0) return;
            data = TabletSnapshot(d);
        }
        if (Tablets?.SendConfig(deckId, time, data) == true)
            Log.Info($"Konfiguration von Deck „{deckId}“ am Tablet gespeichert ({data.ToJsonString().Length / 1024} KB)");
    }

    JsonObject TabletSnapshot(DeckDef d)
    {
        var o = new JsonObject { ["format"] = "bulldeck-deck", ["version"] = 1 };
        foreach (var f in TabletCfgFields) if (d.Node[f] != null) o[f] = d.Node[f]!.DeepClone();
        // Eigene Icons mitnehmen, kleinste zuerst, bis das Budget voll ist
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, _, k) in d.AllKeys())
            if ((string?)k?["icon"] is { Length: > 0 } ic && ic != NoIcon && !files.ContainsKey(ic))
            {
                var f = Path.IsPathRooted(ic) ? ic : Path.Combine(_baseDir, ic);
                if (File.Exists(f)) files[ic] = f;
            }
        var icons = new JsonObject();
        long used = 0;
        foreach (var (ic, f) in files.OrderBy(kv => new FileInfo(kv.Value).Length))
        {
            var len = new FileInfo(f).Length * 4 / 3 + 64;
            if (used + len > TabletCfgBudget) { Log.Info($"Tablet-Konfiguration: Icon „{ic}“ zu groß, nicht mitgespeichert"); continue; }
            try { icons[ic] = Convert.ToBase64String(File.ReadAllBytes(f)); used += len; } catch { }
        }
        o["icons"] = icons;
        return o;
    }

    /// <summary>Tablet verbunden: die neuere Fassung gilt.</summary>
    void OnTabletAssigned(string deckId, long tabletTime)
    {
        long pcTime;
        lock (_sync)
        {
            if (Cfg.FindDeck(deckId) is not { } d || !StoreOnTablet(d)) return;
            pcTime = (long?)d.Node["config_time"] ?? 0;
            // Weder hier noch am Tablet eine Fassung: jetzt stempeln und schicken
            if (pcTime == 0 && tabletTime == 0) { d.Node.Remove("config_time"); SaveConfig(); return; }
        }
        if (tabletTime > pcTime) { Log.Info($"Tablet hat eine neuere Konfiguration für Deck „{deckId}“ – wird geholt"); Tablets?.RequestConfig(deckId); }
        else if (tabletTime < pcTime) PushTabletConfig(deckId);
    }

    /// <summary>Konfiguration vom Tablet übernehmen, wenn sie neuer ist als die am PC.</summary>
    void OnTabletConfig(string deckId, long time, JsonObject data)
    {
        DeckView? v;
        lock (_sync)
        {
            if (Cfg.FindDeck(deckId) is not { } d || !StoreOnTablet(d)) return;
            if (time <= ((long?)d.Node["config_time"] ?? 0)) return;
            if ((string?)data["format"] != "bulldeck-deck" || data["pages"] is not JsonObject pages || pages.Count == 0) { Log.Warn("Tablet-Konfiguration ungültig – verworfen"); return; }
            int rows = (int?)data["rows"] ?? d.Rows, cols = (int?)data["cols"] ?? d.Cols;
            if (CheckGrid(rows, cols, null, true) is { } err) { Log.Warn("Tablet-Konfiguration: " + err); return; }
            var start = (string?)data["start_page"] ?? d.StartPage;
            if (pages[start] is not JsonObject) start = pages.First().Key;

            // Sicherung der bisherigen config.json
            try
            {
                var bak = Path.Combine(_dataDir, $"config-sicherung-vor-tablet-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");
                File.Copy(_configPath, bak, true);
            }
            catch (Exception e) { Log.Warn("Sicherung vor Tablet-Konfiguration: " + e.Message); }

            var iconMap = InstallTabletIcons(data["icons"] as JsonObject);
            var newPages = (JsonObject)pages.DeepClone();
            foreach (var (_, pg) in newPages)
                foreach (var (_, k) in (pg?["keys"] as JsonObject) ?? new JsonObject())
                    if (k is JsonObject ko && (string?)ko["icon"] is { } ic && iconMap.TryGetValue(ic, out var ni)) ko["icon"] = ni;
            d.Node["pages"] = newPages;
            d.Node["start_page"] = start;
            foreach (var f in new[] { "frame", "frameColor", "keyColor", "orientation", "key_size" })
                if (data[f] != null) d.Node[f] = data[f]!.DeepClone(); else if (f != "key_size") d.Node.Remove(f);
            Cfg.UpdateDeck(d, null, rows, cols, null);
            var nd = Cfg.FindDeck(deckId)!;
            nd.Node["config_time"] = time;
            nd.Node["config_hash"] = ContentHash(nd);
            SaveConfig();
            UpdatePluginDevices();
            SyncViews();
            v = View(deckId);
            if (v != null) { v.Shown.Clear(); v.Page = nd.HasPage(v.Page) ? v.Page : nd.StartPage; }
            SyncInstances();
            Log.Info($"Konfiguration von Deck „{deckId}“ vom Tablet übernommen ({newPages.Count} Seite(n))");
        }
        Tablets?.Reassign();
        if (v != null) RenderPage(v);
        NotifyGui(new JsonObject { ["event"] = "decks" });
    }

    /// <summary>
    /// POST /api/tablet/adopt {id, deck?} – Konfiguration eines zugelassenen Tablets, das hier noch keinem Deck zugeordnet ist,
    /// als neues Tablet-Deck übernehmen (Raster, Menüs, Tasten, Icons), Tablet zuordnen, Häkchen setzen.
    /// </summary>
    HttpResponse AdoptTabletConfig(JsonObject body)
    {
        var id = ((string?)body["id"] ?? "").Trim();
        if (id.Length == 0) return HttpResponse.Text("id fehlt", 400);
        var got = Tablets?.FetchConfig(id);
        if (got?["data"] is not JsonObject data || (long?)got["time"] is not long time || time <= 0)
            return HttpResponse.Text("Das Tablet hat keine Konfiguration geschickt – ist es noch verbunden?", 409);
        if ((string?)data["format"] != "bulldeck-deck" || data["pages"] is not JsonObject pages || pages.Count == 0)
            return HttpResponse.Text("Die Konfiguration am Tablet ist ungültig.", 409);
        int rows = (int?)data["rows"] ?? 3, cols = (int?)data["cols"] ?? 5;
        if (CheckGrid(rows, cols, null, true) is { } err) return HttpResponse.Text(err, 409);
        DeckView v;
        lock (_sync)
        {
            var name = Tablets?.Tablets().FirstOrDefault(t => t.id == id).name ?? "Tablet";
            var d = Cfg.AddDeck(name, DeckDef.Tablet, rows, cols, (int?)data["key_size"] ?? DeckDef.DefaultKeySize);
            AssignTablet(d, new JsonObject { ["tablet"] = id });
            var iconMap = InstallTabletIcons(data["icons"] as JsonObject);
            var newPages = (JsonObject)pages.DeepClone();
            foreach (var (_, pg) in newPages)
                foreach (var (_, k) in (pg?["keys"] as JsonObject) ?? new JsonObject())
                    if (k is JsonObject ko && (string?)ko["icon"] is { } ic && iconMap.TryGetValue(ic, out var ni)) ko["icon"] = ni;
            d.Node["pages"] = newPages;
            var start = (string?)data["start_page"] ?? "";
            d.Node["start_page"] = newPages[start] is JsonObject ? start : newPages.First().Key;
            foreach (var f in new[] { "frame", "frameColor", "keyColor", "orientation" }) if (data[f] != null) d.Node[f] = data[f]!.DeepClone();
            d.Node["store_on_tablet"] = true;
            Cfg.UpdateDeck(d, null, rows, cols, null);
            var nd = Cfg.FindDeck(d.Id)!;
            nd.Node["config_time"] = time;
            nd.Node["config_hash"] = ContentHash(nd);
            SaveConfig();
            UpdatePluginDevices();
            SyncViews();
            UpdateWindows();
            v = _views[nd.Id];
            Log.Info($"Tablet-Deck „{name}“ aus der Konfiguration am Tablet angelegt ({newPages.Count} Seite(n))");
        }
        Tablets?.Reassign();
        RenderPage(v);
        lock (_sync) return HttpResponse.Json(State(v).ToJsonString());
    }

    /// <summary>Icons vom Tablet speichern. Gleicher Pfad mit gleichem Inhalt bleibt; sonst icons\tablet\…</summary>
    Dictionary<string, string> InstallTabletIcons(JsonObject? icons)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (icons == null) return map;
        foreach (var (ic, b64node) in icons)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String((string?)b64node ?? ""); } catch { continue; }
            if (bytes.Length == 0 || bytes.Length > MaxIconBytes) continue;
            var rel = ic.Replace('\\', '/');
            bool safe = !Path.IsPathRooted(ic) && rel.StartsWith("icons/", StringComparison.OrdinalIgnoreCase) && !rel.Split('/').Contains("..");
            var target = safe ? Path.Combine(_baseDir, rel) : null;
            try
            {
                if (target != null && File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) continue;   // schon da
                if (target == null || File.Exists(target))
                {
                    var name = string.Concat(Path.GetFileName(rel).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                    if (name.Length == 0) name = "icon.png";
                    var dir = Path.Combine(_baseDir, "icons", "tablet");
                    target = Path.Combine(dir, name);
                    for (int i = 2; File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes); i++)
                        target = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} {i}{Path.GetExtension(name)}");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
                var newRel = Path.GetRelativePath(_baseDir, target).Replace('\\', '/');
                if (!newRel.Equals(ic, StringComparison.OrdinalIgnoreCase)) map[ic] = newRel;
            }
            catch (Exception e) { Log.Warn($"Icon vom Tablet: {e.Message}"); }
        }
        return map;
    }
}
