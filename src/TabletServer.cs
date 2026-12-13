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
/// Verbindung zu den Tablet-Apps. Protokoll für USB und Bluetooth gleich: eine JSON-Nachricht pro Zeile (UTF-8, \n).
///
/// App → BullDeck:
///   {"t":"hello","v":1,"id":"…","name":"…","w":1920,"h":1200,"via":"usb"|"bt","cache":["hash",…]}
///   {"t":"key","pos":3,"down":true}            Taste gedrückt / losgelassen (pos ab 1, zeilenweise)
///   {"t":"need","hash":"…"}                    Bild fehlt im Speicher der App
///   {"t":"ping"}
/// BullDeck → App:
///   {"t":"deck","assigned":true,"name":"…","rows":3,"cols":5,"keyPx":180}   Raster (bzw. assigned:false = nicht zugeordnet)
///   {"t":"standby","reason":"…"}               Verbindung bleibt, aber eine andere (USB) ist aktiv
///   {"t":"key","pos":3,"hash":"…"}             Taste zeigt das Bild mit diesem Hash (aus dem Speicher der App)
///   {"t":"img","hash":"…","data":"&lt;JPEG base64&gt;"}
///   {"t":"pong"}
///
/// USB: BullDeck richtet mit ADB „adb reverse tcp:28197 tcp:28197“ ein; die App verbindet sich mit 127.0.0.1:28197.
/// Bluetooth: BullDeck bietet einen RFCOMM-Dienst mit <see cref="ServiceUuid"/> an; das Tablet muss mit dem PC gekoppelt sein.
/// Ist ein Tablet über USB und Bluetooth verbunden, gilt USB; Bluetooth bleibt in Bereitschaft.
/// </summary>
public sealed class TabletServer : IDisposable
{
    public const int Port = 28197;
    public static readonly Guid ServiceUuid = new("b0dd0eca-7a3f-4c2e-9b5d-1e6f0a8b2c4d");
    const int Gap = 8;

    /// <summary>Tablet hat sich gemeldet / Verbindung geändert (für Zuordnung und Oberfläche).</summary>
    public Action? Changed;
    /// <summary>Deck-Kennung für ein Tablet (null = nicht zugeordnet). Liefert auch Name, Zeilen, Spalten.</summary>
    public Func<string, (string deckId, string name, int rows, int cols)?>? DeckFor;
    /// <summary>Tablet hat sich gemeldet (Kennung, Name, Breite, Höhe) – zum Merken und automatischen Zuordnen.</summary>
    public Action<string, string, int, int>? Hello;
    /// <summary>Taste (Deck, Position, gedrückt).</summary>
    public Action<string, int, bool>? KeyEvent;
    /// <summary>Alle Tasten eines Decks neu schicken.</summary>
    public Action<string>? NeedDeck;

    readonly string _baseDir;
    readonly int _deviceImageSize;
    readonly List<Conn> _conns = [];
    readonly CancellationTokenSource _stop = new();
    TcpListener? _tcp;
    Socket? _bt;
    readonly AdbBridge _adb;

    public TabletServer(string baseDir, int deviceImageSize, string appDir)
    {
        _baseDir = baseDir;
        _deviceImageSize = deviceImageSize;
        _adb = new AdbBridge(appDir, Port);
    }

    /// <summary>Status von ADB für die Oberfläche (z. B. „Tablet: USB-Debugging bestätigen“).</summary>
    public string AdbStatus => _adb.Status;

    public void Start()
    {
        try
        {
            _tcp = new TcpListener(IPAddress.Loopback, Port);
            _tcp.Start();
            _ = AcceptTcp(_tcp);
            Log.Info($"Tablets: warte auf Verbindungen (USB über ADB, Port {Port})");
        }
        catch (Exception e) { Log.Warn($"Tablets: Port {Port} nicht verfügbar ({e.Message})"); }
        _adb.Start(_stop.Token);
        if (OperatingSystem.IsWindows())
        {
            try { _bt = Bluetooth.Listen(ServiceUuid, "BullDeck"); _ = AcceptBt(_bt); Log.Info("Tablets: Bluetooth-Dienst bereit"); }
            catch (Exception e) { Log.Info($"Tablets: kein Bluetooth ({e.Message})"); }
        }
    }

    async Task AcceptTcp(TcpListener l)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var c = await l.AcceptTcpClientAsync(_stop.Token);
                // USB-Verbindungen kommen über den ADB-Dienst des eigenen Benutzers – andere Benutzer ablehnen
                if (!LocalPeer.IsOwnUser(c, "Tablets")) { c.Close(); continue; }
                c.NoDelay = true;
                StartConn(c.GetStream(), "usb", c);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Log.Debug("Tablets: " + e.Message); await Task.Delay(500); }
        }
    }

    async Task AcceptBt(Socket s)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var c = await s.AcceptAsync(_stop.Token);
                StartConn(new NetworkStream(c, ownsSocket: true), "bt", c);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Log.Debug("Tablets (Bluetooth): " + e.Message); await Task.Delay(1000); }
        }
    }

    void StartConn(Stream s, string via, IDisposable owner)
    {
        var c = new Conn(this, s, via, owner);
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

    /// <summary>Verbundene Tablets (eines je Kennung; USB vor Bluetooth).</summary>
    public List<(string id, string name, string via, int w, int h, bool assigned)> Tablets()
    {
        lock (_conns)
            return _conns.Where(c => c.Id != null).GroupBy(c => c.Id!)
                .Select(g => g.OrderBy(c => c.Via == "usb" ? 0 : 1).First())
                .Select(c => (c.Id!, c.Name, c.Via, c.W, c.H, c.DeckId != null)).ToList();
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
        lock (_conns) all = _conns.Where(c => c.Id != null).ToList();
        var redraw = new HashSet<string>();
        foreach (var g in all.GroupBy(c => c.Id!))
        {
            var deck = DeckFor?.Invoke(g.Key);
            var active = g.OrderBy(c => c.Via == "usb" ? 0 : 1).First();
            foreach (var c in g)
            {
                bool isActive = c == active;
                var before = (c.DeckId, c.Rows, c.Cols, c.Active);
                c.Active = isActive;
                c.DeckId = isActive ? deck?.deckId : null;
                c.Rows = deck?.rows ?? 0; c.Cols = deck?.cols ?? 0;
                if (before == (c.DeckId, c.Rows, c.Cols, c.Active) && c.Welcomed) continue;
                c.Welcomed = true;
                c.ResetImages();
                if (!isActive) c.Send(new JsonObject { ["t"] = "standby", ["reason"] = "Über USB verbunden" });
                else if (deck is { } d)
                {
                    c.Send(new JsonObject { ["t"] = "deck", ["assigned"] = true, ["name"] = d.name, ["rows"] = d.rows, ["cols"] = d.cols, ["keyPx"] = c.KeyPx });
                    redraw.Add(d.deckId);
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

    internal byte[] RenderJpeg(JsonObject? look, int size) =>
        Render.KeyJpeg(look, new DeviceConfig { ImageSize = size }, _baseDir, (float)size / _deviceImageSize);

    internal void OnHello(Conn c)
    {
        Log.Info($"Tablet verbunden: {c.Name} ({c.Via}, {c.W}×{c.H})");
        Hello?.Invoke(c.Id!, c.Name, c.W, c.H);
        Reassign();
        Changed?.Invoke();
    }

    internal void OnKey(Conn c, int pos, bool down)
    {
        if (c.Active && c.DeckId is { } d && pos >= 1 && pos <= c.Rows * c.Cols) KeyEvent?.Invoke(d, pos, down);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _tcp?.Stop(); } catch { }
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
        public string Name = "Tablet";
        public int W = 1280, H = 800;
        public string? DeckId;
        public int Rows, Cols;
        public bool Active, Welcomed;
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
                using var r = new StreamReader(stream, new UTF8Encoding(false));
                string? line;
                while (!_closed && (line = r.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    if (line.Length > 1_000_000) break;
                    JsonObject m;
                    try { m = JsonNode.Parse(line)!.AsObject(); } catch { continue; }
                    Handle(m);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
            catch (Exception e) { Log.Error("Tablet: " + e.Message); }
            finally { Close(); }
        }

        void Handle(JsonObject m)
        {
            switch ((string?)m["t"])
            {
                case "hello":
                    Id = ((string?)m["id"] ?? "").Trim();
                    if (Id.Length == 0 || Id.Length > 100) { Close(); return; }
                    Name = ((string?)m["name"] ?? "Tablet").Trim();
                    if (Name.Length > 60) Name = Name[..60];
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

/// <summary>
/// ADB für Tablets am USB-Kabel: sucht alle paar Sekunden nach angeschlossenen Geräten und richtet
/// „adb reverse“ ein, damit die App über 127.0.0.1 mit BullDeck spricht.
/// ADB wird zuerst neben BullDeck gesucht (adb\adb.exe), dann im Android SDK und im PATH.
/// </summary>
sealed class AdbBridge(string appDir, int port)
{
    readonly HashSet<string> _done = [];
    string? _adb;
    public string Status { get; private set; } = "";

    public void Start(CancellationToken stop)
    {
        _adb = Find();
        if (_adb == null) { Status = "ADB nicht gefunden – Tablets nur über Bluetooth"; Log.Info("Tablets: " + Status); return; }
        Log.Info($"Tablets: ADB gefunden ({_adb})");
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { Poll(); } catch (Exception e) { Log.Debug("ADB: " + e.Message); }
                try { await Task.Delay(4000, stop); } catch (OperationCanceledException) { return; }
            }
        });
    }

    string? Find()
    {
        var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        var candidates = new List<string> { Path.Combine(appDir, "adb", exe) };
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (local != null) candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", exe));
        if (Environment.GetEnvironmentVariable("ANDROID_HOME") is { } ah) candidates.Add(Path.Combine(ah, "platform-tools", exe));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0) candidates.Add(Path.Combine(dir.Trim(), exe));
        return candidates.FirstOrDefault(File.Exists);
    }

    void Poll()
    {
        var (ok, output) = Run("devices");
        if (!ok) return;
        var present = new HashSet<string>();
        var states = new List<string>();
        foreach (var line in output.Split('\n').Skip(1))
        {
            var p = line.Trim().Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) continue;
            present.Add(p[0]);
            if (p[1] == "unauthorized") states.Add("Tablet am USB: bitte am Tablet „USB-Debugging zulassen“ bestätigen");
            else if (p[1] == "device" && !_done.Contains(p[0]))
            {
                var (rok, rout) = Run($"-s {p[0]} reverse tcp:{port} tcp:{port}");
                if (rok) { _done.Add(p[0]); Log.Info($"Tablets: USB-Verbindung für {p[0]} eingerichtet"); }
                else Log.Debug($"ADB reverse {p[0]}: {rout.Trim()}");
            }
        }
        _done.IntersectWith(present);
        Status = states.FirstOrDefault() ?? "";
    }

    (bool ok, string output) Run(string args)
    {
        var psi = new ProcessStartInfo(_adb!, args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return (false, ""); }
        return (p.ExitCode == 0, o.Result + e.Result);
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

    public static Socket Listen(Guid service, string name)
    {
        var s = new Socket((AddressFamily)AF_BTH, SocketType.Stream, (ProtocolType)BTHPROTO_RFCOMM);
        try
        {
            s.Bind(new BthEndPoint(0, Guid.Empty, 0xFFFFFFFF /* BT_PORT_ANY */));
            s.Listen(4);
            var local = (BthEndPoint)s.LocalEndPoint!;
            Register(service, name, local);
            return s;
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

    static void Register(Guid service, string name, BthEndPoint local)
    {
        var sa = local.Serialize();
        var addr = Alloc(30);
        for (int i = 0; i < 30; i++) Marshal.WriteByte(addr, i, sa[i]);
        var csa = Alloc(Marshal.SizeOf<CSADDR_INFO>());
        Marshal.StructureToPtr(new CSADDR_INFO { localAddr = addr, localLen = 30, iSocketType = 1 /* SOCK_STREAM */, iProtocol = BTHPROTO_RFCOMM }, csa, false);
        var guid = Alloc(16);
        Marshal.Copy(service.ToByteArray(), 0, guid, 16);
        var nm = Marshal.StringToHGlobalUni(name); _allocs.Add(nm);
        var qs = new WSAQUERYSETW
        {
            dwSize = Marshal.SizeOf<WSAQUERYSETW>(), lpszServiceInstanceName = nm, lpServiceClassId = guid,
            dwNameSpace = NS_BTH, dwNumberOfCsAddrs = 1, lpcsaBuffer = csa,
        };
        var q = Alloc(qs.dwSize);
        Marshal.StructureToPtr(qs, q, false);
        if (WSASetServiceW(q, 0 /* RNRSERVICE_REGISTER */, 0) != 0)
            throw new InvalidOperationException($"Bluetooth-Dienst nicht eintragbar (Fehler {Marshal.GetLastWin32Error()})");
        _registered = q;
    }

    public static void Unregister()
    {
        if (_registered != IntPtr.Zero) { try { WSASetServiceW(_registered, 2 /* RNRSERVICE_DELETE */, 0); } catch { } _registered = IntPtr.Zero; }
        foreach (var p in _allocs) Marshal.FreeHGlobal(p);
        _allocs.Clear();
    }
}
