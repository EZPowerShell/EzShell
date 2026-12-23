# Contributing to EzShell

Thanks for helping. Bug reports, test results, and code are all welcome.

By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md). Contributions are licensed under the [MIT License](LICENSE), the same as the project.

## Ways to help

- **Test it.** Work through [TESTING.md](TESTING.md) on your PC and report what fails. This is the most useful thing right now.
- **Report a bug.** Use the [bug report form](https://github.com/EZPowerShell/EzShell/issues/new/choose). Paste the text from **About → Copy diagnostic info**, and attach `%AppData%\EzShell\ezshell.log` if you can.
- **Check a translation.** The German, Spanish and French texts were written by an AI model. If you speak one of them, [read how to correct it](src/EzShell/Languages/README.md) or add another language.
- **Suggest a feature.** Use the feature request form. Read [What EzShell won't do](#what-ezshell-wont-do) first.
- **Report a security problem.** Privately, as described in [SECURITY.md](SECURITY.md). Never in a public issue.

## Building

You need 64-bit Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and [Inno Setup 6](https://jrsoftware.org/isinfo.php) if you want to build the installer.

```powershell
# Build and run
dotnet run --project src/EzShell

# Build the app folder and the installer, as CI does
dotnet publish src/EzShell/EzShell.csproj -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true -o out/publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer\EzShell.iss
```

Exit the installed copy first (tray icon → **Exit EzShell**): only one copy runs at a time.

## Tests

```powershell
# Logic: versions, settings, search, registry backup. Takes seconds, runs on any system, changes nothing on your PC.
dotnet run --project tests/EzShell.Tests
```

`tests/windows.ps1` installs EzShell, uses it with real key presses, updates and uninstalls it. GitHub runs it for every pull request. To repeat only some of its checks, run the **Build** workflow by hand with a part of their names. Don't run it on a PC you use: it removes EzShell and its settings.

## Making a change

1. For anything larger than a small fix, open an issue first so the approach can be agreed before you write code.
2. Fork the repository and create a branch from `main`.
3. Keep the pull request to one change. Describe what it does and how you tested it, including your Windows build.
4. Run the logic tests, and add one if you fix a bug they could have caught. Check the parts of [TESTING.md](TESTING.md) your change touches. If you add a feature or setting, add its checks to TESTING.md and its row to the README.
5. Open the pull request. The build, test, CodeQL and dependency checks must pass, and a maintainer must approve it.

Pull requests are squash-merged, so the pull request title becomes the commit message and the release note. Write it as a short description of the change for users, for example "Start menu: fix search caret offset".

## Rules for code

These keep EzShell safe to install and easy to remove. A pull request that breaks one won't be merged.

- **No injection.** Don't inject into, patch or hook inside Explorer or any other process.
- **No admin rights.** EzShell runs as the user. Registry writes go under `HKEY_CURRENT_USER` only.
- **Everything is undoable.** Record the original value through `RegistryBackup` before changing it, so **Restore all Windows defaults** and uninstalling put it back.
- **Every feature has an off switch**, and off means EzShell leaves that part of Windows alone.
- **Don't duplicate Windows.** If Windows Settings already has a switch for it, link to that page instead of adding a setting.
- **Never change a Windows setting at startup or in the background;** only when the user changes that switch. There are two exceptions: EzShell repairs its own start-at-sign-in entry, and **Hide the taskbar while a window is maximized** (off by default) switches Windows' auto-hide option while it's on. Anything like the second one needs an issue first, and must put the original value back even after a crash.
- **No network access** apart from the updater (`Core/Updater.cs`), which only talks to GitHub releases. No telemetry.
- **Stay lightweight.** No timers or polling while idle unless the feature is on and needs it.
- **No new dependencies without discussion.** EzShell uses only the .NET runtime. Open an issue before adding a NuGet package.
- **Only your own work.** Don't submit code copied or decompiled from Windows, StartAllBack, Start11 or any other closed-source product, or assets you don't have the right to share.

Style: follow the surrounding code. Nullable is enabled; fix warnings rather than suppress them. Write comments that explain why, not what.

## What EzShell won't do

Features that need code running inside Explorer (taskbar labels and icon sizes, the Windows 7 tray, restyled Explorer command bar) are out of scope. See the README.

## Releases

Maintainers: see [RELEASING.md](RELEASING.md).
