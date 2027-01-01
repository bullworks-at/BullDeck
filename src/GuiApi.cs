using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace BullDeck;

/// <summary>Schnittstelle für die Oberfläche (BullDeck): HTTP-API, Vorschaubilder, Live-Meldungen per WebSocket.</summary>
public sealed partial class DeckApp
{
    readonly List<WsConnection> _gui = [];
    Process? _rasterWorker;

    public static readonly Dictionary<string, string> StandardLabels = new()
    {
        ["url"] = "Webseite öffnen", ["hotkey"] = "Shortcut", ["page"] = "Untermenü", ["back"] = "Zurück",
    };

    /// <summary>Weitere eingebaute Aktionen (nur per config.json), mit verständlichen Namen für die GUI.</summary>
    static readonly Dictionary<string, string> OtherLabels = new()
    {
        ["media"] = "Medientaste", ["text"] = "Text tippen", ["run"] = "Programm starten", ["brightness"] = "Helligkeit",
        ["sleep"] = "Display aus/an", ["homeassistant"] = "Home Assistant", ["focus"] = "Fenster nach vorne",
        ["multi"] = "Mehrere Aktionen", ["delay"] = "Pause", ["android"] = "Android-App starten", ["battery"] = "Akkustand (Tablet)",
    };

    /// <summary>Webseiten mit Plugins (Plugin-Dialog → „Plugin Webpages“). Nur diese Adressen werden geöffnet.</summary>
    static readonly Dictionary<string, string> PluginWebpages = new()
    {
        ["bullworks"] = "https://github.com/bullworks-at?tab=repositories&q=bulldeck&type=&language=&sort=",
        ["openaction"] = "https://marketplace.tacto.live/",
    };

    void NotifyGui(JsonObject msg)
    {
        List<WsConnection> list;
        lock (_gui) list = _gui.Where(g => g.Open).ToList();
        var text = msg.ToJsonString();
        foreach (var g in list) g.Send(text);
    }

    void RequestRaster(string id, string svg)
    {
        bool any;
        lock (_gui) any = _gui.Any(g => g.Open);
        if (any) NotifyGui(new JsonObject { ["event"] = "rasterize", ["id"] = id, ["svg"] = svg });
        else StartRasterWorker();
    }

    /// <summary>Kein GUI-Fenster offen: SVGs in einem unsichtbaren Edge rastern lassen.</summary>
    void StartRasterWorker()
    {
        if (_rasterWorker is { HasExited: false } || Server == null || PluginHost.EdgePath() is not { } edge) return;
        try
        {
            var psi = new ProcessStartInfo(edge) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run",
                                      $"--user-data-dir={Path.Combine(_dataDir, "edge-raster")}",
                                      $"http://127.0.0.1:{Server.Port}/gui/raster.html" })
                psi.ArgumentList.Add(a);
            _rasterWorker = Process.Start(psi);
        }
        catch (Exception e) { Log.Warn("SVG-Rasterung nicht möglich: " + e.Message); }
    }

    void ServeGui(WsConnection ws)
    {
        lock (_gui) _gui.Add(ws);
        lock (_sync)
            foreach (var (id, svg) in _pendingSvg)
                ws.Send(new JsonObject { ["event"] = "rasterize", ["id"] = id, ["svg"] = svg }.ToJsonString());
        string? msg;
        while ((msg = ws.Receive()) != null)
        {
            try
            {
                if (JsonNode.Parse(msg) is not JsonObject m) continue;
                if ((string?)m["event"] == "raster" && (string?)m["id"] is { } id && (string?)m["png"] is { } png)
                {
                    if (!Regex.IsMatch(id, "^[0-9A-F]{24}$")) continue;
                    File.WriteAllBytes(Path.Combine(_cacheDir, "svg-" + id + ".png"), Convert.FromBase64String(png));
                    lock (_sync) { _pendingSvg.Remove(id); RenderAllKeys(); }
                }
            }
            catch (Exception e) { Log.Debug("GUI-Nachricht: " + e.Message); }
        }
        lock (_gui) _gui.Remove(ws);
    }

    // ------------------------------------------------------------------ HTTP

    HttpResponse HandleHttp(HttpRequest r)
    {
        var p = r.Path;
        if (p == "/" || p == "/index.html")
        {
            var index = Path.Combine(_appDir, "gui", "index.html");
            if (!File.Exists(index))
                return HttpResponse.Text($"Die Oberfläche fehlt: {index} wurde nicht gefunden.\nBitte build.bat erneut ausführen.", 500);
            return WebServer.ServeFile(Path.Combine(_appDir, "gui"), "index.html");
        }
        if (p.StartsWith("/gui/")) return WebServer.ServeFile(Path.Combine(_appDir, "gui"), p[5..]);
        if (p == "/api/update") return HttpResponse.Json(Updates.ToJson().ToJsonString());
        if (p == "/api/ping") return HttpResponse.Json(new JsonObject { ["app"] = "BullDeck", ["version"] = Updater.CurrentVersion, ["port"] = Server?.Port }.ToJsonString());
        if (p == "/api/state") { lock (_sync) return HttpResponse.Json(State(GuiView(r.Q("deck"))).ToJsonString()); }
        if (p.StartsWith("/img/key/") && int.TryParse(p[9..], out var kp)) return Preview(r.Q("deck"), kp, iconOnly: r.Q("i") == "1");
        if (p == "/img/action") return ActionIcon(r.Q("uuid"));
        if (p == "/img/plugin") return PluginIcon(r.Q("uuid"));
        if (p.StartsWith("/plugins/"))
        {
            var rest = p[9..]; int slash = rest.IndexOf('/');
            if (slash < 0) return HttpResponse.NotFound;
            var pl = Plugins.Plugins.FirstOrDefault(x => x.Uuid == rest[..slash]);
            return pl == null ? HttpResponse.NotFound : WebServer.ServeFile(pl.Dir, rest[(slash + 1)..]);
        }
        if (p.StartsWith("/plugin-runner/")) return PluginRunner(p[15..]);
        if (p == "/api/menu/export") return ExportMenu(GuiView(r.Q("deck")), r.Q("page"));
        if (p == "/api/pi") { lock (_sync) return Inspector(GuiView(r.Q("deck")), int.TryParse(r.Q("pos"), out var ip) ? ip : 0); }
        if (r.Method != "POST") return HttpResponse.NotFound;
        if (!WebServer.SameOrigin(r, Server!.Port)) return HttpResponse.Text("Fremde Webseite – abgelehnt", 403);
        if (p == "/api/plugin/import") return ImportPlugin(r);

        JsonObject body;
        try { body = JsonNode.Parse(r.Body.Length == 0 ? "{}" : r.BodyText) as JsonObject ?? new JsonObject(); }
        catch (System.Text.Json.JsonException) { body = new JsonObject(); }
        DeckView gv;
        lock (_sync) gv = GuiView((string?)body["deck"]);
        switch (p)
        {
            case "/api/key": return SetKeyFromGui(gv, body);
            case "/api/submenu": return CreateSubmenu(gv, body);
            case "/api/open":
                if (body["back"] != null) Back(gv);
                else ShowPage(gv, (string?)body["page"]);
                lock (_sync) return HttpResponse.Json(State(gv).ToJsonString());
            case "/api/press":
                if ((int?)body["pos"] is int pp) Press(gv, pp);
                return HttpResponse.Json("{}");
            case "/api/move": return MoveKey(gv, body);
            case "/api/pad/record": return RecordPads(gv, body);
            case "/api/pad/update": return UpdatePad(gv, body);
            case "/api/key/paste": return PasteKey(gv, body);
            case "/api/menu/preview": return PreviewMenu(body);
            case "/api/menu/import-key": return ImportMenuKey(gv, body);
            case "/api/menu/import-all": return ImportMenuAll(gv, body);
            case "/api/key/links": return SubmenuLinks(gv, body);
            case "/api/gui/window": return SaveGuiWindow(body);
            case "/api/deck/create": return CreateDeck(body);
            case "/api/tablet/adopt": return AdoptTabletConfig(body);
            case "/api/tablet/approve":
                if ((string?)body["id"] is { Length: > 0 } aid) ApproveTablet(aid, (bool?)body["allow"] ?? false);
                lock (_sync) return HttpResponse.Json(State(gv).ToJsonString());
            case "/api/tablet/forget":
                if ((string?)body["id"] is { Length: > 0 } fid) ForgetTablet(fid);
                lock (_sync) return HttpResponse.Json(State(gv).ToJsonString());
            case "/api/deck/update": return UpdateDeck(gv, body);
            case "/api/deck/delete": return DeleteDeck(gv);
            case "/api/device/clear":
                return ClearDeviceMemory() ? HttpResponse.Json("{}") : HttpResponse.Text("Kein Deck verbunden.", 409);
            case "/api/inputsim/check":
                // Syntax von „Eingabe simulieren“ prüfen, ohne etwas auszuführen
                try { StarterPack.Parse((string?)body["text"] ?? ""); return HttpResponse.Json("{\"error\":null}"); }
                catch (Exception e) when (e is FormatException or OverflowException)
                { return HttpResponse.Json(new JsonObject { ["error"] = e.Message }.ToJsonString()); }
            case "/api/plugin/delete": return DeletePlugin(gv, body);
            case "/api/plugin/update": return UpdatePlugin(body, (string?)body["deck"]);
            case "/api/plugin/catalog": return Catalog(body);
            case "/api/plugin/install-catalog": return InstallFromCatalog(body, (string?)body["deck"]);
            case "/api/plugin/catalog-page":
            {
                // nur die GitHub-Seite eines Plugins aus der Übersicht öffnen
                if (_catalog.Find((string?)body["repo"] ?? "") is not { } ce) return HttpResponse.Text("Nicht in der Übersicht.", 404);
                PluginHost.OpenUrl($"https://github.com/{ce.Repo}");
                return HttpResponse.Json("{}");
            }
            case "/api/plugin/enable":
            {
                // {uuid, enabled}: Plugin aktivieren/deaktivieren – Tasten und Einstellungen bleiben erhalten
                var uuid = (string?)body["uuid"] ?? "";
                var pl = Plugins.Plugins.FirstOrDefault(x => string.Equals(x.Uuid, uuid, StringComparison.OrdinalIgnoreCase));
                if (pl == null) return HttpResponse.Text("Plugin nicht gefunden.", 404);
                bool enable = body["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e;
                lock (_sync) { Cfg.SetPluginDisabled(pl.Uuid, !enable); SaveConfig(); }
                ApplyDisabledPlugins();
                RenderAll();
                lock (_sync) return HttpResponse.Json(State(gv).ToJsonString());
            }
            case "/api/update/open-repo":
                PluginHost.OpenUrl(Updater.RepoUrl);
                return HttpResponse.Json("{}");
            case "/api/update/check-all":
            {
                // Rechtsklick auf den Update-Knopf: BullDeck und alle Plugins sofort prüfen (unabhängig von der Woche)
                List<Plugin> list;
                lock (_sync) list = Plugins.Plugins.ToList();
                Task.WaitAll([Updates.CheckAsync(), PluginUpdates.CheckAsync(list)], TimeSpan.FromSeconds(90));
                NotifyGui(new JsonObject { ["event"] = "plugins" });
                lock (_sync) return HttpResponse.Json(State(gv).ToJsonString());
            }
            case "/api/update/check":
                Updates.CheckAsync().Wait(TimeSpan.FromSeconds(40));
                return HttpResponse.Json(Updates.ToJson().ToJsonString());
            case "/api/update/install":
                try
                {
                    var v = Updates.InstallAsync(_appDir, _dataDir).GetAwaiter().GetResult();
                    // Antwort noch ausliefern, dann beenden – das Skript ersetzt die Dateien und startet neu
                    _ = Task.Delay(800).ContinueWith(_ => Shutdown());
                    return HttpResponse.Json(new JsonObject { ["installing"] = v }.ToJsonString());
                }
                catch (Exception e) when (e is InvalidOperationException or InvalidDataException or HttpRequestException or IOException)
                {
                    return HttpResponse.Text(e.Message, 409);
                }
            case "/api/plugin/website":
            {
                // nur die im Manifest hinterlegte Adresse öffnen, keine beliebigen URLs
                var pl = Plugins.Plugins.FirstOrDefault(x => x.Uuid == (string?)body["uuid"]);
                if (pl?.Url == null) return HttpResponse.Text("Keine Webseite hinterlegt.", 404);
                PluginHost.OpenUrl(pl.Url);
                return HttpResponse.Json("{}");
            }
            case "/api/plugin/webpage":
            {
                // nur Seiten aus der festen Liste öffnen, keine beliebigen URLs
                if (!PluginWebpages.TryGetValue((string?)body["id"] ?? "", out var url)) return HttpResponse.Text("Unbekannte Seite.", 404);
                PluginHost.OpenUrl(url);
                return HttpResponse.Json("{}");
            }
        }
        if (p == "/api/icon") return SaveIcon(r);
        if (p == "/api/android/icon") return AndroidIcon(body);
        if (p == "/api/icon/browse") return BrowseIcon();
        if (p == "/api/programs") return ListPrograms();
        if (p == "/api/colors") return UsedColors();
        if (p == "/api/icon/program") return IconFromProgram(body);
        return HttpResponse.NotFound;
    }

    /// <summary>Deck, das die GUI gerade bearbeitet (unbekannt/leer = fifine-Deck).</summary>
    DeckView GuiView(string? id) => View(id) ?? Main;

    static JsonObject DeckJson(DeckDef d)
    {
        var o = new JsonObject
        {
            ["id"] = d.Id, ["name"] = d.Name, ["type"] = d.Type, ["rows"] = d.Rows, ["cols"] = d.Cols, ["keySize"] = d.KeySize,
            ["frame"] = (string?)d.Node["frame"] ?? "none",
            ["frameColor"] = (string?)d.Node["frameColor"] ?? "#5A5A5A",
            ["keyColor"] = (string?)d.Node["keyColor"] ?? "#000000",
        };
        if (d.Type == DeckDef.Virtual) o["window"] = WindowSettings.Parse(d.Node["window"]).ToJson();
        o["menus"] = d.MenuTree();
        if (d.Type == DeckDef.Tablet) { o["orientation"] = (string?)d.Node["orientation"] ?? ""; o["storeOnTablet"] = StoreOnTablet(d); }
        if (d.Type == DeckDef.Tablet && d.Node["tablet"] is JsonObject t)
        {
            o["tablet"] = new JsonObject { ["id"] = (string?)t["id"], ["name"] = (string?)t["name"], ["w"] = (int?)t["w"], ["h"] = (int?)t["h"] };
            if ((int?)t["w"] is int w && (int?)t["h"] is int h) { o["screenW"] = w; o["screenH"] = h; }
        }
        return o;
    }

    JsonObject State(DeckView v)
    {
        var def = Def(v);
        var keys = new JsonArray();
        for (int pos = 1; pos <= def.Keys; pos++)
        {
            var spec = KeySpec(v, pos);
            string kind = "empty", type = "";
            bool hasPi = false, missing = false;
            string? context = null;
            if (BuiltinAction(spec) is { } builtin)
            {
                kind = "opendeck";          // eingebaute OpenDeck-Aktion (Starter Pack)
                type = "Standard: " + StarterPack.Actions[builtin.uuid].Name;   // wie im Menü „Standard“
            }
            else if (spec?["plugin"] is JsonObject pl)
            {
                kind = "plugin";
                var au = (string?)pl["uuid"] ?? "";
                if (Plugins.Actions.TryGetValue(au, out var act))
                {
                    type = $"{act.Plugin.Name}: {act.Name}";
                    hasPi = act.PropertyInspectorPath != null;
                    context = InstanceAt(v, pos)?.Context;
                }
                else { type = $"Plugin fehlt ({au})"; missing = true; }
            }
            else if (spec?["action"] is JsonNode a)
            {
                kind = "action";
                var t = a is JsonArray ? "multi" : (string?)a["type"] ?? "";
                type = StandardLabels.GetValueOrDefault(t, OtherLabels.GetValueOrDefault(t, t));
                // Aktionen aus dem Menü „Standard“ (auch Android-App starten, Akkustand) mit „Standard:“ davor
                if (StandardLabels.ContainsKey(t) || t is "android" or "battery") type = "Standard: " + type;
            }
            else if (spec != null && spec.Count > 0) kind = "label";
            keys.Add(new JsonObject
            {
                ["pos"] = pos, ["version"] = v.Version.GetValueOrDefault(pos), ["kind"] = kind, ["type"] = type,
                ["spec"] = spec?.DeepClone(), ["hasPi"] = hasPi, ["missing"] = missing, ["context"] = context,
            });
        }
        var usage = ActionUsage();
        var plugins = new JsonArray();
        foreach (var pl in Plugins.Plugins.OrderBy(x => x.Name))
            plugins.Add(new JsonObject
            {
                ["uuid"] = pl.Uuid, ["name"] = pl.Name, ["category"] = pl.Category, ["running"] = pl.Running, ["error"] = pl.Error,
                ["disabled"] = pl.Disabled,
                ["version"] = pl.Version, ["author"] = pl.Author, ["url"] = pl.Url,
                ["update"] = PluginUpdates.Available(pl)?.Version,
                ["latest"] = PluginUpdates.Latest(pl),
                ["folder"] = Path.GetRelativePath(SamePath(Path.GetDirectoryName(pl.Dir.TrimEnd(Path.DirectorySeparatorChar)) ?? "", PluginsDir) ? AppPaths.DataRoot : _appDir, pl.Dir).Replace('\\', '/'),
                ["keys"] = pl.Actions.Sum(a => usage.GetValueOrDefault(a.Uuid)),
                ["icon"] = $"/img/plugin?uuid={Uri.EscapeDataString(pl.Uuid)}",
                ["actions"] = new JsonArray(pl.Actions.Where(a => a.VisibleInList && a.SupportsKeypad).Select(a => (JsonNode)new JsonObject
                {
                    ["uuid"] = a.Uuid, ["name"] = a.Name, ["tooltip"] = a.Tooltip, ["hasPi"] = a.PropertyInspectorPath != null,
                    ["icon"] = $"/img/action?uuid={Uri.EscapeDataString(a.Uuid)}",
                }).ToArray()),
            });
        return new JsonObject
        {
            ["deck"] = DeckJson(def).Also(o => o["connected"] = Connected(def)),
            ["decks"] = new JsonArray(Cfg.Decks.Select(d => (JsonNode)DeckJson(d).Also(o => o["connected"] = Connected(d))).ToArray()),
            ["fifineConnected"] = Deck != null,
            ["tablets"] = new JsonArray((Tablets?.Tablets() ?? []).Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.id, ["name"] = t.name, ["via"] = t.via, ["w"] = t.w, ["h"] = t.h, ["assigned"] = t.assigned,
            }).ToArray()),
            ["tabletConfigs"] = new JsonArray((Tablets?.UnassignedWithConfig() ?? []).Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.id, ["name"] = t.name, ["time"] = t.cfgTime,
            }).ToArray()),
            ["pendingTablets"] = new JsonArray((Tablets?.Pending() ?? []).Select(t => (JsonNode)new JsonObject
            {
                ["id"] = t.id, ["name"] = t.name, ["via"] = t.via,
            }).ToArray()),
            ["approvedTablets"] = new JsonArray(ApprovedTablets().OfType<JsonObject>().Select(o => (JsonNode)new JsonObject
            {
                ["id"] = (string?)o["id"], ["name"] = (string?)o["name"], ["bt"] = !string.IsNullOrEmpty((string?)o["bt"]),
            }).ToArray()),
            ["androidApps"] = new JsonArray((def.Type == DeckDef.Tablet ? Tablets?.AppsOf(def.Id) ?? [] : [])
                .Select(a => (JsonNode)new JsonObject { ["pkg"] = a.pkg, ["name"] = a.name }).ToArray()),
            ["btStatus"] = Tablets?.BtStatus ?? "",
            ["limits"] = new JsonObject
            {
                ["minKeySize"] = DeckDef.MinKeySize, ["maxKeySize"] = DeckDef.MaxKeySize, ["maxRowsCols"] = DeckDef.MaxRowsCols, ["maxTabletKeys"] = TabletServer.MaxKeys,
                ["defaultKeySize"] = DeckDef.DefaultKeySize,
            },
            ["page"] = v.Page, ["startPage"] = def.StartPage,
            ["pageMode"] = def.Type == DeckDef.Tablet ? def.PageMode(v.Page) : "",
            ["pads"] = def.Type == DeckDef.Tablet ? def.PadList(v.Page) : null,
            ["recording"] = RecordingJson(v.Id),
            ["canBack"] = v.History.Count > 0 || v.Page != def.StartPage,
            ["pages"] = new JsonArray(def.PageNames.Select(n => (JsonNode)n).ToArray()),
            ["keys"] = keys, ["plugins"] = plugins, ["port"] = Server?.Port,
            ["update"] = Updates.ToJson(),
        };
    }

    /// <summary>Vorschaubild einer Taste für die Oberfläche. Gezeichnet wird außerhalb von <c>_sync</c>,
    /// damit viele Bildanfragen (große Decks) andere Aktionen wie das Verschieben nicht aufhalten.</summary>
    HttpResponse Preview(string? deck, int pos, bool iconOnly = false)
    {
        JsonObject? look; int devSize;
        lock (_sync)
        {
            var v = GuiView(deck);
            if (pos < 1 || pos > Def(v).Keys) return HttpResponse.NotFound;
            look = (JsonObject?)PreviewLook(v, pos)?.DeepClone();
            // Vorschau im Feld „Icon“: nur das eigene Icon, ohne Anzeigetext (wie es ohne Text auf der Taste stünde)
            if (iconOnly)
            {
                var own = (string?)KeySpec(v, pos)?["icon"];
                look = new JsonObject { ["bg"] = (string?)look?["bg"] ?? "#000000", ["icon"] = (string?)look?["icon"] ?? (own == NoIcon ? null : own) };
            }
            devSize = Cfg.Device.ImageSize;
        }
        const int size = 144;
        var d = new DeviceConfig { ImageSize = size };
        var jpg = Render.KeyJpeg(look, d, _baseDir, fontScale: (float)size / devSize);
        return HttpResponse.Bytes(jpg, "image/jpeg");
    }

    /// <summary>
    /// Aussehen für die Vorschau in der Oberfläche. Blendet ein Plugin eine Taste gerade aus (leeres Bild, kein Text –
    /// z. B. Teams-Tasten außerhalb einer Besprechung), zeigt die Vorschau das Symbol der Aktion dunkelgrau,
    /// damit man sieht, dass die Taste belegt ist. Gerät, Fenster und Tablets zeigen die Taste weiter leer.
    /// </summary>
    JsonObject? PreviewLook(DeckView v, int pos) => WithFrame(v, pos, PreviewLookRaw(v, pos));

    JsonObject? PreviewLookRaw(DeckView v, int pos)
    {
        var look = Look(v, pos);
        if (look == null || KeySpec(v, pos) is not { } raw || raw["plugin"] is not JsonObject || BuiltinAction(raw) != null) return look;
        if ((string?)raw["icon"] == NoIcon) return look;   // Icon bewusst entfernt
        if (InstanceAt(v, pos) is not { } inst || inst.Action.Plugin.Disabled) return look;
        if ((string?)look["label"] is { Length: > 0 }) return look;
        var icon = (string?)look["icon"];
        if (!string.IsNullOrEmpty(icon))
        {
            var path = Path.IsPathRooted(icon) ? icon : Path.Combine(_baseDir, icon);
            try { if (!Render.IsBlank(path)) return look; } catch { return look; }
        }
        var def = inst.Action.States.Count > 0 ? inst.Action.States[0] : null;
        var std = UsableIcon((string?)raw["icon"]) ?? Materialize(ResolvePluginImage(inst.Action.Plugin, def?.Image ?? inst.Action.Icon));
        if (std == null) return look;
        var stdPath = Path.IsPathRooted(std) ? std : Path.Combine(_baseDir, std);
        try { if (Render.IsBlank(stdPath)) std = Materialize(ResolvePluginImage(inst.Action.Plugin, inst.Action.Icon)) ?? std; } catch { }
        var r = (JsonObject)look.DeepClone();
        r["icon"] = std;
        r["dim"] = true;
        return r;
    }

    HttpResponse ActionIcon(string? uuid)
    {
        if (uuid == null || !Plugins.Actions.TryGetValue(uuid, out var a)) return HttpResponse.NotFound;
        return IconFile(a.Plugin, a.Icon ?? a.States.FirstOrDefault()?.Image);
    }

    HttpResponse PluginIcon(string? uuid)
    {
        var pl = Plugins.Plugins.FirstOrDefault(x => x.Uuid == uuid);
        return pl == null ? HttpResponse.NotFound : IconFile(pl, pl.Icon);
    }

    static HttpResponse IconFile(Plugin p, string? rel)
    {
        if (string.IsNullOrEmpty(rel)) return HttpResponse.NotFound;
        var b = Path.Combine(p.Dir, rel);
        foreach (var c in Path.HasExtension(b) ? new[] { b } : new[] { b + ".svg", b + "@2x.png", b + ".png" })
            if (File.Exists(c)) return WebServer.ServeFile(p.Dir, Path.GetRelativePath(p.Dir, c));
        return HttpResponse.NotFound;
    }

    /// <summary>Daten, mit denen die GUI die Einstellungsseite (Property Inspector) eines Plugins verbindet.</summary>
    HttpResponse Inspector(DeckView v, int pos)
    {
        var inst = InstanceAt(v, pos);
        if (inst?.Action.PropertyInspectorPath is not { } pi) return HttpResponse.NotFound;
        var actionInfo = new JsonObject
        {
            ["action"] = inst.Action.Uuid, ["context"] = inst.Context, ["device"] = DeviceIdOf(inst),
            ["payload"] = InstancePayload(inst),
        };
        return HttpResponse.Json(new JsonObject
        {
            ["url"] = $"/plugins/{Uri.EscapeDataString(inst.Action.Plugin.Uuid)}/{pi.TrimStart('/')}",
            ["port"] = Server?.Port, ["context"] = inst.Context,
            ["info"] = InfoJson(inst.Action.Plugin), ["actionInfo"] = actionInfo.ToJsonString(),
        }.ToJsonString());
    }

    /// <summary>HTML-Plugins: Seite laden und wie Stream Deck/OpenDeck verbinden.</summary>
    HttpResponse PluginRunner(string uuid)
    {
        uuid = Uri.UnescapeDataString(uuid);
        var pl = Plugins.Plugins.FirstOrDefault(x => x.Uuid == uuid);
        if (pl?.CodePath == null) return HttpResponse.NotFound;
        var src = $"/plugins/{Uri.EscapeDataString(pl.Uuid)}/{pl.CodePath.TrimStart('/')}";
        var html = $$"""
            <!doctype html><meta charset="utf-8"><title>{{pl.Name}}</title>
            <iframe id="f" src="{{src}}" style="width:100%;height:100%;border:0"></iframe>
            <script>
            const port = {{Server!.Port}}, uuid = {{System.Text.Json.JsonSerializer.Serialize(pl.Uuid)}}, info = {{System.Text.Json.JsonSerializer.Serialize(InfoJson(pl))}};
            document.getElementById('f').onload = () => {
              const w = document.getElementById('f').contentWindow;
              // Viele Plugins verbinden sich mit „localhost“ – auf 127.0.0.1 umbiegen (IPv6/Richtlinien)
              const WS = w.WebSocket;
              w.WebSocket = function (u, p) { return p === undefined ? new WS(String(u).replace(/^ws:\/\/localhost:/, 'ws://127.0.0.1:')) : new WS(String(u).replace(/^ws:\/\/localhost:/, 'ws://127.0.0.1:'), p); };
              w.WebSocket.prototype = WS.prototype;
              Object.assign(w.WebSocket, { CONNECTING: 0, OPEN: 1, CLOSING: 2, CLOSED: 3 });
              w.addEventListener('error', e => console.error('Plugin-Fehler:', e.message, e.filename + ':' + e.lineno));
              w.addEventListener('unhandledrejection', e => console.error('Plugin-Fehler (Promise):', String(e.reason)));
              const init = () => {
                if (typeof w.connectOpenActionSocket === 'function') w.connectOpenActionSocket(port, uuid, 'registerPlugin', info);
                else if (typeof w.connectElgatoStreamDeckSocket === 'function') w.connectElgatoStreamDeckSocket(port, uuid, 'registerPlugin', info);
                else setTimeout(init, 50);
              };
              init();
            };
            </script>
            """;
        return new HttpResponse { ContentType = "text/html; charset=utf-8", Body = Encoding.UTF8.GetBytes(html) };
    }

    /// <summary>
    /// POST /api/key/paste {deck, pos, from: {deck, page, pos}} – Taste kopieren, auch in ein anderes Deck.
    /// Öffnet die Taste ein Untermenü, wird es samt weiteren Untermenüs mitkopiert (neue Seitennamen).
    /// </summary>
    HttpResponse PasteKey(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            var def = Def(v);
            if ((int?)body["pos"] is not int pos || pos < 1 || pos > def.Keys) return HttpResponse.Text("pos fehlt", 400);
            if (body["from"] is not JsonObject f || Cfg.FindDeck((string?)f["deck"]) is not { } src
                || (string?)f["page"] is not { } page || (int?)f["pos"] is not int fpos)
                return HttpResponse.Text("Quelle fehlt", 400);
            if (src.GetKey(page, fpos) is not { } key) return HttpResponse.Text("Die kopierte Taste gibt es nicht mehr.", 409);
            var copy = src.CopyKeyTo(key, def);
            // Überschriebene Taste: ihre Untermenüs aufräumen wie beim Leeren
            foreach (var n in def.SubPagesOf(KeySpec(v, pos), v.Page)) def.RemovePage(n);
            def.SetKey(v.Page, pos, copy);
            v.CommandOutput.Remove((v.Page, pos));
            SaveConfig();
            SyncInstances();
            RenderKeys(v, [pos], force: true);
            Log.Info($"Taste kopiert: {src.Id}/{page}/{fpos} → {def.Id}/{v.Page}/{pos}");
            return HttpResponse.Json(State(v).ToJsonString());
        }
    }

    // ------------------------------------------------------------------ Decks anlegen/ändern/löschen

    static int? IntOf(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i
        : n is JsonValue s && s.TryGetValue<string>(out var t) && int.TryParse(t, out var j) ? j : null;

    /// <summary>Raster prüfen: Zeilen/Spalten 1–50, Tastengröße 32–256 px.</summary>
    static string? CheckGrid(int? rows, int? cols, int? keySize, bool tablet = false)
    {
        if (tablet && rows is int tr && cols is int tc && tr >= 1 && tc >= 1 && (long)tr * tc > TabletServer.MaxKeys)
            return $"Ein Tablet-Deck hat höchstens {TabletServer.MaxKeys} Tasten (Zeilen × Spalten).";
        if (rows is < 1 or > DeckDef.MaxRowsCols || cols is < 1 or > DeckDef.MaxRowsCols)
            return $"Zeilen und Spalten müssen zwischen 1 und {DeckDef.MaxRowsCols} liegen.";
        if (keySize is < DeckDef.MinKeySize or > DeckDef.MaxKeySize)
            return $"Die Tastengröße muss zwischen {DeckDef.MinKeySize} und {DeckDef.MaxKeySize} px liegen.";
        return null;
    }

    /// <summary>Fenster-Einstellungen aus der Anfrage übernehmen: window {show, topmost, reserve}.</summary>
    static WindowSettings WindowFromBody(JsonObject body, WindowSettings old)
    {
        if (body["window"] is not JsonObject w) return old;
        bool? B(string k) => w[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        return old with
        {
            Show = B("show") ?? old.Show, Topmost = B("topmost") ?? old.Topmost, Reserve = B("reserve") ?? old.Reserve,
            Color = WindowSettings.CleanColor((string?)w["color"]) ?? old.Color,
        };
    }

    /// <summary>
    /// Tablet zuordnen: body.tablet = Kennung (leer = keines). Ein Tablet gehört höchstens zu einem Deck.
    /// Name und Bildschirmgröße kommen vom verbundenen Tablet.
    /// </summary>
    void AssignTablet(DeckDef d, JsonObject body)
    {
        // Ausrichtung am Tablet: "landscape" | "portrait" | "" (= in der App eingestellt)
        if (body["orientation"] is JsonValue ov && ov.TryGetValue<string>(out var orient))
        {
            if (orient is "landscape" or "portrait") d.Node["orientation"] = orient; else d.Node.Remove("orientation");
        }
        // Konfiguration zusätzlich am Tablet speichern (TabletConfig.cs)
        if (body["storeOnTablet"] is JsonValue sv && sv.TryGetValue<bool>(out var store))
        {
            // Neu eingeschaltet: Zeit 0, damit eine schon am Tablet gespeicherte Fassung Vorrang hat
            if (store && (bool?)d.Node["store_on_tablet"] != true) { d.Node["store_on_tablet"] = true; d.Node["config_time"] = 0; d.Node["config_hash"] = ContentHash(d); }
            else { d.Node.Remove("store_on_tablet"); d.Node.Remove("config_time"); d.Node.Remove("config_hash"); }
        }
        if (body["tablet"] is not JsonValue tv || !tv.TryGetValue<string>(out var tid)) return;
        tid = tid.Trim();
        if (tid.Length == 0) { d.Node.Remove("tablet"); return; }
        foreach (var other in Cfg.Decks.Where(o => o != d && (string?)o.Node["tablet"]?["id"] == tid)) other.Node.Remove("tablet");
        var t = Tablets?.Tablets().FirstOrDefault(x => x.id == tid);
        var o = new JsonObject { ["id"] = tid, ["name"] = t?.name ?? (string?)d.Node["tablet"]?["name"] ?? "Tablet" };
        if (t is { } c) { o["w"] = c.w; o["h"] = c.h; }
        d.Node["tablet"] = o;
    }

    /// <summary>POST /api/deck/create {name, type: virtual|tablet, rows, cols, keySize}</summary>
    HttpResponse CreateDeck(JsonObject body)
    {
        var type = (string?)body["type"] ?? DeckDef.Virtual;
        if (type != DeckDef.Virtual && type != DeckDef.Tablet) return HttpResponse.Text("Unbekannter Deck-Typ.", 400);
        int rows = IntOf(body["rows"]) ?? 3, cols = IntOf(body["cols"]) ?? 5, size = IntOf(body["keySize"]) ?? DeckDef.DefaultKeySize;
        if (CheckGrid(rows, cols, size, type == DeckDef.Tablet) is { } err) return HttpResponse.Text(err, 400);
        DeckView v;
        lock (_sync)
        {
            var from = Cfg.FindDeck((string?)body["copyFrom"]);
            var d = Cfg.AddDeck((string?)body["name"] ?? "", type, rows, cols, size, from);
            if (type == DeckDef.Virtual) d.Node["window"] = WindowFromBody(body, new WindowSettings()).ToJson();
            if (type == DeckDef.Tablet) AssignTablet(d, body);
            SetFrame(d, body);
            SetFrameColor(d, body);
            SetKeyColor(d, body);
            SaveConfig();
            UpdatePluginDevices();
            SyncViews();
            UpdateWindows();
            v = _views[d.Id];
            Log.Info($"Deck angelegt: {d.Name} ({d.Id}, {d.Rows}×{d.Cols}){(from != null ? $", Kopie von {from.Name}" : "")}");
        }
        Tablets?.Reassign();
        RenderPage(v);
        lock (_sync) return HttpResponse.Json(State(v).ToJsonString());
    }

    JsonObject? RecordingJson(string deckId)
    {
        lock (_recording)
            return _recording.TryGetValue(deckId, out var r) ? new JsonObject { ["page"] = r.page, ["count"] = r.points.Count } : null;
    }

    /// <summary>
    /// POST /api/pad/record {deck, page, action: start|stop|cancel} – Fingerpositionen am Tablet aufzeichnen (erweiterter Game-Modus).
    /// „stop“ übernimmt die Punkte als runde Tasten (alle gleich groß) und schaltet das Menü auf den erweiterten Game-Modus.
    /// </summary>
    HttpResponse RecordPads(DeckView v, JsonObject body)
    {
        var action = (string?)body["action"] ?? "";
        string page;
        lock (_sync)
        {
            var d = Def(v);
            if (d.Type != DeckDef.Tablet) return HttpResponse.Text("Nur bei Tablet-Decks möglich.", 400);
            page = (string?)body["page"] ?? v.Page;
            if (!d.HasPage(page)) return HttpResponse.Text("Dieses Menü gibt es nicht.", 400);
        }
        switch (action)
        {
            case "start":
                if (Tablets?.Record(v.Id, true) != true) return HttpResponse.Text("Das Tablet ist nicht verbunden.", 400);
                lock (_recording) _recording[v.Id] = (page, []);
                Log.Info($"Deck '{v.Id}': Aufnahme der Tasten für Menü '{page}' gestartet");
                break;
            case "stop":
            {
                (string page, List<(double x, double y)> points) rec;
                lock (_recording) { if (!_recording.Remove(v.Id, out rec)) return HttpResponse.Text("Es läuft keine Aufnahme.", 400); }
                Tablets?.Record(v.Id, false);
                if (rec.points.Count == 0) return HttpResponse.Text("Es wurde keine Taste aufgezeichnet.", 400);
                lock (_sync)
                {
                    var d = Def(v);
                    d.SetPageMode(rec.page, DeckDef.ModeGameExtended);
                    var n = d.SetRecordedPads(rec.page, rec.points);
                    SaveConfig();
                    Log.Info($"Deck '{v.Id}': {n} runde Tasten für Menü '{rec.page}' aufgezeichnet");
                }
                RenderPage(v);
                break;
            }
            default:
                lock (_recording) _recording.Remove(v.Id);
                Tablets?.Record(v.Id, false);
                RenderPage(v);
                break;
        }
        lock (_sync) return HttpResponse.Json(State(v).ToJsonString());
    }

    /// <summary>POST /api/pad/update {deck, pos, x?, y?, r?, delete?} – runde Taste der aktuellen Seite verschieben, Größe ändern, löschen.</summary>
    HttpResponse UpdatePad(DeckView v, JsonObject body)
    {
        var pos = IntOf(body["pos"]) ?? 0;
        lock (_sync)
        {
            var d = Def(v);
            if (d.Type != DeckDef.Tablet) return HttpResponse.Text("Nur bei Tablet-Decks möglich.", 400);
            if ((bool?)body["add"] == true)
            {
                if (d.PageMode(v.Page) != DeckDef.ModeGameExtended) return HttpResponse.Text("Dieses Menü ist nicht im erweiterten Game-Modus.", 400);
                var n = d.AddPad(v.Page, (double?)body["x"] ?? 0.5, (double?)body["y"] ?? 0.5, (double?)body["r"] ?? DeckDef.DefaultPadRadius);
                if (n == 0) return HttpResponse.Text($"Alle {d.Keys} Tasten sind schon vergeben – im Menü „Deck …“ mehr Zeilen oder Spalten einstellen.", 400);
                SaveConfig();
            }
            else if (!d.UpdatePad(v.Page, pos, (double?)body["x"], (double?)body["y"], (double?)body["r"], (bool?)body["delete"] == true))
                return HttpResponse.Text("Diese Taste gibt es nicht.", 400);
            SaveConfig();
        }
        RenderPage(v);
        lock (_sync) return HttpResponse.Json(State(v).ToJsonString());
    }

    /// <summary>POST /api/deck/update {deck, name, rows, cols, keySize} – beim fifine-Deck nur der Name.</summary>
    HttpResponse UpdateDeck(DeckView v, JsonObject body)
    {
        int? rows = IntOf(body["rows"]), cols = IntOf(body["cols"]), size = IntOf(body["keySize"]);
        bool isTablet; int oldRows, oldCols;
        lock (_sync) { var od = Def(v); isTablet = od.Type == DeckDef.Tablet; oldRows = od.Rows; oldCols = od.Cols; }
        if (CheckGrid(rows, cols, size, isTablet) is { } err) return HttpResponse.Text(err, 400);
        if (isTablet && CheckGrid(rows ?? oldRows, cols ?? oldCols, null, true) is { } err2) return HttpResponse.Text(err2, 400);
        lock (_sync)
        {
            var d = Def(v);
            if (d.Type == DeckDef.Virtual) d.Node["window"] = WindowFromBody(body, WindowSettings.Parse(d.Node["window"])).ToJson();
            if (d.Type == DeckDef.Tablet && body["pageModes"] is JsonObject pm)
            {
                // Tastenmodus je Menü: "" Standard, "game", "game-extended"; nicht genannte Menüs = Standard
                foreach (var p in d.PageNames.ToList()) d.SetPageMode(p, (string?)pm[p]);
            }
            if (d.Type == DeckDef.Tablet) AssignTablet(d, body);
            Cfg.UpdateDeck(d, (string?)body["name"], rows, cols, size);
            SetFrame(d, body);
            SetFrameColor(d, body);
            SetKeyColor(d, body);
            if (body["pageLooks"] is JsonObject pl)
            {
                // Rahmen und Farben je Menü {page: {frame, frameColor, keyColor}}
                foreach (var (page, val) in pl)
                    if (val is JsonObject lk)
                        d.SetPageLook(page, (string?)lk["frame"],
                            WindowSettings.CleanColor((string?)lk["frameColor"] ?? "") , WindowSettings.CleanColor((string?)lk["keyColor"] ?? ""));
            }
            SaveConfig();
            UpdatePluginDevices();
            SyncViews();
            UpdateWindows();
            v.Shown.Clear();
        }
        Tablets?.Reassign();
        RenderPage(v);
        lock (_sync) return HttpResponse.Json(State(v).ToJsonString());
    }

    /// <summary>Tastenrahmen: "all" | "defined" | "none" (Standard, wird nicht gespeichert).</summary>
    static void SetFrame(DeckDef d, JsonObject body)
    {
        if (body["frame"] is not JsonValue fv || !fv.TryGetValue<string>(out var f)) return;
        if (f is "all" or "defined") d.Node["frame"] = f; else d.Node.Remove("frame");
    }

    /// <summary>Buttonfarbe (#RRGGBB) für alle Deck-Arten: Hintergrund von Tasten ohne eigene Farbe; Standard schwarz wird nicht gespeichert.</summary>
    static void SetKeyColor(DeckDef d, JsonObject body)
    {
        if (body["keyColor"] is not JsonValue cv || !cv.TryGetValue<string>(out var c)) return;
        c = WindowSettings.CleanColor(c) ?? "#000000";
        if (c == "#000000") d.Node.Remove("keyColor"); else d.Node["keyColor"] = c;
    }

    /// <summary>Rahmenfarbe (#RRGGBB) für alle Deck-Arten; Standard dunkelgrau #5A5A5A wird nicht gespeichert.</summary>
    static void SetFrameColor(DeckDef d, JsonObject body)
    {
        if (body["frameColor"] is not JsonValue cv || !cv.TryGetValue<string>(out var c)) return;
        c = WindowSettings.CleanColor(c) ?? "#5A5A5A";
        if (c == "#5A5A5A") d.Node.Remove("frameColor"); else d.Node["frameColor"] = c;
    }

    /// <summary>POST /api/deck/delete {deck} – Deck mit allen Seiten löschen (nicht das fifine-Deck).</summary>
    HttpResponse DeleteDeck(DeckView v)
    {
        lock (_sync)
        {
            var d = Def(v);
            if (d.IsFifine) return HttpResponse.Text("Das Hardware-Deck kann nicht gelöscht werden.", 409);
            Cfg.RemoveDeck(d);
            SaveConfig();
            UpdatePluginDevices();
            SyncViews();
            UpdateWindows();
            SyncInstances();
            Log.Info($"Deck gelöscht: {d.Name} ({d.Id})");
        }
        Tablets?.Reassign();
        lock (_sync) return HttpResponse.Json(State(Main).ToJsonString());
    }

    // ------------------------------------------------------------------ Änderungen aus der GUI

    /// <summary>
    /// Größe und Position des Oberflächenfensters merken (BullDeck.exe öffnet es beim nächsten Mal wieder so).
    /// Datei: %LOCALAPPDATA%\BullDeck\gui-window.json
    /// </summary>
    static HttpResponse SaveGuiWindow(JsonObject body)
    {
        int w = Math.Clamp(IntOf(body["w"]) ?? 0, 0, 20000), h = Math.Clamp(IntOf(body["h"]) ?? 0, 0, 20000);
        if (w < 400 || h < 300) return HttpResponse.Json("{}");
        var o = new JsonObject
        {
            ["w"] = w, ["h"] = h,
            ["x"] = Math.Clamp(IntOf(body["x"]) ?? 0, -20000, 20000), ["y"] = Math.Clamp(IntOf(body["y"]) ?? 0, -20000, 20000),
            ["max"] = (bool?)body["max"] ?? false,
        };
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BullDeck");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "gui-window.json"), o.ToJsonString());
        }
        catch (Exception e) { Log.Debug("Fenstergröße nicht gespeichert: " + e.Message); }
        return HttpResponse.Json("{}");
    }

    /// <summary>
    /// Für das Löschen einer Untermenü-Taste: wo das Untermenü (bzw. Untermenüs der Taste) sonst noch verlinkt ist.
    /// Antwort: {"pages":["…"],"others":[{"page":"…","pos":3,"label":"…"}]}
    /// </summary>
    HttpResponse SubmenuLinks(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            var def = Def(v);
            if ((int?)body["pos"] is not int pos || pos < 1 || pos > def.Keys) return HttpResponse.Text("pos fehlt", 400);
            var key = KeySpec(v, pos);
            var targets = Config.PageTargets(key).ToHashSet();
            var others = new JsonArray();
            foreach (var page in def.PageNames.ToList())
                for (int p = 1; p <= def.Keys; p++)
                {
                    if (page == v.Page && p == pos) continue;
                    var k = def.GetKey(page, p);
                    if (k == null || !Config.PageTargets(k).Any(targets.Contains)) continue;
                    others.Add(new JsonObject { ["page"] = page, ["pos"] = p, ["label"] = ((string?)k["label"] ?? "").Replace("\n", " ").Trim() });
                }
            return HttpResponse.Json(new JsonObject { ["pages"] = new JsonArray(targets.Select(t => (JsonNode)t).ToArray()), ["others"] = others }.ToJsonString());
        }
    }

    HttpResponse SetKeyFromGui(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            var def = Def(v);
            if ((int?)body["pos"] is not int pos || pos < 1 || pos > def.Keys) return HttpResponse.Text("pos fehlt", 400);
            var spec = body["spec"] as JsonObject;
            if (spec != null)
            {
                spec = (JsonObject)spec.DeepClone();
                // Leere Felder entfernen, damit die Konfiguration übersichtlich bleibt
                foreach (var k in spec.Where(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length == 0).Select(kv => kv.Key).ToList())
                    spec.Remove(k);
                if (spec["plugin"] is JsonObject pl)
                {
                    // Einstellungen behalten, wenn die gleiche Plugin-Aktion bleibt.
                    // Bei echten Plugins gelten immer die gespeicherten Einstellungen: Die Oberfläche schickt beim
                    // Ändern von Anzeigetext, Icon usw. die Einstellungen mit, die sie beim Öffnen der Taste hatte.
                    // Hat die Einstellungsseite des Plugins inzwischen etwas geändert (z. B. das Gerät), wäre das sonst weg.
                    var old = KeySpec(v, pos)?["plugin"] as JsonObject;
                    bool same = old != null && (string?)old["uuid"] == (string?)pl["uuid"] && old["settings"] is JsonObject;
                    bool realPlugin = BuiltinAction(spec) == null;
                    if (same && (realPlugin || pl["settings"] is not JsonObject)) pl["settings"] = old!["settings"]!.DeepClone();
                    else if (pl["settings"] is not JsonObject) pl["settings"] = new JsonObject();
                }
                if (spec.Count == 0) spec = null;
            }
            // Wird eine Taste mit Untermenü geleert, verschwinden auch ihre Untermenüs.
            // keepSub: Nutzer will nur die Taste löschen, das Untermenü bleibt
            bool keepSub = (bool?)body["keepSub"] ?? false;
            var removed = spec == null && !keepSub ? def.SubPagesOf(KeySpec(v, pos), v.Page) : [];
            def.SetKey(v.Page, pos, spec);
            v.CommandOutput.Remove((v.Page, pos));
            foreach (var name in removed)
            {
                def.RemovePage(name);
                foreach (var k in v.CommandOutput.Keys.Where(k => k.Item1 == name).ToList()) v.CommandOutput.Remove(k);
            }
            if (removed.Count > 0)
            {
                var keep = v.History.Reverse().Where(p => !removed.Contains(p) && def.HasPage(p)).ToList();
                v.History.Clear();
                foreach (var p in keep) v.History.Push(p);
                Log.Info($"Deck '{v.Id}': Untermenüs gelöscht: {string.Join(", ", removed)}");
            }
            SaveConfig();
            SyncInstances();
            RenderKeys(v, [pos], force: true);
            return HttpResponse.Json(State(v).ToJsonString());
        }
    }

    HttpResponse MoveKey(DeckView v, JsonObject body)
    {
        if ((int?)body["from"] is not int from || (int?)body["to"] is not int to) return HttpResponse.Text("from/to fehlt", 400);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        lock (_sync)
        {
            var tLock = sw.ElapsedMilliseconds;
            var def = Def(v);
            if (from < 1 || to < 1 || from > def.Keys || to > def.Keys) return HttpResponse.Text("from/to ungültig", 400);
            var a = KeySpec(v, from)?.DeepClone() as JsonObject; var b = KeySpec(v, to)?.DeepClone() as JsonObject;
            def.SetKey(v.Page, to, a); def.SetKey(v.Page, from, b);
            SaveConfig();
            var tSave = sw.ElapsedMilliseconds;
            SyncInstances();
            var tPlugins = sw.ElapsedMilliseconds;
            RenderKeys(v, [from, to], force: true);
            var tRender = sw.ElapsedMilliseconds;
            var json = State(v).ToJsonString();
            Log.Info($"Taste verschoben ({v.Id} {from}→{to}): Warten auf Sperre {tLock} ms, Speichern {tSave - tLock} ms, Plugins {tPlugins - tSave} ms, Zeichnen {tRender - tPlugins} ms, Antwort {sw.ElapsedMilliseconds - tRender} ms");
            return HttpResponse.Json(json);
        }
    }

    HttpResponse CreateSubmenu(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            var def = Def(v);
            if ((int?)body["pos"] is not int pos || pos < 1 || pos > def.Keys) return HttpResponse.Text("pos fehlt", 400);
            var name = def.NewPageName((string?)body["name"] ?? "Untermenü");
            var existing = KeySpec(v, pos);
            var spec = new JsonObject { ["label"] = (string?)existing?["label"] ?? name, ["action"] = new JsonObject { ["type"] = "page", ["page"] = name } };
            foreach (var k in new[] { "icon", "bg", "fg", "font_size" }) if (existing?[k] != null) spec[k] = existing[k]!.DeepClone();
            def.SetKey(v.Page, pos, spec);
            // Im neuen Untermenü gleich eine Zurück-Taste (oben links)
            def.SetKey(name, 1, new JsonObject { ["label"] = "← Zurück", ["bg"] = "#333333", ["action"] = new JsonObject { ["type"] = "back" } });
            SaveConfig();
            SyncInstances();
            RenderKeys(v, [pos], force: true);
            var st = State(v); st["created"] = name;
            return HttpResponse.Json(st.ToJsonString());
        }
    }

    /// <summary>
    /// Windows-Dialog „Öffnen“ im Ordner „icons“ neben config.json. Dateien aus diesem Ordner werden direkt verwendet,
    /// andere nach icons\user kopiert. Antwort: {"path": "icons/…"} oder {"cancel": true}.
    /// </summary>
    HttpResponse BrowseIcon()
    {
        var root = Path.Combine(_baseDir, "icons");
        string? file;
        try
        {
            file = FileDialog.OpenFile("Icon wählen", root,
                [("Bilder (PNG, JPG, GIF, BMP, ICO, SVG, Android-XML)", string.Join(';', IconFiles.Extensions.Select(e => "*" + e))), ("Alle Dateien", "*.*")]);
        }
        catch (Exception e)
        {
            // z. B. kein Windows oder COM-Fehler – die GUI nimmt dann den Dialog des Browsers
            Log.Warn("Dateidialog: " + e.Message);
            return HttpResponse.Text("Dateidialog nicht verfügbar: " + e.Message, 501);
        }
        if (file == null) return HttpResponse.Json("{\"cancel\":true}");
        if (!IconFiles.Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            return HttpResponse.Text("Nur PNG, JPG, GIF, BMP, ICO, SVG oder Android-XML", 400);
        var full = Path.GetFullPath(file);
        if (Path.GetExtension(full).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            // Android-Vektorgrafik: als SVG unter icons\user ablegen (die XML-Datei bleibt unverändert)
            byte[] bytes;
            try { bytes = File.ReadAllBytes(full); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return HttpResponse.Text("Datei nicht lesbar: " + e.Message, 400); }
            var svgPath = IconFiles.XmlToSvgFile(Path.Combine(root, "user", Path.GetFileName(full)), bytes);
            if (svgPath == null) return HttpResponse.Text("Die XML-Datei ist keine Android-Vektorgrafik (<vector>).", 400);
            return HttpResponse.Json(new JsonObject { ["path"] = Path.GetRelativePath(_baseDir, svgPath).Replace('\\', '/') }.ToJsonString());
        }
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            // Datei von woanders: als Kopie ablegen, damit config.json nicht von fremden Ordnern abhängt
            var dir = Path.Combine(root, "user");
            Directory.CreateDirectory(dir);
            var name = Path.GetFileName(full);
            var target = Path.Combine(dir, name);
            for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} {i}{Path.GetExtension(name)}");
            File.Copy(full, target);
            full = target;
        }
        var rel = Path.GetRelativePath(_baseDir, full).Replace('\\', '/');
        return HttpResponse.Json(new JsonObject { ["path"] = rel }.ToJsonString());
    }

    /// <summary>„Icon aus Programm …“: laufende Programme mit Fenster, je mit kleinem Symbol (Data-URL).</summary>
    /// <summary>
    /// Farbauswahl: alle Farben (#RRGGBB), die in der config.json vorkommen – Tasten (bg, fg), Decks (Rahmen-,
    /// Button-, Fensterfarbe) und Plugin-Einstellungen –, nach Häufigkeit; je Farbe, wo sie verwendet wird.
    /// </summary>
    HttpResponse UsedColors()
    {
        var found = new Dictionary<string, (int count, HashSet<string> where)>(StringComparer.OrdinalIgnoreCase);
        void Walk(JsonNode? n, string key)
        {
            switch (n)
            {
                case JsonObject o: foreach (var (k, v) in o) Walk(v, k); break;
                case JsonArray a: foreach (var v in a) Walk(v, key); break;
                case JsonValue v when v.TryGetValue<string>(out var str) && System.Text.RegularExpressions.Regex.IsMatch(str, "^#[0-9a-fA-F]{6}$"):
                    var c = str.ToUpperInvariant();
                    if (!found.TryGetValue(c, out var e)) found[c] = e = (0, []);
                    e.where.Add(key);
                    found[c] = (e.count + 1, e.where);
                    break;
            }
        }
        try { lock (_sync) Walk(JsonNode.Parse(File.ReadAllText(_configPath)), ""); }
        catch (Exception ex) { Log.Debug("Farben lesen: " + ex.Message); }
        var arr = new JsonArray(found.OrderByDescending(x => x.Value.count).ThenBy(x => x.Key)
            .Select(x => (JsonNode)new JsonObject { ["color"] = x.Key, ["count"] = x.Value.count, ["where"] = string.Join(", ", x.Value.where.Order()) }).ToArray());
        return HttpResponse.Json(new JsonObject { ["colors"] = arr }.ToJsonString());
    }

    static readonly Dictionary<string, string?> ProgIconCache = new(StringComparer.OrdinalIgnoreCase);

    static HttpResponse ListPrograms()
    {
        var arr = new JsonArray();
        foreach (var (name, path) in ProgramIcons.Running())
        {
            // Symbole merken – die Liste wird bei offenem Fenster alle 3 s neu abgefragt
            string? url;
            lock (ProgIconCache)
                if (!ProgIconCache.TryGetValue(path, out url))
                {
                    try { url = ProgramIcons.Png(path, 32) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null; } catch { url = null; }
                    ProgIconCache[path] = url;
                }
            arr.Add(new JsonObject { ["name"] = name, ["path"] = path, ["icon"] = url });
        }
        return HttpResponse.Json(new JsonObject { ["programs"] = arr }.ToJsonString());
    }

    /// <summary>
    /// Programmsymbol (256 px) als PNG unter icons\programme\ speichern. {path} = .exe, oder {browse:true} = .exe auswählen.
    /// Antwort: {"path":"icons/programme/…png"} bzw. {"cancel":true}.
    /// </summary>
    HttpResponse IconFromProgram(JsonObject body)
    {
        var exe = (string?)body["path"];
        if ((bool?)body["browse"] == true)
        {
            try
            {
                exe = FileDialog.OpenFile("Programm wählen", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    [("Programme (*.exe)", "*.exe"), ("Alle Dateien", "*.*")]);
            }
            catch (Exception e) { return HttpResponse.Text("Dateidialog nicht verfügbar: " + e.Message, 501); }
            if (exe == null) return HttpResponse.Json("{\"cancel\":true}");
        }
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return HttpResponse.Text("Programm nicht gefunden", 404);
        var png = ProgramIcons.Png(exe, 256);
        if (png == null) return HttpResponse.Text("Dieses Programm hat kein lesbares Symbol.", 422);
        var dir = Path.Combine(_baseDir, "icons", "programme");
        Directory.CreateDirectory(dir);
        var name = string.Concat(Path.GetFileNameWithoutExtension(exe).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_'));
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), png);
        return HttpResponse.Json(new JsonObject { ["path"] = $"icons/programme/{name}.png" }.ToJsonString());
    }

    /// <summary>Symbol einer Android-App vom Tablet holen und unter icons\android\ speichern (für das Tastenbild).</summary>
    HttpResponse AndroidIcon(JsonObject body)
    {
        var pkg = (string?)body["pkg"] ?? "";
        if (!Regex.IsMatch(pkg, @"^[A-Za-z0-9_.]{1,200}$")) return HttpResponse.Text("Ungültiger Paketname", 400);
        string deck;
        lock (_sync) deck = GuiView((string?)body["deck"]).Id;
        var png = Tablets?.AppIcon(deck, pkg);
        if (png is not { Length: > 0 }) return HttpResponse.Json(new JsonObject { ["path"] = null }.ToJsonString());
        var dir = Path.Combine(_baseDir, "icons", "android");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, pkg + ".png"), png);
        return HttpResponse.Json(new JsonObject { ["path"] = $"icons/android/{pkg}.png" }.ToJsonString());
    }

    HttpResponse SaveIcon(HttpRequest r)
    {
        if (r.Body.Length == 0) return HttpResponse.Text("leer", 400);
        var name = Path.GetFileName(r.Q("name") ?? "icon.png");
        name = Regex.Replace(name, @"[^\w.\- ]", "_");
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!IconFiles.Extensions.Contains(ext)) return HttpResponse.Text("Nur PNG, JPG, GIF, BMP, ICO, SVG oder Android-XML", 400);
        var dir = Path.Combine(_baseDir, "icons", "user");
        Directory.CreateDirectory(dir);
        if (ext == ".xml")
        {
            // Android-Vektorgrafik: als SVG speichern
            var svgPath = IconFiles.XmlToSvgFile(Path.Combine(dir, name), r.Body);
            if (svgPath == null) return HttpResponse.Text("Die XML-Datei ist keine Android-Vektorgrafik (<vector>).", 400);
            return HttpResponse.Json(new JsonObject { ["path"] = Path.GetRelativePath(_baseDir, svgPath).Replace('\\', '/') }.ToJsonString());
        }
        var file = Path.Combine(dir, name);
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)} {i}{ext}");
        File.WriteAllBytes(file, r.Body);
        var rel = Path.GetRelativePath(_baseDir, file).Replace('\\', '/');
        return HttpResponse.Json(new JsonObject { ["path"] = rel }.ToJsonString());
    }

    // ------------------------------------------------------------------ Plugins importieren/löschen

    /// <summary>Wie oft jede Plugin-Aktion auf allen Seiten belegt ist.</summary>
    Dictionary<string, int> ActionUsage()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in Cfg.Decks)
            foreach (var (_, _, k) in deck.AllKeys())
                if (k?["plugin"]?["uuid"] is JsonValue v && v.TryGetValue<string>(out var au))
                    d[au] = d.GetValueOrDefault(au) + 1;
        return d;
    }

    /// <summary>Importierte Plugins kommen in den Datenordner (siehe AppPaths).</summary>
    static string PluginsDir => AppPaths.PluginsDir;

    /// <summary>Plugin-Ordner gehört zu BullDeck (neben BullDeckHost.exe, in dessen „plugins“ oder im „plugins“ des Datenordners) und darf gelöscht werden.</summary>
    bool OwnPluginDir(string dir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar));
        return parent != null && (SamePath(parent, _appDir) || SamePath(parent, AppPaths.AppPluginsDir) || SamePath(parent, PluginsDir));
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
                      OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>POST /api/plugin/import?name=… – Body: .streamDeckPlugin/.zip. Ersetzt ein vorhandenes Plugin gleicher Kennung.</summary>
    HttpResponse ImportPlugin(HttpRequest r)
    {
        if (r.Body.Length == 0) return HttpResponse.Text("Keine Datei erhalten.", 400);
        return InstallPackage(r.Body, Path.GetFileName(r.Q("name") ?? "plugin.streamDeckPlugin"), r.Q("deck"));
    }

    /// <summary>
    /// POST /api/plugin/update {uuid} – neue Version von GitHub laden (aus der wöchentlichen Prüfung) und
    /// wie beim Importieren einspielen: Tasten und Einstellungen bleiben.
    /// </summary>
    readonly PluginCatalog _catalog = new();

    /// <summary>
    /// POST /api/plugin/catalog {refresh?} – öffentlich auf GitHub verfügbare BullWorks-Plugins, die noch nicht installiert sind
    /// (Vergleich über das GitHub-Repository im Manifest-Feld „URL“).
    /// </summary>
    HttpResponse Catalog(JsonObject body)
    {
        List<PluginCatalog.Entry> all;
        try { all = _catalog.GetAsync((bool?)body["refresh"] == true).GetAwaiter().GetResult(); }
        catch (Exception e) { return HttpResponse.Text("Liste von GitHub nicht abrufbar: " + e.Message, 502); }
        HashSet<string> installed;
        lock (_sync) installed = new(Plugins.Plugins.Select(p => PluginUpdates.RepoOf(p.Url)).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var arr = new JsonArray();
        foreach (var e in all.Where(e => !installed.Contains(e.Repo)))
            arr.Add(new JsonObject { ["repo"] = e.Repo, ["title"] = e.Title, ["description"] = e.Description, ["version"] = e.Version, ["release"] = e.ReleaseUrl });
        return HttpResponse.Json(new JsonObject { ["plugins"] = arr, ["total"] = all.Count }.ToJsonString());
    }

    /// <summary>POST /api/plugin/install-catalog {repo} – ein Plugin aus der Übersicht von GitHub laden und installieren.</summary>
    HttpResponse InstallFromCatalog(JsonObject body, string? deck)
    {
        var repo = (string?)body["repo"] ?? "";
        if (_catalog.Find(repo) is not { } e) return HttpResponse.Text("Dieses Plugin ist nicht in der Übersicht – bitte die Liste neu laden.", 404);
        if (!PluginCatalog.TrustedAsset(e.AssetUrl, repo.Split('/').Last())) return HttpResponse.Text("Unerwartete Download-Adresse.", 400);
        byte[] data;
        try { data = PluginCatalog.DownloadAsync(e).GetAwaiter().GetResult(); }
        catch (Exception ex) { return HttpResponse.Text($"Download von GitHub fehlgeschlagen: {ex.Message}", 502); }
        Log.Info($"Plugin aus der Übersicht installieren: {e.Repo} {e.Version}");
        return InstallPackage(data, e.AssetName, deck);
    }

    HttpResponse UpdatePlugin(JsonObject body, string? deck)
    {
        var uuid = (string?)body["uuid"];
        Plugin? pl;
        lock (_sync) pl = Plugins.Plugins.FirstOrDefault(x => string.Equals(x.Uuid, uuid, StringComparison.OrdinalIgnoreCase));
        if (pl == null) return HttpResponse.Text("Plugin nicht gefunden.", 404);
        if (PluginUpdates.Available(pl) is not { } info) return HttpResponse.Text($"Für „{pl.Name}“ gibt es kein Update.", 409);
        byte[] data;
        try { data = PluginUpdates.DownloadAsync(info).GetAwaiter().GetResult(); }
        catch (Exception e) { return HttpResponse.Text($"Download von GitHub fehlgeschlagen: {e.Message}", 502); }
        Log.Info($"Plugin-Update: {pl.Name} {pl.Version} → {info.Version}");
        return InstallPackage(data, info.AssetName, deck);
    }

    HttpResponse InstallPackage(byte[] data, string name, string? deck)
    {
        Directory.CreateDirectory(PluginsDir);
        string staged;
        try { staged = PluginPackage.Extract(data, name, PluginsDir); }
        catch (InvalidDataException e) { return HttpResponse.Text(e.Message, 400); }
        var stagingRoot = Path.GetDirectoryName(staged)!;
        try
        {
            Plugin probe;
            try { probe = Plugin.Load(staged); }
            catch (Exception e) { return HttpResponse.Text("manifest.json ist nicht lesbar: " + e.Message, 400); }
            if (probe.Actions.Count == 0) return HttpResponse.Text($"„{probe.Name}“ enthält keine Aktionen für Tasten.", 400);

            bool replaced = false;
            Plugin added;
            lock (_sync)
            {
                var old = Plugins.Plugins.FirstOrDefault(x => string.Equals(x.Uuid, probe.Uuid, StringComparison.OrdinalIgnoreCase));
                if (old != null)
                {
                    if (!OwnPluginDir(old.Dir)) return HttpResponse.Text($"„{old.Name}“ liegt außerhalb des Programmordners und kann nicht ersetzt werden.", 409);
                    Plugins.Remove(old);
                    if (!PluginPackage.TryDelete(old.Dir))
                    {
                        // Alte Version läuft weiter wie bisher, damit nichts kaputt ist
                        Plugins.Add(old.Dir);
                        SyncInstances();
                        return HttpResponse.Text($"Die alte Version von „{old.Name}“ ist noch gesperrt. Bitte BullDeck neu starten und nochmal importieren.", 409);
                    }
                    replaced = true;
                }
                var target = Path.Combine(PluginsDir, Path.GetFileName(staged));
                if (Directory.Exists(target) && !PluginPackage.TryDelete(target))
                    return HttpResponse.Text($"Der Ordner {target} ist gesperrt.", 409);
                Directory.Move(staged, target);
                added = Plugins.Add(target);
                CopyPluginIcons(added);
                SyncInstances();
                RenderAllKeys(force: true);
            }
            NotifyGui(new JsonObject { ["event"] = "plugins" });
            lock (_sync)
            {
                var st = State(GuiView(deck));
                st["imported"] = new JsonObject { ["uuid"] = added.Uuid, ["name"] = added.Name, ["replaced"] = replaced, ["error"] = added.Error };
                return HttpResponse.Json(st.ToJsonString());
            }
        }
        finally { PluginPackage.TryDelete(stagingRoot); }
    }

    /// <summary>POST /api/plugin/delete {uuid, clearKeys} – Plugin beenden und seinen Ordner löschen.</summary>
    HttpResponse DeletePlugin(DeckView gv, JsonObject body)
    {
        var uuid = (string?)body["uuid"];
        bool clearKeys = (bool?)body["clearKeys"] ?? false;
        bool folderGone;
        string pname;
        lock (_sync)
        {
            var pl = Plugins.Plugins.FirstOrDefault(x => x.Uuid == uuid);
            if (pl == null) return HttpResponse.Text("Plugin nicht gefunden.", 404);
            if (!OwnPluginDir(pl.Dir)) return HttpResponse.Text($"„{pl.Name}“ liegt außerhalb des Programmordners.", 409);
            pname = pl.Name;
            var ids = pl.Actions.Select(a => a.Uuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Plugins.Remove(pl);
            if (clearKeys)
            {
                foreach (var deck in Cfg.Decks)
                    foreach (var (page, name, k) in deck.AllKeys())
                        if (k?["plugin"]?["uuid"] is JsonValue v && v.TryGetValue<string>(out var au) && ids.Contains(au))
                            deck.KeysOf(page).Remove(name);
                SaveConfig();
            }
            folderGone = PluginPackage.TryDelete(pl.Dir);
            SyncInstances();
            RenderAllKeys(force: true);
        }
        if (!folderGone) Log.Warn($"Ordner von {pname} konnte nicht gelöscht werden – nach einem Neustart von BullDeck nochmal versuchen.");
        NotifyGui(new JsonObject { ["event"] = "plugins" });
        lock (_sync)
        {
            var st = State(gv);
            st["deleted"] = new JsonObject { ["name"] = pname, ["folderDeleted"] = folderGone };
            return HttpResponse.Json(st.ToJsonString());
        }
    }
}

static class JsonExt
{
    /// <summary>Objekt nach dem Anlegen noch ergänzen (für kurze Ausdrücke).</summary>
    public static T Also<T>(this T o, Action<T> f) { f(o); return o; }
}
