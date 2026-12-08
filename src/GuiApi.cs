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
        ["multi"] = "Mehrere Aktionen", ["delay"] = "Pause",
    };

    /// <summary>Webseiten mit Plugins (Plugin-Dialog → „Plugin Webpages“). Nur diese Adressen werden geöffnet.</summary>
    static readonly Dictionary<string, string> PluginWebpages = new()
    {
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
                    lock (_sync) { _pendingSvg.Remove(id); RenderKeys(Enumerable.Range(1, Cfg.Device.Keys)); }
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
        if (p == "/api/state") { lock (_sync) return HttpResponse.Json(State().ToJsonString()); }
        if (p.StartsWith("/img/key/") && int.TryParse(p[9..], out var kp)) { lock (_sync) return Preview(kp); }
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
        if (p == "/api/pi") { lock (_sync) return Inspector(int.TryParse(r.Q("pos"), out var ip) ? ip : 0); }
        if (r.Method != "POST") return HttpResponse.NotFound;
        if (!WebServer.SameOrigin(r, Server!.Port)) return HttpResponse.Text("Fremde Webseite – abgelehnt", 403);
        if (p == "/api/plugin/import") return ImportPlugin(r);

        JsonObject body;
        try { body = JsonNode.Parse(r.Body.Length == 0 ? "{}" : r.BodyText) as JsonObject ?? new JsonObject(); }
        catch (System.Text.Json.JsonException) { body = new JsonObject(); }
        switch (p)
        {
            case "/api/key": return SetKeyFromGui(body);
            case "/api/submenu": return CreateSubmenu(body);
            case "/api/open":
                if (body["back"] != null) Back();
                else ShowPage((string?)body["page"]);
                lock (_sync) return HttpResponse.Json(State().ToJsonString());
            case "/api/press":
                if ((int?)body["pos"] is int pp) Press(pp);
                return HttpResponse.Json("{}");
            case "/api/move": return MoveKey(body);
            case "/api/device/clear":
                return ClearDeviceMemory() ? HttpResponse.Json("{}") : HttpResponse.Text("Kein Deck verbunden.", 409);
            case "/api/inputsim/check":
                // Syntax von „Eingabe simulieren“ prüfen, ohne etwas auszuführen
                try { StarterPack.Parse((string?)body["text"] ?? ""); return HttpResponse.Json("{\"error\":null}"); }
                catch (Exception e) when (e is FormatException or OverflowException)
                { return HttpResponse.Json(new JsonObject { ["error"] = e.Message }.ToJsonString()); }
            case "/api/plugin/delete": return DeletePlugin(body);
            case "/api/plugin/enable":
            {
                // {uuid, enabled}: Plugin aktivieren/deaktivieren – Tasten und Einstellungen bleiben erhalten
                var uuid = (string?)body["uuid"] ?? "";
                var pl = Plugins.Plugins.FirstOrDefault(x => string.Equals(x.Uuid, uuid, StringComparison.OrdinalIgnoreCase));
                if (pl == null) return HttpResponse.Text("Plugin nicht gefunden.", 404);
                bool enable = body["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var e) && e;
                lock (_sync) { Cfg.SetPluginDisabled(pl.Uuid, !enable); SaveConfig(); }
                ApplyDisabledPlugins();
                RenderPage();
                lock (_sync) return HttpResponse.Json(State().ToJsonString());
            }
            case "/api/update/open-repo":
                PluginHost.OpenUrl(Updater.RepoUrl);
                return HttpResponse.Json("{}");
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
        if (p == "/api/icon/browse") return BrowseIcon();
        return HttpResponse.NotFound;
    }

    JsonObject State()
    {
        var keys = new JsonArray();
        for (int pos = 1; pos <= Cfg.Device.Keys; pos++)
        {
            var spec = KeySpec(pos);
            string kind = "empty", type = "";
            bool hasPi = false, missing = false;
            string? context = null;
            if (BuiltinAction(spec) is { } builtin)
            {
                kind = "opendeck";          // eingebaute OpenDeck-Aktion (Starter Pack)
                type = StarterPack.Actions[builtin.uuid].Name;
            }
            else if (spec?["plugin"] is JsonObject pl)
            {
                kind = "plugin";
                var au = (string?)pl["uuid"] ?? "";
                if (Plugins.Actions.TryGetValue(au, out var act))
                {
                    type = $"{act.Plugin.Name}: {act.Name}";
                    hasPi = act.PropertyInspectorPath != null;
                    context = InstanceAt(pos)?.Context;
                }
                else { type = $"Plugin fehlt ({au})"; missing = true; }
            }
            else if (spec?["action"] is JsonNode a)
            {
                kind = "action";
                var t = a is JsonArray ? "multi" : (string?)a["type"] ?? "";
                type = StandardLabels.GetValueOrDefault(t, OtherLabels.GetValueOrDefault(t, t));
            }
            else if (spec != null && spec.Count > 0) kind = "label";
            keys.Add(new JsonObject
            {
                ["pos"] = pos, ["version"] = _version.GetValueOrDefault(pos), ["kind"] = kind, ["type"] = type,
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
                ["folder"] = Path.GetRelativePath(_appDir, pl.Dir).Replace('\\', '/'),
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
            ["deck"] = new JsonObject { ["connected"] = Deck != null, ["rows"] = Cfg.Device.Rows, ["cols"] = Cfg.Device.Cols },
            ["page"] = Page, ["startPage"] = Cfg.StartPage,
            ["canBack"] = _history.Count > 0 || Page != Cfg.StartPage,
            ["pages"] = new JsonArray(Cfg.PageNames.Select(n => (JsonNode)n).ToArray()),
            ["keys"] = keys, ["plugins"] = plugins, ["port"] = Server?.Port,
            ["update"] = Updates.ToJson(),
        };
    }

    HttpResponse Preview(int pos)
    {
        if (pos < 1 || pos > Cfg.Device.Keys) return HttpResponse.NotFound;
        const int size = 144;
        var d = new DeviceConfig { ImageSize = size };
        var jpg = Render.KeyJpeg(Look(pos), d, _baseDir, fontScale: (float)size / Cfg.Device.ImageSize);
        return HttpResponse.Bytes(jpg, "image/jpeg");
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
    HttpResponse Inspector(int pos)
    {
        var inst = InstanceAt(pos);
        if (inst?.Action.PropertyInspectorPath is not { } pi) return HttpResponse.NotFound;
        var actionInfo = new JsonObject
        {
            ["action"] = inst.Action.Uuid, ["context"] = inst.Context, ["device"] = PluginHost.DeviceId,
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

    // ------------------------------------------------------------------ Änderungen aus der GUI

    HttpResponse SetKeyFromGui(JsonObject body)
    {
        if ((int?)body["pos"] is not int pos || pos < 1 || pos > Cfg.Device.Keys) return HttpResponse.Text("pos fehlt", 400);
        lock (_sync)
        {
            var spec = body["spec"] as JsonObject;
            if (spec != null)
            {
                spec = (JsonObject)spec.DeepClone();
                // Leere Felder entfernen, damit die Konfiguration übersichtlich bleibt
                foreach (var k in spec.Where(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length == 0).Select(kv => kv.Key).ToList())
                    spec.Remove(k);
                if (spec["plugin"] is JsonObject pl)
                {
                    // Einstellungen behalten, wenn die gleiche Plugin-Aktion bleibt
                    var old = KeySpec(pos)?["plugin"] as JsonObject;
                    if (pl["settings"] is not JsonObject)
                        pl["settings"] = old != null && (string?)old["uuid"] == (string?)pl["uuid"] && old["settings"] is JsonObject os
                            ? os.DeepClone() : new JsonObject();
                }
                if (spec.Count == 0) spec = null;
            }
            // Wird eine Taste mit Untermenü geleert, verschwinden auch ihre Untermenüs.
            var removed = spec == null ? Cfg.SubPagesOf(KeySpec(pos), Page) : [];
            Cfg.SetKey(Page, pos, spec);
            _commandOutput.Remove((Page, pos));
            foreach (var name in removed)
            {
                Cfg.RemovePage(name);
                foreach (var k in _commandOutput.Keys.Where(k => k.Item1 == name).ToList()) _commandOutput.Remove(k);
            }
            if (removed.Count > 0)
            {
                var keep = _history.Reverse().Where(p => !removed.Contains(p) && Cfg.HasPage(p)).ToList();
                _history.Clear();
                foreach (var p in keep) _history.Push(p);
                Log.Info($"Untermenüs gelöscht: {string.Join(", ", removed)}");
            }
            SaveConfig();
            SyncInstances();
            RenderKeys([pos], force: true);
            return HttpResponse.Json(State().ToJsonString());
        }
    }

    HttpResponse MoveKey(JsonObject body)
    {
        if ((int?)body["from"] is not int from || (int?)body["to"] is not int to) return HttpResponse.Text("from/to fehlt", 400);
        lock (_sync)
        {
            var a = KeySpec(from)?.DeepClone() as JsonObject; var b = KeySpec(to)?.DeepClone() as JsonObject;
            Cfg.SetKey(Page, to, a); Cfg.SetKey(Page, from, b);
            SaveConfig();
            SyncInstances();
            RenderKeys([from, to], force: true);
            return HttpResponse.Json(State().ToJsonString());
        }
    }

    HttpResponse CreateSubmenu(JsonObject body)
    {
        if ((int?)body["pos"] is not int pos || pos < 1 || pos > Cfg.Device.Keys) return HttpResponse.Text("pos fehlt", 400);
        lock (_sync)
        {
            var name = Cfg.NewPageName((string?)body["name"] ?? "Untermenü");
            var existing = KeySpec(pos);
            var spec = new JsonObject { ["label"] = (string?)existing?["label"] ?? name, ["action"] = new JsonObject { ["type"] = "page", ["page"] = name } };
            foreach (var k in new[] { "icon", "bg", "fg", "font_size" }) if (existing?[k] != null) spec[k] = existing[k]!.DeepClone();
            Cfg.SetKey(Page, pos, spec);
            // Im neuen Untermenü gleich eine Zurück-Taste (oben links)
            Cfg.SetKey(name, 1, new JsonObject { ["label"] = "← Zurück", ["bg"] = "#333333", ["action"] = new JsonObject { ["type"] = "back" } });
            SaveConfig();
            SyncInstances();
            RenderKeys([pos], force: true);
            var st = State(); st["created"] = name;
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
                [("Bilder (PNG, JPG, GIF, BMP, ICO, SVG)", string.Join(';', IconFiles.Extensions.Select(e => "*" + e))), ("Alle Dateien", "*.*")]);
        }
        catch (Exception e)
        {
            // z. B. kein Windows oder COM-Fehler – die GUI nimmt dann den Dialog des Browsers
            Log.Warn("Dateidialog: " + e.Message);
            return HttpResponse.Text("Dateidialog nicht verfügbar: " + e.Message, 501);
        }
        if (file == null) return HttpResponse.Json("{\"cancel\":true}");
        if (!IconFiles.Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
            return HttpResponse.Text("Nur PNG, JPG, GIF, BMP, ICO oder SVG", 400);
        var full = Path.GetFullPath(file);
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

    HttpResponse SaveIcon(HttpRequest r)
    {
        if (r.Body.Length == 0) return HttpResponse.Text("leer", 400);
        var name = Path.GetFileName(r.Q("name") ?? "icon.png");
        name = Regex.Replace(name, @"[^\w.\- ]", "_");
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!IconFiles.Extensions.Contains(ext)) return HttpResponse.Text("Nur PNG, JPG, GIF, BMP, ICO oder SVG", 400);
        var dir = Path.Combine(_baseDir, "icons", "user");
        Directory.CreateDirectory(dir);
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
        foreach (var page in Cfg.PageNames)
            foreach (var (_, k) in Cfg.KeysOf(page))
                if (k?["plugin"]?["uuid"] is JsonValue v && v.TryGetValue<string>(out var au))
                    d[au] = d.GetValueOrDefault(au) + 1;
        return d;
    }

    string PluginsDir => Path.Combine(_appDir, "plugins");

    /// <summary>Plugin-Ordner gehört zu BullDeck (neben BullDeckHost.exe oder in „plugins“) und darf gelöscht werden.</summary>
    bool OwnPluginDir(string dir)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar));
        return parent != null && (SamePath(parent, _appDir) || SamePath(parent, PluginsDir));
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
                      OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>POST /api/plugin/import?name=… – Body: .streamDeckPlugin/.zip. Ersetzt ein vorhandenes Plugin gleicher Kennung.</summary>
    HttpResponse ImportPlugin(HttpRequest r)
    {
        if (r.Body.Length == 0) return HttpResponse.Text("Keine Datei erhalten.", 400);
        var name = Path.GetFileName(r.Q("name") ?? "plugin.streamDeckPlugin");
        Directory.CreateDirectory(PluginsDir);
        string staged;
        try { staged = PluginPackage.Extract(r.Body, name, PluginsDir); }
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
                SyncInstances();
                RenderKeys(Enumerable.Range(1, Cfg.Device.Keys), force: true);
            }
            NotifyGui(new JsonObject { ["event"] = "plugins" });
            lock (_sync)
            {
                var st = State();
                st["imported"] = new JsonObject { ["uuid"] = added.Uuid, ["name"] = added.Name, ["replaced"] = replaced, ["error"] = added.Error };
                return HttpResponse.Json(st.ToJsonString());
            }
        }
        finally { PluginPackage.TryDelete(stagingRoot); }
    }

    /// <summary>POST /api/plugin/delete {uuid, clearKeys} – Plugin beenden und seinen Ordner löschen.</summary>
    HttpResponse DeletePlugin(JsonObject body)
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
                foreach (var page in Cfg.PageNames.ToList())
                    foreach (var (pos, k) in Cfg.KeysOf(page).ToList())
                        if (k?["plugin"]?["uuid"] is JsonValue v && v.TryGetValue<string>(out var au) && ids.Contains(au) && int.TryParse(pos, out var ip))
                            Cfg.SetKey(page, ip, null);
                SaveConfig();
            }
            folderGone = PluginPackage.TryDelete(pl.Dir);
            SyncInstances();
            RenderKeys(Enumerable.Range(1, Cfg.Device.Keys), force: true);
        }
        if (!folderGone) Log.Warn($"Ordner von {pname} konnte nicht gelöscht werden – nach einem Neustart von BullDeck nochmal versuchen.");
        NotifyGui(new JsonObject { ["event"] = "plugins" });
        lock (_sync)
        {
            var st = State();
            st["deleted"] = new JsonObject { ["name"] = pname, ["folderDeleted"] = folderGone };
            return HttpResponse.Json(st.ToJsonString());
        }
    }
}
