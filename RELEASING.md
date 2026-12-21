# Releasing EzShell

For maintainers. Everything is built by [`.github/workflows/build.yml`](.github/workflows/build.yml); nothing is built or uploaded by hand.

## Channels

| Channel | How it's made | Version | Where it appears |
|---|---|---|---|
| Latest build | Every push to `main` | `0.1.<run number>` | The **latest** pre-release, replaced each time |
| Preview | Tag `vX.Y.Z-beta.N` (or `-rc.N`) | `X.Y.Z-beta.N` | A pre-release |
| Stable | Tag `vX.Y.Z` | `X.Y.Z` | A normal release, shown as **Latest** |

Each build records its channel (`-p:EzShellChannel=latest|preview|stable`). The in-app updater offers releases from the same channel unless the user picks another in **About → Which versions to get**. It needs the release's `EzShell-Setup-<version>.exe` and `SHA256SUMS.txt`, so don't rename or remove either. While the repository is private, the updater only works for people who add a read-only GitHub token in **About → GitHub token**.

Versions follow [Semantic Versioning](https://semver.org). While EzShell is `0.x`: raise the minor number for new features or changed behaviour, and the patch number for fixes only.

## Making a release

1. Check `main` is green and the newest **latest** build passes the sections of [TESTING.md](TESTING.md) affected since the last release. For a stable release, run the whole checklist.
2. Tag the commit and push the tag:

   ```powershell
   git switch main
   git pull
   git tag -a v0.2.0 -m "EzShell 0.2.0"
   git push origin v0.2.0
   ```

3. The workflow checks the tag, builds, and creates a **draft** release with the installer, the portable zip, `SHA256SUMS.txt` and a build provenance attestation.
4. Open the draft on the Releases page. Edit the generated notes: put what users will notice first, and list known problems. Then choose **Publish release**.

Release notes are generated from merged pull request titles, grouped by label as set in [`.github/release.yml`](.github/release.yml). Label pull requests before tagging.

## If a release is bad

Don't delete or replace a published release: people may already have verified its checksums. Mark it as a pre-release so it's no longer **Latest**, add a warning at the top of its notes, and publish a fixed patch release.

Tags are protected and can't be moved or deleted. A wrong tag that never produced a published release can be removed by an admin after deleting its draft.

## Security fixes

Fix in a private fork from the security advisory (**Security → Advisories → the advisory → Start a temporary private fork**), merge, tag a patch release, then publish the advisory. See [SECURITY.md](SECURITY.md).

## Code signing

Builds aren't signed yet, so SmartScreen warns on install. The build is ready for **[SignPath Foundation](https://signpath.org)**, which signs open-source projects for free. It needs an OSI licence, builds on GitHub-hosted runners, two-factor sign-in for maintainers, a manual approval per release, and a "Code signing policy" section in the README.

To turn it on:

1. Apply at [signpath.org](https://signpath.org) once EzShell has a public release.
2. In SignPath, create the project `EzShell` with this repository as its source, the signing policy `release-signing`, and two artifact configurations:
   - `app`: a zip with `EzShell.exe` and `EzShell.dll`, both Authenticode-signed.
   - `installer`: a zip with `EzShell-Setup-*.exe`, Authenticode-signed.
3. In this repository, add the variable `SIGNPATH_ORGANIZATION_ID` and the secret `SIGNPATH_API_TOKEN`.
4. Add the "Code signing policy" section to the README and remove its SmartScreen note.

From then on, every version tag is signed: the program first, then the installer that contains it. The build waits up to an hour for each approval on SignPath and fails if a file comes back unsigned. Without the variable, the signing steps are skipped. Builds of `main` are never signed.

The alternative is **Azure Artifact Signing** (was Trusted Signing): paid monthly, and individuals must be in the US or Canada.

## winget

Not set up yet. The first version must be submitted by hand to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) (`wingetcreate new`) after the first stable release; later versions can be submitted by a workflow step running `wingetcreate update` when a release is published.
