<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — Lightweight Windows Tray Utility for HONOR, HUAWEI & Windows Laptops

[Русский](README.ru.md) | [中文](README.zh.md)

[![Latest release](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=download)](https://github.com/Beskrov/MagicTray/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20x64-blue)](#requirements)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

**MagicTray** is a lightweight, portable Windows system tray utility for **HONOR MagicBook**, **HUAWEI MateBook**, and general **Windows 10/11 laptops**. It communicates directly with HONOR/HUAWEI ACPI-WMI (`OemWMIMethod.OemWMIfun` / `OemWMIEvent`), battery IOCTLs, Goodix HID touchpads, Intel `ControlLib.dll`, Windows `powrprof.dll`, and NVIDIA `NVAPI` — with minimal RAM overhead (~25–35 MB), zero telemetry, and zero accidental dGPU wakeups from `D3cold`.

## Interface & Flexibility

MagicTray combines two complementary ways to control your laptop — a fast visual **Control Deck** on Left-click and a native flat **Tray Menu** on Right-click — plus a built-in **Tray Menu Constructor** so you decide exactly what stays visible and whether anything runs in the background.

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>Left-click: 6-Tab Control Deck</strong><br>
      <sub>Instant dashboard for session profiles, BIOS modes, RTX dGPU, battery limits, display &amp; tools.</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray Control Deck" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>Right-click: Native Dark Tray Menu</strong><br>
      <sub>Clean flat access to your pinned essentials and <em>More settings</em> without deep submenus.</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray Native Tray Menu" width="260">
    </td>
  </tr>
</table>

### Tray Menu Constructor 2.0 — Build Minimal or Power-User Menus

<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray Tray Menu Constructor" width="760"></p>

- **3-way placement for all 50 app modules:** keep daily essentials in the **Main menu**, move occasional tools into **Extra settings**, or hide anything you don't need (**Hidden**) — newly added features stay hidden by default so only what you choose in the Constructor appears in your tray, while unsupported items collapse neatly at the bottom.
- **Transparent requirement badges (`[Bg]` / `[Admin]` / `[No bg]`):** every feature clearly states whether it requires MagicTray running in the background, uses a one-time UAC scheduled task, or persists directly in BIOS/Windows.
- **1-click Zero-Background Mode:** filter modules by background/admin requirements or click **Disable all background activity** to turn MagicTray into a purely manual utility with zero background timers.
- **Adaptive hardware awareness:** automatically inspects your laptop (HONOR WMI, NVIDIA dGPU, high refresh rate, Goodix Force Pad, ALS light sensor, Charge Turbo) and disables/hides unsupported sections.

<details>
<summary>More screenshots: GPU Overclock &amp; Turbo Boost, Hotkeys &amp; RU↔EN Text Switcher, HONOR Drivers &amp; BIOS</summary>
<br>
<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>GPU &amp; CPU Turbo Boost</strong><br>
      <img src="Assets/Screenshots/deck_gpu.png" alt="GPU &amp; CPU Turbo Boost Tab" width="400">
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Fn Keys, RU↔EN Text Switcher &amp; Hotkeys</strong><br>
      <img src="Assets/Screenshots/deck_hotkeys.png" alt="Hotkeys &amp; Text Switcher Tab" width="400">
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top">
      <strong>HONOR Drivers, BIOS &amp; App Updater</strong><br>
      <img src="Assets/Screenshots/drivers_bios.png" alt="HONOR Drivers &amp; BIOS Window" width="760">
    </td>
  </tr>
</table>
</details>

## Key Features

### Control Deck & 5 Session Profiles
- **Control Deck (`Left-click` / hotkey):** 6 fast tabs (**Deck**, **Perf.**, **Power**, **Display**, **Hotkeys**, **Tools**) with configurable bottom / left / top tab-bar placement in Tools, instant `Ctrl+1…6` navigation, muted **ON/OFF** analog toggle switch for NVIDIA dGPU, quick `40–70% / 70–90% / 95–100% / Off 100% / 100% once` charge controls on the main tab, a compact Windows autostart toggle button (`🚀`) and `🛡` shield menu in the header.
- **5 customizable session profiles (Auto-Scenarios 2.0):** switch performance presets in one click (automatically reset on reboot), attach **event-driven & scheduled scenarios** (AC/battery, ≤ 25% battery, external monitor, lock screen, time-of-day schedule window with compound `AND` conditions), pause noisy idle GPU triggers in *Quiet* mode, or launch/close apps per slot.
- **Game / App Auto-Profiles (`.exe`):** automatically switch Turbo Boost, **NVIDIA dGPU Overclock (`Core / Mem` MHz)**, color profile, or HUNTER mode when selected apps/games launch (excluding launchers like Steam/Epic/Battle.net, holding the profile across configurable `30–120s` Alt+Tab switches, with optional `85–92 °C` thermal OC emergency reset) and safely restore baselines on exit (respecting `D3cold` GPU sleep).

### Battery, Power & Thermal Diagnostics
- **Hardware EC charge limits:** Home (`40–70%`), Office (`70–90%`), Travel (`95–100%`), or Off (`0–100%`), automatically verified and restored after sleep/hibernate.
- **Charge to 100% once:** temporarily lifts the limit for a trip or battery calibration, holds `100%` on AC for 25 minutes to let the battery controller recalibrate, and automatically restores your previous threshold (or immediately when unplugged).
- **Fast live telemetry:** direct `IOCTL_BATTERY_QUERY_STATUS` wattage, health/wear %, cycle count, charge ETA to the active limit, and a redesigned hover telemetry card with unified vector icons (BIOS mode + active profile, CPU, dGPU/iGPU without waking `D3cold`, Battery, and Fans) plus an optional classic tooltip (127 chars) in *Experimental*.
- **BIOS Power & HUNTER modes:** Smart, Performance (`Fn+P`), HUNTER max-power mode, BIOS `SPLO`/`GPLO` lid power-on, Windows `LIDOPENWAKE`, Fan Dust Clean (`0x02 0x02 0x2D`), Charge Turbo (shown automatically when supported by BIOS), and UEFI reboot.
- **4-mode CPU Turbo Boost & iGPU control:** Full, **Gaming Cap** (`Efficient Enabled` + `3.6 GHz` cap to free thermal budget without disabling boost), Efficient, and Off (`powrprof.dll`), plus **Windows 11 Power Overlay & Intel/AMD iGPU power modes**.
- **Universal Windows Sleep & Battery Protection:** built-in **Modern Standby Sleep-to-Hibernate guard (`S0→S4`)** (`Off / 30 min / 1 h / 2 h` on battery to stop backpack drain/heat) and **Windows Battery Saver threshold** presets (`Off / 20% / 30% / Always on DC`) for HONOR, HUAWEI, and any Windows laptop.
- **HUAWEI MateBook & HOTA Driver Support:** dual-vendor detection (`HONOR` / `HUAWEI` / `Windows`), HUAWEI PC Manager 14 compatibility + 1-click Full Control toggle on the Hotkeys tab, and HUAWEI regional HOTA driver/BIOS server support.
- **Soft GPU & Display Audio Reset:** safe `Win+Ctrl+Shift+B` graphics/HDMI/USB-C audio recovery button in *Tools → Audio & Bluetooth*.
- **Power & Noise Control 2.0, Hygiene Wizard & Quick Health Check:** concise verdict and quick fix checklist upfront with full findings and top processes tucked under a collapsible **Details** spoiler — plus **Hygiene & Telemetry Wizard** (strict allowlist for Intel/AMD/Windows telemetry services & looping scheduler tasks with rollback ledger) and **Hardware Quick Health Check** (battery wear, disk SMART, PnP driver errors, DDRS RAM temp, and fan PWM duty without waking `D3cold`).
- **Low resource footprint & snappy controls:** keeps UI and WMI/Fn input threads outside `EcoQoS` throttling (`Normal` priority) for instant opening and zero key-lag, clears memory working sets after dialogs close, and lets battery purists force `EcoQoS` back on inside *Experimental*.

### Graphics & Display
- **Zero-wake NVIDIA dGPU control:** passive `SetupAPI` / `CfgMgr32` power-state detection (`D0` / `D3cold`), direct HONOR BIOS WMI GPU toggle, configurable **Auto Battery Saver** (per-action toggles for dGPU, refresh rate / Windows DRR, CPU Turbo Boost, iGPU power mode, ALS Adaptive Brightness, and relative brightness dimming by `-10%…-40%` with smart AC restoration), active 3D app confirmation, and **external monitor safety lock** (`HasMonitorOnNvidia()`).
- **NVIDIA NVAPI Overclock / Underclock, iGPU Memory Pool & FPS Cap:** safe P0 Core/Memory clock sliders (with optional negative underclock offsets down to `-300 / -500 MHz` via NVAPI `freqDelta.min` in *Experimental*) and instant presets (*Stock / Gaming / Max*), global NVIDIA FPS limiter (`NVDRS`, with Frame Generation / DLSS / FSR compatibility reminders), passive `D3DKMT` integrated GPU memory pool display (fixed + dynamic shared RAM without waking NVIDIA), and a quick launcher for installed **Intel Graphics Software / AMD Adrenalin**.
- **NVIDIA Display Mode (Optimus / Advanced Optimus / MUX) companion:** quick launcher to NVIDIA Control Panel (*3D Settings → Manage Display Mode*), Windows per-app Graphics settings, and a built-in Pros/Cons comparison guide.
- **Display modes, ALS brightness, DRR, Shadow Boost & color profiles:** per-panel refresh rate (`60–165 Hz`), auto-detected **Windows Dynamic Refresh Rate (DRR)** and **Adaptive Brightness (ALS)** toggles, Native / sRGB / DCI-P3 / custom `.icc`/`.icm` (always shown right in Control Deck with instant highlight) / Intel `ControlLib.dll` 3D LUT / EDID base profile generator, **Shooter Shadow Boost** (`Off / Soft / Strong` on any built-in Intel/AMD panel), **External display only** mode (when ≥ 2 displays are active), and flicker-free **Blackout Curtain** (`0%` brightness + per-screen opaque blackout without sleeping or white flash; press any key or click to restore).

### Keyboard, Text Tools, Touchpad & Maintenance
- **Smart keyboard backlight & `Fn-Lock`:** brightness levels (`Off / Weak / Strong` — picking `Weak`/`Strong` also defines the target Auto ALS brightness, while `Off` unchecks Auto ALS), ALS light-sensor auto mode (`≤ 5 / ≤ 10 / ≤ 20 / ≤ 40 lux`, auto-hidden without ALS), mouse/touchpad wake, schedule, `Win+L` / `< 20%` auto-off, and BIOS `Fn-Lock`.
- **Goodix Force Pad & Hotkeys:** haptics, sensitivity, edge brightness/volume swipes, built-in `F7` mic + LED & `F8` camera privacy handling (uses safe soft driver/privacy mode by default so active apps never crash, plus an optional opt-in `SetupAPI` hard PnP camera disable toggle for Studio Effects / strict blanking — syncs cleanly with running standalone `HONOR OSD` without double-toggles, and replaces it seamlessly with translucent click-through corner HUD toasts when OSD is absent), native `Fn+F9` Wi-Fi toggle (on models with a WMI Wi-Fi key when OSD is absent, guarded against `Win+P` projection), customizable **`Fn+F10–F12`** (all **93 actions** including **Live Mini-Monitor** with alphabetical sorting & live search, defaulting to `Fn+F10` → Control Deck, `Fn+F11` → Circle to Search, `Fn+F12` → Screenshot to clipboard), plus **Win32 global hotkeys** (`RegisterHotKey`, also with searchable/sorted action pickers) including **Window Always on Top**, Programs & Features, Device Manager, Empty Recycle Bin, and quick Windows utilities.
- **Text Layout & Case Switcher (`RU ↔ EN` / `CapsLock`):** hotkey-only conversion for mistyped text (`ghbdtn` ↔ `привет`, `руддщ` ↔ `hello`), optional automatic foreground keyboard layout switching, smart last-word fallback when nothing is selected, and accidental `CapsLock` / case cycling — unassigned by default, zero background keylogging, preserves clipboard without polluting `Win+V`.
- **Productivity tools & UI:** **Live Telemetry Mini-Monitor** (with per-pixel background alpha, non-injecting ETW FPS & frametime graph, NVMe SSD temp/load, Ping, Tuning summary, flashing throttle/overheat alerts, and click-through Game Overlay), **Sleep in...** countdown timer (blocks idle sleep until timer ends, custom hours/minutes), **Remote Work mode** (lid closed on AC), **Windows Clipboard History viewer** (`Win+V` history with search, in-place expand & partial text selection, image thumbnails, and auto-paste — zero background `Ctrl+C` monitoring so password managers stay safe), **Circle to Search** (offline Windows OCR + translate + search + direct saving to Screenshots with Explorer menu), **Honor Spatial Audio**, **Light / Dark / System** theme (with native Win11 dark tray menus & titlebars), and plain-language in-app **Changelog**.
- **HONOR Drivers, Updates & Multi-User / Portable Diagnostics:** hardened HONOR board-code matching (filters store-demo BIOS builds, passive disabled-NVIDIA / `Intel ISH` / `Intel GNA` / AMD support), system HTTP proxy support with automatic direct fallback, per-user config storage in `%LOCALAPPDATA%\MagicTray` plus portable mode (`--portable` or `MagicTray.portable` storing data in `Data/`), auto-matching updates (`Lite ~2.3 MB` or `Standalone ~48 MB`) + 1-click **Switch between Standalone & Lite** with `.NET 10 Desktop Runtime` detection and guided install (preserving all settings), gentle background GitHub update checks with orange indicators and rate-limit fallback (mandatory `SHA-256` verification before install, zero-PowerShell self-updater), one-click **Update all** batch downloader (with a collapsible **Optional Drivers** section for items like `HONOR OSD` / `Studio Effects` / `Intel TXT` excluded from the top counter and batch updates), unified **Backup & Restore** hub (`.json` app settings, `.zip` drivers + `.icc`/`.icm` calibration, and Windows System Backup), **Tray Menu Constructor 2.0**, **Deck Constructor** (grouped up to 8 pinned buttons + session profile binding in Auto Battery Saver), **Experimental** (organized into **8 universal thematic groups** with default-ON **"Hide unsupported on this laptop"** filter: Power & Battery overheat/EcoQoS, Dock/KVM & AC **Clamshell**, GPU overclock/underclock, Cooling & **HWiNFO64** sensors, Display **DDC/CI** & backlight, Input & touch gestures, Camera/Mic **APO**, and UI/System tweaks) with crash-triggered **Safe Mode** recovery, clean modular source layout (`Core/`, `Interop/`, `Hardware/`, `Services/`, `UI/`, `Assets/`, `docs/`), and privacy-safe diagnostics copy with GitHub Issue helper.

## Requirements
- Windows 10 or Windows 11 (x64)
- HONOR laptop with the standard Windows `wmiacpi.sys` / BIOS `OemWMIMethod` interface for BIOS features. **Neither HONOR PC Manager nor HONOR OSD is required** — when HONOR OSD is absent, MagicTray natively handles `F7`/`F8` and `Fn+F10–F12` and shows translucent, click-through, fullscreen-safe corner notifications (and if HONOR OSD *is* installed, MagicTray automatically yields `F7`/`F8` to it to prevent double-toggles). Universal power/display/text/OCR/clipboard tools work on standard Windows laptops too.
- HONOR PC Manager does **not** need to be installed or running; if it IS installed, built-in **PC Manager Compatibility Mode** (`Auto / Always Yield / Full Control`) detects its background OSD daemons even when its window is closed to prevent `Fn` double-triggers.

## Quick Start
1. Download from [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) (optionally verify with `SHA256SUMS.txt`):
   - `MagicTray.exe` — standalone self-contained build (runs on clean Windows 10/11 without installing .NET).
   - `MagicTray-lite-net10.exe` — lightweight build (~2.8 MB, requires `.NET 10 Desktop Runtime`).
2. Place it in any permanent folder (e.g. `C:\Tools\MagicTray\MagicTray.exe`) and run it.
3. Click the tray icon for **Control Deck** or right-click for the tray menu. On first hardware change, MagicTray can register a single Task Scheduler entry (`MagicTray Privileged Hardware`) so future BIOS changes work without repeated UAC prompts.

## Building from Source

```powershell
# Run automated tests
dotnet test MagicTray.sln -c Release

# Build portable single-file executable (requires .NET 10 Desktop Runtime)
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish

# Or build standalone self-contained release binary + SHA256SUMS.txt
./build.ps1
```

## Privacy & Security
- Zero telemetry, zero analytics, zero accounts.
- Network access occurs only when checking GitHub Releases for app updates or when opening **Drivers**.
- Built with Windows Defender safety in mind: uses native Win32 APIs (no `sc.exe`, no `net.exe`, no `%TEMP%` self-copying, no tampering with OEM services).
- **Windows Defender SmartScreen ("Unknown publisher"):** Because MagicTray is an independent open-source release that is not yet digitally signed (we plan to obtain open-source code signing once the project reaches community eligibility — **your ★ Stars on GitHub help obtain a free code-signing certificate via SignPath Foundation to remove the SmartScreen warning!**), Windows may display a blue SmartScreen prompt on first launch. To proceed safely, click **More info → Run anyway**. Every official release binary is built transparently from this repository by [GitHub Actions](.github/workflows/build.yml) and paired with `SHA256SUMS.txt` (`Get-FileHash .\MagicTray.exe -Algorithm SHA256`).
- See [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md) and [SECURITY.md](SECURITY.md) for verification details and private vulnerability reporting.

## Acknowledgments & Provenance
MagicTray was originally created as a deep rework inspired by [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(note: the original repository did not publish a formal `LICENSE` file; MagicTray replaces and extends the codebase with an independent architecture, Control Deck UI, Fan Noise Analyzer, NVIDIA/AMD/Intel controls, and standalone tools)*.

## License
Distributed under the [GNU General Public License v3.0 (GPL-3.0)](LICENSE).
*Disclaimer: MagicTray is an independent open-source project and is not affiliated with or endorsed by HONOR.*
