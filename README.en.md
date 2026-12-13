# BullDeck

*[Deutsche Version](README.md)*

BullDeck is an independent Windows app for the **fifine AmpliGame D6** macro deck (15 keys, MiraBox "StreamDock" family). It replaces the vendor software and runs **Stream Deck / OpenDeck plugins**.

**No hardware deck required:** BullDeck also works with an old Android phone or tablet (Android 9 or later) as the key pad – over USB or Bluetooth, using the [BullDeck-tablet](https://github.com/bullworks-at/BullDeck-tablet) app. A virtual deck can also be shown as a window on Windows (floating or docked to a screen edge). Hardware deck, Android devices and virtual decks can be combined freely.

**Tested with:** fifine deck (AmpliGame D6), Android 9 and Android 17, and Windows 11.

| Program | What it does |
|---|---|
| `BullDeck.exe` | The editor window. Starts the background host when needed. |
| `BullDeckHost.exe` | Runs in the background: talks to the deck over USB, runs the plugins, serves the editor. |

## Features

- **Editor:** right-click a key to assign an action. *Standard* actions (keyboard shortcut, run a command, open a URL, simulate input, sub-page, back) are always at the top; run command, open URL and simulate input are stored exactly like OpenDeck's built-in Starter Pack actions (same UUIDs and settings), so they work without a plugin; below them every installed plugin lists its actions. Set a label, an icon (PNG, JPG, GIF, BMP, ICO or SVG; the file dialog opens in the `icons` folder next to `config.json`; images from elsewhere are copied to `icons\user`) and a background per key, drag keys to move them, double-click to try them.
- **Plugins in the Stream Deck format** (`*.sdPlugin` folders with `manifest.json`), so many existing Stream Deck and OpenDeck plugins work. Import `.streamDeckPlugin` / `.zip` files by dropping them onto the window, update and delete them under *Manage plugins*.
- Plugins can be native programs, Node.js scripts or HTML pages (run in a hidden Microsoft Edge). Property inspectors (plugin settings pages) appear in the editor.
- Shows the installed version; when a newer release is published on GitHub, *Update* downloads and installs it (settings and plugins are kept).
- Live updates: deck and editor always show the same page; changes are saved to `config.json` immediately.
- **Multiple decks:** besides the hardware deck (fixed 3 × 5) you can create *virtual decks* (a window on the screen) and *tablet decks* (Android app), each with its own pages, any number of rows and columns and its own key size (default 64 px). The editor checks that the grid fits the screen it is on. A new deck can start as a copy of an existing one, and keys can be copied and pasted between decks via the right-click menu (a key that opens a submenu is copied together with all its submenus). Virtual decks are borderless windows that never take the focus; drag them by the grip bar, they dock to the nearest screen edge (hold Shift to leave them floating). Options: show window, always on top (otherwise they collapse to a thin strip and open on mouse-over) and reserve screen space. Tablet decks: an Android tablet (Android 9+) running the BullDeck app connects via USB cable (USB debugging; BullDeck sets up `adb reverse` itself) or Bluetooth (paired); USB wins if both are connected. Assign the tablet under "Deck …".
- Built-in actions also include media keys, typing text, starting programs, bringing a window to the front, brightness and Home Assistant service calls (see `config.example.json`).

Not supported: dials and touch strips (the D6 has none), multi-actions, profile switching by plugins, and OpenDeck device plugins.

## Requirements

- Windows 10 or 11
- .NET 10 runtime or newer (`winget install Microsoft.DotNet.Runtime.10`)
- Microsoft Edge (for the editor window and for HTML plugins); Node.js only for Node.js plugins

## Install (without building)

Put `BullDeck-installieren.bat` (in this repository and attached to every release) into any folder and double-click it. It creates a `BullDeck` subfolder, downloads the latest release, optionally downloads all BullDeck plugins that have a release on GitHub, offers to install the .NET 10 runtime with winget, optionally creates a desktop shortcut and starts BullDeck. Running it again updates BullDeck and the plugins; `config.json`, icons and plugin settings are kept. The prompts are in German.

## Build and run

1. Install the .NET SDK 10 or newer, e.g. `winget install Microsoft.DotNet.SDK.10`.
2. Run `build.bat`. The result is in `bin\`.
3. Start `bin\BullDeck.exe` (or `start.bat`). For autostart, put a shortcut to `bin\BullDeck.exe --background` into `shell:startup`.

Close the vendor software first, otherwise the deck is busy. If the deck is not plugged in, BullDeck keeps retrying; the editor works anyway.

Plugins are loaded from `bin\plugins\` (and from folders next to `BullDeckHost.exe`). Logs are in `bin\bulldeck-data\logs\`.

For troubleshooting, run `BullDeckHost.exe run` in a console; `BullDeckHost.exe list --all` shows all HID devices and `BullDeckHost.exe calibrate` checks key order and image orientation.

## Plugins by the same author

- [Teams Control](https://github.com/bullworks-at/BullDeck-teams-control) – microphone, camera, raise hand, reactions and chat emojis for the new Microsoft Teams.
- [Sound Control](https://github.com/bullworks-at/BullDeck-sound-control) – master volume, per-app volume, microphone mute and output device switching, with live state on the keys.
- [Claude Desktop Usage](https://github.com/bullworks-at/BullDeck-claude-desktop-usage) – Claude usage (session and week) in percent with the time until the next reset, via the Claude Code login.
- [Dictation](https://github.com/bullworks-at/BullDeck-dictation) – hold a key and speak: Windows dictation types wherever the cursor is.
- [Fusion Icons](https://github.com/bullworks-at/BullDeck-fusion-icons) – keys with icons from your installed Autodesk Fusion, kept across Fusion updates.

## License and notices

BullDeck is released under the [PolyForm Strict License 1.0.0](LICENSE), © 2026 bullworks-at: noncommercial use is permitted; modifying and redistributing are not.

BullDeck is an independent project and is not affiliated with, endorsed or sponsored by fifine, MiraBox or Elgato. "fifine", "Stream Deck" and other names are trademarks of their respective owners and are used only to describe the supported hardware and plugin format. The device protocol was determined solely for interoperability; BullDeck contains no code or files from the vendor software.
