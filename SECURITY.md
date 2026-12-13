# Security Policy

## Supported Versions

| Version | Supported |
| ------- | --------- |
| `1.5.x` | Yes       |

## Reporting a Vulnerability
Please report suspected security vulnerabilities or binary-integrity concerns **privately** rather than opening a public issue:
- Open a private report via [GitHub Security Advisories](https://github.com/Beskrov/MagicTray/security/advisories/new).

Please include:
- MagicTray version and Windows version (`Windows 10/11 x64`)
- Steps to reproduce or minimal proof of concept
- Any relevant log excerpt from `%LOCALAPPDATA%\MagicTray\MagicTray.log`

## Binary Verification & Code Signing
- Official release binaries (`MagicTray.exe` and `MagicTray-lite-net10.exe`) are built publicly from source by [GitHub Actions](.github/workflows/build.yml) and published alongside `SHA256SUMS.txt`.
- You can verify downloaded files in PowerShell before running them:
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
- See [`docs/CODE_SIGNING_POLICY.md`](docs/CODE_SIGNING_POLICY.md) for details on binary provenance, Windows Defender SmartScreen, and our application to the **SignPath Foundation** open-source code signing program.
