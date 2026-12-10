## MagicTray v1.5.1

Maintenance & stability release fixing hybrid CPU power setting GUIDs (Intel P / E / LP-E cores), restoring baseline processor/cooling limits cleanly, expanding **Fan Noise Analyzer** with `svchost` service resolution and runaway Task Scheduler detection, and polishing **Control Deck** UI & touchpad notifications.

### Highlights (EN)
- **Hybrid CPU Power Plan Fixes (`GpuController` / `SystemProfileService`):**
  - Fixed Windows power setting GUIDs across all hybrid core classes (`PERFEPP` / `PERFEPP1` / `PERFEPP2`, `PROCFREQMAX` / `1` / `2`, and `PROCTHROTTLEMAX` / `1` / `2`).
  - Added `ResetBaselineProcessorPowerSettings()` so leaving temporary profiles or rebooting always restores `PROCTHROTTLEMAX = 100%`, `PERFEPP = 50%`, and `SYSCOOLPOL = Active` without leaving passive cooling or CPU throttle caps stuck.
- **Fan Noise Analyzer — `svchost` & Task Scheduler Loop Detection:**
  - Resolves hosted Windows service names inside busy `svchost.exe` processes (such as `Schedule`, `Winmgmt`, `EventLog`).
  - Detects abnormal `Schedule` load, stuck Windows 11 `\Microsoft\Windows\Flighting\FeatureConfig\GovernedFeatureUsageProcessing` (`taskhostw.exe` spawn loop), and unattributed short-lived process CPU spikes.
- **UI & Notifications Polish:**
  - Fixed the **"External display only"** button in Control Deck so its active state highlights properly.
  - Added toast notifications when the touchpad is automatically disabled or re-enabled upon connecting/disconnecting an external mouse.
  - Fixed BatteryCards Multi-DPI layout clamping on narrow screens.

---

### Основные изменения (RU)
- **Исправление питания гибридных CPU (`GpuController` / `SystemProfileService`):**
  - Исправлены GUID настроек питания Windows для всех классов гибридных ядер (`PERFEPP/1/2`, `PROCFREQMAX/1/2`, `PROCTHROTTLEMAX/1/2`).
  - Добавлен сброс `ResetBaselineProcessorPowerSettings()` при выходе из временных профилей и после перезагрузки: гарантированно возвращает `PROCTHROTTLEMAX = 100%`, `PERFEPP = 50%` и активное охлаждение (`SYSCOOLPOL = 1`), исключая залипание лимитов.
- **Анализатор шума вентиляторов — расшифровка `svchost` и поиск зацикленного Планировщика:**
  - Для нагруженных процессов `svchost.exe` теперь показываются конкретные службы Windows (`Schedule`, `Winmgmt` и др.).
  - Добавлено выявление аномальной нагрузки `Schedule`, зацикленной задачи Windows 11 `\Microsoft\Windows\Flighting\FeatureConfig\GovernedFeatureUsageProcessing` (цикл `taskhostw.exe`) и скрытой нагрузки от короткоживущих процессов.
- **Пульт и уведомления:**
  - Кнопка **«Только внешний экран»** в Пульте теперь корректно подсвечивается в активном состоянии.
  - Добавлены уведомления (тосты) при автоматическом отключении и включении тачпада при подключении/отключении внешней мыши.
  - Исправлено масштабирование карточек батареи на узких и Multi-DPI экранах.
