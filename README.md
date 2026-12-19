# EzShell

Classic Start menu, taskbar and File Explorer tweaks for Windows 11 — an open re-implementation of the ideas behind StartAllBack, built without injecting code into Explorer.

## Install

1. Open the **Releases** page and download `EzShell-Setup-<version>.exe` from the **latest** pre-release (or the newest build artifact under **Actions**).
2. Run it. No admin rights are needed: it installs per-user to `%LocalAppData%\Programs\EzShell`.
3. The settings window opens on first launch. Pick a preset on **Welcome** (for example *Windows 7 style*) or set options page by page; changes apply as you make them.
4. To test it, work through [TESTING.md](TESTING.md).

Windows SmartScreen will warn because the installer is unsigned: choose **More info → Run anyway**.

## Features

| Area | What you get |
|---|---|
| Start menu | Windows 7-style two-column menu: pinned and recent programs, All Programs tree, instant search, right-column folders and system links (as link, cascading menu or hidden), plus your own folders as links or cascading menus, power button with Sleep, Restart, Sign out, Lock and others. Opens from the Win key and the taskbar Start button. **Shift+Win** or **Shift+click** opens the normal Windows Start. |
| Taskbar | Left or centre alignment; Task View, Widgets, Copilot and Search buttons; never-combine buttons; auto-hide; seconds in the clock; *End task* in the right-click menu; transparent, acrylic or blur appearance (experimental). |
| Volume | Scroll the mouse wheel over the taskbar (or just the clock and tray area) to change the volume; middle-click the clock area to mute. |
| Alt+Tab | Classic icon-grid Alt+Tab. |
| Windows extras | Block Start suggestions, tips, lock screen tips, Settings suggestions, the welcome/"finish setting up" screens, Explorer ads and account nags. Optional: stop OneDrive starting and prompting at login (files then sync only after you open OneDrive). Turning a switch off only undoes EzShell's own change. |
| Explorer | Classic (full) right-click menus, file extensions, hidden files, open to This PC, compact view, full path in the title bar, hide Home or Gallery, no web results in search. |
| Settings | Every feature has its own on/off switch, and each page has a master switch so EzShell can leave that area of Windows alone. Changes apply automatically, with Undo, Revert all, Reset page, search (Ctrl+F) and a live Start menu preview. Open it from the tray icon, the Start menu's **EzShell settings** link or the **EzShell Settings** shortcut. |
| Lightweight | No timers or polling when idle unless a feature needs them; the Start menu is built on first use and frees its memory after a few idle minutes (**Advanced → Trim memory when idle**). |
| Safety | EzShell records every original registry value before changing it. **Advanced → Restore all Windows defaults** or uninstalling puts everything back. |

## Not included (needs Explorer injection)

Taskbar on top or the sides, taskbar labels and icon sizes, Windows 7 tray, restyled Explorer command bar and ribbon, and rounded or acrylic classic menus. StartAllBack patches Explorer's own code for these; EzShell deliberately doesn't.

## Troubleshooting

- The log is at `%AppData%\EzShell\ezshell.log` (**Advanced → Open log folder**).
- If the Win key or Start button stops opening the menu, right-click the tray icon and choose **Exit EzShell**: Windows' own Start comes back at once.
- To uninstall, go to **Settings → Apps → Installed apps → EzShell → Uninstall**.

## Building

The GitHub Actions workflow in `.github/workflows/build.yml` builds the installer on every push to `main`. To build locally on Windows (needs the .NET 8 SDK and Inno Setup 6):

```powershell
dotnet publish src/EzShell/EzShell.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out/publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EzShell.iss
```
