using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace BullDeck;

/// <summary>Führt die in config.json hinterlegten Aktionen aus.</summary>
public sealed class Actions(DeckApp app, Config cfg)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Aktion einer Taste ausführen. <paramref name="view"/> ist das Deck der Taste (für Untermenü/Zurück).</summary>
    public void Run(DeckView view, JsonNode? action)
    {
        if (action == null) return;
        Task.Run(async () =>
        {
            try { await Exec(view, action); }
            catch (Exception e) { Log.Error($"Aktion fehlgeschlagen: {e.Message}"); }
        });
    }

    static string S(JsonNode a, string k) => (string?)a[k] ?? throw new ArgumentException($"'{k}' fehlt");

    async Task Exec(DeckView view, JsonNode a)
    {
        if (a is JsonArray arr) { a = new JsonObject { ["type"] = "multi", ["actions"] = arr.DeepClone() }; }
        var type = (string?)a["type"];
        switch (type)
        {
            case "hotkey": Input.Combo(S(a, "keys"), app.IsGamePage(view)); break;
            case "media": Input.Combo(S(a, "key")); break;
            case "text": Input.Type(S(a, "text")); break;
            case "run":
            {
                var cmd = S(a, "command");
                var psi = a["args"] is { } args
                    ? new ProcessStartInfo(cmd, (string)args!) { UseShellExecute = true }
                    : new ProcessStartInfo("cmd.exe", $"/c start \"\" {cmd}") { UseShellExecute = false, CreateNoWindow = true };
                if ((string?)a["cwd"] is { } cwd) psi.WorkingDirectory = cwd;
                Process.Start(psi);
                break;
            }
            case "url": Process.Start(new ProcessStartInfo(S(a, "url")) { UseShellExecute = true }); break;
            case "page": app.ShowPage(view, (string?)a["page"]); break;
            case "back": app.Back(view); break;
            case "battery": app.Tablets?.NeedDeck?.Invoke(view.Id); break;   // nur neu zeichnen
            case "android":
            {
                // {"type":"android","package":"com.example","name":"…","deck":"tab2"} – App auf dem Tablet starten
                var deck = (string?)a["deck"] ?? view.Id;
                if (app.Tablets?.Launch(deck, S(a, "package")) != true)
                    Log.Warn($"Android-App {S(a, "package")}: Tablet von Deck '{deck}' ist nicht verbunden");
                break;
            }
            case "brightness": app.ChangeBrightness((int?)a["set"], (int?)a["delta"]); break;
            case "sleep": app.ToggleSleep(); break;
            case "delay": await Task.Delay((int?)a["ms"] ?? 100); break;
            case "multi":
                foreach (var sub in a["actions"]?.AsArray() ?? [])
                {
                    await Exec(view, sub!);
                    if ((int?)a["delay_ms"] is int d and > 0) await Task.Delay(d);
                }
                break;
            case "homeassistant": await HomeAssistant(a); break;
            case "focus":
            {
                // {"type":"focus","process":"ms-teams","title":"Teams","launch":"..."} – Prozessnamen mit | trennen
                var names = S(a, "process").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (!WindowFocus.Activate(names, (string?)a["title"]))
                {
                    if ((string?)a["launch"] is { } launch)
                    {
                        Log.Info($"Kein Fenster von {S(a, "process")} gefunden – starte {launch}");
                        Process.Start(new ProcessStartInfo(launch) { UseShellExecute = true });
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
