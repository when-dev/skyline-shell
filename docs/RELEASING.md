# Releasing Skyline Shell

## One-time setup

- **Signing key.** Updates are accepted only if `latest.json` is signed with the release key. Its public half is
  embedded in the app (`Services/UpdateVerifier.cs`). The private half is a file outside the repository, by default
  `%USERPROFILE%\.skyline-shell\update-signing.key`. Keep a backup somewhere safe (a password manager or an encrypted
  drive): without it, installed copies can never be updated automatically again. Never commit it.
  A new key pair: `dotnet run --project tools/UpdateSigner -- keygen <file>`, then put the printed public key into
  `UpdateVerifier.PublicKey` (old installed versions will then reject manifests signed with the new key).
- **GitHub Pages.** Repository Settings → Pages → Source: **GitHub Actions**. The `pages` workflow publishes `site/`
  (with `CHANGELOG.md` and `latest.json`) to https://when-dev.github.io/skyline-shell/.
- **Tools.** .NET 8 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

## Each release

1. Move the `## [Unreleased]` entries in `CHANGELOG.md` to a new `## [x.y.z]` section and commit.
2. Write the release notes as JSON: `{ "en": "...", "ru": "...", "uk": "..." }`.
3. Run `.\tools\release.ps1 -Version x.y.z -NotesFile notes.json` (add `-Mandatory` or `-MinimumVersion a.b.c` when
   older versions must update). It bumps the version, builds the installer, computes its SHA-256 and size, writes and
   signs `site/latest.json`, checks the signature against the key embedded in the app, and writes the release notes.
   It does not commit, tag, push or upload.
4. Follow the steps it prints: commit, tag `vx.y.z`, push, create the GitHub Release `vx.y.z` with the installer attached.
   The installer URL in `latest.json` points at that Release asset, so upload it before pushing `latest.json` live.

## What the app does with it

- Checks `https://when-dev.github.io/skyline-shell/latest.json` about a minute after start and then every 24 hours
  (never when Updates is Off), with a 10-second timeout, HTTPS only, no cookies. Failures are silent.
- Accepts the manifest only with a valid Ed25519 signature from the embedded key, and only a version newer than the
  running one (replayed older manifests are ignored).
- Automatic: downloads the installer, checks its size and SHA-256 against the signed manifest, runs it with
  `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS` and restarts. Ask me (default): shows
  the release notes and asks first. A portable copy, or one running as administrator, only opens the release page.
- If the new version fails to start twice, the third start restores the classic Windows look and points to the
  previous installer (kept in `%LOCALAPPDATA%\SkylineShell\Updates`).
