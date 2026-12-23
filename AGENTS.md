# Instructions for coding agents

EzShell is a Windows 11 tray app (C#, .NET 10, WPF, plus WinForms for the tray icon). It adds a classic Start menu and a few extras without injecting into Explorer. One project: `src/EzShell`. Installer: `installer/EzShell.iss` (Inno Setup).

## Build and check

- You need the .NET 10 SDK. `dotnet build src/EzShell` compiles on Windows, Linux and macOS.
- Running it needs Windows 11: `dotnet run --project src/EzShell`. Exit any installed copy first (tray icon → Exit EzShell); only one instance runs.
- `dotnet run --project tests/EzShell.Tests` runs the logic tests on any system. Add a test when you fix a bug they could have caught. No test framework: `Program.cs` finds methods marked `[Test]`.
- If you aren't on Windows, you can't run the app. Say so in the pull request; CI (`.github/workflows/build.yml`) builds every pull request and uses the result on a Windows desktop with `tests/windows.ps1`. Don't run that script on a PC someone uses.
- The rest is checked by hand, against [TESTING.md](TESTING.md). List the sections you checked, or say you couldn't run it.
- Nullable is enabled. Fix warnings; don't suppress them.

## Layout

| Path | What's there |
|---|---|
| `App.xaml.cs` | Entry point, single instance, tray icon, command-line switches (`--settings`, `--exit`, `--restore`). |
| `Core/AppSettings.cs` | All settings, saved as JSON in `%AppData%\EzShell\settings.json`. `Normalize()` repairs bad or old files. |
| `Core/L.cs`, `Languages/` | Translations. The English text is the key: `L.T("text")`, or `L.F("text {0}", value)`. `L.Apply` translates the plain texts in `SettingsWindow.xaml`; inside a template use `{core:T 'text'}`. |
| `Core/SafeFile.cs` | Reads and writes files that another program may have locked. |
| `Core/SettingsImport.cs` | Checks imported settings files. |
| `Core/Updater.cs` | The only network code (GitHub releases). |
| `Settings/` | Settings window. `SettingsWindow.xaml` holds every page and `SettingRow` (title, description, control). Changes save automatically after a short debounce. |
| `StartMenu/` | The classic Start menu window (built in code, not XAML), app index, icons, and the low-level keyboard/mouse hooks. |
| `Tweaks/TweakEngine.cs` | The few Windows registry values EzShell changes (Explorer page). Each is a `Tweak` with `Ops` and `Capture`. |
| `Tweaks/TaskbarAutoHide.cs` | Switches Windows' auto-hide option while a window is maximized: the only Windows value changed without a click. |
| `Tweaks/RegistryBackup.cs` | Records the original value before the first change, so it can be restored. |
| `/tests` | `EzShell.Tests` (logic) and `windows.ps1` (installs and uses EzShell on a throwaway Windows machine). |
| `/branding` | The logo. Change `make_icons.py` and run it; it writes the SVG, the PNG and `Assets/EzShell.ico`. |

## Adding or changing a setting

1. Add the property with its default in `Core/AppSettings.cs`. Clamp or repair it in `Normalize()` if a bad value could break something.
2. Add a `SettingRow` on the right page of `Settings/SettingsWindow.xaml`, bound to the property. Search finds rows by title and description automatically.
3. Read the setting where the feature runs. Features re-apply on `AppSettings.Saved`.
4. If it changes a Windows value, add a `Tweak` in `TweakEngine`, which backs up the original value for you. Its setting is `bool?`: `null` means "leave Windows alone". Write only when the user flips the switch, never at startup.
5. Add it to `DiagnosticInfo()` in `SettingsWindow.xaml.cs`, a row or note in `README.md`, and checks in `TESTING.md`.

Settings text is for non-technical users: short, plain sentences, saying what the user sees. Put every text users see through `L.T` or `L.F` (log lines stay English), and update `Languages/*.json` when you add or change one ([how](src/EzShell/Languages/README.md)). Don't build sentences from parts.

## Rules that block a merge

From [CONTRIBUTING.md](CONTRIBUTING.md#rules-for-code); read it for the full list.

- No code injection or hooking inside Explorer or any other process.
- No admin rights. Registry writes go under `HKEY_CURRENT_USER` only, through `RegistryBackup`.
- Every feature has an off switch, and off leaves that part of Windows alone.
- Don't add a setting Windows Settings already has; link to the Windows page.
- No network access outside `Core/Updater.cs`. No telemetry.
- No timers or polling while idle unless the feature is on and needs it.
- No new NuGet packages without an issue agreeing to it first.

## Pull requests

One change per pull request, branched from `main`. They are squash-merged, so the title becomes the release note: write it for users, for example "Start menu: fix search caret offset". Fill in [the pull request template](.github/PULL_REQUEST_TEMPLATE.md) and link the issue (`Fixes #123`).
