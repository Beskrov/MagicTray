## MagicTray v1.0.7

Helpful out-of-the-box `Fn+F10 / F11 / F12` defaults (for systems without HONOR PC Manager), an **"Open MagicTray Control Deck"** action, a plain-language changelog, a tidier Help & Battery window with GitHub Issue reporting, and richer privacy-safe diagnostics.

### Highlights (EN)
- **Out-of-the-box `Fn+F10 / F11 / F12` defaults (safe for upgrades):** Unconfigured keys now default to **Fn+F10 → Open MagicTray Control Deck**, **Fn+F11 → Circle to Search**, and **Fn+F12 → Snipping Tool** (those keys otherwise do nothing when HONOR PC Manager is removed). Any existing user settings — including explicitly setting a key to *Off* — are preserved untouched.
- **New "Open MagicTray Control Deck" hotkey action:** Added directly to the `Fn+F10–F12` action list (and available alongside custom Win32 hotkeys).
- **Plain-language Changelog:** Rewrote all version history entries (`1.0.0`–`1.0.7`) in simple, everyday language without low-level technical jargon.
- **Highlighted "Help & Battery..." in the tray menu:** Added a clean blue info badge in front of *"Help & Battery..."* so it is quick to spot.
- **Cleaner "Help & Battery" & Control Deck Tools tab:** Combined Export and Import into a single **Export / Import settings…** button, moved **Admin shortcut...** into the Control Deck's **Tools** tab, and added a prompt to open GitHub Issues right after copying diagnostics.
- **Richer privacy-safe diagnostics:** Added board model, BIOS version, HONOR board IDs (`DeviceTypeEx` / `CVersion`), display scaling & refresh range, compatibility state, and sanitized recent error lines — still with zero serial numbers, zero personal paths, and without waking a sleeping dGPU.

---

### Основные изменения (RU)
- **Полезные действия по умолчанию для `Fn+F10 / F11 / F12` (с сохранением настроек при обновлении):** у пользователей, которые ещё не настраивали эти кнопки, теперь сразу работают **Fn+F10 → Открыть Пульт MagicTray**, **Fn+F11 → Обведи и найди**, **Fn+F12 → Ножницы** (без фирменной программы HONOR эти клавиши иначе не работают). Уже сохранённые настройки — включая явный выбор *«Выкл»* — не перезаписываются.
- **Новое действие «Открыть Пульт MagicTray»:** добавлено в выбор для кнопок `Fn+F10–F12` (также доступно в пользовательских горячих клавишах).
- **Понятная история обновлений:** вся история версий (`1.0.0`–`1.0.7`) переписана простым человеческим языком без сложных технических терминов.
- **Выделенный пункт «Справка и батарея…» в меню трея:** добавлен аккуратный голубой значок и разделитель, чтобы нужный раздел сразу бросался в глаза.
- **Порядок в окне «Справка и батарея» и во вкладке «Сервис» Пульта:** экспорт и импорт объединены в одну кнопку **«Экспорт / импорт настроек…»**, создание ярлыка с правами администратора перенесено во вкладку **«Сервис»** Пульта, а после копирования диагностики приложение предлагает сразу открыть страницу GitHub для создания темы о проблеме.
- **Расширенный отчёт диагностики:** добавлены модель платы, версия BIOS, идентификаторы платы HONOR, разрешение и масштаб экрана, статус совместимости и последние ошибки журнала (с маскировкой имени пользователя, без серийных номеров и без пробуждения спящей дискретной видеокарты).

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
