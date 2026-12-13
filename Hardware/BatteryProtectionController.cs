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

    internal void SetMode(BatteryProtectionMode mode)
    {
        var thresholds = Thresholds(mode);

        using var session = new HonorWmiSession();
        if (mode == BatteryProtectionMode.Disabled)
        {
            SetThresholds(session, 0, 0);
            Thread.Sleep(1000);
        }

        SetThresholds(session, thresholds.Start, thresholds.End);

        try
        {
            var output = session.Call(ReadThresholdsCommand);
            if (output.Length > 2 && output[0] == 0)
            {
                int actualStart = output[1];
                int actualEnd = output[2];
                if (actualStart != thresholds.Start || actualEnd != thresholds.End)
                {
                    AppLog.Info(
                        $"Battery thresholds readback differs for {mode}: expected {thresholds.Start}-{thresholds.End}%, actual {actualStart}-{actualEnd}%");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Battery threshold readback check failed", ex);
        }
    }

    private static void SetThresholds(HonorWmiSession session, int start, int end)
    {
        var command = SetThresholdsCommand | ((ulong)start << 16) | ((ulong)end << 24);
        session.Call(command);
    }
}
