## MagicTray v1.4.7

Quality-of-life update introducing **expandable & selectable Windows Clipboard History (`Win+V`) cards**, **true physical display resolution & per-monitor DPI diagnostics**, and the **restored Battery Limit `Off (100%)` button** on the main Control Deck tab.

### Highlights (EN)
- **Expandable & Selectable Clipboard History (`Win+V`):**
  - Clicking a long text card or its **Expand ▾** link now expands the full snippet in place without closing the flyout, switching to a selectable read-only text box (`Ctrl+C`, context menu, and **Copy selected**), while short snippets include a quick **`✂`** button for partial selection.
  - Eliminated open/expand flicker and lag (`WM_SETREDRAW`, cached downscaled image thumbnails, responsive 2-row HiDPI header) and fixed empty feeds on systems where WinRT requires foreground focus before reading clipboard history (with automatic `AccessDenied` retry and an inline **Refresh** button).
- **True Display Resolution & Per-Monitor DPI Diagnostics:**
  - **Copy diagnostics** and `--self-check` now capture each monitor's real physical resolution, refresh rate, and Windows scaling factor (e.g., `3072x1920@200%` instead of virtualized `100%`) using thread-scoped `PerMonitorV2`, `EnumDisplaySettingsW`, and `GetDpiForMonitor`.
- **Main Control Deck Battery Limit `Off (100%)` Restored:**
  - Restored the fourth battery charge limit button (**Off (100%)**) directly on the main **Deck** tab alongside Home (`70%`), Office (`90%`), and Travel (`95%`).
- **Multi-DPI Layout Hardening (`100%–200%`):**
  - Refined HiDPI sizing and spacing guards across `100%`, `125%`, `150%`, `167%`, `175%`, and `200%` scales in Russian, English, and Chinese.

---

### Основные изменения (RU)
- **Раскрытие и выделение текста в Истории буфера обмена (`Win+V`):**
  - Клик по длинной текстовой карточке или ссылке **«Раскрыть ▾»** теперь раскрывает полный текст прямо внутри карточки без закрытия окна — с обычным выделением фрагмента (`Ctrl+C`, контекстное меню и кнопка **«Копировать выделенное»**), а на коротких записях добавлена кнопка **`✂`** для частичного выделения.
  - Устранены дёргания и задержки при открытии/раскрытии (`WM_SETREDRAW`, кэш уменьшенных миниатюр, компактная двухстрочная шапка для HiDPI), а также исправлена пустая лента на системах, где `WinRT` требует фокус окна перед чтением буфера (добавлены автоповтор при `AccessDenied` и кнопка **«Обновить»**).
- **Реальное разрешение и масштаб экрана в диагностике:**
  - **«Скопировать диагностику»** и `--self-check` теперь фиксируют физическое разрешение, частоту обновления и системный масштаб каждого монитора (например, `3072x1920@200%` вместо виртуализированных `100%`) через поточное `PerMonitorV2`, `EnumDisplaySettingsW` и `GetDpiForMonitor`.
- **Возвращена кнопка «Выкл (100%)» на главной вкладке Пульта:**
  - Четвёртый режим ограничения заряда батареи снова доступен прямо на вкладке **«Пульт»** рядом с «Дом 70%», «Офис 90%» и «Дорога 95%».
- **Усилена адаптация интерфейса под HiDPI (`100%–200%`):**
  - Уточнены размеры кнопок и отступы в диалоговых окнах для масштабов `100%`, `125%`, `150%`, `167%`, `175%` и `200%` на русском, английском и китайском языках.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
