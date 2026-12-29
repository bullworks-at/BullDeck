using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>Tastendrücke und Maus über SendInput simulieren.</summary>
public static class Input
{
    const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4, KEYEVENTF_SCANCODE = 8;
    const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10,
               MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_XDOWN = 0x80, MOUSEEVENTF_XUP = 0x100,
               MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000, MOUSEEVENTF_ABSOLUTE = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    struct UNION { [FieldOffset(0)] public KEYBDINPUT k; [FieldOffset(0)] public MOUSEINPUT m; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public UNION u; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint mapType);
    const uint MAPVK_VK_TO_VSC_EX = 4;

    /// <summary>Haltezeit im Spielmodus (ms): so lange bleibt eine Taste gedrückt, damit Spiele sie sicher erkennen.</summary>
    public static int GameHoldMs = 40;
    [DllImport("user32.dll")] static extern short VkKeyScanW(char c);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, out uint value, uint winIni);

    /// <summary>
    /// Tastenwiederholung wie die physische Tastatur (Windows: Systemsteuerung → Tastatur), einmal beim Start gelesen:
    /// Verzögerung bis zur ersten Wiederholung und Abstand zwischen den Wiederholungen in ms.
    /// </summary>
    public static readonly (int delayMs, int intervalMs) Repeat = ReadRepeat();

    static (int, int) ReadRepeat()
    {
        int delay = 500, interval = 33;   // Windows-Standard
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (SystemParametersInfoW(0x0016 /* SPI_GETKEYBOARDDELAY */, 0, out var d, 0)) delay = 250 * ((int)Math.Min(d, 3) + 1);
                if (SystemParametersInfoW(0x000A /* SPI_GETKEYBOARDSPEED */, 0, out var sp, 0))
                    interval = (int)Math.Round(1000 / (2.5 + Math.Min(sp, 31) * 27.5 / 31));   // 0 → ~2,5/s, 31 → ~30/s
            }
        }
        catch (Exception) { }
        return (delay, interval);
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["strg"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["altgr"] = 0xA5,
        ["win"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["esc"] = 0x1B, ["escape"] = 0x1B, ["tab"] = 0x09,
        ["space"] = 0x20, ["leer"] = 0x20, ["backspace"] = 0x08, ["del"] = 0x2E, ["delete"] = 0x2E, ["entf"] = 0x2E,
        ["insert"] = 0x2D, ["einfg"] = 0x2D, ["home"] = 0x24, ["pos1"] = 0x24, ["end"] = 0x23, ["ende"] = 0x23,
        ["pgup"] = 0x21, ["page_up"] = 0x21, ["pgdn"] = 0x22, ["page_down"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["printscreen"] = 0x2C, ["druck"] = 0x2C, ["pause"] = 0x13, ["capslock"] = 0x14,
        ["play_pause"] = 0xB3, ["next"] = 0xB0, ["prev"] = 0xB1, ["stop"] = 0xB2,
        ["mute"] = 0xAD, ["vol_down"] = 0xAE, ["vol_up"] = 0xAF,
        // Linke/rechte Sondertasten einzeln (z. B. für Spiele), Kontextmenü-Taste
        ["lctrl"] = 0xA2, ["rctrl"] = 0xA3, ["lshift"] = 0xA0, ["rshift"] = 0xA1, ["lalt"] = 0xA4, ["ralt"] = 0xA5,
        ["lwin"] = 0x5B, ["rwin"] = 0x5C, ["apps"] = 0x5D, ["menu"] = 0x5D, ["kontextmenue"] = 0x5D,
    };
    static readonly HashSet<ushort> Extended =
        [0x5B, 0x5C, 0x5D, 0xA3, 0xA5, 0x2E, 0x2D, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x2C, 0xB3, 0xB0, 0xB1, 0xB2, 0xAD, 0xAE, 0xAF];

    public static ushort ParseKey(string name)
    {
        var n = name.Trim();
        if (Names.TryGetValue(n, out var vk)) return vk;
        if (n.Length > 1 && (n[0] == 'f' || n[0] == 'F') && int.TryParse(n[1..], out var f) && f is >= 1 and <= 24)
            return (ushort)(0x6F + f);
        if (n.Length == 1)
        {
            char c = char.ToUpperInvariant(n[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
            var s = VkKeyScanW(n[0]);
            if (s != -1) return (ushort)(s & 0xFF);
        }
        throw new ArgumentException($"Unbekannte Taste: {name}");
    }

    static INPUT Key(ushort vk, bool up) => new()
    {
        type = INPUT_KEYBOARD,
        u = new UNION { k = new KEYBDINPUT { wVk = vk,
            dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0) } },
    };

    static void Send(List<INPUT> l)
    {
        if (l.Count == 0) return;
        if (SendInput((uint)l.Count, l.ToArray(), Marshal.SizeOf<INPUT>()) != l.Count)
            Log.Warn("SendInput wurde blockiert (z. B. Fenster mit Admin-Rechten im Vordergrund)");
    }

    /// <summary>
    /// Kombination wie "ctrl+shift+m" drücken und loslassen.
    /// <paramref name="game"/> = Spielmodus (Menü „für Games“): mit Scancode und kurzer Haltezeit senden,
    /// weil Spiele die Tastatur oft direkt lesen (DirectInput/Raw Input) und nur den Scancode beachten.
    /// </summary>
    public static void Combo(string combo, bool game = false)
    {
        if (game) { GameCombo(combo); return; }
        var keys = combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(ParseKey).ToList();
        var l = keys.Select(k => Key(k, false)).ToList();
        l.AddRange(Enumerable.Reverse(keys).Select(k => Key(k, true)));
        Send(l);
    }

    /// <summary>Taste mit Scancode (aus dem aktuellen Tastaturlayout); ohne Scancode (z. B. Medientasten) wie bisher.</summary>
    static INPUT GameKey(ushort vk, bool up)
    {
        var sc = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
        if ((sc & 0xFF) == 0) return Key(vk, up);
        var ext = (sc & 0xFF00) is 0xE000 or 0xE100 || Extended.Contains(vk);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new UNION { k = new KEYBDINPUT { wVk = vk, wScan = (ushort)(sc & 0xFF),
                dwFlags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0) | (ext ? KEYEVENTF_EXTENDEDKEY : 0) } },
        };
    }

    /// <summary>Spielmodus, Taste halten: alle Tasten der Kombination drücken (mit Scancode) und gedrückt lassen.</summary>
    public static void GameDown(string combo)
    {
        foreach (var k in combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(ParseKey))
        { Send([GameKey(k, false)]); Thread.Sleep(8); }
    }

    /// <summary>Spielmodus: gehaltene Tasten in umgekehrter Reihenfolge loslassen.</summary>
    public static void GameUp(string combo)
    {
        foreach (var k in Enumerable.Reverse(combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(ParseKey).ToList()))
        { Send([GameKey(k, true)]); Thread.Sleep(8); }
    }

    static void GameCombo(string combo)
    {
        var keys = combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(ParseKey).ToList();
        if (keys.Count == 0) return;
        // Tasten nacheinander drücken, halten, in umgekehrter Reihenfolge loslassen
        foreach (var k in keys) { Send([GameKey(k, false)]); Thread.Sleep(8); }
        Thread.Sleep(Math.Clamp(GameHoldMs, 10, 500));
        foreach (var k in Enumerable.Reverse(keys)) { Send([GameKey(k, true)]); Thread.Sleep(8); }
    }

    /// <summary>Beliebigen Text (inkl. Umlaute) tippen.</summary>
    public static void Type(string text)
    {
        var l = new List<INPUT>();
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n') { l.Add(Key(0x0D, false)); l.Add(Key(0x0D, true)); continue; }
            foreach (var up in new[] { false, true })
                l.Add(new INPUT { type = INPUT_KEYBOARD, u = new UNION { k = new KEYBDINPUT
                    { wScan = c, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) } } });
        }
        Send(l);
    }

    // ------------------------------------------------------------------ Einzelne Ereignisse (für „Eingabe simulieren“)

    /// <summary>Virtuellen Tastencode für ein Zeichen im aktuellen Tastaturlayout (−1 = keiner).</summary>
    public static short VkForChar(char c) => VkKeyScanW(c);

    /// <summary>Taste drücken und/oder loslassen.</summary>
    public static void KeyEvent(ushort vk, bool extended, bool press, bool release)
    {
        var flags = extended ? KEYEVENTF_EXTENDEDKEY : 0;
        var l = new List<INPUT>();
        if (press) l.Add(new INPUT { type = INPUT_KEYBOARD, u = new UNION { k = new KEYBDINPUT { wVk = vk, dwFlags = flags } } });
        if (release) l.Add(new INPUT { type = INPUT_KEYBOARD, u = new UNION { k = new KEYBDINPUT { wVk = vk, dwFlags = flags | KEYEVENTF_KEYUP } } });
        Send(l);
    }

    /// <summary>Taste über ihren Scancode drücken und/oder loslassen.</summary>
    public static void ScanEvent(ushort scan, bool press, bool release)
    {
        var l = new List<INPUT>();
        if (press) l.Add(new INPUT { type = INPUT_KEYBOARD, u = new UNION { k = new KEYBDINPUT { wScan = scan, dwFlags = KEYEVENTF_SCANCODE } } });
        if (release) l.Add(new INPUT { type = INPUT_KEYBOARD, u = new UNION { k = new KEYBDINPUT { wScan = scan, dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP } } });
        Send(l);
    }

    static INPUT Mouse(uint flags, int dx = 0, int dy = 0, uint data = 0) =>
        new() { type = INPUT_MOUSE, u = new UNION { m = new MOUSEINPUT { dx = dx, dy = dy, data = data, flags = flags } } };

    /// <summary>Maustaste (left, right, middle, back, forward) drücken und/oder loslassen.</summary>
    public static void MouseButton(string button, bool press, bool release)
    {
        var (down, up, data) = button switch
        {
            "left" => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0u),
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0u),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0u),
            "back" => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 1u),
            "forward" => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 2u),
            _ => throw new ArgumentException($"Unbekannte Maustaste: {button}"),
        };
        var l = new List<INPUT>();
        if (press) l.Add(Mouse(down, data: data));
        if (release) l.Add(Mouse(up, data: data));
        Send(l);
    }

    /// <summary>Mauszeiger bewegen: absolut in Pixeln des Hauptbildschirms oder relativ zur aktuellen Position.</summary>
    public static void MoveMouse(int x, int y, bool relative)
    {
        if (relative && GetCursorPos(out var p)) { x += p.X; y += p.Y; }
        long w = Math.Max(1, GetSystemMetrics(0) - 1), h = Math.Max(1, GetSystemMetrics(1) - 1);   // SM_CXSCREEN, SM_CYSCREEN
        int nx = (int)((x * 65535L + w / 2 * Math.Sign(x)) / w), ny = (int)((y * 65535L + h / 2 * Math.Sign(y)) / h);
        Send([Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE, nx, ny)]);
    }

    /// <summary>Mausrad: delta in 1/120 Rasten; vertikal positiv = nach unten, horizontal positiv = nach rechts.</summary>
    public static void Wheel(int delta, bool horizontal) =>
        Send([horizontal ? Mouse(MOUSEEVENTF_HWHEEL, data: unchecked((uint)delta)) : Mouse(MOUSEEVENTF_WHEEL, data: unchecked((uint)-delta))]);
}
