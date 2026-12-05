## MagicTray v1.0.0

First public release of **MagicTray** — a lightweight, independent Windows tray utility for HONOR laptops.

### Highlights (EN)
- **Control Deck & 5 Session Profiles:** fast 6-tab popup (*Deck / GPU / Power / Display / Hotkeys / Tools*) with lazy loading, configurable tab position (*bottom / left / top*), event-driven automation scenarios, and per-app `.exe` auto-profiles.
- **Zero-wake NVIDIA dGPU (`D3cold`) & Display Modes:** passive `SetupAPI` / `CfgMgr32` power state detection (never wakes a sleeping dGPU), direct HONOR BIOS WMI dGPU toggle with external-monitor protection, NVAPI Core/Memory overclock + FPS cap (`NVDRS`), NVIDIA Display Mode launcher + Optimus / Advanced Optimus / MUX Pros/Cons guide.
- **CPU, iGPU & Thermal Optimization:** 4-mode CPU Turbo Boost (`Full / Gaming ≤3.6 GHz / Efficient / Off`), Intel/AMD iGPU power plans + Windows 11 Power Mode Overlay, plus **Fan Noise Analyzer** (`PROCTHROTTLEMIN`, `PCIe ASPM`, `D0↔D3` polling detection, selective idle-trigger fixes, UAC sensor reading, and hardware maintenance guidance).
- **Battery & Power Tools:** hardware EC charge limits (`40–70%`, `70–90%`, `95–100%`, `Off`), **Charge to 100% once**, fast `IOCTL` battery wattage & ETA, **Sleep in...** timer with idle-sleep guard and custom time, Remote Work mode, BIOS lid power-on (`SPLO`/`GPLO`), Fan Dust Clean, and Windows 11 `EcoQoS` efficiency mode.
- **Display, Input & Utilities:** Intel `ControlLib.dll` 3D LUT / ICC profiles, built-in panel toggle + Blackout screen overlay, Smart Keyboard Backlight + ALS + `Fn-Lock`, Goodix Force Pad, Clipboard History, Circle to Search (offline Windows OCR), Honor Spatial Audio, Light/Dark/System theme, Tray Menu Constructor 2.0, 58 global hotkeys, and **HONOR Drivers & BIOS Updater** with SHA-256/Authenticode verification and batch **Update all**.

---

### Основные возможности (RU)
- **Пульт управления и 5 профилей сессии:** быстрая панель с 6 вкладками (*Пульт / Графика / Питание / Экран / Хоткеи / Сервис*), настраиваемым положением вкладок, событийными сценариями и автопрофилями под `.exe`.
- **Видеокарта NVIDIA без лишних пробуждений (`D3cold`):** пассивный контроль состояния, переключение dGPU через BIOS WMI с защитой внешнего монитора, безопасный разгон NVAPI + лимит FPS, быстрый переход в Панель NVIDIA и сравнительный справочник режимов (*Optimus / Advanced Optimus / Только ГП NVIDIA / Только iGPU*).
- **Охлаждение, процессор и диагностика шума:** 4 режима Turbo Boost CPU (включая *Игровой ≤3.6 ГГц*), управление iGPU + слайдер питания Windows 11 и **Анализатор шума вентиляторов** (`PROCTHROTTLEMIN`, `PCIe ASPM`, цикл `D0↔D3`, выборочное исправление триггеров и диагностика датчиков EC).
- **Батарея и питание:** лимиты заряда (`40–70%`, `70–90%`, `95–100%`, `Выкл`), *«До 100% один раз»*, быстрые ватты через `IOCTL`, таймер **«Уснуть через...»**, режим удалённой работы, включение по открытию крышки (BIOS), продувка вентиляторов от пыли и экономичный режим `EcoQoS`.
- **Экран, ввод и инструменты:** цветовые профили (`Native / sRGB / DCI-P3 / ICC / 3D LUT`), отключение встроенного экрана и чёрная шторка, умная подсветка клавиатуры + ALS + `Fn-Lock`, тачпад Goodix, история буфера обмена, **Обведи и найди (OCR)**, пространственный звук Honor, светлая/тёмная тема, конструктор меню трея 2.0, **58 глобальных хоткеев** и загрузчик драйверов/BIOS HONOR с функцией **«Обновить всё»**.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** `v1.0.0` is an unsigned independent open-source release (we are applying to **SignPath Foundation** for free open-source code signing — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)). Until signed or sufficient download reputation is built, Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
- **VirusTotal (`MagicTray.exe`):** [View public scan report](https://www.virustotal.com/gui/file/6cbeaa943b5b44264a763d54eeed5aa1a102cf8d2565b98f0bd27fcb384a2c47)
