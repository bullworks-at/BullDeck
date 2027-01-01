# BullDeck – eigene Software für das fifine D6 (Windows)

*[English version](README.en.md)*

> ## ⬇️ Installieren: nur [BullDeck-Setup.exe](https://github.com/bullworks-at/bulldeck/releases/latest/download/BullDeck-Setup.exe) herunterladen und ausführen
>
> Mehr ist nicht nötig. Das Setup holt sich beim Ausführen das **vollständige Programm direkt hier von GitHub** (die neueste Version, aus diesem Repository gebaut) und richtet alles ein – samt den BullDeck-Plugins, die du aus einer Liste auswählst, Autostart und Desktop-Verknüpfung. **Admin-Rechte braucht es nicht.** Fehlt .NET 10, lädt das Setup es selbst mit.
>
> ***Windows meldet „Der Computer wurde durch Windows geschützt“? Das ist bei neuen Programmen ohne gekauftes Signaturzertifikat normal – siehe [Hinweis zu SmartScreen](#hinweis-zu-windows-smartscreen) weiter unten. Weiter geht es mit „Weitere Informationen“ → „Trotzdem ausführen“.***

Eigene Windows-Software für das Makro-Deck **fifine AmpliGame D6** (15 Tasten, MiraBox-„StreamDock“-Familie). Sie ersetzt die Hersteller-Software „fifine Control Deck“ und führt **Stream-Deck-/OpenDeck-Plugins** aus. Sie besteht aus zwei Programmen:

| Programm | Aufgabe |
|---|---|
| `BullDeck.exe` | die Oberfläche (eigenes App-Fenster); startet `BullDeckHost.exe` bei Bedarf selbst |
| `BullDeckHost.exe` | läuft im Hintergrund: steuert die Decks, lädt die Plugins, stellt die Schnittstelle für die Oberfläche bereit |

**Ein Hardware-Deck ist nicht nötig:** BullDeck funktioniert auch mit einem alten Android-Gerät (Handy oder Tablet ab Android 9) als Tastenfeld – per Bluetooth, mit der App [BullDeck-tablet](https://github.com/bullworks-at/BullDeck-tablet). Außerdem kann ein virtuelles Deck als Fenster unter Windows angezeigt werden (frei schwebend oder am Bildschirmrand angedockt). Hardware-Deck, Android-Geräte und virtuelle Decks lassen sich beliebig kombinieren.

**Getestet mit:** fifine-Deck (AmpliGame D6), Android 9 und Android 17 sowie Windows 11.

**Voraussetzungen:** **nur Windows** 10 oder 11 (BullDeck und alle seine Plugins), .NET 10 (bringt das Setup bei Bedarf selbst mit), Microsoft Edge (für das Fenster der Oberfläche und HTML-Plugins); Node.js nur für Node.js-Plugins.

## Installieren (ohne selbst zu bauen)

Das Setup (Link ganz oben; die Datei hängt an jedem Release, der Link führt immer zur neuesten Version) ist ein kleiner **Web-Installer**: Es enthält BullDeck nicht selbst, sondern lädt beim Ausführen alles von GitHub.

1. Es lädt `BullDeck-win-x64.zip` aus dem neuesten Release (mit Fortschrittsbalken) und entpackt es nach `%LocalAppData%\Programs\BullDeck`.
2. Fehlt die .NET-10-Laufzeit, lädt es sie von Microsoft in den Unterordner `dotnet` des Programmordners – ohne Admin-Rechte, nur für BullDeck und seine Plugins. Ein schon installiertes .NET 10 wird verwendet.
3. **Plugins auswählen:** Das Setup fragt GitHub, welche Plugins es gibt – alle öffentlichen Repositorys `BullDeck-…` von bullworks-at mit einem Release, das ein Plugin-Paket enthält – und zeigt sie als Liste mit Häkchen (Name, Beschreibung, Version). Alle sind vorausgewählt; was du nicht willst, wählst du ab. Die ausgewählten landen in der neuesten Version in `%LocalAppData%\BullDeck\plugins`. Ein neues Plugin-Repository erscheint so automatisch in der Liste, ohne dass das Setup geändert werden muss. Bereits installierte, nicht ausgewählte Plugins bleiben unverändert.
4. Auf Wunsch: Autostart mit Windows (im Hintergrund), Desktop-Verknüpfung.
5. Es legt einen Eintrag im Startmenü und unter *Einstellungen → Apps → Installierte Apps* an, beendet die fifine-Software, falls sie läuft, und startet BullDeck.

**Wo liegt was?**

| Ordner | Inhalt |
|---|---|
| `%LocalAppData%\Programs\BullDeck` | Programm: `BullDeck.exe`, `BullDeckHost.exe`, `gui\`, ggf. `dotnet\` |
| `%LocalAppData%\BullDeck` | Deine Daten: `config.json`, `plugins\` (importierte Plugins), `icons\`, `bulldeck-data\` (Protokolle, Plugin-Einstellungen, Cache), `setup.log` |

**Aktualisieren:** über den Update-Knopf in der Oberfläche oder einfach das Setup nochmal ausführen (bringt auch die Plugins auf den neuesten Stand). Einstellungen bleiben dabei erhalten.

**Deinstallieren:** *Einstellungen → Apps → Installierte Apps → BullDeck*. Dabei fragt BullDeck, ob auch deine Einstellungen (`%LocalAppData%\BullDeck`) gelöscht werden sollen; bei „Nein“ bleiben sie für eine spätere Installation erhalten.

GitHub erlaubt ohne Anmeldung 60 Abfragen pro Stunde – das Abfragen der Plugin-Liste braucht etwa 10. Ist GitHub nicht erreichbar, installiert das Setup BullDeck trotzdem, nur ohne Plugins.

### Hinweis zu Windows SmartScreen

Beim ersten Start von `BullDeck-Setup.exe` zeigt Windows wahrscheinlich ein blaues Fenster **„Der Computer wurde durch Windows geschützt“** („Unbekannter Herausgeber“). Auch der Browser warnt eventuell, dass die Datei „nicht häufig heruntergeladen“ wird.

**Warum?** SmartScreen warnt bei jedem Programm, das nicht mit einem gekauften Code-Signing-Zertifikat signiert ist und noch nicht oft heruntergeladen wurde. Das ist bei kleinen, privaten Projekten wie BullDeck normal und kein Hinweis auf einen Virus.

**So geht es weiter:**
- **SmartScreen-Fenster:** auf **„Weitere Informationen“** klicken, dann auf **„Trotzdem ausführen“**.
- **Edge:** in der Download-Liste bei der Datei auf **„…“ → „Beibehalten“**, ggf. **„Mehr anzeigen“ → „Trotzdem beibehalten“**.
- **Chrome:** in der Download-Liste **„Trotzdem herunterladen“** bzw. **„Beibehalten“**.

**Woher weiß ich, dass die Datei echt ist?** Lade sie nur von der [Release-Seite dieses Repositorys](https://github.com/bullworks-at/bulldeck/releases) herunter. Das Setup und das Programm werden dort nicht von Hand hochgeladen, sondern automatisch von GitHub aus dem Code in diesem Repository gebaut (siehe `.github/workflows/build.yml`). Das Setup lädt seinerseits nur von `github.com/bullworks-at`, von Microsoft (.NET) und auf Wunsch von Google (ADB).

### Alternative: portabel mit `BullDeck-installieren.bat`

Wer keine Installation möchte: `BullDeck-installieren.bat` (liegt hier im Repository) in einen beliebigen Ordner legen und doppelklicken. Daneben entsteht der Ordner `BullDeck`, in dem alles liegt – Programm **und** Daten (`config.json`, `plugins\`, `icons\`, `bulldeck-data\`). Auf Wunsch lädt sie alle BullDeck-Plugins von GitHub mit. Die .NET-10-Laufzeit muss dafür installiert sein (die Datei bietet `winget` an, das braucht Admin-Rechte). Ein erneuter Start aktualisiert BullDeck und die Plugins.

**Portabel oder installiert?** Liegt neben `BullDeckHost.exe` eine `config.json` (oder eine leere Datei `portable.txt`), verwendet BullDeck diesen Ordner für seine Daten. Sonst – nach dem Setup – `%LocalAppData%\BullDeck`.

## Bauen

1. Ein .NET SDK ab Version 10 installieren, z. B. `winget install Microsoft.DotNet.SDK.10`. Zum reinen Ausführen genügt die .NET 10 Runtime (`winget install Microsoft.DotNet.Runtime.10`).
2. `build.bat` doppelklicken. Ein laufendes BullDeck wird dabei beendet, weil die Dateien sonst gesperrt sind.
   Ergebnis in `bin\`: `BullDeckHost.exe`, `BullDeck.exe`, `config.json`. Weil dort eine `config.json` liegt, läuft dieses BullDeck **portabel**: Daten, Plugins und Icons liegen alle in `bin\` – getrennt von einem mit dem Setup installierten BullDeck.
   Liegen die Repositorys der [Plugins](#plugins-von-bullworks-at) daneben (z. B. `E:\bullworks-at\BullDeck-Projekte\BullDeck` und `E:\bullworks-at\BullDeck-Projekte\BullDeck-sound-control`), baut `build.bat` sie gleich mit nach `bin\plugins\`.

## Starten

- **Oberfläche:** Startmenü → BullDeck bzw. beim Entwickeln `bin\BullDeck.exe` (oder `start.bat`; beendet vorher die fifine-Software, falls sie läuft – sonst überschreibt sie die Tastenbilder). Läuft BullDeck noch nicht, startet es unsichtbar im Hintergrund.
- **Autostart:** Beim Setup per Häkchen. Von Hand: Verknüpfung zu `BullDeck.exe --background` in `shell:startup` ablegen. Das startet nur den Hintergrunddienst, ohne Fenster.
- **Zur Fehlersuche:** `BullDeckHost.exe run` in einer Konsole zeigt alle Meldungen; `-v` zeigt zusätzlich die USB-Pakete. `BullDeckHost.exe list --all` listet alle HID-Geräte.

Die fifine-App muss beendet sein, sonst ist das Deck belegt. Ist es nicht angesteckt, versucht BullDeck es alle paar Sekunden erneut; die Oberfläche funktioniert trotzdem.

## Oberfläche

- **Rechtsklick** auf eine Taste öffnet das Menü:
  - **Standard** (immer oben): Shortcut, Programm/Befehl starten, Webseite öffnen, Eingabe simulieren, Untermenü, Zurück; bei Tablet-Decks zusätzlich **Android-App starten** (App aus der Liste wählen, die das verbundene Tablet meldet; ihr Symbol wird zum Icon) und **Akkustand (Tablet)** (Prozent; Hintergrund grün / ab 20 % orange / ab 10 % rot, „lädt“ am Kabel)
  - **Shortcut → Wiederholen:** Mit Häkchen wiederholt sich der Shortcut beim Gedrückthalten wie auf der Tastatur – Verzögerung und Rate aus den Windows-Tastatureinstellungen, einmal beim Start von BullDeck gelesen (höchstens 30 s am Stück).
  - **Icon aus Programm …:** übernimmt das Symbol eines laufenden Programms (z. B. Copilot, Outlook) oder einer gewählten .exe als Icon. Es wird lokal unter `icons\programme\` gespeichert (256 px) und landet nicht im Repo.
  - darunter je Plugin seine Aktionen
  - Taste leeren
- **Klick** wählt eine Taste. Rechts lassen sich in der **Haupt Konfiguration** Anzeigetext, Icon, Hintergrund und **Schriftfarbe** (Standard weiß) bearbeiten, in der **Detail Konfiguration** die Felder der Aktion, z. B. Adresse oder Shortcut. Plugins zeigen dort ihre eigene Einstellungsseite. Die Schriftfarbe bekommen auch Plugins, die ihren Text selbst zeichnen (als `titleColor`).
- **Hell und Dunkel:** Die Oberfläche folgt der Windows-Einstellung (helles oder dunkles Design). Farben und Schriften kommen aus der gemeinsamen Designvorlage [bullworks-design](https://github.com/bullworks-at/bullworks-design).
- **Menüs für Games:** Bei Tablet-Decks (Android) zeigt „Deck …“ rechts alle Menüs als Baum (Hauptmenü, Untermenüs). Je Menü wählst du den Tastenmodus „Standard“, „Game-Modus“ oder „Erweiterter Game-Modus“. Im Game-Modus sendet BullDeck dessen Tastenkürzel mit Scancode und kurzer Haltezeit – so erkennen sie auch Spiele, die die Tastatur direkt lesen (z. B. ArcheAge Chronicles). Dort bleibt eine Taste gedrückt, solange du die Deck-Taste hältst (z. B. zum Laufen). Andere Menüs bleiben wie bisher.
- **Erweiterter Game-Modus:** Statt eines Rasters gibt es runde Tasten frei auf dem Tablet. In „Deck …“ das Menü im Baum anklicken, „Tasten aufzeichnen“ wählen, die Hand aufs Tablet legen (jeder Finger wird eine Taste, weitere durch Tippen) und am PC „Fertig“ klicken. In der Tastenansicht lassen sich die Kreise verschieben, mit dem Griff unten rechts in der Größe ändern, per Rechtsklick vergrößern, verkleinern oder löschen und wie gewohnt belegen. Einzelne Tasten kommen per Doppelklick oder Rechtsklick auf eine freie Stelle dazu; Strg + Mausrad zoomt. Mehrere Kreise kann man gleichzeitig halten; sie verhalten sich wie im Game-Modus.
- **Icon entfernen:** „Entfernen“ löscht ein eigenes Icon. Bei Plugin-Tasten ohne eigenes Icon blendet „Entfernen“ das Bild des Plugins aus – die Taste zeigt dann nur Hintergrund und Anzeigetext; „Icon vom Plugin“ holt es zurück.
- **Icon wählen:** öffnet den Windows-Dialog „Öffnen“ direkt im Ordner `icons` des Datenordners (mit Unterordnern wie `icons\MS Office`). Bilder aus diesem Ordner werden direkt verwendet, Bilder von woanders nach `icons\user` kopiert. Bringt ein Plugin einen Ordner `icons` mit, kopiert BullDeck ihn beim Start und beim Installieren nach `icons\<Repository-Name>`. Möglich sind PNG, JPG, GIF, BMP, **ICO** (die größte enthaltene Größe wird verwendet), **SVG** und **Android-Vektorgrafiken** (`.xml` mit `<vector>`, z. B. aus Android-Projekten oder Material Icons; sie werden beim Auswählen als SVG nach `icons\user` umgewandelt, die XML-Datei bleibt unverändert). Der Ordner `bin` wird nicht auf GitHub hochgeladen.
- **Icon-Größe** (je Taste): *Standardgröße* (nur Icon: 98/144 der Taste, mit Anzeigetext 68 % oben) oder *Ganze Taste füllen* – das Icon nimmt die ganze Taste ein, ein Anzeigetext liegt mit dunkler Kontur darüber.
- **Shortcut aufnehmen:** ins Feld klicken und die Kombination drücken. Was Windows selbst abfängt (z. B. Win+L), kann man eintippen: `win+l`.
- **Untermenü:** Im Dialog entweder einen Namen für ein **neues** Untermenü eingeben (legt die Seite an und setzt oben links eine Zurück-Taste) **oder** ein **vorhandenes** Untermenü aus der Liste wählen (die Taste öffnet dann diese Seite, es wird nichts neu angelegt). Doppelklick auf die Taste öffnet es.
- **Untermenü-Taste löschen:** Ist das Untermenü noch an anderen Stellen verlinkt, zeigt BullDeck diese Stellen an und löscht nur die Taste. Sonst fragt BullDeck zusätzlich, ob das Untermenü (samt Untermenüs darin) mitgelöscht oder behalten werden soll.
- **Ziehen** verschiebt Tasten, **Doppelklick** löst sie aus.
- Oben wählst du die Seite, mit „Zurück“ geht es eine Ebene hoch. Deck und Oberfläche zeigen immer dieselbe Seite.
- **Mehrere Decks:** Ganz links oben wählst du das Deck, das du bearbeitest. Jedes Deck hat eigene Seiten und Untermenüs. Über „+ Neues Deck …“ legst du ein **virtuelles Deck** (Fenster am Bildschirm) oder ein **Tablet-Deck** (Android-App) an, mit beliebig vielen Zeilen und Spalten und eigener Tastengröße (Standard 64 px). Beim Anlegen kann ein vorhandenes Deck als Vorlage dienen („Kopie von“): Seiten, Untermenüs und Tasten werden übernommen. „Deck …“ ändert Name, Raster und Tastengröße oder löscht das Deck.
- **Buttonrahmen:** Unter „Deck …“ wählst du rechts im Menübaum ein Menü und legst darunter im Bereich „Tasten“ je Menü fest, ob die Tasten einen dünnen dunkelgrauen Rahmen mit abgerundeten Ecken bekommen: bei allen Buttons, nur bei belegten Buttons oder gar nicht (Standard). Der Rahmen ist Teil des Tastenbilds und erscheint auf dem Gerät, im virtuellen Deck, am Tablet und in der Vorschau.
- **Fenster:** Die Trennlinie zwischen Deck und Einstellungen lässt sich mit der Maus verschieben (Doppelklick setzt sie zurück). BullDeck merkt sich diese Breite sowie Größe und Position des Fensters und öffnet es beim nächsten Mal wieder so.
- **Konfiguration am Tablet speichern:** Bei Tablet-Decks gibt es unter „Deck …“ das Häkchen „Konfiguration auch am Tablet speichern“. Dann speichert BullDeck jede Änderung zusätzlich in der App am Tablet – mit eigenen Icons. Beim Verbinden gilt die neuere Fassung: Wurde am PC geändert, bekommt das Tablet sie; hat das Tablet eine neuere (z. B. von einem anderen PC), übernimmt BullDeck sie und legt vorher eine Sicherung der config.json an. Verbindest du das Tablet mit einem PC, an dem es noch keinem Deck zugeordnet ist, fragt BullDeck nach dem Zulassen, ob die Konfiguration vom Tablet als neues Tablet-Deck übernommen werden soll.
- **Menüs exportieren und importieren:** „Menü exportieren“ oben speichert das angezeigte Menü samt Untermenüs und eigenen Icons als Datei (`*.bulldeck-menu.json`), z. B. für einen anderen PC oder ein anderes Deck. „Menü importieren …“ öffnet so eine Datei: Rechts erscheint das Original als eigenes kleines Deck mit gleich vielen Zeilen und Spalten und allen Tasten; fehlt ein Plugin, steht der Name der Taste darauf. Links legst du wie gewohnt ein neues, leeres Menü an und öffnest es. Dann ziehst du einzelne Tasten von rechts nach links auf freie Tasten, oder „Alle Tasten übernehmen“ legt alle an dieselbe Stelle wie im Original – das geht nur, wenn das Deck mindestens so viele Tasten hat wie das Original. Belegte Tasten werden nie überschrieben; Untermenüs kommen mit, Icons landen in `icons\import\<Menü>`.
- **Tasten und Untermenüs kopieren:** Rechtsklick auf eine Taste → *Kopieren*, dann Rechtsklick auf eine andere Taste (auch in einem anderen Deck) → *Einfügen*. Öffnet die Taste ein Untermenü, wird es samt allen Untermenüs darin mitkopiert; die Kopie ist unabhängig vom Original. Die Oberfläche prüft dabei, ob das Raster auf den Bildschirm passt, auf dem sie gerade ist (beim Tablet vorläufig 1280 × 800). Werden Spalten oder Zeilen weniger, bleiben die Tasten außerhalb gespeichert und erscheinen wieder, wenn das Raster wächst. Das fifine-Deck bleibt fest bei 3 × 5.
- **Virtuelle Decks am Bildschirm:** Jedes virtuelle Deck ist ein eigenes Fenster ohne Rahmen. Ein Klick auf eine Taste lässt das aktive Programm aktiv (Tastenkürzel landen also dort). Gedrückt halten funktioniert wie am Gerät. Verschieben am Griffbalken; beim Loslassen dockt das Deck am nächsten Bildschirmrand an (links, rechts, oben oder unten), mit gedrückter Umschalttaste bleibt es frei stehen. Unter „Deck …“: *Fenster anzeigen*, *Immer sichtbar* (sonst klappt es am Rand zu einem schmalen Streifen ein und öffnet sich, wenn die Maus dorthin fährt) und *Platz am Bildschirmrand reservieren* (wie bei der Taskleiste). Position und Bildschirm werden gespeichert. Die Hintergrundfarbe des Fensters (Rand, Abstände, Ecken der Tasten) ist im Deck-Dialog unter „Buttonrahmen anzeigen“ einstellbar, Standard schwarz. Im Bereich „Tasten“ unter dem Menübaum stehen je Menü der Menü-Modus (nur Tablets), der Buttonrahmen, die Rahmenfarbe (Standard dunkelgrau) und die Buttonfarbe (Hintergrund aller Tasten ohne eigene Farbe, auch der leeren; Standard schwarz), für alle Deck-Arten.
- **Tablets als Deck:** Ein Android-Tablet (ab Android 9) mit der BullDeck-App wird zum Deck. Verbindung per **Bluetooth** (Tablet mit dem PC koppeln, in der App den PC wählen). **Ein neues Tablet muss zuerst zugelassen werden:** BullDeck fragt dann über dem Deck „Zulassen / Ablehnen“, die App zeigt „Freigabe nötig“; vorher kann es keine Tasten auslösen. Unter „Deck …“ siehst du die zugelassenen Tablets und kannst eine Zulassung wieder entfernen. Bluetooth nimmt nur gekoppelte, authentifizierte und verschlüsselte Verbindungen an. Ein Tablet-Deck hat höchstens 400 Tasten. Unter „Deck …“ wählst du, welches Tablet zu welchem Tablet-Deck gehört; gibt es nur ein Tablet-Deck ohne Tablet, ordnet BullDeck ein neues Tablet automatisch zu. Die Größe der Tasten richtet sich nach dem Bildschirm des Tablets. Unter „Deck …“ legst du auch die **Ausrichtung** fest (Querformat, Hochformat oder in der App einstellen); das Tablet dreht sich dann nicht mehr mit, nur auf den Kopf (180°) dreht die Anzeige mit.

Alles wird sofort in der `config.json` im Datenordner gespeichert (siehe [Wo liegt was?](#installieren-ohne-selbst-zu-bauen); beim Entwickeln `bin\config.json`). Änderungen von Hand in der Datei übernimmt BullDeck ebenfalls sofort.

## Version und Updates

Oben rechts zeigt die Oberfläche die installierte Version und daneben einen Knopf:
- **Keine neue Version:** Der Knopf öffnet das Repository auf GitHub.
- **Neue Version verfügbar** (Punkt am Knopf): Ein Klick zeigt installierte und aktuelle Version, den Link zum Repository und **„Aktualisieren“**. BullDeck lädt dann `BullDeck-win-x64.zip` aus dem neuesten Release (Fortschritt mit Balken und MB im Dialog), ersetzt die Programmdateien und startet neu. Das Ersetzen läuft in einem eigenen Fenster, das jeden Schritt und jede kopierte Datei zeigt; bei einem Fehler startet die bisherige Version und das Fenster bleibt offen. `config.json`, Plugins und Plugin-Einstellungen bleiben erhalten. Protokoll: `bulldeck-data\logs\update.log` im Datenordner.

BullDeck sieht nur beim Start nach, und nur wenn die letzte Prüfung eine Woche oder länger her ist. Die gefundene Version wird in `bulldeck-data\bulldeck-update.json` gemerkt und gilt bis zur nächsten Prüfung. Sofort prüfen: **Rechtsklick auf den Update-Knopf → „Alles auf Updates prüfen“** – sieht für BullDeck und alle Plugins nach und aktualisiert Knopf, Plugin-Liste und Fußzeile. Das funktioniert nur, wenn das Repository öffentlich ist und einen Release hat. Die Versionsnummer steht in `Directory.Build.props`; bei einem GitHub-Release wird sie aus dem Tag übernommen (`v0.2.0` → 0.2.0).

## Plugins

**Plugins verwalten** (unten rechts in der Oberfläche):

- **Weitere BullWorks-Plugins …:** fragt auf Knopfdruck GitHub nach allen öffentlichen Plugins von `bullworks-at` (Repositorys `BullDeck-…` mit einem Release samt `.streamDeckPlugin`) und zeigt die, die noch nicht installiert sind – mit Version, Beschreibung, „Auf GitHub ansehen“ und **„Installieren“** je Plugin. Geladen wird nur aus genau diesen Repositorys. Die Liste wird 10 Minuten gemerkt; „Neu laden“ fragt sofort nach.
- **Importieren:** Datei `.streamDeckPlugin` oder `.zip` wählen oder einfach ins Fenster ziehen. Das Plugin landet im Ordner `plugins` des Datenordners und startet sofort. Eine neuere Version ersetzt die vorhandene, belegte Tasten und ihre Einstellungen bleiben.
- **Updates:** Beim Start, höchstens einmal pro Woche, sieht BullDeck bei jedem Plugin, das im Manifest unter `URL` ein GitHub-Repository angibt, im neuesten Release nach einer neueren `.streamDeckPlugin`-Datei. Gibt es eine, steht in „Plugins verwalten“ vor „Deaktivieren“ der Knopf **„Update x.y.z“**, und unten auf der Hauptseite ist das Plugin eingerahmt mit „Update verfügbar“. Installiert wird nur über diesen Knopf; Tasten und Einstellungen bleiben. Die zuletzt gefundene neueste Version merkt sich BullDeck bis zur nächsten Prüfung und zeigt sie in „Plugins verwalten“ neben der installierten Version. Der Plugin-Name ist ein Link zur Quelle.
- **Löschen:** beendet das Plugin und löscht seinen Ordner; auf Wunsch werden die Tasten damit gleich geleert.

Von Hand geht es auch: Ordner `*.sdPlugin` in `plugins\` des Datenordners, in `plugins\` neben `BullDeckHost.exe` oder direkt neben `BullDeckHost.exe` legen und BullDeck neu starten. Gibt es ein Plugin doppelt, gilt das im Datenordner.

Ein Plugin ist ein Programm mit deinen Rechten – nur Plugins aus vertrauenswürdiger Quelle importieren. Die Schnittstelle von BullDeck nimmt Befehle nur von der eigenen Oberfläche und von Programmen auf diesem PC an, nicht von fremden Webseiten.

Unterstützt (wie OpenDeck):
- Startdatei `CodePathWin`, `CodePaths`, `CodePath`, auch `manifest.windows.json`
- Plugins als `.exe`, als Node.js-Skript (`.js`/`.mjs`/`.cjs`, Node.js muss installiert sein) oder als HTML-Seite (läuft unsichtbar in Edge)
- Ereignisse: `willAppear`/`willDisappear`, `keyDown`/`keyUp`, Einstellungen und globale Einstellungen, `setTitle`, `setImage` (PNG, JPG, SVG), `setState` inkl. automatischem Zustandswechsel, `showOk`/`showAlert`, `openUrl`, `logMessage`, `sendToPlugin`/`sendToPropertyInspector`
- Einstellungsseiten der Plugins (Property Inspector) in der Oberfläche

Nicht unterstützt: Drehregler/Touch-Leisten (hat das D6 nicht), Multi-Aktionen, Profilwechsel durch Plugins und OpenDeck-Geräte-Plugins (die Hardware steuert BullDeck selbst).

SVG-Bilder rastert der Browser der Oberfläche; ist sie geschlossen, übernimmt das ein unsichtbares Edge. Die Protokolle der Plugins liegen in `bulldeck-data\logs\` im Datenordner.

## Plugins von bullworks-at

Jedes Plugin hat ein eigenes Repository; dort stehen Funktionen, Einstellungen und Grenzen. Das Setup bietet alle zur Auswahl an, die ein veröffentlichtes Release haben.

- [Browser-Favoriten](https://github.com/bullworks-at/BullDeck-browser-favoriten) – eine Taste öffnet am Bildschirm ein Favoriten-Menü wie in Edge (Favoriten von Edge, Chrome oder Firefox); ein Favorit öffnet sich im Standardbrowser.
- [Claude Desktop Usage](https://github.com/bullworks-at/BullDeck-claude-desktop-usage) – Claude-Nutzung (Sitzung und Woche) in Prozent mit der Zeit bis zur Rücksetzung.
- [Copilot Control](https://github.com/bullworks-at/BullDeck-copilot-control) – eine Taste für Copilot: blendet den Copilot-Bereich im aktiven Office-Programm bzw. in Edge ein und aus, sonst die Copilot-App.
- [Dictation](https://github.com/bullworks-at/BullDeck-dictation) – Taste gedrückt halten und sprechen: das Windows-Diktieren schreibt dort, wo der Cursor steht.
- [Fusion Control](https://github.com/bullworks-at/BullDeck-fusion-control) – Tasten mit Icons aus der installierten Autodesk Fusion, bleiben über Fusion-Updates erhalten.
- [Home Assistant Control](https://github.com/bullworks-at/BullDeck-home-assistant) – Tasten aus deinen Home-Assistant-Dashboards (Dashboard → Ansicht → Bereich → Knopf oder Anzeige), bleiben mit der Karte verbunden; nur Verbindung zu deinem Home Assistant, keine Telemetrie.
- [Snowman Shooter](https://github.com/bullworks-at/BullDeck-snowman-shooter) – kleines Spiel: Schneemänner fliegen über den Bildschirm und werden mit der Maus abgeschossen.
- [Sound Control](https://github.com/bullworks-at/BullDeck-sound-control) – Gesamtlautstärke, Lautstärke pro App, Mikrofon und Ausgabegerät, mit aktuellem Zustand auf den Tasten.
- [Teams Control](https://github.com/bullworks-at/BullDeck-teams-control) – Mikrofon, Kamera, Hand heben, Reaktionen, Chat-Emojis, Bildschirm freigeben und mehr für das neue Microsoft Teams. Nach einem Teams-Update im Meeting im Plugin-Ordner `TeamsControl.exe probe --menu` ausführen; das Ergebnis steht in `teams-probe.log` im Plugin-Ordner.
- [Zwischenablage](https://github.com/bullworks-at/BullDeck-Zwischenablage) – Tasten mit hinterlegtem Text für die Zwischenablage: ASCII (z. B. für KI-Prompts in Copilot oder ChatGPT) oder RTF mit Formatierung (z. B. für Signaturen in Outlook oder Word).

## config.json

```json
{
  "device": { "rows": 3, "cols": 5, "image_size": 100, "rotate": 180, "brightness": 80, "sleep_after_min": 0 },
  "gui_port": 28196,
  "decks": [ {
    "id": "fifine", "type": "fifine", "name": "Hardware-Deck",
    "start_page": "main",
    "pages": {
      "main": { "keys": {
        "1,1": { "label": "Teams", "bg": "#4b53bc", "action": { "type": "page", "page": "teams" } },
        "1,2": { "label": "Claude", "icon": "icons/user/claude.png", "plugin": { "uuid": "com.amansprojects.starterpack.openurl", "settings": { "down": "https://claude.ai", "up": "", "anticlockwise": "", "clockwise": "" } } },
        "1,3": { "plugin": { "uuid": "com.github.bullworks-at.teamscontrol.mute", "settings": {} } }
      } }
    }
  } ]
}
```

Jedes Deck steht unter `decks` mit eigenen Seiten und eigener Startseite. Das Hardware-Deck hat immer die Kennung `fifine`; seine Zeilen und Spalten kommen aus `device`. Eine Taste heißt `"zeile,spalte"`, `"1,1"` ist oben links. Eine ältere `config.json` (Seiten direkt unter `pages`, Tasten `"1"` bis `"15"`) stellt BullDeck beim Start automatisch um und legt vorher daneben eine Sicherung `config-sicherung-vor-mehreren-decks-<datum>.json` ab. Eine Taste hat entweder `action` (eingebaut) oder `plugin`. Das Aussehen steuern `label`, `icon`, `bg`, `fg` und `font_size`; bei Plugin-Tasten haben eigene Werte Vorrang vor denen des Plugins.

**Wie in OpenDeck:** „Programm/Befehl starten“, „Webseite öffnen“ und „Eingabe simulieren“ werden genau wie in OpenDeck gespeichert (UUID und Einstellungen des „OpenDeck Starter Pack“). BullDeck führt sie selbst aus, ein Plugin ist nicht nötig:

```json
"1,4": { "label": "Editor", "plugin": { "uuid": "com.amansprojects.starterpack.runcommand",
       "settings": { "down": "notepad", "up": "", "rotate": "", "file": "", "show": false } } },
"1,5": { "plugin": { "uuid": "com.amansprojects.starterpack.openurl",
       "settings": { "down": "https://claude.ai", "up": "", "anticlockwise": "", "clockwise": "" } } },
"2,1": { "label": "Kopieren", "plugin": { "uuid": "com.amansprojects.starterpack.inputsimulation",
       "settings": { "down": "[k(ctrl,p), k(uni('c')), k(ctrl,r)]", "up": "", "anticlockwise": "", "clockwise": "" } } }
```

`down` läuft beim Drücken, `up` beim Loslassen. „Programm/Befehl starten“ führt `cmd /C …` im Benutzerordner aus; `file` schreibt die Ausgabe in eine Datei, `show` zeigt sie auf der Taste. „Eingabe simulieren“ verwendet die Schreibweise von OpenDeck (Bibliothek enigo): `t("Text")`, `k(Taste[,p|r])`, `k(uni('a'))`, `b(l|r|m)`, `m(x,y[,r])`, `s(Rasten[,h])`. `rotate`, `anticlockwise` und `clockwise` gelten in OpenDeck für Drehregler und werden nur mitgespeichert.

Beispiel Shift-Taste („Eingabe simulieren“) – Kurz- und Langform sind gleichwertig:

| Kurzform | Langform | Bedeutung |
|---|---|---|
| `[k(Shift)]` | `[Key(Shift, Click)]` | Shift einmal kurz drücken und loslassen |
| `[k(Shift,p)]` | `[Key(Shift, Press)]` | Shift drücken (halten) |
| `[k(Shift,r)]` | `[Key(Shift, Release)]` | Shift loslassen |

Einmal kurz: `[k(Shift)]` bei *Beim Drücken*, *Beim Loslassen* leer. Halten, solange die Taste gedrückt ist: `[k(Shift,p)]` bei *Beim Drücken*, `[k(Shift,r)]` bei *Beim Loslassen*. Groß-/Kleinschreibung der Tastennamen beachten (`Shift`).

Ältere Tasten im Format `{"type": "url", "url": …}` stellt BullDeck beim Start automatisch auf „Webseite öffnen“ im OpenDeck-Format um.

Eingebaute Aktionen (`"type"`): `hotkey` (`"keys": "ctrl+shift+m"`), `page`, `back`, dazu nur über die Datei: `media` (`play_pause`, `next`, `prev`, `mute`, `vol_up`, `vol_down`), `text`, `run` (`"command"`, optional `"args"`), `focus` (`"process"`, `"launch"`), `brightness` (`"set"`/`"delta"`), `sleep`, `delay` (`"ms"`), `homeassistant` (`"service"`, `"data"`; URL/Token unter `"homeassistant"`), mehrere als Liste. In Listen ist auch `url` (`"url"`) möglich.

**Gerät:** Das D6 (VID `3142`) wird automatisch erkannt, inklusive vertauschter Bildreihen. `BullDeckHost calibrate` prüft Ausrichtung und Reihenfolge; `rotate`, `flip_h`, `flip_v`, `image_map` und `key_map` passen sie an.

## Projektaufbau

| Ordner/Datei | Inhalt |
|---|---|
| `src/` | BullDeckHost.exe: Gerät (`WinHid`, `Deck`, `Protocol`), Darstellung (`Render`), Aktionen, `DeckApp` (Seiten, Plugin-Tasten), `GuiApi` (Schnittstelle), `Plugins` (Plugin-Host), `WebServer`, `AppPaths` (Programm- und Datenordner) |
| `gui/` | Oberfläche (HTML/JS), wird von BullDeckHost.exe ausgeliefert |
| `gui-app/` | BullDeck.exe |
| `installer/` | `BullDeck-Setup.iss` (Inno Setup) und `setup-helper.ps1`: daraus baut die GitHub Action bei jedem Release `BullDeck-Setup.exe` |
| `build.bat` / `start.bat` | bauen nach `bin\` / starten |
| `BullDeck-installieren.bat` | portable Installation von GitHub |

## Geräteprotokoll

Jedes Paket = Report-ID `00` + `CRT\0\0` + Befehl, aufgefüllt auf die Report-Größe (512/1024 Bytes).

| Befehl | Bytes nach `CRT\0\0` | Zweck |
|---|---|---|
| DIS | `DIS` | Display an / aktivieren |
| CONNECT | `CONNECT` | Heartbeat |
| LIG | `LIG 00 00 <0–100>` | Helligkeit |
| CLE | `CLE 00 00 00 <taste\|FF>` | Taste/alle löschen |
| CLE DC | `CLE 00 00 'D' 'C'` | Abmelden |
| BAT | `BAT 00 00 <len_hi> <len_lo> <taste>` + JPEG | Tastenbild |
| STP | `STP` | Bilder übernehmen |
| HAN | `HAN` | Display aus |

Tastenmeldung: `ACK 00 00 'O' 'K' 00 00 <taste> <zustand>`.

## Datenschutz

BullDeck **sammelt keine Daten**, enthält keine Statistik oder Telemetrie und **überträgt nichts über dich oder deine Konfiguration** – weder an mich (den Entwickler, bullworks-at) noch an irgendeinen anderen Web-Dienst.

Die einzigen Verbindungen ins Internet:

- **Update-Prüfung bei GitHub:** beim Start höchstens einmal pro Woche (oder über „Alles auf Updates prüfen“) fragt BullDeck die öffentliche Release-Liste von BullDeck und den Plugins ab. Heruntergeladen wird nur, wenn du auf „Aktualisieren“ bzw. „Update“ klickst.
- **Setup:** lädt BullDeck und die gewählten Plugins von GitHub und bei Bedarf .NET von Microsoft.

Tablets sind nur über Bluetooth mit deinem PC verbunden. Plugins anderer Hersteller können eigene Verbindungen aufbauen – das liegt nicht in der Hand von BullDeck.

## Lizenz und Hinweise

BullDeck steht unter der PolyForm Strict License 1.0.0 (`LICENSE`), © 2026 bullworks-at: Nutzung für nicht-kommerzielle Zwecke erlaubt; Verändern und Weitergeben nicht.

BullDeck ist ein unabhängiges Projekt und steht in keiner Verbindung zu fifine oder MiraBox. „fifine“, „Stream Deck“ und andere Namen sind Marken ihrer jeweiligen Inhaber und werden nur genannt, um die unterstützte Hardware und das Plugin-Format zu beschreiben. Das Geräteprotokoll wurde ausschließlich zur Interoperabilität ermittelt; BullDeck enthält keinen Code und keine Dateien der Hersteller-Software.
