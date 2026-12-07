## MagicTray v1.4.2

Release focusing on **reliable AC refresh-rate & Auto Battery Saver restoration**, **live driver backup progress**, **non-modal Control Deck UX**, and **richer privacy-safe / optional Admin diagnostics**.

### Highlights (EN)
- **Bulletproof AC Refresh-Rate & Auto Battery Saver Restore:**
  - Fixed `PowerModes.Resume` overwriting `_lastAutoOnAc` on Modern Standby (S0ix) wake, which caused `165 Hz` / `120 Hz` to remain stuck at `60 Hz` after plugging the charger back in.
  - Added direct `WM_POWERBROADCAST` (`PBT_APMPOWERSTATUSCHANGE` + `GUID_ACDC_POWER_SOURCE`) handling and `OnDisplayResume()` evaluation.
  - Persisted `AutoBatteryRestoreState` in the registry across app restarts/reboots on battery, verified `ChangeDisplaySettingsEx` return codes with full `DEVMODE` fallback, and added an automatic 2.5s retry if the panel was still waking.
- **Live Driver Backup Progress Toast & Windows System Backup:**
  - Exporting drivers to `.zip` now displays a live progress toast (indeterminate animation while `pnputil` exports + package count, then percentage progress during ZIP packing) and auto-closes cleanly after ~3.5s showing the saved path.
  - Replaced the duplicate Clipboard button on the **Tools** tab with **System backup (Windows)...** (`Backup and Restore (Windows 7)`).
- **Control Deck, Tray Menu & Key Labels:**
  - Hotkey labels now format OEM/special keys cleanly (`` ` `` and `CapsLock` instead of raw `Oemtilde` / `Capital`).
  - Converted **Help & Contacts** into a modeless singleton window so it never freezes the Control Deck behind it; updated all Control Deck standalone/child tool launches to cleanly close or hide the Deck; softly highlighted **Help & Contacts** in Tools and the left rail.
  - Moved **Laptop Quick Shortcuts** (`Fn+P`, `Fn+Space`, `Fn+R`) into the **Hotkeys** tab, removed the keyboard backlight line from the tray hover tooltip, switched tray **Integrated GPU (iGPU)** directly to a 1-click submenu, and hid `HUNTER` from tray *More settings* by default.
- **Battery Calibration Tip & Optional Admin Diagnostics:**
  - Added a concise explanation of `BMS` capacity recalibration under `70% / 90%` charge limits in **Help & Contacts**.
  - Expanded privacy-safe diagnostics (`AutoPower`, `DRR`/`WinALS`/brightness, keyboard schedule, anonymized profile triggers & app-profile counts, `RecentEvents`) without serial numbers or personal paths, plus an optional **"Collect diagnostics as Administrator"** checkbox to query live HONOR BIOS/WMI sensors, scheduled task health, and NVIDIA service status.

---

### Основные изменения (RU)
- **Надёжное восстановление герцовки и «Автоэкономии от батареи» от сети:**
  - Исправлен баг пробуждения Modern Standby (`PowerModes.Resume`), из-за которого при подключении зарядки после сна экран оставался на `60 Гц`.
  - Добавлена прямая обработка `WM_POWERBROADCAST` (`PBT_APMPOWERSTATUSCHANGE` и `GUID_ACDC_POWER_SOURCE`), проверка при пробуждении экрана (`OnDisplayResume`), сохранение состояния отката в реестре между перезапусками и проверка результата `ChangeDisplaySettingsEx` с запасным перебором режима и автоповтором через `2,5 сек`.
- **Живой прогресс-бар бэкапа драйверов и бэкап системы Windows:**
  - Экспорт драйверов и ICC в `.zip` теперь идёт с живым прогресс-баром прямо во всплывающем уведомлении (счётчик пакетов, `%` упаковки и автоскрытие через `3,5 сек` с готовым путём).
  - Вкладка «Сервис» лишилась дубля кнопки «Буфер» (она уже есть в шапке) — на её месте теперь кнопка **«Бэкап системы (Windows)...»** («Резервное копирование и восстановление (Windows 7)»).
- **Удобство Пульта, меню трея и понятные клавиши:**
  - Человекочитаемые названия клавиш (`` ` (Ё) `` и `CapsLock` вместо `Oemtilde` и `Capital`).
  - Единое название **«Справка и контакты»**, немодальное окно без «заморозки» Пульта на фоне и мягкое голубое выделение кнопки.
  - «Быстрые команды ноутбука» перенесены в **Хоткеи**, пункт **«Встроенная графика (iGPU)»** в меню трея сразу переключается через подменю, `HUNTER` скрыт из «Доп. настроек» по умолчанию, а из всплывашки трея убрана лишняя строка подсветки клавиатуры.
- **Подсказка по калибровке батареи и диагностика с опцией прав администратора:**
  - В окне «Справка и контакты» добавлена справка по редкой калибровке батареи при постоянных лимитах `70% / 90%`.
  - Отчёт «Скопировать диагностику» дополнен безопасными параметрами новых функций и последними событиями питания из лога (без серийных номеров, имён программ и путей), а галочка **«Собирать диагностику с правами администратора»** позволяет по желанию приложить живой опрос датчиков BIOS/WMI, статус фоновой задачи и службы NVIDIA.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
