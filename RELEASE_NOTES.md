## MagicTray v1.2.1

Patch release: improves **Auto Battery Saver (AC/Battery)** state memory, supports high-refresh iGPU-only laptops, and moves the setting to a clearer spot on the **Power** tab.

### Highlights (EN)
- **Smart AC/Battery State Restoration:**
  - Remembers your exact state before unplugging the charger: if **NVIDIA dGPU was already turned off manually** before going on battery, plugging the charger back in **leaves dGPU off** instead of forcefully enabling it.
  - Remembers your exact refresh rate (e.g. `120 Hz` or `165 Hz`) before switching down to `60 Hz` on battery and restores that exact refresh rate on AC reconnect.
  - Also works for high-refresh (`≥ 90 Hz`) laptops without a discrete NVIDIA GPU (and stays hidden when a laptop has neither dGPU nor high-Hz panel).
- **Clearer Placement & Naming:**
  - Moved from the **Graphics** tab to the **Power** tab (*Battery & Sleep Protection* card) and renamed cleanly to **Auto battery saver** (*disable dGPU & 60 Hz after 10s, restores on AC*).

---

### Основные изменения (RU)
- **Умный возврат состояния при переключении «Сеть / Батарея»:**
  - Программа теперь запоминает состояние **до** отключения зарядки: если дискретная видеокарта `dGPU` уже была **отключена вручную** от сети, то после работы от батареи и повторного подключения зарядки **`dGPU` больше НЕ включается сама**.
  - Также запоминается ваша точная частота экрана до перехода на батарею (например, `120 Гц` или `165 Гц`) и от розетки возвращается **именно она**.
  - Функция теперь работает и на ноутбуках без дискретной видеокарты, если у экрана частота `≥ 90 Гц` (и скрывается на обычных `60 Гц` без dGPU).
- **Понятное место и название в Пульте:**
  - Переключатель перенесён со вкладки **«Графика»** на логичное место во вкладку **«Питание»** (в карточку *«Автономность и защита сна»*) с понятным названием **«Автоэкономия от батареи: выключать dGPU и 60 Гц через 10 сек (возврат от сети)»**.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
