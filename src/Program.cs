using System.Runtime.InteropServices;
using BullDeck;

static class Program
{
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);

    static int Main(string[] args)
    {
        // Pixelgenaue Fensterkoordinaten (z. B. für „Fenster nach vorne“) auch bei Skalierung ≠ 100 %
        if (OperatingSystem.IsWindows()) { try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { } }
        var a = args.ToList();
        Log.Verbose = a.Remove("-v") | a.Remove("--verbose");
        bool hidden = a.Remove("--hidden");
        string config = "config.json";
        int ci = a.FindIndex(x => x is "-c" or "--config");
        if (ci >= 0 && ci + 1 < a.Count) { config = a[ci + 1]; a.RemoveRange(ci, 2); }
        var cmd = a.FirstOrDefault() ?? "run";

        try
        {
            switch (cmd)
            {
                case "list": List(a.Contains("--all")); return 0;
                case "calibrate": Calibrate(EnsureConfig(config)); return 0;
                case "run":
                    if (hidden) ShowWindow(GetConsoleWindow(), 0);
                    using (var cts = new CancellationTokenSource())
                    {
                        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
                        new DeckApp(EnsureConfig(config)).Run(cts.Token);
                    }
                    return 0;
                default:
                    Console.WriteLine("""
                        BullDeck – eigener Controller für fifine D6 / MiraBox StreamDock

                          BullDeckHost list [--all]          gefundene Decks (oder alle HID-Geräte) anzeigen
                          BullDeckHost calibrate             Tastennummern und Ausrichtung ermitteln
                          BullDeckHost run [--hidden]        Deck, Plugins und Schnittstelle für BullDeck starten (Standard)

                          -c <datei>                  andere Konfigurationsdatei
                          -v                          Debug-Ausgabe (alle USB-Pakete)
                        """);
                    return cmd is "help" or "-h" or "--help" ? 0 : 1;
            }
        }
        catch (Exception e)
        {
            Log.Error(e.Message);
            if (Log.Verbose) Console.WriteLine(e);
            return 2;
        }
    }

    static string EnsureConfig(string path)
    {
        // Ohne Pfadangabe: config.json im aktuellen Ordner, sonst im Datenordner
        // (neben BullDeckHost.exe, wenn portabel; sonst %LocalAppData%\BullDeck – siehe AppPaths)
        var exeDir = AppPaths.AppDir;
        if (path == "config.json" && !File.Exists(path)) path = Path.Combine(AppPaths.DataRoot, "config.json");
        if (File.Exists(path)) return path;
        var example = Path.Combine(exeDir, "config.example.json");
        if (File.Exists(example))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.Copy(example, path);
            Log.Info($"{path} aus config.example.json angelegt");
            return path;
        }
        throw new FileNotFoundException($"Konfiguration nicht gefunden: {path}");
    }

    static void List(bool all)
    {
        var devs = WinHid.Enumerate().Where(d => all || Deck.LooksLikeDeck(d)).ToList();
        if (devs.Count == 0) Console.WriteLine("Nichts gefunden. Ist das Deck angesteckt und die Hersteller-App beendet?");
        foreach (var d in devs)
            Console.WriteLine($"{d.Vid:x4}:{d.Pid:x4}  usage_page=0x{d.UsagePage:x4}  out={d.OutputLen,4}  " +
                              $"\"{d.Manufacturer} {d.Product}\"\n    {d.Path}");
    }

    static void Calibrate(string config)
    {
        var d = Config.Load(config).Device;
        using var deck = Deck.OpenFirst(d.Vid, d.Pid);
        deck.Init(d.Brightness);
        var (images, _) = Deck.Maps(d, deck.Vid);
        for (int pos = 1; pos <= d.Keys; pos++)
            deck.SetImage(images?[pos - 1] ?? pos, Render.CalibrationJpeg(pos, d), flush: false);
        deck.Flush();
        Console.WriteLine($"Bildzuordnung: {(images == null ? "1:1" : "[" + string.Join(", ", images) + "]")}");
        Console.WriteLine("Soll: Zahlen 1–15 zeilenweise von oben links, gelber Pfeil oben, rote Ecke oben links.");
        Console.WriteLine("  Pfeil/Ecke falsch  → \"rotate\" / \"flip_h\" / \"flip_v\" anpassen");
        Console.WriteLine("  Zahlen falsch verteilt → \"image_map\": die Zahl, die an Position 1..15 steht, der Reihe nach eintragen");
        Console.WriteLine("Jetzt die Tasten der Reihe nach drücken (oben links → rechts, Zeile für Zeile). Strg+C beendet.");
        var seen = new List<int>();
        deck.KeyEvent += (k, s) =>
        {
            Console.WriteLine($"  gemeldet: Taste {k}  Zustand {s}");
            lock (seen) if (s != 0 && !seen.Contains(k)) seen.Add(k);
        };
        deck.Start(d.HeartbeatSeconds);
        using var done = new ManualResetEventSlim();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.Set(); };
        WaitHandle.WaitAny([done.WaitHandle, deck.Stopping.WaitHandle]);
        if (seen.Count > 0)
        {
            if (seen.SequenceEqual(Enumerable.Range(1, seen.Count)))
                Console.WriteLine("\nTastendrücke kommen in normaler Reihenfolge – \"key_map\" wird nicht gebraucht.");
            else
            {
                Console.WriteLine($"\nReihenfolge deiner Drücke:  \"key_map\": [{string.Join(", ", seen)}]");
                Console.WriteLine("Diese Zeile in config.json unter \"device\" eintragen.");
            }
        }
    }
}
