## MagicTray v1.6.7

Reliability & UX polish release: unified hotkey conflict & reserved-shortcut protection across all pickers, Clipboard History orphan-disable self-heal, jitter-free Audio Output OSD, compact manual language switcher + Tribute Web browser donation QR, and 96-DPI CI-parity UI testing.

### Highlights (EN)
- **Unified Hotkey Protection & Clipboard Self-Heal (`CustomHotkeyManager`, `ClipboardHistoryService`, `CircleToSearchService`, `TextLayoutSwitchService`, `GpuController`, `LiveTelemetryMiniMonitorForm`):**
  - Blocks and highlights reserved Windows/editor shortcuts (`Ctrl+V/C/X/Z/Y/A/S/F/P/W/T`, `Alt+F4`, `Alt+Tab`, `Shift+key`, etc.), detects internal collisions across all MagicTray slots (including Screenshot), and probes global Windows hotkey conflicts live inside every picker and the **Hotkeys** tab (`⚠ reserved` / `⚠ conflict` / `⚠ in use`).
  - Temporarily suspends MagicTray's own registered hotkeys while capturing a new shortcut so pressing an active combo won't trigger it over the picker; supports `Esc` (cancel) and `Enter` (save when valid).
  - Replaces bare `Alt + Shift + V/S` auto-fallbacks with `Ctrl + Alt + Shift + V/S` to avoid triggering Windows 11's `Left Alt + Shift` input language switch tip.
  - Automatically heals stuck `ClipboardHistoryEnabled=0` state (and removes `ClipboardHistoryEnabled` from *Disable all background services*), ensuring saving any valid hotkey immediately activates Clipboard History.
- **Steady Audio Output OSD (`ToastPopup`):**
  - Pre-measures all visible audio devices in single-line `NoWrap` mode (capped at `320` logical px with `EllipsisCharacter`) and locks width across rapid taps so the OSD popup never jitters in width or height.
- **Help & Contacts, Language Switcher & Tribute Web (`ExtendedTools`, `ExperimentalFeaturesForm`, `Localizer`):**
  - Added a compact manual language switcher (`🌐 Auto / RU / EN / 中文`) next to Theme in **Help & Contacts**.
  - Added browser-accessible **Tribute Web** (`https://web.tribute.tg/d/ViY`) donation link and language-switched crisp `NearestNeighbor` QR code (`CloudTips` for RU, `Tribute Web` for EN/ZH).
  - Moved the Office 2021 `heidoc.net` download link cleanly into **Experimental → Microsoft Office OEM License**.
  - Fixed `FnTriggersEditor` 96-DPI overflow and CI headless test assumptions, adding `96 DPI (1.0x)` simulation in `UiLayoutGuardTests`.

### Основные изменения (RU)
- **Защита хоткеев и самолечение буфера обмена (`CustomHotkeyManager`, `ClipboardHistoryService`, `CircleToSearchService`, `TextLayoutSwitchService`, `GpuController`, `LiveTelemetryMiniMonitorForm`):**
  - Внедрена централизованная защита от перехвата системных и редакторских сочетаний (`Ctrl+V/C/X/Z/Y/A/S/F/P/W/T`, `Alt+F4`, `Alt+Tab`, `Shift+буква` и др.), проверка пересечений внутри всех слотов MagicTray (включая скриншот) и живая проверка занятости в окнах выбора и во вкладке **«Хоткеи»** (`⚠ системное`, `⚠ конфликт`, `⚠ занято`).
  - На время ввода нового сочетания собственные хоткеи MagicTray приостанавливаются (чтобы активная комбинация не срабатывала поверх окна настройки), а `Esc` и `Enter` корректно отменяют/сохраняют выбор.
  - Автозамена по умолчанию переведена с `Alt + Shift + V/S` на `Ctrl + Alt + Shift + V/S`, чтобы не провоцировать системное окно переключения языка Windows 11.
  - Исправлен сброс `ClipboardHistoryEnabled = 0` после кнопки «Отключить всю фоновую активность» и добавлено авто-восстановление при запуске и сохранении хоткея.
- **Плавный OSD переключения аудиовыходов (`ToastPopup`):**
  - Замер ширины теперь делается по самому длинному устройству списка в однострочном режиме (без переноса, с усечением `…` до `320` логических пикселей) — всплывашка больше не дёргается при быстром переборе.
- **«Справка и контакты», смена языка, Tribute Web и тесты CI (`ExtendedTools`, `ExperimentalFeaturesForm`, `Localizer`):**
  - Добавлен компактный переключатель языка (`🌐 Авто / RU / EN / 中文`), веб-ссылка **Tribute Web** (`https://web.tribute.tg/d/ViY`) и переключение чёткого QR-кода по языку (`CloudTips` для RU, `Tribute Web` для EN/ZH с попиксельной отрисовкой `NearestNeighbor`).
  - Ссылка на скачивание Office 2021 (`heidoc.net`) перенесена в **Экспериментальное → Лицензия Microsoft Office (OEM)**.
  - Исправлено переполнение в редакторе `Fn+`-триггеров на `96 DPI` и добавлена симуляция `96 DPI (1.0×)` в `UiLayoutGuardTests`.

---

## MagicTray v1.6.6

Cross-module reliability & stability release: native Win32 tray icon fixing Windows 11 empty tooltip overlap, uniform rounded Control Deck cards with a soft left accent bar, instant audio output cycling + media hotkeys, awake-only dynamic NVML clock presets, unified CPU % / iGPU telemetry, and 35+ cross-module bug fixes.

### Highlights (EN)
- **Audio Output Cycling & Media Hotkeys (`AudioOutputSwitchService`, `CustomHotkeyManager`, `ToastPopup`):**
  - Added `audio_output_cycle` to Custom Hotkeys and `Fn+F10/F11/F12`: rapidly switching outputs cycles in memory in 0 ms while committing the final choice via `IPolicyConfig` in the background (130 ms debounce, without waking sleeping `D3cold` dGPU), displaying an emphasized OSD list with a large active item.
  - Added `media_play_pause`, `media_next_track`, and `media_prev_track` actions (`SendInput` x64-safe 40-byte `INPUT`) with readable `←/→/↑/↓` key labels, plus toast notifications for all 4 previously silent hotkeys (`lid_wake_toggle`, `kb_backlight_cycle`, `win_clear_clipboard`, `win_screenshot_clip`).
- **Native Win32 `ShellTrayIcon`, Telemetry Order & Control Deck Polish:**
  - Replaced `WinForms.NotifyIcon` with `Shell_NotifyIconW` (`NOTIFYICON_VERSION_4`), omitting `NIF_SHOWTIP` whenever the custom hover telemetry card is enabled so Windows 11 no longer shows an empty micro-tooltip over the card.
  - Added passive `CPU %` load (`GetSystemTimes`), Intel/AMD `Energy Meter` iGPU power discovery (`PdhExpandWildCardPathW`), unified `°C → % → W` metric order across all rows, `650 ms` hover tooltip dwell delay, a distinct tray constructor footer icon, **4** curated dynamic vector tray icons (`Classic "M"`, `Matryoshka`, `Giant Panda`, `Liberty Torch`), and uniform-width rounded Control Deck cards with a soft left accent stripe.
- **Profiles, NVML Clock Cap & Cross-Module Stability:**
  - Raised NVML GPU core clock cap ceiling to `3600 MHz` with awake-only `nvmlDeviceGetMaxClockInfo` preset discovery; updated `"Recommended for my laptop"` presets (`ProfileTrigger.None` by default, `MaxPerformance` iGPU in Max/Gaming, adaptive Quiet CPU cap, confirmation prompt, and direct App Auto-Profiles shortcut).
  - Resolved cross-module races in `MagicTrayContext`, `SystemProfileService`, `AppProfileService`, `BatteryProtectionService`, `SmartBacklightService`, `ClipboardHistoryService` (40-byte `INPUT` + false hotkey conflict fix), `FanNoiseDiagnosticsService` (COM Task Scheduler + async capture), `SystemHygieneService`, `DriverUpdateService`, `InternalDisplayController`, and combined Eye Care + Shadow Boost matrices.

### Основные изменения (RU)
- **Циклическое переключение аудиовыходов и медиа-хоткеи (`AudioOutputSwitchService`, `CustomHotkeyManager`, `ToastPopup`):**
  - В пользовательские горячие клавиши и `Fn+F10/F11/F12` добавлено действие `audio_output_cycle`: мгновенный перебор активных выходов при серии нажатий (`0 мс` в памяти + фоновый `IPolicyConfig`), не пробуждающий спящую dGPU, и экранная подсказка с крупным выделением выбранного устройства.
  - Добавлены команды `Воспроизведение / Пауза`, `Следующий трек`, `Предыдущий трек` (`←/→/↑/↓`), а также всплывающие уведомления для оставшихся тихих хоткеев (`lid_wake_toggle`, `kb_backlight_cycle`, `win_clear_clipboard`, `win_screenshot_clip`).
- **Новый `ShellTrayIcon`, телеметрия и оформление Пульта:**
  - Переход на нативный Win32 `Shell_NotifyIconW` (`NOTIFYICON_VERSION_4`) с отключением флага `NIF_SHOWTIP` убрал пустое системное микро-окошко Windows 11 поверх кастомной карточки трея.
  - В карточку наведения добавлены `%` загрузки CPU, автопоиск счётчиков потребления встройки Intel/AMD (`Energy Meter`) и единый порядок показателей (`°C → % → Вт`), увеличена задержка подсказок (`650 мс`), отделён значок конструктора трея, подготовлены **4** проработанных динамических значка (`Классика «M»`, `Матрёшка`, `Панда`, `Факел Свободы`), а все карточки Пульта выровнены по единой ширине со скруглением и приглушённой полосой акцента слева.
- **Профили, разгон dGPU и исправления взаимодействий:**
  - Потолок частоты ядра dGPU расширен до `3600` МГц с автоподстройкой под карту без пробуждения из `D3cold`; обновлена кнопка «Подобрать под мой ноутбук» (без автотриггеров по умолчанию, `MaxPerformance` для iGPU в Максимум/Игровом, адаптивный тихий лимит CPU, подтверждение сброса и ссылка на автопрофили игр).
  - Устранены межмодульные гонки и ошибки в профилях, автопрофилях игр, защите батареи, умной подсветке, буфере обмена (фикс размера `INPUT` и ложного «сочетание занято»), диагностике шума (`Schedule.Service` через COM), гигиене, драйверах и совместной матрице `Защита глаз + Тени`.

---

## MagicTray v1.6.5

App Auto-Profiles 2.0: link per-app overrides cleanly with System Profiles, support integrated GPU / BIOS modes / refresh rate / FPS cap / Shadow Boost, hide unsupported hardware options, and eliminate conflicts with System Profile triggers.

### Highlights (EN)
- **App Auto-Profiles 2.0 (`AppProfileService` — Variant B):**
  - **Base Profile + Overrides:** pick a **Base System Profile** (slots `1–5`) per `.exe` and keep only the fields you want to override (`BIOS power mode`, `CPU Turbo Boost`, `iGPU power mode` incl. AMD Radeon, `Refresh rate Hz`, `Color profile`, `Shadow boost`, and NVIDIA dGPU `OC / NVML core clock cap / driver FPS cap`).
  - **Mutually Exclusive Core OC & NVML Cap:** enabling an NVML core clock cap locks core offset to `0` while keeping memory OC and FPS cap available.
  - **Hardware-Aware UI:** hides HONOR BIOS controls when Honor WMI is missing, hides `HUNTER` / `5-mode WIN` options when unsupported, hides Refresh Rate on single-Hz panels, hides iGPU when unavailable, and hides NVIDIA OC & thermal reset controls on iGPU-only laptops.
- **Zero-Conflict Coordination (`SystemProfileService` ↔ `AppProfileService`):**
  - Unattended System Profile triggers (`AC/Battery`, schedules, monitor hotplug, Win+L) cleanly defer while a game profile is active and execute automatically once the game closes (including Alt+Tab hold guard).
  - Exiting a game restores your **active System Profile** (or Standard baseline) instead of resetting CPU/BIOS settings underneath it.
- **UI Polish:** fixed `ExperimentalFeaturesForm` underclock hint referencing `Power tab` instead of the legacy `Graphics tab`.

### Основные изменения (RU)
- **Автопрофили игр 2.0 (`AppProfileService` — Вариант Б):**
  - **Базовый профиль + точечные правки:** для любого `.exe` можно выбрать готовый **Базовый профиль настроек** (`1–5`) и переопределить только нужные параметры: `Режим BIOS (от сети)` (`Умный` / `Производительный` / `HUNTER` / 5 режимов WIN), `CPU Turbo Boost`, `Встроенную графику (iGPU)` (в т.ч. AMD Radeon), `Частоту экрана (Гц)`, `Цветовой профиль`, `Тени (шутеры)` и настройки `NVIDIA dGPU` (разгон, потолок частоты NVML и лимит FPS).
  - **Скрытие неподдерживаемого:** на ноутбуках без RTX скрываются блоки разгона/термосброса dGPU, на одногерцовых панелях скрывается выбор Гц, а без `Honor WMI` — выбор режима BIOS.
- **Устранение конфликтов с Профилями настроек (`SystemProfileService` ↔ `AppProfileService`):**
  - Пока запущена игра с автопрофилем, фоновые триггеры Профилей настроек (зарядка, расписание, монитор, Win+L) откладываются и применяются сразу после выхода из игры.
  - При закрытии игры корректно возвращается ваш **активный Профиль настроек** (не сбрасывая его до стандартного состояния в реестре).
- **Мелкая правка текста:** в карточке андерклока в [ExperimentalFeaturesForm.cs](file:///c:/Projects/MagicTray/UI/ExperimentalFeaturesForm.cs) подпись обновлена на вкладку «Мощность».

---

## MagicTray v1.6.4

Hotfix for Control Deck window launches (fixes a regression introduced in `v1.6.3`).

### Highlights (EN)
- **Control Deck Window Opening Fix (`TrayCommandPopup`):**
  - Fixed a race in `CloseAndRun()` where `Hide()` synchronously triggered `Deactivate` → `RequestDeferredClose()`, destroying the popup handle before the queued `BeginInvoke` action could execute. Opening **Experimental**, **App Auto-Profiles**, **Help & Contacts**, **Drivers & BIOS**, **Mini-Monitor**, **Clipboard History**, **Circle to Search**, and **Noise Control** from an unpinned Control Deck now reliably executes via `SynchronizationContext.Current` after closing cleanly.

### Основные изменения (RU)
- **Срочное исправление открытия окон из Пульта (`TrayCommandPopup`):**
  - Устранена гонка между `CloseAndRun()` и `Deactivate` (появившаяся в `v1.6.3`): вызов `Hide()` синхронно запускал `RequestDeferredClose()`, из-за чего дескриптор окна уничтожался до срабатывания отложенного действия. Теперь открытие **«Экспериментального»**, **«Автопрофилей игр»**, **«Справки и контактов»**, **«Драйверов и BIOS»**, **«Мини-монитора»**, буфера обмена и OCR из незакреплённого Пульта стабильно выполняется через `SynchronizationContext.Current` уже после безопасного закрытия окна.

---

## MagicTray v1.6.3

Stability, responsiveness, and UI layout update: eliminates a `TrayCommandPopup` `ObjectDisposedException` crash, makes CPU `GamingCap` adaptive per processor base clock, accelerates tray menu and Control Deck opening, and fixes BIOS row doubling during app updates.

### Highlights (EN)
- **Control Deck Stability & Smooth Profile Refresh (`TrayCommandPopup`):**
  - Eliminated `ObjectDisposedException` crashes when closing or switching away from the Control Deck: button click actions that close the popup (`CloseAndRun`) and `Deactivate` / focus auto-close (`RequestDeferredClose`) now hide immediately and defer `Close()` until WinForms unwinds message dispatch, and all `async` hardware toggle handlers re-check `IsDisposed || Disposing || _closePending` after awaiting.
  - Updated `RunModalChild` (`beforeShowRestore`) so Session Profile buttons sync **before** re-showing the Control Deck using `WM_SETREDRAW` and `SuspendLayout`/`ResumeLayout`, eliminating post-edit flicker.
- **Adaptive CPU Gaming Cap (`GamingCap`):**
  - Replaced hardcoded `3.6 / 3.4 GHz` (`3600 / 3400 MHz`) with adaptive targets calculated from `CentralProcessor\0\~MHz` (`ComputeAdaptiveGamingCapMhz`, `3.0–4.4 GHz` range) so high-base CPUs like AMD Ryzen 7 7840HS aren't capped below optimal frequencies.
- **Faster Tray Menu & Control Deck Open (`StyledTrayMenuPopup`, `MagicTrayContext`, `StartupManager`):**
  - Cached Task Scheduler COM checks (`IsElevatedStartupTaskInstalled`, 60s TTL), display refresh rate enumeration (5s TTL), and ticker battery health reads (5m TTL); evaluated quick-header submenus lazily on click (`ChildrenFactory`); added single-pass camera mute state probing; wrapped submenu navigation in `WM_SETREDRAW` with explicit control disposal.
- **Driver Manager BIOS Row Fix & Dynamic Lite Size (`DriverManagerForm`):**
  - Fixed visual BIOS card doubling during application update downloads by removing conflicting `Dock = DockStyle.Fill` on `VerticalStackPanel` cards, setting `AutoSize = false` on progress links, and guarding `VerticalStackPanel.OnLayout` / `SetBounds`.
  - Replaced outdated hardcoded `~2.3 MB` Lite build labels with dynamic/current `~3.5 MB` sizing (`FormatBuildSizeLabel`).

### Основные изменения (RU)
- **Защита Пульта от `ObjectDisposedException` и плавное обновление профилей (`TrayCommandPopup`):**
  - Устранено падение `Cannot access a disposed object. Object name: 'MagicTray.TrayCommandPopup'`: закрытие при клике на кнопки запуска внешних окон/действий (`CloseAndRun`) и при потере фокуса (`RequestDeferredClose`) теперь сразу скрывает Пульт и безопасно вызывает `Close()` после завершения обработки сообщения WinForms, а все `async`-переключатели (`dGPU`, `BIOS`, `Fn-Lock`, камера и др.) проверяют `IsDisposed || Disposing || _closePending` после ожидания.
  - После закрытия редактора профилей список кнопок теперь перестраивается **до** повторного показа Пульта (`beforeShowRestore` + `WM_SETREDRAW` + `SuspendLayout`), без заметного подёргивания.
- **Адаптивный игровой лимит CPU (`GamingCap`):**
  - Вместо жёстко зашитых `3.6 / 3.4 ГГц` (`3600 / 3400 МГц`) игровой порог теперь вычисляется автоматически по базовой частоте процессора (`~MHz` из реестра, диапазон `3.0–4.4 ГГц`), чтобы не зажимать процессоры с высокой базовой частотой вроде AMD Ryzen 7 7840HS.
- **Ускорение открытия компактного трея и Пульта (`StyledTrayMenuPopup`, `MagicTrayContext`, `StartupManager`):**
  - Добавлено кэширование проверки повышенной задачи автозапуска в Планировщике Windows (`60 с` TTL — без лишних COM-вызовов при каждом ПКМ/ЛКМ), списка частот экрана (`5 с` TTL) и здоровья батареи для бегущей строки (`5 мин` TTL), отложенное построение подменю верхних иконок (`ChildrenFactory`), однократная проверка статуса камеры и `WM_SETREDRAW` + `Dispose()` при переключении вложенных списков.
- **Окно драйверов и BIOS (`DriverManagerForm`):**
  - Исправлено визуальное двоение строки BIOS при скачивании обновления программы: убран конфликт `Dock = DockStyle.Fill` внутри карточек `VerticalStackPanel`, отключён `AutoSize` у ссылок прогресса и убран лишний пересчёт компоновки в `VerticalStackPanel.OnLayout`.
  - Устаревший размер лёгкой сборки `~2,3 МБ` заменён на актуальное определение размера (`~3,5 МБ`).

---

## MagicTray v1.6.2

Safety, reliability, tray-first UX, integrated/discrete GPU tooling, `honorcamera.dll` (`Camera 1.0.0.38`) support, and experimental visual/window-layout upgrades.

### Highlights (EN)
- **Reliability, Diagnostics & CI (`AtomicFileWriter` + `CfgMgr32` + Safe Startup):**
  - Atomic `.tmp` write-through + `.bak` automatic recovery (`AtomicFileWriter`) for custom hotkeys, system/app profiles, telemetry rollback ledger, and saved window layouts.
  - Passive `CfgMgr32` (`CM_Get_DevNode_Status`) dGPU PNP error code diagnostics (`Code 43 / 10 / 22 / 28 / 31 / 45`) in Self-Check, Quick Health Check, and Diagnostics export without waking `D3cold`.
  - Holding **`Shift`** during startup skips automatic profile/GPU/OC/color re-application cleanly; fixed `ObjectDisposedException` when Control Deck closes with active child dialogs (`SafeModalOwner` + `ShowDialogSafe` + Safe Mode crash-flag retention); CI workflow adds `Windows Defender` CLI scanning and `SLSA Build Provenance` attestation.
- **Discrete GPU Clock Cap (`NVML`), Live iGPU Telemetry & 48 Hz Display Fix:**
  - Added native `nvmlDeviceSetGpuLockedClocks` / `ResetGpuLockedClocks` core clock cap (`Off` or `900–2700 MHz`) across GPU Overclock, Control Deck *Power* tab, Session Profiles, and App Auto-Profiles, locking/clearing manual core OC offsets while active and resetting on dGPU off.
  - Added passive, Admin-free native telemetry (`IntegratedGpuMonitor`) for AMD Radeon and Intel Arc/UHD iGPUs via `D3DKMT` (`°C`) and `PDH` (`%`, adapter GB, watts) in the Mini-Monitor and Tray Hover Card without touching discrete GPUs.
  - Fixed minimum **48 Hz** refresh-rate switching (`SetDisplayRefreshRate` previously ignored frequencies below `59 Hz`, falling back to `60 Hz` on `48/60/120 Hz` panels) and exposed refresh selection + intermediate rates in Session Profile Manager even on `48/60 Hz` displays (`HasMultipleRefreshRates`).
- **Default Compact Tray Menu, Appearance Hub & Mixed-DPI Circle Search:**
  - The slim, borderless **Styled Compact Tray Menu** (`StyledTrayMenuPopup`) is now enabled by default (switchable back to Classic Win32 in **Control Deck → Tools → Appearance & Tray...**), featuring in-place drill-down submenus with `← Back`, configurable & orderable quick header icons (up to 6 from 23 actions), a thin custom-themed scrollbar, unified crisp Autostart icon & accent checkmarks, and a smart live status/tips ticker (`0%` idle load).
  - Consolidated Theme, **8 neutral UI styles**, **12 full-bleed vector tray icons**, and tray menu options into the unified **Appearance & Tray** dialog (with 1-click *Defaults* reset); added **Programs & Apps**, **Live Mini-Monitor**, **Windows Quick Tools**, **PC Power**, and **Text Layout** sections to Tray Menu Constructor; updated **Disable all background activity** in *Tools* to stop background services cleanly without hiding Control Deck toggles; added event-driven **Window Layout Protection** (`0%` idle CPU) in *Experimental*.
  - Fixed mixed-DPI scaling (`150% + 200%`) in **Circle to Search** and **Live Region Translate**, plus an optional toggle in *Display* to capture **all connected monitors simultaneously** (defaults to the monitor under the cursor).
- **Camera Filter Detection (`honorcamera.dll` / `FRI-HXX`) & Early Tray Hover Fix:**
  - Dynamic CLSID resolution supports renamed `honorcamera.dll` (`Camera 1.0.0.38`), `CameraMuteController` detects `UVC-EnablePlatformDmft` shadowing legacy `CameraDeviceMftClsid` and explicitly writes `CameraDeviceMftCLSIDChain = ["{0E313280-3169-4F41-A329-9E854169634F}"]` to match official HONOR INF behavior, `ID 76` prefers latest release date when version is unknown, and early `NotifyIcon.MouseMove` startup `NullReferenceException` is fixed.

### Основные изменения (RU)
- **Надёжность, диагностика и защита при старте (`AtomicFileWriter`, `CfgMgr32`, `Shift`):**
  - Атомарная запись всех JSON-конфигов с автоматическим откатом на `.bak` (`AtomicFileWriter`), удержание **`Shift`** при запуске для пропуска автоприменения профилей/dGPU/разгона/цвета, защита от `ObjectDisposedException` при закрытии Пульта с дочерними окнами (`SafeModalOwner` + `ShowDialogSafe` + сохранение флага сбоя в безопасном режиме), пассивные коды PnP-ошибок dGPU (`Code 43 / 10 / 22 / ...`) без пробуждения `D3cold`, а также автосканирование Defender и `SLSA Build Provenance` в CI.
- **Макс. частота ядра dGPU (`NVML`), телеметрия `iGPU` и фикс `48 Гц`:**
  - Во вкладке **«Мощность»**, окне разгона и профилях явно обозначен **потолок максимальной частоты ядра dGPU** (`Авто` или `≤ 1200–2550 МГц`): при выборе потолка ручной разгон ядра (`+МГц`) автоматически блокируется и обнуляется, а при выключении видеокарты потолок сбрасывается.
  - В мини-мониторе и карточке трея для **AMD Radeon / Intel Arc/UHD** без прав администратора отображаются температура (`°C` через `D3DKMT`), загрузка (`%`), память (`ГБ`) и мощность (Вт).
  - Исправлен переход на минимальную частоту **48 Гц** (в `SetDisplayRefreshRate` снят старый фильтр `>= 59 Гц`, сбрасывавший на `60 Гц` на панелях `48/60/120 Гц`), а выбор частоты и промежуточных значений открыт в редакторе профилей также для панелей `48/60 Гц` (`HasMultipleRefreshRates`).
- **Компактное меню трея по умолчанию, «Оформление» и мультимониторный OCR:**
  - **Компактное стилизованное меню трея** теперь включено по умолчанию (переключение на классическое системное Win32 — в единой плитке **Сервис → Оформление и трей...**): подменю раскрываются на месте с кнопкой **«← Назад»**, тонкий скроллбар в цветах темы, до **6** настраиваемых значков шапки, **4** значка внизу с единой иконкой автозапуска и синими галочками, а также умная живая строка статусов (`0%` нагрузки в фоне).
  - В окне **«Оформление и трей»** собраны тема, **8** цветовых стилей, **12** чётких векторных иконок трея и быстрый возврат к стандарту; в **Конструктор трея** добавлены **5** новых секций; кнопка **«Отключить всю фоновую активность»** в «Сервисе» отключает службы без скрытия пунктов Пульта; в «Экспериментальном» добавлена **Защита раскладки окон**.
  - В **«Обведи и найди»** и **«Живом переводе»** исправлен масштаб на разномасштабных мониторах (`150% + 200%`), а во вкладке **«Экран»** добавлена опция захвата сразу **всех мониторов** (по умолчанию выключена — захватывается экран под курсором).
- **Драйвер камеры (`honorcamera.dll` / `FRI-HXX`) и раннее наведение трея:**
  - Поиск активного MFT-фильтра по CLSID поддерживает переименованный `honorcamera.dll` (`1.0.0.38`), исправлена привязка `CameraDeviceMftCLSIDChain` при активном `UVC-EnablePlatformDmft` (явно прописывается цепочка с `{0E313280-3169-4F41-A329-9E854169634F}`, как в штатном `oem48.inf`), определяется версия Extension-драйвера и дата релиза для `ID 76`, а также устранён `NullReferenceException` при раннем наведении мыши на иконку трея.

---

## MagicTray v1.6.1

Targeted compatibility and bugfix release for HONOR laptop model wildcard matching (e.g., AMD `FRI-HXX` / `BRN-HXX`), optional `HONOR OSD` discovery, camera driver branch prioritization, and soft camera mute (`multipinmft` MFT filter chain binding).

### Highlights (EN)
- **HONOR Driver Catalog & Optional `HONOR OSD` (`DriverUpdateService`):**
  - Generalized `WildcardModelPattern` so sub-series and suffix model codes (`FRI-HXX`, `FRI-HXX-PCB`, `BRN-HXX`, `FRI-GXXXA`, `BRN-FXXC`, etc.) automatically match their official HONOR support catalog entries without per-model hardcoding.
  - Added `HONOR OSD` (`componentID = 38`) to `ComponentCatalog` so it is queried directly from HOTA even when not yet installed (still displayed cleanly inside *3. Optional Drivers*).
  - Fixed camera package (`ID 76`) branch selection (`SelectBestPackageForComponent`) to prefer the branch matching the installed driver's major/minor family (e.g., `1.0.0.38` over legacy `1.5.5279.389`).
- **Soft Camera Mute (`F8`) & MFT Filter Chain Fix (`CameraMuteController` + `CameraSoftMuteSelfTest` + *Experimental*):**
  - Updated `ProbeMultipinChainDiagnostics` / `IsMultipinBoundToCameraInterface` to respect Windows FrameServer priority (`CameraDeviceMftCLSIDChain` overrides `CameraDeviceMftClsid`) and surface `MultipinChainShadowed=True` in diagnostics.
  - Added a reversible **Bind `multipinmft` in Camera MFT Chain** toggle under *Experimental → Camera & Audio* (backs up `CameraDeviceMftCLSIDChain` to `MagicTrayOrigMftChain` for 1-click restore / Reset all).
  - Updated the *Camera Soft Mute Self-Test* wizard to automatically test temporary `multipinmft` chain binding when shadowed and offer a one-click **Enable** button (reminding where to revert it in *Experimental*).

### Основные изменения (RU)
- **Подбор драйверов HONOR и необязательный `HONOR OSD` (`DriverUpdateService`):**
  - Обобщён шаблон моделей `WildcardModelPattern`, чтобы модели с буквой подсерии и суффиксами (`FRI-HXX`, `FRI-HXX-PCB`, `BRN-HXX`, `FRI-GXXXA`, `BRN-FXXC` и т.п.) автоматически находили свой каталог на сервере поддержки HONOR без ручного зашивания каждой модели.
  - Компонент `HONOR OSD` (`ID 38`) добавлен в `ComponentCatalog` для запроса напрямую у облака HOTA, даже если он не установлен (в списке по-прежнему находится в сворачиваемой секции *«3. Необязательные драйверы»*).
  - Исправлен выбор ветки драйвера камеры (`ID 76`): приоритет отдаётся ветке, совпадающей по мажорной/минорной версии с установленным драйвером (например, свежий `1.0.0.38` вместо устаревшего пакета `1.5.5279.389` от ArcSoft).
- **Мягкое отключение камеры (`F8`) и цепочка фильтров MFT (`CameraMuteController`, `CameraSoftMuteSelfTest`, «Экспериментальное»):**
  - Исправлена диагностика привязки `multipinmft.dll`: учтено правило Windows FrameServer, по которому непустой `CameraDeviceMftCLSIDChain` перекрывает `CameraDeviceMftClsid` (в отчёт диагностики выводится `MultipinChainShadowed=True`).
  - Во вкладке **«Экспериментальное → Камера и звук»** добавлен переключатель **«Подключить multipinmft в цепочку фильтров камеры»** с автоматическим сохранением исходной цепочки (`MagicTrayOrigMftChain`) и мгновенным откатом.
  - В **«Проверку мягкого отключения камеры»** добавлен автоматический тест подключения `multipinmft` (с обязательным откатом после теста) и кнопка быстрого включения результата с подсказкой, где опцию можно выключить.

---

## MagicTray v1.6.0

Major feature, stability, and UX release bringing per-user & portable storage, the upgraded **Live Telemetry Mini-Monitor** with non-intrusive ETW FPS & NVMe SSD monitoring, **Power & Noise Control 2.0** (Hygiene Wizard + Quick Health Check), **Auto-Scenarios 2.0**, unified **Tray Hover Card** & **Fn+ HUD Toast** icons, persistent reboot dGPU state, reliable ICC calibration, camera soft-mute self-test, and a cleaner modular project layout (`Core/`, `Hardware/`, `Interop/`, `Services/`, `UI/`, `Assets/`, `docs/`).

### Highlights (EN)
- **Live Telemetry Mini-Monitor (now in *Tools* / Hotkeys):**
  - True `UpdateLayeredWindow` per-pixel alpha rendering: background opacity (`0–100%`) fades ONLY the background while keeping text, text-pill backdrops, and the frametime graph 100% crisp in both normal and game overlay modes.
  - Safe non-injecting Windows `ETW` (`Microsoft-Windows-DXGI`) FPS / 1% Low / frametime graph (with a 1-click **Restart as Admin (UAC)** button inside Mini-Monitor Settings), passive `PDH` + NVMe (`IOCTL_STORAGE_QUERY_PROPERTY`) SSD temp & usage, Ping, CPU/GPU Tuning summary row, unified metric order (`°C → % → W → clocks/capacity`), and flashing red **THROTTLE / OVERHEAT** indicators (CPU ≥ 95°C, active GPU ≥ 86°C, RAM/SSD ≥ 70°C, Battery ≥ 45°C).
  - Borderless click-through Game Overlay toggled directly on the mini-monitor panel (`🎮`), with automatic exit actions added to the tray right-click menu and *Tools* tab.
- **Power & Noise Control 2.0, Hygiene Wizard & Quick Health Check:**
  - Simplified Noise Control UI (concise verdict + collapsible *Details*) paired with the **Hygiene & Telemetry Wizard** (strict allowlist for confirmed Intel/AMD/Windows telemetry services and looping scheduler tasks with 1-click *Disable all active* and rollback ledger) and **Hardware Quick Health Check** (battery wear, disk SMART, PnP errors, DDRS RAM sensors, and fan PWM without waking `D3cold` dGPU).
- **Multi-User & Portable Storage (`AppPaths`) + Auto-Scenarios 2.0:**
  - Isolated per-user configs and logs under `%LOCALAPPDATA%\MagicTray` plus portable mode (`--portable` or `MagicTray.portable` marker next to the executable).
  - Schedule triggers, compound `AND` rules (AC / Battery / External display), automatic game launcher exclusion, configurable `Alt+Tab` profile hold (`30–120s`), optional thermal GPU overclock reset (`85–92 °C`), and named session profile binding (restoring your prior profile when reconnecting AC).
- **Tray Hover Card, Fn+ HUD Toasts, Display & Hardware Fixes (v1.5.2–v1.6.0):**
  - Unified pixel-aligned GDI+ vector icons (CPU / GPU / Battery / Fan) on the main Tray Hover Card; fixed `ToastPopup` text-panel overlap hiding `Fn+` icons with polished theme-aware HUD icons.
  - Analog dGPU toggle (`ON/OFF`), optional reboot persistence for manual dGPU disable (`ReapplyDgpuDisableOnReboot`), automatic reset of cached GPU OC sliders when dGPU turns off, safe `HUNTER → Performance` transition before disabling dGPU, reliable user `.icc`/`.icm` persistence across sleep & display changes, soft camera mute self-test (`Media Foundation` + temporary BIOS assist fallback), HONOR driver catalog improvements (`hihonorcdn.com`), Circle-to-Search HiDPI `200%` fix + Open-in-Explorer Screenshots menu, and **Experimental Features** reorganized into **8 universal thematic groups**.

---

### Основные изменения (RU)
- **Мини-монитор телеметрии (перенесён в «Сервис» и в конструктор хоткеев):**
  - Попиксельная прозрачность через `UpdateLayeredWindow`: ползунок прозрачности меняет только фон карточки, оставляя текст, подложку текста (работающую в обоих режимах) и график кадров на 100% чёткими.
  - Безопасный счётчик `FPS / 1% Low` и график времени кадра без внедрения DLL в игры (через системный `ETW` Windows, с кнопкой перезапуска от администратора прямо в окне настроек), пассивный мониторинг **SSD** (`°C` и `%` через PDH + NVMe IOCTL), задержка **Ping**, строка **«Тюнинг»** (`CPU Turbo` + разгон `dGPU` / режим `iGPU`), единый порядок показателей (`°C → % → Вт → частота/объём`) и **мигающий красный сигнал троттлинга / перегрева** (CPU ≥ 95°C, активный GPU ≥ 86°C, ОЗУ/SSD ≥ 70°C, Батарея ≥ 45°C).
  - Игровой оверлей без рамки (клик сквозь) включается прямо на панели мини-монитора (`🎮`), а для удобного выхода автоматически появляются пункты в меню трея (ПКМ) и во вкладке **«Сервис»**.
- **Контроль потребления и шума 2.0, Чистка телеметрии и Диагностика узлов:**
  - Облегчённый интерфейс анализатора (краткий вердикт сверху, подробности под спойлером), **Мастер гигиены и телеметрии** (белый список Intel/AMD/Windows, кнопка **«Отключить всё активное»** и обязательный откат) и **Экспресс-диагностика узлов** (износ АКБ, SMART, ошибки PnP, датчики DDRS/ШИМ без пробуждения `D3cold`).
- **Многопользовательский / Portable-режимы и Автосценарии 2.0:**
  - Изолированные конфиги в `%LOCALAPPDATA%\MagicTray` для каждого пользователя Windows + `--portable` (`MagicTray.portable`).
  - Триггеры по расписанию, составные условия «И», исключение лаунчеров, удержание игрового профиля при `Alt+Tab` (30–120 с), аварийный сброс разгона при перегреве (85–92 °C) и выбор профилей по реальным названиям в Автоэкономии от батареи (с возвратом прошлого профиля от сети).
- **Карточка трея, значки `Fn+`, видеокарта, камера и «Экспериментальное» (v1.5.2–v1.6.0):**
  - Единые выровненные векторные значки (`CPU / GPU / Батарея / Кулеры`) в карточке трея; исправлено перекрытие значков `Fn+` в тостах (`ToastPopup`) и доработана их читаемость для тёмной и светлой тем.
  - Аналоговый тумблер `dGPU`, галочка сохранения отключения `dGPU` после перезагрузки, сброс ползунков разгона при отключении `dGPU`, плавный переход `HUNTER → Производительность` при выключении видеокарты без лишних окон UAC, сохранность пользовательских `.icc`/`.icm`-профилей, самопроверка мягкого отключения камеры, исправление масштаба 200% и меню папки скриншотов в «Обведи и найди», **8 универсальных вкладок** в «Экспериментальном» и структурирование репозитория (`Core/`, `Hardware/`, `Interop/`, `Services/`, `UI/`, `Assets/`, `docs/`).
