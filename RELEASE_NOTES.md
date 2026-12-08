## MagicTray v1.4.8

Focused bugfix release ensuring **keyboard backlight `"Never"` timeout (`0 s`)** persists across the BIOS EC controller, wake/resume, startup, and manual `Fn + Space` toggles.

### Highlights (EN)
- **Keyboard Backlight BIOS EC Timeout Sync (`Never` / `0s` Fix):**
  - Selecting **Never** (or any timeout) in **Keyboard Backlight Hub → Idle timeout** or **Smart Backlight → Software idle timeout** now writes the hardware timeout (`0x00001106`) to BIOS EC immediately instead of leaving the 60-second hardware default active.
  - Automatically migrates any previously saved `Never` (`0 s`) preference from `SmartBacklightIdleSeconds` into `KeyboardBacklightTimeout`, keeps the EC timeout at `0 s` when mouse/touchpad wake is enabled, adds missing `--set-keyboard-backlight-state` UAC fallback handling, and reinforces the configured timeout at startup, display wake, lid open, schedule turns, and manual `Fn + Space` toggles.

---

### Основные изменения (RU)
- **Исправлено гашение подсветки клавиатуры через 1 минуту при выбранном «Не выключать»:**
  - Выбор **«Не выключать»** (и любого другого времени) в окне **«Подсветка клавиатуры... → Гасить при простое»** и в подменю трея **«Умная подсветка → Программный таймер простоя»** теперь сразу записывает аппаратный таймаут в контроллер ноутбука (`BIOS / EC`, `0x00001106`), а не оставляет прежнее значение по умолчанию (`60` секунд).
  - Прежняя сохранённая настройка «Не выключать» (`0 с`) переносится автоматически; при включённом пробуждении от мыши/тачпада аппаратный таймер отключается (`0 с`); добавлена недостающая ветка `--set-keyboard-backlight-state` при первом запросе `UAC`, а выбранный таймаут дополнительно подтверждается при старте программы, выходе из сна, открытии крышки, работе расписания и переключении клавишами `Fn + Пробел`.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
