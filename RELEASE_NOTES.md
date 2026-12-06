## MagicTray v1.0.5

Critical battery charging safety fix for **Charge Turbo** across HONOR laptop generations.

### Highlights (EN)
- **Removed unsafe `0x1203` / `0x1303` Charge Turbo fallback:** On models where BIOS does not support `0x3406` / `0x3306`, falling back to `0x1203` / `0x1303` (battery protection group `0x03`) could interfere with EC charging thresholds and pause battery charging until a charge threshold (`0x1003`) was reapplied.
- **Verified `0x3406` / `0x3306` only + Auto-hide & Cache Migration:** MagicTray now exclusively uses `0x3406` / `0x3306`. If a model's BIOS rejects `0x3406`, `ChargeTurboSupported` is automatically set to `false` (including migrating stale cached protocol entries from `v1.0.0–v1.0.4`) and the Fast Charging toggle is cleanly hidden.

---

### Основные изменения (RU)
- **Удалён небезопасный запасной путь `0x1203` / `0x1303` для Charge Turbo:** на моделях, чей BIOS не поддерживает `0x3406` / `0x3306`, обращение к `0x1203` / `0x1303` (относящимся к группе порогов батареи `0x03`) могло блокировать зарядку аккумулятора контроллером EC до переприменения лимита заряда (`0x1003`).
- **Только проверенный протокол `0x3406` / `0x3306` и автоскрытие:** если BIOS ноутбука отклоняет `0x3406`, быстрая зарядка автоматически помечается неподдерживаемой и скрывается из интерфейса (с автоматической миграцией старого кэша от `v1.0.0–v1.0.4`).

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
