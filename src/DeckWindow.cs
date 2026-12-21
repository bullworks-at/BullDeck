using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>Einstellungen des Fensters eines virtuellen Decks (in config.json unter decks[].window).</summary>
public sealed record WindowSettings
{
    /// <summary>Fenster anzeigen.</summary>
    public bool Show { get; init; } = true;
    /// <summary>Immer sichtbar (über anderen Fenstern). false = am Rand einklappen bzw. frei: normales Fenster.</summary>
    public bool Topmost { get; init; } = true;
    /// <summary>Platz am Bildschirmrand reservieren (wie die Taskleiste).</summary>
    public bool Reserve { get; init; }
    /// <summary>left, right, top, bottom oder float (frei).</summary>
    public string Edge { get; init; } = "right";
    /// <summary>Position (Bildschirmpixel): beim Andocken die Lage entlang des Randes, frei die linke obere Ecke.</summary>
    public int? X { get; init; }
    public int? Y { get; init; }
    /// <summary>Gerätename des Bildschirms (z. B. \\.\DISPLAY1).</summary>
    public string Monitor { get; init; } = "";
    /// <summary>Hintergrundfarbe des Deck-Fensters (#RRGGBB): Ränder, Abstände und Ecken der Tasten.</summary>
    public string Color { get; init; } = "#000000";

    /// <summary>Farbe prüfen: nur #RRGGBB, sonst null.</summary>
    public static string? CleanColor(string? c) =>
        c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit) ? c.ToUpperInvariant() : null;

    /// <summary>Farbe als Win32-COLORREF (0x00BBGGRR).</summary>
    public uint ColorRef
    {
        get
        {
            var c = CleanColor(Color) ?? "#000000";
            uint rgb = Convert.ToUInt32(c[1..], 16);
            return ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
        }
    }

    public static readonly string[] Edges = ["left", "right", "top", "bottom", "float"];

    public static WindowSettings Parse(JsonNode? n)
    {
        var o = n as JsonObject;
        bool B(string k, bool def) => o?[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : def;
        int? I(string k) => o?[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        var edge = (string?)o?["edge"] ?? "right";
        return new WindowSettings
        {
            Show = B("show", true), Topmost = B("topmost", true), Reserve = B("reserve", false),
            Edge = Edges.Contains(edge) ? edge : "right", X = I("x"), Y = I("y"), Monitor = (string?)o?["monitor"] ?? "",
            Color = CleanColor((string?)o?["color"]) ?? "#000000",
        };
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["show"] = Show, ["topmost"] = Topmost, ["reserve"] = Reserve, ["edge"] = Edge };
        if (X is int x) o["x"] = x;
        if (Y is int y) o["y"] = y;
        if (Monitor.Length > 0) o["monitor"] = Monitor;
        if (Color != "#000000") o["color"] = Color;
        return o;
    }
}

/// <summary>
/// Fenster der virtuellen Decks. Alle Fenster laufen auf einem eigenen Thread („deck-windows“) mit Nachrichtenschleife.
/// Die Fenster nehmen keinen Fokus (WS_EX_NOACTIVATE): Ein Klick auf eine Taste lässt das aktive Programm aktiv.
/// Verschieben über den Griffbalken; beim Loslassen dockt das Fenster am nächsten Bildschirmrand an
/// (mit gedrückter Umschalttaste bleibt es frei stehen).
/// </summary>
public sealed class DeckWindows : IDisposable
{
    /// <summary>Taste gedrückt (down = true) bzw. losgelassen – Deck-Kennung, Position.</summary>
    public Action<string, int, bool>? KeyEvent;
    /// <summary>Fenster verschoben/angedockt – neue Einstellungen speichern.</summary>
    public Action<string, WindowSettings>? Moved;

    readonly string _baseDir;
    readonly int _deviceImageSize;
    readonly ConcurrentQueue<Action> _queue = new();
    readonly Dictionary<string, DeckWindow> _windows = new();
    readonly ManualResetEventSlim _ready = new();
    Thread? _thread;
    uint _threadId;
    bool _disposed;

    public DeckWindows(string baseDir, int deviceImageSize)
    {
        _baseDir = baseDir;
        _deviceImageSize = deviceImageSize;
    }

    public static bool Supported => OperatingSystem.IsWindows();

    readonly object _startLock = new();

    void Post(Action a)
    {
        if (!Supported || _disposed) return;
        lock (_startLock)
        {
            if (_thread == null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "deck-windows" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                _ready.Wait();
            }
        }
        _queue.Enqueue(a);
        W.PostThreadMessageW(_threadId, W.WM_APP_RUN, 0, 0);
    }

    void Loop()
    {
        try { W.SetThreadDpiAwarenessContext(-4); } catch { }   // pro Bildschirm DPI-bewusst (V2)
        _threadId = W.GetCurrentThreadId();
        W.PeekMessageW(out _, 0, 0, 0, 0);                       // Nachrichtenwarteschlange anlegen
        _ready.Set();
        while (W.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message == W.WM_APP_RUN)
            {
                while (_queue.TryDequeue(out var a))
                {
                    try { a(); } catch (Exception e) { Log.Error("Deck-Fenster: " + e.Message); }
                }
                continue;
            }
            W.TranslateMessage(ref msg);
            W.DispatchMessageW(ref msg);
        }
    }

    /// <summary>Fenster an die Decks anpassen: anlegen, ändern, schließen. Nur virtuelle Decks mit „anzeigen“.</summary>
    public void Sync(IEnumerable<(string id, string name, int rows, int cols, int keySize, WindowSettings settings)> decks)
    {
        var list = decks.ToList();
        Post(() =>
        {
            foreach (var id in _windows.Keys.Where(id => !list.Any(d => d.id == id && d.settings.Show)).ToList())
            {
                _windows[id].Destroy();
                _windows.Remove(id);
            }
            foreach (var d in list.Where(d => d.settings.Show))
            {
                if (!_windows.TryGetValue(d.id, out var w))
                    _windows[d.id] = w = new DeckWindow(this, d.id);
                w.Configure(d.name, d.rows, d.cols, d.keySize, d.settings);
            }
        });
    }

    /// <summary>Taste neu zeichnen (das Bild wird auf dem Fenster-Thread berechnet).</summary>
    public void SetKey(string deckId, int pos, JsonObject? look)
    {
        var copy = (JsonObject?)look?.DeepClone();
        Post(() => { if (_windows.TryGetValue(deckId, out var w)) w.SetKey(pos, copy); });
    }

    internal byte[] RenderKey(JsonObject? look, int size) =>
        Render.KeyBgra(look, size, _baseDir, (float)size / _deviceImageSize);

    // Tastenereignisse der Reihe nach abarbeiten (Drücken vor Loslassen), aber nicht auf dem Fenster-Thread
    Task _keyChain = Task.CompletedTask;
    readonly object _keyLock = new();

    internal void RaiseKey(string id, int pos, bool down)
    {
        lock (_keyLock)
            _keyChain = _keyChain.ContinueWith(_ =>
            {
                try { KeyEvent?.Invoke(id, pos, down); } catch (Exception e) { Log.Error("Deck-Taste: " + e.Message); }
            }, TaskScheduler.Default);
    }

    internal void RaiseMoved(string id, WindowSettings s) => Task.Run(() =>
    {
        try { Moved?.Invoke(id, s); } catch (Exception e) { Log.Error("Deck-Fenster speichern: " + e.Message); }
    });

    public void Dispose()
    {
        if (_disposed || _thread == null) { _disposed = true; return; }
        var done = new ManualResetEventSlim();
        Post(() =>
        {
            foreach (var w in _windows.Values) w.Destroy();
            _windows.Clear();
            W.PostQuitMessage(0);
            done.Set();
        });
        done.Wait(2000);
        _disposed = true;
    }
}

/// <summary>Ein Fenster eines virtuellen Decks (läuft nur auf dem Thread von <see cref="DeckWindows"/>).</summary>
sealed class DeckWindow
{
    const string ClassName = "BullDeckVirtualDeck";
    // Aussehen wie in der Tablet-App (BullDeck-tablet, DeckGridView): schwarzer Hintergrund, 8 dip Abstand,
    // gedrückte Taste mit weißem, abgerundetem Rahmen (3 dip) entlang der Tastenform
    // Hintergrund: einstellbar je Deck (WindowSettings.Color, Standard schwarz)
    uint Background => _s.ColorRef;
    const uint GripColor = 0x3C3C3C, GripLine = 0x8A8A8A;
    const int GapDip = 8, GripDip = 12, StripDip = 6, PressedDip = 3;
    const uint WM_APPBAR = W.WM_APP + 2;

    static W.WndProc? _proc;           // Verweis halten, sonst räumt der GC den Rückruf weg
    static readonly Dictionary<nint, DeckWindow> ByHandle = new();

    readonly DeckWindows _owner;
    readonly string _id;
    nint _hwnd;
    string _name = "";
    int _rows = 1, _cols = 1, _keyDip = 64;
    WindowSettings _s = new();
    readonly Dictionary<int, JsonObject?> _looks = new();
    readonly Dictionary<int, byte[]> _pixels = new();
    int _keyPx, _gap, _grip, _dpi = 96;
    bool _gripLeft;          // Griffbalken links (Deck breiter als hoch), sonst oben
    bool _appBar, _collapsed, _dragging;
    int _pressed;            // gedrückte Taste (0 = keine)
    W.POINT _dragOffset;
    int _hideTicks;

    public DeckWindow(DeckWindows owner, string id)
    {
        _owner = owner;
        _id = id;
    }

    // ------------------------------------------------------------------ Anlegen / Einstellungen

    public void Configure(string name, int rows, int cols, int keyDip, WindowSettings s)
    {
        bool geometry = _hwnd == 0 || rows != _rows || cols != _cols || keyDip != _keyDip || s != _s;
        _name = name; _rows = rows; _cols = cols; _keyDip = keyDip;
        var old = _s;
        _s = s;
        if (_hwnd == 0) Create();
        W.SetWindowTextW(_hwnd, "BullDeck – " + name);
        if (geometry)
        {
            if (old.Reserve != s.Reserve || old.Edge != s.Edge || old.Topmost != s.Topmost) RemoveAppBar();
            Layout();
        }
    }

    void Create()
    {
        if (_proc == null)
        {
            _proc = StaticProc;
            var wc = new W.WNDCLASSEXW
            {
                cbSize = Marshal.SizeOf<W.WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = W.GetModuleHandleW(null), hCursor = W.LoadCursorW(0, 32512 /* IDC_ARROW */), lpszClassName = ClassName,
            };
            W.RegisterClassExW(ref wc);
        }
        int ex = W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE | (_s.Topmost ? W.WS_EX_TOPMOST : 0);
        _hwnd = W.CreateWindowExW(ex, ClassName, "BullDeck – " + _name, W.WS_POPUP, 0, 0, 10, 10, 0, 0, W.GetModuleHandleW(null), 0);
        if (_hwnd == 0) throw new InvalidOperationException("Fenster konnte nicht angelegt werden");
        ByHandle[_hwnd] = this;
        _dpi = (int)W.GetDpiForWindow(_hwnd);
        W.SetTimer(_hwnd, 1, 250, 0);
    }

    public void Destroy()
    {
        if (_hwnd == 0) return;
        RemoveAppBar();
        W.KillTimer(_hwnd, 1);
        ByHandle.Remove(_hwnd);
        W.DestroyWindow(_hwnd);
        _hwnd = 0;
    }

    public void SetKey(int pos, JsonObject? look)
    {
        _looks[pos] = look;
        _pixels.Remove(pos);
        if (_hwnd != 0 && !_collapsed) W.InvalidateRect(_hwnd, KeyRect(pos), false);
    }

    // ------------------------------------------------------------------ Maße

    int Px(int dip) => Math.Max(1, (int)Math.Round(dip * _dpi / 96.0));

    (int w, int h) FullSize()
    {
        _keyPx = Px(_keyDip); _gap = Px(GapDip); _grip = Px(GripDip);
        _gripLeft = _cols > _rows;
        int w = _gap * 2 + _cols * _keyPx + (_cols - 1) * _gap + (_gripLeft ? _grip : 0);
        int h = _gap * 2 + _rows * _keyPx + (_rows - 1) * _gap + (_gripLeft ? 0 : _grip);
        return (w, h);
    }

    W.RECT KeyRect(int pos)
    {
        int r = (pos - 1) / _cols, c = (pos - 1) % _cols;
        int x = _gap + (_gripLeft ? _grip : 0) + c * (_keyPx + _gap);
        int y = _gap + (_gripLeft ? 0 : _grip) + r * (_keyPx + _gap);
        return new W.RECT { left = x, top = y, right = x + _keyPx, bottom = y + _keyPx };
    }

    int KeyAt(int x, int y)
    {
        for (int pos = 1; pos <= _rows * _cols; pos++)
        {
            var k = KeyRect(pos);
            if (x >= k.left && x < k.right && y >= k.top && y < k.bottom) return pos;
        }
        return 0;
    }

    bool InGrip(int x, int y) => _gripLeft ? x < _grip : y < _grip;

    /// <summary>Bildschirm (Gerätename) suchen; nicht vorhanden → Hauptbildschirm.</summary>
    static (W.RECT full, W.RECT work, string name) Monitor(string wanted, W.POINT? near = null)
    {
        nint h = 0;
        if (near is W.POINT p) h = W.MonitorFromPoint(p, 2 /* NEAREST */);
        else
        {
            W.EnumDisplayMonitors(0, 0, (m, _, _, _) =>
            {
                var i = Info(m);
                if (i.szDevice == wanted) { h = m; return false; }
                return true;
            }, 0);
            if (h == 0) h = W.MonitorFromPoint(new W.POINT(), 1 /* PRIMARY */);
        }
        var mi = Info(h);
        return (mi.rcMonitor, mi.rcWork, mi.szDevice);
    }

    static W.MONITORINFOEXW Info(nint m)
    {
        var mi = new W.MONITORINFOEXW { cbSize = Marshal.SizeOf<W.MONITORINFOEXW>() };
        W.GetMonitorInfoW(m, ref mi);
        return mi;
    }

    // ------------------------------------------------------------------ Platz, Andocken, Einklappen

    bool Docked => _s.Edge != "float";
    bool AutoHide => Docked && !_s.Topmost;

    /// <param name="allowCollapse">false = beim Aufklappen nicht gleich wieder einklappen.</param>
    void Layout(bool allowCollapse = true)
    {
        if (_hwnd == 0) return;
        var (full, work, _) = Monitor(_s.Monitor);
        // DPI des Zielbildschirms für die Größe
        var center = new W.POINT { x = (full.left + full.right) / 2, y = (full.top + full.bottom) / 2 };
        if (W.GetDpiForMonitor(W.MonitorFromPoint(center, 2), 0, out var dx, out _) == 0) _dpi = (int)dx;
        var (w, h) = FullSize();
        // Nicht größer als der Bildschirm
        w = Math.Min(w, full.right - full.left); h = Math.Min(h, full.bottom - full.top);

        int x, y;
        bool reserve = Docked && _s.Reserve && !AutoHide;
        var area = reserve ? full : work;
        switch (_s.Edge)
        {
            case "left": x = area.left; y = Along(_s.Y, area.top, area.bottom, h); break;
            case "right": x = area.right - w; y = Along(_s.Y, area.top, area.bottom, h); break;
            case "top": y = area.top; x = Along(_s.X, area.left, area.right, w); break;
            case "bottom": y = area.bottom - h; x = Along(_s.X, area.left, area.right, w); break;
            default:
                x = Math.Clamp(_s.X ?? work.right - w - 20, work.left, Math.Max(work.left, work.right - w));
                y = Math.Clamp(_s.Y ?? work.top + 20, work.top, Math.Max(work.top, work.bottom - h));
                break;
        }

        if (reserve)
        {
            var r = new W.RECT { left = x, top = y, right = x + w, bottom = y + h };
            r = ReserveSpace(r, full);
            x = r.left; y = r.top;
        }
        else RemoveAppBar();

        bool topmost = _s.Topmost || AutoHide;     // eingeklappter Streifen muss erreichbar bleiben
        W.SetWindowPos(_hwnd, topmost ? W.HWND_TOPMOST : W.HWND_NOTOPMOST, x, y, w, h, W.SWP_NOACTIVATE | W.SWP_SHOWWINDOW);
        _collapsed = false;
        _pixels.Clear();
        W.InvalidateRect(_hwnd, 0, true);
        if (AutoHide && allowCollapse) Collapse();
    }

    static int Along(int? wanted, int min, int max, int size) =>
        Math.Clamp(wanted ?? (min + max - size) / 2, min, Math.Max(min, max - size));

    /// <summary>Platz am Rand reservieren (AppBar). Gibt das Rechteck zurück, das Windows dafür freigibt.</summary>
    W.RECT ReserveSpace(W.RECT r, W.RECT monitor)
    {
        var abd = new W.APPBARDATA { cbSize = Marshal.SizeOf<W.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = WM_APPBAR };
        if (!_appBar) { W.SHAppBarMessage(0 /* ABM_NEW */, ref abd); _appBar = true; }
        int w = r.right - r.left, h = r.bottom - r.top;
        abd.uEdge = _s.Edge switch { "left" => 0, "top" => 1, "right" => 2, _ => 3 };
        abd.rc = _s.Edge switch
        {
            "left" => new W.RECT { left = monitor.left, right = monitor.left + w, top = monitor.top, bottom = monitor.bottom },
            "right" => new W.RECT { left = monitor.right - w, right = monitor.right, top = monitor.top, bottom = monitor.bottom },
            "top" => new W.RECT { left = monitor.left, right = monitor.right, top = monitor.top, bottom = monitor.top + h },
            _ => new W.RECT { left = monitor.left, right = monitor.right, top = monitor.bottom - h, bottom = monitor.bottom },
        };
        W.SHAppBarMessage(2 /* ABM_QUERYPOS */, ref abd);
        switch (abd.uEdge)
        {
            case 0: abd.rc.right = abd.rc.left + w; break;
            case 2: abd.rc.left = abd.rc.right - w; break;
            case 1: abd.rc.bottom = abd.rc.top + h; break;
            default: abd.rc.top = abd.rc.bottom - h; break;
        }
        W.SHAppBarMessage(3 /* ABM_SETPOS */, ref abd);
        // Lage entlang des Randes innerhalb des freigegebenen Streifens
        var res = abd.rc;
        if (abd.uEdge is 0 or 2) { res.top = Math.Clamp(r.top, abd.rc.top, Math.Max(abd.rc.top, abd.rc.bottom - h)); res.bottom = res.top + h; }
        else { res.left = Math.Clamp(r.left, abd.rc.left, Math.Max(abd.rc.left, abd.rc.right - w)); res.right = res.left + w; }
        return res;
    }

    void RemoveAppBar()
    {
        if (!_appBar || _hwnd == 0) return;
        var abd = new W.APPBARDATA { cbSize = Marshal.SizeOf<W.APPBARDATA>(), hWnd = _hwnd };
        W.SHAppBarMessage(1 /* ABM_REMOVE */, ref abd);
        _appBar = false;
    }

    /// <summary>Auf einen schmalen Streifen am Rand einklappen.</summary>
    void Collapse()
    {
        if (_collapsed || _dragging || _pressed != 0) return;
        W.GetWindowRect(_hwnd, out var r);
        int s = Px(StripDip);
        var n = _s.Edge switch
        {
            "left" => new W.RECT { left = r.left, top = r.top, right = r.left + s, bottom = r.bottom },
            "right" => new W.RECT { left = r.right - s, top = r.top, right = r.right, bottom = r.bottom },
            "top" => new W.RECT { left = r.left, top = r.top, right = r.right, bottom = r.top + s },
            _ => new W.RECT { left = r.left, top = r.bottom - s, right = r.right, bottom = r.bottom },
        };
        _collapsed = true;
        W.SetWindowPos(_hwnd, W.HWND_TOPMOST, n.left, n.top, n.right - n.left, n.bottom - n.top, W.SWP_NOACTIVATE);
        W.InvalidateRect(_hwnd, 0, true);
    }

    void Expand()
    {
        if (!_collapsed) return;
        _collapsed = false;
        _hideTicks = 0;
        Layout(allowCollapse: false);
    }

    void OnTimer()
    {
        if (!AutoHide || _collapsed || _dragging || _pressed != 0) { _hideTicks = 0; return; }
        W.GetCursorPos(out var p);
        W.GetWindowRect(_hwnd, out var r);
        bool inside = p.x >= r.left && p.x < r.right && p.y >= r.top && p.y < r.bottom;
        _hideTicks = inside ? 0 : _hideTicks + 1;
        if (_hideTicks >= 3) Collapse();      // ca. 0,75 s nachdem die Maus das Deck verlassen hat
    }

    // ------------------------------------------------------------------ Verschieben

    void EndDrag()
    {
        _dragging = false;
        W.ReleaseCapture();
        W.GetWindowRect(_hwnd, out var r);
        var mid = new W.POINT { x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2 };
        var (_, work, monName) = Monitor("", mid);
        bool free = (W.GetKeyState(0x10 /* VK_SHIFT */) & 0x8000) != 0;
        string edge;
        if (free) edge = "float";
        else
        {
            var d = new (string e, int dist)[]
            {
                ("left", r.left - work.left), ("right", work.right - r.right),
                ("top", r.top - work.top), ("bottom", work.bottom - r.bottom),
            };
            edge = d.MinBy(t => Math.Abs(t.dist)).e;
        }
        // Gemerkt wird die Lage entlang des Randes (bzw. bei frei die linke obere Ecke)
        _s = edge switch
        {
            "left" or "right" => _s with { Edge = edge, Y = r.top, Monitor = monName },
            "top" or "bottom" => _s with { Edge = edge, X = r.left, Monitor = monName },
            _ => _s with { Edge = edge, X = r.left, Y = r.top, Monitor = monName },
        };
        Layout();
        _owner.RaiseMoved(_id, _s);
    }

    // ------------------------------------------------------------------ Zeichnen

    void Paint()
    {
        var hdc = W.BeginPaint(_hwnd, out var ps);
        try
        {
            W.GetClientRect(_hwnd, out var cr);
            Fill(hdc, cr, _collapsed ? 0x7766BB : Background);
            if (_collapsed) return;
            // Griffbalken mit zwei Linien
            var g = _gripLeft ? new W.RECT { left = 0, top = 0, right = _grip, bottom = cr.bottom } : new W.RECT { left = 0, top = 0, right = cr.right, bottom = _grip };
            Fill(hdc, g, GripColor);
            int l = Px(1), len = Px(18);
            if (_gripLeft)
            {
                int cx = _grip / 2, cy = cr.bottom / 2;
                Fill(hdc, new W.RECT { left = cx - Px(2), top = cy - len / 2, right = cx - Px(2) + l, bottom = cy + len / 2 }, GripLine);
                Fill(hdc, new W.RECT { left = cx + Px(1), top = cy - len / 2, right = cx + Px(1) + l, bottom = cy + len / 2 }, GripLine);
            }
            else
            {
                int cx = cr.right / 2, cy = _grip / 2;
                Fill(hdc, new W.RECT { left = cx - len / 2, top = cy - Px(2), right = cx + len / 2, bottom = cy - Px(2) + l }, GripLine);
                Fill(hdc, new W.RECT { left = cx - len / 2, top = cy + Px(1), right = cx + len / 2, bottom = cy + Px(1) + l }, GripLine);
            }
            for (int pos = 1; pos <= _rows * _cols; pos++)
            {
                var k = KeyRect(pos);
                if (!W.IntersectRect(out _, ref k, ref ps.rcPaint)) continue;
                if (!_pixels.TryGetValue(pos, out var px))
                {
                    try { px = _owner.RenderKey(_looks.GetValueOrDefault(pos), _keyPx); }
                    catch (Exception e) { Log.Debug("Deck-Fenster zeichnen: " + e.Message); px = new byte[_keyPx * _keyPx * 4]; }
                    _pixels[pos] = px;
                }
                // gedrückt: weißer, abgerundeter Rahmen wie auf dem Tablet
                if (Background != 0) px = WithCorners(px, _keyPx, Background);
                Blit(hdc, k.left, k.top, _keyPx, pos == _pressed ? WithPressedFrame(px, _keyPx, Px(PressedDip)) : px);
            }
        }
        finally { W.EndPaint(_hwnd, ref ps); }
    }

    static void Fill(nint hdc, W.RECT r, uint rgb)
    {
        // COLORREF ist 0x00BBGGRR
        uint c = ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
        var br = W.CreateSolidBrush(c);
        W.FillRect(hdc, ref r, br);
        W.DeleteObject(br);
    }

    /// <summary>
    /// Kopie des Tastenbilds mit weißem Rahmen (Breite <paramref name="width"/>) entlang der abgerundeten
    /// Tastenform, geglättet. Entspricht dem Rahmen der gedrückten Taste in der Tablet-App.
    /// </summary>
    static byte[] WithPressedFrame(byte[] src, int size, int width)
    {
        var px = (byte[])src.Clone();
        float half = size / 2f, r = Render.CornerRadius(size);
        float ri = Math.Max(r - width, 0), hi = half - width;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float fx = x + 0.5f - half, fy = y + 0.5f - half;
                float cov = Math.Clamp(0.5f - RoundRectDist(fx, fy, half, r), 0, 1) - Math.Clamp(0.5f - RoundRectDist(fx, fy, hi, ri), 0, 1);
                if (cov <= 0) continue;
                int i = (y * size + x) * 4;
                for (int ch = 0; ch < 3; ch++) px[i + ch] = (byte)(px[i + ch] + (255 - px[i + ch]) * cov);
                px[i + 3] = 255;
            }
        return px;
    }

    /// <summary>
    /// Ecken außerhalb der abgerundeten Tastenform (im Tastenbild schwarz) in der Hintergrundfarbe
    /// <paramref name="colorRef"/> (0x00BBGGRR) einfärben, geglättet.
    /// </summary>
    static byte[] WithCorners(byte[] src, int size, uint colorRef)
    {
        var px = (byte[])src.Clone();
        byte r = (byte)(colorRef & 0xFF), g = (byte)((colorRef >> 8) & 0xFF), b = (byte)((colorRef >> 16) & 0xFF);
        float half = size / 2f, rad = Render.CornerRadius(size);
        int band = (int)MathF.Ceiling(rad) + 1;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                if ((x >= band && x < size - band) || (y >= band && y < size - band)) continue;   // nur die Ecken
                float cov = Math.Clamp(0.5f + RoundRectDist(x + 0.5f - half, y + 0.5f - half, half, rad), 0, 1);
                if (cov <= 0) continue;
                int i = (y * size + x) * 4;   // BGRA
                px[i] = (byte)(px[i] + (b - px[i]) * cov);
                px[i + 1] = (byte)(px[i + 1] + (g - px[i + 1]) * cov);
                px[i + 2] = (byte)(px[i + 2] + (r - px[i + 2]) * cov);
                px[i + 3] = 255;
            }
        return px;
    }

    /// <summary>Abstand eines Punkts (relativ zur Mitte) zum Rand eines abgerundeten Quadrats; negativ = innen.</summary>
    static float RoundRectDist(float x, float y, float half, float radius)
    {
        float qx = Math.Abs(x) - (half - radius), qy = Math.Abs(y) - (half - radius);
        float outside = MathF.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        return outside + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    static void Blit(nint hdc, int x, int y, int size, byte[] bgra)
    {
        var bi = new W.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<W.BITMAPINFOHEADER>(), biWidth = size, biHeight = -size,   // negativ = von oben nach unten
            biPlanes = 1, biBitCount = 32,
        };
        W.SetDIBitsToDevice(hdc, x, y, (uint)size, (uint)size, 0, 0, 0, (uint)size, bgra, ref bi, 0);
    }

    // ------------------------------------------------------------------ Nachrichten

    static nint StaticProc(nint hwnd, uint msg, nint wp, nint lp)
    {
        if (ByHandle.TryGetValue(hwnd, out var w))
        {
            try { return w.Proc(msg, wp, lp); }
            catch (Exception e) { Log.Error("Deck-Fenster: " + e.Message); }
        }
        return W.DefWindowProcW(hwnd, msg, wp, lp);
    }

    static int LoX(nint lp) => (short)((long)lp & 0xFFFF);
    static int HiY(nint lp) => (short)(((long)lp >> 16) & 0xFFFF);

    nint Proc(uint msg, nint wp, nint lp)
    {
        switch (msg)
        {
            case W.WM_MOUSEACTIVATE:
                return 3;   // MA_NOACTIVATE
            case W.WM_PAINT:
                Paint();
                return 0;
            case W.WM_ERASEBKGND:
                return 1;
            case W.WM_TIMER:
                OnTimer();
                return 0;
            case W.WM_MOUSEMOVE:
            {
                if (_collapsed) { Expand(); return 0; }
                if (_dragging)
                {
                    W.GetCursorPos(out var p);
                    W.SetWindowPos(_hwnd, 0, p.x - _dragOffset.x, p.y - _dragOffset.y, 0, 0, W.SWP_NOACTIVATE | W.SWP_NOSIZE | W.SWP_NOZORDER);
                }
                return 0;
            }
            case W.WM_LBUTTONDOWN:
            {
                if (_collapsed) { Expand(); return 0; }
                int x = LoX(lp), y = HiY(lp);
                if (InGrip(x, y))
                {
                    RemoveAppBar();
                    _dragging = true;
                    W.GetCursorPos(out var p);
                    W.GetWindowRect(_hwnd, out var r);
                    _dragOffset = new W.POINT { x = p.x - r.left, y = p.y - r.top };
                    W.SetCapture(_hwnd);
                    return 0;
                }
                int pos = KeyAt(x, y);
                if (pos > 0)
                {
                    _pressed = pos;
                    W.SetCapture(_hwnd);
                    W.InvalidateRect(_hwnd, KeyRect(pos), false);
                    _owner.RaiseKey(_id, pos, true);
                }
                return 0;
            }
            case W.WM_LBUTTONUP:
            {
                if (_dragging) { EndDrag(); return 0; }
                if (_pressed > 0)
                {
                    int pos = _pressed;
                    _pressed = 0;
                    W.ReleaseCapture();
                    W.InvalidateRect(_hwnd, KeyRect(pos), false);
                    _owner.RaiseKey(_id, pos, false);
                }
                return 0;
            }
            case W.WM_CAPTURECHANGED:
                if (_dragging) { _dragging = false; Layout(); }
                if (_pressed > 0)
                {
                    int pos = _pressed;
                    _pressed = 0;
                    W.InvalidateRect(_hwnd, KeyRect(pos), false);
                    _owner.RaiseKey(_id, pos, false);
                }
                return 0;
            case W.WM_DPICHANGED:
                _dpi = HiY(wp);
                if (!_dragging) Layout();
                return 0;
            case W.WM_DISPLAYCHANGE:
                Layout();
                return 0;
            case WM_APPBAR:
                if ((int)wp == 1 /* ABN_POSCHANGED */ && !_dragging) Layout();
                return 0;
            case W.WM_CLOSE:
                return 0;   // nur über die Einstellungen schließen
        }
        return W.DefWindowProcW(_hwnd, msg, wp, lp);
    }
}

/// <summary>Win32-Funktionen für die Deck-Fenster.</summary>
static class W
{
    public const uint WM_APP = 0x8000, WM_APP_RUN = WM_APP + 1;
    public const uint WM_CLOSE = 0x0010, WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014, WM_TIMER = 0x0113, WM_MOUSEMOVE = 0x0200,
        WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_MOUSEACTIVATE = 0x0021, WM_CAPTURECHANGED = 0x0215,
        WM_DPICHANGED = 0x02E0, WM_DISPLAYCHANGE = 0x007E;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public static readonly nint HWND_TOPMOST = -1, HWND_NOTOPMOST = -2;

    public delegate nint WndProc(nint hwnd, uint msg, nint wp, nint lp);
    public delegate bool MonitorEnumProc(nint hMonitor, nint hdc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public int cbSize; public uint style; public nint lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public nint hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public nint hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEXW
    {
        public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA { public int cbSize; public nint hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public nint lParam; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    const string U = "user32.dll", G = "gdi32.dll", K = "kernel32.dll";
    [DllImport(U)] public static extern int GetMessageW(out MSG m, nint hwnd, uint min, uint max);
    [DllImport(U)] public static extern bool PeekMessageW(out MSG m, nint hwnd, uint min, uint max, uint remove);
    [DllImport(U)] public static extern bool TranslateMessage(ref MSG m);
    [DllImport(U)] public static extern nint DispatchMessageW(ref MSG m);
    [DllImport(U)] public static extern bool PostThreadMessageW(uint thread, uint msg, nint wp, nint lp);
    [DllImport(U)] public static extern void PostQuitMessage(int code);
    [DllImport(K)] public static extern uint GetCurrentThreadId();
    [DllImport(K, CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);
    [DllImport(U)] public static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport(U)] public static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint mon, int type, out uint dpiX, out uint dpiY);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern nint CreateWindowExW(int ex, string cls, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport(U)] public static extern bool DestroyWindow(nint hwnd);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport(U)] public static extern nint DefWindowProcW(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport(U)] public static extern nint LoadCursorW(nint inst, int id);
    [DllImport(U)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport(U)] public static extern bool GetWindowRect(nint hwnd, out RECT r);
    [DllImport(U)] public static extern bool GetClientRect(nint hwnd, out RECT r);
    [DllImport(U)] public static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport(U)] public static extern bool InvalidateRect(nint hwnd, in RECT rect, bool erase);
    [DllImport(U)] public static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport(U)] public static extern bool KillTimer(nint hwnd, nint id);
    [DllImport(U)] public static extern bool GetCursorPos(out POINT p);
    [DllImport(U)] public static extern nint SetCapture(nint hwnd);
    [DllImport(U)] public static extern bool ReleaseCapture();
    [DllImport(U)] public static extern short GetKeyState(int vk);
    [DllImport(U)] public static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport(U)] public static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc proc, nint data);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(nint mon, ref MONITORINFOEXW mi);
    [DllImport(U)] public static extern nint BeginPaint(nint hwnd, out PAINTSTRUCT ps);
    [DllImport(U)] public static extern bool EndPaint(nint hwnd, ref PAINTSTRUCT ps);
    [DllImport(U)] public static extern int FillRect(nint hdc, ref RECT r, nint brush);
    [DllImport(U)] public static extern bool IntersectRect(out RECT dst, ref RECT a, ref RECT b);
    [DllImport(G)] public static extern nint CreateSolidBrush(uint color);
    [DllImport(G)] public static extern bool DeleteObject(nint obj);
    [DllImport(G)] public static extern int SetDIBitsToDevice(nint hdc, int x, int y, uint w, uint h, int sx, int sy, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("shell32.dll")] public static extern nint SHAppBarMessage(uint msg, ref APPBARDATA data);
}
