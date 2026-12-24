## What this changes

<!-- One or two sentences for users. The pull request title becomes the release note. -->

Fixes #

## How it was tested

- Windows version and build:
- Logic tests (`dotnet run --project tests/EzShell.Tests`) pass:
- TESTING.md sections checked:

## Checklist

- [ ] One change only, branched from `main`
- [ ] No admin rights, no writes outside `HKEY_CURRENT_USER`, no network access, no injection into other processes
- [ ] New registry changes are recorded through `RegistryBackup` and undone by **Restore all Windows defaults**
- [ ] New features have an off switch, a row in the README and checks in TESTING.md
- [ ] No new NuGet packages (or discussed in an issue first)
- [ ] This is my own work and I can license it under the MIT License
