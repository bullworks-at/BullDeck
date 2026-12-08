namespace BullDeck;

/// <summary>Ein angeschlossenes Deck: Befehle senden, Tasten lesen, Heartbeat.</summary>
public sealed class Deck : IDisposable
{
    static readonly HashSet<int> KnownVids = [0x3142, 0x5548, 0x6602, 0x6603, 0x0300, 0x0C00, 0x0A00, 0x1500, 0x0B00];
    static readonly string[] NameHints = ["stream", "dock", "fifine", "hotspot", "mirabox", "d6", "293"];

    readonly WinHid.Connection _hid;
    readonly object _lock = new();
    readonly CancellationTokenSource _stop = new();
    Thread? _reader, _hb;

    public event Action<int, int>? KeyEvent;
    public event Action? Disconnected;
    public CancellationToken Stopping => _stop.Token;
    public int PacketSize => _hid.PacketSize;
    public int Vid { get; }

    public Deck(WinHid.Connection hid, int vid = 0) { _hid = hid; Vid = vid; }

    /// <summary>fifine D6: Bildnummern sind zeilenweise vertauscht (untere Reihe = 1–5),
    /// Tastendrücke kommen dagegen normal (oben links = 1). Quelle: opendeck-ampgd6.</summary>
    public static readonly int[] D6ImageMap = [11, 12, 13, 14, 15, 6, 7, 8, 9, 10, 1, 2, 3, 4, 5];

    /// <summary>Bildnummer je Position; Tastendruck-Nummer je Position.</summary>
    public static (int[]? images, int[]? keys) Maps(DeviceConfig d, int vid) =>
        (d.ImageMap ?? (vid == 0x3142 && d.Keys == 15 ? D6ImageMap : d.KeyMap), d.KeyMap);

    public static bool LooksLikeDeck(HidInfo d)
    {
        var name = $"{d.Manufacturer} {d.Product}".ToLowerInvariant();
        return KnownVids.Contains(d.Vid) || NameHints.Any(name.Contains);
    }

    /// <summary>Bevorzugt das Hersteller-Interface (Usage Page 0xFFxx, große Reports).</summary>
    static int Score(HidInfo d) =>
        (d.UsagePage >= 0xFF00 ? 10 : 0) + (d.OutputLen >= 513 ? 10 : 0) + (KnownVids.Contains(d.Vid) ? 5 : 0);

    public static Deck OpenFirst(int? vid, int? pid)
    {
        var c = WinHid.Enumerate().Where(LooksLikeDeck)
            .Where(d => vid == null || d.Vid == vid).Where(d => pid == null || d.Pid == pid)
            .Where(d => d.OutputLen > 64).OrderByDescending(Score).FirstOrDefault()
            ?? throw new InvalidOperationException(
                "Kein Deck gefunden. 'BullDeckHost list --all' zeigt alle HID-Geräte; VID/PID ggf. in config.json eintragen.");
        Log.Info($"Öffne {c.Vid:x4}:{c.Pid:x4} \"{c.Manufacturer} {c.Product}\" (Paket {c.OutputLen - 1} Bytes)");
        return new Deck(WinHid.Open(c), c.Vid);
    }

    void Send(byte[] packet)
    {
        lock (_lock) _hid.Write(Protocol.Pad(packet, _hid.PacketSize));
    }

    /// <summary>Startsequenz wie die Original-App.</summary>
    public void Init(int brightness)
    {
        Send(Protocol.WakeScreen());
        Send(Protocol.Heartbeat());
        SetBrightness(brightness);
        Send(Protocol.ClearAll());
        Send(Protocol.Flush());
    }

    /// <summary>
    /// Bildspeicher des Geräts leeren: alle Tasten gemeinsam und zusätzlich jede einzeln löschen,
    /// damit keine alten Bilder (z. B. aus früheren Tests) im Gerät zurückbleiben.
    /// </summary>
    public void ClearMemory(IEnumerable<int> imageKeys)
    {
        Send(Protocol.ClearAll());
        foreach (var k in imageKeys) Send(Protocol.ClearKey(k));
        Send(Protocol.Flush());
    }

    public void SetBrightness(int p) => Send(Protocol.Brightness(p));
    public void Flush() => Send(Protocol.Flush());
    public void Sleep() => Send(Protocol.ScreenOff());
    public void Wake() => Send(Protocol.WakeScreen());

    public void SetImage(int key, byte[] jpeg, bool flush = true)
    {
        if (jpeg.Length > 0xFFFF) throw new ArgumentException("Bild zu groß (max. 64 KB)");
        lock (_lock)
        {
            _hid.Write(Protocol.Pad(Protocol.ImageHeader(key, jpeg.Length), _hid.PacketSize));
            foreach (var p in Protocol.ChunkImage(jpeg, _hid.PacketSize)) _hid.Write(p);
        }
        if (flush) Flush();
    }

    /// <summary>Tastenereignisse: der Lesethread stellt sie hier ein, ein eigener Thread arbeitet sie der Reihe nach ab.</summary>
    readonly System.Collections.Concurrent.BlockingCollection<(int key, int state)> _keys = new();

    public void Start(double heartbeatSeconds)
    {
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "deck-read" };
        // Tasten nicht im Lesethread verarbeiten: Ein Seitenwechsel schickt viele Bilder ans Gerät. Würde der
        // Lesethread so lange blockieren, holt niemand die nächste Meldung des Geräts ab (z. B. „Taste losgelassen“),
        // und das Gerät übernimmt in der Zeit nicht alle Bilder.
        new Thread(() =>
        {
            try
            {
                foreach (var (key, state) in _keys.GetConsumingEnumerable(_stop.Token))
                {
                    try { KeyEvent?.Invoke(key, state); }
                    catch (Exception e) { Log.Error("Fehler bei Taste: " + e.Message); }
                }
            }
            catch (OperationCanceledException) { }
        }) { IsBackground = true, Name = "deck-keys" }.Start();
        _hb = new Thread(() =>
        {
            var t = TimeSpan.FromSeconds(heartbeatSeconds);
            while (!_stop.Token.WaitHandle.WaitOne(t))
                try { Send(Protocol.Heartbeat()); } catch (IOException) { return; }
        }) { IsBackground = true, Name = "deck-hb" };
        _reader.Start();
        _hb.Start();
    }

    void ReadLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            var data = _hid.Read();
            if (data == null)
            {
                if (!_stop.IsCancellationRequested)
                {
                    Log.Error("Gerät getrennt");
                    _stop.Cancel();
                    Disconnected?.Invoke();
                }
                return;
            }
            Log.Debug("IN " + Convert.ToHexString(data, 0, Math.Min(16, data.Length)));
            if (Protocol.ParseKey(data) is { } ev) _keys.Add((ev.key, ev.state));
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { Send(Protocol.ClearAll()); Send(Protocol.Disconnect()); Thread.Sleep(250); }
        catch (Exception) { /* Gerät evtl. schon weg */ }
        _hid.Dispose();
    }
}
