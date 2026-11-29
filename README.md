# TimeWidget

A collection of lightweight always-on desktop widgets for Windows, living in the system tray.
Written in C# / WPF on .NET 9.

## Features

Open any widget from the tray icon (double-click opens the clock):

| Widget | Description |
| --- | --- |
| Clock | Main clock with date and marquee text |
| Files | Quick-access file/folder launcher |
| Media | Now-playing info with progress, seek and album cover |
| Weather | Current conditions and multi-day forecast; China city catalog + alerts |
| Alarm / Timer | Alarms, timers and stopwatch with a ringing window |
| AI Search | Quick AI query box (bring your own API key) |
| Calendar | Month view with per-day events |
| Schedule | Course timetable with week rotation |
| VPN Shortcuts | Launch configured VPN entries |
| Quick Settings | Widget configuration, theme and window snapping |
| Performance | CPU / memory / GPU monitoring |
| Network Traffic | Live up/down throughput |
| Audio Control | Per-application volume sessions and spectrum view |
| Finance | Transactions and purchase plans |

Widgets support drag-to-move, window snapping, and remember their position and
appearance between runs.

## v2.0 Dark Glass × Swiss / Constructivist UI

TimeWidget v2.0 overhauls every widget, dialog, tray menu and context menu into a cohesive
**Dark Glass × Swiss / Constructivist × HyperOS / HarmonyOS** visual system:

- **Default live Gaussian blur & adjustable translucency**: Every desktop widget (except Media)
  enables real-time Windows DWM Acrylic Gaussian blur (`ACCENT_ENABLE_ACRYLICBLURBEHIND`, with
  automatic fallback to `BLURBEHIND` and wallpaper Gaussian blur) by default at **45% dark glass tint**,
  with specular corner glow, directional rim lighting, and soft drop shadows. Use **背景不透明度**
  (0–100%) and **实时背景模糊** in any widget's right-click menu to tune per widget type.
- **Custom accent color palette**: Open **强调色设置…** from any widget or the tray menu to pick
  from curated Swiss/HyperOS presets, a 2D saturation/value palette + hue bar, or direct Hex/RGB input.
  All open widgets recolor live in real time.
- **Mini Mode (1D scaling)**: Right-click any widget (including Media) → **迷你模式（尺寸缩放）** to
  switch between **100% 标准**, **67% 迷你（三分之二）**, and **50% 超迷你（二分之一）** with every
  interaction, snap guide, and live blur preserved.
- **Bold display typography with slashed zero**: Defaults to **Spotify Mix Bold** (OpenType `ss05`
  diagonal slashed `0`) when installed locally, with automatic fallback to embedded OFL
  **JetBrains Mono Bold** (slashed `0`). Right-click → **数字字体** also lets you switch live between
  **Montserrat Bold**, **Futura / Jost* Bold**, and **DIN Bold**.
- **Zero stock Windows UI**: Tray menu, all widget context menus (unified Chinese with Segoe Fluent
  Icons), confirmation dialogs (`ThemedMessageBox`), scrollbars, dropdowns, sliders, checkboxes,
  switches, tooltips, and resize grips are all custom-themed.
- **Media blurred album cover & UIA accessibility**: The Media widget renders a seamless
  edge-to-edge Gaussian-blurred album cover backdrop and exposes Title, Artist, Progress
  (`RangeValueProvider`), Album Cover (`ImageAutomationPeer`), and playback controls to Windows UI Automation.
- **Google Calendar sync**: The Calendar widget supports both zero-config read-only **iCal (`.ics`)**
  subscriptions and interactive **Google OAuth 2.0 (PKCE)** login (with optional edit/delete write-back),
  plus **一键同步谷歌日历** in its right-click menu and header bar.

## Folder navigation

Files now lists the current directory's files and folders without recursion.
Folders appear first. Use **Sort by** for modified time, name, size or type;
**Show folders** controls directory visibility. Single-click a folder to navigate,
use the up-arrow button for its parent, and double-click a file to open it.
The selected folder and sorting preferences survive a restart.

## Album art for streaming players

The Media widget normally uses the artwork a player publishes through Windows'
System Media Transport Controls. Some players only publish artwork for files in
their own library, so streaming tracks can come through without a cover.

ECHO NEXT is one such player: it drives SMTC from a separate helper process and
derives the cover from the *local library* cover id, so streaming tracks (NetEase
Cloud Music, and similar sources) reach SMTC with no artwork at all.

TimeWidget handles this by, for ECHO, also querying ECHO's local
wallpaper-engine integration endpoint (`http://127.0.0.1:47668/snapshot`),
reading the current track's `coverUrl`, and fetching the image directly. NetEase
URLs are requested at 500×500 instead of the low-resolution thumbnail the player
requested. When ECHO is not running, or the endpoint is unavailable, the widget
simply falls back to the player's own artwork.

Nothing is sent anywhere: the only external requests are to the cover URL the
player itself advertised.

## Spectrum and playback progress

The spectrum bars are driven by a WASAPI loopback capture of the default output
device, so they follow whatever is actually audible — not the media session's
metadata. Two things made the bars look dead in practice:

* A fixed FFT gain. Music played at a normal listening level lands around
  −35 dBFS, far below what a fixed gain turns into visible bars. The analyzer now
  measures the peak/RMS of each 4096-sample block and applies a smoothed
  automatic gain (fast attack, slow release, capped at 24×) with a silence gate,
  so quiet playback renders the same shape as loud playback while real silence
  still produces an empty spectrum.
* A stale capture device. If the default output device changes (headphones
  plugged in, a new DAC selected), a loopback stream bound to the old endpoint
  keeps delivering zeroed buffers forever. The widget now compares the current
  default endpoint against the one it is capturing and rebinds when they differ,
  and it also treats "samples arriving but all flat while playing" as a stale
  capture.

Playback progress has a similar split. Players that publish a real SMTC timeline
(Windows Media Player, most browsers, local files) get a normal seekable
progress bar. The official NetEase Cloud Music client publishes *no* timeline at
all — `EndTime`, `MinSeekTime`, `MaxSeekTime` and `Position` are all zero and
`IsPlaybackPositionEnabled` is false — so there is no duration to divide by.
For those players the widget shows the elapsed playback time and an animated
indeterminate bar instead of a frozen `00:00 / --:--`. Seeking stays disabled
because the player does not accept position changes.

## Requirements

- Windows 10 version 1809 (build 17763) or newer
- Windows x64

## Install / Run

The release package is **self-contained** — no .NET runtime installation is needed.

1. Download `TimeWidget-win-x64.zip` from
   [Releases](https://github.com/bismuth083083-stack/TimeWidget/releases) (or the repo root).
2. Extract the zip anywhere (e.g. `C:\Program Files\TimeWidget`).
3. Double-click `TimeWidget.exe`.

The app starts in the system tray. Double-click the tray icon to open the clock widget,
or right-click it to open any other widget. Use **Exit** in the tray menu to quit.

On first launch the app registers itself as a current-user startup item so the widgets
come back after sign-in. To skip that once, set the environment variable
`TIMEWIDGET_SKIP_STARTUP_REGISTRATION=1` before launching.

## Where data is stored

User data lives under `%APPDATA%`, never next to the executable, so the app can be
installed to a read-only location:

- `%APPDATA%\TimeWidget\settings.json` — widget settings and layout
- `%APPDATA%\TimeWidget\weather-cache.json` — weather cache
- `%APPDATA%\TimeWidget\weather-alerts\` — weather alert cache
- `%APPDATA%\DesktopMiniWidgets\` — alarms, calendar events, courses, VPN shortcuts, finance data

## Building from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```powershell
# Publish + stage dist/ + create TimeWidget-win-x64.zip
pwsh ./build.ps1

# Same, and copy the single exe to C:\Program Files\TimeWidget
pwsh ./build.ps1 -Install
```

Or with the CLI directly:

```powershell
dotnet publish TimeWidget.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true
```

## Project layout

```
TimeWidget/
  App.xaml(.cs)              application entry + tray icon
  MainWindow.xaml(.cs)       clock widget
  *WidgetWindow.xaml(.cs)    one window per widget
  *Dialog.xaml(.cs)          editor dialogs
  Controls/                  custom WPF controls (spectrum bars, weather icon, marquee)
  Models/                    settings and data records + JSON stores
  Services/                  weather, media, audio, performance, finance, system control
                             (CoverArtService resolves now-playing artwork)
  Assets/                    application icon
  build.ps1                  build & packaging script
```

## License

Personal project. All rights reserved.
