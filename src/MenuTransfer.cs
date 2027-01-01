using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>
/// Menüs exportieren und importieren.
///
/// Export (GET /api/menu/export?deck&amp;page): Datei „*.bulldeck-menu.json“
///   {format: "bulldeck-menu", version: 1, name, rows, cols, root: &lt;Seite&gt;,
///    pages: {&lt;Seite&gt;: {keys: {"z,s": Taste}, frame, mode …}},   – das Menü samt aller Untermenüs darin
///    icons: {&lt;Pfad wie in der Taste&gt;: Base64},                      – eigene Icons, damit es auf anderen PCs geht
///    plugins: {&lt;Aktions-UUID&gt;: {plugin, action}}}                    – Namen, falls das Plugin dort fehlt
///
/// Import: POST /api/menu/preview {data} → Vorschau wie das Original (gleiche Zeilen/Spalten) mit Bildern;
/// danach Tasten einzeln (POST /api/menu/import-key {id, from, pos}) oder alle (POST /api/menu/import-all {id})
/// in das gerade angezeigte Menü übernehmen. Belegte Tasten werden nie überschrieben. Untermenüs einer Taste
/// werden mit neuen Namen angelegt, Icons nach icons\import\&lt;Menü&gt; kopiert.
/// </summary>
public sealed partial class DeckApp
{
    const string MenuFormat = "bulldeck-menu";
    const int MaxIconBytes = 4 * 1024 * 1024;

    sealed class MenuImport
    {
        public required string Name, Root;
        public required int Rows, Cols;
        public required JsonObject Pages, Plugins;
        public Dictionary<string, byte[]> Icons = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Icon-Pfad im Original → Pfad nach dem Kopieren (erst beim ersten Übernehmen).</summary>
        public Dictionary<string, string> Installed = new(StringComparer.OrdinalIgnoreCase);
        public long Touched = Environment.TickCount64;
    }

    readonly Dictionary<string, MenuImport> _imports = new();

    // ------------------------------------------------------------ Export

    HttpResponse ExportMenu(DeckView v, string? page)
    {
        lock (_sync)
        {
            var def = Def(v);
            var root = string.IsNullOrEmpty(page) ? v.Page : page;
            if (!def.HasPage(root)) return HttpResponse.Text("Dieses Menü gibt es nicht.", 404);
            // Das Menü und alles, was von ihm aus erreichbar ist (ohne Startseite – außer sie wird selbst exportiert)
            var names = new List<string> { root };
            var todo = new Queue<string>(def.KeysOf(root).SelectMany(kv => Config.PageTargets(kv.Value)));
            while (todo.Count > 0)
            {
                var n = todo.Dequeue();
                if (n == def.StartPage || !def.HasPage(n) || names.Contains(n)) continue;
                names.Add(n);
                foreach (var (_, k) in def.KeysOf(n)) foreach (var t in Config.PageTargets(k)) todo.Enqueue(t);
            }
            var pages = new JsonObject();
            foreach (var n in names) pages[n] = def.PageNode(n)!.DeepClone();

            var icons = new JsonObject();
            var plugins = new JsonObject();
            foreach (var (_, pg) in pages)
                foreach (var (_, k) in (pg?["keys"] as JsonObject) ?? new JsonObject())
                {
                    if ((string?)k?["icon"] is { Length: > 0 } ic && ic != NoIcon && icons[ic] == null)
                    {
                        var file = Path.IsPathRooted(ic) ? ic : Path.Combine(_baseDir, ic);
                        try { if (File.Exists(file) && new FileInfo(file).Length <= MaxIconBytes) icons[ic] = Convert.ToBase64String(File.ReadAllBytes(file)); }
                        catch (Exception e) { Log.Warn($"Icon für Export: {e.Message}"); }
                    }
                    if ((string?)k?["plugin"]?["uuid"] is { } au && plugins[au] == null && Plugins.Actions.TryGetValue(au, out var act))
                        plugins[au] = new JsonObject { ["plugin"] = act.Plugin.Name, ["action"] = act.Name };
                }
            var doc = new JsonObject
            {
                ["format"] = MenuFormat, ["version"] = 1, ["name"] = root, ["rows"] = def.Rows, ["cols"] = def.Cols,
                ["root"] = root, ["pages"] = pages, ["icons"] = icons, ["plugins"] = plugins,
                ["exported"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), ["bulldeck"] = Updater.CurrentVersion,
            };
            Log.Info($"Menü exportiert: {def.Id}/{root} ({names.Count} Seite(n), {icons.Count} Icon(s))");
            return HttpResponse.Json(doc.ToJsonString());
        }
    }

    // ------------------------------------------------------------ Import: Vorschau

    HttpResponse PreviewMenu(JsonObject body)
    {
        if (body["data"] is not JsonObject d || (string?)d["format"] != MenuFormat)
            return HttpResponse.Text("Das ist keine exportierte BullDeck-Menü-Datei.", 400);
        int rows = (int?)d["rows"] ?? 0, cols = (int?)d["cols"] ?? 0;
        var root = (string?)d["root"] ?? "";
        if (rows is < 1 or > DeckDef.MaxRowsCols || cols is < 1 or > DeckDef.MaxRowsCols || d["pages"] is not JsonObject pages || pages[root] is not JsonObject)
            return HttpResponse.Text("Die Datei ist unvollständig.", 400);

        var imp = new MenuImport
        {
            Name = ((string?)d["name"] ?? root).Trim() is { Length: > 0 } nm ? nm : "Import",
            Root = root, Rows = rows, Cols = cols,
            Pages = (JsonObject)pages.DeepClone(), Plugins = (d["plugins"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject(),
        };
        foreach (var (path, b64) in (d["icons"] as JsonObject) ?? new JsonObject())
            try { if ((string?)b64 is { } s && Convert.FromBase64String(s) is { Length: > 0 and <= MaxIconBytes } bytes) imp.Icons[path] = bytes; }
            catch (FormatException) { }

        var id = Guid.NewGuid().ToString("N");
        var keys = new JsonArray();
        var tmp = Path.Combine(_cacheDir, "menu-import", id);
        int devSize;
        lock (_sync)
        {
            // Alte Importe nach einer Stunde vergessen
            foreach (var old in _imports.Where(kv => Environment.TickCount64 - kv.Value.Touched > 3_600_000).Select(kv => kv.Key).ToList()) _imports.Remove(old);
            _imports[id] = imp;
            devSize = Cfg.Device.ImageSize;
        }
        try
        {
            Directory.CreateDirectory(tmp);
            int n = 0;
            var tmpIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, bytes) in imp.Icons)
            {
                var f = Path.Combine(tmp, $"{n++}{SafeExt(path)}");
                File.WriteAllBytes(f, bytes);
                tmpIcons[path] = f;
            }
            var rootKeys = (JsonObject)imp.Pages[root]!["keys"]!;
            for (int pos = 1; pos <= rows * cols; pos++)
            {
                if (rootKeys[Config.KeyName(pos, cols)] is not JsonObject spec) continue;
                var (look, missing, title) = ImportLook(imp, spec, tmpIcons);
                const int size = 144;
                var jpg = Render.KeyJpeg(look, new DeviceConfig { ImageSize = size }, _baseDir, fontScale: (float)size / devSize);
                keys.Add(new JsonObject
                {
                    ["pos"] = pos, ["image"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpg),
                    ["missing"] = missing, ["title"] = title,
                });
            }
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
        return HttpResponse.Json(new JsonObject
        {
            ["id"] = id, ["name"] = imp.Name, ["rows"] = rows, ["cols"] = cols, ["count"] = rows * cols, ["keys"] = keys,
        }.ToJsonString());
    }

    static string SafeExt(string path)
    {
        var e = Path.GetExtension(path).ToLowerInvariant();
        return IconFiles.Extensions.Contains(e) ? e : ".png";
    }

    /// <summary>Aussehen einer importierten Taste für die Vorschau. Fehlt das Plugin, steht der Name der Taste darauf.</summary>
    (JsonObject look, bool missing, string title) ImportLook(MenuImport imp, JsonObject spec, Dictionary<string, string> tmpIcons)
    {
        var look = new JsonObject();
        foreach (var k in new[] { "label", "bg", "fg", "font_size", "frame", "frame_color", "icon_fill" })
            if (spec[k] != null) look[k] = spec[k]!.DeepClone();
        var icon = (string?)spec["icon"];
        if (icon != null && tmpIcons.TryGetValue(icon, out var tf)) look["icon"] = tf;
        bool missing = false;
        string title = (string?)spec["label"] ?? "";
        if ((string?)spec["plugin"]?["uuid"] is { } au)
        {
            var info = imp.Plugins[au];
            string actName = (string?)info?["action"] ?? au, plName = (string?)info?["plugin"] ?? "";
            if (title.Length == 0) title = actName;
            if (Plugins.Actions.TryGetValue(au, out var act))
            {
                // Installiert: ohne eigenes Icon das Symbol der Aktion zeigen
                if (look["icon"] == null && ActionImageFile(act) is { } img) look["icon"] = img;
            }
            else
            {
                missing = true;
                look["label"] = (string?)spec["label"] is { Length: > 0 } l ? l : actName;
                look["bg"] ??= "#3A3A3A";
                look.Remove("icon");
                title = plName.Length > 0 ? $"{plName}: {actName}" : actName;
            }
        }
        else if (spec["action"] is JsonObject a && (string?)a["type"] is { } t && title.Length == 0) title = t;
        if (look["label"] == null && look["icon"] == null && title.Length > 0) look["label"] = title;
        return (look, missing, title);
    }

    static string? ActionImageFile(PluginAction a)
    {
        foreach (var rel in new[] { a.States.FirstOrDefault()?.Image, a.Icon })
        {
            if (string.IsNullOrEmpty(rel)) continue;
            var b = Path.Combine(a.Plugin.Dir, rel);
            foreach (var cand in new[] { b + "@2x.png", b + ".png", b + ".svg", b })
                if (File.Exists(cand)) return cand;
        }
        return null;
    }

    // ------------------------------------------------------------ Import: übernehmen

    /// <summary>POST /api/menu/import-key {id, from, pos} – eine Taste des Imports auf eine freie Taste des angezeigten Menüs.</summary>
    HttpResponse ImportMenuKey(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            if ((string?)body["id"] is not { } id || !_imports.TryGetValue(id, out var imp)) return HttpResponse.Text("Der Import ist abgelaufen – bitte die Datei neu öffnen.", 409);
            var def = Def(v);
            if ((int?)body["from"] is not int from || from < 1 || from > imp.Rows * imp.Cols) return HttpResponse.Text("from fehlt", 400);
            if ((int?)body["pos"] is not int pos || pos < 1 || pos > def.Keys) return HttpResponse.Text("pos fehlt", 400);
            if (def.GetKey(v.Page, pos) != null) return HttpResponse.Text("Diese Taste ist schon belegt.", 409);
            if (imp.Pages[imp.Root]?["keys"]?[Config.KeyName(from, imp.Cols)] is not JsonObject spec) return HttpResponse.Text("Diese Taste ist leer.", 400);
            imp.Touched = Environment.TickCount64;
            def.SetKey(v.Page, pos, CopyImported(imp, spec, def, new Dictionary<string, string>()));
            SaveConfig();
            SyncInstances();
            RenderKeys(v, [pos], force: true);
            return HttpResponse.Json(State(v).ToJsonString());
        }
    }

    /// <summary>
    /// POST /api/menu/import-all {id} – alle Tasten in das angezeigte Menü. Nur wenn das Deck mindestens so viele Tasten
    /// hat wie das Original. Gleiche Zeile/Spalte, wenn das Raster groß genug ist, sonst der Reihe nach.
    /// </summary>
    HttpResponse ImportMenuAll(DeckView v, JsonObject body)
    {
        lock (_sync)
        {
            if ((string?)body["id"] is not { } id || !_imports.TryGetValue(id, out var imp)) return HttpResponse.Text("Der Import ist abgelaufen – bitte die Datei neu öffnen.", 409);
            var def = Def(v);
            if (def.Keys < imp.Rows * imp.Cols)
                return HttpResponse.Text($"Dieses Deck hat {def.Keys} Tasten, das Original {imp.Rows * imp.Cols} – bitte die Tasten einzeln hinüberziehen.", 409);
            imp.Touched = Environment.TickCount64;
            bool sameGrid = def.Rows >= imp.Rows && def.Cols >= imp.Cols;
            var rootKeys = (JsonObject)imp.Pages[imp.Root]!["keys"]!;
            var map = new Dictionary<string, string>();
            var placed = new List<int>();
            int skipped = 0;
            for (int from = 1; from <= imp.Rows * imp.Cols; from++)
            {
                if (rootKeys[Config.KeyName(from, imp.Cols)] is not JsonObject spec) continue;
                int r = (from - 1) / imp.Cols, c = (from - 1) % imp.Cols;
                int pos = sameGrid ? r * def.Cols + c + 1 : from;
                if (def.GetKey(v.Page, pos) != null) { skipped++; continue; }
                def.SetKey(v.Page, pos, CopyImported(imp, spec, def, map));
                placed.Add(pos);
            }
            // Aussehen des Menüs (Rahmen, Farben, Modus) übernehmen, wenn das Ziel noch keines hat
            if (def.PageNode(v.Page) is { } target && imp.Pages[imp.Root] is JsonObject src)
                foreach (var (k, val) in src)
                    if (k != "keys" && k != "pads" && target[k] == null && val != null) target[k] = val.DeepClone();
            SaveConfig();
            SyncInstances();
            RenderKeys(v, Enumerable.Range(1, def.Keys), force: true);
            Log.Info($"Menü „{imp.Name}“ importiert nach {def.Id}/{v.Page}: {placed.Count} Taste(n){(skipped > 0 ? $", {skipped} belegt übersprungen" : "")}");
            var st = State(v); st["imported"] = placed.Count; st["skipped"] = skipped;
            return HttpResponse.Json(st.ToJsonString());
        }
    }

    /// <summary>Taste kopieren: Untermenüs unter neuen Namen anlegen (gemeinsame <paramref name="map"/>), Icons kopieren.</summary>
    JsonObject CopyImported(MenuImport imp, JsonObject spec, DeckDef def, Dictionary<string, string> map)
    {
        // Alle erreichbaren Seiten des Imports (außer dem Menü selbst) neu anlegen
        var todo = new Queue<string>(Config.PageTargets(spec));
        var fresh = new List<string>();
        while (todo.Count > 0)
        {
            var n = todo.Dequeue();
            if (n == imp.Root || map.ContainsKey(n) || imp.Pages[n] is not JsonObject) continue;
            map[n] = def.NewPageName(n);
            fresh.Add(n);
            foreach (var (_, k) in (imp.Pages[n]!["keys"] as JsonObject) ?? new JsonObject()) foreach (var t in Config.PageTargets(k)) todo.Enqueue(t);
        }
        foreach (var n in fresh)
        {
            var page = (JsonObject)imp.Pages[n]!.DeepClone();
            foreach (var (_, k) in (page["keys"] as JsonObject) ?? new JsonObject()) { Config.RemapPages(k, map); FixIcon(imp, k as JsonObject); }
            var node = def.EnsurePage(map[n]);
            foreach (var (k, val) in page) node[k] = val?.DeepClone();
        }
        var copy = (JsonObject)spec.DeepClone();
        Config.RemapPages(copy, map);
        FixIcon(imp, copy);
        return copy;
    }

    /// <summary>Eigenes Icon der Taste nach icons\import\&lt;Menü&gt; kopieren und den Pfad anpassen.</summary>
    void FixIcon(MenuImport imp, JsonObject? key)
    {
        if (key == null || (string?)key["icon"] is not { Length: > 0 } ic || ic == NoIcon) return;
        if (imp.Installed.TryGetValue(ic, out var done)) { key["icon"] = done; return; }
        if (!imp.Icons.TryGetValue(ic, out var bytes))
        {
            // Nicht mitgeliefert: behalten, wenn es die Datei hier gibt (z. B. icons\programme), sonst weglassen
            var file = Path.IsPathRooted(ic) ? ic : Path.Combine(_baseDir, ic);
            if (!File.Exists(file)) key.Remove("icon");
            return;
        }
        var folder = string.Concat(imp.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        if (folder.Length == 0) folder = "Import";
        var dir = Path.Combine(_baseDir, "icons", "import", folder);
        Directory.CreateDirectory(dir);
        var name = Path.GetFileNameWithoutExtension(ic.Replace('\\', '/').Split('/').Last());
        name = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        if (name.Length == 0) name = "icon";
        var ext = SafeExt(ic);
        var target = Path.Combine(dir, name + ext);
        for (int i = 2; File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes); i++) target = Path.Combine(dir, $"{name} {i}{ext}");
        if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
        var rel = Path.GetRelativePath(_baseDir, target).Replace('\\', '/');
        imp.Installed[ic] = rel;
        key["icon"] = rel;
    }
}
