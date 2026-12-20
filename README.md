**English** | [Polski](README.pl.md)

# AmbientBrightness

A cross-platform tray application (Avalonia UI, Windows / Linux) that measures ambient light with a camera and automatically adjusts brightness for selected monitors using a separate editable curve per monitor.

> This app is developed in a *vibe coding* style (co-created with AI).

## Download
Latest release: [GitHub Releases (latest)](https://github.com/Guziec94/AmbientBrightness/releases/latest)

## Requirements
- .NET 8 SDK
- Camera (USB / built-in)
- **Windows 10/11**: WMI (built-in display) or DDC/CI enabled in the monitor OSD (external monitors).
- **Linux**: `/sys/class/backlight/*` (built-in display; falls back to `systemd-logind` D-Bus `SetBrightness` when direct write is denied — works out of the box without root or udev rules), **KDE Plasma 6 `org.kde.ScreenBrightness` D-Bus** (external monitors out of the box; for real hardware DDC/CI in OSD instead of software dimming, `/dev/i2c-*` RW access via the `i2c` group is needed — the app checks and offers automatic setup via `pkexec`), `ddcutil` (external monitors fallback on non-KDE desktops, optional), `v4l-utils` (`v4l2-ctl`, optional fallback for listing resolutions/FPS).

## Running
    dotnet run -c Release

## Single-file publish
Windows:
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

Linux:
    dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

## Features
- **Tray (Avalonia 12 `TrayIcon`)**: sun icon (gold = active, gray = paused or camera busy).
  Context menu: `Automatic adjustment` (synced with Settings), `Camera busy — details…` (when unavailable), `Set brightness now`, `Settings…`, `About…`, `Exit`. Left-click opens settings. Linux tooltips work via StatusNotifierItem on KDE Plasma; with 2+ active monitors, the tooltip becomes multi-line with shortened display names (max 12 chars + `…`).
- **Two-column Settings window**: left column holds appearance/language, adjustment parameters, Linux `Fix DDC/CI permissions (I2C)` button (hidden on Windows, disabled when already configured), and a full-width `About` button at the bottom; wider right column holds the `Monitors` header with a show/hide unsupported displays toggle (`👁`) and a rescan (`↻`) button, asynchronously loaded per-monitor curve tabs, and a live reading card (with top-aligned `Debug` info beside the reading result) of equal total height.
- **Appearance and language**: language switch (`Polski` / `English`, `.resx` resources), theme (`System` / `Light` / `Dark` with live preview), and `Start with system` (Windows registry or `~/.config/autostart/ambientbrightness.desktop` on Linux).
- **Camera selection and multi-monitor**: camera saved by name with index fallback; each detected monitor gets its own tab with a `Control this display's brightness` checkbox and a framed curve editor (default curve: `25→25%`, `230→75%`). Displays that are currently disabled in system settings keep their tab with an unchecked, locked checkbox (with tooltip), dimmed curve, and preserved saved state, and are skipped during adjustment, tray tooltip, and benchmarking. On Linux, external displays without DDC/CI support (e.g. TVs over HDMI) are hidden by default and can be toggled with the eye button to display an informative tab.
- **Adjustment parameters**: `Measurement interval (s)` slider (`0 s`–`5 min`, non-linear steps, with tooltip), all-monitor **speed benchmark (`⚡`)** (shows a photosensitive epilepsy warning before starting, supports cancellation via `Esc`/close, tests all displays sequentially, lists results, and recommends an interval based on the slowest one), `Smoothing (EMA)` (`0.05–1.00`, with tooltip), `Hysteresis (%)` (`0–20`, with tooltip).
- **Curve editor (per monitor tab)**: axis descriptions and shortcuts in a tooltip over the chart. X axis = camera brightness (`0–255`), Y axis = monitor brightness (`0–100%`). Dashed guide lines run from the current reading point to both axes. LMB selects/drags/adds a point, RMB or `Delete`/`Backspace` removes it (min. 2). Selected point (orange) can be nudged with arrow keys (`±1`, `Shift` `±5`). Stable sorting preserves selection when `Luma` values match.
- **Camera settings (`⚙`)**: resolutions and supported FPS (DirectShow `IAMStreamConfig` on Windows / native V4L2 `ioctl` on Linux, with `v4l2-ctl` fallback), and optional live preview (off by default) with a border, loading indicator, actual FPS, pooled `WriteableBitmap` buffers, and stale-frame dropping.
- **Live `Reading test` section**: powered by the shared `AmbientLightService` (updates automatically at the selected interval without interrupting brightness control), showing the result (`Result: … / 255 → …%`) and a `Debug` checkbox with camera parameters.
- **Instant saving and shortcuts**: changes in Settings are saved atomically (`settings.json.tmp` → `settings.json`) and applied immediately (continuous curve/slider drags are debounced by `200 ms` and flushed on close; changing the language reloads the window). Turning off `Automatic adjustment` stops `AmbientLightService` and releases the camera immediately. `About` (with version number, repository link, and PayPal link) sits at the bottom of the left column, and `Esc` closes any window.
- **Busy camera handling**: when another app (e.g. Teams) uses the camera, the last brightness is kept, the icon turns gray, and on Windows 11 the context menu offers to open multi-app camera sharing settings.

Settings are stored in `%APPDATA%\AmbientBrightness\settings.json` (Windows) or `~/.config/AmbientBrightness/settings.json` (Linux).

## How it works
- With interval `> 1 s`, the camera is opened only during measurement (a few warm-up frames + 1 measurement frame); at `0–1 s`, the capture handle is kept open continuously for lowest latency. A single shared `AmbientLightService` feeds both monitor brightness control and the live reading on the curve.
- On Windows, Rec.601 luminance is computed directly from the mean BGR value (`Cv2.Mean`); on Linux, a native pure-C# V4L2 backend (`libc` `open`/`ioctl`/`mmap`/`poll`) reads `YUYV`/`MJPEG`/`NV12`/`GREY` directly with zero OpenCV/CLI runtime dependencies.
- Live preview stays in native auto-exposure mode (no hardware register writes), while measurements temporarily lock default/midpoint exposure and gain and restore the previous settings when the capture handle is released — giving steady readings in bright light without leaving other apps dark.
- EMA smoothing + configurable hysteresis prevent brightness flickering.
- Brightness backends:
  - Windows: WMI (laptop), DDC/CI via `dxva2.dll` (external monitors — requires DDC/CI enabled in monitor OSD; caches `(min, max)` ranges per monitor).
  - Linux: `/sys/class/backlight/*` with `systemd-logind` D-Bus (`busctl`/`gdbus`) fallback (laptop), KDE Plasma 6 `org.kde.ScreenBrightness` D-Bus (external monitors with stable label-based IDs, DRM/EDID cross-check to filter out stale disconnected entries from PowerDevil, and hardware `/dev/i2c-*` VCP `0x10` benchmark polling matched via DRM EDID when permissions allow), and `ddcutil` VCP `0x10` fallback (non-KDE external monitors, with cached display list).
- Linux I2C permissions: if an external monitor is connected and `/dev/i2c-*` lacks RW permissions, the app prompts at startup (and via Settings) to grant them using `pkexec` (`i2c` group + udev rule + `udevadm reload/trigger`). If declined, dimming continues using the existing KDE fallback.

## Tests
    dotnet run --project tests/AmbientBrightness.Tests/AmbientBrightness.Tests.csproj

Lightweight test suite (zero extra NuGet dependencies) covering `BrightnessMapper`, `AppSettings` monitor profile migration, `CameraPlatform.NormalizeLuma`, `LinuxV4l2Interop`, `LinuxBacklightBackend.IsOutputEnabled`, `LinuxDdcBackend`, `KdeScreenBrightnessBackend`, `LinuxI2cDdcReader` (DDC/CI reply & EDID), `LinuxI2cPermissions`, and `TrayApp.ShortenMonitorName`.

## Known limitations
- Some camera drivers do not report exposure/gain values in auto mode — in that case, raw frame luminance is used as fallback.
- Enabling multi-app camera sharing in Windows 11 allows using the camera alongside Teams, but may limit available resolutions (e.g. only `1280×720`).
- Linux native V4L2 capture, `systemd-logind` backlight control, and external monitor control via KDE Plasma 6 `org.kde.ScreenBrightness` + `libddcutil5` (`/dev/i2c-*`) have been tested on Kubuntu 26.10 (KDE Plasma / Wayland, DELL S3422DWG); standalone `ddcutil` CLI fallback has not yet been tested on physical hardware.
- After granting `i2c` group permissions on Linux, a logout/login (or reboot) is required so the user session and KDE PowerDevil pick up hardware DDC/CI.
- Detection of unsupported external displays (without DDC/CI, toggled with the eye button) and stale-display EDID filtering are currently implemented for Linux only.

## Project structure
- `App.axaml` / `App.axaml.cs` / `Program.cs` — Avalonia app entry point (`FluentTheme`, theme, language).
- `Configuration/` — settings (`AppSettings`), monitor profiles (`MonitorProfile`), curve points (`CurvePoint`), Windows/Linux autostart (`Autostart`).
- `Platform/` — short CLI runner with timeout (`ProcessRunner`).
- `Resources/` — `.resx` resources (`Strings.resx`, `Strings.en.resx`) and typed wrapper (`Strings.cs`).
- `Camera/`:
  - shared: `AmbientLightService`, `CameraPlatform`, `CameraLightSensor`, `CameraPreviewService`, `CameraModels`.
  - `Windows/` — `DirectShowInterop` (camera enumeration and `IAMStreamConfig`).
  - `Linux/` — `LinuxV4l2Capture` (native `libc` V4L2 capture, format/resolution/FPS enumeration, read-only exposure/gain), `LinuxV4l2Interop` (`/sys/class/video4linux` with `index == 0` filter, `v4l2-ctl` fallback).
- `Brightness/`:
  - shared: `BrightnessMapper`, `IBrightnessBackend`, `MonitorOption`, `BrightnessController`.
  - `Windows/` — `WmiBrightnessBackend`, `DdcBrightnessBackend`, `MonitorNative`.
  - `Linux/` — `LinuxBacklightBackend`, `KdeScreenBrightnessBackend`, `LinuxDdcBackend`, `LinuxI2cDdcReader`, `LinuxI2cPermissions`.
- `UI/` — tray (`TrayApp`), icon (`TrayIconFactory`), shared layout helpers (`UiHelpers`), curve editor (`CurveEditorControl`), windows (`SettingsWindow`, `CameraSettingsWindow`, `AboutWindow`, `DialogWindow`).
- `tests/AmbientBrightness.Tests/` — unit tests for curve mapping, profile migration, tooltip formatting, and Linux backends/parsers.

## License
Copyright (C) 2026 Tomasz Braczyński

This project is licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.

## Support
Like the app? [Buy me a coffee on PayPal](https://www.paypal.com/paypalme/Guziec94)
