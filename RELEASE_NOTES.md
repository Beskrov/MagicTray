## MagicTray v1.0.4

Cleaner AMD/HONOR Driver Manager list, unified Keyboard & Hotkeys tray group, and Circle to Search on `Fn+F10–F12`.

### Highlights (EN)
- **Clean Driver Manager List:** Intel-only slots (`ME`, `SerialIO`, `DPTF`, `PPM`, `TXT`, `ISST`, `iPMT`) are omitted on AMD laptops; empty catalog placeholders (`0`) without server-offered packages are no longer shown (real unknown Windows devices with error `28` remain visible); and `HONOR PC Manager` packages/categories are excluded.
- **Hotkeys in «Keyboard & Backlight» Tray Group:** Custom Hotkeys, `Fn+F10–F12` remapping, and a direct link to the Hotkeys tab in Control Deck now live inside **Keyboard & Backlight** by default on HONOR laptops (avoiding extra clutter in *More settings*).
- **Circle to Search (`OCR`) on `Fn+F10–F12`:** Added *Circle to Search (screen OCR & search)* as a selectable action for hardware `Fn+F10`, `Fn+F11`, and `Fn+F12` keys.

---

### Основные изменения (RU)
- **Чистый список в окне драйверов:** на ноутбуках AMD убраны сугубо Intel-компоненты (`ME`, `SerialIO`, `DPTF`, `PPM`, `TXT`, `ISST`, `iPMT`), скрыты пустые шаблонные строки без пакетов на сервере HONOR (реальные неопознанные устройства с ошибкой `28` остаются видны), а `HONOR PC Manager` полностью исключён из списка драйверов.
- **Хоткеи в группе «Клавиатура и подсветка»:** «Пользовательские хоткеи…», `Fn + F10 / F11 / F12` и быстрый переход на вкладку «Хоткеи» перенесены в подменю «Клавиатура и подсветка» по умолчанию.
- **«Обведи и найди (OCR)» на `Fn+F10–F12`:** добавлена возможность назначить запуск распознавания текста с экрана прямо на `Fn+F10`, `Fn+F11` или `Fn+F12`.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
