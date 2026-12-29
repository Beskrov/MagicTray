// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Text.Json;

namespace MagicTray;

internal readonly record struct PowerConsumerEntry(
    string ProcessName,
    int InstanceCount,
    double CpuPercent,
    string KnownRole);

internal sealed record BatteryPassportEntry(
    DateTime RecordedUtc,
    int FullMwh,
    int DesignedMwh,
    int HealthPercent,
    int? Cycles);

internal sealed record BatteryPassportForecast(
    bool HasEnoughData,
    int? EstimatedDaysTo80Percent,
    int? EstimatedCyclesTo80Percent,
    double? HealthLossPer30Days,
    bool AlreadyBelow80Percent);

/// <summary>
/// On-demand process power consumer sampler using native kernel process times,
/// plus rare atomic Battery Passport wear history (0% idle overhead, never wakes dGPU).
/// </summary>
internal static class BatteryInsightsService
{
    internal const string PassportFileName = "battery_passport_history.json";
    private const int MaxPassportEntries = 365;
    private const int MinCapacityDeltaMwh = 250;

    internal static string PassportPath => AppPaths.GetDataFile(PassportFileName);

    internal static bool ShouldRecordPassportSnapshot(
        IReadOnlyList<BatteryPassportEntry> existing,
        BatteryPassportEntry candidate)
    {
        if (candidate.DesignedMwh <= 0 || candidate.FullMwh <= 0 || candidate.HealthPercent is <= 0 or > 110)
            return false;

        if (existing.Count == 0)
            return true;

        var last = existing[^1];
        if (candidate.RecordedUtc < last.RecordedUtc)
            return false;

        if (candidate.RecordedUtc - last.RecordedUtc >= TimeSpan.FromHours(24))
            return true;

        if (Math.Abs(candidate.FullMwh - last.FullMwh) >= MinCapacityDeltaMwh)
            return true;

        if (candidate.Cycles.HasValue && candidate.Cycles != last.Cycles)
            return true;

        return false;
    }

    internal static IReadOnlyList<BatteryPassportEntry> LoadPassportHistory(string? pathOverride = null)
    {
        try
        {
            string path = pathOverride ?? PassportPath;
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(path, s => !string.IsNullOrWhiteSpace(s));
            if (string.IsNullOrWhiteSpace(json))
                return [];

            var parsed = JsonSerializer.Deserialize<List<BatteryPassportEntry>>(json);
            if (parsed is null || parsed.Count == 0)
                return [];

            return parsed
                .Where(e => e is not null && e.DesignedMwh > 0 && e.FullMwh > 0 && e.HealthPercent is > 0 and <= 110)
                .OrderBy(e => e.RecordedUtc)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    internal static bool TryRecordPassportSnapshot(
        ExtendedTools.BatteryHealthInfo? healthOverride = null,
        DateTime? utcNowOverride = null,
        string? pathOverride = null,
        bool? isPortableOverride = null,
        bool allowWriteInPortable = false)
    {
        // Never silently write host battery wear history onto a portable USB stick (may also be read-only).
        if ((isPortableOverride ?? AppPaths.IsPortable) && !allowWriteInPortable && pathOverride is null)
            return false;

        try
        {
            var health = healthOverride ?? ExtendedTools.BatteryHealthReader.Read();
            if (health is not { DesignedMwh: > 0, FullMwh: > 0 } h)
                return false;

            int healthPct = Math.Clamp(h.HealthPercent, 0, 110);
            if (healthPct <= 0)
                return false;

            var candidate = new BatteryPassportEntry(
                RecordedUtc: (utcNowOverride ?? DateTime.UtcNow).ToUniversalTime(),
                FullMwh: h.FullMwh,
                DesignedMwh: h.DesignedMwh,
                HealthPercent: healthPct,
                Cycles: h.Cycles);

            string path = pathOverride ?? PassportPath;
            var current = LoadPassportHistory(path).ToList();
            if (!ShouldRecordPassportSnapshot(current, candidate))
                return false;

            current.Add(candidate);
            if (current.Count > MaxPassportEntries)
                current = current.TakeLast(MaxPassportEntries).ToList();

            string json = JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = false });
            AtomicFileWriter.WriteAllTextAtomic(path, json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static BatteryPassportForecast ComputeWearForecast(IReadOnlyList<BatteryPassportEntry> history)
    {
        var valid = history
            .Where(e => e is not null && e.DesignedMwh > 0 && e.FullMwh > 0)
            .OrderBy(e => e.RecordedUtc)
            .ToList();

        if (valid.Count == 0)
            return new BatteryPassportForecast(false, null, null, null, false);

        var last = valid[^1];
        double hLast = 100.0 * last.FullMwh / last.DesignedMwh;
        if (hLast <= 80.0)
            return new BatteryPassportForecast(true, 0, 0, null, AlreadyBelow80Percent: true);

        if (valid.Count < 2)
            return new BatteryPassportForecast(false, null, null, null, false);

        var first = valid[0];
        double hFirst = 100.0 * first.FullMwh / first.DesignedMwh;
        double lossPct = hFirst - hLast;
        if (lossPct <= 0.15)
            return new BatteryPassportForecast(false, null, null, null, false);

        double remainingTo80 = hLast - 80.0;
        double elapsedDays = (last.RecordedUtc - first.RecordedUtc).TotalDays;
        int? estDays = null;
        double? lossPer30 = null;
        if (elapsedDays >= 1.0)
        {
            double ratePerDay = lossPct / elapsedDays;
            if (ratePerDay > 0.0001)
            {
                estDays = Math.Clamp((int)Math.Round(remainingTo80 / ratePerDay), 1, 3650);
                lossPer30 = Math.Round(ratePerDay * 30.0, 2);
            }
        }

        int? estCycles = null;
        if (first.Cycles.HasValue && last.Cycles.HasValue && last.Cycles.Value > first.Cycles.Value)
        {
            int deltaCycles = last.Cycles.Value - first.Cycles.Value;
            double ratePerCycle = lossPct / deltaCycles;
            if (ratePerCycle > 0.0001)
                estCycles = Math.Clamp((int)Math.Round(remainingTo80 / ratePerCycle), 1, 5000);
        }

        bool enough = estDays.HasValue || estCycles.HasValue;
        return new BatteryPassportForecast(enough, estDays, estCycles, lossPer30, AlreadyBelow80Percent: false);
    }

    internal static string FormatForecastText(BatteryPassportForecast f)
    {
        if (f.AlreadyBelow80Percent)
        {
            return L.T(
                "Ресурс уже ≤ 80% — батарея выработала основной запас.",
                "Health is already ≤ 80% — main cycle reserve used.",
                "健康度已 ≤ 80% — 主要寿命余量已用尽。");
        }

        if (!f.HasEnoughData)
        {
            return L.T(
                "Копим историю замеров (прогноз до 80% появится после 2+ точек со сдвигом).",
                "Collecting measurement history (80% forecast appears after 2+ changed snapshots).",
                "正在积累测量历史（记录 2 次以上变化后显示 80% 寿命预测）。");
        }

        var parts = new List<string>();
        if (f.EstimatedDaysTo80Percent is { } days)
        {
            if (days >= 45)
            {
                int months = Math.Max(1, (int)Math.Round(days / 30.0));
                parts.Add(L.T($"~{months} мес.", $"~{months} mo", $"约 {months} 个月"));
            }
            else
            {
                parts.Add(L.T($"~{days} дн.", $"~{days} d", $"约 {days} 天"));
            }
        }
        if (f.EstimatedCyclesTo80Percent is { } cycles)
            parts.Add(L.T($"~{cycles} циклов", $"~{cycles} cycles", $"约 {cycles} 次循环"));

        string rate = f.HealthLossPer30Days is > 0.01
            ? L.T($" (−{f.HealthLossPer30Days.Value:0.0}% / 30 дн.)", $" (−{f.HealthLossPer30Days.Value:0.0}% / 30d)", $"（−{f.HealthLossPer30Days.Value:0.0}% / 30天）")
            : "";

        return L.T(
            $"Прогноз до 80%: {string.Join(" • ", parts)}{rate}",
            $"Forecast to 80%: {string.Join(" • ", parts)}{rate}",
            $"距 80% 预计：{string.Join(" • ", parts)}{rate}");
    }

    internal static string BuildChargingHabitTip(
        BatteryProtectionMode? mode,
        int? healthPercent,
        int? batteryTempC,
        bool onAc)
    {
        if (batteryTempC is >= 40)
        {
            return L.T(
                "Совет: батарея тёплая (≥40 °C) — не держите 100% заряд под высокой нагрузкой.",
                "Tip: battery is warm (≥40 °C) — avoid staying at 100% under heavy load.",
                "提示：电池温度较高（≥40 °C），高负载时避免长期保持满电。");
        }

        if (mode is BatteryProtectionMode.Home or BatteryProtectionMode.Office)
        {
            return L.T(
                "Привычка зарядки: ограничение заряда активно — оптимально для работы от сети.",
                "Charging habit: charge limit is active — ideal for plugged-in desk use.",
                "充电建议：已启用充电上限，非常适合长期插电办公。");
        }

        if (onAc && healthPercent is >= 85)
        {
            return L.T(
                "Совет: при частой работе от сети включите лимит 70–90% для замедления износа.",
                "Tip: if mostly plugged in, enable a 70–90% limit to slow wear.",
                "提示：若经常插电使用，建议开启 70–90% 充电上限以减缓老化。");
        }

        return L.T(
            "Совет: старайтесь не разряжать батарею ниже 15–20% и не перегревать ноутбук.",
            "Tip: avoid frequent deep discharges below 15–20% and high heat.",
            "提示：尽量避免频繁电量低于 15–20% 及高温环境。");
    }

    /// <summary>
    /// Тихий страж аномального разряда от батареи (работает поверх существующего редкого опроса,
    /// 0 новых таймеров и 0% лишней нагрузки в простое).
    /// </summary>
    internal sealed class BatteryHighDrainGuard
    {
        internal const double DefaultThresholdWatts = 22.0;
        internal static readonly TimeSpan DefaultSustainedDuration = TimeSpan.FromMinutes(2.5);
        internal static readonly TimeSpan DefaultAlertCooldown = TimeSpan.FromMinutes(50);

        private DateTime? _highDrainSinceUtc;
        private DateTime? _lastAlertUtc;

        internal bool EvaluateSample(
            bool enabled,
            bool isActiveConsoleSession,
            bool onAc,
            bool is3DGameActive,
            double? batteryWatts,
            DateTime nowUtc,
            out double dischargeWatts,
            double thresholdWatts = DefaultThresholdWatts)
        {
            dischargeWatts = 0.0;
            if (!enabled || !isActiveConsoleSession || onAc || is3DGameActive || !batteryWatts.HasValue)
            {
                _highDrainSinceUtc = null;
                return false;
            }

            // Negative battery watts = discharging; handle positive magnitude only when clearly discharging.
            double w = batteryWatts.Value;
            if (w >= -thresholdWatts)
            {
                _highDrainSinceUtc = null;
                return false;
            }

            dischargeWatts = Math.Abs(w);
            if (_lastAlertUtc.HasValue && nowUtc - _lastAlertUtc.Value < DefaultAlertCooldown)
            {
                _highDrainSinceUtc = null;
                return false;
            }

            if (!_highDrainSinceUtc.HasValue)
            {
                _highDrainSinceUtc = nowUtc;
                return false;
            }

            if (nowUtc - _highDrainSinceUtc.Value < DefaultSustainedDuration)
                return false;

            _lastAlertUtc = nowUtc;
            _highDrainSinceUtc = null;
            return true;
        }

        internal static string FormatHighDrainAlertMessage(double dischargeWatts) => L.T(
            $"Высокий разряд от батареи: ~{dischargeWatts:0.0} Вт без 3D-игры.\nНажмите, чтобы проверить фоновые процессы и потребление.",
            $"High battery drain: ~{dischargeWatts:0.0} W with no 3D game running.\nClick to inspect background apps and power draw.",
            $"电池高耗电：非 3D 游戏下约 {dischargeWatts:0.0} W。\n点击排查后台高耗电进程。");
    }

    /// <summary>
    /// Контроль слабого блока питания: единая дедупликация (не чаще 1 раза на одно подключение AC)
    /// для событий прошивки (0x296/0x293/0x2C2) и универсальный фоновый детектор разряда от сети ≥ 60 с.
    /// </summary>
    internal sealed class WeakChargerGuard
    {
        internal const double DefaultMinAcDrainWatts = 1.5;
        // 55 s tolerance ensures a 60 s periodic timer with ~15 ms clock jitter fires cleanly on tick #2 (~1 min).
        internal static readonly TimeSpan DefaultAcDrainDuration = TimeSpan.FromSeconds(55);

        private readonly Lock _gate = new();
        private bool _wasOnAc;
        private bool _alertedThisAcConnection;
        private DateTime? _drainingOnAcSinceUtc;

        internal void OnPowerLineChanged(bool onAc)
        {
            lock (_gate)
            {
                if (!onAc || !_wasOnAc)
                {
                    _alertedThisAcConnection = false;
                    _drainingOnAcSinceUtc = null;
                }
                _wasOnAc = onAc;
            }
        }

        internal bool TryConsumeFirmwareAlert(bool enabled, bool isActiveConsoleSession, bool onAc)
        {
            lock (_gate)
            {
                if (!enabled || !isActiveConsoleSession)
                    return false;
                if (onAc && _alertedThisAcConnection)
                    return false;
                if (onAc)
                {
                    _wasOnAc = true;
                    _alertedThisAcConnection = true;
                }
                return true;
            }
        }

        internal bool EvaluateAcDrainSample(
            bool enabled,
            bool isActiveConsoleSession,
            bool onAc,
            double? batteryWatts,
            DateTime nowUtc,
            out double dischargeWatts,
            double minDrainWatts = DefaultMinAcDrainWatts,
            TimeSpan? sustainedDuration = null)
        {
            dischargeWatts = 0.0;
            lock (_gate)
            {
                if (!onAc)
                {
                    _wasOnAc = false;
                    _alertedThisAcConnection = false;
                    _drainingOnAcSinceUtc = null;
                    return false;
                }

                if (!_wasOnAc)
                {
                    _wasOnAc = true;
                    _alertedThisAcConnection = false;
                    _drainingOnAcSinceUtc = null;
                }

                if (!enabled || !isActiveConsoleSession || _alertedThisAcConnection || !batteryWatts.HasValue)
                {
                    _drainingOnAcSinceUtc = null;
                    return false;
                }

                // Negative battery watts while AC is connected means net battery discharge.
                double w = batteryWatts.Value;
                if (w > -minDrainWatts)
                {
                    _drainingOnAcSinceUtc = null;
                    return false;
                }

                dischargeWatts = Math.Abs(w);
                if (!_drainingOnAcSinceUtc.HasValue)
                {
                    _drainingOnAcSinceUtc = nowUtc;
                    return false;
                }

                var required = sustainedDuration ?? DefaultAcDrainDuration;
                if (nowUtc - _drainingOnAcSinceUtc.Value < required)
                    return false;

                _alertedThisAcConnection = true;
                _drainingOnAcSinceUtc = null;
                return true;
            }
        }

        internal static string FormatAcDrainWeakChargerMessage(double dischargeWatts) => L.T(
            $"Слабый блок питания: батарея разряжается даже от сети (~{dischargeWatts:0.0} Вт). Проверьте мощность зарядки или кабель USB-C.",
            $"Weak charger detected: battery keeps draining while plugged in (~{dischargeWatts:0.0} W). Check charger wattage or USB-C cable.",
            $"检测到弱电源适配器：插电状态下电池仍在耗电（约 {dischargeWatts:0.0} W），请检查充电器功率或 USB-C 线缆。");
    }

    internal static IReadOnlyList<PowerConsumerEntry> ComputeTopConsumers(
        IReadOnlyDictionary<int, (string Name, long TotalTime100ns)> before,
        IReadOnlyDictionary<int, (string Name, long TotalTime100ns)> after,
        long elapsed100ns,
        int logicalProcessors,
        int topCount = 5)
    {
        if (elapsed100ns <= 0 || logicalProcessors <= 0 || topCount <= 0)
            return [];

        double denom = elapsed100ns * (double)logicalProcessors;
        var grouped = new Dictionary<string, (int Count, double CpuPct)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pid, endInfo) in after)
        {
            if (pid == 0)
                continue;
            string name = endInfo.Name?.Trim() ?? string.Empty;
            if (name.Length == 0
                || name.Equals("Idle", StringComparison.OrdinalIgnoreCase)
                || name.Equals("System Idle Process", StringComparison.OrdinalIgnoreCase))
                continue;

            long prevTicks = before.TryGetValue(pid, out var startInfo)
                && string.Equals(startInfo.Name, endInfo.Name, StringComparison.OrdinalIgnoreCase)
                ? startInfo.TotalTime100ns
                : 0;
            long delta = endInfo.TotalTime100ns - prevTicks;
            if (delta <= 0)
                continue;

            double cpuPct = Math.Clamp(delta * 100.0 / denom, 0.0, 100.0);
            if (cpuPct < 0.05)
                continue;

            if (grouped.TryGetValue(name, out var existing))
                grouped[name] = (existing.Count + 1, Math.Min(100.0, existing.CpuPct + cpuPct));
            else
                grouped[name] = (1, cpuPct);
        }

        return grouped
            .OrderByDescending(kv => kv.Value.CpuPct)
            .Take(topCount)
            .Select(kv => new PowerConsumerEntry(
                kv.Key,
                kv.Value.Count,
                Math.Round(kv.Value.CpuPct, 1),
                FanNoiseDiagnosticsService.DescribeKnownProcess(kv.Key)))
            .ToList();
    }

    internal static async Task<IReadOnlyList<PowerConsumerEntry>> SampleTopConsumersAsync(
        int sampleMs = 650,
        int topCount = 5,
        CancellationToken ct = default)
    {
        try
        {
            var before = FanNoiseDiagnosticsService.SampleKernelProcessTimes();
            var sw = Stopwatch.StartNew();
            await Task.Delay(Math.Clamp(sampleMs, 200, 2000), ct).ConfigureAwait(false);
            sw.Stop();
            var after = FanNoiseDiagnosticsService.SampleKernelProcessTimes();
            long elapsed100ns = (long)Math.Round(sw.Elapsed.TotalMilliseconds * 10_000.0);
            return ComputeTopConsumers(before, after, elapsed100ns, Math.Max(1, Environment.ProcessorCount), topCount);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch
        {
            return [];
        }
    }
}
