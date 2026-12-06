## MagicTray v1.1.3

Patch release: disables Windows event profile scenarios (`ProfileScenariosEnabled`) by default on **all laptops** (including iGPU-only models without a discrete GPU), preventing unexpected automatic switching between **Battery (Office)** and **Maximum (Work)** on charger plug/unplug unless explicitly enabled by the user.

### Highlights (EN)
- **No more silent AC/battery profile switching on iGPU-only laptops:**
  - Previously, fresh installs on laptops without a discrete NVIDIA GPU silently enabled event-driven scenarios by default, which caused **Battery (Office)** and **Maximum (Work)** profiles to activate automatically on charger unplug/plug even when **Auto mode (AC/Battery)** was off and no profile was selected.
  - Event scenarios are now **disabled by default on all laptops**. Preconfigured profile triggers remain ready in **Control Deck → ⚙ (5 Profiles & Scenarios)** if you explicitly choose to enable automatic scenarios.
- **Included from `v1.1.2` (if updating from `v1.1.1` or earlier):**
  - Automatic BIOS capability cache reset whenever a new BIOS version is detected (including a one-time re-check if BIOS was already updated beforehand).

---

### Основные изменения (RU)
- **Отключено неожиданное автопереключение профилей на ноутбуках без дискретной видеокарты:**
  - Ранее при чистом запуске на ноутбуках только со встроенной графикой (без дискретной NVIDIA) автоматически включались событийные сценарии Windows: при отключении или подключении зарядки активировались профили **«От батареи (Офис)»** и **«Максимум (Работа)»**, даже если «Авторежим (Сеть/Батарея)» был выключен и активный профиль не выбирался.
  - Теперь событийные сценарии по умолчанию **выключены на всех ноутбуках** и работают только после ручного включения в **Пульте → ⚙ (Редактор 5 профилей и сценариев)**. Готовые привязки триггеров в шаблонах сохранены на случай, если вы сами захотите их включить.
- **Также включено из `v1.1.2` (при обновлении с `v1.1.1` или более ранней версии):**
  - Автоматический сброс сохранённых проверок возможностей BIOS при обновлении прошивки (включая разовую перепроверку, если BIOS был обновлён раньше).

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
