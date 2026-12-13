# Code Signing Policy

> **Status:** Official releases are currently **unsigned** and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. MagicTray plans to reapply for open-source code signing (such as **SignPath Foundation**) once community visibility criteria are met. Upon acceptance, signed releases will carry the required attribution notice (e.g., *"Free code signing provided by SignPath.io, certificate by SignPath Foundation."*).

This document describes how official **MagicTray** binaries are built, verified, and intended to be signed.

## Why Signing Matters
Windows Defender SmartScreen displays an *"Unknown publisher"* warning for newly published unsigned executables until a binary accumulates sufficient download reputation or is signed by a trusted certificate authority. Code signing establishes publisher identity (for SignPath Foundation participants, **SignPath Foundation**) and guarantees that downloaded files have not been modified since leaving the public CI pipeline.

## Scope & Covered Artifacts
- **Target artifacts (once accepted into an open-source signing program):**
  - `MagicTray.exe` — self-contained single-file x64 release executable.
  - `MagicTray-lite-net10.exe` — lightweight `.NET 10` framework-dependent single-file executable.
- **Excluded / current artifacts:** All releases published prior to signing enrollment are unsigned and verified via public GitHub Actions provenance and `SHA256SUMS.txt`.

## Build & Signing Architecture
1. **Public CI-only Release Builds:** Official release binaries are built exclusively by automated **GitHub Actions** ([`.github/workflows/build.yml`](.github/workflows/build.yml)) from the public repository [`Beskrov/MagicTray`](https://github.com/Beskrov/MagicTray) (`main` branch and `v*` release tags). Locally compiled developer builds are never uploaded as official GitHub Release assets.
2. **Automated Test Gate:** Every CI build runs the full automated test suite (`dotnet test MagicTray.sln -c Release`) before packaging release artifacts.
3. **Key Custody & Approval (SignPath Target Flow):** Signing keys will reside strictly inside SignPath's Hardware Security Module (HSM) and will never be accessible to maintainers or CI runners. Each signing request will require manual maintainer approval with multi-factor authentication (2FA/MFA) enabled on both GitHub and SignPath.

## Team Roles
- **Maintainer / Committer / Approver:** [`Beskrov`](https://github.com/Beskrov) (GitHub 2FA enabled).

## How Users Can Verify Downloads
1. **Digital Signature (for future signed releases):** Right-click the downloaded `.exe` → **Properties** → **Digital Signatures**, and verify the signer is **SignPath Foundation**.
2. **SHA-256 Checksum (for all releases):** Download `SHA256SUMS.txt` from the [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) page and verify in PowerShell:
   ```powershell
   Get-FileHash .\MagicTray.exe -Algorithm SHA256
   ```
   Compare the hash against `SHA256SUMS.txt` and inspect the corresponding [GitHub Actions build log](https://github.com/Beskrov/MagicTray/actions).

## Security Reporting
If you suspect a binary does not match the public source code or want to report a security issue, please follow [`SECURITY.md`](SECURITY.md).
