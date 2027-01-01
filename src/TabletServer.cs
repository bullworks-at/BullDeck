using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>
/// Verbindung zu den Tablet-Apps über Bluetooth: eine JSON-Nachricht pro Zeile (UTF-8, \n).
///
/// App → BullDeck:
///   {"t":"hello","v":1,"id":"…","name":"…","w":1920,"h":1200,"via":"bt","cache":["hash",…]}
///   {"t":"key","pos":3,"down":true}            Taste gedrückt / losgelassen (pos ab 1, zeilenweise)
///   {"t":"need","hash":"…"}                    Bild fehlt im Speicher der App
///   {"t":"ping"}
///   {"t":"apps","list":[{"pkg":"…","name":"…"},…]}   startbare Apps (nach „hello“, für „Android-App starten“)
///   {"t":"appicon","pkg":"…","data":"&lt;PNG base64&gt;"}  Antwort auf „appicon“ (data leer = kein Symbol)
///   {"t":"battery","level":87,"charging":true}   Akkustand (beim Verbinden und bei jeder Änderung)
///   {"t":"launchFailed","pkg":"…"}              App nicht installiert / nicht startbar
/// BullDeck → App:
///   {"t":"deck","assigned":true,"name":"…","rows":3,"cols":5,"keyPx":180,"orientation":"landscape"}   Raster (bzw. assigned:false = nicht zugeordnet);
///                                       orientation: "landscape" | "portrait" | "" (= in der App eingestellt)
///   {"t":"standby","reason":"…"}               Verbindung bleibt, aber eine neuere Verbindung desselben Tablets ist aktiv
///   {"t":"key","pos":3,"hash":"…"}             Taste zeigt das Bild mit diesem Hash (aus dem Speicher der App)
///   {"t":"img","hash":"…","data":"&lt;JPEG base64&gt;"}
///   {"t":"pong"}
///   {"t":"launch","pkg":"…"}                    App auf dem Tablet starten
///   {"t":"appicon","pkg":"…"}                   Symbol einer App anfordern
///
/// Bluetooth: BullDeck bietet einen RFCOMM-Dienst mit <see cref="ServiceUuid"/> an; das Tablet muss mit dem PC gekoppelt sein.
/// (Die frühere USB-Verbindung über ADB ist entfernt.)
/// </summary>
public sealed class TabletServer : IDisposable
{
    public static readonly Guid ServiceUuid = new("b0dd0eca-7a3f-4c2e-9b5d-1e6f0a8b2c4d");
    const int Gap = 8;

    /// <summary>Tablet hat sich gemeldet / Verbindung geändert (für Zuordnung und Oberfläche).</summary>
    public Action? Changed;
    /// <summary>Deck-Kennung für ein Tablet (null = nicht zugeordnet). Liefert auch Name, Zeilen, Spalten.</summary>
    public Func<string, (string deckId, string name, int rows, int cols, string orientation)?>? DeckFor;
    /// <summary>Tablet hat sich gemeldet (Kennung, Name, Breite, Höhe) – zum Merken und automatischen Zuordnen.</summary>
    public Action<string, string, int, int>? Hello;
    /// <summary>Taste (Deck, Position, gedrückt).</summary>
    public Action<string, int, bool>? KeyEvent;
    /// <summary>Alle Tasten eines Decks neu schicken.</summary>
    public Action<string>? NeedDeck;
    /// <summary>
    /// Ist dieses Tablet zugelassen? (Kennung, Weg „bt“, Gegenstelle = Bluetooth-Adresse).
    /// Nicht zugelassene Tablets dürfen nichts auslösen, bis sie in der Oberfläche zugelassen werden.
    /// </summary>
    public Func<string, string, string, bool>? IsApproved;
    /// <summary>Höchstens so viele Tasten je Tablet-Deck (wie in der App).</summary>
    public const int MaxKeys = 400;
    /// <summary>Längste Zeile vom Tablet (App-Symbol als PNG in Base64, App-Liste); längere trennen die Verbindung.</summary>
    internal const int MaxLine = 4 * 1024 * 1024;
    /// <summary>Für diesen Lauf abgelehnte Tablets: werden sofort getrennt.</summary>
    readonly HashSet<string> _rejected = [];

    /// <summary>Vollbild-Anzeige am Tablet wurde dort geschlossen (Deck-Kennung).</summary>
    public Action<string>? FullscreenClosed;

    /// <summary>Diktat am Tablet: Zustand bzw. erkannter Text (Deck-Kennung, state, text, error).</summary>
    public Action<string, string, string, string>? Dictation;

    /// <summary>Aufnahme läuft und das Tablet meldet die erfassten Punkte (Deck-Kennung, Punkte 0…1).</summary>
    public Action<string, List<(double x, double y)>>? Recorded;

    /// <summary>Ein Tablet wurde einem Deck zugeordnet (Deck-Kennung, Zeit der am Tablet gespeicherten Konfiguration, 0 = keine).</summary>
    public Action<string, long>? Assigned;

    /// <summary>Tablet schickt seine gespeicherte Konfiguration (Deck-Kennung, Zeit, Daten).</summary>
    public Action<string, long, JsonObject>? ConfigReceived;

    /// <summary>Konfiguration am Tablet dieses Decks speichern (BullDeck → Tablet „cfg“).</summary>
    public bool SendConfig(string deckId, long time, JsonObject data)
    {
        if (ActiveFor(deckId) is not { } c) return false;
        c.Send(new JsonObject { ["t"] = "cfg", ["time"] = time, ["data"] = data });
        c.CfgTime = time;
        return true;
    }

    /// <summary>Gespeicherte Konfiguration vom Tablet dieses Decks anfordern (Antwort „cfg“).</summary>
    public void RequestConfig(string deckId) => ActiveFor(deckId)?.Send(new JsonObject { ["t"] = "cfgGet" });

    /// <summary>Akkustand des Tablets eines Decks hat sich geändert (Deck-Kennung).</summary>
    public Action<string>? BatteryChanged;

    /// <summary>Akkustand des Tablets dieses Decks (null = nicht verbunden; level -1 = unbekannt).</summary>
    public (int level, bool charging)? BatteryOf(string deckId) => ActiveFor(deckId) is { } c ? (c.Battery, c.Charging) : null;

    readonly string _baseDir;
    readonly int _deviceImageSize;
    readonly List<Conn> _conns = [];
    readonly CancellationTokenSource _stop = new();
    Socket? _bt;

    public TabletServer(string baseDir, int deviceImageSize)
    {
        _baseDir = baseDir;
        _deviceImageSize = deviceImageSize;
    }

    /// <summary>Status des Bluetooth-Dienstes für die Oberfläche (z. B. „Bluetooth bereit (Kanal 4)“).</summary>
    public string BtStatus { get; private set; } = "";

    public void Start()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = BluetoothLoop();
        }
    }

    /// <summary>
    /// Richtet den Bluetooth-Dienst ein und versucht es alle 10 s erneut, solange das nicht klappt
    /// (Bluetooth aus, Stick nicht angesteckt …). Fällt der Dienst später weg (Bluetooth ausgeschaltet), beginnt es von vorn.
    /// </summary>
    async Task BluetoothLoop()
    {
        string lastError = "";
        while (!_stop.IsCancellationRequested)
        {
#if WINDOWS10_0_19041_0_OR_GREATER
            // Windows-Bluetooth-Schnittstelle (WinRT): Windows trägt den Dienst selbst ins Dienstverzeichnis ein.
            // Die alte Winsock-Anmeldung (WSASetService) scheiterte mit Fehler 10022.
            try
            {
                using var rt = await BluetoothRt.Listen(ServiceUuid, "BullDeck", (stream, owner, peer) => StartConn(stream, "bt", owner, peer));
                lastError = "";
                BtStatus = "Bluetooth bereit";
                Log.Info($"Tablets: Bluetooth-Dienst bereit ({rt.Info})");
                await rt.WaitUntilGone(_stop.Token);
                if (_stop.IsCancellationRequested) return;
                BtStatus = "Bluetooth getrennt – wird neu eingerichtet";
                Log.Info("Tablets: Bluetooth ausgeschaltet oder Stick entfernt – richte neu ein");
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                BtStatus = "Bluetooth nicht verfügbar: " + e.Message;
                if (e.Message != lastError) Log.Info($"Tablets: kein Bluetooth ({e.Message}) – versuche es alle 10 s");
                lastError = e.Message;
            }
            try { await Task.Delay(10_000, _stop.Token); } catch (OperationCanceledException) { return; }
            continue;
#endif
#pragma warning disable CS0162 // nur ohne Windows-SDK (z. B. Bauen unter Linux) erreichbar
            try
            {
                var (s, info) = Bluetooth.Listen(ServiceUuid, "BullDeck");
                _bt = s; lastError = "";
                BtStatus = "Bluetooth bereit";
                Log.Info($"Tablets: Bluetooth-Dienst bereit ({info})");
                await AcceptBt(s);
                BtStatus = "Bluetooth getrennt – wird neu eingerichtet";
            }
            catch (Exception e)
            {
                BtStatus = "Bluetooth nicht verfügbar: " + e.Message;
                if (e.Message != lastError) Log.Info($"Tablets: kein Bluetooth ({e.Message}) – versuche es alle 10 s");
                lastError = e.Message;
            }
            try { _bt?.Dispose(); } catch { }
            _bt = null;
            Bluetooth.Unregister();
            try { await Task.Delay(10_000, _stop.Token); } catch (OperationCanceledException) { return; }
#pragma warning restore CS0162
        }
    }

    /// <summary>Nimmt Verbindungen an, bis der Dienst wegfällt (dann Rückkehr, <see cref="BluetoothLoop"/> richtet ihn neu ein).</summary>
    async Task AcceptBt(Socket s)
    {
        int errors = 0;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var c = await s.AcceptAsync(_stop.Token);
                errors = 0;
                StartConn(new NetworkStream(c, ownsSocket: true), "bt", c, c.RemoteEndPoint?.ToString() ?? "");
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                Log.Debug("Tablets (Bluetooth): " + e.Message);
                if (++errors >= 3) { Log.Info($"Tablets: Bluetooth-Dienst weggefallen ({e.Message})"); return; }
                await Task.Delay(1000);
            }
        }
    }

    void StartConn(Stream s, string via, IDisposable owner, string peer)
    {
        var c = new Conn(this, s, via, owner) { Peer = peer };
        lock (_conns) _conns.Add(c);
        new Thread(c.ReadLoop) { IsBackground = true, Name = "tablet-read" }.Start();
    }

    internal void Closed(Conn c)
    {
        lock (_conns) _conns.Remove(c);
        if (c.Id != null) Log.Info($"Tablet getrennt: {c.Name} ({c.Via})");
        Reassign();
        Changed?.Invoke();
    }

    /// <summary>Verbundene, zugelassene Tablets (eines je Kennung; die neueste Verbindung).</summary>
    public List<(string id, string name, string via, int w, int h, bool assigned)> Tablets()
    {
        lock (_conns)
            return _conns.Where(c => c.Id != null && c.Approved).GroupBy(c => c.Id!)
                .Select(g => g.Last())
                .Select(c => (c.Id!, c.Name, c.Via, c.W, c.H, c.DeckId != null)).ToList();
    }

    /// <summary>Verbundene Tablets, die auf die Freigabe warten (eines je Kennung).</summary>
    /// <summary>Zugelassene, verbundene Tablets ohne Deck hier, die eine gespeicherte Konfiguration mitbringen.</summary>
    public List<(string id, string name, long cfgTime)> UnassignedWithConfig()
    {
        lock (_conns)
            return _conns.Where(c => c.Id != null && c.Approved && c.Active && c.DeckId == null && c.CfgTime > 0).GroupBy(c => c.Id!)
                .Select(g => g.Last()).Select(c => (c.Id!, c.Name, c.CfgTime)).ToList();
    }

    /// <summary>Gespeicherte Konfiguration von einem (noch keinem Deck zugeordneten) Tablet holen, höchstens 20 s warten.</summary>
    public JsonObject? FetchConfig(string tabletId)
    {
        Conn? c;
        lock (_conns) c = _conns.LastOrDefault(x => x.Id == tabletId && x.Approved && x.Active);
        if (c == null) return null;
        var tcs = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.CfgWait = tcs;
        c.Send(new JsonObject { ["t"] = "cfgGet" });
        return tcs.Task.Wait(20000) ? tcs.Task.Result : null;
    }

    public List<(string id, string name, string via)> Pending()
    {
        lock (_conns)
            return _conns.Where(c => c.Id != null && !c.Approved).GroupBy(c => c.Id!)
                .Select(g => g.First()).Select(c => (c.Id!, c.Name, c.Via)).ToList();
    }

    /// <summary>Gegenstelle (Bluetooth-Adresse) einer wartenden Verbindung, zum Merken bei der Freigabe.</summary>
    public (string name, string via, string peer)? PendingInfo(string id)
    {
        lock (_conns)
            return _conns.FirstOrDefault(c => c.Id == id && !c.Approved) is { } c ? (c.Name, c.Via, c.Peer) : null;
    }

    /// <summary>Wartende Verbindungen dieses Tablets neu prüfen (nach der Freigabe in der Oberfläche).</summary>
    public void Recheck(string id)
    {
        List<Conn> waiting;
        lock (_conns) { _rejected.Remove(id); waiting = _conns.Where(c => c.Id == id && !c.Approved).ToList(); }
        foreach (var c in waiting) OnHello(c);
    }

    /// <summary>Tablet ablehnen (bis zum Neustart von BullDeck) bzw. Zulassung entfernen: Verbindungen trennen.</summary>
    public void Disconnect(string id, bool reject)
    {
        List<Conn> all;
        lock (_conns) { if (reject) _rejected.Add(id); all = _conns.Where(c => c.Id == id).ToList(); }
        foreach (var c in all) c.Close();
        Changed?.Invoke();
    }

    Conn? ActiveFor(string deckId)
    {
        lock (_conns) return _conns.FirstOrDefault(c => c.Active && c.DeckId == deckId);
    }

    /// <summary>Startbare Apps des Tablets dieses Decks (leer, wenn keines verbunden ist).</summary>
    public List<(string pkg, string name)> AppsOf(string deckId) => ActiveFor(deckId)?.Apps.ToList() ?? [];

    /// <summary>App auf dem Tablet dieses Decks starten.</summary>
    public bool Launch(string deckId, string pkg)
    {
        if (ActiveFor(deckId) is not { } c) return false;
        c.Send(new JsonObject { ["t"] = "launch", ["pkg"] = pkg });
        return true;
    }

    /// <summary>Symbol einer App vom Tablet holen (PNG, höchstens 5 s warten).</summary>
    public byte[]? AppIcon(string deckId, string pkg)
    {
        if (ActiveFor(deckId) is not { } c) return null;
        var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (c.IconWaits) c.IconWaits[pkg] = tcs;
        c.Send(new JsonObject { ["t"] = "appicon", ["pkg"] = pkg });
        return tcs.Task.Wait(5000) ? tcs.Task.Result : null;
    }

    /// <summary>Ist für dieses Deck ein Tablet aktiv verbunden?</summary>
    public bool IsConnected(string deckId)
    {
        lock (_conns) return _conns.Any(c => c.Active && c.DeckId == deckId);
    }

    /// <summary>Zuordnung neu bestimmen (nach Änderung der Decks oder Verbindungen) und Raster schicken.</summary>
    public void Reassign()
    {
        List<Conn> all;
        lock (_conns) all = _conns.Where(c => c.Id != null && c.Approved).ToList();
        var redraw = new HashSet<string>();
        foreach (var g in all.GroupBy(c => c.Id!))
        {
            var deck = DeckFor?.Invoke(g.Key);
            // Mehrere Verbindungen desselben Tablets (z. B. beim Neuverbinden): die neueste gilt
            var active = g.Last();
            foreach (var c in g)
            {
                bool isActive = c == active;
                var before = (c.DeckId, c.Rows, c.Cols, c.Active, c.Orientation);
                c.Active = isActive;
                c.DeckId = isActive ? deck?.deckId : null;
                c.Rows = deck?.rows ?? 0; c.Cols = deck?.cols ?? 0;
                c.Orientation = deck?.orientation ?? "";
                if (before == (c.DeckId, c.Rows, c.Cols, c.Active, c.Orientation) && c.Welcomed) continue;
                c.Welcomed = true;
                c.ResetImages();
                if (!isActive) c.Send(new JsonObject { ["t"] = "standby", ["reason"] = "Neuere Verbindung aktiv" });
                else if (deck is { } d)
                {
                    c.Send(new JsonObject { ["t"] = "deck", ["assigned"] = true, ["name"] = d.name, ["rows"] = d.rows, ["cols"] = d.cols, ["keyPx"] = c.KeyPx, ["orientation"] = d.orientation });
                    redraw.Add(d.deckId);
                    if (before.DeckId != d.deckId) { var (did, ct) = (d.deckId, c.CfgTime); Task.Run(() => Assigned?.Invoke(did, ct)); }
                }
                else c.Send(new JsonObject { ["t"] = "deck", ["assigned"] = false, ["name"] = c.Name });
            }
        }
        foreach (var id in redraw) NeedDeck?.Invoke(id);
    }

    /// <summary>Taste eines Tablet-Decks neu zeichnen (wird je Verbindung im Hintergrund gerendert).</summary>
    public void SetKey(string deckId, int pos, JsonObject? look)
    {
        List<Conn> targets;
        lock (_conns) targets = _conns.Where(c => c.Active && c.DeckId == deckId).ToList();
        if (targets.Count == 0) return;
        var copy = (JsonObject?)look?.DeepClone();
        foreach (var c in targets) c.QueueKey(pos, copy);
    }

    /// <summary>
    /// Anordnung der Tasten schicken: runde Tasten (erweiterter Game-Modus) oder null/leer = normales Raster.
    /// Kommt nach „deck“ und bei jedem Seitenwechsel.
    /// </summary>
    public void SetLayout(string deckId, JsonArray? pads)
    {
        List<Conn> targets;
        lock (_conns) targets = _conns.Where(c => c.Active && c.DeckId == deckId).ToList();
        foreach (var c in targets) c.Send(new JsonObject { ["t"] = "layout", ["pads"] = pads?.DeepClone() ?? new JsonArray() });
    }

    /// <summary>
    /// Diktat am Tablet starten/beenden (Spracherkennung am Tablet, Text kommt als „dictation“ zurück).
    /// deckId null = das erste verbundene Tablet. Rückgabe: Deck-Kennung des Tablets oder null (keins verbunden).
    /// </summary>
    public string? Dictate(string? deckId, string action, string lang)
    {
        Conn? c;
        lock (_conns) c = _conns.FirstOrDefault(x => x.Active && x.DeckId != null && (deckId == null || x.DeckId == deckId));
        if (c == null) return null;
        c.Send(new JsonObject { ["t"] = "dictate", ["action"] = action, ["lang"] = lang });
        return c.DeckId;
    }

    /// <summary>Kann das Tablet dieses Decks die Vollbild-Anzeige (deckId null = irgendein verbundenes Tablet)?</summary>
    public bool CanFullscreen(string? deckId)
    {
        lock (_conns) return _conns.Any(x => x.Active && x.DeckId != null && (deckId == null || x.DeckId == deckId) && x.CanFullscreen);
    }

    /// <summary>
    /// Vollbild-Anzeige am Tablet: action open | frame | text | close. Bilder werden gedrosselt (höchstens 2 je Sekunde)
    /// und verworfen, solange das vorige noch gesendet wird – die Tasten bleiben so flüssig.
    /// Rückgabe: Deck-Kennung des Tablets oder null (keins verbunden bzw. kann es nicht).
    /// </summary>
    public string? Fullscreen(string? deckId, string action, string title, string text, byte[]? jpeg)
    {
        Conn? c;
        lock (_conns) c = _conns.FirstOrDefault(x => x.Active && x.DeckId != null && (deckId == null || x.DeckId == deckId) && x.CanFullscreen);
        if (c == null) return null;
        var m = new JsonObject { ["t"] = "fs", ["action"] = action, ["title"] = title, ["text"] = text };
        if (action == "frame")
        {
            if (jpeg == null) return c.DeckId;
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref c.FsLastTicks) < 450 || Interlocked.CompareExchange(ref c.FsBusy, 1, 0) != 0) return c.DeckId;
            Interlocked.Exchange(ref c.FsLastTicks, now);
            m["data"] = Convert.ToBase64String(jpeg);
            var conn = c;
            Task.Run(() => { try { conn.Send(m); } finally { Interlocked.Exchange(ref conn.FsBusy, 0); } });
            return c.DeckId;
        }
        c.Send(m);
        return c.DeckId;
    }

    /// <summary>Kann das Tablet dieses Decks diktieren (deckId null = irgendein verbundenes Tablet)?</summary>
    public bool CanDictate(string? deckId)
    {
        lock (_conns) return _conns.Any(x => x.Active && x.DeckId != null && (deckId == null || x.DeckId == deckId) && x.CanDictate);
    }

    /// <summary>Aufnahme der Fingerpositionen am Tablet starten oder beenden.</summary>
    public bool Record(string deckId, bool on)
    {
        List<Conn> targets;
        lock (_conns) targets = _conns.Where(c => c.Active && c.DeckId == deckId).ToList();
        foreach (var c in targets) c.Send(new JsonObject { ["t"] = "record", ["on"] = on });
        return targets.Count > 0;
    }

    internal byte[] RenderJpeg(JsonObject? look, int size) =>
        Render.KeyJpeg(look, new DeviceConfig { ImageSize = size }, _baseDir, (float)size / _deviceImageSize);

    internal void OnHello(Conn c)
    {
        bool rejected;
        lock (_conns) rejected = _rejected.Contains(c.Id!);
        if (rejected) { c.Close(); return; }
        c.Approved = IsApproved?.Invoke(c.Id!, c.Via, c.Peer) ?? true;
        if (!c.Approved)
        {
            // Nicht zugelassen: nichts auslösen, die App zeigt „Freigabe nötig“, die Oberfläche fragt nach
            Log.Info($"Tablet wartet auf Freigabe: {c.Name} ({c.Via}{(c.Peer.Length > 0 ? ", " + c.Peer : "")})");
            c.Send(new JsonObject { ["t"] = "deck", ["assigned"] = false, ["pending"] = true, ["name"] = c.Name });
            Changed?.Invoke();
            return;
        }
        Log.Info($"Tablet verbunden: {c.Name} ({c.Via}, {c.W}×{c.H})");
        Hello?.Invoke(c.Id!, c.Name, c.W, c.H);
        Reassign();
        Changed?.Invoke();
    }

    internal void OnKey(Conn c, int pos, bool down)
    {
        if (c.Approved && c.Active && c.DeckId is { } d && pos >= 1 && pos <= c.Rows * c.Cols) KeyEvent?.Invoke(d, pos, down);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _bt?.Dispose(); } catch { }
        Bluetooth.Unregister();
        List<Conn> all;
        lock (_conns) all = _conns.ToList();
        foreach (var c in all) c.Close();
    }

    // ------------------------------------------------------------------ Eine Verbindung

    internal sealed class Conn(TabletServer server, Stream stream, string via, IDisposable owner)
    {
        public readonly string Via = via;
        public string? Id;
        /// <summary>Bluetooth-Adresse der Gegenstelle.</summary>
        public string Peer = "";
        /// <summary>In BullDeck zugelassen? Sonst wird außer „hello“ und „ping“ nichts angenommen.</summary>
        public volatile bool Approved;
        public string Name = "Tablet";
        public int W = 1280, H = 800;
        public string? DeckId;
        public int Rows, Cols;
        public string Orientation = "";
        public bool Active, Welcomed;
        public volatile List<(string pkg, string name)> Apps = [];
        public volatile int Battery = -1;
        /// <summary>Tablet kann diktieren (Spracherkennung und Mikrofon vorhanden; ältere Apps melden nichts = nein).</summary>
        public bool CanDictate;
        /// <summary>Tablet kann die Vollbild-Anzeige für Plugins (z. B. Kamerabild).</summary>
        public bool CanFullscreen;
        /// <summary>Zeit der am Tablet gespeicherten Konfiguration (Unix-ms, 0 = keine).</summary>
        public long CfgTime;
        /// <summary>Wartet jemand auf die Konfiguration (FetchConfig)?</summary>
        public TaskCompletionSource<JsonObject?>? CfgWait;
        /// <summary>Vollbild: zuletzt geschicktes Bild (zum Drosseln) und ob gerade eines unterwegs ist.</summary>
        public long FsLastTicks; public int FsBusy;
        public volatile bool Charging;
        public readonly Dictionary<string, TaskCompletionSource<byte[]?>> IconWaits = new();
        readonly object _writeLock = new();
        readonly HashSet<string> _cache = [];                      // Bilder, die die App schon hat
        readonly Dictionary<string, byte[]> _sent = new();          // zuletzt geschickte Bilder (für „need“)
        readonly Dictionary<int, JsonObject?> _pending = new();
        readonly AutoResetEvent _signal = new(false);
        Thread? _writer;
        volatile bool _closed;

        public int KeyPx
        {
            get
            {
                if (Rows < 1 || Cols < 1) return 0;
                int kw = (W - Gap * (Cols + 1)) / Cols, kh = (H - Gap * (Rows + 1)) / Rows;
                return Math.Clamp(Math.Min(kw, kh), 32, 400);
            }
        }

        public void ReadLoop()
        {
            try
            {
                var r = new LineReader(stream, MaxLine);
                string? line;
                while (!_closed && (line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    JsonObject m;
                    try { m = JsonNode.Parse(line)!.AsObject(); } catch { continue; }
                    Handle(m);
                }
            }
            catch (LineTooLongException) { Log.Warn($"Tablet {Name} ({Via}): Nachricht zu lang – Verbindung getrennt"); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
            catch (Exception e) { Log.Error("Tablet: " + e.Message); }
            finally { Close(); }
        }

        void Handle(JsonObject m)
        {
            var t = (string?)m["t"];
            // Vor der Anmeldung bzw. Freigabe nur „hello“ und „ping“
            if (!Approved && t is not ("hello" or "ping")) return;
            switch (t)
            {
                case "hello":
                    if (Id != null) return;     // nur einmal je Verbindung
                    Id = ((string?)m["id"] ?? "").Trim();
                    if (Id.Length == 0 || Id.Length > 100) { Close(); return; }
                    Name = ((string?)m["name"] ?? "Tablet").Trim();
                    if (Name.Length > 60) Name = Name[..60];
                    CanDictate = (bool?)m["dictation"] == true;
                    CanFullscreen = (bool?)m["fullscreen"] == true;
                    CfgTime = Math.Max(0, (long?)m["cfgTime"] ?? 0);
                    W = Math.Clamp((int?)m["w"] ?? 1280, 200, 10000);
                    H = Math.Clamp((int?)m["h"] ?? 800, 200, 10000);
                    if (m["cache"] is JsonArray ca)
                        lock (_writeLock) foreach (var h in ca.Take(2000)) if ((string?)h is { } hs) _cache.Add(hs);
                    server.OnHello(this);
                    break;
                case "key":
                    if ((int?)m["pos"] is int pos) server.OnKey(this, pos, (bool?)m["down"] ?? true);
                    break;
                case "need":
                    if ((string?)m["hash"] is { } hash)
                    {
                        byte[]? data;
                        lock (_writeLock) _sent.TryGetValue(hash, out data);
                        if (data != null) Send(new JsonObject { ["t"] = "img", ["hash"] = hash, ["data"] = Convert.ToBase64String(data) });
                        lock (_writeLock) _cache.Remove(hash);
                    }
                    break;
                case "ping":
                    Send(new JsonObject { ["t"] = "pong" });
                    break;
                case "apps":
                    if (m["list"] is JsonArray list)
                        Apps = list.OfType<JsonObject>().Take(1000)
                            .Select(a => ((string?)a["pkg"] ?? "", ((string?)a["name"] ?? "").Trim()))
                            .Where(a => a.Item1.Length is > 0 and < 200).ToList();
                    server.Changed?.Invoke();   // Oberfläche: App-Liste aktualisieren
                    break;
                case "appicon":
                {
                    var pkg = (string?)m["pkg"] ?? "";
                    byte[]? png = null;
                    try { if ((string?)m["data"] is { Length: > 0 } d) png = Convert.FromBase64String(d); } catch { }
                    TaskCompletionSource<byte[]?>? w;
                    lock (IconWaits) { IconWaits.Remove(pkg, out w); }
                    w?.TrySetResult(png);
                    break;
                }
                case "battery":
                    Battery = Math.Clamp((int?)m["level"] ?? -1, -1, 100);
                    Charging = (bool?)m["charging"] ?? false;
                    if (Active && DeckId is { } bd) server.BatteryChanged?.Invoke(bd);
                    break;
                case "cfg":
                    // Gespeicherte Konfiguration vom Tablet (Antwort auf „cfgGet“)
                    if (CfgWait is { } cw && (long?)m["time"] is long wtime && m["data"] is JsonObject wdata)
                    {
                        CfgWait = null;
                        cw.TrySetResult(new JsonObject { ["time"] = wtime, ["data"] = wdata.DeepClone() });
                        break;
                    }
                    if (Active && DeckId is { } cd && (long?)m["time"] is long ctime && ctime > 0 && m["data"] is JsonObject cdata)
                    {
                        CfgTime = ctime;
                        var copy = (JsonObject)cdata.DeepClone();
                        Task.Run(() => server.ConfigReceived?.Invoke(cd, ctime, copy));
                    }
                    break;
                case "fsClosed":
                    // Vollbild-Anzeige am Tablet geschlossen (Tippen, Zurück)
                    if (Active && DeckId is { } fd) server.FullscreenClosed?.Invoke(fd);
                    break;
                case "dictation":
                    // Diktat: Zustand (listening, partial, final, stopped, error) und Text, höchstens 4000 Zeichen
                    if (Active && DeckId is { } dd)
                    {
                        var state = (string?)m["state"] ?? "";
                        if (state is not ("listening" or "partial" or "final" or "stopped" or "error")) break;
                        var text = ((string?)m["text"] ?? "");
                        if (text.Length > 4000) text = text[..4000];
                        var err = ((string?)m["error"] ?? "");
                        if (err.Length > 200) err = err[..200];
                        server.Dictation?.Invoke(dd, state, text, err);
                    }
                    break;
                case "recorded":
                    // Aufnahme: Liste der Punkte (0…1), höchstens 400
                    if (Active && DeckId is { } rd && m["points"] is JsonArray pts)
                    {
                        var rec = new List<(double, double)>();
                        foreach (var p in pts.OfType<JsonObject>().Take(TabletServer.MaxKeys))
                            if ((double?)p["x"] is double px && (double?)p["y"] is double py && double.IsFinite(px) && double.IsFinite(py))
                                rec.Add((Math.Clamp(px, 0, 1), Math.Clamp(py, 0, 1)));
                        server.Recorded?.Invoke(rd, rec);
                    }
                    break;
                case "launchFailed":
                    Log.Warn($"Tablet {Name}: App {(string?)m["pkg"]} ist nicht installiert oder lässt sich nicht starten");
                    break;
            }
        }

        public void ResetImages()
        {
            lock (_writeLock) { _pending.Clear(); }
        }

        public void QueueKey(int pos, JsonObject? look)
        {
            lock (_writeLock)
            {
                _pending[pos] = look;
                if (_writer == null) { _writer = new Thread(WriteLoop) { IsBackground = true, Name = "tablet-write" }; _writer.Start(); }
            }
            _signal.Set();
        }

        void WriteLoop()
        {
            while (!_closed)
            {
                _signal.WaitOne(1000);
                while (!_closed)
                {
                    int pos; JsonObject? look; int px;
                    lock (_writeLock)
                    {
                        if (_pending.Count == 0) break;
                        pos = _pending.Keys.Min();
                        look = _pending[pos];
                        _pending.Remove(pos);
                        px = KeyPx;
                    }
                    if (px == 0) continue;
                    byte[] jpg;
                    try { jpg = server.RenderJpeg(look, px); }
                    catch (Exception e) { Log.Debug("Tablet-Bild: " + e.Message); continue; }
                    var hash = Convert.ToHexString(SHA1.HashData(jpg))[..20].ToLowerInvariant();
                    bool known;
                    lock (_writeLock)
                    {
                        known = _cache.Contains(hash);
                        _sent[hash] = jpg;
                        if (_sent.Count > 600) foreach (var k in _sent.Keys.Take(200).ToList()) _sent.Remove(k);
                        _cache.Add(hash);
                    }
                    if (!known) Send(new JsonObject { ["t"] = "img", ["hash"] = hash, ["data"] = Convert.ToBase64String(jpg) });
                    Send(new JsonObject { ["t"] = "key", ["pos"] = pos, ["hash"] = hash });
                }
            }
        }

        public void Send(JsonObject m)
        {
            if (_closed) return;
            var bytes = Encoding.UTF8.GetBytes(m.ToJsonString() + "\n");
            try { lock (stream) { stream.Write(bytes); stream.Flush(); } }
            catch (Exception) { Close(); }
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _signal.Set();
            try { stream.Dispose(); } catch { }
            try { owner.Dispose(); } catch { }
            server.Closed(this);
        }
    }
}

/// <summary>Bluetooth-RFCOMM-Dienst (Windows Sockets, AF_BTH) samt Eintrag im Dienstverzeichnis (SDP).</summary>
static class Bluetooth
{
    const int AF_BTH = 32, BTHPROTO_RFCOMM = 3, NS_BTH = 16;
    static IntPtr _registered;    // WSAQUERYSET für die Abmeldung
    static readonly List<IntPtr> _allocs = [];

    /// <summary>RFCOMM-Endpunkt (SOCKADDR_BTH, 30 Byte).</summary>
    sealed class BthEndPoint(ulong address, Guid service, uint port) : EndPoint
    {
        public readonly ulong Address = address;
        public readonly Guid Service = service;
        public readonly uint ChannelPort = port;
        public override AddressFamily AddressFamily => (AddressFamily)AF_BTH;

        public override SocketAddress Serialize()
        {
            var sa = new SocketAddress((AddressFamily)AF_BTH, 30);
            var a = BitConverter.GetBytes(Address);
            for (int i = 0; i < 8; i++) sa[2 + i] = a[i];
            var g = Service.ToByteArray();
            for (int i = 0; i < 16; i++) sa[10 + i] = g[i];
            var p = BitConverter.GetBytes(ChannelPort);
            for (int i = 0; i < 4; i++) sa[26 + i] = p[i];
            return sa;
        }

        public override EndPoint Create(SocketAddress sa)
        {
            var a = new byte[8]; for (int i = 0; i < 8; i++) a[i] = sa[2 + i];
            var g = new byte[16]; for (int i = 0; i < 16; i++) g[i] = sa[10 + i];
            var p = new byte[4]; for (int i = 0; i < 4; i++) p[i] = sa[26 + i];
            return new BthEndPoint(BitConverter.ToUInt64(a), new Guid(g), BitConverter.ToUInt32(p));
        }
    }

    [DllImport("ws2_32.dll", SetLastError = true)]
    static extern int getsockname(IntPtr s, byte[] name, ref int namelen);

    /// <summary>Öffnet einen RFCOMM-Dienst auf einem freien Kanal und trägt ihn ins Dienstverzeichnis ein.</summary>
    public static (Socket socket, string info) Listen(Guid service, string name)
    {
        var s = new Socket((AddressFamily)AF_BTH, SocketType.Stream, (ProtocolType)BTHPROTO_RFCOMM);
        try
        {
            // Nur gekoppelte, authentifizierte und verschlüsselte Verbindungen (SO_BTH_AUTHENTICATE, SO_BTH_ENCRYPT)
            s.SetSocketOption((SocketOptionLevel)3 /* SOL_RFCOMM */, (SocketOptionName)unchecked((int)0x80000001), true);
            s.SetSocketOption((SocketOptionLevel)3, (SocketOptionName)0x00000002, true);
            s.Bind(new BthEndPoint(0, Guid.Empty, 0xFFFFFFFF /* BT_PORT_ANY */));
            s.Listen(4);
            // Vergebenen Kanal und Funkadresse direkt bei Windows abfragen: .NET liefert hier u. U. noch den
            // Platzhalter „beliebiger Kanal“, den WSASetService mit Fehler 10022 ablehnt.
            var sa = new byte[30]; int len = sa.Length;
            if (getsockname(s.Handle, sa, ref len) != 0)
                throw new InvalidOperationException($"Kanal nicht ermittelbar (Fehler {Marshal.GetLastWin32Error()})");
            var addr = BitConverter.ToUInt64(sa, 2);
            var port = BitConverter.ToUInt32(sa, 26);
            var info = $"Kanal {port}, Adresse {addr:X12}";
            Register(service, name, sa, info);
            return (s, info);
        }
        catch { s.Dispose(); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WSAQUERYSETW
    {
        public int dwSize; public IntPtr lpszServiceInstanceName, lpServiceClassId, lpVersion, lpszComment;
        public int dwNameSpace; public IntPtr lpNSProviderId, lpszContext; public int dwNumberOfProtocols;
        public IntPtr lpafpProtocols, lpszQueryString; public int dwNumberOfCsAddrs; public IntPtr lpcsaBuffer;
        public int dwOutputFlags; public IntPtr lpBlob;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct CSADDR_INFO { public IntPtr localAddr; public int localLen; public IntPtr remoteAddr; public int remoteLen; public int iSocketType, iProtocol; }

    [DllImport("ws2_32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int WSASetServiceW(IntPtr qs, int op, int flags);

    static IntPtr Alloc(int size) { var p = Marshal.AllocHGlobal(size); _allocs.Add(p); return p; }

    static void Register(Guid service, string name, byte[] sa, string info)
    {
        var addr = Alloc(30);
        for (int i = 0; i < 30; i++) Marshal.WriteByte(addr, i, sa[i]);
        var csa = Alloc(Marshal.SizeOf<CSADDR_INFO>());
        // Wie im Microsoft-Beispiel (bthcxn): auch RemoteAddr setzen – ohne lehnt WSASetService mit Fehler 10022 ab.
        Marshal.StructureToPtr(new CSADDR_INFO { localAddr = addr, localLen = 30, remoteAddr = addr, remoteLen = 30,
            iSocketType = 1 /* SOCK_STREAM */, iProtocol = BTHPROTO_RFCOMM }, csa, false);
        var guid = Alloc(16);
        Marshal.Copy(service.ToByteArray(), 0, guid, 16);
        var nm = Marshal.StringToHGlobalUni(name); _allocs.Add(nm);
        var qs = new WSAQUERYSETW
        {
            dwSize = Marshal.SizeOf<WSAQUERYSETW>(), lpszServiceInstanceName = nm, lpServiceClassId = guid, lpszComment = nm,
            dwNameSpace = NS_BTH, dwNumberOfCsAddrs = 1, lpcsaBuffer = csa,
        };
        var q = Alloc(qs.dwSize);
        Marshal.StructureToPtr(qs, q, false);
        if (WSASetServiceW(q, 0 /* RNRSERVICE_REGISTER */, 0) != 0)
            throw new InvalidOperationException($"Bluetooth-Dienst nicht eintragbar (Fehler {Marshal.GetLastWin32Error()}, {info})");
        _registered = q;
    }

    public static void Unregister()
    {
        if (_registered != IntPtr.Zero) { try { WSASetServiceW(_registered, 2 /* RNRSERVICE_DELETE */, 0); } catch { } _registered = IntPtr.Zero; }
        foreach (var p in _allocs) Marshal.FreeHGlobal(p);
        _allocs.Clear();
    }
}

#if WINDOWS10_0_19041_0_OR_GREATER
/// <summary>
/// Bluetooth-RFCOMM-Dienst über die Windows-Schnittstelle <c>RfcommServiceProvider</c>: Windows trägt den Dienst
/// (UUID + Name) ins Dienstverzeichnis (SDP) ein, damit die App ihn per UUID findet.
/// </summary>
sealed class BluetoothRt : IDisposable
{
    readonly Windows.Devices.Bluetooth.Rfcomm.RfcommServiceProvider _provider;
    readonly Windows.Networking.Sockets.StreamSocketListener _listener;
    readonly Windows.Devices.Radios.Radio? _radio;
    public string Info { get; }

    BluetoothRt(Windows.Devices.Bluetooth.Rfcomm.RfcommServiceProvider p, Windows.Networking.Sockets.StreamSocketListener l,
        Windows.Devices.Radios.Radio? radio, string info)
    { _provider = p; _listener = l; _radio = radio; Info = info; }

    public static async Task<BluetoothRt> Listen(Guid service, string name, Action<Stream, IDisposable, string> onConnection)
    {
        var adapter = await Windows.Devices.Bluetooth.BluetoothAdapter.GetDefaultAsync()
            ?? throw new InvalidOperationException("kein Bluetooth-Adapter gefunden");
        var radio = await adapter.GetRadioAsync();
        if (radio != null && radio.State != Windows.Devices.Radios.RadioState.On)
            throw new InvalidOperationException("Bluetooth ist ausgeschaltet");
        var provider = await Windows.Devices.Bluetooth.Rfcomm.RfcommServiceProvider.CreateAsync(
            Windows.Devices.Bluetooth.Rfcomm.RfcommServiceId.FromUuid(service));
        var listener = new Windows.Networking.Sockets.StreamSocketListener();
        listener.ConnectionReceived += (_, e) =>
        {
            var sock = e.Socket;
            string peer = "";
            try { peer = sock.Information.RemoteAddress?.RawName ?? ""; } catch { }
            try { onConnection(new DuplexStream(sock.InputStream.AsStreamForRead(0), sock.OutputStream.AsStreamForWrite(0), sock), sock, peer); }
            catch (Exception ex) { Log.Debug("Tablets (Bluetooth): " + ex.Message); sock.Dispose(); }
        };
        await listener.BindServiceNameAsync(provider.ServiceId.AsString(),
            // Nur gekoppelte Geräte mit Authentifizierung und Verschlüsselung
            Windows.Networking.Sockets.SocketProtectionLevel.BluetoothEncryptionWithAuthentication);
        // Dienstname im SDP-Eintrag (Attribut 0x100, Text)
        var bytes = Encoding.UTF8.GetBytes(name);
        var w = new Windows.Storage.Streams.DataWriter();
        w.WriteByte(0x25); w.WriteByte((byte)bytes.Length); w.WriteBytes(bytes);
        provider.SdpRawAttributes.Add(0x100, w.DetachBuffer());
        provider.StartAdvertising(listener, true);
        return new BluetoothRt(provider, listener, radio, $"Adresse {adapter.BluetoothAddress:X12}");
    }

    /// <summary>Wartet, bis Bluetooth ausgeschaltet wird (bzw. bis zum Beenden).</summary>
    public async Task WaitUntilGone(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(5000, stop).ContinueWith(_ => { });
            if (_radio != null && _radio.State != Windows.Devices.Radios.RadioState.On) return;
        }
    }

    public void Dispose()
    {
        try { _provider.StopAdvertising(); } catch { }
        try { _listener.Dispose(); } catch { }
    }

    /// <summary>Lesen und Schreiben einer WinRT-Verbindung als ein <see cref="Stream"/> (für <c>TabletServer.Conn</c>).</summary>
    sealed class DuplexStream(Stream input, Stream output, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => input.ReadAsync(buffer, offset, count, ct);
        public override void Write(byte[] buffer, int offset, int count) { output.Write(buffer, offset, count); output.Flush(); }
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        { await output.WriteAsync(buffer.AsMemory(offset, count), ct); await output.FlushAsync(ct); }
        public override void Flush() => output.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { try { input.Dispose(); } catch { } try { output.Dispose(); } catch { } try { owner.Dispose(); } catch { } }
            base.Dispose(disposing);
        }
    }
}
#endif

sealed class LineTooLongException() : IOException("Zeile zu lang");

/// <summary>
/// Liest Zeilen (UTF-8, Ende \n) mit Längengrenze: belegt höchstens <c>max</c> Byte und wirft
/// <see cref="LineTooLongException"/>, sobald eine Zeile länger wird – ohne sie ganz zu lesen.
/// </summary>
sealed class LineReader(Stream stream, int max)
{
    readonly byte[] _in = new byte[64 * 1024];
    int _pos, _len;
    byte[] _line = new byte[8 * 1024];

    public string? ReadLine()
    {
        int n = 0;
        while (true)
        {
            if (_pos == _len)
            {
                _len = stream.Read(_in, 0, _in.Length); _pos = 0;
                if (_len <= 0) { _len = 0; return n == 0 ? null : Done(n); }
            }
            int nl = Array.IndexOf(_in, (byte)'\n', _pos, _len - _pos);
            int take = (nl < 0 ? _len : nl) - _pos;
            if (n + take > max) throw new LineTooLongException();
            if (n + take > _line.Length) Array.Resize(ref _line, Math.Min(max, Math.Max(_line.Length * 2, n + take)));
            Buffer.BlockCopy(_in, _pos, _line, n, take);
            n += take; _pos += take;
            if (nl >= 0) { _pos++; if (n > 0 && _line[n - 1] == '\r') n--; return Done(n); }
        }
    }

    string Done(int n)
    {
        var s = Encoding.UTF8.GetString(_line, 0, n);
        if (_line.Length > 64 * 1024) _line = new byte[8 * 1024];
        return s;
    }
}
