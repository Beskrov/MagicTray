## MagicTray v1.4.3

Comprehensive **stability, security, and logic hardening release** following an end-to-end independent QA code audit (fixing 14 logic/UI/security issues and 3 resource/memory optimizations).

### Highlights (EN)
- **Zero-Interruption Auto Battery Saver & Clean Session Profiles:**
  - Unplugging AC while a 3D game/app runs on NVIDIA no longer shows a blocking modal dialog over fullscreen games: `dGPU` stays active with a concise toast naming active 3D apps, while refresh-rate lowering and other battery-saver options still apply and persist properly for AC restore.
  - Serialized power-line evaluation on the UI thread to prevent timer/flag races, and cleared the pending `dGPU` restore flag only after verifying `dGPU` is back online.
  - Pressing user hotkeys for the 5 session profiles (`profile_1`–`profile_5`) is now treated as a manual user trigger (allowing GPU overclock & elevation instead of being blocked as an unattended background event).
  - Global NVIDIA FPS cap (`NVDRS`) applied by a session profile is now captured in `SessionBaseline` and restored on profile reset, switching to an uncapped profile, or reboot; resetting OC while `dGPU` sleeps in `D3cold` sets a deferred wake-reset flag without waking the GPU.
  - Game/App auto-profiles now apply CPU Turbo Boost temporarily (preserving the user's saved `CpuTurboMode`) and toggle `HUNTER` via the privileged task path with power-policy validation.
- **Direct Admin Execution, Unified Driver + ICC Backup & External Display Topology:**
  - Running MagicTray elevated (as Administrator) now executes privileged hardware commands directly even when the Windows Scheduled Task is not installed (including `--apply-gpu-oc` and post-sleep battery limit verification).
  - Unified Control Deck / Tray driver backup and the Drivers window **Export** button onto one shared engine with atomic busy guard, live progress toast, inclusion of all user `.icc`/`.icm` profiles from `DisplayColorManager`, exit-code checks, and a clean yellow warning toast on UAC cancellation (zero false `[ERROR]` log entries).
  - **External Display Only** now checks real Windows display topology (`QueryDisplayConfig`) so toggling after app restart or `Win + P → Second screen only` always restores `Extend` instead of blacking out the external monitor.
- **Battery Calibration Hold for "Charge to 100% once":**
  - Arming **Charge to 100% once** on battery before plugging in the charger no longer cancels prematurely.
  - Once `100%` is reached on AC (or `99%` with charging current stopped), MagicTray holds at `100%` for **25 minutes** to allow battery controller calibration (explained clearly in tooltips and toast notifications), then automatically restores the previous charge limit (or immediately upon unplugging).
- **Proxy Fallback, Mandatory SHA-256, Settings Privacy & Stability:**
  - Both app updates and HONOR/HUAWEI driver downloads now try the configured system HTTP proxy first (`UseProxy = true`) and automatically retry directly (`UseProxy = false`) with a fresh timeout if a stale/unreachable proxy fails.
  - Enforced mandatory `SHA-256` verification for unsigned self-updates and re-verified `SHA-256` inside elevated `--replace-app` immediately prior to binary replacement.
  - Excluded machine-specific caches and personal paths (`TrayIconAutoPromotedPath`, `LastBiosVersion`, `PowerModeMask`, `*Supported`) from `.json` settings backup, and added a confirmation warning when importing a `.json` file containing external `.exe` launch entries (`FnKey_*_Exe`, `run_app`, `LaunchApps`).
  - Added UAC-cancelled feedback toast in `HardwareCommand`, fixed `NativePopupMenu` early `HBITMAP` disposal, fixed Control Deck unpinned hiding/theme hotkey refresh, deduplicated Fan Noise Analyzer 30s spike events by peak per category, isolated WebView2 profile folders by elevation (`WebView2Search` vs `WebView2Search_Admin`), fixed WMI COM object leaks across 9 modules, and eliminated `SemaphoreSlim` shutdown races.

---

### Основные изменения (RU)
- **Автоэкономия без сворачивания игр и чистый откат профилей:**
  - При отключении зарядки во время активной 3D-игры на NVIDIA больше не выскакивает модальное окно поверх игры: `dGPU` остаётся включённой с тихим уведомлением (с именами 3D-процессов), а снижение герцовки и остальные опции автоэкономии всё равно применяются и корректно возвращаются от сети.
  - Обработка событий питания переведена в UI-поток без гонок, а флаг возврата `dGPU` снимается только после фактического включения видеокарты.
  - Хоткеи 5 профилей (`profile_1`–`profile_5`) теперь обрабатываются как ручное действие пользователя (не блокируют разгон спящей `dGPU` и UAC).
  - Глобальный лимит FPS драйвера NVIDIA (`NVDRS`) из временного профиля сохраняется в базовом состоянии и возвращается при сбросе профиля, переходе на профиль без лимита или после перезагрузки; сброс разгона при спящей `dGPU` откладывается до пробуждения (`PendingOcResetOnWake`), не будя `D3cold`.
  - Автопрофили игр больше не затирают постоянную настройку `CpuTurboMode` в реестре и корректно переключают `HUNTER` через привилегированный канал.
- **Прямая работа с правами администратора, единый бэкап драйверов + ICC и внешний экран:**
  - При запуске MagicTray от имени Администратора фоновые команды (включая разгон и проверку лимита батареи после сна) работают напрямую даже без установленной задачи Планировщика.
  - Бэкап драйверов из Пульта/трея и кнопка «Экспорт драйверов» в окне драйверов объединены на одном движке: живой прогресс-бар в уведомлении, включение пользовательских профилей `.icc`/`.icm`, проверка кода возврата `pnputil` и жёлтое предупреждение при отмене UAC (без `[ERROR]` в логе).
  - Режим **«Только внешний экран»** определяет реальную топологию дисплеев Windows (`QueryDisplayConfig`) и после перезапуска программы или `Win + P` всегда корректно включает встроенную матрицу обратно, не закрывая внешний монитор чёрной шторкой.
- **25-минутная выдержка калибровки в «Зарядить до 100% один раз»:**
  - Режим больше не отменяется, если включить его на разряженной батарее за минуту до подключения кабеля.
  - После достижения `100%` от сети (или `99%` после остановки зарядного тока) ноутбук держится на `100%` ещё **25 минут** для калибровки контроллера батареи (с кратким пояснением во всплывающих подсказках и уведомлении), затем прежний порог заряда возвращается автоматически (либо сразу при отключении зарядки).
- **Системный прокси с прямым откатом, обязательный SHA-256, безопасность `.json` и стабильность:**
  - Обновления приложения и загрузка драйверов сначала пробуют системный HTTP-прокси (`UseProxy = true`), а при сетевой ошибке/зависшем прокси автоматически повторяют запрос напрямую (`UseProxy = false`) со свежим таймаутом.
  - Проверка `SHA-256` стала обязательной для самообновления и повторно выполняется в привилегированном `--replace-app` прямо перед заменой файла.
  - Из экспорта/импорта `.json` исключены личный путь `TrayIconAutoPromotedPath` и аппаратные кэши (`LastBiosVersion`, `PowerModeMask`, `*Supported`), а импорт чужого `.json` с запуском сторонних программ (`FnKey_*_Exe`, `run_app`, `LaunchApps`) теперь запрашивает подтверждение.
  - Добавлено уведомление при отмене UAC в `HardwareCommand`, устранено досрочное удаление значков `HBITMAP` в меню трея, исправлено скрытие незакреплённого Пульта и обновление темы по хоткею, в 30-секундном мониторе шума вентиляторов убраны дубли по категориям (с сохранением пика), разделены папки WebView2 по уровню прав, закрыты утечки COM-объектов WMI в 9 модулях и устранены гонки `SemaphoreSlim` при выходе.

---

### Download Verification & Windows SmartScreen / Проверка файлов и Windows SmartScreen
- **Builds / Сборки:** Both `MagicTray.exe` (standalone self-contained, no .NET install needed) and `MagicTray-lite-net10.exe` (requires `.NET 10 Desktop Runtime`) are built automatically from public source code by GitHub Actions (`.github/workflows/build.yml`).
- **Windows SmartScreen ("Unknown publisher / Неизвестный издатель"):** Official releases are currently **unsigned** (see [`CODE_SIGNING_POLICY.md`](https://github.com/Beskrov/MagicTray/blob/main/CODE_SIGNING_POLICY.md)) and verified via public GitHub Actions provenance and `SHA256SUMS.txt`. Windows may show a blue SmartScreen prompt on first launch — click **More info → Run anyway** (*«Подробнее → Выполнить в любом случае»*).
- **Verify SHA-256 / Проверка хэша (PowerShell):**
  ```powershell
  Get-FileHash .\MagicTray.exe -Algorithm SHA256
  ```
  Compare the output with `SHA256SUMS.txt` attached to this release.
