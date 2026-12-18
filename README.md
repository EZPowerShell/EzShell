# ShellRevive

Classic Start menu, taskbar and File Explorer tweaks for Windows 11 — an open re-implementation of the ideas behind StartAllBack, built without injecting code into Explorer.

## Install

1. Open the **Releases** page and download `ShellRevive-Setup-<version>.exe` from the **latest** pre-release (or the newest build artifact under **Actions**).
2. Run it. No admin rights are needed: it installs per-user to `%LocalAppData%\Programs\ShellRevive`.
3. The settings window opens on first launch. Pick a preset on **Welcome** (for example *Windows 7 style*) or set options page by page, then click **Apply**.

Windows SmartScreen will warn because the installer is unsigned: choose **More info → Run anyway**.

## Features

| Area | What you get |
|---|---|
| Start menu | Windows 7-style two-column menu: pinned and recent programs, All Programs tree, instant search, right-column folders and system links (as link, cascading menu or hidden), power button with Sleep, Restart, Sign out, Lock and others. Opens from the Win key and the taskbar Start button. **Shift+Win** or **Shift+click** opens the normal Windows Start. |
| Taskbar | Left or centre alignment; Task View, Widgets, Copilot and Search buttons; never-combine buttons; auto-hide; seconds in the clock; *End task* in the right-click menu; transparent, acrylic or blur appearance (experimental). |
| Explorer | Classic (full) right-click menus, file extensions, hidden files, open to This PC, compact view, full path in the title bar, hide Home or Gallery, no web results in search. |
| Safety | ShellRevive records every original registry value before changing it. **Advanced → Restore all Windows defaults** or uninstalling puts everything back. |

## Not included (needs Explorer injection)

Taskbar on top or the sides, taskbar labels and icon sizes, Windows 7 tray, restyled Explorer command bar and ribbon, and rounded or acrylic classic menus. StartAllBack patches Explorer's own code for these; ShellRevive deliberately doesn't.

## Troubleshooting

- The log is at `%AppData%\ShellRevive\shellrevive.log` (**Advanced → Open log folder**).
- If the Win key or Start button stops opening the menu, right-click the tray icon and choose **Exit ShellRevive**: Windows' own Start comes back at once.
- To uninstall, go to **Settings → Apps → Installed apps → ShellRevive → Uninstall**.

## Building

The GitHub Actions workflow in `.github/workflows/build.yml` builds the installer on every push to `main`. To build locally on Windows (needs the .NET 8 SDK and Inno Setup 6):

```powershell
dotnet publish src/ShellRevive/ShellRevive.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out/publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\ShellRevive.iss
```
