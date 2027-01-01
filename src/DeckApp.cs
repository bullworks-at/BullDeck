using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>Eine Plugin-Aktion auf einer sichtbaren Taste (Stream Deck nennt das „Kontext“).</summary>
public sealed class KeyInstance
{
    public required string Context, Page, DeckId;
    public required int Pos;
    public required PluginAction Action;
    public JsonObject Settings = new();
    public int State;
    public readonly Dictionary<int, string?> Titles = new(), Images = new();   // je Zustand (−1 = alle)
    public string? Flash;          // "ok" / "alert" kurz anzeigen
    public long FlashUntil;
    public bool Appeared;
    /// <summary>Anzeigetext der Taste, wie er dem Plugin zuletzt gemeldet wurde (titleParametersDidChange).</summary>
    public string? SentTitle;
    /// <summary>Schriftfarbe, wie sie dem Plugin zuletzt gemeldet wurde (titleColor).</summary>
    public string? SentColor;
}

/// <summary>Laufzeit-Zustand eines Decks: aktuelle Seite, Verlauf (Zurück), zuletzt gezeichnete Tasten.</summary>
public sealed class DeckView(string id)
{
    public readonly string Id = id;
    public string Page = "";
    public readonly Stack<string> History = new();
    public readonly Dictionary<int, string> Shown = new();          // was zuletzt gezeichnet wurde (je Position)
    public readonly Dictionary<int, int> Version = new();           // für die GUI-Vorschau
    public readonly Dictionary<(string page, int pos), string> CommandOutput = new();   // „Ausgabe auf der Taste“ (Run Command)
}

/// <summary>
/// Herzstück: Decks mit ihren Seiten, Tasten (eingebaute Aktionen und Plugin-Aktionen), Gerät, Plugins, GUI.
/// Jedes Deck hat einen eigenen <see cref="DeckView"/>; das fifine-Deck ist <see cref="Main"/>.
/// Alle Änderungen am Zustand laufen unter _sync.
/// </summary>
public sealed partial class DeckApp
{
    readonly string _configPath, _baseDir, _appDir, _dataDir, _cacheDir;
    readonly object _sync = new();
    readonly HashSet<int> _pressed = [];
    readonly Dictionary<string, DeckView> _views = new();
    readonly Dictionary<string, KeyInstance> _instances = new();
    DateTime _mtime, _lastActivity = DateTime.Now;
    Actions _actions;
    bool _deckErrorLogged;
    /// <summary>Startbild („BULL“ / „DECK“ / Logo) nur beim ersten Verbinden nach dem Programmstart.</summary>
    bool _splashShown;
    const int SplashMs = 3000;

    public Config Cfg { get; private set; }
    public Deck? Deck { get; private set; }
    public PluginHost Plugins { get; }
    /// <summary>Fenster der virtuellen Decks (nur Windows).</summary>
    DeckWindows? Windows;
    /// <summary>Verbindung zu den Tablet-Apps (Bluetooth).</summary>
    internal TabletServer? Tablets;
    public WebServer? Server { get; private set; }
    /// <summary>Zustand des fifine-Decks.</summary>
    public DeckView Main => _views[DeckDef.Fifine];
    /// <summary>Aktuelle Seite des fifine-Decks.</summary>
    public string Page => Main.Page;
    public int Brightness { get; private set; }
    public bool Sleeping { get; private set; }

    public DeckApp(string configPath)
    {
        _configPath = Path.GetFullPath(configPath);
        _baseDir = Path.GetDirectoryName(_configPath)!;
        _appDir = AppContext.BaseDirectory;   // dort (und in „plugins“) liegen Plugins und GUI-Dateien
        _dataDir = Path.Combine(_baseDir, "bulldeck-data");
        MigrateOldDataDir(Path.Combine(_baseDir, "fdeck-data"), _dataDir);
        _cacheDir = Path.Combine(_dataDir, "cache");
        Directory.CreateDirectory(_cacheDir);
        Cfg = LoadConfig(_configPath);
        if (Cfg.MigrateUrlKeys() || Cfg.Migrated) File.WriteAllText(_configPath, Cfg.ToJson());
        _mtime = File.GetLastWriteTimeUtc(_configPath);
        _actions = new Actions(this, Cfg);
        SyncViews();
        Brightness = Cfg.Device.Brightness;
        Plugins = new PluginHost(_dataDir);
    }

    // ------------------------------------------------------------------ Decks

    /// <summary>Zustände an die Decks der Konfiguration anpassen (neue anlegen, gelöschte entfernen, Seiten prüfen).</summary>
    void SyncViews()
    {
        foreach (var id in _views.Keys.Where(id => Cfg.FindDeck(id) == null).ToList())
        {
            foreach (var (ctx, inst) in _instances.Where(kv => kv.Value.DeckId == id).ToList())
            {
                if (inst.Appeared) Plugins?.Send(inst.Action.Plugin, Event("willDisappear", inst));
                _instances.Remove(ctx);
            }
            _views.Remove(id);
        }
        foreach (var d in Cfg.Decks)
        {
            if (!_views.TryGetValue(d.Id, out var v)) _views[d.Id] = v = new DeckView(d.Id) { Page = d.StartPage };
            if (!d.HasPage(v.Page)) { v.Page = d.StartPage; v.History.Clear(); }
        }
    }

    DeckDef Def(DeckView v) => Cfg.FindDeck(v.Id) ?? Cfg.Fifine;

    // ------------------------------------------------------------------ Fenster der virtuellen Decks

    void StartWindows()
    {
        if (!DeckWindows.Supported) return;
        Windows = new DeckWindows(_baseDir, Cfg.Device.ImageSize)
        {
            KeyEvent = (id, pos, down) =>
            {
                DeckView? v;
                lock (_sync) v = View(id);
                if (v != null) PressFromDeck(v, pos, down);
            },
            Moved = (id, ws) =>
            {
                lock (_sync)
                {
                    if (Cfg.FindDeck(id) is not { } d) return;
                    d.Node["window"] = ws.ToJson();
                    SaveConfig();
                }
                NotifyGui(new JsonObject { ["event"] = "decks" });
            },
        };
        UpdateWindows();
    }

    /// <summary>Fenster an die virtuellen Decks der Konfiguration anpassen (öffnen, ändern, schließen).</summary>
    void UpdateWindows() =>
        Windows?.Sync(Cfg.Decks.Where(d => d.Type == DeckDef.Virtual)
            .Select(d => (d.Id, d.Name, d.Rows, d.Cols, d.KeySize, WindowSettings.Parse(d.Node["window"]))).ToList());

    /// <summary>Ist das Deck „verbunden“: fifine = Gerät angesteckt, virtuell = Fenster offen, Tablet = App verbunden.</summary>
    bool Connected(DeckDef d) => d.Type switch
    {
        DeckDef.Fifine => Deck != null,
        DeckDef.Virtual => WindowSettings.Parse(d.Node["window"]).Show && Windows != null,
        DeckDef.Tablet => Tablets?.IsConnected(d.Id) == true,
        _ => false,
    };

    // ------------------------------------------------------------------ Tablets

    /// <summary>Kennung des Tablets, das einem Tablet-Deck zugeordnet ist (decks[].tablet.id).</summary>
    static string? TabletIdOf(DeckDef d) => (string?)d.Node["tablet"]?["id"];

    void StartTablets()
    {
        static string OrientationOf(DeckDef d) => (string?)d.Node["orientation"] is "landscape" or "portrait" ? (string)d.Node["orientation"]! : "";
        Tablets = new TabletServer(_baseDir, Cfg.Device.ImageSize)
        {
            IsApproved = TabletApproved,
            DeckFor = tid =>
            {
                lock (_sync)
                    return Cfg.Decks.FirstOrDefault(d => d.Type == DeckDef.Tablet && TabletIdOf(d) == tid) is { } d
                        ? (d.Id, d.Name, d.Rows, d.Cols, OrientationOf(d)) : null;
            },
            Hello = (tid, name, w, h) =>
            {
                lock (_sync)
                {
                    var deck = Cfg.Decks.FirstOrDefault(d => d.Type == DeckDef.Tablet && TabletIdOf(d) == tid);
                    // Automatisch zuordnen, wenn es genau ein Tablet-Deck ohne Tablet gibt
                    if (deck == null)
                    {
                        var free = Cfg.Decks.Where(d => d.Type == DeckDef.Tablet && TabletIdOf(d) == null).ToList();
                        if (free.Count == 1)
                        {
                            deck = free[0];
                            Log.Info($"Tablet {name} automatisch dem Deck '{deck.Name}' zugeordnet");
                        }
                    }
                    if (deck == null) return;
                    deck.Node["tablet"] = new JsonObject { ["id"] = tid, ["name"] = name, ["w"] = w, ["h"] = h };
                    SaveConfig();
                }
            },
            KeyEvent = (deckId, pos, down) =>
            {
                DeckView? v;
                lock (_sync) v = View(deckId);
                if (v != null) PressFromDeck(v, pos, down);
            },
            NeedDeck = deckId =>
            {
                lock (_sync) if (View(deckId) is { } v) { SendLayout(v); RenderKeys(v, Enumerable.Range(1, Def(v).Keys), force: true); }
            },
            Dictation = (deckId, state, text, err) => OnDictation(deckId, state, text, err),
            FullscreenClosed = deckId => OnFullscreenClosed(deckId),
            Recorded = (deckId, points) =>
            {
                lock (_recording) { if (!_recording.ContainsKey(deckId)) return; _recording[deckId] = (_recording[deckId].page, points); }
                NotifyGui(new JsonObject { ["event"] = "record", ["deck"] = deckId, ["count"] = points.Count });
            },
            // Akkustand geändert: nur die Akku-Tasten der aktuellen Seite neu zeichnen
            BatteryChanged = deckId =>
            {
                lock (_sync)
                    if (View(deckId) is { } v)
                    {
                        var keys = Enumerable.Range(1, Def(v).Keys).Where(p => (string?)KeySpec(v, p)?["action"]?["type"] == "battery").ToList();
                        if (keys.Count > 0) RenderKeys(v, keys, force: true);
                    }
                lock (_sync) SendTabletBatteries();
            },
            Assigned = OnTabletAssigned,
            ConfigReceived = OnTabletConfig,
            Changed = () => { NotifyGui(new JsonObject { ["event"] = "tablets" }); Task.Run(DictationAvailabilityChanged); lock (_sync) SendTabletBatteries(); },
        };
        Tablets.Start();
    }
    /// <summary>
    /// Zugelassene Tablets (config.json „tablets_approved“: id, name, bt = Bluetooth-Adresse beim ersten Bluetooth-Kontakt).
    /// Beim ersten Start mit dieser Liste gelten alle Tablets, die schon einem Deck zugeordnet sind, als zugelassen.
    /// </summary>
    JsonArray ApprovedTablets()
    {
        if (Cfg.Root["tablets_approved"] is JsonArray a) return a;
        a = new JsonArray();
        foreach (var d in Cfg.Decks.Where(d => d.Type == DeckDef.Tablet && TabletIdOf(d) != null))
            a.Add(new JsonObject { ["id"] = TabletIdOf(d), ["name"] = (string?)d.Node["tablet"]?["name"] ?? "Tablet" });
        Cfg.Root["tablets_approved"] = a;
        SaveConfig();
        if (a.Count > 0) Log.Info($"Tablets: {a.Count} bereits zugeordnete(s) Tablet(s) als zugelassen übernommen");
        return a;
    }

    bool TabletApproved(string id, string via, string peer)
    {
        lock (_sync)
        {
            if (ApprovedTablets().OfType<JsonObject>().FirstOrDefault(o => (string?)o["id"] == id) is not { } e) return false;
            if (via != "bt" || peer.Length == 0) return true;
            // Bluetooth: an die Adresse binden, die zuerst kam; eine andere Adresse mit derselben Kennung muss neu zugelassen werden
            var bt = (string?)e["bt"];
            if (string.IsNullOrEmpty(bt)) { e["bt"] = peer; SaveConfig(); return true; }
            return string.Equals(bt, peer, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Wartendes Tablet zulassen oder (bis zum Neustart) ablehnen.</summary>
    internal void ApproveTablet(string id, bool allow)
    {
        var t = Tablets?.PendingInfo(id);
        if (!allow) { Log.Info($"Tablet abgelehnt: {t?.name ?? id}"); Tablets?.Disconnect(id, reject: true); return; }
        lock (_sync)
        {
            var a = ApprovedTablets();
            foreach (var old in a.OfType<JsonObject>().Where(o => (string?)o["id"] == id).ToList()) a.Remove(old);
            var e = new JsonObject { ["id"] = id, ["name"] = t?.name ?? "Tablet" };
            if (t is { via: "bt" } p && p.peer.Length > 0) e["bt"] = p.peer;
            a.Add(e);
            SaveConfig();
        }
        Log.Info($"Tablet zugelassen: {t?.name ?? id}");
        Tablets?.Recheck(id);
    }

    /// <summary>Zulassung entfernen: das Tablet wird getrennt und muss beim nächsten Verbinden neu zugelassen werden.</summary>
    internal void ForgetTablet(string id)
    {
        lock (_sync)
        {
            var a = ApprovedTablets();
            foreach (var old in a.OfType<JsonObject>().Where(o => (string?)o["id"] == id).ToList()) a.Remove(old);
            SaveConfig();
        }
        Log.Info($"Tablet-Zulassung entfernt: {id}");
        Tablets?.Disconnect(id, reject: false);
    }

    DeckView? View(string? id) => id != null && _views.TryGetValue(id, out var v) ? v : null;

    // ------------------------------------------------------------------ Positionen

    int ImageForPos(int pos) => Deck.Maps(Cfg.Device, Deck?.Vid ?? 0).images is { } m ? m[pos - 1] : pos;
    int? PosForKey(int hw)
    {
        if (Cfg.Device.KeyMap is not { } km) return hw >= 1 && hw <= Cfg.Device.Keys ? hw : null;
        int i = Array.IndexOf(km, hw);
        return i >= 0 ? i + 1 : null;
    }

    public JsonObject? KeySpec(DeckView v, int pos) => Def(v).GetKey(v.Page, pos);

    /// <summary>Kontext einer Plugin-Taste. Beim fifine-Deck wie bisher (Seite + Position), sonst mit Deck-Kennung.</summary>
    static string ContextFor(string deckId, string page, int pos) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(deckId == DeckDef.Fifine ? $"{page}\n{pos}" : $"{deckId}\n{page}\n{pos}")))[..32];

    KeyInstance? InstanceAt(DeckView v, int pos) => _instances.Values.FirstOrDefault(i => i.DeckId == v.Id && i.Pos == pos && i.Page == v.Page);

    JsonObject Coordinates(KeyInstance i)
    {
        var cols = Cfg.FindDeck(i.DeckId)?.Cols ?? Cfg.Device.Cols;
        return new() { ["column"] = (i.Pos - 1) % cols, ["row"] = (i.Pos - 1) / cols };
    }

    string DeviceIdOf(KeyInstance i) => Cfg.FindDeck(i.DeckId) is { } d ? PluginHost.DeviceIdFor(d) : PluginHost.DeviceId;

    JsonObject InstancePayload(KeyInstance i) => new()
    {
        ["settings"] = i.Settings.DeepClone(), ["coordinates"] = Coordinates(i),
        ["controller"] = "Keypad", ["state"] = i.State, ["isInMultiAction"] = false,
    };

    JsonObject Event(string ev, KeyInstance i, JsonNode? payload = null) => new()
    {
        ["event"] = ev, ["action"] = i.Action.Uuid, ["context"] = i.Context,
        ["device"] = DeviceIdOf(i), ["payload"] = payload ?? InstancePayload(i),
    };

    // ------------------------------------------------------------------ Plugin-Instanzen

    /// <summary>Plugin-Tasten der aktuellen Seiten aller Decks anmelden (willAppear) bzw. abmelden (willDisappear).</summary>
    void SyncInstances()
    {
        var wanted = new Dictionary<string, (DeckView v, int pos, PluginAction act, JsonObject settings)>();
        foreach (var v in _views.Values)
        {
            var d = Def(v);
            for (int pos = 1; pos <= d.Keys; pos++)
            {
                if (d.GetKey(v.Page, pos)?["plugin"] is not JsonObject pl || (string?)pl["uuid"] is not { } au) continue;
                if (!Plugins.Actions.TryGetValue(au, out var act)) continue;
                wanted[ContextFor(v.Id, v.Page, pos)] = (v, pos, act, pl["settings"] as JsonObject ?? new JsonObject());
            }
        }
        foreach (var (ctx, inst) in _instances.ToList())
            if (!wanted.TryGetValue(ctx, out var w) || w.act != inst.Action)
            {
                if (inst.Appeared) Plugins.Send(inst.Action.Plugin, Event("willDisappear", inst));
                _instances.Remove(ctx);
            }
        foreach (var (ctx, w) in wanted)
        {
            if (_instances.TryGetValue(ctx, out var inst)) { inst.Settings = (JsonObject)w.settings.DeepClone(); SendTitle(inst); continue; }
            inst = new KeyInstance { Context = ctx, DeckId = w.v.Id, Page = w.v.Page, Pos = w.pos, Action = w.act, Settings = (JsonObject)w.settings.DeepClone() };
            _instances[ctx] = inst;
            Appear(inst);
        }
    }

    void Appear(KeyInstance inst)
    {
        if (!inst.Action.Plugin.Running || inst.Appeared) return;
        inst.Appeared = true;
        Plugins.Send(inst.Action.Plugin, Event("willAppear", inst));
        inst.SentTitle = null;
        SendTitle(inst);
    }

    /// <summary>
    /// Anzeigetext der Taste ans Plugin melden (titleParametersDidChange, wie die Stream-Deck-App), sobald er gesetzt
    /// ist oder sich ändert. Plugins, die ihren Text selbst zeichnen, können ihn so verwenden.
    /// </summary>
    void SendTitle(KeyInstance inst)
    {
        if (!inst.Appeared) return;
        var spec = SpecOf(inst);
        var title = (string?)spec?["label"] ?? "";
        // Schriftfarbe aus der Haupt Konfiguration (Standard weiß) – Plugins, die ihren Text selbst zeichnen, verwenden sie
        var color = (string?)spec?["fg"] is { } fg && System.Text.RegularExpressions.Regex.IsMatch(fg, "^#[0-9a-fA-F]{6}$") ? fg.ToLowerInvariant() : "#ffffff";
        if (title == (inst.SentTitle ?? "") && color == (inst.SentColor ?? "#ffffff") && (inst.SentTitle != null || title.Length == 0)) return;
        inst.SentTitle = title;
        inst.SentColor = color;
        var payload = InstancePayload(inst);
        payload["title"] = title;
        payload["titleParameters"] = new JsonObject
        {
            ["fontFamily"] = "", ["fontSize"] = 12, ["fontStyle"] = "", ["fontUnderline"] = false,
            ["showTitle"] = true, ["titleAlignment"] = "bottom", ["titleColor"] = color,
        };
        Plugins.Send(inst.Action.Plugin, Event("titleParametersDidChange", inst, payload));
    }

    /// <summary>Tasteninhalt zu einer Plugin-Instanz (aus ihrem Deck und ihrer Seite).</summary>
    JsonObject? SpecOf(KeyInstance i) => Cfg.FindDeck(i.DeckId)?.GetKey(i.Page, i.Pos);

    /// <summary>Taste einer Plugin-Instanz neu zeichnen (nur wenn ihre Seite gerade angezeigt wird).</summary>
    void RenderInstance(KeyInstance i)
    {
        if (View(i.DeckId) is { } v && v.Page == i.Page) RenderKeys(v, [i.Pos]);
    }

    void OnPluginConnected(Plugin p)
    {
        lock (_sync)
            foreach (var inst in _instances.Values.Where(i => i.Action.Plugin == p)) { inst.Appeared = false; Appear(inst); }
        NotifyGui(new JsonObject { ["event"] = "plugins" });
    }

    Plugin? PluginOfContext(string ctx) { lock (_sync) return _instances.TryGetValue(ctx, out var i) ? i.Action.Plugin : null; }

    /// <summary>Nachricht eines Plugins oder seines Property Inspectors zu einer Taste.</summary>
    void OnContextMessage(string ctx, JsonObject m, bool fromInspector)
    {
        lock (_sync)
        {
            if (!_instances.TryGetValue(ctx, out var inst)) return;
            var ev = (string?)m["event"];
            var payload = m["payload"];
            int? st = payload?["state"] is JsonValue sv && sv.TryGetValue<int>(out var s) ? s : null;
            switch (ev)
            {
                case "setSettings":
                    inst.Settings = payload as JsonObject is { } ps ? (JsonObject)ps.DeepClone() : new JsonObject();
                    if (SpecOf(inst)?["plugin"] is JsonObject pl) { pl["settings"] = inst.Settings.DeepClone(); SaveConfig(); }
                    var dr = Event("didReceiveSettings", inst);
                    if (fromInspector) Plugins.Send(inst.Action.Plugin, dr); else Plugins.SendToInspector(ctx, dr);
                    break;
                case "getSettings":
                    var gr = Event("didReceiveSettings", inst);
                    if (fromInspector) Plugins.SendToInspector(ctx, gr); else Plugins.Send(inst.Action.Plugin, gr);
                    break;
                case "setTitle":
                    inst.Titles[st ?? -1] = (string?)payload?["title"];
                    if (st == null) foreach (var k in inst.Titles.Keys.Where(k => k >= 0).ToList()) inst.Titles.Remove(k);
                    RenderInstance(inst);
                    break;
                case "setImage":
                    inst.Images[st ?? -1] = StoreImage(inst.Action.Plugin, (string?)payload?["image"]);
                    if (st == null) foreach (var k in inst.Images.Keys.Where(k => k >= 0).ToList()) inst.Images.Remove(k);
                    RenderInstance(inst);
                    break;
                case "setState":
                    inst.State = Math.Clamp(st ?? 0, 0, Math.Max(0, inst.Action.States.Count - 1));
                    RenderInstance(inst);
                    break;
                case "showOk":
                case "showAlert":
                    inst.Flash = ev == "showOk" ? "ok" : "alert";
                    inst.FlashUntil = Environment.TickCount64 + 1200;
                    RenderInstance(inst);
                    Task.Delay(1300).ContinueWith(_ => { lock (_sync) { inst.Flash = null; if (_instances.ContainsValue(inst)) RenderInstance(inst); } });
                    break;
                case "sendToPropertyInspector":
                    Plugins.SendToInspector(ctx, Event("sendToPropertyInspector", inst, payload?.DeepClone()));
                    break;
                case "bulldeck.fullscreen":
                    // BullDeck-Erweiterung: Vollbild-Anzeige am Tablet (z. B. Kamerabild)
                    if (!fromInspector) { var i3 = inst; var p3 = payload?.DeepClone(); Task.Run(() => PluginFullscreen(i3, p3)); }
                    break;
                case "bulldeck.tablets":
                    // BullDeck-Erweiterung: Akkustand der verbundenen Tablets, danach bei jeder Änderung erneut
                    if (!fromInspector) { _tabletWatch.Add(inst.Context); SendTabletBatteries(inst); }
                    break;
                case "bulldeck.createKeys":
                    // BullDeck-Erweiterung: Plugin legt weitere Tasten an (nur in freie Positionen, nach der eigenen Taste)
                    if (!fromInspector) PluginCreateKeys(inst, payload);
                    break;
                case "bulldeck.dictation":
                    // BullDeck-Erweiterung: Diktat vom Tablet (OpenDeck/Stream Deck ignorieren dieses Ereignis)
                    if (!fromInspector) { var i2 = inst; var p2 = payload?.DeepClone(); Task.Run(() => PluginDictation(i2, p2)); }
                    break;
                case "sendToPlugin":
                    Plugins.Send(inst.Action.Plugin, Event("sendToPlugin", inst, payload?.DeepClone()));
                    break;
                default:
                    Log.Debug($"Plugin-Ereignis {ev} wird nicht unterstützt");
                    break;
            }
        }
    }

    void OnInspectorChanged(string ctx, bool open)
    {
        lock (_sync)
            if (_instances.TryGetValue(ctx, out var inst))
                Plugins.Send(inst.Action.Plugin, new JsonObject
                {
                    ["event"] = open ? "propertyInspectorDidAppear" : "propertyInspectorDidDisappear",
                    ["action"] = inst.Action.Uuid, ["context"] = ctx, ["device"] = DeviceIdOf(inst),
                });
    }

    // ------------------------------------------------------------------ Bilder

    /// <summary>
    /// Bild aus setImage ablegen. Rückgabe: Dateipfad, "svg:&lt;hash&gt;" (wird von der GUI gerastert) oder null (Standardbild).
    /// </summary>
    string? StoreImage(Plugin p, string? image)
    {
        if (string.IsNullOrWhiteSpace(image)) return null;
        byte[]? bytes = null; string ext = ".png"; string? svg = null;
        if (image.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = image.IndexOf(',');
            if (comma < 0) return null;
            var meta = image[5..comma].ToLowerInvariant(); var data = image[(comma + 1)..];
            bool b64 = meta.Contains(";base64");
            if (meta.StartsWith("image/svg"))
                svg = b64 ? Encoding.UTF8.GetString(Convert.FromBase64String(data)) : Uri.UnescapeDataString(data);
            else
            {
                try { bytes = b64 ? Convert.FromBase64String(data) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data)); }
                catch (FormatException) { Log.Warn($"{p.Name}: Bilddaten ungültig"); return null; }
                ext = meta.StartsWith("image/jpeg") || meta.StartsWith("image/jpg") ? ".jpg" : meta.StartsWith("image/gif") ? ".gif" : meta.StartsWith("image/bmp") ? ".bmp" : ".png";
            }
        }
        else if (image.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || image.TrimStart().StartsWith("<?xml"))
            svg = image;
        else
            return ResolvePluginImage(p, image);       // Pfad relativ zum Plugin

        if (svg != null) return SvgRef(svg);
        var hash = Convert.ToHexString(SHA1.HashData(bytes!))[..24];
        var file = Path.Combine(_cacheDir, hash + ext);
        if (!File.Exists(file)) File.WriteAllBytes(file, bytes!);
        return file;
    }

    readonly Dictionary<string, string> _pendingSvg = new();

    /// <summary>SVG kann GDI+ nicht zeichnen – die GUI rastert es (Browser) und schickt ein PNG zurück.</summary>
    string SvgRef(string svg)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(svg)))[..24];
        if (!File.Exists(Path.Combine(_cacheDir, "svg-" + hash + ".png")) && !_pendingSvg.ContainsKey(hash))
        {
            _pendingSvg[hash] = svg;
            RequestRaster(hash, svg);
        }
        return "svg:" + hash;
    }

    /// <summary>Bild aus dem Plugin-Ordner (Manifest-Angaben ohne Endung: @2x.png bevorzugt).</summary>
    string? ResolvePluginImage(Plugin p, string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return null;
        var basePath = Path.GetFullPath(Path.Combine(p.Dir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!basePath.StartsWith(Path.GetFullPath(p.Dir), StringComparison.OrdinalIgnoreCase)) return null;
        var hasExt = Path.HasExtension(basePath) && Path.GetExtension(basePath).Length <= 5;
        var cands = hasExt ? new[] { basePath } : new[] { basePath + "@2x.png", basePath + ".png", basePath + ".jpg", basePath + "@2x.jpg", basePath + ".svg", basePath + "@2x.svg" };
        foreach (var c in cands)
        {
            if (!File.Exists(c)) continue;
            if (c.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return SvgRef(File.ReadAllText(c));
            return c;
        }
        return null;
    }

    string? Materialize(string? img)
    {
        if (img == null || !img.StartsWith("svg:")) return img;
        var f = Path.Combine(_cacheDir, "svg-" + img[4..] + ".png");
        return File.Exists(f) ? f : null;
    }

    // ------------------------------------------------------------------ Darstellung

    /// <summary>Was auf einer Taste zu sehen ist (eingebaute Aktion: Konfiguration; Plugin: Bild/Titel des Plugins).</summary>
    /// <summary>Taste „Akkustand (Tablet)“: Prozent groß, darunter „Akku“ bzw. „lädt“; Farbe nach Ladestand.</summary>
    JsonObject BatteryLook(DeckView v, JsonObject raw)
    {
        var b = Tablets?.BatteryOf(v.Id);
        if (b is not { } bat || bat.level < 0)
            return new JsonObject { ["bg"] = "#333333", ["fg"] = "#9e9e9e", ["label"] = "–\nAkku", ["font_size"] = 26 };
        // Hintergrund zeigt den Ladestand: grün, ab 20 % orange, ab 10 % rot (am Kabel grün)
        var bg = bat.charging || bat.level > 20 ? "#2e7d32" : bat.level > 10 ? "#ef6c00" : "#c62828";
        return new JsonObject
        {
            ["bg"] = bg, ["fg"] = "#ffffff", ["font_size"] = 26,
            ["label"] = $"{bat.level} %\n{(bat.charging ? "lädt" : "Akku")}",
        };
    }

    /// <summary>
    /// Aussehen mit Tastenrahmen nach der Deck-Einstellung <c>frame</c>: "all" = jede Taste (auch leere),
    /// "defined" = nur belegte Tasten, sonst keiner.
    /// </summary>
    public JsonObject? FramedLook(DeckView v, int pos) => WithFrame(v, pos, Look(v, pos));

    JsonObject? WithFrame(DeckView v, int pos, JsonObject? look)
    {
        // Rahmen und Buttonfarbe je Menü (ohne eigene Angabe die des Decks)
        var d = Def(v);
        var mode = d.PageFrame(v.Page);
        bool frame = mode == "all" || (mode == "defined" && KeySpec(v, pos) != null);
        // Buttonfarbe: Hintergrund für alle Tasten ohne eigene Hintergrundfarbe (auch leere); schwarz = nichts zu tun
        var keyColor = d.PageKeyColor(v.Page);
        bool color = keyColor != DeckDef.DefaultKeyColor && look?["bg"] == null;
        if (!frame && !color) return look;
        var r = look == null ? new JsonObject() : (JsonObject)look.DeepClone();
        if (color) r["bg"] = keyColor;
        if (!frame) return r;
        r["frame"] = true;
        // Runde Tasten im erweiterten Game-Modus bekommen einen runden Rahmen
        if (Def(v).Type == DeckDef.Tablet && Def(v).PadList(v.Page)?.Any(p => (int?)p?["pos"] == pos) == true) r["frame_round"] = true;
        if (d.PageFrameColor(v.Page) is { } fc && fc != DeckDef.DefaultFrameColor) r["frame_color"] = fc;
        return r;
    }

    /// <summary>Aussehen einer Taste; „icon_fill“ der Taste (Icon über die ganze Taste) gilt für alle Arten von Tasten.</summary>
    public JsonObject? Look(DeckView v, int pos)
    {
        var look = LookInner(v, pos);
        if (look != null && KeySpec(v, pos)?["icon_fill"] is JsonValue fv && fv.TryGetValue<bool>(out var fill) && fill && look["icon_fill"] == null)
        {
            if (ReferenceEquals(look, KeySpec(v, pos))) look = (JsonObject)look.DeepClone();
            look["icon_fill"] = true;
        }
        return look;
    }

    JsonObject? LookInner(DeckView v, int pos)
    {
        var raw = KeySpec(v, pos);
        if ((string?)raw?["action"]?["type"] == "battery") return BatteryLook(v, raw!);
        if (raw?["plugin"] is not JsonObject pl) return WithUsableIcon(raw);
        if (BuiltinAction(raw) is { } builtin) return WithUsableIcon(BuiltinLook(v, pos, raw, builtin));
        var r = new JsonObject { ["bg"] = (string?)raw["bg"] ?? "#000000", ["title_overlay"] = true };
        foreach (var k in new[] { "fg", "font_size", "title_align" }) if (raw[k] != null) r[k] = raw[k]!.DeepClone();
        var inst = InstanceAt(v, pos);
        if ((string?)raw["icon"] == NoIcon)
        {
            // Icon in der Haupt Konfiguration entfernt: kein Plugin-Bild, nur Hintergrund und Anzeigetext (in der Schriftfarbe)
            r.Remove("title_overlay");
            if ((string?)raw["label"] is { Length: > 0 } nl) r["label"] = nl;
            if (inst?.Flash != null && Environment.TickCount64 < inst.FlashUntil) r["bg"] = inst.Flash == "ok" ? "#2e7d32" : "#c62828";
            return r;
        }
        if (inst == null)
        {
            // Plugin fehlt oder ist nicht installiert
            r["label"] = (string?)raw["label"] ?? (Plugins.Actions.ContainsKey((string?)pl["uuid"] ?? "") ? "" : "Plugin\nfehlt");
            if (UsableIcon((string?)raw["icon"]) is { } ic) r["icon"] = ic;
            return r;
        }
        if (inst.Action.Plugin.Disabled)
        {
            // Plugin deaktiviert: Taste bleibt belegt, zeigt das Standardbild und „aus“
            var defState = inst.Action.States.Count > 0 ? inst.Action.States[0] : null;
            if ((UsableIcon((string?)raw["icon"]) ?? Materialize(ResolvePluginImage(inst.Action.Plugin, defState?.Image ?? inst.Action.Icon))) is { } di) r["icon"] = di;
            r["label"] = (string?)raw["label"] is { Length: > 0 } dl ? dl + "\n(aus)" : "aus";
            return r;
        }
        if (MissingTabletFeature(inst))
        {
            // Taste braucht Diktat bzw. Vollbild vom Tablet, das Tablet kann es nicht (oder keins verbunden): für alle Plugins gleich
            r.Remove("title_overlay");
            r["label"] = "nicht\nverfügbar";
            r["fg"] = "#9AA0A8";
            return r;
        }
        if (inst.Flash != null && Environment.TickCount64 < inst.FlashUntil)
            return new JsonObject { ["bg"] = inst.Flash == "ok" ? "#2e7d32" : "#c62828", ["label"] = inst.Flash == "ok" ? "✔" : "!", ["font_size"] = 40 };
        var stDef = inst.Action.States.Count > inst.State ? inst.Action.States[inst.State] : null;
        // Eigenes Icon (in BullDeck gewählt) statt Plugin-Bild: wie bei „Programm/Befehl starten“ zeichnen –
        // Icon mittig (98/144), mit Anzeigetext darunter, nicht das Bild über die ganze Taste mit Titel darüber
        if (UsableIcon((string?)raw["icon"]) is { } own)
        {
            r.Remove("title_overlay");
            r["icon"] = own;
            if ((string?)raw["label"] is { Length: > 0 } ownLabel) r["label"] = ownLabel;
            return r;
        }
        var icon = UsableIcon((string?)raw["icon"])
                   ?? Materialize(inst.Images.TryGetValue(inst.State, out var si) ? si : inst.Images.TryGetValue(-1, out var ai) ? ai : ResolvePluginImage(inst.Action.Plugin, stDef?.Image ?? inst.Action.Icon));
        if (icon != null) r["icon"] = icon;
        var title = (string?)raw["label"]
                    ?? (inst.Titles.TryGetValue(inst.State, out var t) ? t : inst.Titles.TryGetValue(-1, out var ta) ? ta : stDef?.Title);
        if (stDef?.ShowTitle != false && !string.IsNullOrEmpty(title)) r["label"] = title;
        if (r["fg"] == null && stDef?.TitleColor is { } tc) r["fg"] = tc;
        if (r["title_align"] == null && stDef?.TitleAlignment is { } ta2) r["title_align"] = ta2;
        return r;
    }

    /// <summary>
    /// Eigenes Tasten-Icon in eine Datei umsetzen, die das Zeichnen lesen kann: .ico → größte Größe als PNG,
    /// .svg → vom Browser gerastert (bis dahin null). Andere Formate unverändert.
    /// </summary>
    /// <summary>
    /// Icons, die ein Plugin im Unterordner „icons“ mitliefert, nach icons\&lt;Plugin-Name&gt; kopieren, damit man sie
    /// bei „Icon wählen“ findet. Vorhandene Dateien werden nur ersetzt, wenn die des Plugins neuer ist.
    /// </summary>
    public void CopyPluginIcons(Plugin p)
    {
        var src = Path.Combine(p.Dir, "icons");
        if (!Directory.Exists(src)) return;
        // Ordnername = Name des GitHub-Repositorys (z. B. „BullDeck-Zwischenablage“), sonst der Plugin-Name
        var repo = p.Url is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsolutePath.Trim('/').Split('/').ElementAtOrDefault(1) : null;
        var name = string.Concat((repo ?? p.Name).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (name.Length == 0) name = p.Uuid;
        var dst = Path.Combine(_baseDir, "icons", name);
        int n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var fext = Path.GetExtension(f).ToLowerInvariant();
                if (!IconFiles.Extensions.Contains(fext)) continue;
                var target = Path.Combine(dst, Path.GetRelativePath(src, f));
                if (fext == ".xml")
                {
                    // Android-Vektorgrafik des Plugins: als SVG ablegen, damit man sie bei „Icon wählen“ sieht
                    var svgT = Path.ChangeExtension(target, ".svg");
                    if (File.Exists(svgT) && File.GetLastWriteTimeUtc(svgT) >= File.GetLastWriteTimeUtc(f)) continue;
                    if (VectorDrawable.ToSvg(File.ReadAllText(f)) is { } vs) { Directory.CreateDirectory(Path.GetDirectoryName(svgT)!); File.WriteAllText(svgT, vs); n++; }
                    continue;
                }
                if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(f)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(f, target, true);
                n++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Icons von {p.Name} nicht kopiert: {e.Message}"); }
        if (n > 0) Log.Info($"{n} Icon(s) von {p.Name} nach icons\\{name} kopiert");
    }

    /// <summary>Wert für „icon“: das Bild des Plugins ausblenden (Haupt Konfiguration → Icon „Entfernen“).</summary>
    public const string NoIcon = "none";

    string? UsableIcon(string? icon)
    {
        if (string.IsNullOrEmpty(icon) || icon == NoIcon) return icon == NoIcon ? null : icon;
        var path = Path.IsPathRooted(icon) ? icon : Path.Combine(_baseDir, icon);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".ico") return IconFiles.IcoAsPng(path, _cacheDir);
        if (ext == ".xml")
        {
            // Android-Vektorgrafik (z. B. aus icons\<Plugin> oder von Hand in config.json eingetragen)
            try { return VectorDrawable.ToSvg(File.ReadAllText(path)) is { } vsvg ? Materialize(SvgRef(vsvg)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Icon nicht lesbar: {path}"); return null; }
        }
        if (ext == ".svg")
        {
            try { return Materialize(SvgRef(File.ReadAllText(path))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Icon nicht lesbar: {path}"); return null; }
        }
        return icon;
    }

    JsonObject? WithUsableIcon(JsonObject? look)
    {
        if ((string?)look?["icon"] is not { } icon) return look;
        var usable = UsableIcon(icon);
        if (usable == icon) return look;
        var r = (JsonObject)look!.DeepClone();
        if (usable == null) r.Remove("icon"); else r["icon"] = usable;
        return r;
    }

    /// <summary>OpenDeck-Aktion, die BullDeck selbst ausführt (UUID, Einstellungen) – null, wenn ein Plugin zuständig ist.</summary>
    (string uuid, JsonObject settings)? BuiltinAction(JsonObject? spec)
    {
        if (spec?["plugin"] is not JsonObject pl || (string?)pl["uuid"] is not { } uuid) return null;
        if (!StarterPack.Handles(uuid) || Plugins.Actions.ContainsKey(uuid)) return null;
        return (uuid, pl["settings"] as JsonObject ?? new JsonObject());
    }

    JsonObject BuiltinLook(DeckView v, int pos, JsonObject raw, (string uuid, JsonObject settings) b)
    {
        var r = (JsonObject)raw.DeepClone();
        r.Remove("plugin");
        bool show = b.settings["show"] is JsonValue sv && sv.TryGetValue<bool>(out var s) && s;
        if (show && v.CommandOutput.TryGetValue((v.Page, pos), out var output)) r["label"] = output;
        // Standardtext nur ohne Icon – mit Icon und ohne Anzeigetext steht das Icon mittig
        else if (r["label"] == null && r["icon"] == null) r["label"] = StarterPack.Actions[b.uuid].Label;
        return r;
    }

    static string Sig(JsonObject? e) =>
        e == null ? "" : string.Join("|", new[] { "bg", "fg", "label", "icon", "font_size", "title_overlay", "title_align", "frame", "frame_color", "frame_round", "icon_fill" }.Select(k => e[k]?.ToJsonString() ?? ""));

    /// <summary>Tasten eines Decks neu zeichnen (Gerät nur bei Änderung) und die GUI benachrichtigen.</summary>
    void RenderKeys(DeckView v, IEnumerable<int> positions, bool force = false)
    {
        var changed = new List<int>();
        var keys = Def(v).Keys;
        bool device = v.Id == DeckDef.Fifine && Deck != null && !Sleeping;
        foreach (var pos in positions)
        {
            if (pos < 1 || pos > keys) continue;
            var look = FramedLook(v, pos);
            var sig = Sig(look);
            if (!force && v.Shown.TryGetValue(pos, out var old) && old == sig) continue;
            v.Shown[pos] = sig;
            v.Version[pos] = v.Version.GetValueOrDefault(pos) + 1;
            changed.Add(pos);
            if (device) QueueImage(pos, look);
            else if (Windows != null && Def(v).Type == DeckDef.Virtual) Windows.SetKey(v.Id, pos, look);
            else if (Tablets != null && Def(v).Type == DeckDef.Tablet) Tablets.SetKey(v.Id, pos, look);
        }
        if (changed.Count > 0) NotifyGui(new JsonObject { ["event"] = "keys", ["deck"] = v.Id, ["page"] = v.Page, ["changed"] = new JsonArray(changed.Select(p => (JsonNode)p).ToArray()) });
    }

    /// <summary>Alle Tasten aller Decks neu zeichnen (z. B. nach dem Rastern eines SVG).</summary>
    void RenderAllKeys(bool force = false)
    {
        foreach (var v in _views.Values) RenderKeys(v, Enumerable.Range(1, Def(v).Keys), force);
    }

    /// <summary>Laufende Aufnahmen der Fingerpositionen je Tablet-Deck: Menü und zuletzt gemeldete Punkte.</summary>
    internal readonly Dictionary<string, (string page, List<(double x, double y)> points)> _recording = new();

    /// <summary>Anordnung (runde Tasten oder Raster) der aktuellen Seite ans Tablet schicken.</summary>
    void SendLayout(DeckView v)
    {
        var d = Def(v);
        if (Tablets != null && d.Type == DeckDef.Tablet) Tablets.SetLayout(v.Id, d.PadList(v.Page));
    }

    // ------------------------------------------------------------------ Diktat vom Tablet (für alle Plugins)

    /// <summary>Laufendes Diktat je Tablet-Deck: Kontext der Plugin-Taste, die es angefordert hat.</summary>
    readonly Dictionary<string, string> _dictation = new();

    /// <summary>
    /// Plugin-Ereignis „bulldeck.dictation“ {action: start|stop|cancel, lang?}: Diktat am Tablet des Decks dieser Taste
    /// (liegt die Taste nicht auf einem Tablet-Deck: am ersten verbundenen Tablet). Antwort als „bulldeck.dictation“
    /// an dieselbe Taste: state = listening | partial | final | stopped | error | unavailable, text, error.
    /// </summary>
    void PluginDictation(KeyInstance inst, JsonNode? payload)
    {
        var action = (string?)payload?["action"] ?? "start";
        if (action == "status")
        {
            // Plugin fragt, ob Diktat für diese Taste möglich ist; Antwort jetzt und bei jeder Änderung der Tablets
            bool added;
            lock (_dictWatch) added = _dictWatch.Add(inst.Context);
            SendDictationStatus(inst.Context);
            if (added) lock (_sync) RenderInstance(inst);
            return;
        }
        if (action is not ("start" or "stop" or "cancel")) return;
        var lang = (string?)payload?["lang"] ?? "";
        if (lang.Length > 20 || !System.Text.RegularExpressions.Regex.IsMatch(lang, "^[A-Za-z-]*$")) lang = "";
        var own = DictationDeck(inst);
        string? deck;
        lock (_dictation)
        {
            // Anderes Diktat an diesem Tablet: übernimmt die neue Taste
            deck = Tablets?.Dictate(own, action, lang);
            if (deck == null)
            {
                if (action == "start") SendDictation(inst.Context, "unavailable", "", "Kein Tablet verbunden");
                return;
            }
            if (action == "start") _dictation[deck] = inst.Context;
        }
        Log.Info($"Diktat {action} am Tablet-Deck '{deck}' für {inst.Action.Plugin.Name}");
    }

    /// <summary>Tasten, deren Plugin den Diktat-Status abgefragt hat (bekommen Änderungen mitgeteilt).</summary>
    readonly HashSet<string> _dictWatch = new();

    // ------------------------------------------------------------------ Vollbild-Anzeige am Tablet (für alle Plugins)

    /// <summary>Offene Vollbild-Anzeige je Tablet-Deck: Kontext der Plugin-Taste.</summary>
    readonly Dictionary<string, string> _fullscreen = new();

    /// <summary>
    /// Plugin-Ereignis „bulldeck.fullscreen“ {action: status | open | frame | text | close, title?, text?, image? (Base64, JPEG/PNG)}.
    /// Bilder werden auf höchstens 1280 × 800 verkleinert und als JPEG geschickt. Antwort „bulldeck.fullscreen“ an die Taste:
    /// state = available | unavailable | open | closed.
    /// </summary>
    void PluginFullscreen(KeyInstance inst, JsonNode? payload)
    {
        var action = (string?)payload?["action"] ?? "";
        var own = DictationDeck(inst);
        if (action == "status")
        {
            bool added;
            lock (_dictWatch) added = _dictWatch.Add(inst.Context);
            SendFullscreenState(inst.Context, Tablets?.CanFullscreen(own) == true ? "available" : "unavailable");
            if (added) lock (_sync) RenderInstance(inst);
            return;
        }
        if (action is not ("open" or "frame" or "text" or "close")) return;
        string Clip(string k, int n) { var s = (string?)payload?[k] ?? ""; return s.Length > n ? s[..n] : s; }
        var title = Clip("title", 80); var text = Clip("text", 300);
        byte[]? jpeg = null;
        if (action == "frame")
        {
            var b64 = (string?)payload?["image"] ?? "";
            if (b64.Length == 0 || b64.Length > 8_000_000) return;
            byte[] raw;
            try { raw = Convert.FromBase64String(b64); } catch (FormatException) { return; }
            jpeg = Render.ScaleForTablet(raw, 1280, 800);
            if (jpeg == null || jpeg.Length > 600_000) return;
        }
        string? deck;
        lock (_fullscreen)
        {
            // Bilder nur von der Taste, die die Anzeige geöffnet hat
            if (action is "frame" or "text" && !_fullscreen.ContainsValue(inst.Context)) return;
            deck = Tablets?.Fullscreen(own, action, title, text, jpeg);
            if (deck == null) { if (action == "open") SendFullscreenState(inst.Context, "unavailable"); return; }
            if (action == "open") { _fullscreen[deck] = inst.Context; }
            if (action == "close") _fullscreen.Remove(deck);
        }
        if (action == "open") { SendFullscreenState(inst.Context, "open"); Log.Info($"Vollbild am Tablet-Deck '{deck}' für {inst.Action.Plugin.Name}"); }
        if (action == "close") SendFullscreenState(inst.Context, "closed");
    }

    void OnFullscreenClosed(string deckId)
    {
        string? ctx;
        lock (_fullscreen) { if (!_fullscreen.Remove(deckId, out ctx)) return; }
        SendFullscreenState(ctx, "closed");
    }

    void SendFullscreenState(string ctx, string state)
    {
        lock (_sync)
        {
            if (!_instances.TryGetValue(ctx, out var inst)) return;
            Plugins.Send(inst.Action.Plugin, Event("bulldeck.fullscreen", inst, new JsonObject { ["state"] = state }));
        }
    }

    /// <summary>Braucht diese Taste das Diktat? Manifest „BullDeckRequires“: ["dictation"] oder das Plugin hat den Diktat-Status abgefragt.</summary>
    bool NeedsDictation(KeyInstance inst)
    {
        if (inst.Action.Requires.Contains("dictation") || inst.Action.Requires.Contains("fullscreen")) return true;
        lock (_dictWatch) return _dictWatch.Contains(inst.Context);
    }

    /// <summary>Fehlt dem Tablet etwas, das die Taste braucht? (Manifest „BullDeckRequires“ bzw. abgefragter Status)</summary>
    bool MissingTabletFeature(KeyInstance inst)
    {
        if (!NeedsDictation(inst)) return false;
        var deck = DictationDeck(inst);
        var req = inst.Action.Requires;
        bool fs = req.Contains("fullscreen"), dict = req.Contains("dictation");
        if (!fs && !dict) dict = true;   // nur per Status abgefragt: wie bisher das Diktat
        return (dict && Tablets?.CanDictate(deck) != true) || (fs && Tablets?.CanFullscreen(deck) != true);
    }

    /// <summary>Tablets haben sich geändert: Status an die Plugins und Diktat-Tasten neu zeichnen („nicht verfügbar“).</summary>
    void DictationAvailabilityChanged()
    {
        SendDictationStatus();
        lock (_sync)
            foreach (var i in _instances.Values.Where(NeedsDictation).ToList()) RenderInstance(i);
    }

    string? DictationDeck(KeyInstance inst) => Cfg.FindDeck(inst.DeckId) is { Type: DeckDef.Tablet } ? inst.DeckId : null;

    void SendDictationStatus()
    {
        List<string> all;
        lock (_dictWatch) all = _dictWatch.ToList();
        foreach (var c in all) SendDictationStatus(c);
    }

    void SendDictationStatus(string ctx)
    {
        KeyInstance? inst;
        lock (_sync) _instances.TryGetValue(ctx, out inst);
        if (inst == null) { lock (_dictWatch) _dictWatch.Remove(ctx); return; }
        if (inst.Action.Requires.Contains("fullscreen"))
            SendFullscreenState(ctx, Tablets?.CanFullscreen(DictationDeck(inst)) == true ? "available" : "unavailable");
        if (inst.Action.Requires.Contains("fullscreen") && !inst.Action.Requires.Contains("dictation")) return;
        var ok = Tablets?.CanDictate(DictationDeck(inst)) == true;
        SendDictation(ctx, ok ? "available" : "unavailable", "", ok ? "" : "Tablet ohne Diktierfunktion oder nicht verbunden");
    }

    void OnDictation(string deckId, string state, string text, string err)
    {
        string? ctx;
        lock (_dictation)
        {
            if (!_dictation.TryGetValue(deckId, out ctx)) return;
            if (state is "final" or "stopped" or "error") _dictation.Remove(deckId);
        }
        SendDictation(ctx, state, text, err);
    }

    void SendDictation(string ctx, string state, string text, string err)
    {
        lock (_sync)
        {
            if (!_instances.TryGetValue(ctx, out var inst)) return;
            Plugins.Send(inst.Action.Plugin, Event("bulldeck.dictation", inst, new JsonObject { ["state"] = state, ["text"] = text, ["error"] = err }));
        }
    }

    /// <summary>Tastendruck von Tablet oder virtuellem Deck: Oberfläche lässt die Taste aufleuchten, solange sie gehalten wird.</summary>
    void PressFromDeck(DeckView v, int pos, bool down)
    {
        NotifyGui(new JsonObject { ["event"] = "press", ["deck"] = v.Id, ["page"] = v.Page, ["pos"] = pos, ["down"] = down });
        Press(v, pos, down: down, up: !down);
    }

    /// <summary>Aktuelle Seite eines Decks anzeigen (alle Tasten neu zeichnen).</summary>
    public void RenderPage(DeckView v)
    {
        lock (_sync)
        {
            SyncInstances();
            SendLayout(v);
            RenderKeys(v, Enumerable.Range(1, Def(v).Keys), force: true);
        }
        Log.Info($"Deck '{v.Id}': Seite '{v.Page}' angezeigt");
        NotifyGui(new JsonObject { ["event"] = "page", ["deck"] = v.Id, ["page"] = v.Page });
    }

    /// <summary>Alle Decks neu zeichnen (nach dem Laden der Konfiguration oder Plugin-Änderungen).</summary>
    public void RenderAll()
    {
        List<DeckView> views;
        lock (_sync) views = _views.Values.ToList();
        foreach (var v in views) RenderPage(v);
    }

    /// <summary>Bildspeicher des Geräts leeren und die aktuelle Seite neu zeichnen (Knopf in der GUI).</summary>
    public bool ClearDeviceMemory()
    {
        lock (_sync)
        {
            if (Deck == null) return false;
            try { Deck.ClearMemory(Enumerable.Range(1, Cfg.Device.Keys).Select(ImageForPos)); }
            catch (Exception e) { Log.Error("Gerät: " + e.Message); return false; }
            Main.Shown.Clear();
        }
        Log.Info("Gerätespeicher geleert");
        RenderPage(Main);
        return true;
    }

    int _releaseGen;

    /// <summary>
    /// Nach dem Loslassen einer Taste am Gerät alle Bilder kurz danach noch einmal schicken – nur ans Gerät.
    /// So bleibt kein falsches Bild stehen, falls das Gerät beim Drücken/Loslassen ein anderes Bild anzeigt.
    /// </summary>
    void ResendAfterRelease()
    {
        int gen = Interlocked.Increment(ref _releaseGen);
        Task.Delay(250).ContinueWith(_ =>
        {
            lock (_sync)
            {
                if (gen != _releaseGen || Deck == null || Sleeping) return;
                for (int pos = 1; pos <= Cfg.Device.Keys; pos++) QueueImage(pos, FramedLook(Main, pos));
            }
        });
    }

    // ------------------------------------------------------------------ Senden ans Gerät

    // Bilder gehen nicht direkt ans Gerät, sondern in eine Warteschlange, die ein eigener Thread abarbeitet.
    // So hält niemand die Sperre (_sync), während per USB übertragen wird – Tastendrücke werden sofort verarbeitet.
    // Pro Taste zählt nur das neueste Bild: Ist schon ein neueres da, wird das ältere gar nicht erst gezeichnet.
    readonly object _outLock = new();
    readonly Dictionary<int, (int image, JsonObject? look)> _outPending = new();
    readonly AutoResetEvent _outSignal = new(false);
    Thread? _outThread;

    /// <summary>Bild einer Taste zum Senden vormerken (aufrufen, während _sync gehalten wird).</summary>
    void QueueImage(int pos, JsonObject? look)
    {
        var entry = (ImageForPos(pos), (JsonObject?)look?.DeepClone());   // Kopie: die Konfiguration kann sich inzwischen ändern
        lock (_outLock)
        {
            _outPending[pos] = entry;
            _outThread ??= new Thread(OutLoop) { IsBackground = true, Name = "deck-write" };
            if (!_outThread.IsAlive) _outThread.Start();
        }
        _outSignal.Set();
    }

    void OutLoop()
    {
        while (true)
        {
            _outSignal.WaitOne();
            while (true)
            {
                int pos; (int image, JsonObject? look) item;
                lock (_outLock)
                {
                    if (_outPending.Count == 0) break;
                    pos = _outPending.Keys.Min();
                    item = _outPending[pos];
                    _outPending.Remove(pos);
                }
                Deck? d; DeviceConfig dc;
                lock (_sync) { d = Sleeping ? null : Deck; dc = Cfg.Device; }
                if (d == null) { lock (_outLock) _outPending.Clear(); break; }
                try
                {
                    d.SetImage(item.image, Render.KeyJpeg(item.look, dc, _baseDir), flush: false);
                    // Erst übernehmen, wenn nichts mehr ansteht – so erscheint eine Seite in einem Zug
                    bool more; lock (_outLock) more = _outPending.Count > 0;
                    if (!more) d.Flush();
                }
                catch (Exception e) { Log.Error("Gerät: " + e.Message); }
            }
        }
    }

    public void ShowPage(DeckView v, string? name)
    {
        lock (_sync)
        {
            if (name == null || !Def(v).HasPage(name)) { Log.Error($"Deck '{v.Id}': Seite '{name}' existiert nicht"); return; }
            if (name != v.Page) v.History.Push(v.Page);
            v.Page = name;
        }
        RenderPage(v);
    }

    public void Back(DeckView v)
    {
        lock (_sync)
        {
            var start = Def(v).StartPage;
            if (v.History.Count == 0) { if (v.Page == start) return; v.Page = start; }
            else v.Page = v.History.Pop();
        }
        RenderPage(v);
    }

    public void ChangeBrightness(int? set, int? delta)
    {
        Brightness = Math.Clamp(set ?? Brightness + (delta ?? 0), 0, 100);
        Deck?.SetBrightness(Brightness);
    }

    public void ToggleSleep()
    {
        if (Sleeping) WakeUp();
        else { Sleeping = true; Deck?.Sleep(); }
    }

    void WakeUp()
    {
        Sleeping = false;
        Deck?.Wake();
        Deck?.SetBrightness(Brightness);
        RenderPage(Main);
    }

    // ------------------------------------------------------------------ Tasten

    void OnKey(int hw, int state)
    {
        _lastActivity = DateTime.Now;
        if (Sleeping) { if (state != 0) WakeUp(); return; }
        // Neuere Firmware: 1 = gedrückt, 0 = losgelassen. Ältere meldet nur einen Druck.
        bool down, up;
        lock (_pressed)
        {
            if (state == 1) { _pressed.Add(hw); down = true; up = false; }
            else if (_pressed.Remove(hw)) { down = false; up = true; }
            else { down = up = true; }
        }
        var pos = PosForKey(hw);
        Log.Info($"Taste hw={hw} pos={pos?.ToString() ?? "-"} zustand={state}");
        if (pos is int p) Press(Main, p, down, up);
        if (up) ResendAfterRelease();
    }

    /// <summary>Taste eines Decks auslösen (vom Gerät oder aus der GUI).</summary>
    public void Press(DeckView v, int pos, bool down = true, bool up = true)
    {
        lock (_sync)
        {
            var spec = KeySpec(v, pos);
            if (BuiltinAction(spec) is { } b)
            {
                var page = v.Page;
                void Show(string text)
                {
                    lock (_sync)
                    {
                        v.CommandOutput[(page, pos)] = text;
                        if (v.Page == page) RenderKeys(v, [pos]);
                    }
                }
                StarterPack.Run(b.uuid, (JsonObject)b.settings.DeepClone(), down, up, Show);
                return;
            }
            if (spec?["plugin"] != null)
            {
                var inst = InstanceAt(v, pos);
                if (inst == null || !inst.Action.Plugin.Running) { Log.Warn($"Deck '{v.Id}', Taste {pos}: Plugin nicht verbunden"); return; }
                if (down) Plugins.Send(inst.Action.Plugin, Event("keyDown", inst));
                if (up)
                {
                    Plugins.Send(inst.Action.Plugin, Event("keyUp", inst));
                    if (inst.Action.States.Count == 2 && !inst.Action.DisableAutomaticStates)
                    {
                        inst.State = 1 - inst.State;     // Stream Deck schaltet Mehrfach-Zustände selbst um
                        RenderKeys(v, [pos]);
                    }
                }
                return;
            }
            var act = spec?["action"];
            if ((string?)act?["type"] == "hotkey" && !(down && up) && IsGamePage(v))
            {
                // Menü „für Games“: Taste so lange gedrückt halten wie die Deck-Taste (z. B. Laufen mit W)
                var keys = (string?)act["keys"] ?? "";
                if (down) HoldGameKey(v.Id, pos, keys);
                if (up) ReleaseGameKey(v.Id, pos);
                return;
            }
            if ((string?)act?["type"] == "hotkey" && (bool?)act["repeat"] == true && !(down && up))
            {
                // Shortcut mit „Wiederholen“: sofort einmal, dann wie die Tastatur wiederholen, bis losgelassen
                if (down) { _actions.Run(v, act); StartRepeat(v.Id, pos, (string?)act["keys"] ?? "", IsGamePage(v)); }
                if (up) StopRepeat(v.Id, pos);
                return;
            }
            if (up) StopRepeat(v.Id, pos);
            if (down) _actions.Run(v, act);
        }
    }

    /// <summary>Ist die aktuelle Seite dieses Decks ein Menü „für Games“ (nur Tablet-Decks)?</summary>
    public bool IsGamePage(DeckView v)
    {
        lock (_sync) { var d = Cfg.FindDeck(v.Id); return d?.Type == DeckDef.Tablet && d.IsGamePage(v.Page); }
    }

    /// <summary>Gehaltene Spieltasten je Deck-Taste (Kombination und Sicherung gegen „hängende“ Tasten).</summary>
    readonly Dictionary<(string deck, int pos), (string keys, CancellationTokenSource cts, Task down)> _held = new();

    void HoldGameKey(string deck, int pos, string keys)
    {
        if (keys.Length == 0) return;
        ReleaseGameKey(deck, pos);
        var cts = new CancellationTokenSource();
        var downTask = Task.Run(() =>
        {
            try { Input.GameDown(keys); } catch (Exception e) { Log.Warn("Spieltaste: " + e.Message); }
        });
        lock (_held) _held[(deck, pos)] = (keys, cts, downTask);
        // Sicherung: geht das Loslassen verloren (z. B. Bluetooth weg), nach 2 Minuten loslassen
        _ = Task.Delay(TimeSpan.FromMinutes(2), cts.Token).ContinueWith(t => { if (!t.IsCanceled) ReleaseGameKey(deck, pos); });
    }

    void ReleaseGameKey(string deck, int pos)
    {
        (string keys, CancellationTokenSource cts, Task down) h;
        lock (_held) { if (!_held.Remove((deck, pos), out h)) return; }
        h.cts.Cancel();
        // Erst loslassen, wenn das Drücken fertig ist (bei sehr kurzem Antippen)
        _ = h.down.ContinueWith(_ =>
        {
            try { Thread.Sleep(15); Input.GameUp(h.keys); } catch (Exception e) { Log.Warn("Spieltaste: " + e.Message); }
        }, TaskScheduler.Default);
    }

    readonly Dictionary<(string deck, int pos), CancellationTokenSource> _repeats = new();
    /// <summary>Tastenwiederholung der Windows-Tastatur, einmal beim Start von BullDeck gelesen.</summary>
    readonly (int delayMs, int intervalMs) _repeat = Input.Repeat;

    void StartRepeat(string deck, int pos, string keys, bool game = false)
    {
        if (keys.Length == 0) return;
        StopRepeat(deck, pos);
        var cts = new CancellationTokenSource();
        lock (_repeats) _repeats[(deck, pos)] = cts;
        var (delay, interval) = _repeat;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cts.Token);
                var until = DateTime.UtcNow.AddSeconds(30);   // Sicherung, falls das Loslassen verloren geht (z. B. Verbindung weg)
                while (!cts.IsCancellationRequested && DateTime.UtcNow < until)
                {
                    Input.Combo(keys, game);
                    await Task.Delay(interval, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Warn("Wiederholen: " + e.Message); }
        });
    }

    void StopRepeat(string deck, int pos)
    {
        CancellationTokenSource? cts;
        lock (_repeats) { _repeats.Remove((deck, pos), out cts); }
        cts?.Cancel();
    }

    // ------------------------------------------------------------------ Konfiguration

    /// <summary>Aktiviert/deaktiviert Plugins gemäß „disabled_plugins“ in der Konfiguration.</summary>
    void ApplyDisabledPlugins()
    {
        var disabled = Cfg.DisabledPlugins;
        foreach (var p in Plugins.Plugins.ToList())
        {
            bool off = disabled.Contains(p.Uuid);
            if (p.Disabled == off) continue;
            if (off) lock (_sync) foreach (var i in _instances.Values.Where(i => i.Action.Plugin == p)) { i.Appeared = false; i.Images.Clear(); i.Titles.Clear(); }
            Plugins.SetDisabled(p, off);
        }
    }

    /// <summary>
    /// Plugin-Ereignis „bulldeck.createKeys“ {keys: [{uuid, settings, label?}]}: legt Tasten dieses Plugins auf der
    /// Seite der aufrufenden Taste an – in der Reihenfolge der Positionen nach ihr (danach von vorn), nur auf freien
    /// Tasten, belegte werden nie überschrieben. Antwort „bulldeck.createKeys“ {created, skipped} (skipped = kein Platz).
    /// Wird aus dem Ereignis-Lock heraus aufgerufen.
    /// </summary>
    void PluginCreateKeys(KeyInstance inst, JsonNode? payload)
    {
        var list = (payload?["keys"] as JsonArray)?.OfType<JsonObject>().Take(200).ToList() ?? [];
        if (Cfg.FindDeck(inst.DeckId) is not { } def || list.Count == 0) return;
        var own = inst.Action.Plugin.Actions.Select(a => a.Uuid).ToHashSet();
        var free = Enumerable.Range(inst.Pos + 1, Math.Max(0, def.Keys - inst.Pos)).Concat(Enumerable.Range(1, Math.Max(0, inst.Pos - 1)))
            .Where(p => def.GetKey(inst.Page, p) == null).ToList();
        var placed = new List<int>();
        int skipped = 0;
        foreach (var k in list)
        {
            var uuid = (string?)k["uuid"];
            if (uuid == null || !own.Contains(uuid)) continue;   // nur Aktionen des eigenen Plugins
            if (placed.Count >= free.Count) { skipped++; continue; }
            var pos = free[placed.Count];
            var spec = new JsonObject { ["plugin"] = new JsonObject { ["uuid"] = uuid, ["settings"] = (k["settings"] as JsonObject)?.DeepClone() ?? new JsonObject() } };
            if ((string?)k["label"] is { Length: > 0 and <= 200 } label) spec["label"] = label;
            def.SetKey(inst.Page, pos, spec);
            placed.Add(pos);
        }
        if (placed.Count > 0)
        {
            SaveConfig();
            SyncInstances();
            if (View(inst.DeckId) is { } v && v.Page == inst.Page) RenderKeys(v, placed, force: true);
            Log.Info($"{inst.Action.Plugin.Name}: {placed.Count} Taste(n) angelegt{(skipped > 0 ? $", {skipped} ohne freien Platz" : "")}");
        }
        Plugins.Send(inst.Action.Plugin, Event("bulldeck.createKeys", inst, new JsonObject { ["created"] = placed.Count, ["skipped"] = skipped }));
    }

    /// <summary>Tasten, die „bulldeck.tablets“ abonniert haben (Kontexte).</summary>
    readonly HashSet<string> _tabletWatch = [];

    /// <summary>
    /// Antwort „bulldeck.tablets“ {tablets: [{deck, name, level (-1 = unbekannt), charging}]} – nur verbundene Tablets.
    /// Ohne <paramref name="only"/> an alle Abonnenten (bei Änderung). Im Lock aufrufen.
    /// </summary>
    void SendTabletBatteries(KeyInstance? only = null)
    {
        if (only == null && _tabletWatch.Count == 0) return;
        var arr = new JsonArray();
        foreach (var d in Cfg.Decks.Where(d => d.Type == DeckDef.Tablet))
            if (Tablets?.BatteryOf(d.Id) is { } b)
                arr.Add(new JsonObject { ["deck"] = d.Id, ["name"] = d.Name, ["level"] = b.level, ["charging"] = b.charging });
        _tabletWatch.RemoveWhere(c => !_instances.ContainsKey(c));
        var targets = only != null ? [only] : _tabletWatch.Select(c => _instances[c]).ToList();
        foreach (var i in targets)
            Plugins.Send(i.Action.Plugin, Event("bulldeck.tablets", i, new JsonObject { ["tablets"] = arr.DeepClone() }));
    }

    void SaveConfig()
    {
        var stamped = StampTabletConfigs();
        File.WriteAllText(_configPath, Cfg.ToJson());
        ScheduleTabletPush(stamped);
        _mtime = File.GetLastWriteTimeUtc(_configPath);
    }

    void MaybeReload()
    {
        DateTime m;
        try { m = File.GetLastWriteTimeUtc(_configPath); } catch (IOException) { return; }
        if (m == _mtime) return;
        _mtime = m;
        try
        {
            Thread.Sleep(150); // Editor fertig schreiben lassen
            var n = LoadConfig(_configPath);
            if (n.MigrateUrlKeys() || n.Migrated)
            {
                File.WriteAllText(_configPath, n.ToJson());
                _mtime = File.GetLastWriteTimeUtc(_configPath);
            }
            lock (_sync)
            {
                Cfg = n;
                _actions = new Actions(this, n);
                UpdatePluginDevices();
                SyncViews();
                UpdateWindows();
            }
            Tablets?.Reassign();
            Log.Info("Konfiguration neu geladen");
            ApplyDisabledPlugins();
            RenderAll();
        }
        catch (Exception e) { Log.Error($"config.json fehlerhaft, behalte alte: {e.Message}"); }
    }

    /// <summary>
    /// config.json laden. Ist sie noch im alten Format (eine Seitenliste), wird vor dem Umstellen
    /// eine Sicherung „config-sicherung-vor-mehreren-decks-&lt;datum&gt;.json“ daneben abgelegt.
    /// </summary>
    /// <summary>
    /// Umbenannte Plugins: alte Kennung → neue. Tasten mit der alten Kennung werden beim Laden umgestellt,
    /// damit sie nach dem Umbenennen nicht „Plugin fehlt“ zeigen.
    /// </summary>
    static readonly (string Old, string New)[] RenamedPlugins =
    [
        ("com.github.bullworks-at.fusionicons", "com.github.bullworks-at.fusioncontrol"),   // Fusion Icons → Fusion Control (Dez 2026)
    ];

    static Config LoadConfig(string path)
    {
        var text = File.ReadAllText(path);
        var renamed = text;
        foreach (var (o, n) in RenamedPlugins)
            renamed = renamed.Replace($"\"{o}.", $"\"{n}.").Replace($"\"{o}\"", $"\"{n}\"");
        if (renamed != text)
        {
            var backup = Path.Combine(Path.GetDirectoryName(path)!, $"config-sicherung-vor-umbenennung-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");
            File.WriteAllText(backup, text);
            File.WriteAllText(path, renamed);
            Log.Info($"Umbenannte Plugins in der Konfiguration umgestellt – Sicherung: {backup}");
            text = renamed;
        }
        var c = Config.Parse(text);
        if (c.Migrated)
        {
            var backup = Path.Combine(Path.GetDirectoryName(path)!, $"config-sicherung-vor-mehreren-decks-{DateTime.Now:yyyy-MM-dd-HHmmss}.json");
            File.WriteAllText(backup, text);
            Log.Info($"Konfiguration auf mehrere Decks umgestellt – Sicherung: {backup}");
        }
        return c;
    }

    /// <summary>Den Plugins gemeldete Geräte (je Deck eines) aus der Konfiguration übernehmen.</summary>
    void UpdatePluginDevices() =>
        PluginHost.Devices = Cfg.Decks.Select(d => (PluginHost.DeviceIdFor(d), d.Type == DeckDef.Fifine ? "BullDeck" : d.Name, d.Rows, d.Cols)).ToList();

    // ------------------------------------------------------------------ Start

    string InfoJson(Plugin p) => new JsonObject
    {
        ["application"] = new JsonObject
        {
            ["font"] = "", ["language"] = "de", ["platform"] = OperatingSystem.IsWindows() ? "windows" : "linux",
            ["platformVersion"] = Environment.OSVersion.Version.ToString(), ["version"] = "6.6.0",
        },
        ["plugin"] = new JsonObject { ["uuid"] = p.Uuid, ["version"] = p.Version },
        ["devicePixelRatio"] = 2,
        ["colors"] = new JsonObject
        {
            ["buttonPressedBackgroundColor"] = "#303030FF", ["buttonPressedBorderColor"] = "#646464FF",
            ["buttonPressedTextColor"] = "#969696FF", ["disabledColor"] = "#F7821B59",
            ["highlightColor"] = "#F7821BFF", ["mouseDownColor"] = "#CF6304FF",
        },
        ["devices"] = new JsonArray(PluginHost.Devices.Select(d =>
        {
            var o = PluginHost.DeviceInfo(d.name, d.rows, d.cols);
            o["id"] = d.id;
            return (JsonNode)o;
        }).ToArray()),
    }.ToJsonString();

    /// <summary>Server und Plugins starten (ohne Gerät – die GUI funktioniert auch so).</summary>
    /// <summary>
    /// Früher hieß das Programm „fdeck“ und der Datenordner „fdeck-data“ (Plugin-Einstellungen wie der
    /// Home-Assistant-Token, Protokolle, Zwischenspeicher). Einmalig umbenennen, damit nichts verloren geht.
    /// </summary>
    static void MigrateOldDataDir(string oldDir, string newDir)
    {
        if (!Directory.Exists(oldDir) || Directory.Exists(newDir)) return;
        // Ein übrig gebliebenes Edge der alten Version hält sonst Dateien im alten Ordner fest
        ChildProcesses.KillLeftovers("msedge", Path.Combine(oldDir, "edge-"));
        for (int i = 0; i < 10; i++)
        {
            try { Directory.Move(oldDir, newDir); Log.Info($"Datenordner übernommen: {oldDir} → {newDir}"); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(300); }
        }
        Log.Warn($"Alter Datenordner {oldDir} ist gesperrt und wurde nicht übernommen – Plugin-Einstellungen bitte neu eintragen oder den Ordner später von Hand in {Path.GetFileName(newDir)} umbenennen.");
    }

    public void StartServices(int? port = null)
    {
        Log.ToFile(Path.Combine(_dataDir, "logs", "bulldeck.log"));
        ChildProcesses.BindToThisProcess();
        ChildProcesses.KillLeftovers("msedge", Path.Combine(_dataDir, "edge-"));
        UpdatePluginDevices();
        Server = new WebServer(port ?? Cfg.GuiPort);
        Server.OnRequest = HandleHttp;
        Server.OnWebSocket = ws => { if (ws.Path.StartsWith("/gui")) ServeGui(ws); else Plugins.Serve(ws); };
        Log.Info($"Oberfläche/Plugin-Schnittstelle: http://127.0.0.1:{Server.Port}/");
        Plugins.Port = Server.Port;
        Plugins.InfoJson = InfoJson;
        Plugins.PluginConnected = OnPluginConnected;
        Plugins.ContextMessage = OnContextMessage;
        Plugins.InspectorChanged = OnInspectorChanged;
        Plugins.PluginOfContext = PluginOfContext;
        // Plugins neben dem Programm (mitgeliefert/selbst gebaut) und im Datenordner (importiert bzw. vom Setup geladen).
        // Gibt es eins doppelt, gilt das zuerst gefundene – deshalb der Datenordner zuerst.
        Plugins.Discover(AppPaths.PluginsDir, _appDir, AppPaths.AppPluginsDir);
        var disabled = Cfg.DisabledPlugins;
        foreach (var p in Plugins.Plugins) p.Disabled = disabled.Contains(p.Uuid);
        foreach (var p in Plugins.Plugins) CopyPluginIcons(p);
        Plugins.StartAll();
        StartWindows();
        StartTablets();
        RenderAll();
        Updates.StartPeriodic(() => NotifyGui(new JsonObject { ["event"] = "update" }));
        PluginUpdates.CheckOnStart(() => { lock (_sync) return Plugins.Plugins.ToList(); },
            () => NotifyGui(new JsonObject { ["event"] = "plugins" }));
    }

    bool TryOpenDeck()
    {
        try
        {
            var d = Deck.OpenFirst(Cfg.Device.Vid, Cfg.Device.Pid);
            d.KeyEvent += OnKey;
            d.Init(Brightness);
            d.ClearMemory(Enumerable.Range(1, Cfg.Device.Keys).Select(p => Deck.Maps(Cfg.Device, d.Vid).images is { } m ? m[p - 1] : p));
            if (!_splashShown) { _splashShown = true; ShowSplash(d); }
            lock (_sync) { Deck = d; Main.Shown.Clear(); }
            RenderPage(Main);
            d.Start(Cfg.Device.HeartbeatSeconds);
            _deckErrorLogged = false;
            NotifyGui(new JsonObject { ["event"] = "deck", ["connected"] = true });
            return true;
        }
        catch (Exception e)
        {
            if (!_deckErrorLogged) { Log.Error($"Deck nicht verfügbar: {e.Message} – versuche es weiter"); _deckErrorLogged = true; }
            return false;
        }
    }

    /// <summary>
    /// Startbild auf dem Deck: alle Tasten rot mit Verlauf, erste Reihe „BULL“, zweite „DECK“, rechts unten das Logo.
    /// Nach 3 Sekunden erscheinen die echten Tasten. Tastendrücke werden erst danach angenommen.
    /// </summary>
    void ShowSplash(Deck d)
    {
        try
        {
            var dc = Cfg.Device;
            var map = Deck.Maps(dc, d.Vid).images;
            for (int pos = 1; pos <= dc.Keys; pos++)
            {
                int row = (pos - 1) / dc.Cols, col = (pos - 1) % dc.Cols;
                string? word = row switch { 0 => "BULL", 1 => "DECK", _ => null };
                string? letter = word != null && col < word.Length ? word[col].ToString() : null;
                d.SetImage(map is { } m ? m[pos - 1] : pos, Render.SplashJpeg(letter, pos == dc.Keys, dc), flush: false);
            }
            d.Flush();
            Thread.Sleep(SplashMs);
        }
        catch (Exception e) { Log.Warn("Startbild: " + e.Message); }
    }

    readonly CancellationTokenSource _shutdown = new();
    public readonly Updater Updates = new();
    /// <summary>Suche nach neuen Plugin-Versionen beim Start, höchstens einmal pro Woche (installiert wird nur über den Knopf „Update“).</summary>
    public readonly PluginUpdates PluginUpdates = new();

    /// <summary>BullDeck geordnet beenden (z. B. für ein Update).</summary>
    public void Shutdown() => _shutdown.Cancel();

    public void Run(CancellationToken external = default, int? port = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(external, _shutdown.Token);
        external = linked.Token;
        try { StartServices(port); }
        catch (System.Net.Sockets.SocketException e)
        {
            Log.Error($"Port {port ?? Cfg.GuiPort} belegt – läuft BullDeck schon? ({e.Message})");
            return;
        }
        Log.Info("Läuft. Beenden mit Strg+C.");
        // Symbol im Infobereich: Linksklick = Oberfläche, Rechtsklick = Menü (öffnen, neu starten, beenden)
        using var tray = OperatingSystem.IsWindows()
            ? new TrayIcon(() => { bool open; lock (_gui) open = _gui.Any(g => g.Open); TrayIcon.OpenGui(open); },
                restart: () => { Log.Info("Neustart über das Symbol im Infobereich"); TrayIcon.StartNewHost(); Shutdown(); },
                quit: () => { Log.Info("Beendet über das Symbol im Infobereich"); Shutdown(); })
            : null;
        try
        {
            while (!external.IsCancellationRequested)
            {
                if (Deck == null) TryOpenDeck();
                var deck = Deck;
                using var both = deck != null ? CancellationTokenSource.CreateLinkedTokenSource(external, deck.Stopping) : CancellationTokenSource.CreateLinkedTokenSource(external);
                while (!both.Token.WaitHandle.WaitOne(1000))
                {
                    MaybeReload();
                    var idle = Cfg.Device.SleepAfterMinutes;
                    if (idle > 0 && !Sleeping && DateTime.Now - _lastActivity > TimeSpan.FromMinutes(idle)) ToggleSleep();
                    if (Deck == null && TryOpenDeck()) break;
                }
                if (deck != null && deck.Stopping.IsCancellationRequested && !external.IsCancellationRequested)
                {
                    lock (_sync) Deck = null;
                    deck.Dispose();
                    NotifyGui(new JsonObject { ["event"] = "deck", ["connected"] = false });
                }
            }
        }
        finally
        {
            lock (_sync) foreach (var i in _instances.Values.Where(i => i.Appeared)) Plugins.Send(i.Action.Plugin, Event("willDisappear", i));
            Plugins.Dispose();
            Server?.Dispose();
            Deck?.Dispose();
            Windows?.Dispose();     // gibt auch reservierten Platz am Bildschirmrand frei
            Tablets?.Dispose();
        }
    }
}
