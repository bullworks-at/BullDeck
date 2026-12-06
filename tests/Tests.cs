// Tests ohne Hardware: simuliertes HID-Gerät, echtes Test-Plugin (Python) als eigener Prozess.
// Unter Linux wird gdiplus.dll auf libgdiplus umgeleitet.
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using BullDeck;

if (!OperatingSystem.IsWindows())
    NativeLibrary.SetDllImportResolver(typeof(Render).Assembly, (name, asm, path) =>
        name == "gdiplus.dll" ? NativeLibrary.Load("libgdiplus.so") : IntPtr.Zero);

void Assert(bool c, string m) { if (!c) throw new Exception("FEHLER: " + m); }
byte[] B(string s) => Encoding.Latin1.GetBytes(s);
bool Eq(byte[] a, string s) => a.AsSpan().SequenceEqual(B(s));
void Wait(Func<bool> cond, string what, int ms = 5000)
{
    var end = Environment.TickCount64 + ms;
    while (!cond()) { if (Environment.TickCount64 > end) throw new Exception("FEHLER (Zeitüberschreitung): " + what); Thread.Sleep(50); }
}
var repo = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
if (args.Length > 2 && args[1] == "--serve") { Serve(repo, int.Parse(args[2])); return; }
var logErrors = new ConcurrentQueue<string>();
Log.OnError = m => logErrors.Enqueue(m);

// 1. Protokollbytes ------------------------------------------------------------------------------
Assert(Eq(Protocol.WakeScreen(), "CRT\0\0DIS"), "DIS");
Assert(Eq(Protocol.Brightness(55), "CRT\0\0LIG\0\0" + (char)55), "LIG");
Assert(Eq(Protocol.ClearAll(), "CRT\0\0CLE\0\0\0\xff"), "CLE all");
Assert(Eq(Protocol.ImageHeader(7, 0x1234), "CRT\0\0BAT\0\0\x12\x34\x07"), "BAT");
Assert(Eq(Protocol.Disconnect(), "CRT\0\0CLE\0\0DC"), "DC");
var ack = new byte[512]; B("ACK\0\0OK").CopyTo(ack, 0); ack[9] = 4; ack[10] = 1;
Assert(Protocol.ParseKey(ack) == (4, 1), "ACK");
Console.WriteLine("Protokoll-Bytes OK");

// Versionen und Update-Prüfung (ohne Netz: GitHub-Antwort wird vorgespielt)
Assert(Updater.Compare("0.10.0", "0.9.0") > 0 && Updater.Compare("v1.2.0", "1.2.0") == 0 && Updater.Compare("1.2.0-beta", "1.2.0") < 0 && Updater.Compare("1.2", "1.2.0") == 0, "Versionsvergleich");
Assert(Updater.Clean("v0.3.1+abc") == "0.3.1", "Version bereinigt");
{
    HttpClient Fake(System.Net.HttpStatusCode code, string body) => new(new FakeHttp(code, body));
    var newer = new Updater { HttpFactory = () => Fake(System.Net.HttpStatusCode.OK,
        "{\"tag_name\":\"v99.0.0\",\"html_url\":\"https://github.com/bullworks-at/bulldeck/releases/tag/v99.0.0\",\"assets\":[{\"browser_download_url\":\"https://github.com/bullworks-at/bulldeck/releases/download/v99.0.0/BullDeck-win-x64.zip\"}]}") };
    newer.CheckAsync().Wait();
    Assert(newer.UpdateAvailable && newer.LatestVersion == "99.0.0" && newer.Error == null, "neue Version erkannt");
    var same = new Updater { HttpFactory = () => Fake(System.Net.HttpStatusCode.OK,
        $"{{\"tag_name\":\"v{Updater.CurrentVersion}\",\"assets\":[{{\"browser_download_url\":\"https://x/BullDeck-win-x64.zip\"}}]}}") };
    same.CheckAsync().Wait();
    Assert(!same.UpdateAvailable, "gleiche Version: kein Update");
    var none = new Updater { HttpFactory = () => Fake(System.Net.HttpStatusCode.NotFound, "{}") };
    none.CheckAsync().Wait();
    Assert(!none.UpdateAvailable && none.Error != null, "kein Release: kein Update, Hinweis");
    Assert((string?)none.ToJson()["repo"] == "https://github.com/bullworks-at/bulldeck", "Repository-Adresse");
}
Console.WriteLine("Update-Prüfung OK");

// Alter Datenordner „fdeck-data“ wird übernommen (Plugin-Einstellungen bleiben erhalten)
{
    var mig = Directory.CreateTempSubdirectory("bulldeck-mig").FullName;
    Directory.CreateDirectory(Path.Combine(mig, "fdeck-data", "globalsettings"));
    File.WriteAllText(Path.Combine(mig, "fdeck-data", "globalsettings", "x.json"), "{\"a\":1}");
    DeckApp.MigrateOldDataDir(Path.Combine(mig, "fdeck-data"), Path.Combine(mig, "bulldeck-data"));
    Assert(File.Exists(Path.Combine(mig, "bulldeck-data", "globalsettings", "x.json")) && !Directory.Exists(Path.Combine(mig, "fdeck-data")), "Datenordner übernommen");
    Directory.CreateDirectory(Path.Combine(mig, "fdeck-data"));
    DeckApp.MigrateOldDataDir(Path.Combine(mig, "fdeck-data"), Path.Combine(mig, "bulldeck-data"));
    Assert(File.Exists(Path.Combine(mig, "bulldeck-data", "globalsettings", "x.json")), "vorhandener neuer Ordner bleibt unangetastet");
    Directory.Delete(mig, true);
}

// 2. Darstellung -------------------------------------------------------------------------------
var jpg = Render.KeyJpeg(new JsonObject { ["label"] = "Play\nPause", ["bg"] = "#1e3a5f" }, new DeviceConfig(), ".");
Assert(jpg[0] == 0xFF && jpg[1] == 0xD8, "JPEG");
Console.WriteLine("Darstellung OK");

// 3. Konfiguration: Tasten setzen, Reihenfolge, Untermenü-Namen ---------------------------------
var c0 = Config.Parse("""{ "pages": { "main": { "keys": { "5": {"label":"x"}, "1": {"label":"a"} } } } }""");
c0.SetKey("main", 3, new JsonObject { ["label"] = "b" });
c0.SetKey("main", 5, null);
Assert(string.Join(",", c0.KeysOf("main").Select(k => k.Key)) == "1,3", "SetKey sortiert/entfernt");
Assert(c0.NewPageName("Teams") == "Teams" && c0.NewPageName("Teams") == "Teams 2", "eindeutige Seitennamen");
Assert(c0.ToJson().Contains("\"label\": \"b\""), "Speichern lesbar");
Console.WriteLine("Konfiguration OK");

// 4. Host mit Gerät, Plugin, GUI-Schnittstelle --------------------------------------------------
var dir = Directory.CreateTempSubdirectory("bulldeck-test").FullName;
var appDir = Path.Combine(dir, "app");
void CopyDir(string src, string dst)
{
    foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
    {
        var d = Path.Combine(dst, Path.GetRelativePath(src, f));
        Directory.CreateDirectory(Path.GetDirectoryName(d)!);
        File.Copy(f, d, true);
        if (f.EndsWith(".py") && !OperatingSystem.IsWindows()) File.SetUnixFileMode(d, File.GetUnixFileMode(f));
    }
}
CopyDir(Path.Combine(repo, "gui"), Path.Combine(appDir, "gui"));
CopyDir(Path.Combine(repo, "tests", "testplugin"), appDir);           // com.test.demo.sdPlugin neben das Programm
var events = Path.Combine(appDir, "com.test.demo.sdPlugin", "events.log");
File.Delete(events);
string Events() { try { return File.ReadAllText(events); } catch (IOException) { return ""; } }

var cfgPath = Path.Combine(dir, "config.json");
File.WriteAllText(cfgPath, """
{
  "device": { "rows": 3, "cols": 5, "image_size": 100, "rotate": 180 },
  "start_page": "main",
  "pages": { "main": { "keys": {
      "1": { "label": "A", "action": { "type": "hotkey", "keys": "ctrl+a" } },
      "2": { "label": "Web", "action": { "type": "url", "url": "https://example.org" } }
  } } }
}
""");

var writes = new List<byte[]>();
var fake = new FakeHid(writes);
var fired = new ConcurrentQueue<string>();
Actions.PressCombo = c => fired.Enqueue("combo:" + c);
Actions.Launch = p => fired.Enqueue("launch:" + p.FileName);
List<byte[]> W() { lock (writes) return writes.ToList(); }
List<int> Bats(int from) => W().Skip(from).Where(w => w.AsSpan(1, 8).SequenceEqual(B("CRT\0\0BAT"))).Select(w => (int)w[13]).ToList();
byte[] Key(int hw, int st) { var k = new byte[512]; B("ACK\0\0OK").CopyTo(k, 0); k[9] = (byte)hw; k[10] = (byte)st; return k; }
int Img(int pos) => Deck.D6ImageMap[pos - 1];

var app = new DeckApp(cfgPath, _ => new Deck(fake, 0x3142), appDir);
using var cts = new CancellationTokenSource();
var t = new Thread(() => app.Run(cts.Token, port: 0)); t.Start();
Wait(() => app.Server != null, "Server läuft");
var port = app.Server!.Port;
var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
JsonObject Get(string p) => JsonNode.Parse(http.GetStringAsync(p).Result)!.AsObject();
JsonObject Post(string p, JsonNode body)
{
    var r = http.PostAsync(p, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")).Result;
    var s = r.Content.ReadAsStringAsync().Result;
    Assert(r.IsSuccessStatusCode, $"POST {p}: {(int)r.StatusCode} {s}");
    return JsonNode.Parse(s) as JsonObject ?? new JsonObject();
}

Wait(() => app.Plugins.Plugins.Any(p => p.Running), "Plugin verbindet sich");
Wait(() => Bats(0).Count >= 15, "15 Startbilder");
Assert(Bats(0).Take(15).SequenceEqual(Deck.D6ImageMap), "D6-Bildreihenfolge");
Assert(Events().Contains("info com.test.demo 5x3"), "Plugin bekommt -info mit Gerätegröße: " + Events());
Assert(Events().Contains("deviceDidConnect"), "deviceDidConnect");
var st = Get("api/state");
var pl = st["plugins"]!.AsArray().Single()!;
Assert((string?)pl["name"] == "Demo-Plugin" && (bool)pl["running"]! && pl["actions"]!.AsArray().Count == 3, "Plugin in der GUI-Liste");
Assert((string?)st["keys"]![0]!["type"] == "Shortcut" && (string?)st["keys"]![1]!["type"] == "HTTP-Link", "Standard-Aktionen benannt");
Console.WriteLine("Host, Gerät und Plugin-Anmeldung OK");

// Plugin-Aktion auf Taste 3 legen → willAppear, Titel und Bild vom Plugin
int n0 = W().Count;
Post("api/key", new JsonObject { ["pos"] = 3, ["spec"] = new JsonObject { ["plugin"] = new JsonObject { ["uuid"] = "com.test.demo.counter" } } });
Wait(() => Events().Contains("willAppear com.test.demo.counter"), "willAppear");
Wait(() => (string?)app.Look(3)?["label"] == "#0" && ((string?)app.Look(3)?["icon"])?.Contains("cache") == true, "Titel und setImage-Bild vom Plugin");
Wait(() => Bats(n0).Contains(Img(3)), "Taste 3 aufs Gerät");
Assert(File.ReadAllText(cfgPath).Contains("com.test.demo.counter"), "in config.json gespeichert");
Console.WriteLine("Plugin-Taste: willAppear, setTitle, setImage OK");

// Tastendruck am Gerät → keyDown/keyUp → Plugin speichert Einstellungen, zeigt OK
fake.In.Add(Key(3, 1)); fake.In.Add(Key(3, 0));
Wait(() => Events().Contains("keyDown com.test.demo.counter") && Events().Contains("keyUp com.test.demo.counter"), "keyDown/keyUp");
Wait(() => File.ReadAllText(cfgPath).Contains("\"count\": 1"), "setSettings gespeichert");
Wait(() => (string?)app.Look(3)?["label"] == "#1", "neuer Titel");
Assert(!logErrors.Any(), "keine Fehler beim Zeichnen: " + string.Join(" | ", logErrors));
Console.WriteLine("Tastendruck → Plugin, Einstellungen gespeichert OK");

// Aktion mit zwei Zuständen schaltet automatisch um
Post("api/key", new JsonObject { ["pos"] = 4, ["spec"] = new JsonObject { ["plugin"] = new JsonObject { ["uuid"] = "com.test.demo.toggle" } } });
Wait(() => Events().Contains("willAppear com.test.demo.toggle"), "willAppear toggle");
Assert(app.Look(4)?["label"] == null, "Zustand 0 ohne Titel");
fake.In.Add(Key(4, 1)); fake.In.Add(Key(4, 0));
Wait(() => (string?)app.Look(4)?["label"] == "AN", "Zustand 1 nach Druck");
Console.WriteLine("Mehrfach-Zustand OK");

// Einstellungsseite (Property Inspector) über WebSocket
var piInfo = Get("api/pi?pos=3");
Assert(((string?)piInfo["url"])!.EndsWith("/plugins/com.test.demo/pi.html"), "PI-URL");
Assert(http.GetStringAsync((string?)piInfo["url"]).Result.Contains("connectElgatoStreamDeckSocket"), "PI-Datei ausgeliefert");
var ctx = (string)piInfo["context"]!;
var ai = JsonNode.Parse((string)piInfo["actionInfo"]!)!;
Assert((int)ai["payload"]!["settings"]!["count"]! == 1 && (int)ai["payload"]!["coordinates"]!["column"]! == 2, "actionInfo mit Einstellungen/Koordinaten");
using var pi = new ClientWebSocket();
pi.ConnectAsync(new Uri($"ws://127.0.0.1:{port}"), default).Wait();
void WsSend(ClientWebSocket ws, JsonNode m) => ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJsonString()), WebSocketMessageType.Text, true, default).Wait();
JsonObject WsRecv(ClientWebSocket ws, string ev)
{
    var buf = new byte[1 << 20];
    var end = DateTime.Now.AddSeconds(5);
    while (DateTime.Now < end)
    {
        var ms = new MemoryStream();
        WebSocketReceiveResult r;
        do { r = ws.ReceiveAsync(buf, new CancellationTokenSource(5000).Token).Result; ms.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
        var m = JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))!.AsObject();
        if ((string?)m["event"] == ev) return m;
    }
    throw new Exception("FEHLER: keine Nachricht " + ev);
}
WsSend(pi, new JsonObject { ["event"] = "registerPropertyInspector", ["uuid"] = ctx });
Wait(() => Events().Contains("propertyInspectorDidAppear"), "propertyInspectorDidAppear");
WsSend(pi, new JsonObject { ["event"] = "getSettings", ["context"] = ctx });
Assert((int)WsRecv(pi, "didReceiveSettings")["payload"]!["settings"]!["count"]! == 1, "PI liest Einstellungen");
WsSend(pi, new JsonObject { ["event"] = "sendToPlugin", ["action"] = "com.test.demo.counter", ["context"] = ctx, ["payload"] = new JsonObject { ["x"] = 1 } });
Assert((int)WsRecv(pi, "sendToPropertyInspector")["payload"]!["echo"]!["x"]! == 1, "sendToPlugin ↔ sendToPropertyInspector");
WsSend(pi, new JsonObject { ["event"] = "setSettings", ["context"] = ctx, ["payload"] = new JsonObject { ["count"] = 5 } });
Wait(() => Events().Contains("didReceiveSettings com.test.demo.counter {\"count\": 5}"), "Plugin bekommt PI-Einstellungen");
Wait(() => File.ReadAllText(cfgPath).Contains("\"count\": 5"), "PI-Einstellungen gespeichert");
WsSend(pi, new JsonObject { ["event"] = "setGlobalSettings", ["context"] = ctx, ["payload"] = new JsonObject { ["token"] = "abc" } });
Wait(() => Events().Contains("didReceiveGlobalSettings"), "globale Einstellungen ans Plugin");
pi.CloseAsync(WebSocketCloseStatus.NormalClosure, "", default).Wait();
Wait(() => Events().Contains("propertyInspectorDidDisappear"), "propertyInspectorDidDisappear");
Console.WriteLine("Property Inspector: Einstellungen, sendToPlugin, globale Einstellungen OK");

// SVG-Bild: GUI rastert es
using var gui = new ClientWebSocket();
gui.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/gui"), default).Wait();
Thread.Sleep(200);
Post("api/key", new JsonObject { ["pos"] = 5, ["spec"] = new JsonObject { ["plugin"] = new JsonObject { ["uuid"] = "com.test.demo.svg" } } });
var ras = WsRecv(gui, "rasterize");
Assert(((string?)ras["svg"])!.Contains("<svg"), "SVG an GUI zum Rastern");
var png = File.ReadAllBytes(Path.Combine(repo, "tests", "testplugin", "com.test.demo.sdPlugin", "imgs", "counter.png"));
WsSend(gui, new JsonObject { ["event"] = "raster", ["id"] = ras["id"]!.DeepClone(), ["png"] = Convert.ToBase64String(png) });
Wait(() => ((string?)app.Look(5)?["icon"])?.Contains("svg-") == true, "gerastertes SVG auf der Taste");
var keysMsg = WsRecv(gui, "keys");
Assert(keysMsg["changed"]!.AsArray().Any(x => (int)x! == 5), "GUI wird über geänderte Taste informiert");
Console.WriteLine("SVG-Bilder über die GUI OK");

// Vorschau, Sicherheit
var prev = http.GetByteArrayAsync("img/key/3").Result;
Assert(prev[0] == 0xFF && prev[1] == 0xD8, "Vorschau-JPEG");
File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "bulldeck_preview_plugin.jpg"), prev);
Assert(http.GetAsync("plugins/com.test.demo/..%2F..%2Fconfig.json").Result.StatusCode == System.Net.HttpStatusCode.NotFound, "kein Zugriff außerhalb des Plugin-Ordners");
Assert(http.GetStringAsync("img/action?uuid=com.test.demo.counter").Result.Length > 0, "Aktions-Icon");
Console.WriteLine("Vorschau und Pfadschutz OK");

// Standard-Aktionen aus der GUI: HTTP-Link, Shortcut, Untermenü, Zurück, Icon
while (fired.TryDequeue(out _)) { }
Post("api/key", new JsonObject { ["pos"] = 6, ["spec"] = new JsonObject { ["label"] = "Claude", ["action"] = new JsonObject { ["type"] = "url", ["url"] = "https://claude.ai" } } });
Post("api/press", new JsonObject { ["pos"] = 6 });
Wait(() => fired.Contains("launch:https://claude.ai"), "HTTP-Link");
Post("api/key", new JsonObject { ["pos"] = 7, ["spec"] = new JsonObject { ["label"] = "Kopieren", ["action"] = new JsonObject { ["type"] = "hotkey", ["keys"] = "ctrl+c" } } });
fake.In.Add(Key(7, 1)); fake.In.Add(Key(7, 0));
Wait(() => fired.Contains("combo:ctrl+c"), "Shortcut am Gerät");
var sub = Post("api/submenu", new JsonObject { ["pos"] = 8, ["name"] = "Teams" });
Assert((string?)sub["created"] == "Teams", "Untermenü angelegt");
Assert((string?)app.Cfg.GetKey("Teams", 1)?["action"]?["type"] == "back", "Zurück-Taste im Untermenü");
n0 = W().Count;
fake.In.Add(Key(8, 1)); fake.In.Add(Key(8, 0));
Wait(() => app.Page == "Teams", "Untermenü am Gerät öffnen");
Wait(() => Events().Contains("willDisappear com.test.demo.counter"), "Plugin-Tasten verschwinden beim Seitenwechsel");
Wait(() => Bats(n0).Count >= 15, "Untermenü gezeichnet");
var st2 = Get("api/state");
Assert((string?)st2["page"] == "Teams" && (bool)st2["canBack"]!, "GUI sieht Untermenü");
fake.In.Add(Key(1, 1)); fake.In.Add(Key(1, 0));
Wait(() => app.Page == "main", "Zurück");
Wait(() => Events().Split('\n').Count(l => l.StartsWith("willAppear com.test.demo.counter")) == 2, "Plugin-Taste erscheint wieder");
Post("api/open", new JsonObject { ["page"] = "Teams" });
Assert(app.Page == "Teams", "Seite aus der GUI öffnen");
Post("api/open", new JsonObject { ["back"] = true });
Assert(app.Page == "main", "Zurück aus der GUI");
var icon = http.PostAsync("api/icon?name=mein%20icon.png", new ByteArrayContent(png)).Result;
var iconPath = (string)JsonNode.Parse(icon.Content.ReadAsStringAsync().Result)!["path"]!;
Assert(iconPath == "icons/user/mein icon.png" && File.Exists(Path.Combine(dir, iconPath)), "Icon hochgeladen: " + iconPath);
Assert(http.PostAsync("api/icon?name=x.exe", new ByteArrayContent(png)).Result.StatusCode == System.Net.HttpStatusCode.BadRequest, "nur Bilder");
Post("api/key", new JsonObject { ["pos"] = 6, ["spec"] = new JsonObject { ["label"] = "Claude", ["icon"] = iconPath, ["action"] = new JsonObject { ["type"] = "url", ["url"] = "https://claude.ai" } } });
Assert((string?)app.Look(6)?["icon"] == iconPath, "Icon auf Taste");
// Eigenes Icon/Text auch auf Plugin-Taste
Post("api/key", new JsonObject { ["pos"] = 3, ["spec"] = new JsonObject { ["label"] = "Zähler", ["plugin"] = new JsonObject { ["uuid"] = "com.test.demo.counter" } } });
Assert((string?)app.Look(3)?["label"] == "Zähler", "eigener Anzeigetext hat Vorrang");
Assert(File.ReadAllText(cfgPath).Contains("\"count\": 5"), "Plugin-Einstellungen bleiben beim Bearbeiten erhalten");
Console.WriteLine("Standard-Aktionen, Untermenü, Icon-Upload OK");

// Taste verschieben: Plugin bekommt neuen Kontext, Einstellungen wandern mit
Post("api/move", new JsonObject { ["from"] = 3, ["to"] = 9 });
Wait(() => app.Look(9)?["label"]?.ToString() == "Zähler", "verschoben");
Assert(app.Cfg.GetKey("main", 9)?["plugin"]?["settings"]?["count"]?.GetValue<int>() == 5, "Einstellungen verschoben");
Console.WriteLine("Verschieben OK");

// Leeren
Post("api/key", new JsonObject { ["pos"] = 9, ["spec"] = null });
Assert(app.Cfg.GetKey("main", 9) == null, "Taste geleert");

// Konfiguration von außen geändert → neu laden
Thread.Sleep(1100);
var raw = JsonNode.Parse(File.ReadAllText(cfgPath))!;
raw["pages"]!["main"]!["keys"]!["1"]!["label"] = "Neu";
File.WriteAllText(cfgPath, raw.ToJsonString());
Wait(() => (string?)app.KeySpec(1)?["label"] == "Neu", "neu laden", 4000);
Console.WriteLine("Leeren und Neuladen OK");

// Plugins, die „localhost“ verwenden, landen unter Windows oft auf [::1]
if (System.Net.Sockets.Socket.OSSupportsIPv6)
{
    using var h6 = new HttpClient();
    Assert(h6.GetStringAsync($"http://[::1]:{port}/api/ping").Result.Length > 0, "auch über IPv6-Loopback erreichbar");
}

// Fremde Webseiten dürfen nichts auslösen
{
    var req = new HttpRequestMessage(HttpMethod.Post, "api/press") { Content = new StringContent("{\"pos\":2}") };
    req.Headers.Add("Origin", "http://evil.example");
    Assert(http.SendAsync(req).Result.StatusCode == System.Net.HttpStatusCode.Forbidden, "fremder Origin abgelehnt");
    var ok = new HttpRequestMessage(HttpMethod.Post, "api/state") { Content = new StringContent("{}") };
    ok.Headers.Add("Origin", $"http://127.0.0.1:{port}");
    Assert(http.SendAsync(ok).Result.StatusCode != System.Net.HttpStatusCode.Forbidden, "eigene Oberfläche erlaubt");
}

// Plugin-Pakete importieren, ersetzen, löschen
byte[] Pack(string root, bool flat = false, string? evil = null)
{
    var ms = new MemoryStream();
    using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
    {
        var src = Path.Combine(repo, "tests", "testplugin", "com.test.demo.sdPlugin");
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f).Replace('\\', '/');
            var e = System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, f, flat ? rel : $"{root}/com.test.demo.sdPlugin/{rel}");
            if (!OperatingSystem.IsWindows()) e.ExternalAttributes = (int)File.GetUnixFileMode(f) << 16;
        }
        if (evil != null) using (var w = new StreamWriter(z.CreateEntry(evil).Open())) w.Write("x");
    }
    return ms.ToArray();
}
HttpResponseMessage Import(byte[] data, string name) => http.PostAsync($"api/plugin/import?name={Uri.EscapeDataString(name)}", new ByteArrayContent(data)).Result;
Post("api/key", new JsonObject { ["pos"] = 10, ["spec"] = new JsonObject { ["plugin"] = new JsonObject { ["uuid"] = "com.test.demo.counter", ["settings"] = new JsonObject { ["count"] = 7 } } } });
var oldDir = app.Plugins.Plugins.Single().Dir;
var imp = Import(Pack("Release"), "demo.streamDeckPlugin");
var impBody = imp.Content.ReadAsStringAsync().Result;
Assert(imp.IsSuccessStatusCode, "Import: " + impBody);
var impSt = JsonNode.Parse(impBody)!;
Assert((bool)impSt["imported"]!["replaced"]! && (string?)impSt["imported"]!["name"] == "Demo-Plugin", "vorhandenes Plugin ersetzt");
Assert(!Directory.Exists(oldDir), "alter Ordner gelöscht");
var newDir = Path.Combine(appDir, "plugins", "com.test.demo.sdPlugin");
Assert(app.Plugins.Plugins.Single().Dir == newDir && File.Exists(Path.Combine(newDir, "manifest.json")), "neu in plugins/");
Assert(!Directory.EnumerateDirectories(Path.Combine(appDir, "plugins"), ".import-*").Any(), "Zwischenordner aufgeräumt");
Wait(() => app.Plugins.Plugins.Single().Running, "importiertes Plugin läuft");
Wait(() => File.Exists(Path.Combine(newDir, "events.log")) && File.ReadAllText(Path.Combine(newDir, "events.log")).Contains("willAppear com.test.demo.counter"), "Taste bekommt willAppear vom neuen Plugin");
Assert(app.Cfg.GetKey("main", 10)?["plugin"]?["settings"]?["count"]?.GetValue<int>() == 7, "Tasteneinstellungen bleiben beim Update");
Assert((string?)app.Look(10)?["title_align"] == "top", "TitleAlignment aus dem Manifest");
Assert((int)Get("api/state")["plugins"]![0]!["keys"]! == 3, "Belegung gezählt (Tasten 4, 5, 10)");

Assert(Import(Encoding.UTF8.GetBytes("kein zip"), "x.zip").StatusCode == System.Net.HttpStatusCode.BadRequest, "kaputte Datei abgelehnt");
Assert(Import(Pack("r", evil: "r/com.test.demo.sdPlugin/../../../boese.txt"), "x.zip").StatusCode == System.Net.HttpStatusCode.BadRequest, "Zip-Slip abgelehnt");
Assert(!File.Exists(Path.Combine(appDir, "boese.txt")) && !File.Exists(Path.Combine(appDir, "plugins", "boese.txt")), "nichts außerhalb geschrieben");
Assert(app.Plugins.Plugins.Single().Running, "Plugin läuft nach abgelehntem Import weiter");

var del = Post("api/plugin/delete", new JsonObject { ["uuid"] = "com.test.demo", ["clearKeys"] = true });
Assert((bool)del["deleted"]!["folderDeleted"]! && !Directory.Exists(newDir), "Plugin-Ordner gelöscht");
Assert(app.Plugins.Plugins.Count == 0 && del["plugins"]!.AsArray().Count == 0, "Plugin entfernt");
Assert(app.Cfg.GetKey("main", 10) == null, "Tasten des Plugins geleert");

imp = Import(Pack("", flat: true), "com.test.demo.streamDeckPlugin");
Assert(imp.IsSuccessStatusCode && !(bool)JsonNode.Parse(imp.Content.ReadAsStringAsync().Result)!["imported"]!["replaced"]!, "Import mit manifest.json im Wurzelordner");
Wait(() => app.Plugins.Plugins.Single().Running, "wieder installiert und gestartet");
Console.WriteLine("Plugins importieren/ersetzen/löschen OK");

// Beenden: Plugin bekommt willDisappear, Prozess wird beendet, Gerät abgemeldet
var proc = app.Plugins.Plugins[0].Process!;
cts.Cancel(); t.Join(8000);
Assert(!t.IsAlive, "sauber beendet");
Assert(proc.HasExited, "Plugin-Prozess beendet");
Assert(Eq(W()[^1][1..13], "CRT\0\0CLE\0\0DC"), "Gerät abgemeldet");
Console.WriteLine("Beenden OK");

// 5. Teams als echtes Plugin (eigener Prozess), Teams simuliert ------------------------------------
var teamsOut = Path.Combine(repo, "plugins", "teams", "bin", "Debug", "net10.0");
if (Directory.Exists(teamsOut))
{
    var dir2 = Directory.CreateTempSubdirectory("teamscontrol-test").FullName;
    var app2Dir = Path.Combine(dir2, "app");
    CopyDir(Path.Combine(repo, "gui"), Path.Combine(app2Dir, "gui"));
    var tp = Path.Combine(app2Dir, "com.github.bullworks-at.teamscontrol.sdPlugin");
    CopyDir(teamsOut, tp);
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(tp, "TeamsControl"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var fakeFile = Path.Combine(dir2, "teams.json");
    void Teams(string json) { File.WriteAllText(fakeFile + ".tmp", json); File.Move(fakeFile + ".tmp", fakeFile, true); }
    string TLog() { try { return File.ReadAllText(fakeFile + ".log"); } catch (IOException) { return ""; } }
    Teams("""{"running": true, "names": {}, "chat": false}""");
    Environment.SetEnvironmentVariable("TEAMSCONTROL_FAKE", fakeFile);
    var cfg2 = Path.Combine(dir2, "config.json");
    JsonObject TK(string action, JsonObject? settings = null) => new() { ["plugin"] = new JsonObject { ["uuid"] = "com.github.bullworks-at.teamscontrol." + action, ["settings"] = settings ?? new JsonObject() } };
    var keys2 = new JsonObject
    {
        ["1"] = TK("focus"), ["2"] = TK("answer"), ["6"] = TK("mute"), ["7"] = TK("camera"),
        ["8"] = TK("emoji", new JsonObject { ["emoji"] = "👍" }), ["11"] = TK("hand", new JsonObject { ["emoji"] = "🙏" }),
        ["12"] = TK("reaction", new JsonObject { ["reaction"] = "like", ["emoji"] = "😊" }),
        ["13"] = TK("reaction", new JsonObject { ["reaction"] = "love" }),
        ["14"] = TK("mute", new JsonObject { ["visibility"] = "always" }),
    };
    File.WriteAllText(cfg2, new JsonObject
    {
        ["device"] = new JsonObject { ["rows"] = 3, ["cols"] = 5, ["image_size"] = 100 },
        ["start_page"] = "teams", ["pages"] = new JsonObject { ["teams"] = new JsonObject { ["keys"] = keys2 } },
    }.ToJsonString());
    var w2 = new List<byte[]>(); var fake2 = new FakeHid(w2);
    var app2 = new DeckApp(cfg2, _ => new Deck(fake2, 0x3142), app2Dir);
    using var cts2 = new CancellationTokenSource();
    var t2 = new Thread(() => app2.Run(cts2.Token, port: 0)); t2.Start();
    Wait(() => app2.Plugins.Plugins.Any(p => p.Running), "Teams-Plugin verbindet sich", 15000);
    var imgs = Path.Combine(tp, "imgs");
    bool ImgIs(int pos, string name)
    {
        var f = (string?)app2.Look(pos)?["icon"];
        return f != null && File.Exists(f) && File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(imgs, name + ".png")));
    }
    // Kein Meeting, kein Chat: ausgeblendet (außer "immer" sowie Teams nach vorne/Abheben)
    Wait(() => ImgIs(6, "blank") && ImgIs(12, "blank") && ImgIs(8, "blank") && ImgIs(14, "mute_idle") && ImgIs(1, "focus"), "ausgeblendet ohne Meeting/Chat");
    Assert((string?)app2.Look(1)?["label"] == "Teams\nnach vorne", "Titel vom Plugin");
    // Meeting: Mikro an (rot), Kamera aus (grün), Reaktionen sichtbar, Emoji-Taste nicht
    Teams("""{"running": true, "chat": false, "names": {"microphone-button": "Stummschalten (Strg+Umschalt+M)", "video-button": "Kamera einschalten", "reaction-menu-button": "Reagieren"}}""");
    Wait(() => ImgIs(6, "mute_on") && ImgIs(7, "camera_off") && ImgIs(12, "reaction_like") && ImgIs(13, "reaction_love") && ImgIs(11, "hand") && ImgIs(8, "blank"), "Meeting-Ansicht");
    foreach (var k in new[] { 6, 7, 11, 12, 13 }) { fake2.In.Add(Key(k, 1)); fake2.In.Add(Key(k, 0)); Thread.Sleep(250); }
    Wait(() => TLog().Contains("microphone-button\nvideo-button\nreaction-menu-button>raisehands-button\nreaction-menu-button>like-button\nreaction-menu-button>heart-button"), "Teams-Knöpfe gedrückt: " + TLog());
    Teams("""{"running": true, "chat": false, "names": {"microphone-button": "Stummschaltung aufheben", "video-button": "Kamera ausschalten"}}""");
    Wait(() => ImgIs(6, "mute_off") && ImgIs(7, "camera_on"), "Mikro stumm (grün), Kamera an (rot)");
    // Chat-Eingabe: Emojis
    Teams("""{"running": true, "chat": true, "names": {}}""");
    Wait(() => ImgIs(8, "emoji_like") && ImgIs(12, "emoji_smile") && ImgIs(11, "emoji_pray") && ImgIs(13, "blank") && ImgIs(6, "mute_idle"), "Chat-Ansicht");
    fake2.In.Add(Key(8, 1)); fake2.In.Add(Key(8, 0)); Thread.Sleep(250);
    fake2.In.Add(Key(12, 1)); fake2.In.Add(Key(12, 0));
    Wait(() => TLog().Contains("text:👍\ntext:😊"), "Emojis eingefügt: " + TLog());
    // Teams läuft nicht: ausgeblendete Tasten tun nichts
    Teams("""{"running": false}""");
    Wait(() => ImgIs(6, "blank") && ImgIs(8, "blank"), "Teams aus → ausgeblendet");
    var before = TLog();
    fake2.In.Add(Key(6, 1)); fake2.In.Add(Key(6, 0)); Thread.Sleep(600);
    Assert(TLog() == before, "ausgeblendete Taste ohne Funktion");
    // Immer sichtbar + Ersatzkürzel, Teams nach vorne, Abheben
    fake2.In.Add(Key(14, 1)); fake2.In.Add(Key(14, 0));
    fake2.In.Add(Key(1, 1)); fake2.In.Add(Key(1, 0));
    Thread.Sleep(300);
    fake2.In.Add(Key(2, 1)); fake2.In.Add(Key(2, 0));
    Wait(() => { var tail = TLog()[before.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
                 return tail.Count(x => x == "focus") == 2 && tail.Contains("combo:ctrl+shift+m") && tail.Contains("combo:ctrl+shift+s"); },
         "Ersatzkürzel, Vordergrund, Abheben: " + TLog());
    // Einstellungsseite ändert die Reaktion
    Teams("""{"running": true, "chat": false, "names": {"microphone-button": "Stummschalten"}}""");
    var pi13 = Get2(app2, "api/pi?pos=13");
    Assert(((string?)pi13["url"])!.EndsWith("/plugins/com.github.bullworks-at.teamscontrol/pi.html"), "Teams-Einstellungsseite");
    using (var pw = new ClientWebSocket())
    {
        pw.ConnectAsync(new Uri($"ws://127.0.0.1:{app2.Server!.Port}"), default).Wait();
        WsSend(pw, new JsonObject { ["event"] = "registerPropertyInspector", ["uuid"] = (string)pi13["context"]! });
        WsSend(pw, new JsonObject { ["event"] = "setSettings", ["context"] = (string)pi13["context"]!, ["payload"] = new JsonObject { ["reaction"] = "applause" } });
        Wait(() => ImgIs(13, "reaction_applause"), "Reaktion über Einstellungsseite geändert");
    }
    var tproc = app2.Plugins.Plugins[0].Process!;
    cts2.Cancel(); t2.Join(8000);
    Assert(tproc.HasExited, "Teams-Plugin beendet");
    Console.WriteLine("Teams-Plugin (eigener Prozess): Ein-/Ausblenden, Status, Reaktionen, Emojis, Einstellungen OK");
    Directory.Delete(dir2, true);
}
else Console.WriteLine("Teams-Plugin nicht gebaut – übersprungen");

static JsonObject Get2(DeckApp a, string p) =>
    JsonNode.Parse(new HttpClient().GetStringAsync($"http://127.0.0.1:{a.Server!.Port}/{p}").Result)!.AsObject();

// WebSocket mit großer Nachricht (> 64 KB)
using (var srv = new WebServer(0))
{
    srv.OnWebSocket = ws => { string? m; while ((m = ws.Receive()) != null) ws.Send(m); };
    using var cw = new ClientWebSocket();
    cw.ConnectAsync(new Uri($"ws://127.0.0.1:{srv.Port}/x"), default).Wait();
    var big = new string('x', 200_000);
    cw.SendAsync(Encoding.UTF8.GetBytes(big), WebSocketMessageType.Text, true, default).Wait();
    var buf = new byte[300_000]; int got = 0; WebSocketReceiveResult r;
    do { r = cw.ReceiveAsync(new ArraySegment<byte>(buf, got, buf.Length - got), default).Result; got += r.Count; } while (!r.EndOfMessage);
    Assert(got == 200_000, "große WebSocket-Nachricht");
}
Console.WriteLine("WebSocket große Nachrichten OK");
Directory.Delete(dir, true);
Console.WriteLine("ALLE TESTS OK");

// Für GUI-Tests: Host mit simuliertem Deck, Test-Plugin und Beispielbelegung dauerhaft starten
static void Serve(string repo, int port)
{
    var dir = Directory.CreateTempSubdirectory("bulldeck-serve").FullName;
    var appDir = Path.Combine(dir, "app");
    foreach (var (src, dst) in new[] { (Path.Combine(repo, "gui"), Path.Combine(appDir, "gui")), (Path.Combine(repo, "tests", "testplugin"), appDir) })
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var d = Path.Combine(dst, Path.GetRelativePath(src, f));
            Directory.CreateDirectory(Path.GetDirectoryName(d)!);
            File.Copy(f, d, true);
            if (f.EndsWith(".py") && !OperatingSystem.IsWindows()) File.SetUnixFileMode(d, File.GetUnixFileMode(f));
        }
    if (Directory.Exists(Path.Combine(repo, "plugins-out")))
        foreach (var f in Directory.GetFiles(Path.Combine(repo, "plugins-out"), "*", SearchOption.AllDirectories))
        {
            var d = Path.Combine(appDir, Path.GetRelativePath(Path.Combine(repo, "plugins-out"), f));
            Directory.CreateDirectory(Path.GetDirectoryName(d)!);
            File.Copy(f, d, true);
        }
    if (Directory.Exists(Path.Combine(repo, "icons")))
    foreach (var f in Directory.GetFiles(Path.Combine(repo, "icons"), "*", SearchOption.AllDirectories))
    {
        var d = Path.Combine(dir, Path.GetRelativePath(repo, f));
        Directory.CreateDirectory(Path.GetDirectoryName(d)!);
        File.Copy(f, d, true);
    }
    File.Copy(Path.Combine(repo, "config.example.json"), Path.Combine(dir, "config.json"));
    var fake = new FakeHid(new List<byte[]>());
    Console.WriteLine("SERVE " + dir);
    new DeckApp(Path.Combine(dir, "config.json"), _ => new Deck(fake, 0x3142), appDir).Run(default, port);
}

sealed class FakeHid(List<byte[]> writes) : IHidConnection
{
    public BlockingCollection<byte[]> In = new();
    readonly CancellationTokenSource _c = new();
    public int PacketSize => 512;
    public void Write(byte[] r) { lock (writes) writes.Add(r); }
    public byte[]? Read() { try { return In.Take(_c.Token); } catch (OperationCanceledException) { return null; } }
    public void Dispose() => _c.Cancel();
}

sealed class FakeHttp(System.Net.HttpStatusCode code, string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
}
