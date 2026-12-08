# BullDeck

Eigenes C#-Programm (.NET 10, nur Windows) als Ersatz für die Software „fifine Control Deck“.
Allgemeine Regeln: siehe `..\CLAUDE.md` (E:\bullworks-at).

## Aufbau

- **`src/` → BullDeckHost.exe** (läuft im Hintergrund): Gerät, Seiten/Tasten, Plugin-Host, Schnittstelle für die Oberfläche auf `http://127.0.0.1:28196/`.
  - `WinHid.cs`, `Deck.cs`, `Protocol.cs` – USB-HID zum Deck (MiraBox-Protokoll: Befehle mit Präfix `CRT`, z. B. `DIS` Wecken, `HAN` Display aus, `CONNECT` Heartbeat, `LIG` Helligkeit, `CLE` Bilder löschen, `BAT` Bild, `STP` übernehmen). Gerät 3142:0007, 3×5 Tasten, Pakete 512 Byte, Bilder JPEG.
  - `DeckApp.cs` – Seiten, Verlauf (Zurück), Tasten, Plugin-Instanzen, Zeichnen; `GuiApi.cs` – HTTP-Schnittstelle der Oberfläche; `Config.cs` – `config.json`.
  - `Render.cs` – Tastenbilder mit GDI+ (P/Invoke), Startbild (rot, „BULL“/„DECK“, Logo).
  - `Plugins.cs` – Stream-Deck-Protokoll (WebSocket), Plugins als `.exe`, Node.js oder HTML (unsichtbares Edge); `PluginPackage.cs` – Import.
  - `StarterPack.cs` – „OpenDeck Starter Pack“-Aktionen eingebaut (Programm starten, Webseite, Eingabe simulieren).
  - `Updater.cs` – Update aus dem neuesten GitHub-Release (`BullDeck-win-x64.zip`).
- **`gui-app/` → BullDeck.exe**: Fenster der Oberfläche; startet BullDeckHost bei Bedarf.
- **`gui/index.html`**: die Oberfläche (HTML/JS, eine Datei). SVG-Bilder rastert `gui/raster.html`.
- Version: `Directory.Build.props` (beim Release aus dem Tag).

## Laufzeit

- `bin\` ist das Programmverzeichnis und **gitignored**: `bin\config.json` (Seiten, Tasten, HA-Zugang – nie ins Repo), `bin\plugins\`, `bin\bulldeck-data\` (Protokolle in `logs\bulldeck.log` und je Plugin, globale Plugin-Einstellungen, Cache).
- `config.json` wird bei Änderung automatisch neu geladen. Seiten unter `pages`, Tasten nach Position 1–15 (zeilenweise, oben links = 1), Aktionen z. B. `page`, `back`, `hotkey`, `sleep`; Plugin-Tasten mit `plugin.uuid` und `settings`; `start_page`; `disabled_plugins`.
- Wird eine Taste mit Untermenü gelöscht, fragt die Oberfläche nach und löscht die Untermenüs mit (Startseite und anderweitig verlinkte Seiten bleiben).

## Wichtig zum Gerät

- **Die Original-Software „fifine Control Deck.exe“ darf nicht parallel laufen** – sie schickt eigene Bilder ans Deck (falsche/alte Bilder nach Tastendruck). `start.bat` beendet sie.
- Bilder gehen über eine Warteschlange mit eigenem Thread („deck-write“) ans Gerät; pro Taste zählt nur das neueste Bild. Die Sperre `_sync` darf nie während USB-Übertragung gehalten werden, sonst warten Tastendrücke.
- Nach dem Loslassen einer Gerätetaste werden alle Bilder nach 250 ms erneut geschickt (bleibt so). Beim Start werden alle Bilder im Gerät gelöscht (`ClearMemory`); Knopf „Gerätespeicher leeren“ in der Oberfläche.
- Tastenereignisse: Lesethread → Warteschlange → eigener Thread („deck-keys“).
- Gelegentlich „HID-Schreibfehler“ (USB kurz weg). Idee, falls es öfter vorkommt: danach Verbindung neu aufbauen und Seite neu zeichnen.

## Bauen und testen

- `build.bat`: beendet alle BullDeck-Teile (auch Plugins und unsichtbares Edge), baut BullDeckHost und BullDeck nach `bin\`, baut die Plugin-Repos daneben nach `bin\plugins\`.
- Schnelle Prüfung: `dotnet build src\BullDeckHost.csproj` und `dotnet build gui-app\BullDeck.csproj`.
- Es gibt kein Testprojekt; Oberfläche im Browser über `http://127.0.0.1:28196/` prüfbar, wenn BullDeck läuft.
- `start.bat` startet `bin\BullDeck.exe` (beendet vorher die fifine-Software). `teams-probe.bat` diagnostiziert Teams Control.
