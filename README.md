# EzShell

[![Build](https://github.com/EZPowerShell/EzShell/actions/workflows/build.yml/badge.svg)](https://github.com/EZPowerShell/EzShell/actions/workflows/build.yml)
[![CodeQL](https://github.com/EZPowerShell/EzShell/actions/workflows/codeql.yml/badge.svg)](https://github.com/EZPowerShell/EzShell/actions/workflows/codeql.yml)
[![Latest release](https://img.shields.io/github/v/release/EZPowerShell/EzShell?include_prereleases&label=release)](https://github.com/EZPowerShell/EzShell/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A classic Start menu and a few extras for Windows 11. EzShell adds what Windows 11 doesn't offer and works alongside Windows' own Settings. It doesn't replace or take over settings Windows already has. Free and open source, and built without injecting code into Explorer.

> EzShell is in early testing. It only changes per-user settings and can undo them, but create a restore point before you try it.

## Install

1. Open the [Releases](https://github.com/EZPowerShell/EzShell/releases) page and download `EzShell-Setup-<version>.exe` from the newest release. The **latest** pre-release is rebuilt on every change and may be less stable.
2. Run it. No admin rights are needed: it installs per-user to `%LocalAppData%\Programs\EzShell`.
3. The settings window opens on first launch. Later versions install from inside EzShell (**About → Updates**), so you only download the installer once. Pick a preset on **Welcome** (for example *Classic*) or set options page by page. Presets only set up EzShell's own Start menu and features; they don't change other Windows settings. Changes apply as you make them.
4. To test it, work through [TESTING.md](TESTING.md).

Windows SmartScreen will warn because the installer is unsigned: choose **More info → Run anyway**. Download EzShell only from this repository; to check a download, see [SECURITY.md](SECURITY.md#checking-a-download).

## Features

| Area | What you get |
|---|---|
| Start menu | Windows 7-style two-column menu: pinned and recent programs, All Programs tree, recent files of each program, search, right-column folders and system links (as link, cascading menu or hidden), plus your own folders as links or cascading menus, power button with Sleep, Restart, Sign out, Lock and others. Drag a program onto the pinned list to pin it or change the order. New programs are highlighted until you start them. Opens from the Win key and the taskbar Start button. **Shift+Win** or **Shift+click** opens the normal Windows Start. |
| Search | Finds programs (also by file name, such as `winword`), Windows Settings pages, and your files and folders. Also runs commands and opens paths, like the Run box: `cmd`, `ping 1.1.1.1`, `%temp%`, `\\server\share`. |
| Menu colors | Follows your Windows theme and accent color, or use the Windows 7 style glass blue, classic gray, or your own colors. Windows contrast themes are respected. |
| Taskbar | Scroll the mouse wheel over the taskbar (or just the clock and tray area) to change the volume; middle-click the clock area to mute; click a program to go straight to its last used window; hide the taskbar only while a window is maximized. |
| Explorer | Classic (full) right-click menus, hide Home or Gallery in the left pane, no web results in search. |
| Languages | English, German, Spanish and French. The translations are new and need [a native speaker's check](src/EzShell/Languages/README.md). |
| Settings | Each feature has its own switch. Changes apply as you make them, with Undo, Revert all, Reset page, search (Ctrl+F) and a live Start menu preview. Links open the matching Windows Settings page for everything Windows already controls. Open it from the tray icon, the Start menu's **EzShell settings** link or the **EzShell Settings** shortcut. |
| Lightweight | No timers or polling when idle unless a feature needs them. Nothing is written to Windows at startup. The Start menu is built on first use and frees its memory after a few idle minutes (**Advanced → Trim memory when idle**). |
| Safety | EzShell records the original value before changing it. **Advanced → Restore all Windows defaults** or uninstalling puts everything back. |

## Depends on your Windows version

Some Windows updates remove what a feature relies on. EzShell tells you in its settings where it can.

- **Classic right-click menus:** Windows updates since November 2026 (KB5132061) need a second registry value, which EzShell now writes. Microsoft doesn't document it, so a later update may change it again.
- **Classic Alt+Tab** (icon grid) only works before Windows 11 24H2.
- **Taskbar style** (transparent, acrylic, blur; experimental) has no visible effect on current Windows 11 versions, because Windows draws the taskbar background itself.
- **No web results in search:** newer Windows versions have their own switch for this. Use that one if you have it.

## Known limits

- Touch and pen taps on the Start button open the Windows Start menu. Mouse clicks and the Win key open the classic one.
- While a program that runs as administrator is in front, Windows doesn't let EzShell see all input, so the Windows Start menu may open instead.
- The Win key goes to the remote PC in Remote Desktop, VMware, Hyper-V, VirtualBox, Citrix Desktop Viewer and Parsec windows.
- File search uses the Windows search index, so it only finds files in folders Windows indexes.
- Hiding the taskbar for a maximized window hides it on every monitor: Windows has one auto-hide option for all of them.

## Works alongside Windows

EzShell changes a Windows setting only when you flip that switch in EzShell. It reads the current state from Windows each time the settings window opens, and it never changes anything back on its own. The one exception is **Hide the taskbar while a window is maximized**, which is off by default: while it is on, EzShell switches Windows' auto-hide option on and off for you, and puts it back when you turn it off or exit. For taskbar alignment, combining buttons, auto-hide, file extensions, tips and suggestions and similar options, use Windows Settings. EzShell's settings pages link to the right Windows page.

## Not included (needs Explorer injection)

Taskbar labels and icon sizes, Windows 7 tray, restyled Explorer command bar and ribbon, and rounded or acrylic classic menus. These need code running inside Explorer itself, which EzShell deliberately avoids. Recent versions of Windows 11 let you move the taskbar in Windows Settings.

## Troubleshooting

- The log is at `%AppData%\EzShell\ezshell.log` (**Advanced → Open log folder**).
- If the Win key or Start button stops opening the menu, right-click the tray icon and choose **Exit EzShell**: Windows' own Start comes back at once.
- To uninstall, go to **Settings → Apps → Installed apps → EzShell → Uninstall**.

## Privacy and security

- The only thing EzShell connects to is GitHub, to check for and download updates of itself (at startup and once a day; turn it off in **About → Check for updates automatically**). No telemetry, no account. Updates are checked against the release's published SHA-256 checksums before they install.
- It runs as you, never asks for admin rights, and writes to the registry only under `HKEY_CURRENT_USER`.
- It uses global keyboard and mouse hooks to catch the Win key, Start button clicks and the wheel over the taskbar. Key presses aren't recorded.
- Some tweaks restart Explorer to take effect.

[SECURITY.md](SECURITY.md) lists everything EzShell does on your PC and how to report a vulnerability privately.

## Contributing

Testing on real PCs is the most useful help right now: work through [TESTING.md](TESTING.md) and [report what fails](https://github.com/EZPowerShell/EzShell/issues/new/choose). For code, read [CONTRIBUTING.md](CONTRIBUTING.md) first. Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Building

GitHub Actions builds the installer on every push and pull request ([RELEASING.md](RELEASING.md) describes the release channels). To build locally on Windows (needs the .NET 10 SDK and Inno Setup 6):

```powershell
dotnet test tests/EzShell.Tests
dotnet publish src/EzShell/EzShell.csproj -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o out/publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EzShell.iss
```

## License

[MIT](LICENSE). EzShell is provided as is, with no warranty.

EzShell is an independent project. It is not affiliated with, endorsed by or derived from Microsoft or any other Start menu product. Windows is a trademark of the Microsoft group of companies; other names belong to their owners. The self-contained build includes the [.NET runtime](https://github.com/dotnet/runtime) (MIT License), and the installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php).
