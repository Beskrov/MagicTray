## MagicTray v1.0.6

Driver/BIOS matching hardening (blocking store-demo `BIOS 9.00` & cross-model mismatches), closed-window HONOR PC Manager `Fn+F10` compatibility fix, restored Control Deck top/bottom tab labels, and a high-visibility orange tray update badge.

### Highlights (EN)
- **Driver & BIOS matching hardening:** Enforces hardware board-code matching so generic `"HONOR MagicBook"` strings never cross-match unrelated models, filters out store-demo BIOS packages (such as `BIOS 9.00` / `门店演示`) in favor of `(Service)` releases, checks package vendor against installed hardware (`Intel`/`Qualcomm`/`Realtek`/`MediaTek`/`AMD`), separates AMD `cat=631` sub-drivers from `Chipset`/`MEP`/`Intel PPM`, picks the highest version for `Windows Studio Effects (MEP)`, prefers onboard codecs for `Audio`, parses `CSME`/`Intel ME` and truncated version strings, and surfaces the matched catalog and package title in tooltips.
- **PC Manager `Fn+F10` compatibility when window is closed:** Detects background OSD daemons (`OSD_Daemon` / `osdservice`) and service processes whenever HONOR PC Manager is installed (while never misdetecting standalone `OSD`-only setups), preventing `Fn+F10` double-triggers in `Auto` mode and clarifying yield behavior in the compatibility dialog and Hotkeys tab.
- **Restored Control Deck top/bottom tab labels:** Dynamically sizes the horizontal tab bar to fit both the emoji icon and label text across Windows DPI scales (`100%`–`175%`).
- **Orange update indicators:** Adds a crisp 32-bit ARGB orange circular up-arrow badge before the tray menu's **"Update MagicTray"** item and matching bright orange button styling in the Control Deck header.

---

### Основные изменения (RU)
- **Надёжный подбор драйверов и защита от витринного `BIOS 9.00`:** жёсткая привязка по аппаратному коду платы исключает перекрёстное совпадение моделей по общей строке `"HONOR MagicBook"`, отфильтровываются витринные/демо прошивки BIOS (например, `BIOS 9.00` / `门店演示`) в пользу релизов `(Service)`, добавлена проверка производителя пакета (`Intel`/`Qualcomm`/`Realtek`/`MediaTek`/`AMD`), разделены поддрайверы AMD в категории чипсета (`cat=631`), исправлены версии `Windows Studio Effects (MEP)`, встроенного `Audio`, `CSME` и обрезанных строк версий, а в подсказках отображаются сопоставленный каталог HONOR и имя пакета.
- **Совместимость `Fn+F10` при закрытом окне HONOR PC Manager:** фоновые службы `OSD_Daemon` / `osdservice` и сервисные процессы теперь определяются при установленном PC Manager даже после закрытия его окна (без ложных срабатываний на ноутбуках только с отдельным `OSD`), исключая двойное срабатывание на `Fn+F10`; уточнены подсказки в окне совместимости и во вкладке «Хоткеи».
- **Восстановлены названия вкладок Пульта сверху и снизу:** высота горизонтальной панели вкладок рассчитывается по фактическому размеру двухстрочных кнопок с учётом масштаба DPI.
- **Оранжевые индикаторы обновления:** добавлен яркий оранжевый значок со стрелкой перед пунктом меню трея **«Обновить MagicTray»** и оранжевое выделение кнопки обновления в шапке Пульта.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
