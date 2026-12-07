## MagicTray v1.2.0

Feature & compatibility milestone: adds **HUAWEI MateBook** support, **universal Windows laptop power & display tools** (Modern Standby S0→S4 hibernation protection, Windows Battery Saver presets, soft GPU/display audio reset), clearer **PC Manager compatibility UX**, and cleaner BIOS probe diagnostics.

### Highlights (EN)
- **HUAWEI MateBook Support:**
  - Dedicated `HONOR` / `HUAWEI` / `Windows` vendor detection while keeping full hardware archetypes (`FlagshipIntelIgpu`, `AmdIgpu`, `FlagshipNvidiaDgpu`, `ClassicIntelIgpu`) for Huawei MateBooks via shared ACPI-WMI.
  - **HUAWEI HOTA Driver & BIOS Updates:** routes update checks on Huawei laptops to official regional Huawei HOTA endpoints (`update-drru` / `update-dre` / `update-dra` / `update-drcn`) and validates official Huawei download hosts.
  - **HUAWEI PC Manager 14 Compatibility:** recognizes `MateBookService`, `HwSettings`, `FreeTouchUI`, `HwMdcCenter`, `HwDistributedMainService`, `HwSmartAudio`, and `MBAMessageCenter_honor` alongside legacy processes.
- **Universal Windows Tools (work on HONOR, HUAWEI, and ANY Windows 10/11 laptop):**
  - **Sleep → Hibernate (`S0→S4`) Battery Guard** (*Power tab*): automatically transitions from Modern Standby to Hibernate on battery (`Off / 30 min / 1 h / 2 h`) to stop backpack overheating and overnight battery drain.
  - **Windows Battery Saver Presets** (*Power tab*): 1-click auto-activation threshold (`Off / 20% / 30% / Always on DC`).
  - **Soft GPU & Display Audio Reset** (*Tools → Audio & Bluetooth*): runs `Win+Ctrl+Shift+B` safely inside the Control Deck to recover frozen HDMI/USB-C monitor audio or display glitches without rebooting.
- **PC Manager Auto Mode & Diagnostics Polish:**
  - Clarified Auto compatibility label (*"Auto (yield when PC Manager is installed/active)"*) and added a 1-click **Switch to Full Control** button directly on the **Hotkeys** tab whenever `Fn+F10–F12` are yielded.
  - One-time BIOS capability probes rejected with firmware code `1` now log cleanly as `[INFO]` instead of cluttering `RecentErrors`, and non-`LHC90E2` panels report `Preset=Hidden (non-LHC90E2)` in diagnostic reports.

---

### Основные изменения (RU)
- **Поддержка ноутбуков HUAWEI MateBook:**
  - Раздельное определение бренда (`HONOR` / `HUAWEI` / `Windows`) с сохранением полноценных аппаратных профилей для MateBook (общий интерфейс BIOS ACPI-WMI).
  - **Драйверы и BIOS HUAWEI (HOTA):** на ноутбуках Huawei проверка и загрузка обновлений автоматически маршрутизируется через официальные региональные серверы Huawei (`update-drru` / `update-dre` / `update-dra` / `update-drcn`).
  - **Совместимость с HUAWEI PC Manager 14:** добавлено распознавание актуальных процессов и служб (`MateBookService`, `HwSettings`, `FreeTouchUI`, `HwMdcCenter`, `HwDistributedMainService`, `HwSmartAudio`).
- **Универсальные инструменты для любых ноутбуков Windows 10/11 (работают на HONOR, HUAWEI и всех других марках):**
  - **Защита батареи во сне — «Гибернация во сне (S0→S4)»** (вкладка *«Питание»*): перевод из современного сна Modern Standby в гибернацию от батареи (`Выкл / 30 мин / 1 ч / 2 ч`), чтобы ноутбук не разряжался и не грелся в рюкзаке.
  - **Экономия заряда Windows** (вкладка *«Питание»*): быстрые пресеты порога включения (`Выкл / 20% / 30% / Всегда`).
  - **«Сброс видео / звука экрана»** (вкладка *«Сервис» → «Звук и Bluetooth»*): безопасный мягкий перезапуск видеодрайвера (`Win+Ctrl+Shift+B`) без закрытия Пульта — оживляет пропавший звук на мониторах по HDMI/USB-C.
- **Понятная совместимость с PC Manager и чистая диагностика:**
  - Режим **«Авто»** честно подписан как **«Авто (уступать при наличии PC Manager)»**, а прямо во вкладке **«Хоткеи»** при активном уступании клавиш появилась кнопка в 1 клик **«Включить полный контроль (с риском дублей)»**.
  - Разовые проверки неподдерживаемых команд BIOS (код 1) больше не засоряют `RecentErrors` как `[ERROR]`, а в отчёте на других матрицах корректно указывается `Color: Preset=Hidden (non-LHC90E2)`.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
