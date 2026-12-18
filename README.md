<p align="center"><img src="Assets/SkylineShell-256.png" width="128" height="128" alt="Skyline Shell icon"></p>

<h1 align="center">Skyline Shell</h1>

<p align="center">A macOS-inspired menu bar and dock for Windows 11.<br>
<a href="https://when-dev.github.io/skyline-shell/">Website</a> ·
<a href="https://github.com/when-dev/skyline-shell/releases/latest">Download</a> ·
<a href="CHANGELOG.md">Changelog</a> ·
<b>English</b> · <a href="README.ru.md">Русский</a> · <a href="README.uk.md">Українська</a></p>

Skyline Shell puts a menu bar at the top of the screen and, if you like, a dock at the bottom that replaces the Windows
taskbar. It is a single small app (about 40 MB of RAM, almost no CPU when idle) with no account and no telemetry.

## Features

- **Menu bar** with the active app's real menus, quick launch items, Spotlight-style search, keyboard language,
  Wi-Fi, sound, battery, Control Center and a clock with a calendar.
- **Dock** that can replace the Windows taskbar: pinned and running apps, magnification, previews, a Downloads stack
  and the Recycle Bin. It follows your Windows taskbar pins.
- **Tray icons in the menu bar**, with an overflow menu; right-click menus work as in Windows.
- **Control Center**: Wi-Fi, Bluetooth, sound, brightness, Night light, dark mode, Keep Awake, screenshot, Do Not
  Disturb, airplane mode, mobile hotspot and clipboard history. Win+A opens it.
- **Notifications** from every app as banners at the top right, and a list under the clock.
- **Light and dark** themes, blur and opacity you can change, and full-screen videos and games keep the screen.
- **Updates** once a day, each one checked (signature and SHA-256) before it installs; automatic, ask first, or off.

## Install

1. Download `SkylineShell-Setup-<version>.exe` from the [latest release](https://github.com/when-dev/skyline-shell/releases/latest).
2. The installer is not code-signed yet, so Windows SmartScreen may warn you: choose **More info → Run anyway**.
3. It installs for your user only (no administrator rights) and starts Skyline Shell.

Requirements: Windows 11, or Windows 10 version 2004 or later, 64-bit. Everything else is included.

## Getting the classic Windows look back

- **Preferences → General → Restore classic Windows look and quit**, or the Start menu shortcut
  *Skyline Shell - Restore classic Windows look*.
- From a command line: `SkylineShell.exe --restore-all` (taskbar, tray icons, cursors, notifications, autostart).
  `--restore-taskbar` and `--restore-cursors` restore just one part.
- If Skyline Shell is killed, a small watchdog gives the taskbar and the tray icons back on its own.
- Uninstalling (Settings → Apps) restores everything and removes the settings.

## Privacy

No telemetry, no analytics, no account. The only network request is the update check: a small signed file
(`latest.json`) from this project's GitHub Pages site, once a day. Turn it off in **Preferences → General → Updates**.

## Build from source

Requirements: the .NET 8 SDK on Windows. [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
dotnet build -c Release                 # build
dotnet run -c Release                   # run (quit from the menu bar, or SkylineShell.exe --quit)
.\installer\build-installer.ps1         # installer in installer\Output
```

`SkylineShell.exe --selftest` runs the built-in self-test (Skyline Shell must not be running); results go to
`%APPDATA%\SkylineShell\selftest.md`.

How every part works, measured numbers, settings and diagnostics: [docs/TECHNICAL.md](docs/TECHNICAL.md).
Making a release (signing key, latest.json, GitHub Release): [docs/RELEASING.md](docs/RELEASING.md).

## Licence

[MIT](LICENSE). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Skyline Shell is an independent project. "macOS" is a trademark of Apple Inc.; Skyline Shell is not affiliated with or
endorsed by Apple. The optional macOS-style cursor pack is not part of this repository or of the releases.
