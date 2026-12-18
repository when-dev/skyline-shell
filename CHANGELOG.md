# Changelog

All notable changes to Skyline Shell. The format follows [Keep a Changelog](https://keepachangelog.com/), and versions
follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0] - 2026-12-18

First public version.

### Added
- Menu bar with the active app's menus, quick launch, Spotlight-style search, keyboard language, status items and a
  clock with a calendar.
- Dock that can replace the Windows taskbar, with pin sync, previews, magnification, Downloads and the Recycle Bin.
- Tray icons in the menu bar, Control Center (Win+A), notifications from every app, light and dark themes.
- Full-screen videos and games hide the menu bar and the dock.
- Restore commands: `--restore-taskbar`, `--restore-cursors`, `--restore-all`; a watchdog restores the taskbar if the app
  is killed.
- Per-user installer in English, Russian and Ukrainian.
- Automatic updates: a daily check of a signed `latest.json` (Ed25519), SHA-256-verified downloads, silent install and
  restart; Preferences → General → Updates offers Automatic, Ask me (default) and Off, "Check for updates" and the
  release notes. If a new version fails to start twice, the classic Windows look comes back and the previous installer
  is kept for rollback.
- Website with downloads, FAQ and this changelog, in English, Russian and Ukrainian.

### Security
- When Skyline Shell runs as administrator, apps it starts never inherit its rights, also when the normal way through
  Explorer fails, and for files dropped on the dock.

### Changed
- Renamed from MacBar to Skyline Shell, with a new icon. On the first start, settings, autostart and a running copy of
  the old app are moved over automatically; the installer upgrades an existing MacBar installation.
