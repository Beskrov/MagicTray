## MagicTray v1.0.1

Bugfix, UI cleanup, and antivirus-cleanliness update based on early user feedback.

### Highlights (EN)
- **Fast Charging (`Charge Turbo`) fixed:** Switched primary HONOR BIOS WMI commands to `0x3406` (read) and `0x3306` (write) with fallback to legacy commands and readback verification.
- **Hide unsupported `Auto ALS`:** Automatically hides the Ambient Light Sensor keyboard backlight controls across the tray menu, Control Deck, and Backlight Hub on laptops without an ALS sensor.
- **Fixed modal dialog z-order:** Child dialogs such as *Official PC Manager Compatibility* now open cleanly in front of the always-on-top Control Deck instead of behind it.
- **Removed hardcoded `Fn+F9 → Wi-Fi` hijacking:** `F9` keeps its model-native hardware behavior (e.g. display projection switch on MagicBook X16 Plus 2024); Wi-Fi toggle remains available for custom hotkeys.
- **Cleaner tab layout:** Moved *Audio & Bluetooth* from the Display tab to Tools; removed duplicate *Fn-Lock* from Keyboard Backlight Hub (kept under Hotkeys).
- **Session Profile ↔ Graphics tab sync:** Opening *Graphics* now reflects live temporary CPU Turbo Boost and iGPU states applied by the active session profile with a clear override banner; profile CPU frequency cap increased to `6500 MHz` with clearer `0 = auto` guidance.
- **Battery charge limit sync:** Synchronized charge limit indicators across Deck and Power tabs, expanded EC/PC Manager threshold range matching, and added a warning when HONOR PC Manager may overwrite thresholds.
- **Universal Camera privacy toggle (`Fn+F8`):** Falls back to native Windows Camera Privacy (`ConsentStore\webcam`) on models without Honor's `ASvidDMFT` camera MFT driver.
- **Display Color Profiles (`ICC`):** Added `WcsSetUsePerUserProfiles` activation and clearer Windows ACM / ICC guidance on AMD and Intel displays.
- **Self-updater & Changelog:** Replaced `powershell.exe -EncodedCommand` elevation with native C# binary replacement (`--replace-app`) and added the in-app **Changelog** viewer in *Help & Battery*.

---

### Основные изменения (RU)
- **Исправлена быстрая зарядка (`Charge Turbo`):** переведены команды BIOS WMI на `0x3406` (чтение) и `0x3306` (запись) с проверкой состояния и поддержкой старых прошивок.
- **Скрытие неподдерживаемого «Авто ALS»:** на ноутбуках без датчика освещённости (например, Honor MagicBook X16 Plus 2024 AMD) переключатель ALS больше не показывается в меню трея, на Пульте и в окне подсветки.
- **Исправлен порядок окон (Z-order):** дочерние окна («Совместимость с PC Manager» и др.) больше не прячутся за закреплённым поверх всех окон Пультом.
- **Убрана ошибочная привязка `Fn+F9` к Wi-Fi:** клавиша `F9` больше не перехватывается (остаётся штатное поведение модели), переключение Wi-Fi доступно в настраиваемых хоткеях.
- **Порядок во вкладках:** звук и Bluetooth перенесены из «Экрана» во вкладку «Сервис», из настроек подсветки убран дубль `Fn-Lock` (остался в «Хоткеях»).
- **Синхронизация профилей со вкладкой «Графика»:** теперь «Графика» сразу показывает текущие временные режимы CPU и iGPU активного профиля с пояснением; потолок частоты CPU в редакторе профилей расширен до `6500 МГц` с подсказкой `0 = авто`.
- **Стабильность лимита заряда:** синхронизированы кнопки на вкладках «Пульт» и «Питание», добавлено распознавание порогов EC/PC Manager и предупреждение при запущенном HONOR PC Manager.
- **Универсальное отключение камеры (`Fn+F8`):** на моделях без фирменного MFT-драйвера камеры (`ASvidDMFT`) используется нативный переключатель приватности Windows.
- **Цветовые профили экрана (`ICC`):** включение пользовательских профилей через `WcsSetUsePerUserProfiles` и понятный статус `ACM / ICC` для AMD и Intel.
- **Автообновление без PowerShell и история версий:** убран вызов `powershell.exe -EncodedCommand` (чистая замена `.exe` средствами самого приложения) и добавлена кнопка **«История версий…»** в «Справке и батарее».

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
