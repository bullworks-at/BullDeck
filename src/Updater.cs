using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>
/// Sucht auf GitHub nach einer neueren BullDeck-Version und installiert sie auf Wunsch.
/// Quelle ist ausschließlich der neueste Release von <see cref="Repo"/> mit dem Paket „BullDeck-win-x64.zip“.
/// </summary>
public sealed class Updater
{
    public const string Repo = "bullworks-at/bulldeck";
    public static string RepoUrl => $"https://github.com/{Repo}";
    const string AssetSuffix = "-win-x64.zip";

    /// <summary>Version dieses Programms (aus dem Build, z. B. „0.2.0“).</summary>
    public static string CurrentVersion { get; } = ReadVersion();

    public string? LatestVersion { get; private set; }
    public string? ReleaseUrl { get; private set; }
    public string? Error { get; private set; }
    public DateTime? CheckedAt { get; private set; }
    public bool Installing { get; private set; }
    /// <summary>Fortschritt beim Aktualisieren (für die Oberfläche): Schritt, geladene und gesamte Bytes, Datei.</summary>
    public string? Phase { get; private set; }
    public long Done { get; private set; }
    public long Total { get; private set; }
    public string? FileName { get; private set; }
    string? _assetUrl;

    public bool UpdateAvailable => LatestVersion != null && _assetUrl != null && Compare(LatestVersion, CurrentVersion) > 0;

    const string ApiUrl = $"https://api.github.com/repos/{Repo}/releases/latest";

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BullDeck", CurrentVersion));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public JsonObject ToJson() => new()
    {
        ["current"] = CurrentVersion,
        ["latest"] = LatestVersion,
        ["available"] = UpdateAvailable,
        ["repo"] = RepoUrl,
        ["release"] = ReleaseUrl,
        ["error"] = Error,
        ["installing"] = Installing,
        ["phase"] = Phase, ["done"] = Done, ["total"] = Total, ["file"] = FileName,
    };

    static readonly TimeSpan Interval = TimeSpan.FromDays(7);
    static string StateFile => Path.Combine(AppPaths.DataRoot, "bulldeck-data", "bulldeck-update.json");

    /// <summary>
    /// Nur beim Start nachsehen, und nur wenn die letzte Prüfung eine Woche oder länger her ist. Das Ergebnis
    /// (neueste Version, Release, Paket) wird gespeichert und gilt bis zur nächsten Prüfung.
    /// </summary>
    public void StartPeriodic(Action onChange)
    {
        LoadState();
        if (CheckedAt is { } t && DateTime.Now - t < Interval) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await CheckAsync();
            onChange();
        });
    }

    void LoadState()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var j = JsonNode.Parse(File.ReadAllText(StateFile));
            if (DateTime.TryParse((string?)j?["checked"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) CheckedAt = t;
            LatestVersion = (string?)j?["latest"]; ReleaseUrl = (string?)j?["release"]; _assetUrl = (string?)j?["asset"]; Error = (string?)j?["error"];
        }
        catch (Exception e) { Log.Debug("bulldeck-update.json: " + e.Message); }
    }

    void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            File.WriteAllText(StateFile, new JsonObject
            {
                ["checked"] = CheckedAt?.ToString("o"), ["latest"] = LatestVersion, ["release"] = ReleaseUrl, ["asset"] = _assetUrl, ["error"] = Error,
            }.ToJsonString());
        }
        catch (Exception e) { Log.Debug("bulldeck-update.json speichern: " + e.Message); }
    }

    public async Task CheckAsync()
    {
        try
        {
            using var http = CreateHttp();
            using var r = await http.GetAsync(ApiUrl);
            CheckedAt = DateTime.Now;
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // privates Repository oder noch kein Release
                LatestVersion = null; ReleaseUrl = null; _assetUrl = null;
                Error = "Kein öffentlicher Release gefunden";
                SaveState();
                return;
            }
            r.EnsureSuccessStatusCode();
            var j = JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
            LatestVersion = Clean((string?)j["tag_name"] ?? "");
            ReleaseUrl = (string?)j["html_url"];
            _assetUrl = (j["assets"] as JsonArray ?? [])
                .Select(a => (string?)a?["browser_download_url"])
                .FirstOrDefault(u => u != null && u.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase));
            Error = _assetUrl == null ? "Im neuesten Release fehlt das Paket BullDeck-win-x64.zip" : null;
            if (UpdateAvailable) Log.Info($"Neue Version verfügbar: {LatestVersion} (installiert: {CurrentVersion})");
            SaveState();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Error = "GitHub nicht erreichbar";
            Log.Debug("Update-Prüfung: " + e.Message);
        }
    }

    /// <summary>
    /// Lädt das Paket, entpackt es und startet ein kleines Skript, das nach dem Beenden von BullDeck
    /// die Programmdateien ersetzt und BullDeck wieder startet. Konfiguration und Plugins bleiben unberührt,
    /// weil das Paket sie nicht enthält.
    /// </summary>
    public async Task<string> InstallAsync(string appDir, string dataDir)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Aktualisieren geht nur unter Windows.");
        if (!UpdateAvailable || _assetUrl == null) throw new InvalidOperationException("Keine neuere Version verfügbar.");
        if (!_assetUrl.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unerwartete Download-Adresse: " + _assetUrl);
        Installing = true;
        try
        {
            var dir = Path.Combine(dataDir, "update");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var zip = Path.Combine(dir, $"BullDeck-{LatestVersion}.zip");
            FileName = Path.GetFileName(new Uri(_assetUrl).AbsolutePath);
            Phase = "download"; Done = 0; Total = 0;
            using (var http = CreateHttp())
            using (var r = await http.GetAsync(_assetUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                r.EnsureSuccessStatusCode();
                Total = r.Content.Headers.ContentLength ?? 0;
                await using var f = File.Create(zip);
                await using var net = await r.Content.ReadAsStreamAsync();
                var buf = new byte[81920];
                int n;
                while ((n = await net.ReadAsync(buf)) > 0) { await f.WriteAsync(buf.AsMemory(0, n)); Done += n; }
            }
            Phase = "extract";
            var src = Path.Combine(dir, LatestVersion!);
            ExtractSafe(zip, src);
            Phase = "restart";
            if (!File.Exists(Path.Combine(src, "BullDeckHost.exe")) || !File.Exists(Path.Combine(src, "gui", "index.html")))
                throw new InvalidDataException("Das heruntergeladene Paket ist unvollständig.");

            var script = Path.Combine(dir, "update.cmd");
            var log = Path.Combine(dataDir, "logs", "update.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.WriteAllText(script, UpdateScript(src, appDir.TrimEnd('\\'), Environment.ProcessId, log, LatestVersion!, zip), new UTF8Encoding(false));
            StartDetached(script);
            Log.Info($"Update auf {LatestVersion}: BullDeck wird beendet und neu gestartet");
            return LatestVersion!;
        }
        catch { Installing = false; Phase = null; throw; }
    }

    /// <summary>
    /// Update-Skript in einem sichtbaren Fenster: zeigt jeden Schritt (warten, beenden, kopierte Dateien, fertig) und
    /// schreibt alles zusätzlich ins Protokoll. Beendet auch die Oberfläche (BullDeck.exe), weil sie ihre Dateien sperrt.
    /// </summary>
    static string UpdateScript(string src, string dst, int pid, string log, string version, string zip) => string.Join("\r\n",
        "@echo off",
        "chcp 65001 >nul",
        $"title BullDeck-Update auf Version {version}",
        "rem Von BullDeck erzeugt: wartet auf das Ende von BullDeckHost, ersetzt die Programmdateien, startet neu.",
        $"set \"SRC={src}\"",
        $"set \"DST={dst}\"",
        $"set \"LOG={log}\"",
        "call :say ===============================================",
        $"call :say  BullDeck-Update auf Version {version}",
        "call :say ===============================================",
        $"call :say Paket von GitHub geladen: {Path.GetFileName(zip)} ({new FileInfo(zip).Length / 1024:N0} KB)",
        "call :say Entpackt nach: %SRC%",
        "call :say Ziel: %DST%",
        "echo.",
        "call :say Warte, bis BullDeck beendet ist ...",
        "set /a N=0",
        ":warten",
        $"tasklist /fi \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul",
        "if not errorlevel 1 (",
        "  set /a N+=1",
        "  if %N% GEQ 30 (",
        "    call :say BullDeck reagiert nicht - wird beendet.",
        $"    taskkill /f /pid {pid} >nul 2>&1",
        "    timeout /t 2 /nobreak >nul",
        "    goto oberflaeche",
        "  )",
        "  timeout /t 1 /nobreak >nul",
        "  goto warten",
        ")",
        ":oberflaeche",
        "call :say BullDeck ist beendet. Schließe die Oberfläche ...",
        "taskkill /f /im BullDeck.exe >nul 2>&1",
        "timeout /t 1 /nobreak >nul",
        "echo.",
        "call :say Kopiere die neuen Programmdateien:",
        "robocopy \"%SRC%\" \"%DST%\" /E /R:10 /W:1 /NP /NDL /NJH /NJS /TEE /LOG+:\"%LOG%\"",
        "if errorlevel 8 (",
        "  echo.",
        "  call :say FEHLER beim Kopieren - Details siehe %LOG%",
        "  call :say BullDeck wird mit der bisherigen Version gestartet.",
        "  start \"\" \"%DST%\\BullDeck.exe\" --background",
        "  pause",
        "  exit /b 1",
        ")",
        "echo.",
        $"call :say Fertig - BullDeck {version} ist installiert und wird gestartet.",
        "start \"\" \"%DST%\\BullDeck.exe\" --background",
        "timeout /t 5",
        "exit /b 0",
        "",
        ":say",
        "echo %*",
        ">> \"%LOG%\" echo %date% %time:~0,8% %*",
        "exit /b 0",
        "");

    static void ExtractSafe(string zip, string target)
    {
        var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        using var z = ZipFile.OpenRead(zip);
        foreach (var e in z.Entries)
        {
            var dest = Path.GetFullPath(Path.Combine(target, e.FullName.Replace('\\', '/')));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ungültiger Pfad im Paket.");
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, true);
        }
    }

    // ------------------------------------------------------------------ Versionen

    static string ReadVersion()
    {
        var v = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        return Clean(v);
    }

    /// <summary>„v1.2.3“ → „1.2.3“, Build-Kennung („+abc…“) abschneiden.</summary>
    public static string Clean(string v)
    {
        v = v.Trim();
        if (v.StartsWith('v') || v.StartsWith('V')) v = v[1..];
        var plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    /// <summary>Vergleicht „1.2.3“ und „1.10.0“ numerisch; Vorabversionen („1.2.0-beta“) zählen weniger.</summary>
    public static int Compare(string a, string b)
    {
        static (Version v, bool pre) P(string s)
        {
            s = Clean(s);
            var dash = s.IndexOf('-');
            var core = dash >= 0 ? s[..dash] : s;
            var parts = core.Split('.').ToList();
            while (parts.Count < 4) parts.Add("0");          // „1.2“ = „1.2.0.0“ (Plugins nutzen 4 Stellen)
            if (!Version.TryParse(string.Join('.', parts.Take(4)), out var v)) v = new Version(0, 0, 0);
            return (v, dash >= 0);
        }
        var (va, pa) = P(a); var (vb, pb) = P(b);
        int c = va.CompareTo(vb);
        if (c != 0) return c;
        return pa == pb ? 0 : pa ? -1 : 1;
    }

    // ------------------------------------------------------------------ Skript außerhalb des Job Objects starten

    /// <summary>
    /// BullDeck läuft in einem Job Object, das beim Beenden alle Kindprozesse mitbeendet (siehe ChildProcesses).
    /// Das Update-Skript muss BullDeck aber überleben – daher CREATE_BREAKAWAY_FROM_JOB.
    /// </summary>
    static void StartDetached(string script)
    {
        var cmd = $"\"{Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe"}\" /c \"\"{script}\"\"";
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        // Eigenes, sichtbares Konsolenfenster: zeigt den Fortschritt (und „timeout“ braucht eine Konsole)
        const uint CREATE_NEW_CONSOLE = 0x00000010, CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
        if (!CreateProcessW(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false,
                CREATE_NEW_CONSOLE | CREATE_BREAKAWAY_FROM_JOB, IntPtr.Zero, Path.GetDirectoryName(script), ref si, out var pi))
            throw new InvalidOperationException($"Update-Skript ließ sich nicht starten (Fehler {Marshal.GetLastWin32Error()})");
        CloseHandle(pi.hProcess); CloseHandle(pi.hThread);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
                                      IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
