# BullDeck

*[Deutsche Version](README.md)*

> ## ⬇️ Install: just download and run [BullDeck-Setup.exe](https://github.com/bullworks-at/bulldeck/releases/latest/download/BullDeck-Setup.exe)
>
> That's all. When you run it, the setup fetches the **complete program straight from GitHub** (the latest version, built from this repository) and sets everything up – including the BullDeck plugins you pick from a list, autostart and a desktop shortcut. **No admin rights needed.** If .NET 10 is missing, the setup downloads it as well.
>
> **Windows says "Windows protected your PC"?** That is normal for new programs without a purchased code-signing certificate – see the [SmartScreen note](#note-on-windows-smartscreen) below. Click **"More info" → "Run anyway"**.

BullDeck is an independent Windows app for the **fifine AmpliGame D6** macro deck (15 keys, MiraBox "StreamDock" family). It replaces the vendor software and runs **Stream Deck / OpenDeck plugins**.

**No hardware deck required:** BullDeck also works with an old Android phone or tablet (Android 9 or later) as the key pad – over Bluetooth, using the [BullDeck-tablet](https://github.com/bullworks-at/BullDeck-tablet) app. A virtual deck can also be shown as a window on Windows (floating or docked to a screen edge). Hardware deck, Android devices and virtual decks can be combined freely.

**Tested with:** fifine deck (AmpliGame D6), Android 9 and Android 17, and Windows 11.

| Program | What it does |
|---|---|
| `BullDeck.exe` | The editor window. Starts the background host when needed. |
| `BullDeckHost.exe` | Runs in the background: talks to the deck over USB, runs the plugins, serves the editor. |

## Features

- **More BullWorks plugins …** (in "Manage plugins"): lists all public plugins of `bullworks-at` on GitHub (repositories `BullDeck-…` with a release containing a `.streamDeckPlugin`) that are not installed yet, each with an **Install** button. Downloads only from exactly these repositories.
- **Editor:** right-click a key to assign an action. *Standard* actions (keyboard shortcut, run a command, open a URL, simulate input, *icon from program* takes the icon of a running program or an .exe (stored locally under icons\programme), shortcut can *repeat* while held like the keyboard (Windows repeat delay/rate, read once at start), sub-page – new or picked from the existing ones; when deleting such a key BullDeck lists other places that still link the sub-page and asks whether to delete the sub-page too –, back; on tablet decks also *start Android app*, picked from the apps the connected tablet reports, with its icon, and *tablet battery* showing the charge in percent; background green / orange below 20 % / red below 10 %) are always at the top; run command, open URL and simulate input are stored exactly like OpenDeck's built-in Starter Pack actions (same UUIDs and settings), so they work without a plugin; below them every installed plugin lists its actions. Icon size per key: default or *fill the whole key* (label drawn on top). Set a label, an icon (PNG, JPG, GIF, BMP, ICO, SVG or Android vector drawables – `.xml` with `<vector>`, converted to SVG in `icons\user`; the file dialog opens in the `icons` folder next to `config.json`; images from elsewhere are copied to `icons\user`) and a background per key, drag keys to move them, double-click to try them.
- *Simulate input* example (Shift key) – short and long form are equivalent:

  | Short | Long | Meaning |
  |---|---|---|
  | `[k(Shift)]` | `[Key(Shift, Click)]` | tap Shift once (press and release) |
  | `[k(Shift,p)]` | `[Key(Shift, Press)]` | press (hold) Shift |
  | `[k(Shift,r)]` | `[Key(Shift, Release)]` | release Shift |

  Tap once: `[k(Shift)]` in *on press*, leave *on release* empty. Hold while the key is held: `[k(Shift,p)]` on press, `[k(Shift,r)]` on release. Key names are case-sensitive (`Shift`).
- **Plugins in the Stream Deck format** (`*.sdPlugin` folders with `manifest.json`), so many existing Stream Deck and OpenDeck plugins work. Import `.streamDeckPlugin` / `.zip` files by dropping them onto the window, update and delete them under *Manage plugins*.
- Plugins can be native programs, Node.js scripts or HTML pages (run in a hidden Microsoft Edge). Property inspectors (plugin settings pages) appear in the editor.
- Shows the installed version; when a newer release is published on GitHub, *Update* downloads and installs it with visible progress (download bar, then a window listing every copied file; settings and plugins are kept).
- Per key: label, icon, background and **text colour** (default white; also passed to plugins as `titleColor`). "Entfernen" can also hide a plugin's own image. Icons a plugin ships in an `icons` folder are copied to `icons\<repository name>` and show up in "Icon wählen".
- **Light and dark:** the interface follows the Windows setting. Colours and fonts come from the shared design template [bullworks-design](https://github.com/bullworks-at/bullworks-design).
- **Store configuration on the tablet:** tablet decks have the option "Konfiguration auch am Tablet speichern" under "Deck …". Every change is then also stored in the app on the tablet, including own icons. When connecting, the newer version wins; a newer one from the tablet is taken over after backing up config.json.
- **Export and import menus:** "Menü exportieren" saves the shown menu with its submenus and own icons as a file (`*.bulldeck-menu.json`). "Menü importieren …" opens such a file and shows the original on the right as a small deck with the same rows and columns (keys of missing plugins show their name). Create and open a new empty menu on the left, then drag single keys over onto free keys, or use "Alle Tasten übernehmen" (copy all, same positions – only if the deck has at least as many keys as the original). Occupied keys are never overwritten.
- **Menus for games:** for tablet decks (Android), "Deck …" shows all menus as a tree. Each menu has a key mode (standard, game mode, extended game mode); game modes send their shortcuts with scan codes and a short hold time, so games that read the keyboard directly recognise them; a key stays pressed as long as you hold the deck key (e.g. for walking).
- Live updates: deck and editor always show the same page; changes are saved to `config.json` immediately.
- **Multiple decks:** besides the hardware deck (fixed 3 × 5) you can create *virtual decks* (a window on the screen) and *tablet decks* (Android app), each with its own pages, any number of rows and columns and its own key size (default 64 px). The editor checks that the grid fits the screen it is on. A new deck can start as a copy of an existing one, and keys can be copied and pasted between decks via the right-click menu (a key that opens a submenu is copied together with all its submenus). Virtual decks are borderless windows that never take the focus; drag them by the grip bar, they dock to the nearest screen edge (hold Shift to leave them floating). Options: show window, always on top (otherwise they collapse to a thin strip and open on mouse-over) and reserve screen space. Tablet decks: an Android tablet (Android 9+) running the BullDeck app connects via Bluetooth (pair the tablet with the PC and pick the PC in the app). A new tablet must be approved first: BullDeck asks "Zulassen / Ablehnen" (allow / reject) above the deck and the app shows "Freigabe nötig"; until then it cannot trigger keys. Approved tablets are listed under "Deck …" and can be removed there. Bluetooth only accepts paired, authenticated and encrypted connections. A tablet deck has at most 400 keys. Assign the tablet and choose its **orientation** (landscape, portrait or set in the app) under "Deck …"; the display then stays fixed and only follows a 180° turn.
- **Key frame:** per deck ("Deck …") choose a thin dark-grey frame with rounded corners around all keys, only around assigned keys, or none (default). It is part of the key image, so it shows on the device, virtual decks, tablets and in the preview.
- **Virtual deck colour:** the background colour of a virtual deck window (border, gaps, key corners) can be set in the deck dialog below "Show key frame"; default black. Directly below the frame option you also set the frame colour (default dark grey) and the key colour (background of all keys without their own colour, including empty ones; default black), both for all deck types.
- **Window:** drag the divider between deck and settings (double-click resets it). BullDeck remembers that width and the window size and position and reopens the window the same way.
- Built-in actions also include media keys, typing text, starting programs, bringing a window to the front, brightness and Home Assistant service calls (set in `config.json`; see the *config.json* section of the [German README](README.md#configjson)).

Not supported: dials and touch strips (the D6 has none), multi-actions, profile switching by plugins, and OpenDeck device plugins.

## Requirements

- **Windows only:** Windows 10 or 11 (BullDeck and all its plugins)
- .NET 10 runtime or newer – the setup downloads it automatically if missing (no admin rights); for building or the portable install: `winget install Microsoft.DotNet.Runtime.10`
- Microsoft Edge (for the editor window and for HTML plugins); Node.js only for Node.js plugins

## Install (without building)

The setup (link at the top; attached to every release, the link always points to the latest one) is a small **web installer** in German and English:

1. It downloads `BullDeck-win-x64.zip` from the latest release and unpacks it to `%LocalAppData%\Programs\BullDeck`.
2. If the .NET 10 runtime is missing, it downloads it from Microsoft into the `dotnet` subfolder of the program folder – no admin rights, used only by BullDeck and its plugins.
3. **Pick your plugins:** the setup asks GitHub for all public `BullDeck-…` repositories of bullworks-at whose latest release contains a plugin package and lists them with check boxes (name, description, version; all preselected). The selected ones are downloaded to `%LocalAppData%\BullDeck\plugins`. New plugin repositories show up automatically. Optionally it also enables autostart, creates a desktop shortcut and downloads ADB for tablets over USB.
4. It adds a Start menu entry and an entry under *Settings → Apps → Installed apps*, closes the fifine software if it is running and starts BullDeck.

Program files live in `%LocalAppData%\Programs\BullDeck`, your data (`config.json`, imported plugins, icons, logs, plugin settings) in `%LocalAppData%\BullDeck`. Run the setup again (or use *Update* in the editor) to update; your settings are kept. Uninstalling asks whether to delete your settings as well.

### Note on Windows SmartScreen

On first run Windows will probably show a blue **"Windows protected your PC"** window ("Unknown publisher"), and your browser may warn that the file "isn't commonly downloaded". SmartScreen does this for every program that is not signed with a purchased code-signing certificate and has few downloads yet – normal for small private projects, not a sign of malware.

- **SmartScreen window:** click **"More info"**, then **"Run anyway"**.
- **Edge:** in the downloads list, **"…" → "Keep"**, then **"Show more" → "Keep anyway"** if asked.
- **Chrome:** **"Download anyway"** / **"Keep"** in the downloads list.

Only download the setup from this repository's [releases page](https://github.com/bullworks-at/bulldeck/releases). It is not uploaded by hand but built automatically by GitHub from the code in this repository (`.github/workflows/build.yml`). The setup itself only downloads from `github.com/bullworks-at`, Microsoft (.NET) and, if selected, Google (ADB).

### Alternative: portable

Put `BullDeck-installieren.bat` (in this repository) into any folder and double-click it. It creates a `BullDeck` subfolder containing program **and** data and optionally downloads all BullDeck plugins; the .NET 10 runtime must be installed. The prompts are in German. BullDeck runs portable whenever a `config.json` (or an empty `portable.txt`) lies next to `BullDeckHost.exe`; otherwise it uses `%LocalAppData%\BullDeck`.

## Build and run

1. Install the .NET SDK 10 or newer, e.g. `winget install Microsoft.DotNet.SDK.10`.
2. Run `build.bat`. The result is in `bin\` and runs portable (data, plugins and icons stay in `bin\`). Plugin repositories (`BullDeck-…`) next to this one are built into `bin\plugins\` as well.
3. Start `bin\BullDeck.exe` (or `start.bat`). For autostart, put a shortcut to `bin\BullDeck.exe --background` into `shell:startup`.

Close the vendor software first, otherwise the deck is busy. If the deck is not plugged in, BullDeck keeps retrying; the editor works anyway.

Plugins are loaded from `plugins\` in the data folder (`%LocalAppData%\BullDeck\plugins` when installed, `bin\plugins\` when built), from `plugins\` next to `BullDeckHost.exe` and from folders next to it. Logs are in `bulldeck-data\logs\` in the data folder.

**Plugin updates:** at start-up, at most once a week, BullDeck checks the latest GitHub release of every plugin whose manifest `URL` points to a GitHub repository. If a newer `.streamDeckPlugin` is available, "Manage plugins" shows an **"Update x.y.z"** button (before "Disable") and the footer of the main page frames the plugin with "Update verfügbar". Updates are only installed via that button; keys and settings are kept. The latest version found is remembered until the next check and shown in "Manage plugins" next to the installed version. The plugin name links to its source. To check right away, right-click the update button → "Alles auf Updates prüfen" (BullDeck and all plugins).

For troubleshooting, run `BullDeckHost.exe run` in a console; `BullDeckHost.exe list --all` shows all HID devices and `BullDeckHost.exe calibrate` checks key order and image orientation.

## Plugins by the same author

Each plugin has its own repository with features, settings and limits. The setup offers every plugin that has a published release.

- [Browser-Favoriten](https://github.com/bullworks-at/BullDeck-browser-favoriten) – one key opens an on-screen favorites menu like in Edge (favorites of Edge, Chrome or Firefox); a favorite opens in the default browser.
- [Claude Desktop Usage](https://github.com/bullworks-at/BullDeck-claude-desktop-usage) – Claude usage (session and week) in percent with the time until the next reset, via the Claude Code login.
- [Copilot Control](https://github.com/bullworks-at/BullDeck-copilot-control) – one key for Copilot: toggles the Copilot pane in the active Office program or Edge, otherwise the Copilot app.
- [Dictation](https://github.com/bullworks-at/BullDeck-dictation) – hold a key and speak: Windows dictation types wherever the cursor is.
- [Fusion Control](https://github.com/bullworks-at/BullDeck-fusion-control) – keys with icons from your installed Autodesk Fusion, kept across Fusion updates.
- [Home Assistant Control](https://github.com/bullworks-at/BullDeck-home-assistant) – keys from your Home Assistant dashboards (dashboard → view → section → button or sensor), kept linked to the card; talks only to your Home Assistant, no telemetry.
- [Snowman Shooter](https://github.com/bullworks-at/BullDeck-snowman-shooter) – a small game: snowmen fly across the screen and you shoot them with the mouse.
- [Sound Control](https://github.com/bullworks-at/BullDeck-sound-control) – master volume, per-app volume, microphone mute and output device switching, with live state on the keys.
- [Teams Control](https://github.com/bullworks-at/BullDeck-teams-control) – microphone, camera, raise hand, reactions, chat emojis, screen sharing and more for the new Microsoft Teams.
- [Zwischenablage](https://github.com/bullworks-at/BullDeck-Zwischenablage) – keys with stored text for the clipboard: plain ASCII (e.g. AI prompts for Copilot or ChatGPT) or formatted RTF (e.g. signatures in Outlook or Word).

## Privacy

BullDeck **collects no data**, contains no statistics or telemetry and **transmits nothing about you or your configuration** – neither to me (the developer, bullworks-at) nor to any other web service.

The only internet connections:

- **Update check on GitHub:** at start-up at most once a week (or via "Alles auf Updates prüfen") BullDeck reads the public release list of BullDeck and the plugins. Downloads happen only when you click "Aktualisieren" / "Update".
- **Setup:** downloads BullDeck and the selected plugins from GitHub and, if needed, .NET from Microsoft.

Tablets are connected to your PC only via Bluetooth. Third-party plugins may open their own connections – that is outside BullDeck's control.

## License and notices

BullDeck is released under the [PolyForm Strict License 1.0.0](LICENSE), © 2026 bullworks-at: noncommercial use is permitted; modifying and redistributing are not.

BullDeck is an independent project and is not affiliated with, endorsed or sponsored by fifine, MiraBox or Elgato. "fifine", "Stream Deck" and other names are trademarks of their respective owners and are used only to describe the supported hardware and plugin format. The device protocol was determined solely for interoperability; BullDeck contains no code or files from the vendor software.
