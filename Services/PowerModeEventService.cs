using System.Collections.Concurrent;
using System.Management;

namespace MagicTray;

internal sealed class PowerModeEventService : IDisposable
{
    private const uint TouchpadOnCode = 0x283;
    private const uint TouchpadOffCode = 0x2A3;
    private const uint MicMuteKeyCode = 0x287;
    private const uint CameraKeyCode = 0x288;
    private const uint WifiKeyCode = 0x289;
    private const uint WinLockOnCode = 0x28C;
    private const uint WinLockOffCode = 0x28D;
    private const uint ScreenshotKeyCode = 0x28E;
    private const uint UsbCPdErrorCode = 0x293;
    private const uint UsbCNoVideoCode = 0x294;
    private const uint WeakChargerCode = 0x296;
    private const uint PowerSwitchFailedCode = 0x2A5;
    private const uint RefreshRateKeyCode = 0x2A7;
    private const uint BacklightAutoCode = 0x2B4;
    private const uint LegacyCameraOnCode = 0x2BC;
    private const uint LegacyCameraOffCode = 0x2BD;
    private const uint LegacyRefreshRateKeyCode = 0x2C0;
    private const uint ThunderboltPdErrorCode = 0x2C2;
    private const uint MagneticCameraDetachedCode = 0x2E0;
    private const uint MagneticCameraAttachedCode = 0x2E1;

    // Клавиша переключает состояние, поэтому лишнее событие обошлось бы дорого.
    // На проверенной машине одно нажатие даёт ровно одно событие, но у другой
    // прошивки это не гарантировано. Порог подавляющий - отсчёт продлевается
    // и погашенным событием, - поэтому пачка любой длины даёт ровно одно
    // переключение, по первому событию и без задержки.
    private const int HotkeyDebounceMilliseconds = 400;
    internal const int RapidAudioCycleDebounceMilliseconds = 40;

    internal static int ResolveFnKeyDebounceMs(bool isRapidAudioCycle) =>
        isRapidAudioCycle ? RapidAudioCycleDebounceMilliseconds : HotkeyDebounceMilliseconds;

    internal static bool IsRapidAudioCycleFnKey(string keyTag) =>
        GpuController.GetFnKeyAction(keyTag) == GpuController.FnCustomActionSentinel
        && GpuController.GetFnKeyCustomActionId(keyTag) is "audio_output_cycle" or "audio_input_cycle";

    internal static event Action<uint>? RawWmiCodeObserved;
    private static readonly ConcurrentDictionary<uint, byte> ObservedUnhandledWmiCodes = new();

    internal static bool RecordUnhandledWmiCodeOnce(uint code)
    {
        if (!ObservedUnhandledWmiCodes.TryAdd(code, 0))
            return false;
        AppLog.Info($"Unhandled HONOR WMI event: 0x{code:X}");
        return true;
    }

    internal static IReadOnlyList<uint> GetObservedUnhandledWmiCodes()
        => ObservedUnhandledWmiCodes.Keys.OrderBy(static c => c).ToArray();

    internal static void ClearObservedUnhandledWmiCodesForTest()
        => ObservedUnhandledWmiCodes.Clear();

    internal static bool IsWeakChargerFirmwareAlertCode(uint code)
        => code is WeakChargerCode or UsbCPdErrorCode or ThunderboltPdErrorCode;

    private readonly Action<bool> _onModeChanged;
    private readonly Action<KeyboardBacklightLevel> _onBacklightChanged;
    private readonly Action _onMicMuteKey;
    private readonly Action _onCameraKey;
    private readonly Action? _onWifiKey;
    private readonly Action<string>? _onFirmwareAlert;
    private readonly Action<string, ToastIconKind>? _onFirmwareHudAlert;
    private readonly Action<bool>? _onTouchpadKey;
    private readonly Action? _onRefreshRateKey;
    private readonly Action? _onBacklightAutoKey;
    private readonly Func<bool>? _shouldIgnoreBacklightEvent;
    private readonly Func<bool>? _shouldYieldFirmwareHotkeys;
    private readonly Func<bool>? _shouldYieldStandaloneOsdEvents;
    private readonly Action? _onStandaloneOsdCameraSync;
    private readonly Action? _onPowerSwitchRejected;
    private ManagementEventWatcher? _watcher;
    private sealed class OwnedCts(CancellationTokenSource cts)
    {
        internal readonly CancellationTokenSource Source = cts;
        private int _refCount = 1;

        internal bool TryAcquire(out CancellationToken token)
        {
            while (true)
            {
                int current = Volatile.Read(ref _refCount);
                if (current <= 0)
                {
                    token = CancellationToken.None;
                    return false;
                }
                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    try
                    {
                        token = Source.Token;
                        return true;
                    }
                    catch (ObjectDisposedException)
                    {
                        Release();
                        token = CancellationToken.None;
                        return false;
                    }
                }
            }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                try { Source.Dispose(); } catch { }
            }
        }
    }

    private readonly Lock _watcherLock = new();
    private OwnedCts? _disposeCts;
    private volatile bool _disposed;
    private volatile bool _stoppingIntentionally;
    private int _reconnectInFlight;
    private int _consecutiveReconnectFailures;

    internal static readonly int[] ReconnectBackoffMilliseconds = [2000, 5000, 10000, 10000, 10000];
    internal const int MaxConsecutiveReconnectAttempts = 5;

    internal static int? GetReconnectDelayMs(int failedAttemptCount)
    {
        if (failedAttemptCount < 0 || failedAttemptCount >= MaxConsecutiveReconnectAttempts)
            return null;
        return ReconnectBackoffMilliseconds[Math.Min(failedAttemptCount, ReconnectBackoffMilliseconds.Length - 1)];
    }

    internal static async Task<bool> RunReconnectLoopAsync(
        Func<bool> tryStartWatcher,
        Func<bool> isActiveConsoleSession,
        Func<int, CancellationToken, Task> delayAsync,
        CancellationToken ct,
        Action<string>? logStateTransition = null)
    {
        logStateTransition?.Invoke("OemWMIEvent watcher stopped unexpectedly; attempting reconnect");
        for (int attempt = 0; GetReconnectDelayMs(attempt) is { } delayMs && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await delayAsync(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            if (ct.IsCancellationRequested)
                return false;

            if (!isActiveConsoleSession())
                continue;

            if (tryStartWatcher())
            {
                logStateTransition?.Invoke("OemWMIEvent watcher recovered after reconnect");
                return true;
            }
        }

        if (!ct.IsCancellationRequested)
            logStateTransition?.Invoke($"OemWMIEvent watcher reconnect failed after {MaxConsecutiveReconnectAttempts} attempts");
        return false;
    }
    private long _lastEventTime;
    // Отрицательные значения, чтобы вскоре после загрузки системы, когда
    // TickCount64 ещё мал, первое нажатие не попадало под собственный порог.
    private long _lastMicMuteKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastCameraKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastWifiKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastScreenshotKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastF10KeyTime = -HotkeyDebounceMilliseconds;
    private long _lastF11KeyTime = -HotkeyDebounceMilliseconds;
    private readonly ConcurrentDictionary<uint, long> _lastAlertTimeByCode = new();
    private long _lastRefreshKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastTouchpadKeyTime = -HotkeyDebounceMilliseconds;
    private uint _lastTouchpadCode;
    private volatile bool _currentState = HardwareSettings.PerformanceModeActive;
    private int _lastObservedBiosRawMode = -1;
    private readonly Func<int?> _readBiosRawMode;
    private readonly Func<bool> _canEnablePerformance;
    private readonly Action? _onBiosModeSyncNeeded;
    private readonly Func<uint, bool>? _shouldAllowFirmwareAlert;

    internal PowerModeEventService(
        Action<bool> onModeChanged,
        Action<KeyboardBacklightLevel> onBacklightChanged,
        Action onMicMuteKey,
        Action onCameraKey,
        Action? onScreenshotKey,
        Func<bool>? shouldIgnoreBacklightEvent = null,
        Action? onWifiKey = null,
        Action<string>? onFirmwareAlert = null,
        Func<bool>? shouldYieldFirmwareHotkeys = null,
        Action? onPowerSwitchRejected = null,
        Func<bool>? shouldYieldStandaloneOsdEvents = null,
        Action? onStandaloneOsdCameraSync = null,
        Action<bool>? onTouchpadKey = null,
        Action? onRefreshRateKey = null,
        Action? onBacklightAutoKey = null,
        Action<string, ToastIconKind>? onFirmwareHudAlert = null,
        Func<int?>? readBiosRawMode = null,
        Func<bool>? canEnablePerformance = null,
        Action? onBiosModeSyncNeeded = null,
        Func<uint, bool>? shouldAllowFirmwareAlert = null)
    {
        _onModeChanged = onModeChanged;
        _onBacklightChanged = onBacklightChanged;
        _onMicMuteKey = onMicMuteKey;
        _onCameraKey = onCameraKey;
        _ = onScreenshotKey;
        _shouldIgnoreBacklightEvent = shouldIgnoreBacklightEvent;
        _onWifiKey = onWifiKey;
        _onFirmwareAlert = onFirmwareAlert;
        _shouldYieldFirmwareHotkeys = shouldYieldFirmwareHotkeys;
        _onPowerSwitchRejected = onPowerSwitchRejected;
        _shouldYieldStandaloneOsdEvents = shouldYieldStandaloneOsdEvents;
        _onStandaloneOsdCameraSync = onStandaloneOsdCameraSync;
        _onTouchpadKey = onTouchpadKey;
        _onRefreshRateKey = onRefreshRateKey;
        _onBacklightAutoKey = onBacklightAutoKey;
        _onFirmwareHudAlert = onFirmwareHudAlert;
        _readBiosRawMode = readBiosRawMode ?? BiosPowerModeController.TryReadRawMode;
        _canEnablePerformance = canEnablePerformance ?? (() => PerformanceModePolicy.CanEnable(out _));
        _onBiosModeSyncNeeded = onBiosModeSyncNeeded;
        _shouldAllowFirmwareAlert = shouldAllowFirmwareAlert;
    }

    internal enum FnP0x2A6Action
    {
        ConfirmedMode = 0,
        Rejected = 1,
        FallbackToggle = 2,
        SyncRequired = 3
    }

    internal static FnP0x2A6Action ResolveFnP0x2A6Decision(
        int? previousRawMode,
        int? actualRawMode,
        bool canEnablePerformance,
        bool isFiveMode,
        out bool resolvedPerfState)
    {
        if (actualRawMode is { } actual)
        {
            if (previousRawMode is { } prev && prev == actual && !canEnablePerformance)
            {
                resolvedPerfState = false;
                return FnP0x2A6Action.Rejected;
            }
            if (previousRawMode is { } prevSame && prevSame == actual && actual == 0)
            {
                resolvedPerfState = false;
                return FnP0x2A6Action.Rejected;
            }
            var mode = BiosPowerModeController.FromRawCode(actual, isFiveMode);
            resolvedPerfState = mode != HonorBiosPowerMode.Smart;
            return FnP0x2A6Action.ConfirmedMode;
        }

        if (!canEnablePerformance)
        {
            resolvedPerfState = false;
            return FnP0x2A6Action.Rejected;
        }

        resolvedPerfState = false;
        return FnP0x2A6Action.SyncRequired;
    }

    internal static bool TryResolveTouchpadEvent(uint code, out bool enabled)
    {
        switch (code)
        {
            case TouchpadOnCode:
                enabled = true;
                return true;
            case TouchpadOffCode:
                enabled = false;
                return true;
            default:
                enabled = false;
                return false;
        }
    }

    internal static ToastIconKind ResolveFirmwareAlertIcon(uint code) => code switch
    {
        WinLockOnCode => ToastIconKind.WinLockOn,
        WinLockOffCode => ToastIconKind.WinLockOff,
        LegacyCameraOnCode or MagneticCameraAttachedCode => ToastIconKind.CameraOn,
        LegacyCameraOffCode or MagneticCameraDetachedCode => ToastIconKind.CameraOff,
        PowerSwitchFailedCode => ToastIconKind.PowerWarning,
        WeakChargerCode or UsbCNoVideoCode or UsbCPdErrorCode or ThunderboltPdErrorCode => ToastIconKind.Warning,
        _ => ToastIconKind.None
    };

    private void NotifyFirmwareAlert(uint code, string message)
    {
        if (_onFirmwareHudAlert is not null)
            _onFirmwareHudAlert(message, ResolveFirmwareAlertIcon(code));
        else
            _onFirmwareAlert?.Invoke(message);
    }

    internal static string? DescribeFirmwareAlert(uint code) => code switch
    {
        WinLockOnCode => L.T("Клавиша Win заблокирована.", "Win key locked.", "Win 键已锁定。"),
        WinLockOffCode => L.T("Клавиша Win разблокирована.", "Win key unlocked.", "Win 键已解锁。"),
        WeakChargerCode => L.T(
            "Подключён слабый или нестандартный блок питания — зарядка медленнее, режимы «Производительный» и HUNTER могут быть недоступны.",
            "Low-power or non-standard charger detected — charging is slower and Performance / HUNTER modes may be unavailable.",
            "检测到低功率或非标充电器，充电变慢，高性能与 HUNTER 模式可能不可用。"),
        PowerSwitchFailedCode => L.T(
            "Не удалось переключить режим мощности: подключите штатный блок питания (от 90 Вт) и убедитесь, что заряд > 20%.",
            "Power mode switch rejected: plug in the standard charger (90 W+) and ensure battery > 20%.",
            "无法切换性能模式：请连接原装高功率充电器并确保电量大于 20%。"),
        UsbCNoVideoCode => L.T(
            "Этот порт USB-C не поддерживает вывод видео на внешний монитор.",
            "This USB-C port does not support video output.",
            "此 USB-C 接口不支持视频输出。"),
        UsbCPdErrorCode or ThunderboltPdErrorCode => L.T(
            "Предупреждение порта USB-C Power Delivery: проверьте кабель или адаптер питания.",
            "USB-C Power Delivery port warning: check the cable or charger.",
            "USB-C 供电接口警告：请检查数据线或充电器。"),
        LegacyCameraOnCode => L.T("Камера включена.", "Camera enabled.", "摄像头已开启。"),
        LegacyCameraOffCode => L.T("Камера выключена.", "Camera disabled.", "摄像头已关闭。"),
        MagneticCameraDetachedCode => L.T("Магнитная камера отсоединена.", "Magnetic camera detached.", "磁吸摄像头已取下。"),
        MagneticCameraAttachedCode => L.T("Магнитная камера подключена.", "Magnetic camera attached.", "磁吸摄像头已连接。"),
        _ => null
    };

    internal void Start()
    {
        lock (_watcherLock)
        {
            _disposed = false;
            _stoppingIntentionally = false;
            _disposeCts ??= new OwnedCts(new CancellationTokenSource());
            StartWatcherLocked();
        }
    }

    private void StartWatcherLocked()
    {
        var scope = new ManagementScope(@"\\.\root\wmi");
        scope.Options.Timeout = TimeSpan.FromSeconds(10);
        scope.Connect();
        _watcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM OemWMIEvent"));
        _watcher.EventArrived += OnEventArrived;
        _watcher.Stopped += OnWatcherStopped;
        _watcher.Start();
        Interlocked.Exchange(ref _consecutiveReconnectFailures, 0);
    }

    private void DisposeWatcherLocked()
    {
        var w = _watcher;
        if (w is null)
            return;

        _watcher = null;
        w.EventArrived -= OnEventArrived;
        w.Stopped -= OnWatcherStopped;
        try
        {
            w.Stop();
        }
        catch (ManagementException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        w.Dispose();
    }

    private void OnWatcherStopped(object sender, StoppedEventArgs e)
    {
        if (_disposed || _stoppingIntentionally)
            return;
        if (Interlocked.Exchange(ref _reconnectInFlight, 1) != 0)
            return;

        OwnedCts? localCts;
        CancellationToken ct;
        lock (_watcherLock)
        {
            if (_disposed || _stoppingIntentionally || _disposeCts is null)
            {
                Interlocked.Exchange(ref _reconnectInFlight, 0);
                return;
            }
            localCts = _disposeCts;
            if (!localCts.TryAcquire(out ct))
            {
                Interlocked.Exchange(ref _reconnectInFlight, 0);
                return;
            }
        }

        _ = Task.Run(async () =>
        {
            try
            {
                lock (_watcherLock)
                {
                    DisposeWatcherLocked();
                }

                await RunReconnectLoopAsync(
                    TryRestartWatcher,
                    SessionContext.IsActiveConsoleSession,
                    (ms, token) => Task.Delay(ms, token),
                    ct,
                    AppLog.Info).ConfigureAwait(false);
            }
            finally
            {
                localCts.Release();
                Interlocked.Exchange(ref _reconnectInFlight, 0);
            }
        });
    }

    private bool TryRestartWatcher()
    {
        lock (_watcherLock)
        {
            if (_disposed)
                return false;

            _stoppingIntentionally = true;
            try
            {
                DisposeWatcherLocked();
            }
            finally
            {
                _stoppingIntentionally = false;
            }

            try
            {
                StartWatcherLocked();
                return true;
            }
            catch
            {
                Interlocked.Increment(ref _consecutiveReconnectFailures);
                return false;
            }
        }
    }

    public void Dispose()
    {
        OwnedCts? cts;
        lock (_watcherLock)
        {
            _disposed = true;
            _stoppingIntentionally = true;
            cts = _disposeCts;
            _disposeCts = null;
            DisposeWatcherLocked();
        }
        if (cts is not null)
        {
            try { cts.Source.Cancel(); } catch (ObjectDisposedException) { }
            cts.Release();
        }
    }

    private void OnEventArrived(object sender, EventArrivedEventArgs eventArgs)
    {
        try
        {
            Interlocked.Exchange(ref _consecutiveReconnectFailures, 0);
            _ = ProcessEfficiency.OptWmiThreadOutOfEfficiencyMode();
            ProcessEvent(eventArgs);
        }
        catch (Exception exception)
        {
            AppLog.Error("HONOR WMI event processing failed", exception);
        }
    }

    private void ProcessEvent(EventArrivedEventArgs eventArgs)
    {
        if (!SessionContext.IsActiveConsoleSession())
            return;

        var value = eventArgs.NewEvent.Properties["Force"]?.Value;
        if (value is null)
            return;

        var code = Convert.ToUInt32(value) & 0xFFFF;
        RawWmiCodeObserved?.Invoke(code);
        bool suppressWakeBacklightTrigger = code is 0x2B1 or 0x2B2 or 0x2B3 or 0x2B4 && _shouldIgnoreBacklightEvent?.Invoke() == true;
        if (IsYieldableActionEvent(code) && _shouldYieldFirmwareHotkeys?.Invoke() == true)
            return;
        if (!suppressWakeBacklightTrigger)
            ExperimentalFnTriggers.TryHandleWmiCode(code);
        // Официальный автономный драйвер HONOR OSD (osdservice / OSD_Daemon) сам переключает
        // микрофон (F7), камеру (F8), Wi-Fi (F9) и WinLock даже без PC Manager.
        // Повторное переключение со стороны MagicTray даёт двойной клик (!(!x) == x) и ломает клавиши.
        // Но для камеры (F8) дополнительно пассивно синхронизируем системный тумблер приватности Windows,
        // т.к. старый драйвер multipinmft.dll не всегда гасит MJPG/Studio Effects на свежей Windows 11.
        if (IsStandaloneOsdHandledEvent(code) && _shouldYieldStandaloneOsdEvents?.Invoke() == true)
        {
            // Для пассивной PnP-синхронизации не режем <400 мс повторы:
            // обработчик сам сворачивает пачку кликов через _cameraOsdSyncPending и никогда не пропустит быстрый двойной клик.
            if (code == CameraKeyCode)
                _onStandaloneOsdCameraSync?.Invoke();
            return;
        }

        if (code == MicMuteKeyCode)
        {
            if (Accept(ref _lastMicMuteKeyTime))
                _onMicMuteKey();
            return;
        }

        if (code == CameraKeyCode)
        {
            if (Accept(ref _lastCameraKeyTime))
                _onCameraKey();
            return;
        }

        if (code == WifiKeyCode)
        {
            if (Accept(ref _lastWifiKeyTime))
                _onWifiKey?.Invoke();
            return;
        }

        if (code == PowerSwitchFailedCode)
        {
            _currentState = false;
            _onPowerSwitchRejected?.Invoke();
            if (AcceptForCode(code) && DescribeFirmwareAlert(code) is { } rejectMessage)
                NotifyFirmwareAlert(code, rejectMessage);
            return;
        }

        if (DescribeFirmwareAlert(code) is { } alertMessage)
        {
            if (AcceptForCode(code) && (_shouldAllowFirmwareAlert?.Invoke(code) ?? true))
                NotifyFirmwareAlert(code, alertMessage);
            return;
        }

        if (code == 0x28A)
        {
            if (Accept(ref _lastF10KeyTime, ResolveFnKeyDebounceMs(IsRapidAudioCycleFnKey("F10"))))
                GpuController.ExecuteFnKeyAction("F10");
            return;
        }

        if (code == 0x28B)
        {
            if (Accept(ref _lastF11KeyTime, ResolveFnKeyDebounceMs(IsRapidAudioCycleFnKey("F11"))))
                GpuController.ExecuteFnKeyAction("F11");
            return;
        }

        if (code == ScreenshotKeyCode)
        {
            if (Accept(ref _lastScreenshotKeyTime, ResolveFnKeyDebounceMs(IsRapidAudioCycleFnKey("F12"))))
                GpuController.ExecuteFnKeyAction("F12");
            return;
        }

        if (code is 0x2B1 or 0x2B2 or 0x2B3)
        {
            // Right after wake the firmware re-initializes the backlight and emits
            // a spurious level event; ignoring it prevents a false manual override.
            if (_shouldIgnoreBacklightEvent?.Invoke() == true)
                return;

            var level = code switch
            {
                0x2B1 => KeyboardBacklightLevel.Off,
                0x2B2 => KeyboardBacklightLevel.Low,
                _ => KeyboardBacklightLevel.High
            };
            HardwareSettings.KeyboardBacklight = level;
            _onBacklightChanged(level);
            return;
        }

        if (TryResolveTouchpadEvent(code, out bool touchpadEnabled)
            && !PcManagerCompatService.ShouldYieldFirmwareHotkeys()
            && !PcManagerCompatService.IsBackgroundOsdRunning())
        {
            long nowTp = Environment.TickCount64;
            bool duplicate = _lastTouchpadCode == code && nowTp - Interlocked.Read(ref _lastTouchpadKeyTime) < 250;
            _lastTouchpadCode = code;
            Interlocked.Exchange(ref _lastTouchpadKeyTime, nowTp);
            if (!duplicate)
            {
                if (_onTouchpadKey is not null)
                {
                    _onTouchpadKey(touchpadEnabled);
                }
                else
                {
                    string fallbackMsg = touchpadEnabled
                        ? L.T("Тачпад включён", "Touchpad enabled", "触控板已开启")
                        : L.T("Тачпад выключен", "Touchpad disabled", "触控板已关闭");
                    if (_onFirmwareHudAlert is not null)
                        _onFirmwareHudAlert(fallbackMsg, touchpadEnabled ? ToastIconKind.TouchpadOn : ToastIconKind.TouchpadOff);
                    else
                        _onFirmwareAlert?.Invoke(fallbackMsg);
                }
            }
            return;
        }

        if (code == BacklightAutoCode)
        {
            if (_shouldIgnoreBacklightEvent?.Invoke() == true)
                return;

            if (!PcManagerCompatService.IsBackgroundOsdRunning())
            {
                if (_onBacklightAutoKey is not null)
                {
                    _onBacklightAutoKey();
                }
                else
                {
                    string autoMsg = L.T("Подсветка клавиатуры: Авторежим BIOS", "Keyboard backlight: BIOS Auto", "键盘背光：BIOS 自动");
                    if (_onFirmwareHudAlert is not null)
                        _onFirmwareHudAlert(autoMsg, ToastIconKind.BacklightAuto);
                    else if (HardwareSettings.ExperimentalLegacyBacklightWmi && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.LegacyBacklightWmi))
                        _onFirmwareAlert?.Invoke(autoMsg);
                }
            }
            return;
        }

        if (code is RefreshRateKeyCode or LegacyRefreshRateKeyCode)
        {
            if (!PcManagerCompatService.ShouldYieldFirmwareHotkeys()
                && !PcManagerCompatService.IsBackgroundOsdRunning()
                && Accept(ref _lastRefreshKeyTime))
            {
                if (_onRefreshRateKey is not null)
                {
                    _onRefreshRateKey();
                }
                else if (HardwareSettings.ExperimentalLegacyBacklightWmi && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.LegacyBacklightWmi))
                {
                    string rrMsg = L.T("Переключение частоты экрана (Fn + R)", "Display refresh rate toggle (Fn + R)", "屏幕刷新率切换 (Fn + R)");
                    if (_onFirmwareHudAlert is not null)
                        _onFirmwareHudAlert(rrMsg, ToastIconKind.RefreshRate);
                    else
                        _onFirmwareAlert?.Invoke(rrMsg);
                }
            }
            return;
        }

        if (code == 0x2A8)
        {
            if (BiosPowerModeController.IsFnPEventSuppressed())
                return;
            // HUNTER на игровых моделях (issue #7). Событие сообщает итоговый
            // режим, а не нажатие, поэтому повтор безвреден и порог не нужен.
            _currentState = false;
            bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
            byte rawHunter = BiosPowerModeController.ToRawCode(isFiveMode ? HonorBiosPowerMode.UltimateHunter : HonorBiosPowerMode.Hunter, isFiveMode);
            Volatile.Write(ref _lastObservedBiosRawMode, rawHunter);
            BiosPowerModeController.SyncStateFromRawCode(rawHunter, isFiveMode);
            _onModeChanged(false);
            return;
        }

        if (code is not (0x2A0 or 0x2A1 or 0x2A6))
        {
            RecordUnhandledWmiCodeOnce(code);
            return;
        }

        if (BiosPowerModeController.IsFnPEventSuppressed())
            return;

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastEventTime) < 500)
            return;

        Interlocked.Exchange(ref _lastEventTime, now);
        bool fiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);

        if (code == 0x2A6)
        {
            int? prevRaw = Volatile.Read(ref _lastObservedBiosRawMode) is >= 0 and var p
                ? p
                : HardwareSettings.ActiveBiosPowerModeCode;
            int? actualRaw = _readBiosRawMode();
            var decision = ResolveFnP0x2A6Decision(prevRaw, actualRaw, _canEnablePerformance(), fiveMode, out bool perfState);
            if (decision == FnP0x2A6Action.Rejected)
            {
                _currentState = false;
                _onPowerSwitchRejected?.Invoke();
                if (AcceptForCode(PowerSwitchFailedCode) && DescribeFirmwareAlert(PowerSwitchFailedCode) is { } rejectMsg)
                    NotifyFirmwareAlert(PowerSwitchFailedCode, rejectMsg);
                return;
            }
            if (decision == FnP0x2A6Action.ConfirmedMode && actualRaw is { } confirmedRaw)
            {
                _currentState = perfState;
                Volatile.Write(ref _lastObservedBiosRawMode, confirmedRaw);
                BiosPowerModeController.SyncStateFromRawCode(confirmedRaw, fiveMode);
                _onModeChanged(_currentState);
                return;
            }
            if (decision == FnP0x2A6Action.SyncRequired)
            {
                _onBiosModeSyncNeeded?.Invoke();
                return;
            }
            _currentState = !_currentState;
        }
        else
        {
            _currentState = code == 0x2A1;
        }

        byte targetRaw = _currentState ? BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Performance, fiveMode) : (byte)0;
        Volatile.Write(ref _lastObservedBiosRawMode, targetRaw);
        BiosPowerModeController.SyncStateFromRawCode(targetRaw, fiveMode);
        _onModeChanged(_currentState);
    }

    internal static bool IsStandaloneOsdHandledEvent(uint code)
        => code is MicMuteKeyCode or CameraKeyCode or WifiKeyCode
            or WinLockOnCode or WinLockOffCode
            or LegacyCameraOnCode or LegacyCameraOffCode;

    private static bool IsYieldableActionEvent(uint code)
        => code is MicMuteKeyCode or CameraKeyCode or WifiKeyCode or 0x28A or 0x28B or ScreenshotKeyCode
            || DescribeFirmwareAlert(code) is not null;

    /// <summary>
    /// Пропускает первое событие пачки и гасит остальные. Отсчёт сдвигается
    /// и погашенным событием: пока прошивка повторяет нажатие, порог не истекает.
    /// </summary>
    private bool AcceptForCode(uint code)
    {
        var now = Environment.TickCount64;
        long previous = -HotkeyDebounceMilliseconds;
        _lastAlertTimeByCode.AddOrUpdate(
            code,
            now,
            (_, old) =>
            {
                previous = old;
                return now;
            });
        return now - previous >= HotkeyDebounceMilliseconds;
    }

    internal static bool AcceptPerCodeForTest(ConcurrentDictionary<uint, long> map, uint code, long nowTick, int debounceMs = HotkeyDebounceMilliseconds)
    {
        long previous = -debounceMs;
        map.AddOrUpdate(
            code,
            nowTick,
            (_, old) =>
            {
                previous = old;
                return nowTick;
            });
        return nowTick - previous >= debounceMs;
    }

    internal static bool AcceptWithDebounceForTest(ref long lastTime, long nowTick, int debounceMs)
    {
        var previous = Interlocked.Exchange(ref lastTime, nowTick);
        return nowTick - previous >= debounceMs;
    }

    private static bool Accept(ref long lastTime, int debounceMs = HotkeyDebounceMilliseconds)
    {
        var now = Environment.TickCount64;
        var previous = Interlocked.Exchange(ref lastTime, now);
        return now - previous >= debounceMs;
    }
}
