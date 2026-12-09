## MagicTray v1.5.0

Major feature & polish release introducing the grouped **Experimental Hub** (with Safe Mode crash recovery), **Control Deck Constructor**, clean **Tray Menu Constructor 2.0** defaults, **F8 Camera & HONOR / HUAWEI Compatibility** improvements, **ALS Keyboard Backlight** refinements, and **v1.4.8 HiDPI & Lite auto-update fixes**.

### Highlights (EN)
- **Experimental Hub & Crash-Safe Mode Recovery:**
  - Grouped borderless-tab window (with default-ON **"Hide unsupported on this laptop"** filter) for untested, risky, or niche functions: **Desktop / KVM Station** (prevent AC `S4` hibernate, daily RTC wake schedule, USB HID wake arming), **Temporary BIOS Model Spoof** for soft camera mute under `multipinmft.dll`, **Extended dGPU Overclock Limits** (reasonable per-GPU series caps with a mandatory **3-second risk confirmation** dialog), **Extended `Fn+` Triggers & Multi-Action Chains** (`OemWMIEvent`, live key capture, optional `WH_KEYBOARD_LL` for `F3–F6`, supporting chained actions per press), **Fan Dust Cleaning** & **Fan Curves** (`0x02 0x19` with hard temperature floors & 100% override), **Auto-Disable Touchpad on External Mouse**, **HID Touchscreen Toggle**, **Force-Enable UI / WMI `EcoQoS` Throttling** (fast UI & WMI/Fn thread responsiveness is now ON by default), **Legacy Backlight WMI**, **BIOS Display Brightness step**, **Office OEM license repair**, and **Core Isolation (`VBS / HVCI`)**.
  - Unexpected shutdowns automatically prompt to restart in **Safe Mode** with all experimental features temporarily paused.
- **Control Deck, Game Auto-Profile OC, Admin Shortcut & Searchable Hotkeys:**
  - Main **Deck** battery controls now match the **Power** tab (`40–70%`, `70–90%`, `95–100%`, `Off 100%`) and add **100% once** directly to the main tab; **Game / App Auto-Profiles (`.exe`)** now support automatic **dGPU Core/Memory Overclock** presets with safe `D3cold`-aware restoration; the header shield button (**🛡**) now includes a menu to **Create Admin Shortcut** on the Desktop / Start Menu.
  - **Control Deck Constructor** lets you toggle cards and pin any of **92** supported actions (including `[⚠ Exp.]` shortcuts) with search and added-item filters; **Fn+ & Hotkey action pickers** now feature alphabetical sorting and live search, and **Blackout Curtain / Display Off** eliminates white flash and mixed-DPI jitter across multi-monitor setups.
  - **Tray Menu Constructor** covers all **50** app features (newly added features stay Hidden by default until you pin them; unsupported hardware features collapse at the bottom).
- **Camera (F8), HONOR / HUAWEI Compatibility & Optional Drivers:**
  - Safe soft camera mute is default (`HUAWEI ASvidDMFT` auto-detected alongside `multipinmft`), with optional PnP hard disable (`F8`), live `HONOR OSD` sync, and clean ignoring of leftover timestamped OSD files after uninstall.
  - Conflicting software dialog lists official uninstallers even when only `HONOR / HUAWEI OSD` services remain installed.
  - Collapsible **Optional Drivers** section in **Drivers & BIOS** (`HONOR OSD`, `Studio Effects`, `Intel TXT`) excluded from top counts and **Update all**, plus zero-stutter scrolling and **Unified Backup & Restore**.
- **ALS Keyboard Backlight, HiDPI Crash Fix & Lite Build Updates:**
  - Fixed `COM STA` ALS sensor warmup, lid-close shutoff race, hotkey sync (`Fn+Space` / custom hotkeys), `Weak`/`Strong` target persistence for Auto ALS, `Auto ALS` uncheck on `Off`, and strict threshold evaluation on enable (plus tightened `≤ 5 lux` / `12 lx` off hysteresis).
  - Fixed a HiDPI crash when opening the 5-profile editor (`WorkingArea` clamp) and fixed self-updates on `MagicTray-lite-net10.exe` (with `.NET 10 Desktop Runtime` verification & self-healing so Lite never gets overwritten by the ~48 MB build).

---

### Основные изменения (RU)
- **Раздел «Экспериментальное» и Безопасный режим:**
  - Отдельное окно со сгруппированными категориями и галочкой **«Скрывать неподдерживаемые на этом ноутбуке»** (включена по умолчанию) для непроверенных, рискованных и специфических опций: **Системник / KVM-станция** (запрет `S4` от сети, пробуждение по расписанию, USB HID), **временная подмена имени модели BIOS** для мягкого отключения камеры `multipinmft.dll`, **разумные повышенные пределы разгона `dGPU`** (с жёстким предупреждением и **3-секундной задержкой** подтверждения), **расширенные `Fn+` триггеры и цепочки из нескольких действий** (`OemWMIEvent`, живой захват кодов ноутбука, опциональный `WH_KEYBOARD_LL` для `F3–F6`), **продувка от пыли** и **кривая вентиляторов** (`0x02 0x19` с температурными предохранителями), **автоотключение тачпада при внешней мыши**, **сенсорный экран (`HID`)**, принудительный возврат замедления **`EcoQoS`** (ускоренный UI и потоки `WMI`/`Fn` теперь включены по умолчанию), старые коды подсветки, шаг яркости `BIOS`, восстановление **Office OEM** и изоляция ядра **`VBS / HVCI`**.
  - При аварийном закрытии программы предусмотрен перезапуск в **Безопасном режиме** с отключением экспериментальных функций.
- **Пульт, разгон в Автопрофилях, поиск в хоткеях и Чёрная шторка:**
  - На главной вкладке **Пульт** кнопки заряда теперь показывают точные диапазоны (**Дом 40–70%**, **Офис 70–90%**, **Дорога 95–100%**, **Выкл 100%**) и кнопку **«До 100% один раз»**; в **Автопрофилях игр (`.exe`)** добавлен авторазгон **dGPU (`Core / Mem` МГц)** с безопасным откатом при выходе и учётом сна `D3cold`; значок щита (**🛡**) в шапке Пульта открывает меню перезапуска с правами администратора и **создания ярлыка (Админ)** на Рабочий стол / в «Пуск».
  - **Конструктор пульта** позволяет скрывать/показывать карточки и закреплять любые из **92** действий (включая `[⚠ Эксперим.]`, с поиском и фильтрами добавленных пунктов); во всех выпадающих списках **выбора действий `Fn+` и хоткеев** появились алфавитная сортировка и живой поиск, а **«Чёрная шторка» / выключение экрана** работают плавно без белого мигания и дёрганий на нескольких мониторах.
  - **Конструктор меню трея** объединяет все **50** функций приложения (новинки по умолчанию скрыты, неподдерживаемые пункты свёрнуты внизу).
- **Камера (F8), совместимость HONOR / HUAWEI и Необязательные драйверы:**
  - По умолчанию используется безопасный мягкий режим (`HUAWEI ASvidDMFT` и `multipinmft`), синхронизация с `HONOR OSD` и опциональное жёсткое `PnP`-отключение; исправлено ложное определение удалённого `OSD` по оставшимся файлам деинсталлятора с датами.
  - В центре драйверов добавлен сворачиваемый блок **«Необязательные драйверы»** (`HONOR OSD`, `Studio Effects`, `Intel TXT` не попадают в счётчик и в «Обновить всё»), убраны рывки прокрутки, добавлено окно **«Бэкап и восстановление»**.
- **Автоподсветка (ALS), исправление HiDPI-вылета и лёгкая сборка:**
  - Исправлен прогрев `ALS`, закрытие крышки, немедленная строгая проверка порога при включении **Авто ALS**, сужен верхний порог для **`≤ 5 лк`** (`12 лк`), добавлена синхронизация с `Fn + Пробел` и хоткеями, выбор `Слабая`/`Сильная` задаёт уровень Авто ALS, а `Выкл` снимает галочку.
  - Исправлен вылет редактора 5 профилей на `HiDPI`-экранах (`Math.Clamp`) и автообновление лёгкой сборки **`MagicTray-lite-net10.exe`**.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
