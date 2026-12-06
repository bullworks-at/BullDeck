using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>Tastendrücke über SendInput simulieren.</summary>
public static class Input
{
    const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    struct UNION { [FieldOffset(0)] public KEYBDINPUT k; [FieldOffset(0)] public MOUSEINPUT m; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public UNION u; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern short VkKeyScanW(char c);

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
    };
    static readonly HashSet<ushort> Extended =
        [0x5B, 0xA5, 0x2E, 0x2D, 0x24, 0x23, 0x21, 0x22, 0x25, 0x26, 0x27, 0x28, 0x2C, 0xB3, 0xB0, 0xB1, 0xB2, 0xAD, 0xAE, 0xAF];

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

    /// <summary>Kombination wie "ctrl+shift+m" drücken und loslassen.</summary>
    public static void Combo(string combo)
    {
        var keys = combo.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(ParseKey).ToList();
        var l = keys.Select(k => Key(k, false)).ToList();
        l.AddRange(Enumerable.Reverse(keys).Select(k => Key(k, true)));
        Send(l);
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
}
