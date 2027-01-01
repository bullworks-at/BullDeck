using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BullDeck;

/// <summary>
/// Symbol im Infobereich der Taskleiste (rechts unten), solange BullDeckHost läuft.
/// Linksklick: Oberfläche öffnen bzw. nach vorne holen. Rechtsklick: Menü (Oberfläche öffnen, neu starten, beenden).
/// Eigener Thread mit Win32-Nachrichtenschleife; nur unter Windows.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    readonly Action _open, _restart, _quit;
    readonly Thread? _thread;
    IntPtr _hwnd;
    readonly WndProc _proc;   // Verweis halten, sonst räumt der GC den Rückruf weg

    const int WM_USER = 0x0400, WM_TRAY = WM_USER + 1, WM_COMMAND = 0x0111, WM_CLOSE = 0x0010, WM_DESTROY = 0x0002;
    const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const int NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    const int CMD_OPEN = 1, CMD_RESTART = 2, CMD_QUIT = 3;
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");   // Explorer neu gestartet → Symbol neu anlegen

    public TrayIcon(Action open, Action restart, Action quit)
    {
        _open = open; _restart = restart; _quit = quit;
        _proc = Proc;
        if (!OperatingSystem.IsWindows()) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    void Loop()
    {
        try
        {
            var wc = new WNDCLASSEXW { cbSize = Marshal.SizeOf<WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = GetModuleHandleW(null), lpszClassName = "BullDeckTray" };
            RegisterClassExW(ref wc);
            _hwnd = CreateWindowExW(0, "BullDeckTray", "BullDeck", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            Add();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
        }
        catch (Exception e) { Log.Warn("Symbol im Infobereich: " + e.Message); }
    }

    static IntPtr LoadAppIcon()
    {
        // Symbol von BullDeck.exe (Oberfläche), sonst das von BullDeckHost.exe, sonst Windows-Standard
        foreach (var exe in new[] { Path.Combine(AppPaths.AppDir, "BullDeck.exe"), Environment.ProcessPath ?? "" })
        {
            if (!File.Exists(exe)) continue;
            var small = new IntPtr[1];
            if (ExtractIconExW(exe, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero) return small[0];
        }
        return LoadIconW(IntPtr.Zero, new IntPtr(32512) /* IDI_APPLICATION */);
    }

    NOTIFYICONDATAW Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = 1, uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_TRAY, hIcon = LoadAppIcon(), szTip = "BullDeck",
    };

    void Add() { var d = Data(); Shell_NotifyIconW(NIM_ADD, ref d); }

    IntPtr Proc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == WM_TRAY)
        {
            int ev = (int)l & 0xFFFF;
            if (ev == WM_LBUTTONUP) Safe(_open);
            else if (ev is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
            return IntPtr.Zero;
        }
        if (msg == TaskbarCreated) { Add(); return IntPtr.Zero; }
        if (msg == WM_COMMAND)
        {
            switch ((int)w & 0xFFFF)
            {
                case CMD_OPEN: Safe(_open); break;
                case CMD_RESTART: Safe(_restart); break;
                case CMD_QUIT: Safe(_quit); break;
            }
            return IntPtr.Zero;
        }
        if (msg == WM_CLOSE) { DestroyWindow(h); return IntPtr.Zero; }
        if (msg == WM_DESTROY) { var d = Data(); Shell_NotifyIconW(NIM_DELETE, ref d); PostQuitMessage(0); return IntPtr.Zero; }
        return DefWindowProcW(h, msg, w, l);
    }

    void ShowMenu()
    {
        var m = CreatePopupMenu();
        AppendMenuW(m, 0, CMD_OPEN, "BullDeck öffnen");
        AppendMenuW(m, 0x800 /* MF_SEPARATOR */, 0, null);
        AppendMenuW(m, 0, CMD_RESTART, "Neu starten");
        AppendMenuW(m, 0, CMD_QUIT, "Beenden");
        SetMenuDefaultItem(m, CMD_OPEN, 0);
        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd);   // sonst schließt sich das Menü nicht beim Klick daneben
        TrackPopupMenu(m, 0, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
        DestroyMenu(m);
    }

    static void Safe(Action a) { try { a(); } catch (Exception e) { Log.Warn("Infobereich: " + e.Message); } }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1000);
    }

    /// <summary>Oberfläche nach vorne holen, falls ein BullDeck-Fenster offen ist; sonst BullDeck.exe starten.</summary>
    static long _lastOpen, _launchedAt;

    /// <param name="guiConnected">Ist eine Oberfläche mit BullDeck verbunden? Wenn nein, gibt es kein Fenster zum Suchen.</param>
    public static void OpenGui(bool guiConnected = true)
    {
        // Doppelklick liefert zwei Klicks: zweiten Aufruf kurz danach ignorieren
        var now = Environment.TickCount64;
        if (now - Interlocked.Exchange(ref _lastOpen, now) < 800) return;
        IntPtr found = IntPtr.Zero;
        if (guiConnected) EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || Cloaked(h) || IsTiny(h)) return true;
            var sb = new System.Text.StringBuilder(256);
            GetWindowTextW(h, sb, sb.Capacity);
            var cls = new System.Text.StringBuilder(64);
            GetClassNameW(h, cls, cls.Capacity);
            // Edge im App-Modus: Fenstertitel = Seitentitel „BullDeck“
            if (sb.ToString().StartsWith("BullDeck", StringComparison.Ordinal) && cls.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal))
            { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        if (found != IntPtr.Zero)
        {
            GetWindowRect(found, out var r);
            Log.Info((WindowFocus.ActivateWindow(found) ? "Oberfläche nach vorne geholt" : "Oberfläche konnte nicht nach vorne geholt werden") +
                     $" (Fenster {found:X} bei {r.L},{r.T}–{r.R},{r.B})");
            return;
        }
        // Wird die Oberfläche gerade erst geöffnet, nicht ein zweites Mal starten
        if (now - Interlocked.Read(ref _launchedAt) < 15000) { Log.Info("Oberfläche wird gerade geöffnet"); return; }
        var gui = Path.Combine(AppPaths.AppDir, "BullDeck.exe");
        if (!File.Exists(gui)) { Log.Warn("BullDeck.exe nicht gefunden: " + gui); return; }
        Interlocked.Exchange(ref _launchedAt, now);
        Log.Info("Oberfläche wird geöffnet");
        WindowFocus.BringNewWindowToFront(WindowFocus.Snapshot(), "msedge", 15000);
        if (File.Exists(gui)) Process.Start(new ProcessStartInfo(gui) { UseShellExecute = false, WorkingDirectory = AppPaths.AppDir });
    }

    /// <summary>BullDeckHost mit denselben Argumenten neu starten (wartet kurz, bis dieser Prozess beendet ist).</summary>
    public static void StartNewHost()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppPaths.AppDir, "BullDeckHost.exe");
        var args = string.Join(' ', Environment.GetCommandLineArgs().Skip(1).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        // cmd wartet ~3 s (bis Port und Deck frei sind) und startet dann neu – ohne sichtbares Fenster
        var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.CurrentDirectory };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add($"ping -n 4 127.0.0.1 >nul & start \"\" /b \"{exe}\" {args}");
        Process.Start(psi);
    }

    // ------------------------------------------------------------------ Win32
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    /// <summary>Unsichtbar gemachtes Fenster (anderer virtueller Desktop, Edge-Vorab-Fenster …).</summary>
    static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out var v, 4) == 0 && v != 0;
    static bool IsTiny(IntPtr h) => !IsIconic(h) && GetWindowRect(h, out var r) && (r.R - r.L < 100 || r.B - r.T < 50);
    delegate IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public int cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public int cbSize; public IntPtr hWnd; public int uID, uFlags, uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr m, uint flags, int id, string? text);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr m, int item, int byPos);
    [DllImport("user32.dll")] static extern bool TrackPopupMenu(IntPtr m, uint flags, int x, int y, int r, IntPtr h, IntPtr rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr m);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr LoadIconW(IntPtr inst, IntPtr name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint n);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(int msg, ref NOTIFYICONDATAW d);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);
}
