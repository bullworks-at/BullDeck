using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>Führt die in config.json hinterlegten Aktionen aus.</summary>
public sealed class Actions(DeckApp app, Config cfg)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Für Tests austauschbar.</summary>
    public static Action<string> PressCombo = Input.Combo;
    public static Action<string> TypeText = Input.Type;
    public static Action<ProcessStartInfo> Launch = psi => Process.Start(psi);
    public static Func<string[], string?, bool> Activate = WindowFocus.Activate;

    public void Run(JsonNode? action)
    {
        if (action == null) return;
        Task.Run(async () =>
        {
            try { await Exec(action); }
            catch (Exception e) { Log.Error($"Aktion fehlgeschlagen: {e.Message}"); }
        });
    }

    static string S(JsonNode a, string k) => (string?)a[k] ?? throw new ArgumentException($"'{k}' fehlt");

    async Task Exec(JsonNode a)
    {
        if (a is JsonArray arr) { a = new JsonObject { ["type"] = "multi", ["actions"] = arr.DeepClone() }; }
        var type = (string?)a["type"];
        switch (type)
        {
            case "hotkey": PressCombo(S(a, "keys")); break;
            case "media": PressCombo(S(a, "key")); break;
            case "text": TypeText(S(a, "text")); break;
            case "run":
            {
                var cmd = S(a, "command");
                var psi = a["args"] is { } args
                    ? new ProcessStartInfo(cmd, (string)args!) { UseShellExecute = true }
                    : new ProcessStartInfo("cmd.exe", $"/c start \"\" {cmd}") { UseShellExecute = false, CreateNoWindow = true };
                if ((string?)a["cwd"] is { } cwd) psi.WorkingDirectory = cwd;
                Launch(psi);
                break;
            }
            case "url": Launch(new ProcessStartInfo(S(a, "url")) { UseShellExecute = true }); break;
            case "page": app.ShowPage((string?)a["page"]); break;
            case "back": app.Back(); break;
            case "brightness": app.ChangeBrightness((int?)a["set"], (int?)a["delta"]); break;
            case "sleep": app.ToggleSleep(); break;
            case "delay": await Task.Delay((int?)a["ms"] ?? 100); break;
            case "multi":
                foreach (var sub in a["actions"]?.AsArray() ?? [])
                {
                    await Exec(sub!);
                    if ((int?)a["delay_ms"] is int d and > 0) await Task.Delay(d);
                }
                break;
            case "homeassistant": await HomeAssistant(a); break;
            case "focus":
            {
                // {"type":"focus","process":"ms-teams","title":"Teams","launch":"..."} – Prozessnamen mit | trennen
                var names = S(a, "process").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (!Activate(names, (string?)a["title"]))
                {
                    if ((string?)a["launch"] is { } launch)
                    {
                        Log.Info($"Kein Fenster von {S(a, "process")} gefunden – starte {launch}");
                        Launch(new ProcessStartInfo(launch) { UseShellExecute = true });
                    }
                    else Log.Warn($"Kein Fenster von {S(a, "process")} gefunden");
                }
                break;
            }
            default: Log.Error($"Unbekannter Aktionstyp: {type}"); break;
        }
    }

    /// <summary>Ruft einen HA-Dienst auf, z. B. {"service": "light.toggle", "data": {"entity_id": "..."}}.</summary>
    async Task HomeAssistant(JsonNode a)
    {
        var url = ((string?)a["url"] ?? (string?)cfg.HomeAssistant["url"] ?? "").TrimEnd('/');
        var token = (string?)a["token"] ?? (string?)cfg.HomeAssistant["token"];
        if (url.Length == 0 || string.IsNullOrEmpty(token))
            throw new InvalidOperationException("homeassistant.url/token fehlen in config.json");
        var parts = S(a, "service").Split('.', 2);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/api/services/{parts[0]}/{parts[1]}")
        {
            Content = new StringContent(a["data"]?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", token);
        using var r = await Http.SendAsync(req);
        Log.Info($"HA {S(a, "service")} → {(int)r.StatusCode}");
    }
}
