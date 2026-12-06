namespace BullDeck;

/// <summary>
/// HID-Protokoll des fifine D6 (Gerätefamilie MiraBox „StreamDock“), für die Interoperabilität ermittelt.
/// Jedes Paket: Report-ID 0x00 + "CRT\0\0" + Befehl, mit Nullen auf die Paketgröße (512/1024) aufgefüllt.
/// </summary>
public static class Protocol
{
    static readonly byte[] Prefix = "CRT\0\0"u8.ToArray();

    static byte[] Cmd(string name, params (int idx, int val)[] p)
    {
        var buf = new List<byte>(Prefix);
        buf.AddRange(System.Text.Encoding.ASCII.GetBytes(name));
        foreach (var (idx, val) in p)
        {
            while (buf.Count <= idx) buf.Add(0);
            buf[idx] = (byte)val;
        }
        return buf.ToArray();
    }

    /// <summary>addWakeUpScreenPack: Display an / Gerät aktivieren.</summary>
    public static byte[] WakeScreen() => Cmd("DIS");
    /// <summary>sendScreenOffPack: Display aus.</summary>
    public static byte[] ScreenOff() => Cmd("HAN");
    /// <summary>addHeartbeatPack: hält das Gerät aktiv.</summary>
    public static byte[] Heartbeat() => Cmd("CONNECT");
    /// <summary>addAdjustBrightnessPack: Helligkeit 0–100 an Byte 10.</summary>
    public static byte[] Brightness(int percent) => Cmd("LIG", (10, Math.Clamp(percent, 0, 100)));
    /// <summary>addClearCommand: Taste (1-basiert) an Byte 11.</summary>
    public static byte[] ClearKey(int key) => Cmd("CLE", (11, key));
    /// <summary>addClearAllCommand: 0xFF an Byte 11.</summary>
    public static byte[] ClearAll() => Cmd("CLE", (11, 0xFF));
    /// <summary>addFinishCommand: hochgeladene Bilder übernehmen.</summary>
    public static byte[] Flush() => Cmd("STP");
    /// <summary>sendDisconnectCommand: sauber abmelden.</summary>
    public static byte[] Disconnect() => Cmd("CLE", (10, 'D'), (11, 'C'));
    /// <summary>sendPicSizeCommand: Länge Big Endian an 10/11, Taste an 12. Danach JPEG-Rohdaten.</summary>
    public static byte[] ImageHeader(int key, int size) =>
        Cmd("BAT", (10, (size >> 8) & 0xFF), (11, size & 0xFF), (12, key));

    /// <summary>Report-ID 0 voranstellen und auf Paketgröße auffüllen.</summary>
    public static byte[] Pad(ReadOnlySpan<byte> packet, int packetSize)
    {
        if (packet.Length > packetSize) throw new ArgumentException("Paket zu groß");
        var r = new byte[packetSize + 1];
        packet.CopyTo(r.AsSpan(1));
        return r;
    }

    public static IEnumerable<byte[]> ChunkImage(byte[] jpeg, int packetSize)
    {
        for (int i = 0; i < jpeg.Length; i += packetSize)
            yield return Pad(jpeg.AsSpan(i, Math.Min(packetSize, jpeg.Length - i)), packetSize);
    }

    /// <summary>Tastenmeldung: "ACK\0\0OK\0\0" + Taste (Byte 9) + Zustand (Byte 10).</summary>
    public static (int key, int state)? ParseKey(ReadOnlySpan<byte> data)
    {
        if (data.Length > 0 && data[0] == 0 && data.Length > 3 && data.Slice(1, 3).SequenceEqual("ACK"u8))
            data = data[1..];
        if (data.Length < 11 || !data[..3].SequenceEqual("ACK"u8) || !data.Slice(5, 2).SequenceEqual("OK"u8))
            return null;
        return (data[9], data[10]);
    }
}
