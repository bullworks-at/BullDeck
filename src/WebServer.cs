using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace BullDeck;

/// <summary>Eingehende HTTP-Anfrage (nur das, was GUI und Plugins brauchen).</summary>
public sealed class HttpRequest
{
    public string Method = "GET", Path = "/", Query = "";
    public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body = [];
    public string BodyText => Encoding.UTF8.GetString(Body);
    public string? Q(string name)
    {
        foreach (var part in Query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (Uri.UnescapeDataString(kv[0]) == name) return kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return null;
    }
}

public sealed class HttpResponse
{
    public int Status = 200;
    public string ContentType = "text/plain; charset=utf-8";
    public byte[] Body = [];
    public Dictionary<string, string> Headers = new();
    public static HttpResponse Text(string s, int status = 200) => new() { Status = status, Body = Encoding.UTF8.GetBytes(s) };
    public static HttpResponse Json(string json, int status = 200) => new() { Status = status, ContentType = "application/json; charset=utf-8", Body = Encoding.UTF8.GetBytes(json) };
    public static HttpResponse Bytes(byte[] b, string type) => new() { Body = b, ContentType = type };
    public static readonly HttpResponse NotFound = Text("Nicht gefunden", 404);
}

/// <summary>Eine WebSocket-Verbindung (RFC 6455, Server-Seite). Senden ist threadsicher.</summary>
public sealed class WsConnection : IDisposable
{
    readonly Stream _s;
    readonly SemaphoreSlim _send = new(1, 1);
    volatile bool _closed;
    public string Path { get; }
    public object? Tag;                   // wer ist das? (Plugin, Property Inspector, GUI)
    public bool Open => !_closed;

    internal WsConnection(Stream s, string path) { _s = s; Path = path; }

    public void Send(string text)
    {
        if (_closed) return;
        var payload = Encoding.UTF8.GetBytes(text);
        var header = new List<byte> { 0x81 };   // FIN + Text
        if (payload.Length < 126) header.Add((byte)payload.Length);
        else if (payload.Length <= 0xFFFF) { header.Add(126); header.Add((byte)(payload.Length >> 8)); header.Add((byte)payload.Length); }
        else { header.Add(127); for (int i = 7; i >= 0; i--) header.Add((byte)((long)payload.Length >> (8 * i))); }
        _send.Wait();
        try { _s.Write(header.ToArray()); _s.Write(payload); _s.Flush(); }
        catch (Exception) { _closed = true; }
        finally { _send.Release(); }
    }

    void SendControl(byte opcode, byte[] data)
    {
        _send.Wait();
        try { _s.Write([(byte)(0x80 | opcode), (byte)data.Length]); _s.Write(data); _s.Flush(); }
        catch (Exception) { _closed = true; }
        finally { _send.Release(); }
    }

    static void ReadExact(Stream s, byte[] buf, int n)
    {
        int off = 0;
        while (off < n) { int r = s.Read(buf, off, n - off); if (r <= 0) throw new EndOfStreamException(); off += r; }
    }

    /// <summary>Nächste Textnachricht; null = Verbindung zu.</summary>
    public string? Receive()
    {
        var message = new MemoryStream();
        var h = new byte[8];
        try
        {
            while (true)
            {
                ReadExact(_s, h, 2);
                bool fin = (h[0] & 0x80) != 0; int op = h[0] & 0x0F;
                bool masked = (h[1] & 0x80) != 0; long len = h[1] & 0x7F;
                if (len == 126) { ReadExact(_s, h, 2); len = (h[0] << 8) | h[1]; }
                else if (len == 127) { ReadExact(_s, h, 8); len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | h[i]; }
                if (len > 64 * 1024 * 1024) throw new IOException("Nachricht zu groß");
                var mask = new byte[4];
                if (masked) ReadExact(_s, mask, 4);
                var data = new byte[len];
                ReadExact(_s, data, (int)len);
                if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];
                switch (op)
                {
                    case 0x8: SendControl(0x8, []); _closed = true; return null;      // Close
                    case 0x9: SendControl(0xA, data); continue;                        // Ping → Pong
                    case 0xA: continue;                                                // Pong
                }
                message.Write(data);
                if (fin) return Encoding.UTF8.GetString(message.ToArray());
            }
        }
        catch (Exception) { _closed = true; return null; }
    }

    public void Dispose() { _closed = true; try { _s.Dispose(); } catch (Exception) { } }
}

/// <summary>
/// Kleiner HTTP- und WebSocket-Server auf 127.0.0.1 (ohne HttpListener → keine Adminrechte nötig).
/// Dient der GUI (Oberfläche) und den Plugins (Stream-Deck/OpenDeck-Protokoll).
/// </summary>
public sealed class WebServer : IDisposable
{
    readonly TcpListener _listener;
    readonly TcpListener? _listener6;   // ::1 – viele Plugins verbinden sich mit „localhost“, das Windows zuerst als IPv6 auflöst
    readonly CancellationTokenSource _stop = new();
    public int Port { get; }
    public Func<HttpRequest, HttpResponse>? OnRequest;
    /// <summary>Neue WebSocket-Verbindung; der Handler liest selbst (läuft auf eigenem Thread).</summary>
    public Action<WsConnection>? OnWebSocket;

    public WebServer(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        new Thread(() => AcceptLoop(_listener)) { IsBackground = true, Name = "web-accept" }.Start();
        if (Socket.OSSupportsIPv6)
        {
            try
            {
                var l6 = new TcpListener(IPAddress.IPv6Loopback, Port);
                l6.Server.DualMode = false;
                l6.Start();
                _listener6 = l6;
                new Thread(() => AcceptLoop(l6)) { IsBackground = true, Name = "web-accept6" }.Start();
            }
            catch (Exception e) { Log.Warn($"IPv6-Loopback [::1]:{Port} nicht verfügbar ({e.Message}) – Plugins müssen 127.0.0.1 verwenden"); }
        }
    }

    /// <summary>
    /// Schutz vor fremden Webseiten: Browser schicken bei POST und WebSockets immer ihre Herkunft (Origin) mit.
    /// Erlaubt sind die eigene Oberfläche und Programme ohne Origin (Plugins).
    /// </summary>
    /// <summary>
    /// Schutz vor „DNS-Rebinding“: Eine fremde Webseite könnte ihren Namen kurzzeitig auf 127.0.0.1 zeigen lassen
    /// und dann als „eigene“ Seite Daten lesen. Der Browser schickt dabei aber ihren Namen im Host-Kopf mit.
    /// Erlaubt: 127.0.0.1, localhost und [::1] (mit oder ohne Port) sowie Anfragen ganz ohne Host (einfache Programme).
    /// </summary>
    public static bool AllowedHost(HttpRequest r, int port)
    {
        if (!r.Headers.TryGetValue("Host", out var h) || h.Length == 0) return true;
        h = h.Trim().ToLowerInvariant();
        foreach (var name in new[] { "127.0.0.1", "localhost", "[::1]" })
            if (h == name || h == $"{name}:{port}") return true;
        return false;
    }

    public static bool SameOrigin(HttpRequest r, int port)
    {
        if (!r.Headers.TryGetValue("Origin", out var o) || o.Length == 0 || o == "null") return true;
        if (!o.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !o.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
        return o.Equals($"http://127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
            || o.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase)
            || o.Equals($"http://[::1]:{port}", StringComparison.OrdinalIgnoreCase);
    }

    void AcceptLoop(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (Exception) { return; }
            new Thread(() => Handle(c)) { IsBackground = true, Name = "web-conn" }.Start();
        }
    }

    static string? ReadLine(Stream s)
    {
        var sb = new StringBuilder();
        int b;
        while ((b = s.ReadByte()) >= 0)
        {
            if (b == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)b);
            if (sb.Length > 16384) return null;
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    void Handle(TcpClient client)
    {
        // Nur Programme des eigenen Windows-Benutzers (nicht andere Benutzer am selben PC)
        if (!LocalPeer.IsOwnUser(client, "Oberfläche/Plugins")) { client.Close(); return; }
        client.NoDelay = true;
        var s = client.GetStream();
        try
        {
            while (true)   // Keep-Alive: mehrere Anfragen pro Verbindung
            {
                var line = ReadLine(s);
                if (string.IsNullOrEmpty(line)) return;
                var parts = line.Split(' ');
                if (parts.Length < 2) return;
                var req = new HttpRequest { Method = parts[0] };
                var target = parts[1];
                int q = target.IndexOf('?');
                req.Path = Uri.UnescapeDataString(q >= 0 ? target[..q] : target);
                req.Query = q >= 0 ? target[(q + 1)..] : "";
                string? h;
                while (!string.IsNullOrEmpty(h = ReadLine(s)))
                {
                    int c = h.IndexOf(':');
                    if (c > 0) req.Headers[h[..c].Trim()] = h[(c + 1)..].Trim();
                }

                if (!AllowedHost(req, Port)) { Log.Warn($"Anfrage mit fremdem Hostnamen abgelehnt: {req.Headers.GetValueOrDefault("Host")}"); return; }

                if (req.Headers.TryGetValue("Upgrade", out var up) && up.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SameOrigin(req, Port)) return;
                    var key = req.Headers.GetValueOrDefault("Sec-WebSocket-Key", "");
                    var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    var resp = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                               $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                    s.Write(Encoding.ASCII.GetBytes(resp));
                    s.Flush();
                    using var ws = new WsConnection(s, req.Path);
                    OnWebSocket?.Invoke(ws);
                    return;
                }

                if (req.Headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) && n > 0)
                {
                    if (n > 512 * 1024 * 1024) return;   // Plugin-Pakete können groß sein
                    req.Body = new byte[n];
                    int off = 0;
                    while (off < n) { int r = s.Read(req.Body, off, n - off); if (r <= 0) return; off += r; }
                }

                HttpResponse res;
                try { res = OnRequest?.Invoke(req) ?? HttpResponse.NotFound; }
                catch (Exception e) { Log.Error($"HTTP {req.Path}: {e.Message}"); res = HttpResponse.Text("Fehler: " + e.Message, 500); }

                var head = new StringBuilder();
                head.Append($"HTTP/1.1 {res.Status} {(res.Status == 200 ? "OK" : "Status")}\r\n");
                head.Append($"Content-Type: {res.ContentType}\r\nContent-Length: {res.Body.Length}\r\n");
                head.Append("Cache-Control: no-store\r\n");
                foreach (var (k, v) in res.Headers) head.Append($"{k}: {v}\r\n");
                head.Append("\r\n");
                s.Write(Encoding.ASCII.GetBytes(head.ToString()));
                if (req.Method != "HEAD") s.Write(res.Body);
                s.Flush();
                if (req.Headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        catch (Exception) { }
        finally { try { client.Dispose(); } catch (Exception) { } }
    }

    public static string MimeOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        _ => "application/octet-stream",
    };

    /// <summary>Datei aus einem Ordner liefern – nur innerhalb dieses Ordners.</summary>
    public static HttpResponse ServeFile(string root, string relative)
    {
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative.TrimStart('/', '\\')));
        var rootFull = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return HttpResponse.NotFound;
        return HttpResponse.Bytes(File.ReadAllBytes(full), MimeOf(full));
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch (Exception) { }
        try { _listener6?.Stop(); } catch (Exception) { }
    }
}
