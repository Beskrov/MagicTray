## MagicTray v1.0.3

PC Manager compatibility dialog stability, Shooter Shadow Boost for built-in displays, and Frame Generation FPS cap warnings.

### Highlights (EN)
- **Stable Official PC Manager Compatibility Dialog:** Detached from transient popup owners, focuses the title instead of the first button, protects against accidental `Space`/`Enter` within 2s and `Esc` on startup alerts, and never closes when clicking outside.
- **Shooter Shadow Boost (All Built-in Panels, Intel & AMD):** Added `Off / Soft / Strong` shadow-lifting modes targeting the built-in laptop panel via hardware 1D gamma ramp (`SetDeviceGammaRamp`) with Windows Magnification fallback; resets automatically on exit. Available in Control Deck (*Display*), Display Hub, Tray menu, Custom Hotkeys, and `Fn+F10–F12`.
- **Frame Generation Warning on FPS Cap Controls:** Added clear warnings across the Control Deck (*Graphics*), NVAPI Overclock window, Graphics Hub, and 5-Profile Editor not to combine driver FPS caps with Frame Generation (`DLSS FG` / `FSR FG` / `Lossless Scaling`).

---

### Основные изменения (RU)
- **Надёжное окно совместимости с PC Manager:** окно отвязано от временного владельца (Пульта), фокусируется на заголовке, защищено от случайных `Space`/`Enter` в первые 2 секунды и `Esc` при автопоказе на старте, и больше не исчезает при клике мимо.
- **Высветление теней для шутеров (все матрицы, Intel и AMD):** добавлены режимы `Выкл / Мягко / Сильно` только для встроенного экрана через аппаратную 1D-гамму (`SetDeviceGammaRamp`) с запасом на программный фильтр; сбрасывается при выходе. Доступно на вкладке «Экран», в меню трея, в пользовательских хоткеях и на `Fn+F10–F12`.
- **Предупреждение о генерации кадров:** на всех экранах настройки лимита FPS добавлено предупреждение не использовать ограничитель кадров вместе с генерацией кадров (`DLSS FG` / `FSR FG` / `Lossless Scaling`).

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Until signed via **SignPath Foundation** (application in progress — see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)), Windows may show a blue SmartScreen prompt on first launch. Click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
