# LiveCenterWallpaper

Lightweight native Windows 11 desktop utility that displays centered live videos or images (preserving aspect ratio) on a pure `#000000` background behind desktop icons, with hover/click audio triggers.

## Demo

![LiveCenterWallpaper Demo](demo-preview.gif)

[Watch with sound (`demo-preview.mp4`)](demo-preview.mp4)

## Features

- **Windows 11 Desktop Layer (including 24H2 / 25H2 Raised Desktop):** Embeds a native `WS_EX_LAYERED` container cleanly between `SHELLDLL_DefView` (clickable desktop icons) and the system `WorkerW` wallpaper.
- **Multi-Monitor Support:** Run wallpapers simultaneously on multiple selected monitors with independent per-monitor fullscreen pause and smart active-monitor audio routing.
- **Playlist & Auto-Rotation:** Add multiple videos (`.mp4`, `.mkv`, `.webm`, `.mov`, `.avi`, etc.) or images (`.png`, `.jpg`, `.jpeg`, `.webp`, `.gif`, `.bmp`) and automatically rotate between them at a configurable interval.
- **Audio Engine:**
  - Embedded video audio or external audio files (`.mp3`, `.wav`, `.ogg`, `.flac`, `.m4a`, `.aac`, `.wma`) powered by `NAudio` + `NAudio.Vorbis`.
  - Smooth fade in/out transitions.
  - **Hover** and **Click** trigger modes scoped strictly to the media bounding box (`MediaRect`) and only when the desktop is under the cursor.
- **Dark Windows 11 Tray Menu & Settings:** Quick control over playlist, triggers, monitors, audio source, switch interval, fullscreen pause, and Windows startup (`HKCU\...\Run`).
- **DPI-Aware Hitboxes:** Configured with `PerMonitorV2` DPI awareness in `app.manifest`.

## Build & Run

Requires **.NET 8 SDK** on Windows 10/11.

```powershell
dotnet build -c Release
.\bin\Release\net8.0-windows\LiveCenterWallpaper.exe
```

Configuration is saved automatically to `config.json` next to the executable (or in `%AppData%\LiveCenterWallpaper\config.json` if the directory is read-only).
