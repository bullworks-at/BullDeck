using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>
/// Eingebaute Aktionen im Format des „OpenDeck Starter Pack“ – gleiche UUIDs und gleiche Einstellungen,
/// damit eine Taste in config.json genauso aussieht wie in OpenDeck:
/// <code>"plugin": { "uuid": "com.amansprojects.starterpack.runcommand", "settings": { "down": "notepad", "up": "", ... } }</code>
/// „down“ läuft beim Drücken, „up“ beim Loslassen. Ist das echte Starter-Pack-Plugin installiert, übernimmt es.
/// </summary>
public static class StarterPack
{
    public const string RunCommand = "com.amansprojects.starterpack.runcommand";
    public const string OpenUrl = "com.amansprojects.starterpack.openurl";
    public const string InputSimulation = "com.amansprojects.starterpack.inputsimulation";

    /// <summary>Name in der Oberfläche und kurzer Standard-Anzeigetext der Taste.</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, string Label)> Actions = new Dictionary<string, (string, string)>
    {
        [RunCommand] = ("Programm/Befehl starten", "Befehl"),
        [OpenUrl] = ("Webseite öffnen", "Webseite"),
        [InputSimulation] = ("Eingabe simulieren", "Eingabe"),
    };

    public static bool Handles(string? uuid) => uuid != null && Actions.ContainsKey(uuid);

    static readonly object InputGate = new();
    static Task _inputQueue = Task.CompletedTask;

    /// <summary>
    /// Taste gedrückt (down) und/oder losgelassen (up). showOutput bekommt die Ausgabe eines Befehls („Ausgabe auf der Taste“).
    /// Eingaben laufen streng nacheinander, damit z. B. „Strg drücken“ (down) vor „Strg loslassen“ (up) kommt.
    /// </summary>
    public static void Run(string uuid, JsonObject settings, bool down, bool up, Action<string> showOutput)
    {
        var values = new[] { down ? Text(settings, "down") : null, up ? Text(settings, "up") : null }
            .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList();
        foreach (var value in values)
        {
            switch (uuid)
            {
                case RunCommand: _ = Safe(uuid, () => Command(value, settings, showOutput)); break;
                case OpenUrl: _ = Safe(uuid, () => { Process.Start(new ProcessStartInfo(value) { UseShellExecute = true }); return Task.CompletedTask; }); break;
                case InputSimulation:
                    lock (InputGate) _inputQueue = _inputQueue.ContinueWith(_ => Safe(uuid, () => { Execute(Parse(value)); return Task.CompletedTask; })).Unwrap();
                    break;
            }
        }
    }

    static async Task Safe(string uuid, Func<Task> work)
    {
        try { await Task.Run(work); }
        catch (Exception e) { Log.Warn($"{Actions[uuid].Name}: {e.Message}"); }
    }

    static string? Text(JsonObject s, string key) => s[key] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;

    // ------------------------------------------------------------------ Run Command

    /// <summary>
    /// Hat cmd den Befehl nicht gefunden? Meist Code 9009; bei umgeleiteter Ausgabe meldet cmd aber auch Code 1
    /// mit „… ist entweder falsch geschrieben oder konnte nicht gefunden werden“ bzw. „… is not recognized …“.
    /// </summary>
    internal static bool CommandNotFound(int exitCode, string output) =>
        exitCode == 9009 || (exitCode != 0 &&
            (output.Contains("konnte nicht gefunden werden", StringComparison.OrdinalIgnoreCase) ||
             output.Contains("is not recognized as an internal or external command", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Wie OpenDeck: „cmd /C …“ im Benutzerordner, Ausgabe optional in eine Datei und/oder auf die Taste.</summary>
    static async Task Command(string value, JsonObject settings, Action<string> showOutput)
    {
        // Läuft das Programm schon (reiner Programmaufruf wie „outlook.exe“), nur nach vorne holen statt neu öffnen
        if (ProgramName(value) is { } running && WindowFocus.Activate([running]))
        {
            Log.Info($"„{running}“ läuft bereits – nach vorne geholt");
            return;
        }
        // Ordner, der schon in einem Explorer-Fenster offen ist: dieses nach vorne holen
        var folder = value.Trim().Trim('"');
        if (folder.Length > 1 && folder.IndexOfAny(['&', '|', '<', '>']) < 0 && Directory.Exists(folder) && WindowFocus.ActivateExplorerFolder(folder))
        {
            Log.Info($"Ordner „{folder}“ ist schon offen – nach vorne geholt");
            return;
        }
        // Neu geöffnete Fenster nach vorne holen – ein Tastendruck am Deck zählt für Windows nicht als Eingabe
        WindowFocus.BringNewWindowToFront(WindowFocus.Snapshot(), ProgramName(value) ?? Path.GetFileNameWithoutExtension(SplitProgram(value).program));
        var psi = new ProcessStartInfo("cmd.exe")
        {
            Arguments = "/C " + value,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        using var p = new Process { StartInfo = psi };
        var output = new StringBuilder();
        void Collect(object _, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.AppendLine(e.Data); }
        p.OutputDataReceived += Collect;
        p.ErrorDataReceived += Collect;
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        string text;
        lock (output) text = output.ToString();
        // „Befehl nicht gefunden“: Programme wie outlook.exe stehen nicht im PATH, sind Windows aber
        // über „App Paths“ bekannt (wie bei Win+R). Dann wie Win+R über die Shell starten.
        if (CommandNotFound(p.ExitCode, text) && value.IndexOfAny(['&', '|', '<', '>']) < 0 && SplitProgram(value) is var (program, args) && program.Length > 0)
        {
            try
            {
                Process.Start(new ProcessStartInfo(program, args)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                })?.Dispose();
                Log.Info($"Befehl „{program}“ über die Windows-Shell gestartet");
                return;
            }
            catch (System.ComponentModel.Win32Exception e) { Log.Warn($"Befehl „{value}“ nicht gefunden: {e.Message}"); }
        }
        else if (p.ExitCode != 0) Log.Warn($"Befehl „{value}“ endete mit Code {p.ExitCode}: {text.Trim()}");
        if (Text(settings, "file") is { Length: > 0 } file) await File.WriteAllTextAsync(file, text);
        if (settings["show"] is JsonValue sv && sv.TryGetValue<bool>(out var show) && show) showOutput(text.Trim());
    }

    /// <summary>„outlook.exe /select x“ → (outlook.exe, /select x); „"C:\Pfad mit Leer\a.exe" -x“ → (C:\Pfad mit Leer\a.exe, -x).</summary>
    /// <summary>
    /// Prozessname, wenn der Befehl nur ein Programm startet (ohne Argumente und ohne cmd-Zeichen),
    /// z. B. „outlook.exe“ → „outlook“, „"C:\Programme\x\y.exe"“ → „y“. Sonst null.
    /// </summary>
    public static string? ProgramName(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.IndexOfAny(['&', '|', '<', '>']) >= 0) return null;
        var (program, args) = SplitProgram(command);
        if (args.Length > 0 || program.Length == 0) return null;
        var ext = Path.GetExtension(program);
        if (ext.Length > 0 && !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return null;   // z. B. .bat, .lnk, .docx
        var name = Path.GetFileNameWithoutExtension(program);
        return name.Length > 0 ? name : null;
    }

    public static (string program, string args) SplitProgram(string command)
    {
        var c = command.Trim();
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 0 ? (c[1..end], c[(end + 1)..].Trim()) : (c.Trim('"'), "");
        }
        int sp = c.IndexOf(' ');
        return sp < 0 ? (c, "") : (c[..sp], c[(sp + 1)..].Trim());
    }

    // ------------------------------------------------------------------ Simulate Input

    // Syntax wie OpenDeck (Bibliothek „enigo“, RON-Format), z. B.
    //   [t("Hallo"), k(ctrl,p), k(uni('a')), k(ctrl,r), m(10,10,r), s(5), b(l)]
    public enum Dir { Click, Press, Release }
    public abstract record Token;
    public sealed record TextToken(string Text) : Token;
    public sealed record KeyToken(ushort Vk, bool Extended, string? Char, Dir Dir) : Token;
    public sealed record RawToken(ushort Scan, Dir Dir) : Token;
    public sealed record ButtonToken(string Button, Dir Dir) : Token;
    public sealed record MoveToken(int X, int Y, bool Relative) : Token;
    public sealed record ScrollToken(int Length, bool Horizontal, bool Smooth) : Token;
    public sealed record CheckToken : Token;     // Location/MainDisplay: prüfen nur, tun nichts

    /// <summary>Eingabe zerlegen. Wirft FormatException mit verständlicher Meldung.</summary>
    public static List<Token> Parse(string text)
    {
        var r = new Ron(text);
        var list = new List<Token>();
        r.Expect('[');
        while (!r.Eat(']'))
        {
            list.Add(ParseToken(r));
            if (!r.Eat(',')) { r.Expect(']'); break; }
        }
        if (!r.AtEnd) throw r.Error("Nach „]“ darf nichts mehr folgen");
        return list;
    }

    static Token ParseToken(Ron r)
    {
        var name = r.Ident();
        r.Expect('(');
        Token t;
        switch (name)
        {
            case "Text" or "T" or "t": t = new TextToken(r.Str()); break;
            case "Key" or "K" or "k":
            {
                var (vk, ext, ch) = ParseKey(r);
                t = new KeyToken(vk, ext, ch, OptDir(r));
                break;
            }
            case "Raw" or "R" or "r": t = new RawToken(checked((ushort)r.Int()), OptDir(r)); break;
            case "Button" or "B" or "b":
            {
                var b = r.Ident();
                var button = b switch
                {
                    "Left" or "L" or "l" => "left", "Middle" or "M" or "m" => "middle", "Right" or "R" or "r" => "right",
                    "Back" or "B" or "b" => "back", "Forward" or "F" or "f" => "forward",
                    "ScrollUp" or "SU" or "su" => "scrollup", "ScrollDown" or "SD" or "sd" => "scrolldown",
                    "ScrollLeft" or "SL" or "sl" => "scrollleft", "ScrollRight" or "SR" or "sr" => "scrollright",
                    _ => throw r.Error($"Unbekannte Maustaste „{b}“"),
                };
                t = new ButtonToken(button, OptDir(r));
                break;
            }
            case "MoveMouse" or "M" or "m":
            {
                int x = checked((int)r.Int()); r.Expect(','); int y = checked((int)r.Int());
                bool rel = false;
                if (r.Eat(',') && !r.Peek(')'))
                    rel = r.Ident() switch
                    {
                        "Abs" or "A" or "a" => false, "Rel" or "R" or "r" => true,
                        var c => throw r.Error($"Unbekannte Koordinate „{c}“ (Abs oder Rel)"),
                    };
                t = new MoveToken(x, y, rel);
                break;
            }
            case "Scroll" or "S" or "s" or "SmoothScroll" or "SS" or "ss":
            {
                int len = checked((int)r.Int());
                bool horizontal = false;
                if (r.Eat(',') && !r.Peek(')'))
                    horizontal = r.Ident() switch
                    {
                        "Horizontal" or "H" or "h" => true, "Vertical" or "V" or "v" => false,
                        var a => throw r.Error($"Unbekannte Richtung „{a}“ (Horizontal oder Vertical)"),
                    };
                t = new ScrollToken(len, horizontal, name is "SmoothScroll" or "SS" or "ss");
                break;
            }
            case "Location" or "L" or "l" or "MainDisplay" or "D" or "d":
                r.Int(); r.Expect(','); r.Int(); t = new CheckToken(); break;
            default: throw r.Error($"Unbekannter Befehl „{name}“");
        }
        r.Eat(',');                 // RON erlaubt ein Komma am Ende
        r.Expect(')');
        return t;
    }

    static (ushort vk, bool ext, string? ch) ParseKey(Ron r)
    {
        var name = r.Ident();
        if (name is "Unicode" or "uni" or "Uni" or "Char" or "char")
        {
            r.Expect('('); var c = r.Chr(); r.Expect(')');
            return (0, false, c);
        }
        if (name == "Other")
        {
            r.Expect('('); var v = r.Int(); r.Expect(')');
            if (v is < 0 or > ushort.MaxValue) throw r.Error("Other(…) muss unter Windows zwischen 0 und 65535 liegen");
            return ((ushort)v, false, null);
        }
        if (Keys.TryGetValue(name, out var k)) return (k.Vk, k.Extended, null);
        throw r.Error($"Unbekannte Taste „{name}“");
    }

    static Dir OptDir(Ron r)
    {
        if (!r.Eat(',') || r.Peek(')')) return Dir.Click;
        var d = r.Ident();
        return d switch
        {
            "Press" or "P" or "p" or "Pressed" or "pressed" => Dir.Press,
            "Release" or "R" or "r" or "Released" or "released" => Dir.Release,
            "Click" or "C" or "c" or "Clicked" or "clicked" => Dir.Click,
            _ => throw r.Error($"Unbekannte Richtung „{d}“ (p, r oder c)"),
        };
    }

    static void Execute(List<Token> tokens)
    {
        foreach (var t in tokens)
        {
            switch (t)
            {
                case TextToken x: Input.Type(x.Text); break;
                case KeyToken { Char: { } c } x:
                {
                    // Zeichen über das Tastaturlayout auf eine Taste abbilden; geht das nicht, als Text tippen (wie enigo)
                    short vk = c.Length == 1 ? Input.VkForChar(c[0]) : (short)-1;
                    if (vk < 0) { if (x.Dir != Dir.Release) Input.Type(c); }
                    else Input.KeyEvent((ushort)(vk & 0xFF), false, x.Dir != Dir.Release, x.Dir != Dir.Press);
                    break;
                }
                case KeyToken x: Input.KeyEvent(x.Vk, x.Extended, x.Dir != Dir.Release, x.Dir != Dir.Press); break;
                case RawToken x: Input.ScanEvent(x.Scan, x.Dir != Dir.Release, x.Dir != Dir.Press); break;
                case ButtonToken x:
                    switch (x.Button)
                    {
                        case "scrollup": if (x.Dir != Dir.Release) Input.Wheel(-120, false); break;
                        case "scrolldown": if (x.Dir != Dir.Release) Input.Wheel(120, false); break;
                        case "scrollleft": if (x.Dir != Dir.Release) Input.Wheel(-120, true); break;
                        case "scrollright": if (x.Dir != Dir.Release) Input.Wheel(120, true); break;
                        default: Input.MouseButton(x.Button, x.Dir != Dir.Release, x.Dir != Dir.Press); break;
                    }
                    break;
                case MoveToken x: Input.MoveMouse(x.X, x.Y, x.Relative); break;
                case ScrollToken x: Input.Wheel(x.Smooth ? x.Length : checked(x.Length * 120), x.Horizontal); break;
            }
        }
    }

    /// <summary>Tastennamen wie in enigo (unter Windows verfügbare), mit virtuellem Tastencode und „erweiterter Taste“.</summary>
    static readonly Dictionary<string, (ushort Vk, bool Extended)> Keys = new(StringComparer.Ordinal)
    {
        ["LButton"] = (0x01, false), ["RButton"] = (0x02, false), ["Cancel"] = (0x03, false), ["MButton"] = (0x04, false),
        ["XButton1"] = (0x05, false), ["XButton2"] = (0x06, false), ["Backspace"] = (0x08, false), ["Tab"] = (0x09, false),
        ["Clear"] = (0x0C, false), ["Return"] = (0x0D, false), ["NumpadEnter"] = (0x0D, true), ["Shift"] = (0x10, false),
        ["Control"] = (0x11, false), ["ctrl"] = (0x11, false), ["Alt"] = (0x12, false), ["Option"] = (0x12, false),
        ["Pause"] = (0x13, true), ["CapsLock"] = (0x14, false), ["Hangeul"] = (0x15, false), ["Hangul"] = (0x15, false),
        ["Kana"] = (0x15, false), ["IMEOn"] = (0x16, false), ["Junja"] = (0x17, false), ["Final"] = (0x18, false),
        ["Hanja"] = (0x19, false), ["Kanji"] = (0x19, false), ["IMEOff"] = (0x1A, false), ["Escape"] = (0x1B, false),
        ["Convert"] = (0x1C, false), ["NonConvert"] = (0x1D, false), ["Accept"] = (0x1E, false), ["ModeChange"] = (0x1F, false),
        ["Space"] = (0x20, false), ["PageUp"] = (0x21, true), ["PageDown"] = (0x22, true), ["End"] = (0x23, true),
        ["Home"] = (0x24, true), ["LeftArrow"] = (0x25, true), ["ArrowLeft"] = (0x25, true), ["UpArrow"] = (0x26, true),
        ["ArrowUp"] = (0x26, true), ["RightArrow"] = (0x27, true), ["ArrowRight"] = (0x27, true), ["DownArrow"] = (0x28, true),
        ["ArrowDown"] = (0x28, true), ["Select"] = (0x29, false), ["Print"] = (0x2A, false), ["Execute"] = (0x2B, false),
        ["PrintScr"] = (0x2C, true), ["Snapshot"] = (0x2C, true), ["Insert"] = (0x2D, true), ["Delete"] = (0x2E, true),
        ["Help"] = (0x2F, false), ["Num0"] = (0x30, false), ["Num1"] = (0x31, false), ["Num2"] = (0x32, false),
        ["Num3"] = (0x33, false), ["Num4"] = (0x34, false), ["Num5"] = (0x35, false), ["Num6"] = (0x36, false),
        ["Num7"] = (0x37, false), ["Num8"] = (0x38, false), ["Num9"] = (0x39, false), ["A"] = (0x41, false),
        ["B"] = (0x42, false), ["C"] = (0x43, false), ["D"] = (0x44, false), ["E"] = (0x45, false),
        ["F"] = (0x46, false), ["G"] = (0x47, false), ["H"] = (0x48, false), ["I"] = (0x49, false),
        ["J"] = (0x4A, false), ["K"] = (0x4B, false), ["L"] = (0x4C, false), ["M"] = (0x4D, false),
        ["N"] = (0x4E, false), ["O"] = (0x4F, false), ["P"] = (0x50, false), ["Q"] = (0x51, false),
        ["R"] = (0x52, false), ["S"] = (0x53, false), ["T"] = (0x54, false), ["U"] = (0x55, false),
        ["V"] = (0x56, false), ["W"] = (0x57, false), ["X"] = (0x58, false), ["Y"] = (0x59, false),
        ["Z"] = (0x5A, false), ["Super"] = (0x5B, false), ["Command"] = (0x5B, false), ["cmd"] = (0x5B, false),
        ["Windows"] = (0x5B, false), ["Meta"] = (0x5B, false), ["LWin"] = (0x5B, false), ["RWin"] = (0x5C, false),
        ["Apps"] = (0x5D, false), ["Sleep"] = (0x5F, false), ["Numpad0"] = (0x60, false), ["Numpad1"] = (0x61, false),
        ["Numpad2"] = (0x62, false), ["Numpad3"] = (0x63, false), ["Numpad4"] = (0x64, false), ["Numpad5"] = (0x65, false),
        ["Numpad6"] = (0x66, false), ["Numpad7"] = (0x67, false), ["Numpad8"] = (0x68, false), ["Numpad9"] = (0x69, false),
        ["Multiply"] = (0x6A, false), ["Add"] = (0x6B, false), ["Separator"] = (0x6C, false), ["Subtract"] = (0x6D, false),
        ["Decimal"] = (0x6E, false), ["Divide"] = (0x6F, true), ["F1"] = (0x70, false), ["F2"] = (0x71, false),
        ["F3"] = (0x72, false), ["F4"] = (0x73, false), ["F5"] = (0x74, false), ["F6"] = (0x75, false),
        ["F7"] = (0x76, false), ["F8"] = (0x77, false), ["F9"] = (0x78, false), ["F10"] = (0x79, false),
        ["F11"] = (0x7A, false), ["F12"] = (0x7B, false), ["F13"] = (0x7C, false), ["F14"] = (0x7D, false),
        ["F15"] = (0x7E, false), ["F16"] = (0x7F, false), ["F17"] = (0x80, false), ["F18"] = (0x81, false),
        ["F19"] = (0x82, false), ["F20"] = (0x83, false), ["F21"] = (0x84, false), ["F22"] = (0x85, false),
        ["F23"] = (0x86, false), ["F24"] = (0x87, false), ["NavigationView"] = (0x88, false), ["NavigationMenu"] = (0x89, false),
        ["NavigationUp"] = (0x8A, false), ["NavigationDown"] = (0x8B, false), ["NavigationLeft"] = (0x8C, false), ["NavigationRight"] = (0x8D, false),
        ["NavigationAccept"] = (0x8E, false), ["NavigationCancel"] = (0x8F, false), ["Numlock"] = (0x90, true), ["NumLock"] = (0x90, true),
        ["Scroll"] = (0x91, false), ["OEMFJJisho"] = (0x92, false), ["OEMNECEqual"] = (0x92, false), ["OEMFJMasshou"] = (0x93, false),
        ["OEMFJTouroku"] = (0x94, false), ["OEMFJLoya"] = (0x95, false), ["OEMFJRoya"] = (0x96, false), ["LShift"] = (0xA0, false),
        ["ShiftLeft"] = (0xA0, false), ["RShift"] = (0xA1, false), ["ShiftRight"] = (0xA1, false), ["LControl"] = (0xA2, false),
        ["ControlLeft"] = (0xA2, false), ["RControl"] = (0xA3, true), ["ControlRight"] = (0xA3, true), ["LMenu"] = (0xA4, false),
        ["RMenu"] = (0xA5, true), ["BrowserBack"] = (0xA6, false), ["BrowserForward"] = (0xA7, false), ["BrowserRefresh"] = (0xA8, false),
        ["BrowserStop"] = (0xA9, false), ["BrowserSearch"] = (0xAA, false), ["BrowserFavorites"] = (0xAB, false), ["BrowserHome"] = (0xAC, false),
        ["VolumeMute"] = (0xAD, false), ["VolumeDown"] = (0xAE, false), ["VolumeUp"] = (0xAF, false), ["MediaNextTrack"] = (0xB0, false),
        ["MediaPrevTrack"] = (0xB1, false), ["MediaStop"] = (0xB2, false), ["MediaPlayPause"] = (0xB3, false), ["LaunchMail"] = (0xB4, false),
        ["LaunchMediaSelect"] = (0xB5, false), ["LaunchApp1"] = (0xB6, false), ["LaunchApp2"] = (0xB7, false), ["OEM1"] = (0xBA, false),
        ["OEMPlus"] = (0xBB, false), ["OEMComma"] = (0xBC, false), ["OEMMinus"] = (0xBD, false), ["OEMPeriod"] = (0xBE, false),
        ["OEM2"] = (0xBF, false), ["OEM3"] = (0xC0, false), ["AbntC1"] = (0xC1, false), ["AbntC2"] = (0xC2, false),
        ["GamepadA"] = (0xC3, false), ["GamepadB"] = (0xC4, false), ["GamepadX"] = (0xC5, false), ["GamepadY"] = (0xC6, false),
        ["GamepadRightShoulder"] = (0xC7, false), ["GamepadLeftShoulder"] = (0xC8, false), ["GamepadLeftTrigger"] = (0xC9, false), ["GamepadRightTrigger"] = (0xCA, false),
        ["GamepadDPadUp"] = (0xCB, false), ["GamepadDPadDown"] = (0xCC, false), ["GamepadDPadLeft"] = (0xCD, false), ["GamepadDPadRight"] = (0xCE, false),
        ["GamepadMenu"] = (0xCF, false), ["GamepadView"] = (0xD0, false), ["GamepadLeftThumbstickButton"] = (0xD1, false), ["GamepadRightThumbstickButton"] = (0xD2, false),
        ["GamepadLeftThumbstickUp"] = (0xD3, false), ["GamepadLeftThumbstickDown"] = (0xD4, false), ["GamepadLeftThumbstickRight"] = (0xD5, false), ["GamepadLeftThumbstickLeft"] = (0xD6, false),
        ["GamepadRightThumbstickUp"] = (0xD7, false), ["GamepadRightThumbstickDown"] = (0xD8, false), ["GamepadRightThumbstickRight"] = (0xD9, false), ["GamepadRightThumbstickLeft"] = (0xDA, false),
        ["OEM4"] = (0xDB, false), ["OEM5"] = (0xDC, false), ["OEM6"] = (0xDD, false), ["OEM7"] = (0xDE, false),
        ["OEM8"] = (0xDF, false), ["OEMAx"] = (0xE1, false), ["OEM102"] = (0xE2, false), ["IcoHelp"] = (0xE3, false),
        ["Ico00"] = (0xE4, false), ["Processkey"] = (0xE5, false), ["IcoClear"] = (0xE6, false), ["Packet"] = (0xE7, false),
        ["OEMReset"] = (0xE9, false), ["OEMJump"] = (0xEA, false), ["OEMPA1"] = (0xEB, false), ["OEMPA2"] = (0xEC, false),
        ["OEMPA3"] = (0xED, false), ["OEMWsctrl"] = (0xEE, false), ["OEMCusel"] = (0xEF, false), ["DBEAlphanumeric"] = (0xF0, false),
        ["OEMAttn"] = (0xF0, false), ["DBEKatakana"] = (0xF1, false), ["OEMFinish"] = (0xF1, false), ["DBEHiragana"] = (0xF2, false),
        ["OEMCopy"] = (0xF2, false), ["DBESBCSChar"] = (0xF3, false), ["OEMAuto"] = (0xF3, false), ["DBESChar"] = (0xF4, false),
        ["OEMEnlw"] = (0xF4, false), ["DBERoman"] = (0xF5, false), ["OEMBacktab"] = (0xF5, false), ["Attn"] = (0xF6, false),
        ["DBENoRoman"] = (0xF6, false), ["Crsel"] = (0xF7, false), ["DBEEnterWordRegisterMode"] = (0xF7, false), ["DBEEnterIMEConfigMode"] = (0xF8, false),
        ["Exsel"] = (0xF8, false), ["DBEFlushString"] = (0xF9, false), ["Ereof"] = (0xF9, false), ["DBECodeinput"] = (0xFA, false),
        ["Play"] = (0xFA, false), ["DBENoCodepoint"] = (0xFB, false), ["Zoom"] = (0xFB, false), ["DBEDetermineString"] = (0xFC, false),
        ["NoName"] = (0xFC, false), ["DBEEnterDLGConversionMode"] = (0xFD, false), ["PA1"] = (0xFD, false), ["OEMClear"] = (0xFE, false),
        ["None"] = (0xFF, false),
    };

    /// <summary>Kleiner Leser für das RON-Format (Rust Object Notation), so weit es für Eingaben nötig ist.</summary>
    sealed class Ron(string s)
    {
        int _i;

        public FormatException Error(string message) => new($"{message} (bei Zeichen {Math.Min(_i, s.Length) + 1})");

        void Ws()
        {
            while (_i < s.Length)
            {
                if (char.IsWhiteSpace(s[_i])) _i++;
                else if (s.AsSpan(_i).StartsWith("//")) { while (_i < s.Length && s[_i] != '\n') _i++; }
                else if (s.AsSpan(_i).StartsWith("/*"))
                {
                    var end = s.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                    _i = end < 0 ? s.Length : end + 2;
                }
                else break;
            }
        }

        public bool AtEnd { get { Ws(); return _i >= s.Length; } }
        public bool Peek(char c) { Ws(); return _i < s.Length && s[_i] == c; }
        public bool Eat(char c) { if (!Peek(c)) return false; _i++; return true; }
        public void Expect(char c) { if (!Eat(c)) throw Error(_i >= s.Length ? $"„{c}“ fehlt am Ende" : $"„{c}“ erwartet statt „{s[_i]}“"); }

        public string Ident()
        {
            Ws();
            int start = _i;
            while (_i < s.Length && (char.IsAsciiLetterOrDigit(s[_i]) || s[_i] == '_')) _i++;
            if (start == _i) throw Error("Name erwartet");
            return s[start.._i];
        }

        public long Int()
        {
            Ws();
            int start = _i;
            bool neg = false;
            if (_i < s.Length && (s[_i] == '-' || s[_i] == '+')) { neg = s[_i] == '-'; _i++; }
            int radix = 10;
            if (s.AsSpan(_i).StartsWith("0x")) { radix = 16; _i += 2; }
            else if (s.AsSpan(_i).StartsWith("0b")) { radix = 2; _i += 2; }
            else if (s.AsSpan(_i).StartsWith("0o")) { radix = 8; _i += 2; }
            int digits = _i;
            while (_i < s.Length && (char.IsAsciiHexDigit(s[_i]) || s[_i] == '_')) _i++;
            var num = s[digits.._i].Replace("_", "");
            if (num.Length == 0) { _i = start; throw Error("Zahl erwartet"); }
            try
            {
                long v = radix == 10 ? long.Parse(num, NumberStyles.None, CultureInfo.InvariantCulture) : Convert.ToInt64(num, radix);
                return neg ? -v : v;
            }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { _i = start; throw Error("Ungültige Zahl"); }
        }

        public string Str()
        {
            Expect('"');
            var sb = new StringBuilder();
            while (true)
            {
                if (_i >= s.Length) throw Error("Text ohne schließendes \"");
                char c = s[_i++];
                if (c == '"') return sb.ToString();
                if (c == '\\') sb.Append(Escape()); else sb.Append(c);
            }
        }

        public string Chr()
        {
            Expect('\'');
            if (_i >= s.Length) throw Error("Zeichen erwartet");
            string c;
            if (s[_i] == '\\') { _i++; c = Escape(); }
            else if (char.IsHighSurrogate(s[_i]) && _i + 1 < s.Length) { c = s.Substring(_i, 2); _i += 2; }
            else c = s[_i++].ToString();
            if (_i >= s.Length || s[_i] != '\'') throw Error("Genau ein Zeichen zwischen ' ' erwartet");
            _i++;
            return c;
        }

        string Escape()
        {
            if (_i >= s.Length) throw Error("Unvollständige Escape-Sequenz");
            char e = s[_i++];
            switch (e)
            {
                case 'n': return "\n";
                case 'r': return "\r";
                case 't': return "\t";
                case '0': return "\0";
                case '\\': return "\\";
                case '"': return "\"";
                case '\'': return "'";
                case 'x':
                    if (_i + 2 > s.Length) throw Error("\\x braucht zwei Hex-Ziffern");
                    var hx = s.Substring(_i, 2); _i += 2;
                    return ((char)Convert.ToInt32(hx, 16)).ToString();
                case 'u':
                {
                    if (_i >= s.Length || s[_i] != '{') throw Error("\\u{…} erwartet");
                    var end = s.IndexOf('}', _i);
                    if (end < 0) throw Error("\\u{…} ohne }");
                    var code = Convert.ToInt32(s[(_i + 1)..end], 16);
                    _i = end + 1;
                    return char.ConvertFromUtf32(code);
                }
                default: throw Error($"Unbekannte Escape-Sequenz \\{e}");
            }
        }
    }
}
