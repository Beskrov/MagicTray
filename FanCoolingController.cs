namespace MagicTray;

/// <summary>
/// Управление охлаждением через HONOR BIOS WMI:
/// - проверка поддержки «Продувки от пыли» (0x02 0x08 0x05, байт 5);
/// - запуск/остановка продувки от пыли (0x02 0x02 0x2D &lt;0|1&gt;);
/// - проверка поддержки пользовательской кривой кулеров (0x02 0x19) и валидация монотонности.
/// </summary>
internal static class FanCoolingController
{
    private const ulong CapabilityQueryCommand = 0x00050802; // [0x02, 0x08, 0x05]
    private const ulong CustomCurveSupportCommand = 0x00001902; // [0x02, 0x19]
    private const ulong DustCleanBaseCommand = 0x002D0202; // [0x02, 0x02, 0x2D, 0|1]

    internal readonly record struct FanCurvePoint(int TemperatureC, int SpeedPercent);

    internal static readonly FanCurvePoint[] QuietPreset =
    [
        new(45, 0), new(55, 25), new(65, 40), new(75, 60), new(85, 80), new(95, 100)
    ];

    internal static readonly FanCurvePoint[] BalancedPreset =
    [
        new(45, 15), new(55, 35), new(65, 50), new(75, 70), new(85, 88), new(95, 100)
    ];

    internal static readonly FanCurvePoint[] GamingPreset =
    [
        new(45, 30), new(55, 50), new(65, 70), new(75, 85), new(85, 95), new(95, 100)
    ];

    /// <summary>
    /// Проверяет, что кривая вентиляторов безопасна: температуры строго растут,
    /// обороты не убывают и лежат в диапазоне 0..100%.
    /// </summary>
    internal static bool IsValidMonotonicCurve(IReadOnlyList<FanCurvePoint> points)
    {
        if (points is null || points.Count < 2)
            return false;

        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (p.TemperatureC is < 20 or > 105 || p.SpeedPercent is < 0 or > 100)
                return false;

            if (i > 0)
            {
                var prev = points[i - 1];
                if (p.TemperatureC <= prev.TemperatureC || p.SpeedPercent < prev.SpeedPercent)
                    return false;
            }
        }
        return true;
    }

    internal static (bool DustCleanSupported, bool CustomCurveSupported) ProbeCapabilities(HonorWmiSession session)
    {
        bool dust = false;
        bool curve = false;

        try
        {
            var capOut = session.Call(CapabilityQueryCommand, silentOnRejected: true);
            if (capOut.Length > 5 && capOut[5] != 0)
                dust = true;
        }
        catch { }

        try
        {
            var curveOut = session.Call(CustomCurveSupportCommand, silentOnRejected: true);
            if (curveOut.Length > 1 && curveOut[1] != 0)
                curve = true;
        }
        catch { }

        return (dust, curve);
    }

    internal static void SetDustCleanEnabled(bool enabled)
    {
        using var session = new HonorWmiSession();
        ulong cmd = DustCleanBaseCommand | ((ulong)(enabled ? 1 : 0) << 24);
        session.Call(cmd);
        HardwareSettings.DustCleanActive = enabled;
    }

    internal static void ShowFanCurveInfoDialog()
    {
        bool supported = HardwareSettings.CustomFanCurveSupported == true;
        string msg = supported
            ? L.T(
                "Прошивка BIOS этого ноутбука сообщает о поддержке кривой вентиляторов (0x02 0x19).\n" +
                "Безопасные пресеты (Тихий / Сбалансированный / Игровой) подготовлены; прямая запись EC-кривой будет активирована после проверки таблицы точек на вашей ревизии BIOS, чтобы исключить остановку кулеров.",
                "Your laptop BIOS reports custom fan curve support (0x02 0x19).\n" +
                "Safe presets (Quiet / Balanced / Gaming) are ready; direct EC curve writes are gated pending BIOS-table verification to keep cooling safe.",
                "此机型 BIOS 报告支持自定义风扇曲线 (0x02 0x19)。\n为确保散热安全，直接写入 EC 曲线需先核验您的 BIOS 点位表。")
            : L.T(
                "Прошивка BIOS данной модели ноутбука не поддерживает ручную кривую вентиляторов (команда 0x02 0x19 вернула 0).\n" +
                "Для управления шумом используйте режимы питания (Умный / Производительный / HUNTER) и игровой лимит Turbo Boost ≤3.6 ГГц.",
                "This laptop's BIOS does not support manual fan curves (command 0x02 0x19 returned 0).\n" +
                "Use power modes (Smart / Performance / HUNTER) and Gaming Turbo Boost ≤3.6 GHz to control fan noise.",
                "此机型 BIOS 不支持手动风扇曲线（0x02 0x19 返回 0）。\n请使用性能模式与游戏睿频限频控制风扇噪音。");

        MessageBox.Show(msg, L.T("MagicTray — Охлаждение", "MagicTray — Cooling", "MagicTray — 散热控制"),
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
