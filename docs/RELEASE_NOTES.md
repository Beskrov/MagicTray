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
- **Живой мини-монитор телеметрии (перенесён в «Сервис» и в конструктор хоткеев):**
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
