## MagicTray v1.1.0

Major feature update: **Text Layout Switcher (`RU ↔ EN`) & Case / CapsLock Fixer** (hotkey-only, zero keylogging, unassigned by default), plus **GitHub update check rate-limit fallback**, **HONOR OSD priority & missing-OSD warnings**, and **passive disabled-NVIDIA / ISH / GNA driver detection**.

### Highlights (EN)
- **Text Layout Switcher (`RU ↔ EN`) without background keylogging:**
  - Converts selected mistyped text (`ghbdtn, vbh!` ↔ `привет, мир!`, `руддщ` ↔ `hello`, punctuation and mixed words preserved) via a global hotkey (unassigned by default; supports `Ctrl/Alt/Shift + key` or standalone `Pause/Break`, `ScrollLock`, `Insert`, `F1–F24`).
  - **Auto-switch keyboard layout:** Optionally switches the active window's input language to match the converted text so you can keep typing immediately.
  - **Smart last-word fallback:** If nothing is selected, MagicTray selects the previous word (`Ctrl+Shift+←`) and converts it automatically.
  - Clipboard contents are preserved cleanly without polluting Windows Clipboard History.
- **Accidental CapsLock Fix & Case Cycling:**
  - Separate hotkey fixes inverted CapsLock and cycles selected text through `Sentence case → lowercase → UPPERCASE` (also unassigned by default; configurable in **Control Deck → Hotkeys** or Custom Hotkeys).
- **GitHub Update Check Rate-Limit Fallback:**
  - Automatically falls back to `github.com/.../releases/latest` + `SHA256SUMS.txt` verification whenever `api.github.com` returns `403` / `429` rate limit errors.
- **HONOR OSD & Driver Manager Improvements:**
  - Elevated **HONOR OSD (Hotkeys & On-Screen Display)** to **CORE** priority, merged duplicate OSD entries, and added clear contextual warnings across Driver Manager, Hotkeys tab, Help & Battery, and diagnostics when OSD is missing on a HONOR laptop.
  - Passively detects the installed **NVIDIA** driver version even when the discrete GPU is turned off (without waking `D3cold`), and recognizes **Intel ISH** and **Intel GNA** drivers.

---

### Основные изменения (RU)
- **Перевод раскладки выделенного текста (`RU ↔ EN`) без фоновой слежки:**
  - Мгновенно переводит выделенный текст, набранный не на том языке (`ghbdtn` ↔ `привет`, `руддщ` ↔ `hello`, с учётом знаков препинания и смешанных слов) по вашей горячей клавише.
  - **Автопереключение языка окна:** после перевода раскладка в активном окне сама переключается на нужную, чтобы можно было сразу продолжить печатать (можно отключить галочкой).
  - **Умное исправление последнего слова:** если вы забыли выделить текст, MagicTray сам выделит последнее слово перед курсором (`Ctrl+Shift+←`) и исправит его.
  - Прежнее содержимое буфера обмена аккуратно сохраняется и восстанавливается без засорения Истории буфера обмена Windows.
- **Исправление случайного `CapsLock` и смена регистра текста:**
  - Отдельная горячая клавиша исправляет текст вида `пРИВЕТ МИР → Привет мир` и далее переключает регистр по кругу (`Привет мир → привет мир → ПРИВЕТ МИР`).
  - По умолчанию оба хоткея **не назначены** — при желании задаются во вкладке **«Хоткеи»** Пульта (или в пользовательских хоткеях; можно назначить даже одиночную клавишу `Pause/Break`). Никаких перехватчиков нажатий в фоне (`0%` слежки).
- **Обход ограничений GitHub при проверке обновлений:**
  - При ошибке `403 (rate limit exceeded)` на основном сервере API программа автоматически проверяет свежий релиз через веб-страницу GitHub и сверяет контрольную сумму по `SHA256SUMS.txt`.
- **Повышенная важность `HONOR OSD` и подсказки, если он не установлен:**
  - Драйвер **`OSD` (Горячие клавиши и индикаторы)** поднят в категорию **ОСНОВНОЙ**, дубли в списке склеены, а на ноутбуках HONOR без `OSD` теперь показывается понятное предупреждение, какие клавиши (`Fn+P`, `Fn+F7/F8`, экранные значки, `Fn+F10–F12`) зависят от этого компонента.
- **Определение выключенной видеокарты NVIDIA, `Intel ISH` и `GNA`:**
  - Версия драйвера NVIDIA читается пассивно из реестра без пробуждения видеокарты, а `Intel ISH` и `Intel GNA` корректно определяются со своими версиями.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
