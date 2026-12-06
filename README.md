<p align="center">
  <img src="docs/images/logo.png" width="96" height="96" alt="LiquidDock Logo" />
</p>

<h1 align="center">LiquidDock</h1>

<p align="center">
  A lightweight, native Windows 11 floating macOS-style Dock, Top Dynamic Media Notch, and LiquidDock Studio built with <b>.NET 11 WPF + Win32/DWM</b>.
</p>

---

## Screenshots

### Bottom Dock — Liquid Wave & Extra Control Bar
![LiquidDock Bottom Dock with Liquid Wave & Extra Control Bar](docs/images/dock-liquid-wave.png)

### Apple Ocean Glass & macOS Sequoia Light
![Apple Ocean Glass Theme](docs/images/dock-ocean-glass.png)
![macOS Sequoia Light Classic Pill](docs/images/dock-light-pill.png)

### Top Dynamic Media Notch & Live Window Switcher
| Top Dynamic Media Notch | Live DWM Multi-Window Switcher |
| :---: | :---: |
| ![Top Dynamic Media Notch](docs/images/notch-media.png) | ![Live Multi-Window Switcher](docs/images/window-switcher.png) |

### LiquidDock Studio
![LiquidDock Studio Settings UI](docs/images/studio-settings.png)

---

## Features

### Compact Floating Bottom Dock
- **Liquid Wave & Mac Magnification:** Smooth 60–144Hz Gaussian icon magnification, horizontal spread, click bounce physics, and an optional curved liquid-glass wave bulge over the hovered icon.
- **Live Multi-Window Switcher:** Hovering any open app (or clicking an app with 2+ open windows) opens a live hardware-accelerated **DWM thumbnail preview** popup (`DwmRegisterThumbnail`) with instant click-to-focus and in-place window closing (`✕`).
- **8 Modern Apple Glass Themes:** `Apple Clear Glass`, `macOS Sequoia Dark`, `macOS Sequoia Light`, `Apple Ocean Glass`, `macOS Midnight Ink`, `Apple Graphite`, `macOS Aurora Teal`, and `macOS Twilight` — backed by downscaled blurred wallpaper refraction.
- **5 Dock Geometries:** `Liquid Wave`, `Mac Classic Pill`, `Floating Split Islands`, `Accent Rim`, and `Minimal Capsule`.
- **Smooth Spring Auto-Hide:** Critically damped spring hide/reveal animation with configurable **Hide delay (`0.0s – 5.0s`)**, **Hide smoothness (`20% – 100%`)**, fullscreen app auto-hide, and a subtle bottom reveal grabber pill.
- **Extra Companion Control Bar:** Optional matching glass capsule beside the dock with 1-click **Hide Dock**, **Show Desktop (`Win + D`)**, **Screenshot (`Win + Shift + S`)**, and **LiquidDock Studio**.
- **Official Windows 11 Integration:** Clicking the Wi-Fi / Volume cluster opens the **official Windows 11 Quick Settings (`Win + A`)** anchored directly above the dock; scrolling the mouse wheel over it adjusts master volume directly.

### Top Dynamic Media Notch
- **Live Media Controls:** Connects to Windows SMTC (`GlobalSystemMediaTransportControlsSessionManager`) for real-time album art, track title, artist, seekable timeline, and Play/Pause/Prev/Next controls across Spotify, Chrome, Edge, limusic, and other apps.
- **3 Notch Forms:** `Bezel Notch` (concave top ears), `Island Pill` (detached floating pill), and `Accent Rim`.
- **Quick Panels:** Built-in tabs for Media, Recent Downloads, Quick Volume Sliders, and Desktop System Monitor (`CPU %`, `RAM`, Network, Display).

### Optimized Performance & Safety
- **Ultra-Low Footprint:** Idle-sleep render loop (~0% idle CPU/GPU), PID metadata caching, WIC downscaled wallpaper decoding, lazy Studio window lifecycle, and automatic working-set trimming (~10–26 MB active memory).
- **Desktop PC Mode:** Automatically detects systems without a battery, hides battery clutter, and shows live CPU/RAM stats instead.
- **Safe Taskbar Hiding:** Uses `SetWinEventHook` (`EVENT_OBJECT_SHOW`) to keep `Shell_TrayWnd` hidden without flashing, and **always restores the native Windows taskbar** on exit, shutdown/logoff, crash recovery (`taskbar_hidden.flag`), or emergency hotkey.

---

## Shortcuts & Controls

| Action | Shortcut / Gesture |
|---|---|
| Toggle / Restore Windows Taskbar | `Ctrl + Alt + Shift + T` |
| Open LiquidDock Studio | `Ctrl + Alt + Shift + S` |
| Adjust Master Volume | Scroll mouse wheel over Dock Wi-Fi / Volume icons |
| Open Official Windows Quick Settings | Click Dock Wi-Fi / Volume icons |
| Open Notifications & Calendar | Click Dock Clock |
| Quick Menu (Taskbar, Themes, Designs, Quit) | Right-click anywhere on the Dock pill or click `^` |

---

## Requirements

- **OS:** Windows 11 (x64, tested on 24H2 Build 26100)
- **SDK:** [.NET 11 SDK](https://dotnet.microsoft.com/) (`net11.0-windows10.0.22621.0`)

---

## Download

Download the latest release directly from [GitHub Releases](https://github.com/jarif098/LiquidDock/releases/latest):
- **`LiquidDock-Setup.exe`** — Standard Windows installer (Start Menu, optional Desktop shortcut, Start with Windows, and clean Uninstall).
- **`LiquidDock-Portable-win-x64.zip`** — Portable single-file executable, no installation required.

---

## Build & Run

```powershell
# Clone the repository
git clone https://github.com/jarif098/LiquidDock.git
cd LiquidDock

# Build Release
dotnet build LiquidDock.csproj -c Release

# Run
.\bin\Release\net11.0-windows10.0.22621.0\LiquidDock.exe
```

Optional CLI flags:
- `--settings` — Launch directly into **LiquidDock Studio**.

---

## Project Structure

```text
LiquidDock/
├── Models/
│   ├── DockItem.cs               # Dock icon, window list, and spring animation state
│   ├── DockSettings.cs           # JSON-persisted user preferences (%AppData%\LiquidDock\settings.json)
│   ├── DockTheme.cs              # 8 Apple Glass palettes, dock/notch design enums, performance modes
│   └── MediaSessionState.cs      # Live Windows SMTC playback model
├── Services/
│   ├── AudioVolumeService.cs     # CoreAudio COM master volume & mute control
│   ├── MediaService.cs           # WinRT GlobalSystemMediaTransportControlsSessionManager wrapper
│   ├── SettingsService.cs        # Settings persistence & Windows pinned taskbar shortcut import
│   ├── ShellIconService.cs       # Alpha-preserving shell icon extraction (IShellItemImageFactory + WM_GETICON)
│   ├── StartupService.cs         # HKCU\...\Run Windows startup integration
│   ├── SystemStatsService.cs     # Fast Win32 CPU, RAM, network, and battery detection
│   ├── TaskbarManager.cs         # Safe Shell_TrayWnd hide/restore + Quick Settings anchoring
│   ├── TrayIconService.cs        # System tray fallback menu
│   ├── WallpaperBlurService.cs   # WIC downscaled wallpaper blur cache
│   ├── Win32Interop.cs           # Win32, DWM, Shell, and memory trimming P/Invoke
│   └── WindowTrackerService.cs   # Top-level window tracking, fullscreen detection, PID caching
└── Views/
    ├── DockWindow.xaml(.cs)      # Animated floating Bottom Dock + Extra Control Bar
    ├── NotchWindow.xaml(.cs)     # Spring-animated Top Dynamic Media Notch
    ├── WindowPreviewPopup.xaml(.cs) # Hardware DWM live multi-window switcher
    └── SettingsWindow.xaml(.cs)  # LiquidDock Studio (custom borderless settings UI)
```

---

## License

MIT
