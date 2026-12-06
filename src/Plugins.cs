using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BullDeck;

public sealed class ActionState
{
    public string? Image, Title;
    public bool ShowTitle = true;
    public string? TitleColor;
    /// <summary>„top“, „middle“ oder „bottom“ aus dem Manifest (Stream Deck: TitleAlignment).</summary>
    public string? TitleAlignment;
}

public sealed class PluginAction
{
    public required Plugin Plugin;
    public required string Uuid, Name;
    public string? Icon, Tooltip, PropertyInspectorPath;
    public List<ActionState> States = [];
    public bool VisibleInList = true, DisableAutomaticStates, SupportsKeypad = true;
}

/// <summary>Ein Plugin im Stream-Deck/OpenDeck-Format (Ordner „…sdPlugin“ mit manifest.json).</summary>
public sealed class Plugin
{
    public required string Uuid, Name, Dir;
    public string Version = "1.0", Author = "", Category = "", Icon = "";
    /// <summary>Webseite des Herstellers aus manifest.json („URL“), nur http/https.</summary>
    public string? Url;
    public string? CodePath, PropertyInspectorPath, Error;
    public List<PluginAction> Actions = [];
    public Process? Process;
    public WsConnection? Socket;
    public volatile bool Stopping;
    public bool Running => Socket?.Open == true;

    static readonly JsonDocumentOptions Opts = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static string? S(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static bool? B(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// <summary>Liest manifest.json (+ manifest.windows.json wie OpenDeck). Wirft bei kaputtem Manifest.</summary>
    public static Plugin Load(string dir)
    {
        var json = File.ReadAllText(Path.Combine(dir, "manifest.json")).TrimStart('﻿');
        var m = JsonNode.Parse(json, documentOptions: Opts)!.AsObject();
        var over = Path.Combine(dir, $"manifest.{(OperatingSystem.IsWindows() ? "windows" : "linux")}.json");
        if (File.Exists(over) && JsonNode.Parse(File.ReadAllText(over).TrimStart('﻿'), documentOptions: Opts) is JsonObject o)
            foreach (var (k, v) in o) m[k] = v?.DeepClone();

        // UUID: Ordnername ohne „.sdPlugin“ (so machen es Stream Deck und OpenDeck)
        var folder = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, '/'));
        var uuid = folder.EndsWith(".sdPlugin", StringComparison.OrdinalIgnoreCase) ? folder[..^9] : folder;
        var p = new Plugin
        {
            Uuid = uuid, Dir = dir, Name = S(m, "Name") ?? uuid,
            Version = S(m, "Version") ?? "1.0", Author = S(m, "Author") ?? "",
            Category = S(m, "Category") ?? S(m, "Name") ?? uuid, Icon = S(m, "Icon") ?? "",
            PropertyInspectorPath = S(m, "PropertyInspectorPath"),
            Url = S(m, "URL") is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.ToString() : null,
        };

        // Startdatei wie OpenDeck: CodePathWin > CodePaths[Zielplattform] > CodePath
        var triple = OperatingSystem.IsWindows()
            ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc")
            : "x86_64-unknown-linux-gnu";
        p.CodePath = (OperatingSystem.IsWindows() ? S(m, "CodePathWin") : S(m, "CodePathLin"))
                     ?? (m["CodePaths"] is JsonObject cps ? S(cps, triple) : null)
                     ?? S(m, "CodePath");
        if (m["OS"] is JsonArray os && os.Count > 0 &&
            !os.Any(x => string.Equals(S(x, "Platform"), OperatingSystem.IsWindows() ? "windows" : "linux", StringComparison.OrdinalIgnoreCase)) &&
            OperatingSystem.IsWindows())
            p.Error = "Plugin unterstützt Windows laut Manifest nicht";

        foreach (var a in m["Actions"] as JsonArray ?? [])
        {
            if (a is not JsonObject ao || S(ao, "UUID") is not { } au) continue;
            var act = new PluginAction
            {
                Plugin = p, Uuid = au, Name = S(ao, "Name") ?? au, Icon = S(ao, "Icon"), Tooltip = S(ao, "Tooltip"),
                PropertyInspectorPath = S(ao, "PropertyInspectorPath") ?? p.PropertyInspectorPath,
                VisibleInList = B(ao, "VisibleInActionsList") ?? true,
                DisableAutomaticStates = B(ao, "DisableAutomaticStates") ?? false,
            };
            if (ao["Controllers"] is JsonArray ctl && ctl.Count > 0)
                act.SupportsKeypad = ctl.Any(c => string.Equals((string?)c, "Keypad", StringComparison.OrdinalIgnoreCase));
            foreach (var st in ao["States"] as JsonArray ?? [])
                act.States.Add(new ActionState
                {
                    Image = S(st, "Image"), Title = S(st, "Title"),
                    ShowTitle = B(st, "ShowTitle") ?? true, TitleColor = S(st, "TitleColor"),
                    TitleAlignment = S(st, "TitleAlignment") is "top" or "middle" or "bottom" ? S(st, "TitleAlignment") : null,
                });
            if (act.States.Count == 0) act.States.Add(new ActionState { Image = act.Icon });
            p.Actions.Add(act);
        }
        return p;
    }
}

/// <summary>
/// Lädt und startet Plugins und verwaltet ihre Verbindungen (Stream-Deck-SDK-Protokoll, wie OpenDeck).
/// Was die Nachrichten für Tasten bedeuten, entscheidet DeckApp (Callbacks).
/// </summary>
public sealed class PluginHost : IDisposable
{
    public List<Plugin> Plugins { get; } = [];
    public Dictionary<string, PluginAction> Actions { get; } = new(StringComparer.OrdinalIgnoreCase);
    readonly string _dataDir;
    readonly Dictionary<string, WsConnection> _inspectors = new();   // Kontext → Property Inspector
    readonly object _lock = new();

    public int Port;
    public Func<Plugin, string> InfoJson = _ => "{}";
    /// <summary>Plugin hat sich angemeldet → DeckApp schickt willAppear für sichtbare Tasten.</summary>
    public Action<Plugin>? PluginConnected;
    /// <summary>Nachricht eines Plugins oder Property Inspectors zu einer Taste (Kontext).</summary>
    public Action<string, JsonObject, bool>? ContextMessage;          // (event, message, vonInspector)
    /// <summary>Property Inspector geöffnet/geschlossen (Kontext, offen?).</summary>
    public Action<string, bool>? InspectorChanged;

    public PluginHost(string dataDir) { _dataDir = dataDir; }

    /// <summary>Sucht „*.sdPlugin“-Ordner in den angegebenen Verzeichnissen.</summary>
    public void Discover(params string[] dirs)
    {
        foreach (var d in dirs.Where(Directory.Exists).Distinct())
            foreach (var pd in Directory.GetDirectories(d, "*.sdPlugin"))
            {
                if (Plugins.Any(p => string.Equals(p.Dir, pd, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    var p = Plugin.Load(pd);
                    if (Plugins.Any(x => x.Uuid == p.Uuid)) { Log.Warn($"Plugin {p.Uuid} doppelt – {pd} ignoriert"); continue; }
                    Plugins.Add(p);
                    foreach (var a in p.Actions) Actions[a.Uuid] = a;
                    Log.Info($"Plugin geladen: {p.Name} ({p.Uuid}, {p.Actions.Count} Aktionen)");
                }
                catch (Exception e) { Log.Error($"Plugin {pd} nicht lesbar: {e.Message}"); }
            }
    }

    public void StartAll() { foreach (var p in Plugins) Start(p); }

    /// <summary>Ein (neu importiertes) Plugin laden und starten.</summary>
    public Plugin Add(string dir)
    {
        var p = Plugin.Load(dir);
        lock (_lock)
        {
            if (Plugins.Any(x => string.Equals(x.Uuid, p.Uuid, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Plugin {p.Uuid} ist schon geladen");
            Plugins.Add(p);
            foreach (var a in p.Actions) Actions[a.Uuid] = a;
        }
        Log.Info($"Plugin hinzugefügt: {p.Name} ({p.Uuid}, {p.Actions.Count} Aktionen)");
        Start(p);
        return p;
    }

    /// <summary>Plugin beenden und aus der Liste nehmen (Dateien bleiben – das Löschen macht der Aufrufer).</summary>
    public void Remove(Plugin p)
    {
        Stop(p);
        lock (_lock)
        {
            Plugins.Remove(p);
            foreach (var a in p.Actions)
                if (Actions.TryGetValue(a.Uuid, out var cur) && cur == a) Actions.Remove(a.Uuid);
        }
        Log.Info($"Plugin entfernt: {p.Name}");
    }

    /// <summary>Prozess beenden und warten, bis er weg ist (sonst sind seine Dateien unter Windows gesperrt).</summary>
    static void Stop(Plugin p)
    {
        p.Stopping = true;
        var s = p.Socket; p.Socket = null;
        s?.Dispose();
        if (p.Process is { } pr)
        {
            try { if (!pr.HasExited) { pr.Kill(entireProcessTree: true); pr.WaitForExit(5000); } }
            catch (Exception e) { Log.Warn($"{p.Name} beenden: {e.Message}"); }
            p.Process = null;
        }
    }

    void Start(Plugin p)
    {
        if (p.Error != null) { Log.Warn($"{p.Name}: {p.Error}"); return; }
        if (string.IsNullOrEmpty(p.CodePath)) { p.Error = "Keine Startdatei (CodePath) im Manifest"; Log.Warn($"{p.Name}: {p.Error}"); return; }
        var code = Path.Combine(p.Dir, p.CodePath);
        var args = new List<string> { "-port", Port.ToString(), "-pluginUUID", p.Uuid, "-registerEvent", "registerPlugin", "-info", InfoJson(p) };
        var ext = Path.GetExtension(code).ToLowerInvariant();
        ProcessStartInfo psi;
        if (ext is ".html" or ".htm" or ".xhtml")
        {
            // HTML-Plugin: in einem unsichtbaren Edge-Fenster ausführen (wie OpenDeck mit einer Webview)
            var url = $"http://127.0.0.1:{Port}/plugin-runner/{Uri.EscapeDataString(p.Uuid)}";
            var edge = EdgePath();
            if (edge == null) { p.Error = "HTML-Plugins brauchen Microsoft Edge"; Log.Warn($"{p.Name}: {p.Error}"); return; }
            psi = new ProcessStartInfo(edge);
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
                                      "--enable-logging=stderr", "--v=0",   // Konsole der Plugin-Seite landet im Plugin-Protokoll
                                      $"--user-data-dir={Path.Combine(_dataDir, "edge-plugins", p.Uuid)}", url })
                psi.ArgumentList.Add(a);
        }
        else if (ext is ".js" or ".mjs" or ".cjs")
        {
            psi = new ProcessStartInfo("node");
            psi.ArgumentList.Add(code);
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        else
        {
            if (!File.Exists(code)) { p.Error = $"Startdatei fehlt: {p.CodePath}"; Log.Warn($"{p.Name}: {p.Error}"); return; }
            psi = new ProcessStartInfo(code);
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        psi.WorkingDirectory = p.Dir;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        try
        {
            var logDir = Path.Combine(_dataDir, "logs");
            Directory.CreateDirectory(logDir);
            var logFile = Path.Combine(logDir, p.Uuid + ".log");
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var w = new StreamWriter(logFile, append: false) { AutoFlush = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (w) w.WriteLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (w) w.WriteLine("ERR " + e.Data); };
            proc.Exited += (_, _) => { if (!p.Stopping) Log.Warn($"Plugin {p.Name} beendet (Code {SafeExit(proc)}) – Protokoll: {logFile}"); };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            p.Process = proc;
            Log.Info($"Plugin gestartet: {p.Name} ({Path.GetFileName(code)})");
            // Meldet sich das Plugin nicht, soll das in der Oberfläche sichtbar sein statt nur „läuft nicht“
            _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ =>
            {
                if (p.Running || p.Stopping || p.Error != null || p.Process != proc) return;
                p.Error = $"meldet sich nicht – Protokoll: bulldeck-data\\logs\\{p.Uuid}.log";
                Log.Warn($"{p.Name} hat sich nach 20 s nicht verbunden (Prozess {(proc.HasExited ? $"beendet, Code {SafeExit(proc)}" : "läuft")})");
            });
        }
        catch (Exception e)
        {
            p.Error = ext is ".js" or ".mjs" or ".cjs" && e is System.ComponentModel.Win32Exception
                ? "Braucht Node.js – bitte von nodejs.org installieren und BullDeck neu starten"
                : "Start fehlgeschlagen: " + e.Message;
            Log.Error($"{p.Name}: {p.Error}");
        }
    }

    static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch (Exception) { return "?"; } }

    public static string? EdgePath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var p = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    // ------------------------------------------------------------------ Verbindungen

    /// <summary>Behandelt eine WebSocket-Verbindung von Plugin oder Property Inspector (blockiert bis Ende).</summary>
    public void Serve(WsConnection ws)
    {
        var first = ws.Receive();
        if (first == null || JsonNode.Parse(first) is not JsonObject reg) return;
        var ev = (string?)reg["event"]; var uuid = (string?)reg["uuid"] ?? "";
        if (ev == "registerPlugin")
        {
            Plugin? p;
            lock (_lock) p = Plugins.FirstOrDefault(x => x.Uuid == uuid && !x.Stopping);
            if (p == null) { Log.Warn($"Unbekanntes Plugin meldet sich an: {uuid}"); return; }
            p.Socket = ws;
            p.Error = null;          // läuft – frühere Startprobleme sind erledigt
            ws.Tag = p;
            Log.Info($"Plugin verbunden: {p.Name}");
            Send(p, new JsonObject
            {
                ["event"] = "deviceDidConnect", ["device"] = DeviceId,
                ["deviceInfo"] = DeviceInfo(),
            });
            PluginConnected?.Invoke(p);
            string? msg;
            while ((msg = ws.Receive()) != null) Dispatch(p, null, msg);
            if (!p.Stopping) Log.Warn($"Plugin getrennt: {p.Name}");
        }
        else if (ev == "registerPropertyInspector")
        {
            lock (_lock) _inspectors[uuid] = ws;
            ws.Tag = uuid;
            InspectorChanged?.Invoke(uuid, true);
            string? msg;
            while ((msg = ws.Receive()) != null) Dispatch(null, uuid, msg);
            lock (_lock) if (_inspectors.TryGetValue(uuid, out var cur) && cur == ws) _inspectors.Remove(uuid);
            InspectorChanged?.Invoke(uuid, false);
        }
    }

    public const string DeviceId = "bulldeck-device";
    public static int Rows = 3, Cols = 5;
    public static JsonObject DeviceInfo() => new()
    {
        ["name"] = "BullDeck", ["type"] = 0,
        ["size"] = new JsonObject { ["columns"] = Cols, ["rows"] = Rows },
    };

    void Dispatch(Plugin? from, string? inspectorContext, string text)
    {
        JsonObject m;
        try { if (JsonNode.Parse(text) is not JsonObject o) return; m = o; }
        catch (JsonException) { Log.Warn("Plugin-Nachricht ist kein JSON"); return; }
        var ev = (string?)m["event"] ?? "";
        switch (ev)
        {
            case "logMessage":
                Log.Info($"[{from?.Name ?? "Inspector"}] {(string?)m["payload"]?["message"]}");
                return;
            case "openUrl":
                if ((string?)m["payload"]?["url"] is { } url) OpenUrl(url);
                return;
            case "setGlobalSettings":
            case "getGlobalSettings":
            {
                var plugin = from ?? PluginOfContext?.Invoke(inspectorContext!);
                if (plugin == null) return;
                if (ev == "setGlobalSettings")
                {
                    var payload = m["payload"]?.DeepClone() ?? new JsonObject();
                    SaveGlobal(plugin.Uuid, payload);
                    // Stream Deck schickt die Änderung an die jeweils andere Seite
                    if (from == null) Send(plugin, GlobalEvent(payload));
                    else BroadcastToInspectors(plugin, GlobalEvent(payload));
                }
                else
                {
                    var g = GlobalEvent(LoadGlobal(plugin.Uuid));
                    if (from != null) Send(plugin, g); else SendToInspector(inspectorContext!, g);
                }
                return;
            }
        }
        var ctx = (string?)m["context"] ?? inspectorContext;
        if (ctx != null) ContextMessage?.Invoke(ctx, m, from == null);
    }

    public Func<string, Plugin?>? PluginOfContext;

    static JsonObject GlobalEvent(JsonNode settings) => new()
    {
        ["event"] = "didReceiveGlobalSettings",
        ["payload"] = new JsonObject { ["settings"] = settings.DeepClone() },
    };

    string GlobalFile(string uuid) => Path.Combine(_dataDir, "globalsettings", uuid + ".json");

    JsonNode LoadGlobal(string uuid)
    {
        try { return JsonNode.Parse(File.ReadAllText(GlobalFile(uuid))) ?? new JsonObject(); }
        catch (Exception) { return new JsonObject(); }
    }

    void SaveGlobal(string uuid, JsonNode settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(GlobalFile(uuid))!);
        File.WriteAllText(GlobalFile(uuid), settings.ToJsonString());
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https" && u.Scheme != "mailto"))
        { Log.Warn($"URL nicht geöffnet (nur http/https/mailto): {url}"); return; }
        try { BullDeck.Actions.Launch(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("URL öffnen: " + e.Message); }
    }

    public void Send(Plugin p, JsonObject msg) => p.Socket?.Send(msg.ToJsonString());

    public void SendToInspector(string context, JsonObject msg)
    {
        WsConnection? ws;
        lock (_lock) _inspectors.TryGetValue(context, out ws);
        ws?.Send(msg.ToJsonString());
    }

    public bool InspectorOpen(string context) { lock (_lock) return _inspectors.ContainsKey(context); }

    void BroadcastToInspectors(Plugin p, JsonObject msg)
    {
        List<(string ctx, WsConnection ws)> list;
        lock (_lock) list = _inspectors.Select(kv => (kv.Key, kv.Value)).ToList();
        foreach (var (ctx, ws) in list)
            if (PluginOfContext?.Invoke(ctx) == p) ws.Send(msg.ToJsonString());
    }

    public void Dispose()
    {
        foreach (var p in Plugins)
        {
            try { if (p.Process is { HasExited: false } pr) pr.Kill(entireProcessTree: true); }
            catch (Exception) { }
            p.Socket?.Dispose();
        }
    }
}
