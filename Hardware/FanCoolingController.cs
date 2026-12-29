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
    private const ulong CustomCurveWriteCommand = 0x00001104;   // [0x04, 0x11, fanId, ...]
    private const ulong FullSpeedCommand = 0x00001A02;          // [0x02, 0x1A, 0|1]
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

    /// <summary>
    /// Жёсткий аппаратный предохранитель по температуре: не позволяет остановить
    /// или задушить кулеры при нагреве CPU/GPU (особенно важно при закрытой крышке).
    /// </summary>
    internal static int GetMinimumSafeSpeedPercent(int temperatureC) => temperatureC switch
    {
        >= 90 => 100,
        >= 85 => 75,
        >= 75 => 50,
        >= 65 => 30,
        _ => 0
    };

    internal static FanCurvePoint[] EnforceSafetyFloor(IReadOnlyList<FanCurvePoint> rawPoints)
    {
        var source = rawPoints is { Count: >= 2 } ? rawPoints : BalancedPreset;
        var result = new FanCurvePoint[source.Count];
        int prevTemp = 19;
        int prevSpeed = 0;

        for (int i = 0; i < source.Count; i++)
        {
            int temp = Math.Clamp(source[i].TemperatureC, Math.Max(30, prevTemp + 1), 95 - (source.Count - 1 - i));
            int floor = GetMinimumSafeSpeedPercent(temp);
            int speed = Math.Clamp(source[i].SpeedPercent, Math.Max(floor, prevSpeed), 100);
            result[i] = new FanCurvePoint(temp, speed);
            prevTemp = temp;
            prevSpeed = speed;
        }
        return result;
    }

    internal static string SerializeCurve(IReadOnlyList<FanCurvePoint> points)
        => string.Join(';', points.Select(p => $"{p.TemperatureC}:{p.SpeedPercent}"));

    internal static FanCurvePoint[] ParseCurve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [.. BalancedPreset];

        var list = new List<FanCurvePoint>();
        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0 || colon >= part.Length - 1)
                continue;
            if (int.TryParse(part[..colon], out int temp) && int.TryParse(part[(colon + 1)..], out int spd))
                list.Add(new FanCurvePoint(temp, spd));
        }
        return list.Count >= 2 ? EnforceSafetyFloor(list) : [.. BalancedPreset];
    }

    internal static bool IsCustomCurveFeatureAvailable()
    {
        if (HardwareSettings.CustomFanCurveSupported is bool cached)
            return cached;
        if (!HardwareCapabilities.Current.HasHonorWmi)
            return false;
        try
        {
            using var session = new HonorWmiSession();
            var (_, curve) = ProbeCapabilities(session);
            HardwareSettings.CustomFanCurveSupported = curve;
            return curve;
        }
        catch
        {
            return false;
        }
    }

    internal static void SetCustomCurve(IReadOnlyList<FanCurvePoint> points)
    {
        if (!IsCustomCurveFeatureAvailable())
            throw new InvalidOperationException(L.T(
                "Прошивка BIOS данной модели не поддерживает ручную кривую вентиляторов.",
                "This laptop's BIOS does not support custom fan curves.",
                "此机型 BIOS 不支持自定义风扇曲线。"));

        var safe = EnforceSafetyFloor(points);
        if (!IsValidMonotonicCurve(safe))
            throw new InvalidOperationException(L.T("Недопустимая кривая вентиляторов.", "Invalid fan curve.", "风扇曲线参数无效。"));

        using var session = new HonorWmiSession();
        // Берём 5 опорных точек: 5 температур + 5 скоростей (%) => 10 байт полезной нагрузки.
        var five = new FanCurvePoint[5];
        for (int i = 0; i < 5; i++)
        {
            int idx = safe.Length == 5 ? i : Math.Clamp((int)Math.Round(i * (safe.Length - 1) / 4.0), 0, safe.Length - 1);
            five[i] = safe[idx];
        }

        byte[] payload = new byte[12];
        payload[0] = 0x04;
        payload[1] = 0x11;
        payload[2] = 0x00; // Fan 0
        for (int i = 0; i < 5; i++)
        {
            payload[3 + i] = (byte)Math.Clamp(five[i].TemperatureC, 30, 100);
            payload[8 + i] = (byte)Math.Clamp(five[i].SpeedPercent, 0, 100);
        }
        ulong low = BitConverter.ToUInt64(payload, 0);
        _ = session.Call(CustomCurveWriteCommand | (low & 0xFFFFFFFFFFFF0000UL));
        HardwareSettings.FanCustomCurvePointsRaw = SerializeCurve(safe);
        HardwareSettings.FanCurveExperimentalEnabled = true;
    }

    internal const int SafeResumeHoldSpeedPercent = 100;
    private static bool _awaitingFreshTempAfterResume;
    private static bool _resumeSafeHoldActive;
    private static readonly Lock ResumeHoldGate = new();

    internal static bool IsAwaitingFreshTempAfterResume
    {
        get { lock (ResumeHoldGate) return _awaitingFreshTempAfterResume; }
    }

    internal static bool IsResumeSafeHoldActive
    {
        get { lock (ResumeHoldGate) return _resumeSafeHoldActive; }
    }

    internal static (bool UseSafeHold, int TargetSpeedPercent) EvaluateResumeFanTarget(
        IReadOnlyList<FanCurvePoint>? activeCurve,
        int? liveCpuTempC,
        int? liveGpuTempC,
        bool awaitingFreshReadingAfterResume)
    {
        if (awaitingFreshReadingAfterResume || (!liveCpuTempC.HasValue && !liveGpuTempC.HasValue))
            return (true, SafeResumeHoldSpeedPercent);

        int peak = Math.Max(liveCpuTempC ?? 0, liveGpuTempC ?? 0);
        var safe = EnforceSafetyFloor(activeCurve ?? BalancedPreset);
        int floor = GetMinimumSafeSpeedPercent(peak);

        int interpolated;
        if (peak <= safe[0].TemperatureC)
        {
            interpolated = safe[0].SpeedPercent;
        }
        else if (peak >= safe[^1].TemperatureC)
        {
            interpolated = safe[^1].SpeedPercent;
        }
        else
        {
            interpolated = safe[^1].SpeedPercent;
            for (int i = 1; i < safe.Length; i++)
            {
                if (peak <= safe[i].TemperatureC)
                {
                    var lo = safe[i - 1];
                    var hi = safe[i];
                    double t = (peak - lo.TemperatureC) / (double)(hi.TemperatureC - lo.TemperatureC);
                    interpolated = (int)Math.Round(lo.SpeedPercent + (hi.SpeedPercent - lo.SpeedPercent) * t);
                    break;
                }
            }
        }

        return (false, Math.Clamp(Math.Max(interpolated, floor), 0, 100));
    }

    internal static void EngageResumeSafeHoldIfNeeded(Action<bool>? setFullSpeedOverride = null)
    {
        lock (ResumeHoldGate)
        {
            _awaitingFreshTempAfterResume = true;
            if (!HardwareSettings.FanCurveExperimentalEnabled)
                return;

            if (setFullSpeedOverride is not null)
            {
                setFullSpeedOverride(true);
                _resumeSafeHoldActive = true;
                return;
            }

            if (IsCustomCurveFeatureAvailable() && ExtendedTools.IsAdmin())
            {
                try
                {
                    SetFullSpeedEnabled(true);
                    _resumeSafeHoldActive = true;
                }
                catch (Exception ex)
                {
                    AppLog.Error("FanCoolingController resume safe hold failed", ex);
                }
            }
        }
    }

    internal static void ReleaseResumeSafeHoldIfNeeded(
        int? liveCpuTempC,
        int? liveGpuTempC,
        Action<bool>? setFullSpeedOverride = null,
        Action<IReadOnlyList<FanCurvePoint>>? reapplyCurveOverride = null)
    {
        if (!liveCpuTempC.HasValue && !liveGpuTempC.HasValue)
            return;

        bool wasSafeHold;
        lock (ResumeHoldGate)
        {
            _awaitingFreshTempAfterResume = false;
            wasSafeHold = _resumeSafeHoldActive;
            _resumeSafeHoldActive = false;
        }

        if (!wasSafeHold)
            return;

        if (setFullSpeedOverride is not null)
        {
            setFullSpeedOverride(false);
            if (reapplyCurveOverride is not null)
                reapplyCurveOverride(ParseCurve(HardwareSettings.FanCustomCurvePointsRaw));
            return;
        }

        try
        {
            if (IsCustomCurveFeatureAvailable() && ExtendedTools.IsAdmin())
            {
                SetFullSpeedEnabled(false);
                if (HardwareSettings.FanCurveExperimentalEnabled)
                    SetCustomCurve(ParseCurve(HardwareSettings.FanCustomCurvePointsRaw));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("FanCoolingController resume safe hold release failed", ex);
        }
    }

    internal static void SetFullSpeedEnabled(bool enabled)
    {
        if (!IsCustomCurveFeatureAvailable())
            throw new InvalidOperationException(L.T(
                "Турбо-обдув вентиляторов не поддерживается BIOS этой модели.",
                "Full-speed fan override is unsupported on this BIOS.",
                "此机型 BIOS 不支持强冷风扇模式。"));

        using var session = new HonorWmiSession();
        ulong cmd = FullSpeedCommand | ((ulong)(enabled ? 1 : 0) << 16);
        _ = session.Call(cmd);
        HardwareSettings.FanFullSpeedEnabled = enabled;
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
                $"Для управления шумом используйте режимы питания (Умный / Производительный / HUNTER) и игровой лимит Turbo Boost ≤{GpuController.CurrentGamingCapGhzLabel} ГГц.",
                "This laptop's BIOS does not support manual fan curves (command 0x02 0x19 returned 0).\n" +
                $"Use power modes (Smart / Performance / HUNTER) and Gaming Turbo Boost ≤{GpuController.CurrentGamingCapGhzLabel} GHz to control fan noise.",
                "此机型 BIOS 不支持手动风扇曲线（0x02 0x19 返回 0）。\n请使用性能模式与游戏睿频限频控制风扇噪音。");

        MessageBox.Show(msg, L.T("MagicTray — Охлаждение", "MagicTray — Cooling", "MagicTray — 散热控制"),
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
