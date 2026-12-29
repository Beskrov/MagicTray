namespace MagicTray;

internal enum BatteryProtectionMode
{
    Disabled,
    Home,
    Office,
    Travel
}

internal sealed class BatteryProtectionController
{
    private const ulong SetThresholdsCommand = 0x00001003;
    private const ulong ReadThresholdsCommand = 0x00001103;
    internal const int MinSafeStopThresholdPercent = 50;
    internal const int MinSafeStartThresholdPercent = 40;

    internal static bool IsSafeChargeThresholds(int start, int end, bool allowDisabledReset = false)
    {
        if (start == 0 && end == 100)
            return true;
        if (allowDisabledReset && start == 0 && end == 0)
            return true;
        return end is >= MinSafeStopThresholdPercent and <= 100
            && start >= 0
            && start < end;
    }

    internal static (int Start, int End) ClampSafeThresholds(int start, int end)
    {
        if (start <= 0 && end >= 100)
            return (0, 100);

        int safeEnd = Math.Clamp(end, MinSafeStopThresholdPercent, 100);
        int maxStart = Math.Max(0, safeEnd - 5);
        int safeStart = Math.Clamp(start, Math.Min(MinSafeStartThresholdPercent, maxStart), maxStart);
        return (safeStart, safeEnd);
    }

    internal static bool IsUnsafeLowChargeCeiling(int? start, int? end)
        => end is > 0 and < MinSafeStopThresholdPercent;

    /// <summary>Пороги начала и конца зарядки, которые режим пишет в EC.</summary>
    internal static (int Start, int End) Thresholds(BatteryProtectionMode mode) => mode switch
    {
        BatteryProtectionMode.Home => (40, 70),
        BatteryProtectionMode.Office => (70, 90),
        BatteryProtectionMode.Travel => (95, 100),
        BatteryProtectionMode.Disabled => (0, 100),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    /// <summary>Режим по порогам, прочитанным из EC (точные значения и диапазоны PC Manager); null - пороги неизвестны.</summary>
    internal static BatteryProtectionMode? FromThresholds(int? start, int? end)
    {
        var exact = (start, end) switch
        {
            (40, 70) => BatteryProtectionMode.Home,
            (70, 90) => BatteryProtectionMode.Office,
            (95, 100) => BatteryProtectionMode.Travel,
            (0, 100) or (0, 0) => BatteryProtectionMode.Disabled,
            _ => (BatteryProtectionMode?)null
        };
        if (exact.HasValue || !end.HasValue)
            return exact;

        return (start, end.Value) switch
        {
            (_, >= 65 and <= 75) => BatteryProtectionMode.Home,
            (_, >= 85 and <= 92) => BatteryProtectionMode.Office,
            (>= 90 and < 100, 100) => BatteryProtectionMode.Travel,
            _ => null
        };
    }

    internal static void ApplyModeWithVerification(
        BatteryProtectionMode mode,
        Action<int, int> writeThresholds,
        Func<(int? Start, int? End)> readThresholds,
        Action<int> sleepMs)
    {
        var thresholds = Thresholds(mode);
        if (!IsSafeChargeThresholds(thresholds.Start, thresholds.End))
            throw new ArgumentOutOfRangeException(nameof(mode), $"Charge ceiling below {MinSafeStopThresholdPercent}% is not allowed.");

        if (mode == BatteryProtectionMode.Disabled)
        {
            writeThresholds(0, 0);
            sleepMs(1000);

            Exception? lastWriteError = null;
            (int? Start, int? End) lastRead = (null, null);
            const int maxAttempts = 3;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    writeThresholds(thresholds.Start, thresholds.End);
                    lastWriteError = null;
                }
                catch (Exception ex)
                {
                    lastWriteError = ex;
                    AppLog.Error($"Battery Disabled write (0,100) attempt {attempt}/{maxAttempts} failed", ex);
                    if (attempt < maxAttempts)
                        sleepMs(300);
                    continue;
                }

                lastRead = readThresholds();
                if (lastRead == (0, 100))
                    return;
                if (!lastRead.Start.HasValue && !lastRead.End.HasValue)
                    return;

                AppLog.Info(
                    $"Battery Disabled readback mismatch (attempt {attempt}/{maxAttempts}): expected 0-100%, actual {lastRead.Start}-{lastRead.End}%");
                if (attempt < maxAttempts)
                    sleepMs(300);
            }

            if (lastWriteError is not null)
            {
                AppLog.Error($"Battery EC thresholds may remain at (0,0) after {maxAttempts} failed attempts to write (0,100)!");
                throw new InvalidOperationException("Failed to write (0,100) after intermediate (0,0) reset.", lastWriteError);
            }
            if (lastRead == (0, 0))
            {
                AppLog.Error("Battery EC thresholds stuck at (0,0) after 0x1103 verification!");
                throw new InvalidOperationException("Battery controller still reports (0,0) after attempting to disable charge limit.");
            }
            return;
        }

        writeThresholds(thresholds.Start, thresholds.End);
        var actual = readThresholds();
        if (actual.Start.HasValue && actual.End.HasValue
            && (actual.Start.Value != thresholds.Start || actual.End.Value != thresholds.End))
        {
            AppLog.Info(
                $"Battery thresholds readback differs for {mode}: expected {thresholds.Start}-{thresholds.End}%, actual {actual.Start}-{actual.End}%");
        }
    }

    internal void SetMode(BatteryProtectionMode mode)
    {
        using var session = new HonorWmiSession();
        ApplyModeWithVerification(
            mode,
            (start, end) => SetThresholds(session, start, end),
            () =>
            {
                try
                {
                    var output = session.Call(ReadThresholdsCommand);
                    if (output.Length > 2 && output[0] == 0)
                        return (output[1], output[2]);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Battery threshold readback check failed", ex);
                }
                return (null, null);
            },
            Thread.Sleep);
    }

    private static void SetThresholds(HonorWmiSession session, int start, int end)
    {
        if (!IsSafeChargeThresholds(start, end, allowDisabledReset: true))
            throw new ArgumentOutOfRangeException(nameof(end), $"Unsafe charge thresholds ({start}, {end}). Stop threshold must be >= {MinSafeStopThresholdPercent}%.");
        var command = SetThresholdsCommand | ((ulong)start << 16) | ((ulong)end << 24);
        session.Call(command);
    }
}
