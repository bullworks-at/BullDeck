using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

// BullDeck: eigenes Programm für die Oberfläche.
// Startet bei Bedarf BullDeckHost.exe im Hintergrund und öffnet die Oberfläche in einem eigenen App-Fenster.
//   BullDeck.exe               Oberfläche öffnen (BullDeck wird bei Bedarf gestartet)
//   BullDeck.exe --background  nur BullDeck im Hintergrund starten (für den Autostart)
static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

    static void Error(string text) { if (OperatingSystem.IsWindows()) MessageBoxW(IntPtr.Zero, text, "BullDeck", 0x10); else Console.Error.WriteLine(text); }

    static int Port(string dir)
    {
        try
        {
            // Wie BullDeckHost (AppPaths): config.json neben dem Programm (portabel), sonst %LocalAppData%\BullDeck
            var cfg = Path.Combine(dir, "config.json");
            if (!File.Exists(cfg) && !File.Exists(Path.Combine(dir, "portable.txt")))
                cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BullDeck", "config.json");
            if (File.Exists(cfg) && JsonNode.Parse(File.ReadAllText(cfg),
                    documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })?["gui_port"] is { } p)
                return p.GetValue<int>();
        }
        catch (Exception) { }
        return 28196;
    }

    static bool Running(HttpClient http, int port)
    {
        try { return http.GetStringAsync($"http://127.0.0.1:{port}/api/ping").Result.Contains("BullDeck"); }
        catch (Exception) { return false; }
    }

    static int Main(string[] args)
    {
        var dir = AppContext.BaseDirectory;
        var port = Port(dir);
        var url = $"http://127.0.0.1:{port}/";
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };

        if (!Running(http, port))
        {
            var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "BullDeckHost.exe" : "BullDeck");
            if (!File.Exists(exe)) { Error($"BullDeckHost.exe nicht gefunden in\n{dir}"); return 1; }
            try
            {
                // Ohne Konsolenfenster im Hintergrund starten
                var psi = new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("run");
                Process.Start(psi);
            }
            catch (Exception e) { Error("BullDeck konnte nicht gestartet werden:\n" + e.Message); return 1; }
            var until = DateTime.Now.AddSeconds(20);
            while (!Running(http, port))
            {
                if (DateTime.Now > until)
                {
                    Error($"BullDeck antwortet nicht auf Port {port}.\n\nLäuft es schon mit einer anderen Konfiguration, oder ist der Port belegt?\n" +
                          "Zum Prüfen: BullDeckHost.exe run in einer Konsole starten und die Meldungen lesen.");
                    return 1;
                }
                Thread.Sleep(300);
            }
        }

        if (args.Contains("--background")) return 0;

        // Eigenes App-Fenster: Edge im App-Modus mit eigenem Profil (eigener Taskleisten-Eintrag, keine Adressleiste)
        var edge = EdgePath();
        try
        {
            if (edge != null)
            {
                var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BullDeck", "gui");
                var psi = new ProcessStartInfo(edge) { UseShellExecute = false };
                foreach (var a in new[] { $"--app={url}", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check" })
                    psi.ArgumentList.Add(a);
                foreach (var a in WindowArgs()) psi.ArgumentList.Add(a);
                Process.Start(psi);
            }
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });   // Ersatz: Standardbrowser
        }
        catch (Exception e) { Error("Oberfläche konnte nicht geöffnet werden:\n" + e.Message + "\n\nIm Browser: " + url); return 1; }
        return 0;
    }

    /// <summary>Zuletzt gemerkte Fenstergröße/-position (von der Oberfläche gespeichert), sonst 1200×800.</summary>
    static IEnumerable<string> WindowArgs()
    {
        try
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BullDeck", "gui-window.json");
            if (File.Exists(f) && JsonNode.Parse(File.ReadAllText(f)) is JsonObject o)
            {
                int w = (int?)o["w"] ?? 0, h = (int?)o["h"] ?? 0, x = (int?)o["x"] ?? 0, y = (int?)o["y"] ?? 0;
                // Nur übernehmen, wenn die Titelleiste auf einem vorhandenen Bildschirm liegt (Monitor evtl. abgesteckt)
                if (w >= 400 && h >= 300 && OnScreen(x + 60, y + 15))
                {
                    var list = new List<string> { $"--window-size={w},{h}", $"--window-position={x},{y}" };
                    if ((bool?)o["max"] == true) list.Add("--start-maximized");
                    return list;
                }
            }
        }
        catch (Exception) { }
        return ["--window-size=1200,800"];
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    static bool OnScreen(int x, int y) => !OperatingSystem.IsWindows() || MonitorFromPoint(new POINT { X = x, Y = y }, 0) != IntPtr.Zero;

    static string? EdgePath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var p = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }
}
