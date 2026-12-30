# CodaPulse-Windows

Native Windows 11 ARM64 (`win-arm64`) Subsonic music client built with **WinUI 3**, **.NET 10**, and **winapp CLI** (zero Electron), designed to match CodaPulse-macOS 1:1 in the **Tokyo Night Storm** aesthetic.

## Features

- **Tokyo Night Storm UI** (`#1a1b26` / `#12151e` surfaces, `#bb9af7` / `#7aa2f7` / `#7dcfff` accents) with **JetBrains Mono Nerd Font**
- **Borderless Custom Titlebar** (`ExtendsContentIntoTitleBar`) with native Windows caption & snap controls and compact landscape layout (`920×560` default)
- **Full-Bleed Soundwave App Icon** (7 symmetrical rounded vertical bars with `#bb9af7 → #7aa2f7 → #7dcfff` gradient) wired into `.ico` and MSIX scale PNG assets
- **Subsonic API v1.16.1 Client** using salted MD5 token authentication (`u`, `t`, `s`, `v=1.16.1`, `f=json`)
  - Server URL & username stored in local app settings
  - Password stored securely in **Windows PasswordVault**
- **Native Playback & Windows Integration**
  - `Windows.Media.Playback.MediaPlayer` with full **SystemMediaTransportControls (SMTC)** support (lock screen, hardware media keys, Windows volume flyout)
  - Interactive 48-bar **Waveform Seek Bar**, volume slider, shuffle/repeat, Up Next queue, codec/sample-rate/bitrate badge, and clickable Artist & Album navigation links
- **Optional Terminal Hub Session Sync** (disabled when Hub URL is blank; default Device Name `"Surface Pro 11"`; optional `X-Push-Token` in Windows PasswordVault)
  - `GET /api/coda/session`, `POST /api/coda/session` (with `claim: true` handoff), `POST /api/coda/command`, `GET /api/coda/commands?device_id=<id>`
  - Lifecycle-gated polling (`~2s` commands/session while active or playing, `~5s` state push while playing)
  - Persistent **"Playing on \<Device\>"** remote control bar and **"Play on this device"** exact-timestamp queue handoff

## Build & Run (Windows 11 ARM64)

```powershell
# Restore & build natively for win-arm64
dotnet restore -p:Platform=ARM64 -r win-arm64
dotnet build -c Debug -p:Platform=ARM64 -r win-arm64

# Run with package identity via winapp CLI
winapp run .
```
