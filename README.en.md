# EdgePad · Trackpad Edge Gestures

**简体中文** ｜ **English**

Give a Windows Precision Touchpad the edge gestures Windows never shipped: **edge swipes (volume, scroll, screen brightness, back/forward), corner double/triple taps, three- & five-finger drag/pinch, two-finger L/X drawing, per-app two-finger radial menu, 9-zone video mode, and a 5×4 virtual numpad** — read straight off the trackpad, with no vendor driver and no system settings touched.

Built and verified on an Apple Magic Trackpad 2 (USB / PTP mode). Any trackpad that exposes a PTP collection (Usage Page `0x0D` / Usage `0x05`) should work.

![Main window](docs/screenshot-edge.png)

> The app UI and the design notes (`docs/edge-pad.md`) are currently Chinese-only.

## What it solves

On Windows a Magic Trackpad can only use the stock three/four-finger gestures — edges and corners do nothing.
EdgePad turns the four edges and the four corners into independent trigger zones: start a swipe inside an edge and the action fires,
and **the cursor stays put** while an edge gesture runs, so the pointer never drifts away with your hand — while a window drag takes the pointer along with the window, so it is still on the window when you let go.

| Zone | Gesture | Default action |
|---|---|---|
| Left edge | swipe up / down | volume + / volume − |
| Right edge | swipe up / down | scroll up / scroll down |
| Top edge | swipe left / right | brightness − / brightness + (DDC/CI + WMI) |
| Bottom edge | swipe left / right | back / forward (Alt+← / Alt+→) |
| Edges | double tap | Left: mute · Top: snip screenshot (Win+Shift+S) · Bottom: play/pause · Right: middle mouse button (new installs only; existing configs keep their previous value) |
| Corners | double / triple tap | Top-left ×2: Esc · Top-right ×2/×3: window / full screenshot · Bottom-left ×2/×3: next / prev track |
| Whole pad | three-finger drag / pinch in / pinch out | unbound (warns to disable system 3-finger gestures; supports window drag, left-button drag, or shortcuts) |
| Whole pad | three-finger draw L / X / circle / Z / S | unbound (coexists with 3-finger gestures: when any trace action is bound, three-finger movement is recognized as a trace first) |
| Whole pad | five-finger drag / pinch | drag window (cursor follows, snaps on release) / maximize⇄minimize / maximize |
| Whole pad | two-finger L / X / circle / Z / S | lock screen / close window (disabled by default) / unbound |
| Whole pad | custom recorded gestures | record any shape on the "Whole pad" page; bind actions for two-finger / three-finger separately |

Every action can be remapped to any key chord, a command line, or a built-in action (volume, brightness, screenshot, media keys, window ops, left-button drag, scroll, lock screen),
and each action has its own on/off switch.
When binding an action you can search by Chinese name, English ID, or pinyin initials — fuzzy matching, filtered as you type, ↑↓ to move, Enter / click to pick.

**Corners vs. edges**: a corner is both the intersection of two edges and its own tap zone — a **swipe** starting in a corner still uses the edge gesture,
a **double/triple tap** uses the corner action. The bottom-right corner sits inside the palm-rejection zone by default.

| Edge taps | Whole-pad gestures |
|---|---|
| ![Edge taps](docs/screenshot-tap.png) | ![Whole pad](docs/screenshot-pad.png) |

### 9-Zone Video Mode

![Video mode](docs/screenshot-video.png)

## Other details

- **Palm rejection**: a permanent palm zone in the bottom-right corner (resizable by dragging) plus a full pause while you type (detected from raw keyboard input)
- **Click suppression**: an edge double tap swallows the synthetic click Windows generates for "tap to click", so you don't accidentally click something
- **Receipts & HUD**: screenshots, media keys, and screen brightness pop a flicker-free dark toast (brightness renders a live progress bar; media toasts include the playing track)
- **Wireless battery indicator**: for Bluetooth / BLE wireless touchpads (or HID battery-reporting wireless pads), live battery percentage appears in the top bar and tray tooltip

| Floating mini window | Toast |
|---|---|
| ![Mini window](docs/screenshot-mini.png) | ![Toast](docs/screenshot-toast.png) |

- **Lives in the tray**: keeps working when minimized to the tray; optional run-at-login
- **Single instance**: double-clicking `EdgePad.exe` again does not open a second window — it brings the existing one (even if hidden in the tray) to the front
- **One-click updates**: silently checks GitHub Releases 8 seconds after startup (can be turned off), or use the "Check for updates" button in the status bar; when a new version exists, one click downloads it, verifies SHA256, replaces the exe in place and restarts — settings and gesture mappings are kept
- **Two-finger radial menu (per-app Clutch + Marking Menu)**:
  - **Conflict-free trigger**: hold one finger still on the middle of the bottom edge (400 ms default) to pop a click-through radial HUD and freeze the cursor; any horizontal swipe disqualifies the touch session until lift so mid-swipe pauses never trigger accidentally. Includes an optional "Two-finger only" zero-conflict mode alongside instant zero-wait opening when a second finger touches down.
  - **Relative vector & two-layer arc**: the second finger's touchdown point becomes the relative center, with three radius rings — center deadzone (cancel), 8-sector inner ring, and a local 2nd-layer arc (up to 4 sub-items) that expands only for the active sector. Pops centered at the cursor (auto-clamped to screen bounds) or screen center.
  - **Release & repeat**: lifting the selector finger executes immediately and keeps the menu open for rapid repeats while the thumb remains down (optional auto-close after single execution).
  - **Per-app priority + slot inheritance**: ships with **Global** plus **Browser / Excel / PowerPoint / Word / VS Code** presets, with smart WPS Office All-in-One document detection (spreadsheets / presentations / documents). Empty app slots inherit from Global, and sectors can bind chords, multi-step sequences, commands, or reuse any built-in gesture action.
- **Video mode (9-zone viewing interaction)**: manual toggle via tray menu, any bound gesture, or the "Video Mode" tab. When active, edge bands widen automatically (15% default, resizable right on the pad preview), the palm zone releases the right edge & bottom-right corner, both main & mini pad views switch to the 9-zone layout, and a low-opacity click-through badge appears in the top-right corner:
  - **Bottom edge**: velocity-tiered seek (SMTC first, automatic 120ms-throttled arrow-key fallback) · double tap = play/pause
  - **Left / Right edge**: vertical swipe = brightness / volume · double tap = night brightness preset / mute
  - **Top edge**: horizontal ratchet speed (`0.75×`–`2.0×`) · double tap = reset `1.0×`
  - **Four corners**: TL ×2 = fullscreen · TR ×2 = exit video mode · BL / BR ×2 = previous / next episode
  - **Whole pad multi-finger**: cursor remains free by default; 2-finger 350ms hold = temporary `2.0×` (releases on lift), 2-finger pinch = fullscreen/exit, 3-finger horizontal swipe = prev/next episode; optional "Immersive Lock" maps the whole pad to mobile-style video controls
  - **Hybrid backend & IME bypass**: auto-detects Bilibili (`[`/`]` episodes, `F` fullscreen, hold `→` 2×), YouTube, PotPlayer, VLC, mpv, and Windows Media Player (SMTC playback rate + `F11` fullscreen), plus a built-in **"Browser + Global Speed"** preset (`D`/`A`/`S`) for Plyr and all HTML5 web players; character hotkeys automatically bypass Chinese IME interception
- **Config profiles**: the "Profile" button exports gesture mappings / thresholds to JSON and imports them back. WebDAV sync supports picking a platform (Jianguoyun / Nextcloud / other), then just entering the account; a missing EdgePad folder is created automatically with `EdgePad/profile.json`. "Sync" merges per action, while upload / download overwrite; the WebDAV password is encrypted with Windows DPAPI on this machine
- **Safe reset**: "Restore defaults" asks for confirmation and backs up the current settings to `%APPDATA%\EdgePad\settings-backup-*.json`; it only resets gesture mappings / thresholds / gesture toggles, keeping WebDAV credentials and machine preferences
- **Performance**: report handling P50 0.01 ms (P99 0.03 ms) · frame interval 8.0 ms / 125 Hz; a built-in UI-thread stall probe records who blocked it in the log

## Quick start

### Download

Grab `EdgePad.exe` from [Releases](https://github.com/lyfZhixing/edgepad/releases) — single file, no install, runtime included — and run it.
Windows may warn about an unknown publisher on first run: choose "More info → Run anyway".

You only need to do this once: the app checks for new versions itself, and one click on "Update to vX.Y.Z" downloads, replaces and restarts.

### Build it yourself

Requires the .NET 10 SDK:

```bash
cd edgepad
dotnet build -c Release
./bin/Release/net10.0-windows10.0.19041.0/EdgePad.exe
```

Single-file bundle:

```bash
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Requirements and limits

- **Precision Touchpad only** (device manager shows "HID-compliant touch pad" and it exposes a PTP collection).
  A plain mouse, or an older Synaptics/Elan (PS/2) touchpad, will not work.
- System-level three/four-finger gestures and two-finger scrolling **cannot be intercepted from user mode**: drawing an L or an X with two fingers
  will scroll the page at the same time. Turning off two-finger scrolling (Settings → Bluetooth & devices → Touchpad) is recommended —
  right-edge scrolling already covers it.
- Three-finger drag/pinch collides with Windows three-finger gestures and five-finger pinch may collide with four-finger gestures; setting the corresponding Windows touchpad gestures to "None" is recommended.
- Cursor freezing is system-wide (`ClipCursor` pinned to 1×1) and only lasts as long as the gesture (usually well under a second); during a window drag the pointer follows the window instead (see `docs/edge-pad.md` §4.1).
- Thresholds, edge-band widths and the palm zone are all adjustable in the UI.

## Repository layout

| Path | What it is |
|---|---|
| `*.cs` / `*.xaml` | The app itself (WPF, target framework `net10.0-windows10.0.19041.0`) |
| `Engine.cs` | Gesture state machine: edge latching, direction, tap chains, 3-/5-finger drag & pinch, two-finger patterns |
| `Brightness.cs` | Background coalesced screen brightness control (DDC/CI primary + WMI fallback) |
| `TouchpadBattery.cs` | Wireless touchpad battery reader (Bluetooth PnP `ContainerId` + HID battery feature reports) |
| `TouchpadSource.cs` | Enumerates PTP collections, decodes HID reports into contacts |
| `Updates.cs` | GitHub Release check, download + SHA256 verification, in-place exe replace & restart |
| `VideoMode.cs` | 9-zone video mode: hybrid SMTC + player/site/Global Speed backend, speed ratchet & temp 2× |
| `NumpadMode.cs` / `NumpadOverlay.xaml*` | 5×4 virtual touchpad numpad and bottom-right live HUD overlay |
| `RadialMenuMode.cs` / `RadialConfig.cs` / `RadialOverlay.xaml*` / `RadialSectorDialog.cs` | Per-app two-layer radial menu: state machine, slot inheritance, click-through HUD & sector editor |
| `ForegroundApp.cs` | Shared foreground window detector (including WPS All-in-One sub-app resolution & window maximize/topmost) |
| `SearchCombo.cs` | Searchable dropdown for action binding (Chinese / English / pinyin fuzzy match) |
| `GestureProfile.cs` | Export/import model for gesture profiles: validation, unknown-action fallback, clamping |
| `ProfileDialog.cs` | "Profile" dialog: local JSON import/export + WebDAV upload / download / sync |
| `WebDav.cs` | Minimal WebDAV client (GET / PUT / HEAD, Basic auth) |
| `Secret.cs` | Windows DPAPI encryption for the WebDAV password |
| `PadView.cs` | Renders the pad map and handles edge-band dragging |
| `docs/edge-pad.md` | Full design record (Chinese): decisions, measured numbers, debugging history |
| `tools/*.ps1` | Dev helpers: screenshots, window lookup, clipboard, CPU/log watching |

## Self-checks

```bash
EdgePad.exe --selftest        # gesture state machine, video mode, numpad, radial menu, traces & recorded gestures, 156 cases
EdgePad.exe --patterntest     # two-finger pattern recognition, 11 cases
EdgePad.exe --migratetest     # settings migration, 26 cases
EdgePad.exe --brightnesstest  # screen brightness read/write check
EdgePad.exe --batterytest     # wireless touchpad battery probe
EdgePad.exe --perftest        # per-frame cost of the hot path
EdgePad.exe --scrollbench     # scroll / injection / logging timings
EdgePad.exe --updatecheck     # query the latest GitHub Release (writes updatetest.txt)
EdgePad.exe --videotest       # video-mode check: read the current media session, seek & pause once
EdgePad.exe --profiletest     # profile check: import/export round-trip, validation, DPAPI
EdgePad.exe --webdavtest URL  # WebDAV check: URL is the root; creates EdgePad/profile.json under it
EdgePad.exe --hudtest         # gesture cheat-sheet HUD check (show / hide wiring)
EdgePad.exe --soundtest       # sound rendering check (click / feedback sounds, writes soundtest.txt)
```

## License

[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-red.svg)](LICENSE)

[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE) (`LicenseRef-MITNC-1.0`) — Permissive MIT-style terms for everyone except Anthropic, PBC.
