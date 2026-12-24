# Releasing EzShell

For maintainers. Everything is built by [`.github/workflows/build.yml`](.github/workflows/build.yml); nothing is built or uploaded by hand.

## Channels

| Channel | How it's made | Version | Where it appears |
|---|---|---|---|
| Latest build | Every push to `main` | `<next>-dev.<run number>` | The **latest** pre-release, replaced each time by a newer one |
| Preview | Tag `vX.Y.Z-beta.N` (or `-rc.N`) | `X.Y.Z-beta.N` | A pre-release |
| Stable | Tag `vX.Y.Z` | `X.Y.Z` | A normal release, shown as **Latest** |

`<next>` is the highest `vX.Y.Z` tag with its last part raised by one, or `0.2.0` before the first one, so there is no version number to edit. Builds of pull requests are `<next>-ci.pr<number>.<run number>` and are never published: the workflow run stores them only until its checks are done. In the version order they come below the builds of `main`, and those come below the release itself. Copies people build themselves say `0.0.0-local`.

Each build records its channel (`-p:EzShellChannel=latest|preview|stable`). The in-app updater offers releases from the same channel unless the user picks another in **About → Which versions to get**:

- On **Automatic**, a build of `main` moves to the first stable release with a higher version, and gets newer builds of `main` until then. A build made after the tag `v0.2.0` is `0.2.1-dev.N`: it already has everything in `0.2.0`, so it moves at `0.2.1`. To stay on builds of `main`, choose **Every new build**.
- An older version is only offered to someone who picked a channel their copy isn't from, for example **Releases only** on a build of `main`. The text says it's older.

The updater needs the release's `EzShell-Setup-<version>.exe` and `SHA256SUMS.txt`, so don't rename or remove either. It reads releases without signing in, so it only works while the repository is public.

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

Don't delete or replace a published release: people may already have verified its checksums. Instead:

- **A stable release:** mark it as a pre-release, so it's no longer **Latest**.
- **A preview:** clear **Set as a pre-release**, and don't choose **Set as the latest release**.

The updater only offers releases whose mark fits their version, so from then on nobody is offered it. Add a warning at the top of its notes, and publish a fixed version with a higher number: copies that already have the bad one move on only then.

Protect the version tags with a tag ruleset for `v*` that blocks moving and deleting them (**Settings → Rules → Rulesets**; needs a public repository or a paid plan). Don't include the `latest` tag: every push to `main` replaces it. For the same reason, don't turn on immutable releases for this repository: GitHub never lets the tag of an immutable release be used again.

A wrong tag that never produced a published release can be removed by an admin after deleting its draft. Until it's gone, builds of `main` are named after it.

## Security fixes

Fix in a private fork from the security advisory (**Security → Advisories → the advisory → Start a temporary private fork**), merge, tag a patch release, then publish the advisory. See [SECURITY.md](SECURITY.md).

## Code signing

Builds aren't signed yet, so SmartScreen warns on install. The `build` job is prepared for **[SignPath Foundation](https://signpath.org)**, which signs open-source projects for free. It needs an OSI licence, builds on GitHub-hosted runners, two-factor sign-in for maintainers, a manual approval per release, and a "Code signing policy" section in the README. The signing steps have never run: try them with a `-beta` tag first.

To turn it on:

1. Apply at [signpath.org](https://signpath.org) once EzShell has a public release.
2. In SignPath, create the project `EzShell` with this repository as its source, the signing policy `release-signing`, and two artifact configurations:
   - `app`: a zip with `EzShell.exe` and `EzShell.dll`, both Authenticode-signed.
   - `installer`: a zip with `EzShell-Setup-*.exe`, Authenticode-signed.
3. In this repository, add the variable `SIGNPATH_ORGANIZATION_ID` and the secret `SIGNPATH_API_TOKEN`. Check that the commit `build.yml` uses for `signpath/github-action-submit-signing-request` is the one of its release.
4. Add the "Code signing policy" section to the README and remove its SmartScreen note.

From then on every version tag is signed: the program first, then the installer that contains it. The build waits up to an hour for each approval on SignPath and fails if a file comes back unsigned. Without the variable the signing steps are skipped. Builds of `main` are never signed.

The alternative is **Azure Artifact Signing** (was Trusted Signing): paid monthly, and individuals must be in the US or Canada.

## winget

Not set up yet. The first version must be submitted by hand to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) (`wingetcreate new`) after the first stable release; later versions can be submitted by a workflow step running `wingetcreate update` when a release is published.
