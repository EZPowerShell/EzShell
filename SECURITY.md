# Security policy

## Supported versions

Only the newest release gets security fixes. Before reporting, check that the problem still happens on the newest build from the [Releases](https://github.com/EZPowerShell/EzShell/releases) page.

## Reporting a vulnerability

**Please don't open a public issue for a security problem.**

Report it privately: go to the repository's **Security** tab and choose **Report a vulnerability** ([direct link](https://github.com/EZPowerShell/EzShell/security/advisories/new)). Only the maintainers can see the report.

Include:

- the EzShell version (EzShell settings → **About**) and your Windows version and build,
- what an attacker can do, and what they need first (for example: "any program running as the same user"),
- steps to reproduce, and a proof of concept if you have one.

What to expect: a reply within 7 days, and a fix or a decision within 30 days for confirmed problems. EzShell is maintained by volunteers, so there is no bug bounty. You'll be credited in the release notes unless you ask not to be.

## What EzShell does on your PC

This is what a reviewer or a security product will see. All of it is by design.

| Behaviour | Detail |
|---|---|
| Runs as you | Never asks for admin rights. The installer is per-user (`%LocalAppData%\Programs\EzShell`). |
| Network access: updates only | EzShell asks `api.github.com` for its own releases at startup and once a day (**About → Check for updates automatically** turns this off), and downloads an installer only when you choose **Install**. The installer must match the release's `SHA256SUMS.txt` before it runs silently as you. No telemetry. An optional GitHub token for a private repository is stored DPAPI-encrypted in `%AppData%\EzShell\update-token.bin`, is sent only to `api.github.com`, and is never exported. Downloads go to `%LocalAppData%\EzShell\Updates`. |
| No code injection | EzShell doesn't inject into or patch Explorer or any other process. |
| Global keyboard and mouse hooks | Low-level hooks (`WH_KEYBOARD_LL`, `WH_MOUSE_LL`) watch for the Win key, clicks on the Start button, and the wheel and middle button over the taskbar. Key presses aren't recorded or logged. |
| Sends key presses | Replays Win key shortcuts it held back, and sends volume keys. |
| Registry | Writes only under `HKEY_CURRENT_USER`, including the per-user `Run` key for start at sign-in. It changes Windows settings only when you flip a switch, never at startup. Every original value is saved first and restored by **Restore all Windows defaults** or uninstalling. |
| Restarts Explorer | Some Explorer switches only take effect after Explorer restarts. EzShell ends and restarts `explorer.exe` when you apply them. |
| Power and launch actions | Shut down, restart, sleep, sign out and lock from the Start menu, and **Run as administrator** (Windows shows its normal prompt). |
| Local files | Settings, the registry backup and a log in `%AppData%\EzShell`. The log records your Windows version and what EzShell did; it is never sent anywhere. |

**Respond to automated input** (off by default) lets other programs' simulated key presses and clicks open the menu. Leave it off unless you need it for automation or remote-control tools.

## In scope

- Anything that lets another program or user gain rights it didn't have through EzShell (for example, getting code to run elevated, or as another user).
- EzShell writing outside `HKEY_CURRENT_USER` or outside its own folders.
- Settings, backup or log files that can be abused to make EzShell run or change something unexpected.
- Problems in the installer, the build workflow or the release files (for example, a way to tamper with a published download).

## Out of scope

- Attacks that already need to run code as the same user with no extra gain. Such a program can already do everything EzShell can.
- SmartScreen or antivirus warnings on unsigned builds. Report false positives to the antivirus vendor; mention it in an issue if it blocks installing.
- Bugs with no security impact. Use a normal [issue](https://github.com/EZPowerShell/EzShell/issues/new/choose).

## Checking a download

Each release lists a `SHA256SUMS.txt` file and has a build provenance attestation, which proves the files were built by this repository's GitHub Actions workflow from a specific commit.

```powershell
# Compare with the line in SHA256SUMS.txt
Get-FileHash .\EzShell-Setup-<version>.exe -Algorithm SHA256

# Verify the attestation (needs the GitHub CLI)
gh attestation verify .\EzShell-Setup-<version>.exe --repo EZPowerShell/EzShell
```

Only download EzShell from this repository's Releases page.
