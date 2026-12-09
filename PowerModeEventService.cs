using System.Management;

namespace MagicTray;

internal sealed class PowerModeEventService : IDisposable
{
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
    private const uint LegacyCameraOnCode = 0x2BC;
    private const uint LegacyCameraOffCode = 0x2BD;
    private const uint ThunderboltPdErrorCode = 0x2C2;
    private const uint MagneticCameraDetachedCode = 0x2E0;
    private const uint MagneticCameraAttachedCode = 0x2E1;

    // Клавиша переключает состояние, поэтому лишнее событие обошлось бы дорого.
    // На проверенной машине одно нажатие даёт ровно одно событие, но у другой
    // прошивки это не гарантировано. Порог подавляющий - отсчёт продлевается
    // и погашенным событием, - поэтому пачка любой длины даёт ровно одно
    // переключение, по первому событию и без задержки.
    private const int HotkeyDebounceMilliseconds = 400;

    internal static event Action<uint>? RawWmiCodeObserved;

    private readonly Action<bool> _onModeChanged;
    private readonly Action<KeyboardBacklightLevel> _onBacklightChanged;
    private readonly Action _onMicMuteKey;
    private readonly Action _onCameraKey;
    private readonly Action? _onWifiKey;
    private readonly Action<string>? _onFirmwareAlert;
    private readonly Func<bool>? _shouldIgnoreBacklightEvent;
    private readonly Func<bool>? _shouldYieldFirmwareHotkeys;
    private readonly Func<bool>? _shouldYieldStandaloneOsdEvents;
    private readonly Action? _onStandaloneOsdCameraSync;
    private readonly Action? _onPowerSwitchRejected;
    private ManagementEventWatcher? _watcher;
    private long _lastEventTime;
    // Отрицательные значения, чтобы вскоре после загрузки системы, когда
    // TickCount64 ещё мал, первое нажатие не попадало под собственный порог.
    private long _lastMicMuteKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastCameraKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastWifiKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastScreenshotKeyTime = -HotkeyDebounceMilliseconds;
    private long _lastF10KeyTime = -HotkeyDebounceMilliseconds;
    private long _lastF11KeyTime = -HotkeyDebounceMilliseconds;
    private long _lastAlertTime = -HotkeyDebounceMilliseconds;
    private volatile bool _currentState = HardwareSettings.PerformanceModeActive;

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
        Action? onStandaloneOsdCameraSync = null)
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
    }

    internal static string? DescribeFirmwareAlert(uint code) => code switch
    {
        WinLockOnCode => L.T("Клавиша Win заблокирована.", "Win key locked.", "Win 键已锁定。"),
        WinLockOffCode => L.T("Клавиша Win разблокирована.", "Win key unlocked.", "Win 键已解锁。"),
        WeakChargerCode => L.T(
            "Подключён слабый или нестандартный блок питания — зарядка может идти медленнее.",
            "Low-power or non-standard charger detected — charging may be slower.",
            "检测到低功率或非标充电器，充电速度可能较慢。"),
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
        var scope = new ManagementScope(@"\\.\root\wmi");
        scope.Connect();
        _watcher = new ManagementEventWatcher(scope, new WqlEventQuery("SELECT * FROM OemWMIEvent"));
        _watcher.EventArrived += OnEventArrived;
        _watcher.Start();
    }

    public void Dispose()
    {
        if (_watcher is null)
            return;

        _watcher.EventArrived -= OnEventArrived;
        try
        {
            _watcher.Stop();
        }
        catch (ManagementException)
        {
        }
        _watcher.Dispose();
        _watcher = null;
    }

    private void OnEventArrived(object sender, EventArrivedEventArgs eventArgs)
    {
        try
        {
            if (HardwareSettings.WmiWorkerEcoQoSOptOut && !SafeModeService.IsSafeMode)
                _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
            ProcessEvent(eventArgs);
        }
        catch (Exception exception)
        {
            AppLog.Error("HONOR WMI event processing failed", exception);
        }
    }

    private void ProcessEvent(EventArrivedEventArgs eventArgs)
    {
        var value = eventArgs.NewEvent.Properties["Force"]?.Value;
        if (value is null)
            return;

        var code = Convert.ToUInt32(value) & 0xFFFF;
        RawWmiCodeObserved?.Invoke(code);
        bool suppressWakeBacklightTrigger = code is 0x2B1 or 0x2B2 or 0x2B3 && _shouldIgnoreBacklightEvent?.Invoke() == true;
        if (!suppressWakeBacklightTrigger)
            ExperimentalFnTriggers.TryHandleWmiCode(code);
        if (IsYieldableActionEvent(code) && _shouldYieldFirmwareHotkeys?.Invoke() == true)
            return;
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
            if (Accept(ref _lastAlertTime) && DescribeFirmwareAlert(code) is { } rejectMessage)
                _onFirmwareAlert?.Invoke(rejectMessage);
            return;
        }

        if (DescribeFirmwareAlert(code) is { } alertMessage)
        {
            if (Accept(ref _lastAlertTime))
                _onFirmwareAlert?.Invoke(alertMessage);
            return;
        }

        if (code == 0x28A)
        {
            if (Accept(ref _lastF10KeyTime))
                GpuController.ExecuteFnKeyAction("F10");
            return;
        }

        if (code == 0x28B)
        {
            if (Accept(ref _lastF11KeyTime))
                GpuController.ExecuteFnKeyAction("F11");
            return;
        }

        if (code == ScreenshotKeyCode)
        {
            if (Accept(ref _lastScreenshotKeyTime))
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

        if (HardwareSettings.ExperimentalLegacyBacklightWmi && !SafeModeService.IsSafeMode)
        {
            if (code == 0x2B4)
            {
                if (!PcManagerCompatService.IsBackgroundOsdRunning())
                    _onFirmwareAlert?.Invoke(L.T("Подсветка клавиатуры: Авторежим BIOS", "Keyboard backlight: BIOS Auto", "键盘背光：BIOS 自动"));
                return;
            }
            if (code is 0x283 or 0x2A3 && !PcManagerCompatService.IsBackgroundOsdRunning())
            {
                _onFirmwareAlert?.Invoke(L.T("Тачпад переключён (клавиша ноутбука)", "Touchpad toggled (laptop hotkey)", "触控板已切换（快捷键）"));
                return;
            }
            if (code == 0x2C0 && !PcManagerCompatService.IsBackgroundOsdRunning())
            {
                _onFirmwareAlert?.Invoke(L.T("Переключение частоты экрана (Fn + R)", "Display refresh rate toggle (Fn + R)", "屏幕刷新率切换 (Fn + R)"));
                return;
            }
        }

        if (code == 0x2A8)
        {
            // HUNTER на игровых моделях (issue #7). Событие сообщает итоговый
            // режим, а не нажатие, поэтому повтор безвреден и порог не нужен.
            _currentState = false;
            HardwareSettings.HunterModeActive = true;
            HardwareSettings.PerformanceModeActive = false;
            _onModeChanged(false);
            return;
        }

        if (code is not (0x2A0 or 0x2A1 or 0x2A6))
            return;

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastEventTime) < 500)
            return;

        Interlocked.Exchange(ref _lastEventTime, now);
        _currentState = code switch
        {
            0x2A0 => false,
            0x2A1 => true,
            _ => !_currentState
        };
        HardwareSettings.HunterModeActive = false;
        HardwareSettings.PerformanceModeActive = _currentState;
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
    private static bool Accept(ref long lastTime)
    {
        var now = Environment.TickCount64;
        var previous = Interlocked.Exchange(ref lastTime, now);
        return now - previous >= HotkeyDebounceMilliseconds;
    }
}
