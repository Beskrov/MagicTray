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

    /// <summary>Возвращает true, если разовую зарядку до 100% пора завершать и вернуть прежний порог.</summary>
    internal static bool ShouldRestoreChargeOnce(bool onAc, int batteryPercent)
        => !onAc || batteryPercent >= 99;

    internal async Task CheckChargeOnceAsync()
    {
        if (_disposed || HardwareSettings.ChargeOnceReturnMode is not { } returnMode)
            return;

        var status = SystemInformation.PowerStatus;
        bool onAc = status.PowerLineStatus == PowerLineStatus.Online;
        int percent = (int)Math.Round(status.BatteryLifePercent * 100f);

        if (!ShouldRestoreChargeOnce(onAc, percent))
            return;

        if (!await _restoreLock.WaitAsync(0))
            return;

        try
        {
            if (_disposed || HardwareSettings.ChargeOnceReturnMode is not { } targetMode)
                return;

            AppLog.Info($"Charge-once complete (onAc={onAc}, percent={percent}%), restoring {targetMode}");
            if (await PrivilegedHardware.TryRunBatteryTaskSilentlyAsync(targetMode))
            {
                HardwareSettings.ChargeOnceReturnMode = null;
                HardwareSettings.BatteryProtection = targetMode;
                HardwareSettings.PreferredBatteryProtection = targetMode;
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
            _restoreLock.Release();
        }
    }

    internal async Task RestoreAfterResumeAsync()
    {
        if (_disposed || HardwareSettings.PreferredBatteryProtection is not { } preferred)
            return;

        // Восстановление идёт само по себе, без участия человека, поэтому оно
        // возможно только через фоновую задачу: показывать запрос UAC после
        // каждого открытия крышки нельзя.
        if (!PrivilegedHardware.AreTasksAvailable() || !await _restoreLock.WaitAsync(0))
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
                        HardwareSettings.BatteryProtection = preferred;
                }
                catch (Exception exception)
                {
                    AppLog.Error("Charge limit restore after resume failed", exception);
                }
            }
        }
        finally
        {
            _restoreLock.Release();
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
        _restoreLock.Dispose();
    }
}
