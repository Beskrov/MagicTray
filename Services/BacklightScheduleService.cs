namespace MagicTray;

internal sealed class BacklightScheduleService : IDisposable
{
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly System.Threading.Timer _timer;
    private readonly Action<int>? _suppressFirmwareBacklightFeedback;
    private readonly Func<bool>? _isSessionLockedProvider;
    private DateTime? _manualOverrideUntil;
    private volatile bool _isLidClosed;
    private int _resumeRestoreInFlight;
    private bool _disposed;

    internal BacklightScheduleService(
        Action<int>? suppressFirmwareBacklightFeedback = null,
        Func<bool>? isSessionLockedProvider = null)
    {
        _suppressFirmwareBacklightFeedback = suppressFirmwareBacklightFeedback;
        _isSessionLockedProvider = isSessionLockedProvider;
        _timer = new System.Threading.Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
    }

    internal void Start() => _ = ApplyIfNeededAsync();

    internal bool HasActiveManualOverride => _manualOverrideUntil is { } until && DateTime.Now < until;

    internal static KeyboardBacklightLevel ResolveEffectiveLevel(
        KeyboardBacklightLevel desired,
        bool isLidClosed,
        bool isSessionLocked = false,
        bool isLowBattery = false)
        => (isLidClosed || isSessionLocked || isLowBattery) ? KeyboardBacklightLevel.Off : desired;

    private bool IsLockConstraintActive()
        => HardwareSettings.SmartBacklightOffOnLock
            && (_isSessionLockedProvider?.Invoke() ?? SmartBacklightService.IsCurrentSessionLocked());

    private static bool IsLowBatteryConstraintActive()
    {
        var ps = SystemInformation.PowerStatus;
        return SmartBacklightService.ShouldTurnOffForLowBattery(
            ps.PowerLineStatus == PowerLineStatus.Online,
            (int)Math.Round(ps.BatteryLifePercent * 100f),
            HardwareSettings.SmartBacklightOffLowBattery);
    }

    internal void SetLidClosed(bool isClosed)
    {
        bool changed = _isLidClosed != isClosed;
        _isLidClosed = isClosed;
        if (changed && !_disposed && HardwareSettings.BacklightScheduleEnabled)
            _ = ApplyIfNeededAsync(force: true);
    }

    internal async Task RestoreAfterResumeAsync()
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession() || Interlocked.CompareExchange(ref _resumeRestoreInFlight, 1, 0) != 0)
            return;

        try
        {
            // Resume events from the firmware must not count as a manual override.
            _manualOverrideUntil = null;
            var level = ResolveEffectiveLevel(DesiredLevel(DateTime.Now), _isLidClosed, IsLockConstraintActive(), IsLowBatteryConstraintActive());

            // The firmware may reset the backlight a few times while the machine
            // finishes waking, so re-apply the target level several times.
            // Level and timeout travel as one privileged command: every separate
            // command would start one more privileged instance of the app.
            var restored = false;
            var abortedOnFailure = false;
            for (var attempt = 0; attempt < 3 && !_disposed; attempt++)
            {
                await Task.Delay(2000);
                if (_disposed)
                    return;

                level = ResolveEffectiveLevel(DesiredLevel(DateTime.Now), _isLidClosed, IsLockConstraintActive(), IsLowBatteryConstraintActive());
                if (!HardwareSettings.BacklightScheduleEnabled && level != KeyboardBacklightLevel.Off)
                {
                    var ps = SystemInformation.PowerStatus;
                    bool lowBat = SmartBacklightService.ShouldTurnOffForLowBattery(
                        ps.PowerLineStatus == PowerLineStatus.Online,
                        (int)Math.Round(ps.BatteryLifePercent * 100f),
                        HardwareSettings.SmartBacklightOffLowBattery);
                    if (lowBat)
                    {
                        level = KeyboardBacklightLevel.Off;
                    }
                    else if (HardwareSettings.SmartBacklightAlsEnabled)
                    {
                        var reading = AmbientLightSensor.TryReadLux();
                        var (_, offAbove) = SmartBacklightService.GetAlsHysteresisThresholds(HardwareSettings.SmartBacklightAlsThresholdLux);
                        if (reading.HasReading && reading.Lux > offAbove)
                            level = KeyboardBacklightLevel.Off;
                    }
                }

                try
                {
                    ushort hwTimeout = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
                        HardwareSettings.KeyboardBacklightTimeout,
                        HardwareSettings.SmartBacklightMouseWake);
                    _suppressFirmwareBacklightFeedback?.Invoke(2500);
                    bool ok = await PrivilegedHardware.TryRunBacklightStateTaskSilentlyAsync(level, hwTimeout);
                    restored |= ok;
                    if (!ok)
                    {
                        abortedOnFailure = true;
                        break;
                    }
                }
                catch (PrivilegedCommandException exception)
                {
                    AppLog.Error("Backlight restore after resume rejected by BIOS", exception);
                    abortedOnFailure = true;
                    break;
                }
                catch (Exception exception)
                {
                    AppLog.Error("Backlight restore after resume failed", exception);
                    abortedOnFailure = true;
                    break;
                }
            }

            if (restored)
                HardwareSettings.KeyboardBacklight = level;
            _manualOverrideUntil = null;
            if (!abortedOnFailure)
                await ApplyIfNeededAsync(force: true);
        }
        finally
        {
            Interlocked.Exchange(ref _resumeRestoreInFlight, 0);
        }
    }

    private static KeyboardBacklightLevel DesiredLevel(DateTime now)
    {
        if (HardwareSettings.BacklightScheduleEnabled)
            return ShouldBeOn(now)
                ? HardwareSettings.BacklightScheduleLevel
                : KeyboardBacklightLevel.Off;

        return HardwareSettings.KeyboardBacklight ?? KeyboardBacklightLevel.Off;
    }

    /// <summary>Настройки расписания изменены из меню - запрос UAC здесь уместен.</summary>
    internal async Task SettingsChangedAsync()
    {
        _manualOverrideUntil = null;
        await ApplyIfNeededAsync(force: true, Elevation.Interactive);
    }

    internal void SetManualOverride()
    {
        if (!HardwareSettings.BacklightScheduleEnabled)
            return;

        _manualOverrideUntil = GetNextBoundary(DateTime.Now);
        ScheduleNextCheck(DateTime.Now);
    }

    /// <summary>
    /// Приводит подсветку к расписанию. По таймеру, при запуске и после
    /// пробуждения это происходит без участия человека, поэтому по умолчанию
    /// команда идёт только через фоновую задачу, без запроса UAC.
    /// </summary>
    internal async Task ApplyIfNeededAsync(bool force = false, Elevation elevation = Elevation.Never)
    {
        if (_disposed || !await _applyLock.WaitAsync(0))
            return;

        try
        {
            if (!SessionContext.IsActiveConsoleSession())
                return;

            if (!HardwareSettings.BacklightScheduleEnabled)
            {
                try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
                return;
            }

            var now = DateTime.Now;
            if (_manualOverrideUntil.HasValue && now < _manualOverrideUntil.Value)
            {
                ScheduleNextCheck(now);
                return;
            }

            _manualOverrideUntil = null;
            var level = ResolveEffectiveLevel(
                ShouldBeOn(now)
                    ? HardwareSettings.BacklightScheduleLevel
                    : KeyboardBacklightLevel.Off,
                _isLidClosed,
                IsLockConstraintActive(),
                IsLowBatteryConstraintActive());

            try
            {
                bool applied = false;
                if (force || HardwareSettings.KeyboardBacklight != level)
                {
                    _suppressFirmwareBacklightFeedback?.Invoke(2500);
                    if (level == KeyboardBacklightLevel.Off)
                    {
                        applied = await PrivilegedHardware.TryRunBacklightTaskAsync(level, elevation);
                    }
                    else
                    {
                        ushort hwTimeout = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
                            HardwareSettings.KeyboardBacklightTimeout,
                            HardwareSettings.SmartBacklightMouseWake);
                        applied = await PrivilegedHardware.TryRunBacklightStateTaskAsync(level, hwTimeout, elevation);
                    }
                }
                if (applied)
                {
                    HardwareSettings.KeyboardBacklight = level;
                }
            }
            catch (Exception exception)
            {
                AppLog.Error("Backlight schedule hardware command failed", exception);
            }

            ScheduleNextCheck(now);
        }
        finally
        {
            try { _applyLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }

    private async void OnTimer(object? state)
    {
        try
        {
            await ApplyIfNeededAsync(force: true);
        }
        catch (Exception exception)
        {
            AppLog.Error("Backlight schedule failed", exception);
        }
        finally
        {
            if (!_disposed && HardwareSettings.BacklightScheduleEnabled)
                ScheduleNextCheck(DateTime.Now);
        }
    }

    private void ScheduleNextCheck(DateTime now)
    {
        if (_disposed || !HardwareSettings.BacklightScheduleEnabled)
            return;

        var next = _manualOverrideUntil.HasValue && _manualOverrideUntil.Value > now
            ? _manualOverrideUntil.Value
            : GetNextBoundary(now);
        var due = next - now;
        try
        {
            _timer.Change(due < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : due, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException) { }
    }

    private static bool ShouldBeOn(DateTime now)
    {
        var onHour = HardwareSettings.BacklightOnHour;
        var offHour = HardwareSettings.BacklightOffHour;
        return onHour < offHour
            ? now.Hour >= onHour && now.Hour < offHour
            : now.Hour >= onHour || now.Hour < offHour;
    }

    private static DateTime GetNextBoundary(DateTime now)
    {
        var on = now.Date.AddHours(HardwareSettings.BacklightOnHour);
        var off = now.Date.AddHours(HardwareSettings.BacklightOffHour);
        if (on <= now)
            on = on.AddDays(1);
        if (off <= now)
            off = off.AddDays(1);
        return on < off ? on : off;
    }
}
