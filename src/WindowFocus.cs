using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace BullDeck;

/// <summary>Holt das Hauptfenster eines Programms in den Vordergrund (oder startet es).</summary>
public static class WindowFocus
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    const int SW_RESTORE = 9, SW_SHOW = 5;
    const uint GW_OWNER = 4;

    /// <summary>Oberstes sichtbares Hauptfenster (mit Titel) eines der Prozesse.</summary>
    static IntPtr Find(string[] processNames, string? titleContains)
    {
        var pids = new HashSet<uint>();
        foreach (var n in processNames)
            foreach (var p in Process.GetProcessesByName(n)) { pids.Add((uint)p.Id); p.Dispose(); }
        if (pids.Count == 0) return IntPtr.Zero;

        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid)) return true;
            int len = GetWindowTextLengthW(h);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowTextW(h, sb, sb.Capacity);
            if (titleContains != null && !sb.ToString().Contains(titleContains, StringComparison.OrdinalIgnoreCase)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>true, wenn ein Fenster gefunden und nach vorne geholt wurde.</summary>
    public static bool Activate(string[] processNames, string? titleContains = null)
    {
        var h = Find(processNames, titleContains);
        if (h == IntPtr.Zero) return false;
        ShowWindow(h, IsIconic(h) ? SW_RESTORE : SW_SHOW);
        if (GetForegroundWindow() == h) return true;

        // Windows lässt Hintergrundprogramme den Fokus nicht ohne Weiteres wechseln.
        // 1. Versuch: Eingabe-Thread kurz mit dem aktuellen Vordergrundfenster verbinden.
        uint me = GetCurrentThreadId(), fg = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool attached = fg != 0 && fg != me && AttachThreadInput(me, fg, true);
        try { BringWindowToTop(h); SetForegroundWindow(h); }
        finally { if (attached) AttachThreadInput(me, fg, false); }
        if (Wait(h)) return true;

        // 2. Versuch: kurzer Alt-Druck hebt die Sperre auf (übliche Methode, z. B. in AutoHotkey).
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        keybd_event(0x12, 0, 2, UIntPtr.Zero);
        SetForegroundWindow(h);
        return Wait(h);
    }

    static bool Wait(IntPtr h)
    {
        for (int i = 0; i < 10 && GetForegroundWindow() != h; i++) Thread.Sleep(30);
        return GetForegroundWindow() == h;
    }
}
