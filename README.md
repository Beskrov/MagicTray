<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — Lightweight Windows Tray Utility for HONOR, HUAWEI & Windows Laptops

[Русский](README.ru.md) | [中文](README.zh.md)

[![Latest release](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=download)](https://github.com/Beskrov/MagicTray/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-blue)](#requirements)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

**MagicTray** is a lightweight portable Windows tray utility for **HONOR MagicBook**, **HUAWEI MateBook**, and standard **Windows 10/11 laptops**. It uses direct ACPI-WMI, battery IOCTLs, Goodix HID touchpads, Windows `powrprof.dll`, Intel `ControlLib`, NVIDIA `NVAPI`/`NVML`, and `D3DKMT` — with ~25–35 MB RAM, zero tracking or ads, and strict `D3cold` dGPU sleep safety.

## Interface: Left-Click Control Deck & Right-Click Tray Menu

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>Left-click: 6-Tab Control Deck</strong><br>
      <sub>Profiles, BIOS modes, RTX dGPU, battery limits, display &amp; tools.</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray Control Deck" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>Right-click: Customizable Tray Menu</strong><br>
      <sub>Pin essentials, move extras, or switch to zero-background manual mode.</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray Native Tray Menu" width="260">
    </td>
  </tr>
</table>

<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray Tray Menu Constructor" width="760"></p>

<details>
<summary>More screenshots: GPU Overclock &amp; Turbo Boost, Hotkeys &amp; RU↔EN Text Switcher, HONOR Drivers &amp; BIOS</summary>
<br>
<table>
  <tr>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/deck_gpu.png" alt="GPU &amp; CPU Tab" width="400"></td>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/deck_hotkeys.png" alt="Hotkeys Tab" width="400"></td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top"><img src="Assets/Screenshots/drivers_bios.png" alt="HONOR Drivers &amp; BIOS" width="760"></td>
  </tr>
</table>
</details>

## Key Capabilities

| Area | Highlights |
| :--- | :--- |
| **Power & Cooling** | BIOS modes (Silent / Balanced / Performance / `HUNTER`), custom fan curve & dust clean, per-core CPU Turbo Boost (`PROCFREQMAX` / `PERFEPP`), 5 session profiles, **Auto-Scenarios 2.0** (schedule, AC/Battery/display triggers, launcher exclusion, Alt+Tab hold), and **Auto Battery Saver**. |
| **GPU & Sensors** | Direct dGPU toggle (with external-monitor guard & reboot persistence), **NVAPI** OC/underclock + **NVML** core clock cap (`900–2700 MHz`), thermal OC auto-reset, passive `D3cold` PnP fault diagnostics, and Admin-free AMD/Intel **iGPU** sensors (`IntegratedGpuMonitor`). |
| **Display & Color** | Refresh rate toggle, auto-refresh (Intel `ControlLib` / Windows DRR), built-in `.icc`/`.icm` presets + `InstallColorProfileW` persistence, Eye Care / eBook, Shadow Boost, external `DDC/CI` brightness, and blackout curtain. |
| **Input & Camera** | Goodix Force Pad haptics/edges, **F7** mic & **F8** camera privacy (`multipinmft`/`honorcamera` soft mute + Windows Privacy fallback), microphone cycling, Windows 11 screen region recording (`Win+Shift+R`), **Copilot** key remapping, customizable `Fn+F10–F12`, curated **Win32 hotkeys**, and hotkey-only `RU ↔ EN` layout/case fixer. |
| **Tools & Constructors** | **Live Mini-Monitor** (per-pixel alpha, ETW `FPS / 1% Low`, SSD °C/%, game overlay), passive **SSD health** (`TBW`/hours/°C), **Power & Noise 2.0** + Telemetry Hygiene + Quick Health Check, **Circle to Search 2.0** (offline OCR with on-image text selection), cleaning mode, Clipboard History, **Tray & Deck Constructors**, and **Disable all background activity** mode in *Tools*. |
| **Safety & Styling** | Atomic `.bak` config storage, `Shift`-held Safe Startup, **8** UI style presets, **2** curated dynamic tray icons, **Compact Tray Menu** (with 5 focused default header icons, hover side submenus, and quick profile strip on middle-click), and event-driven **Window Layout Protection** (*Experimental*). |

## Requirements & Quick Start
1. **Windows 10 / 11 (x64)** — HONOR/HUAWEI laptops get full ACPI-WMI BIOS control (neither *HONOR PC Manager* nor *HONOR OSD* is required; auto-yields when present). Universal display, battery, hotkey, OCR, clipboard, and monitoring tools work on any Windows laptop.
2. Download `MagicTray.exe` (self-contained) or `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) from [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) and verify `SHA256SUMS.txt`.
3. Launch from a permanent folder (supports `--portable` or `MagicTray.portable`; default per-user configs live in `%LOCALAPPDATA%\MagicTray`). First privileged hardware toggle can register a single Scheduled Task to avoid repeated UAC prompts.

```powershell
# Run tests or build portable single-file executable
dotnet test MagicTray.sln -c Release
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## Privacy, SmartScreen & License
- **Zero tracking or ads:** network requests occur only on manual Driver checks or gentle GitHub Releases update checks (`SHA-256` verified). Built cleanly with Defender-safe Win32 APIs (CI scanned + SLSA provenance).
- **SmartScreen notice:** Until open-source code signing is obtained — **your ★ Stars on GitHub help qualify for a free SignPath Foundation certificate to remove the SmartScreen warning!** — click **More info → Run anyway** after verifying `SHA256SUMS.txt`. See [SECURITY.md](SECURITY.md) & [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md).
- Inspired by [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(deep architectural rework with an independent Control Deck, diagnostics, GPU/iGPU tooling, and multi-platform utilities)*.
- Licensed under [GPL-3.0](LICENSE). Independent open-source project, not affiliated with HONOR.

## Support the Project
- **★ Star on GitHub** — helps qualify for a free SignPath open-source code signing certificate
- **CloudTips (RU):** [https://pay.cloudtips.ru/p/09ab6461](https://pay.cloudtips.ru/p/09ab6461)
- **Telegram Tribute:** [https://t.me/tribute/app?startapp=dViY](https://t.me/tribute/app?startapp=dViY)
- **Tribute Web (browser):** [https://web.tribute.tg/d/ViY](https://web.tribute.tg/d/ViY)

## Contacts & Feedback
- **Telegram:** [@beskrov](https://t.me/beskrov)
- **Email:** [frozencorehc24@gmail.com](mailto:frozencorehc24@gmail.com)
