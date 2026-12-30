<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — Laptop Checkup, CPU/GPU Benchmark & Control Center for Windows

[Русский](README.ru.md) | [中文](README.zh.md)

[![Latest release](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=download)](https://github.com/Beskrov/MagicTray/releases/latest)
[![Online Leaderboard](https://img.shields.io/badge/online-leaderboard-0ea5e9)](https://beskrov.github.io/MagicTray/)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-blue)](#requirements--quick-start)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

**MagicTray** is a lightweight, single-file portable utility (~5 MB Lite, ~30 MB RAM, `0%` idle CPU, zero tracking, zero ads, no kernel drivers):
- **For any Windows 10/11 laptop:** a unified **6-Step Laptop Checkup Wizard** for buying/selling (including isolated USB drive export), an engineering-grade **CPU / GPU / Cooling Benchmark** with power efficiency (`pts/W`) and an open **[Online Laptop Leaderboard](https://beskrov.github.io/MagicTray/)**, plus Battery Passport, Display Tone, Meeting Mode, wireless peripheral batteries, and Circle to Search.
- **For HONOR MagicBook (and HUAWEI) laptops:** a complete lightweight hardware control center without bloated *HONOR PC Manager* — BIOS power modes (Silent / Balanced / Performance / `HUNTER`), safe NVIDIA dGPU toggling without waking sleeping `D3cold` GPUs, charge limits, keyboard backlight, `Fn` keys, and BIOS/driver updates.

---

## Three Flagship Pillars in `v1.7.0`

| Pillar | What It Solves |
| :--- | :--- |
| **🧪 Laptop Checkup Wizard** *(Buy / Sell)* | Inspects any Windows laptop in 3–5 minutes: battery health, cycles & indirect gauge miscalibration check; SSD `SMART` & read-speed check; RAM channels/slots & memory test; hidden risks (30-day crashes, BitLocker, Secure Boot, corporate MDM/Autopilot); 11-mode display test (dead pixels, uniformity & VSync motion tests up to 360 Hz); keyboard bounce/touchpad; speakers/mic; and live USB port check. Exports a sanitized **HTML/PNG passport** (zero serials/PII) and builds an **isolated USB flash drive copy** that opens straight into the wizard. |
| **🚀 CPU / GPU / Cooling Benchmark** | Engineering heat-soak methodology with **warm-up excluded from scores** (measures real sustained performance, not 5-second turbo bursts), cooldown phase, frequency stability, dual scoring (**Performance + Cooling `0–100`**), **efficiency (`pts/W`)**, and **cross-diagnosis** (distinguishes CPU thermal paste issues from dusty heatsinks). Built-in Run History, `%` row comparison, and 3-slot baseline. Safe user-mode telemetry for **NVIDIA, AMD, and Intel** without kernel drivers. |
| **🌐 [Online Laptop Leaderboard](https://beskrov.github.io/MagicTray/)** | Open community database of anonymized runs: **per-model medians** separated by CPU, GPU & BIOS mode, fair "Stock only" toggle, sorting by score, clocks, temperatures, watts & efficiency (`pts/W`), and transparent run conditions for comparing real laptops before buying. |

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>CPU / GPU Benchmark, Live Chart &amp; Baseline Comparison</strong><br>
      <sub>Warm-up, sustained measure, cooldown, clocks, watts &amp; pts/W.</sub><br><br>
      <img src="Assets/Screenshots/ru/wizard_benchmark.png" alt="MagicTray CPU/GPU Benchmark" width="460">
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Online Laptop Leaderboard (Medians, °C, W, pts/W)</strong><br>
      <sub>Compare real-world performance and cooling across laptop models.</sub><br><br>
      <img src="Assets/Screenshots/leaderboard.png" alt="MagicTray Online Laptop Leaderboard" width="460">
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top">
      <strong>Exportable Checkup Passport (Page 1 — Screenshot-Ready for Selling &amp; Buying)</strong><br>
      <sub>Clean anonymized HTML/PNG passport with zero serials — easy to attach as a screenshot to a sale listing or keep after a pre-purchase check.</sub><br><br>
      <img src="Assets/Screenshots/ru/report_passport_p1.png" alt="MagicTray Exportable Laptop Checkup Passport Page 1" width="760">
    </td>
  </tr>
</table>

---

## Control Deck & Compact Tray

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>Left-click: 6-Tab Control Deck</strong><br>
      <sub>Instant open (~25 ms): profiles, BIOS modes, NVIDIA dGPU, charge limits, display &amp; tools.</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray Control Deck" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>Right-click: Customizable Tray Menu</strong><br>
      <sub>Quick header icons, smart status ticker &amp; 3-zone menu constructor.</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray Tray Menu" width="260">
    </td>
  </tr>
</table>

<details>
<summary>More screenshots: Checkup Core Cards, Tray Menu Constructor, GPU OC &amp; Hotkeys, HONOR Drivers</summary>
<br>
<p align="center"><img src="Assets/Screenshots/ru/wizard_core.png" alt="MagicTray Laptop Checkup Core Diagnostics" width="760"></p>
<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray Tray Menu Constructor" width="760"></p>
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

## Full Feature Overview

| Area | Highlights |
| :--- | :--- |
| **Checkup & Benchmark** | 6-step **Laptop Checkup Wizard**, **CPU / GPU / Cooling Benchmark** (unified 4-stage Full Combo with sustained `CPU + GPU` thermal budget in watts, Run History with compare deltas, 3-slot baseline, cooling diagnosis, `pts/W` efficiency), sanitized **HTML/PNG passport**, isolated **USB portable export**, and **[Online Laptop Leaderboard](https://beskrov.github.io/MagicTray/)**. |
| **Power & Endurance** | HONOR BIOS modes (Silent / Balanced / Performance / `HUNTER`), custom fan curve & dust clean, CPU Turbo Boost limits, 5 session profiles & **App Auto-Profiles (.exe)**, **Auto Battery Saver** with automatic profile-conflict locking, **Battery Card & Passport** (screen-on time, top power apps, wear chart & 80% forecast), quiet `> 22 W` drain guard, **Wake Audit** & standby network control, `Win + L` screen-off, app-based Keep-Awake auto-hold, and slow Windows boot analysis. |
| **Graphics & Sensors** | Safe NVIDIA dGPU toggle (external-monitor guard & reboot persistence, zero `D3cold` wakeups), NVIDIA OC/underclock, core clock cap (`900–2700 MHz`) & FPS cap, **Live Mini-Monitor** (per-pixel alpha, `FPS / 1% Low`, SSD °C/%, game overlay), passive SSD health, and admin-free **Intel & AMD iGPU** sensors. |
| **Display & Color** | Refresh rate toggle & auto-refresh, **Display Tone & Auto-Tone** (color temperature slider & ambient light sensor, HDR-safe), built-in & custom `.icc`/`.icm` profiles with sleep recovery, Eye Care / eBook, Shadow Boost, external `DDC/CI` brightness, and blackout curtain. |
| **Audio, Peripherals & Privacy** | One-click **Meeting Mode** (headset, quiet profile, Do Not Disturb, mic indicator + auto-restore), Mute All Microphones, **wireless peripheral batteries** right in the tray card (Bluetooth, Logitech Bolt/Unifying/Lightspeed, USB HID Battery, Xbox gamepads — admin-free, conflict-free, no wake, `< 20%` alert), **camera/mic access history** (+ optional live alerts), native **Wi-Fi** toggle (sleep auto-off, game-safe), `F7`/`F8`, **Copilot** key remapping, `Fn + F10–F12`, global hotkeys & `RU ↔ EN` layout fixer. |
| **UX & Styling** | **3-zone Tray Menu Constructor** (Main / More / Hidden + quick header & smart ticker), **Deck Constructor**, **tray mouse wheel** (brightness, volume, or reminder timer with live countdown), **Circle to Search 2.0** (offline OCR with on-image text selection), Clipboard History, Cleaning Mode, HONOR driver/BIOS manager, **8** UI themes, **2** tray icon styles, `Shift`-held Safe Startup, and full zero-background mode. |

## Requirements & Quick Start
1. **Windows 10 / 11 (x64)** — Checkup Wizard, Benchmark, Online Leaderboard, Battery Card, display, audio, peripherals, OCR, and monitoring work on **any Windows laptop**. **HONOR** laptops additionally get direct BIOS, fan, charge-limit, and `Fn`-key control (**HONOR PC Manager and HONOR OSD are not required**; MagicTray yields automatically when present).
2. Download `MagicTray.exe` (self-contained, zero installation) or `MagicTray-lite-net10.exe` (~5 MB, requires `.NET 10 Desktop Runtime`) from [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) and verify `SHA256SUMS.txt`.
3. Launch from a permanent folder (supports isolated `--portable` / `MagicTray.portable`). First privileged hardware toggle can create a single Scheduled Task to avoid repeated UAC prompts.

```powershell
# Run tests and build compact single-file EXE
dotnet test MagicTray.sln -c Release
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish
```

## Privacy, SmartScreen & License
- **Zero tracking or ads:** network access occurs only on manual driver checks, GitHub update checks (`SHA-256` verified), or when you explicitly submit an anonymized run to the leaderboard. Uses safe standard Windows APIs (no kernel drivers; CI Windows Defender scan + SLSA Build Provenance).
- **SmartScreen notice:** Until open-source code signing is obtained — **your ★ Stars on GitHub support the project and help qualify for a free SignPath Foundation certificate** — click **More info → Run anyway** after verifying `SHA256SUMS.txt`. See [SECURITY.md](SECURITY.md) & [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md).
- Inspired by [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(deep independent rework with Control Deck, Laptop Checkup Wizard, CPU/GPU Benchmark, and universal Windows tooling)*.
- Licensed under [GPL-3.0](LICENSE). Independent open-source project, not affiliated with HONOR.

## Support the Project
- **★ Star MagicTray on GitHub** — it's free and helps the project grow
- **CloudTips (RU):** [https://pay.cloudtips.ru/p/09ab6461](https://pay.cloudtips.ru/p/09ab6461)
- **Telegram Tribute:** [https://t.me/tribute/app?startapp=dViY](https://t.me/tribute/app?startapp=dViY)
- **Tribute Web (browser):** [https://web.tribute.tg/d/ViY](https://web.tribute.tg/d/ViY)

## Contacts & Links
- **Online Laptop Leaderboard:** [https://beskrov.github.io/MagicTray/](https://beskrov.github.io/MagicTray/)
- **Telegram:** [@beskrov](https://t.me/beskrov)
- **Email:** [frozencorehc24@gmail.com](mailto:frozencorehc24@gmail.com)
