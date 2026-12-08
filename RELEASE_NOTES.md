## MagicTray v1.4.4

Feature polish and usability release focused on **Standalone ↔ Lite (.NET 10) switching**, **HONOR OSD coexistence & fullscreen-safe corner HUD**, **clearer 5-Profile CPU/BIOS tuning**, and **passive iGPU memory / NVIDIA OC telemetry**.

### Highlights (EN)
- **Auto-Matching Updates & 1-Click Standalone ↔ Lite (.NET 10) Switch:**
  - App updates in **Drivers & BIOS** automatically download the matching flavor (`MagicTray-lite-net10.exe` ~2.3 MB vs standalone `MagicTray.exe` ~48 MB) with mandatory `SHA-256` verification.
  - Added a clickable switch link right under the `MagicTray` card: switch to **Lite (~2.3 MB)** (checks `.NET 10 Desktop Runtime (x64)` first and offers 1-click `winget` install or Microsoft's download page) or switch back to **Standalone (~48 MB)** anytime (e.g., for portable USB drives) while preserving all settings.
- **Fixed F7 (Mic) / F8 (Camera) with Standalone HONOR OSD & Compact Fullscreen-Safe Corner HUD:**
  - Detects standalone running `HONOR OSD` (`osdservice.exe` / `OSD_Daemon.exe`) even when HONOR PC Manager is uninstalled and cleanly yields hardware `F7`/`F8` events to prevent double-toggles (`!(!x) == x`), while keeping `Fn+F10–F12` in MagicTray.
  - When `HONOR OSD` is not installed, MagicTray replaces it cleanly (including corner status for `Fn+P` and `Fn+Space`) using a redesigned compact, translucent (`90%`), click-through (`WS_EX_TRANSPARENT` + `WM_NCHITTEST`), no-focus (`SW_SHOWNOACTIVATE`) corner HUD that updates in place on rapid clicks, avoids covering an open Control Deck, and never disrupts fullscreen games or video.
  - Removed the alarming red missing-OSD banner and reclassified HONOR OSD as optional (`ДОП.`).
- **Clearer 5-Profile CPU Tuning, Inactive Trigger Notice & BIOS HUNTER Fallback:**
  - Changing `CPU Turbo Boost` in the 5-Profile editor now auto-fills recommended `MHz`, `EPP`, and `Max %` values and displays a live **Effective CPU** summary explaining exact applied `powrprof` rules (`MHz > 0` takes priority over presets).
  - Added tooltips explaining **Gaming** (CPU cap + GPU OC to free shared thermal headroom) vs **Maximum (Work)** (uncapped CPU, no GPU OC), plus a live warning next to profile triggers whenever triggers are checked while global auto-switch is off.
  - Added graceful BIOS fallback from `HUNTER` / `Ultimate HUNTER` to **Performance** when importing profiles onto iGPU-only laptops or when a dGPU laptop's firmware/charger rejects `HUNTER`.
- **Passive iGPU Memory Pool, Vendor Control Panel Launcher & GPU OC Diagnostics:**
  - GPU tab and Graphics Hub now passively display real integrated GPU memory via `D3DKMT` (`KMTQAITYPE_GETSEGMENTSIZE` strictly on the active Intel/AMD display — zero NVIDIA `D3cold` wake, e.g. `128 MB fixed + up to 17.9 GB shared`) plus a quick launch button when **Intel Graphics Software**, **Intel Arc Control**, **Intel Graphics Command Center**, or **AMD Adrenalin** is installed.
  - Logged successful `NVAPI SetPstates20` overclock changes, added live `Oc=+core/+memMHz` status (only when dGPU is active, zero `D3cold` wake) to Diagnostics, invalidated the parent `dGPU` cache immediately after task-based dGPU enable/disable, and registered the privileged task on manual `--set-gpu-oc`.

---

### Основные изменения (RU)
- **Автоподбор типа сборки и переключение Автономная ↔ Лёгкая (`.NET 10`) в 1 клик:**
  - Обновление MagicTray через окно **«Драйверы и BIOS»** автоматически скачивает тот же вариант сборки (`MagicTray-lite-net10.exe` ~2,3 МБ или автономный `MagicTray.exe` ~48 МБ) с обязательной проверкой `SHA-256`.
  - Прямо под названием `MagicTray` добавлена ссылка переключения: на **лёгкую версию (~2,3 МБ)** (с проверкой `.NET 10 Desktop Runtime (x64)` и установкой через `winget` или сайт Microsoft) или обратно на **автономную (~48 МБ)** (удобно, чтобы скопировать на флешку) — все настройки полностью сохраняются.
- **Исправление `F7` (микрофон) и `F8` (камера) с HONOR OSD + новый компактный прозрачный HUD:**
  - MagicTray теперь распознаёт автономный драйвер `HONOR OSD` (`osdservice.exe` / `OSD_Daemon.exe`) даже без PC Manager и уступает ему `F7`/`F8`, полностью убирая двойное переключение, при этом `Fn+F10–F12` остаются в MagicTray.
  - Если `HONOR OSD` не установлен, MagicTray полностью заменяет его (включая уведомления для `Fn+P` и `Fn+Space`) компактным полупрозрачным (`90%`) сквозным уведомлением в углу (`WS_EX_TRANSPARENT` + `SW_SHOWNOACTIVATE`): не перехватывает фокус и клики в полноэкранных играх/видео, обновляется на месте при частых нажатиях и не перекрывает открытый Пульт.
  - Убран красный баннер «Установите OSD», сам компонент переведён в необязательные (`ДОП.`).
- **Понятные настройки CPU в 5 профилях, подсказка о триггерах и мягкий откат `HUNTER → Производительный`:**
  - Смена `CPU Turbo Boost` в редакторе профилей сразу подставляет рекомендуемые `МГц`, `EPP` и `%` и выводит живую строку **«Итог CPU»** с точными параметрами и правилом приоритета (`МГц > 0` важнее пресета).
  - Добавлены пояснения отличий **«Игровой»** (потолок CPU ради теплопакета GPU + разгон) от **«Максимум (Работа)»** (снятый потолок CPU без разгона GPU) и предупреждение под триггерами, если они отмечены при выключенной главной галочке автосценариев.
  - Если `HUNTER` не поддерживается ноутбуком (например, при импорте конфига на модель без dGPU) или отклонён BIOS/блоком питания, профиль автоматически пробует **«Производительный»**.
- **Реальный пул памяти встройки (`iGPU`), кнопка Intel/AMD-панели и разгон GPU в диагностике:**
  - Во вкладке GPU и хабе графики теперь пассивно отображается реальный пул памяти встройки через `D3DKMT` (только для активного Intel/AMD-экрана, без пробуждения спящей NVIDIA, например `128 МБ фикс. + до 17,9 ГБ динамически`) и кнопка быстрого запуска **Intel Graphics Software / Intel Arc Control / Intel Graphics Command Center / AMD Adrenalin** (показывается только если приложение установлено).
  - Успешное применение/сброс разгона `NVAPI SetPstates20` теперь пишется в лог и отображается в диагностике (`Oc=+90/+300MHz` при активной dGPU без пробуждения сна), добавлен сброс кэша dGPU перед шагом разгона в профилях и регистрация фоновой задачи при ручном `--set-gpu-oc`.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
