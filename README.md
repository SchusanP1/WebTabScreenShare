<p align="center">
  <img src="docs/images/hero-banner.jpg" alt="WebTab Screen Share — Local Screen Sharing to a Chrome Tab" width="100%">
</p>

<h1 align="center">WebTab Screen Share</h1>

<p align="center">
  <strong>Share your entire screen or IDE (IntelliJ IDEA, VS Code, Terminal, etc.) inside a local Google Chrome tab — built for hands-free live voice learning with Gemini in Chrome.</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?style=flat-square" alt="Windows 10/11">
  <img src="https://img.shields.io/badge/Network-100%25%20Local%20(127.0.0.1)-22C55E?style=flat-square" alt="100% Local">
  <img src="https://img.shields.io/badge/Dependencies-Zero%20(Native%20.NET)-3B82F6?style=flat-square" alt="Zero Dependencies">
  <img src="https://img.shields.io/badge/Installer-GUI%20Only%20(No%20Terminal)-8B5CF6?style=flat-square" alt="GUI Only Installer">
</p>

---

## Why WebTab Screen Share?

Gemini in Chrome's live voice chat makes learning hands-free and fast — you can talk back and forth without typing. The catch is that it can only see **Google Chrome tabs**, not desktop apps like **IntelliJ IDEA**, **VS Code**, **Android Studio**, or your full desktop.

**WebTab Screen Share** solves this cleanly and safely:
- It runs a tiny, ultra-minimal **local-only** server (`http://localhost:47832`, bound strictly to `127.0.0.1` and `::1`) on your PC.
- Streams live screen frames over a local WebSocket directly onto a full-bleed `<canvas>` (so Chrome finishes page load instantly with zero tab spinner and full compatibility with Gemini in Chrome).
- Open that link in a Chrome tab and share that tab with Gemini Live.
- Switch to your IDE or code editor and talk freely while Gemini sees your live screen — with **zero cloud servers**, **zero infinity-mirror loops**, and **one-click Quit**.

---

## How It Works

<p align="center">
  <img src="docs/images/how-it-works.jpg" alt="How WebTab Screen Share Works" width="100%">
</p>

1. **Launch `WebTabScreenShare.exe`** — Sharing starts automatically on your primary display. Pick any connected display (`Display 1`, `Display 2`, `All Displays Combined`) or an individual app window (like VS Code or IntelliJ IDEA).
2. **Open in Chrome** — Click **Open in Chrome** (or **Copy Link** and paste it into Chrome). The page displays your live screen cleanly edge-to-edge.
3. **Share Tab with Gemini Live** — Share the `WebTab Screen Share` tab in Chrome and switch back to your IDE. When you're done, click **Quit** to shut down the server and capture threads immediately.

---

## Anti-Loop Shield (No OBS-Style Infinity Mirror)

<p align="center">
  <img src="docs/images/anti-loop-shield.jpg" alt="Anti-Loop Shield Comparison" width="100%">
</p>

When you share your whole screen into a Chrome tab on the same monitor, normal capture tools create an endless **OBS-style infinity mirror** that confuses AI vision models. WebTab Screen Share prevents this automatically with three layers of protection:

| Protection Layer | How It Works |
| :--- | :--- |
| **Smart Auto (Default)** | Automatically holds your last clean IDE frame whenever Chrome covers ≥ 55% of the captured monitor (so clicking back to Chrome to talk to Gemini keeps showing your code!), and cleanly masks only the Chrome pane in split-screen so your IDE streams 100% live with zero infinity mirror. |
| **Hold Last Clean Frame** | Optional mode that freezes the last clean frame whenever the viewer tab comes into view on the captured monitor, so Gemini keeps seeing your code while you glance back at Chrome. |
| **Control Window Exclusion** | Calls Win32 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` on the WebTab control bar itself so it stays invisible to screen capture. |

---

## Full Feature List

- **100% Local by Default (`localhost` Only) + Optional Phone / Hotspot Mode** — Starts bound exclusively to `127.0.0.1` / `::1`. Check **Allow Phone / Hotspot Access** whenever you want to view your laptop screen live on your phone over your laptop's Mobile Hotspot (`http://192.168.137.1:47832`) or home Wi-Fi!
- **Anti-Pause Chrome Support (Dedicated Window + Picture-in-Picture)** — Clicking **Open in Chrome** opens the viewer in its own dedicated Chrome window (`--new-window`) so switching tabs in your main Chrome window never pauses it, and the viewer includes a hover-only **Keep Awake (PiP)** button to keep Chrome rendering even when another app covers it.
- **Multi-Monitor & Single-Window Capture** — Switch seamlessly between `Display 1`, `Display 2`, `All Displays Combined`, or capture **a single app window** (`IntelliJ IDEA`, `VS Code`, etc.) directly so personal browser tabs and notifications stay completely private.
- **Sharp Text Presets for Coding** — Per-Monitor DPI-aware capture with live cursor rendering and three presets:
  - `Sharp IDE (15 FPS)` — High-clarity JPEG up to 1920px wide for crisp code text.
  - `Smooth (24 FPS)` — Higher frame rate for scrolling and animations.
  - `Light (10 FPS)` — Ultra-low CPU usage.
- **Minimal Dark UI & System Tray** — Clean frameless dark card with only essential controls (**Open in Chrome**, **Copy Link**, **Source Picker**, **Anti-Loop Shield**, **Quality**, **Pause/Resume**, and **Quit**).
- **Zero-Terminal GUI Installer & Uninstaller** — Separate `Install.exe` and `Uninstall.exe` GUI apps live right in the project folder (keeping the main app UI uncluttered). Install adds Start Menu & Desktop shortcuts plus a clean Windows Installed Apps entry with no console window.
- **Instant Quit** — Clicking **Quit** (or closing the window / tray menu) immediately stops the local HTTP/MJPEG server, terminates capture threads, removes the tray icon, and exits cleanly.
- **Tiny Footprint, Zero Runtime Installs** — Native Windows C# executables (~67 KB for the main app) compiled directly with the built-in Windows .NET compiler — no Electron, Python, or Node runtime needed to run.

---

## Folder Layout

```text
WebTabScreenShare/
├── WebTabScreenShare.exe   # Minimal desktop app (double-click to run)
├── Install.exe             # GUI-only installer (Start Menu & Desktop shortcuts)
├── Uninstall.exe           # GUI-only uninstaller (clean removal)
├── build.ps1               # Reproducible build script (uses built-in Windows csc.exe)
├── .gitignore              # Excludes binaries, logs, personal configs, and browser data
├── docs/images/            # README showcase & architecture visuals
└── src/
    ├── Program.cs          # Single-instance entry point & DPI awareness
    ├── MainForm.cs         # Minimal dark UI, tray controls & instant Quit
    ├── ScreenCapturer.cs   # Multi-monitor / window capture + Z-order Anti-Loop Shield
    ├── LocalStreamServer.cs# Localhost-only (127.0.0.1) HTTP/MJPEG server & web viewer
    ├── NativeMethods.cs    # Win32 / DWM P/Invoke helpers
    ├── IconHelper.cs       # Vector-rendered app icon generator
    ├── UiTheme.cs          # Dark theme palette & custom rounded controls
    ├── InstallerCore.cs    # Shared COM shortcut & per-user install/uninstall logic
    ├── InstallApp.cs       # Standalone GUI Installer app
    └── UninstallApp.cs     # Standalone GUI Uninstaller app
```

---

## Building from Source (Windows 10 / 11)

No external SDK or Visual Studio installation is required — `build.ps1` uses the C# compiler built into Windows:

```powershell
git clone https://github.com/SchusanP1/WebTabScreenShare.git
cd WebTabScreenShare
.\build.ps1
```

This compiles `WebTabScreenShare.exe`, `Install.exe`, and `Uninstall.exe` right into the project root.

---

## Privacy & Security

- **Loopback-only binding**: The local server only listens on `127.0.0.1`. Other devices on your Wi-Fi/network cannot access it.
- **Zero personal data**: No analytics, no telemetry, no cloud endpoints, and no access to your Chrome bookmarks, history, or personal tabs.
- **Clean `.gitignore`**: Ensures personal configs, logs, browser profiles, and local build artifacts are never committed to Git.
