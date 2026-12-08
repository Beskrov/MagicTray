## MagicTray v1.4.5

Targeted reliability release fixing **F8 camera mute on Windows 11 with Windows Studio Effects / `multipinmft.dll`**, **Text Layout / Case Switcher in elevated windows (UIPI) & Chromium/Electron apps**, **native `Fn + F9` Wi-Fi toggle with `Win + P` projection guard**, and **PC Manager hotkey compatibility indicators**.

### Highlights (EN)
- **Reliable `F8` Camera Privacy on Windows 11 (Smart PnP Mode + Toggle):**
  - On Windows 11 laptops with **Windows Studio Effects (`hvcam://` / Intel MEP)** or legacy **`multipinmft.dll`**, changing `CameraStatus = 0` alone can leave live video visible in Telegram, browsers, Camera app, and Studio Effects.
  - MagicTray now adds native Win32 **`SetupAPI` PnP camera disable/enable** (`DIF_PROPERTYCHANGE` on `GUID_DEVCLASS_CAMERA`, skipping Windows Hello IR cameras and never touching audio/microphones) via the existing privileged task — instantly cutting video at the Windows kernel level without rebooting or PowerShell.
  - **Smart Auto-Selection + Hotkeys Toggle:** automatically enabled on `multipinmft.dll` / Windows Studio Effects / non-HONOR cameras, while keeping smooth soft black-frame mode (`CameraStatus`) by default on `SonixDeviceMFT.dll` without Studio Effects (no active-call freeze). Includes a **Hard camera disable on F8 (PnP)** checkbox in *Hotkeys* (automatically re-enabling the camera if unchecked while disabled) and syncs cleanly with running standalone `HONOR OSD` without duplicate notifications.
- **Text Layout & Case Switcher (`RU ↔ EN` / `CapsLock`) Hardening:**
  - Detects **Windows UIPI** (when the active window is elevated as Administrator while MagicTray runs standard) and shows a clear corner toast pointing to the **`🛡`** button in Control Deck instead of failing silently.
  - Populates real hardware scan codes (`MapVirtualKeyW`), waits for the trigger key itself (`CapsLock` / `` ` ``) to release, releases left/right modifiers individually (`L/R Ctrl/Shift/Alt/Win`), tunes paste timing for Electron/Chromium apps, and prints exact hotkey registration status (`ok`/`busy`) in Diagnostics.
- **Native `Fn + F9` Wi-Fi Toggle with `Win + P` Projection Guard:**
  - Restores native `wlanapi.dll` Wi-Fi toggling on HONOR laptops whose `Fn + F9` emits `WMI 0x289` (`KEY_WLAN`) when `HONOR OSD` is absent, while guarding against Windows Projection (`Win + P` / `DisplaySwitch` / `ShellHost`) so laptops with projection on `F9` never experience false Wi-Fi toggles or alerts.
- **Clearer PC Manager Compatibility Indicators:**
  - `Fn + F10–F12` rows in Control Deck now display `(paused — PC Manager)` when yielding, and the key configuration dialog shows a clear inline warning banner.

---

### Основные изменения (RU)
- **Надёжное отключение камеры по `F8` на Windows 11 (умный `PnP`-режим + галочка):**
  - На ноутбуках с Windows 11, **Эффектами студии Windows (`hvcam://` / `Intel MEP`)** и драйвером **`multipinmft.dll`** старый флаг `CameraStatus = 0` может не гасить живое видео в Telegram, браузере, «Камере» и Studio Effects.
  - Добавлено нативное аппаратное `PnP`-отключение устройства камеры через Win32 **`SetupAPI`** (`DIF_PROPERTYCHANGE` строго для RGB-камер `GUID_DEVCLASS_CAMERA` — не трогает микрофон и ИК-камеру Windows Hello) через существующую фоновую задачу: видеопоток мгновенно перекрывается на уровне ядра Windows без перезагрузки и без PowerShell.
  - **Умный автовыбор + галочка во вкладке *Хоткеи*:** автоматически включается на `multipinmft.dll`, при активных Windows Studio Effects и без драйвера HONOR MFT; на `SonixDeviceMFT.dll` без Studio Effects по умолчанию остаётся мягкий «чёрный кадр» (без стоп-кадра в звонках). При снятии галочки отключённая `PnP`-камера автоматически включается обратно. При запущенном `HONOR OSD` режим синхронизируется с ним без двойных срабатываний и без дублирования иконок.
- **Замена раскладки и регистра (`RU ↔ EN` / `CapsLock`):**
  - Добавлено определение **Windows UIPI**: если активное окно запущено от имени Администратора, а MagicTray — без прав админа, вместо тишины появляется понятное уведомление с подсказкой нажать **`🛡`** в Пульте.
  - Добавлены аппаратные скан-коды клавиш (`MapVirtualKeyW`), ожидание отпускания самой клавиши хоткея (`CapsLock` / `` ` ``), раздельное отпускание левых/правых модификаторов, надёжные тайминги для Chromium/Electron и вывод точного статуса хоткеев (`ok`/`busy`) в диагностике.
- **Нативный `Fn + F9 = Wi-Fi` с защитой от проекции `Win + P`:**
  - На ноутбуках HONOR с иконкой Wi-Fi на `F9` (`WMI 0x289`) без `HONOR OSD` клавиша снова переключает Wi-Fi с компактным уведомлением в углу, а на моделях с проекцией экрана (`Win + P`) срабатывает защита (`DisplaySwitch` / `ShellHost` / `Win+P`) — никаких ложных уведомлений и отключений Wi-Fi.
- **Понятные индикаторы режима совместимости с `PC Manager`:**
  - В строках `Fn + F10–F12` в Пульте при уступке теперь явно пишется `(пауза — PC Manager)`, а внутри окна настройки клавиши выводится жёлтое предупреждение.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
