**English** | [Polski](README.pl.md)

# AmbientBrightness

A cross-platform tray application (Windows / Linux) that measures ambient light with a camera and automatically adjusts brightness for each monitor using its own editable curve.

## Download
Latest release: [GitHub Releases (latest)](https://github.com/Guziec94/AmbientBrightness/releases/latest)

## Requirements
- Camera (USB / built-in)
- **Windows 10/11**: built-in screen (WMI) or external monitor with DDC/CI enabled in its OSD.
- **Linux**: works out of the box for laptop screens and KDE Plasma 6; for hardware DDC/CI control on external monitors, the app offers automatic `/dev/i2c-*` permission setup via `pkexec`.

*(Release binaries are self-contained — no separate .NET installation required.)*

## Features
- **Tray icon**: gold when active, orange during a manual one-shot adjustment, red when active and the camera is busy, gray when paused; context menu with `Camera busy — details…` at the top (when busy), quick toggle, expandable `Set brightness now` submenu (`All monitors` or a single display), Settings, About, and Exit. With 2+ active monitors, the tooltip becomes multi-line with shortened display names.
- **Per-monitor curves**: interactive curve editor for every detected display (default: `25→25%`, `230→75%`), quick presets (`Soft` / `Balanced` / `Bright`), separate enable checkbox, instant saving, and `Esc` to close any window.
- **Monitor management**: async loading, automatic refresh on display hotplug/wake (with debounce), manual rescan button (`↻`), disabled-display handling, and a toggle (`👁`) to inspect unsupported displays without DDC/CI (Windows & Linux).
- **Adjustment & benchmark**: interval slider (`0 s`–`5 min`), EMA smoothing, hysteresis, and an all-monitor speed benchmark (`⚡`) with a photosensitive epilepsy warning and cancellation support.
- **Camera settings (`⚙`)**: live camera status LED (green = active, red = inactive) next to the camera label, resolution/FPS picker, optional live preview, live reading card with `Debug` details, and busy-camera handling.
- **Personalization**: `Polski` / `English`, `System` / `Light` / `Dark` theme, `Start with system`, and `Reset settings` (with confirmation).

## Documentation (Wiki)
- [How it works](https://github.com/Guziec94/AmbientBrightness/wiki/How-it-works) — brightness backends, KDE/I2C permissions, V4L2 capture, smoothing
- [Build & tests](https://github.com/Guziec94/AmbientBrightness/wiki/Build-and-tests) — running, single-file publish, unit tests
- [Project structure](https://github.com/Guziec94/AmbientBrightness/wiki/Project-structure) — repository layout and key files
- [Known limitations](https://github.com/Guziec94/AmbientBrightness/wiki/Known-limitations) — platform notes and current limitations

## License
Copyright (C) 2026 Tomasz Braczyński

This project is licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.

## Support
Like the app? [Buy me a coffee on PayPal](https://www.paypal.com/paypalme/Guziec94)

---
*Note: This project is developed with the assistance of AI tools.*
