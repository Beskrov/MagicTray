using System.Diagnostics;

namespace MagicTray;

internal sealed class MagicTrayContext : ApplicationContext
{
    private const int SensorRefreshIntervalMilliseconds = 5_000;
    internal const int HoverCardDwellDelayMilliseconds = 650;
    // Мышь над иконкой трея генерирует поток событий, а сборка подсказки читает
    // реестр и WMI - поэтому обновление ограничено по частоте.
    private const int TooltipMinIntervalMilliseconds = 750;
    // Оболочка сама решает, сколько держать уведомление; значение лишь
    // подсказывает, что сообщение короткое и задерживать его незачем.
    private const int NotificationTimeoutMilliseconds = 3_000;
    private const int MiniMonitorHotkeyId = 0x509D;
    private const uint MiniMonitorHotkeyNoRepeat = 0x4000;

    private readonly MessageWindow _window;
    private readonly Control _uiDispatcher;
    private readonly ShellTrayIcon _notifyIcon;
    private readonly System.Windows.Forms.Timer _trayHoverTimer;
    private readonly IntPtr _tooltipHandle;
    private TrayHoverCardPopup? _trayHoverCard;
    private ProfilePickerPopup? _profilePicker;
    private readonly TouchpadBrightnessService _touchpadService;
    private PowerModeEventService? _powerModeEvents;
    private readonly BacklightScheduleService _backlightSchedule;
    private readonly SmartBacklightService _smartBacklight;
    private readonly BatteryProtectionService _batteryProtection;
    private readonly KeepAwakeService _keepAwake;
    private readonly AppProfileService _appProfiles;
    private readonly SystemProfileService _systemProfiles;
    private readonly ClipboardHistoryService _clipboardHistory;
    private readonly CircleToSearchService _circleSearch;
    private readonly TextLayoutSwitchService _textLayout;
    private readonly MicMuteService _micMute;
    private readonly CameraMuteService _cameraMute;
    private readonly CleaningModeService _cleaningMode;
    private readonly WindowLayoutProtectionService _windowLayoutProtection;
    private readonly ApplicationUpdateWatcher _applicationUpdates;
    private Icon _trayIcon;
    private bool _disposed;
    private int _sensorRefreshInProgress;
    // Отрицательные значения, чтобы вскоре после загрузки системы, когда
    // TickCount64 ещё мал, первый опрос датчиков и первое пробуждение экрана
    // не попадали под свои же интервалы подавления.
    private long _lastSensorRefresh = -SensorRefreshIntervalMilliseconds;
    private long _suppressBacklightEventsUntil;
    private long _lastResumeRestore = -ResumeDebounceMilliseconds;
    private IntPtr _displayNotification;
    private IntPtr _lidNotification;
    private IntPtr _acDcNotification;
    private IntPtr _hidNotification;
    private volatile bool _isLidClosed;
    private readonly System.Windows.Forms.Timer _deviceChangeTimer;
    private Point _lastTrayMousePosition;
    private long _trayHoverStartTick;
    private bool _trayHoverPending;
    private string _tooltipCache = string.Empty;
    private long _lastTooltipUpdate;
    private bool _autoDisabledDgpuOnBattery;
    private volatile bool _dgpuBatteryDisableInFlight;
    private int _autoPreviousRefreshHz;
    private GpuController.IntegratedGpuPowerMode? _autoPreviousIgpuMode;
    private bool _autoEnabledDrrOnBattery;
    private bool? _autoPreviousAdaptiveBrightness;
    private int _autoPreviousBrightness = -1;
    private int? _autoAppliedBatteryProfileSlot;
    private int? _autoPreviousProfileSlot;
    private bool? _lastAutoDisabledTouchpadState;
    private const int ResumeSettleMilliseconds = 8000;

    internal readonly record struct AutoAcRestorePlan(
        bool ShouldEnableDgpu,
        int TargetRefreshHz,
        GpuController.IntegratedGpuPowerMode? TargetIgpuMode = null,
        bool ShouldDisableDrr = false,
        bool? TargetAdaptiveBrightness = null,
        int TargetBrightness = -1);

    internal static AutoAcRestorePlan BuildAutoAcRestorePlan(
        bool autoDisabledDgpuOnBattery,
        bool hasDiscreteGpu,
        bool isDgpuCurrentlyEnabled,
        int previousRefreshHz,
        int currentRefreshHz,
        GpuController.IntegratedGpuPowerMode? previousIgpuMode = null,
        GpuController.IntegratedGpuPowerMode currentIgpuMode = GpuController.IntegratedGpuPowerMode.Balanced,
        bool autoEnabledDrrOnBattery = false,
        bool? previousAdaptiveBrightness = null,
        int previousBrightness = -1,
        int currentBrightness = -1,
        bool manualDgpuDisabled = false)
    {
        bool enableDgpu = !manualDgpuDisabled && hasDiscreteGpu && autoDisabledDgpuOnBattery && !isDgpuCurrentlyEnabled;
        int targetHz = previousRefreshHz > 0 && previousRefreshHz != currentRefreshHz
            ? previousRefreshHz
            : 0;
        GpuController.IntegratedGpuPowerMode? targetIgpu = previousIgpuMode.HasValue && previousIgpuMode.Value != currentIgpuMode
            ? previousIgpuMode.Value
            : null;
        int targetBrightness = previousBrightness >= 0 && previousBrightness != currentBrightness
            ? previousBrightness
            : -1;
        return new AutoAcRestorePlan(
            enableDgpu,
            targetHz,
            targetIgpu,
            autoEnabledDrrOnBattery,
            previousAdaptiveBrightness,
            targetBrightness);
    }

    internal enum PowerReconciliationAction
    {
        None = 0,
        ApplyBatterySaver = 1,
        RestoreAcSettings = 2
    }

    internal static PowerReconciliationAction DecidePowerReconciliation(
        bool onAc,
        bool autoPowerEnabled,
        bool hasPendingAutoAcRestore,
        bool hasBatteryScenarioTrigger,
        bool hasAcScenarioTrigger,
        bool isShiftSafeStartup,
        bool isActiveConsoleSession)
    {
        if (isShiftSafeStartup || !isActiveConsoleSession)
            return PowerReconciliationAction.None;

        if (onAc)
        {
            if (hasAcScenarioTrigger)
                return PowerReconciliationAction.None;
            return hasPendingAutoAcRestore
                ? PowerReconciliationAction.RestoreAcSettings
                : PowerReconciliationAction.None;
        }

        if (hasBatteryScenarioTrigger)
            return PowerReconciliationAction.None;

        return autoPowerEnabled && !hasPendingAutoAcRestore
            ? PowerReconciliationAction.ApplyBatterySaver
            : PowerReconciliationAction.None;
    }

    internal static bool ShouldProcessPowerLineEvaluation(bool stateChanged, bool onAc, bool hasPendingRestore)
        => stateChanged || (onAc && hasPendingRestore);

    private bool HasPendingAutoAcRestore() =>
        _autoDisabledDgpuOnBattery
        || _autoPreviousRefreshHz > 0
        || _autoPreviousIgpuMode.HasValue
        || _autoEnabledDrrOnBattery
        || _autoPreviousAdaptiveBrightness.HasValue
        || _autoPreviousBrightness >= 0
        || _autoAppliedBatteryProfileSlot.HasValue;

    private void LoadAutoBatteryRestoreState()
    {
        var saved = HardwareSettings.AutoBatteryRestore;
        _autoDisabledDgpuOnBattery = saved.DisabledDgpu;
        _autoPreviousRefreshHz = saved.PreviousRefreshHz;
        _autoPreviousIgpuMode = saved.PreviousIgpuMode;
        _autoEnabledDrrOnBattery = saved.EnabledDrr;
        _autoPreviousAdaptiveBrightness = saved.PreviousAdaptiveBrightness;
        _autoPreviousBrightness = saved.PreviousBrightness;
        _autoAppliedBatteryProfileSlot = saved.AppliedBatteryProfileSlot;
        _autoPreviousProfileSlot = saved.PreviousProfileSlot;
    }

    private void PersistAutoBatteryRestoreState()
    {
        HardwareSettings.AutoBatteryRestore = new HardwareSettings.AutoBatteryRestoreSnapshot(
            _autoDisabledDgpuOnBattery,
            _autoPreviousRefreshHz,
            _autoPreviousIgpuMode,
            _autoEnabledDrrOnBattery,
            _autoPreviousAdaptiveBrightness,
            _autoPreviousBrightness,
            _autoAppliedBatteryProfileSlot,
            _autoPreviousProfileSlot);
        UpdateTrayIcon();
    }

    private void ClearAutoBatteryRestoreState()
    {
        _autoDisabledDgpuOnBattery = false;
        _autoPreviousRefreshHz = 0;
        _autoPreviousIgpuMode = null;
        _autoEnabledDrrOnBattery = false;
        _autoPreviousAdaptiveBrightness = null;
        _autoPreviousBrightness = -1;
        _autoAppliedBatteryProfileSlot = null;
        _autoPreviousProfileSlot = null;
        HardwareSettings.AutoBatteryRestore = HardwareSettings.AutoBatteryRestoreSnapshot.Empty;
        UpdateTrayIcon();
    }
    private const int ResumeDebounceMilliseconds = 10000;
    // Перечень драйверов (Win32_PnPSignedDriver) - самый тяжёлый запрос WMI
    // приложения. Собирается строго лениво — только при открытии окна драйверов,
    // чтобы не создавать фоновой нагрузки и не дёргать PnP/dGPU в простое.
    private readonly Lazy<Task<IReadOnlyList<DriverComponent>>> _driverComponents = new(StartDriverInventory);

    internal MagicTrayContext(bool launchCircleSearchOnStart = false, bool openMiniMonitorOnStart = false)
    {
        if (ExtendedTools.IsAdmin())
            PrivilegedHardware.ResetElevationDeclined();

        _window = new MessageWindow(
            OnMenuTooltip,
            OnDisplayResume,
            OnLidStateChanged,
            OnPowerStatusBroadcast,
            OnHidDeviceChange,
            OnClipboardUpdated,
            RestoreTrayIcon,
            OnActivateRunningInstance,
            OnExitForElevation,
            () => TriggerCircleSearchDelayed(80),
            id => (_clipboardHistory?.HandleHotkeyMessage(id) ?? false)
               || (_circleSearch?.HandleHotkeyMessage(id) ?? false)
               || (_textLayout?.HandleHotkeyMessage(id) ?? false)
               || HandleMiniMonitorHotkeyMessage(id),
            () =>
            {
                if (HardwareSettings.ExperimentalWindowLayoutProtectionEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.WindowLayoutProtection))
                    _windowLayoutProtection?.SaveCurrentLayout();
            });
        ThemePalette.ApplyProcessMenuTheme(_window.Handle);
        CustomHotkeyManager.Initialize(_window.Handle, ExecuteCustomHotkeyAction);
        CustomHotkeyManager.SuspendAllHotkeysForCaptureFactory = AcquireHotkeyCaptureSuspension;
        RegisterMiniMonitorHotkey();
        LiveTelemetryMiniMonitorForm.HotkeyChanged += RegisterMiniMonitorHotkey;
        if (!HardwareSettings.ClipboardHistoryOrphanHealed)
        {
            HardwareSettings.ClipboardHistoryOrphanHealed = true;
            if (!HardwareSettings.ClipboardHistoryEnabled)
                HardwareSettings.ClipboardHistoryEnabled = true;
        }
        _clipboardHistory = new ClipboardHistoryService(_window.Handle);
        _clipboardHistory.SetNotifier(ShowGpuBalloon);
        _circleSearch = new CircleToSearchService(_window.Handle);
        _circleSearch.SetNotifier(ShowGpuBalloon);
        _textLayout = new TextLayoutSwitchService(_window.Handle);
        _textLayout.SetNotifier(ShowGpuBalloon);
        _uiDispatcher = new Control();
        _ = _uiDispatcher.Handle;
        _tooltipHandle = NativeMethods.CreateWindowEx(
            NativeMethods.WsExTopmost, "tooltips_class32", null,
            NativeMethods.WsPopup | NativeMethods.TtsNoPrefix | NativeMethods.TtsAlwaysTip,
            NativeMethods.CwUseDefault, NativeMethods.CwUseDefault,
            NativeMethods.CwUseDefault, NativeMethods.CwUseDefault,
            _window.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        NativeMethods.SendMessage(_tooltipHandle, NativeMethods.TtmSetMaxTipWidth, 0, 300);
        NativeMethods.SetWindowPos(
            _tooltipHandle,
            NativeMethods.HwndTopmost,
            0, 0, 0, 0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
        ProcessEfficiency.EnableEfficiencyMode();
        _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
        _applicationUpdates = new ApplicationUpdateWatcher();
        ApplicationUpdateWatcher.Changed += OnApplicationUpdateChanged;
        // Выбор, сделанный до появления отдельного значения в реестре,
        // переносится до первого опроса датчиков - иначе пороги, потерянные
        // прошивкой, успеют его перезаписать.
        HardwareSettings.SeedPreferredBatteryProtection();
        _trayIcon = TrayIconFactory.Create(
            HardwareSettings.PerformanceModeActive || HardwareSettings.HunterModeActive,
            ApplicationUpdateWatcher.Available is not null);
        // Подсказка обращается к WMI, поэтому при старте показывается название
        // приложения, а настоящий текст подставляется первым же обновлением:
        // значок в трее должен появляться мгновенно — до запуска WMI/профилей.
        bool useClassicTooltip = HardwareSettings.ExperimentalUseClassicTrayTooltip;
        _tooltipCache = useClassicTooltip ? "MagicTray" : string.Empty;
        _lastTooltipUpdate = 0;
        _notifyIcon = new ShellTrayIcon
        {
            Icon = _trayIcon,
            UseNativeTooltip = useClassicTooltip,
            Text = _tooltipCache,
            Visible = true
        };
        _backlightSchedule = new BacklightScheduleService(SuppressFirmwareBacklightFeedback);
        _smartBacklight = new SmartBacklightService(SuppressFirmwareBacklightFeedback);
        _batteryProtection = new BatteryProtectionService();
        _batteryProtection.SetNotifier(ShowGpuBalloon);
        _keepAwake = new KeepAwakeService(ShowGpuBalloon);
        _systemProfiles = new SystemProfileService(ShowGpuBalloon, UpdateTrayIcon);
        _appProfiles = new AppProfileService(ShowGpuBalloon, UpdateTrayIcon, _systemProfiles);
        _systemProfiles.IsAppProfileOverrideActive = () => _appProfiles.IsOverrideActive;
        _systemProfiles.SetAppProfileOpener(() => _appProfiles.ShowDialog());
        _micMute = new MicMuteService();
        AudioInputSwitchService.AfterDefaultInputChanged = () => _ = Task.Run(_micMute.Sync);
        _cleaningMode = new CleaningModeService(ShowGpuBalloon);
        HardwareSettings.FirstRunUtc ??= DateTime.UtcNow;
        _cameraMute = new CameraMuteService();
        _windowLayoutProtection = new WindowLayoutProtectionService();
        InternalDisplayController.BeforeDisplayTopologyChange = () =>
        {
            if (HardwareSettings.ExperimentalWindowLayoutProtectionEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.WindowLayoutProtection))
                _windowLayoutProtection.SaveCurrentLayout();
        };
        ClamshellService.IsRemoteWorkActive = () => ExtendedTools.RemoteWorkMode.IsEnabled;
        ExtendedTools.RemoteWorkMode.IsKeepAwakeActive = () => _keepAwake.IsActive;
        ExtendedTools.RemoteWorkMode.IsClamshellActive = () => ClamshellService.IsCurrentlyActive;
        ExperimentalFeaturesForm.AppearanceOrBehaviorChanged += OnExperimentalSettingsChanged;
        ExperimentalFnTriggers.Initialize(_uiDispatcher, ShowGpuBalloon);
        CentralKeyboardHook.Initialize(_uiDispatcher, (actId, exe) => ExecuteCustomHotkeyAction(actId, exe));
        _trayHoverTimer = new System.Windows.Forms.Timer
        {
            Interval = SensorRefreshIntervalMilliseconds
        };
        _trayHoverTimer.Tick += OnTrayHoverTimerTick;
        _notifyIcon.MouseMove += OnTrayIconMouseMove;
        _notifyIcon.MouseClick += OnTrayIconMouseClick;
        _deviceChangeTimer = new System.Windows.Forms.Timer { Interval = 1_000 };
        _deviceChangeTimer.Tick += OnDeviceChangeTimerTick;

        _touchpadService = new TouchpadBrightnessService(ShowError);
        _hidNotification = NativeMethods.RegisterHidDeviceNotification(_window.Handle);
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayNotification = NativeMethods.RegisterPowerSettingNotification(
            _window.Handle, NativeMethods.GuidConsoleDisplayState, NativeMethods.DeviceNotifyWindowHandle);
        _lidNotification = NativeMethods.RegisterPowerSettingNotification(
            _window.Handle, NativeMethods.GuidLidswitchStateChange, NativeMethods.DeviceNotifyWindowHandle);
        _acDcNotification = NativeMethods.RegisterPowerSettingNotification(
            _window.Handle, NativeMethods.GuidAcDcPowerSource, NativeMethods.DeviceNotifyWindowHandle);

        LoadAutoBatteryRestoreState();
        _backlightSchedule.Start();
        _ = Task.Run(StartHardwareServices);
        if (!SafeModeService.IsShiftSafeStartup && SessionContext.IsActiveConsoleSession())
            ReconcilePowerStateOnStartup();
        if (launchCircleSearchOnStart)
            TriggerCircleSearchDelayed(180);
        if (openMiniMonitorOnStart)
            TriggerMiniMonitorDelayed(180);
    }

    private void TriggerMiniMonitorDelayed(int delayMs)
    {
        if (_disposed)
            return;

        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(20, delayMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (!_disposed)
                LiveTelemetryMiniMonitorForm.ShowOrActivate();
        };
        timer.Start();
    }

    private void TriggerCircleSearchDelayed(int delayMs)
    {
        if (_disposed)
            return;

        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(20, delayMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (!_disposed)
                _circleSearch.LaunchOverlay(ShowGpuBalloon);
        };
        timer.Start();
    }

    private static Task<IReadOnlyList<DriverComponent>> StartDriverInventory()
    {
        var task = new DriverUpdateService().BuildDeviceListAsync();
        _ = task.ContinueWith(
            completed => AppLog.Error("Background driver device inventory failed", completed.Exception!),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return task;
    }

    /// <summary>
    /// Всё, что обращается к WMI и HID, поднимается в фоне: перечисление
    /// HID-устройств и подключение к root\wmi занимают сотни миллисекунд,
    /// а значок в трее должен появляться сразу после запуска.
    /// </summary>
    private void StartHardwareServices()
    {
        if (_disposed)
            return;

        _touchpadService.Start();
        // Меню трея спрашивает о наличии тачпада при каждом открытии - пусть
        // ответ уже лежит в кэше к тому моменту, как пользователь щёлкнет значок.
        TouchpadHapticsController.IsSupported();
        // Уровень вибрации и жесты краёв живут в прошивке тачпада
        // и сбрасываются при перезагрузке.
        if (!PcManagerCompatService.ShouldYieldFirmwareHotkeys())
        {
            TouchpadHapticsController.Reapply();
            TouchpadGesturesController.Reapply();
        }
        if (!ExtendedTools.IsAdmin() && HardwareCapabilities.Current.HasHonorWmi)
        {
            // Объединяем стартовую выдачу прав и первичное чтение датчиков в один пакетный вызов,
            // чтобы на новой системе не появлялись два окна UAC подряд.
            var batchRequestId = Guid.NewGuid().ToString("N");
            if (PrivilegedHardware.TryRunStartupBatchTask(batchRequestId, Elevation.UnlessDeclined))
                Interlocked.Exchange(ref _lastSensorRefresh, Environment.TickCount64);
        }

        // Индикатор микрофона прошивка не восстанавливает: после перезагрузки
        // он мог остаться включённым при живом микрофоне.
        _micMute.Sync();

        try
        {
            var events = new PowerModeEventService(
                HandleFirmwarePowerModeChanged,
                HandleKeyboardBacklightChanged,
                HandleMicMuteKey,
                HandleCameraKey,
                HandleScreenshotKey,
                ShouldIgnoreBacklightEvent,
                HandleWifiKeyFromFirmware,
                ShowGpuBalloon,
                PcManagerCompatService.ShouldYieldFirmwareHotkeys,
                HandlePowerSwitchRejected,
                () => PcManagerCompatService.IsBackgroundOsdRunning(),
                HandleStandaloneOsdCameraSync,
                onTouchpadKey: HandleTouchpadKeyFromFirmware,
                onRefreshRateKey: HandleRefreshRateKeyFromFirmware,
                onBacklightAutoKey: HandleBacklightAutoFromFirmware,
                onFirmwareHudAlert: ShowHudAlert);
            events.Start();
            _powerModeEvents = events;
            // Приложение могло закрыться, пока служба поднималась.
            if (_disposed)
            {
                events.Dispose();
                return;
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not start HONOR WMI event monitoring", exception);
            ShowError(L.T(
                $"Не удалось отслеживать Fn+P: {exception.Message}",
                $"Failed to monitor Fn+P: {exception.Message}",
                $"无法监听 Fn+P：{exception.Message}"));
        }

        GpuController.NotifyCallback = ShowGpuBalloon;
        GpuController.ApplyTurboBoostPolicy();
        ExtendedTools.Initialize(ShowGpuBalloon);
        GpuController.UiInvoke = act => { if (!_disposed && !_uiDispatcher.IsDisposed) _uiDispatcher.BeginInvoke(act); };
        GpuController.ToggleDgpuCallback = () => { if (GpuController.HasDiscreteGpu()) _ = ToggleDgpuAsync(!GpuController.IsDgpuEnabled(), changeRefreshRate: false); }; // Auto-update disabled
        GpuController.LaunchCircleSearchCallback = () => _circleSearch.LaunchOverlay(ShowGpuBalloon);
        GpuController.OpenControlDeckCallback = () => ShowCommandPopup(0);

        // Право записи выключателя камеры выдаётся заранее и в стороне от
        // остального запуска: секунда на привилегированную задачу иначе
        // доставалась первому нажатию F8.
        _ = Task.Run(_cameraMute.Prepare);
        _smartBacklight.ApplyStartupBrightnessIfConfigured();
        ClamshellService.Sync();

        if (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.TrayTooltip))
        {
            _notifyIcon.UseNativeTooltip = HardwareSettings.ExperimentalUseClassicTrayTooltip;
            if (HardwareSettings.ExperimentalUseClassicTrayTooltip)
                HideTrayHoverCard();
            UpdateTrayTooltip(force: true);
        }

        if (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.WindowLayoutProtection))
            _windowLayoutProtection.SyncEnabledState();

        if (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.KvmStation)
            && HardwareSettings.KvmStationEnabled
            && HardwareSettings.KvmPreventAcHibernate)
            _ = PrivilegedHardware.TryRunKvmHibernateTaskAsync(true, Elevation.Never);

        if (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.AutoDisableTouchpadOnMouse)
            && HardwareSettings.AutoDisableTouchpadOnMouse)
            _ = SyncExperimentalTouchpadOnMouseAsync();

        if (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.ReapplyDgpuDisableOnReboot)
            && HardwareSettings.ManualDgpuDisabled
            && HardwareSettings.ReapplyDgpuDisableOnReboot)
            _ = ReapplyManualDgpuDisableAfterBootAsync();

        if (SafeModeService.IsShiftSafeStartup)
        {
            if (!_uiDispatcher.IsDisposed)
            {
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && StartupManager.IsInteractiveDesktopPresent())
                    {
                        ToastPopup.Show(
                            L.T("Безопасный старт (удержана клавиша Shift)", "Safe Startup (Shift held)", "安全启动（按住 Shift）"),
                            L.T("Автоприменение разгона/лимитов GPU, автосценариев и повторного отключения dGPU на этом запуске пропущено.",
                                "Startup GPU OC/clock limits, auto-scenarios, and dGPU disable enforcement were skipped for this session.",
                                "本次启动已跳过显卡超频/锁频、自动场景及独显禁用自动应用。"),
                            8000);
                    }
                });
            }
        }

        _ = RefreshSensorsAsync();
        _applicationUpdates.Start();
        var competing = PcManagerCompatService.DetectLive(bypassCache: true);
        if (competing.Detected)
        {
            AppLog.Info(
                $"Competing software detected: {competing.PrimaryAppName} ({string.Join(", ", competing.MatchedProcesses)}); " +
                $"compatMode={HardwareSettings.PcManagerCompatMode}; yieldFn={PcManagerCompatService.ShouldYieldFirmwareHotkeys()}");
        }
        if (PcManagerCompatService.ShouldShowStartupPrompt(
                HardwareSettings.PcManagerCompatMode,
                HardwareSettings.PcManagerNoticeDismissed,
                competing.Detected))
        {
            _ = Task.Delay(1800).ContinueWith(_ =>
            {
                if (_disposed || _uiDispatcher.IsDisposed)
                    return;
                try
                {
                    _uiDispatcher.BeginInvoke(() =>
                    {
                        if (!_disposed)
                            PcManagerCompatService.ShowConflictDialog(null, ShowGpuBalloon, triggeredByStartup: true);
                    });
                }
                catch { }
            }, TaskScheduler.Default);
        }

        _ = Task.Delay(1200).ContinueWith(_ =>
        {
            if (_disposed || _uiDispatcher.IsDisposed)
                return;
            try
            {
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                        return;

                    if (ShouldShowFirstRunClickHint(HardwareSettings.FirstRunClickHintShown, StartupManager.IsInteractiveDesktopPresent()))
                    {
                        HardwareSettings.FirstRunClickHintShown = true;
                        ToastPopup.Show(
                            L.T("MagicTray запущен в трее", "MagicTray is running in the tray", "MagicTray 已在托盘运行"),
                            L.T("Левый клик (ЛКМ) — «Пульт MagicTray» со вкладками.\nСредний клик — быстрая панель профилей.\nПравый клик (ПКМ) — компактное меню трея.\n(Нажмите на уведомление, чтобы закрыть)",
                                "Left-click for the MagicTray Control Deck.\nMiddle-click for the quick profile strip.\nRight-click for the compact tray menu.\n(Click this notice to dismiss)",
                                "左键点击打开控制台面板。\n中键点击打开快捷配置条。\n右键点击打开紧凑托盘菜单。\n（点击此提示即可关闭）"),
                            9000);
                    }

                    StartupManager.ReconcileOnStartup(ShowGpuBalloon, ExitThread);
                    if (StartupManager.IsInteractiveDesktopPresent()
                        && !string.Equals(HardwareSettings.TrayIconAutoPromotedPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _ = TryPromoteTrayIconOnceAsync();
                    }
                });
            }
            catch { }
        }, TaskScheduler.Default);
        _ = Task.Delay(5000).ContinueWith(_ => { if (!_disposed) ProcessEfficiency.TrimWorkingSet(); }, TaskScheduler.Default);
    }

    private async Task TryPromoteTrayIconOnceAsync()
    {
        if (_disposed || !StartupManager.IsInteractiveDesktopPresent())
            return;

        bool ok = await Task.Run(StartupManager.TryPromoteCurrentTrayIcon);
        if (!ok && !_disposed)
        {
            await Task.Delay(2500);
            if (!_disposed && StartupManager.IsInteractiveDesktopPresent())
                ok = await Task.Run(StartupManager.TryPromoteCurrentTrayIcon);
        }

        if (ok && !_disposed && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
            HardwareSettings.TrayIconAutoPromotedPath = Environment.ProcessPath;
    }

    protected override void Dispose(bool disposing)
    {
        SafeModeService.MarkCleanShutdown();
        if (disposing && !_disposed)
        {
            _disposed = true;
            _hotkeySuspendDepth = 0;
            CustomHotkeyManager.SuspendAllHotkeysForCaptureFactory = null;
            LiveTelemetryMiniMonitorForm.HotkeyChanged -= RegisterMiniMonitorHotkey;
            if (_window.Handle != IntPtr.Zero)
                _ = UnregisterHotKey(_window.Handle, MiniMonitorHotkeyId);
            ExperimentalFnTriggers.Shutdown();
            CentralKeyboardHook.Shutdown();
            AudioInputSwitchService.AfterDefaultInputChanged = null;
            _cleaningMode.Dispose();
            _touchpadService.Dispose();
            _powerModeEvents?.Dispose();
            _backlightSchedule.Dispose();
            _smartBacklight.Dispose();
            _batteryProtection.Dispose();
            _keepAwake.Dispose();
            _appProfiles.Dispose();
            _systemProfiles.Dispose();
            _clipboardHistory.Dispose();
            _circleSearch.Dispose();
            _textLayout.Dispose();
            _micMute.Dispose();
            ExperimentalFeaturesForm.AppearanceOrBehaviorChanged -= OnExperimentalSettingsChanged;
            _windowLayoutProtection.Dispose();
            if (GpuOverclockController.LastKnownClockLimitMhz > 0
                && GpuController.HasDiscreteGpu()
                && GpuController.IsDgpuEnabled()
                && !GpuController.IsDgpuCurrentlySleeping())
            {
                _ = PrivilegedHardware.TryRunGpuClockLimitTaskSync(0, Elevation.Never)
                    || (ExtendedTools.IsAdmin() && GpuOverclockController.TrySetGpuClockLimitDirect(0, out _));
            }
            ApplicationUpdateWatcher.Changed -= OnApplicationUpdateChanged;
            lock (_powerLineDebounceLock)
            {
                _powerLineDebounceCts?.Cancel();
                _powerLineDebounceCts?.Dispose();
                _powerLineDebounceCts = null;
            }
            _batteryDelayCts?.Cancel();
            _batteryDelayCts?.Dispose();
            DisplayShadowBoostController.Reset();
            GpuController.ResetDisplayComfortMode();
            _applicationUpdates.Dispose();
            CustomHotkeyManager.UnregisterAll();
            HideNativeTooltip();
            if (_tooltipHandle != IntPtr.Zero)
                NativeMethods.DestroyWindow(_tooltipHandle);
            _tipForm?.Close();
            _tipForm?.Dispose();
            _tipForm = null;
            _styledTrayMenu?.Close();
            _styledTrayMenu?.Dispose();
            _styledTrayMenu = null;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (_displayNotification != IntPtr.Zero)
            {
                NativeMethods.UnregisterPowerSettingNotification(_displayNotification);
                _displayNotification = IntPtr.Zero;
            }
            if (_lidNotification != IntPtr.Zero)
            {
                NativeMethods.UnregisterPowerSettingNotification(_lidNotification);
                _lidNotification = IntPtr.Zero;
            }
            if (_acDcNotification != IntPtr.Zero)
            {
                NativeMethods.UnregisterPowerSettingNotification(_acDcNotification);
                _acDcNotification = IntPtr.Zero;
            }
            if (_hidNotification != IntPtr.Zero)
            {
                NativeMethods.UnregisterDeviceNotification(_hidNotification);
                _hidNotification = IntPtr.Zero;
            }
            _uiDispatcher.Dispose();
            _trayHoverCard?.Dispose();
            _trayHoverCard = null;
            _profilePicker?.CloseSafely();
            _profilePicker?.Dispose();
            _profilePicker = null;
            _trayHoverTimer.Dispose();
            _deviceChangeTimer.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _window.DestroyHandle();
        }
        base.Dispose(disposing);
    }

    private bool? _cachedHasDgpu;
    private NativePopupMenu CreateMenu()
    {
        var menu = new NativePopupMenu();
        var layout = TrayMenuVisibility.LoadLayout();
        bool hasDgpu = _cachedHasDgpu ??= GpuController.HasDiscreteGpu();
        GpuController.ToggleHunterCallback = UpdateTrayIcon;

        // Верхняя кнопка: «Пульт MagicTray» (1 клик вместо вложенных меню)
        menu.AddItem(
            L.T("⊞ Пульт MagicTray (вкладки)", "⊞ MagicTray Control Deck (tabs)", "⊞ MagicTray 控制台（分栏）"),
            () => ShowCommandPopup(0),
            tooltip: L.T(
                "Быстрый доступ ко всем настройкам ноутбука на 6 вкладках (также открывается левым кликом по иконке).",
                "Quick 6-tab control deck for all laptop settings (also opens on Left-click).",
                "6 个分页快速设置面板（左键点击托盘图标亦可打开）。"),
            role: TrayMenuEntryRole.DeckHeader);
        if (LiveTelemetryMiniMonitorForm.IsOverlayModeActive)
        {
            menu.AddItem(
                L.T("🎮 Выйти из игрового режима мини-монитора", "🎮 Exit mini-monitor game overlay", "🎮 退出迷你监控游戏叠加层"),
                LiveTelemetryMiniMonitorForm.ExitOverlayMode,
                tooltip: L.T(
                    "Возвращает обычное окно мини-монитора с рамкой и кнопкой настроек ⚙ (отменяет сквозные клики).",
                    "Restores the normal bordered mini-monitor window with the ⚙ Settings button.",
                    "恢复带有边框和 ⚙ 设置按钮的普通迷你监控窗口。"));
            menu.AddItem(
                L.T("✕ Закрыть мини-монитор", "✕ Close mini-monitor", "✕ 关闭迷你监控"),
                LiveTelemetryMiniMonitorForm.CloseIfOpen);
        }
        if (ApplicationUpdateWatcher.Available is { } availableUpdate)
        {
            IntPtr updateBadge = TrayIconFactory.CreateUpdateMenuBadgeBitmap();
            string prefix = updateBadge == IntPtr.Zero ? "⬆ " : string.Empty;
            menu.AddItem(
                L.T(
                    $"{prefix}Обновить MagicTray до v{availableUpdate.Version}…",
                    $"{prefix}Update MagicTray to v{availableUpdate.Version}...",
                    $"{prefix}更新 MagicTray 至 v{availableUpdate.Version}..."),
                () => InstallApplicationUpdate(availableUpdate),
                tooltip: L.T(
                    "Доступна новая версия MagicTray на GitHub Releases — открыть окно обновления и установить.",
                    "A new MagicTray release is available on GitHub Releases — open updater to install.",
                    "GitHub Releases 有新版 MagicTray — 点击打开更新窗口并安装。"),
                iconBitmap: updateBadge,
                role: TrayMenuEntryRole.UpdateBanner);
        }
        menu.AddSeparator();

        // 1. Все разделы, назначенные в «Основное меню» — плоский вид без двойного проваливания.
        PopulateSectionsForPlacement(menu, TrayMenuPlacement.Main, layout, hasDgpu);

        // 2. Разделы, назначенные в «Доп. настройки» — отдельное подменю, управляемое Конструктором меню трея.
        var extraMenu = menu.CreateDetachedSubMenu();
        if (PopulateSectionsForPlacement(extraMenu, TrayMenuPlacement.Extra, layout, hasDgpu)
            && extraMenu.ItemCount > 0)
        {
            menu.AddSeparator();
            menu.AttachSubMenu(
                L.T("Доп. настройки", "More settings", "更多设置"),
                extraMenu,
                tooltip: L.T(
                    "Функции, перенесённые в «Доп. настройки» через Конструктор меню трея.",
                    "Features placed into \"More settings\" via the Tray Menu Constructor.",
                    "通过托盘菜单自定义器移至「更多设置」的功能。"),
                role: TrayMenuEntryRole.MoreSettingsSubMenu);
        }
        else
        {
            extraMenu.Dispose();
        }

        // 3. Постоянный служебный блок внизу основного меню.
        menu.AddSeparator();
        menu.AddItem(
            L.T("Конструктор меню трея...", "Customize tray menu...", "自定义托盘菜单..."),
            () =>
            {
                TrayCommandPopup.CloseIfUnpinned();
                TrayMenuVisibility.ShowDialog();
            },
            tooltip: L.T(
                "Настройка расположения всех функций и меток фоновой работы/прав администратора.",
                "Customize menu layout and inspect background/admin badges.",
                "自定义菜单布局并查看后台与管理员权限标记。"),
            role: TrayMenuEntryRole.ConstructorFooter);
        if (SafeModeService.IsSafeMode)
        {
            menu.AddItem(
                L.T("⚠ Безопасный режим: перезапустить обычно", "⚠ Safe Mode active: restart normally", "⚠ 安全模式：正常重启"),
                () => SafeModeService.RestartWithMode(safeMode: false, ExitThread),
                tooltip: L.T(
                    "Перезапускает MagicTray в обычном режиме с включением сохранённых экспериментальных функций.",
                    "Restarts MagicTray in normal mode with saved experimental settings active.",
                    "以正常模式重启 MagicTray 并恢复实验性功能。"),
                role: TrayMenuEntryRole.SafeModeBanner);
        }
        menu.AddItem(
            L.T("Справка и контакты...", "Help & Contacts...", "帮助与联系..."),
            ExtendedTools.ShowInfoAndHelpDialog,
            tooltip: L.T("Состояние износа батареи, светлая/тёмная тема, бэкап настроек, диагностика и справка.", "Battery health, light/dark theme, settings backup, diagnostics, and quick help.", "显示电池健康度、主题、配置备份、诊断及工具简要说明。"),
            iconBitmap: TrayIconFactory.CreateInfoMenuBadgeBitmap(),
            role: TrayMenuEntryRole.HelpFooter);
        menu.AddSeparator();
        menu.AddItem(
            L.T("Запускать вместе с Windows", "Start with Windows", "开机自启动"),
            ToggleStartup,
            @checked: StartupManager.IsEnabled,
            tooltip: L.T("Автоматический запуск MagicTray в трее при входе в Windows.", "Automatically launch MagicTray in the tray on Windows startup.", "开机登录 Windows 时自动在托盘启动 MagicTray。"),
            role: TrayMenuEntryRole.StartupFooter);
        menu.AddItem(
            L.T("Перезапустить MagicTray", "Restart MagicTray", "重启 MagicTray"),
            RestartApplication,
            tooltip: L.T(
                "Перезапускает программу с сохранением текущего уровня прав и параметров.",
                "Restarts MagicTray preserving current privileges and startup arguments.",
                "保持当前权限与参数重启 MagicTray。"));
        menu.AddItem(L.T("Выход", "Exit", "退出"), ExitThread, role: TrayMenuEntryRole.ExitFooter);

        return menu;
    }

    internal static IReadOnlyList<TrayMenuVisibility.SectionDef> GetSectionsForPlacement(
        TrayMenuPlacement placement,
        IDictionary<string, TrayMenuPlacement> layout)
    {
        return TrayMenuVisibility.Sections
            .Where(sec => TrayMenuVisibility.GetPlacement(sec.Id, layout) == placement)
            .ToArray();
    }

    private bool PopulateSectionsForPlacement(
        NativePopupMenu target,
        TrayMenuPlacement placement,
        IDictionary<string, TrayMenuPlacement> layout,
        bool hasDgpu)
    {
        string? lastGroup = null;
        bool addedAny = false;
        foreach (var sec in GetSectionsForPlacement(placement, layout))
        {
            int countBefore = target.ItemCount;
            if (lastGroup is not null && sec.Group != lastGroup)
                target.AddSeparator();
            if (PopulateMenuSection(target, sec.Id, hasDgpu, flatOnly: true))
            {
                lastGroup = sec.Group;
                addedAny = true;
            }
            else if (target.ItemCount == countBefore + 1)
            {
                NativeMethods.DeleteMenu(target.Handle, (uint)countBefore, NativeMethods.MfByPosition);
            }
        }
        return addedAny;
    }

    private static bool IsSectionApplicable(string sectionId, bool hasDgpu) => sectionId switch
    {
        "touchpad" => TouchpadHapticsController.IsSupported(),
        "hunter_mode" or "gpu_oc" => hasDgpu,
        "auto_power" => hasDgpu || HardwareCapabilities.Current.HasMultipleRefreshRates,
        "fan_dust_clean" => HardwareCapabilities.Current.HasHonorWmi
            && (HardwareSettings.DustCleanSupported == true || HardwareSettings.CustomFanCurveSupported == true),
        "charge_turbo" => HardwareCapabilities.Current.HasHonorWmi && HardwareSettings.ChargeTurboSupported != false,
        "lid_power_on" => HardwareCapabilities.Current.HasHonorWmi && HardwareSettings.LidPowerOnSupported != false,
        "charge_limit" or "power_mode" or "keyboard" or "drivers" => HardwareCapabilities.Current.HasHonorWmi,
        "spatial_audio" => SpatialAudioController.IsSupported(),
        _ => true
    };

    private void DisableAllBackgroundServices()
    {
        GpuController.AutoPowerModeEnabled = false;
        ClearAutoBatteryRestoreState();
        HardwareSettings.SmartBacklightMouseWake = false;
        HardwareSettings.SmartBacklightOffOnLock = false;
        HardwareSettings.SmartBacklightOffLowBattery = false;
        HardwareSettings.SmartBacklightAlsEnabled = false;
        _smartBacklight.SyncTimerState();

        if (HardwareSettings.BacklightScheduleEnabled)
        {
            HardwareSettings.BacklightScheduleEnabled = false;
            _ = _backlightSchedule.SettingsChangedAsync();
        }

        _appProfiles.DisableAllProfiles();
        _systemProfiles.DisableScenarios();
        _keepAwake.Stop(silent: true);
        if (HardwareSettings.AutoDisableTouchpadOnMouse)
        {
            HardwareSettings.AutoDisableTouchpadOnMouse = false;
            _lastAutoDisabledTouchpadState = null;
            _ = PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(true, Elevation.Never);
        }
        if (HardwareSettings.TextLayoutAutoSwitchKeyboard)
            HardwareSettings.TextLayoutAutoSwitchKeyboard = false;
        HardwareSettings.ExperimentalBatteryOverheatGuardEnabled = false;
        HardwareSettings.ExperimentalBatteryCalibrationReminderDays = 0;
        HardwareSettings.ExperimentalWindowLayoutProtectionEnabled = false;
        _windowLayoutProtection.Stop();
        HardwareSettings.ExperimentalFnTriggersEnabled = false;
        HardwareSettings.ExperimentalFnMultimediaHookEnabled = false;
        HardwareSettings.ExperimentalFnSuppressMultimediaDefault = false;
        ExperimentalFnTriggers.SyncHookState();
        if (HardwareSettings.ExperimentalHwinfoExportEnabled)
        {
            HardwareSettings.ExperimentalHwinfoExportEnabled = false;
            HwinfoSensorExportService.Cleanup();
        }
        if (HardwareSettings.ExperimentalClamshellAcEnabled)
        {
            HardwareSettings.ExperimentalClamshellAcEnabled = false;
            ClamshellService.Sync();
        }
        _batteryDelayCts?.Cancel();
        _batteryDelayCts?.Dispose();
        _batteryDelayCts = null;
        GpuController.ApplyTurboBoostPolicy();
        HardwareSettings.BackgroundFeaturesHiddenOnDeck = false;
    }

    private void ToggleBackgroundModeFromService()
    {
        DisableAllBackgroundServices();
        ShowGpuBalloon(L.T(
            "Все фоновые службы отключены. Все настройки остаются доступны в Пульте и меню.",
            "All background services disabled. All settings remain accessible in the Deck and menu.",
            "已关闭所有后台服务，控制台与菜单中的各项设置仍保留可见以便随时启用。"));
    }

    private void ShowCommandPopup(int initialTab = 0)
    {
        if (_disposed)
            return;

        TrayCommandPopup.Toggle(
            initialTab,
            _systemProfiles,
            _smartBacklight,
            _backlightSchedule,
            _batteryProtection,
            _keepAwake,
            _clipboardHistory,
            _circleSearch,
            _textLayout,
            UpdateTrayIcon,
            ShowGpuBalloon,
            () => { _ = ShowDriverManager(); },
            () => TrayMenuVisibility.ShowDialog(),
            ExtendedTools.ShowInfoAndHelpDialog,
            CustomHotkeyManager.ShowDialog,
            () => _appProfiles.ShowDialog(),
            ShowFnKeysDialog,
            InstallApplicationUpdate,
            ToggleBackgroundModeFromService,
            onDgpuManualToggled: _ =>
            {
                _autoDisabledDgpuOnBattery = false;
                PersistAutoBatteryRestoreState();
            },
            onAutoPowerDisabled: ClearAutoBatteryRestoreState);
    }

    private void ShowFnKeysDialog()
    {
        if (!HardwareCapabilities.Current.HasHonorWmi) return;
        GpuController.ShowFnKeyActionDialog("F12");
    }

    private bool PopulateMenuSection(NativePopupMenu target, string sectionId, bool hasDgpu, bool flatOnly = false)
    {
        switch (sectionId)
        {
            case "perf_profiles":
            {
                var snap = _systemProfiles.GetProfilesSnapshot();
                string title = _systemProfiles.ActiveSlot >= 0
                    ? L.T($"Профили: {_systemProfiles.GetSlotDisplayName(_systemProfiles.ActiveSlot)}",
                          $"Profiles: {_systemProfiles.GetSlotDisplayName(_systemProfiles.ActiveSlot)}",
                          $"配置：{_systemProfiles.GetSlotDisplayName(_systemProfiles.ActiveSlot)}")
                    : L.T("Профили и производительность", "Profiles & Performance", "性能与场景配置");
                var profSub = target.AddSubMenu(
                    title,
                    L.T("5 профилей настроек (до перезагрузки), режим BIOS и центр производительности.",
                        "5 session profiles (reset on reboot), BIOS mode, and Performance Deck.",
                        "5 组会话配置（重启恢复）、BIOS 模式与性能控制。"));

                profSub.AddItem(
                    L.T("⊞ Пульт: Графика и профили...", "⊞ Deck: Graphics & Profiles...", "⊞ 控制台：性能与配置..."),
                    () => ShowCommandPopup(1));
                profSub.AddSeparator();

                if (HardwareCapabilities.Current.HasHonorWmi)
                {
                    if (HardwareCapabilities.Current.SupportsHonorWinModes)
                    {
                        var curBiosMode = BiosPowerModeController.GetCurrentMode(isFiveMode: true);
                        foreach (var mode in BiosPowerModeController.FiveModeOrder)
                        {
                            var captured = mode;
                            profSub.AddItem(
                                BiosPowerModeController.GetDisplayName(captured),
                                () => _ = ApplyBiosPowerModeAsync(captured),
                                @checked: curBiosMode == captured);
                        }
                    }
                    else
                    {
                        PowerUnlockMenu.Build(profSub, UpdateTrayIcon);
                        if (HardwareCapabilities.Current.SupportsHunterMode)
                        {
                            bool hunterActive = HardwareSettings.HunterModeActive;
                            profSub.AddItem(
                                "HUNTER",
                                () =>
                                {
                                    bool targetHunter = !hunterActive;
                                    if (targetHunter && !PerformanceModePolicy.CanEnable(out var reason))
                                    {
                                        MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                                        return;
                                    }
                                    _ = HardwareCommand.ApplyAsync(
                                        () => PrivilegedHardware.TryRunHunterTaskAsync(targetHunter),
                                        "--set-hunter",
                                        targetHunter.ToString(),
                                        L.T("Не удалось переключить режим HUNTER.", "Could not switch HUNTER mode.", "无法切换 HUNTER 模式。"),
                                        () =>
                                        {
                                            bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
                                            var mode = targetHunter
                                                ? (isFiveMode ? HonorBiosPowerMode.UltimateHunter : HonorBiosPowerMode.Hunter)
                                                : HonorBiosPowerMode.Smart;
                                            BiosPowerModeController.SyncStateFromRawCode(BiosPowerModeController.ToRawCode(mode, isFiveMode), isFiveMode);
                                            UpdateTrayIcon();
                                        });
                                },
                                @checked: hunterActive,
                                tooltip: L.T("Максимальная мощность и обороты вентиляторов (от штатного БП).", "Max GPU/CPU wattage and fan speed (original AC charger).", "最大功耗与风扇转速（需原装充电器）。"));
                        }
                    }
                    profSub.AddSeparator();
                }

                for (int i = 0; i < snap.Count; i++)
                {
                    int slotIdx = i;
                    var p = snap[i];
                    if (!p.Enabled && _systemProfiles.ActiveSlot != slotIdx)
                        continue;
                    profSub.AddItem(
                        $"{slotIdx + 1}. {p.Name}",
                        () => _systemProfiles.ApplyProfileSlot(slotIdx),
                        @checked: _systemProfiles.ActiveSlot == slotIdx,
                        tooltip: SystemProfileService.DescribeProfileShort(p, HardwareCapabilities.Current));
                }

                profSub.AddSeparator();
                if (_systemProfiles.ActiveSlot >= 0)
                {
                    profSub.AddItem(
                        L.T("Сбросить активный профиль", "Reset active profile", "重置当前配置"),
                        () => _systemProfiles.ResetActiveProfile());
                }
                profSub.AddItem(
                    L.T("Настроить 5 профилей и сценарии...", "Configure 5 profiles & scenarios...", "配置 5 组方案与场景..."),
                    () => _systemProfiles.ShowManagerDialog());
                return true;
            }

            case "igpu_mode":
            {
                var curIgpu = GpuController.CurrentEffectiveIgpuPowerMode;
                var igpuSub = target.AddSubMenu(
                    $"{L.T("Встроенная графика (iGPU)", "Integrated GPU (iGPU)", "核显功耗模式 (iGPU)")}: {GpuController.GetIgpuModeLabel(curIgpu)}",
                    L.T("Режим питания встроенной графики Intel Arc / Iris Xe / AMD Radeon (без сторонних драйверов).",
                        "Power mode for integrated Intel Arc / Iris Xe / AMD Radeon graphics.",
                        "Intel / AMD 核显电源性能模式（无需第三方驱动）。"));
                foreach (var mode in new[]
                {
                    GpuController.IntegratedGpuPowerMode.MaxPerformance,
                    GpuController.IntegratedGpuPowerMode.Balanced,
                    GpuController.IntegratedGpuPowerMode.MaxBattery
                })
                {
                    var m = mode;
                    igpuSub.AddItem(
                        GpuController.GetIgpuModeLabel(m),
                        () =>
                        {
                            GpuController.ApplyIntegratedGpuPowerMode(m, persist: true);
                            ShowGpuBalloon(L.T(
                                $"Встроенная графика (iGPU): {GpuController.GetIgpuModeLabel(m)}.",
                                $"Integrated GPU (iGPU): {GpuController.GetIgpuModeLabel(m)}.",
                                $"核显模式：{GpuController.GetIgpuModeLabel(m)}。"));
                        },
                        @checked: curIgpu == m);
                }
                return true;
            }

            case "charge_limit":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi) return false;
                if (flatOnly)
                {
                    string cur = HardwareSettings.BatteryProtection switch
                    {
                        BatteryProtectionMode.Home => L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"),
                        BatteryProtectionMode.Office => L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"),
                        BatteryProtectionMode.Travel => L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"),
                        _ => L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)")
                    };
                    var batSub = target.AddSubMenu(
                        L.T($"Заряд батареи ({cur})", $"Battery Charge ({cur})", $"电池充电 ({cur})"),
                        L.T("Пороги заряда BIOS, разовая зарядка до 100%, быстрая зарядка и крышка от сети.",
                            "BIOS charge thresholds, 100% once, Charge Turbo, and Remote Work lid mode.",
                            "BIOS 充电上限、单次充至 100%、快充与插电合盖。"));
                    BatteryProtectionMenu.Build(batSub, ShowGpuBalloon);
                    batSub.AddSeparator();

                    if (HardwareSettings.ChargeTurboSupported != false)
                    {
                        bool chargeTurboOn = HardwareSettings.ChargeTurboEnabled ?? false;
                        batSub.AddItem(
                            L.T("Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)"),
                            async () => await HardwareCommand.ApplyAsync(
                                () => PrivilegedHardware.TryRunChargeTurboTaskAsync(!chargeTurboOn),
                                "--set-charge-turbo",
                                (!chargeTurboOn).ToString(),
                                L.T("Не удалось переключить быструю зарядку.", "Could not toggle Charge Turbo.", "无法切换极速充电。"),
                                () =>
                                {
                                    HardwareSettings.ChargeTurboSupported = true;
                                    HardwareSettings.ChargeTurboEnabled = !chargeTurboOn;
                                }),
                            @checked: chargeTurboOn);
                    }

                    bool remoteOn = ExtendedTools.RemoteWorkMode.IsEnabled;
                    batSub.AddItem(
                        L.T("Удалённая работа (закрытая крышка от сети)", "Remote work (stay awake on AC)", "远程工作（插电合盖不休眠）"),
                        () => ExtendedTools.RemoteWorkMode.Toggle(),
                        @checked: remoteOn);

                    batSub.AddSeparator();
                    batSub.AddItem(
                        L.T("⊞ Подробнее: Питание и крышка...", "⊞ More: Power & Lid deck...", "⊞ 打开电源控制面板..."),
                        () => ShowCommandPopup(2));
                    return true;
                }
                var batterySub = target.AddSubMenu(
                    L.T("Ограничение заряда", "Charge limit", "充电限制"),
                    L.T("Ограничение диапазона заряда для продления срока службы батареи.",
                        "Limit the charge range to extend battery lifespan.",
                        "限制充电区间，延长电池寿命。"));
                batterySub.AddItem(
                    L.T("⊞ Подробное окно: Питание и крышка...", "⊞ Detailed window: Power & Lid...", "⊞ 详细窗口：电源与开盖..."),
                    () => HubDialogs.ShowPowerAndBatteryHub(_batteryProtection, _keepAwake, ShowGpuBalloon));
                batterySub.AddSeparator();
                BatteryProtectionMenu.Build(batterySub, ShowGpuBalloon);
                return true;
            }

            case "keyboard":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi) return false;
                if (flatOnly)
                {
                    var kbSub = target.AddSubMenu(
                        L.T("Клавиатура и подсветка", "Keyboard & Backlight", "键盘与背光"),
                        L.T("Уровень подсветки, автоподсветка по датчику света (ALS) и Fn-Lock.",
                            "Backlight brightness, ambient light sensor (ALS), and Fn-Lock.",
                            "背光亮度、光感自动调节与 Fn 锁定。"));
                    var curKb = HardwareSettings.KeyboardBacklight;
                    kbSub.AddItem(L.T("Подсветка: Выключена", "Backlight: Off", "背光：关"), () => _ = KeyboardBacklightMenu.ApplyLevelAsync(KeyboardBacklightLevel.Off, _backlightSchedule, _smartBacklight), @checked: curKb == KeyboardBacklightLevel.Off);
                    kbSub.AddItem(L.T("Подсветка: Слабая", "Backlight: Weak", "背光：弱"), () => _ = KeyboardBacklightMenu.ApplyLevelAsync(KeyboardBacklightLevel.Low, _backlightSchedule, _smartBacklight), @checked: curKb == KeyboardBacklightLevel.Low);
                    kbSub.AddItem(L.T("Подсветка: Сильная", "Backlight: Strong", "背光：强"), () => _ = KeyboardBacklightMenu.ApplyLevelAsync(KeyboardBacklightLevel.High, _backlightSchedule, _smartBacklight), @checked: curKb == KeyboardBacklightLevel.High);

                    if (AmbientLightSensor.IsSensorAvailable())
                    {
                        kbSub.AddSeparator();
                        bool alsOn = HardwareSettings.SmartBacklightAlsEnabled;
                        kbSub.AddItem(
                            L.T("Автоподсветка по датчику света (ALS)", "Auto backlight via ambient sensor (ALS)", "光感自动调节 (ALS)"),
                            () =>
                            {
                                HardwareSettings.SmartBacklightAlsEnabled = !alsOn;
                                _smartBacklight.NotifyAlsSettingsChanged();
                            },
                            @checked: alsOn);
                    }
                    else if (HardwareSettings.SmartBacklightAlsEnabled)
                    {
                        HardwareSettings.SmartBacklightAlsEnabled = false;
                        _smartBacklight.SyncTimerState();
                    }

                    if (HardwareSettings.FnLockSupported != false)
                    {
                        bool fnLock = HardwareSettings.FnLockEnabled == true;
                        kbSub.AddItem(
                            L.T("Fn-Lock (приоритет F1–F12)", "Fn-Lock (F1–F12 priority)", "Fn 锁定（F1–F12）"),
                            () => _ = HardwareCommand.ApplyAsync(
                                () => PrivilegedHardware.TryRunFnLockTaskAsync(!fnLock),
                                "--set-fn-lock", (!fnLock).ToString(),
                                L.T("Не удалось переключить Fn-Lock.", "Could not toggle Fn-Lock.", "无法切换 Fn 锁定。"),
                                () => { HardwareSettings.FnLockEnabled = !fnLock; HardwareSettings.FnLockSupported = true; }),
                            @checked: fnLock);
                    }
                    kbSub.AddSeparator();
                    kbSub.AddItem(
                        L.T("Пользовательские хоткеи...", "Custom hotkeys...", "自定义快捷键..."),
                        () => CustomHotkeyManager.ShowDialog(),
                        tooltip: L.T(
                            "Настройка собственных сочетаний клавиш (Ctrl / Alt / Shift) для функций MagicTray, программ и ссылок.",
                            "Configure custom global keyboard shortcuts (Ctrl / Alt / Shift) for MagicTray actions, apps, and URLs.",
                            "为 MagicTray 功能、程序和链接配置自定义全局快捷键（支持 Ctrl / Alt / Shift）。"));
                    var fnSubInKb = kbSub.AddSubMenu(
                        L.T("Клавиши Fn + F10–F12", "Fn + F10–F12 keys", "Fn + F10–F12 快捷键"),
                        L.T("Назначение быстрых действий на фирменные клавиши ноутбука Fn + F10, F11 и F12.", "Assign quick actions to laptop firmware keys Fn + F10, F11, and F12.", "为笔记本功能键 Fn + F10/F11/F12 分配快捷操作。"));
                    foreach (var k in new[] { "F10", "F11", "F12" })
                    {
                        var keyTag = k;
                        fnSubInKb.AddItem(
                            $"Fn + {keyTag}: {GpuController.GetFnKeyActionLabel(keyTag)}...",
                            () =>
                            {
                                if (GpuController.ShowFnKeyActionDialog(keyTag))
                                    ShowGpuBalloon($"Fn + {keyTag}: {GpuController.GetFnKeyActionLabel(keyTag)}");
                            });
                    }
                    kbSub.AddSeparator();
                    kbSub.AddItem(
                        L.T("⊞ Таймер, расписание и порог ALS...", "⊞ Timer, schedule & ALS threshold...", "⊞ 定时、计划与光感阈值..."),
                        () => HubDialogs.ShowKeyboardHub(_smartBacklight, _backlightSchedule, ShowGpuBalloon));
                    kbSub.AddItem(
                        L.T("⊞ Вкладка «Хоткеи» в пульте...", "⊞ Open Hotkeys tab in Deck...", "⊞ 打开控制台快捷键页..."),
                        () => ShowCommandPopup(TrayCommandPopup.HotkeysTabIndex));
                    return true;
                }
                var backlightSub = target.AddSubMenu(
                    L.T("Клавиатура", "Keyboard", "键盘"),
                    L.T("Уровень подсветки, таймаут, расписание и Fn-Lock.",
                        "Backlight level, timeout, schedule and Fn-Lock.",
                        "背光亮度、超时、计划与 Fn 锁定。"));
                backlightSub.AddItem(
                    L.T("⊞ Подробное окно: Подсветка клавиатуры...", "⊞ Detailed window: Keyboard Backlight...", "⊞ 详细窗口：键盘背光..."),
                    () => HubDialogs.ShowKeyboardHub(_smartBacklight, _backlightSchedule, ShowGpuBalloon));
                backlightSub.AddSeparator();
                KeyboardBacklightMenu.Build(backlightSub, _backlightSchedule, _smartBacklight);
                return true;
            }

            case "touchpad":
            {
                if (!TouchpadHapticsController.IsSupported()) return false;
                if (flatOnly)
                {
                    var curTp = HardwareSettings.TouchpadHaptics;
                    var tpSub = target.AddSubMenu(
                        L.T("Тачпад (виброотклик)", "Touchpad (haptics)", "触控板（触觉）"),
                        L.T("Быстрое переключение интенсивности вибрации тачпада Goodix.",
                            "Quick switch for Goodix haptic touchpad feedback.",
                            "快速切换 Goodix 触控板振动强度。"));
                    void AddTpItem(string lbl, TouchpadHapticsLevel lvl)
                        => tpSub.AddItem(lbl, () =>
                        {
                            try { TouchpadHapticsController.SetLevel(lvl); HardwareSettings.TouchpadHaptics = lvl; } catch { }
                        }, @checked: curTp == lvl);
                    AddTpItem(L.T("Вибрация: Слабо", "Haptics: Soft", "振动：弱"), TouchpadHapticsLevel.Low);
                    AddTpItem(L.T("Вибрация: Средне", "Haptics: Medium", "振动：中"), TouchpadHapticsLevel.Medium);
                    AddTpItem(L.T("Вибрация: Сильно", "Haptics: Strong", "振动：强"), TouchpadHapticsLevel.High);
                    tpSub.AddSeparator();
                    tpSub.AddItem(L.T("⊞ Открыть вкладку в пульте...", "⊞ Open in Control Deck...", "⊞ 打开控制面板..."), () => ShowCommandPopup(TrayCommandPopup.ToolsTabIndex));
                    return true;
                }
                var touchpadSub = target.AddSubMenu(
                    L.T("Тачпад", "Touchpad", "触控板"),
                    L.T("Интенсивность виброотклика, сила нажатия и жесты тачпада.",
                        "Vibration strength, press sensitivity and touchpad gestures.",
                        "振动强度、按压力度与触控板手势。"));
                TouchpadMenu.Build(touchpadSub);
                return true;
            }

            case "power_mode":
                if (!HardwareCapabilities.Current.HasHonorWmi) return false;
                if (HardwareCapabilities.Current.SupportsHonorWinModes)
                {
                    var curBiosMode = BiosPowerModeController.GetCurrentMode(isFiveMode: true);
                    foreach (var mode in BiosPowerModeController.FiveModeOrder)
                    {
                        var captured = mode;
                        target.AddItem(
                            BiosPowerModeController.GetDisplayName(captured),
                            () => _ = ApplyBiosPowerModeAsync(captured),
                            @checked: curBiosMode == captured);
                    }
                }
                else
                {
                    PowerUnlockMenu.Build(target, UpdateTrayIcon);
                }
                return true;

            case "dgpu":
                if (hasDgpu)
                {
                    bool dgpuOn = GpuController.IsDgpuEnabled();
                    target.AddItem(
                        L.T("NVIDIA RTX (dGPU)", "NVIDIA RTX (dGPU)", "NVIDIA 独立显卡 (dGPU)"),
                        () => _ = ToggleDgpuAsync(!dgpuOn, changeRefreshRate: false),
                        @checked: dgpuOn,
                        tooltip: L.T("Галочка = дискретная видеокарта NVIDIA включена. Снимите галочку для полного отключения и экономии батареи.", "Checked = discrete NVIDIA GPU enabled. Uncheck to disable for maximum battery life.", "勾选 = 启用 NVIDIA 独立显卡；取消勾选以关闭独显省电。"));
                }
                else
                {
                    target.AddItem(L.T("NVIDIA dGPU: не обнаружена", "NVIDIA dGPU: not detected", "NVIDIA 独显：未检测到"), null, enabled: false);
                }
                return true;

            case "color_profiles":
            {
                if (flatOnly)
                {
                    var rates = GpuController.GetSupportedRefreshRates();
                    int curHz = GpuController.GetCurrentRefreshRate();
                    string dispTitle = curHz > 0
                        ? L.T($"Экран ({curHz} Гц) и цвет", $"Display ({curHz} Hz) & Color", $"屏幕 ({curHz} Hz) 与色彩")
                        : L.T("Экран и цветовые профили", "Display & Color profiles", "屏幕与色彩配置");
                    var dispSub = target.AddSubMenu(
                        dispTitle,
                        L.T("Частота экрана (Гц), цветовые профили, защита глаз и чёрная шторка.",
                            "Refresh rate (Hz), color profiles, eye care, and blackout curtain.",
                            "屏幕刷新率、色彩配置、护眼与黑屏遮罩。"));
                    if (rates.Count > 1)
                    {
                        foreach (int hz in rates)
                        {
                            int targetHz = hz;
                            dispSub.AddItem(
                                $"{hz} " + L.T("Гц", "Hz", "Hz"),
                                () =>
                                {
                                    int applied = GpuController.SetDisplayRefreshRateExact(targetHz);
                                    ShowGpuBalloon(L.T($"Частота экрана: {applied} Гц.", $"Refresh rate: {applied} Hz.", $"刷新率：{applied} Hz。"));
                                },
                                @checked: hz == curHz);
                        }
                        dispSub.AddSeparator();
                    }

                    var (pActive, _) = ExtendedTools.DisplayColorManager.GetMenuState();
                    var pCurColor = ExtendedTools.DisplayColorManager.CurrentPreset;
                    var pCurCustom = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
                    bool pNoCustom = string.IsNullOrEmpty(pCurCustom);
                    if (ExtendedTools.DisplayColorManager.SupportsBuiltInPresets())
                    {
                        dispSub.AddItem("Native", () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.Native), enabled: pActive, @checked: pNoCustom && pCurColor == ExtendedTools.DisplayColorPreset.Native);
                        dispSub.AddItem("sRGB", () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.Srgb), enabled: pActive, @checked: pNoCustom && pCurColor == ExtendedTools.DisplayColorPreset.Srgb);
                        dispSub.AddItem("DCI-P3", () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.DciP3), enabled: pActive, @checked: pNoCustom && pCurColor == ExtendedTools.DisplayColorPreset.DciP3);
                        if (ExtendedTools.DisplayColorManager.IsBuiltInPanelDetected())
                            dispSub.AddItem("Notebookcheck", () => ExtendedTools.DisplayColorManager.ApplyCustomProfile("notebookcheck.icm", isEmbedded: true), enabled: pActive, @checked: string.Equals(pCurCustom, "notebookcheck.icm", StringComparison.OrdinalIgnoreCase));
                        dispSub.AddSeparator();
                    }
                    else
                    {
                        bool canCustomDisp = ExtendedTools.DisplayColorManager.CanApplyCustomProfiles();
                        foreach (var up in ExtendedTools.DisplayColorManager.GetUserProfiles())
                        {
                            string profName = up;
                            dispSub.AddItem(profName, () => ExtendedTools.DisplayColorManager.ApplyCustomProfile(profName, isEmbedded: false), enabled: canCustomDisp, @checked: string.Equals(pCurCustom, profName, StringComparison.OrdinalIgnoreCase));
                        }
                        dispSub.AddSeparator();
                    }
                    dispSub.AddItem(L.T("Защита глаз / Эл. книга (цикл)", "Eye care / E-book (cycle)", "护眼 / 电子书（循环）"), () => GpuController.CycleDisplayComfortMode());
                    var sbLevel = DisplayShadowBoostController.CurrentLevel;
                    dispSub.AddItem(
                        L.T($"Тени для шутеров: {DisplayShadowBoostController.GetLevelLabel(sbLevel)} (цикл)",
                            $"Shooter shadow boost: {DisplayShadowBoostController.GetLevelLabel(sbLevel)} (cycle)",
                            $"射击暗部提亮：{DisplayShadowBoostController.GetLevelLabel(sbLevel)}（循环）"),
                        () => DisplayShadowBoostController.Cycle(ShowGpuBalloon),
                        @checked: sbLevel != ShadowBoostLevel.Off,
                        tooltip: L.T(
                            "Высветляет тёмные участки встроенного экрана (Intel и AMD, любая матрица) для лучшей видимости в тёмных шутерах; сбрасывается при выходе.",
                            "Lifts dark shadows on the built-in display (Intel & AMD, any panel) for better visibility in dark shooters; resets on exit.",
                            "为笔记本内置屏幕提亮暗处阴影（兼容 Intel 与 AMD 及各类面板），提升暗色射击游戏能见度；退出自动恢复。"));
                    dispSub.AddItem(L.T("Вкл / Выкл встроенный экран", "Toggle built-in display", "开关内置屏幕"),
                        () => InternalDisplayController.ToggleBuiltInDisplay(ShowGpuBalloon),
                        @checked: InternalDisplayController.IsExternalOnlyActive,
                        tooltip: L.T(
                            "То же, что режим монитор/удалёнка: при ≥2 экранах отключает встроенную матрицу через Windows; на 1 экране включает чёрную шторку.",
                            "Turns off built-in panel via Windows when ≥2 monitors exist (monitor/remote mode), or falls back to blackout on 1 screen.",
                            "连接多个显示器时通过 Windows 关闭内置屏幕，单屏时安全启用黑屏遮罩。"));
                    dispSub.AddItem(L.T("Чёрная шторка (погасить экран)", "Blackout screen", "黑屏遮罩"),
                        CustomHotkeyManager.TriggerBuiltInScreenOff,
                        tooltip: L.T(
                            "Накладывает чёрный экран и снижает яркость до 0% без ухода ноутбука в сон. Выход: любая клавиша или клик мыши (яркость восстановится).",
                            "Overlays black and dims brightness to 0% without sleeping. Press any key or click to exit (brightness restores).",
                            "以黑色遮罩覆屏并将亮度降至 0% 而不进入睡眠。按任意键或点击鼠标恢复。"));
                    return true;
                }
                var colorSub = target.AddSubMenu(L.T("Цветовые профили и экран", "Color profiles & Display", "色彩配置与屏幕"));
                colorSub.AddItem(
                    L.T("⊞ Подробное окно: Экран и цвет...", "⊞ Detailed window: Display & Color...", "⊞ 详细窗口：屏幕与色彩..."),
                    () => HubDialogs.ShowDisplayHub(ShowGpuBalloon));
                colorSub.AddSeparator();
                var (panelActive, panelLabel) = ExtendedTools.DisplayColorManager.GetMenuState();
                bool hasBuiltInPresets = ExtendedTools.DisplayColorManager.SupportsBuiltInPresets();
                bool canCustom = ExtendedTools.DisplayColorManager.CanApplyCustomProfiles();
                var curColor = ExtendedTools.DisplayColorManager.CurrentPreset;
                var curCustom = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
                bool noCustom = string.IsNullOrEmpty(curCustom);

                colorSub.AddItem(panelLabel, null, enabled: false);
                colorSub.AddSeparator();
                if (hasBuiltInPresets)
                {
                    colorSub.AddItem(L.T("Native (стандартный)", "Native (default)", "Native（默认）"),
                        () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.Native),
                        enabled: panelActive,
                        @checked: noCustom && curColor == ExtendedTools.DisplayColorPreset.Native,
                        tooltip: L.T("Полный цветовой охват матрицы без ограничений.", "Full native display color gamut.", "屏幕原生完整色域。"));
                    colorSub.AddItem("sRGB",
                        () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.Srgb),
                        enabled: panelActive,
                        @checked: noCustom && curColor == ExtendedTools.DisplayColorPreset.Srgb,
                        tooltip: L.T("Точные естественные цвета для веба, офиса и большинства игр.", "Accurate natural colors for web, office, and most games.", "适合网页、办公与多数游戏的自然色彩。"));
                    colorSub.AddItem("DCI-P3",
                        () => ExtendedTools.DisplayColorManager.Apply(ExtendedTools.DisplayColorPreset.DciP3),
                        enabled: panelActive,
                        @checked: noCustom && curColor == ExtendedTools.DisplayColorPreset.DciP3,
                        tooltip: L.T("Расширенный кинематографический охват для видео и обработки фото.", "Wide cinema color gamut for video and photo editing.", "适合视频与图片编辑的广色域。"));

                    if (ExtendedTools.DisplayColorManager.IsBuiltInPanelDetected())
                    {
                        bool isNb = string.Equals(curCustom, "notebookcheck.icm", StringComparison.OrdinalIgnoreCase);
                        colorSub.AddItem(L.T("Notebookcheck (калибровка LHC90E2)", "Notebookcheck (LHC90E2 calibration)", "Notebookcheck（LHC90E2 校色）"),
                            () => ExtendedTools.DisplayColorManager.ApplyCustomProfile("notebookcheck.icm", isEmbedded: true),
                            enabled: panelActive,
                            @checked: isNb,
                            tooltip: L.T("Калибровочный профиль от Notebookcheck для матрицы LHC90E2.", "Notebookcheck calibration profile for LHC90E2 panel.", "Notebookcheck 为 LHC90E2 面板提供的校色文件。"));
                    }
                }

                var userProfiles = ExtendedTools.DisplayColorManager.GetUserProfiles();
                if (userProfiles.Count > 0)
                {
                    if (hasBuiltInPresets)
                        colorSub.AddSeparator();
                    foreach (var up in userProfiles)
                    {
                        string profName = up;
                        bool isSel = string.Equals(curCustom, profName, StringComparison.OrdinalIgnoreCase);
                        colorSub.AddItem(profName,
                            () => ExtendedTools.DisplayColorManager.ApplyCustomProfile(profName, isEmbedded: false),
                            enabled: canCustom,
                            @checked: isSel);
                    }
                }

                colorSub.AddSeparator();
                colorSub.AddItem(L.T("+ Добавить свой профиль (.icc / .icm)...", "+ Add custom profile (.icc / .icm)...", "+ 添加自定义配置文件 (.icc / .icm)..."),
                    () => ExtendedTools.DisplayColorManager.AddCustomProfileInteractive());

                if (userProfiles.Count > 0)
                {
                    var delSub = colorSub.AddSubMenu(L.T("Удалить свой профиль", "Remove custom profile", "删除自定义配置文件"));
                    foreach (var up in userProfiles)
                    {
                        string profName = up;
                        delSub.AddItem(profName, () => ExtendedTools.DisplayColorManager.RemoveUserProfile(profName));
                    }
                }
                colorSub.AddSeparator();
                var sbColorLevel = DisplayShadowBoostController.CurrentLevel;
                colorSub.AddItem(
                    L.T($"Тени для шутеров: {DisplayShadowBoostController.GetLevelLabel(sbColorLevel)} (цикл)",
                        $"Shooter shadow boost: {DisplayShadowBoostController.GetLevelLabel(sbColorLevel)} (cycle)",
                        $"射击暗部提亮：{DisplayShadowBoostController.GetLevelLabel(sbColorLevel)}（循环）"),
                    () => DisplayShadowBoostController.Cycle(ShowGpuBalloon),
                    @checked: sbColorLevel != ShadowBoostLevel.Off,
                    tooltip: L.T(
                        "Высветляет тёмные участки встроенного экрана (Intel и AMD, любая матрица) для лучшей видимости в тёмных шутерах; сбрасывается при выходе.",
                        "Lifts dark shadows on the built-in display (Intel & AMD, any panel) for better visibility in dark shooters; resets on exit.",
                        "为笔记本内置屏幕提亮暗处阴影（兼容 Intel 与 AMD 及各类面板），提升暗色射击游戏能见度；退出自动恢复。"));
                return true;
            }

            case "hunter_mode":
            {
                if (!hasDgpu || !HardwareCapabilities.Current.HasHonorWmi) return false;
                bool hunterOn = HardwareSettings.HunterModeActive;
                target.AddItem(
                    L.T("Режим HUNTER (макс. мощность)", "HUNTER mode (max power)", "HUNTER 模式（最高性能）"),
                    async () =>
                    {
                        bool targetHunter = !hunterOn;
                        if (targetHunter && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunHunterTaskAsync(targetHunter),
                            "--set-hunter",
                            targetHunter.ToString(),
                            L.T("Не удалось переключить режим HUNTER.", "Could not switch HUNTER mode.", "无法切换 HUNTER 模式。"),
                            () =>
                            {
                                bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
                                var mode = targetHunter
                                    ? (isFiveMode ? HonorBiosPowerMode.UltimateHunter : HonorBiosPowerMode.Hunter)
                                    : HonorBiosPowerMode.Smart;
                                BiosPowerModeController.SyncStateFromRawCode(BiosPowerModeController.ToRawCode(mode, isFiveMode), isFiveMode);
                                UpdateTrayIcon();
                                ShowGpuBalloon(targetHunter
                                    ? L.T("Режим HUNTER включён.", "HUNTER mode enabled.", "HUNTER 模式已开启。")
                                    : L.T("Режим HUNTER выключен.", "HUNTER mode disabled.", "HUNTER 模式已关闭。"));
                            });
                    },
                    @checked: hunterOn,
                    tooltip: L.T(
                        "Включает максимальный профиль производительности BIOS (только от сети, для моделей с dGPU).",
                        "Enables maximum BIOS performance profile (plugged in, dGPU models only).",
                        "开启 BIOS 最高性能模式（仅限插电且配备独立显卡的机型）。"));
                return true;
            }

            case "gpu_oc":
            {
                if (!hasDgpu) return false;
                target.AddItem(
                    L.T("Разгон NVIDIA GPU (NVAPI)...", "NVIDIA GPU Overclock (NVAPI)...", "NVIDIA 显卡超频 (NVAPI)..."),
                    () => GpuOverclockController.ShowDialog(),
                    tooltip: L.T(
                        "Безопасный сдвиг частот ядра/памяти и глобальный лимит FPS без автоприменения при старте.",
                        "Safe core/memory clock offsets and global FPS cap without startup auto-apply.",
                        "安全调节核心/显存频率与全局帧率上限，开机不自动应用。"));
                return true;
            }

            case "auto_power":
            {
                bool autoMode = GpuController.AutoPowerModeEnabled;
                bool hasMultiHz = GpuController.GetSupportedRefreshRates().Count > 1;
                bool supportsDrr = hasMultiHz && GpuController.IsDynamicRefreshRateSupported();
                bool hasAls = GpuController.IsAdaptiveBrightnessSupported();
                string tooltip = GpuController.BuildAutoPowerTooltip(
                    hasDgpu,
                    hasMultiHz,
                    GpuController.AutoPowerDisableDgpu,
                    GpuController.AutoPowerLowerRefreshRate,
                    GpuController.AutoPowerLimitTurboBoost,
                    GpuController.AutoPowerLimitIgpu,
                    supportsDrr,
                    GpuController.AutoPowerPreferDrr,
                    hasAls,
                    GpuController.AutoPowerEnableAdaptiveBrightness,
                    GpuController.AutoPowerDimBrightness,
                    GpuController.AutoPowerBrightnessDropPercent);
                target.AddItem(
                    L.T("Автоэкономия от батареи", "Auto battery saver", "电池自动省电"),
                    () =>
                    {
                        bool next = !autoMode;
                        GpuController.AutoPowerModeEnabled = next;
                        if (!next)
                            ClearAutoBatteryRestoreState();
                        GpuController.ApplyTurboBoostPolicy();
                        ShowGpuBalloon(next
                            ? L.T("Автоэкономия от батареи включена: запомнит состояние до отключения БП и вернёт его от сети.",
                                  "Auto battery saver enabled: remembers state before unplugging and restores it on AC.",
                                  "已开启电池自动省电：将记住拔电前状态并在插电时自动恢复。")
                            : L.T("Автоэкономия от батареи выключена.",
                                  "Auto battery saver disabled.",
                                  "已关闭电池自动省电。"));
                    },
                    @checked: autoMode,
                    tooltip: tooltip);
                return true;
            }

            case "turbo_boost":
            {
                var curTurbo = GpuController.TurboBoostMode;
                var turboSub = target.AddSubMenu(
                    $"{L.T("Turbo Boost CPU", "CPU Turbo Boost", "CPU 睿频")}: {GpuController.GetTurboBoostModeShortLabel(curTurbo)}",
                    L.T("Управление турбо-бустом и потолком частоты процессора (снижает нагрев и шум без фризов в играх).",
                        "Controls CPU Turbo Boost and frequency cap (lowers heat and noise without gaming stutters).",
                        "控制 CPU 睿频与最高频率上限（降低发热与噪音，避免游戏卡顿）。"));

                void SetTurboMode(GpuController.CpuTurboMode targetMode)
                {
                    GpuController.TurboBoostMode = targetMode;
                    GpuController.ApplyTurboBoostPolicy();
                    ShowGpuBalloon(GpuController.GetTurboBoostModeToast(targetMode, GpuController.AutoPowerModeEnabled));
                }

                turboSub.AddItem(
                    L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
                    () => SetTurboMode(GpuController.CpuTurboMode.Enabled),
                    @checked: curTurbo == GpuController.CpuTurboMode.Enabled,
                    tooltip: L.T("Полная частота CPU от сети (Агрессивный). От батареи при «Автоэкономии от батареи» буст отключается.", "Full CPU boost on AC (Aggressive). On battery, Auto battery saver disables boost.", "插电时全速睿频（激进）；使用电池且开启“电池自动省电”时关闭睿频。"));
                turboSub.AddItem(
                    L.T($"Игровой (до {GpuController.CurrentGamingCapGhzLabel} ГГц, без фризов)", $"Gaming (up to {GpuController.CurrentGamingCapGhzLabel} GHz, stutter-free)", $"游戏限频（最高 {GpuController.CurrentGamingCapGhzLabel} GHz，无卡顿）"),
                    () => SetTurboMode(GpuController.CpuTurboMode.GamingCap),
                    @checked: curTurbo == GpuController.CpuTurboMode.GamingCap,
                    tooltip: L.T($"Режим Efficient Enabled + потолок {GpuController.CurrentGamingCapGhzLabel} ГГц: срезает пики нагрева и сохраняет плавный frame-time.", $"Efficient Enabled + {GpuController.CurrentGamingCapGhzLabel} GHz cap: cuts heat spikes and keeps smooth gaming frame times.", $"高效睿频 + {GpuController.CurrentGamingCapGhzLabel} GHz 上限：降低温度峰值，同时保持游戏帧时间稳定。"));
                turboSub.AddItem(
                    L.T("Мягкий буст (Efficient)", "Efficient boost", "高效睿频 (Efficient)"),
                    () => SetTurboMode(GpuController.CpuTurboMode.Efficient),
                    @checked: curTurbo == GpuController.CpuTurboMode.Efficient,
                    tooltip: L.T("Плавный буст Windows (Efficient Enabled) без жёсткого ограничения частоты.", "Windows Efficient Enabled boost without a hard frequency cap.", "Windows 高效睿频模式，不设硬性频率上限。"));
                turboSub.AddItem(
                    L.T("Отключён полностью (тишина / батарея)", "Disabled completely (quiet / battery)", "完全关闭（静音 / 续航）"),
                    () => SetTurboMode(GpuController.CpuTurboMode.Disabled),
                    @checked: curTurbo == GpuController.CpuTurboMode.Disabled,
                    tooltip: L.T("Полностью отключает Turbo Boost (базовая частота). Минимум шума и Вт.", "Completely disables Turbo Boost (base clock). Lowest noise and power.", "完全关闭睿频（仅基础频率）。噪音与功耗最低。"));
                return true;
            }

            case "app_profiles":
                target.AddItem(
                    L.T("Автопрофили игр и программ...", "Game & app auto-profiles...", "游戏与应用自动配置..."),
                    () => _appProfiles.ShowDialog(),
                    tooltip: L.T(
                        "Автоматически переключает Turbo Boost, цвет и HUNTER при запуске выбранных игр и возвращает настройки после выхода.",
                        "Automatically switches Turbo Boost, color, and HUNTER when selected games launch, and restores settings on exit.",
                        "启动选定游戏时自动切换睿频、色彩与 HUNTER 模式，退出后自动恢复。"));
                return true;

            case "fan_dust_clean":
            {
                bool added = false;
                if (HardwareSettings.DustCleanSupported == true)
                {
                    bool dustOn = HardwareSettings.DustCleanActive;
                    target.AddItem(
                        L.T("Продувка от пыли (макс. обороты кулеров)", "Fan dust cleaning (max RPM)", "风扇除尘模式（最高转速）"),
                        async () => await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunDustCleanTaskAsync(!dustOn),
                            "--set-dust-clean",
                            (!dustOn).ToString(),
                            L.T("Не удалось переключить продувку от пыли.", "Failed to toggle fan dust cleaning.", "无法切换风扇除尘模式。"),
                            () =>
                            {
                                HardwareSettings.DustCleanActive = !dustOn;
                                ShowGpuBalloon(!dustOn
                                    ? L.T("Продувка от пыли запущена (вентиляторы на максимуме).", "Fan dust cleaning started (fans at max RPM).", "风扇除尘模式已启动。")
                                    : L.T("Продувка от пыли остановлена.", "Fan dust cleaning stopped.", "风扇除尘模式已停止。"));
                            }),
                        @checked: dustOn,
                        tooltip: L.T("Включает штатную команду BIOS для кратковременной продувки системы охлаждения.", "Triggers the BIOS cooling dust-cleaning mode.", "触发 BIOS 原生散热除尘模式。"));
                    added = true;
                }
                if (HardwareSettings.CustomFanCurveSupported == true)
                {
                    target.AddItem(
                        L.T("Кривая вентиляторов (BIOS)...", "Fan curve (BIOS)...", "风扇曲线 (BIOS)..."),
                        () => FanCoolingController.ShowFanCurveInfoDialog());
                    added = true;
                }
                return added;
            }

            case "charge_turbo":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi || HardwareSettings.ChargeTurboSupported == false)
                    return false;
                bool chargeTurboOn = HardwareSettings.ChargeTurboEnabled == true;
                target.AddItem(
                    L.T("Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)"),
                    async () => await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunChargeTurboTaskAsync(!chargeTurboOn),
                        "--set-charge-turbo",
                        (!chargeTurboOn).ToString(),
                        L.T("Не удалось переключить быструю зарядку.", "Could not toggle Charge Turbo.", "无法切换极速充电。"),
                        () =>
                        {
                            HardwareSettings.ChargeTurboSupported = true;
                            HardwareSettings.ChargeTurboEnabled = !chargeTurboOn;
                            ShowGpuBalloon(!chargeTurboOn
                                ? L.T("Быстрая зарядка (Charge Turbo) включена.", "Fast charge (Charge Turbo) enabled.", "超级快充已开启。")
                                : L.T("Быстрая зарядка выключена.", "Fast charge disabled.", "超级快充已关闭。"));
                        }),
                    @checked: chargeTurboOn,
                    tooltip: L.T(
                        "Форсированная зарядка батареи через BIOS. Для долгой работы от сети лучше выключать.",
                        "Hardware fast charging via BIOS. Keep off when mostly plugged in.",
                        "通过 BIOS 开启极速充电。长期插电建议关闭。"));
                return true;
            }

            case "lid_power_on":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi || HardwareSettings.LidPowerOnSupported == false)
                    return false;
                bool lidBootOn = HardwareSettings.LidPowerOnEnabled ?? true;
                target.AddItem(
                    L.T("Включение при открытии крышки (BIOS)", "Power on by opening lid (BIOS)", "开盖自动开机 (BIOS)"),
                    async () => await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunLidPowerOnTaskAsync(!lidBootOn),
                        "--set-lid-power-on",
                        (!lidBootOn).ToString(),
                        L.T("Не удалось изменить настройку BIOS «Включение при открытии крышки».",
                            "Failed to change BIOS \"Power on by opening lid\" setting.",
                            "无法更改 BIOS“开盖自动开机”设置。"),
                        () =>
                        {
                            HardwareSettings.LidPowerOnSupported = true;
                            HardwareSettings.LidPowerOnEnabled = !lidBootOn;
                            ShowGpuBalloon(!lidBootOn
                                ? L.T("BIOS: включение при открытии крышки ВКЛ.", "BIOS: power on by opening lid ON.", "BIOS：开盖自动开机已开启。")
                                : L.T("BIOS: включение при открытии крышки ВЫКЛ.", "BIOS: power on by opening lid OFF.", "BIOS：开盖自动开机已关闭。"));
                        }),
                    @checked: lidBootOn,
                    tooltip: L.T(
                        "Аппаратная настройка BIOS (GPLO/SPLO): автоматически включает выключенный ноутбук при поднятии крышки.",
                        "Hardware BIOS setting (GPLO/SPLO): automatically boots the powered-off laptop when opening the lid.",
                        "BIOS 硬件设置 (GPLO/SPLO)：关机状态下打开屏幕盖自动开机。"));
                return true;
            }

            case "lid_wake":
            {
                bool lidWakeOn = ExtendedTools.LidAndBiosTools.IsLidOpenWakeEnabled();
                target.AddItem(
                    L.T("Пробуждение из сна при открытии крышки", "Wake from sleep on lid open", "开盖唤醒（睡眠模式）"),
                    () => ExtendedTools.LidAndBiosTools.SetLidOpenWakeEnabled(!lidWakeOn),
                    @checked: lidWakeOn,
                    tooltip: L.T(
                        "Управляет параметром Windows LIDOPENWAKE (пробуждение из сна). Для холодного старта из выключенного состояния используйте BIOS → Advanced → Lid Power On.",
                        "Toggles Windows LIDOPENWAKE (wake from sleep). For cold boot from shutdown, use BIOS → Advanced → Lid Power On.",
                        "切换 Windows 开盖唤醒 (LIDOPENWAKE)。关机开盖启动请在 BIOS → Advanced → Lid Power On 中设置。"));
                return true;
            }

            case "reboot_bios":
            case "power_actions":
            {
                if (flatOnly)
                {
                    target.AddItem(L.T("Сон", "Sleep", "睡眠"), () => ExecuteCustomHotkeyAction("win_sleep", null));
                    target.AddItem(L.T("Гибернация", "Hibernate", "休眠"), () => ExecuteCustomHotkeyAction("win_hibernate", null));
                    if (HardwareCapabilities.Current.HasHonorWmi)
                        target.AddItem(L.T("Перезагрузка в BIOS (UEFI)...", "Reboot to BIOS (UEFI)...", "重启进入 BIOS (UEFI)..."), () => ExtendedTools.LidAndBiosTools.RebootToBiosInteractive());
                    return true;
                }
                var pSub = target.AddSubMenu(L.T("Питание ПК", "PC Power", "电脑电源"));
                pSub.AddItem(L.T("Сон", "Sleep", "睡眠"), () => ExecuteCustomHotkeyAction("win_sleep", null));
                pSub.AddItem(L.T("Гибернация", "Hibernate", "休眠"), () => ExecuteCustomHotkeyAction("win_hibernate", null));
                if (HardwareCapabilities.Current.HasHonorWmi)
                {
                    pSub.AddSeparator();
                    pSub.AddItem(
                        L.T("Перезагрузка в BIOS (UEFI)...", "Reboot directly into BIOS (UEFI)...", "直接重启进入 BIOS (UEFI)..."),
                        () => ExtendedTools.LidAndBiosTools.RebootToBiosInteractive());
                }
                return true;
            }

            case "screenshot_mode":
            {
                bool prtScSnip = GpuController.PrintScreenOpensSnippingTool;
                target.AddItem(
                    L.T("PrintScreen: Ножницы (без галочки — буфер)", "PrintScreen: Snipping Tool (unchecked = clipboard)", "PrintScreen：截图工具（未勾选 = 剪贴板）"),
                    () =>
                    {
                        bool next = !prtScSnip;
                        GpuController.PrintScreenOpensSnippingTool = next;
                        ShowGpuBalloon(next
                            ? L.T("Режим скриншота: «Ножницы».", "Screenshot mode: Snipping Tool.", "截图模式：截图工具。")
                            : L.T("Режим скриншота: сразу в буфер обмена.", "Screenshot mode: straight to clipboard.", "截图模式：直接复制到剪贴板。"));
                    },
                    @checked: prtScSnip,
                    tooltip: L.T(
                        "Галочка = PrintScreen открывает «Ножницы». Без галочки = мгновенный снимок экрана в буфер обмена.",
                        "Checked = PrintScreen opens Snipping Tool. Unchecked = instant screenshot to clipboard.",
                        "勾选 = PrintScreen 打开截图工具；未勾选 = 全屏截图直接复制到剪贴板。"));
                return true;
            }

            case "fn_keys":
            {
                var fnSub = target.AddSubMenu(
                    L.T("Клавиши Fn + F10–F12", "Fn + F10–F12 keys", "Fn + F10–F12 快捷键"),
                    L.T("Назначение быстрых действий на фирменные клавиши ноутбука Fn + F10, F11 и F12.", "Assign quick actions to laptop firmware keys Fn + F10, F11, and F12.", "为笔记本功能键 Fn + F10/F11/F12 分配快捷操作。"));
                foreach (var k in new[] { "F10", "F11", "F12" })
                {
                    var keyTag = k;
                    fnSub.AddItem(
                        $"Fn + {keyTag}: {GpuController.GetFnKeyActionLabel(keyTag)}...",
                        () =>
                        {
                            if (GpuController.ShowFnKeyActionDialog(keyTag))
                                ShowGpuBalloon($"Fn + {keyTag}: {GpuController.GetFnKeyActionLabel(keyTag)}");
                        });
                }
                return true;
            }

            case "custom_hotkeys":
                target.AddItem(
                    L.T("Пользовательские хоткеи...", "Custom hotkeys...", "自定义快捷键..."),
                    () => CustomHotkeyManager.ShowDialog(),
                    tooltip: L.T(
                        "Настройка собственных сочетаний клавиш для любых функций MagicTray, действий Windows, программ и ссылок.",
                        "Configure custom keyboard shortcuts for all MagicTray features, Windows actions, apps, and URLs.",
                        "为 MagicTray 全部功能、Windows 操作、程序和链接配置自定义快捷键。"));
                return true;

            case "comfort_display":
                target.AddItem(
                    L.T("Защита глаз / Электронная книга (цикл)", "Eye care / E-book mode (cycle)", "护眼 / 电子书模式（循环）"),
                    () => GpuController.CycleDisplayComfortMode(),
                    tooltip: L.T("Переключает цветовой фильтр экрана: Обычный → Защита глаз → Электронная книга.", "Cycles screen filter: Normal → Eye care → E-book.", "循环切换屏幕滤镜：标准 → 护眼 → 电子书。"));
                return true;

            case "remote_work":
            {
                bool remoteOn = ExtendedTools.RemoteWorkMode.IsEnabled;
                target.AddItem(
                    L.T("Режим удалённой работы (закрытая крышка)", "Remote work mode (lid closed on AC)", "远程工作模式（插电合盖）"),
                    () => ExtendedTools.RemoteWorkMode.Toggle(),
                    @checked: remoteOn,
                    tooltip: L.T(
                        "Не даёт ноутбуку засыпать и гасить сеть при закрытой крышке во время работы по удалённому рабочему столу.",
                        "Prevents sleep and network disconnect with lid closed during remote desktop sessions.",
                        "远程桌面工作时防止笔记本合盖休眠或断网。"));
                return true;
            }

            case "keep_awake":
            {
                string sleepTitle = !_keepAwake.IsActive
                    ? L.T("Уснуть через: выкл.", "Sleep in: off", "定时休眠：关")
                    : L.T($"Уснуть через: {KeepAwakeService.FormatDuration(_keepAwake.Remaining ?? TimeSpan.Zero)}",
                          $"Sleep in: {KeepAwakeService.FormatDuration(_keepAwake.Remaining ?? TimeSpan.Zero)}",
                          $"将在 {KeepAwakeService.FormatDuration(_keepAwake.Remaining ?? TimeSpan.Zero)} 后休眠");
                var sleepSub = target.AddSubMenu(
                    sleepTitle,
                    L.T("Не даёт ноутбуку уснуть до конца таймера, затем автоматически переводит его в спящий режим.",
                        "Prevents sleep until the timer ends, then automatically puts the laptop to sleep.",
                        "倒计时结束前阻止休眠，到时自动进入睡眠模式。"));
                sleepSub.AddItem(L.T("Выключено", "Off", "关闭"), () => _keepAwake.Stop(), @checked: !_keepAwake.IsActive);
                sleepSub.AddSeparator();
                foreach (var dur in KeepAwakeService.PresetDurations)
                {
                    var captured = dur;
                    sleepSub.AddItem(
                        KeepAwakeService.FormatDuration(captured),
                        () => _keepAwake.Start(captured),
                        @checked: _keepAwake.IsActive && _keepAwake.SelectedDuration == captured);
                }
                sleepSub.AddSeparator();
                bool isCustomActive = _keepAwake.IsActive
                    && _keepAwake.SelectedDuration is { } activeSel
                    && !KeepAwakeService.PresetDurations.Contains(activeSel);
                string customLabel = isCustomActive && _keepAwake.SelectedDuration is { } selDur
                    ? L.T($"Своё время ({KeepAwakeService.FormatDuration(selDur)})...",
                          $"Custom time ({KeepAwakeService.FormatDuration(selDur)})...",
                          $"自定义时间（{KeepAwakeService.FormatDuration(selDur)}）...")
                    : L.T("Своё время...", "Custom time...", "自定义时间...");
                sleepSub.AddItem(
                    customLabel,
                    () =>
                    {
                        var custom = KeepAwakeService.ShowCustomDurationDialog(initial: _keepAwake.SelectedDuration);
                        if (custom.HasValue)
                            _keepAwake.Start(custom.Value);
                    },
                    @checked: isCustomActive);
                return true;
            }

            case "builtin_display":
                target.AddItem(
                    L.T("Только внешний экран (откл. матрицу)", "External display only (disable built-in)", "仅外接显示器（关闭内置屏）"),
                    () => InternalDisplayController.ToggleBuiltInDisplay(ShowGpuBalloon),
                    @checked: InternalDisplayController.IsExternalOnlyActive,
                    tooltip: L.T(
                        "Полностью отключает встроенную матрицу ноутбука на уровне Windows при подключённом внешнем или виртуальном мониторе; на 1 экране запускает «Чёрную шторку».",
                        "Turns off the built-in laptop panel in Windows when an external or virtual monitor is connected; falls back to Blackout curtain on 1 display.",
                        "连接外接/虚拟显示器时在 Windows 层关闭内置屏幕；单屏时启用黑屏遮罩。"));
                return true;

            case "spatial_audio":
            {
                if (!SpatialAudioController.IsSupported()) return false;
                bool spatialOn = SpatialAudioController.IsSpatialEnabled();
                target.AddItem(
                    L.T("Пространственный звук Honor (Spatial Audio)", "Honor Spatial Audio", "荣耀空间音频"),
                    async () => await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunSpatialAudioTaskAsync(!spatialOn),
                        "--set-spatial-audio",
                        (!spatialOn).ToString(),
                        L.T("Не удалось переключить пространственный звук.", "Failed to toggle spatial audio.", "无法切换空间音频。"),
                        () => ShowGpuBalloon(!spatialOn
                            ? L.T("Звук: Пространственный (Honor APO).", "Audio: Spatial (Honor APO).", "音频：空间音频。")
                            : L.T("Звук: Обычное стерео.", "Audio: Standard Stereo.", "音频：标准立体声。"))),
                    @checked: spatialOn,
                    tooltip: L.T("Переключает пространственное звучание аудиодрайвера Honor/Awinic APO.", "Toggles Honor/Awinic APO spatial audio processing.", "切换 Honor/Awinic APO 空间音效。"));
                return true;
            }

            case "clipboard_history":
            {
                target.AddItem(
                    L.T($"Буфер обмена Windows ({ClipboardHistoryService.FormatHotkeyLabel()})",
                        $"Windows Clipboard ({ClipboardHistoryService.FormatHotkeyLabel()})",
                        $"Windows 剪贴板 ({ClipboardHistoryService.FormatHotkeyLabel()})"),
                    () => _clipboardHistory.ToggleFlyout(nearCursor: false, ShowGpuBalloon),
                    tooltip: L.T(
                        "Открывает встроенную историю буфера Windows в удобной панели (без фоновой слежки за паролями).",
                        "Opens Windows built-in Clipboard History in a convenient flyout (zero background logging).",
                        "打开 Windows 内置剪贴板历史浮窗（无后台记录）。"));
                return true;
            }

            case "circle_search":
            {
                target.AddItem(
                    L.T($"Обведи и найди ({CircleToSearchService.FormatHotkeyLabel()})",
                        $"Circle to Search ({CircleToSearchService.FormatHotkeyLabel()})",
                        $"画圈搜索 ({CircleToSearchService.FormatHotkeyLabel()})"),
                    () => _circleSearch.LaunchOverlay(ShowGpuBalloon),
                    tooltip: L.T(
                        "Выделение области экрана (лассо/рамка) для локального распознавания текста (Windows OCR), перевода и поиска в вашем браузере.",
                        "Circle or select screen area for offline Windows OCR text copy, translation, or default browser search.",
                        "圈选或框选屏幕区域，本地离线识别文字、翻译或使用默认浏览器搜索。"));
                return true;
            }

            case "fan_noise_tester":
                target.AddItem(
                    L.T("Контроль потребления и шума...", "Power & noise control...", "功耗与噪音控制..."),
                    () => FanNoiseDiagnosticsService.ShowDialog(ShowGpuBalloon, () => _systemProfiles.ApplyProfileSlot(1)),
                    tooltip: L.T(
                        "Диагностика причин шума кулеров без нагрузки, чистка телеметрии и быстрая проверка узлов.",
                        "Diagnoses idle heat/noise, cleans allowlisted telemetry services, and checks hardware health.",
                        "诊断空闲发热与风扇噪音、清理遥测服务并快速检查硬件。"));
                return true;

            case "live_mini_monitor":
                target.AddItem(
                    LiveTelemetryMiniMonitorForm.IsOverlayModeActive
                        ? L.T("Мини-монитор (выйти из оверлея)", "Mini-monitor (exit overlay)", "迷你监控（退出叠加层）")
                        : L.T("Мини-монитор (FPS / CPU / GPU)...", "Mini-Monitor (FPS / CPU / GPU)...", "迷你监控 (FPS / CPU / GPU)..."),
                    () =>
                    {
                        if (LiveTelemetryMiniMonitorForm.IsOverlayModeActive)
                            LiveTelemetryMiniMonitorForm.ExitOverlayMode();
                        else
                            LiveTelemetryMiniMonitorForm.ToggleVisible();
                    },
                    tooltip: L.T(
                        "Открывает настраиваемое окно датчиков и FPS (включая игровой оверлей FPS).",
                        "Toggles the customizable sensors & FPS window (including FPS game overlay).",
                        "切换可自定义传感器与 FPS 监控窗口（含游戏 FPS 叠加层）。"));
                return true;

            case "apps_uninstall":
            {
                if (flatOnly)
                {
                    target.AddItem(
                        L.T("Установка и удаление программ (Windows)...", "Installed Apps (Windows)...", "已安装的应用 (Windows)..."),
                        () => ExecuteCustomHotkeyAction("win_apps_features", null));
                    target.AddItem(
                        L.T("Программы и компоненты (классика)...", "Programs and Features (classic)...", "程序和功能（经典）..."),
                        () => ExecuteCustomHotkeyAction("win_appwiz", null));
                    return true;
                }
                var appSub = target.AddSubMenu(
                    L.T("Установка и удаление программ", "Programs & Apps", "应用与程序卸载"),
                    tooltip: L.T(
                        "Быстрый переход к списку установленных программ и классическому деинсталлятору Windows.",
                        "Quick access to Windows Installed Apps and classic Programs and Features.",
                        "快速打开 Windows 已安装应用列表及经典“程序和功能”。"));
                appSub.AddItem(
                    L.T("Установленные приложения (Windows 11)...", "Installed Apps (Windows 11)...", "已安装的应用 (Windows 11)..."),
                    () => ExecuteCustomHotkeyAction("win_apps_features", null));
                appSub.AddItem(
                    L.T("Программы и компоненты (классика)...", "Programs and Features (classic)...", "程序和功能（经典）..."),
                    () => ExecuteCustomHotkeyAction("win_appwiz", null));
                return true;
            }

            case "win_quick_tools":
            {
                if (flatOnly)
                {
                    target.AddItem(L.T("Диспетчер задач", "Task Manager", "任务管理器"), () => StartupManager.LaunchNonElevated("taskmgr.exe"));
                    target.AddItem(L.T("Диспетчер устройств", "Device Manager", "设备管理器"), () => ExecuteCustomHotkeyAction("win_devmgmt", null));
                    return true;
                }
                var winSub = target.AddSubMenu(L.T("Система Windows", "Windows Tools", "Windows 系统工具"));
                winSub.AddItem(L.T("Диспетчер задач", "Task Manager", "任务管理器"), () => StartupManager.LaunchNonElevated("taskmgr.exe"));
                winSub.AddItem(L.T("Диспетчер устройств", "Device Manager", "设备管理器"), () => ExecuteCustomHotkeyAction("win_devmgmt", null));
                winSub.AddItem(L.T("Электропитание (Панель управления)", "Power Options (Control Panel)", "电源选项（控制面板）"), () => StartupManager.LaunchNonElevated("powercfg.cpl"));
                return true;
            }

            case "text_layout":
            {
                if (flatOnly)
                {
                    target.AddItem(L.T("Перевести раскладку (RU ↔ EN)", "Convert layout (RU ↔ EN)", "转换输入法布局"), () => ExecuteCustomHotkeyAction("text_layout_convert", null));
                    target.AddItem(L.T("Сменить регистр (CapsLock)", "Cycle letter case", "切换大小写"), () => ExecuteCustomHotkeyAction("text_case_cycle", null));
                    return true;
                }
                var tlSub = target.AddSubMenu(L.T("Раскладка и регистр текста", "Text Layout & Case", "文本布局与大小写"));
                tlSub.AddItem(L.T("Перевести выделенный текст (RU ↔ EN)", "Convert selected text (RU ↔ EN)", "转换选中文本布局"), () => ExecuteCustomHotkeyAction("text_layout_convert", null));
                tlSub.AddItem(L.T("Сменить регистр / CapsLock", "Toggle case / CapsLock fix", "切换大小写"), () => ExecuteCustomHotkeyAction("text_case_cycle", null));
                return true;
            }

            case "create_color_profiles":
                target.AddItem(
                    L.T("Создать базовые профили экрана (EDID / sRGB / P3)...", "Create base display profiles (EDID / sRGB / P3)...", "创建基础屏幕色彩配置 (EDID / sRGB / P3)..."),
                    () => HonorColorProfileInstaller.RunInteractive(),
                    tooltip: L.T(
                        "Генерирует стандартные матричные ICC-профили (Native по EDID, sRGB 1024-pt, P3) без индивидуальной заводской калибровки.",
                        "Generates standard matrix ICC profiles (EDID Native, sRGB 1024-pt, P3) without individual factory calibration.",
                        "无需荣耀电脑管家，自动生成并在 Windows 中注册 HonorNative、HonorsRGB 与 HonorP3 色彩配置文件。"));
                return true;

            case "driver_backup":
                target.AddItem(
                    L.T("Бэкап драйверов и калибровки (.zip)...", "Backup drivers & calibration (.zip)...", "备份驱动程序与校色文件 (.zip)..."),
                    () => ExtendedTools.DriverBackupTool.RunBackupInteractive(),
                    tooltip: L.T(
                        "Сохраняет текущие драйверы и заводские цветовые профили экрана в ZIP-архив.",
                        "Backs up current drivers and factory display color profiles to a ZIP archive.",
                        "将当前驱动程序和出厂屏幕色彩配置文件备份为 ZIP 压缩包。"));
                return true;

            case "office_license":
                target.AddItem(
                    L.T("Исправить лицензию Office (OEM)...", "Repair Office license (OEM)...", "修复 Office (OEM) 许可证..."),
                    () => ExtendedTools.OfficeLicenseFixer.RunInteractive(),
                    tooltip: L.T(
                        "Помогает восстановить предустановленную OEM-лицензию Microsoft Office после переустановки.",
                        "Helps restore preinstalled OEM Microsoft Office license.",
                        "帮助恢复预装的 OEM 版 Microsoft Office 许可证。"));
                return true;

            case "drivers":
                if (!HardwareCapabilities.Current.HasHonorWmi) return false;
                target.AddItem(
                    L.T("Драйвера", "Drivers", "驱动程序"),
                    () => ShowDriverManager(),
                    tooltip: L.T(
                        "Проверка и установка драйверов и прошивок с сервера HONOR.",
                        "Check and install drivers and firmware from HONOR.",
                        "从 HONOR 检查并安装驱动程序和固件。"));
                return true;

            case "unified_backup":
                target.AddItem(
                    L.T("Единый бэкап и восстановление...", "Unified Backup & Restore...", "统一备份与还原..."),
                    () => SettingsBackupService.ShowUnifiedBackupDialog(null, ShowGpuBalloon));
                return true;

            case "shadow_boost":
            {
                var sbLvl = DisplayShadowBoostController.CurrentLevel;
                target.AddItem(
                    L.T($"Тени для шутеров: {DisplayShadowBoostController.GetLevelLabel(sbLvl)} (цикл)",
                        $"Shooter shadow boost: {DisplayShadowBoostController.GetLevelLabel(sbLvl)} (cycle)",
                        $"射击暗部提亮：{DisplayShadowBoostController.GetLevelLabel(sbLvl)}（循环）"),
                    () => DisplayShadowBoostController.Cycle(ShowGpuBalloon),
                    @checked: sbLvl != ShadowBoostLevel.Off);
                return true;
            }

            case "blackout_curtain":
                target.AddItem(
                    L.T("Чёрная шторка (погасить экран)", "Blackout screen", "黑屏遮罩"),
                    CustomHotkeyManager.TriggerBuiltInScreenOff);
                return true;

            case "display_als_brightness":
                if (!GpuController.IsAdaptiveBrightnessSupported()) return false;
                bool alsDispOn = GpuController.GetAdaptiveBrightnessEnabled() == true;
                target.AddItem(
                    L.T("Автояркость экрана (ALS)", "Display Adaptive Brightness (ALS)", "屏幕自适应亮度 (ALS)"),
                    () => ExecuteCustomHotkeyAction("display_als_brightness_toggle", null),
                    @checked: alsDispOn);
                return true;

            case "display_drr":
                if (!GpuController.IsDynamicRefreshRateSupported()) return false;
                bool drrOn = GpuController.IsDynamicRefreshRateEnabled();
                target.AddItem(
                    L.T("Автогерцовка Windows (DRR)", "Windows Dynamic Refresh Rate (DRR)", "Windows 动态刷新率 (DRR)"),
                    () => ExecuteCustomHotkeyAction("display_drr_toggle", null),
                    @checked: drrOn);
                return true;

            case "mic_mute":
                target.AddItem(
                    L.T("Микрофон: Вкл / Выкл (F7)", "Microphone mute toggle (F7)", "麦克风静音切换 (F7)"),
                    HandleMicMuteKey);
                return true;

            case "camera_mute":
                target.AddItem(
                    L.T("Камера: Шторка приватности (F8)", "Camera privacy toggle (F8)", "摄像头隐私开关 (F8)"),
                    HandleCameraKey);
                return true;

            case "wifi_toggle":
                target.AddItem(
                    L.T("Сеть: Wi-Fi (вкл/выкл)", "Wi-Fi (toggle)", "网络：Wi-Fi（开关）"),
                    HandleWifiKey);
                return true;

            case "theme_toggle":
                target.AddItem(
                    ThemePalette.IsDarkActive
                        ? L.T("Тема: Переключить на Светлую", "Theme: Switch to Light", "主题：切换为浅色")
                        : L.T("Тема: Переключить на Тёмную", "Theme: Switch to Dark", "主题：切换为深色"),
                    () => ExecuteCustomHotkeyAction("theme_toggle", null));
                return true;

            case "audio_output_cycle":
                target.AddItem(
                    L.T("Аудиовыход: Переключить (цикл)", "Audio output: Cycle device", "音频输出：切换设备"),
                    () => ExecuteCustomHotkeyAction("audio_output_cycle", null));
                return true;

            case "audio_input_cycle":
                target.AddItem(
                    L.T("Микрофон: Переключить (цикл)", "Microphone: Cycle input", "麦克风：切换输入"),
                    () => ExecuteCustomHotkeyAction("audio_input_cycle", null));
                return true;

            case "cleaning_mode":
                target.AddItem(
                    L.T("Режим протирки экрана и клавиатуры", "Screen & keyboard cleaning mode", "屏幕与键盘清洁模式"),
                    () => ExecuteCustomHotkeyAction("cleaning_mode", null));
                return true;

            case "win_screen_record":
                target.AddItem(
                    L.T("Запись области экрана (Win+Shift+R)", "Screen area recording (Win+Shift+R)", "区域录屏 (Win+Shift+R)"),
                    () => ExecuteCustomHotkeyAction("win_screen_record", null));
                return true;

            case "deck_constructor":
                target.AddItem(
                    L.T("Конструктор пульта...", "Control Deck constructor...", "控制台布局设置..."),
                    () =>
                    {
                        TrayCommandPopup.CloseIfUnpinned();
                        DeckLayoutSettings.ShowConstructorDialog(null);
                    });
                return true;

            case "pc_manager_compat":
                if (!PcManagerCompatService.HasConflictingSoftwareOrOsd() && HardwareSettings.PcManagerCompatMode == PcManagerCompatMode.Auto)
                    return false;
                target.AddItem(
                    L.T("Режим совместимости (PC Manager / OSD)...", "Compatibility mode (PC Manager / OSD)...", "兼容模式（电脑管家 / OSD）..."),
                    () =>
                    {
                        TrayCommandPopup.CloseIfUnpinned();
                        PcManagerCompatService.ShowConflictDialog(null, ShowGpuBalloon, triggeredByStartup: false);
                    });
                return true;

            case "experimental":
                target.AddItem(
                    L.T("Экспериментальное...", "Experimental features...", "实验性功能..."),
                    () => ExecuteCustomHotkeyAction("experimental_dialog", null));
                return true;

            case "kvm_station":
                target.AddItem(
                    L.T("[⚠ Эксперим.] Системник / KVM-станция", "[⚠ Exp.] Desktop / KVM Station", "[⚠ 实验性] 桌面 / KVM 工作站"),
                    () => ExecuteExperimentalQuickAction("exp_kvm_toggle"),
                    @checked: HardwareSettings.KvmStationEnabled);
                return true;

            case "touchpad_auto":
                target.AddItem(
                    L.T("[⚠ Эксперим.] Автоотключение тачпада от мыши", "[⚠ Exp.] Auto-disable touchpad on mouse", "[⚠ 实验性] 外接鼠标时自动禁用触控板"),
                    () => ExecuteExperimentalQuickAction("exp_touchpad_auto_toggle"),
                    @checked: HardwareSettings.AutoDisableTouchpadOnMouse);
                return true;

            case "touchscreen_toggle":
                if (!ExperimentalController.IsTouchscreenSupported()) return false;
                target.AddItem(
                    L.T("[⚠ Эксперим.] Сенсорный экран (HID)", "[⚠ Exp.] Touchscreen (HID)", "[⚠ 实验性] 触摸屏 (HID)"),
                    () => ExecuteExperimentalQuickAction("exp_touchscreen_toggle"),
                    @checked: ExperimentalController.TryGetTouchscreenDisabledState() != true);
                return true;

            case "fan_full_speed":
                if (!HardwareCapabilities.Current.HasHonorWmi || !FanCoolingController.IsCustomCurveFeatureAvailable()) return false;
                target.AddItem(
                    L.T("[⚠ Эксперим.] Турбо-обдув вентиляторов 100%", "[⚠ Exp.] Full-speed fan 100%", "[⚠ 实验性] 全速强冷风扇 100%"),
                    () => ExecuteExperimentalQuickAction("exp_fan_full_speed_toggle"),
                    @checked: HardwareSettings.FanFullSpeedEnabled);
                return true;

            case "bios_brightness":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi) return false;
                var bSub = target.AddSubMenu(L.T("[⚠ Эксперим.] Яркость через BIOS WMI", "[⚠ Exp.] BIOS WMI brightness", "[⚠ 实验性] BIOS WMI 亮度"));
                bSub.AddItem(L.T("− Шаг яркости (0x06 0x35 0)", "− Step brightness (0x06 0x35 0)", "− 降低一格亮度 (0x06 0x35 0)"), () => ExecuteExperimentalQuickAction("exp_bios_brightness_down"));
                bSub.AddItem(L.T("+ Шаг яркости (0x06 0x35 1)", "+ Step brightness (0x06 0x35 1)", "+ 提高一格亮度 (0x06 0x35 1)"), () => ExecuteExperimentalQuickAction("exp_bios_brightness_up"));
                return true;
            }

            default:
                return false;
        }
    }

    private DriverManagerForm ShowDriverManager()
    {
        TrayCommandPopup.CloseIfUnpinned();
        var form = Application.OpenForms.OfType<DriverManagerForm>().FirstOrDefault();
        if (form is null || form.IsDisposed)
        {
            form = new DriverManagerForm(_driverComponents.Value);
            form.Show();
            form.Activate();
            form.BringToFront();
        }
        else
        {
            form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
        }
        return form;
    }

    /// <summary>
    /// Обновление из трея идёт через окно драйверов: там уже есть и строка
    /// приложения, и полоса загрузки, поэтому пункт меню открывает окно и
    /// сразу запускает установку.
    /// </summary>
    private void InstallApplicationUpdate(ApplicationUpdate update)
        => ShowDriverManager().RequestApplicationUpdate(update);

    private void OnApplicationUpdateChanged()
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(UpdateTrayIcon);
        }
        catch (InvalidOperationException)
        {
        }
    }

    internal static bool ShouldShowFirstRunClickHint(bool alreadyShown, bool interactiveDesktopPresent)
        => !alreadyShown && interactiveDesktopPresent;

    private void ToggleStartup()
    {
        try
        {
            if (!StartupManager.IsEnabled && StartupManager.IsTemporaryOrDownloadsPath(Environment.ProcessPath))
            {
                var confirm = MessageBox.Show(
                    L.T(
                        "MagicTray.exe сейчас запущен из папки «Загрузки» или временного каталога.\nЕсли позже переместить или удалить файл, автозапуск перестанет работать. Лучше положить его в постоянную папку (например, C:\\Tools\\MagicTray\\).\n\nВсё равно включить автозапуск из текущей папки?",
                        "MagicTray.exe is running from Downloads or a temporary folder.\nIf you move or delete it later, Startup will stop working. Moving it to a permanent folder (e.g. C:\\Tools\\MagicTray\\) is recommended.\n\nEnable Startup from the current location anyway?",
                        "MagicTray.exe 当前正从“下载”或临时文件夹运行。\n如果之后移动或删除该文件，开机自启将失效。建议放入固定目录（例如 C:\\Tools\\MagicTray\\）。\n\n仍要从当前位置启用开机自启吗？"),
                    "MagicTray",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (confirm != DialogResult.Yes)
                    return;
            }

            StartupManager.SetEnabled(!StartupManager.IsEnabled);
        }
        catch (Exception exception)
        {
            MessageBox.Show(L.T(
                    $"Не удалось изменить автозапуск: {exception.Message}",
                    $"Failed to change startup setting: {exception.Message}",
                    $"无法修改开机自启动设置：{exception.Message}"),
                "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ShowError(string message)
    {
        if (_disposed)
            return;

        AppLog.Error(message);
    }

    internal static int? ResolveNextCycleSlot(string? csv, int currentSlot, Func<int, bool> isSlotAllowed)
    {
        var slots = new List<int>();
        if (!string.IsNullOrWhiteSpace(csv))
        {
            foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int parsed) && parsed >= 0 && parsed < 5 && !slots.Contains(parsed))
                    slots.Add(parsed);
            }
        }
        if (slots.Count == 0)
            slots.AddRange([0, 1, 2]);

        int startIdx = slots.IndexOf(currentSlot);
        for (int step = 1; step <= slots.Count; step++)
        {
            int candidate = slots[(startIdx + step + slots.Count) % slots.Count];
            if (isSlotAllowed(candidate))
                return candidate;
        }
        return null;
    }

    private void TryApplyFnPExperimentalMode(bool isPerfMode)
    {
        if (!SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnPOverride))
            return;

        var mode = HardwareSettings.ExperimentalFnPBehaviorMode;
        if (mode == FnPBehaviorMode.Default)
            return;

        if (mode == FnPBehaviorMode.BiosOverlay)
        {
            if (_appProfiles.IsOverrideActive)
            {
                ShowNotification(
                    "Fn+P",
                    L.T("Слой Fn+P пропущен: активен автопрофиль игры", "Fn+P overlay skipped: game profile active", "已跳过 Fn+P 叠加：游戏配置生效中"),
                    ToastIconKind.PowerSmart);
                return;
            }
            int? slot = isPerfMode ? HardwareSettings.ExperimentalFnPOverlayPerfSlot : HardwareSettings.ExperimentalFnPOverlaySmartSlot;
            if (slot is >= 0 and < 5)
            {
                BiosPowerModeController.SuppressFnPEventWindow(800);
                _systemProfiles.ApplyProfileSlot(slot.Value, "Fn+P", isUnattendedAutoTrigger: false);
            }
            return;
        }

        if (mode == FnPBehaviorMode.CycleSystemProfiles)
        {
            bool pausedGame = false;
            if (_appProfiles.IsOverrideActive)
            {
                _appProfiles.PauseOverrideForCurrentApp();
                pausedGame = true;
            }

            bool canHighPower = PerformanceModePolicy.CanEnable(out _);
            var snap = _systemProfiles.GetProfilesSnapshot();
            int? next = ResolveNextCycleSlot(
                HardwareSettings.ExperimentalFnPCycleSlotCsv,
                _systemProfiles.ActiveSlot,
                idx =>
                {
                    if (idx < 0 || idx >= snap.Count || !snap[idx].Enabled)
                        return false;
                    var p = snap[idx].PowerMode;
                    return canHighPower || p is not (ProfilePowerMode.Performance or ProfilePowerMode.Hunter or ProfilePowerMode.UltimateHunter);
                });

            if (next is { } nextSlot)
            {
                BiosPowerModeController.SuppressFnPEventWindow(800);
                _systemProfiles.ApplyProfileSlot(nextSlot, "Fn+P", isUnattendedAutoTrigger: false);
                if (pausedGame)
                {
                    string pName = nextSlot < snap.Count ? snap[nextSlot].Name : $"#{nextSlot + 1}";
                    ShowNotification(
                        "Fn+P",
                        L.T($"Автопрофиль игры на паузе • {pName}", $"Game auto-profile paused • {pName}", $"游戏自动配置已暂停 • {pName}"),
                        ToastIconKind.PowerSmart);
                }
            }
        }
    }

    private async void ApplyPowerModeChange(bool enabled, bool showCornerHudIfNoOsd = false)
    {
        if (_disposed)
            return;

        if (PcManagerCompatService.ShouldYieldFirmwareHotkeys())
        {
            UpdateTrayIcon();
            return;
        }

        if (enabled && !PerformanceModePolicy.CanEnable(out var reason))
        {
            // Режим включил сам человек клавишами Fn+P, поэтому один запрос UAC
            // здесь допустим - но не после того, как он уже отказал.
            await DisablePerformanceModeAsync(Elevation.UnlessDeclined);
            ShowError(reason);
            return;
        }

        UpdateTrayIcon();
        TrayCommandPopup.NotifyBiosPowerModeSynced();
        if (showCornerHudIfNoOsd)
            TryApplyFnPExperimentalMode(enabled || HardwareSettings.HunterModeActive);
        if (showCornerHudIfNoOsd && !PcManagerCompatService.IsBackgroundOsdRunning())
        {
            var modeIcon = HardwareSettings.HunterModeActive
                ? ToastIconKind.PowerHunter
                : enabled
                    ? ToastIconKind.PowerPerformance
                    : ToastIconKind.PowerSmart;
            string modeValue = HardwareSettings.HunterModeActive
                ? L.T("HUNTER", "HUNTER", "HUNTER")
                : enabled
                    ? L.T("Производительный", "Performance", "高能")
                    : L.T("Умный", "Smart", "智能");
            ShowNotification(
                L.T("Режим питания", "Power mode", "性能模式"),
                modeValue,
                modeIcon);
        }
    }

    private void HandleFirmwarePowerModeChanged(bool enabled)
        => HandlePowerModeChanged(enabled, showCornerHudIfNoOsd: true);

    private void HandlePowerSwitchRejected()
    {
        if (_disposed)
            return;

        BiosPowerModeController.RevertToActualOrSmartMode(HardwareCapabilities.Current.SupportsHonorWinModes);
        string rejectMsg = PowerModeEventService.DescribeFirmwareAlert(0x2A5) ?? L.T(
            "BIOS отклонил переключение режима: подключите штатный блок питания.",
            "BIOS rejected power mode switch: connect the original AC charger.",
            "BIOS 拒绝切换性能模式：请连接原装电源适配器。");

        if (_uiDispatcher.IsDisposed)
            return;
        try
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                UpdateTrayIcon();
                TrayCommandPopup.NotifyBiosPowerModeRejected(rejectMsg);
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HandlePowerModeChanged(bool enabled, bool showCornerHudIfNoOsd = false)
    {
        if (_disposed || _uiDispatcher.IsDisposed || _tooltipHandle == IntPtr.Zero)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(() => ApplyPowerModeChange(enabled, showCornerHudIfNoOsd));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private bool ShouldIgnoreBacklightEvent()
        => Environment.TickCount64 < Interlocked.Read(ref _suppressBacklightEventsUntil);

    private void SuppressFirmwareBacklightFeedback(int durationMs)
    {
        if (durationMs <= 0)
            return;
        long target = Environment.TickCount64 + durationMs;
        while (true)
        {
            long cur = Interlocked.Read(ref _suppressBacklightEventsUntil);
            if (cur >= target)
                return;
            if (Interlocked.CompareExchange(ref _suppressBacklightEventsUntil, target, cur) == cur)
                return;
        }
    }

    private void RefreshLidNotificationState()
    {
        if (_disposed || _window.Handle == IntPtr.Zero)
            return;
        if (_lidNotification != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_lidNotification);
            _lidNotification = IntPtr.Zero;
        }
        _lidNotification = NativeMethods.RegisterPowerSettingNotification(
            _window.Handle, NativeMethods.GuidLidswitchStateChange, NativeMethods.DeviceNotifyWindowHandle);
    }

    // Вызывается из WndProc (UI-поток) при подключении/отключении HID-устройства.
    // Дебаунс таймером: система шлёт пачку событий на одно физическое подключение.
    private void OnHidDeviceChange(string devicePath)
    {
        if (_disposed)
            return;

        bool touchpadPath = TouchpadBrightnessService.IsSupportedDevicePath(devicePath);
        bool autoMouseTrack = HardwareSettings.AutoDisableTouchpadOnMouse && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.AutoDisableTouchpadOnMouse);
        if (!touchpadPath && !autoMouseTrack)
            return;

        _deviceChangeTimer.Stop();
        _deviceChangeTimer.Start();
    }

    private void OnDeviceChangeTimerTick(object? sender, EventArgs eventArgs)
    {
        _deviceChangeTimer.Stop();
        if (_disposed)
            return;

        // Путь устройства, найденный до переподключения, больше не действителен.
        TouchpadVendorLink.InvalidateCache();
        _touchpadService.Restart();
        // Прошивка тачпада забывает свои настройки при переподключении.
        if (!PcManagerCompatService.ShouldYieldFirmwareHotkeys())
        {
            TouchpadHapticsController.Reapply();
            TouchpadGesturesController.Reapply();
        }
        if (HardwareSettings.AutoDisableTouchpadOnMouse && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.AutoDisableTouchpadOnMouse))
            _ = SyncExperimentalTouchpadOnMouseAsync();
    }

    private async Task SyncExperimentalTouchpadOnMouseAsync()
    {
        if (_disposed || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.AutoDisableTouchpadOnMouse) || !HardwareSettings.AutoDisableTouchpadOnMouse)
            return;

        int extMice = ExperimentalController.CountExternalPhysicalMice();
        bool wantTouchpadEnabled = extMice == 0;
        if (_lastAutoDisabledTouchpadState == !wantTouchpadEnabled)
            return;

        bool wasAutoDisabled = _lastAutoDisabledTouchpadState == true;
        bool ok = await PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(wantTouchpadEnabled, Elevation.Never);
        if (ok)
        {
            _lastAutoDisabledTouchpadState = !wantTouchpadEnabled;
            if (!_disposed && (!wantTouchpadEnabled || wasAutoDisabled))
            {
                ShowNotification(
                    wantTouchpadEnabled
                        ? L.T("Тачпад включён", "Touchpad enabled", "触控板已启用")
                        : L.T("Тачпад отключён", "Touchpad disabled", "触控板已禁用"),
                    wantTouchpadEnabled
                        ? L.T("Внешняя мышь отключена.", "External mouse disconnected.", "已断开外接鼠标。")
                        : L.T("Подключена внешняя мышь.", "External mouse connected.", "已连接外接鼠标。"),
                    wantTouchpadEnabled ? ToastIconKind.TouchpadOn : ToastIconKind.TouchpadOff);
            }
        }
    }

    private void OnLidStateChanged(bool isClosed)
    {
        if (_disposed)
            return;

        bool changed = _isLidClosed != isClosed;
        _isLidClosed = isClosed;
        if (changed)
            AppLog.Info(isClosed
                ? "Laptop lid closed; turning off keyboard backlight and suspending auto-wake."
                : "Laptop lid opened; resuming keyboard backlight policy.");

        _backlightSchedule.SetLidClosed(isClosed);
        _smartBacklight.OnLidStateChanged(isClosed);
    }

    // On modern standby (S0) systems the classic Resume power event is unreliable;
    // the display turning back on is the dependable wake signal.
    private void OnDisplayResume()
    {
        if (_disposed)
            return;

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastResumeRestore) < ResumeDebounceMilliseconds)
            return;

        Interlocked.Exchange(ref _lastResumeRestore, now);
        Interlocked.Exchange(ref _suppressBacklightEventsUntil, now + ResumeSettleMilliseconds);
        if (_isLidClosed)
        {
            AppLog.Info("Display turned on while lid is closed; keeping keyboard backlight off");
            _ = Task.Delay(1200).ContinueWith(_ =>
            {
                if (_disposed || _uiDispatcher.IsDisposed || !_isLidClosed)
                    return;
                try { _uiDispatcher.BeginInvoke(RefreshLidNotificationState); } catch { }
            }, TaskScheduler.Default);
        }
        else
        {
            AppLog.Info("Display turned on, restoring keyboard backlight");
            if (HardwareSettings.SmartBacklightAlsEnabled)
                AmbientLightSensor.RefreshAfterResume();
            _ = _backlightSchedule.RestoreAfterResumeAsync();
        }
        _ = _batteryProtection.RestoreAfterResumeAsync();
        ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(1000);
        if (!PcManagerCompatService.ShouldYieldFirmwareHotkeys())
        {
            TouchpadHapticsController.Reapply();
            TouchpadGesturesController.Reapply();
        }
        // Индикатор микрофона прошивка после сна не восстанавливает.
        _ = Task.Run(_micMute.Sync);
        SchedulePowerLineEvaluation();
    }

    private void HandleKeyboardBacklightChanged(KeyboardBacklightLevel level)
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                HardwareSettings.KeyboardBacklight = level;
                if (level is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
                {
                    HardwareSettings.SmartBacklightAlsLevel = level;
                }
                else if (level == KeyboardBacklightLevel.Off && HardwareSettings.SmartBacklightAlsEnabled)
                {
                    HardwareSettings.SmartBacklightAlsEnabled = false;
                    _smartBacklight.NotifyAlsSettingsChanged();
                }
                _backlightSchedule.SetManualOverride();
                _smartBacklight.NotifyManualOverride(level);
                KeyboardBacklightMenu.NotifyBacklightStateChanged();
                if (PcManagerCompatService.ShouldYieldFirmwareHotkeys())
                    return;
                if (level != KeyboardBacklightLevel.Off)
                    _ = KeyboardBacklightMenu.SyncHardwareTimeoutSilentlyAsync();
                if (!PcManagerCompatService.IsBackgroundOsdRunning())
                {
                    var (kbVal, kbIcon) = level switch
                    {
                        KeyboardBacklightLevel.High => (L.T("Сильная", "High", "高"), ToastIconKind.BacklightHigh),
                        KeyboardBacklightLevel.Low => (L.T("Слабая", "Low", "低"), ToastIconKind.BacklightLow),
                        _ => (L.T("Выкл", "Off", "关"), ToastIconKind.BacklightOff)
                    };
                    ShowNotification(
                        L.T("Подсветка клавиатуры", "Keyboard backlight", "键盘背光"),
                        kbVal,
                        kbIcon);
                }
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    // Клавиша F7. Обращение к звуковому движку и к BIOS занимает заметное время,
    // а поток события WMI держать нельзя: он общий на все события прошивки.
    private void HandleMicMuteKey()
    {
        if (_disposed)
            return;

        _ = Task.Run(() =>
        {
            if (_micMute.Toggle() is { } muted)
                ShowMicrophoneNotification(muted);
        });
    }

    /// <summary>
    /// Лампочка на клавише видна только за клавиатурой, а сам звук пропадает
    /// молча, - поэтому о переключении, как и у камеры, сообщает уведомление
    /// оболочки.
    /// </summary>
    private void ShowMicrophoneNotification(bool muted)
    {
        ShowNotification(
            muted
                ? L.T("Микрофон выключен", "Microphone is off", "麦克风已关闭")
                : L.T("Микрофон включён", "Microphone is on", "麦克风已开启"),
            muted
                ? L.T("Приложения не слышат звук.",
                    "Apps receive no sound.",
                    "应用程序听不到声音。")
                : L.T("Звук снова доступен приложениям.",
                    "Sound is available to apps again.",
                    "应用程序可以再次获取声音。"),
            muted ? ToastIconKind.MicOff : ToastIconKind.MicOn);
    }

    private int _cameraManualToggleInFlight;

    // Клавиша F8. Запись в реестр и, при первом нажатии, запуск привилегированной
    // задачи - поток события WMI на это занимать нельзя.
    private void HandleCameraKey()
    {
        if (_disposed)
            return;

        // В жёстком PnP-режиме (~1 сек) отбрасываем лишние клики, пока текущее переключение ещё идёт,
        // чтобы быстрый спам не выстраивал 5-секундную очередь перезагрузок устройства.
        bool hardPnp = CameraMuteController.ShouldUseHardPnpDisable();
        if (hardPnp && Interlocked.Exchange(ref _cameraManualToggleInFlight, 1) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                if (_cameraMute.Toggle() is { } off)
                    ShowCameraNotification(off);
            }
            finally
            {
                if (hardPnp)
                    Interlocked.Exchange(ref _cameraManualToggleInFlight, 0);
            }
        });
    }

    private int _cameraOsdSyncInFlight;
    private int _cameraOsdSyncPending;

    // Пассивная синхронизация аппаратного PnP-состояния камеры (SetupAPI DICS_DISABLE/ENABLE),
    // временной подмены модели BIOS или мягкой приватности Windows после того, как автономный HONOR OSD обработал F8 и обновил CameraStatus.
    // Не меняет CameraStatus и не дублирует иконку OSD; при быстрых повторных кликах сворачивает очередь к финальному состоянию.
    private void HandleStandaloneOsdCameraSync()
    {
        bool hardPnp = CameraMuteController.ShouldUseHardPnpDisable();
        bool biosSpoof = CameraMuteController.ShouldUseCameraBiosSpoof();
        bool privacyOsdSync = CameraMuteController.ShouldSyncWindowsPrivacyWithOsd();
        if (_disposed || (!hardPnp && !biosSpoof && !privacyOsdSync))
            return;

        Interlocked.Exchange(ref _cameraOsdSyncPending, 1);
        if (Interlocked.Exchange(ref _cameraOsdSyncInFlight, 1) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!_disposed && Interlocked.Exchange(ref _cameraOsdSyncPending, 0) != 0)
                {
                    int? before = CameraMuteController.ReadHonorCameraStatusRaw();
                    int? after = before;
                    for (int i = 0; i < 8; i++)
                    {
                        await Task.Delay(40).ConfigureAwait(false);
                        if (_disposed)
                            return;
                        after = CameraMuteController.ReadHonorCameraStatusRaw();
                        if (after.HasValue && after != before)
                            break;
                    }

                    if (!after.HasValue)
                        continue;

                    bool wantOff = after.Value == 0;
                    if (hardPnp)
                    {
                        bool? currentPnpOff = CameraMuteController.TryGetCameraPnpDisabledState();
                        if (currentPnpOff.HasValue && currentPnpOff.Value == wantOff)
                            continue;

                        bool ok = await PrivilegedHardware.TryRunCameraPnpTaskAsync(wantOff, Elevation.UnlessDeclined).ConfigureAwait(false);
                        AppLog.Info($"Synced Camera PnP with HONOR OSD (CameraStatus={after.Value}, disable={wantOff}, ok={ok})");
                    }
                    else if (CameraMuteController.ShouldUseCameraBiosSpoof() && CameraMuteController.DoesBiosSpoofNeedSync(wantOff))
                    {
                        bool ok = CameraMuteController.TrySyncBiosSpoofForOsdState(wantOff);
                        if (!ok)
                            ok = await PrivilegedHardware.TryRunSyncCameraBiosSpoofTaskAsync(wantOff, Elevation.UnlessDeclined).ConfigureAwait(false);
                        AppLog.Info($"Synced Camera BIOS model spoof with HONOR OSD (CameraStatus={after.Value}, off={wantOff}, ok={ok})");
                    }
                    else if (CameraMuteController.ShouldSyncWindowsPrivacyWithOsd())
                    {
                        bool ok = CameraMuteController.TrySetWindowsPrivacyCameraDenied(wantOff);
                        AppLog.Info($"Synced Camera Windows Privacy soft mute with HONOR OSD (CameraStatus={after.Value}, off={wantOff}, ok={ok})");
                    }

                    // Если за время переключения HONOR OSD успел сменить CameraStatus обратно,
                    // сразу делаем финальную досинхронизацию к актуальному состоянию.
                    int? postStatus = CameraMuteController.ReadHonorCameraStatusRaw();
                    if (postStatus.HasValue && postStatus.Value != after.Value)
                        Interlocked.Exchange(ref _cameraOsdSyncPending, 1);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to sync Camera PnP with HONOR OSD", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _cameraOsdSyncInFlight, 0);
                if (!_disposed && Volatile.Read(ref _cameraOsdSyncPending) != 0)
                    HandleStandaloneOsdCameraSync();
            }
        });
    }

    /// <summary>
    /// Состояние камеры нигде не видно - ни лампочки на клавише, ни индикатора
    /// в системе, - поэтому о переключении сообщает уведомление оболочки.
    /// </summary>
    private void ShowCameraNotification(bool off)
    {
        var mode = CameraMuteController.GetActiveCameraMuteMode();
        bool softPrivacyIneffective = off
            && mode == CameraMuteController.CameraMuteMode.WindowsPrivacy
            && CameraMuteController.HasMultipinCameraMftDriver();

        ShowNotification(
            softPrivacyIneffective
                ? L.T("Мягкий режим камеры не сработал", "Soft camera mute inactive", "摄像头柔和模式未生效")
                : off
                    ? L.T("Камера выключена", "Camera is off", "摄像头已关闭")
                    : L.T("Камера включена", "Camera is on", "摄像头已开启"),
            softPrivacyIneffective
                ? L.T("Драйвер HONOR перекрыт или пропускает модель. Откройте Хоткеи → Проверить мягкое отключение…",
                    "HONOR camera MFT is shadowed or skips this model. Open Hotkeys → Test soft mute…",
                    "HONOR 相机滤镜被屏蔽或跳过此机型。请打开 快捷键 → 检测柔和关闭…")
                : mode switch
                {
                    CameraMuteController.CameraMuteMode.HardPnp => off
                        ? L.T("Камера аппаратно отключена в системе (PnP).",
                            "Camera device disabled in Windows (PnP).",
                            "摄像头已在系统层硬件禁用 (PnP)。")
                        : L.T("Камера снова активна.",
                            "Camera device is active again.",
                            "摄像头已重新启用。"),
                    CameraMuteController.CameraMuteMode.WindowsPrivacy => off
                        ? L.T("Доступ к камере заблокирован (приватность Windows, мягкий режим).",
                            "Camera access blocked (Windows Privacy soft mode).",
                            "已通过 Windows 隐私设置柔和拦截摄像头访问。")
                        : L.T("Доступ к камере снова разрешён.",
                            "Camera access is allowed again.",
                            "已恢复应用程序访问摄像头。"),
                    _ => off
                        ? L.T("Приложения получают чёрный кадр.",
                            "Apps receive a black frame.",
                            "应用程序只会收到黑屏画面。")
                        : L.T("Изображение снова доступно приложениям.",
                            "Video is available to apps again.",
                            "应用程序可以再次获取画面。")
                },
            softPrivacyIneffective
                ? ToastIconKind.Warning
                : off ? ToastIconKind.CameraOff : ToastIconKind.CameraOn);
    }

    // Клавиша F9 (WMI 0x289 = KEY_WLAN).
    // Срабатывает только если HONOR OSD не запущен и на модели это реально Wi-Fi, а не проекция экрана (Win+P).
    private void HandleWifiKeyFromFirmware()
    {
        if (_disposed)
            return;

        _ = Task.Run(async () =>
        {
            if (IsDisplayProjectionTriggered())
                return;
            await Task.Delay(60).ConfigureAwait(false);
            if (_disposed || IsDisplayProjectionTriggered())
                return;

            if (WifiToggleController.Toggle() is { } enabled)
            {
                ShowNotification(
                    enabled
                        ? L.T("Wi-Fi включён", "Wi-Fi enabled", "Wi-Fi 已开启")
                        : L.T("Wi-Fi выключен", "Wi-Fi disabled", "Wi-Fi 已关闭"),
                    enabled
                        ? L.T("Беспроводная сеть активна.", "Wireless adapter is active.", "无线网络适配器已启用。")
                        : L.T("Беспроводной адаптер отключён.", "Wireless adapter disabled.", "无线网络适配器已关闭。"),
                    enabled ? ToastIconKind.WifiOn : ToastIconKind.WifiOff);
            }
        });
    }

    private static bool IsDisplayProjectionTriggered()
    {
        try
        {
            if ((NativeMethods.GetAsyncKeyState(0x5B) & 0x8000) != 0 // VK_LWIN
                || (NativeMethods.GetAsyncKeyState(0x5C) & 0x8000) != 0 // VK_RWIN
                || (NativeMethods.GetAsyncKeyState(0x50) & 0x8000) != 0) // 'P'
                return true;

            using var dispProcs = new DisposableProcessArray(Process.GetProcessesByName("DisplaySwitch"));
            if (dispProcs.Length > 0)
                return true;

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                _ = NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                if (pid != 0)
                {
                    using var p = Process.GetProcessById((int)pid);
                    if (p.ProcessName.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)
                        || p.ProcessName.Equals("ShellHost", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    private readonly struct DisposableProcessArray(Process[] items) : IDisposable
    {
        public int Length => items.Length;
        public void Dispose()
        {
            foreach (var p in items)
            {
                try { p.Dispose(); } catch { }
            }
        }
    }

    private void HandleTouchpadKeyFromFirmware(bool enabled)
    {
        if (_disposed)
            return;

        _lastAutoDisabledTouchpadState = !enabled;
        ShowNotification(
            enabled
                ? L.T("Тачпад включён", "Touchpad enabled", "触控板已开启")
                : L.T("Тачпад выключен", "Touchpad disabled", "触控板已关闭"),
            enabled
                ? L.T("Сенсорная панель активна.", "Touchpad is active.", "触控板已恢复工作。")
                : L.T("Сенсорная панель заблокирована.", "Touchpad is locked.", "触控板已暂时锁定。"),
            enabled ? ToastIconKind.TouchpadOn : ToastIconKind.TouchpadOff);
    }

    private void HandleBacklightAutoFromFirmware()
    {
        if (_disposed)
            return;

        if (AmbientLightSensor.IsSensorAvailable() && !PcManagerCompatService.IsBackgroundOsdRunning())
        {
            try
            {
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (_disposed) return;
                    HardwareSettings.SmartBacklightAlsEnabled = true;
                    _smartBacklight.NotifyAlsSettingsChanged(clearManualPause: true);
                    KeyboardBacklightMenu.NotifyBacklightStateChanged();
                });
            }
            catch (InvalidOperationException) { }
        }

        ShowNotification(
            L.T("Подсветка клавиатуры", "Keyboard backlight", "键盘背光"),
            AmbientLightSensor.IsSensorAvailable()
                ? L.T("Авторежим (датчик света ALS)", "Auto mode (ALS light sensor)", "自动模式（环境光 ALS）")
                : L.T("Авторежим BIOS", "BIOS Auto", "BIOS 自动"),
            ToastIconKind.BacklightAuto);
    }

    private void HandleRefreshRateKeyFromFirmware()
    {
        if (_disposed)
            return;

        _ = Task.Run(async () =>
        {
            int beforeHz = GpuController.GetCurrentRefreshRate();
            await Task.Delay(70).ConfigureAwait(false);
            if (_disposed)
                return;

            int afterHz = GpuController.GetCurrentRefreshRate();
            if (afterHz == beforeHz)
            {
                var rates = GpuController.GetSupportedRefreshRates();
                if (rates.Count > 1)
                {
                    int idx = rates.ToList().FindIndex(r => r == beforeHz);
                    int nextHz = rates[(idx + 1) % rates.Count];
                    int applied = GpuController.SetDisplayRefreshRateExact(nextHz);
                    if (applied > 0)
                        afterHz = applied;
                }
            }

            if (afterHz > 0)
            {
                ShowNotification(
                    L.T("Частота экрана", "Refresh rate", "屏幕刷新率"),
                    $"{afterHz} " + L.T("Гц", "Hz", "Hz"),
                    ToastIconKind.RefreshRate);
            }
        });
    }

    // Ручное переключение Wi-Fi (хоткей wifi_toggle).
    private void HandleWifiKey()
    {
        if (_disposed)
            return;

        _ = Task.Run(() =>
        {
            if (WifiToggleController.Toggle() is { } enabled)
            {
                ShowNotification(
                    enabled
                        ? L.T("Wi-Fi включён", "Wi-Fi enabled", "Wi-Fi 已开启")
                        : L.T("Wi-Fi выключен", "Wi-Fi disabled", "Wi-Fi 已关闭"),
                    enabled
                        ? L.T("Беспроводная сеть активна.", "Wireless adapter is active.", "无线网络适配器已启用。")
                        : L.T("Беспроводной адаптер отключён.", "Wireless adapter disabled.", "无线网络适配器已关闭。"),
                    enabled ? ToastIconKind.WifiOn : ToastIconKind.WifiOff);
            }
        });
    }

    // Клавиша F12. Открывает выделение области экрана - то же, что Win+Shift+S.
    // Запуск через оболочку может занять время, поэтому не в потоке события WMI.
    private void HandleScreenshotKey()
    {
        if (_disposed)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                AppLog.Error("Screen snip launch failed", exception);
            }
        });
    }

    // Компактное всплывающее уведомление в углу (не блокирует Пульт и не копится в очереди Windows).
    private void ShowNotification(string title, string text)
        => ShowNotification(title, text, ToastIconKind.None);

    private void ShowNotification(string title, string text, ToastIconKind icon, Color? accentOverride = null)
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                if (_disposed)
                    return;

                ToastPopup.Show(title, text, icon, accentOverride, ToastPopup.ComputeQuickDurationMs(text));
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ShowHudAlert(string text, ToastIconKind icon)
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        if (_uiDispatcher.InvokeRequired)
        {
            try { _uiDispatcher.BeginInvoke(() => ShowHudAlert(text, icon)); }
            catch (InvalidOperationException) { }
            return;
        }

        try { ToastPopup.Show("MagicTray", text, icon, null, ToastPopup.ComputeQuickDurationMs(text)); }
        catch { }
    }

    internal static bool ShouldShowHoverCardAfterDwell(long firstEnterTick, long nowTick, bool alreadyVisible)
        => alreadyVisible || (firstEnterTick > 0 && nowTick - firstEnterTick >= HoverCardDwellDelayMilliseconds);

    private void HideTrayHoverCard()
    {
        _trayHoverPending = false;
        _trayHoverStartTick = 0;
        if (_trayHoverCard is { IsDisposed: false } card && card.Visible)
            card.Hide();
    }

    private void OnTrayIconMouseMove(object? sender, MouseEventArgs eventArgs)
    {
        if (_disposed || _trayHoverTimer is null || _notifyIcon is null || _menuOpen || TrayCommandPopup.IsCurrentlyOpen || Control.MouseButtons != MouseButtons.None)
        {
            HideTrayHoverCard();
            return;
        }

        try
        {
            var curPos = Control.MousePosition;
            _lastTrayMousePosition = curPos;
            bool useCustom = !HardwareSettings.ExperimentalUseClassicTrayTooltip;
            if (_notifyIcon.UseNativeTooltip == useCustom)
                _notifyIcon.UseNativeTooltip = !useCustom;

            if (useCustom)
            {
                if (_tooltipCache.Length > 0)
                {
                    _tooltipCache = "";
                    _notifyIcon.Text = "";
                }

                bool cardVisible = _trayHoverCard is { IsDisposed: false, Visible: true };
                if (!cardVisible)
                {
                    if (!_trayHoverPending)
                    {
                        _trayHoverPending = true;
                        _trayHoverStartTick = Environment.TickCount64;
                    }
                    _trayHoverTimer.Interval = 120;
                    if (!_trayHoverTimer.Enabled)
                        _trayHoverTimer.Start();
                    return;
                }

                _trayHoverTimer.Interval = 700;
                if (!_trayHoverTimer.Enabled)
                    _trayHoverTimer.Start();
                return;
            }
            else
            {
                _trayHoverTimer.Interval = SensorRefreshIntervalMilliseconds;
                if (!_trayHoverTimer.Enabled)
                    _trayHoverTimer.Start();
                HideTrayHoverCard();
                UpdateTrayTooltip();
            }

            _ = RefreshSensorsAsync();
        }
        catch (Exception exception)
        {
            AppLog.Error("Tray tooltip update failed", exception);
        }
    }

    private void OnTrayHoverTimerTick(object? sender, EventArgs eventArgs)
    {
        if (_disposed || _menuOpen || TrayCommandPopup.IsCurrentlyOpen || Control.MouseButtons != MouseButtons.None)
        {
            _trayHoverTimer.Stop();
            HideTrayHoverCard();
            return;
        }

        var curPos = Control.MousePosition;
        bool useCustom = !HardwareSettings.ExperimentalUseClassicTrayTooltip;
        bool movedAway = useCustom
            ? (Math.Abs(curPos.X - _lastTrayMousePosition.X) > 20 || Math.Abs(curPos.Y - _lastTrayMousePosition.Y) > 20)
            : curPos != _lastTrayMousePosition;

        if (movedAway)
        {
            _trayHoverTimer.Stop();
            HideTrayHoverCard();
            return;
        }

        if (useCustom)
        {
            long now = Environment.TickCount64;
            bool cardVisible = _trayHoverCard is { IsDisposed: false, Visible: true };
            if (!ShouldShowHoverCardAfterDwell(_trayHoverStartTick, now, cardVisible))
            {
                if (_trayHoverStartTick > 0 && now - _trayHoverStartTick >= 250)
                {
                    DiagnosticsService.WarmCpuLoadBaseline();
                    _ = RefreshSensorsAsync();
                }
                _trayHoverTimer.Interval = 120;
                return;
            }

            _trayHoverPending = false;
            _trayHoverTimer.Interval = 700;
            _trayHoverCard ??= new TrayHoverCardPopup();
            _trayHoverCard.UpdateAndShow(DiagnosticsService.CaptureHoverTelemetrySnapshot(), curPos);
        }
        else
        {
            HideTrayHoverCard();
            UpdateTrayTooltip();
        }
        _ = RefreshSensorsAsync();
    }

    /// <summary>
    /// Пересобирает подсказку не чаще, чем раз в <see cref="TooltipMinIntervalMilliseconds"/>,
    /// и обращается к оболочке только когда текст действительно изменился.
    /// </summary>
    private void UpdateTrayTooltip(bool force = false)
    {
        if (_disposed)
            return;

        bool useClassicTip = HardwareSettings.ExperimentalUseClassicTrayTooltip;
        if (_notifyIcon.UseNativeTooltip != useClassicTip)
            _notifyIcon.UseNativeTooltip = useClassicTip;

        if (!useClassicTip)
        {
            if (_tooltipCache.Length > 0)
            {
                _tooltipCache = "";
                _notifyIcon.Text = "";
            }
            return;
        }

        var now = Environment.TickCount64;
        if (!force && now - _lastTooltipUpdate < TooltipMinIntervalMilliseconds)
            return;

        _lastTooltipUpdate = now;
        var text = DiagnosticsService.BuildCompactToolTip();
        if (text == _tooltipCache)
            return;

        _tooltipCache = text;
        _notifyIcon.Text = text;
    }

    private async Task RefreshSensorsAsync()
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession()
            || Environment.TickCount64 - Interlocked.Read(ref _lastSensorRefresh) < SensorRefreshIntervalMilliseconds
            || Interlocked.Exchange(ref _sensorRefreshInProgress, 1) != 0)
            return;

        Interlocked.Exchange(ref _lastSensorRefresh, Environment.TickCount64);
        int? prevPowerMask = HardwareSettings.PowerModeMask;
        try
        {
            if (!await PrivilegedHardware.TryReadSensorsTaskAsync() || _disposed || _uiDispatcher.IsDisposed)
                return;

            if (HardwareSettings.PowerModeMask != prevPowerMask)
                HardwareCapabilities.ResetCache();

            // Опрос заодно сверяет режим с прошивкой, поэтому обновляется и значок.
            _uiDispatcher.BeginInvoke(() =>
            {
                if (_disposed)
                    return;
                UpdateTrayTooltip(force: true);
                UpdateTrayIcon();
                HwinfoSensorExportService.ExportIfEnabled();
                _ = Task.Run(() => SsdTelemetryService.CheckBackgroundAlertsIfDue(ShowHudAlert));
            });
        }
        catch (Exception exception)
        {
            AppLog.Error("Hardware sensor refresh failed", exception);
        }
        finally
        {
            Interlocked.Exchange(ref _sensorRefreshInProgress, 0);
        }
    }

    private bool _menuOpen;

    private void OnTrayIconMouseClick(object? sender, MouseEventArgs eventArgs)
    {
        if (_disposed)
            return;

        HideTrayHoverCard();
        if (eventArgs.Button == MouseButtons.Left)
        {
            if (_styledTrayMenu is { IsDisposed: false } openStyled)
            {
                openStyled.Close();
                _styledTrayMenu = null;
            }
            ShowCommandPopup(0);
        }
        else if (eventArgs.Button == MouseButtons.Right)
            ShowTrayMenu();
        else if (eventArgs.Button == MouseButtons.Middle)
            ExecuteMiddleClickAction(HardwareSettings.TrayMiddleClickAction);
    }

    private void RestartApplication()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return;

            var args = new List<string> { "--restart-after", Environment.ProcessId.ToString() };
            if (AppPaths.IsPortable) args.Add(AppPaths.PortableArg);
            if (SafeModeService.IsSafeMode) args.Add(SafeModeService.SafeModeArg);

            _notifyIcon.Visible = false;
            Process.Start(new ProcessStartInfo(exe, string.Join(' ', args)) { UseShellExecute = false });
            SafeModeService.MarkCleanShutdown();
            ExitThread();
        }
        catch (Exception ex)
        {
            AppLog.Error("RestartApplication failed", ex);
            try { _notifyIcon.Visible = true; } catch { }
        }
    }

    private void ToggleProfilePickerPopup()
    {
        if (_profilePicker is { IsDisposed: false } existing)
        {
            existing.CloseSafely();
            _profilePicker = null;
            return;
        }

        var snap = _systemProfiles.GetProfilesSnapshot();
        var items = new List<ProfilePickerPopup.ProfileSlotItem>(snap.Count);
        for (int i = 0; i < snap.Count; i++)
        {
            if (!snap[i].Enabled)
                continue;
            items.Add(new ProfilePickerPopup.ProfileSlotItem(
                i,
                string.IsNullOrWhiteSpace(snap[i].Name) ? $"#{i + 1}" : snap[i].Name,
                i == _systemProfiles.ActiveSlot));
        }

        if (items.Count == 0)
        {
            ShowNotification(
                "MagicTray",
                L.T("Нет включённых профилей.", "No enabled profiles.", "没有已启用的配置。"),
                ToastIconKind.None);
            return;
        }

        var popup = new ProfilePickerPopup(
            items,
            slot => _systemProfiles.ApplyProfileSlot(slot, L.T("Быстрая панель", "Quick strip", "快捷条"), isUnattendedAutoTrigger: false),
            () => _systemProfiles.ResetActiveProfile(),
            Control.MousePosition);
        popup.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_profilePicker, popup))
                _profilePicker = null;
            popup.Dispose();
        };
        _profilePicker = popup;
        popup.Show();
        popup.Activate();
    }

    private void ExecuteMiddleClickAction(TrayMiddleClickAction action)
    {
        switch (action)
        {
            case TrayMiddleClickAction.ProfilePicker:
                ToggleProfilePickerPopup();
                break;
            case TrayMiddleClickAction.ClipboardHistory:
                _clipboardHistory.ToggleFlyout(nearCursor: true, ShowGpuBalloon);
                break;
            case TrayMiddleClickAction.CircleSearch:
                ExecuteCustomHotkeyAction("circle_search", null);
                break;
            case TrayMiddleClickAction.AudioOutputCycle:
                ExecuteCustomHotkeyAction("audio_output_cycle", null);
                break;
            case TrayMiddleClickAction.ToggleKeepAwake:
                ExecuteCustomHotkeyAction("keep_awake_toggle", null);
                break;
            case TrayMiddleClickAction.ScreenOff:
                ExecuteCustomHotkeyAction("screen_off", null);
                break;
            case TrayMiddleClickAction.CleaningMode:
                _cleaningMode.Toggle();
                break;
        }
    }

    internal static bool ShouldShowSupportTicker(DateTime? firstRunUtc, DateTime nowUtc, bool dismissed)
        => !dismissed && firstRunUtc.HasValue && (nowUtc - firstRunUtc.Value).TotalDays >= 7.0;

    private void OnExperimentalSettingsChanged()
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;
        try
        {
            if (_uiDispatcher.InvokeRequired)
            {
                _uiDispatcher.BeginInvoke(OnExperimentalSettingsChanged);
                return;
            }
            _notifyIcon.UseNativeTooltip = HardwareSettings.ExperimentalUseClassicTrayTooltip;
            if (HardwareSettings.ExperimentalUseClassicTrayTooltip)
                HideTrayHoverCard();
            UpdateTrayTooltip(force: true);
            _windowLayoutProtection.SyncEnabledState();
            if (!HardwareSettings.AutoDisableTouchpadOnMouse)
                _lastAutoDisabledTouchpadState = null;
            else
                _ = SyncExperimentalTouchpadOnMouseAsync();
            UpdateTrayIcon();
        }
        catch
        {
        }
    }

    private StyledTrayMenuPopup? _styledTrayMenu;
    private int _tickerTipRotation;
    private (int HealthPercent, int? Cycles)? _cachedBatteryTicker;
    private long _cachedBatteryTickerTick;
    private const long BatteryTickerCacheTtlMs = 300_000;

    private IReadOnlyList<StyledTrayMenuPopup.QuickHeaderItem> BuildStyledQuickHeaderItems(bool hasDgpu, bool cameraOff)
    {
        var ids = TrayMenuVisibility.GetQuickHeaderIds(HardwareCapabilities.Current);
        var list = new List<StyledTrayMenuPopup.QuickHeaderItem>(ids.Count);

        IReadOnlyList<CapturedTrayMenuEntry>? ExtractChildren(string sectionId)
        {
            using var sub = new NativePopupMenu();
            if (!PopulateMenuSection(sub, sectionId, hasDgpu, flatOnly: false))
                return null;
            var exp = sub.ExportEntries();
            if (exp.Count == 1 && exp[0].Children is { Count: > 0 } inner)
                return inner;
            return exp.Count > 0 ? exp : null;
        }

        foreach (string id in ids)
        {
            string tipText = TrayMenuVisibility.QuickHeaderOptions
                .FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase)) is { } opt
                ? L.T(opt.Ru, opt.En, opt.Zh)
                : id;

            switch (id.ToLowerInvariant())
            {
                case "open_deck":
                    list.Add(new(id, tipText, () => ShowCommandPopup(0), IsActive: false));
                    break;
                case "profiles":
                    list.Add(new(id, tipText, () => _systemProfiles.ShowManagerDialog(), IsActive: _systemProfiles.ActiveSlot >= 0, ChildrenFactory: () => ExtractChildren("profiles")));
                    break;
                case "power_mode":
                case "igpu_mode":
                case "charge_limit":
                case "keyboard":
                case "refresh_rate":
                case "color_profile":
                case "comfort_display":
                case "power_actions":
                case "keep_awake":
                {
                    string sectionKey = id.Equals("color_profile", StringComparison.OrdinalIgnoreCase) ? "color_profiles" : id;
                    if (IsSectionApplicable(sectionKey, hasDgpu)
                        && (sectionKey != "refresh_rate" || GpuController.GetSupportedRefreshRates().Count > 1))
                    {
                        bool active = id.ToLowerInvariant() switch
                        {
                            "keep_awake" => _keepAwake.IsActive,
                            "charge_limit" => HardwareSettings.BatteryProtection is BatteryProtectionMode.Home or BatteryProtectionMode.Office or BatteryProtectionMode.Travel,
                            "keyboard" => HardwareSettings.KeyboardBacklight is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High,
                            "power_mode" => HardwareSettings.PerformanceModeActive || HardwareSettings.HunterModeActive,
                            _ => false
                        };
                        string capturedKey = sectionKey;
                        list.Add(new(id, tipText, null, IsActive: active, ChildrenFactory: () => ExtractChildren(capturedKey)));
                    }
                    break;
                }
                case "dgpu_toggle":
                    if (hasDgpu)
                    {
                        bool dgpuOn = GpuController.IsDgpuEnabled();
                        list.Add(new(
                            id,
                            dgpuOn
                                ? L.T("dGPU: ВКЛ (клик — выключить)", "dGPU: ON (click to disable)", "独立显卡：开（点击关闭）")
                                : L.T("dGPU: ВЫКЛ (клик — включить)", "dGPU: OFF (click to enable)", "独立显卡：关（点击开启）"),
                            () => _ = ToggleDgpuAsync(!dgpuOn, changeRefreshRate: false),
                            IsActive: dgpuOn));
                    }
                    break;
                case "auto_power":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("auto_power_toggle", null), IsActive: GpuController.AutoPowerModeEnabled));
                    break;
                case "live_mini_monitor":
                    list.Add(new(id, tipText, LiveTelemetryMiniMonitorForm.ToggleVisible, IsActive: LiveTelemetryMiniMonitorForm.IsOpen));
                    break;
                case "fan_noise_tester":
                    list.Add(new(id, tipText, () => FanNoiseDiagnosticsService.ShowDialog(ShowGpuBalloon, () => _systemProfiles.ApplyProfileSlot(1)), IsActive: false));
                    break;
                case "mic_mute":
                    list.Add(new(id, tipText, HandleMicMuteKey, IsActive: _micMute.IsMutedCached));
                    break;
                case "camera_mute":
                    list.Add(new(id, tipText, HandleCameraKey, IsActive: cameraOff));
                    break;
                case "circle_search":
                    list.Add(new(id, tipText, () => _circleSearch.LaunchOverlay(ShowGpuBalloon), IsActive: false));
                    break;
                case "clipboard_history":
                    list.Add(new(id, tipText, () => _clipboardHistory.ToggleFlyout(nearCursor: false, ShowGpuBalloon), IsActive: false));
                    break;
                case "apps_uninstall":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("win_apps_features", null), IsActive: false));
                    break;
                case "drivers":
                    list.Add(new(id, tipText, () => { _ = ShowDriverManager(); }, IsActive: false));
                    break;
                case "screen_off":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("screen_off", null), IsActive: false));
                    break;
                case "audio_output_cycle":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("audio_output_cycle", null), IsActive: false));
                    break;
                case "audio_input_cycle":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("audio_input_cycle", null), IsActive: false));
                    break;
                case "cleaning_mode":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("cleaning_mode", null), IsActive: false));
                    break;
                case "win_screen_record":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("win_screen_record", null), IsActive: false));
                    break;
                case "experimental":
                    list.Add(new(id, tipText, () => ExecuteCustomHotkeyAction("experimental_dialog", null), IsActive: false));
                    break;
            }
        }
        return list;
    }

    private IReadOnlyList<StyledTrayMenuPopup.TickerItem> BuildStyledTickerItems(bool hasDgpu, bool camOff)
    {
        if (!HardwareSettings.ExperimentalStyledTrayTickerEnabled)
            return [];

        var items = new List<StyledTrayMenuPopup.TickerItem>();

        // Уровень 1: Важные системные события и предупреждения
        if (ApplicationUpdateWatcher.Available is { } upd)
        {
            items.Add(new(
                L.T($"⬆ Доступно обновление MagicTray v{upd.Version}", $"⬆ MagicTray v{upd.Version} update available", $"⬆ 有可用更新 v{upd.Version}"),
                () => InstallApplicationUpdate(upd),
                IsWarning: true));
        }

        if (SafeModeService.IsShiftSafeStartup)
        {
            items.Add(new(
                L.T("⚡ Запуск с Shift: авторазгон и профили пропущены", "⚡ Shift startup: auto OC & scenarios skipped", "⚡ Shift 安全启动：已跳过自动超频与场景"),
                () => ShowCommandPopup(0),
                IsWarning: true));
        }

        if (hasDgpu && GpuController.TryGetDiscreteGpuProblemCode(out uint pnp) && pnp != 0 && pnp != 22)
        {
            items.Add(new(
                L.T($"⚠ dGPU: {GpuController.FormatPnpProblemCode(pnp)}", $"⚠ dGPU: {GpuController.FormatPnpProblemCode(pnp)}", $"⚠ 独显异常：{GpuController.FormatPnpProblemCode(pnp)}"),
                () => HardwareHealthCheckService.ShowDialog(null, ShowGpuBalloon),
                IsWarning: true));
        }

        // Уровень 2: Активные режимы и оперативные состояния
        var parts = new List<string>();
        int slot = _systemProfiles.ActiveSlot;
        if (slot >= 0)
        {
            var snap = _systemProfiles.GetProfilesSnapshot();
            string pName = slot < snap.Count ? snap[slot].Name : $"#{slot + 1}";
            parts.Add(L.T($"Профиль: {pName}", $"Profile: {pName}", $"方案：{pName}"));
        }
        if (GpuOverclockController.LastKnownClockLimitMhz > 0)
            parts.Add($"GPU ≤{GpuOverclockController.LastKnownClockLimitMhz} MHz");
        if (HardwareSettings.HunterModeActive)
            parts.Add("HUNTER");
        else if (HardwareSettings.PerformanceModeActive)
            parts.Add(L.T("Турбо", "Perf", "性能"));
        if (parts.Count > 0)
            items.Add(new(string.Join(" • ", parts), () => ShowCommandPopup(2)));

        if (_keepAwake.IsActive && _keepAwake.Remaining is { } left)
        {
            int mins = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
            items.Add(new(
                L.T($"☕ Таймер сна: {mins} мин (клик — отмена)", $"☕ Sleep timer: {mins}m left (click to stop)", $"☕ 定时休眠：剩余 {mins} 分钟（点击取消）"),
                () => _keepAwake.Stop()));
        }

        if (HardwareSettings.ChargeOnceReturnMode.HasValue)
        {
            items.Add(new(
                L.T("🔋 Разовый заряд до 100% активен", "🔋 One-time 100% charge active", "🔋 单次充至 100% 进行中"),
                () => ShowCommandPopup(1)));
        }

        if (_micMute.IsMutedCached)
        {
            items.Add(new(
                L.T("🎤 Микрофон выключен (клик — включить)", "🎤 Microphone muted (click to unmute)", "🎤 麦克风已静音（点击恢复）"),
                HandleMicMuteKey,
                IsWarning: true));
        }

        if (camOff)
        {
            items.Add(new(
                L.T("📷 Камера закрыта (клик — открыть)", "📷 Camera privacy active (click to open)", "📷 摄像头隐私开关已开启"),
                HandleCameraKey));
        }

        // Уровень 3: Краткое здоровье АКБ (с кэшем на 5 мин) и ротация полезных подсказок под текущий ПК
        long nowTick = Environment.TickCount64;
        if (_cachedBatteryTickerTick == 0 || (nowTick - _cachedBatteryTickerTick) >= BatteryTickerCacheTtlMs)
        {
            _cachedBatteryTicker = ExtendedTools.BatteryHealthReader.Read() is { DesignedMwh: > 0 } fresh
                ? (fresh.HealthPercent, fresh.Cycles)
                : null;
            _cachedBatteryTickerTick = nowTick == 0 ? 1 : nowTick;
        }
        if (_cachedBatteryTicker is { } bh)
        {
            string cyc = bh.Cycles.HasValue ? $", {bh.Cycles.Value} " + L.T("ц.", "cyc.", "次") : "";
            items.Add(new(
                L.T($"🔋 Здоровье АКБ: {bh.HealthPercent}%{cyc}", $"🔋 Battery health: {bh.HealthPercent}%{cyc}", $"🔋 电池健康度：{bh.HealthPercent}%{cyc}"),
                ExtendedTools.ShowInfoAndHelpDialog));
        }

        var tips = new List<StyledTrayMenuPopup.TickerItem>();
        if (HardwareCapabilities.Current.HasHonorWmi && HardwareSettings.BatteryProtection is null)
        {
            tips.Add(new(
                L.T("💡 Совет: включите лимит заряда 70–90% для ресурса батареи", "💡 Tip: set 70–90% charge limit to protect battery life", "💡 建议：开启 70–90% 充电上限以延缓电池老化"),
                () => ShowCommandPopup(3)));
        }
        if (hasDgpu && !GpuController.AutoPowerModeEnabled)
        {
            tips.Add(new(
                L.T("💡 Совет: «Автоэкономия от батареи» отключит dGPU без розетки", "💡 Tip: enable Auto Battery Saver to disable dGPU on battery", "💡 建议：开启电池自动省电可在拔电时自动关闭独显"),
                () => ShowCommandPopup(1)));
        }
        if (hasDgpu && GpuController.IsDgpuEnabled() && GpuOverclockController.LastKnownClockLimitMhz == 0)
        {
            tips.Add(new(
                L.T("💡 Совет: задайте потолок МГц ядра dGPU для тихих игр без перегрева", "💡 Tip: cap dGPU max core MHz for cooler & quieter gaming", "💡 建议：限制独显核心最高频率可大幅降低游戏温度与噪音"),
                () => ShowCommandPopup(2)));
        }
        if (!LiveTelemetryMiniMonitorForm.IsOpen)
        {
            tips.Add(new(
                L.T("💡 Мини-монитор: FPS / 1% Low и °C поверх игр в 1 клик", "💡 Mini-Monitor: live FPS / 1% Low & temps overlay", "💡 迷你监控：一键悬浮显示 FPS 与硬件温度"),
                LiveTelemetryMiniMonitorForm.ToggleVisible));
        }
        tips.Add(new(
            L.T("💡 «Обведи и найди»: копируйте текст с картинки без интернета", "💡 Circle to Search: offline OCR text & translation from screen", "💡 画圈搜索：离线识别并翻译屏幕任意文字"),
            () => _circleSearch.LaunchOverlay(ShowGpuBalloon)));
        tips.Add(new(
            L.T("💡 Шумит кулер в простое? Запустите «Контроль потребления и шума»", "💡 Fans loud at idle? Run Power & Noise Control", "💡 待机风扇吵？运行“功耗与噪音控制”一键排查"),
            () => FanNoiseDiagnosticsService.ShowDialog(ShowGpuBalloon, () => _systemProfiles.ApplyProfileSlot(1))));
        if (!ExtendedTools.IsAdmin() && !PrivilegedHardware.AreTasksAvailable() && !HardwareSettings.ShowAdminBadges)
        {
            tips.Add(new(
                L.T("💡 Совет: включите значки прав администратора (щит) в «Оформлении и трее»",
                    "💡 Tip: enable admin privilege shield badges in Appearance & Tray",
                    "💡 提示：可在“外观与托盘”中启用管理员权限盾牌标记"),
                () => AppearanceSettingsDialog.ShowModal(null, UpdateTrayIcon, ShowGpuBalloon)));
        }
        if (ShouldShowSupportTicker(HardwareSettings.FirstRunUtc, DateTime.UtcNow, HardwareSettings.SupportTickerDismissed))
        {
            tips.Add(new(
                L.T("♥ Нравится MagicTray? Поддержите проект (★ на GitHub или донат — клик)",
                    "♥ Like MagicTray? Support the project (GitHub ★ or tip — click)",
                    "♥ 喜欢 MagicTray？欢迎支持项目（GitHub ★ 或赞助）"),
                () =>
                {
                    HardwareSettings.SupportTickerDismissed = true;
                    ExtendedTools.ShowInfoAndHelpDialog();
                }));
        }
        tips.Add(new(
            L.T("💡 Зажмите Shift при запуске MagicTray, чтобы пропустить автопрофили", "💡 Hold Shift on startup to bypass auto-profiles & OC", "💡 启动时按住 Shift 可跳过自动超频与方案"),
            () => ShowCommandPopup(0)));

        if (tips.Count > 0)
        {
            int idx1 = _tickerTipRotation++ % tips.Count;
            items.Add(tips[idx1]);
            if (tips.Count > 1 && items.Count < 4)
                items.Add(tips[(idx1 + 1) % tips.Count]);
        }

        return items;
    }

    private void ShowTrayMenu()
    {
        if (_disposed)
            return;

        HideTrayHoverCard();
        _trayHoverTimer.Stop();

        if (_styledTrayMenu is { IsDisposed: false } existingStyled)
        {
            existingStyled.Close();
            _styledTrayMenu = null;
            return;
        }

        if (_menuOpen)
            return;

        _menuOpen = true;
        try
        {
            bool hasDgpu = _cachedHasDgpu ??= GpuController.HasDiscreteGpu();
            bool cameraOff = CameraMuteController.IsCameraOff();
            using var menu = CreateMenu();
            var entries = menu.ExportEntries();
            var quickItems = BuildStyledQuickHeaderItems(hasDgpu, cameraOff);
            var tickerItems = BuildStyledTickerItems(hasDgpu, cameraOff);

            var popup = new StyledTrayMenuPopup(
                quickItems,
                tickerItems,
                entries,
                onOpenConstructor: () => { TrayCommandPopup.CloseIfUnpinned(); TrayMenuVisibility.ShowDialog(); },
                onOpenHelp: ExtendedTools.ShowInfoAndHelpDialog,
                onToggleStartup: ToggleStartup,
                startupEnabled: StartupManager.IsEnabled,
                onExit: ExitThread,
                scheduleAction: act => { if (!_disposed && !_uiDispatcher.IsDisposed) _uiDispatcher.BeginInvoke(act); });
            _styledTrayMenu = popup;
            popup.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_styledTrayMenu, popup))
                    _styledTrayMenu = null;
                _menuOpen = false;
            };
            StyledTrayMenuPopup.ShowPopup(popup);
        }
        catch (Exception ex)
        {
            _menuOpen = false;
            AppLog.Error("StyledTrayMenuPopup failed to open", ex);
        }
    }

    private void RestoreTrayIcon()
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;
        if (_uiDispatcher.InvokeRequired)
        {
            try { _uiDispatcher.BeginInvoke(RestoreTrayIcon); }
            catch (InvalidOperationException) { }
            return;
        }
        try
        {
            _notifyIcon.ReRegister();
        }
        catch { }
    }

    private void OnActivateRunningInstance()
    {
        RestoreTrayIcon();
        ShowGpuBalloon(L.T(
            "MagicTray уже запущен в трее.",
            "MagicTray is already running in the tray.",
            "MagicTray 已在系统托盘中运行。"));
        if (!_disposed && !_uiDispatcher.IsDisposed)
        {
            try { _uiDispatcher.BeginInvoke(() => ShowCommandPopup(0)); }
            catch (InvalidOperationException) { }
        }
    }

    private void OnExitForElevation()
    {
        if (_disposed || ExtendedTools.IsAdmin())
            return;

        AppLog.Info("Exiting standard instance to hand over to elevated MagicTray.");
        if (!_uiDispatcher.IsDisposed)
        {
            try
            {
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && !ExtendedTools.IsAdmin())
                    {
                        Application.Exit();
                        ExitThread();
                    }
                });
                return;
            }
            catch (InvalidOperationException) { }
        }

        Application.Exit();
        ExitThread();
    }

    private sealed class TooltipPopupForm : Form
{
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
            cp.ExStyle |= 0x00000008 | 0x00000020 | 0x00000080 | 0x08000000;
            return cp;
        }
    }
}

private TooltipPopupForm? _tipForm;
private Label? _tipLabel;

private void OnMenuTooltip(string? text)
{
    if (_disposed || _uiDispatcher.IsDisposed)
        return;

    if (string.IsNullOrWhiteSpace(text))
    {
        HideNativeTooltip();
        return;
    }

    var tipPalette = ThemePalette.Current;
    if (_tipForm is null || _tipForm.IsDisposed)
    {
        _tipForm = new TooltipPopupForm
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        _tipLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(_tipForm, 360), 0),
            Padding = ThemePalette.ScalePadding(_tipForm, 8, 6, 8, 6),
            Font = ThemePalette.BaseFont
        };
        _tipForm.Controls.Add(_tipLabel);
    }

    _tipForm.BackColor = tipPalette.Surface;
    _tipLabel!.BackColor = tipPalette.Surface;
    _tipLabel.ForeColor = tipPalette.Foreground;
    _tipLabel.Text = text;
    _tipForm.PerformLayout();

    var mousePos = Control.MousePosition;
    var area = Screen.FromPoint(mousePos).WorkingArea;
    int x = mousePos.X + 16;
    int y = mousePos.Y + 20;
    if (x + _tipForm.Width > area.Right - 4)
        x = Math.Max(area.Left + 4, mousePos.X - _tipForm.Width - 12);
    if (y + _tipForm.Height > area.Bottom - 4)
        y = Math.Max(area.Top + 4, mousePos.Y - _tipForm.Height - 12);

    _tipForm.Location = new Point(x, y);
    if (!_tipForm.Visible)
        ShowWindow(_tipForm.Handle, 8); // SW_SHOWNA
    NativeMethods.SetWindowPos(_tipForm.Handle, NativeMethods.HwndTopmost, x, y, 0, 0,
        NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
}

[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

private void HideNativeTooltip()
{
    if (_tipForm is { IsDisposed: false, Visible: true })
        _tipForm.Hide();
}

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs eventArgs)
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(UpdateTheme);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private const int StartupPowerReconcileDelayMs = 3500;
    private const int ResumePowerReconcileDelayMs = 2500;
    private int _lastAutoOnAc = -1;
    private CancellationTokenSource? _powerLineDebounceCts;
    private readonly Lock _powerLineDebounceLock = new();
    private CancellationTokenSource? _batteryDelayCts;

    private void ShowGpuBalloon(string text)
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        if (_uiDispatcher.InvokeRequired)
        {
            try { _uiDispatcher.BeginInvoke(() => ShowGpuBalloon(text)); }
            catch (InvalidOperationException) { }
            return;
        }

        try { ToastPopup.Show("MagicTray", text, ToastPopup.ComputeQuickDurationMs(text)); }
        catch { }
    }

    private async Task ApplyBiosPowerModeAsync(HonorBiosPowerMode mode)
    {
        bool isFiveMode = HardwareCapabilities.Current.SupportsHonorWinModes;
        byte rawCode = BiosPowerModeController.ToRawCode(mode, isFiveMode);
        if (rawCode != 0 && !PerformanceModePolicy.CanEnable(out var reason))
        {
            MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        await HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunBiosPowerModeTaskAsync(rawCode),
            "--set-bios-power-mode",
            rawCode.ToString(),
            L.T("Не удалось переключить режим питания BIOS.", "Could not switch BIOS power mode.", "无法切换 BIOS 性能模式。"),
            () =>
            {
                BiosPowerModeController.SyncStateFromRawCode(rawCode, isFiveMode);
                UpdateTrayIcon();
                ShowGpuBalloon(L.T(
                    $"Режим BIOS: {BiosPowerModeController.GetDisplayName(mode)}.",
                    $"BIOS mode: {BiosPowerModeController.GetDisplayName(mode)}.",
                    $"BIOS 模式：{BiosPowerModeController.GetDisplayName(mode)}。"));
            });
    }

    private async Task ToggleDgpuAsync(bool enable, bool changeRefreshRate, bool interactive = true, int? exactRefreshHz = null)
    {
        if (interactive)
            _autoDisabledDgpuOnBattery = false;

        int ApplyTargetRefreshRate() => exactRefreshHz is > 0
            ? GpuController.SetDisplayRefreshRateExact(exactRefreshHz.Value)
            : GpuController.SetDisplayRefreshRate(enable);

        if (GpuController.ShouldSkipRedundantDgpuToggle(enable, GpuController.IsDgpuEnabled(bypassCache: true)))
        {
            if (changeRefreshRate)
            {
                int skipHz = ApplyTargetRefreshRate();
                if (skipHz > 0)
                    ShowGpuBalloon($"{L.T("Экран", "Display", "屏幕")}: {skipHz} {L.T("Гц", "Hz", "Hz")}");
            }
            return;
        }

        if (!enable && GpuController.HasMonitorOnNvidia())
        {
            if (changeRefreshRate || !interactive)
            {
                ShowGpuBalloon(L.T(
                    "Отключение dGPU отменено: к видеокарте подключён активный дисплей (HDMI или режим Only GPU).",
                    "dGPU disable cancelled: an active display is connected to NVIDIA (HDMI or Only GPU mode).",
                    "已取消关闭独显：NVIDIA 显卡正连接活动显示器（HDMI 或独显直连模式）。"));
            }
            else
            {
                MessageBox.Show(
                    L.T(
                        "Невозможно безопасно отключить dGPU: к видеокарте сейчас подключён активный дисплей (внешний монитор по HDMI/Type-C или режим «Только ГП»).\n\nОтключите внешний монитор или переключите режим дисплея на Optimus.",
                        "Cannot safely disable dGPU: an active display is connected to NVIDIA (external HDMI/Type-C monitor or dGPU-only mode).\n\nDisconnect the external monitor or switch display mode to Optimus.",
                        "无法安全关闭独显：当前有活动显示器连接到 NVIDIA（HDMI/Type-C 外接显示器或独显直连模式）。\n\n请断开外接显示器或切换为 Optimus 模式。"),
                    L.T("MagicTray — Защита дисплея", "MagicTray — Display Protection", "MagicTray — 显示保护"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            return;
        }

        if (!enable && interactive)
        {
            var activeApps = await Task.Run(GpuController.GetActiveGpuProcessInfos);
            if (activeApps.Count > 0 && !GpuController.ConfirmAndTerminateActive3DApps(activeApps))
                return;
        }

        int hz = 0;
        if (changeRefreshRate)
            hz = ApplyTargetRefreshRate();

        void OnDgpuApplied()
        {
            if (!enable)
                GpuOverclockController.ClearCachedOffsets();
            if (interactive)
                HardwareSettings.ManualDgpuDisabled = !enable;
            if (!interactive && !enable)
                _autoDisabledDgpuOnBattery = true;
            else if (enable)
                _autoDisabledDgpuOnBattery = false;
            PersistAutoBatteryRestoreState();

            GpuController.InvalidateDgpuStateCache();
            UpdateTrayTooltip(force: true);
            string gpuMsg = enable
                ? L.T("dGPU включена", "dGPU enabled", "独立显卡已开启")
                : L.T("dGPU отключена", "dGPU disabled", "独立显卡已关闭");
            string hzMsg = hz > 0 ? $" • {L.T("Экран", "Display", "屏幕")}: {hz} {L.T("Гц", "Hz", "Hz")}" : "";
            ShowGpuBalloon(gpuMsg + hzMsg);
        }

        // Фоновые/автоматические переключения (сеть/батарея) никогда не показывают неожиданное окно UAC.
        if (!interactive)
        {
            bool ok = await PrivilegedHardware.TryRunDgpuTaskAsync(enable, Elevation.Never)
                || (ExtendedTools.IsAdmin() && await Task.Run(() => GpuController.SetDgpuStateDirect(enable)));
            if (ok)
            {
                OnDgpuApplied();
            }
            else if (hz > 0)
            {
                ShowGpuBalloon(L.T(
                    $"Экран: {hz} Гц • dGPU пропущена в фоне (один раз подтвердите UAC через переключение dGPU в меню).",
                    $"Display: {hz} Hz • dGPU skipped in background (confirm UAC once via manual dGPU toggle).",
                    $"屏幕：{hz} Hz • 后台已跳过独显切换（请手动切换一次独显以确认 UAC）。"));
            }
            return;
        }

        if (ExtendedTools.IsAdmin())
        {
            bool directOk = await Task.Run(() => GpuController.SetDgpuStateDirect(enable));
            if (directOk)
                OnDgpuApplied();
            else
                ShowError(L.T("Не удалось переключить dGPU.", "Failed to switch dGPU.", "无法切换独立显卡。"));
            return;
        }

        await HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunDgpuTaskAsync(enable, Elevation.Interactive),
            "--set-dgpu",
            enable.ToString(),
            L.T("Не удалось переключить dGPU.", "Failed to switch dGPU.", "无法切换独立显卡。"),
            OnDgpuApplied);
    }

    private async Task HandleBatteryDisconnectAsync(CancellationToken token, int delaySeconds = 10)
    {
        if (delaySeconds > 0)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }

        if (_disposed
            || token.IsCancellationRequested
            || SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online
            || !GpuController.AutoPowerModeEnabled)
            return;

        _autoEnabledDrrOnBattery = false;
        _autoPreviousAdaptiveBrightness = null;
        _autoPreviousBrightness = -1;

        bool wantDgpu = GpuController.AutoPowerDisableDgpu && GpuController.HasDiscreteGpu() && !GpuController.HasMonitorOnNvidia();
        bool canDropHz = GpuController.AutoPowerLowerRefreshRate && GpuController.GetSupportedRefreshRates().Count > 1;
        bool wantIgpu = GpuController.AutoPowerLimitIgpu;

        // Сначала применяем связанный профиль (если задан), чтобы CaptureBaselineIfNeeded
        // успел запомнить исходные сетевые Гц/режим до снижения частоты и iGPU в Автоэкономии.
        TryApplyLinkedBatteryProfile();

        var batterySummary = new List<string>();
        if (wantIgpu)
        {
            var curIgpu = GpuController.CurrentEffectiveIgpuPowerMode;
            if (curIgpu != GpuController.IntegratedGpuPowerMode.MaxBattery)
            {
                _autoPreviousIgpuMode = curIgpu;
                if (GpuController.ApplyIntegratedGpuPowerMode(GpuController.IntegratedGpuPowerMode.MaxBattery, persist: false))
                    batterySummary.Add(L.T("iGPU: Экономия", "iGPU: Max battery", "核显：省电"));
            }
            else
            {
                _autoPreviousIgpuMode = null;
            }
        }
        else
        {
            _autoPreviousIgpuMode = null;
        }

        if (GpuController.AutoPowerEnableAdaptiveBrightness && GpuController.IsAdaptiveBrightnessSupported())
        {
            if (GpuController.GetAdaptiveBrightnessEnabled(forAc: false) != true
                && GpuController.SetAdaptiveBrightnessEnabled(true, applyToAc: false, applyToDc: true))
            {
                _autoPreviousAdaptiveBrightness = false;
                batterySummary.Add(L.T("Автояркость: вкл", "Auto brightness: on", "自动亮度：开"));
            }
        }

        if (GpuController.AutoPowerDimBrightness)
        {
            int curB = BrightnessController.GetCurrentBrightness();
            int minB = BrightnessController.GetMinimumReadableBrightness();
            int targetB = BrightnessController.ComputeRelativeDimTarget(curB, GpuController.AutoPowerBrightnessDropPercent, minB);
            if (curB >= 0 && targetB >= 0 && targetB < curB && BrightnessController.SetBrightness(targetB))
            {
                _autoPreviousBrightness = curB;
                batterySummary.Add(L.T($"Яркость: {targetB}%", $"Brightness: {targetB}%", $"亮度：{targetB}%"));
            }
        }

        int curHz = GpuController.GetCurrentRefreshRate();
        int minHz = HardwareCapabilities.Current.MinRefreshHz;
        bool shouldDropHz = canDropHz && curHz > minHz;
        _autoPreviousRefreshHz = shouldDropHz ? curHz : 0;

        if (canDropHz && GpuController.AutoPowerPreferDrr && GpuController.IsDynamicRefreshRateSupported())
        {
            if (!GpuController.IsDynamicRefreshRateEnabled() && GpuController.SetDynamicRefreshRate(true))
            {
                _autoEnabledDrrOnBattery = true;
                shouldDropHz = false;
                _autoPreviousRefreshHz = 0;
                batterySummary.Add(L.T("Экран: DRR", "Display: DRR", "屏幕：DRR"));
            }
        }

        if (!wantDgpu || !GpuController.IsDgpuEnabled(bypassCache: true))
        {
            // dGPU уже была выключена вручную — автоэкономия запоминает это и НЕ включает её при возврате на сеть.
            _autoDisabledDgpuOnBattery = false;
            if (shouldDropHz)
            {
                int hz = GpuController.SetDisplayRefreshRate(false);
                if (hz > 0)
                    batterySummary.Insert(0, L.T($"Экран: {hz} Гц", $"Display: {hz} Hz", $"屏幕：{hz} Hz"));
                else
                    _autoPreviousRefreshHz = 0;
            }
            PersistAutoBatteryRestoreState();
            AppLog.Info($"AutoPower: battery saver applied (prevHz={_autoPreviousRefreshHz}, drr={_autoEnabledDrrOnBattery}, igpu={_autoPreviousIgpuMode}, bright={_autoPreviousBrightness})");
            if (batterySummary.Count > 0)
                ShowGpuBalloon(L.T("Питание от батареи • ", "On battery • ", "电池供电 • ") + string.Join(" • ", batterySummary));
            return;
        }

        var activeApps = await Task.Run(GpuController.GetActiveGpuProcessInfos);
        if (_disposed
            || token.IsCancellationRequested
            || SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online
            || !GpuController.AutoPowerModeEnabled)
            return;

        if (activeApps.Count > 0)
        {
            // Фоновый переход на батарею не должен выбрасывать модальное окно поверх полноэкранной 3D-игры:
            // оставляем dGPU активной, но применяем снижение Гц и остальные отмеченные опции.
            _autoDisabledDgpuOnBattery = false;
            if (shouldDropHz)
            {
                int hz = GpuController.SetDisplayRefreshRate(false);
                if (hz > 0)
                    batterySummary.Insert(0, L.T($"Экран: {hz} Гц", $"Display: {hz} Hz", $"屏幕：{hz} Hz"));
                else
                    _autoPreviousRefreshHz = 0;
            }
            PersistAutoBatteryRestoreState();
            string appList = string.Join(", ", activeApps.Take(3).Select(a => a.Name));
            batterySummary.Add(L.T(
                $"dGPU оставлена (активны 3D-приложения: {appList})",
                $"dGPU kept on (3D apps active: {appList})",
                $"已保持独显开启（3D 应用运行中：{appList}）"));
            AppLog.Info($"AutoPower: dGPU disable skipped due to 3D apps ({appList}); prevHz={_autoPreviousRefreshHz}, drr={_autoEnabledDrrOnBattery}");
            ShowGpuBalloon(L.T("Питание от батареи • ", "On battery • ", "电池供电 • ") + string.Join(" • ", batterySummary));
            return;
        }

        PersistAutoBatteryRestoreState();
        _dgpuBatteryDisableInFlight = true;
        try
        {
            await ToggleDgpuAsync(false, changeRefreshRate: shouldDropHz, interactive: false);
        }
        finally
        {
            _dgpuBatteryDisableInFlight = false;
        }
        if (!_disposed && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online)
        {
            SchedulePowerLineEvaluation();
            return;
        }
        if (!_disposed && SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online)
            PersistAutoBatteryRestoreState();
        AppLog.Info($"AutoPower: battery saver applied with dGPU toggle (dgpuOff={_autoDisabledDgpuOnBattery}, prevHz={_autoPreviousRefreshHz}, drr={_autoEnabledDrrOnBattery})");
    }

    private void OnPowerStatusBroadcast()
    {
        if (_disposed)
            return;
        UpdateTrayIcon();
        _ = _batteryProtection.CheckChargeOnceAsync();
        SchedulePowerLineEvaluation();
    }

    private async Task RestoreAcDgpuAndRefreshAsync(int targetRefreshHz)
    {
        await ToggleDgpuAsync(
            true,
            changeRefreshRate: targetRefreshHz > 0,
            interactive: false,
            exactRefreshHz: targetRefreshHz > 0 ? targetRefreshHz : null);

        if (_disposed)
            return;

        if (GpuController.IsDgpuEnabled(bypassCache: true))
            _autoDisabledDgpuOnBattery = false;

        if (targetRefreshHz > 0)
        {
            int curHz = GpuController.GetCurrentRefreshRate();
            if (Math.Abs(curHz - targetRefreshHz) <= 1)
            {
                _autoPreviousRefreshHz = 0;
                PersistAutoBatteryRestoreState();
            }
            else
            {
                _autoPreviousRefreshHz = targetRefreshHz;
                PersistAutoBatteryRestoreState();
                AppLog.Info($"AutoPower: refresh rate after dGPU resume is {curHz} Hz (expected {targetRefreshHz} Hz), scheduling retry");
                _ = SchedulePendingRefreshRetryAsync(targetRefreshHz, 2500);
            }
        }
        else
        {
            PersistAutoBatteryRestoreState();
        }
    }

    private async Task SchedulePendingRefreshRetryAsync(int targetHz, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (_disposed || _uiDispatcher.IsDisposed)
            return;
        if (SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online
            || !GpuController.AutoPowerModeEnabled
            || _autoPreviousRefreshHz != targetHz)
            return;

        _uiDispatcher.BeginInvoke(() =>
        {
            if (_disposed
                || SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online
                || !GpuController.AutoPowerModeEnabled
                || _autoPreviousRefreshHz != targetHz)
                return;

            int applied = GpuController.SetDisplayRefreshRateExact(targetHz);
            if (applied > 0)
            {
                _autoPreviousRefreshHz = 0;
                PersistAutoBatteryRestoreState();
                AppLog.Info($"AutoPower: delayed refresh rate restore succeeded ({applied} Hz)");
                ShowGpuBalloon(L.T(
                    $"Питание от сети • Экран: {applied} Гц",
                    $"AC Power • Display: {applied} Hz",
                    $"已接入电源 • 屏幕：{applied} Hz"));
            }
            else
            {
                AppLog.Info($"AutoPower: delayed refresh rate restore to {targetHz} Hz failed again");
            }
        });
    }

    private void ReconcilePowerStateOnStartup() =>
        SchedulePowerLineEvaluation(StartupPowerReconcileDelayMs, immediateOnBattery: true);

    private void ReconcilePowerStateOnResume() =>
        SchedulePowerLineEvaluation(ResumePowerReconcileDelayMs, immediateOnBattery: true);

    private void SchedulePowerLineEvaluation(int delayMs = 2000, bool immediateOnBattery = false)
    {
        CancellationTokenSource cts;
        lock (_powerLineDebounceLock)
        {
            _powerLineDebounceCts?.Cancel();
            _powerLineDebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _powerLineDebounceCts = cts;
        }

        _ = EvaluatePowerLineDebouncedAsync(cts.Token, delayMs, immediateOnBattery);
    }

    private async Task EvaluatePowerLineDebouncedAsync(CancellationToken debounceToken, int delayMs, bool immediateOnBattery)
    {
        try
        {
            await Task.Delay(Math.Max(0, delayMs), debounceToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_disposed || debounceToken.IsCancellationRequested || _uiDispatcher.IsDisposed)
            return;

        try
        {
            _uiDispatcher.BeginInvoke(() => EvaluatePowerLineOnUi(debounceToken, immediateOnBattery));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void TryApplyLinkedBatteryProfile()
    {
        if (HardwareSettings.AutoBatteryProfileSlot is not >= 0 and < 5)
            return;

        int slot = HardwareSettings.AutoBatteryProfileSlot!.Value;
        if (SystemProfileService.ScenariosEnabled
            && _systemProfiles.HasActiveTrigger(ProfileTrigger.OnBattery, onAc: false, Screen.AllScreens.Length))
            return;

        _autoPreviousProfileSlot = _systemProfiles.ActiveSlot;
        _autoAppliedBatteryProfileSlot = slot;
        PersistAutoBatteryRestoreState();
        _systemProfiles.ApplyProfileSlot(slot, L.T("Автоэкономия", "Battery Saver", "自动省电"), isUnattendedAutoTrigger: true);
    }

    private void EvaluatePowerLineOnUi(CancellationToken debounceToken, bool immediateOnBattery = false)
    {
        if (_disposed || debounceToken.IsCancellationRequested)
            return;

        ClamshellService.Sync();
        bool isActiveSession = SessionContext.IsActiveConsoleSession();
        if (SafeModeService.IsShiftSafeStartup || !isActiveSession)
            return;

        bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        if (onAc && _dgpuBatteryDisableInFlight)
            return;

        int screenCount = Screen.AllScreens.Length;
        bool hasBatteryTrigger = SystemProfileService.ScenariosEnabled
            && _systemProfiles.HasActiveTrigger(ProfileTrigger.OnBattery, onAc: false, screenCount);
        bool hasAcTrigger = SystemProfileService.ScenariosEnabled
            && _systemProfiles.HasActiveTrigger(ProfileTrigger.OnAcConnected, onAc: true, screenCount);

        // Run event-driven scenario reconciliation first so AutoPowerMode never races with it.
        _ = _systemProfiles.ReconcilePowerState(onAc);

        int onAcInt = onAc ? 1 : 0;
        bool stateChanged = Interlocked.Exchange(ref _lastAutoOnAc, onAcInt) != onAcInt;
        bool hasPending = HasPendingAutoAcRestore();
        var action = immediateOnBattery
            ? DecidePowerReconciliation(onAc, GpuController.AutoPowerModeEnabled, hasPending, hasBatteryTrigger, hasAcTrigger, SafeModeService.IsShiftSafeStartup, isActiveSession)
            : (ShouldProcessPowerLineEvaluation(stateChanged, onAc, hasPending)
                ? DecidePowerReconciliation(onAc, GpuController.AutoPowerModeEnabled, hasPending, hasBatteryTrigger, hasAcTrigger, SafeModeService.IsShiftSafeStartup, isActiveSession)
                : PowerReconciliationAction.None);

        UpdateTrayIcon();
        if (action == PowerReconciliationAction.None)
            return;

        bool hasDgpu = GpuController.HasDiscreteGpu();
        _batteryDelayCts?.Cancel();
        _batteryDelayCts?.Dispose();
        _batteryDelayCts = null;

        if (action == PowerReconciliationAction.RestoreAcSettings)
        {
            if (_autoAppliedBatteryProfileSlot.HasValue)
            {
                _autoAppliedBatteryProfileSlot = null;
                int prevSlot = _autoPreviousProfileSlot ?? -1;
                _autoPreviousProfileSlot = null;
                if (prevSlot >= 0 && prevSlot < 5)
                    _systemProfiles.ApplyProfileSlot(prevSlot, L.T("Автовозврат (сеть)", "AC Restore", "插电恢复"), isUnattendedAutoTrigger: true);
                else
                    _systemProfiles.ResetActiveProfile();
            }

            int curBrightness = _autoPreviousBrightness >= 0 ? BrightnessController.GetCurrentBrightness() : -1;
            var plan = BuildAutoAcRestorePlan(
                _autoDisabledDgpuOnBattery,
                hasDgpu,
                hasDgpu && GpuController.IsDgpuEnabled(bypassCache: true),
                _autoPreviousRefreshHz,
                GpuController.GetCurrentRefreshRate(),
                _autoPreviousIgpuMode,
                GpuController.CurrentEffectiveIgpuPowerMode,
                _autoEnabledDrrOnBattery,
                _autoPreviousAdaptiveBrightness,
                _autoPreviousBrightness,
                curBrightness,
                HardwareSettings.ManualDgpuDisabled);
            // Не сбрасываем флаг dGPU и целевые Гц до фактического завершения восстановления.
            _autoDisabledDgpuOnBattery = plan.ShouldEnableDgpu;
            _autoPreviousRefreshHz = plan.TargetRefreshHz;
            _autoPreviousIgpuMode = null;
            _autoEnabledDrrOnBattery = false;
            _autoPreviousAdaptiveBrightness = null;
            _autoPreviousBrightness = -1;
            PersistAutoBatteryRestoreState();

            var restoredParts = new List<string>();
            if (plan.TargetIgpuMode is { } restoreIgpu)
            {
                GpuController.ApplyIntegratedGpuPowerMode(restoreIgpu, persist: true);
                restoredParts.Add($"iGPU: {GpuController.GetIgpuModeLabel(restoreIgpu)}");
            }
            if (plan.TargetAdaptiveBrightness is { } restoreAls)
            {
                GpuController.SetAdaptiveBrightnessEnabled(restoreAls, applyToAc: false, applyToDc: true);
                restoredParts.Add(L.T("Автояркость: восстановлена", "Auto brightness: restored", "自动亮度已恢复"));
            }
            if (plan.TargetBrightness >= 0)
            {
                BrightnessController.SetBrightness(plan.TargetBrightness);
                restoredParts.Add(L.T($"Яркость: {plan.TargetBrightness}%", $"Brightness: {plan.TargetBrightness}%", $"亮度：{plan.TargetBrightness}%"));
            }
            if (plan.ShouldDisableDrr)
            {
                GpuController.SetDynamicRefreshRate(false);
                restoredParts.Add(L.T("Экран: фиксированная частота", "Display: fixed Hz", "屏幕：固定刷新率"));
            }

            if (plan.ShouldEnableDgpu)
            {
                AppLog.Info($"AutoPower: AC reconnect restoring dGPU (targetHz={plan.TargetRefreshHz}, extra={restoredParts.Count})");
                _ = RestoreAcDgpuAndRefreshAsync(plan.TargetRefreshHz);
                return;
            }

            if (plan.TargetRefreshHz > 0)
            {
                int targetHz = plan.TargetRefreshHz;
                int applied = GpuController.SetDisplayRefreshRateExact(targetHz);
                if (applied > 0)
                {
                    _autoPreviousRefreshHz = 0;
                    PersistAutoBatteryRestoreState();
                    restoredParts.Insert(0, L.T($"Экран: {applied} Гц", $"Display: {applied} Hz", $"屏幕：{applied} Hz"));
                    AppLog.Info($"AutoPower: AC reconnect restored (hz={applied}, extra={restoredParts.Count - 1})");
                    ShowGpuBalloon(L.T("Питание от сети • ", "AC Power • ", "已接入电源 • ") + string.Join(" • ", restoredParts));
                }
                else
                {
                    _autoPreviousRefreshHz = targetHz;
                    PersistAutoBatteryRestoreState();
                    AppLog.Info($"AutoPower: refresh rate restore to {targetHz} Hz failed, scheduling retry");
                    if (restoredParts.Count > 0)
                        ShowGpuBalloon(L.T("Питание от сети • ", "AC Power • ", "已接入电源 • ") + string.Join(" • ", restoredParts));
                    _ = SchedulePendingRefreshRetryAsync(targetHz, 2500);
                }
                return;
            }

            if (restoredParts.Count > 0)
            {
                AppLog.Info($"AutoPower: AC reconnect restored (extra={restoredParts.Count})");
                ShowGpuBalloon(L.T("Питание от сети • ", "AC Power • ", "已接入电源 • ") + string.Join(" • ", restoredParts));
            }
        }
        else
        {
            ClamshellService.Sync();
            var cts = new CancellationTokenSource();
            _batteryDelayCts = cts;
            _ = HandleBatteryDisconnectAsync(cts.Token, delaySeconds: immediateOnBattery ? 0 : 10);
        }
    }
    private void UpdateTheme()
    {
        ThemePalette.ApplyProcessMenuTheme(_window.Handle);
        UpdateTrayIcon();
    }

    internal static TrayIconPowerVisualState ResolveTrayIconPowerState(
        bool performanceActive,
        bool hunterActive,
        bool onAc,
        bool batterySaverActive)
    {
        if (performanceActive || hunterActive)
            return TrayIconPowerVisualState.Performance;
        if (!onAc && batterySaverActive)
            return TrayIconPowerVisualState.Quiet;
        return TrayIconPowerVisualState.Smart;
    }

    private void UpdateTrayIcon()
    {
        if (_disposed || _uiDispatcher.IsDisposed)
            return;

        if (_uiDispatcher.InvokeRequired)
        {
            try { _uiDispatcher.BeginInvoke(UpdateTrayIcon); }
            catch (InvalidOperationException) { }
            return;
        }

        // Отдельного значка у HUNTER нет: это тоже производительный режим.
        // Зелёный (Quiet) — только пока автоэкономия батареи реально активна не от сети.
        bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var powerVisual = ResolveTrayIconPowerState(
            HardwareSettings.PerformanceModeActive,
            HardwareSettings.HunterModeActive,
            onAc,
            HasPendingAutoAcRestore());

        var icon = TrayIconFactory.Create(
            powerVisual,
            ApplicationUpdateWatcher.Available is not null);
        if (ReferenceEquals(icon, _trayIcon))
            return;

        _trayIcon = icon;
        _notifyIcon.Icon = icon;
    }

    private async void OnSystemPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs eventArgs)
    {
        if (!SessionContext.IsActiveConsoleSession())
            return;

        // Уход в сон и отключение зарядки человек с приложением не связывает:
        // окно UAC здесь недопустимо, режим снимается только через фоновую задачу.
        if (eventArgs.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            await DisablePerformanceModeAsync(Elevation.Never);
            return;
        }

        if (eventArgs.Mode == Microsoft.Win32.PowerModes.StatusChange)
        {
            _ = _batteryProtection.CheckChargeOnceAsync();
            SchedulePowerLineEvaluation();
            if (HardwareSettings.PerformanceModeActive && !PerformanceModePolicy.CanEnable(out _))
            {
                await DisablePerformanceModeAsync(Elevation.Never);
                return;
            }
        }

        if (eventArgs.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            HardwareSettings.PowerUnlock = false;
            HardwareSettings.PerformanceModeActive = false;
            HardwareSettings.HunterModeActive = false;
            HardwareSettings.ActiveBiosPowerModeCode = 0;
            HandlePowerModeChanged(false);
            GpuController.InvalidateDgpuStateCache();
            Interlocked.Exchange(ref _suppressBacklightEventsUntil, Environment.TickCount64 + ResumeSettleMilliseconds);
            AmbientLightSensor.RefreshAfterResume();
            _ = _backlightSchedule.RestoreAfterResumeAsync();
            _ = _batteryProtection.RestoreAfterResumeAsync();
            ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(1000);
            _touchpadService.Restart();
            _keepAwake.CancelOnResume();
            ExtendedTools.RemoteWorkMode.ResumeIfActive();
            _ = Task.Run(_micMute.Sync);
            ReconcilePowerStateOnResume();
        }
    }

    /// <summary>
    /// Вызывается из async void обработчиков, поэтому ошибки не выпускает:
    /// исключение оттуда завершило бы процесс.
    /// </summary>
    private async Task DisablePerformanceModeAsync(Elevation elevation)
    {
        if (!HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive)
            return;

        try
        {
            if (!await PrivilegedHardware.TryRunPowerUnlockTaskAsync(false, elevation))
                return;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not leave performance mode", exception);
            return;
        }
        HardwareSettings.PowerUnlock = false;
        HardwareSettings.PerformanceModeActive = false;
        HardwareSettings.HunterModeActive = false;
        HardwareSettings.ActiveBiosPowerModeCode = 0;
        BiosPowerModeController.SyncStateFromRawCode(0, HardwareCapabilities.Current.SupportsHonorWinModes);
        HandlePowerModeChanged(false);
    }

    private void ExecuteCustomHotkeyAction(string actionId, string? exePath)
    {
        switch (actionId)
        {
            case "profile_1":
                _systemProfiles.ApplyProfileSlot(0, L.T("Хоткей", "Hotkey", "快捷键"));
                break;
            case "profile_2":
                _systemProfiles.ApplyProfileSlot(1, L.T("Хоткей", "Hotkey", "快捷键"));
                break;
            case "profile_3":
                _systemProfiles.ApplyProfileSlot(2, L.T("Хоткей", "Hotkey", "快捷键"));
                break;
            case "profile_4":
                _systemProfiles.ApplyProfileSlot(3, L.T("Хоткей", "Hotkey", "快捷键"));
                break;
            case "profile_5":
                _systemProfiles.ApplyProfileSlot(4, L.T("Хоткей", "Hotkey", "快捷键"));
                break;
            case "profile_reset":
                _systemProfiles.ResetActiveProfile();
                break;
            case "profile_cycle":
            {
                var snap = _systemProfiles.GetProfilesSnapshot();
                bool canHighPower = PerformanceModePolicy.CanEnable(out _);
                int? next = ResolveNextCycleSlot(
                    "1,2,3,4,5",
                    _systemProfiles.ActiveSlot,
                    idx =>
                    {
                        if (idx < 0 || idx >= snap.Count || !snap[idx].Enabled)
                            return false;
                        var p = snap[idx].PowerMode;
                        return canHighPower || p is not (ProfilePowerMode.Performance or ProfilePowerMode.Hunter or ProfilePowerMode.UltimateHunter);
                    });
                if (next is { } nextSlot)
                    _systemProfiles.ApplyProfileSlot(nextSlot, L.T("Средний клик", "Middle click", "中键"), isUnattendedAutoTrigger: false);
                else
                    ShowNotification(
                        "MagicTray",
                        L.T("Нет доступных профилей для переключения.", "No enabled profiles available to cycle.", "没有可切换的已启用配置。"),
                        ToastIconKind.None);
                break;
            }
            case "audio_input_cycle":
            {
                var res = AudioInputSwitchService.CycleDefaultInputFast(ShowGpuBalloon);
                ToastIconKind micIcon = res.ActiveEndpoint?.IsMuted == true ? ToastIconKind.MicOff : ToastIconKind.MicOn;
                switch (res.Status)
                {
                    case AudioSwitchStatus.Switched:
                        ToastPopup.Show(
                            L.T($"Микрофон ({res.ActiveIndex + 1}/{res.Endpoints.Count})",
                                $"Microphone ({res.ActiveIndex + 1}/{res.Endpoints.Count})",
                                $"麦克风 ({res.ActiveIndex + 1}/{res.Endpoints.Count})"),
                            AudioInputSwitchService.FormatOsdList(res.Endpoints, res.ActiveIndex),
                            micIcon,
                            durationMs: 2600,
                            emphasizeMarkedLine: true);
                        break;
                    case AudioSwitchStatus.SingleOutput:
                        ToastPopup.Show(
                            L.T("Микрофон (1 из 1)", "Microphone (1 of 1)", "麦克风 (1/1)"),
                            $"▸ {res.ActiveEndpoint?.FriendlyName}{(res.ActiveEndpoint?.IsMuted == true ? L.T(" [выкл]", " [muted]", " [静音]") : "")}\n{L.T("Других активных микрофонов нет", "No other active microphones", "没有其他可用麦克风")}",
                            micIcon,
                            durationMs: 2000,
                            emphasizeMarkedLine: true);
                        break;
                    default:
                        ToastPopup.Show(
                            "MagicTray",
                            res.ErrorMessage ?? L.T("Активные микрофоны не найдены.", "No active microphones found.", "未找到可用麦克风。"),
                            ToastIconKind.Warning,
                            durationMs: 2000);
                        break;
                }
                break;
            }
            case "cleaning_mode":
                _cleaningMode.Toggle();
                break;
            case "audio_output_cycle":
            {
                var res = AudioOutputSwitchService.CycleDefaultOutputFast(ShowGpuBalloon);
                ToastIconKind audioIcon = res.ActiveEndpoint?.Kind is AudioEndpointKind.Headphones or AudioEndpointKind.Bluetooth
                    ? ToastIconKind.AudioHeadphones
                    : ToastIconKind.AudioSpeakers;
                switch (res.Status)
                {
                    case AudioSwitchStatus.Switched:
                        ToastPopup.Show(
                            L.T(
                                $"Аудиовыход ({res.ActiveIndex + 1}/{res.Endpoints.Count})",
                                $"Audio output ({res.ActiveIndex + 1}/{res.Endpoints.Count})",
                                $"音频输出 ({res.ActiveIndex + 1}/{res.Endpoints.Count})"),
                            AudioOutputSwitchService.FormatOsdList(res.Endpoints, res.ActiveIndex),
                            audioIcon,
                            durationMs: 2600,
                            emphasizeMarkedLine: true);
                        break;
                    case AudioSwitchStatus.SingleOutput:
                        ToastPopup.Show(
                            L.T("Аудиовыход (1 из 1)", "Audio output (1 of 1)", "音频输出 (1/1)"),
                            $"▸ {res.ActiveEndpoint?.FriendlyName}\n{L.T("Других активных устройств нет", "No other active output devices", "没有其他可用输出设备")}",
                            audioIcon,
                            durationMs: 2000,
                            emphasizeMarkedLine: true);
                        break;
                    default:
                        ToastPopup.Show(
                            "MagicTray",
                            res.ErrorMessage ?? L.T("Активные аудиовыходы не найдены.", "No active audio outputs found.", "未找到可用音频输出。"),
                            ToastIconKind.Warning,
                            durationMs: 2000);
                        break;
                }
                break;
            }
            case "igpu_mode_cycle":
            {
                var nextIgpu = GpuController.CurrentEffectiveIgpuPowerMode switch
                {
                    GpuController.IntegratedGpuPowerMode.MaxPerformance => GpuController.IntegratedGpuPowerMode.Balanced,
                    GpuController.IntegratedGpuPowerMode.Balanced => GpuController.IntegratedGpuPowerMode.MaxBattery,
                    _ => GpuController.IntegratedGpuPowerMode.MaxPerformance
                };
                GpuController.ApplyIntegratedGpuPowerMode(nextIgpu, persist: true);
                ShowGpuBalloon(L.T(
                    $"Встроенная графика (iGPU): {GpuController.GetIgpuModeLabel(nextIgpu)}.",
                    $"Integrated GPU (iGPU): {GpuController.GetIgpuModeLabel(nextIgpu)}.",
                    $"核显模式：{GpuController.GetIgpuModeLabel(nextIgpu)}。"));
                break;
            }
            case "perf_mode_toggle":
                _ = PowerUnlockMenu.ApplyModeAsync(UpdateTrayIcon);
                break;
            case "hunter_toggle":
                if (GpuController.HasDiscreteGpu() && HardwareCapabilities.Current.HasHonorWmi)
                {
                    bool targetHunter = !HardwareSettings.HunterModeActive;
                    if (targetHunter && !PerformanceModePolicy.CanEnable(out var reason))
                    {
                        ShowGpuBalloon(reason);
                        break;
                    }
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunHunterTaskAsync(targetHunter),
                        "--set-hunter",
                        targetHunter.ToString(),
                        L.T("Не удалось переключить режим HUNTER.", "Could not switch HUNTER mode.", "无法切换 HUNTER 模式。"),
                        () =>
                        {
                            HardwareSettings.HunterModeActive = targetHunter;
                            if (targetHunter) HardwareSettings.PerformanceModeActive = false;
                            UpdateTrayIcon();
                            ShowGpuBalloon(targetHunter
                                ? L.T("Режим HUNTER включён.", "HUNTER mode enabled.", "HUNTER 模式已开启。")
                                : L.T("Режим HUNTER выключен.", "HUNTER mode disabled.", "HUNTER 模式已关闭。"));
                        });
                }
                break;
            case "dgpu_toggle":
                if (GpuController.HasDiscreteGpu())
                    _ = ToggleDgpuAsync(!GpuController.IsDgpuEnabled(), changeRefreshRate: false);
                break;
            case "turbo_toggle":
                var nextTbMode = GpuController.TurboBoostMode switch
                {
                    GpuController.CpuTurboMode.Enabled => GpuController.CpuTurboMode.GamingCap,
                    GpuController.CpuTurboMode.GamingCap => GpuController.CpuTurboMode.Efficient,
                    GpuController.CpuTurboMode.Efficient => GpuController.CpuTurboMode.Disabled,
                    _ => GpuController.CpuTurboMode.Enabled
                };
                GpuController.TurboBoostMode = nextTbMode;
                GpuController.ApplyTurboBoostPolicy();
                ShowGpuBalloon(GpuController.GetTurboBoostModeToast(nextTbMode, GpuController.AutoPowerModeEnabled));
                break;
            case "bios_mode_cycle":
                if (HardwareCapabilities.Current.HasHonorWmi)
                {
                    if (HardwareCapabilities.Current.SupportsHonorWinModes)
                    {
                        var curMode = BiosPowerModeController.GetCurrentMode(true);
                        var order = BiosPowerModeController.FiveModeOrder;
                        int idx = Array.IndexOf(order, curMode);
                        var nextMode = order[(idx + 1) % order.Length];
                        byte raw = BiosPowerModeController.ToRawCode(nextMode, true);
                        if (raw != 0 && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            nextMode = HonorBiosPowerMode.Smart;
                            raw = BiosPowerModeController.ToRawCode(nextMode, true);
                            ShowGpuBalloon(reason);
                        }
                        _ = HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunBiosPowerModeTaskAsync(raw),
                            "--set-bios-power-mode",
                            raw.ToString(),
                            L.T("Не удалось переключить режим BIOS.", "Failed to toggle BIOS mode.", "无法切换 BIOS 模式。"),
                            () =>
                            {
                                BiosPowerModeController.SyncStateFromRawCode(raw, true);
                                UpdateTrayIcon();
                                ShowGpuBalloon($"BIOS: {BiosPowerModeController.GetDisplayName(nextMode)}");
                            });
                    }
                    else
                    {
                        bool h = HardwareSettings.HunterModeActive;
                        bool p = HardwareSettings.PerformanceModeActive && !h;
                        if (!h && !p)
                            ExecuteCustomHotkeyAction("perf_mode_toggle", null);
                        else if (p && HardwareCapabilities.Current.SupportsHunterMode && PerformanceModePolicy.CanEnable(out _))
                            ExecuteCustomHotkeyAction("hunter_toggle", null);
                        else if (h)
                            ExecuteCustomHotkeyAction("hunter_toggle", null);
                        else
                            ExecuteCustomHotkeyAction("perf_mode_toggle", null);
                    }
                }
                break;
            case "gpu_oc_gaming":
                if (HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
                {
                    var (rc, rm) = GpuOverclockController.GetRecommendedGamingOffsets(GpuOverclockController.GetEffectiveGpuName());
                    if (GpuOverclockController.TrySetOffsetsWithElevation(rc, rm, out _))
                        ShowGpuBalloon(L.T($"Разгон GPU (Игровой): +{rc} / +{rm} МГц.", $"GPU OC (Gaming): +{rc} / +{rm} MHz.", $"显卡超频（游戏）：+{rc} / +{rm} MHz。"));
                }
                break;
            case "gpu_oc_reset":
                if (HardwareCapabilities.Current.HasDiscreteNvidiaGpu
                    && GpuOverclockController.TrySetOffsetsWithElevation(0, 0, out _))
                {
                    ShowGpuBalloon(L.T("Разгон GPU сброшен (0 / 0 МГц).", "GPU OC reset (0 / 0 MHz).", "显卡超频已重置 (0 / 0 MHz)。"));
                }
                break;
            case "charge_once_100":
                _ = BatteryProtectionMenu.ToggleChargeOnceAsync(
                    HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home,
                    HardwareSettings.ChargeOnceReturnMode,
                    ShowGpuBalloon);
                break;
            case "charge_limit_cycle":
            {
                var nextBat = (HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home) switch
                {
                    BatteryProtectionMode.Home => BatteryProtectionMode.Office,
                    BatteryProtectionMode.Office => BatteryProtectionMode.Travel,
                    BatteryProtectionMode.Travel => BatteryProtectionMode.Disabled,
                    _ => BatteryProtectionMode.Home
                };
                _ = BatteryProtectionMenu.ApplyModeAsync(nextBat, () =>
                    ShowGpuBalloon(L.T($"Лимит заряда: {BatteryProtectionMenu.ModeName(nextBat)}", $"Charge limit: {BatteryProtectionMenu.ModeName(nextBat)}", $"充电限制：{BatteryProtectionMenu.ModeName(nextBat)}")));
                break;
            }
            case "charge_turbo_toggle":
                if (HardwareCapabilities.Current.HasHonorWmi && HardwareSettings.ChargeTurboSupported != false)
                {
                    bool targetCt = !(HardwareSettings.ChargeTurboEnabled == true);
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunChargeTurboTaskAsync(targetCt),
                        "--set-charge-turbo",
                        targetCt.ToString(),
                        L.T("Не удалось переключить быструю зарядку.", "Could not toggle Charge Turbo.", "无法切换极速充电。"),
                        () =>
                        {
                            HardwareSettings.ChargeTurboSupported = true;
                            HardwareSettings.ChargeTurboEnabled = targetCt;
                            ShowGpuBalloon(targetCt
                                ? L.T("Быстрая зарядка (Charge Turbo) включена.", "Fast charge (Charge Turbo) enabled.", "超级快充已开启。")
                                : L.T("Быстрая зарядка выключена.", "Fast charge disabled.", "超级快充已关闭。"));
                        });
                }
                break;
            case "auto_power_toggle":
            {
                bool nextAuto = !GpuController.AutoPowerModeEnabled;
                GpuController.AutoPowerModeEnabled = nextAuto;
                if (!nextAuto)
                    ClearAutoBatteryRestoreState();
                GpuController.ApplyTurboBoostPolicy();
                ShowGpuBalloon(nextAuto
                    ? L.T("Автоэкономия от батареи включена.", "Auto battery saver enabled.", "电池自动省电已开启。")
                    : L.T("Автоэкономия от батареи выключена.", "Auto battery saver disabled.", "电池自动省电已关闭。"));
                break;
            }
            case "fan_dust_clean":
                if (HardwareSettings.DustCleanSupported == true)
                {
                    bool nextDust = !HardwareSettings.DustCleanActive;
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunDustCleanTaskAsync(nextDust),
                        "--set-dust-clean",
                        nextDust.ToString(),
                        L.T("Не удалось переключить продувку от пыли.", "Failed to toggle fan dust cleaning.", "无法切换风扇除尘模式。"),
                        () =>
                        {
                            HardwareSettings.DustCleanActive = nextDust;
                            ShowGpuBalloon(nextDust
                                ? L.T("Продувка от пыли запущена.", "Fan dust cleaning started.", "风扇除尘模式已启动。")
                                : L.T("Продувка от пыли остановлена.", "Fan dust cleaning stopped.", "风扇除尘模式已停止。"));
                        });
                }
                break;
            case "lid_power_on_toggle":
                if (HardwareSettings.LidPowerOnSupported != false)
                {
                    bool nextLidBoot = !(HardwareSettings.LidPowerOnEnabled ?? true);
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunLidPowerOnTaskAsync(nextLidBoot),
                        "--set-lid-power-on",
                        nextLidBoot.ToString(),
                        L.T("Не удалось изменить настройку BIOS «Включение при открытии крышки».",
                            "Failed to change BIOS \"Power on by opening lid\" setting.",
                            "无法更改 BIOS“开盖自动开机”设置。"),
                        () =>
                        {
                            HardwareSettings.LidPowerOnSupported = true;
                            HardwareSettings.LidPowerOnEnabled = nextLidBoot;
                            ShowGpuBalloon(nextLidBoot
                                ? L.T("BIOS: включение при открытии крышки ВКЛ.", "BIOS: power on by opening lid ON.", "BIOS：开盖自动开机已开启。")
                                : L.T("BIOS: включение при открытии крышки ВЫКЛ.", "BIOS: power on by opening lid OFF.", "BIOS：开盖自动开机已关闭。"));
                        });
                }
                break;
            case "lid_wake_toggle":
            {
                bool nextLidWake = !ExtendedTools.LidAndBiosTools.IsLidOpenWakeEnabled();
                ExtendedTools.LidAndBiosTools.SetLidOpenWakeEnabled(nextLidWake);
                ShowGpuBalloon(nextLidWake
                    ? L.T("Пробуждение при открытии крышки: ВКЛ.", "Wake on lid open: ON.", "开盖自动唤醒：开。")
                    : L.T("Пробуждение при открытии крышки: ВЫКЛ.", "Wake on lid open: OFF.", "开盖自动唤醒：关。"));
                break;
            }
            case "reboot_bios":
                TrayCommandPopup.CloseIfUnpinned();
                ExtendedTools.LidAndBiosTools.RebootToBiosInteractive();
                break;
            case "kb_backlight_cycle":
            {
                var nextKb = (HardwareSettings.KeyboardBacklight ?? KeyboardBacklightLevel.Off) switch
                {
                    KeyboardBacklightLevel.Off => KeyboardBacklightLevel.Low,
                    KeyboardBacklightLevel.Low => KeyboardBacklightLevel.High,
                    _ => KeyboardBacklightLevel.Off
                };
                _ = CycleKeyboardBacklightWithToastAsync(nextKb);
                break;
            }
            case "fn_lock_toggle":
                if (HardwareSettings.FnLockSupported == true)
                {
                    bool nextFn = !(HardwareSettings.FnLockEnabled ?? false);
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunFnLockTaskAsync(nextFn),
                        "--set-fn-lock",
                        nextFn.ToString(),
                        L.T("Не удалось переключить Fn-Lock.", "Failed to toggle Fn-Lock.", "无法切换 Fn 锁定。"),
                        () =>
                        {
                            HardwareSettings.FnLockEnabled = nextFn;
                            ShowNotification(
                                L.T("Fn-Lock", "Fn-Lock", "Fn 锁定"),
                                nextFn
                                    ? L.T("Стандартные клавиши F1–F12.", "Standard F1–F12 keys.", "标准 F1–F12 功能键。")
                                    : L.T("Мультимедиа-клавиши.", "Media keys priority.", "多媒体键优先。"),
                                nextFn ? ToastIconKind.FnLockOn : ToastIconKind.FnLockOff);
                        });
                }
                break;
            case "mic_mute_toggle":
                HandleMicMuteKey();
                break;
            case "camera_mute_toggle":
                HandleCameraKey();
                break;
            case "wifi_toggle":
                HandleWifiKey();
                break;
            case "spatial_audio_toggle":
                if (SpatialAudioController.IsSupported())
                {
                    bool nextSp = !SpatialAudioController.IsSpatialEnabled();
                    _ = HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunSpatialAudioTaskAsync(nextSp),
                        "--set-spatial-audio",
                        nextSp.ToString(),
                        L.T("Не удалось переключить пространственный звук.", "Failed to toggle spatial audio.", "无法切换空间音频。"),
                        () => ShowGpuBalloon(nextSp
                            ? L.T("Звук: Пространственный (Honor APO).", "Audio: Spatial (Honor APO).", "音频：空间音频。")
                            : L.T("Звук: Обычное стерео.", "Audio: Standard Stereo.", "音频：标准立体声。")));
                }
                break;
            case "color_cycle":
                var nextColor = ExtendedTools.DisplayColorManager.CurrentPreset switch
                {
                    ExtendedTools.DisplayColorPreset.Native => ExtendedTools.DisplayColorPreset.Srgb,
                    ExtendedTools.DisplayColorPreset.Srgb => ExtendedTools.DisplayColorPreset.DciP3,
                    _ => ExtendedTools.DisplayColorPreset.Native
                };
                ExtendedTools.DisplayColorManager.Apply(nextColor);
                string nextColorName = nextColor switch
                {
                    ExtendedTools.DisplayColorPreset.Srgb => "sRGB",
                    ExtendedTools.DisplayColorPreset.DciP3 => "DCI-P3",
                    _ => L.T("Стандартный (Native)", "Native", "原生 (Native)")
                };
                ShowGpuBalloon(L.T($"Цветовой профиль: {nextColorName}", $"Color profile: {nextColorName}", $"色彩配置文件：{nextColorName}"));
                break;
            case "comfort_display_cycle":
                GpuController.CycleDisplayComfortMode();
                break;
            case "shadow_boost_cycle":
                DisplayShadowBoostController.Cycle(ShowGpuBalloon);
                break;
            case "keep_awake_toggle":
                if (_keepAwake.IsActive) _keepAwake.Stop();
                else _keepAwake.Start(TimeSpan.FromHours(1));
                break;
            case "remote_work_toggle":
                ExtendedTools.RemoteWorkMode.Toggle();
                break;
            case "app_profiles_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                _appProfiles.ShowDialog();
                break;
            case "gpu_oc_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                GpuOverclockController.ShowDialog();
                break;
            case "open_nvidia_panel":
                GpuController.OpenNvidiaControlPanel(ShowGpuBalloon);
                break;
            case "tray_menu_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                TrayMenuVisibility.ShowDialog();
                break;
            case "drivers_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                ShowDriverManager();
                break;
            case "help_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                ExtendedTools.ShowInfoAndHelpDialog();
                break;
            case "create_color_profiles":
                TrayCommandPopup.CloseIfUnpinned();
                HonorColorProfileInstaller.RunInteractive();
                break;
            case "driver_backup":
                TrayCommandPopup.CloseIfUnpinned();
                ExtendedTools.DriverBackupTool.RunBackupInteractive();
                break;
            case "office_license_fix":
                TrayCommandPopup.CloseIfUnpinned();
                ExtendedTools.OfficeLicenseFixer.RunInteractive();
                break;
            case "experimental_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                ExperimentalFeaturesForm.ShowModal(
                    null,
                    ShowGpuBalloon,
                    onChanged: null,
                    restartNormalAction: SafeModeService.IsSafeMode
                        ? () => SafeModeService.RestartWithMode(safeMode: false, ExitThread)
                        : null);
                break;
            case "exp_kvm_toggle":
            case "exp_touchpad_auto_toggle":
            case "exp_touchscreen_toggle":
            case "exp_fan_full_speed_toggle":
            case "exp_fan_curve_balanced":
            case "exp_fan_curve_gaming":
            case "exp_camera_bios_spoof_toggle":
            case "exp_bios_brightness_down":
            case "exp_bios_brightness_up":
            case "exp_legacy_backlight_toggle":
                ExecuteExperimentalQuickAction(actionId);
                break;
            case "toggle_builtin_display":
                InternalDisplayController.ToggleBuiltInDisplay(ShowGpuBalloon);
                break;
            case "display_als_brightness_toggle":
                if (!GpuController.IsAdaptiveBrightnessSupported())
                {
                    ShowGpuBalloon(L.T(
                        "Датчик освещённости (ALS) не обнаружен на этом ноутбуке.",
                        "Ambient light sensor (ALS) is not detected on this laptop.",
                        "此笔记本未检测到环境光传感器 (ALS)。"));
                }
                else
                {
                    bool nextAlsBright = !(GpuController.GetAdaptiveBrightnessEnabled() == true);
                    if (GpuController.SetAdaptiveBrightnessEnabled(nextAlsBright, applyToAc: true, applyToDc: true))
                    {
                        ShowGpuBalloon(nextAlsBright
                            ? L.T("Автояркость экрана (ALS) включена.", "Adaptive Brightness (ALS) enabled.", "屏幕自适应亮度 (ALS) 已开启。")
                            : L.T("Автояркость экрана (ALS) отключена.", "Adaptive Brightness (ALS) disabled.", "屏幕自适应亮度 (ALS) 已关闭。"));
                    }
                }
                break;
            case "display_drr_toggle":
                if (!GpuController.IsDynamicRefreshRateSupported())
                {
                    ShowGpuBalloon(L.T(
                        "Динамическая герцовка Windows (DRR) не поддерживается этим экраном.",
                        "Windows Dynamic Refresh Rate (DRR) is not supported on this display.",
                        "当前屏幕不支持 Windows 动态刷新率 (DRR)。"));
                }
                else
                {
                    bool nextDrr = !GpuController.IsDynamicRefreshRateEnabled();
                    if (GpuController.SetDynamicRefreshRate(nextDrr))
                    {
                        ShowGpuBalloon(nextDrr
                            ? L.T("Динамическая герцовка (DRR) включена.", "Dynamic Refresh Rate (DRR) enabled.", "动态刷新率 (DRR) 已开启。")
                            : L.T("Динамическая герцовка (DRR) отключена.", "Dynamic Refresh Rate (DRR) disabled.", "动态刷新率 (DRR) 已关闭。"));
                    }
                }
                break;
            case "auto_battery_saver_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                HubDialogs.ShowAutoBatterySaverDialog(ShowGpuBalloon);
                break;
            case "clipboard_history":
                _clipboardHistory.ToggleFlyout(nearCursor: true, ShowGpuBalloon);
                break;
            case "circle_search":
                _circleSearch.LaunchOverlay(ShowGpuBalloon);
                break;
            case "text_layout_convert":
                _textLayout.TriggerLayoutConvert();
                break;
            case "text_case_cycle":
                _textLayout.TriggerCaseCycle();
                break;
            case "fan_noise_tester":
                TrayCommandPopup.CloseIfUnpinned();
                FanNoiseDiagnosticsService.ShowDialog(ShowGpuBalloon, () => _systemProfiles.ApplyProfileSlot(1));
                break;
            case "live_mini_monitor":
                LiveTelemetryMiniMonitorForm.ToggleVisible();
                break;
            case "open_dashboard":
                ShowCommandPopup(0);
                break;
            case "kb_als_toggle":
                if (HardwareCapabilities.Current.HasHonorWmi)
                {
                    if (!AmbientLightSensor.IsSensorAvailable())
                    {
                        ShowGpuBalloon(L.T(
                            "Датчик освещённости (ALS) не обнаружен на этом ноутбуке.",
                            "Ambient light sensor (ALS) is not detected on this laptop.",
                            "此笔记本未检测到环境光传感器 (ALS)。"));
                        break;
                    }
                    bool nextAls = !HardwareSettings.SmartBacklightAlsEnabled;
                    HardwareSettings.SmartBacklightAlsEnabled = nextAls;
                    _smartBacklight.NotifyAlsSettingsChanged();
                    KeyboardBacklightMenu.NotifyBacklightStateChanged();
                    ShowGpuBalloon(nextAls
                        ? L.T("Автоподсветка клавиатуры (ALS) включена.", "Keyboard ALS auto-backlight enabled.", "键盘环境光自动背光已开启。")
                        : L.T("Автоподсветка клавиатуры (ALS) выключена.", "Keyboard ALS auto-backlight disabled.", "键盘环境光自动背光已关闭。"));
                }
                break;
            case "touchpad_haptics_cycle":
                if (TouchpadHapticsController.IsSupported())
                {
                    var nextTp = HardwareSettings.TouchpadHaptics switch
                    {
                        TouchpadHapticsLevel.Low => TouchpadHapticsLevel.Medium,
                        TouchpadHapticsLevel.Medium => TouchpadHapticsLevel.High,
                        _ => TouchpadHapticsLevel.Low
                    };
                    TouchpadHapticsController.SetLevel(nextTp);
                    HardwareSettings.TouchpadHaptics = nextTp;
                    string nextTpName = nextTp switch
                    {
                        TouchpadHapticsLevel.Low => L.T("Слабо", "Low", "弱"),
                        TouchpadHapticsLevel.Medium => L.T("Средне", "Medium", "中"),
                        _ => L.T("Сильно", "High", "强")
                    };
                    ShowGpuBalloon(L.T($"Виброотклик тачпада: {nextTpName}.", $"Touchpad haptics: {nextTpName}.", $"触控板震动强度：{nextTpName}。"));
                }
                break;
            case "refresh_rate_cycle":
            {
                var rates = GpuController.GetSupportedRefreshRates();
                if (rates.Count > 1)
                {
                    int curHz = GpuController.GetCurrentRefreshRate();
                    bool toHigh = curHz <= rates[0];
                    int applied = GpuController.SetDisplayRefreshRate(toHigh);
                    ShowGpuBalloon(L.T($"Частота экрана: {applied} Гц.", $"Refresh rate: {applied} Hz.", $"刷新率：{applied} Hz。"));
                }
                break;
            }
            case "printscreen_mode_toggle":
            {
                bool nextPrt = !GpuController.PrintScreenOpensSnippingTool;
                GpuController.PrintScreenOpensSnippingTool = nextPrt;
                ShowGpuBalloon(nextPrt
                    ? L.T("Режим PrintScreen: «Ножницы».", "PrintScreen: Snipping Tool.", "PrintScreen：截图工具。")
                    : L.T("Режим PrintScreen: сразу в буфер.", "PrintScreen: straight to clipboard.", "PrintScreen：直接复制到剪贴板。"));
                break;
            }
            case "theme_toggle":
                ThemePalette.Mode = ThemePalette.IsDarkActive ? AppThemeMode.Light : AppThemeMode.Dark;
                UpdateTheme();
                TrayCommandPopup.RefreshThemeIfOpen();
                ShowGpuBalloon(ThemePalette.IsDarkActive
                    ? L.T("Тема MagicTray: Тёмная.", "MagicTray theme: Dark.", "MagicTray 主题：深色。")
                    : L.T("Тема MagicTray: Светлая.", "MagicTray theme: Light.", "MagicTray 主题：浅色。"));
                break;
            case "profiles_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                _systemProfiles.ShowManagerDialog();
                break;
            case "keyboard_hub_dialog":
                if (HardwareCapabilities.Current.HasHonorWmi)
                {
                    TrayCommandPopup.CloseIfUnpinned();
                    HubDialogs.ShowKeyboardHub(_smartBacklight, _backlightSchedule, ShowGpuBalloon);
                }
                break;
            case "display_hub_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                HubDialogs.ShowDisplayHub(ShowGpuBalloon);
                break;
            case "pc_manager_compat_dialog":
                TrayCommandPopup.CloseIfUnpinned();
                PcManagerCompatService.ShowConflictDialog(null, ShowGpuBalloon, triggeredByStartup: false);
                break;
        }
    }

    private async Task CycleKeyboardBacklightWithToastAsync(KeyboardBacklightLevel nextKb)
    {
        try
        {
            await KeyboardBacklightMenu.ApplyLevelAsync(nextKb, _backlightSchedule, _smartBacklight);
            if (_disposed || HardwareSettings.KeyboardBacklight != nextKb)
                return;

            var (kbLabel, kbIcon) = nextKb switch
            {
                KeyboardBacklightLevel.High => (L.T("Сильная", "High", "高"), ToastIconKind.BacklightHigh),
                KeyboardBacklightLevel.Low => (L.T("Слабая", "Low", "低"), ToastIconKind.BacklightLow),
                _ => (L.T("Выкл", "Off", "关"), ToastIconKind.BacklightOff)
            };
            ShowNotification(
                L.T("Подсветка клавиатуры", "Keyboard backlight", "键盘背光"),
                kbLabel,
                kbIcon);
        }
        catch (Exception ex)
        {
            AppLog.Error("Keyboard backlight hotkey cycle failed", ex);
        }
    }

    private void ExecuteExperimentalQuickAction(string actionId)
    {
        if (SafeModeService.IsSafeMode)
        {
            ShowGpuBalloon(L.T(
                "Безопасный режим: экспериментальные функции отключены.",
                "Safe mode: experimental features are disabled.",
                "安全模式：实验性功能已禁用。"));
            return;
        }

        switch (actionId)
        {
            case "exp_kvm_toggle":
            {
                bool target = !HardwareSettings.KvmStationEnabled;
                RunExperimentalTaskAsync(
                    () => PrivilegedHardware.TryRunKvmHibernateTaskAsync(target),
                    () =>
                    {
                        HardwareSettings.KvmStationEnabled = target;
                        HardwareSettings.KvmPreventAcHibernate = target;
                    },
                    target
                        ? L.T("Системник / KVM-станция: ВКЛ (без S4 от сети).", "KVM Station: ON (no AC hibernate).", "KVM 工作站：已开启（插电不休眠）。")
                        : L.T("Системник / KVM-станция: выкл.", "KVM Station: off.", "KVM 工作站：已关闭。"),
                    L.T("Не удалось изменить политику гибернации S4 от сети.", "Failed to update AC hibernate policy.", "无法修改插电休眠策略。"));
                break;
            }
            case "exp_touchpad_auto_toggle":
            {
                bool target = !HardwareSettings.AutoDisableTouchpadOnMouse;
                HardwareSettings.AutoDisableTouchpadOnMouse = target;
                bool shouldBeEnabled = !target || ExperimentalController.CountExternalPhysicalMice() == 0;
                RunExperimentalTaskAsync(
                    () => PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(shouldBeEnabled),
                    null,
                    target
                        ? L.T("Автоотключение тачпада при внешней мыши: ВКЛ.", "Auto-disable touchpad on mouse: ON.", "外接鼠标自动禁用触控板：已开启。")
                        : L.T("Автоотключение тачпада при внешней мыши: выкл.", "Auto-disable touchpad on mouse: off.", "外接鼠标自动禁用触控板：已关闭。"),
                    L.T("Настройка сохранена, но не удалось переключить тачпад.", "Setting saved, but could not toggle touchpad.", "设置已保存，但未能切换触控板状态。"));
                break;
            }
            case "exp_touchscreen_toggle":
            {
                if (!ExperimentalController.IsTouchscreenSupported())
                {
                    ShowGpuBalloon(L.T("Сенсорный экран HID не обнаружен.", "No HID touchscreen detected.", "未检测到 HID 触摸屏。"));
                    break;
                }
                bool target = !(ExperimentalController.TryGetTouchscreenDisabledState() == true);
                RunExperimentalTaskAsync(
                    () => PrivilegedHardware.TryRunTouchscreenDisabledTaskAsync(target),
                    () => HardwareSettings.TouchscreenDisabled = target,
                    target
                        ? L.T("Сенсорный экран (HID): отключён.", "Touchscreen (HID): disabled.", "触摸屏 (HID)：已禁用。")
                        : L.T("Сенсорный экран (HID): включён.", "Touchscreen (HID): enabled.", "触摸屏 (HID)：已启用。"),
                    L.T("Не удалось переключить сенсорный экран.", "Failed to toggle touchscreen.", "无法切换触摸屏状态。"));
                break;
            }
            case "exp_fan_full_speed_toggle":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi || !FanCoolingController.IsCustomCurveFeatureAvailable())
                {
                    ShowGpuBalloon(L.T("Ручное управление вентиляторами BIOS не поддерживается.", "BIOS custom fan control unsupported.", "当前机型不支持 BIOS 自定义风扇控制。"));
                    break;
                }
                bool target = !HardwareSettings.FanFullSpeedEnabled;
                RunExperimentalTaskAsync(
                    () => PrivilegedHardware.TryRunFanFullSpeedTaskAsync(target),
                    () => HardwareSettings.FanFullSpeedEnabled = target,
                    target
                        ? L.T("Турбо-обдув вентиляторов 100%: ВКЛ.", "Fan 100% turbo override: ON.", "风扇 100% 全速强冷：已开启。")
                        : L.T("Турбо-обдув вентиляторов 100%: выкл.", "Fan 100% turbo override: off.", "风扇 100% 全速强冷：已关闭。"),
                    L.T("Не удалось переключить турбо-обдув вентиляторов.", "Failed to toggle full-speed fan.", "无法切换全速强冷。"));
                break;
            }
            case "exp_fan_curve_balanced":
            case "exp_fan_curve_gaming":
            {
                if (!HardwareCapabilities.Current.HasHonorWmi || !FanCoolingController.IsCustomCurveFeatureAvailable())
                {
                    ShowGpuBalloon(L.T("Ручная кривая вентиляторов (0x02 0x19) не поддерживается.", "BIOS custom fan curve (0x02 0x19) unsupported.", "当前机型不支持 BIOS 风扇曲线 (0x02 0x19)。"));
                    break;
                }
                try
                {
                    bool gaming = actionId == "exp_fan_curve_gaming";
                    FanCoolingController.SetCustomCurve(gaming ? FanCoolingController.GamingPreset : FanCoolingController.BalancedPreset);
                    ShowGpuBalloon(gaming
                        ? L.T("Применена кривая вентиляторов: Игровой.", "Applied fan curve: Gaming.", "已应用风扇曲线：游戏。")
                        : L.T("Применена кривая вентиляторов: Баланс.", "Applied fan curve: Balanced.", "已应用风扇曲线：均衡。"));
                }
                catch (Exception ex) { ShowGpuBalloon(ex.Message); }
                break;
            }
            case "exp_camera_bios_spoof_toggle":
            {
                bool target = !HardwareSettings.ExperimentalCameraBiosSpoofEnabled;
                HardwareSettings.ExperimentalCameraBiosSpoofEnabled = target;
                RunExperimentalTaskAsync(
                    async () =>
                    {
                        if (target)
                        {
                            _ = await Task.Run(() => PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive));
                            if (CameraMuteController.ReadHonorCameraStatusRaw() == 0
                                && CameraMuteController.ShouldUseCameraBiosSpoof()
                                && CameraMuteController.DoesBiosSpoofNeedSync(true))
                            {
                                return CameraMuteController.TrySyncBiosSpoofForOsdState(true)
                                    || await PrivilegedHardware.TryRunSyncCameraBiosSpoofTaskAsync(true, Elevation.Interactive);
                            }
                            return true;
                        }
                        if (!string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosSavedModel)
                            && !CameraMuteController.TryRestoreSavedCameraBiosModel())
                        {
                            return await PrivilegedHardware.TryRunRestoreCameraBiosModelTaskAsync(Elevation.Interactive);
                        }
                        return true;
                    },
                    null,
                    target
                        ? L.T("Подмена модели BIOS для камеры при Fn+F8: ВКЛ.", "Temporary camera BIOS spoof on Fn+F8: ON.", "关闭摄像头时临时 BIOS 改名：已开启。")
                        : L.T("Подмена модели BIOS для камеры: выкл.", "Temporary camera BIOS spoof: off.", "临时 BIOS 改名：已关闭。"),
                    L.T("Настройка сохранена, но задача прав доступа не выполнена.", "Setting saved, but permission task failed.", "设置已保存，但权限任务未完成。"));
                break;
            }
            case "exp_bios_brightness_down":
            case "exp_bios_brightness_up":
            {
                bool up = actionId == "exp_bios_brightness_up";
                bool ok = ExperimentalController.TryStepBiosDisplayBrightness(up);
                if (!ok)
                    ShowGpuBalloon(L.T("BIOS отклонил команду яркости (0x06 0x35).", "BIOS rejected brightness step (0x06 0x35).", "BIOS 拒绝了亮度步进命令 (0x06 0x35)。"));
                break;
            }
            case "exp_legacy_backlight_toggle":
            {
                bool target = !HardwareSettings.ExperimentalLegacyBacklightWmi;
                HardwareSettings.ExperimentalLegacyBacklightWmi = target;
                ShowGpuBalloon(target
                    ? L.T("Старые WMI-коды подсветки: ВКЛ.", "Legacy backlight WMI codes: ON.", "旧版键盘背光 WMI：已开启。")
                    : L.T("Старые WMI-коды подсветки: выкл.", "Legacy backlight WMI codes: off.", "旧版键盘背光 WMI：已关闭。"));
                break;
            }
        }
    }

    private async void RunExperimentalTaskAsync(Func<Task<bool>> taskCall, Action? onSuccess, string successMsg, string failMsg)
    {
        try
        {
            if (await taskCall())
            {
                onSuccess?.Invoke();
                ShowGpuBalloon(successMsg);
            }
            else
            {
                ShowGpuBalloon(failMsg);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Experimental quick action failed", ex);
            ShowGpuBalloon(failMsg);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        InternalDisplayController.InvalidateCache();
        ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(1000);
        ClamshellService.Sync();
    }

    private async Task ReapplyManualDgpuDisableAfterBootAsync()
    {
        try
        {
            await Task.Delay(10_000).ConfigureAwait(false);
            if (_disposed || !HardwareSettings.ManualDgpuDisabled || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.ReapplyDgpuDisableOnReboot))
                return;

            bool hasDgpu = GpuController.HasDiscreteGpu();
            bool dgpuEnabled = hasDgpu && GpuController.IsDgpuEnabled(bypassCache: true);
            bool hasMonitor = hasDgpu && GpuController.HasMonitorOnNvidia();
            bool hunter = HardwareSettings.HunterModeActive;
            int activeApps = dgpuEnabled ? GpuController.GetActiveGpuProcessInfos().Count : 0;

            if (!GpuController.ShouldReapplyManualDgpuDisableOnStartup(
                    HardwareSettings.ManualDgpuDisabled,
                    hasDgpu,
                    dgpuEnabled,
                    hasMonitor,
                    hunter,
                    activeApps))
            {
                return;
            }

            bool ok = ExtendedTools.IsAdmin()
                ? GpuController.SetDgpuStateDirect(false)
                : await PrivilegedHardware.TryRunDgpuTaskAsync(false, Elevation.Never).ConfigureAwait(false);
            if (ok && !_disposed)
            {
                GpuController.InvalidateDgpuStateCache();
                AppLog.Info("Startup: reapplied saved manual dGPU disable state.");
                if (!_uiDispatcher.IsDisposed)
                    _uiDispatcher.BeginInvoke(() => UpdateTrayTooltip(force: true));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup manual dGPU disable reapply failed", ex);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private int _hotkeySuspendDepth;

    private sealed class NoopSuspension : IDisposable
    {
        internal static readonly NoopSuspension Instance = new();
        public void Dispose() { }
    }

    private sealed class HotkeyCaptureSuspensionScope(MagicTrayContext owner) : IDisposable
    {
        private MagicTrayContext? _owner = owner;
        public void Dispose()
            => Interlocked.Exchange(ref _owner, null)?.ReleaseHotkeyCaptureSuspension();
    }

    private IDisposable AcquireHotkeyCaptureSuspension()
    {
        if (_disposed)
            return NoopSuspension.Instance;
        if (++_hotkeySuspendDepth == 1)
        {
            _clipboardHistory?.SuspendHotkey();
            _circleSearch?.SuspendHotkey();
            _textLayout?.SuspendHotkeys();
            if (_window.Handle != IntPtr.Zero)
                _ = UnregisterHotKey(_window.Handle, MiniMonitorHotkeyId);
            CustomHotkeyManager.UnregisterAll();
            GpuController.SuspendScreenshotHotkey();
        }
        return new HotkeyCaptureSuspensionScope(this);
    }

    private void ReleaseHotkeyCaptureSuspension()
    {
        if (_hotkeySuspendDepth <= 0)
            return;
        if (--_hotkeySuspendDepth == 0 && !_disposed)
        {
            CustomHotkeyManager.ReRegisterAll();
            RegisterMiniMonitorHotkey();
            _clipboardHistory?.RegisterHotkey();
            _circleSearch?.RegisterHotkey();
            _textLayout?.RegisterHotkeys();
            GpuController.UpdateScreenshotHotkey();
        }
    }

    private void RegisterMiniMonitorHotkey()
    {
        if (_disposed || _window.Handle == IntPtr.Zero)
            return;
        _ = UnregisterHotKey(_window.Handle, MiniMonitorHotkeyId);
        uint mods = HardwareSettings.MiniMonitorHotkeyModifiers;
        uint key = HardwareSettings.MiniMonitorHotkeyKey;
        if (mods != 0 && key != 0 && !CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out _))
        {
            LiveTelemetryMiniMonitorForm.IsMiniMonitorHotkeyRegistered =
                RegisterHotKey(_window.Handle, MiniMonitorHotkeyId, mods | MiniMonitorHotkeyNoRepeat, key);
        }
        else
        {
            LiveTelemetryMiniMonitorForm.IsMiniMonitorHotkeyRegistered = false;
        }
    }

    private bool HandleMiniMonitorHotkeyMessage(int id)
    {
        if (_disposed || id != MiniMonitorHotkeyId)
            return false;
        LiveTelemetryMiniMonitorForm.ToggleVisible();
        return true;
    }

    private void OnClipboardUpdated()
    {
        if (!_disposed)
            _clipboardHistory?.OnClipboardUpdate();
    }

    private sealed class MessageWindow : NativeWindow
    {
        private const int WmQueryEndSession = 0x0011;
        private const int WmEndSession = 0x0016;
        private const int WmMenuSelect = 0x011F;
        private const int WmClipboardUpdate = 0x031D;
        private readonly Action<string?> _onTooltip;
        private readonly Action _onDisplayResume;
        private readonly Action<bool> _onLidStateChanged;
        private readonly Action _onPowerStatusChanged;
        private readonly Action<string> _onDeviceChange;
        private readonly Action _onClipboardUpdate;
        private readonly Action _onTaskbarCreated;
        private readonly Action _onActivateInstance;
        private readonly Action _onExitForElevation;
        private readonly Action _onLaunchCircleSearch;
        private readonly Func<int, bool> _onExtraHotkey;
        private readonly Action? _onDisplayOff;

        internal MessageWindow(Action<string?> onTooltip,
            Action onDisplayResume, Action<bool> onLidStateChanged, Action onPowerStatusChanged, Action<string> onDeviceChange, Action onClipboardUpdate,
            Action onTaskbarCreated, Action onActivateInstance, Action onExitForElevation, Action onLaunchCircleSearch,
            Func<int, bool> onExtraHotkey, Action? onDisplayOff = null)
        {
            _onTooltip = onTooltip;
            _onDisplayResume = onDisplayResume;
            _onLidStateChanged = onLidStateChanged;
            _onPowerStatusChanged = onPowerStatusChanged;
            _onDeviceChange = onDeviceChange;
            _onClipboardUpdate = onClipboardUpdate;
            _onTaskbarCreated = onTaskbarCreated;
            _onActivateInstance = onActivateInstance;
            _onExitForElevation = onExitForElevation;
            _onLaunchCircleSearch = onLaunchCircleSearch;
            _onExtraHotkey = onExtraHotkey;
            _onDisplayOff = onDisplayOff;
            CreateHandle(new CreateParams());
            NativeMethods.AllowWindowMessage(Handle, NativeMethods.WmTaskbarCreated);
            NativeMethods.AllowWindowMessage(Handle, NativeMethods.WmActivateRunningInstance);
            NativeMethods.AllowWindowMessage(Handle, NativeMethods.WmExitForElevation);
            NativeMethods.AllowWindowMessage(Handle, NativeMethods.WmLaunchCircleSearch);
        }

        protected override void WndProc(ref Message message)
        {
            uint msg = (uint)message.Msg;
            if (message.Msg is WmQueryEndSession or WmEndSession)
            {
                SafeModeService.MarkCleanShutdown();
                base.WndProc(ref message);
                return;
            }
            if (NativeMethods.WmTaskbarCreated != 0 && msg == NativeMethods.WmTaskbarCreated)
            {
                _onTaskbarCreated();
                base.WndProc(ref message);
                return;
            }
            if (NativeMethods.WmActivateRunningInstance != 0 && msg == NativeMethods.WmActivateRunningInstance)
            {
                _onActivateInstance();
                return;
            }
            if (NativeMethods.WmExitForElevation != 0 && msg == NativeMethods.WmExitForElevation)
            {
                _onExitForElevation();
                return;
            }
            if (NativeMethods.WmLaunchCircleSearch != 0 && msg == NativeMethods.WmLaunchCircleSearch)
            {
                _onLaunchCircleSearch();
                return;
            }
            if (message.Msg == NativeMethods.WmPowerBroadcast)
            {
                int powerEvent = message.WParam.ToInt32();
                if (powerEvent == NativeMethods.PbtApmPowerStatusChange)
                {
                    _onPowerStatusChanged();
                }
                else if (powerEvent == NativeMethods.PbtPowerSettingChange && message.LParam != IntPtr.Zero)
                {
                    var setting = System.Runtime.InteropServices.Marshal
                        .PtrToStructure<NativeMethods.PowerBroadcastSetting>(message.LParam);
                    if (setting.PowerSetting == NativeMethods.GuidConsoleDisplayState)
                    {
                        if (setting.Data == 1)
                            _onDisplayResume();
                        else if (setting.Data == 0)
                            _onDisplayOff?.Invoke();
                    }
                    else if (setting.PowerSetting == NativeMethods.GuidLidswitchStateChange)
                        _onLidStateChanged(setting.Data == 0);
                    else if (setting.PowerSetting == NativeMethods.GuidAcDcPowerSource)
                        _onPowerStatusChanged();
                }
                base.WndProc(ref message);
                return;
            }
            if (message.Msg == NativeMethods.WmDeviceChange && message.LParam != IntPtr.Zero)
            {
                var eventType = (int)message.WParam.ToInt64();
                if (eventType is NativeMethods.DbtDeviceArrival or NativeMethods.DbtDeviceRemoveComplete
                    && System.Runtime.InteropServices.Marshal.ReadInt32(message.LParam, 4)
                        == NativeMethods.DbtDevTypDeviceInterface)
                {
                    var devicePath = System.Runtime.InteropServices.Marshal.PtrToStringUni(
                        message.LParam + NativeMethods.DevBroadcastNameOffset);
                    if (!string.IsNullOrEmpty(devicePath))
                        _onDeviceChange(devicePath);
                }
                base.WndProc(ref message);
                return;
            }
            if (message.Msg == 0x0312)
            {
                int id = message.WParam.ToInt32();
                if (!_onExtraHotkey(id))
                    CustomHotkeyManager.HandleHotkeyMessage(id);
                return;
            }
            if (message.Msg == WmClipboardUpdate)
            {
                _onClipboardUpdate();
                return;
            }
            if (message.Msg == WmMenuSelect)
            {
                var commandId = (int)(message.WParam.ToInt64() & 0xFFFF);
                var flags = (uint)((message.WParam.ToInt64() >> 16) & 0xFFFF);
                var menuHandle = message.LParam;
                if (menuHandle == IntPtr.Zero || commandId == 0xFFFF)
                    _onTooltip(null);
                else if ((flags & NativeMethods.MfPopup) != 0)
                    _onTooltip(NativePopupMenu.GetSubMenuTooltip(menuHandle, commandId));
                else
                    _onTooltip(NativePopupMenu.GetTooltip(commandId));
            }
            base.WndProc(ref message);
        }
    }

}
