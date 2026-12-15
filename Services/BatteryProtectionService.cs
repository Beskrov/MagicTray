namespace MagicTray;

/// <summary>
/// Пределы заряда живут в контроллере батареи, и после пробуждения - в первую
/// очередь после закрытия и открытия крышки - прошивка на части моделей
/// возвращает их к 0-100 %. Служба сверяет пороги с режимом, выбранным
/// в меню, и восстанавливает их, если EC их потерял.
///
/// Проверка идёт несколько раз: пороги сбрасываются не в момент пробуждения,
/// а через несколько секунд после него, когда EC заканчивает инициализацию.
/// </summary>
internal sealed class BatteryProtectionService : IDisposable
{
    private const int CheckDelayMilliseconds = 3000;
    private const int CheckCount = 3;
    private readonly SemaphoreSlim _restoreLock = new(1, 1);
    private readonly System.Threading.Timer _chargeOnceTimer;
    private Action<string>? _notify;
    private BatteryProtectionMode? _thermalPausedPreviousMode;
    private bool _calibrationReminderShown;
    private bool _disposed;

    internal BatteryProtectionService()
    {
        // Лёгкая проверка раз в минуту: при неактивных опциях сразу выходит без обращений к железу.
        _chargeOnceTimer = new System.Threading.Timer(
            _ => _ = RunPeriodicChecksAsync(),
            null,
            TimeSpan.FromSeconds(45),
            TimeSpan.FromSeconds(60));
    }

    internal void SetNotifier(Action<string> notify) => _notify = notify;

    /// <summary>
    /// Выдержка на 100% от сети (25 мин — середина рекомендуемых 20–30 мин),
    /// чтобы контроллер батареи завершил фазу насыщения (CV) и откалибровал расчёт ёмкости.
    /// </summary>
    internal static readonly TimeSpan CalibrationHoldDuration = TimeSpan.FromMinutes(25);

    internal enum ChargeOnceDecision
    {
        Wait,
        MarkSeenAc,
        StartCalibrationHold,
        RestoreLimit
    }

    internal enum OverheatGuardDecision
    {
        None = 0,
        TriggerThermalPause = 1,
        ReleaseThermalPause = 2
    }

    internal static OverheatGuardDecision EvaluateOverheatGuard(
        int? batteryTempC,
        bool onAc,
        bool guardEnabled,
        bool currentlyThrottled)
    {
        if (!guardEnabled || SafeModeService.IsSafeMode)
            return currentlyThrottled ? OverheatGuardDecision.ReleaseThermalPause : OverheatGuardDecision.None;

        if (!onAc)
            return currentlyThrottled ? OverheatGuardDecision.ReleaseThermalPause : OverheatGuardDecision.None;

        if (batteryTempC is >= 42 && !currentlyThrottled)
            return OverheatGuardDecision.TriggerThermalPause;

        if (batteryTempC is <= 38 && currentlyThrottled)
            return OverheatGuardDecision.ReleaseThermalPause;

        return OverheatGuardDecision.None;
    }

    internal static bool IsCalibrationReminderDue(DateTime? lastCalUtc, DateTime nowUtc, int reminderDays)
    {
        if (reminderDays <= 0)
            return false;
        if (!lastCalUtc.HasValue)
            return true;
        return (nowUtc - lastCalUtc.Value).TotalDays >= reminderDays;
    }

    /// <summary>
    /// Определяет следующий шаг разовой зарядки до 100% с 25-минутной выдержкой для калибровки батареи:
    /// - не отменяет режим по !onAc, если кабель ещё ни разу не подключался после включения;
    /// - при достижении 100% (или 99% без зарядного тока) запускает 25-минутную выдержку от сети;
    /// - возвращает прежний лимит по истечении выдержки либо при отключении кабеля после подключения.
    /// </summary>
    internal static ChargeOnceDecision EvaluateChargeOnce(
        bool onAc,
        int batteryPercent,
        bool isCharging,
        bool seenAc,
        DateTime? fullReachedUtc,
        DateTime nowUtc)
    {
        if (!onAc)
            return (seenAc || fullReachedUtc.HasValue)
                ? ChargeOnceDecision.RestoreLimit
                : ChargeOnceDecision.Wait;

        if (fullReachedUtc is { } startedUtc)
            return (nowUtc - startedUtc) >= CalibrationHoldDuration
                ? ChargeOnceDecision.RestoreLimit
                : ChargeOnceDecision.Wait;

        bool reachedFull = batteryPercent >= 100 || (batteryPercent >= 99 && !isCharging);
        if (reachedFull)
            return ChargeOnceDecision.StartCalibrationHold;

        return seenAc ? ChargeOnceDecision.Wait : ChargeOnceDecision.MarkSeenAc;
    }

    internal async Task RunPeriodicChecksAsync()
    {
        if (_disposed)
            return;

        await CheckChargeOnceAsync();
        if (_disposed)
            return;

        await CheckOverheatGuardAndCalibrationAsync();
    }

    private async Task CheckOverheatGuardAndCalibrationAsync()
    {
        if (_disposed || SafeModeService.IsSafeMode || !HardwareCapabilities.Current.HasHonorWmi)
            return;

        if (!_calibrationReminderShown
            && HardwareSettings.ExperimentalBatteryCalibrationReminderDays > 0
            && !HardwareSettings.ChargeOnceReturnMode.HasValue
            && IsCalibrationReminderDue(
                HardwareSettings.LastBatteryFullCalibrationUtc,
                DateTime.UtcNow,
                HardwareSettings.ExperimentalBatteryCalibrationReminderDays))
        {
            _calibrationReminderShown = true;
            int days = HardwareSettings.ExperimentalBatteryCalibrationReminderDays;
            _notify?.Invoke(L.T(
                $"Напоминание о калибровке батареи (раз в {days} дн.): при желании выберите «Зарядить до 100% один раз» в разделе Батарея.",
                $"Battery calibration reminder (every {days} days): consider running 'Charge to 100% once' in the Battery menu.",
                $"电池校准提醒（每 {days} 天）：建议在电池菜单中使用一次“单次充满至 100%”。"));
        }

        bool guardEnabled = HardwareSettings.ExperimentalBatteryOverheatGuardEnabled;
        if (!guardEnabled && !_thermalPausedPreviousMode.HasValue)
            return;

        if (HardwareSettings.ChargeOnceReturnMode.HasValue)
            return;

        bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        int? batTemp = null;
        if (guardEnabled && onAc)
        {
            if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snap) && snap.IsFresh)
                batTemp = snap.BatteryTemperature;
            else if (await PrivilegedHardware.TryReadSensorsSilentlyAsync()
                && HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var refreshed))
                batTemp = refreshed.BatteryTemperature;
        }

        var decision = EvaluateOverheatGuard(batTemp, onAc, guardEnabled, _thermalPausedPreviousMode.HasValue);
        if (decision == OverheatGuardDecision.None)
            return;

        if (!await _restoreLock.WaitAsync(0))
            return;

        try
        {
            if (_disposed || HardwareSettings.ChargeOnceReturnMode.HasValue)
                return;

            if (decision == OverheatGuardDecision.TriggerThermalPause)
            {
                var currentMode = HardwareSettings.PreferredBatteryProtection
                    ?? HardwareSettings.BatteryProtection
                    ?? BatteryProtectionMode.Office;
                if (currentMode == BatteryProtectionMode.Home)
                {
                    _thermalPausedPreviousMode = BatteryProtectionMode.Home;
                    return;
                }

                if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(BatteryProtectionMode.Home))
                {
                    _thermalPausedPreviousMode = currentMode;
                    HardwareSettings.BatteryProtection = BatteryProtectionMode.Home;
                    BatteryProtectionMenu.NotifyProtectionStateChanged();
                    AppLog.Info($"Battery overheat guard triggered at {batTemp}°C: temporarily lowered limit {currentMode} -> Home (40-70%).");
                    _notify?.Invoke(L.T(
                        $"Защита от перегрева батареи ({batTemp}°C): зарядка временно ограничена до 70% («Дом»).",
                        $"Battery overheat guard ({batTemp}°C): charging temporarily capped at 70% (Home mode).",
                        $"电池过热保护 ({batTemp}°C)：已临时将充电上限降至 70%（居家模式）。"));
                }
            }
            else if (decision == OverheatGuardDecision.ReleaseThermalPause && _thermalPausedPreviousMode is { } restoreMode)
            {
                if (restoreMode == BatteryProtectionMode.Home)
                {
                    _thermalPausedPreviousMode = null;
                    return;
                }

                if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(restoreMode))
                {
                    _thermalPausedPreviousMode = null;
                    HardwareSettings.BatteryProtection = restoreMode;
                    BatteryProtectionMenu.NotifyProtectionStateChanged();
                    AppLog.Info($"Battery overheat guard released (temp={batTemp?.ToString() ?? "?"}, onAc={onAc}): restored {restoreMode}.");
                    _notify?.Invoke(L.T(
                        $"Температура батареи в норме — возвращён лимит: {BatteryProtectionMenu.ModeName(restoreMode)}.",
                        $"Battery temperature normal — restored limit: {BatteryProtectionMenu.ModeName(restoreMode)}.",
                        $"电池温度已恢复正常 — 已还原限制：{BatteryProtectionMenu.ModeName(restoreMode)}。"));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Battery overheat guard action failed", ex);
        }
        finally
        {
            try { _restoreLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    internal async Task CheckChargeOnceAsync()
    {
        if (_disposed || HardwareSettings.ChargeOnceReturnMode is not { } returnMode)
            return;

        var status = SystemInformation.PowerStatus;
        bool onAc = status.PowerLineStatus == PowerLineStatus.Online;
        int percent = (int)Math.Round(status.BatteryLifePercent * 100f);
        bool isCharging = (status.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
        var nowUtc = DateTime.UtcNow;

        var decision = EvaluateChargeOnce(
            onAc,
            percent,
            isCharging,
            HardwareSettings.ChargeOnceSeenAc,
            HardwareSettings.ChargeOnceFullReachedUtc,
            nowUtc);

        if (decision == ChargeOnceDecision.Wait)
            return;

        if (decision == ChargeOnceDecision.MarkSeenAc)
        {
            HardwareSettings.ChargeOnceSeenAc = true;
            return;
        }

        if (decision == ChargeOnceDecision.StartCalibrationHold)
        {
            HardwareSettings.ChargeOnceSeenAc = true;
            HardwareSettings.ChargeOnceFullReachedUtc = nowUtc;
            int holdMinutes = (int)Math.Round(CalibrationHoldDuration.TotalMinutes);
            AppLog.Info($"Charge-once reached {percent}% on AC; starting {holdMinutes}m calibration hold before restoring {returnMode}.");
            _notify?.Invoke(L.T(
                $"Заряд 100% достигнут — держим ещё {holdMinutes} мин от сети для калибровки контроллера батареи, затем вернём лимит: {BatteryProtectionMenu.ModeName(returnMode)}.",
                $"100% reached — holding on AC for {holdMinutes} min to calibrate the battery controller, then restoring: {BatteryProtectionMenu.ModeName(returnMode)}.",
                $"已充至 100% — 将继续插电保持 {holdMinutes} 分钟以校准电池控制器，随后恢复限制：{BatteryProtectionMenu.ModeName(returnMode)}。"));
            return;
        }

        if (!await _restoreLock.WaitAsync(0))
            return;

        try
        {
            if (_disposed || HardwareSettings.ChargeOnceReturnMode is not { } targetMode)
                return;

            AppLog.Info($"Charge-once complete (onAc={onAc}, percent={percent}%, fullReachedUtc={HardwareSettings.ChargeOnceFullReachedUtc:O}), restoring {targetMode}");
            if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(targetMode))
            {
                if (HardwareSettings.ChargeOnceFullReachedUtc.HasValue)
                    HardwareSettings.LastBatteryFullCalibrationUtc = nowUtc;
                HardwareSettings.ChargeOnceReturnMode = null;
                HardwareSettings.BatteryProtection = targetMode;
                HardwareSettings.PreferredBatteryProtection = targetMode;
                BatteryProtectionMenu.NotifyProtectionStateChanged();
                _notify?.Invoke(L.T(
                    $"Зарядка завершена — возвращён лимит: {BatteryProtectionMenu.ModeName(targetMode)}.",
                    $"Charge complete — restored limit: {BatteryProtectionMenu.ModeName(targetMode)}.",
                    $"充电完成 — 已恢复限制：{BatteryProtectionMenu.ModeName(targetMode)}。"));
            }
        }
        catch (Exception exception)
        {
            AppLog.Error("Charge-once auto-restore failed", exception);
        }
        finally
        {
            try { _restoreLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    internal async Task RestoreAfterResumeAsync()
    {
        if (_disposed || HardwareSettings.PreferredBatteryProtection is null || HardwareSettings.ChargeOnceReturnMode.HasValue)
            return;

        // Восстановление идёт само по себе, без участия человека, поэтому оно
        // возможно при уже имеющихся правах администратора или через фоновую задачу:
        // показывать запрос UAC после каждого открытия крышки нельзя.
        if ((!ExtendedTools.IsAdmin() && !PrivilegedHardware.AreTasksAvailable()) || !await _restoreLock.WaitAsync(0))
            return;

        try
        {
            for (var attempt = 0; attempt < CheckCount && !_disposed; attempt++)
            {
                await Task.Delay(CheckDelayMilliseconds);
                if (_disposed || HardwareSettings.ChargeOnceReturnMode.HasValue)
                    return;

                if (HardwareSettings.PreferredBatteryProtection is not { } currentPreferred)
                    return;
                var expected = BatteryProtectionController.Thresholds(currentPreferred);

                try
                {
                    if (await ReadThresholdsAsync() == expected)
                        continue;

                    if (HardwareSettings.PreferredBatteryProtection != currentPreferred || HardwareSettings.ChargeOnceReturnMode.HasValue)
                        return;

                    AppLog.Info($"Charge thresholds were lost after resume, restoring {currentPreferred}");
                    if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(currentPreferred))
                    {
                        HardwareSettings.BatteryProtection = currentPreferred;
                        BatteryProtectionMenu.NotifyProtectionStateChanged();
                    }
                }
                catch (Exception exception)
                {
                    AppLog.Error("Charge limit restore after resume failed", exception);
                }
            }
        }
        finally
        {
            try { _restoreLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Пороги из EC; (null, null), если опрос не удался - тогда настройку
    /// имеет смысл применить заново, а не считать её уцелевшей.
    /// </summary>
    private static async Task<(int? Start, int? End)> ReadThresholdsAsync()
    {
        if (!await PrivilegedHardware.TryReadSensorsSilentlyAsync()
            || !HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snapshot))
            return (null, null);

        return (snapshot.ChargeStart, snapshot.ChargeEnd);
    }

    public void Dispose()
    {
        _disposed = true;
        _chargeOnceTimer.Dispose();
        // Не вызываем _restoreLock.Dispose(): SemaphoreSlim без AvailableWaitHandle не держит
        // дескрипторы ядра ОС, а синхронный Dispose во время активного await вызывает ObjectDisposedException.
    }
}
