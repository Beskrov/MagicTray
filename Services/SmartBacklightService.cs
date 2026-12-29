using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Умная подсветка клавиатуры (Этап 2.3):
/// - пробуждение от мыши/тачпада (с порогом 25 px от случайных касаний) без глобальных хуков;
/// - программный таймер простоя поверх аппаратного лимита EC;
/// - автовыключение при блокировке экрана (Win + L) и на низком заряде (&lt;20%);
/// - уважение ручного переключения Fn + Space;
/// - гистерезис для датчика освещённости (ALS: вкл &lt;20 лк, выкл &gt;45 лк).
/// </summary>
internal sealed class SmartBacklightService : IDisposable
{
    private const int MouseMoveThresholdPx = 25;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    private const int WtsCurrentSession = -1;
    private const int WtsSessionInfoExClass = 25;
    private const int WtsSessionStateLocked = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct WtsInfoExLevel1Prefix
    {
        public uint SessionId;
        public int SessionState;
        public int SessionFlags;
        public long AlignmentAnchor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WtsInfoExPrefix
    {
        public uint Level;
        public WtsInfoExLevel1Prefix Level1;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr hServer,
        int sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pointer);

    internal static bool IsCurrentSessionLocked()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, WtsCurrentSession, WtsSessionInfoExClass, out buffer, out uint bytes)
                || buffer == IntPtr.Zero
                || bytes < Marshal.SizeOf<WtsInfoExPrefix>())
                return false;

            var info = Marshal.PtrToStructure<WtsInfoExPrefix>(buffer);
            return info.Level == 1 && info.Level1.SessionFlags == WtsSessionStateLocked;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                try { WTSFreeMemory(buffer); } catch { }
            }
        }
    }

    private readonly System.Windows.Forms.Timer _timer;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly Lock _pendingApplyLock = new();
    private KeyboardBacklightLevel? _pendingTargetLevel;
    private KeyboardBacklightLevel? _activeTargetLevel;
    private bool _applyWorkerRunning;
    private volatile bool _lastApplyFailureLogged;
    private readonly Action<int>? _suppressFirmwareBacklightFeedback;
    private readonly Func<bool>? _onConstraintClearedForSchedule;
    private Point _lastMousePos;
    private long _lastActivityTick;
    private long _lastAlsCheckTick;
    private bool _turnedOffByIdle;
    private bool _turnedOffByLock;
    private volatile bool _isSessionLocked;
    private bool _wasLowBatteryBlocked;
    private bool _turnedOffByAls;
    private bool _manualOffPaused;
    private bool _loggedManualPauseBlock;
    private bool _pendingStrictAlsCheck;
    private bool _turnedOffByLid;
    private KeyboardBacklightLevel? _levelBeforeLidClose;
    private KeyboardBacklightLevel? _lastActiveLevel;
    private volatile bool _isLidClosed;
    private bool _disposed;

    internal bool IsSessionLocked => _isSessionLocked;

    internal SmartBacklightService(
        Action<int>? suppressFirmwareBacklightFeedback = null,
        Func<bool>? onConstraintClearedForSchedule = null)
    {
        _suppressFirmwareBacklightFeedback = suppressFirmwareBacklightFeedback;
        _onConstraintClearedForSchedule = onConstraintClearedForSchedule;
        if (HardwareSettings.KeyboardBacklight is { } cur and not KeyboardBacklightLevel.Off)
            _lastActiveLevel = cur;
        _isSessionLocked = IsCurrentSessionLocked();
        if (_isSessionLocked && HardwareSettings.SmartBacklightOffOnLock)
            _turnedOffByLock = true;
        _lastMousePos = Control.MousePosition;
        _lastActivityTick = Environment.TickCount64;
        _timer = new System.Windows.Forms.Timer { Interval = 1_000 };
        _timer.Tick += OnTick;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        AmbientLightSensor.ReadingUpdated += OnAlsReadingUpdated;
        SyncTimerState();
    }

    /// <summary>Пороги гистерезиса ALS (вкл в темноте / выкл на ярком свету).</summary>
    internal static (float TurnOnBelowLux, float TurnOffAboveLux) GetAlsHysteresisThresholds(int darkThresholdLux)
    {
        int clamped = Math.Clamp(darkThresholdLux, 5, 200);
        if (clamped < 10)
            return (clamped, Math.Max(clamped + 7, (int)Math.Round(clamped * 2.4)));
        return (clamped, Math.Max(clamped + 20, (int)Math.Round(clamped * 2.2)));
    }

    /// <summary>Гистерезис датчика освещённости (ALS): исключает моргание на границе яркости.</summary>
    internal static bool EvaluateAmbientLight(
        float lux,
        bool currentlyOn,
        float turnOnBelowLux = 20f,
        float turnOffAboveLux = 45f,
        bool forceStrictThreshold = false)
    {
        if (lux <= turnOnBelowLux) return true;
        if (forceStrictThreshold || lux > turnOffAboveLux) return false;
        return currentlyOn;
    }

    internal static bool IsSignificantMouseMove(Point previous, Point current, int thresholdPx = MouseMoveThresholdPx)
    {
        long dx = current.X - previous.X;
        long dy = current.Y - previous.Y;
        return dx * dx + dy * dy >= (long)thresholdPx * thresholdPx;
    }

    internal static bool ShouldTurnOffForLowBattery(bool onAc, int batteryPercent, bool featureEnabled)
        => featureEnabled && !onAc && batteryPercent is > 0 and < 20;

    /// <summary>
    /// Если пользователь вручную выключил подсветку, переход освещённости в светлую зону (&gt; offAbove)
    /// сбрасывает ручную паузу, чтобы с наступлением темноты автоподсветка снова сработала штатно.
    /// </summary>
    internal static bool ResolveManualOffPausedAfterAlsReading(bool currentManualOffPaused, float lux, float turnOffAboveLux)
        => currentManualOffPaused && lux <= turnOffAboveLux;

    /// <summary>При открытии крышки ноутбука с активным ALS снимает прежнюю ручную паузу, чтобы в темноте загорелись клавиши.</summary>
    internal static bool ShouldClearManualOffOnLidOpen(bool alsEnabled, bool manualOffPaused)
        => alsEnabled && manualOffPaused;

    internal static bool ShouldAllowAutoWake(
        bool isLidClosed,
        bool manualOffPaused,
        bool turnedOffByLock,
        bool lowBattery,
        bool tooBright)
        => !isLidClosed && !manualOffPaused && !turnedOffByLock && !lowBattery && !tooBright;

    internal void SyncTimerState()
    {
        if (_disposed) return;
        bool mouseWake = HardwareSettings.SmartBacklightMouseWake;
        bool lowBattery = HardwareSettings.SmartBacklightOffLowBattery;
        bool als = HardwareSettings.SmartBacklightAlsEnabled;
        AmbientLightSensor.SetPersistentSubscriptionActive(als && !_isLidClosed);
        bool need = mouseWake || lowBattery || als;
        if (need)
        {
            // При одном лишь контроле <20% заряда проверяем раз в 30 сек; для ALS — раз в 5 сек; для мыши — раз в 1 сек.
            int desiredInterval = mouseWake ? 1_000 : als ? 5_000 : 30_000;
            if (_timer.Interval != desiredInterval)
                _timer.Interval = desiredInterval;
            if (!_timer.Enabled)
            {
                _lastMousePos = Control.MousePosition;
                _lastActivityTick = Environment.TickCount64;
                _lastAlsCheckTick = 0;
                _timer.Start();
            }
        }
        else if (_timer.Enabled)
        {
            _timer.Stop();
            _turnedOffByIdle = false;
            _turnedOffByAls = false;
            _loggedManualPauseBlock = false;
        }
    }

    /// <summary>Вызывается при включении ALS или изменении порога люкс в интерфейсе.</summary>
    internal void NotifyAlsSettingsChanged(bool clearManualPause = true)
    {
        if (_disposed)
            return;

        if (clearManualPause && HardwareSettings.SmartBacklightAlsEnabled)
        {
            _manualOffPaused = false;
            _turnedOffByIdle = false;
            _loggedManualPauseBlock = false;
        }

        _pendingStrictAlsCheck = HardwareSettings.SmartBacklightAlsEnabled;
        _lastAlsCheckTick = 0;
        SyncTimerState();

        if (HardwareSettings.SmartBacklightAlsEnabled && !_isLidClosed)
            EvaluateAlsAndApplyIfNeeded(Environment.TickCount64, bypassInterval: true);
    }

    internal static KeyboardBacklightLevel? ResolveStartupBrightnessLevel(
        KeyboardBacklightLevel? configuredStartupLevel,
        bool isLidClosed,
        bool scheduleEnabled)
        => (isLidClosed || scheduleEnabled) ? null : configuredStartupLevel;

    internal void ApplyStartupBrightnessIfConfigured()
    {
        if (_disposed) return;
        if (ResolveStartupBrightnessLevel(
                HardwareSettings.SmartBacklightStartupLevel,
                _isLidClosed,
                HardwareSettings.BacklightScheduleEnabled) is { } level)
        {
            _ = ApplyLevelSilentlyAsync(level);
        }
        else if (HardwareCapabilities.Current.HasHonorWmi)
        {
            _ = KeyboardBacklightMenu.SyncHardwareTimeoutSilentlyAsync();
        }
    }

    internal void OnLidStateChanged(bool isClosed)
    {
        if (_disposed)
            return;

        _isLidClosed = isClosed;
        AmbientLightSensor.SetPersistentSubscriptionActive(HardwareSettings.SmartBacklightAlsEnabled && !isClosed);

        if (isClosed)
        {
            var cur = HardwareSettings.KeyboardBacklight;
            KeyboardBacklightLevel? activeOrPending;
            lock (_pendingApplyLock)
                activeOrPending = _pendingTargetLevel ?? _activeTargetLevel;

            var effectiveActive = activeOrPending is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High
                ? activeOrPending
                : (cur is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High ? cur : (KeyboardBacklightLevel?)null);

            if (effectiveActive is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
            {
                _levelBeforeLidClose = effectiveActive;
                _turnedOffByLid = true;
            }
            if (HardwareCapabilities.Current.HasHonorWmi)
                _ = ApplyLevelSilentlyAsync(KeyboardBacklightLevel.Off);
            return;
        }

        if (_turnedOffByLid)
        {
            _turnedOffByLid = false;
            var restore = _levelBeforeLidClose ?? PreferredActiveLevel();
            _levelBeforeLidClose = null;

            var status = SystemInformation.PowerStatus;
            bool onAc = status.PowerLineStatus == PowerLineStatus.Online;
            int pct = (int)Math.Round(status.BatteryLifePercent * 100f);
            bool lowBattery = ShouldTurnOffForLowBattery(onAc, pct, HardwareSettings.SmartBacklightOffLowBattery);

            if (ShouldClearManualOffOnLidOpen(HardwareSettings.SmartBacklightAlsEnabled, _manualOffPaused))
            {
                _manualOffPaused = false;
                _loggedManualPauseBlock = false;
            }
            _lastAlsCheckTick = 0;

            bool tooBright = IsTooBrightForWake();
            if (!HardwareSettings.BacklightScheduleEnabled
                && HardwareCapabilities.Current.HasHonorWmi
                && ShouldAllowAutoWake(false, _manualOffPaused, _turnedOffByLock, lowBattery, tooBright))
            {
                _turnedOffByAls = false;
                _ = ApplyLevelSilentlyAsync(restore);
            }
            else if (tooBright && HardwareSettings.SmartBacklightAlsEnabled)
            {
                _turnedOffByAls = true;
            }
        }
        else if (HardwareSettings.SmartBacklightAlsEnabled)
        {
            AmbientLightSensor.RefreshAfterResume();
            if (ShouldClearManualOffOnLidOpen(true, _manualOffPaused))
            {
                _manualOffPaused = false;
                _loggedManualPauseBlock = false;
            }
            _lastAlsCheckTick = 0;
            if (!HardwareSettings.BacklightScheduleEnabled
                && !_turnedOffByLock
                && !_turnedOffByIdle
                && HardwareCapabilities.Current.HasHonorWmi)
            {
                EvaluateAlsAndApplyIfNeeded(Environment.TickCount64, bypassInterval: true);
            }
        }
    }

    internal void NotifyManualOverride(KeyboardBacklightLevel level)
    {
        _turnedOffByIdle = false;
        _turnedOffByAls = false;
        _pendingStrictAlsCheck = false;
        _loggedManualPauseBlock = false;
        _manualOffPaused = level == KeyboardBacklightLevel.Off;
        if (level is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
        {
            _lastActiveLevel = level;
            HardwareSettings.SmartBacklightAlsLevel = level;
        }
        _lastActivityTick = Environment.TickCount64;
    }

    private static bool IsTooBrightForWake()
    {
        if (!HardwareSettings.SmartBacklightAlsEnabled)
            return false;
        var reading = AmbientLightSensor.TryReadLux();
        if (!reading.HasReading)
            return false;
        var (_, offAbove) = GetAlsHysteresisThresholds(HardwareSettings.SmartBacklightAlsThresholdLux);
        return reading.Lux > offAbove;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_disposed)
            return;

        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
            if (HardwareSettings.SmartBacklightOffOnLock
                && HardwareSettings.KeyboardBacklight is not null and not KeyboardBacklightLevel.Off)
            {
                _turnedOffByLock = true;
                _ = ApplyLevelSilentlyAsync(KeyboardBacklightLevel.Off);
            }
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            bool wasLocked = _isSessionLocked || _turnedOffByLock;
            _isSessionLocked = false;
            _turnedOffByLock = false;
            if (!wasLocked || !HardwareSettings.SmartBacklightOffOnLock)
                return;

            var ps = SystemInformation.PowerStatus;
            bool lowBat = ShouldTurnOffForLowBattery(
                ps.PowerLineStatus == PowerLineStatus.Online,
                (int)Math.Round(ps.BatteryLifePercent * 100f),
                HardwareSettings.SmartBacklightOffLowBattery);

            if (HardwareSettings.BacklightScheduleEnabled)
            {
                if (!lowBat && !_isLidClosed)
                {
                    if (_onConstraintClearedForSchedule?.Invoke() == true)
                        return;
                }
                else
                {
                    return;
                }
            }

            if (ShouldAllowAutoWake(_isLidClosed, _manualOffPaused, false, lowBattery: lowBat, IsTooBrightForWake()))
            {
                _ = ApplyLevelSilentlyAsync(PreferredActiveLevel());
            }
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || _isLidClosed) return;

        var status = SystemInformation.PowerStatus;
        bool onAc = status.PowerLineStatus == PowerLineStatus.Online;
        int pct = (int)Math.Round(status.BatteryLifePercent * 100f);

        if (ShouldTurnOffForLowBattery(onAc, pct, HardwareSettings.SmartBacklightOffLowBattery))
        {
            _wasLowBatteryBlocked = true;
            if (HardwareSettings.KeyboardBacklight is not null and not KeyboardBacklightLevel.Off)
                _ = ApplyLevelSilentlyAsync(KeyboardBacklightLevel.Off);
            return;
        }

        if (_wasLowBatteryBlocked)
        {
            _wasLowBatteryBlocked = false;
            if (HardwareSettings.BacklightScheduleEnabled)
                _ = _onConstraintClearedForSchedule?.Invoke();
        }

        long now = Environment.TickCount64;

        if (HardwareSettings.BacklightScheduleEnabled)
            return;

        if (HardwareSettings.SmartBacklightMouseWake && !_manualOffPaused)
        {
            var curMouse = Control.MousePosition;
            bool moved = IsSignificantMouseMove(_lastMousePos, curMouse);
            if (moved)
                _lastMousePos = curMouse;

            uint idleMs = GetSystemIdleMilliseconds();
            bool activeNow = moved || idleMs < 1_500;

            if (activeNow)
            {
                _lastActivityTick = now;
                if (_turnedOffByIdle)
                {
                    _turnedOffByIdle = false;
                    if (!IsTooBrightForWake())
                        _ = ApplyLevelSilentlyAsync(PreferredActiveLevel());
                }
            }
            else
            {
                int timeoutSec = HardwareSettings.SmartBacklightIdleSeconds;
                if (timeoutSec > 0 && !_turnedOffByIdle && now - _lastActivityTick >= timeoutSec * 1000L)
                {
                    if (HardwareSettings.KeyboardBacklight is not null and not KeyboardBacklightLevel.Off)
                    {
                        _turnedOffByIdle = true;
                        _ = ApplyLevelSilentlyAsync(KeyboardBacklightLevel.Off);
                    }
                }
            }
        }

        if (HardwareSettings.SmartBacklightAlsEnabled && now - _lastAlsCheckTick >= 5_000L)
            EvaluateAlsAndApplyIfNeeded(now, bypassInterval: false);
    }

    private void EvaluateAlsAndApplyIfNeeded(long now, bool bypassInterval)
    {
        if (!HardwareSettings.SmartBacklightAlsEnabled || HardwareSettings.BacklightScheduleEnabled || _disposed || _isLidClosed)
            return;
        if (!bypassInterval && _lastAlsCheckTick != 0 && now - _lastAlsCheckTick < 5_000L)
            return;

        var reading = AmbientLightSensor.TryReadLux();
        if (!reading.HasReading)
            return;

        _lastAlsCheckTick = now;
        bool strictThreshold = _pendingStrictAlsCheck;
        _pendingStrictAlsCheck = false;

        var (onBelow, offAbove) = GetAlsHysteresisThresholds(HardwareSettings.SmartBacklightAlsThresholdLux);
        if (_manualOffPaused)
        {
            bool stillPaused = ResolveManualOffPausedAfterAlsReading(true, reading.Lux, offAbove);
            if (!stillPaused)
            {
                _manualOffPaused = false;
                _loggedManualPauseBlock = false;
                AppLog.Info($"SmartBacklight ALS: bright ambient ({reading.Lux:F1} lx > {offAbove:F0} lx) cleared manual-off pause.");
            }
            else
            {
                if (!_loggedManualPauseBlock)
                {
                    _loggedManualPauseBlock = true;
                    AppLog.Info($"SmartBacklight ALS: paused after manual Off ({reading.Lux:F1} lx); will resume after bright light, lid open, or re-enabling Auto ALS.");
                }
                return;
            }
        }

        if (_turnedOffByLock || _turnedOffByIdle)
            return;

        bool currentlyOn = HardwareSettings.KeyboardBacklight is not null and not KeyboardBacklightLevel.Off;
        bool wantOn = EvaluateAmbientLight(reading.Lux, currentlyOn, onBelow, offAbove, forceStrictThreshold: strictThreshold);
        if (wantOn && !currentlyOn)
        {
            _turnedOffByAls = false;
            var target = PreferredActiveLevel();
            AppLog.Info($"SmartBacklight ALS: dark ({reading.Lux:F1} lx <= {onBelow:F0} lx) -> turning backlight on ({target})");
            _ = ApplyLevelSilentlyAsync(target);
        }
        else if (!wantOn && currentlyOn)
        {
            _turnedOffByAls = true;
            AppLog.Info(strictThreshold
                ? $"SmartBacklight ALS: above threshold on enable ({reading.Lux:F1} lx > {onBelow:F0} lx) -> turning backlight off"
                : $"SmartBacklight ALS: bright ({reading.Lux:F1} lx > {offAbove:F0} lx) -> turning backlight off");
            _ = ApplyLevelSilentlyAsync(KeyboardBacklightLevel.Off);
        }
        else if (wantOn && _turnedOffByAls)
        {
            _turnedOffByAls = false;
            var target = PreferredActiveLevel();
            AppLog.Info($"SmartBacklight ALS: dark resume ({reading.Lux:F1} lx <= {onBelow:F0} lx) -> turning backlight on ({target})");
            _ = ApplyLevelSilentlyAsync(target);
        }
    }

    internal static KeyboardBacklightLevel ResolveAlsTargetLevel(
        bool alsEnabled,
        KeyboardBacklightLevel alsLevel,
        KeyboardBacklightLevel? startupLevel,
        KeyboardBacklightLevel? lastActiveLevel,
        KeyboardBacklightLevel? currentLevel)
    {
        if (alsEnabled && alsLevel is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
            return alsLevel;
        if (startupLevel is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
            return startupLevel.Value;
        if (lastActiveLevel is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
            return lastActiveLevel.Value;
        return currentLevel is KeyboardBacklightLevel.High ? KeyboardBacklightLevel.High : KeyboardBacklightLevel.Low;
    }

    private KeyboardBacklightLevel PreferredActiveLevel()
        => ResolveAlsTargetLevel(
            HardwareSettings.SmartBacklightAlsEnabled,
            HardwareSettings.SmartBacklightAlsLevel,
            HardwareSettings.SmartBacklightStartupLevel,
            _lastActiveLevel,
            HardwareSettings.KeyboardBacklight);

    internal static KeyboardBacklightLevel ResolveEffectiveRequestedLevel(KeyboardBacklightLevel requested, bool isLidClosed)
        => isLidClosed ? KeyboardBacklightLevel.Off : requested;

    private Task ApplyLevelSilentlyAsync(KeyboardBacklightLevel level)
    {
        if (_disposed)
            return Task.CompletedTask;

        lock (_pendingApplyLock)
        {
            _pendingTargetLevel = ResolveEffectiveRequestedLevel(level, _isLidClosed);
            if (_applyWorkerRunning)
                return Task.CompletedTask;
            _applyWorkerRunning = true;
        }

        return DrainApplyQueueAsync();
    }

    private async Task DrainApplyQueueAsync()
    {
        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                KeyboardBacklightLevel next;
                lock (_pendingApplyLock)
                {
                    if (_disposed || _pendingTargetLevel is null)
                    {
                        _pendingTargetLevel = null;
                        _activeTargetLevel = null;
                        _applyWorkerRunning = false;
                        return;
                    }

                    next = ResolveEffectiveRequestedLevel(_pendingTargetLevel.Value, _isLidClosed);
                    _pendingTargetLevel = null;
                    _activeTargetLevel = next;
                }

                // Подавляем эхо WMI-событий 0x2B1..0x2B3 от прошивки на время переключения,
                // чтобы автовыключение не воспринималось как ручное Fn+Space -> Off.
                _suppressFirmwareBacklightFeedback?.Invoke(2500);
                bool applied = next == KeyboardBacklightLevel.Off
                    ? await PrivilegedHardware.TryRunBacklightTaskAsync(next, Elevation.Never).ConfigureAwait(false)
                    : await PrivilegedHardware.TryRunBacklightStateTaskSilentlyAsync(
                        next,
                        KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
                            HardwareSettings.KeyboardBacklightTimeout,
                            HardwareSettings.SmartBacklightMouseWake)).ConfigureAwait(false);

                if (applied)
                {
                    _lastApplyFailureLogged = false;
                    HardwareSettings.KeyboardBacklight = next;
                    if (next is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
                        _lastActiveLevel = next;
                    KeyboardBacklightMenu.NotifyBacklightStateChanged();

                    // Если за время выполнения команды крышку уже закрыли, гарантированно гасим подсветку.
                    if (next != KeyboardBacklightLevel.Off && _isLidClosed)
                    {
                        lock (_pendingApplyLock)
                            _pendingTargetLevel ??= KeyboardBacklightLevel.Off;
                    }
                }
                else
                {
                    if (!_lastApplyFailureLogged)
                    {
                        _lastApplyFailureLogged = true;
                        AppLog.Info($"SmartBacklight apply did not execute for {next} (scheduled task unavailable or non-elevated mismatch).");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (_pendingApplyLock)
            {
                _pendingTargetLevel = null;
                _activeTargetLevel = null;
                _applyWorkerRunning = false;
            }
            AppLog.Error("SmartBacklight apply failed", ex);
        }
        finally
        {
            try { _applyGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static uint GetSystemIdleMilliseconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii))
            return 0;
        return unchecked((uint)Environment.TickCount - lii.dwTime);
    }

    private void OnAlsReadingUpdated(float _)
    {
        if (_disposed || _isLidClosed || !HardwareSettings.SmartBacklightAlsEnabled)
            return;

        // Событие OnDataUpdated приходит из COM-потока датчика после пробуждения (~600 мс):
        // переносим оценку освещённости на UI-поток, не дожидаясь следующего 5-секундного тика.
        long now = Environment.TickCount64;
        if (now - _lastAlsCheckTick < 600L)
            return;

        var uiInvoke = GpuController.UiInvoke;
        if (uiInvoke is not null)
        {
            uiInvoke(() =>
            {
                if (!_disposed && !_isLidClosed && HardwareSettings.SmartBacklightAlsEnabled)
                    EvaluateAlsAndApplyIfNeeded(Environment.TickCount64, bypassInterval: true);
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AmbientLightSensor.ReadingUpdated -= OnAlsReadingUpdated;
        AmbientLightSensor.ReleaseSubscription();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _timer.Stop();
        _timer.Dispose();
        // Не вызываем _applyGate.Dispose(): SemaphoreSlim без AvailableWaitHandle не держит
        // дескрипторы ядра ОС, а синхронный Dispose во время активного await вызывает ObjectDisposedException.
    }
}
