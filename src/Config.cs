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
/// Ein Deck in der Konfiguration (fifine-Gerät, virtuelle Decks, Tablets) mit seinen Seiten.
/// Die Seiten stehen in <see cref="Node"/> unter „pages“; Tasten heißen dort "zeile,spalte".
/// Nach außen wird mit Positionen 1 … Zeilen×Spalten gerechnet (zeilenweise, 1 = oben links).
/// </summary>
public sealed class DeckDef
{
    public const string Fifine = "fifine", Virtual = "virtual", Tablet = "tablet";
    public const int DefaultKeySize = 64, MinKeySize = 32, MaxKeySize = 256, MaxRowsCols = 50;
    public required string Id, Type;
    public int Rows, Cols, KeySize = DefaultKeySize;
    public required JsonObject Node;
    public int Keys => Rows * Cols;
    public bool IsFifine => Type == Fifine;

    public string Name
    {
        get => (string?)Node["name"] ?? Id;
        set => Node["name"] = value;
    }

    public string StartPage
    {
        get => (string?)Node["start_page"] ?? "main";
        set => Node["start_page"] = value;
    }

    JsonObject PagesNode
    {
        get
        {
            if (Node["pages"] is not JsonObject p) Node["pages"] = p = new JsonObject();
            return p;
        }
    }

    public IEnumerable<string> PageNames => PagesNode.Select(p => p.Key);

    /// <summary>Das Objekt einer Seite (keys, frame, mode …) oder null.</summary>
    public JsonObject? PageNode(string name) => PagesNode[name] as JsonObject;

    /// <summary>Tastenmodus eines Menüs (pages.&lt;name&gt;.mode): "" = Standard, "game" = Game-Modus, "game-extended" = erweiterter Game-Modus.</summary>
    public const string ModeGame = "game", ModeGameExtended = "game-extended";

    public string PageMode(string page)
    {
        if (PagesNode[page] is not JsonObject p) return "";
        var m = (string?)p["mode"];
        if (m is ModeGame or ModeGameExtended) return m;
        return (bool?)p["game"] == true ? ModeGame : "";   // ältere Einstellung „für Games“
    }

    /// <summary>Standardgröße einer runden Taste direkt nach der Aufnahme (Radius, Anteil an der kürzeren Bildschirmseite).</summary>
    public const double DefaultPadRadius = 0.07;

    /// <summary>
    /// Runde Tasten eines Menüs im erweiterten Game-Modus (pages.&lt;name&gt;.pads): Eintrag i gehört zu Taste pos = i + 1,
    /// x/y = Mittelpunkt (0…1 der Bildschirmbreite/-höhe des Tablets), r = Radius (Anteil der kürzeren Seite).
    /// Gelöschte Tasten bleiben als null stehen, damit sich die Positionen der anderen nicht verschieben.
    /// </summary>
    public JsonArray? PadsNode(string page) => PagesNode[page]?["pads"] as JsonArray;

    /// <summary>Aufgezeichnete Fingerpositionen als neue runde Tasten übernehmen (alle gleich groß), höchstens <see cref="Keys"/>.</summary>
    public int SetRecordedPads(string page, IEnumerable<(double x, double y)> points)
    {
        var p = EnsurePage(page);
        var arr = new JsonArray();
        foreach (var (x, y) in points.Take(Keys))
            arr.Add(new JsonObject { ["x"] = Math.Round(Math.Clamp(x, 0, 1), 4), ["y"] = Math.Round(Math.Clamp(y, 0, 1), 4), ["r"] = DefaultPadRadius });
        p["pads"] = arr;
        return arr.Count;
    }

    /// <summary>Einzelne runde Taste hinzufügen (erste freie Nummer); 0 = alle Tasten des Decks belegt.</summary>
    public int AddPad(string page, double x, double y, double r)
    {
        var p = EnsurePage(page);
        if (p["pads"] is not JsonArray arr) p["pads"] = arr = new JsonArray();
        var pad = new JsonObject { ["x"] = Math.Round(Math.Clamp(x, 0, 1), 4), ["y"] = Math.Round(Math.Clamp(y, 0, 1), 4), ["r"] = Math.Round(Math.Clamp(r, 0.02, 0.4), 4) };
        for (int i = 0; i < arr.Count && i < Keys; i++)
            if (arr[i] == null) { arr[i] = pad; SetKey(page, i + 1, null); return i + 1; }
        if (arr.Count >= Keys) return 0;
        arr.Add(pad);
        SetKey(page, arr.Count, null);
        return arr.Count;
    }

    /// <summary>Runde Taste ändern (Position/Größe) oder löschen; false = gibt es nicht.</summary>
    public bool UpdatePad(string page, int pos, double? x, double? y, double? r, bool delete)
    {
        if (PadsNode(page) is not JsonArray arr || pos < 1 || pos > arr.Count || arr[pos - 1] is not JsonObject pad) return false;
        if (delete) { arr[pos - 1] = null; SetKey(page, pos, null); return true; }
        if (x is double xv) pad["x"] = Math.Round(Math.Clamp(xv, 0, 1), 4);
        if (y is double yv) pad["y"] = Math.Round(Math.Clamp(yv, 0, 1), 4);
        if (r is double rv) pad["r"] = Math.Round(Math.Clamp(rv, 0.02, 0.4), 4);
        return true;
    }

    /// <summary>Runde Tasten zum Anzeigen: nur im erweiterten Game-Modus, nur vorhandene (pos, x, y, r).</summary>
    public JsonArray? PadList(string page)
    {
        if (PageMode(page) != ModeGameExtended) return null;
        var list = new JsonArray();
        if (PadsNode(page) is not JsonArray arr) return list;
        for (int i = 0; i < arr.Count && i < Keys; i++)
            if (arr[i] is JsonObject p)
                list.Add(new JsonObject { ["pos"] = i + 1, ["x"] = (double?)p["x"] ?? 0.5, ["y"] = (double?)p["y"] ?? 0.5, ["r"] = (double?)p["r"] ?? DefaultPadRadius });
        return list;
    }

    /// <summary>Game-Modus (normal oder erweitert): Tastenkürzel mit Scancode, gehalten solange die Deck-Taste gedrückt ist.</summary>
    public bool IsGamePage(string page) => PageMode(page).Length > 0;

    public void SetPageMode(string page, string? mode)
    {
        if (PagesNode[page] is not JsonObject p) return;
        p.Remove("game");
        if (mode is ModeGame or ModeGameExtended) p["mode"] = mode; else p.Remove("mode");
    }

    /// <summary>
    /// Menübaum: Startseite und darunter die Untermenüs, wie sie über Tasten erreichbar sind
    /// (Name = Anzeigetext der Taste, die das Menü öffnet). Nicht erreichbare Seiten kommen ans Ende.
    /// </summary>
    public JsonArray MenuTree()
    {
        var seen = new HashSet<string>();
        JsonObject Node(string page, string title)
        {
            seen.Add(page);
            var children = new JsonArray();
            foreach (var (_, k) in KeysOf(page).ToList())
                foreach (var t in Config.PageTargets(k))
                    if (HasPage(t) && !seen.Contains(t))
                    {
                        var label = ((string?)k?["label"] ?? "").Replace('\n', ' ').Trim();
                        children.Add(Node(t, label.Length > 0 ? label : t));
                    }
            return new JsonObject
            {
                ["page"] = page, ["title"] = title, ["mode"] = PageMode(page), ["pads"] = PadList(page)?.Count ?? 0,
                ["frame"] = PageFrame(page), ["frameColor"] = PageFrameColor(page), ["keyColor"] = PageKeyColor(page),
                ["children"] = children,
            };
        }
        var tree = new JsonArray { Node(StartPage, "Hauptmenü") };
        foreach (var p in PageNames.ToList())
            if (!seen.Contains(p)) tree.Add(Node(p, p + " (ohne Taste)"));
        return tree;
    }
    public bool HasPage(string name) => PagesNode[name] is JsonObject;

    // ------------------------------------------------------------ Rahmen und Farben je Menü (sonst die Werte des Decks)
    public const string DefaultFrameColor = "#5A5A5A", DefaultKeyColor = "#000000";

    /// <summary>Rahmen je Menü: "all" | "defined" | "none"; ohne eigene Angabe der Wert des Decks.</summary>
    public string PageFrame(string page) => (string?)PagesNode[page]?["frame"] ?? (string?)Node["frame"] ?? "none";
    public string PageFrameColor(string page) => (string?)PagesNode[page]?["frameColor"] ?? (string?)Node["frameColor"] ?? DefaultFrameColor;
    public string PageKeyColor(string page) => (string?)PagesNode[page]?["keyColor"] ?? (string?)Node["keyColor"] ?? DefaultKeyColor;

    /// <summary>Rahmen und Farben eines Menüs setzen; gleiche Werte wie beim Deck werden nicht eigens gespeichert.</summary>
    public void SetPageLook(string page, string? frame, string? frameColor, string? keyColor)
    {
        if (!HasPage(page)) return;
        var p = EnsurePage(page);
        void Put(string key, string? value, string deckValue)
        {
            if (value == null) return;
            if (value == deckValue) p.Remove(key); else p[key] = value;
        }
        Put("frame", frame is "all" or "defined" or "none" ? frame : null, (string?)Node["frame"] ?? "none");
        Put("frameColor", frameColor, (string?)Node["frameColor"] ?? DefaultFrameColor);
        Put("keyColor", keyColor, (string?)Node["keyColor"] ?? DefaultKeyColor);
    }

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

    /// <summary>Position einer Taste aus ihrem Namen (null = ungültig oder außerhalb des Rasters).</summary>
    public int? KeyPos(string name) => Config.KeyPos(name, Rows, Cols);

    public JsonObject? GetKey(string page, int pos) => HasPage(page) ? KeysOf(page)[Config.KeyName(pos, Cols)] as JsonObject : null;

    /// <summary>Taste setzen (null = leeren). Die Tasten bleiben nach Zeile/Spalte sortiert.</summary>
    public void SetKey(string page, int pos, JsonObject? spec)
    {
        var keys = KeysOf(page);
        var name = Config.KeyName(pos, Cols);
        var all = keys.Select(kv => (kv.Key, Node: kv.Value)).ToList();
        foreach (var (k, _) in all) keys.Remove(k);
        all.RemoveAll(e => e.Key == name);
        if (spec != null) all.Add((name, spec));
        // Sortiert nach Zeile, dann Spalte (Tasten außerhalb des Rasters bleiben erhalten, am Ende)
        static (int, int) Order(string k)
        {
            var p = k.Split(',');
            return p.Length == 2 && int.TryParse(p[0], out var r) && int.TryParse(p[1], out var c) ? (r, c) : (int.MaxValue, int.MaxValue);
        }
        foreach (var (k, v) in all.OrderBy(e => Order(e.Key)))
            keys[k] = v;
    }

    /// <summary>Alle Tasten aller Seiten (Seite, Tastenname, Inhalt).</summary>
    public IEnumerable<(string page, string key, JsonNode? spec)> AllKeys() =>
        PageNames.ToList().SelectMany(p => KeysOf(p).ToList().Select(kv => (p, kv.Key, kv.Value)));

    /// <summary>
    /// Alle Untermenüs, die an einer Taste hängen, samt weiterer Untermenüs darin.
    /// Die Startseite, <paramref name="keepPage"/> und Seiten, auf die noch andere Tasten verweisen, bleiben.
    /// </summary>
    public List<string> SubPagesOf(JsonNode? key, string keepPage)
    {
        var set = new HashSet<string>();
        var todo = new Queue<string>(Config.PageTargets(key));
        while (todo.Count > 0)
        {
            var n = todo.Dequeue();
            if (n == StartPage || n == keepPage || !HasPage(n) || !set.Add(n)) continue;
            foreach (var (_, k) in KeysOf(n)) foreach (var t in Config.PageTargets(k)) todo.Enqueue(t);
        }
        // Seiten ausnehmen, die auch von außerhalb (nicht über diese Taste) erreicht werden
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var page in PageNames.Where(p => !set.Contains(p)).ToList())
                foreach (var (pos, k) in KeysOf(page))
                {
                    if (ReferenceEquals(k, key)) continue;
                    foreach (var t in Config.PageTargets(k))
                        if (set.Remove(t)) changed = true;
                }
        }
        return set.ToList();
    }

    /// <summary>
    /// Taste samt Untermenüs in ein Deck kopieren (auch dasselbe). Alle Seiten, die von der Taste aus erreichbar sind
    /// (außer der Startseite), werden unter neuen, eindeutigen Namen in <paramref name="target"/> angelegt; Verweise
    /// auf diese Seiten zeigen in der Kopie auf die neuen Seiten. Gibt die kopierte Taste zurück.
    /// </summary>
    public JsonObject CopyKeyTo(JsonObject key, DeckDef target)
    {
        var pages = new List<string>();
        var todo = new Queue<string>(Config.PageTargets(key));
        while (todo.Count > 0)
        {
            var n = todo.Dequeue();
            if (n == StartPage || !HasPage(n) || pages.Contains(n)) continue;
            pages.Add(n);
            foreach (var (_, k) in KeysOf(n)) foreach (var t in Config.PageTargets(k)) todo.Enqueue(t);
        }
        // Erst alle Inhalte kopieren (falls Quelle und Ziel dasselbe Deck sind), dann neue Seiten anlegen
        var contents = pages.ToDictionary(n => n, n => (JsonObject)KeysOf(n).DeepClone());
        var map = new Dictionary<string, string>();
        foreach (var n in pages) map[n] = target.NewPageName(n);
        foreach (var n in pages)
        {
            var keys = contents[n];
            foreach (var (_, k) in keys) Config.RemapPages(k, map);
            target.EnsurePage(map[n])["keys"] = keys;
        }
        var copy = (JsonObject)key.DeepClone();
        Config.RemapPages(copy, map);
        return copy;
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
}

/// <summary>
/// config.json. Das Dokument wird als Ganzes gehalten (Root), damit die GUI Tasten ändern und
/// zurückschreiben kann, ohne unbekannte Felder zu verlieren.
///
/// Mehrere Decks unter „decks“ (Liste). Jedes Deck hat Kennung, Typ, Name, Zeilen, Spalten, Tastengröße,
/// eigene Seiten („pages“) und eine eigene Startseite („start_page“). Das fifine-Deck hat immer die Kennung „fifine“;
/// seine Zeilen/Spalten kommen aus „device“.
///
/// Eine Taste ist ein Objekt unter decks[].pages.&lt;seite&gt;.keys."&lt;zeile&gt;,&lt;spalte&gt;" (1,1 = oben links).
/// Intern (Gerät, GUI, Plugins) wird weiter mit Positionen 1 … Zeilen×Spalten gerechnet (zeilenweise).
///   "label", "icon", "bg", "fg", "font_size"  – Aussehen (Anzeigetext, Bild …)
///   "action": { "type": … }                   – eingebaute Aktion (url, hotkey, page, back, …)
///   "plugin": { "uuid": …, "settings": {…} }  – Aktion eines Plugins (Stream-Deck/OpenDeck-Format)
/// </summary>
public sealed class Config
{
    public JsonObject Root = new();
    public DeviceConfig Device = new();
    public JsonObject HomeAssistant = new();
    public List<DeckDef> Decks = [];
    /// <summary>Das fifine-Deck (gibt es immer).</summary>
    public DeckDef Fifine = null!;
    /// <summary>true, wenn die Datei beim Laden ins neue Format (mehrere Decks) umgestellt wurde.</summary>
    public bool Migrated;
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
        c.Migrated = MigrateToDecks(root, c.Device);
        c.LoadDecks();
        return c;
    }

    /// <summary>
    /// Altes Format (Seiten direkt unter „pages“, Tasten nach Nummer 1–15) ins neue umstellen:
    /// ein Deck „fifine“ mit diesen Seiten, Tasten als "zeile,spalte". true = umgestellt.
    /// </summary>
    static bool MigrateToDecks(JsonObject root, DeviceConfig dev)
    {
        if (root["decks"] is JsonArray) return false;
        var pages = root["pages"] as JsonObject ?? new JsonObject();
        root.Remove("pages");
        var start = (string?)root["start_page"];
        root.Remove("start_page");
        var newPages = new JsonObject();
        foreach (var (name, pnode) in pages.ToList())
        {
            pages.Remove(name);
            if (pnode is not JsonObject page) continue;
            if (page["keys"] is JsonObject keys)
            {
                var conv = new JsonObject();
                foreach (var (k, v) in keys.ToList())
                {
                    keys.Remove(k);
                    conv[int.TryParse(k, out var n) && n >= 1 ? KeyName(n, dev.Cols) : k] = v;
                }
                page["keys"] = conv;
            }
            newPages[name] = page;
        }
        var deck = new JsonObject
        {
            ["id"] = DeckDef.Fifine, ["type"] = DeckDef.Fifine, ["name"] = "Hardware-Deck",
            ["start_page"] = start ?? newPages.Select(p => p.Key).FirstOrDefault() ?? "main",
            ["pages"] = newPages,
        };
        root["decks"] = new JsonArray(deck);
        return true;
    }

    void LoadDecks()
    {
        Decks.Clear();
        var arr = (JsonArray)Root["decks"]!;
        foreach (var n in arr)
        {
            if (n is not JsonObject o) continue;
            var type = (string?)o["type"] ?? DeckDef.Virtual;
            var id = (string?)o["id"] ?? "";
            if (id.Length == 0 || Decks.Any(d => d.Id == id)) continue;
            int I(string k, int def) => o[k] is JsonValue v && v.TryGetValue<int>(out var x) ? x : def;
            var d = new DeckDef
            {
                Id = id, Type = type, Node = o,
                Rows = I("rows", 3), Cols = I("cols", 5), KeySize = I("key_size", DeckDef.DefaultKeySize),
            };
            if (type == DeckDef.Fifine) { d.Rows = Device.Rows; d.Cols = Device.Cols; }
            d.Rows = Math.Clamp(d.Rows, 1, DeckDef.MaxRowsCols); d.Cols = Math.Clamp(d.Cols, 1, DeckDef.MaxRowsCols);
            d.KeySize = Math.Clamp(d.KeySize, DeckDef.MinKeySize, DeckDef.MaxKeySize);
            if ((string?)o["start_page"] is not { Length: > 0 }) o["start_page"] = d.PageNames.FirstOrDefault() ?? "main";
            d.EnsurePage(d.StartPage);
            Decks.Add(d);
        }
        // Es gibt immer genau ein fifine-Deck
        if (Decks.FirstOrDefault(d => d.Type == DeckDef.Fifine) is not { } f)
        {
            var o = new JsonObject { ["id"] = DeckDef.Fifine, ["type"] = DeckDef.Fifine, ["name"] = "Hardware-Deck", ["pages"] = new JsonObject() };
            arr.Insert(0, o);
            f = new DeckDef { Id = DeckDef.Fifine, Type = DeckDef.Fifine, Node = o, Rows = Device.Rows, Cols = Device.Cols };
            f.StartPage = "main"; f.EnsurePage("main");
            Decks.Insert(0, f);
        }
        Fifine = f;
    }

    public DeckDef? FindDeck(string? id) => Decks.FirstOrDefault(d => d.Id == id);

    JsonArray DecksNode => (JsonArray)Root["decks"]!;

    /// <summary>Neues Deck (virtuell oder Tablet) anlegen. Die Kennung wird aus dem Namen gebildet.</summary>
    /// <param name="copyFrom">Deck, dessen Seiten und Tasten übernommen werden (null = leeres Deck).</param>
    public DeckDef AddDeck(string name, string type, int rows, int cols, int keySize, DeckDef? copyFrom = null)
    {
        if (type != DeckDef.Virtual && type != DeckDef.Tablet) throw new ArgumentException("Typ muss virtual oder tablet sein");
        name = string.IsNullOrWhiteSpace(name) ? (type == DeckDef.Tablet ? "Tablet" : "Virtuelles Deck") : name.Trim();
        var slug = new string(name.ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss")
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        if (slug.Length == 0 || slug == DeckDef.Fifine) slug = type;
        var id = slug;
        for (int i = 2; FindDeck(id) != null; i++) id = $"{slug}-{i}";
        var o = new JsonObject
        {
            ["id"] = id, ["type"] = type, ["name"] = name, ["rows"] = rows, ["cols"] = cols, ["key_size"] = keySize,
            ["start_page"] = copyFrom?.StartPage ?? "main",
            ["pages"] = copyFrom?.Node["pages"]?.DeepClone() ?? new JsonObject { ["main"] = new JsonObject { ["keys"] = new JsonObject() } },
        };
        DecksNode.Add(o);
        LoadDecks();
        return FindDeck(id)!;
    }

    /// <summary>
    /// Name, Zeilen, Spalten und Tastengröße ändern (beim fifine-Deck nur den Namen).
    /// Tasten bleiben an ihrer Zeile/Spalte; was außerhalb des neuen Rasters liegt, bleibt gespeichert, ist aber nicht sichtbar.
    /// </summary>
    public void UpdateDeck(DeckDef d, string? name, int? rows, int? cols, int? keySize)
    {
        if (!string.IsNullOrWhiteSpace(name)) d.Name = name.Trim();
        if (!d.IsFifine)
        {
            if (rows is int r) d.Node["rows"] = Math.Clamp(r, 1, DeckDef.MaxRowsCols);
            if (cols is int c) d.Node["cols"] = Math.Clamp(c, 1, DeckDef.MaxRowsCols);
            if (keySize is int k) d.Node["key_size"] = Math.Clamp(k, DeckDef.MinKeySize, DeckDef.MaxKeySize);
        }
        LoadDecks();
    }

    /// <summary>Deck löschen (das fifine-Deck nicht).</summary>
    public bool RemoveDeck(DeckDef d)
    {
        if (d.IsFifine) return false;
        DecksNode.Remove(d.Node);
        LoadDecks();
        return true;
    }

    /// <summary>Tastenname in der Datei: "zeile,spalte" (ab 1) aus der Position (1 = oben links, zeilenweise).</summary>
    public static string KeyName(int pos, int cols) => $"{(pos - 1) / cols + 1},{(pos - 1) % cols + 1}";

    /// <summary>Position aus dem Tastennamen ("zeile,spalte") – null, wenn ungültig oder außerhalb des Rasters.</summary>
    public static int? KeyPos(string name, int rows, int cols)
    {
        var parts = name.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out var r) || !int.TryParse(parts[1].Trim(), out var c)) return null;
        if (r < 1 || c < 1 || r > rows || c > cols) return null;
        return (r - 1) * cols + c;
    }

    /// <summary>Seiten, die eine Taste als Untermenü öffnet (auch in Aktionslisten).</summary>
    /// <summary>Seitenverweise einer Taste umbenennen (alt → neu), auch in Mehrfach-Aktionen.</summary>
    public static void RemapPages(JsonNode? key, IReadOnlyDictionary<string, string> map)
    {
        static void Walk(JsonNode? a, IReadOnlyDictionary<string, string> map)
        {
            if (a is JsonArray arr) { foreach (var x in arr) Walk(x, map); }
            else if (a is JsonObject o)
            {
                if ((string?)o["type"] == "page" && (string?)o["page"] is { } p && map.TryGetValue(p, out var np)) o["page"] = np;
                if (o["actions"] is JsonArray inner) Walk(inner, map);
            }
        }
        if (key is JsonObject k) Walk(k["action"], map);
    }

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
    /// Webseiten-Tasten ins OpenDeck-Format umstellen: aus {"action":{"type":"url","url":X}} wird
    /// {"plugin":{"uuid":"com.amansprojects.starterpack.openurl","settings":{"down":X,…}}}.
    /// Aktionen in Listen (mehrere Aktionen) bleiben, wie sie sind. true = etwas wurde geändert.
    /// </summary>
    public bool MigrateUrlKeys()
    {
        bool changed = false;
        foreach (var deck in Decks)
            foreach (var (_, _, node) in deck.AllKeys())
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
