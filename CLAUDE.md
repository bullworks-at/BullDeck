# BullDeck

Eigenes C#-Programm (.NET 10, nur Windows) als Ersatz für die Software „fifine Control Deck“.
Allgemeine Regeln: siehe `..\..\CLAUDE.md` (E:\bullworks-at).

## Aufbau

- **`src/` → BullDeckHost.exe** (läuft im Hintergrund): Gerät, Seiten/Tasten, Plugin-Host, Schnittstelle für die Oberfläche auf `http://127.0.0.1:28196/`.
  - `WinHid.cs`, `Deck.cs`, `Protocol.cs` – USB-HID zum Deck (MiraBox-Protokoll: Befehle mit Präfix `CRT`, z. B. `DIS` Wecken, `HAN` Display aus, `CONNECT` Heartbeat, `LIG` Helligkeit, `CLE` Bilder löschen, `BAT` Bild, `STP` übernehmen). Gerät 3142:0007, 3×5 Tasten, Pakete 512 Byte, Bilder JPEG.
  - `DeckApp.cs` – Decks, Seiten, Verlauf (Zurück), Tasten, Plugin-Instanzen, Zeichnen. Jedes Deck hat einen `DeckView` (aktuelle Seite, Verlauf, gezeichnete Tasten); `Main` ist das fifine-Deck, nur dessen Bilder gehen ans Gerät. Methoden wie `KeySpec`, `Look`, `RenderKeys`, `ShowPage`, `Back`, `Press` bekommen den `DeckView`. Plugins: fifine-Deck als Gerät `bulldeck-device`, andere als `bulldeck-<kennung>`.
  - `GuiApi.cs` – HTTP-Schnittstelle der Oberfläche; jede Anfrage nennt das Deck (`deck` im Body bzw. `?deck=`, fehlt es: fifine). Decks anlegen/ändern/löschen: `/api/deck/create|update|delete`.
  - `PluginUpdates.cs` – Suche nach Plugin-Updates nur beim Start, höchstens einmal pro Woche (gemerkte Versionen gelten bis zur nächsten Prüfung): Manifest-`URL` = GitHub-Repo → `releases/latest` mit `*.streamDeckPlugin`; Ergebnis in `bulldeck-data\plugin-updates.json`; installiert nur über `/api/plugin/update` (Knopf „Update x.y.z“, gleicher Weg wie Importieren). Eigene Plugins brauchen `URL` im Manifest.
  - `DeckWindow.cs` – Fenster der virtuellen Decks: Hintergrundfarbe je Deck `window.color` (#RRGGBB, Standard schwarz; färbt auch die Ecken außerhalb der runden Tastenform, `WithCorners`); Rahmenfarbe je Deck `frameColor` (alle Deck-Arten, Standard #5A5A5A, wird als `frame_color` an `Render.DrawFrame` gegeben); Buttonfarbe je Deck `keyColor` (alle Deck-Arten, Standard schwarz; `DeckApp.WithFrame` setzt sie als `bg` bei Tasten ohne eigene Farbe, auch leeren); ein Thread „deck-windows“ mit Win32-Nachrichtenschleife für alle Fenster; `WS_EX_NOACTIVATE` (kein Fokus), Griffbalken zum Verschieben, Andocken am nächsten Rand (Umschalt = frei), Einklappen bei „nicht immer sichtbar“, Platz reservieren über AppBar (`SHAppBarMessage`), DPI je Bildschirm. Aussehen wie die Tablet-App (`DeckGridView.kt`): schwarzer Hintergrund, 8 dip Abstand, gedrückt = weißer abgerundeter Rahmen 3 dip (`WithPressedFrame`, Radius `Render.CornerRadius`). Einstellungen in `decks[].window` (`show`, `topmost`, `reserve`, `edge`, `x`, `y`, `monitor`). Tastenbilder über `Render.KeyBgra`.
  - `TabletServer.cs` – Verbindung zur Tablet-App: JSON-Zeilen über TCP 127.0.0.1:28197 (USB: `adb reverse`, eingerichtet von `AdbBridge`; ADB aus `bin\adb\`, Android SDK oder PATH) und Bluetooth RFCOMM (Dienst-UUID `b0dd0eca-7a3f-4c2e-9b5d-1e6f0a8b2c4d`; unter Windows über WinRT `RfcommServiceProvider` – daher TargetFramework `net10.0-windows10.0.19041.0`, unter Linux `net10.0` mit dem alten Winsock-Weg, dessen `WSASetService` mit Fehler 10022 scheiterte; Neuversuch alle 10 s, Status `BtStatus` in der GUI). Protokoll steht oben in der Datei. Bilder als JPEG mit Hash, die App speichert sie zwischen. USB vor Bluetooth. Zuordnung in `decks[].tablet` (`id`, `name`, `w`, `h`); Aktion `android` (`package`, `name`): Tablet meldet nach `hello` seine Apps (`apps`), BullDeck schickt `launch`; Symbol per `appicon` → `icons\android\<paket>.png`. Aktion `battery`: Tablet meldet `battery` (`level`, `charging`), `DeckApp.BatteryLook` zeichnet die Taste. Ausrichtung in `decks[].orientation` (`landscape`/`portrait`, fehlt = App entscheidet), geht im `deck`-Paket ans Tablet.
  - `Config.cs` – `config.json`; `DeckDef` enthält die Seiten-/Tastenfunktionen eines Decks (`GetKey`, `SetKey`, `SubPagesOf` …), `Config.AddDeck/UpdateDeck/RemoveDeck`.
  - Tastenrahmen: `decks[].frame` (`all`/`defined`, fehlt = keiner); `DeckApp.FramedLook` setzt `frame: true`, `Render` zeichnet ihn.
  - `Render.cs` – Tastenbilder mit GDI+ (P/Invoke), Startbild (rot, „BULL“/„DECK“, Logo).
  - `Plugins.cs` – Stream-Deck-Protokoll (WebSocket), Plugins als `.exe`, Node.js oder HTML (unsichtbares Edge); `PluginPackage.cs` – Import.
  - `StarterPack.cs` – „OpenDeck Starter Pack“-Aktionen eingebaut (Programm starten, Webseite, Eingabe simulieren).
  - `Updater.cs` – Update aus dem neuesten GitHub-Release (`BullDeck-win-x64.zip`); Download-Fortschritt (`Phase`/`Done`/`Total` in `/api/update`, die GUI fragt alle 0,3 s ab), dann `update.cmd` in eigener Konsole (CREATE_NEW_CONSOLE): wartet auf BullDeckHost (max. 30 s, sonst taskkill), beendet BullDeck.exe, robocopy mit /TEE (jede Datei sichtbar), bei Fehler alte Version starten + pause; alles auch in `logs\update.log`.
  - Tasten: `fg` = Schriftfarbe (GUI „Schriftfarbe“, Standard weiß), geht als `titleColor` in titleParametersDidChange an Plugins (neu gesendet, wenn sich Text oder Farbe ändert). `icon: "none"` (`DeckApp.NoIcon`) blendet bei Plugin-Tasten das Plugin-Bild aus (nur Hintergrund + Anzeigetext).
  - `CopyPluginIcons`: Ordner `icons` eines Plugins → `icons\<Repo-Name aus Manifest-URL>` (sonst Plugin-Name), beim Start und nach Installieren/Update; nur neuere Dateien.
  - `AppPaths.cs` – Programmordner (`AppDir`) und Datenordner (`DataRoot`): portabel (Daten neben der EXE), wenn dort `config.json` oder `portable.txt` liegt, sonst `%LocalAppData%\BullDeck`. Importierte Plugins → `AppPaths.PluginsDir`; Plugins werden in Datenordner-`plugins`, neben der EXE und in deren `plugins` gesucht (Datenordner zuerst). `PrivateDotnet`: eigene .NET-Laufzeit in `<AppDir>\dotnet` (vom Setup), Plugins bekommen sie über `DOTNET_ROOT`.
- **`gui-app/` → BullDeck.exe**: Fenster der Oberfläche; startet BullDeckHost bei Bedarf.
- **`gui/index.html`**: die Oberfläche (HTML/JS, eine Datei). SVG-Bilder rastert `gui/raster.html`.
- Version: `Directory.Build.props` (beim Release aus dem Tag).
- **`installer/`**: `BullDeck-Setup.iss` (Inno Setup ≥ 6.3) + `setup-helper.ps1` → `BullDeck-Setup.exe` (Web-Installer, baut die GitHub Action bei jedem Release und hängt ihn an). Installiert ohne Admin-Rechte nach `%LocalAppData%\Programs\BullDeck` (Daten: `%LocalAppData%\BullDeck`), lädt das ZIP aus `releases/latest`, bei Bedarf .NET 10 nach `<Programm>\dotnet` (dotnet-install.ps1), die auf einer eigenen Seite ausgewählten Plugins (Liste: `setup-helper.ps1 -ListPlugins` = alle öffentlichen Repos `BullDeck-*` mit Plugin-Paket im neuesten Release) und auf Wunsch ADB; Startmenü, Autostart (HKCU Run), Deinstallation. AppId im .iss nie ändern.
- BullDeck.exe/BullDeckHost.exe werden **nicht** als Single-File gebaut, damit `AppHostDotNetSearch`/`AppHostRelativeDotNet` (sucht .NET zuerst in `dotnet\` neben der EXE) wirkt.
- `BullDeck-installieren.bat`: alte, portable Installation (alles in einem Ordner neben der .bat); bleibt als Alternative.

## Laufzeit

- Beim Entwickeln ist `bin\` Programm- und (portabel, weil dort `config.json` liegt) Datenordner, **gitignored**: `bin\config.json` (Seiten, Tasten, HA-Zugang – nie ins Repo), `bin\plugins\`, `bin\bulldeck-data\` (Protokolle in `logs\bulldeck.log` und je Plugin, globale Plugin-Einstellungen, Cache).
- `config.json` wird bei Änderung automatisch neu geladen. Decks unter `decks` (`fifine` mit Zeilen/Spalten aus `device`, dazu virtuelle und Tablet-Decks), je Deck `pages` und `start_page`; Tasten als `"zeile,spalte"` (`"1,1"` oben links). Intern (DeckApp, GUI, Plugins) wird weiter mit Positionen 1 … Zeilen×Spalten gerechnet, `Config` rechnet um. Altes Format (`pages` direkt, Tasten `"1"`–`"15"`) wird beim Laden umgestellt, vorher Sicherung `config-sicherung-vor-mehreren-decks-<datum>.json`. Aktionen z. B. `page`, `back`, `hotkey`, `sleep`; Plugin-Tasten mit `plugin.uuid` und `settings`; `disabled_plugins`.
- Wird eine Taste mit Untermenü gelöscht: `/api/key/links` liefert, wo das Untermenü sonst noch verlinkt ist. Ist es woanders verlinkt, Hinweis mit den Stellen und nur die Taste löschen (`keepSub`). Sonst fragt die Oberfläche, ob das Untermenü (samt Untermenüs darin) mitgelöscht wird; Startseite und anderweitig verlinkte Seiten bleiben immer.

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
- `start.bat` startet `bin\BullDeck.exe` (beendet vorher die fifine-Software).
- Liegen **nicht im Repo**, sondern eine Ebene höher in `E:\bullworks-at\BullDeck-Projekte`: `push.bat` (lädt alle Repos dort einzeln hoch: je Repo Vergleich mit GitHub, nur bei Unterschieden Versionsfrage und Upload; `push.bat <Ordner>` für nur eins; danach je Repo Angebot, ein Release zu veröffentlichen, wenn es für die aktuelle Version noch keines gibt – `gh release create`, GitHub CLI nötig, Tag-Schreibweise wie das letzte Release: BullDeck `v0.2.0`, Plugins/Tablet `1.0.2`), `beenden.bat` (BullDeck komplett beenden), `teams-probe.bat` (diagnostiziert Teams Control), `BullDeck-Config-kopieren.bat` (überträgt nur die Konfiguration – `config.json`, `icons\`, `bulldeck-data\globalsettings\` – per USB-Stick oder Android-Tablet (ADB, `Download\BullDeck-Konfiguration`); Auswahl aus nummerierter Liste der Wechseldatenträger und ADB-Geräte: 1 = auf Stick/Tablet, Quelle Installation oder Dev-Umgebung `bin\`; 2 = von Stick/Tablet nach `%LocalAppData%\BullDeck`, mit Sicherung der alten `config.json`). Die Plugin-Repos haben keine eigene `push.bat` mehr.
- Beschreibungen: `README.md` (ausführlich) und `README.en.md` (kürzer) gemeinsam pflegen; Plugin-Liste nur im Abschnitt „Plugins von bullworks-at“ bzw. „Plugins by the same author“, Datenpfade nur in „Wo liegt was?“.

## Sicherheit
- `LocalPeer.cs`: Verbindungen zu Oberfläche/Plugins (28196) und Tablets (28197) nur von Programmen desselben Windows-Benutzers (Prozess-SID über GetExtendedTcpTable).
- `WebServer.AllowedHost`: nur Host 127.0.0.1, localhost, [::1] (Schutz gegen DNS-Rebinding).
