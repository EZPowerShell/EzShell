<img src="branding/ezshell.svg" alt="" width="80" height="80">

# EzShell

[![Build](https://github.com/EZPowerShell/EzShell/actions/workflows/build.yml/badge.svg)](https://github.com/EZPowerShell/EzShell/actions/workflows/build.yml)
[![CodeQL](https://github.com/EZPowerShell/EzShell/actions/workflows/codeql.yml/badge.svg)](https://github.com/EZPowerShell/EzShell/actions/workflows/codeql.yml)
[![Latest release](https://img.shields.io/github/v/release/EZPowerShell/EzShell?include_prereleases&label=release)](https://github.com/EZPowerShell/EzShell/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A classic Start menu and a few extras for Windows 11. EzShell adds what Windows 11 doesn't offer and works alongside Windows' own Settings. It doesn't replace or take over settings Windows already has. Free and open source, and built without injecting code into Explorer.

> EzShell is in early testing. It only changes per-user settings and can undo them, but create a restore point before you try it.

## Install

You need 64-bit Windows 11.

1. Open the [Releases](https://github.com/EZPowerShell/EzShell/releases) page and download `EzShell-Setup-<version>.exe` from the newest release. The **latest** pre-release is rebuilt on every change and may be less stable.
2. Run it. No admin rights are needed: it installs per-user to `%LocalAppData%\Programs\EzShell`.
3. The settings window opens. Pick a preset on **Welcome** (for example *Classic*) or set options page by page. Presets only set up EzShell's own Start menu and features; they don't change other Windows settings. Changes apply as you make them.

Later versions install from inside EzShell (**About → Updates**), so you only download the installer once.

A portable zip is attached to each release too. It doesn't update itself. Before you delete it, turn off **Advanced → Run at startup** and use **Restore all Windows defaults**.

Windows SmartScreen will warn because the installer is unsigned: choose **More info → Run anyway**. If **Smart App Control** is on, Windows may block the installer with no way past it. Download EzShell only from this repository; to check a download, see [SECURITY.md](SECURITY.md#checking-a-download).

## Features

| Area | What you get |
|---|---|
| Start menu | Windows 7-style two-column menu: pinned and recent programs with the files you last opened in them, All Programs tree with new programs highlighted, right-column folders and system links (shown or hidden; folders and This PC also as a cascading menu), plus your own folders as links or cascading menus, power button with Sleep, Restart, Sign out, Lock and others. Drag a program to the top of the menu to pin it, or drag pins to reorder them. Opens from the Win key and the taskbar Start button. **Shift+Win** or **Shift+click** opens the normal Windows Start. Works with Narrator and contrast themes. |
| Search | Type to find programs (by name or file name, such as `cmd` or `winword`), Windows Settings pages, and your files and folders. Runs commands and opens paths and addresses too, like the Run box: `ping 1.1.1.1`, `%temp%`, `\\server\share`. |
| Menu colors | Follows your Windows theme and accent color. Or choose blue glass in the style of Windows 7, classic gray, or your own colors. |
| Taskbar | Scroll the mouse wheel over the taskbar (or just the clock and tray area) to change the volume; middle-click the clock area to mute; hide the taskbar only while a window is maximized; transparent, acrylic or blur style (experimental). All of these are off until you turn them on; muting needs volume scrolling on. |
| Explorer | Classic (full) right-click menus, hide Home or Gallery in the left pane, no web results in search. |
| Switching windows | Click a program's taskbar button to open its last used window; classic icon-grid Alt+Tab. |
| Settings | Each feature has its own switch. Changes apply as you make them, with Undo, Revert all, Reset page, search (Ctrl+F) and a live Start menu preview. Links open the matching Windows Settings page for related options Windows controls. Open it from the tray icon, the Start menu's **EzShell settings** link or the **EzShell Settings** shortcut. |
| Languages | English, German, Spanish and French: the language Windows is shown in, or the one you pick under **Advanced**. The three translations were written by an AI model and need [a native speaker's check](src/EzShell/Languages/README.md). |
| Lightweight | No timers or polling when idle unless a feature needs them. No Windows setting is changed at startup; EzShell only repairs its own start-at-sign-in entry if it's missing or starts a copy that is gone. The Start menu is built on first use and frees its memory after a few idle minutes (**Advanced → Trim memory when idle**). |
| Safety | EzShell records the original value before changing it. **Advanced → Restore all Windows defaults** or uninstalling puts it back. |

## Depends on your Windows version

Some Windows updates take away what a feature relies on. EzShell says so in its settings where it can tell.

- **Classic right-click menus:** Windows updates since November 2026 (KB5132061) need a second registry value. EzShell writes it too, but Microsoft doesn't document it, so a later update may change it again.
- **Classic Alt+Tab** only works before Windows 11 24H2.
- **Taskbar style** has no visible effect on current Windows 11 versions, because Windows draws the taskbar background itself.
- **No web results in search:** newer Windows versions have their own switch for this. Use that one if you have it.

## Known limits

- Windows' own Start still opens when you tap Start with touch or a pen, use the Win key on the on-screen keyboard, or press Win while a program running as administrator is in front.
- In a Remote Desktop, VMware, Hyper-V, VirtualBox, Citrix desktop or Parsec window, the Win key goes to the other PC.
- File search uses the Windows search index, so it only finds what Windows indexes.
- Hiding the taskbar for a maximized window hides it on every screen: Windows has one auto-hide option for all of them.

## Works alongside Windows

EzShell changes a Windows setting only when you flip that switch in EzShell. It reads the current state from Windows each time the settings window opens, and it never changes anything back on its own. The one exception is **Hide the taskbar while a window is maximized**: while it's on, EzShell switches Windows' own auto-hide option on and off for you, on every screen, and puts it back when you turn it off or exit. For taskbar alignment, combining buttons, auto-hide, file extensions, tips and suggestions and similar options, use Windows Settings. EzShell's settings pages link to the right Windows page.

## Not included (needs Explorer injection)

Taskbar labels and icon sizes, Windows 7 tray, restyled Explorer command bar and ribbon, and rounded or acrylic classic menus. These need code running inside Explorer itself, which EzShell deliberately avoids. Recent versions of Windows 11 let you move the taskbar in Windows Settings.

## Troubleshooting

- The log is at `%AppData%\EzShell\ezshell.log` (**About → Open log folder**).
- **Sleep** and **Hibernate** appear only if your PC supports them. If your power button is set to one it can't do, it shows **Shut down**.
- If you start EzShell as administrator, it restarts itself with normal rights.
- If the Win key or Start button stops opening the menu, right-click the tray icon and choose **Exit EzShell**: Windows' own Start comes back at once.
- To uninstall, go to **Settings → Apps → Installed apps → EzShell → Uninstall**.

## Privacy and security

- The only thing EzShell connects to is GitHub, to check for and download updates of itself (shortly after it starts and once a day; turn it off in **About → Check for updates automatically**). No telemetry, no account. Updates are checked against the release's published SHA-256 checksums before they install.
- It runs as you, never asks for admin rights, and writes to the registry only under `HKEY_CURRENT_USER`.
- It uses global keyboard and mouse hooks to catch the Win key, Start button clicks and the wheel over the taskbar. Key presses aren't recorded.
- Some tweaks restart Explorer to take effect.

[SECURITY.md](SECURITY.md) lists everything EzShell does on your PC and how to report a vulnerability privately.

## Contributing

Testing on real PCs is the most useful help right now: work through [TESTING.md](TESTING.md) and [report what fails](https://github.com/EZPowerShell/EzShell/issues/new/choose). For code, read [CONTRIBUTING.md](CONTRIBUTING.md) first. Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Building

GitHub Actions builds the installer for every pull request, push to `main` and version tag ([RELEASING.md](RELEASING.md) describes the release channels). To build locally on Windows (needs the .NET 10 SDK and Inno Setup 6):

```powershell
dotnet publish src/EzShell/EzShell.csproj -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o out/publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EzShell.iss
```

## License

[MIT](LICENSE). EzShell is provided as is, with no warranty.

EzShell is an independent project. It is not affiliated with, endorsed by or derived from Microsoft or any other Start menu product. Windows is a trademark of the Microsoft group of companies; other names belong to their owners. The self-contained build includes the [.NET runtime](https://github.com/dotnet/runtime) (MIT License), and the installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php).
