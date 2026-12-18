# Skyline Shell: technical notes

How each part works, measured numbers, settings and diagnostics. For an overview see the [README](../README.md).

A macOS-style menu bar for Windows 11, written in C# / WPF on .NET 8.

It docks to the top of the screen as a real shell AppBar, so maximized windows stop below it. The bar has an acrylic tint and
custom animated panels.

```
[logo] Edit View Window Help | Terminal Files              App Name        [search] ⌃ (tray icons) ENG wifi 100% ▭ [CC] Wed 16 Dec 16:50
```

- **Left:** the logo menu (About This PC, Settings, Task Manager, Skyline Shell Preferences, Sleep, Restart, Shut Down, Lock), then the
  app menus, then quick-launch items.
- **App menus:** the foreground app's *real* menus where it has them (Win32 menu bars, UI Automation menu bars such as Windows 11
  Notepad); otherwise honest generic Edit / View / Window / Help menus.
- **Centre:** the active app in bold. Click it for About, Hide, Hide Others, and Quit. Quit sends WM_CLOSE first and asks before
  force-quitting.
- **Right:** Spotlight search, the notification area (tray icons hosted in the bar), keyboard language, Wi-Fi, battery, Control
  Center, and the clock.
- **Control Center** (also Win+A): Wi-Fi and Bluetooth with detail pages, Night Light, Dark Mode (the Windows app and system
  theme), Keep Awake, Screenshot, Do Not Disturb, Airplane Mode, Mobile Hotspot, Clipboard, Display brightness, Sound with
  output picker and Now Playing. Choose and order the tiles in Preferences > Control Center (see "Control Center"). Battery
  details and power mode open from the battery in the bar.
- **Now Playing:** works with any app that uses the Windows media session (Spotify, browsers, VLC, …). An optional bar item shows a
  cover and a scrolling "Artist – Title".
- **Right-click the bar:** Preferences and Quit.
- **Dock (optional):** a floating macOS-style dock that replaces the Windows taskbar, in the same style as the bar
  (see "Dock").

## Requirements

- Windows 11 (Windows 10 also works, but panels have square corners).
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) to run the app.
- .NET 8 SDK to build it.

## Build, run, quit

```powershell
dotnet publish -c Release -o publish   # framework-dependent, ReadyToRun
.\publish\SkylineShell.exe                   # start (a second launch opens Preferences)
.\publish\SkylineShell.exe --quit            # quit cleanly (tray icons go back to the taskbar)
.\publish\SkylineShell.exe --restore-taskbar # always brings the normal Windows taskbar back (also turns the dock off)
.\publish\SkylineShell.exe --restore-cursors # writes your own cursor scheme back (also turns "Use macOS cursors" off)
.\publish\SkylineShell.exe --restore-all     # the classic Windows look, whatever state Skyline Shell is in (see below)
```

### Turning Skyline Shell off, and the emergency commands

- **Preferences > General > Enable Skyline Shell** (master switch): off turns every module off at once, live.
  - The native taskbar comes back with its own auto-hide state and visible windows.
  - Tray icons return to the Windows tray.
  - The bars release their work area.
  - The window guard and the keyboard hook (Win+A / Win+N) stop.
  - Your cursor scheme is restored; Keep Awake and the clipboard history are cleared.
  - Notifications go back to Windows' own banners.
  - Skyline Shell itself keeps running with Preferences open. The module switches keep their values, so switching it on again (or
    starting Skyline Shell) brings everything back.
- **Restore classic Windows look and quit** (button next to it): does all of the above, removes Skyline Shell from startup (the Run key,
  and the administrator task if there is one, which takes one UAC prompt), and quits. The watchdog exits with it.
  - Start Skyline Shell again from the Start menu ("SkylineShell") or the exe: it starts with your previous module settings.
- **Modules** (same page, each live):
  - Menu bar: off also gives the tray back, stops the window guard and the Win-key panels, since they live in the bar.
  - Dock.
  - Tray icons in the menu bar.
  - macOS cursors.
  - Notifications (Preferences > General > Notifications).
  - Win+A opens Skyline Shell Control Center.
  - Win+N opens the Skyline Shell calendar.
- **Emergency commands:**
  - `SkylineShell.exe --restore-taskbar`: brings the Windows taskbar back (and turns the dock off in a running Skyline Shell).
  - `SkylineShell.exe --restore-cursors`: writes your own cursor scheme back (and turns macOS cursors off).
  - `SkylineShell.exe --restore-all`: everything above (and Windows' own notification banners), whatever state Skyline Shell is in.
    - A running Skyline Shell restores the classic look and quits.
    - Then, for a Skyline Shell that was killed, it restores the taskbar and cursors and asks apps to put their tray icons back into
      Explorer (`TaskbarCreated`).
    - Finally it removes the autostart entry.

## Autostart

Copy `publish` somewhere permanent (for example `%LOCALAPPDATA%\Programs\SkylineShell`), start it from there, then turn on
**Preferences > Launch at login**. This writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SkylineShell`.

## Settings (`%APPDATA%\SkylineShell\settings.json`, schema version 13)

| Key | Default | Meaning |
|-----|---------|---------|
| `Version` | 13 | Schema version. Older files are migrated (v13 follows the rename to Skyline Shell: `ShellEnabled` replaces the old master-switch key; v12 adds `MenuBarIconSize`, 16 px by default; v11 adds `ShowNotifications`, on by default; v10 adds the master switch and module switches, Win+A / Win+N and the Control Center tile list, all with defaults; v9 adds `UseMacCursors`, on by default, and `RunAsAdmin`; v8 makes Two-way sync the default and gives existing pins an origin; v7 added taskbar pin sync, whose first run takes the current taskbar as the baseline): a v5 background colour selects the Custom theme; v4 docks with 48 px icons become 40 px; v1 moved Bluetooth/Sound/Brightness into Control Center; v2's per-exe-name tray lists are replaced by `TrayItems` (on the first run after the upgrade, current icons keep Windows' visible/overflow choice). |
| `Theme` | `System` | Bar and dock theme. `System` = follow Windows (switches live), `Light`, `Dark`, `Terminal` (Windows Terminal's background) or `Custom`. Independent from the Windows theme except `System`. |
| `BackgroundColor` | `null` | `#RRGGBB` for the `Custom` theme; text colours follow its brightness. Light/Dark use graphite `#2E2E30` / `#F2F2F5`. |
| `BackgroundOpacity` | `0.3` | Tint opacity, 0–1 (at 0 an invisible 1/255 tint keeps the bar clickable). Panels use at least 0.88 (0.98 without blur). |
| `Blur` | `true` | Acrylic blur. Needs Windows *Transparency effects*; otherwise a translucent solid is used. |
| `HostTray` | `true` | Host the notification area in Skyline Shell (see below). |
| `TrayItems` | `[]` | Every tray icon ever seen: `{ "Key", "ExePath", "Name", "Mode", "Order", "LastTooltip", "IconFile" }` (`IconFile` is the last icon, cached as a PNG in `%LOCALAPPDATA%\SkylineShell\TrayIcons`). `Key` is the lower-case executable path + `|` + the icon's GUID or uID (never a window handle), so it survives app and Skyline Shell restarts. `Mode` is `Show`, `Overflow` or `Hidden`; `Order` sorts the bar and the overflow. |
| `TrayNewIconMode` | `Overflow` | Mode for icons seen for the first time: `Show`, `Overflow` or `Windows` (follow Windows' "show on taskbar" choice). |
| `KeepWindowsBelowBar` | `true` | Move app windows whose top edge ends up under the bar (see "Windows under the bar"). |
| `KeepBelowBarExclusions` | `[]` | Executable names the guard never moves, e.g. `["obs64", "mstsc"]`. |
| `DockEnabled` | `true` | Show the Skyline Shell dock and hide the Windows taskbar (see "Dock"). On for a first run; existing settings keep their value. |
| `DockMode` | `AlwaysVisible` | `AlwaysVisible` (reserves space, maximized windows stop above it), `AutoHide` or `Overlay`. |
| `DockIconSize` | `40` | Icon size in DIPs, 24–64 (Ctrl + mouse wheel over the dock; presets Small 32 / Medium 40 / Large 52 / Extra Large 64 in the menu of the dock separator, Start and Downloads). Padding, corners, dots, badges, labels and the Start logo scale with it. |
| `DockSpacing` | `6` | Space between icons, 0–20 DIPs. |
| `DockCornerRadius` | `18` | Corner radius at 48 px icons; scales with the icon size. |
| `DockMagnificationScale` | `1.4` | Icon scale under the pointer: `1.0` = off, up to `1.8`. |
| `DockSeparateRunning` | `false` | A separator between pinned apps and other running apps. |
| `DockShowDownloads` | `false` | The Downloads stack next to the Recycle Bin. |
| `ShellEnabled` | `true` | Master switch (Preferences > General > Enable Skyline Shell). Off: every module off at once; starting Skyline Shell turns it on again. |
| `ShowMenuBar` | `true` | The menu bar module. Tray hosting, the window guard and Win+A / Win+N need it. |
| `WinAControlCenter` | `true` | Win+A toggles Skyline Shell's Control Center instead of Windows Quick Settings. |
| `WinNCalendar` | `false` | Win+N toggles Skyline Shell's calendar instead of the Windows notification centre. |
| `MenuBarIconSize` | `16` | Menu bar icon size in px, 12-22 (Preferences > Menu Bar > Icon size). Glyph icons scale as vectors, tray icons are drawn at that size, items grow up to 30 px high; text (clock, battery %, language) keeps its size. |
| `ShowNotifications` | `true` | Show every app's notifications as macOS-style banners and in the list under the clock (see "Notifications"). |
| `ControlCenterTiles` | `null` | Control Center tiles in order (`wifi`, `bluetooth`, `nightlight`, `darkmode`, `keepawake`, `screenshot`, `dnd`, `airplane`, `hotspot`, `clipboard`, `display`, `sound`, `nowplaying`); tiles not listed are hidden. `null`: all, in that order. |
| `UseMacCursors` | `true` | Use the bundled macOS cursors while Skyline Shell runs (see "macOS cursors"). Ignored when the build has no Cursors folder. |
| `RunAsAdmin` | `false` | Start Skyline Shell as administrator through a scheduled task (see "Run Skyline Shell as administrator"). |
| `DockClickActive` | `Minimize` | Clicking the app that is already in front: `Minimize` (like the Windows taskbar; the next click restores it) or `Nothing`. |
| `DockBackgroundColor`, `DockOpacity`, `DockBlur` | `null` | Dock-only overrides; `null` means "same as the bar". |
| `DockPins` | taskbar pins | `{ "Name", "Path", "Arguments", "Aumid", "ExePath", "Origin" }`. `Origin` is `Windows` (imported or synced from the taskbar pins) or `Skyline Shell` (drag and drop, Add App…, Keep in Dock). `Path` is a `.lnk`, an executable, a file or folder, or `shell:AppsFolder\AUMID`. |
| `DockPinsImported` | `false` | Set after the Windows taskbar pins were imported on the first dock run. |
| `DockTaskbarSync` | `TwoWay` | Sync with Windows taskbar pins: `Off`, `Add` (new pins are added to the dock) or `TwoWay` (pins that came from Windows are also removed when unpinned there). |
| `DockTaskbarSeen` | `null` | The taskbar pins at the last sync; only pins not in it count as new. `null` until the first sync. |
| `DockRemovedPins` | `[]` | Apps removed from the dock by hand; sync never adds them back (pinning one in Skyline Shell, or Import now, clears it). |
| `LogLevel` | `Info` | `Debug` adds tray-protocol, keyboard-layout, launch and panel details to log.txt. |
| `ShowActiveApp`, `ShowAppMenus`, `ShowQuickLaunch`, `ShowSpotlight`, `ShowKeyboardLayout`, `ShowControlCenter`, `ShowWifi`, `ShowBattery`, `ShowBatteryPercentage`, `ShowClock` | `true` | Bar items. |
| `ShowNowPlaying`, `ShowBluetooth`, `ShowSound`, `ShowBrightness` | `false` | Optional bar items (these are also in Control Center). |
| `ShowOnAllMonitors` | `false` | One bar per display. |
| `Use24HourClock` | `true` | Clock format. |
| `Launchers` | Terminal, Files | `{ "Name", "Command", "Arguments", "Icon", "FocusExisting": true, "AlwaysNew": false }`. |

**Bar and dock theme** (Preferences > Appearance): Follow Windows, Light, Dark, Windows Terminal or Custom.

- **Follow Windows** switches live (no restart) when Windows changes its app theme. Skyline Shell watches `WM_SETTINGCHANGE` /
  "ImmersiveColorSet" and re-reads `AppsUseLightTheme`, and the bar, dock, panels, menus, tray popups, previews and Control
  Center all switch.
- **Light, Dark, Windows Terminal and Custom** are independent from Windows: the bar and dock can stay light on a dark Windows and
  the other way round.
- **Windows Terminal** uses the default profile's background (a profile/default `background` value, or the colour scheme,
  including WT's built-in schemes) from `%LOCALAPPDATA%\Packages\Microsoft.WindowsTerminal_*\LocalState\settings.json`.
- **Custom** uses the swatches, a hex value or the colour picker.
- **Dark Mode tile** in Control Center: switches the *Windows* app and system theme (writes `AppsUseLightTheme` and
  `SystemUsesLightTheme`, then broadcasts `ImmersiveColorSet`), separate from Skyline Shell's own theme.

The log is `%APPDATA%\SkylineShell\log.txt`. The Spotlight caches are `%LOCALAPPDATA%\SkylineShell\apps.cache` and `files.cache`.

## Dock

Turn it on in **Preferences > Dock > Use Skyline Shell dock instead of the Windows taskbar**. The dock is a floating, centred, rounded
plate at the bottom of the primary monitor. Its tint, opacity and blur are the bar's (**Preferences > Appearance**), unless you turn
on the dock overrides. Dock size (24–64 px, default 40), magnification (off to 1.8×, default 1.4×), spacing and corner radius are on
the same page. **Ctrl + mouse wheel** over the dock also changes its size. Everything applies live and is saved.

```
[Start][pinned apps … running apps] | [Downloads (optional)][Recycle Bin]
```

- **Contents:** Start, the pinned apps, then running apps that are not pinned (with a separator between them only if *Separate
  running apps from pinned apps* is on), then one separator and the right-hand section. On the first run, the pins are imported
  in taskbar order: the shortcuts in `User Pinned\TaskBar`, ordered by the Taskband `Favorites` blob, which also holds Store-app
  pins that have no shortcut. After that they are Skyline Shell's (`DockPins`).
- **Click:** one state machine decides (`Services/DockActivation.cs`, see "Dock clicks" below): launch, show a tray-only
  app's window, restore, focus, minimize, or the window picker. Shift+click or middle-click opens a new window
  (`--new-window` for VS Code and Chromium browsers; a new File Explorer window).
- **Preferences:** while Skyline Shell Preferences is open it is a normal app window: a Skyline Shell tile with a running dot (click focuses or
  minimizes it, like any app), and it is in Alt+Tab. Closing it removes the tile. There is only ever one Preferences window.
- **Indicators:** a round dot under running apps (4 device pixels at 100 %, a whole number of pixels at any scale, pixel-snapped
  every frame and never stretched by magnification) and a slightly larger, fully opaque dot under the active app. An app that flashes its window (`FlashWindow`,
  via the `HSHELL_FLASH` shell hook) bounces three times and keeps an orange dot until you switch to it.
- **Badges:** taken from window titles such as "Telegram (3)" or "(12) Inbox", since Windows gives taskbar overlay badges only to
  explorer.
- **Hover:** the name appears above the icon. After 400 ms over a running app, live window previews (DWM thumbnails) appear, with
  click to focus and a close button. The thumbnails exist only while the previews are shown.
- **Right-click:** the window list, New Window, Show in Folder, Keep in Dock, Remove from Dock, and Close Window / Close All
  Windows.
- **Recycle Bin:** shows the empty or full icon and updates on shell change notifications (`SHChangeNotifyRegister`, no polling).
  Click opens it. Right-click offers Open, Empty Recycle Bin… (Windows asks for confirmation) and Properties. Files and folders
  dropped on it go to the Recycle Bin with undo (`SHFileOperation` + `FOF_ALLOWUNDO`); the icon is highlighted while you drag over
  it.
- **Downloads (optional):** click for the 12 newest files (click to open, drag into other apps) and an *Open Downloads* button.
- **Adding apps:** drag apps onto the dock from anywhere and they are pinned where you drop them; the icons spread apart at the
  insertion point and the pointer shows "+".
  - **Start menu**, including Store/UWP apps (`Shell IDList Array`; Applications-folder items become `shell:AppsFolder\<AppID>`
    pins).
  - **Desktop and File Explorer** (`CF_HDROP`): `.exe`, `.lnk`, `.url`, `.appref-ms` and folders.
  - **Browsers and other sources** that offer a virtual `.url` file (`FileGroupDescriptorW` + `FileContents`, saved to
    `%LOCALAPPDATA%\SkylineShell\Pins`).
  - **Add App…** in the dock's right-click menu, for anything else.
- **Opening files:** a document dropped on a pinned or running app opens with that app; the icon is highlighted while you drag
  over it. Documents dropped on an empty part of the dock do nothing.
- **Reordering and removing:**
  - Drag an icon to reorder it.
  - Drag a running app between the pins to pin it.
  - Drag a pinned icon up out of the dock (or onto the Recycle Bin) to unpin it with a "poof". This only unpins; it never
    deletes files.
- **Magnification and layout:** each frame is one pass over all tiles, including the separator, Downloads and Recycle Bin.
  - Each tile's size comes from the pointer position with a smooth cosine falloff over about 2.6 tiles.
  - The tiles are placed side by side around the dock's centre, and the plate is exactly as wide as the result. No tile can
    leave the plate, overlap another or jump.
  - Magnification grows in over 120 ms and settles back over 180 ms when the pointer leaves.
  - Only render transforms change (no WPF layout while hovering), and the frame loop runs only while something moves.
- **Modes:**
  - **Always visible:** a bottom AppBar, so maximized windows stop above the dock. It never hides: at startup, after a mode
    change (even right after auto-hide slid it away), after explorer restarts and after display changes.
  - **Auto-hide:** slides away and returns when the pointer touches the bottom edge under the dock.
  - **Overlay:** floats over windows without reserving space.
  - In all modes the dock steps aside for full-screen apps.
- **Store and UWP apps:** `ApplicationFrameHost` windows are resolved to the real app (process and AppUserModelID). Windows are
  grouped by AppUserModelID (per-window, packaged-app or shortcut ID) and otherwise by executable.

How it works:

- **Event driven:** the shell hook (window created, destroyed, activated, flashing, title redraw) plus WinEvents for cloaking
  (virtual desktops, UWP).
- **Icons:** fetched through `IShellItemImageFactory` and cached. Packaged apps get their own unplated asset.
  - They are fetched at 128 px, or 256 px when size × magnification × DPI needs more, so they stay sharp.
  - The shell returns straight alpha for some icons (most `.ico`-based ones) and premultiplied alpha for others. Skyline Shell detects
    which, so anti-aliased edges never get a light fringe.
  - Full-bleed square artwork gets the usual ~7 % inset so it does not look cropped.
  - The Recycle Bin's icon comes from its stock icon resource.
- **Two windows:**
  - The acrylic plate window is clipped to the corner radius.
  - The transparent tile window draws the rim, icons and labels. Its hit-test region is just the plate while the pointer is
    elsewhere, so the room reserved for magnification never blocks clicks on windows behind it.

### Dock clicks

A click is first classified from the windows the dock tracks and the window that was in front when the mouse button went
down; then exactly one action runs:

| State | Action |
|---|---|
| Not running | Launch. Clicks within 1.5 s of a launch are ignored (no duplicate instances). |
| Running without a window (tray-only apps) | Start the app again, which makes single-instance apps show their window; if no window appears within 2.5 s, Skyline Shell shows the app's hidden main window. |
| One window, minimized | Restore and focus. |
| One window, visible but not in front (also on another monitor, or another virtual desktop) | Bring it to the front and focus it. Activating a window on another desktop switches to that desktop. |
| One window, in front | Minimize. Preferences > Dock > *Click on the active app* can set this to Do nothing. Full-screen windows (games, videos) are never minimized. |
| Several windows | Window picker with live previews. |

Rules for every state:

- **Rapid clicks:** a second click on the same tile within 250 ms is ignored, so a double click does not minimize and restore.
- **Start, Search and shell flyouts:** while one is open, Windows refuses every other activation. `SetForegroundWindow`,
  `AttachThreadInput` and the Alt trick all fail, and Windows flashes the app instead; that flashing used to make the tile bounce
  forever. A click first closes the flyout with `WM_SYSCOMMAND SC_TASKLIST` posted to Explorer's taskbar, which toggles Start
  and Search; any other flyout is closed by opening and closing Start. No keystrokes are sent. Then the app is activated, with
  up to 4 quiet retries 120 ms apart if Windows is still settling. Clicking the Start tile still toggles Start.
- **Restoring:** a minimized window gets exactly one `SW_RESTORE`, which uses the window's own placement: maximized windows come
  back maximized, and snapped or normal ones to their previous rectangle. A second `SW_RESTORE` while the first is still in
  flight used to un-maximize the window (Brave came back as its half-screen normal rectangle). Repeated restores of the same
  window within 600 ms are now ignored, and nothing moves or sizes an iconic window.
- **Focus:** the dock never takes the focus (`WS_EX_NOACTIVATE`). "In front" ignores Skyline Shell's own menus and previews, and an open
  modal dialog counts as its app being in front. Focusing a window with a modal dialog activates the dialog.
- **Hung windows:** a window that does not respond (`IsHungAppWindow`) never blocks the dock. Only non-blocking calls are made,
  Skyline Shell never attaches its input to a hung thread, and a hint offers Wait or Force Quit (not for File Explorer).
- **Elevated apps (Task Manager):** Windows' UIPI refuses `ShowWindow` from a normal process, so minimize and restore are posted
  as `WM_SYSCOMMAND` (`SC_MINIMIZE` / `SC_RESTORE`), which UIPI lets through. Closing uses `SC_CLOSE` for the same reason. Their
  rows in the dock menu carry an administrator shield. If Windows still refuses, a hint explains it and points to
  "Run Skyline Shell as administrator".
- **Ignored windows:** tool windows, cloaked UWP frames and Skyline Shell's panels are never dock windows.
- **One baseline at rest:** all icons have the same size and bottom edge whenever the pointer is away from the dock.
  - **Hover watchdog:** Windows does not always send a mouse-leave, for example when the pointer jumps to a window that just
    came forward (an elevated Task Manager especially), on very fast sweeps, or when leaving through the side. That used to
    leave the last-hovered tiles magnified, and since tiles scale from their bottom edge, those icons looked taller and sat
    higher. While the dock is hovered, a 120 ms timer now checks the real pointer position and ends the hover; it does not run
    otherwise. Drags (inside the dock and from other apps) settle the same way when they end.
  - **Bounce:** only a genuine request from the app (`FlashWindowEx` while it is not in front) bounces the tile, once per
    request: three bounces, then a static orange dot. Windows repeats a flash about once a second; the repeats do not bounce
    again.
    - Flashes that Windows raises because Skyline Shell's own activation or restore was refused are ignored while they keep coming
      (at most 60 s, or until the window gets the focus).
    - A bounce stops, settling back in 120 ms, as soon as the attention request ends or the app comes to the front.
  - **Clicks, not drags:** a press turns into a tile drag only when the pointer really moved (screen pixels, button
    physically down). A dock that re-laid itself out under a still pointer used to turn a click into a drag.
    Finished bounce and rise-in animations release their transform at exactly 0.
  - **Square icons:** non-square icon bitmaps are centred on a square canvas.
  - **Self-test:** `--selftest` checks after every scenario, at rest, that all tiles have the same size and Y position within
    1 px.
- **Bouncing tiles:** an app asking for attention bounces its tile. Clicks find the tile by position, so a click during a bounce is
  not lost (it used to land on the plate between frames).
- **No UI-thread stalls:** icons and display names of newly seen apps load on a background thread. Opening the first File
  Explorer window used to block the dock for about 300 ms while its icon was extracted.

### Syncing with Windows taskbar pins

Preferences > Dock > **Sync with Windows taskbar pins**: Off, Add only or Two-way (default).

Every pinned dock item remembers its origin: *from Windows* (imported or synced from the taskbar pins) or *added in Skyline Shell* (drag
and drop, Add App…, Keep in Dock). Pins from before this existed get theirs at the first sync, from whether the app is pinned on the
taskbar.

- **Add only:** apps you pin with "Pin to taskbar" (Start, an app's jump list, Explorer) appear at the end of the dock's pins
  with a short rise-in animation.
- **Two-way:** additionally, a pin *from Windows* is removed (with the "poof") when you unpin the app in Windows. Pins *added in
  Skyline Shell* are never removed automatically.
- **Removing by hand:** an app you remove from the dock yourself is not added back while it stays pinned in Windows. If you later
  pin it in Windows again (after unpinning it there), that is an explicit new pin and it comes back.
- **No duplicates:** an app already in the dock is never added twice. Apps are matched by AppUserModelID, else executable path,
  else launch path, never by name.
- **While Skyline Shell is not running:** changes made then are applied at its next start.
- **Import now** adds every taskbar pin that is missing from the dock (also ones you removed earlier) and says how many it added.

How it is read, on this Windows 11 build:

- **Desktop apps:** a shortcut in `%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar`.
- **Store/UWP apps:** no shortcut; they are only in `HKCU\…\Explorer\Taskband\Favorites`.
  - That value is a sequence of `[flag byte][uint32 length][shell ID list]` records in taskbar order.
  - Each ID list resolves (`SHGetNameFromIDList`, desktop-absolute parsing name) to the pinned shortcut's path or to the app's
    AUMID in the Applications folder, e.g. `Microsoft.WindowsCalculator_8wekyb3d8bbwe!App`, which becomes a
    `shell:AppsFolder\<AUMID>` pin.
  - If a future Windows changes this format and the records stop parsing, Skyline Shell falls back to the shortcuts plus the Store
    AUMIDs it can find in the value.
- **Change detection:** event driven, with no polling. A `FileSystemWatcher` watches the shortcut folder and
  `RegNotifyChangeKeyValue` watches the Taskband key on a background wait; a burst of changes is compared once, 700 ms later.

### Replacing the Windows taskbar

While the dock is on:

1. The original taskbar state is written to `%APPDATA%\SkylineShell\taskbar-state.json`.
2. The taskbar is switched to auto-hide (`ABM_SETSTATE`), so it no longer reserves the bottom of the screen.
3. Its `Shell_TrayWnd` / `Shell_SecondaryTrayWnd` windows are hidden. A WinEvent hook limited to explorer's process hides them
   again whenever explorer shows them.
4. After an explorer restart, the new taskbar is hidden again.

The taskbar always comes back:

- when the dock is turned off (immediately);
- on quit;
- on a crash (Skyline Shell's exception handlers, and the watchdog process that outlives a killed Skyline Shell);
- at the next start, if a previous run could not restore it;
- with `SkylineShell.exe --restore-taskbar`, which also turns the dock off in a running Skyline Shell. Without a saved state it only shows
  the taskbar and leaves your own auto-hide setting alone.

The restore also resets explorer's saved auto-hide flag (`StuckRects3`). There is no installer: before deleting Skyline Shell, quit it or
run `--restore-taskbar`.

Tested on this Windows 11 build with the taskbar hidden:

| Still works | Notes |
|---|---|
| Start menu: the Start tile in the dock (`SC_TASKLIST` to explorer) and the Win key | Opens at the bottom centre as usual. |
| Search, Win+A (quick settings: Wi-Fi, Bluetooth, volume, brightness) | Explorer still owns them. |
| Notification area | Skyline Shell's tray hosting is independent of the taskbar. |
| Alt+Tab, Win+Tab, virtual desktops, snap | Not taskbar features. |

Lost or reduced:

| Feature | Status |
|---|---|
| Taskbar progress bars and overlay badges (`ITaskbarList3`) | Lost: only explorer receives them. Badges are approximated from window titles. |
| Jump lists (recent files, tasks in the right-click menu) | Lost; the dock menu has New Window, the window list, Show in Folder and Close. |
| Thumbnail toolbar buttons (media play/pause in previews) | Lost; previews are plain live thumbnails. |
| Win+T (cycle taskbar buttons) | Lost. |
| Win+1…9, Win+N | Not verified: synthetic key presses do not trigger them on this machine even with the taskbar visible. They are handled by explorer, so they probably still work; Win+number targets the hidden taskbar's own buttons. |
| Taskbar widgets, Copilot and Task View buttons | Not in the dock (Win+W / Win+Tab still work). |
| Drag a file onto a taskbar button to open it in that app | Lost (dropping onto the dock pins the file). |

### Switching from Windhawk's taskbar styler

1. Open Windhawk and disable the mod you use for the dock-like taskbar (on this machine `windows-11-taskbar-styler` with a
   dock theme; "DockLike" is a theme of that mod). Restart explorer if Windhawk asks.
2. Right-click the taskbar, then Taskbar settings, then Taskbar behaviours. Set *Taskbar alignment* as you like and leave
   *Automatically hide the taskbar* **off**. Skyline Shell switches auto-hide on and off itself and puts your setting back when the dock
   is turned off.
3. In Skyline Shell: Preferences, then Dock, then turn on *Use Skyline Shell dock instead of the Windows taskbar*.
4. Keep Windhawk if you use other mods. Only the taskbar-styling mod is redundant.

## Control Center

The panel is laid out as follows:

- **Toggle grid** (3 columns): Wi-Fi and Bluetooth share one 2×2 tile; the small tiles fill the remaining cells in your order,
  first fit (like macOS).
  - **Wi-Fi + Bluetooth tile:** it spans exactly as many grid rows as it has rows (one if Wi-Fi or Bluetooth is hidden or
    missing, none hides it), so it is always as tall as the tiles beside it.
  - **Its rows:** each row takes an equal share of the height, with a thin divider between them. Each row spans the full width
    (14 px padding): a 34 px round toggle, a 13.5 px title, an 11.5 px subtitle trimmed with an ellipsis, and a right-aligned
    chevron. The hover and pressed highlight fills the whole row, rounded on the tile's outer corners.
  - **No holes:** a row of single-row tiles that does not fill the width shares it evenly, and any other gap is taken by the
    tile to its left (wider) or above it (taller), whatever is hidden, reordered or unsupported.
- **Below it:** Display, Sound and Now Playing.
- **Preferences > Control Center:** switch each tile on or off, drag ≡ to reorder, or reset to the defaults.
- **Hidden automatically:** tiles this PC cannot support (no Wi-Fi adapter, no Night Light, no brightness control, no airplane
  mode radio manager, no hotspot capability) never appear.
- **Battery:** no tile. The battery item in the bar opens its details: percentage, charging state, time remaining and power mode
  (Efficiency / Balanced / Performance).

| Tile | What it does |
|---|---|
| Keep Awake | No sleep, no display time-out and no idle lock while on (`SetThreadExecutionState(ES_CONTINUOUS \| ES_SYSTEM_REQUIRED \| ES_DISPLAY_REQUIRED)`). The circle switches it on until turned off; the label offers 30 minutes, 1 hour, 3 hours or until turned off. A lightbulb in the bar shows it is on (its tooltip says until when). Cleared on quit and by the master switch. |
| Screenshot | Selection, Window or Full screen, with an optional 3, 5 or 10 s timer. Skyline Shell's own capture of the monitor under the pointer, in physical pixels. Selection and Window show a frozen, dimmed copy of the screen: drag a rectangle, or click the highlighted window (as it was at capture time). Right-click or Esc cancels. Saved as PNG to Pictures\Screenshots, copied to the clipboard, with a short "Saved" toast. |
| Do Not Disturb | Opens Settings > System > Notifications (see Limitations: Windows has no supported switch an app may use). |
| Airplane Mode | The system radio manager the Settings app uses. Shown only when it is available. |
| Mobile Hotspot | Windows tethering on the current internet connection. Shown only when the connection supports it. |
| Clipboard | The last 10 texts you copied, newest first; a click copies one back. Text only, in memory only (never written to disk), forgotten on quit or when Skyline Shell is switched off. Copies that password managers mark as private are skipped; copies less than 100 ms apart count once. The listener runs only while the tile is shown. |
| Night Light, Dark Mode, Wi-Fi, Bluetooth, Display, Sound, Now Playing | As before. |

### Win+A and Win+N

- **Win+A:** opens and closes Skyline Shell's Control Center under the bar's Control Center item. Preferences > General >
  *Win+A opens Skyline Shell Control Center*, on by default; off leaves Windows' Quick Settings alone.
- **Win+N** (optional, off by default): Skyline Shell's calendar instead of the notification centre.
- **How:** both are decided in the existing low-level keyboard hook, on its own thread.
  - Only the A or N key-down, its repeats and its key-up are swallowed; the Win key itself never is, so it cannot stick.
  - Any other Win combination, and Win+Shift/Ctrl/Alt+A, pass through.
  - Releasing Win alone would open Start, so a tagged dummy key (VK 0xFF, which maps to nothing) is sent right after the A.
  - The hook thread runs only while something needs it (the language indicator or a Win-key panel); the master switch and
    turning everything off unhook it.
  - Without the menu bar (module off) Win+A is left to Windows.

## Notifications

Messages from Telegram, mail, Teams and every other app that uses Windows notifications appear as macOS-style banners at
the top right, under the menu bar, and in a list above the calendar (click the clock).

- **Banner:** app icon, app name, time, sender (the notification's title) and up to three lines of text.
  - Newest on top, at most three; each slides in, stays 6 s (as long as the pointer is on it, then 3 s) and fades out.
  - Click: opens the app (its window comes forward, or it starts, like quick launch) and removes the notification.
    × (on hover): dismisses the banner; the notification stays in the list.
  - Never takes the focus; not shown while a full-screen app or game is in front (the notification still goes to the list).
- **List under the clock:** the 30 newest, mirrors the Windows notification centre: a click opens the app and removes it,
  × removes one, *Clear All* removes all (from the Windows notification centre too).
- **Windows' own banners** are switched off per app while this is on, so nothing appears twice.
  - How: `ShowBanner = 0` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\<app ID>`,
    the same switch as Settings > System > Notifications > (app) > Show notification banners. The notifications still
    go to the notification centre, which is where Skyline Shell reads them.
  - Every value is saved first (`%APPDATA%\SkylineShell\notification-banners-original.txt`) and written back when the module
    is turned off, when Skyline Shell quits, by the watchdog if Skyline Shell is killed, at the next start after a crash, and by
    `--restore-all`. An app whose banners you had turned off yourself is left alone.
  - An app that has never notified before has no settings key yet: its very first notification also shows Windows' banner,
    after that only Skyline Shell's.
- **Reading notifications:** `UserNotificationListener` (Windows asks once for access; Settings > Privacy & security >
  Notifications). A desktop app does not get its change event, so Skyline Shell subscribes to the shell's notification signal
  (`WNF_SHEL_NOTIFICATIONS`, the state the shell bumps for every notification) and reads the centre only when it changes.
  Nothing polls; if that signal is unavailable, Skyline Shell compares its counter once per second (one system call).
- **Notifications switched off by a policy:** "debloat" and privacy tools often set `NoToastApplicationNotification` or
  `DisableNotificationCenter`; then no app can notify at all. Preferences > General > Notifications says so and offers
  *Turn on*: it removes those values and restarts the notification services (one UAC prompt, for the machine-wide policy).
- **Apps with their own pop-ups:** Skyline Shell sees only apps that use Windows notifications. Telegram Desktop decides when it
  starts: if Windows notifications were blocked then, it uses its own pop-ups until it is restarted (Settings >
  Notifications > *Use Windows notifications* must be on).
- **Do Not Disturb:** Windows does not show notifications then, so neither does Skyline Shell; they are still in the list.

## macOS cursors

Preferences > General > **Use macOS cursors** (on by default): while Skyline Shell runs, the cursor scheme points to the files in the
`Cursors` folder next to SkylineShell.exe (`HKCU\Control Panel\Cursors` + `SPI_SETCURSORS`).

- **Pack:** antiden's *macOS Cursors for Windows* 0.5, "El Capitan and before", no shadow, normal size.
- **Mapping:**

  | Role | File |
  |---|---|
  | Arrow | Normal.cur |
  | Help | Help.cur |
  | Working (AppStarting) | Working.ani |
  | Busy (Wait) | Busy.ani |
  | Precision (Crosshair) | Precision.cur |
  | Text (IBeam) | Text.cur |
  | Handwriting (NWPen) | Handwriting.cur |
  | Unavailable (No) | Unavailable.cur |
  | Vertical / horizontal / diagonal resize | Vertical Resize.cur, Horizontal Resize.cur, Diagonal Resize 1.cur (NWSE), Diagonal Resize 2.cur (NESW) |
  | Move (SizeAll) | Move.cur |
  | Alternate (UpArrow) | Alternate.cur |
  | Link (Hand) | Link.cur |
  | Location select (Pin) | Pin.cur |
  | Person select (Person) | Person.cur |

- **Your own scheme is saved first** to `%APPDATA%\SkylineShell\cursors-original.txt` (every role, the scheme name and its source)
  and written back:
  - when you turn the option off;
  - when Skyline Shell quits;
  - by the watchdog if Skyline Shell is killed;
  - at the next start if a previous run crashed (the leftover file means "not restored yet");
  - by `SkylineShell.exe --restore-cursors`.
- **Licence:** the pack's `LICENSE.md` says MIT, but its README says it is "released under the Apple User Agreement", and the
  cursors reproduce Apple's designs. Because that is unclear, the files are copied only into local builds (`dotnet build` /
  `dotnet publish` copy `Cursors\` next to SkylineShell.exe). The shareable installer leaves them out, and in such a build the
  option is greyed out with an explanation.

## Run Skyline Shell as administrator

Preferences > General > **Run Skyline Shell as administrator** (off by default).

- **How it works:** turning it on creates the Task Scheduler task *Skyline Shell (administrator)* (at your logon, interactive, highest
  privileges), which needs one UAC prompt. The task then starts Skyline Shell at login instead of the Run key, with no further prompts.
  *Restart as administrator now* starts it through the task at once. Turning the option off deletes the task (one more prompt)
  and gives autostart back to the Run key.
- **Why:** an elevated Skyline Shell can control apps that run as administrator in every way.
  - It is not needed for Task Manager's minimize and restore, which work without it (see "Dock clicks").
- **Trade-offs:**
  - Windows blocks drag and drop from normal apps (Explorer, browsers) onto an elevated Skyline Shell, so dropping files on the dock
    does not work.
  - Skyline Shell runs with full rights.
  - Apps you open from Skyline Shell still start normally: launches go through Explorer (`IShellDispatch2.ShellExecute` on the
    desktop's folder view), so they never inherit administrator rights.

## Windows under the bar

The bar is a top-edge shell AppBar. The reservation is negotiated with `ABM_QUERYPOS` then `ABM_SETPOS`, and right after `ABM_SETPOS`
the work area is checked (`SPI_GETWORKAREA` on the primary monitor, `GetMonitorInfo` elsewhere). Explorer drops AppBars when it
restarts and sometimes after display, DPI or power changes, so `ABM_NEW` is sent again in all of these cases:

- `TaskbarCreated`;
- `WM_DISPLAYCHANGE`;
- `WM_DPICHANGED`;
- resume from sleep;
- `ABN_POSCHANGED`.

`ABM_NEW` is a no-op while explorer still has the bar. Every `SPI_SETWORKAREA` broadcast triggers a check that re-registers a bar
whose reservation is gone (at most 3 times a minute). `ABN_FULLSCREENAPP` sends the bar behind full-screen apps.

**Window guard** ("Keep windows below the bar", Preferences > General, on by default). Some apps ignore the work area. They restore
a saved position at y = 0, place themselves explicitly, or open while the reservation is briefly missing. The guard is event
driven: WinEvents `EVENT_OBJECT_SHOW`, `EVENT_OBJECT_LOCATIONCHANGE`, `EVENT_SYSTEM_MOVESIZESTART/END` and
`EVENT_SYSTEM_MINIMIZESTART/END`, with a burst checked once 80 ms later. There is no polling. A window that is being
minimized or restored is judged only 700 ms later, after its animation. Minimized, maximized, snapped and cloaked windows are
never touched, and a window the guard corrects is only moved down, never resized. A visible, normal, non-topmost window with
a caption or sizing frame is moved down if its top edge is above the bar's bottom edge, keeping its size.

- **Never touched:** full-screen windows (covering the whole monitor), tool, topmost and no-activate windows, popups and menus,
  cloaked windows, Skyline Shell itself, and excluded executables.
- **Drags:** nothing happens while the user drags a window (MOVESIZESTART…END, or while the left button is held).
- **Maximized or snapped windows** are never resized. If one overlaps the bar, the reservation is what is missing, and it is
  repaired instead. Notepad, for one, reports a DWM frame above the work area while correctly maximized.
- **No fights:** at most 3 corrections per window per 10 s, then the window wins.

## Tray icons in the bar

- **Clicks:** left-click and double-click are forwarded on release. Right-click makes the app foreground
  (`AllowSetForegroundWindow` + `SetForegroundWindow` on its notify window), sends down/up/`WM_CONTEXTMENU`, then posts `WM_NULL`.
  For two seconds a WinEvent hook limited to that app's process moves its popup menu to just below the bar if the app opened it
  over the bar.
- **Skyline Shell's own icon menu:** Shift+right-click an icon for Always Show in Menu Bar, Move to Overflow, Hide, Reset Position and Tray
  Settings.
- **Drag and drop:** press and drag an icon to reorder it in the bar or the overflow. Drag it out of the overflow onto the bar to pin
  it, or onto the chevron to move it into the overflow. An accent insertion marker shows the drop position, the icon animates in
  (150 ms), and Esc cancels. The overflow panel stays open while dragging.
- **Chevron:** points down and rotates up (150 ms) while the overflow panel is open. Right-click it for the Tray settings page.
- **Preferences → Tray:** every tray app ever seen, with icon, name, path and last tooltip.
  - Each row has Show / Overflow / Hidden and a drag handle to reorder; the page also has search and the default for new icons.
  - Apps that are not running are greyed out (with their last icon) and are not in the bar; they become active again when the
    app registers its icon.
  - **Reset all** asks first. It resets only the order, every icon's mode (back to Overflow) and the New icons default; the
    list of known apps is kept and running apps are asked to register again.
  - **Refresh tray** asks running apps to register their icons again, on demand.
- **Re-collecting icons:** at startup, when hosting is switched on, after Reset all and on Refresh tray, Skyline Shell broadcasts
  `TaskbarCreated` so running apps register their icons again.
  - At 3, 8, 20 and 45 seconds it checks whether the tray is empty, or whether a known tray app is running without an icon. If
    so, it asks again; some Electron apps ignore a `TaskbarCreated` that comes soon after another one.
  - Each retry is in the debug log ("Tray: running without an icon: …").
- **Preferences background:** with blur it is acrylic with an almost opaque tint; with blur off (or Windows transparency effects
  off) it is a solid window in the theme colour, so the windows behind never show through the lists.

## Keyboard language indicator

The layout shown is that of the thread that owns the keyboard focus: `GetGUIThreadInfo` gives the focus window, then
`GetWindowThreadProcessId` and `GetKeyboardLayout`. It is re-read:

- when the foreground window changes (WinEvent);
- after the user's layout hotkey is released. A low-level keyboard hook on its own thread watches only for the configured hotkeys
  (`HKCU\Keyboard Layout\Toggle`: Alt+Shift, Ctrl+Shift or grave accent, plus Win+Space and the language keys) and triggers a burst
  of reads at 30, 80, 150, 300 and 600 ms, then stops. Ordinary typing does not cause reads.

TSF/IMM notifications are not used: they only reach the thread whose layout changed, never another process.

Measured on this machine: 72 Alt+Shift switches (36 single, 36 in rapid 120 ms bursts) in Windows Terminal, Brave,
Notepad, VS Code and the Start menu. Every switch was shown correctly, on average 2 ms (max 29 ms) after the app applied it, and
about 30 ms after the key release. No stale states.

## Quick launch

A click on a quick-launch item goes through the same state machine as a dock click (`Services/DockActivation.cs`): the same
debounce, Start/Search dismissal, restore, focus retries and hints.

| State | Quick launch | (Dock, for comparison) |
|---|---|---|
| Not running | Launch (clicks within 1.5 s ignored) | same |
| Running without a window (tray only) | Start it again; show its hidden window if none appears | same |
| Minimized | Restore and focus | same |
| Behind other windows, on another monitor or virtual desktop | Bring to the front and focus | same |
| Already in front | Nothing (minimizing is the dock's job) | Minimize |
| Several windows | The most recently used one comes forward | Window picker |
| Shift+click or middle click | A new window (`wt -w -1`, `--new-window`, a new Explorer window) | same |

- **Finding the windows** (`Services/AppMatcher.cs`, shared with the dock's new-window rules):
  - A window belongs to the app by its AppUserModelID, else by its process's executable name. Launch paths alone fail for
    packaged apps.
  - **Windows Terminal:** launched through the `wt.exe` App Execution Alias, but its windows belong to `WindowsTerminal.exe`
    (`CASCADIA_HOSTING_WINDOW_CLASS`, AUMID `Microsoft.WindowsTerminal_8wekyb3d8bbwe!App`).
  - **File Explorer:** only folder windows (`CabinetWClass`) count, never the desktop or the taskbar.
  - **Other commands:** `shell:AppsFolder\AUMID` commands match by AUMID; App Paths are resolved.
  - **Which windows:** the same eligibility as the dock, including windows on other virtual desktops, in Z order (most
    recently used first).
- **Getting focus:** an open Start menu, Search or shell flyout is closed first (without keystrokes). Then `SetForegroundWindow`,
  `AttachThreadInput` (never to a hung window), the simulated-Alt technique, and up to 4 quiet retries.
  - Elevated apps (Task Manager, an administrator Terminal) are restored with `WM_SYSCOMMAND`, which UIPI lets through.
  - If Windows still refuses, a toast explains it and points to "Run Skyline Shell as administrator"; a window that is not responding
    gets a toast too.
- **Per item:** "Focus existing window" (on by default) and "Click opens a new window" (`AlwaysNew`: every click opens a new window through the app's own new-window switch, e.g. `wt -w -1` for Terminal, so it is never a tab in an existing window). Custom items have a name, command, arguments and
  an icon.
- **Before:** quick launch had its own window search, by executable name only.
  - It skipped windows on other virtual desktops, so it started `wt.exe` again, which only adds a tab to the existing (hidden)
    window: "nothing happens".
  - It had no handling for tray-only apps, no debounce, no Start-menu dismissal, no hint for elevated windows, and no retry
    when the first activation was refused.

## Notification area (tray) hosting

Skyline Shell registers its own hidden `Shell_TrayWnd`, so `Shell_NotifyIcon` calls from every app reach it. This is the same protocol
that RetroBar/ManagedShell use, with changes so the Windows taskbar (DockLike and similar setups) keeps working:

- **Explorer's taskbar is never moved in the z-order.** Skyline Shell's tray window is re-raised only when a top-level z-order change
  (`EVENT_OBJECT_REORDER` on the desktop) put explorer's window first. That is event driven; RetroBar instead polls every 100 ms
  and pushes the taskbar to the bottom.
- **Forwarding.** Everything Skyline Shell does not handle (AppBar messages, WM_COMMAND, WM_USER+…) goes to explorer. Skyline Shell's own AppBar
  calls go straight to explorer, because shell32 prepares the request for the process that owns the tray window.
- **Duplicates.** On Windows 11, Shell_NotifyIcon messages carry an extra 520-byte block after NOTIFYICONDATA. Skyline Shell keeps each
  app's original message and replays it (as delete or add) to explorer, so the bottom tray empties without duplicates.
- **Icons registered before Skyline Shell started.** These are collected by broadcasting `TaskbarCreated`.
- **Explorer restarts.** Skyline Shell steps aside while explorer starts, takes the icons back on explorer's `TaskbarCreated`, and repairs
  its work-area reservation if explorer dropped it (checked on `WM_SETTINGCHANGE`/`SPI_SETWORKAREA`).
- **Quit or hosting switched off.** Skyline Shell broadcasts `TaskbarCreated` so apps re-add their icons to explorer. Apps that never
  answered that broadcast get their icon handed back explicitly.
- **Crash or kill.** A tiny watchdog process (`SkylineShell.exe --tray-watchdog <pid>`, about 4 MB, no UI framework, waiting on the
  process handle) broadcasts `TaskbarCreated` when Skyline Shell dies without releasing the tray. Explorer drops the dead AppBar itself.
- **Clicks.** Left, right, middle and double clicks, hover, NIN_SELECT and WM_CONTEXTMENU are forwarded with
  `AllowSetForegroundWindow`. NOTIFYICON_VERSION_4 apps get an anchor under the icon, so their menus open below the bar.
  `Shell_NotifyIconGetRect` is answered with the icon's position in the bar.

## Updates

- **Source:** one constant, `UpdateService.ManifestUrl` = `https://when-dev.github.io/skyline-shell/latest.json`.
  `latest.json` is `{ "payload": base64(manifest JSON), "signature": base64(Ed25519 signature of those bytes) }`; signing
  the exact bytes avoids any JSON canonicalisation. The manifest: version, date, installer URL (HTTPS), SHA-256, size,
  minimum version, mandatory flag, release notes (en/ru/uk) and a notes link.
- **When:** about 60 s after start, then every 24 h, never in Off mode; "Check for updates" in Preferences any time.
  10 s timeout, HTTPS only, no cookies, a fresh HttpClient per check, failures only logged. No extra process; between
  checks only a timer exists. The BouncyCastle signature code loads on the first check.
- **Accepted only if:** the signature verifies with the embedded public key (`UpdateVerifier.PublicKey`), the version is
  newer than the running one, and the downloaded installer has exactly the signed size and SHA-256.
- **Install:** `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /SKYLINERESTART=1`; the
  installer starts the new version (`SKYLINERESTART`). Only an installed copy (its folder matches the uninstall entry's
  `InstallLocation`) running with normal rights updates itself; a portable copy, or one running as administrator (no file
  operations with admin rights in a user-writable folder), opens the release page. The verified installer is held open
  with read-only sharing from the hash check until it has started, so nothing can swap it in between.
- **Rollback:** `update-pending.json` in `%APPDATA%\SkylineShell` counts starts of the new version; 30 s of running
  confirms it (autostart is put back if the installer dropped it, and the installer is kept as `previous-*.exe` in
  `%LOCALAPPDATA%\SkylineShell\Updates`). A third start without a confirmed one restores the classic look and points to
  the previous installer.
- **Self-test:** `--selftest updates` checks version comparison, manifest parsing, signatures (valid, tampered, wrong
  key), a bad installer hash, an offline check and a whole simulated update with a fake installer, without the network.
- Releasing: [RELEASING.md](RELEASING.md).

## Structure

```
Interop/     P/Invoke + COM: user32/shell32/dwmapi, Core Audio, WLAN, tray protocol, shell icons, monitors, window effects
Services/    AppBar, ActiveWindow, AppWindows, TrayHost (+ watchdog), MenuReader, KeyboardLayout, Media, Search (Spotlight),
             Audio, Wifi, Bluetooth, Battery, Brightness, NightLight, TerminalTheme, Theme, Settings, Autostart, SystemActions, Log
ViewModels/  Bar, AppMenus/MenuEntry, Tray, ControlCenter, NowPlaying, Spotlight, About, panels, Preferences
Views/       BarWindow, PanelWindow/PanelHost (all dropdowns), PreferencesWindow, Panels/*.xaml
Themes/      Dark/Light palettes, Controls.xaml
Program.cs   Entry point (normal / --quit / --restore-taskbar / --restore-cursors / --restore-all / --tray-watchdog / --selftest-hang)
```

## Performance

Measured on this machine: Release publish, 2 minutes idle after opening Control Center, Spotlight and the tray overflow, then a
60 s sample.

| Metric | Value |
|--------|-------|
| Working set (idle) | 42.9 MB (private 14.2 MB) |
| CPU (idle) | 0.017 % (125 ms per minute) |
| Peak working set with panels open | 145 MB (WinRT media/radio APIs and the Spotlight index; released when the panels close) |
| Tray watchdog | 3.7 MB working set |

Nothing polls:

- The clock ticks once per minute.
- Wi-Fi, audio, battery, the foreground window, tray icons and media are all event driven.
- The keyboard layout is re-read on app switch and after modifier/space key releases (a low-level keyboard hook on its own thread).
- Notifications: the shell's notification signal wakes Skyline Shell; the notification centre is read only then.
- Timers that exist only while a panel is open: the Wi-Fi rescan (15 s) and Now Playing progress (0.5 s).

Tray apps that update their icon often (for example Task Manager's CPU meter, once per second) make Skyline Shell redraw that icon at
the same rate, just as the Windows taskbar does.

## Diagnostics

| Variable / argument | Effect |
|---------------------|--------|
| `SKYLINESHELL_TRACE=1` | Same as `"LogLevel": "Debug"` (or Preferences > General > Debug logging): tray protocol, clicks, drags, menu placement, layout bursts, launches, panels. Also enables the `SkylineShell.TrayTest` registered message used to test tray click forwarding. |
| `SKYLINESHELL_RENDER=software` | WPF software rendering (lower committed memory). |
| `SKYLINESHELL_CRASHTEST=1` | Throws a fatal exception after 8 s, to verify the crash cleanup. |
| `SKYLINESHELL_SHELL_LAUNCH=1` | Launch apps through Explorer, as an elevated Skyline Shell does (to test that path without elevation). |
| `--selftest` | Hidden dock self-test (Skyline Shell must not be running). It turns the dock on in memory only, then makes real mouse clicks on real apps: Notepad, File Explorer (1 and 3 windows), Task Manager, Windows Terminal, Calculator, Brave (2 windows), Preferences and a window that stops responding. It covers minimized windows and rapid double clicks too, then writes a table to `%APPDATA%\SkylineShell\selftest.md` and quits, which restores the taskbar. It closes only windows it opened. While an elevated window is in front, Windows drops injected input, so those clicks go to the dock's click handler directly and the table says so. |

## Preferences sliders

- Knob and fill are laid out by `MacSlider` itself (not WPF's Track), snapped to device pixels. Opacity
  tracks run from 0 % with a floor at 30 %, so the knob position matches the percentage. Tab focuses a slider (focus ring);
  arrows, Page Up/Down, Home/End and the mouse wheel change it.

## Limitations

- If Skyline Shell and its watchdog are killed together (for example a process-tree kill), the taskbar stays hidden until Skyline Shell's next
  start (which restores or re-hides it according to the setting) or `SkylineShell.exe --restore-taskbar`. The same goes for the macOS cursors: they are restored at the next start or by `SkylineShell.exe --restore-cursors`.

- **Real app menus:** apps that draw their own menus (Chromium/Electron such as Brave and VS Code; Firefox; terminals) get
  the generic menus. Nested submenus of UI Automation menu bars are left out rather than faked. Elevated apps only get Help,
  because Windows blocks input from normal processes to them.
- **Tray icons that stay at the bottom:**
  - Windows' own indicators (location, network, volume, battery) are drawn by explorer and cannot be hosted.
  - Elevated apps that registered by GUID before Skyline Shell started may keep a copy until explorer restarts.
- **Killing Skyline Shell and its watchdog together** (`taskkill /IM SkylineShell.exe /F`): icons return only when apps re-register, for
  example after an explorer restart.
- **Electron apps** seem to ignore a second `TaskbarCreated` that arrives seconds after the first. Quitting Skyline Shell right after
  starting it can therefore leave such an icon blank at the bottom until the app re-registers.
- **Other apps' AppBars (docks)** are relayed to explorer the same way RetroBar does it. Their reserved space was not verified,
  because no other AppBar runs on the test machine.
- **Do Not Disturb** cannot be switched by a desktop app on this Windows build (26300). Both routes were tested:
  - The quiet-hours WNF state can be written, but Settings keeps showing Do not disturb as Off.
  - The WinRT `FocusSessionManager` is a Limited Access Feature: "Access is denied, feature not available" without a Microsoft
    unlock token.
  - So the tile opens Settings > Notifications. Night Light works through its CloudStore state, which is verified on this
    machine.
- **Bluetooth devices** open Bluetooth settings; there is no public API to connect them from a desktop app.
- **Corner radius** is the Windows 11 system radius (8 px).
