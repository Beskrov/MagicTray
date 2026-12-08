## MagicTray v1.4.6

Focused reliability update improving **Admin launch single-instance handover** and **rapid `F8` hardware PnP camera toggling**.

### Highlights (EN)
- **Elevated Launch Single-Instance Takeover:**
  - Launching `MagicTray` as Administrator (via an Admin shortcut or *Run as administrator*) while a standard non-elevated instance is already running in the tray now cleanly closes the standard copy (`WmExitForElevation` + token elevation check) and hands over the `MagicTray.SingleInstance` lock to the elevated instance (blue shield badge) instead of activating the old standard window and exiting.
- **Rapid `F8` Camera PnP Toggle Hardening:**
  - Removed the `< 400 ms` debounce drop during passive `HONOR OSD` camera sync, added a post-PnP `CameraStatus` re-check so rapid double presses stay in sync with `HONOR OSD`, and added single-flight protection against overlapping manual PnP camera toggles when `HONOR OSD` is absent.

---

### Основные изменения (RU)
- **Перехват единственного экземпляра при запуске от администратора:**
  - Если `MagicTray` уже работает в трее с обычными правами (например, после автозагрузки Windows), запуск копии от имени администратора (через админский ярлык или *Запуск от имени администратора*) теперь мягко закрывает старую обычную копию и передаёт управление копии с правами администратора (синий щит **`🛡✓`**), вместо того чтобы просто активировать старое не-админское окно и закрыться.
- **Устойчивость к быстрым нажатиям `F8` при аппаратном отключении камеры (`PnP`):**
  - Убрана потеря повторного нажатия быстрее 400 мс при пассивной синхронизации с работающим `HONOR OSD`, добавлена контрольная перепроверка `CameraStatus` после `PnP`-операции (чтобы камера и индикатор `OSD` не расходились при быстрых двойных нажатиях) и добавлена защита от наложения параллельных ручных переключений без `OSD`.

---

### Downloads & Verification
- **`MagicTray.exe`** — Standalone single-file executable (~48 MB, no `.NET` install required).
- **`MagicTray-lite-net10.exe`** — Framework-dependent build (~2.3 MB, requires [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)).
- **`SHA256SUMS.txt`** — Checksums for all release binaries.
