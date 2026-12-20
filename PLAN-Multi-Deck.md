# Plan: Mehrere Decks (virtuelle Decks und Tablet-Decks)

Stand: 20.12.2026 – **umgesetzt**. Die aktuelle Beschreibung steht in `README.md` und `CLAUDE.md`; dieser Plan bleibt als Hintergrund.

## Ziel

BullDeck soll neben dem fifine-Deck weitere Decks bedienen:

- **Virtuelle Decks** – eigene Fenster am PC-Bildschirm
- **Tablet-Decks** – Android-Tablets mit eigener App, per USB oder Bluetooth

Jedes Deck hat eigene Seiten und Untermenüs und eine eigene Tastenanzahl.
Ein ESP32-Deck wird **nicht** gebaut.

## 1. Gemeinsame Grundlage

- Die Konfiguration kennt mehrere Decks, jedes mit Name, Typ, Zeilen, Spalten, Tastengröße, eigenen Seiten und eigener Startseite.
- Die Tasten werden über **Zeile/Spalte** adressiert statt über eine laufende Nummer.
- Die bestehende `config.json` wird beim ersten Start automatisch übernommen: Daraus wird das fifine-Deck mit 3×5.
- **Das fifine-Deck bleibt unverändert** (fest 3×5, gleiches Verhalten wie bisher).
- Die Plugins bekommen pro Deck eine eigene Geräte-ID und die passende Rastergröße. Das Stream-Deck-Protokoll unterstützt mehrere Geräte bereits.

## 2. GUI

- Decks anlegen, umbenennen und löschen. Beim Löschen gibt es eine Sicherheitsabfrage („Sind Sie sicher?“).
- Über dem Tastenraster wählt man das Deck aus. Das Raster zeigt dessen Zeilen × Spalten.
- Pro Deck einstellbar:
  - Zeilen und Spalten
  - Tastengröße, Standard **64 px**
- **Größengrenzen:**
  - Virtuelle Decks: Die Tasten dürfen in Summe nicht breiter oder höher sein als der Bildschirm, auf dem die GUI gerade läuft. Wird die Tastengröße kleiner, sind mehr Zeilen und Spalten erlaubt.
  - Tablets: Es gilt die Auflösung, die das Tablet beim Verbinden meldet.
    - Solange das Tablet noch nie verbunden war, gilt vorläufig 1280×800.
    - Beim ersten Verbinden prüft die GUI nach. Passt das Raster nicht, wird es am Tablet verkleinert und die GUI zeigt einen Hinweis.
- Die Grenzen werden während der Eingabe geprüft.

## 3. Virtuelle Decks (Fenster)

- Jedes virtuelle Deck ist ein eigenes Fenster.
- **Ein Klick auf eine Taste nimmt dem aktiven Programm nicht den Fokus** (`WS_EX_NOACTIVATE`). Das ist wichtig für Tastenkürzel, Teams, Copilot usw.
- **Andocken:** Das Fenster dockt an den nächstgelegenen Rand an (links, rechts, oben oder unten; unten sitzt es über der Taskleiste). Es lässt sich auch frei verschieben.
- Pro Deck einstellbar:
  - **Immer sichtbar** ja/nein
  - **Platz reservieren** ja/nein (AppBar). Andere Fenster werden dann nicht über das Deck maximiert.
- Position, Rand und Bildschirm werden gespeichert. Ist der Bildschirm beim Start nicht mehr vorhanden, geht das Fenster auf den Hauptbildschirm.

## 4. Android-App (Tablet-Deck)

- **Mindestversion Android 9** (API 28).
- Die App zeichnet das Raster selbst. BullDeck schickt nur die Tastenbilder, und die App speichert sie zwischen.
- Ohne Verbindung zeigt die App nur **„nicht verbunden“**.
- **Bildschirm:**
  - Maßgeblich ist die Stromquelle, nicht die Verbindungsart.
  - **Tablet lädt** (USB am PC, Ladegerät oder Dockingstation) **und ist mit BullDeck verbunden:** Der Bildschirm bleibt immer an, egal ob per USB oder Bluetooth verbunden.
  - **Akkubetrieb:** Der Bildschirm schaltet sich nach einer einstellbaren Zeit aus (Standard 5 Minuten). Tippen weckt ihn wieder.
  - Im Akkubetrieb wird der Bildschirm 30 Sekunden vor dem Ausschalten gedimmt.
  - **Ohne Verbindung zu BullDeck** gilt auch beim Laden die Abschaltzeit, damit „nicht verbunden“ nicht dauerhaft leuchtet.
- Beim Verbinden meldet die App: Geräte-ID, Name und Bildschirmauflösung.
- Das Tablet ist einem Deck in der GUI fest zugeordnet. Mehrere Tablets sind möglich.

### Verbindung

Für beide Verbindungsarten gilt **dasselbe Protokoll**.

- **USB über ADB** (`adb reverse`):
  - Am Tablet muss einmal USB-Debugging eingeschaltet und der PC bestätigt werden.
  - **ADB wird mitgeliefert** in `bin\adb\`:
    - `adb.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll` und die Lizenzdatei (Apache-2.0)
    - `build.bat` bzw. das Release lädt die Dateien von Google. Sie kommen nicht ins Repo.
    - Fehlt `bin\adb\`, nimmt BullDeck ein installiertes ADB.
  - Manche Tablets brauchen einmalig einen USB-Treiber (Samsung bzw. Google USB Driver).
- **Klassisches Bluetooth** (RFCOMM):
  - Funktioniert ohne Treiber und ohne USB-Debugging.
  - Das Tablet wird einmal mit Windows gekoppelt.
- **USB hat Vorrang.** Bluetooth bleibt im Hintergrund verbunden. Wird das USB-Kabel abgezogen, übernimmt Bluetooth.

### Verteilung

- Zuerst als APK über GitHub-Releases, später über den Play Store.

## Reihenfolge der Umsetzung

1. Gemeinsame Grundlage (Config, Zeile/Spalte, Übernahme der bestehenden Konfiguration) – **erledigt 12.12.2026**.
2. GUI für mehrere Decks – **erledigt 12.12.2026**, zusammen mit der Aufteilung von DeckApp auf mehrere Decks (eigene Seite und Verlauf je Deck).
3. Virtuelle Decks (Fenster) – ab hier schon nutzbar – **umgesetzt 12.12.2026** (Griffbalken zum Verschieben, 4 px Abstand, bei „nicht immer sichtbar“ Einklappen am Rand)
4. Tablet-Verbindung in BullDeck (USB über ADB, Bluetooth RFCOMM, Zuordnung) – **umgesetzt 12.12.2026**. ADB kommt nicht ins Release (Lizenz von Google), sondern wird von `build.bat` bzw. `BullDeck-installieren.bat` auf Nachfrage geladen.
5. Android-App (Repo `BullDeck-tablet`, USB und Bluetooth) – **umgesetzt 12.12.2026**, getestet mit Android 9 und Android 17

## Abschluss

- Alle Beschreibungen aktualisieren: README.md und README.en.md, `CLAUDE.md` von BullDeck **und von allen Plugins** (teams-control, fusion-icons, sound-control, claude-desktop-usage, dictation, copilot-control), dazu das allgemeine `E:\bullworks-at\CLAUDE.md` – **erledigt 20.12.2026** (bis auf das allgemeine `CLAUDE.md`, das nicht im Repository liegt).

## Offen / zu prüfen

- Lizenztext von ADB: `NOTICE.txt` wird von `build.bat`, dem Setup und `BullDeck-installieren.bat` mitkopiert; ob das genügt, noch prüfen.
