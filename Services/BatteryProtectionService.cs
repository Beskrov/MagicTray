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
    private bool _disposed;

    internal BatteryProtectionService()
    {
        // Лёгкая проверка раз в минуту: при неактивной разовой зарядке сразу выходит без обращений к железу.
        _chargeOnceTimer = new System.Threading.Timer(
            _ => _ = CheckChargeOnceAsync(),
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
        if (_disposed || HardwareSettings.PreferredBatteryProtection is not { } preferred)
            return;

        // Восстановление идёт само по себе, без участия человека, поэтому оно
        // возможно при уже имеющихся правах администратора или через фоновую задачу:
        // показывать запрос UAC после каждого открытия крышки нельзя.
        if ((!ExtendedTools.IsAdmin() && !PrivilegedHardware.AreTasksAvailable()) || !await _restoreLock.WaitAsync(0))
            return;

        try
        {
            var expected = BatteryProtectionController.Thresholds(preferred);
            for (var attempt = 0; attempt < CheckCount && !_disposed; attempt++)
            {
                await Task.Delay(CheckDelayMilliseconds);
                if (_disposed)
                    return;

                try
                {
                    if (await ReadThresholdsAsync() == expected)
                        continue;

                    AppLog.Info($"Charge thresholds were lost after resume, restoring {preferred}");
                    if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(preferred))
                    {
                        HardwareSettings.BatteryProtection = preferred;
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
