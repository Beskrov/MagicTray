## MagicTray v1.1.4

Patch release: prevents the **MagicTray Control Deck** (`TrayCommandPopup`) from unexpectedly closing when switching display refresh rate (`Hz`), applying profiles, or toggling system/BIOS settings.

### Highlights (EN)
- **Control Deck stays open across display mode switches & privileged actions:**
  - Switching refresh rate (`60 / 120 / 165 Hz`), toggling built-in display on multi-monitor setups, applying session profiles, or changing BIOS/hardware settings (power modes, dGPU, charge limit, keyboard backlight, Charge Turbo, Fn-Lock, fan dust clean, spatial audio, GPU OC, display color/comfort modes) no longer causes the Control Deck to vanish due to transient `WM_DISPLAYCHANGE` or `UAC` focus loss.
  - Focus is cleanly restored after the action so clicking outside the panel afterwards still closes it as expected.
  - Refresh-rate (`Hz`) buttons now stay synchronized between the **Control Deck** and **Display** tabs.
- **Included from `v1.1.2`–`v1.1.3` (if updating from `v1.1.1` or earlier):**
  - Automatic BIOS capability cache reset whenever a BIOS version change is detected.
  - Windows event profile scenarios (`ProfileScenariosEnabled`) disabled by default on all laptops (including iGPU-only models) unless explicitly enabled by the user.

---

### Основные изменения (RU)
- **Пульт MagicTray больше не закрывается при смене частоты экрана и системных настроек:**
  - Переключение герцовки (`60 / 120 / 165 Гц`), управление встроенным экраном при внешнем мониторе, переключение профилей и аппаратных/BIOS-настроек (режимы мощности, dGPU, лимит заряда, подсветка клавиш, быстрая зарядка, `Fn-Lock`, продувка, пространственный звук, разгон GPU, профили цвета и «Защита глаз») больше не закрывают Пульт из-за кратковременной потери фокуса при `WM_DISPLAYCHANGE` или окне `UAC`.
  - После завершения операции фокус возвращается обратно в Пульт, поэтому последующий клик мимо окна по-прежнему закрывает его как положено.
  - Кнопки выбора частоты (`Гц`) теперь автоматически синхронизируются между вкладками **«Пульт»** и **«Экран»**.
- **Также включено из `v1.1.2`–`v1.1.3` (при обновлении с `v1.1.1` или более ранней версии):**
  - Автоматический сброс сохранённых проверок возможностей BIOS при изменении версии прошивки.
  - Отключено неожиданное автопереключение профилей на ноутбуках без дискретной видеокарты (событийные сценарии теперь выключены по умолчанию на всех моделях).

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
