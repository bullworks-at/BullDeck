using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BullDeck;

public sealed class DeviceConfig
{
    public int? Vid, Pid;
    public int Brightness = 80, Rows = 3, Cols = 5, ImageSize = 85, Rotate;
    public bool FlipH, FlipV;
    public int[]? KeyMap, ImageMap;
    public double HeartbeatSeconds = 10, SleepAfterMinutes;
    public int Keys => Rows * Cols;
}

/// <summary>
/// config.json. Das Dokument wird als Ganzes gehalten (Root), damit die GUI Tasten ändern und
/// zurückschreiben kann, ohne unbekannte Felder zu verlieren.
///
/// Eine Taste ist ein Objekt unter pages.&lt;seite&gt;.keys.&lt;position&gt; (1 = oben links, zeilenweise):
///   "label", "icon", "bg", "fg", "font_size"  – Aussehen (Anzeigetext, Bild …)
///   "action": { "type": … }                   – eingebaute Aktion (url, hotkey, page, back, …)
///   "plugin": { "uuid": …, "settings": {…} }  – Aktion eines Plugins (Stream-Deck/OpenDeck-Format)
/// </summary>
public sealed class Config
{
    public JsonObject Root = new();
    public DeviceConfig Device = new();
    public JsonObject HomeAssistant = new();
    public string StartPage = "main";
    public int GuiPort = 28196;

    static readonly JsonDocumentOptions Opts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly JsonSerializerOptions WriteOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // Umlaute/Emojis lesbar lassen
    };

    static int? HexInt(JsonNode? n)
    {
        if (n is null) return null;
        if (n.GetValueKind() == JsonValueKind.Number) return n.GetValue<int>();
        var s = n.GetValue<string>().Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.Parse(s[2..], NumberStyles.HexNumber) : int.Parse(s);
    }

    public static Config Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Deaktivierte Plugins („disabled_plugins“: Kennungen). Sie werden nicht gestartet; ihre Tasten bleiben erhalten.</summary>
    public HashSet<string> DisabledPlugins =>
        Root["disabled_plugins"] is JsonArray a
            ? a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public void SetPluginDisabled(string uuid, bool disabled)
    {
        var set = DisabledPlugins;
        if (disabled) set.Add(uuid); else set.Remove(uuid);
        if (set.Count == 0) Root.Remove("disabled_plugins");
        else Root["disabled_plugins"] = new JsonArray(set.Order(StringComparer.OrdinalIgnoreCase).Select(s => (JsonNode)s).ToArray());
    }

    public static Config Parse(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: Opts)!.AsObject();
        var c = new Config { Root = root };
        if (root["device"] is JsonObject d)
        {
            var dc = c.Device;
            dc.Vid = HexInt(d["vid"]); dc.Pid = HexInt(d["pid"]);
            int I(string k, int def) => d[k] is { } v ? v.GetValue<int>() : def;
            bool B(string k) => d[k] is { } v && v.GetValue<bool>();
            double D(string k, double def) => d[k] is { } v ? v.GetValue<double>() : def;
            dc.Brightness = I("brightness", 80); dc.Rows = I("rows", 3); dc.Cols = I("cols", 5);
            dc.ImageSize = I("image_size", 85); dc.Rotate = I("rotate", 0);
            dc.FlipH = B("flip_h"); dc.FlipV = B("flip_v");
            dc.HeartbeatSeconds = D("heartbeat_s", 10); dc.SleepAfterMinutes = D("sleep_after_min", 0);
            if (d["key_map"] is JsonArray km) dc.KeyMap = km.Select(x => x!.GetValue<int>()).ToArray();
            if (d["image_map"] is JsonArray im) dc.ImageMap = im.Select(x => x!.GetValue<int>()).ToArray();
        }
        if (root["homeassistant"] is JsonObject ha) c.HomeAssistant = ha;
        if (root["gui_port"] is { } gp) c.GuiPort = gp.GetValue<int>();
        if (root["pages"] is not JsonObject) root["pages"] = new JsonObject();
        c.StartPage = (string?)root["start_page"] ?? c.PageNames.FirstOrDefault() ?? "main";
        c.EnsurePage(c.StartPage);
        return c;
    }

    JsonObject PagesNode => (JsonObject)Root["pages"]!;
    public IEnumerable<string> PageNames => PagesNode.Select(p => p.Key);
    public bool HasPage(string name) => PagesNode[name] is JsonObject;

    public JsonObject KeysOf(string page)
    {
        var p = EnsurePage(page);
        if (p["keys"] is not JsonObject keys) p["keys"] = keys = new JsonObject();
        return keys;
    }

    public JsonObject EnsurePage(string name)
    {
        if (PagesNode[name] is not JsonObject p) PagesNode[name] = p = new JsonObject { ["keys"] = new JsonObject() };
        return p;
    }

    public JsonObject? GetKey(string page, int pos) => HasPage(page) ? KeysOf(page)[pos.ToString()] as JsonObject : null;

    /// <summary>Taste setzen (null = leeren). Die Tasten bleiben nach Position sortiert.</summary>
    public void SetKey(string page, int pos, JsonObject? spec)
    {
        var keys = KeysOf(page);
        var all = keys.Select(kv => (kv.Key, Node: kv.Value)).ToList();
        foreach (var (k, _) in all) keys.Remove(k);
        all.RemoveAll(e => e.Key == pos.ToString());
        if (spec != null) all.Add((pos.ToString(), spec));
        foreach (var (k, v) in all.OrderBy(e => int.TryParse(e.Key, out var n) ? n : int.MaxValue))
            keys[k] = v;
    }

    /// <summary>Seiten, die eine Taste als Untermenü öffnet (auch in Aktionslisten).</summary>
    public static IEnumerable<string> PageTargets(JsonNode? key)
    {
        static IEnumerable<string> Walk(JsonNode? a)
        {
            if (a is JsonArray arr) { foreach (var x in arr) foreach (var n in Walk(x)) yield return n; }
            else if (a is JsonObject o)
            {
                if ((string?)o["type"] == "page" && (string?)o["page"] is { Length: > 0 } p) yield return p;
                if (o["actions"] is JsonArray inner) foreach (var n in Walk(inner)) yield return n;
            }
        }
        return key is JsonObject k ? Walk(k["action"]) : [];
    }

    /// <summary>
    /// Alle Untermenüs, die an einer Taste hängen, samt weiterer Untermenüs darin.
    /// Die Startseite, <paramref name="keepPage"/> und Seiten, auf die noch andere Tasten verweisen, bleiben.
    /// </summary>
    public List<string> SubPagesOf(JsonNode? key, string keepPage)
    {
        var set = new HashSet<string>();
        var todo = new Queue<string>(PageTargets(key));
        while (todo.Count > 0)
        {
            var n = todo.Dequeue();
            if (n == StartPage || n == keepPage || !HasPage(n) || !set.Add(n)) continue;
            foreach (var (_, k) in KeysOf(n)) foreach (var t in PageTargets(k)) todo.Enqueue(t);
        }
        // Seiten ausnehmen, die auch von außerhalb (nicht über diese Taste) erreicht werden
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var page in PageNames.Where(p => !set.Contains(p)).ToList())
                foreach (var (pos, k) in KeysOf(page))
                {
                    if (ReferenceEquals(k, key)) continue;
                    foreach (var t in PageTargets(k))
                        if (set.Remove(t)) changed = true;
                }
        }
        return set.ToList();
    }

    /// <summary>Seite löschen (die Startseite bleibt immer).</summary>
    public bool RemovePage(string name) => name != StartPage && PagesNode.Remove(name);

    /// <summary>Neue, eindeutige Seite anlegen (für Untermenüs).</summary>
    public string NewPageName(string wish)
    {
        var baseName = string.IsNullOrWhiteSpace(wish) ? "menu" : wish.Trim();
        var name = baseName;
        for (int i = 2; HasPage(name); i++) name = $"{baseName} {i}";
        EnsurePage(name);
        return name;
    }

    /// <summary>
    /// Webseiten-Tasten ins OpenDeck-Format umstellen: aus {"action":{"type":"url","url":X}} wird
    /// {"plugin":{"uuid":"com.amansprojects.starterpack.openurl","settings":{"down":X,…}}}.
    /// Aktionen in Listen (mehrere Aktionen) bleiben, wie sie sind. true = etwas wurde geändert.
    /// </summary>
    public bool MigrateUrlKeys()
    {
        bool changed = false;
        foreach (var page in PageNames.ToList())
            foreach (var (_, node) in KeysOf(page).ToList())
            {
                if (node is not JsonObject key || key["action"] is not JsonObject a || (string?)a["type"] != "url") continue;
                key.Remove("action");
                key["plugin"] = new JsonObject
                {
                    ["uuid"] = StarterPack.OpenUrl,
                    ["settings"] = new JsonObject { ["down"] = (string?)a["url"] ?? "", ["up"] = "", ["anticlockwise"] = "", ["clockwise"] = "" },
                };
                changed = true;
            }
        return changed;
    }

    public string ToJson() => Root.ToJsonString(WriteOpts);
}
