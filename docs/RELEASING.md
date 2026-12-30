# Releasing Hotline

How Hotline versions, builds, signs, and ships: every code push to `main` publishes a GitHub prerelease, the owner
promotes one to stable, and Store updates go to Partner Center by hand.

## Packaging

Windows lists only packaged apps in the Copilot key picker, so Hotline ships as a signed MSIX: an `x64` and `ARM64`
`.msixbundle`. Package versions (`MAJOR.MINOR.PATCH.0`) must strictly increase on every release.

## Versions, CI, and GitHub releases

- **CI** (`.github/workflows/ci.yml`) builds and runs the unit tests on every pull request and push to `main`. A change
  to only docs, Store text, or the Store-media scripts skips the Windows jobs; a skipped job counts as passed.
  `bash scripts/ci-local.sh` runs the same steps on your PC.
- **Release** (`.github/workflows/release.yml`) publishes a GitHub prerelease `v<major.minor>.<patch>` on every push to
  `main` that changes code. A push that changes only docs, Store text, the Store-media scripts, or files under
  `.github/` publishes nothing (`paths-ignore`):
  - `major.minor` comes from `version.txt`; `scripts/next-version.sh` picks the next patch from the existing tags.
  - Pushing a `vX.Y.Z` tag, or **Actions › Release › Run workflow** with a version, publishes that exact version.
  - Assets: `Hotline_<version>.0_*.msixbundle`, `Hotline.cer`, and `Hotline.appinstaller` (`scripts/make-appinstaller.sh`).
  - Updates keep `%USERPROFILE%\.hotline` and the Copilot key choice.
- **Promote** (`.github/workflows/promote.yml`): to make a prerelease stable, install it, run the
  [hand checks](TESTING.md#hand-checks), then run **Actions › Promote › Run workflow** with its tag (for example
  `v1.0.0`). It marks the release stable and latest without rebuilding.
  - `Hotline.appinstaller` checks `releases/latest/download/Hotline.appinstaller` once a day; GitHub excludes
    prereleases, so only a promotion moves stable installs forward.
  - Windows turns off `ms-appinstaller:` web links by default: link directly to the `.appinstaller` file.
- **winget:** the Microsoft Store `msstore` source serves Hotline (`winget install 9PMW5CR6G3BC`, `winget upgrade`).
  `.github/workflows/winget.yml` stays off: `winget-pkgs` rejects self-signed packages.

## Signing

`release.yml` uses the first signing method that is set up. With neither, publishing fails; a throwaway certificate is
allowed only for **Run workflow** with **publish** off.

1. **Azure Artifact Signing** (not set up): for individuals in the US or Canada (Entra Verified ID) or organizations.
   - Register `Microsoft.CodeSigning`, create a Basic *Artifact Signing* account, complete identity validation, and
     create a *Public Trust* certificate profile.
   - Create an Entra app with OIDC federated credentials (the `main` branch and `v*` tags) and give it the *Artifact
     Signing Certificate Profile Signer* role.
   - Set the repository variables `ARTIFACT_SIGNING_ENDPOINT`, `ARTIFACT_SIGNING_ACCOUNT`, `ARTIFACT_SIGNING_PROFILE`,
     `HOTLINE_PUBLISHER` (the exact certificate subject), `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, and
     `AZURE_SUBSCRIPTION_ID`.
   - Check signed bundles with `Get-AuthenticodeSignature Hotline_*.msixbundle`. This path signs only the bundle; see
     [HANDOFF › Deferred](HANDOFF.md#deferred) before turning it on.
2. **Self-signed `.pfx`** (current): repository secrets `HOTLINE_SIGNING_PFX_BASE64` and `HOTLINE_SIGNING_PFX_PASSWORD`,
   subject `CN=pmarc14 Hotline Dev` (the manifest `Publisher`), valid until 2036-10-12. The bundle and both inner packages
   carry the certificate with a timestamp, and its thumbprint matches the release's `Hotline.cer`. Users trust
   `Hotline.cer` once; a new certificate means trusting the new `Hotline.cer`.

A local `scripts/install.sh` build signs with the PC's dev certificate (same subject, different thumbprint), so a PC that
has only run local builds must trust `Hotline.cer` before a release installs.

**Identity change:** a new `Publisher` is a new package identity, so the first build under it installs beside the old one.
Uninstall the old build first (`.hotline` files stay) and select Hotline again in Windows' Copilot key settings.

## Microsoft Store (manual submission)

Store builds come from GitHub Actions and go to Partner Center by hand (Store ID `9PMW5CR6G3BC`), only when the owner
asks ([HANDOFF › Rules](HANDOFF.md#rules)).

1. **Update the listing text:** for a new version, add its What's new to `store/listings/<tag>.md` in every language.
   Then run `python scripts/check-store-listings.py`: it checks every language against Partner Center's limits (lengths,
   20 features, 4 captions, 7 search terms of at most 21 words) and prints `ok` for each file.
2. **Build the bundle:** run **Actions › Store › Run workflow** (`.github/workflows/store.yml`) with the three-part version
   of an existing release tag (for example `1.0.0` packages `v1.0.0` as Store package `1.0.0.0`; the run fails if the tag
   is missing) and **Submit** off. Download the `hotline-store-<version>.0` artifact
   (`HotlineAI_<version>.0_Store.msixbundle`). The local equivalent (unsigned; the Store signs it):

   ```bash
   scripts/build-msix.sh --store --arch all --version 1.0.0.0 \
     --identity-name "<Package/Identity/Name>" --publisher "<Package/Identity/Publisher>" \
     --publisher-display-name "<Package/Properties/PublisherDisplayName>" --display-name "Hotline AI"
   ```

3. **Optional localized Store images:** install the build (`scripts/install.sh`), run `scripts/make-store-panels.sh`, then
   `scripts/make-store-localized.sh` (output in `artifacts/store/<lang>/`). Both open the panel: ask the owner first.
4. **Submit in Partner Center:** follow [store/listing.md](../store/listing.md) › Submission guide to upload the
   `.msixbundle`, update the listing text for every language, and submit. Uploaded pictures and the trailer stay.
