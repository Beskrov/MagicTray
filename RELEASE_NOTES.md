## MagicTray v1.0.2

Update visibility, multi-laptop color profile safety, AMD CPU power plan reliability, and 14" 1200p Control Deck layout polish.

### Highlights (EN)
- **Soft Background Update Alerts (Startup + Every 24h):** Enabled `ApplicationUpdateWatcher` on startup (checks 5s after launch and then every 24h via GitHub Releases), showing an icon badge, a `⬆ Update MagicTray to v…` tray menu item, and a clickable `⬆ v…` button in the Control Deck header.
- **Hide Built-in `LHC90E2` Profiles on Other Panels:** Built-in `LHC90E2` ICC presets are now hidden and blocked on non-matching panels (and excluded from backups); custom `.icc/.icm` profiles, EDID base profile generation, and Intel EDID 3D LUT (on Intel iGPU laptops) remain available.
- **AMD Ryzen CPU & WMI Audit Fix:** Made hybrid-core `PROCFREQMAX1` writes best-effort so `PowerSetActiveScheme` reliably commits temporary profile CPU caps and Turbo Boost policies on homogeneous AMD Ryzen CPUs; also preserved HONOR WMI presence detection when non-admin access hits WMI `AccessDenied`.
- **14" 1920×1200 Control Deck & `Fn+F10–F12` Visibility:** Adjusted base Deck geometry (`596×596` / `712×596`), stacked the header title/telemetry into two lines, unified card widths without horizontal scrollbars, and moved HONOR `Fn+F10–F12` remapping above custom hotkeys (with a clear explanation on non-HONOR models).

---

### Основные изменения (RU)
- **Мягкая проверка обновлений (при запуске и раз в 24 часа):** включена фоновая служба `ApplicationUpdateWatcher` (проверка через 5 сек после старта и далее раз в сутки). При выходе релиза появляются точка на иконке, пункт `⬆ Обновить MagicTray до v…` в меню трея и кнопка `⬆ v…` в шапке Пульта.
- **Скрытие встроенных профилей `LHC90E2` на других матрицах:** на ноутбуках с иной матрицей (и без Intel 3D LUT) встроенные пресеты от `LHC90E2` полностью скрыты в меню, Пульте, окне дисплея и не добавляются в бэкап; доступны ваши `.icc/.icm` и генератор базовых профилей по EDID.
- **Исправление планов питания на AMD Ryzen и проверки WMI:** запись индекса `PROCFREQMAX1` (гибридные ядра Intel) переведена в необязательную (`best-effort`), благодаря чему `PowerSetActiveScheme` всегда срабатывает на однородных процессорах AMD Ryzen; также исправлено определение `OemWMIMethod` при ограничении прав доступа (`AccessDenied`).
- **Удобный Пульт на 14" 1920×1200 и видимость `Fn+F10–F12`:** переработана геометрия (`596×596` / `712×596`), шапка сделана двухстрочной, выровнены ширины карточек и кнопок без горизонтальной прокрутки, а настройка `Fn+F10–F12` поднята над пользовательскими хоткеями.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
