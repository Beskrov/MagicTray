using System.Runtime.InteropServices;

namespace MagicTray;

internal enum BatteryChargePresentationState
{
    Unknown = 0,
    Discharging = 1,
    Charging = 2,
    FullOnAc = 3,
    PausedByLimit = 4,
    CalibrationHold = 5
}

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
    internal const uint EsContinuous = 0x80000000;
    internal const uint EsSystemRequired = 0x00000001;

    private const int CheckDelayMilliseconds = 3000;
    private const int CheckCount = 3;
    private readonly SemaphoreSlim _restoreLock = new(1, 1);
    private readonly System.Threading.Timer? _chargeOnceTimer;
    private readonly Lock _calibrationLock = new();
    private readonly ThreadExecutionStateCoordinator? _executionCoordinator;
    private readonly Action<uint> _setExecutionState;
    private readonly Func<bool> _isOtherAwakeHoldActive;
    private Action<string>? _notify;
    private Action? _onPeriodicBatteryTick;
    private BatteryProtectionMode? _thermalPausedPreviousMode;
    private bool _calibrationSleepBlocked;
    private bool _calibrationReminderShown;
    private bool _disposed;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    internal BatteryProtectionService(
        Action<uint>? setExecutionState = null,
        Func<bool>? isOtherAwakeHoldActive = null,
        bool startTimer = true,
        ThreadExecutionStateCoordinator? executionCoordinator = null)
    {
        _setExecutionState = setExecutionState ?? (flags => _ = SetThreadExecutionState(flags));
        _isOtherAwakeHoldActive = isOtherAwakeHoldActive ?? (() => false);
        _executionCoordinator = executionCoordinator;
        BatteryProtectionMenu.ProtectionStateChanged += OnProtectionStateChanged;
        if (startTimer)
        {
            // Лёгкая проверка раз в минуту: при неактивных опциях сразу выходит без обращений к железу.
            _chargeOnceTimer = new System.Threading.Timer(
                _ => _ = RunPeriodicChecksAsync(),
                null,
                TimeSpan.FromSeconds(45),
                TimeSpan.FromSeconds(60));
        }
        SyncCalibrationSleepBlock();
    }

    internal bool IsCalibrationSleepBlocked
    {
        get
        {
            lock (_calibrationLock)
                return _calibrationSleepBlocked;
        }
    }

    private void OnProtectionStateChanged()
    {
        if (!_disposed)
            SyncCalibrationSleepBlock();
    }

    internal static bool ShouldInhibitSleepForCalibration(
        BatteryProtectionMode? chargeOnceReturnMode,
        bool onAc,
        DateTime? fullReachedUtc)
        => chargeOnceReturnMode.HasValue && onAc;

    internal void SyncCalibrationSleepBlock(
        bool? onAcOverride = null,
        BatteryProtectionMode? chargeOnceReturnOverride = null,
        bool useOverride = false)
    {
        if (_disposed)
            return;

        bool onAc = onAcOverride ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
        var returnMode = useOverride ? chargeOnceReturnOverride : HardwareSettings.ChargeOnceReturnMode;
        bool wantBlock = ShouldInhibitSleepForCalibration(returnMode, onAc, HardwareSettings.ChargeOnceFullReachedUtc);

        bool engage = false;
        bool release = false;
        lock (_calibrationLock)
        {
            if (wantBlock && !_calibrationSleepBlocked)
            {
                _calibrationSleepBlocked = true;
                engage = true;
            }
            else if (!wantBlock && _calibrationSleepBlocked)
            {
                release = true;
            }
        }

        if (engage)
        {
            if (_executionCoordinator is not null)
                _executionCoordinator.SetHold("battery_calibration", EsSystemRequired);
            else
                _setExecutionState(EsContinuous | EsSystemRequired);
            AppLog.Info("Battery calibration sleep guard enabled (ES_SYSTEM_REQUIRED).");
        }
        else if (release)
        {
            ReleaseCalibrationSleepBlock();
        }
    }

    private void ReleaseCalibrationSleepBlock()
    {
        lock (_calibrationLock)
        {
            if (!_calibrationSleepBlocked)
                return;
            _calibrationSleepBlocked = false;
        }

        if (_executionCoordinator is not null)
            _executionCoordinator.ClearHold("battery_calibration");
        else
            _setExecutionState(_isOtherAwakeHoldActive() ? (EsContinuous | EsSystemRequired) : EsContinuous);
        AppLog.Info("Battery calibration sleep guard released.");
    }

    internal static BatteryChargePresentationState EvaluateChargePresentationState(
        bool onAc,
        bool isCharging,
        bool isDischarging,
        int? batteryPercent,
        double? batteryWatts,
        BatteryProtectionMode? activeMode,
        int? ecChargeStart,
        int? ecChargeEnd,
        bool chargeOnceActive,
        bool inCalibrationHold)
    {
        if (!onAc)
            return BatteryChargePresentationState.Discharging;
        if (chargeOnceActive && inCalibrationHold)
            return BatteryChargePresentationState.CalibrationHold;

        int start = 0;
        int end = 100;
        if (ecChargeStart.HasValue && ecChargeEnd.HasValue && !(ecChargeStart.Value == 0 && ecChargeEnd.Value == 0))
        {
            start = ecChargeStart.Value;
            end = ecChargeEnd.Value;
        }
        else if (activeMode.HasValue)
        {
            (start, end) = BatteryProtectionController.Thresholds(activeMode.Value);
        }

        bool hasLimit = !chargeOnceActive && (start > 0 || end < 100);
        if (isCharging || batteryWatts is > 0.35)
            return BatteryChargePresentationState.Charging;
        if (isDischarging || batteryWatts is < -0.35)
            return BatteryChargePresentationState.Discharging;
        if (hasLimit && (!batteryPercent.HasValue || batteryPercent.Value >= start))
            return BatteryChargePresentationState.PausedByLimit;
        return BatteryChargePresentationState.FullOnAc;
    }

    internal static string FormatChargePresentationBanner(
        BatteryChargePresentationState state,
        int? start,
        int? end) => state switch
    {
        BatteryChargePresentationState.PausedByLimit => start.HasValue && end.HasValue && (start.Value > 0 || end.Value < 100)
            ? L.T(
                $"Питание от сети, зарядка на паузе (лимит {start.Value}–{end.Value}%)",
                $"On AC, charging paused ({start.Value}–{end.Value}% limit)",
                $"已接通电源，充电已暂停（{start.Value}–{end.Value}% 限制）")
            : L.T(
                "Питание от сети, зарядка на паузе",
                "On AC, charging paused",
                "已接通电源，充电已暂停"),
        BatteryChargePresentationState.CalibrationHold => L.T(
            "Калибровка батареи: удержание 100% от сети (сон временно запрещён)",
            "Battery calibration: holding 100% on AC (sleep temporarily blocked)",
            "电池校准中：插电保持 100%（已临时阻止休眠）"),
        BatteryChargePresentationState.Charging => L.T(
            "Питание от сети, идёт зарядка",
            "On AC, charging",
            "已接通电源，正在充电"),
        BatteryChargePresentationState.FullOnAc => L.T(
            "Питание от сети, батарея заряжена",
            "On AC, fully charged",
            "已接通电源，电量已满"),
        BatteryChargePresentationState.Discharging => L.T(
            "Работа от батареи",
            "Running on battery",
            "正在使用电池"),
        _ => L.T("Состояние питания неизвестно", "Power state unknown", "电源状态未知")
    };

    internal static string? FormatCompactHoverBatteryStatus(BatteryChargePresentationState state) => state switch
    {
        BatteryChargePresentationState.PausedByLimit => L.T("0 Вт (покой)", "0 W (idle)", "0 W（未充放电）"),
        BatteryChargePresentationState.CalibrationHold => L.T("калибровка 100%", "calibrating 100%", "校准 100%"),
        _ => null
    };

    internal void SetNotifier(Action<string> notify) => _notify = notify;
    internal void SetPeriodicBatteryTickCallback(Action? callback) => _onPeriodicBatteryTick = callback;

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
        if (!guardEnabled)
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

        if (SessionContext.IsActiveConsoleSession())
        {
            try { _onPeriodicBatteryTick?.Invoke(); } catch { }
        }
        if (_disposed)
            return;

        await CheckOverheatGuardAndCalibrationAsync();
    }

    private async Task CheckOverheatGuardAndCalibrationAsync()
    {
        if (_disposed || !HardwareCapabilities.Current.HasHonorWmi)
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
        if (_disposed)
            return;
        SyncCalibrationSleepBlock();
        if (HardwareSettings.ChargeOnceReturnMode is not { } returnMode)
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
                SyncCalibrationSleepBlock();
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
                    var actual = await ReadThresholdsAsync();
                    bool unsafeLowCeiling = BatteryProtectionController.IsUnsafeLowChargeCeiling(actual.Start, actual.End);
                    if (!unsafeLowCeiling && actual == expected)
                        continue;

                    if (HardwareSettings.PreferredBatteryProtection != currentPreferred || HardwareSettings.ChargeOnceReturnMode.HasValue)
                        return;

                    if (unsafeLowCeiling)
                        AppLog.Info($"Unsafe low charge ceiling ({actual.Start}-{actual.End}%) detected after resume; restoring safe mode {currentPreferred}");
                    else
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
        BatteryProtectionMenu.ProtectionStateChanged -= OnProtectionStateChanged;
        ReleaseCalibrationSleepBlock();
        _chargeOnceTimer?.Dispose();
        // Не вызываем _restoreLock.Dispose(): SemaphoreSlim без AvailableWaitHandle не держит
        // дескрипторы ядра ОС, а синхронный Dispose во время активного await вызывает ObjectDisposedException.
    }
}
