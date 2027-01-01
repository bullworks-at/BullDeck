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

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    /// <summary>Alle sichtbaren Hauptfenster mit Titel (zum Erkennen neu geöffneter Fenster).</summary>
    public static HashSet<IntPtr> Snapshot()
    {
        var set = new HashSet<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindow(h, GW_OWNER) == IntPtr.Zero && GetWindowTextLengthW(h) > 0) set.Add(h);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    /// <summary>
    /// Vor dem Start eines Programms: erlaubt dem neuen Programm, sich selbst nach vorne zu holen, und wartet
    /// im Hintergrund bis zu <paramref name="timeoutMs"/> auf ein neues Fenster, das dann nach vorne geholt wird.
    /// Fenster von <paramref name="preferProcess"/> haben Vorrang.
    /// </summary>
    public static void BringNewWindowToFront(HashSet<IntPtr> before, string? preferProcess, int timeoutMs = 8000)
    {
        try { AllowSetForegroundWindow(-1); } catch { }   // ASFW_ANY
        _ = Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(150);
                IntPtr pick = IntPtr.Zero;
                foreach (var h in Snapshot())
                {
                    if (before.Contains(h)) continue;
                    if (pick == IntPtr.Zero) pick = h;
                    if (preferProcess != null && ProcessOf(h)?.Equals(preferProcess, StringComparison.OrdinalIgnoreCase) == true) { pick = h; break; }
                }
                if (pick == IntPtr.Zero) continue;
                await Task.Delay(200);   // Fenster fertig aufbauen lassen
                if (!ActivateWindow(pick)) Log.Info("Neues Fenster konnte nicht nach vorne geholt werden");
                return;
            }
        });
    }

    /// <summary>
    /// Ist der Ordner schon in einem Explorer-Fenster offen? Dann dieses nach vorne holen (der Explorer
    /// öffnet dafür kein neues Fenster, sondern holt das vorhandene nur selten selbst nach vorne).
    /// </summary>
    public static bool ActivateExplorerFolder(string folder)
    {
        try
        {
            var want = Path.GetFullPath(folder).TrimEnd('\\');
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return false;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic windows = shell.Windows();
                int n = windows.Count;
                for (int i = 0; i < n; i++)
                {
                    dynamic? w = windows.Item(i);
                    if (w == null) continue;
                    string? path = null;
                    try { path = (string)w.Document.Folder.Self.Path; } catch { }
                    if (path == null || !path.TrimEnd('\\').Equals(want, StringComparison.OrdinalIgnoreCase)) continue;
                    var h = new IntPtr((long)w.HWND);
                    return h != IntPtr.Zero && ActivateWindow(h);
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception e) { Log.Info($"Explorer-Fenster suchen: {e.Message}"); }
        return false;
    }

    static string? ProcessOf(IntPtr h)
    {
        GetWindowThreadProcessId(h, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; } catch { return null; }
    }

    /// <summary>true, wenn ein Fenster gefunden und nach vorne geholt wurde.</summary>
    public static bool Activate(string[] processNames, string? titleContains = null)
    {
        var h = Find(processNames, titleContains);
        return h != IntPtr.Zero && ActivateWindow(h);
    }

    /// <summary>Fenster nach vorne holen; liegt es auf keinem Bildschirm (z. B. Monitor abgesteckt), vorher ins Bild schieben.</summary>
    public static bool ActivateWindow(IntPtr h)
    {
        if (!IsIconic(h) && GetWindowRect(h, out var r) && MonitorFromRect(ref r, 0 /* MONITOR_DEFAULTTONULL */) == IntPtr.Zero)
            SetWindowPos(h, IntPtr.Zero, 100, 100, 0, 0, 0x0001 | 0x0004 /* NOSIZE | NOZORDER */);
        return ActivateCore(h);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    static bool ActivateCore(IntPtr h)
    {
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
