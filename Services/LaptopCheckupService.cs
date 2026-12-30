// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Management;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal static class BenchmarkGuard
{
    private static int _activeCount;

    internal static bool IsActive => Volatile.Read(ref _activeCount) > 0;
    internal static ThreadExecutionStateCoordinator? ExecutionCoordinator { get; set; }
    internal static Action<bool>? OnActiveChanged { get; set; }

    internal static IDisposable Acquire()
    {
        if (Interlocked.Increment(ref _activeCount) == 1)
        {
            ExecutionCoordinator?.SetHold(
                "benchmark",
                KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired);
            try { OnActiveChanged?.Invoke(true); } catch { }
        }
        return new GuardScope();
    }

    private sealed class GuardScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (Interlocked.Decrement(ref _activeCount) == 0)
            {
                ExecutionCoordinator?.ClearHold("benchmark");
                try { OnActiveChanged?.Invoke(false); } catch { }
            }
        }
    }
}

internal enum BenchmarkHistoryModeFilter
{
    All = 0,
    SingleCore = 1,
    MultiCore = 2,
    DiscreteGpu = 3,
    IntegratedGpu = 4,
    CpuAndGpu = 5
}

internal enum BenchmarkHistoryConditionFilter
{
    All = 0,
    AcOnly = 1,
    BatteryOnly = 2,
    StockOnly = 3,
    OcOnly = 4
}

internal enum BenchmarkHistorySortColumn
{
    Date = 0,
    Mode = 1,
    Score = 2,
    CoolingScore = 3,
    PeakTemp = 4,
    PowerWatts = 5
}

internal sealed record BenchmarkHistoryEntry(
    string Id,
    DateTime CapturedAtUtc,
    string ModelHint,
    ThermalBaselineSlot Slot,
    ThermalLoadProfile LoadProfile,
    bool IsDiscreteGpu,
    int DurationSeconds,
    int? CpuSingleScore,
    int? CpuMultiScore,
    int? CpuScore,
    int? GpuScore,
    int? ComboScore,
    int? CoolingScore,
    int? PeakCpuTempC,
    int? SustainedCpuTempC,
    int? PeakGpuTempC,
    int? AvgGpuTempC,
    double? SustainedCpuWatts,
    double? AvgGpuWatts,
    double? SustainedCpuGhz,
    int? CoolDownDropC,
    bool OnAcPower,
    string PowerModeLabel,
    string VerdictLabel,
    int? MedianGpuClockMhz = null,
    bool GpuOcEnabled = false,
    string? GpuOcLabel = null,
    string? PresetLabel = null,
    string? Note = null,
    int? CpuTurboBoostMode = null,
    int? CpuMaxFreqMhz = null,
    int? CpuMaxThrottlePercent = null,
    int? CpuEppPercent = null,
    int GpuClockLimitMhz = 0,
    int GpuCoreOffsetMhz = 0,
    int GpuMemOffsetMhz = 0,
    int BenchVersion = 0,
    double? PeakCpuWatts = null,
    double? PeakCpuGhz = null,
    double? PeakGpuWatts = null,
    int? PeakGpuClockMhz = null,
    int GpuTotalVramMb = 0,
    string? DisplayOutput = null,
    double? CpuStabilityPercent = null,
    double? GpuStabilityPercent = null,
    int? FanMaxRpm = null,
    string? CpuName = null,
    string? GpuAdapterName = null,
    string? RamSummary = null,
    int GpuSharedVramMb = 0,
    int? InitialCpuTempC = null,
    int? InitialGpuTempC = null,
    double? GpuPowerLimitWatts = null,
    string? SystemFamily = null,
    string? PowerPlanName = null,
    string? GpuDriverVersion = null,
    string? ChargerPowerNote = null,
    double? BatteryDropPct = null,
    double? BatteryDropWh = null,
    int VramAllocatedMb = 0,
    int VramErrorCount = 0,
    ExtendedHardwarePassport? ExtendedPassport = null,
    double? GpuPackageWatts = null,
    string? OnboardDgpu = null,
    string? OnboardDgpuState = null,
    string? IgpuPowerMode = null,
    string? CoolingScope = null,
    int? CombinedCoolingScore = null,
    int? CoolDownCpuC = null,
    int? CoolDownGpuC = null,
    int? Fan1MaxRpm = null,
    int? Fan2MaxRpm = null,
    int? FanPwmMaxPct = null,
    double? CpuBaseGhz = null,
    double? CpuWarmupDropPct = null,
    double? GpuWarmupDropPct = null,
    string[]? CoolingFlags = null,
    int? ComboCpuMedianC = null,
    int? ComboGpuMedianC = null,
    double? ComboCpuAvgW = null,
    double? ComboGpuAvgW = null,
    double? ComboStabilityPct = null,
    int? ComboCoolDownC = null,
    string? AppVersion = null,
    string? IntegritySig = null);

internal enum CheckStepOutcome
{
    NotTested = 0,
    Passed = 1,
    Warning = 2,
    Failed = 3,
    Skipped = 4
}

internal enum ThermalDeltaVerdict
{
    NoBaseline = 0,
    Improved = 1,
    Normal = 2,
    Notice = 3,
    MaintenanceRecommended = 4
}

internal enum ThermalLoadProfile
{
    AllCoreCooling = 0,
    Light = 1,
    GpuD3d11 = 2,
    CpuAndGpu = 3,
    SingleCore = 4
}

internal enum BenchmarkRunMode
{
    SingleCore = 0,
    MultiCore = 1,
    DiscreteGpu = 2,
    IntegratedGpu = 3,
    ComboSequential = 4
}

internal sealed record BenchmarkModeOption(
    BenchmarkRunMode Mode,
    string LabelRu,
    string LabelEn,
    string LabelZh)
{
    internal string GetLabel() => L.T(LabelRu, LabelEn, LabelZh);
    public override string ToString() => GetLabel();
}

internal sealed record CoolingDetailsReport(
    int Score,
    string VerdictLabel,
    IReadOnlyList<(string Label, string Value)> Metrics,
    IReadOnlyList<string> Penalties);

internal enum ThermalBaselineSlot
{
    Cpu = 0,
    Gpu = 1,
    CpuAndGpu = 2
}

internal enum CrossThermalDiagnosisKind
{
    None = 0,
    Healthy = 1,
    CpuInterfaceSuspected = 2,
    GpuInterfaceSuspected = 3,
    GeneralCoolingDustFirst = 4,
    SingleSlotDegraded = 5
}

internal enum ThermalTestPhase
{
    Warmup = 0,
    Measure = 1,
    CoolDown = 2,
    SingleCore = 3
}

internal enum ThermalTestModeTab
{
    Performance = 0,
    CoolingStability = 1
}

internal sealed record PerformanceBenchmarkSummary(
    int? CpuSingleScore,
    int? CpuMultiScore,
    int? CpuScore,
    int? GpuScore,
    int? OverallScore);

internal sealed record ThermalDurationPreset(
    int WarmupSeconds,
    int MeasureSeconds,
    int CoolDownSeconds,
    string LabelRu,
    string LabelEn,
    string LabelZh)
{
    internal string GetLabel() => L.T(LabelRu, LabelEn, LabelZh);
}

internal sealed record ThermalAdviceItem(
    string Found,
    string Meaning,
    string Action,
    StepBadgeLevel Level);

internal sealed record BatteryRecalibrationAssessment(
    bool Suspected,
    IReadOnlyList<string> Reasons)
{
    internal static string Headline => L.T(
        "Возможна раскалибровка контроллера АКБ — выполните полный цикл 100% → 10% → 100%.",
        "Battery gauge recalibration may be needed — run a full 100% → 10% → 100% cycle.",
        "电池电量计可能需要校准 — 建议执行一次完整的 100% → 10% → 100% 充放电循环。");
}

internal sealed record ThermalConditionMismatch(
    bool PowerSourceDiffers,
    bool PowerModeDiffers,
    bool DurationDiffers,
    string BaselinePowerText,
    string CurrentPowerText,
    int BaselineDurationSeconds,
    int CurrentDurationSeconds,
    bool? BaselineOnAcPower = null,
    string? BaselinePowerModeKey = null,
    bool? CurrentOnAcPower = null,
    string? CurrentPowerModeKey = null,
    bool GpuOcDiffers = false,
    bool InitialTempDiffers = false,
    bool? BaselineGpuOcEnabled = null,
    bool? CurrentGpuOcEnabled = null,
    int? BaselineInitialCpuTempC = null,
    int? CurrentInitialCpuTempC = null,
    bool BenchVersionDiffers = false,
    int? BaselineBenchVersion = null,
    int? CurrentBenchVersion = null,
    bool ModelDiffers = false,
    string? BaselineModelHint = null,
    string? CurrentModelHint = null)
{
    internal bool HasAny => PowerSourceDiffers || PowerModeDiffers || DurationDiffers || GpuOcDiffers || InitialTempDiffers || BenchVersionDiffers || ModelDiffers;
    internal bool HasOnlyBenchVersionDiff => BenchVersionDiffers && !PowerSourceDiffers && !PowerModeDiffers && !DurationDiffers && !GpuOcDiffers && !InitialTempDiffers && !ModelDiffers;
}

internal sealed record CrossThermalDiagnosis(
    CrossThermalDiagnosisKind Kind,
    bool CpuDegraded,
    bool GpuDegraded,
    bool CombinedDegraded,
    bool HasCpuComparison,
    bool HasGpuComparison,
    bool HasCombinedComparison,
    bool HasConditionMismatch);

internal sealed class ThermalBaselineStore
{
    public int FormatVersion { get; set; } = 3;
    public ThermalBaselineRecord? Cpu { get; set; }
    public ThermalBaselineRecord? Gpu { get; set; }
    public ThermalBaselineRecord? CpuAndGpu { get; set; }

    internal bool HasAny => Cpu is not null || Gpu is not null || CpuAndGpu is not null;

    internal ThermalBaselineRecord? GetSlot(ThermalBaselineSlot slot) => slot switch
    {
        ThermalBaselineSlot.Gpu => Gpu,
        ThermalBaselineSlot.CpuAndGpu => CpuAndGpu,
        _ => Cpu
    };

    internal void SetSlot(ThermalBaselineSlot slot, ThermalBaselineRecord? record)
    {
        switch (slot)
        {
            case ThermalBaselineSlot.Gpu:
                Gpu = record;
                break;
            case ThermalBaselineSlot.CpuAndGpu:
                CpuAndGpu = record;
                break;
            default:
                Cpu = record;
                break;
        }
    }
}

internal enum CoolingVerdict
{
    Unknown = 0,
    Excellent = 1,
    Normal = 2,
    ThermalThrottling = 3,
    OverheatAutoStop = 4,
    FanAnomaly = 5,
    WeakCharger = 6,
    GpuTdrDetected = 7,
    VramErrorsDetected = 8,
    InterruptedBySuspend = 9
}

/// <summary>
/// Listens for PowerModes.Suspend during an active stress test, immediately cancels linked work,
/// and permanently latches the aborted flag so the test never resumes after wake.
/// </summary>
internal sealed class ThermalSuspendInterruptGuard : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly bool _hookSystemEvents;
    private int _suspended;

    internal ThermalSuspendInterruptGuard(CancellationToken externalToken, bool hookSystemEvents = true)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        _hookSystemEvents = hookSystemEvents;
        if (_hookSystemEvents)
            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
    }

    internal CancellationToken Token => _cts.Token;
    internal bool WasSuspended => Volatile.Read(ref _suspended) == 1;

    internal void HandlePowerMode(PowerModes mode)
    {
        if (mode == PowerModes.Suspend)
        {
            if (Interlocked.Exchange(ref _suspended, 1) == 0)
            {
                try { _cts.Cancel(); } catch { }
            }
        }
        // PowerModes.Resume intentionally never clears _suspended or restarts the test.
    }

    private void OnSystemPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        => HandlePowerMode(e.Mode);

    public void Dispose()
    {
        if (_hookSystemEvents)
            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        _cts.Dispose();
    }
}

internal enum LockRiskLevel
{
    Clean = 0,
    Notice = 1,
    Risk = 2,
    Unknown = 3
}

internal sealed record SystemEventEntry(string ProviderName, int EventId, DateTime? TimeCreated);

internal sealed record SystemStabilitySummary(
    int KernelPower41Count,
    int BugCheck1001Count,
    int WheaLoggerCount,
    DateTime? LastCrashLocal,
    bool ReadSucceeded);

internal sealed record WindowsLocksSummary(
    bool? BitLockerActive,
    bool? SecureBootEnabled,
    bool? MdmEnrolled,
    bool? AutopilotRegistered,
    bool? WindowsActivated,
    LockRiskLevel RiskLevel);

internal sealed record RamModuleInfo(
    ulong CapacityBytes,
    int SpeedMhz,
    int ConfiguredSpeedMhz,
    int SmbiosMemoryType);

internal sealed record RamDetailsSummary(
    double TotalGb,
    int UsedSlots,
    int? TotalSlots,
    string ChannelMode,
    string MemoryType,
    int? SpeedMhz);

internal sealed class PhysicalInspectionChecklist
{
    internal const int TotalItems = 5;
    internal bool ChassisClean { get; set; }
    internal bool HingesOk { get; set; }
    internal bool NoTamperOrLiquid { get; set; }
    internal bool PortsWorking { get; set; }
    internal bool OriginalCharger { get; set; }

    internal int CheckedCount =>
        (ChassisClean ? 1 : 0)
        + (HingesOk ? 1 : 0)
        + (NoTamperOrLiquid ? 1 : 0)
        + (PortsWorking ? 1 : 0)
        + (OriginalCharger ? 1 : 0);
}

internal sealed record ThermalSamplePoint(
    double ElapsedSeconds,
    bool IsCoolDown,
    int? CpuTempC,
    double? CpuWatts,
    double? CpuGhz,
    int? CpuLoadPercent,
    int? Fan1Rpm,
    int? Fan2Rpm,
    int? FanPwmPercent,
    int? RamTempC,
    double? BatteryWatts,
    double InstantMopsPerSec,
    int? GpuTempC = null,
    double? GpuWatts = null,
    double GpuFps = 0.0,
    bool IsWarmup = false,
    bool IsSingleCore = false,
    double GpuWorkUnitsPerSec = 0.0,
    int? GpuClockMhz = null);

internal readonly record struct MetricStats<T>(T Min, T Median, T Max) where T : struct;

internal sealed record ThermalMeasureStats(
    MetricStats<int>? CpuTempC,
    MetricStats<double>? CpuClockGhz,
    MetricStats<double>? CpuPowerWatts,
    MetricStats<int>? GpuTempC,
    MetricStats<int>? GpuClockMhz,
    MetricStats<double>? GpuPowerWatts);

internal readonly record struct ThermalRuntimeAuditSnapshot(
    Guid? ActivePowerSchemeGuid,
    int? CpuBoostMode,
    int? CpuMaxThrottlePercent,
    int? CpuMaxFreqMhz,
    string BiosPowerModeKey,
    bool GpuOffsetsAvailable,
    int GpuCoreOffsetMhz,
    int GpuMemOffsetMhz,
    int? CpuEppPercent = null,
    string? IgpuPowerMode = null,
    bool? OnAcPower = null,
    int? GpuClockLimitMhz = null,
    int? ExternalGpuClockLimitMhz = null,
    int? LiveGpuClockMhz = null);

internal readonly record struct ThermalRuntimeAuditOutcome(
    bool SettingsChangedDuringTest,
    bool DetectedGpuOc,
    int DetectedGpuCoreOffsetMhz,
    int DetectedGpuMemOffsetMhz,
    bool GpuOffsetsVerified = false,
    int DetectedGpuClockLimitMhz = 0);

internal sealed record RamQuickTestResult(
    int TestedMegabytes,
    int ErrorCount,
    double BandwidthGbPerSec,
    double DurationSeconds,
    bool Passed);

internal sealed record SsdSpeedTestResult(
    double ReadSpeedMbPerSec,
    int TestedMegabytes,
    double DurationSeconds,
    bool IsSlowWarning,
    bool SkippedReadOnly,
    string? Note,
    bool IsNvmeDrive,
    string? TestedDriveLetter = null,
    bool UsedBufferedFallback = false);

internal sealed record OverallCheckupVerdict(
    CheckStepOutcome OverallOutcome,
    int CompletedSteps,
    int TotalSteps,
    string Headline);

internal enum StepBadgeLevel
{
    NotTested = 0,
    Normal = 1,
    Warning = 2,
    Risk = 3
}

internal enum CoreCardGroup
{
    SystemSecurity = 0,
    CpuGpuRam = 1,
    StorageSsd = 2,
    BatteryCooling = 3,
    Network = 4
}

internal sealed record CoreGroupEvaluation(
    CoreCardGroup Group,
    StepBadgeLevel Level,
    string SummaryTooltip);

internal sealed record StepTabEvaluation(
    int StepIndex,
    StepBadgeLevel Level,
    string StatusText,
    string? ScoreText,
    string TooltipText);

internal enum ScreenTestPatternKind
{
    Solid = 0,
    Gradient = 1,
    Grid = 2,
    UfoGhosting = 3,
    UfoFrameSkipping = 4,
    UfoMotionClarity = 5
}

internal sealed record ScreenTestModeInfo(
    Color BaseColor,
    ScreenTestPatternKind Kind,
    string TitleRu,
    string TitleEn,
    string TitleZh,
    string HintRu,
    string HintEn,
    string HintZh)
{
    internal string GetTitle() => L.T(TitleRu, TitleEn, TitleZh);
    internal string GetInspectionHint() => L.T(HintRu, HintEn, HintZh);
}

internal sealed record ThermalBaselineRecord(
    DateTime SavedAtUtc,
    string ModelHint,
    int LoadDurationSeconds,
    int? IdleCpuTempC,
    int PeakCpuTempC,
    int? RamPeakTempC,
    int? Fan1MaxRpm,
    int? Fan2MaxRpm,
    bool OnAcPower,
    int? SustainedCpuTempC = null,
    int? CoolDownDropC = null,
    double? AvgCpuWatts = null,
    ThermalLoadProfile LoadProfile = ThermalLoadProfile.AllCoreCooling,
    int? CpuScore = null,
    double? CpuBaseClockGhz = null,
    int? GpuScore = null,
    double? GpuPowerLimitWatts = null,
    string? PowerModeLabel = null,
    double? CpuBaseClockPercent = null,
    int? PeakGpuTempC = null,
    double? AvgGpuWatts = null,
    double? GpuTgpPercent = null,
    int? InitialCpuTempC = null,
    int? InitialGpuTempC = null,
    int? InitialBatteryTempC = null,
    int? AvgGpuTempC = null,
    int? FanPwmMaxPercent = null,
    double? PeakCpuWatts = null,
    double? PeakCpuGhz = null,
    double? SustainedCpuGhz = null,
    int? ComboScore = null,
    int? CoolingScore = null,
    int WarmupDurationSeconds = 0,
    string? SystemProfileName = null,
    bool GpuOcEnabled = false,
    int GpuCoreOffsetMhz = 0,
    int GpuMemOffsetMhz = 0,
    int VramAllocatedMb = 0,
    int VramErrorCount = 0,
    int BenchVersion = 1,
    int? CpuSingleScore = null,
    int? CpuMultiScore = null,
    int? MedianGpuClockMhz = null,
    bool? GpuTargetIsDiscrete = null,
    string? SourceHistoryId = null,
    int? CombinedCoolingScore = null,
    double? ComboCpuAvgW = null,
    double? ComboGpuAvgW = null,
    int? ComboCpuMedianC = null,
    int? ComboGpuMedianC = null,
    string? CoolingScope = null);

internal sealed record ThermalDeltaResult(
    ThermalDeltaVerdict Verdict,
    int PeakDeltaC,
    int? IdleDeltaC,
    ThermalBaselineRecord Baseline,
    int CurrentPeakC,
    int? CurrentIdleC,
    bool? CurrentOnAcPower = null,
    int? GpuPeakDeltaC = null,
    int? CurrentGpuPeakC = null,
    double? CpuScoreDeltaPercent = null,
    double? GpuScoreDeltaPercent = null,
    double? CpuBaseClockDeltaPercent = null,
    double? GpuTgpDeltaPercent = null,
    string? CurrentPowerModeLabel = null,
    int? CurrentDurationSeconds = null,
    ThermalConditionMismatch? ConditionMismatch = null,
    bool IsBetterThanBaseline = false,
    double? ComboWattsDeltaPercent = null,
    double? CurrentComboWatts = null,
    double? BaselineComboWatts = null);

internal sealed record ThermalLoadTestResult(
    int DurationSeconds,
    int? IdleCpuTempC,
    int? PeakCpuTempC,
    int? EndCpuTempC,
    int? RamPeakTempC,
    int? Fan1MaxRpm,
    int? Fan2MaxRpm,
    double ScoreMopsPerSec,
    bool OnAcPower,
    bool BatteryDrainedOnAc,
    int? BatteryDeltaPercent,
    bool CompletedFullDuration,
    int? SustainedCpuTempC = null,
    int? CoolDownEndCpuTempC = null,
    int? CoolDownDropC = null,
    int CoolDownDurationSeconds = 0,
    double? PeakCpuWatts = null,
    double? SustainedCpuWatts = null,
    double? PeakCpuGhz = null,
    double? SustainedCpuGhz = null,
    double? ThroughputDropPercent = null,
    int? FanPwmMaxPercent = null,
    double? MinBatteryWattsOnAc = null,
    bool ThermalAutoStopped = false,
    bool FanAsymmetryDetected = false,
    bool FansNotSpinningUnderLoad = false,
    ThermalLoadProfile LoadProfile = ThermalLoadProfile.AllCoreCooling,
    CoolingVerdict Verdict = CoolingVerdict.Unknown,
    IReadOnlyList<ThermalSamplePoint>? Samples = null,
    int? PeakGpuTempC = null,
    double? AvgGpuFps = null,
    double? GpuThroughputDropPercent = null,
    string? GpuAdapterName = null,
    bool GpuDeviceRemovedTdr = false,
    bool GpuFallbackUnavailable = false,
    string? GpuFallbackReason = null,
    double? CpuBaseClockGhz = null,
    double? CpuBaseClockPercent = null,
    int? CpuScore = null,
    double? AvgGpuWatts = null,
    double? PeakGpuWatts = null,
    double? GpuPowerLimitWatts = null,
    double? GpuTgpPercent = null,
    int? GpuScore = null,
    string? PowerModeLabel = null,
    double? AvgBatteryDischargeWatts = null,
    double? PeakBatteryDischargeWatts = null,
    bool BatteryDropWarning = false,
    int? InitialCpuTempC = null,
    int? InitialGpuTempC = null,
    int? InitialBatteryTempC = null,
    int? AvgGpuTempC = null,
    int? ComboScore = null,
    int? CoolingScore = null,
    int WarmupDurationSeconds = 0,
    string? SystemProfileName = null,
    bool GpuOcEnabled = false,
    int GpuCoreOffsetMhz = 0,
    int GpuMemOffsetMhz = 0,
    bool BatteryRecalibrationSuspected = false,
    int VramAllocatedMb = 0,
    int VramErrorCount = 0,
    int BenchVersion = LaptopCheckupService.CurrentBenchVersion,
    bool? GpuTargetIsDiscrete = null,
    int? CpuSingleScore = null,
    int? CpuMultiScore = null,
    double SingleCoreMopsPerSec = 0.0,
    int GpuRenderWidth = 0,
    int GpuRenderHeight = 0,
    bool InterruptedBySuspend = false,
    string? GpuTdrReason = null,
    bool SettingsChangedDuringTest = false,
    bool WarmupAnomalyDetected = false,
    string? PowerPlanName = null,
    int? CpuTurboBoostMode = null,
    int? CpuMaxThrottlePercent = null,
    int? CpuMaxFreqMhz = null,
    string? GpuDriverVersion = null,
    double? BatteryDropPct = null,
    double? BatteryDropWh = null,
    string? ChargerPowerNote = null,
    string? DisplayOutput = null,
    int? MedianGpuClockMhz = null,
    int? PeakGpuClockMhz = null,
    ThermalMeasureStats? MeasureStats = null,
    int GpuClockLimitMhz = 0,
    int? CpuEppPercent = null,
    int GpuTotalVramMb = 0,
    int GpuSharedVramMb = 0,
    double? GpuPackageWatts = null,
    string? IgpuPowerMode = null,
    double? CpuWarmupDropPercent = null,
    double? GpuWarmupDropPercent = null,
    int? StartBiosPowerModeRawCode = null);

internal sealed record CoolingSummaryInfo(
    int? SplitScore,
    int? CombinedScore,
    string? Scope,
    bool IsPartialSingleChip,
    double? SustainedCombinedWatts = null)
{
    internal int? PrimaryScore => SplitScore ?? CombinedScore;
}

internal sealed record LeaderboardEligibility(
    bool CanSubmit,
    bool IsDesktopBlocked,
    string? Reason);

internal sealed record LeaderboardIssueUrlResult(
    string Url,
    bool PayloadPrefilledInUrl,
    string CompactJson);

internal sealed record LeaderboardSubmissionPayload(
    int BenchVersion,
    string AppVersion,
    string LaptopModel,
    string Cpu,
    string Gpu,
    string GpuType,
    int RamGb,
    string Preset,
    bool OcEnabled,
    int? CpuScore,
    int? GpuScore,
    int? ComboScore,
    int? CoolingScore,
    int? CpuPeakC,
    int? GpuPeakC,
    int VramMb,
    int VramErrors,
    int? CpuSingleScore = null,
    int? CpuMultiScore = null,
    string SystemFamily = "",
    int GpuCoreOffsetMhz = 0,
    int GpuMemOffsetMhz = 0,
    string? RamType = null,
    int? RamMhz = null,
    string? RamChannels = null,
    string? DisplaySpec = null,
    string? SsdModel = null,
    string? OsVersion = null,
    string? GpuDriver = null,
    double? CpuAvgW = null,
    double? GpuAvgW = null,
    int? VbiosTgpW = null,
    int? InitialCpuC = null,
    int? InitialGpuC = null,
    string? PowerPlan = null,
    string? BiosMode = null,
    string? CpuTurboMode = null,
    int? CpuMaxPercent = null,
    int? CpuMaxMhz = null,
    string PowerSource = "AC",
    string? ChargerPowerNote = null,
    double? BatteryDropPct = null,
    double? BatteryDropWh = null,
    string? DisplayOutput = null,
    string[]? Tags = null,
    string? Sig = null,
    int? CpuEppPercent = null,
    int? GpuClockLimitMhz = null,
    int? CpuMedianC = null,
    double? CpuMaxW = null,
    double? CpuMedianGhz = null,
    double? CpuMaxGhz = null,
    int? GpuMedianC = null,
    double? GpuMaxW = null,
    int? GpuMedianMhz = null,
    int? GpuMaxMhz = null,
    int? GpuVramGb = null,
    int? GpuSharedVramGb = null,
    int? CoolDownDropC = null,
    double? CpuStabilityPct = null,
    double? GpuStabilityPct = null,
    string? CpuTopology = null,
    string? RamFormFactor = null,
    string? StorageSummary = null,
    string? PanelInfo = null,
    string? SupportedRefreshRates = null,
    string? BiosVersion = null,
    int? BatteryDesignWh = null,
    string? WifiAdapter = null,
    string? VbsHvci = null,
    double? GpuPkgW = null,
    string? OnboardDgpu = null,
    string? OnboardDgpuState = null,
    string? IgpuPowerMode = null,
    string? CoolingScope = null,
    int? CombinedCoolingScore = null,
    int? CoolDownCpuC = null,
    int? CoolDownGpuC = null,
    int? Fan1MaxRpm = null,
    int? Fan2MaxRpm = null,
    int? FanPwmMaxPct = null,
    double? CpuBaseGhz = null,
    double? CpuWarmupDropPct = null,
    double? GpuWarmupDropPct = null,
    string[]? CoolingFlags = null,
    int? ComboCpuMedianC = null,
    int? ComboGpuMedianC = null,
    double? ComboCpuAvgW = null,
    double? ComboGpuAvgW = null,
    double? ComboStabilityPct = null,
    int? ComboCoolDownC = null);

internal sealed record LaptopCheckupSnapshot(
    DateTime CapturedAtLocal,
    string SystemModel,
    string CpuName,
    string RamSummary,
    string OsSummary,
    string DisplaySummary,
    HardwareHealthCheckService.HealthCheckReport HardwareHealth,
    IReadOnlyList<string> CameraDevices,
    string AudioOutputName,
    string AudioInputName,
    string GpuSummary = "",
    string NetworkSummary = "",
    int? BatteryDesignMwh = null,
    int? BatteryFullMwh = null,
    double? BatteryWatts = null,
    bool CameraSoftMuted = false,
    SystemStabilitySummary? Stability = null,
    WindowsLocksSummary? WindowsLocks = null,
    RamDetailsSummary? RamDetails = null,
    string WifiAdapterName = "",
    WifiLinkQualityInfo? WifiLink = null,
    bool IsLaptop = true,
    string SystemVendor = "",
    string SystemFamily = "",
    string OsVersion = "",
    string IgpuDriverVersion = "",
    string DgpuDriverVersion = "",
    string PowerPlanName = "",
    string BiosModeKey = "",
    int? CpuTurboBoostMode = null,
    int? CpuMaxThrottlePercent = null,
    int? CpuMaxFreqMhz = null,
    string? DisplayOutput = null,
    string? ChargerPowerNote = null,
    int? CpuEppPercent = null,
    ExtendedHardwarePassport? ExtendedPassport = null,
    string? IgpuPowerMode = null);

internal enum ComboCoolingDiagnosisKind
{
    None = 0,
    Healthy = 1,
    SingleChipCpu = 2,
    SingleChipGpu = 3,
    BothChipsDegraded = 4,
    CombinedThermalLimit = 5,
    CombinedPowerBudget = 6
}

internal sealed record ComboCoolingDiagnosis(
    ComboCoolingDiagnosisKind Kind,
    string SummaryRu,
    string SummaryEn,
    string SummaryZh)
{
    internal string GetSummary() => L.T(SummaryRu, SummaryEn, SummaryZh);
}

internal sealed class LaptopCheckupState
{
    internal LaptopCheckupSnapshot Snapshot { get; set; }
    internal CheckStepOutcome ScreenOutcome { get; set; } = CheckStepOutcome.NotTested;
    internal string ScreenNote { get; set; } = "";
    internal string? ScreenTestedDisplayInfo { get; set; }
    internal CheckStepOutcome KeyboardOutcome { get; set; } = CheckStepOutcome.NotTested;
    internal int TestedKeysCount { get; set; }
    internal CheckStepOutcome MediaOutcome { get; set; } = CheckStepOutcome.NotTested;
    internal string MediaNote { get; set; } = "";
    internal ThermalLoadTestResult? ThermalResult { get; set; }
    internal ThermalDeltaResult? ThermalDelta { get; set; }
    internal Dictionary<ThermalBaselineSlot, ThermalLoadTestResult> ThermalSlotResults { get; } = [];
    internal Dictionary<ThermalBaselineSlot, ThermalDeltaResult> ThermalSlotDeltas { get; } = [];
    internal CrossThermalDiagnosis? CrossThermalDiagnosis { get; set; }
    internal ComboCoolingDiagnosis? ComboCoolingDiagnosis { get; set; }
    internal RamQuickTestResult? RamTestResult { get; set; }
    internal SsdSpeedTestResult? SsdSpeedResult { get; set; }
    internal int UsbDetectionsCount { get; set; }
    internal string? LastUsbEventText { get; set; }
    internal PhysicalInspectionChecklist PhysicalInspection { get; } = new();
    internal bool TouchpadMoveOk { get; set; }
    internal bool TouchpadLeftOk { get; set; }
    internal bool TouchpadRightOk { get; set; }
    internal bool TouchpadMiddleOk { get; set; }
    internal bool TouchpadScrollOk { get; set; }
    internal int MouseLeftClicks { get; set; }
    internal int MouseRightClicks { get; set; }
    internal int MouseMiddleClicks { get; set; }
    internal int? MouseMinIntervalMs { get; set; }
    internal string? MouseDoubleClickWarning { get; set; }
    internal string? KeyChatterWarning { get; set; }
    internal int MicPeakPercent { get; set; }
    internal bool MicLoopbackVerified { get; set; }

    internal bool IsTouchpadVerified => TouchpadMoveOk || TouchpadLeftOk || TouchpadRightOk || TouchpadScrollOk;

    internal LaptopCheckupState(LaptopCheckupSnapshot snapshot)
    {
        Snapshot = snapshot;
    }
}

/// <summary>
/// Сервис пошаговой проверки ноутбука перед покупкой/продажей (B2)
/// и эталонного термозамера для оценки пыли и термопасты (B6).
/// Строго без пробуждения спящей dGPU (D3cold) и со строгой санитизацией отчётов.
/// </summary>
internal static partial class LaptopCheckupService
{
    internal const int CurrentBenchVersion = 1;
    internal const string BaselineFileName = "thermal_baseline.json";
    internal const string GitHubRepoUrl = "https://github.com/Beskrov/MagicTray";
    internal const string LeaderboardSiteUrl = "https://beskrov.github.io/MagicTray/";
    private static ulong _cpuAntiDceSink;

    internal static string BaselinePath => AppPaths.GetDataFile(BaselineFileName);

    private static int _ecPollInFlight;

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/\s""'<>|,;]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserProfilePathRegex();

    [GeneratedRegex(@"\\\\[A-Za-z0-9._-]+\\[A-Za-z0-9._$-]+")]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}")]
    private static partial Regex MacAddressRegex();

    [GeneratedRegex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{1,4}:){2,7}[0-9A-Fa-f]{0,4}\b|\b[0-9A-Fa-f]{1,4}::[0-9A-Fa-f:]{0,20}\b")]
    private static partial Regex Ipv6Regex();

    [GeneratedRegex(@"\b(?:Serial\s*Number|SerialNumber|S/N|UUID|Product\s*ID|Service\s*Tag|Asset\s*Tag)(?:\s*[:=#]\s*[^\s,;|<]+|\s+(?=[A-Za-z0-9._-]*\d)[A-Za-z0-9._-]{4,}|\s+[A-Za-z0-9._-]{6,})", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFieldRegex();

    [GeneratedRegex(@"(?:\b(?:v|ver|version|driver|build| bios|rev)\.?\s*)$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPrefixRegex();

    [GeneratedRegex(@"^\d+(?:\.\d+){1,3}$")]
    private static partial Regex PureNumericVersionRegex();

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    private const uint WaveMapper = unchecked((uint)-1);
    private const uint CallbackNull = 0;

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr hwi, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr hwi, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern int waveInStop(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr hwi, ref WAVEHDR pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr hwi);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        byte[]? buffer,
        ref uint bufferSize);

    private static readonly Guid BalancedPowerSchemeGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerfPowerSchemeGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid PowerSaverSchemeGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid UltimatePerfSchemeGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    internal static string SanitizeReportText(
        string? input,
        string? userNameOverride = null,
        string? machineNameOverride = null,
        IEnumerable<string>? extraRedactions = null,
        bool redactMachineName = true)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        string text = input;
        text = UserProfilePathRegex().Replace(text, "[profile]");
        text = UncPathRegex().Replace(text, "[network]");
        text = MacAddressRegex().Replace(text, "[mac]");
        text = Ipv6Regex().Replace(text, "[ip]");
        text = Ipv4Regex().Replace(text, m =>
        {
            int start = Math.Max(0, m.Index - 16);
            string prefix = text[start..m.Index];
            return VersionPrefixRegex().IsMatch(prefix) ? m.Value : "[ip]";
        });
        text = SecretFieldRegex().Replace(text, m =>
        {
            int sep = m.Value.IndexOfAny([':', '=', '#']);
            if (sep > 0)
                return $"{m.Value[..(sep + 1)]} [redacted]";
            int sp = m.Value.LastIndexOf(' ');
            return sp > 0 ? $"{m.Value[..sp]} [redacted]" : "[redacted]";
        });
        text = GuidRegex().Replace(text, "[id]");

        string user = userNameOverride ?? Environment.UserName;
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 2)
            text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(user)}(?![\w])", "[user]", RegexOptions.IgnoreCase);

        if (redactMachineName)
        {
            string machine = machineNameOverride ?? Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(machine) && machine.Length >= 2)
                text = Regex.Replace(text, $@"(?<![\w]){Regex.Escape(machine)}(?![\w])", "[device]", RegexOptions.IgnoreCase);
        }

        if (extraRedactions is not null)
        {
            foreach (string raw in extraRedactions)
            {
                if (!string.IsNullOrWhiteSpace(raw) && raw.Length >= 3)
                    text = text.Replace(raw.Trim(), "[redacted]", StringComparison.OrdinalIgnoreCase);
            }
        }

        return text;
    }

    /// <summary>
    /// Очищает заводские строки железа (SMBIOS-модель, семейство, плата, CPU, GPU, SSD, Wi-Fi):
    /// полностью вырезает все реальные личные данные (имя пользователя, пути C:\Users\..., серийники, GUID, MAC, IP),
    /// но НЕ применяет замену Environment.MachineName → [device], поскольку Windows никогда не пишет имя ПК
    /// в заводские поля железа, а совпадение возможно только если пользователь назвал ПК в честь модели ноутбука.
    /// </summary>
    internal static string SanitizeHardwareIdentity(string? input, string? userNameOverride = null, string? machineNameOverride = null)
        => SanitizeReportText(
            input,
            userNameOverride: userNameOverride,
            machineNameOverride: null,
            extraRedactions: null,
            redactMachineName: false);

    internal static string SanitizeDriverVersion(
        string? raw,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        string trimmed = raw.Trim();
        if (PureNumericVersionRegex().IsMatch(trimmed))
            return trimmed;
        return SanitizeReportText(trimmed, userNameOverride, machineNameOverride);
    }

    internal static async Task<bool> TryRefreshEcSensorsForCheckupAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return false;

        try
        {
            Task<bool> work = ExtendedTools.IsAdmin()
                ? Task.Run(() =>
                {
                    try
                    {
                        HardwareSensorController.ReadAndStore("checkup-" + Guid.NewGuid().ToString("N"));
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }, CancellationToken.None)
                : PrivilegedHardware.TryReadSensorsSilentlyAsync();

            var completed = await Task.WhenAny(work, Task.Delay(2000, ct)).ConfigureAwait(false);
            if (completed == work)
                return await work.ConfigureAwait(false);
        }
        catch { }
        return false;
    }

    internal static string NormalizeSmbiosLabel(string? raw, string? userNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        string s = raw.Trim();
        if (s.Equals("Default string", StringComparison.OrdinalIgnoreCase)
            || s.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase)
            || s.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Not Specified", StringComparison.OrdinalIgnoreCase)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            || s.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            || s.Equals("System Family", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        return SanitizeReportText(s, userNameOverride: userNameOverride, machineNameOverride: null, extraRedactions: null, redactMachineName: false).Trim();
    }

    internal static string FormatModelWithFamily(string? model, string? systemFamily)
    {
        string m = (model ?? string.Empty).Trim();
        string fam = NormalizeSmbiosLabel(systemFamily);
        if (string.IsNullOrWhiteSpace(fam))
            return m;
        if (string.IsNullOrWhiteSpace(m))
            return fam;
        if (m.Contains(fam, StringComparison.OrdinalIgnoreCase))
            return m;
        return $"{fam} ({m})";
    }

    internal static string ReadFastBiosModelFromRegistry()
    {
        try
        {
            string? product = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", ""))?.Trim();
            string cleanProduct = NormalizeSmbiosLabel(product);
            if (!string.IsNullOrWhiteSpace(cleanProduct))
                return cleanProduct;
            string? family = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemFamily", ""))?.Trim();
            string cleanFamily = NormalizeSmbiosLabel(family);
            if (!string.IsNullOrWhiteSpace(cleanFamily))
                return cleanFamily;
        }
        catch { }
        return string.Empty;
    }

    internal static string ReadHardwareModelPreferred(
        SmbiosIdentity? smbiosOverride = null,
        Func<string>? registryFallback = null)
    {
        var rsmb = smbiosOverride ?? HardwareCapabilities.TryReadSmbiosIdentity();
        string cleanProduct = NormalizeSmbiosLabel(rsmb?.ProductName);
        if (!string.IsNullOrWhiteSpace(cleanProduct))
            return cleanProduct;
        string cleanFamily = NormalizeSmbiosLabel(rsmb?.Family);
        if (!string.IsNullOrWhiteSpace(cleanFamily))
            return cleanFamily;
        return (registryFallback ?? ReadFastBiosModelFromRegistry)();
    }

    internal static LaptopCheckupSnapshot CreateInitialPlaceholderSnapshot(
        HardwareProfile? hwOverride = null,
        Func<string?>? displayOutputProvider = null)
    {
        var hw = hwOverride ?? HardwareCapabilities.Current;
        string model = hwOverride is not null
            ? NormalizeSmbiosLabel(hw.ModelName)
            : ReadHardwareModelPreferred();
        if (string.IsNullOrWhiteSpace(model))
            model = NormalizeSmbiosLabel(hw.ModelName);
        if (string.IsNullOrWhiteSpace(model))
            model = ReadFastBiosModelFromRegistry();
        if (string.IsNullOrWhiteSpace(model))
            model = "Windows Laptop";

        string cpu = string.IsNullOrWhiteSpace(hw.CpuName) ? "CPU" : SanitizeHardwareIdentity(hw.CpuName.Trim());
        string family = NormalizeSmbiosLabel(hw.SystemFamily);
        string? displayOutput = null;
        try
        {
            displayOutput = displayOutputProvider is not null
                ? displayOutputProvider()
                : GpuController.QueryActiveDisplayOutputSummary();
        }
        catch { }

        return new LaptopCheckupSnapshot(
            CapturedAtLocal: DateTime.Now,
            SystemModel: model,
            CpuName: cpu,
            RamSummary: "—",
            OsSummary: $"Windows (build {Environment.OSVersion.Version.Build})",
            DisplaySummary: "—",
            HardwareHealth: new HardwareHealthCheckService.HealthCheckReport(null, null, null, null, null, null, null, null, null, GpuController.DgpuPowerState.Unknown, [], []),
            CameraDevices: [],
            AudioOutputName: "—",
            AudioInputName: "—",
            SystemFamily: family,
            DisplayOutput: displayOutput);
    }

    internal static LaptopCheckupSnapshot CaptureSystemSnapshot()
        => CaptureSystemSnapshotAsync().GetAwaiter().GetResult();

    internal static async Task<LaptopCheckupSnapshot> CaptureSystemSnapshotAsync(CancellationToken ct = default)
    {
        var ecTask = TryRefreshEcSensorsForCheckupAsync(ct);
        var healthTask = Task.Run(HardwareHealthCheckService.CaptureReport, CancellationToken.None);
        var camTask = Task.Run(ReadCameraDeviceNames, CancellationToken.None);
        var netTask = Task.Run(ReadNetworkSummaryAndWifi, CancellationToken.None);
        var wifiLinkTask = Task.Run(WifiToggleController.TryGetWifiLinkQuality, CancellationToken.None);
        var batInfoTask = Task.Run(ExtendedTools.BatteryHealthReader.Read, CancellationToken.None);
        var batWattsTask = Task.Run(DiagnosticsService.ReadBatteryPowerWatts, CancellationToken.None);
        var stabTask = Task.Run(ReadSystemStability30Days, CancellationToken.None);
        var locksTask = Task.Run(ReadWindowsLocksStatus, CancellationToken.None);
        var ramTask = Task.Run(ReadRamDetails, CancellationToken.None);
        var audioTask = Task.Run(() => (
            Out: ReadDefaultAudioName(CoreAudio.DataFlowRender),
            In: ReadDefaultAudioName(CoreAudio.DataFlowCapture)), CancellationToken.None);
        var camMuteTask = Task.Run(() =>
        {
            try { return CameraMuteController.IsCameraOff(); }
            catch { return false; }
        }, CancellationToken.None);

        await Task.WhenAll(ecTask, healthTask, camTask, netTask, wifiLinkTask, batInfoTask, batWattsTask, stabTask, locksTask, ramTask, audioTask, camMuteTask)
            .ConfigureAwait(false);

        var hw = HardwareCapabilities.Current;
        var rsmb = HardwareCapabilities.TryReadSmbiosIdentity();
        string model = ReadHardwareModelPreferred(rsmb, () => string.IsNullOrWhiteSpace(hw.ModelName) ? "Windows Laptop" : hw.ModelName.Trim());
        if (string.IsNullOrWhiteSpace(model))
            model = string.IsNullOrWhiteSpace(hw.ModelName) ? "Windows Laptop" : hw.ModelName.Trim();
        string cpu = string.IsNullOrWhiteSpace(hw.CpuName) ? "CPU" : hw.CpuName.Trim();
        var ramDetails = await ramTask.ConfigureAwait(false);
        string ram = ramDetails is not null ? FormatRamSummary(ramDetails) : ReadTotalRamSummary();
        string display = BuildDisplaySummary();
        var health = await healthTask.ConfigureAwait(false);

        if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var freshSnap))
        {
            bool stale = DiagnosticsService.IsThermalSampleStaleAfterResume(freshSnap.SampledAt);
            health = health with
            {
                CpuTempC = (!stale ? freshSnap.CpuTemperature : null) ?? health.CpuTempC,
                RamTempC = (!stale ? freshSnap.RamTemperature : null) ?? health.RamTempC,
                BatteryTempC = (!stale ? freshSnap.BatteryTemperature : null) ?? health.BatteryTempC,
                Fan1Rpm = freshSnap.Fan1Rpm ?? health.Fan1Rpm,
                Fan2Rpm = freshSnap.Fan2Rpm ?? health.Fan2Rpm,
                FanPwmPercent = freshSnap.FanPwmDutyPercent ?? health.FanPwmPercent
            };
        }

        var batInfo = await batInfoTask.ConfigureAwait(false);
        var audio = await audioTask.ConfigureAwait(false);
        var (netSummary, wifiModel) = await netTask.ConfigureAwait(false);
        string gpuSummary = BuildGpuSummaryNoDgpuWake();
        string sysVendor = !string.IsNullOrWhiteSpace(rsmb?.Manufacturer) ? rsmb.Value.Manufacturer : "";
        if (string.IsNullOrWhiteSpace(sysVendor))
        {
            try
            {
                sysVendor = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", ""))?.Trim() ?? "";
            }
            catch { }
        }
        var chassisTypes = ReadSmbiosChassisTypes();
        bool hasInternalBattery = (batInfo?.DesignedMwh is > 0)
            || (SystemInformation.PowerStatus.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery);
        bool isLaptop = IsLaptopFormFactor(hasInternalBattery, chassisTypes);
        bool isOnAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        string osVersion = ReadShortOsVersion();
        var (igpuDriver, dgpuDriver) = ReadGpuDriversPassiveFromRegistry();
        var cpuAudit = GpuController.ReadCpuPowerAuditState(isOnAc);
        string powerPlanName = ResolvePowerPlanName(cpuAudit.ActiveSchemeGuid) ?? "";
        string biosModeKey = CaptureCurrentPowerModeKey();
        string? displayOutput = GpuController.QueryActiveDisplayOutputSummary();
        var extendedPassport = await Task.Run(() => HardwarePassportCollector.CollectPassivePassport(
            ramDetails,
            health.Disks,
            batInfo?.DesignedMwh,
            wifiModel,
            display), CancellationToken.None).ConfigureAwait(false);

        return new LaptopCheckupSnapshot(
            CapturedAtLocal: DateTime.Now,
            SystemModel: SanitizeHardwareIdentity(model),
            CpuName: SanitizeHardwareIdentity(cpu),
            RamSummary: ram,
            OsSummary: $"Windows (build {Environment.OSVersion.Version.Build})",
            DisplaySummary: display,
            HardwareHealth: health,
            CameraDevices: await camTask.ConfigureAwait(false),
            AudioOutputName: SanitizeReportText(audio.Out),
            AudioInputName: SanitizeReportText(audio.In),
            GpuSummary: SanitizeHardwareIdentity(gpuSummary),
            NetworkSummary: SanitizeReportText(netSummary),
            BatteryDesignMwh: batInfo?.DesignedMwh,
            BatteryFullMwh: batInfo?.FullMwh,
            BatteryWatts: await batWattsTask.ConfigureAwait(false),
            CameraSoftMuted: await camMuteTask.ConfigureAwait(false),
            Stability: await stabTask.ConfigureAwait(false),
            WindowsLocks: await locksTask.ConfigureAwait(false),
            RamDetails: ramDetails,
            WifiAdapterName: SanitizeHardwareIdentity(wifiModel),
            WifiLink: await wifiLinkTask.ConfigureAwait(false),
            IsLaptop: isLaptop,
            SystemVendor: SanitizeHardwareIdentity(sysVendor),
            SystemFamily: NormalizeSmbiosLabel(hw.SystemFamily),
            OsVersion: osVersion,
            IgpuDriverVersion: igpuDriver ?? "",
            DgpuDriverVersion: dgpuDriver ?? "",
            PowerPlanName: powerPlanName,
            BiosModeKey: biosModeKey,
            CpuTurboBoostMode: cpuAudit.BoostMode,
            CpuMaxThrottlePercent: cpuAudit.MaxThrottlePercent,
            CpuMaxFreqMhz: cpuAudit.MaxFreqMhz,
            DisplayOutput: displayOutput,
            CpuEppPercent: cpuAudit.PerfEppPercent,
            ExtendedPassport: extendedPassport,
            IgpuPowerMode: FormatIgpuPowerMode(cpuAudit.IgpuPowerMode));
    }

    internal static string FormatShortOsVersion(int buildNumber, string? displayVersion)
    {
        string osName = buildNumber >= 22000 ? "Windows 11" : "Windows 10";
        string ver = displayVersion?.Trim() ?? "";
        if (string.IsNullOrEmpty(ver))
        {
            ver = buildNumber switch
            {
                >= 26200 => "25H2",
                >= 26100 => "24H2",
                >= 22631 => "23H2",
                >= 22621 => "22H2",
                >= 22000 => "21H2",
                >= 19045 => "22H2",
                >= 19044 => "21H2",
                _ => ""
            };
        }
        return string.IsNullOrEmpty(ver) ? $"{osName} (build {buildNumber})" : $"{osName} {ver}";
    }

    private static string ReadShortOsVersion()
    {
        int build = Environment.OSVersion.Version.Build;
        string? displayVersion = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is not null)
            {
                string? bStr = key.GetValue("CurrentBuildNumber")?.ToString();
                if (int.TryParse(bStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int regBuild) && regBuild > 0)
                    build = regBuild;
                displayVersion = key.GetValue("DisplayVersion")?.ToString();
                if (string.IsNullOrWhiteSpace(displayVersion))
                    displayVersion = key.GetValue("ReleaseId")?.ToString();
            }
        }
        catch { }
        return FormatShortOsVersion(build, displayVersion);
    }

    internal static string? FormatGpuDriverVersion(string? rawVersion, bool isNvidia)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
            return null;
        string trimmed = rawVersion.Trim();
        if (isNvidia)
        {
            var m = Regex.Match(trimmed, @"^\d+\.\d+\.(\d+)\.(\d{4})$");
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int third) && third >= 10)
            {
                int tail = (third % 10) * 10000 + int.Parse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                return $"{tail / 100}.{tail % 100:D2}";
            }
        }
        return trimmed;
    }

    private static (string? IgpuDriver, string? DgpuDriver) ReadGpuDriversPassiveFromRegistry()
    {
        string? igpu = null;
        string? dgpu = null;
        try
        {
            const string classPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var root = Registry.LocalMachine.OpenSubKey(classPath);
            if (root is null)
                return (null, null);

            foreach (string subName in root.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsAsciiDigit))
                    continue;
                using var sub = root.OpenSubKey(subName);
                if (sub is null)
                    continue;
                string desc = sub.GetValue("DriverDesc")?.ToString()?.Trim() ?? "";
                string prov = sub.GetValue("ProviderName")?.ToString()?.Trim() ?? "";
                string ver = sub.GetValue("DriverVersion")?.ToString()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(ver))
                    continue;

                bool isNvidia = prov.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                || desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                || desc.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                                || desc.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                                || desc.Contains("GTX", StringComparison.OrdinalIgnoreCase);
                bool isIntel = prov.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                               || desc.Contains("Intel", StringComparison.OrdinalIgnoreCase);
                bool isAmd = prov.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                             || prov.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase)
                             || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase);

                if (isNvidia)
                {
                    dgpu ??= FormatGpuDriverVersion(ver, isNvidia: true);
                }
                else if (isAmd && Regex.IsMatch(desc, @"\bRX\s*\d{3,4}", RegexOptions.IgnoreCase))
                {
                    dgpu ??= FormatGpuDriverVersion(ver, isNvidia: false);
                }
                else if (isIntel && Regex.IsMatch(desc, @"\bArc\s+[AB]\d{3}", RegexOptions.IgnoreCase))
                {
                    dgpu ??= FormatGpuDriverVersion(ver, isNvidia: false);
                }
                else if (isIntel || isAmd)
                {
                    igpu ??= FormatGpuDriverVersion(ver, isNvidia: false);
                }
            }
        }
        catch { }
        return (igpu, dgpu);
    }

    internal static string? ResolvePowerPlanName(Guid? schemeGuid)
    {
        if (!schemeGuid.HasValue || schemeGuid.Value == Guid.Empty)
            return null;
        Guid g = schemeGuid.Value;
        if (g == BalancedPowerSchemeGuid) return "Balanced";
        if (g == HighPerfPowerSchemeGuid) return "High Performance";
        if (g == PowerSaverSchemeGuid) return "Power Saver";
        if (g == UltimatePerfSchemeGuid) return "Ultimate Performance";

        try
        {
            uint size = 0;
            _ = PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size is >= 2 and <= 1024)
            {
                byte[] buf = new byte[size];
                if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) == 0 && size >= 2)
                {
                    string raw = Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0').Trim();
                    string clean = SanitizeReportText(raw).Trim();
                    if (!string.IsNullOrWhiteSpace(clean) && !clean.Contains("[id]", StringComparison.Ordinal))
                    {
                        string canonical = NormalizeCanonicalPowerPlanName(clean) ?? clean;
                        return canonical.Length > 48 ? canonical[..48].TrimEnd() : canonical;
                    }
                }
            }
        }
        catch { }
        return "Custom";
    }

    internal static string? NormalizeCanonicalPowerPlanName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return null;

        string s = rawName.Trim();
        if (s.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Сбалансированная", StringComparison.OrdinalIgnoreCase)
            || s.Equals("平衡", StringComparison.Ordinal))
            return "Balanced";

        if (s.Equals("High Performance", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Высокая производительность", StringComparison.OrdinalIgnoreCase)
            || s.Equals("高性能", StringComparison.Ordinal))
            return "High Performance";

        if (s.Equals("Power Saver", StringComparison.OrdinalIgnoreCase)
            || s.Equals("PowerSave", StringComparison.OrdinalIgnoreCase)
            || s.Equals("PowerSaver", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Экономия энергии", StringComparison.OrdinalIgnoreCase)
            || s.Equals("节能", StringComparison.Ordinal))
            return "Power Saver";

        if (s.Equals("Ultimate Performance", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Максимальная производительность", StringComparison.OrdinalIgnoreCase)
            || s.Equals("卓越性能", StringComparison.Ordinal))
            return "Ultimate Performance";

        return s;
    }

    internal static string? FormatCpuTurboMode(int? boostMode) => boostMode switch
    {
        0 => "Disabled",
        1 => "Enabled",
        2 => "Aggressive",
        3 => "Efficient Enabled",
        4 => "Efficient Aggressive",
        5 => "Aggressive At Guaranteed",
        6 => "Efficient Aggressive At Guaranteed",
        _ => null
    };

    internal static string? FormatIgpuPowerMode(GpuController.IntegratedGpuPowerMode? mode) => mode switch
    {
        GpuController.IntegratedGpuPowerMode.MaxBattery => "Power Saving",
        GpuController.IntegratedGpuPowerMode.Balanced => "Balanced",
        GpuController.IntegratedGpuPowerMode.MaxPerformance => "Max Performance",
        _ => null
    };

    internal static string? FormatIgpuPowerModeLocalized(string? raw, bool compact = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return raw.Trim() switch
        {
            "Power Saving" => compact ? L.T("Экон.", "Eco", "节能") : L.T("Экономия", "Power Saving", "节能"),
            "Balanced" => compact ? L.T("Баланс", "Bal.", "平衡") : L.T("Баланс", "Balanced", "平衡"),
            "Max Performance" => compact ? L.T("Произв.", "Perf.", "高能") : L.T("Производительность", "Max Performance", "高性能"),
            _ => raw.Trim()
        };
    }

    internal static string? FormatCpuTurboModeLocalized(int? boostMode) => boostMode switch
    {
        0 => L.T("Выкл.", "Off", "关闭"),
        1 or 2 or 5 => L.T("Полный", "Full", "全开"),
        3 or 4 or 6 => L.T("Мягкий (Efficient)", "Efficient", "高效节能"),
        _ => null
    };

    internal static string? NormalizeLeaderboardRamChannels(RamDetailsSummary? rd)
    {
        if (rd is null || string.IsNullOrWhiteSpace(rd.ChannelMode))
            return null;
        string m = rd.ChannelMode;
        if (m.Contains("Quad", StringComparison.OrdinalIgnoreCase))
            return "Quad";
        if (m.Contains("Dual", StringComparison.OrdinalIgnoreCase))
            return "Dual";
        if (m.Contains("Single", StringComparison.OrdinalIgnoreCase))
            return "Single";
        return null;
    }

    internal static string? FormatLeaderboardDisplaySpec(string? displaySummary)
    {
        if (string.IsNullOrWhiteSpace(displaySummary))
            return null;
        string first = displaySummary.Split(',', 2)[0].Trim();
        var m = Regex.Match(first, @"(\d{3,5})\s*[×xX]\s*(\d{3,5})(?:\s*@\s*(\d{2,4})\s*Hz)?", RegexOptions.IgnoreCase);
        if (!m.Success)
            return null;
        string res = $"{m.Groups[1].Value}x{m.Groups[2].Value}";
        return m.Groups[3].Success ? $"{res}@{m.Groups[3].Value}Hz" : res;
    }

    internal static string? BuildLeaderboardSsdModel(
        IReadOnlyList<HardwareHealthCheckService.DiskStatus>? disks,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (disks is null || disks.Count == 0)
            return null;

        var candidates = disks
            .Where(d => !string.Equals(d.BusType, "USB", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(d.Model))
            .ToList();
        if (candidates.Count == 0)
            return null;

        var chosen = candidates.FirstOrDefault(d => string.Equals(d.BusType, "NVMe", StringComparison.OrdinalIgnoreCase))
                     ?? candidates.FirstOrDefault(d => string.Equals(d.BusType, "SATA", StringComparison.OrdinalIgnoreCase))
                     ?? candidates[0];

        string model = chosen.Model.Trim();
        model = Regex.Replace(model, @"\\\\\.\\PhysicalDrive\d+", "", RegexOptions.IgnoreCase);
        model = Regex.Replace(model, @"\\Device\\[A-Za-z0-9_\\-]+", "", RegexOptions.IgnoreCase);
        model = Regex.Replace(model, @"\b[A-Za-z]:\\[^\s,;]+", "", RegexOptions.IgnoreCase);
        // Strip explicit serial-number fields before general sanitization so "S/N: ..." doesn't leave a dangling "S/N"
        // and compact SSD model codes like "SN740" / "SN850X" are preserved intact.
        model = Regex.Replace(model, @"\b(?:S/N|Serial(?:\s+Number)?|SerialNumber)\s*[:=#-]?\s*[A-Za-z0-9._-]+", "", RegexOptions.IgnoreCase);
        model = Regex.Replace(model, @"\bSN\s*[:=#-]\s*[A-Za-z0-9._-]+", "", RegexOptions.IgnoreCase);
        model = Regex.Replace(model, @"#[A-Za-z0-9]{8,}\b", "");
        model = Regex.Replace(model, @"_[0-9A-Fa-f]{12,}\b", "");
        model = SanitizeHardwareIdentity(model, userNameOverride, machineNameOverride);
        model = Regex.Replace(model, @"\[(?:redacted|id|profile|network|mac|user|device)\]", "", RegexOptions.IgnoreCase);
        model = Regex.Replace(model, @"\s+", " ").Trim(' ', '-', '_', ',', ';', ':');
        if (string.IsNullOrWhiteSpace(model))
            return null;

        if (chosen.BusType is "NVMe" or "SATA"
            && !model.Contains(chosen.BusType, StringComparison.OrdinalIgnoreCase))
        {
            model = $"{model} ({chosen.BusType})";
        }
        return model.Length > 80 ? model[..80].TrimEnd() : model;
    }

    internal static bool IsLaptopFormFactor(bool hasInternalBattery, IReadOnlyCollection<ushort>? smbiosChassisTypes)
    {
        if (smbiosChassisTypes is { Count: > 0 })
        {
            foreach (ushort t in smbiosChassisTypes)
            {
                if (t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32)
                    return true;
            }
            foreach (ushort t in smbiosChassisTypes)
            {
                if (t is 3 or 4 or 5 or 6 or 7 or 13 or 15 or 17 or 23 or 24 or 35 or 36)
                    return false;
            }
        }
        return hasInternalBattery;
    }

    private static ushort[] ReadSmbiosChassisTypes()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    if (obj["ChassisTypes"] is ushort[] arr && arr.Length > 0)
                        return arr;
                    if (obj["ChassisTypes"] is Array generic && generic.Length > 0)
                    {
                        var list = new List<ushort>(generic.Length);
                        foreach (object? item in generic)
                        {
                            if (item is not null)
                                list.Add(Convert.ToUInt16(item, CultureInfo.InvariantCulture));
                        }
                        if (list.Count > 0)
                            return [.. list];
                    }
                }
            }
        }
        catch { }
        return [];
    }

    private static string BuildGpuSummaryNoDgpuWake()
    {
        var hw = HardwareCapabilities.Current;
        string baseIgpu = hw.IgpuVendor switch
        {
            IntegratedGpuVendor.Intel => "Intel Arc/UHD",
            IntegratedGpuVendor.Amd => "AMD Radeon",
            _ => L.T("Встроенная графика", "Integrated GPU", "集成显卡")
        };
        string igpu = hw.IgpuVendor is IntegratedGpuVendor.Intel or IntegratedGpuVendor.Amd
            ? HardwarePassportCollector.ResolveExactIntegratedGpuName(baseIgpu, hw.CpuName)
            : baseIgpu;

        if (!hw.HasDiscreteNvidiaGpu)
            return igpu;

        string dgpuName = string.IsNullOrWhiteSpace(hw.DiscreteGpuName) ? "NVIDIA dGPU" : hw.DiscreteGpuName.Trim();
        var state = GpuController.GetDgpuPowerState();
        string stateText = state switch
        {
            GpuController.DgpuPowerState.Sleeping => L.T("глубокий сон", "deep sleep", "深度休眠"),
            GpuController.DgpuPowerState.Disabled => L.T("откл.", "disabled", "已禁用"),
            GpuController.DgpuPowerState.Active => L.T("активна", "active", "运行中"),
            GpuController.DgpuPowerState.NotPresent => L.T("нет", "not present", "未检测到"),
            _ => L.T("пассивный режим", "passive", "被动")
        };
        return $"{igpu} + {dgpuName} ({stateText})";
    }

    internal static LaptopCheckupSnapshot CreateSyntheticSnapshotForTest()
    {
        var health = new HardwareHealthCheckService.HealthCheckReport(
            BatteryHealthPercent: 86,
            BatteryCycles: 184,
            BatteryTempC: 29,
            LastCalibrationUtc: null,
            CpuTempC: 48,
            RamTempC: 40,
            Fan1Rpm: 1650,
            Fan2Rpm: 1580,
            FanPwmPercent: 28,
            DgpuState: GpuController.DgpuPowerState.Sleeping,
            Disks: [new HardwareHealthCheckService.DiskStatus("NVMe SSD 1TB", "OK", false, "98% health, 38°C", "NVMe")],
            DeviceErrors: []);

        var ramDetails = new RamDetailsSummary(16.0, 2, 2, "Dual Channel", "DDR5", 5600);
        return new LaptopCheckupSnapshot(
            CapturedAtLocal: new DateTime(2026, 12, 20, 12, 0, 0),
            SystemModel: "Sample Laptop Pro",
            CpuName: "Sample Multi-Core CPU",
            RamSummary: FormatRamSummary(ramDetails),
            OsSummary: "Windows (build 26100)",
            DisplaySummary: "2560×1600 @ 120 Hz",
            HardwareHealth: health,
            CameraDevices: ["Integrated Camera"],
            AudioOutputName: "Speakers",
            AudioInputName: "Microphone Array",
            GpuSummary: "Intel Arc/UHD + Sample dGPU (D3cold)",
            NetworkSummary: "Intel Wi-Fi 6E AX211 • Bluetooth 5.3",
            BatteryDesignMwh: 75000,
            BatteryFullMwh: 64500,
            BatteryWatts: 0.0,
            CameraSoftMuted: false,
            Stability: new SystemStabilitySummary(0, 0, 0, null, true),
            WindowsLocks: new WindowsLocksSummary(false, true, false, false, true, LockRiskLevel.Clean),
            RamDetails: ramDetails,
            WifiAdapterName: "Intel Wi-Fi 6E AX211",
            WifiLink: new WifiLinkQualityInfo(true, true, 88, "5 GHz", 36, 866, 866),
            OsVersion: "Windows 11 24H2",
            IgpuDriverVersion: "32.0.101.6078",
            DgpuDriverVersion: "566.14",
            PowerPlanName: "Balanced",
            BiosModeKey: "HUNTER",
            CpuTurboBoostMode: 2,
            CpuMaxThrottlePercent: 100,
            CpuMaxFreqMhz: 0,
            DisplayOutput: "Internal (iGPU)",
            ExtendedPassport: new ExtendedHardwarePassport(
                CpuTopology: "16C / 22T",
                RamFormFactor: "SO-DIMM (2/2)",
                StorageSummary: "NVMe SSD 1 TB (NVMe)",
                PanelInfo: "BOE0B9A · 16.0\" · 2560x1600 · 8-bit · SDR",
                SupportedRefreshRates: "60 / 120 / 165 Hz",
                BiosVersion: "1.12",
                BatteryDesignWh: 75,
                WifiAdapter: "Intel Wi-Fi 6E AX211",
                VbsHvci: "On"));
    }

    internal static ThermalLoadTestResult CreateSyntheticThermalResultForTest()
    {
        var samples = new List<ThermalSamplePoint>(20);
        for (int i = 0; i < 15; i++)
        {
            double t = i + 1;
            int cpuTemp = Math.Min(78, 46 + i * 3);
            double watts = i < 4 ? 62.0 : 54.0;
            double ghz = i < 4 ? 3.8 : 3.4;
            int rpm = Math.Min(3400, 1650 + i * 160);
            samples.Add(new ThermalSamplePoint(t, false, cpuTemp, watts, ghz, 98, rpm, Math.Max(1550, rpm - 80), Math.Min(68, 28 + i * 3), 41 + i / 4, 0.0, 210.0 - i * 1.2));
        }
        for (int i = 0; i < 5; i++)
        {
            double t = 16 + i;
            int cpuTemp = Math.Max(58, 74 - i * 4);
            int rpm = Math.Max(2200, 3200 - i * 240);
            samples.Add(new ThermalSamplePoint(t, true, cpuTemp, 12.0, 1.8, 12, rpm, rpm - 70, Math.Max(36, 62 - i * 6), 43, 0.0, 0.0));
        }

        return AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 15,
            targetCoolDownSec: 5,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 2.50);
    }

    private static string ReadTotalRamSummary()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                double gb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                return $"{gb.ToString("0.0", CultureInfo.InvariantCulture)} GB";
            }
        }
        catch { }
        return L.T("неизвестно", "unknown", "未知");
    }

    private static string BuildDisplaySummary()
    {
        try
        {
            var metrics = SettingsBackupService.CaptureDisplayMetrics();
            if (metrics.Count > 0)
            {
                return string.Join(", ", metrics.Take(2).Select(d =>
                    $"{d.PhysicalWidth}×{d.PhysicalHeight} @ {(d.RefreshHz > 0 ? d.RefreshHz : 60)} Hz"));
            }
        }
        catch { }

        var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        return $"{bounds.Width}×{bounds.Height}";
    }

    private static List<string> ReadCameraDeviceNames()
    {
        var list = new List<string>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass = 'Camera' OR PNPClass = 'Image'");
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    string name = o["Name"]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        int code = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0);
                        string clean = SanitizeReportText(name);
                        list.Add(code == 0 ? clean : $"{clean} (err {code})");
                    }
                }
            }
        }
        catch { }
        return list;
    }

    private static (string Summary, string WifiModel) ReadNetworkSummaryAndWifi()
    {
        var wifi = new List<string>();
        var btCandidates = new List<(string Name, string? PnpDeviceId)>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, PNPClass, PNPDeviceID FROM Win32_PnPEntity WHERE (PNPClass = 'Net' OR PNPClass = 'Bluetooth') AND ConfigManagerErrorCode = 0");
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    string cls = o["PNPClass"]?.ToString() ?? "";
                    string name = o["Name"]?.ToString()?.Trim() ?? "";
                    string? pnpId = o["PNPDeviceID"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    if (cls.Equals("Net", StringComparison.OrdinalIgnoreCase))
                    {
                        if ((name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("802.11", StringComparison.OrdinalIgnoreCase))
                            && !name.Contains("Direct", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Miniport", StringComparison.OrdinalIgnoreCase)
                            && !name.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
                        {
                            wifi.Add(SanitizeHardwareIdentity(name));
                        }
                    }
                    else if (cls.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase))
                    {
                        btCandidates.Add((name, pnpId));
                    }
                }
            }
        }
        catch { }

        string? btName = SelectPrimaryBluetoothAdapterName(btCandidates);
        var parts = new List<string>();
        if (wifi.Count > 0) parts.Add(wifi[0]);
        if (!string.IsNullOrWhiteSpace(btName)) parts.Add(btName);
        string summary = parts.Count > 0
            ? string.Join(" • ", parts)
            : L.T("адаптеры не найдены", "adapters unavailable", "未检测到适配器");
        return (summary, wifi.Count > 0 ? wifi[0] : "");
    }

    internal static string? SelectPrimaryBluetoothAdapterName(IEnumerable<(string Name, string? PnpDeviceId)> entries)
    {
        string[] blockedPnpPrefixes =
        [
            @"BTH\",
            @"BTHENUM\",
            @"BTHLE\",
            @"BTHLEDEVICE\",
            @"SWD\"
        ];
        string[] blockedNameTokens =
        [
            "Enumerator", "Protocol", "Transport", "RFCOMM", "GATT", "Attribute", "Service",
            "Low Energy", "Device (Personal", "Microsoft Bluetooth", "Avrcp", "Hands-Free", "A2dp",
            "Перечислитель", "Протокол", "Транспорт", "служба", "атрибут", "низким энергопотреблением",
            "личная сеть", "Устройство Bluetooth",
            "枚举器", "协议", "传输", "服务", "属性", "低功耗", "个人局域网"
        ];
        string[] vendorTokens =
        [
            "Intel", "Realtek", "MediaTek", "Qualcomm", "Broadcom", "AMD", "Killer", "AX2", "BE2", "RZ6"
        ];

        string? bestName = null;
        int bestScore = int.MinValue;

        foreach (var (rawName, rawPnpId) in entries)
        {
            string name = (rawName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string pnpId = (rawPnpId ?? "").Trim();
            if (pnpId.Length > 0 && blockedPnpPrefixes.Any(p => pnpId.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (blockedNameTokens.Any(tok => name.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                continue;

            bool isBusHardware = pnpId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                              || pnpId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
                              || pnpId.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase);
            bool hasBtKeyword = name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Wireless", StringComparison.OrdinalIgnoreCase);
            if (!hasBtKeyword && !isBusHardware)
                continue;

            bool isGeneric = name.Contains("Generic Bluetooth", StringComparison.OrdinalIgnoreCase)
                          || name.Contains("Универсальный адаптер Bluetooth", StringComparison.OrdinalIgnoreCase)
                          || name.Contains("通用蓝牙适配器", StringComparison.OrdinalIgnoreCase);
            bool hasVendor = vendorTokens.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase));

            int score = 0;
            if (hasVendor) score += 100;
            if ((pnpId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                 || pnpId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) && !isGeneric)
                score += 50;
            if (!isGeneric) score += 20;
            if (name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) score += 10;

            if (score > bestScore)
            {
                bestScore = score;
                bestName = name;
            }
        }

        return bestName is null ? null : SanitizeHardwareIdentity(bestName);
    }

    // ---------- Шаг 1: сбои Windows (30 дней), скрытые блокировки, ОЗУ ----------

    internal static SystemStabilitySummary SummarizeSystemEvents(IEnumerable<SystemEventEntry> events, bool readSucceeded = true)
    {
        int kp41 = 0;
        int bc1001 = 0;
        int whea = 0;
        DateTime? last = null;

        foreach (var ev in events)
        {
            string prov = ev.ProviderName ?? "";
            bool matched = false;
            if (prov.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) && ev.EventId == 41)
            {
                kp41++;
                matched = true;
            }
            else if ((prov.Equals("BugCheck", StringComparison.OrdinalIgnoreCase)
                      || prov.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase))
                     && ev.EventId == 1001)
            {
                bc1001++;
                matched = true;
            }
            else if (prov.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase))
            {
                whea++;
                matched = true;
            }

            if (matched && ev.TimeCreated.HasValue)
            {
                var local = ev.TimeCreated.Value.Kind == DateTimeKind.Utc
                    ? ev.TimeCreated.Value.ToLocalTime()
                    : ev.TimeCreated.Value;
                if (!last.HasValue || local > last.Value)
                    last = local;
            }
        }

        return new SystemStabilitySummary(kp41, bc1001, whea, last, readSucceeded);
    }

    internal static SystemStabilitySummary ReadSystemStability30Days()
    {
        const long thirtyDaysMs = 30L * 24 * 60 * 60 * 1000;
        string query =
            $"*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) " +
            $"or ((Provider[@Name='BugCheck'] or Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting']) and EventID=1001) " +
            $"or Provider[@Name='Microsoft-Windows-WHEA-Logger']) " +
            $"and TimeCreated[timediff(@SystemTime) <= {thirtyDaysMs}]]]";

        var entries = new List<SystemEventEntry>();
        try
        {
            var elq = new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true };
            using var reader = new EventLogReader(elq);
            int seen = 0;
            while (seen < 500)
            {
                using var rec = reader.ReadEvent();
                if (rec is null)
                    break;
                seen++;
                entries.Add(new SystemEventEntry(rec.ProviderName ?? "", rec.Id, rec.TimeCreated));
            }
            return SummarizeSystemEvents(entries, readSucceeded: true);
        }
        catch
        {
            return new SystemStabilitySummary(0, 0, 0, null, ReadSucceeded: false);
        }
    }

    internal static WindowsLocksSummary EvaluateWindowsLocks(
        bool? bitLockerActive,
        bool? secureBootEnabled,
        bool? mdmEnrolled,
        bool? autopilotRegistered,
        bool? windowsActivated)
    {
        LockRiskLevel risk;
        if (mdmEnrolled == true || autopilotRegistered == true)
            risk = LockRiskLevel.Risk;
        else if (bitLockerActive == true || windowsActivated == false || secureBootEnabled == false)
            risk = LockRiskLevel.Notice;
        else if (bitLockerActive.HasValue || secureBootEnabled.HasValue || mdmEnrolled.HasValue || autopilotRegistered.HasValue || windowsActivated.HasValue)
            risk = LockRiskLevel.Clean;
        else
            risk = LockRiskLevel.Unknown;

        return new WindowsLocksSummary(bitLockerActive, secureBootEnabled, mdmEnrolled, autopilotRegistered, windowsActivated, risk);
    }

    internal static bool IsCorporateMdmEnrollmentEntry(
        string? upn,
        string? aadResourceId,
        string? providerId,
        int enrollmentState,
        int enrollmentType)
    {
        if (!string.IsNullOrWhiteSpace(upn) || !string.IsNullOrWhiteSpace(aadResourceId))
            return true;

        if (enrollmentState != 1 || string.IsNullOrWhiteSpace(providerId))
            return false;

        string prov = providerId.Trim();
        // Windows 11 24H2+ creates built-in Local/Deploy/Cloud Authority enrollments (types 28/30/31) with empty UPN on clean personal PCs.
        if (prov.Equals("Local_Management", StringComparison.OrdinalIgnoreCase)
            || prov.EndsWith("Authority", StringComparison.OrdinalIgnoreCase)
            || enrollmentType is 28 or 30 or 31)
            return false;

        // Corporate MDM enrollment types: 6 (Full MDM), 13 (Azure AD MDM), 15 (Co-management).
        return enrollmentType is 6 or 13 or 15;
    }

    internal static bool IsActiveAutopilotPolicyCacheJson(string? policyJson)
    {
        if (string.IsNullOrWhiteSpace(policyJson))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(policyJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (TryReadJsonBoolOrIntFlag(root, "ProfileAvailable") == true)
                return true;
            if (TryReadJsonBoolOrIntFlag(root, "CloudAssignedForcedEnrollment") == true)
                return true;
            if (TryReadNonEmptyJsonString(root, "CloudAssignedTenantDomain")
                || TryReadNonEmptyJsonString(root, "CloudAssignedTenantId")
                || TryReadNonEmptyJsonString(root, "ZtdCorrelationId"))
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool? TryReadJsonBoolOrIntFlag(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out var el))
            return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when el.TryGetInt32(out int v) => v != 0,
            _ => null
        };
    }

    private static bool TryReadNonEmptyJsonString(JsonElement root, string propName)
        => root.TryGetProperty(propName, out var el)
           && el.ValueKind == JsonValueKind.String
           && !string.IsNullOrWhiteSpace(el.GetString());

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out CoreAudio.PROPVARIANT pv);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(
        string pszPath,
        IntPtr pbc,
        uint flags,
        ref Guid riid,
        out IntPtr ppv);

    private static bool? ReadBitLockerActivePassive()
    {
        IntPtr storePtr = IntPtr.Zero;
        IShellPropertyStore? store = null;
        try
        {
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            Guid iid = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
            if (SHGetPropertyStoreFromParsingName(sysDrive, IntPtr.Zero, 0, ref iid, out storePtr) == 0 && storePtr != IntPtr.Zero)
            {
                store = Marshal.GetObjectForIUnknown(storePtr) as IShellPropertyStore;
                if (store is not null)
                {
                    var key = new PROPERTYKEY { fmtid = new Guid("841E4F90-FF59-4D16-8947-E81BBFFAB36D"), pid = 2 };
                    if (store.GetValue(ref key, out var pv) == 0)
                    {
                        try
                        {
                            if (pv.vt is 3 or 19 or 22 or 23) // VT_I4 / VT_UI4 / VT_INT / VT_UINT
                            {
                                uint code = unchecked((uint)pv.ptrVal.ToInt64());
                                // System.Volume.BitLockerProtection: 1,3,5,6 = protected/locked; 0,2,4,8 = unprotected
                                if (code is 1 or 3 or 5 or 6) return true;
                                if (code is 0 or 2 or 4 or 8) return false;
                            }
                        }
                        finally
                        {
                            _ = CoreAudio.PropVariantClear(ref pv);
                        }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            if (storePtr != IntPtr.Zero) Marshal.Release(storePtr);
        }

        try
        {
            var scope = new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption");
            scope.Connect();
            using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = 'C:'"));
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    int st = Convert.ToInt32(o["ProtectionStatus"] ?? 0);
                    return st == 1;
                }
            }
        }
        catch { }
        return null;
    }

    internal static WindowsLocksSummary ReadWindowsLocksStatus()
    {
        bool? secureBoot = null;
        try
        {
            using var sbKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (sbKey?.GetValue("UEFISecureBootEnabled") is int sbVal)
                secureBoot = sbVal != 0;
        }
        catch { }

        bool? mdm = false;
        try
        {
            using var enr = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments");
            if (enr is not null)
            {
                foreach (string sub in enr.GetSubKeyNames())
                {
                    using var sk = enr.OpenSubKey(sub);
                    if (sk is null) continue;
                    string upn = sk.GetValue("UPN")?.ToString() ?? "";
                    string aad = sk.GetValue("AADResourceID")?.ToString() ?? "";
                    string prov = sk.GetValue("ProviderID")?.ToString() ?? "";
                    int state = sk.GetValue("EnrollmentState") is int s ? s : 0;
                    int type = sk.GetValue("EnrollmentType") is int t ? t : 0;
                    if (IsCorporateMdmEnrollmentEntry(upn, aad, prov, state, type))
                    {
                        mdm = true;
                        break;
                    }
                }
            }
            if (mdm != true)
            {
                using var joinKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo");
                if (joinKey is not null && joinKey.SubKeyCount > 0)
                    mdm = true;
            }
        }
        catch { mdm = null; }

        bool? autopilot = false;
        try
        {
            using var apKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Provisioning\Diagnostics\AutoPilot");
            if (apKey is not null)
            {
                string tenantId = apKey.GetValue("CloudAssignedTenantId")?.ToString() ?? "";
                string tenantDom = apKey.GetValue("CloudAssignedTenantDomain")?.ToString() ?? "";
                int oobeCfg = apKey.GetValue("CloudAssignedOobeConfig") is int c ? c : 0;
                if (!string.IsNullOrWhiteSpace(tenantId) || !string.IsNullOrWhiteSpace(tenantDom) || oobeCfg != 0)
                    autopilot = true;
            }
            if (autopilot != true)
            {
                using var cacheKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Provisioning\AutopilotPolicyCache");
                string policy = cacheKey?.GetValue("PolicyJsonCache")?.ToString() ?? "";
                if (IsActiveAutopilotPolicyCacheJson(policy))
                    autopilot = true;
            }
        }
        catch { autopilot = null; }

        bool? activated = null;
        try
        {
            using var s = new ManagementObjectSearcher(
                "SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE ApplicationID = '55c92734-d682-4d71-983e-d6ec3f16059f' AND PartialProductKey IS NOT NULL");
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    int st = Convert.ToInt32(o["LicenseStatus"] ?? 0);
                    activated = st == 1;
                    if (activated == true)
                        break;
                }
            }
        }
        catch { }

        bool? bitLocker = ReadBitLockerActivePassive();
        return EvaluateWindowsLocks(bitLocker, secureBoot, mdm, autopilot, activated);
    }

    internal static RamDetailsSummary AnalyzeRamConfiguration(
        ulong totalPhysBytes,
        IReadOnlyList<RamModuleInfo> modules,
        int? totalSlotsFromArray)
    {
        double totalGb = totalPhysBytes > 0
            ? totalPhysBytes / (1024.0 * 1024.0 * 1024.0)
            : modules.Sum(m => m.CapacityBytes / (1024.0 * 1024.0 * 1024.0));

        int usedSlots = modules.Count;
        int? totalSlots = totalSlotsFromArray is > 0
            ? Math.Max(totalSlotsFromArray.Value, usedSlots)
            : (usedSlots > 0 ? usedSlots : null);

        string memType = modules
            .Select(m => m.SmbiosMemoryType switch
            {
                24 => "DDR3",
                26 => "DDR4",
                27 => "LPDDR",
                28 => "LPDDR2",
                29 => "LPDDR3",
                30 => "LPDDR4",
                34 => "DDR5",
                35 => "LPDDR5",
                36 => "LPDDR5X",
                _ => ""
            })
            .FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "";

        bool isLpddr = memType.StartsWith("LPDDR", StringComparison.OrdinalIgnoreCase);
        string channel = usedSlots switch
        {
            0 => "",
            1 => "Single Channel",
            2 => "Dual Channel",
            _ => isLpddr ? "Dual/Multi Channel" : "Quad/Multi Channel"
        };

        int maxSpeed = modules
            .Select(m => m.ConfiguredSpeedMhz > 0 ? m.ConfiguredSpeedMhz : m.SpeedMhz)
            .DefaultIfEmpty(0)
            .Max();

        return new RamDetailsSummary(totalGb, usedSlots, totalSlots, channel, memType, maxSpeed > 0 ? maxSpeed : null);
    }

    private static RamDetailsSummary? ReadRamDetails()
    {
        try
        {
            ulong totalPhys = 0;
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
                totalPhys = mem.ullTotalPhys;

            var modules = new List<RamModuleInfo>();
            using (var s = new ManagementObjectSearcher("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
            {
                foreach (ManagementBaseObject o in s.Get())
                {
                    using (o)
                    {
                        ulong cap = Convert.ToUInt64(o["Capacity"] ?? 0UL, CultureInfo.InvariantCulture);
                        int spd = Convert.ToInt32(o["Speed"] ?? 0, CultureInfo.InvariantCulture);
                        int cfg = Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0, CultureInfo.InvariantCulture);
                        int smbios = Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0, CultureInfo.InvariantCulture);
                        modules.Add(new RamModuleInfo(cap, spd, cfg, smbios));
                    }
                }
            }

            int? totalSlots = null;
            using (var arr = new ManagementObjectSearcher("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray WHERE Use = 3"))
            {
                int sum = 0;
                foreach (ManagementBaseObject o in arr.Get())
                {
                    using (o)
                    {
                        sum += Convert.ToInt32(o["MemoryDevices"] ?? 0, CultureInfo.InvariantCulture);
                    }
                }
                if (sum > 0)
                    totalSlots = sum;
            }

            return AnalyzeRamConfiguration(totalPhys, modules, totalSlots);
        }
        catch
        {
            return null;
        }
    }

    internal static string FormatRamSummary(RamDetailsSummary r)
    {
        var parts = new List<string> { $"{r.TotalGb.ToString("0.0", CultureInfo.InvariantCulture)} GB" };
        if (!string.IsNullOrWhiteSpace(r.ChannelMode))
        {
            string slots = r.TotalSlots.HasValue ? $" ({r.UsedSlots}/{r.TotalSlots.Value})" : $" ({r.UsedSlots})";
            parts.Add($"{r.ChannelMode}{slots}");
        }
        else if (r.TotalSlots.HasValue)
        {
            parts.Add($"{r.UsedSlots}/{r.TotalSlots.Value}");
        }

        string spec = string.Join(" ", new[]
        {
            r.MemoryType,
            r.SpeedMhz.HasValue ? $"{r.SpeedMhz.Value} MHz" : ""
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(spec))
            parts.Add(spec);

        return string.Join(" • ", parts);
    }

    internal static bool NeedsAdminForSsdWearDetails(bool isAdmin, IReadOnlyList<HardwareHealthCheckService.DiskStatus> disks)
        => !isAdmin
           && disks.Count > 0
           && disks.All(d => string.IsNullOrWhiteSpace(d.Details)
                             || (!d.Details.Contains('%')
                                 && !d.Details.Contains("TBW", StringComparison.OrdinalIgnoreCase)
                                 && !d.Details.Contains("TB written", StringComparison.OrdinalIgnoreCase)
                                 && !d.Details.Contains("ТБ", StringComparison.OrdinalIgnoreCase)
                                 && !d.Details.Contains("已写入", StringComparison.OrdinalIgnoreCase)));

    internal static string FormatStabilitySummary(SystemStabilitySummary? s)
    {
        if (s is null || !s.ReadSucceeded)
            return L.T("нет данных (журнал System недоступен)", "unavailable (System log unreadable)", "无数据（无法读取 System 日志）");

        int total = s.KernelPower41Count + s.BugCheck1001Count + s.WheaLoggerCount;
        if (total == 0)
            return L.T("Чисто (критических сбоев и синих экранов нет)", "Clean (no crashes or BSODs)", "正常（无严重崩溃或蓝屏）");

        string last = s.LastCrashLocal.HasValue
            ? L.T($", посл.: {s.LastCrashLocal.Value:yyyy-MM-dd}", $", last: {s.LastCrashLocal.Value:yyyy-MM-dd}", $"，最近：{s.LastCrashLocal.Value:yyyy-MM-dd}")
            : "";
        var parts = new List<string>(3);
        if (s.KernelPower41Count > 0) parts.Add(L.T($"нештатные выкл.: {s.KernelPower41Count}", $"unexpected shutdowns: {s.KernelPower41Count}", $"异常断电：{s.KernelPower41Count}"));
        if (s.BugCheck1001Count > 0) parts.Add(L.T($"синие экраны: {s.BugCheck1001Count}", $"BSOD: {s.BugCheck1001Count}", $"蓝屏：{s.BugCheck1001Count}"));
        if (s.WheaLoggerCount > 0) parts.Add(L.T($"ошибки железа: {s.WheaLoggerCount}", $"hardware errors: {s.WheaLoggerCount}", $"硬件报错：{s.WheaLoggerCount}"));
        return L.T(
            $"Есть сбои ({string.Join(", ", parts)}{last})",
            $"Crashes found ({string.Join(", ", parts)}{last})",
            $"发现异常（{string.Join("，", parts)}{last}）");
    }

    internal static string FormatWindowsLocksSummary(WindowsLocksSummary? locks)
    {
        if (locks is null || locks.RiskLevel == LockRiskLevel.Unknown)
            return L.T("нет данных", "unavailable", "未知");

        if (locks.RiskLevel == LockRiskLevel.Clean)
            return L.T("Чисто (корп. привязок нет, BitLocker выкл.)", "Clean (no corporate locks, BitLocker off)", "安全（无企业锁，BitLocker 关闭）");

        var flags = new List<string>();
        if (locks.MdmEnrolled == true) flags.Add(L.T("корп. управление (MDM)", "corporate MDM", "企业 MDM 管控"));
        if (locks.AutopilotRegistered == true) flags.Add(L.T("корп. привязка (Autopilot)", "corporate Autopilot", "企业 Autopilot 绑定"));
        if (locks.BitLockerActive == true) flags.Add(L.T("шифрование BitLocker вкл.", "BitLocker encryption on", "BitLocker 加密已开启"));
        if (locks.SecureBootEnabled == false) flags.Add(L.T("Secure Boot выкл.", "Secure Boot off", "安全启动已关闭"));
        if (locks.WindowsActivated == false) flags.Add(L.T("Windows не активирована", "Windows not activated", "Windows 未激活"));

        string prefix = locks.RiskLevel == LockRiskLevel.Risk
            ? L.T("Корпоративный риск", "Corporate lock risk", "企业锁风险")
            : L.T("Внимание", "Notice", "提示");
        return flags.Count > 0 ? $"{prefix} ({string.Join(", ", flags)})" : prefix;
    }

    internal static string? BuildSystemSecurityPlainAdvice(LaptopCheckupSnapshot s)
    {
        var lines = new List<string>(3);
        var locks = s.WindowsLocks;
        if (locks?.MdmEnrolled == true || locks?.AutopilotRegistered == true)
        {
            lines.Add(L.T(
                "• Ноутбук привязан к компании — при покупке с рук откажитесь или потребуйте отвязать устройство от корпоративного аккаунта.",
                "• Laptop is linked to a company — before buying second-hand, ask the seller to unlink it from corporate management.",
                "• 检测到企业管控绑定 — 二手交易前请确认卖家已解除企业管理。"));
        }
        else if (locks?.BitLockerActive == true)
        {
            lines.Add(L.T(
                "• Включено шифрование BitLocker — для личного ПК это нормально; перед продажей или сбросом сохраните ключ восстановления или выключите BitLocker.",
                "• BitLocker encryption is on — normal for a personal PC; save the recovery key or turn it off before selling/resetting.",
                "• BitLocker 加密已开启 — 个人电脑正常现象；出售或重装系统前请备份恢复密钥或关闭加密。"));
        }

        var critDevs = s.HardwareHealth.DeviceErrors.Where(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e)).ToList();
        foreach (var d in critDevs.Take(2))
            lines.Add($"• {d.Name}: {HardwareHealthCheckService.DescribePnpErrorCode(d)}");

        if (s.Stability is { ReadSucceeded: true, WheaLoggerCount: > 0 })
        {
            lines.Add(L.T(
                "• Зафиксированы аппаратные ошибки процессора/памяти — стоит проверить стабильность в тесте ОЗУ и бенчмарке (Шаг 5).",
                "• Hardware errors logged — verify stability with the RAM test and Benchmark (Step 5).",
                "• 系统记录到硬件错误 — 建议运行内存测试与压力测试（第 5 步）确认稳定性。"));
        }

        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    internal static string? BuildBenignFirmwareNote(LaptopCheckupSnapshot s)
    {
        bool hasCrit = s.HardwareHealth.DeviceErrors.Any(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        if (hasCrit)
            return null;
        var benign = s.HardwareHealth.DeviceErrors.FirstOrDefault(HardwareHealthCheckService.IsBenignDeviceWarning);
        if (benign is null)
            return null;
        return L.T(
            $"ℹ В Диспетчере устройств есть безвредная пометка обновления BIOS ({benign.Name}) — на работу ноутбука не влияет, исправлять не нужно.",
            $"ℹ Device Manager shows a harmless BIOS update stub ({benign.Name}) — does not affect laptop operation and needs no action.",
            $"ℹ 设备管理器中有一条无害的 BIOS 更新节点提示（{benign.Name}）——不影响笔记本正常使用，无需处理。");
    }

    internal static string FormatDisplayOutputLocalized(string? rawDisplayOutput, bool compact = false)
    {
        if (string.IsNullOrWhiteSpace(rawDisplayOutput))
            return string.Empty;

        string s = rawDisplayOutput.Trim();
        if (s.Contains(" + ", StringComparison.Ordinal))
        {
            var segments = s.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var localized = new List<string>(segments.Length);
            foreach (string seg in segments)
                localized.Add(FormatSingleDisplaySegmentLocalized(seg, compact: true));
            return string.Join(" + ", localized);
        }

        if (s.StartsWith("Multi (", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')'))
        {
            string inner = s[7..^1];
            return L.T(
                $"Встроенный + внешний ({inner})",
                $"Built-in + external ({inner})",
                $"内置 + 外接（{inner}）");
        }

        return FormatSingleDisplaySegmentLocalized(s, compact);
    }

    private static string FormatSingleDisplaySegmentLocalized(string segment, bool compact)
    {
        string s = segment.Trim();
        string countPrefix = "";
        var multMatch = Regex.Match(s, @"^(\d+)\s*[×x]\s*(.+)$", RegexOptions.IgnoreCase);
        if (multMatch.Success)
        {
            countPrefix = $"{multMatch.Groups[1].Value}× ";
            s = multMatch.Groups[2].Value.Trim();
        }

        if (string.Equals(s, "Internal (iGPU)", StringComparison.OrdinalIgnoreCase))
            return countPrefix + (compact
                ? L.T("Встроенный (iGPU)", "Built-in (iGPU)", "内置 (iGPU)")
                : L.T("Встроенный экран (iGPU)", "Built-in display (iGPU)", "内置屏幕 (iGPU)"));
        if (string.Equals(s, "Internal (dGPU)", StringComparison.OrdinalIgnoreCase))
            return countPrefix + (compact
                ? L.T("Встроенный (dGPU)", "Built-in (dGPU)", "内置 (dGPU)")
                : L.T("Встроенный экран (dGPU)", "Built-in display (dGPU)", "内置屏幕 (dGPU)"));
        if (string.Equals(s, "External (iGPU)", StringComparison.OrdinalIgnoreCase))
            return countPrefix + (compact
                ? L.T("Внешний (iGPU)", "External (iGPU)", "外接 (iGPU)")
                : L.T("Внешний монитор (iGPU)", "External monitor (iGPU)", "外接显示器 (iGPU)"));
        if (string.Equals(s, "External (dGPU)", StringComparison.OrdinalIgnoreCase))
            return countPrefix + (compact
                ? L.T("Внешний (dGPU)", "External (dGPU)", "外接 (dGPU)")
                : L.T("Внешний монитор (dGPU)", "External monitor (dGPU)", "外接显示器 (dGPU)"));

        return segment.Trim();
    }

    internal static string DescribeTestedDisplay(System.Windows.Forms.Screen screen, string? topologyRaw)
    {
        int hz = MotionTestSprites.QueryMonitorRefreshRateHz(screen);
        string resHz = $"{screen.Bounds.Width}×{screen.Bounds.Height} @ {hz} Hz";
        bool externalOnly = !string.IsNullOrWhiteSpace(topologyRaw)
            && topologyRaw.StartsWith("External", StringComparison.OrdinalIgnoreCase);
        bool internalOnly = !string.IsNullOrWhiteSpace(topologyRaw)
            && topologyRaw.StartsWith("Internal", StringComparison.OrdinalIgnoreCase);

        bool isExternal;
        if (externalOnly)
            isExternal = true;
        else if (internalOnly)
            isExternal = false;
        else
            isExternal = !screen.Primary && System.Windows.Forms.Screen.AllScreens.Length > 1;

        return isExternal
            ? L.T($"Внешний монитор ({resHz})", $"External monitor ({resHz})", $"外接显示器（{resHz}）")
            : L.T($"Встроенный экран ({resHz})", $"Built-in display ({resHz})", $"内置屏幕（{resHz}）");
    }

    internal static string FormatPhysicalInspectionSummary(PhysicalInspectionChecklist c)
    {
        if (c.CheckedCount == 0)
            return L.T("не отмечено (0/5)", "not checked (0/5)", "未勾选 (0/5)");

        var ok = new List<string>();
        if (c.ChassisClean) ok.Add(L.T("корпус", "chassis", "机身"));
        if (c.HingesOk) ok.Add(L.T("петли", "hinges", "转轴"));
        if (c.NoTamperOrLiquid) ok.Add(L.T("без вскрытия/залития", "no tamper/liquid", "无拆修/进液"));
        if (c.PortsWorking) ok.Add(L.T("порты", "ports", "接口"));
        if (c.OriginalCharger) ok.Add(L.T("ориг. БП", "orig. charger", "原装电源"));
        return $"{c.CheckedCount}/{PhysicalInspectionChecklist.TotalItems} ({string.Join(", ", ok)})";
    }

    internal static string ReadDefaultAudioName(int dataFlow) => ReadDefaultAudioNameCore(dataFlow);

    private static string ReadDefaultAudioNameCore(int dataFlow)
    {
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        CoreAudio.IMMDevice? device = null;
        IntPtr storePtr = IntPtr.Zero;
        CoreAudio.IPropertyStore? props = null;
        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            if (!CoreAudio.IsComSuccess(enumerator.GetDefaultAudioEndpoint(dataFlow, CoreAudio.RoleConsole, out device)) || device is null)
                return L.T("не найдено", "not found", "未找到");
            if (!CoreAudio.IsComSuccess(device.OpenPropertyStore(CoreAudio.StgmRead, out storePtr)) || storePtr == IntPtr.Zero)
                return L.T("доступно", "available", "可用");
            props = Marshal.GetObjectForIUnknown(storePtr) as CoreAudio.IPropertyStore;
            if (props is null)
                return L.T("доступно", "available", "可用");

            var key = CoreAudio.PkeyDeviceFriendlyName;
            if (CoreAudio.IsComSuccess(props.GetValue(ref key, out var pv)))
            {
                try
                {
                    return pv.ReadUnicodeString() ?? L.T("доступно", "available", "可用");
                }
                finally
                {
                    _ = CoreAudio.PropVariantClear(ref pv);
                }
            }
        }
        catch { }
        finally
        {
            if (props is not null) Marshal.ReleaseComObject(props);
            if (storePtr != IntPtr.Zero) Marshal.Release(storePtr);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }

        return L.T("неизвестно", "unknown", "未知");
    }

    /// <summary>Пассивное чтение температуры CPU/ОЗУ/кулеров без пробуждения спящей dGPU.</summary>
    internal static (int? CpuTempC, int? RamTempC, int? Fan1Rpm, int? Fan2Rpm) TryReadThermalSampleNoDgpuWake()
    {
        var (pt, _) = TryReadLiveThermalSampleNoDgpuWake(0, false, 0);
        return (pt.CpuTempC, pt.RamTempC, pt.Fan1Rpm, pt.Fan2Rpm);
    }

    internal static (ThermalSamplePoint Point, int? BatteryTempC) TryReadLiveThermalSampleNoDgpuWake(
        double elapsedSeconds,
        bool isCoolDown,
        double instantMopsPerSec,
        bool captureIgpuWatts = false,
        bool capturePassiveGpuTemp = false,
        GpuStressTarget? gpuTargetForIdle = null)
    {
        int? cpuTemp = null;
        int? ramTemp = null;
        int? batTemp = null;
        int? fan1 = null;
        int? fan2 = null;
        int? fanPwm = null;

        if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snap))
        {
            bool stale = DiagnosticsService.IsThermalSampleStaleAfterResume(snap.SampledAt);
            if (!stale)
            {
                cpuTemp = snap.CpuTemperature;
                ramTemp = snap.RamTemperature;
                batTemp = snap.BatteryTemperature;
            }
            fan1 = snap.Fan1Rpm;
            fan2 = snap.Fan2Rpm;
            fanPwm = snap.FanPwmDutyPercent;
        }

        if (!cpuTemp.HasValue)
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));
                int maxC = 0;
                foreach (ManagementBaseObject o in s.Get())
                {
                    using (o)
                    {
                        double raw = Convert.ToDouble(o["CurrentTemperature"] ?? 0, CultureInfo.InvariantCulture);
                        int tempC = (int)Math.Round((raw - 2732.0) / 10.0);
                        if (tempC is >= 15 and <= 115 && tempC > maxC)
                            maxC = tempC;
                    }
                }
                if (maxC > 0)
                    cpuTemp = maxC;
            }
            catch { }
        }

        var (cpuWatts, igpuWatts) = DiagnosticsService.ReadPassiveCpuAndIgpuWatts();
        double? cpuGhz = DiagnosticsService.ReadCpuAverageFrequencyGhz();
        int? cpuLoad = DiagnosticsService.ReadCpuLoadPercentLive();
        double? batWatts = DiagnosticsService.ReadBatteryPowerWatts();

        // Passive pre-load GPU temp read at t = 0: strictly NEVER wakes a sleeping dGPU (D3cold).
        int? passiveGpuTemp = null;
        if (capturePassiveGpuTemp)
        {
            try
            {
                bool allowDgpu = gpuTargetForIdle != GpuStressTarget.Integrated
                    && HardwareCapabilities.Current.HasDiscreteNvidiaGpu
                    && GpuController.GetDgpuPowerState(bypassCache: true) == GpuController.DgpuPowerState.Active;
                if (allowDgpu)
                {
                    passiveGpuTemp = DiagnosticsService.ReadActiveDgpuSampleFullForStress().TempC;
                }
                else if (gpuTargetForIdle != GpuStressTarget.Discrete)
                {
                    passiveGpuTemp = IntegratedGpuMonitor.ReadLiveSample().TempC;
                }
            }
            catch { }
        }

        var pt = new ThermalSamplePoint(
            ElapsedSeconds: elapsedSeconds,
            IsCoolDown: isCoolDown,
            CpuTempC: cpuTemp,
            CpuWatts: cpuWatts,
            CpuGhz: cpuGhz,
            CpuLoadPercent: cpuLoad,
            Fan1Rpm: fan1,
            Fan2Rpm: fan2,
            FanPwmPercent: fanPwm,
            RamTempC: ramTemp,
            BatteryWatts: batWatts,
            InstantMopsPerSec: instantMopsPerSec,
            GpuTempC: passiveGpuTemp,
            GpuWatts: captureIgpuWatts && igpuWatts is > 0.1 ? igpuWatts : null);
        return (pt, batTemp);
    }

    private static void TriggerBackgroundEcPollIfIdle()
    {
        if (Interlocked.CompareExchange(ref _ecPollInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try { await TryRefreshEcSensorsForCheckupAsync(CancellationToken.None).ConfigureAwait(false); }
            catch { }
            finally { Interlocked.Exchange(ref _ecPollInFlight, 0); }
        });
    }

    internal const bool DefaultOverheatAutoStopEnabled = false;
    internal const int CpuOverheatThresholdC = 105;
    internal const int GpuOverheatThresholdC = 92;
    internal const int IgpuOverheatThresholdC = 102;
    internal const int BatteryOverheatThresholdC = 50;
    internal const int OverheatSustainedSeconds = 10;

    internal static ThermalSamplePoint BuildCoolDownSample(
        ThermalSamplePoint basePt,
        bool trackDgpu,
        int? dgpuTempC,
        double? dgpuWatts = null,
        int? dgpuClockMhz = null)
        => trackDgpu && (dgpuTempC.HasValue || dgpuWatts.HasValue || dgpuClockMhz.HasValue)
            ? basePt with { GpuTempC = dgpuTempC, GpuWatts = dgpuWatts, GpuClockMhz = dgpuClockMhz }
            : basePt;

    internal static bool EvaluateThermalAutoStop(
        ref long cpuOverheatStartMs,
        ref long dgpuOverheatStartMs,
        ref long batOverheatStartMs,
        long nowElapsedMs,
        int? cpuTempC,
        int? dgpuTempC,
        int? batTempC,
        bool enabled = true,
        bool gpuIsIntegrated = false)
    {
        if (!enabled)
        {
            cpuOverheatStartMs = -1;
            dgpuOverheatStartMs = -1;
            batOverheatStartMs = -1;
            return false;
        }

        static bool UpdateTimer(ref long startMs, int? tempC, int thresholdC, long nowMs)
        {
            if (tempC is >= 0 && tempC.Value >= thresholdC)
            {
                if (startMs < 0)
                    startMs = nowMs;
                return nowMs - startMs >= OverheatSustainedSeconds * 1000L;
            }
            startMs = -1;
            return false;
        }

        int gpuThresholdC = gpuIsIntegrated ? IgpuOverheatThresholdC : GpuOverheatThresholdC;
        bool cpuHit = UpdateTimer(ref cpuOverheatStartMs, cpuTempC, CpuOverheatThresholdC, nowElapsedMs);
        bool gpuHit = UpdateTimer(ref dgpuOverheatStartMs, dgpuTempC, gpuThresholdC, nowElapsedMs);
        bool batHit = UpdateTimer(ref batOverheatStartMs, batTempC, BatteryOverheatThresholdC, nowElapsedMs);
        return cpuHit || gpuHit || batHit;
    }

    internal static bool EvaluateThermalAutoStop(
        ref int cpuOverheatStreak,
        ref int dgpuOverheatStreak,
        ref int batOverheatStreak,
        int? cpuTempC,
        int? dgpuTempC,
        int? batTempC,
        bool enabled = true,
        bool gpuIsIntegrated = false)
    {
        if (!enabled)
        {
            cpuOverheatStreak = 0;
            dgpuOverheatStreak = 0;
            batOverheatStreak = 0;
            return false;
        }

        int gpuThresholdC = gpuIsIntegrated ? IgpuOverheatThresholdC : GpuOverheatThresholdC;
        cpuOverheatStreak = cpuTempC is >= CpuOverheatThresholdC ? cpuOverheatStreak + 1 : 0;
        dgpuOverheatStreak = dgpuTempC is >= 0 && dgpuTempC.Value >= gpuThresholdC ? dgpuOverheatStreak + 1 : 0;
        batOverheatStreak = batTempC is >= BatteryOverheatThresholdC ? batOverheatStreak + 1 : 0;
        return cpuOverheatStreak >= OverheatSustainedSeconds
            || dgpuOverheatStreak >= OverheatSustainedSeconds
            || batOverheatStreak >= OverheatSustainedSeconds;
    }

    internal static MetricStats<int>? ComputeIntStats(IReadOnlyList<int> values)
    {
        if (values is null || values.Count == 0)
            return null;
        var sorted = values.OrderBy(v => v).ToArray();
        int n = sorted.Length;
        int median = n % 2 == 1
            ? sorted[n / 2]
            : (int)Math.Round((sorted[n / 2 - 1] + sorted[n / 2]) / 2.0, MidpointRounding.AwayFromZero);
        return new MetricStats<int>(sorted[0], median, sorted[^1]);
    }

    internal static MetricStats<double>? ComputeDoubleStats(IReadOnlyList<double> values, int decimals = 2)
    {
        if (values is null || values.Count == 0)
            return null;
        var sorted = values.OrderBy(v => v).ToArray();
        int n = sorted.Length;
        double median = n % 2 == 1
            ? sorted[n / 2]
            : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
        return new MetricStats<double>(
            Math.Round(sorted[0], decimals, MidpointRounding.AwayFromZero),
            Math.Round(median, decimals, MidpointRounding.AwayFromZero),
            Math.Round(sorted[^1], decimals, MidpointRounding.AwayFromZero));
    }

    internal static ThermalMeasureStats ComputeMeasurePhaseStats(IReadOnlyList<ThermalSamplePoint>? samples)
    {
        if (samples is null || samples.Count == 0)
            return new ThermalMeasureStats(null, null, null, null, null, null);

        // Strictly exclude warm-up and cool-down phases; prefer Multi-Core samples when Single-Core phase is also present.
        var multiCore = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && !s.IsSingleCore).ToList();
        var measure = multiCore.Count > 0 ? multiCore : samples.Where(s => !s.IsWarmup && !s.IsCoolDown).ToList();
        if (measure.Count == 0)
            return new ThermalMeasureStats(null, null, null, null, null, null);

        return new ThermalMeasureStats(
            CpuTempC: ComputeIntStats(measure.Where(s => s.CpuTempC.HasValue).Select(s => s.CpuTempC!.Value).ToList()),
            CpuClockGhz: ComputeDoubleStats(measure.Where(s => s.CpuGhz is > 0.1).Select(s => s.CpuGhz!.Value).ToList(), decimals: 2),
            CpuPowerWatts: ComputeDoubleStats(measure.Where(s => s.CpuWatts is > 0.1).Select(s => s.CpuWatts!.Value).ToList(), decimals: 1),
            GpuTempC: ComputeIntStats(measure.Where(s => s.GpuTempC.HasValue).Select(s => s.GpuTempC!.Value).ToList()),
            GpuClockMhz: ComputeIntStats(measure.Where(s => s.GpuClockMhz is > 50).Select(s => s.GpuClockMhz!.Value).ToList()),
            GpuPowerWatts: ComputeDoubleStats(measure.Where(s => s.GpuWatts is > 0.1).Select(s => s.GpuWatts!.Value).ToList(), decimals: 1));
    }

    /// <summary>
    /// Многопоточный стресс-тест CPU (SIMD) и/или Direct3D 11 compute-стресс GPU с фазой остывания,
    /// аварийной термозащитой и без пробуждения спящей dGPU до явного запуска GPU-режима.
    /// </summary>
    internal static double? ComputeBaseClockPercent(double? sustainedGhz, double? baseClockGhz)
        => sustainedGhz is > 0.1 && baseClockGhz is > 0.1
            ? Math.Round(sustainedGhz.Value / baseClockGhz.Value * 100.0, 1)
            : null;

    internal static readonly ThermalDurationPreset SingleCorePreset = new(
        WarmupSeconds: 10,
        MeasureSeconds: 25,
        CoolDownSeconds: 0,
        LabelRu: "Быстрый (1 ядро): 10 с прогрев + 25 с замер",
        LabelEn: "Quick (1-core): 10s warmup + 25s measure",
        LabelZh: "快速（单核）：10 秒预热 + 25 秒测量");

    internal static ThermalDurationPreset ResolvePresetForMode(BenchmarkRunMode mode, bool isDeep)
        => mode == BenchmarkRunMode.SingleCore
            ? SingleCorePreset
            : (isDeep ? DeepPreset : StandardPreset);

    internal static readonly ThermalDurationPreset StandardPreset = new(
        WarmupSeconds: 60,
        MeasureSeconds: 120,
        CoolDownSeconds: 20,
        LabelRu: "Стандарт: 60 с прогрев + 120 с замер + 20 с остывание",
        LabelEn: "Standard: 60s warmup + 120s measure + 20s cool-down",
        LabelZh: "标准：60 秒预热 + 120 秒测量 + 20 秒降温");

    internal static readonly ThermalDurationPreset DeepPreset = new(
        WarmupSeconds: 90,
        MeasureSeconds: 300,
        CoolDownSeconds: 30,
        LabelRu: "Глубокий: 90 с прогрев + 300 с замер + 30 с остывание",
        LabelEn: "Deep: 90s warmup + 300s measure + 30s cool-down",
        LabelZh: "深度：90 秒预热 + 300 秒测量 + 30 秒降温");

    internal static readonly ThermalDurationPreset ComboSingleCorePreset = new(
        WarmupSeconds: 5,
        MeasureSeconds: 15,
        CoolDownSeconds: 0,
        LabelRu: "1 ядро (этап комбо): 5 с прогрев + 15 с замер",
        LabelEn: "1-core (combo stage): 5s warmup + 15s measure",
        LabelZh: "单核（组合阶段）：5 秒预热 + 15 秒测量");

    internal static IReadOnlyList<(ThermalLoadProfile Profile, GpuStressTarget Target, string LabelRu, string LabelEn, string LabelZh)> BuildPerformanceBenchmarkSequence(GpuStressTarget gpuTarget)
        => [
            (ThermalLoadProfile.SingleCore, GpuStressTarget.Integrated, "CPU Single-Core (SC)", "CPU Single-Core (SC)", "CPU Single-Core (SC)"),
            (ThermalLoadProfile.AllCoreCooling, GpuStressTarget.Integrated, "CPU Multi-Core (MC)", "CPU Multi-Core (MC)", "CPU Multi-Core (MC)"),
            (ThermalLoadProfile.GpuD3d11, gpuTarget,
                gpuTarget == GpuStressTarget.Discrete ? "dGPU (2560×1440)" : "iGPU (2560×1440)",
                gpuTarget == GpuStressTarget.Discrete ? "dGPU (2560×1440)" : "iGPU (2560×1440)",
                gpuTarget == GpuStressTarget.Discrete ? "dGPU（2560×1440）" : "iGPU（2560×1440）"),
            (ThermalLoadProfile.CpuAndGpu, gpuTarget,
                gpuTarget == GpuStressTarget.Discrete ? "CPU + dGPU" : "CPU + iGPU",
                gpuTarget == GpuStressTarget.Discrete ? "CPU + dGPU" : "CPU + iGPU",
                gpuTarget == GpuStressTarget.Discrete ? "CPU + dGPU" : "CPU + iGPU")
        ];

    internal static bool IsDiscreteGpuUsableForBenchmark(bool hasDiscreteGpu, GpuController.DgpuPowerState state)
        => hasDiscreteGpu && state is not (GpuController.DgpuPowerState.Disabled or GpuController.DgpuPowerState.NotPresent);

    internal static bool ResolveActualGpuTargetIsDiscrete(GpuStressTarget requestedTarget, string? adapterName)
    {
        if (requestedTarget != GpuStressTarget.Discrete)
            return false;
        if (string.IsNullOrWhiteSpace(adapterName))
            return true;
        return ResolveLeaderboardGpuType(null, adapterName) == "dGPU";
    }

    internal static IReadOnlyList<BenchmarkModeOption> GetAvailableBenchmarkModes(bool hasDiscreteNvidiaGpu)
    {
        var list = new List<BenchmarkModeOption>(5)
        {
            hasDiscreteNvidiaGpu
                ? new(BenchmarkRunMode.ComboSequential, "Полный Комбо (SC → MC → dGPU → CPU+dGPU)", "Full Combo (SC → MC → dGPU → CPU+dGPU)", "完整组合 (SC → MC → dGPU → 双烤)")
                : new(BenchmarkRunMode.ComboSequential, "Полный Комбо (SC → MC → iGPU → CPU+iGPU)", "Full Combo (SC → MC → iGPU → CPU+iGPU)", "完整组合 (SC → MC → iGPU → 双烤)"),
            new(BenchmarkRunMode.SingleCore, "CPU Single-Core", "CPU Single-Core", "CPU Single-Core（单核）"),
            new(BenchmarkRunMode.MultiCore, "CPU Multi-Core", "CPU Multi-Core", "CPU Multi-Core（全核）")
        };
        if (hasDiscreteNvidiaGpu)
            list.Add(new(BenchmarkRunMode.DiscreteGpu, "dGPU (дискретная)", "dGPU (discrete)", "dGPU（独立显卡）"));
        list.Add(new(BenchmarkRunMode.IntegratedGpu, "iGPU (встроенная)", "iGPU (integrated)", "iGPU（核显）"));
        return list;
    }

    internal static ThermalDurationPreset ResolvePresetForStage(
        BenchmarkRunMode workflowMode,
        ThermalLoadProfile stageProfile,
        bool isDeep = false)
    {
        if (stageProfile == ThermalLoadProfile.SingleCore)
            return workflowMode == BenchmarkRunMode.SingleCore ? SingleCorePreset : ComboSingleCorePreset;
        return isDeep ? DeepPreset : StandardPreset;
    }

    internal static IReadOnlyList<(ThermalLoadProfile Profile, GpuStressTarget Target, string LabelRu, string LabelEn, string LabelZh)> BuildBenchmarkStagesForMode(
        BenchmarkRunMode mode,
        bool hasDiscreteNvidiaGpu) => mode switch
    {
        BenchmarkRunMode.SingleCore => [(ThermalLoadProfile.SingleCore, GpuStressTarget.Integrated, "CPU Single-Core (SC)", "CPU Single-Core (SC)", "CPU Single-Core (SC)")],
        BenchmarkRunMode.MultiCore => [(ThermalLoadProfile.AllCoreCooling, GpuStressTarget.Integrated, "CPU Multi-Core (MC)", "CPU Multi-Core (MC)", "CPU Multi-Core (MC)")],
        BenchmarkRunMode.DiscreteGpu => [(ThermalLoadProfile.GpuD3d11, hasDiscreteNvidiaGpu ? GpuStressTarget.Discrete : GpuStressTarget.Integrated,
            hasDiscreteNvidiaGpu ? "dGPU" : "iGPU", hasDiscreteNvidiaGpu ? "dGPU" : "iGPU", hasDiscreteNvidiaGpu ? "dGPU" : "iGPU")],
        BenchmarkRunMode.IntegratedGpu => [(ThermalLoadProfile.GpuD3d11, GpuStressTarget.Integrated, "iGPU", "iGPU", "iGPU")],
        _ => BuildPerformanceBenchmarkSequence(hasDiscreteNvidiaGpu ? GpuStressTarget.Discrete : GpuStressTarget.Integrated)
    };

    internal static int EstimateBenchmarkTotalSeconds(BenchmarkRunMode mode, bool isDeep, bool hasDiscreteNvidiaGpu)
    {
        var stages = BuildBenchmarkStagesForMode(mode, hasDiscreteNvidiaGpu);
        int total = 0;
        for (int i = 0; i < stages.Count; i++)
        {
            var p = ResolvePresetForStage(mode, stages[i].Profile, isDeep);
            total += p.WarmupSeconds + p.MeasureSeconds + p.CoolDownSeconds;
            if (i > 0 && stages[i - 1].Profile != ThermalLoadProfile.SingleCore)
                total += stages[i].Profile == ThermalLoadProfile.CpuAndGpu ? 30 : 10;
        }
        return total;
    }

    internal static string FormatEstimatedDurationShort(BenchmarkRunMode mode, bool isDeep, bool hasDiscreteNvidiaGpu)
    {
        int sec = EstimateBenchmarkTotalSeconds(mode, isDeep, hasDiscreteNvidiaGpu);
        if (sec < 90)
            return L.T($"~{sec} с", $"~{sec}s", $"约 {sec} 秒");
        int min = (int)Math.Round(sec / 60.0);
        return L.T($"~{min} мин", $"~{min} min", $"约 {min} 分钟");
    }

    internal static string? InferLaptopDgpuVramType(string? gpuName)
    {
        if (string.IsNullOrWhiteSpace(gpuName))
            return null;
        if (Regex.IsMatch(gpuName, @"\bRTX\s*50(?:60|70|80|90)\b", RegexOptions.IgnoreCase))
            return "GDDR7";
        if (Regex.IsMatch(gpuName, @"\bRTX\s*(?:20(?:50|60|70|80)|30(?:50|60|70|80)|40(?:50|60|70|80|90))\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(gpuName, @"\bRX\s*[67]\d{3}[MS]\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(gpuName, @"\bArc\s+A\d{3}M\b", RegexOptions.IgnoreCase))
        {
            return "GDDR6";
        }
        return null;
    }

    internal static double? ComputeSustainedCombinedWatts(bool? isDiscreteGpu, double? comboCpuAvgW, double? comboGpuAvgW)
    {
        if (!isDiscreteGpu.HasValue)
            return null;
        bool hasCpu = comboCpuAvgW is >= 1.0 && !double.IsNaN(comboCpuAvgW.Value) && !double.IsInfinity(comboCpuAvgW.Value);
        bool hasGpu = comboGpuAvgW is >= 1.0 && !double.IsNaN(comboGpuAvgW.Value) && !double.IsInfinity(comboGpuAvgW.Value);
        if (isDiscreteGpu.Value)
        {
            return hasCpu && hasGpu
                ? Math.Round(comboCpuAvgW!.Value + comboGpuAvgW!.Value, 1, MidpointRounding.AwayFromZero)
                : null;
        }
        // iGPU (Intel SoC / AMD APU): CPU/APU Package power already includes integrated graphics.
        // On AMD APU, ADL2 ASIC_POWER can slightly exceed Windows PDH Energy Meter, so take Max when both exist.
        // Never use standalone GPU-only reading when CPU Package is missing (Intel IGCL / AMD GFX_POWER is only a sub-rail).
        if (!hasCpu)
            return null;
        double total = hasGpu ? Math.Max(comboCpuAvgW!.Value, comboGpuAvgW!.Value) : comboCpuAvgW!.Value;
        return Math.Round(total, 1, MidpointRounding.AwayFromZero);
    }

    internal static double? ComputeSustainedCombinedWatts(ThermalLoadTestResult? comboRun, bool? fallbackIsDiscreteGpu = null)
    {
        if (comboRun is null || !comboRun.CompletedFullDuration || IsCriticalThermalFailure(comboRun))
            return null;
        bool? isDgpu = comboRun.GpuTargetIsDiscrete ?? fallbackIsDiscreteGpu;
        double? cpuW = comboRun.SustainedCpuWatts ?? comboRun.MeasureStats?.CpuPowerWatts?.Median;
        double? gpuW = comboRun.AvgGpuWatts ?? comboRun.MeasureStats?.GpuPowerWatts?.Median;
        return ComputeSustainedCombinedWatts(isDgpu, cpuW, gpuW);
    }

    internal static ComboCoolingDiagnosis EvaluateComboCoolingRunDiagnosis(
        ThermalLoadTestResult? cpuRes,
        ThermalLoadTestResult? gpuRes,
        ThermalLoadTestResult? comboRes)
    {
        static bool IsValid(ThermalLoadTestResult? r)
            => r is not null && !r.InterruptedBySuspend && !r.GpuFallbackUnavailable && (r.CompletedFullDuration || r.ThermalAutoStopped || r.GpuDeviceRemovedTdr);

        if (!IsValid(cpuRes) || !IsValid(gpuRes) || !IsValid(comboRes))
            return new(ComboCoolingDiagnosisKind.None, "", "", "");

        static bool IsCpuHot(ThermalLoadTestResult r)
        {
            int? cpuT = r.MeasureStats?.CpuTempC?.Median ?? r.SustainedCpuTempC ?? r.PeakCpuTempC;
            bool cpuCapped = IsCpuIntentionallyCapped(r.CpuTurboBoostMode, r.CpuMaxFreqMhz);
            bool badCool = (r.PeakCpuTempC ?? cpuT ?? 0) >= 85
                && ComputeCoolDownRecoveryRatio(r.PeakCpuTempC ?? cpuT, r.CoolDownDropC, r.CoolDownDurationSeconds, r.InitialCpuTempC) is < 0.25;
            return r.ThermalAutoStopped
                || r.Verdict == CoolingVerdict.ThermalThrottling
                || r.ThroughputDropPercent is >= 12.0
                || badCool
                || cpuT is >= 107
                || (cpuT is >= 98 && (r.ThroughputDropPercent is >= 5.0 || (!cpuCapped && r.CpuBaseClockPercent is < 92.0)));
        }

        static bool IsGpuHot(ThermalLoadTestResult r)
        {
            bool isIgpu = r.GpuTargetIsDiscrete == false;
            int? gpuT = r.MeasureStats?.GpuTempC?.Median ?? r.AvgGpuTempC ?? r.PeakGpuTempC;
            bool tempHot = isIgpu
                ? (gpuT is >= 97 || (gpuT is >= 95 && r.GpuThroughputDropPercent is >= 8.0))
                : (gpuT is >= 86 || (gpuT is >= 84 && r.GpuThroughputDropPercent is >= 5.0));
            bool badCool = (r.PeakGpuTempC ?? gpuT ?? 0) >= 75
                && ComputeCoolDownRecoveryRatio(r.PeakGpuTempC ?? gpuT, r.CoolDownDropC, r.CoolDownDurationSeconds, r.InitialGpuTempC) is < 0.25;
            return r.ThermalAutoStopped
                || r.Verdict == CoolingVerdict.ThermalThrottling
                || tempHot
                || r.GpuThroughputDropPercent is >= 12.0
                || badCool;
        }

        bool cpuBad = IsCpuHot(cpuRes!);
        bool gpuBad = IsGpuHot(gpuRes!);

        int? comboCpuT = comboRes!.MeasureStats?.CpuTempC?.Median ?? comboRes.SustainedCpuTempC ?? comboRes.PeakCpuTempC;
        int? comboGpuT = comboRes.MeasureStats?.GpuTempC?.Median ?? comboRes.AvgGpuTempC ?? comboRes.PeakGpuTempC;
        bool comboIgpu = comboRes.GpuTargetIsDiscrete == false;
        bool comboGpuTempHot = comboIgpu
            ? (comboGpuT is >= 97 || (comboGpuT is >= 95 && comboRes.GpuThroughputDropPercent is >= 8.0))
            : (comboGpuT is >= 86 || (comboGpuT is >= 84 && comboRes.GpuThroughputDropPercent is >= 5.0));
        bool comboCpuTempHot = comboCpuT is >= 107 || (comboCpuT is >= 98 && comboRes.ThroughputDropPercent is >= 5.0);
        bool comboBadCool = (comboRes.PeakCpuTempC ?? comboCpuT ?? 0) >= 85
            && ComputeCoolDownRecoveryRatio(comboRes.PeakCpuTempC ?? comboCpuT, comboRes.CoolDownDropC, comboRes.CoolDownDurationSeconds, comboRes.InitialCpuTempC) is < 0.25;
        bool comboHot = comboRes.ThermalAutoStopped
            || comboRes.Verdict == CoolingVerdict.ThermalThrottling
            || comboRes.BatteryDrainedOnAc
            || comboCpuTempHot
            || comboGpuTempHot
            || comboRes.ThroughputDropPercent is >= 12.0
            || comboRes.GpuThroughputDropPercent is >= 12.0
            || comboBadCool;
        bool comboPowerScaled = !comboHot
            && ((cpuRes!.SustainedCpuWatts is > 15 && comboRes.SustainedCpuWatts is > 5 && comboRes.SustainedCpuWatts < cpuRes.SustainedCpuWatts * 0.85)
                || (gpuRes!.AvgGpuWatts is > 20 && comboRes.AvgGpuWatts is > 5 && comboRes.AvgGpuWatts < gpuRes.AvgGpuWatts * 0.85));

        if (cpuBad && !gpuBad)
        {
            return new(
                ComboCoolingDiagnosisKind.SingleChipCpu,
                "Диагноз охлаждения: перегрев только на CPU (GPU в норме) — вероятна высохшая термопаста или ослабленный прижим именно на процессоре.",
                "Cooling diagnosis: high temps on CPU only (GPU normal) — likely dried thermal paste or weak heatsink contact on the CPU.",
                "散热诊断：仅 CPU 偏热（GPU 正常）— 很可能是 CPU 硅脂干涸或散热压紧不足。");
        }
        if (gpuBad && !cpuBad)
        {
            return new(
                ComboCoolingDiagnosisKind.SingleChipGpu,
                "Диагноз охлаждения: перегрев только на GPU (CPU в норме) — вероятна высохшая термопаста или термопрокладки именно на видеокарте.",
                "Cooling diagnosis: high temps on GPU only (CPU normal) — likely dried thermal paste or pads on the GPU.",
                "散热诊断：仅 GPU 偏热（CPU 正常）— 很可能是显卡硅脂或导热垫老化。");
        }
        if (cpuBad && gpuBad)
        {
            return new(
                ComboCoolingDiagnosisKind.BothChipsDegraded,
                "Диагноз охлаждения: перегрев на обоих чипах (CPU и GPU) — вероятна пыль в радиаторах/вентиляторах (нужна чистка) или высох термоинтерфейс на обоих кристаллах.",
                "Cooling diagnosis: both CPU and GPU run hot — likely dust-clogged heatsink/fans (cleaning needed) or dried paste on both chips.",
                "散热诊断：CPU 与 GPU 均偏热 — 可能是散热鳍片/风扇积灰（需清灰）或双芯片硅脂均已老化。");
        }
        if (comboHot)
        {
            return new(
                ComboCoolingDiagnosisKind.CombinedThermalLimit,
                "Диагноз охлаждения: по отдельности CPU и GPU в норме, но в совместной нагрузке (CPU+GPU) растёт перегрев — общий контур не справляется на пике (вероятна пыль в радиаторе — стоит почистить, либо предел системы охлаждения).",
                "Cooling diagnosis: CPU and GPU are fine separately, but combined CPU+GPU overheats — shared cooling loop saturates at peak (likely dust buildup — cleaning advised, or chassis thermal limit).",
                "散热诊断：CPU 与 GPU 单烤正常，但双烤偏热 — 共同散热回路满载吃紧（建议检查清灰，或达到机身散热上限）。");
        }
        if (comboPowerScaled)
        {
            return new(
                ComboCoolingDiagnosisKind.CombinedPowerBudget,
                "Диагноз охлаждения: температуры в норме на всех этапах; снижение мощности в CPU+GPU — штатный общий лимит питания ноутбука (TDP + TGP).",
                "Cooling diagnosis: temperatures look healthy across all stages; lower clocks/watts under CPU+GPU reflect the normal shared power budget (TDP + TGP).",
                "散热诊断：各阶段温度均正常；双烤功耗下降属于正常的整机功耗分配机制 (TDP + TGP)。");
        }

        return new(
            ComboCoolingDiagnosisKind.Healthy,
            "Диагноз охлаждения: система охлаждения и термоинтерфейс на обоих чипах в отличном состоянии.",
            "Cooling diagnosis: cooling system and thermal interface on both chips look healthy.",
            "散热诊断：双芯片散热系统与导热界面状态良好。");
    }

    internal const double GpuTgpPenaltyThresholdPercent = 82.0;

    internal static bool IsPowerSavingOrSmartPowerMode(string? powerModeLabel)
    {
        if (string.IsNullOrWhiteSpace(powerModeLabel))
            return false;
        string norm = NormalizePowerModeKey(powerModeLabel);
        return norm.Equals("Smart", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Quiet", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Silent", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Silent Performance", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Power Efficiency", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Power Saver", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("PowerSaver", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("BatterySaver", StringComparison.OrdinalIgnoreCase)
            || norm.Equals("Office", StringComparison.OrdinalIgnoreCase);
    }

    internal static CoolingDetailsReport BuildCoolingDetailsReport(ThermalLoadTestResult tr)
    {
        var metrics = new List<(string Label, string Value)>(12);
        if (tr.PeakCpuTempC.HasValue)
            metrics.Add((L.T("Температура CPU (плато / пик)", "CPU temp (plateau / peak)", "CPU 温度（稳态 / 峰值）"),
                tr.SustainedCpuTempC.HasValue ? $"{tr.SustainedCpuTempC.Value} °C / {tr.PeakCpuTempC.Value} °C" : $"{tr.PeakCpuTempC.Value} °C"));
        if (tr.PeakGpuTempC.HasValue)
        {
            int? gpuMedRow = tr.MeasureStats?.GpuTempC?.Median ?? tr.AvgGpuTempC;
            metrics.Add((L.T("Температура GPU (мед. / пик)", "GPU temp (med / peak)", "GPU 温度（中位 / 峰值）"),
                gpuMedRow.HasValue ? $"{gpuMedRow.Value} °C / {tr.PeakGpuTempC.Value} °C" : $"{tr.PeakGpuTempC.Value} °C"));
        }
        if (tr.RamPeakTempC.HasValue)
            metrics.Add((L.T("Пик температуры ОЗУ", "Peak RAM temp", "内存峰值温度"), $"{tr.RamPeakTempC.Value} °C"));
        if (tr.CoolDownDropC.HasValue)
            metrics.Add((L.T("Остывание (ΔT за фазу)", "Cool-down drop (ΔT)", "降温幅度 (ΔT)"),
                $"−{tr.CoolDownDropC.Value} °C ({tr.CoolDownDurationSeconds} {L.T("с", "s", "秒")})"));
        if (tr.Fan1MaxRpm.HasValue || tr.Fan2MaxRpm.HasValue)
            metrics.Add((L.T("Макс. обороты кулеров", "Max fan RPM", "风扇最高转速"),
                $"{tr.Fan1MaxRpm?.ToString() ?? "—"} / {tr.Fan2MaxRpm?.ToString() ?? "—"} RPM" + (tr.FanPwmMaxPercent.HasValue ? $" ({tr.FanPwmMaxPercent.Value}%)" : "")));
        if (tr.ThroughputDropPercent.HasValue)
            metrics.Add((L.T("Просадка CPU (троттлинг)", "CPU throughput drop", "CPU 性能回落"), $"{tr.ThroughputDropPercent.Value:0.0}%"));
        if (tr.GpuThroughputDropPercent.HasValue)
            metrics.Add((L.T("Просадка GPU (троттлинг)", "GPU throughput drop", "GPU 性能回落"), $"{tr.GpuThroughputDropPercent.Value:0.0}%"));
        if (tr.LoadProfile != ThermalLoadProfile.GpuD3d11 && tr.CpuBaseClockPercent.HasValue)
            metrics.Add((L.T("Удержание базовой частоты CPU", "CPU base clock hold", "CPU 基准频率保持率"), $"{tr.CpuBaseClockPercent.Value:0.0}%"));
        if (tr.GpuTgpPercent.HasValue)
            metrics.Add((L.T("Реализация лимита GPU (TGP)", "GPU TGP utilization", "GPU TGP 达成率"), $"{tr.GpuTgpPercent.Value:0.0}%"));
        if (tr.SustainedCpuWatts.HasValue)
            metrics.Add((L.T("Мощность CPU (плато)", "Sustained CPU power", "CPU 稳态功耗"), $"{tr.SustainedCpuWatts.Value:0.0} W"));
        if ((tr.AvgGpuWatts ?? tr.PeakGpuWatts) is { } gw)
            metrics.Add((L.T("Мощность GPU (сред./пик)", "GPU power (avg/peak)", "GPU 功耗（平均/峰值）"), $"{gw:0.0} W"));

        var penalties = new List<string>(6);
        if (tr.ThermalAutoStopped)
            penalties.Add(L.T("Сработал аварийный автостоп по перегреву (балл ограничен 15).", "Emergency overheat auto-stop triggered (capped at 15).", "触发过热保护停止（上限 15 分）。"));
        else if (tr.GpuDeviceRemovedTdr)
            penalties.Add(L.T("Произошёл сброс видеодрайвера (TDR) под нагрузкой (балл ограничен 15).", "GPU driver reset (TDR) occurred (capped at 15).", "负载下发生显卡驱动重置（上限 15 分）。"));
        else
        {
            if (tr.FansNotSpinningUnderLoad)
                penalties.Add(L.T("−45: кулеры не раскрутились под нагрузкой.", "−45: fans stayed idle under heavy load.", "−45：高负载下风扇未拉升。"));
            else if (tr.FanAsymmetryDetected)
                penalties.Add(L.T("−30: сильная асимметрия оборотов вентиляторов.", "−30: severe fan RPM asymmetry.", "−30：双风扇转速严重失衡。"));
            if (tr.BatteryDrainedOnAc)
                penalties.Add(L.T("−18: разряд АКБ при работе от сети (слабый БП).", "−18: battery drained on AC (weak charger).", "−18：插电时电池掉电（电源功率不足）。"));
            double worstDrop = Math.Max(tr.ThroughputDropPercent ?? 0.0, tr.GpuThroughputDropPercent ?? 0.0);
            if (worstDrop >= 5.0)
                penalties.Add(L.T($"−{Math.Min(35.0, (worstDrop - 5.0) * 1.4):0.#}: просадка производительности {worstDrop:0.0}% (троттлинг).",
                    $"−{Math.Min(35.0, (worstDrop - 5.0) * 1.4):0.#}: throughput drop {worstDrop:0.0}% (throttling).",
                    $"−{Math.Min(35.0, (worstDrop - 5.0) * 1.4):0.#}：性能回落 {worstDrop:0.0}%（降频）。"));
            bool checkCpu = tr.LoadProfile != ThermalLoadProfile.GpuD3d11;
            bool checkGpu = tr.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
            bool isComboProfile = tr.LoadProfile == ThermalLoadProfile.CpuAndGpu;
            bool isIntegratedGpu = tr.GpuTargetIsDiscrete == false;
            bool cpuIntentionallyCapped = IsCpuIntentionallyCapped(tr.CpuTurboBoostMode, tr.CpuMaxFreqMhz);
            bool healthyHighPowerCpuCeiling = IsHealthyHighPowerThermalCeiling(tr);
            int? effCpuDetail = tr.SustainedCpuTempC ?? tr.PeakCpuTempC;
            int? effGpuDetail = tr.MeasureStats?.GpuTempC?.Median ?? tr.AvgGpuTempC ?? tr.PeakGpuTempC;
            double cpuTempPen = checkCpu && effCpuDetail.HasValue ? ComputeCpuTempPenaltyV3(effCpuDetail.Value) : 0.0;
            double gpuTempPen = 0.0;
            bool usedSocFallbackDetail = false;
            if (checkGpu && effGpuDetail.HasValue)
                gpuTempPen = ComputeGpuTempPenaltyV3(effGpuDetail.Value, isIntegratedGpu);
            else if (tr.LoadProfile == ThermalLoadProfile.GpuD3d11 && isIntegratedGpu && effCpuDetail.HasValue)
            {
                gpuTempPen = ComputeGpuTempPenaltyV3(effCpuDetail.Value, isIntegrated: true);
                usedSocFallbackDetail = gpuTempPen > 0;
            }

            if (isComboProfile && cpuTempPen > 0 && gpuTempPen > 0)
            {
                double combinedPen = isIntegratedGpu
                    ? Math.Max(cpuTempPen, gpuTempPen)
                    : Math.Min(36.0, Math.Max(cpuTempPen, gpuTempPen) + 0.25 * Math.Min(cpuTempPen, gpuTempPen));
                penalties.Add(L.T(
                    $"−{combinedPen:0.#}: совместный нагрев CPU + GPU (CPU {effCpuDetail} °C, GPU {effGpuDetail} °C).",
                    $"−{combinedPen:0.#}: combined CPU + GPU heat (CPU {effCpuDetail} °C, GPU {effGpuDetail} °C).",
                    $"−{combinedPen:0.#}：CPU + GPU 双烤温升（CPU {effCpuDetail} °C，GPU {effGpuDetail} °C）。"));
            }
            else
            {
                if (cpuTempPen > 0 && effCpuDetail.HasValue)
                {
                    if (healthyHighPowerCpuCeiling)
                    {
                        string wPart = tr.SustainedCpuWatts.HasValue ? $" / {tr.SustainedCpuWatts.Value:0.0} {L.T("Вт", "W", "W")}" : "";
                        penalties.Add(L.T(
                            $"−{cpuTempPen:0.#}: высокая температура при стабильной мощности ({effCpuDetail} °C{wPart} — штатный тепловой потолок Turbo).",
                            $"−{cpuTempPen:0.#}: high temperature at steady power ({effCpuDetail} °C{wPart} — normal Turbo thermal ceiling).",
                            $"−{cpuTempPen:0.#}：稳定功耗下温度偏高（{effCpuDetail} °C{wPart} — 正常睿频温度上限）。"));
                    }
                    else
                    {
                        penalties.Add(L.T($"−{cpuTempPen:0.#}: высокая температура CPU ({effCpuDetail} °C).",
                            $"−{cpuTempPen:0.#}: high CPU temperature ({effCpuDetail} °C).",
                            $"−{cpuTempPen:0.#}：CPU 温度偏高（{effCpuDetail} °C）。"));
                    }
                }
                if (gpuTempPen > 0)
                {
                    if (usedSocFallbackDetail)
                        penalties.Add(L.T($"−{gpuTempPen:0.#}: высокая температура кристалла iGPU/SoC ({effCpuDetail} °C).",
                            $"−{gpuTempPen:0.#}: high iGPU/SoC die temperature ({effCpuDetail} °C).",
                            $"−{gpuTempPen:0.#}：核显/SoC 芯片温度偏高（{effCpuDetail} °C）。"));
                    else
                        penalties.Add(L.T($"−{gpuTempPen:0.#}: высокая температура GPU ({effGpuDetail} °C).",
                            $"−{gpuTempPen:0.#}: high GPU temperature ({effGpuDetail} °C).",
                            $"−{gpuTempPen:0.#}：GPU 温度偏高（{effGpuDetail} °C）。"));
                }
            }
            double baseClockThreshold = isComboProfile ? 70.0 : 95.0;
            double baseClockSlope = isComboProfile ? 0.6 : 0.55;
            if (checkCpu && tr.CpuBaseClockPercent is { } basePct && basePct < baseClockThreshold)
            {
                if (cpuIntentionallyCapped)
                {
                    metrics.Add((L.T("Ограничение CPU на тесте", "CPU cap during test", "测试时 CPU 限频"),
                        L.T("активен лимит частоты/Turbo (штраф за базовую частоту не начисляется)",
                            "frequency/Turbo cap active (base-clock penalty skipped)",
                            "已启用限频/关闭睿频（不扣基准频率分）")));
                }
                else
                {
                    penalties.Add(L.T($"−{Math.Min(18.0, (baseClockThreshold - basePct) * baseClockSlope):0.#}: CPU ниже базовой частоты ({basePct:0.0}%).",
                        $"−{Math.Min(18.0, (baseClockThreshold - basePct) * baseClockSlope):0.#}: CPU below base clock ({basePct:0.0}%).",
                        $"−{Math.Min(18.0, (baseClockThreshold - basePct) * baseClockSlope):0.#}：CPU 低于基准频率（{basePct:0.0}%）。"));
                }
            }
            if (checkGpu && !isComboProfile && tr.GpuTgpPercent is { } tgpPct && tgpPct < GpuTgpPenaltyThresholdPercent)
            {
                bool nonMaxBiosMode = IsPowerSavingOrSmartPowerMode(tr.PowerModeLabel);
                bool gpuPowerIntentionallyLimited = !tr.OnAcPower || tr.GpuClockLimitMhz > 0 || nonMaxBiosMode;
                if (gpuPowerIntentionallyLimited)
                {
                    string reasonText = !tr.OnAcPower
                        ? L.T("работа от батареи (штраф за TGP не начисляется)",
                            "running on battery (TGP penalty skipped)",
                            "电池供电模式（不扣 TGP 分）")
                        : tr.GpuClockLimitMhz > 0
                            ? L.T($"активен лимит частоты GPU ≤{tr.GpuClockLimitMhz} МГц (штраф за TGP не начисляется)",
                                $"GPU clock cap ≤{tr.GpuClockLimitMhz} MHz active (TGP penalty skipped)",
                                $"已限制 GPU 频率 ≤{tr.GpuClockLimitMhz} MHz（不扣 TGP 分）")
                            : L.T($"активен режим питания «{FormatPowerModeLabel(tr.PowerModeLabel)}» (штраф за TGP не начисляется)",
                                $"power mode '{FormatPowerModeLabel(tr.PowerModeLabel)}' active (TGP penalty skipped)",
                                $"当前处于“{FormatPowerModeLabel(tr.PowerModeLabel)}”模式（不扣 TGP 分）");
                    metrics.Add((L.T("Лимит мощности GPU", "GPU power cap", "GPU 功耗限制"), reasonText));
                }
                else if (ShouldPenalizeGpuTgp(tgpPct, effGpuDetail, tr.GpuThroughputDropPercent, false))
                {
                    penalties.Add(L.T($"−{Math.Min(18.0, (GpuTgpPenaltyThresholdPercent - tgpPct) * 0.6):0.#}: GPU ниже лимита мощности TGP ({tgpPct:0.0}%).",
                        $"−{Math.Min(18.0, (GpuTgpPenaltyThresholdPercent - tgpPct) * 0.6):0.#}: GPU below TGP target ({tgpPct:0.0}%).",
                        $"−{Math.Min(18.0, (GpuTgpPenaltyThresholdPercent - tgpPct) * 0.6):0.#}：GPU 低于 TGP 目标（{tgpPct:0.0}%）。"));
                }
            }
            int? coolPeakDetail = tr.LoadProfile == ThermalLoadProfile.GpuD3d11
                ? (tr.PeakGpuTempC ?? tr.PeakCpuTempC)
                : tr.PeakCpuTempC;
            int? coolInitDetail = tr.LoadProfile == ThermalLoadProfile.GpuD3d11
                ? (tr.InitialGpuTempC ?? tr.InitialCpuTempC)
                : tr.InitialCpuTempC;
            if (ComputeCoolDownRecoveryRatio(coolPeakDetail, tr.CoolDownDropC, tr.CoolDownDurationSeconds, coolInitDetail) is { } recDetail && recDetail < 0.36)
            {
                double cdPen = Math.Min(12.0, (0.36 - recDetail) * 30.0);
                int recPct = (int)Math.Round(recDetail * 100.0);
                penalties.Add(L.T($"−{cdPen:0.#}: медленное остывание (ΔT −{tr.CoolDownDropC} °C, сброс {recPct}%).",
                    $"−{cdPen:0.#}: slow cool-down recovery (ΔT −{tr.CoolDownDropC} °C, {recPct}% recovered).",
                    $"−{cdPen:0.#}：降温偏慢（ΔT −{tr.CoolDownDropC} °C，回落 {recPct}%）。"));
            }
            if (tr.VramErrorCount > 0)
                penalties.Add(L.T($"Обнаружены ошибки видеопамяти VRAM: {tr.VramErrorCount}.",
                    $"VRAM errors detected: {tr.VramErrorCount}.",
                    $"检测到显存错误：{tr.VramErrorCount}。"));
        }

        if (penalties.Count == 0)
            penalties.Add(L.T("Штрафов нет — система охлаждения работает стабильно.", "No penalties — cooling performed steadily.", "无扣分项 — 散热表现稳定。"));

        return new CoolingDetailsReport(
            Score: tr.CoolingScore ?? 0,
            VerdictLabel: FormatCoolingVerdict(tr),
            Metrics: metrics,
            Penalties: penalties);
    }

    internal static int GetCoolingVerdictSeverity(CoolingVerdict verdict) => verdict switch
    {
        CoolingVerdict.OverheatAutoStop => 90,
        CoolingVerdict.GpuTdrDetected => 85,
        CoolingVerdict.VramErrorsDetected => 80,
        CoolingVerdict.FanAnomaly => 75,
        CoolingVerdict.WeakCharger => 65,
        CoolingVerdict.ThermalThrottling => 50,
        CoolingVerdict.InterruptedBySuspend => 40,
        CoolingVerdict.Normal => 20,
        CoolingVerdict.Excellent => 10,
        _ => 0
    };

    internal static ThermalLoadTestResult? SelectWorstCoolingVerdictRun(params ThermalLoadTestResult?[] runs)
    {
        ThermalLoadTestResult? worst = null;
        int worstSev = -1;
        foreach (var r in runs)
        {
            if (r is null)
                continue;
            int sev = GetCoolingVerdictSeverity(r.Verdict);
            if (worst is null || sev > worstSev)
            {
                worst = r;
                worstSev = sev;
            }
        }
        return worst;
    }

    internal static CoolingDetailsReport BuildSplitCoolingDetailsReport(
        ThermalLoadTestResult cpuRun,
        ThermalLoadTestResult gpuRun,
        ThermalLoadTestResult? comboRun = null,
        ComboCoolingDiagnosis? comboDiag = null)
    {
        var cpuReport = BuildCoolingDetailsReport(cpuRun);
        var gpuReport = BuildCoolingDetailsReport(gpuRun);
        int combinedScore = CombineCoolingScores(cpuRun.CoolingScore, gpuRun.CoolingScore) ?? cpuRun.CoolingScore ?? gpuRun.CoolingScore ?? 0;

        bool comboCompleted = comboRun is not null && comboRun.CompletedFullDuration && !IsCriticalThermalFailure(comboRun);
        bool comboFaulted = comboRun is not null && (comboRun.ThermalAutoStopped || comboRun.GpuDeviceRemovedTdr || comboRun.Verdict is CoolingVerdict.FanAnomaly or CoolingVerdict.WeakCharger);
        double? sustainedCombinedW = comboCompleted
            ? ComputeSustainedCombinedWatts(comboRun, fallbackIsDiscreteGpu: gpuRun.GpuTargetIsDiscrete)
            : null;
        string unitW = L.T("Вт", "W", "W");

        var metrics = new List<(string Label, string Value)>(14);
        if (sustainedCombinedW is >= 1.0)
        {
            bool isDgpu = (comboRun!.GpuTargetIsDiscrete ?? gpuRun.GpuTargetIsDiscrete) == true;
            string detailWatts = "";
            if (isDgpu && comboRun.SustainedCpuWatts is >= 1.0 && comboRun.AvgGpuWatts is >= 1.0)
                detailWatts = $" (CPU {comboRun.SustainedCpuWatts.Value:0} + GPU {comboRun.AvgGpuWatts.Value:0} {unitW})";
            else if (!isDgpu)
                detailWatts = L.T(" (общий пакет SoC/APU)", " (total SoC/APU package)", "（整片 SoC/APU 功耗）");
            metrics.Add((
                L.T("Стабильный теплопакет (CPU + GPU)", "Sustained thermal budget (CPU + GPU)", "持续双烤功耗 (CPU + GPU)"),
                $"⚡ {sustainedCombinedW.Value:0} {unitW}{detailWatts}"));
        }
        if (cpuRun.PeakCpuTempC.HasValue)
        {
            metrics.Add((
                L.T("CPU: температура (плато / пик)", "CPU temp (plateau / peak)", "CPU 温度（稳态 / 峰值）"),
                cpuRun.SustainedCpuTempC.HasValue ? $"{cpuRun.SustainedCpuTempC.Value} °C / {cpuRun.PeakCpuTempC.Value} °C" : $"{cpuRun.PeakCpuTempC.Value} °C"));
        }
        int? effGpuMed = gpuRun.MeasureStats?.GpuTempC?.Median ?? gpuRun.AvgGpuTempC;
        if (gpuRun.PeakGpuTempC.HasValue)
        {
            string gpuLbl = gpuRun.GpuTargetIsDiscrete == false
                ? L.T("iGPU: температура (мед. / пик)", "iGPU temp (med / peak)", "核显温度（中位 / 峰值）")
                : L.T("dGPU: температура (мед. / пик)", "dGPU temp (med / peak)", "独显温度（中位 / 峰值）");
            metrics.Add((gpuLbl, effGpuMed.HasValue ? $"{effGpuMed.Value} °C / {gpuRun.PeakGpuTempC.Value} °C" : $"{gpuRun.PeakGpuTempC.Value} °C"));
        }
        if (cpuRun.SustainedCpuWatts.HasValue || (gpuRun.AvgGpuWatts ?? gpuRun.PeakGpuWatts).HasValue)
        {
            string cpuW = cpuRun.SustainedCpuWatts.HasValue ? $"{cpuRun.SustainedCpuWatts.Value:0.0} {unitW}" : "—";
            double? gw = gpuRun.AvgGpuWatts ?? gpuRun.PeakGpuWatts;
            string gpuW = gw.HasValue ? $"{gw.Value:0.0} {unitW}" : "—";
            metrics.Add((L.T("Мощность по отдельности (CPU / GPU)", "Individual power (CPU / GPU)", "单烤功耗（CPU / GPU）"), $"{cpuW} / {gpuW}"));
        }
        if (cpuRun.CoolDownDropC.HasValue || gpuRun.CoolDownDropC.HasValue)
        {
            string cdCpu = cpuRun.CoolDownDropC.HasValue ? $"−{cpuRun.CoolDownDropC.Value} °C" : "—";
            string cdGpu = gpuRun.CoolDownDropC.HasValue ? $"−{gpuRun.CoolDownDropC.Value} °C" : "—";
            metrics.Add((L.T("Остывание ΔT (CPU / GPU)", "Cool-down ΔT (CPU / GPU)", "降温 ΔT（CPU / GPU）"), $"{cdCpu} / {cdGpu}"));
        }
        int? maxF1 = new[] { cpuRun.Fan1MaxRpm, gpuRun.Fan1MaxRpm, comboRun?.Fan1MaxRpm }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Max() is > 0 and var f1 ? f1 : null;
        int? maxF2 = new[] { cpuRun.Fan2MaxRpm, gpuRun.Fan2MaxRpm, comboRun?.Fan2MaxRpm }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Max() is > 0 and var f2 ? f2 : null;
        int? maxPwm = new[] { cpuRun.FanPwmMaxPercent, gpuRun.FanPwmMaxPercent, comboRun?.FanPwmMaxPercent }.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(-1).Max() is >= 0 and var fp ? fp : null;
        if (maxF1.HasValue || maxF2.HasValue)
        {
            metrics.Add((L.T("Макс. обороты кулеров", "Max fan RPM", "风扇最高转速"),
                $"{maxF1?.ToString() ?? "—"} / {maxF2?.ToString() ?? "—"} RPM" + (maxPwm.HasValue ? $" ({maxPwm.Value}%)" : "")));
        }
        if (cpuRun.ThroughputDropPercent.HasValue || gpuRun.GpuThroughputDropPercent.HasValue)
        {
            string cDrop = cpuRun.ThroughputDropPercent.HasValue ? $"{cpuRun.ThroughputDropPercent.Value:0.0}%" : "—";
            string gDrop = gpuRun.GpuThroughputDropPercent.HasValue ? $"{gpuRun.GpuThroughputDropPercent.Value:0.0}%" : "—";
            metrics.Add((L.T("Просадка (CPU / GPU)", "Drop (CPU / GPU)", "性能回落（CPU / GPU）"), $"{cDrop} / {gDrop}"));
        }
        if (cpuRun.CpuBaseClockPercent.HasValue)
            metrics.Add((L.T("Удержание базовой частоты CPU", "CPU base clock hold", "CPU 基准频率保持率"), $"{cpuRun.CpuBaseClockPercent.Value:0.0}%"));
        if (gpuRun.GpuTgpPercent.HasValue)
            metrics.Add((L.T("Реализация лимита GPU (TGP)", "GPU TGP utilization", "GPU TGP 达成率"), $"{gpuRun.GpuTgpPercent.Value:0.0}%"));

        // Stage 4 simultaneous CPU + GPU breakdown (temperatures, stability, cool-down)
        if (comboCompleted && comboRun is not null)
        {
            int? cMed = comboRun.MeasureStats?.CpuTempC?.Median ?? comboRun.SustainedCpuTempC;
            int? gMed = comboRun.MeasureStats?.GpuTempC?.Median ?? comboRun.AvgGpuTempC;
            var s4Parts = new List<string>(4);
            if (cMed.HasValue || gMed.HasValue)
                s4Parts.Add($"CPU {cMed?.ToString() ?? "—"} °C / GPU {gMed?.ToString() ?? "—"} °C");
            double? combDrop = (comboRun.ThroughputDropPercent.HasValue || comboRun.GpuThroughputDropPercent.HasValue)
                ? Math.Max(comboRun.ThroughputDropPercent ?? 0.0, comboRun.GpuThroughputDropPercent ?? 0.0)
                : null;
            double? combStab = ComputeStabilityPercent(combDrop);
            if (combStab.HasValue)
                s4Parts.Add($"{combStab.Value:0.0}%");
            if (comboRun.CoolDownDropC is > 0)
                s4Parts.Add($"−{comboRun.CoolDownDropC.Value} °C");
            if (s4Parts.Count > 0)
                metrics.Add((L.T("Совместная нагрузка (CPU + GPU)", "Simultaneous load (CPU + GPU)", "双烤阶段 (CPU + GPU)"), string.Join(" · ", s4Parts)));
        }

        string noPenText = L.T("Штрафов нет — система охлаждения работает стабильно.", "No penalties — cooling performed steadily.", "无扣分项 — 散热表现稳定。");
        var penalties = new List<string>(10);
        foreach (string p in cpuReport.Penalties)
        {
            if (p != noPenText)
                penalties.Add($"[CPU] {p}");
        }
        foreach (string p in gpuReport.Penalties)
        {
            if (p != noPenText)
                penalties.Add($"[GPU] {p}");
        }
        if ((comboCompleted || comboFaulted) && comboRun is not null)
        {
            if (comboRun.ThermalAutoStopped)
                penalties.Add(L.T("[CPU + GPU] Сработала аварийная термозащита (автостоп перегрева).", "[CPU + GPU] Emergency overheat protection triggered.", "[CPU + GPU] 触发过热紧急保护中止。"));
            if (comboRun.GpuDeviceRemovedTdr)
                penalties.Add(L.T("[CPU + GPU] Произошёл сброс видеодрайвера (TDR).", "[CPU + GPU] GPU driver reset (TDR) occurred.", "[CPU + GPU] 发生显卡驱动重置 (TDR)。"));
            if (comboRun.BatteryDrainedOnAc)
                penalties.Add(L.T("[CPU + GPU] Разряд батареи при подключённом блоке питания (слабый БП).", "[CPU + GPU] Battery drained while plugged into AC power (weak charger).", "[CPU + GPU] 插电双烤时电池掉电（电源适配器功率不足）。"));
            if (comboRun.FansNotSpinningUnderLoad)
                penalties.Add(L.T("[CPU + GPU] Вентиляторы не раскрутились под полной нагрузкой.", "[CPU + GPU] Fans did not spin up under combined load.", "[CPU + GPU] 双烤满载下风扇未起转。"));
            if (comboRun.FanAsymmetryDetected)
                penalties.Add(L.T("[CPU + GPU] Обнаружена асимметрия вентиляторов (один кулер стоит).", "[CPU + GPU] Fan asymmetry detected (one fan stopped).", "[CPU + GPU] 检测到双风扇异常（单风扇停转）。"));
            if (comboRun.VramErrorCount > 0)
                penalties.Add(L.T($"[CPU + GPU] Ошибки видеопамяти VRAM ({comboRun.VramErrorCount}).", $"[CPU + GPU] VRAM errors detected ({comboRun.VramErrorCount}).", $"[CPU + GPU] 检测到显存错误（{comboRun.VramErrorCount}）。"));
        }
        if (comboDiag is { Kind: not ComboCoolingDiagnosisKind.None })
            penalties.Add(comboDiag.GetSummary());
        if (penalties.Count == 0)
            penalties.Add(noPenText);

        var worstVerdictRun = SelectWorstCoolingVerdictRun(cpuRun, gpuRun, comboCompleted || comboFaulted ? comboRun : null) ?? cpuRun;
        return new CoolingDetailsReport(
            Score: combinedScore,
            VerdictLabel: FormatCoolingVerdict(worstVerdictRun),
            Metrics: metrics,
            Penalties: penalties);
    }

    internal static IReadOnlyList<(ThermalLoadProfile Profile, GpuStressTarget Target, string LabelRu, string LabelEn, string LabelZh)> BuildComboTestSequence(bool hasDiscreteNvidiaGpu)
        => hasDiscreteNvidiaGpu
            ? [
                (ThermalLoadProfile.AllCoreCooling, GpuStressTarget.Integrated, "CPU", "CPU", "CPU"),
                (ThermalLoadProfile.GpuD3d11, GpuStressTarget.Discrete, "dGPU", "dGPU", "dGPU"),
                (ThermalLoadProfile.CpuAndGpu, GpuStressTarget.Discrete, "CPU + dGPU", "CPU + dGPU", "CPU + dGPU")
              ]
            : [
                (ThermalLoadProfile.AllCoreCooling, GpuStressTarget.Integrated, "CPU", "CPU", "CPU"),
                (ThermalLoadProfile.GpuD3d11, GpuStressTarget.Integrated, "iGPU", "iGPU", "iGPU"),
                (ThermalLoadProfile.CpuAndGpu, GpuStressTarget.Integrated, "CPU + iGPU", "CPU + iGPU", "CPU + iGPU")
              ];

    internal static bool TryGetConfiguredGpuOcOffsets(out int coreMhz, out int memMhz)
    {
        coreMhz = 0;
        memMhz = 0;
        if (!HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
            return false;

        // Strictly avoid waking a sleeping dGPU: inspect cached offsets and saved profile configs only.
        if (GpuOverclockController.LastKnownCoreMhz != 0 || GpuOverclockController.LastKnownMemMhz != 0)
        {
            coreMhz = GpuOverclockController.LastKnownCoreMhz;
            memMhz = GpuOverclockController.LastKnownMemMhz;
            return true;
        }

        for (int i = 0; i < SystemProfileService.MaxSlots; i++)
        {
            var prof = SystemProfileService.GetProfileSnapshotForUi(i);
            if (prof is { Enabled: true, ApplyGpuOc: true } && (prof.GpuCoreOffsetMhz != 0 || prof.GpuMemOffsetMhz != 0))
            {
                coreMhz = prof.GpuCoreOffsetMhz;
                memMhz = prof.GpuMemOffsetMhz;
                return true;
            }
        }
        return false;
    }

    internal static bool IsCpuIntentionallyCapped(int? cpuTurboBoostMode, int? cpuMaxFreqMhz, int? cpuMaxThrottlePercent = null)
        => cpuTurboBoostMode == 0 || cpuMaxFreqMhz is > 0 || cpuMaxThrottlePercent is > 0 and < 100;

    internal static bool IsGpuNegativeOffsetOnly(int coreOffsetMhz, int memOffsetMhz)
        => (coreOffsetMhz < 0 || memOffsetMhz < 0) && coreOffsetMhz <= 0 && memOffsetMhz <= 0;

    internal static double? ComputeStabilityPercent(double? dropPercent)
        => dropPercent.HasValue && !double.IsNaN(dropPercent.Value) && !double.IsInfinity(dropPercent.Value)
            ? Math.Round(Math.Clamp(100.0 - dropPercent.Value, 0.0, 100.0), 1, MidpointRounding.AwayFromZero)
            : null;

    internal static int? ConvertDedicatedVramMbToGb(int vramMb)
        => vramMb >= 512 ? Math.Max(1, (int)Math.Round(vramMb / 1024.0, MidpointRounding.AwayFromZero)) : null;

    internal static string FormatGpuTuningShort(bool ocEnabled, int coreOffsetMhz, int memOffsetMhz, int clockLimitMhz, string? fallbackOcLabel = null)
    {
        var parts = new List<string>(2);
        if (coreOffsetMhz != 0 || memOffsetMhz != 0)
        {
            string delta = $"{coreOffsetMhz:+0;-0;0}/{memOffsetMhz:+0;-0;0} MHz";
            parts.Add(IsGpuNegativeOffsetOnly(coreOffsetMhz, memOffsetMhz)
                ? $"▼ GPU {delta}"
                : $"▲ GPU {delta}");
        }
        else if (ocEnabled && !string.IsNullOrWhiteSpace(fallbackOcLabel))
        {
            string clean = fallbackOcLabel.Trim();
            if (!clean.Contains("MHz", StringComparison.OrdinalIgnoreCase))
                clean += " MHz";
            parts.Add(clean.StartsWith("-", StringComparison.Ordinal) || clean.StartsWith("−", StringComparison.Ordinal)
                ? $"▼ GPU {clean}"
                : $"▲ GPU {clean}");
        }
        else if (ocEnabled)
        {
            parts.Add("▲ GPU OC");
        }

        if (clockLimitMhz > 0)
            parts.Add($"GPU ≤{clockLimitMhz} MHz");

        return parts.Count > 0 ? string.Join(" · ", parts) : L.T("Сток", "Stock", "默认");
    }

    internal static string FormatHistoryPresetLabel(string? rawPresetLabel, ThermalLoadProfile profile, int durationSeconds)
    {
        if (string.Equals(rawPresetLabel, "Standard", StringComparison.OrdinalIgnoreCase))
            return L.T("Стандарт", "Standard", "标准");
        if (string.Equals(rawPresetLabel, "Deep", StringComparison.OrdinalIgnoreCase))
            return L.T("Глубокий", "Deep", "深度");
        if (profile == ThermalLoadProfile.SingleCore
            || string.Equals(rawPresetLabel, "Quick", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawPresetLabel, "SingleCore", StringComparison.OrdinalIgnoreCase))
            return L.T("1 ядро", "1-Core", "单核");
        if (!string.IsNullOrWhiteSpace(rawPresetLabel) && !rawPresetLabel.EndsWith("s", StringComparison.OrdinalIgnoreCase))
            return rawPresetLabel;
        return durationSeconds >= 240
            ? L.T("Глубокий", "Deep", "深度")
            : L.T("Стандарт", "Standard", "标准");
    }

    internal static string FormatCpuLimitsShort(int? turboBoostMode, int? maxFreqMhz, int? maxThrottlePercent, int? eppPercent, bool includeTurboMode = true)
    {
        var parts = new List<string>(4);
        if (includeTurboMode && turboBoostMode.HasValue)
        {
            if (turboBoostMode.Value == 0)
                parts.Add(L.T("Turbo выкл.", "Turbo off", "关闭睿频"));
            else if (turboBoostMode.Value == 3)
                parts.Add(L.T("Turbo: Эфф.", "Turbo: Eff.", "睿频：节能"));
            else if (turboBoostMode.Value == 1)
                parts.Add(L.T("Turbo: Вкл.", "Turbo: On", "睿频：开启"));
        }
        if (maxFreqMhz is > 0)
            parts.Add($"CPU ≤{maxFreqMhz.Value}");
        if (maxThrottlePercent is > 0 and < 100)
            parts.Add($"CPU ≤{maxThrottlePercent.Value}%");
        if (eppPercent is >= 65 and <= 100)
            parts.Add($"EPP {eppPercent.Value}%");
        return string.Join(" • ", parts);
    }

    internal static string FormatHistoryConditionsSummary(BenchmarkHistoryEntry e)
    {
        string modeLabel = FormatPowerModeLabel(e.PowerModeLabel);
        if (string.Equals(modeLabel, "Производительный", StringComparison.Ordinal))
            modeLabel = "Произв.";
        else if (string.Equals(modeLabel, "Performance", StringComparison.Ordinal))
            modeLabel = "Perf.";

        var parts = new List<string>(6)
        {
            e.OnAcPower ? "AC" : L.T("АКБ", "Bat", "电池"),
            modeLabel
        };

        bool isCpuStage = e.LoadProfile != ThermalLoadProfile.GpuD3d11;
        string cpuLim = FormatCpuLimitsShort(e.CpuTurboBoostMode, e.CpuMaxFreqMhz, e.CpuMaxThrottlePercent, e.CpuEppPercent, includeTurboMode: isCpuStage);
        if (!string.IsNullOrWhiteSpace(cpuLim))
            parts.Add(cpuLim);

        bool isGpuStage = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        bool hasGpuTuning = e.GpuOcEnabled || e.GpuCoreOffsetMhz != 0 || e.GpuMemOffsetMhz != 0 || e.GpuClockLimitMhz > 0;
        if (isGpuStage || hasGpuTuning)
        {
            string gpuTun = FormatGpuTuningShort(e.GpuOcEnabled, e.GpuCoreOffsetMhz, e.GpuMemOffsetMhz, e.GpuClockLimitMhz, e.GpuOcLabel);
            parts.Add(gpuTun);
        }

        if (!e.IsDiscreteGpu && isGpuStage && FormatIgpuPowerModeLocalized(e.IgpuPowerMode) is { } igpuModeTxt)
            parts.Add($"iGPU: {igpuModeTxt}");

        if (!string.IsNullOrWhiteSpace(e.DisplayOutput))
            parts.Add(FormatDisplayOutputLocalized(e.DisplayOutput, compact: true));

        parts.Add(FormatHistoryPresetLabel(e.PresetLabel, e.LoadProfile, e.DurationSeconds));
        if (e.BenchVersion > 0)
            parts.Add($"v{e.BenchVersion}");
        return string.Join(" • ", parts);
    }

    /// <summary>
    /// Formats run conditions cleanly into 1–2 explicit lines for the Step 5 local history grid
    /// so WinForms WordBreak never leaves a dangling separator bullet at the end of line 1.
    /// </summary>
    internal static string FormatHistoryConditionsForGrid(BenchmarkHistoryEntry e)
    {
        string modeLabel = FormatPowerModeLabel(e.PowerModeLabel);
        if (string.Equals(modeLabel, "Производительный", StringComparison.Ordinal))
            modeLabel = "Произв.";
        else if (string.Equals(modeLabel, "Performance", StringComparison.Ordinal))
            modeLabel = "Perf.";

        var line1 = new List<string>(4)
        {
            (e.OnAcPower ? "⚡ AC" : L.T("🔋 АКБ", "🔋 Bat", "🔋 电池")),
            modeLabel
        };

        bool isCpuStage = e.LoadProfile != ThermalLoadProfile.GpuD3d11;
        string cpuLim = FormatCpuLimitsShort(e.CpuTurboBoostMode, e.CpuMaxFreqMhz, e.CpuMaxThrottlePercent, e.CpuEppPercent, includeTurboMode: isCpuStage);
        if (!string.IsNullOrWhiteSpace(cpuLim))
            line1.Add(cpuLim);

        bool isGpuStage = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        bool hasGpuTuning = e.GpuOcEnabled || e.GpuCoreOffsetMhz != 0 || e.GpuMemOffsetMhz != 0 || e.GpuClockLimitMhz > 0;
        if (isGpuStage || hasGpuTuning)
        {
            string gpuTun = FormatGpuTuningShort(e.GpuOcEnabled, e.GpuCoreOffsetMhz, e.GpuMemOffsetMhz, e.GpuClockLimitMhz, e.GpuOcLabel);
            line1.Add(gpuTun);
        }

        if (!e.IsDiscreteGpu && isGpuStage && FormatIgpuPowerModeLocalized(e.IgpuPowerMode, compact: true) is { } igpuGridTxt)
            line1.Add($"iGPU: {igpuGridTxt}");

        var line2 = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(e.DisplayOutput))
            line2.Add(FormatDisplayOutputLocalized(e.DisplayOutput, compact: true));
        line2.Add(FormatHistoryPresetLabel(e.PresetLabel, e.LoadProfile, e.DurationSeconds));
        if (e.BenchVersion > 0)
            line2.Add($"v{e.BenchVersion}");

        string top = string.Join(" · ", line1);
        string bottom = string.Join(" · ", line2);
        return bottom.Length > 0 ? $"{top}\n{bottom}" : top;
    }

    internal static bool IsPowerModeMax(string? powerModeKey, bool supportsHonorWinModes, bool hasDiscreteNvidiaGpu)
    {
        string norm = NormalizePowerModeKey(powerModeKey);
        if (supportsHonorWinModes)
            return string.Equals(norm, "Ultimate HUNTER", StringComparison.OrdinalIgnoreCase);
        if (hasDiscreteNvidiaGpu)
            return string.Equals(norm, "HUNTER", StringComparison.OrdinalIgnoreCase);
        return string.Equals(norm, "Performance", StringComparison.OrdinalIgnoreCase)
            || string.Equals(norm, "HUNTER", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsCurrentPowerModeMax()
    {
        var cap = HardwareCapabilities.Current;
        return IsPowerModeMax(CaptureCurrentPowerModeKey(), cap.SupportsHonorWinModes, cap.HasDiscreteNvidiaGpu);
    }

    internal static string FormatGpuOcTag(bool enabled, int coreMhz, int memMhz)
    {
        if (!enabled)
            return L.T("GPU штатно", "GPU stock", "GPU 默认");
        string c = coreMhz != 0 ? $"Core {coreMhz:+0;-0;0} MHz" : "";
        string m = memMhz != 0 ? $"Mem {memMhz:+0;-0;0} MHz" : "";
        string details = string.Join(", ", new[] { c, m }.Where(x => x.Length > 0));
        return details.Length > 0
            ? L.T($"GPU OC ({details})", $"GPU OC ({details})", $"GPU 超频（{details}）")
            : L.T("GPU OC", "GPU OC", "GPU 超频");
    }

    internal static bool IsBaselineGpuDiscrete(ThermalBaselineRecord? gpuBase, bool laptopHasDiscreteGpu)
    {
        if (gpuBase is null)
            return false;
        if (gpuBase.GpuTargetIsDiscrete.HasValue)
            return gpuBase.GpuTargetIsDiscrete.Value;
        if (gpuBase.GpuPowerLimitWatts is >= 15.0 || gpuBase.PeakGpuTempC.HasValue || gpuBase.VramAllocatedMb >= 1024)
            return true;
        return laptopHasDiscreteGpu && gpuBase.GpuScore is >= 7_200;
    }

    internal static int? ComputeComboScore(int? cpuScore, int? gpuScore)
    {
        // Strict Combo (like 3DMark Time Spy / PCMark): never masquerade a single CPU-only or GPU-only test as Combo.
        // Scale factor 1.5 brings v7 normalized GPU (÷25) Combo cleanly into the ~5,000–15,000 range.
        if (cpuScore is > 0 && gpuScore is > 0)
            return Math.Max(1, (int)Math.Round(Math.Pow(cpuScore.Value, 0.55) * Math.Pow(gpuScore.Value, 0.45) * 1.5));
        return null;
    }

    internal static double? ComputeCoolDownRecoveryRatio(
        int? peakTempC,
        int? coolDownDropC,
        int coolDownDurationSeconds,
        int? initialTempC = null)
    {
        if (!coolDownDropC.HasValue || coolDownDurationSeconds < 15 || !peakTempC.HasValue || peakTempC.Value < 70)
            return null;
        int baseTempC = initialTempC is >= 25 and <= 65
            ? Math.Clamp(initialTempC.Value, 38, 55)
            : 45;
        return coolDownDropC.Value / Math.Max(15.0, peakTempC.Value - baseTempC);
    }

    internal static double ComputeCpuTempPenaltyV3(int cpuT)
    {
        if (cpuT <= 78) return 0.0;
        if (cpuT <= 106) return Math.Min(34.0, (cpuT - 78) * 0.8);
        return Math.Min(34.0, (106 - 78) * 0.8 + (cpuT - 106) * 3.0);
    }

    internal static double ComputeGpuTempPenaltyV3(int gpuT, bool isIntegrated)
    {
        if (isIntegrated)
        {
            if (gpuT <= 84) return 0.0;
            if (gpuT <= 96) return Math.Min(32.0, (gpuT - 84) * 1.1);
            return Math.Min(32.0, (96 - 84) * 1.1 + (gpuT - 96) * 3.5);
        }
        if (gpuT <= 76) return 0.0;
        if (gpuT <= 84) return Math.Min(32.0, (gpuT - 76) * 1.5);
        return Math.Min(32.0, (84 - 76) * 1.5 + (gpuT - 84) * 3.5);
    }

    internal static bool IsCoolingThermalStress(
        int? peakCpuTempC,
        int? sustainedCpuTempC,
        double? cpuThroughputDropPercent,
        double? cpuBaseClockPercent,
        int? coolDownDropC,
        int coolDownDurationSeconds,
        bool cpuIntentionallyCapped = false,
        int? initialTempC = null)
    {
        int? effCpu = sustainedCpuTempC ?? peakCpuTempC;
        bool severeTemp = effCpu is >= 107 || peakCpuTempC is >= 109;
        bool realDrop = cpuThroughputDropPercent is >= 5.0;
        bool lowClock = !cpuIntentionallyCapped && cpuBaseClockPercent is < 92.0;
        bool badCoolHot = effCpu is >= 90
            && ComputeCoolDownRecoveryRatio(peakCpuTempC ?? effCpu, coolDownDropC, coolDownDurationSeconds, initialTempC) is { } rec
            && rec < 0.36;
        return severeTemp || realDrop || lowClock || badCoolHot;
    }

    internal static bool ShouldPenalizeGpuTgp(
        double? gpuTgpPercent,
        int? effectiveGpuTempC,
        double? gpuThroughputDropPercent,
        bool gpuPowerIntentionallyLimited)
    {
        if (gpuPowerIntentionallyLimited || gpuTgpPercent is null || gpuTgpPercent.Value >= GpuTgpPenaltyThresholdPercent)
            return false;
        // Voltage-wall safe check for 140W RTX 4050/4060/4070 laptops running cool without throttling.
        return gpuTgpPercent.Value <= 60.0 || effectiveGpuTempC is >= 82 || gpuThroughputDropPercent is >= 5.0;
    }

    internal static int? CombineCoolingScores(int? cpuScore, int? gpuScore)
        => (cpuScore, gpuScore) switch
        {
            (int c, int g) => CombineCoolingScorePair(c, g),
            (int c, null) => c,
            (null, int g) => g,
            _ => null
        };

    private static int CombineCoolingScorePair(int c, int g)
    {
        int min = Math.Min(c, g);
        int max = Math.Max(c, g);
        double w = Math.Clamp((min - 65.0) / 20.0, 0.0, 1.0) * 0.25;
        return (int)Math.Round(min + w * (max - min), MidpointRounding.AwayFromZero);
    }

    internal static bool IsHealthyHighPowerThermalCeiling(
        ThermalLoadProfile profile,
        int? peakCpuTempC,
        int? sustainedCpuTempC,
        double? cpuThroughputDropPercent,
        double? cpuBaseClockPercent,
        double? sustainedCpuWatts,
        int? coolDownDropC,
        int coolDownDurationSeconds,
        bool cpuIntentionallyCapped = false,
        int? initialTempC = null)
    {
        if (profile == ThermalLoadProfile.GpuD3d11)
            return false;

        int? effCpu = sustainedCpuTempC ?? peakCpuTempC;
        if (effCpu is null || effCpu.Value < 95 || effCpu.Value > 106)
            return false;
        if (peakCpuTempC is >= 109)
            return false;

        return !IsCoolingThermalStress(
            peakCpuTempC, sustainedCpuTempC, cpuThroughputDropPercent,
            cpuBaseClockPercent, coolDownDropC, coolDownDurationSeconds,
            cpuIntentionallyCapped, initialTempC);
    }

    internal static bool IsHealthyHighPowerThermalCeiling(ThermalLoadTestResult tr)
        => IsHealthyHighPowerThermalCeiling(
            tr.LoadProfile,
            tr.PeakCpuTempC,
            tr.SustainedCpuTempC,
            tr.ThroughputDropPercent,
            tr.CpuBaseClockPercent,
            tr.SustainedCpuWatts,
            tr.CoolDownDropC,
            tr.CoolDownDurationSeconds,
            IsCpuIntentionallyCapped(tr.CpuTurboBoostMode, tr.CpuMaxFreqMhz),
            tr.InitialCpuTempC);

    internal static int ComputeCoolingScore(
        ThermalLoadProfile profile,
        int? peakCpuTempC,
        int? sustainedCpuTempC,
        int? peakGpuTempC,
        double? cpuThroughputDropPercent,
        double? gpuThroughputDropPercent,
        double? cpuBaseClockPercent,
        double? gpuTgpPercent,
        int? coolDownDropC,
        int coolDownDurationSeconds,
        bool batteryDrainedOnAc,
        bool thermalAutoStopped,
        bool fanAsymmetry,
        bool fansNotSpinning,
        bool gpuTdrDetected,
        int vramErrorCount = 0,
        int? avgGpuTempC = null,
        bool? gpuTargetIsDiscrete = null,
        bool cpuIntentionallyCapped = false,
        double? sustainedCpuWatts = null,
        bool onAcPower = true,
        int gpuClockLimitMhz = 0,
        string? powerModeLabel = null,
        bool dualFanExpected = true,
        int? initialTempC = null)
    {
        if (thermalAutoStopped || gpuTdrDetected)
            return 15;

        double score = 100.0;

        if (fansNotSpinning) score -= 45;
        else if (fanAsymmetry) score -= 30;
        if (batteryDrainedOnAc) score -= 18;

        // Throughput retention (throttling penalty inside measure phase; warmup excluded)
        double worstDrop = Math.Max(cpuThroughputDropPercent ?? 0.0, gpuThroughputDropPercent ?? 0.0);
        if (worstDrop >= 5.0)
            score -= Math.Min(35.0, (worstDrop - 5.0) * 1.4);

        // CoolingScore v3 smooth piecewise-linear temperature curves (zero binary jumps)
        bool checkCpu = profile != ThermalLoadProfile.GpuD3d11;
        bool checkGpu = profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        bool isComboProfile = profile == ThermalLoadProfile.CpuAndGpu;
        bool isIntegratedGpu = gpuTargetIsDiscrete == false;

        double cpuTempPen = 0.0;
        if (checkCpu && (sustainedCpuTempC ?? peakCpuTempC) is { } cpuT)
            cpuTempPen = ComputeCpuTempPenaltyV3(cpuT);

        double gpuTempPen = 0.0;
        if (checkGpu && (avgGpuTempC ?? peakGpuTempC) is { } gpuT)
            gpuTempPen = ComputeGpuTempPenaltyV3(gpuT, isIntegratedGpu);
        else if (profile == ThermalLoadProfile.GpuD3d11
                 && isIntegratedGpu
                 && !avgGpuTempC.HasValue
                 && !peakGpuTempC.HasValue
                 && (sustainedCpuTempC ?? peakCpuTempC) is { } socT)
            gpuTempPen = ComputeGpuTempPenaltyV3(socT, isIntegrated: true);

        if (isComboProfile && cpuTempPen > 0 && gpuTempPen > 0)
        {
            // Single-die CPU+iGPU shares one die temperature (avoid double-counting);
            // dual-chip CPU+dGPU adds a moderate +0.25 shared-loop load weight (capped at 36).
            score -= isIntegratedGpu
                ? Math.Max(cpuTempPen, gpuTempPen)
                : Math.Min(36.0, Math.Max(cpuTempPen, gpuTempPen) + 0.25 * Math.Min(cpuTempPen, gpuTempPen));
        }
        else
        {
            score -= cpuTempPen + gpuTempPen;
        }

        // Power/clock realization:
        // In combined CPU+GPU soak, Dynamic Boost / SmartShift legitimately trims CPU clocks and GPU TGP —
        // skip TGP penalty and only penalize catastrophic CPU clock collapse (< 70% base).
        if (checkCpu && !cpuIntentionallyCapped && cpuBaseClockPercent is { } basePct)
        {
            if (isComboProfile)
            {
                if (basePct < 70.0)
                    score -= Math.Min(18.0, (70.0 - basePct) * 0.6);
            }
            else if (basePct < 95.0)
            {
                score -= Math.Min(18.0, (95.0 - basePct) * 0.55);
            }
        }
        bool gpuPowerIntentionallyLimited = isComboProfile || !onAcPower || gpuClockLimitMhz > 0 || IsPowerSavingOrSmartPowerMode(powerModeLabel);
        if (checkGpu && ShouldPenalizeGpuTgp(gpuTgpPercent, avgGpuTempC ?? peakGpuTempC, gpuThroughputDropPercent, gpuPowerIntentionallyLimited))
            score -= Math.Min(18.0, (GpuTgpPenaltyThresholdPercent - gpuTgpPercent!.Value) * 0.6);

        // Relative cool-down recovery rate (adaptive idle baseline Clamp(initialTempC ?? 45, 38, 55))
        int? coolPeak = profile == ThermalLoadProfile.GpuD3d11
            ? (peakGpuTempC ?? peakCpuTempC)
            : peakCpuTempC;
        if (ComputeCoolDownRecoveryRatio(coolPeak, coolDownDropC, coolDownDurationSeconds, initialTempC) is { } rec && rec < 0.36)
            score -= Math.Min(12.0, (0.36 - rec) * 30.0);

        if (vramErrorCount > 0)
            score = Math.Min(score - 25.0, 65.0);

        return Math.Clamp((int)Math.Round(score, MidpointRounding.AwayFromZero), 0, 100);
    }

    internal static int? ComputeCpuScore(double avgMopsPerSec)
        => avgMopsPerSec > 0.01
            ? Math.Max(1, (int)Math.Round(avgMopsPerSec * 10.0))
            : null;

    internal static int? ComputeCpuSingleScore(double avgSingleCoreMops)
        => ComputeCpuScore(avgSingleCoreMops);

    internal static int? ComputeCpuMultiScore(double avgMultiCoreMops)
        => ComputeCpuScore(avgMultiCoreMops);

    internal static int? ComputeCompositeCpuScore(int? singleScore, int? multiScore)
    {
        if (singleScore is > 0 && multiScore is > 0)
            return Math.Max(1, (int)Math.Round(Math.Pow(singleScore.Value, 0.25) * Math.Pow(multiScore.Value, 0.75)));
        if (multiScore is > 0)
            return Math.Max(1, multiScore.Value);
        if (singleScore is > 0)
            return Math.Max(1, singleScore.Value);
        return null;
    }

    internal static ThermalLoadTestResult MergeThermalSlotResult(ThermalLoadTestResult? existing, ThermalLoadTestResult incoming)
    {
        if (incoming.LoadProfile == ThermalLoadProfile.SingleCore
            && existing is not null
            && existing.LoadProfile != ThermalLoadProfile.SingleCore
            && existing.CpuMultiScore is > 0)
        {
            if (incoming.CompletedFullDuration
                && !incoming.InterruptedBySuspend
                && !incoming.ThermalAutoStopped
                && !HasRunIntegrityWarning(incoming)
                && !HasRunIntegrityWarning(existing)
                && AreSlotsCompatibleForSplit(existing, incoming, comparePreset: false)
                && incoming.CpuSingleScore is > 0)
            {
                int? compositeCpu = ComputeCompositeCpuScore(incoming.CpuSingleScore, existing.CpuMultiScore);
                int? combo = existing.LoadProfile == ThermalLoadProfile.CpuAndGpu
                    ? null
                    : ComputeOverallPerformanceScore(incoming.CpuSingleScore, existing.CpuMultiScore, existing.GpuScore);
                return existing with
                {
                    CpuSingleScore = incoming.CpuSingleScore,
                    CpuScore = compositeCpu,
                    ComboScore = combo
                };
            }
            return existing;
        }

        // Preserve Single-Core score from an earlier standalone/Stage-1 SingleCore run when Multi-Core completes next
        // strictly if both runs are clean and share identical power/mode/limit conditions.
        if (incoming.LoadProfile != ThermalLoadProfile.SingleCore
            && incoming.CpuSingleScore is null
            && incoming.CpuMultiScore is > 0
            && existing is { CpuSingleScore: > 0 }
            && !existing.InterruptedBySuspend
            && !existing.ThermalAutoStopped
            && !HasRunIntegrityWarning(existing)
            && !HasRunIntegrityWarning(incoming)
            && AreSlotsCompatibleForSplit(existing, incoming, comparePreset: false))
        {
            int? compositeCpu = ComputeCompositeCpuScore(existing.CpuSingleScore, incoming.CpuMultiScore);
            int? combo = incoming.LoadProfile == ThermalLoadProfile.CpuAndGpu
                ? null
                : ComputeOverallPerformanceScore(existing.CpuSingleScore, incoming.CpuMultiScore, incoming.GpuScore);
            return incoming with
            {
                CpuSingleScore = existing.CpuSingleScore,
                CpuScore = compositeCpu,
                ComboScore = combo
            };
        }

        return incoming;
    }

    internal static int? ComputeBaselineComboScore(
        ThermalBaselineRecord? cpuBase,
        ThermalBaselineRecord? gpuBase,
        ThermalBaselineRecord? comboBase)
    {
        if (comboBase?.ComboScore is > 0
            && comboBase.CpuSingleScore is > 0
            && comboBase.CpuMultiScore is > 0
            && comboBase.GpuScore is > 0)
        {
            return comboBase.ComboScore;
        }
        if (cpuBase is { CpuSingleScore: > 0, CpuMultiScore: > 0 } && gpuBase is { GpuScore: > 0 })
            return ComputeOverallPerformanceScore(cpuBase.CpuSingleScore, cpuBase.CpuMultiScore, gpuBase.GpuScore);
        return null;
    }

    internal static int? ComputeOverallPerformanceScore(int? cpuSingleScore, int? cpuMultiScore, int? gpuScore)
    {
        // Strict 3-component Combo formula (50% CPU = 15% SC + 35% MC, 50% GPU): never fabricate a Combo score from 1-2 components.
        if (cpuSingleScore is > 0 && cpuMultiScore is > 0 && gpuScore is > 0)
        {
            return Math.Max(1, (int)Math.Round(
                Math.Pow(cpuSingleScore.Value, 0.15)
                * Math.Pow(cpuMultiScore.Value, 0.35)
                * Math.Pow(gpuScore.Value, 0.50)
                * 1.35));
        }
        return null;
    }

    internal static bool HasRunIntegrityWarning(ThermalLoadTestResult? tr)
        => tr is not null && (tr.SettingsChangedDuringTest || tr.WarmupAnomalyDetected);

    internal static ThermalRuntimeAuditOutcome EvaluateRuntimeAuditSnapshots(
        IReadOnlyList<ThermalRuntimeAuditSnapshot> snapshots,
        bool checkGpuOffsets)
    {
        if (snapshots.Count == 0)
            return new ThermalRuntimeAuditOutcome(false, false, 0, 0);

        bool changed = false;
        bool detectedOc = false;
        bool gpuOffsetsVerified = false;
        int ocCore = 0;
        int ocMem = 0;
        int detectedKnownCap = 0;
        int? externalCapBaseline = null;
        int maxLiveClockMhz = 0;

        var baseline = snapshots[0];
        ThermalRuntimeAuditSnapshot? gpuBaseline = null;
        int? gpuClockCapBaseline = null;

        for (int i = 0; i < snapshots.Count; i++)
        {
            var cur = snapshots[i];

            if (baseline.OnAcPower.HasValue && cur.OnAcPower.HasValue
                && baseline.OnAcPower.Value != cur.OnAcPower.Value)
                changed = true;
            if (baseline.ActivePowerSchemeGuid.HasValue && cur.ActivePowerSchemeGuid.HasValue
                && baseline.ActivePowerSchemeGuid.Value != cur.ActivePowerSchemeGuid.Value)
                changed = true;
            if (baseline.CpuBoostMode.HasValue && cur.CpuBoostMode.HasValue
                && baseline.CpuBoostMode.Value != cur.CpuBoostMode.Value)
                changed = true;
            if (baseline.CpuMaxThrottlePercent.HasValue && cur.CpuMaxThrottlePercent.HasValue
                && baseline.CpuMaxThrottlePercent.Value != cur.CpuMaxThrottlePercent.Value)
                changed = true;
            if (baseline.CpuMaxFreqMhz.HasValue && cur.CpuMaxFreqMhz.HasValue
                && baseline.CpuMaxFreqMhz.Value != cur.CpuMaxFreqMhz.Value)
                changed = true;
            if (baseline.CpuEppPercent.HasValue && cur.CpuEppPercent.HasValue
                && baseline.CpuEppPercent.Value != cur.CpuEppPercent.Value)
                changed = true;
            if (!string.IsNullOrWhiteSpace(baseline.IgpuPowerMode) && !string.IsNullOrWhiteSpace(cur.IgpuPowerMode)
                && !string.Equals(baseline.IgpuPowerMode, cur.IgpuPowerMode, StringComparison.OrdinalIgnoreCase))
                changed = true;
            if (!string.IsNullOrWhiteSpace(baseline.BiosPowerModeKey) && !string.IsNullOrWhiteSpace(cur.BiosPowerModeKey)
                && !string.Equals(baseline.BiosPowerModeKey, cur.BiosPowerModeKey, StringComparison.OrdinalIgnoreCase))
                changed = true;

            if (checkGpuOffsets)
            {
                if (cur.LiveGpuClockMhz is > 0)
                    maxLiveClockMhz = Math.Max(maxLiveClockMhz, cur.LiveGpuClockMhz.Value);

                // Deterministic MagicTray clock cap (0 or explicit MHz; live clock exceeding cap already yields 0).
                if (cur.GpuClockLimitMhz.HasValue)
                {
                    if (cur.GpuClockLimitMhz.Value > 0 && detectedKnownCap == 0)
                        detectedKnownCap = cur.GpuClockLimitMhz.Value;
                    if (!gpuClockCapBaseline.HasValue)
                        gpuClockCapBaseline = cur.GpuClockLimitMhz.Value;
                    else
                    {
                        bool baseHas = gpuClockCapBaseline.Value > 0;
                        bool curHas = cur.GpuClockLimitMhz.Value > 0;
                        if (baseHas != curHas || (baseHas && Math.Abs(gpuClockCapBaseline.Value - cur.GpuClockLimitMhz.Value) > 45))
                            changed = true;
                    }
                }

                // Dynamic external NVML ApplicationsClocksSetting hint:
                // null on a tick merely means GPU was TGP/thermal-bound below the cap (NOT cap removal),
                // so never flag null <-> cap. Flag if two observed caps differ (>45 MHz) or live clock exceeds the cap (>60 MHz).
                if (cur.ExternalGpuClockLimitMhz is > 0)
                {
                    if (!externalCapBaseline.HasValue)
                        externalCapBaseline = cur.ExternalGpuClockLimitMhz.Value;
                    else if (Math.Abs(externalCapBaseline.Value - cur.ExternalGpuClockLimitMhz.Value) > 45)
                        changed = true;
                }
            }

            if (checkGpuOffsets && cur.GpuOffsetsAvailable)
            {
                gpuOffsetsVerified = true;
                if (cur.GpuCoreOffsetMhz != 0 || cur.GpuMemOffsetMhz != 0)
                {
                    detectedOc = true;
                    if (Math.Abs(cur.GpuCoreOffsetMhz) >= Math.Abs(ocCore))
                        ocCore = cur.GpuCoreOffsetMhz;
                    if (Math.Abs(cur.GpuMemOffsetMhz) >= Math.Abs(ocMem))
                        ocMem = cur.GpuMemOffsetMhz;
                }

                if (gpuBaseline is null)
                {
                    gpuBaseline = cur;
                }
                else if (gpuBaseline.Value.GpuCoreOffsetMhz != cur.GpuCoreOffsetMhz
                         || gpuBaseline.Value.GpuMemOffsetMhz != cur.GpuMemOffsetMhz)
                {
                    changed = true;
                }
            }
        }

        int detectedClockCap = externalCapBaseline ?? detectedKnownCap;
        if (checkGpuOffsets && detectedClockCap > 0 && maxLiveClockMhz > detectedClockCap + 60)
            changed = true;

        return new ThermalRuntimeAuditOutcome(changed, detectedOc, ocCore, ocMem, gpuOffsetsVerified, detectedClockCap);
    }

    internal static bool DetectWarmupThroughputAnomaly(
        IReadOnlyList<ThermalSamplePoint> samples,
        ThermalLoadProfile profile)
    {
        static double ComputeMedian(List<double> values)
        {
            values.Sort();
            int mid = values.Count / 2;
            return values.Count % 2 == 1
                ? values[mid]
                : (values[mid - 1] + values[mid]) * 0.5;
        }

        static bool HasJumpOver25Percent(List<double> warmVals, List<double> measVals)
        {
            if (warmVals.Count < 3 || measVals.Count < 3)
                return false;
            int warmTail = Math.Max(1, (int)Math.Ceiling(warmVals.Count / 3.0));
            int measHead = Math.Max(1, (int)Math.Ceiling(measVals.Count / 3.0));
            double warmMedian = ComputeMedian(warmVals.TakeLast(warmTail).ToList());
            double measMedian = ComputeMedian(measVals.Take(measHead).ToList());
            return warmMedian > 0.01 && measMedian > warmMedian * 1.25;
        }

        bool checkCpu = profile != ThermalLoadProfile.GpuD3d11;
        bool checkGpu = profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;

        if (checkCpu)
        {
            var warmCpu = samples.Where(s => s.IsWarmup && !s.IsCoolDown && s.InstantMopsPerSec > 0.01)
                .Select(s => s.InstantMopsPerSec).ToList();
            var measCpu = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && !s.IsSingleCore && s.InstantMopsPerSec > 0.01)
                .Select(s => s.InstantMopsPerSec).ToList();
            if (HasJumpOver25Percent(warmCpu, measCpu))
                return true;
        }

        if (checkGpu)
        {
            var warmWu = samples.Where(s => s.IsWarmup && !s.IsCoolDown && s.GpuWorkUnitsPerSec > 0.1)
                .Select(s => s.GpuWorkUnitsPerSec).ToList();
            var measWu = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.GpuWorkUnitsPerSec > 0.1)
                .Select(s => s.GpuWorkUnitsPerSec).ToList();
            if (warmWu.Count >= 3 && measWu.Count >= 3)
            {
                if (HasJumpOver25Percent(warmWu, measWu))
                    return true;
            }
            else
            {
                var warmFps = samples.Where(s => s.IsWarmup && !s.IsCoolDown && s.GpuFps > 0.1)
                    .Select(s => s.GpuFps).ToList();
                var measFps = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.GpuFps > 0.1)
                    .Select(s => s.GpuFps).ToList();
                if (HasJumpOver25Percent(warmFps, measFps))
                    return true;
            }
        }

        return false;
    }

    private static ThermalRuntimeAuditSnapshot CaptureRuntimeAuditSnapshot(bool onAc, bool probeNvidiaOffsets)
    {
        var cpu = GpuController.ReadCpuPowerAuditState(onAc);
        string biosMode = CaptureCurrentPowerModeKey();
        bool gpuAvail = false;
        int coreMhz = 0;
        int memMhz = 0;
        GpuOverclockController.LiveGpuClockLimitObservation? clockObs = null;
        if (probeNvidiaOffsets)
        {
            gpuAvail = GpuOverclockController.TryReadLiveOffsetsIfActive(out coreMhz, out memMhz);
            clockObs = GpuOverclockController.ReadLiveClockLimitStateIfActive();
        }

        return new ThermalRuntimeAuditSnapshot(
            cpu.ActiveSchemeGuid,
            cpu.BoostMode,
            cpu.MaxThrottlePercent,
            cpu.MaxFreqMhz,
            biosMode,
            gpuAvail,
            coreMhz,
            memMhz,
            cpu.PerfEppPercent,
            FormatIgpuPowerMode(cpu.IgpuPowerMode),
            OnAcPower: onAc,
            GpuClockLimitMhz: clockObs?.MagicTrayClockLimitMhz,
            ExternalGpuClockLimitMhz: clockObs?.ObservedExternalCapMhz,
            LiveGpuClockMhz: clockObs?.LiveGraphicsClockMhz);
    }

    internal static IReadOnlyList<string> DetectPreRunTuningItems(
        ThermalRuntimeAuditSnapshot snap,
        int savedGpuCoreOffsetMhz,
        int savedGpuMemOffsetMhz,
        int savedGpuClockLimitMhz,
        bool includeGpu)
    {
        var items = new List<string>(6);
        if (snap.CpuBoostMode == 0)
            items.Add(L.T("CPU Turbo Boost отключён", "CPU Turbo Boost disabled", "CPU 睿频已关闭"));
        if (snap.CpuMaxFreqMhz is > 0)
            items.Add(L.T(
                $"Ограничение частоты CPU: {snap.CpuMaxFreqMhz.Value} МГц",
                $"CPU max frequency cap: {snap.CpuMaxFreqMhz.Value} MHz",
                $"CPU 最大频率限制：{snap.CpuMaxFreqMhz.Value} MHz"));
        if (snap.CpuMaxThrottlePercent is > 0 and < 100)
            items.Add(L.T(
                $"Ограничение мощности CPU: {snap.CpuMaxThrottlePercent.Value}%",
                $"CPU max processor state: {snap.CpuMaxThrottlePercent.Value}%",
                $"CPU 最大处理器状态：{snap.CpuMaxThrottlePercent.Value}%"));
        if (snap.CpuEppPercent is >= 65)
            items.Add(L.T(
                $"Энергосберегающий профиль CPU (EPP {snap.CpuEppPercent.Value}%)",
                $"Power-saving CPU preference (EPP {snap.CpuEppPercent.Value}%)",
                $"CPU 节能偏好（EPP {snap.CpuEppPercent.Value}%）"));

        if (includeGpu)
        {
            // When live NVAPI offsets were verified, trust live truth (including 0/0 after external Afterburner reset).
            int effCore = snap.GpuOffsetsAvailable ? snap.GpuCoreOffsetMhz : savedGpuCoreOffsetMhz;
            int effMem = snap.GpuOffsetsAvailable ? snap.GpuMemOffsetMhz : savedGpuMemOffsetMhz;
            if (effCore != 0 || effMem != 0)
            {
                string srcTag = snap.GpuOffsetsAvailable
                    && (snap.GpuCoreOffsetMhz != savedGpuCoreOffsetMhz || snap.GpuMemOffsetMhz != savedGpuMemOffsetMhz)
                    ? L.T(" (сторонний тюнинг / Afterburner)", " (external tuning / Afterburner)", "（第三方调校 / Afterburner）")
                    : "";
                items.Add(L.T(
                    $"Смещение частот GPU: ядро {effCore:+0;-0;0} / память {effMem:+0;-0;0} МГц{srcTag}",
                    $"GPU clock offset: core {effCore:+0;-0;0} / mem {effMem:+0;-0;0} MHz{srcTag}",
                    $"GPU 频率偏移：核心 {effCore:+0;-0;0} / 显存 {effMem:+0;-0;0} MHz{srcTag}"));
            }
            int effLimit = snap.ExternalGpuClockLimitMhz is > 0
                ? snap.ExternalGpuClockLimitMhz.Value
                : (snap.GpuClockLimitMhz.HasValue ? snap.GpuClockLimitMhz.Value : savedGpuClockLimitMhz);
            if (effLimit > 0)
                items.Add(L.T(
                    $"Ограничение частоты GPU: {effLimit} МГц",
                    $"GPU clock limit: {effLimit} MHz",
                    $"GPU 频率上限：{effLimit} MHz"));
        }

        return items;
    }

    internal static IReadOnlyList<string> CapturePreRunTuningWarnings(bool includeDiscreteGpu)
    {
        try
        {
            bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var snap = CaptureRuntimeAuditSnapshot(onAc, probeNvidiaOffsets: includeDiscreteGpu);
            int savedCore = includeDiscreteGpu ? GpuOverclockController.LastKnownCoreMhz : 0;
            int savedMem = includeDiscreteGpu ? GpuOverclockController.LastKnownMemMhz : 0;
            int savedLimit = includeDiscreteGpu ? GpuOverclockController.LastKnownClockLimitMhz : 0;
            return DetectPreRunTuningItems(snap, savedCore, savedMem, savedLimit, includeDiscreteGpu);
        }
        catch
        {
            return [];
        }
    }

    internal static bool AreSlotsCompatibleForSplit(ThermalLoadTestResult a, ThermalLoadTestResult b, bool comparePreset = true)
    {
        if (a.OnAcPower != b.OnAcPower)
            return false;
        string aMode = NormalizePowerModeKey(a.PowerModeLabel);
        string bMode = NormalizePowerModeKey(b.PowerModeLabel);
        if (!string.Equals(aMode, bMode, StringComparison.OrdinalIgnoreCase))
            return false;
        if (comparePreset)
        {
            string aPreset = ResolveLeaderboardPresetName(a) ?? "Standard";
            string bPreset = ResolveLeaderboardPresetName(b) ?? "Standard";
            if (!string.Equals(aPreset, bPreset, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (!string.IsNullOrWhiteSpace(a.PowerPlanName) && !string.IsNullOrWhiteSpace(b.PowerPlanName))
        {
            string? aPlan = NormalizeCanonicalPowerPlanName(a.PowerPlanName);
            string? bPlan = NormalizeCanonicalPowerPlanName(b.PowerPlanName);
            if (!string.Equals(aPlan, bPlan, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (a.CpuTurboBoostMode.HasValue && b.CpuTurboBoostMode.HasValue && a.CpuTurboBoostMode.Value != b.CpuTurboBoostMode.Value)
            return false;
        if (a.CpuMaxFreqMhz.HasValue && b.CpuMaxFreqMhz.HasValue && a.CpuMaxFreqMhz.Value != b.CpuMaxFreqMhz.Value)
            return false;
        if (a.CpuMaxThrottlePercent.HasValue && b.CpuMaxThrottlePercent.HasValue && a.CpuMaxThrottlePercent.Value != b.CpuMaxThrottlePercent.Value)
            return false;
        if (a.CpuEppPercent.HasValue && b.CpuEppPercent.HasValue && a.CpuEppPercent.Value != b.CpuEppPercent.Value)
            return false;
        if (!string.IsNullOrWhiteSpace(a.IgpuPowerMode) && !string.IsNullOrWhiteSpace(b.IgpuPowerMode)
            && !string.Equals(a.IgpuPowerMode.Trim(), b.IgpuPowerMode.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        bool bothUseGpu = a.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu
            && b.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        if (bothUseGpu)
        {
            if (a.GpuTargetIsDiscrete.HasValue && b.GpuTargetIsDiscrete.HasValue
                && a.GpuTargetIsDiscrete.Value != b.GpuTargetIsDiscrete.Value)
                return false;
            bool aHasCap = a.GpuClockLimitMhz > 0;
            bool bHasCap = b.GpuClockLimitMhz > 0;
            if (aHasCap != bHasCap || (aHasCap && Math.Abs(a.GpuClockLimitMhz - b.GpuClockLimitMhz) > 45))
                return false;
            if (a.GpuOcEnabled != b.GpuOcEnabled
                || a.GpuCoreOffsetMhz != b.GpuCoreOffsetMhz
                || a.GpuMemOffsetMhz != b.GpuMemOffsetMhz)
                return false;
        }

        return true;
    }

    internal static string[] CollectCoolingFlags(params ThermalLoadTestResult?[] runs)
    {
        var flags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var r in runs)
        {
            if (r is null) continue;
            if (r.ThermalAutoStopped) flags.Add("thermal_autostop");
            if (r.GpuDeviceRemovedTdr) flags.Add("gpu_tdr");
            if (r.FansNotSpinningUnderLoad) flags.Add("fans_stopped");
            if (r.FanAsymmetryDetected) flags.Add("fan_asymmetry");
            if (r.BatteryDrainedOnAc) flags.Add("ac_drain");
            if (r.VramErrorCount > 0) flags.Add("vram_errors");
        }
        return [.. flags];
    }

    internal static string[] NormalizeCoolingFlags(IEnumerable<string>? raw)
    {
        if (raw is null) return [];
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "thermal_autostop", "gpu_tdr", "fans_stopped", "fan_asymmetry", "ac_drain", "vram_errors"
        };
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string item in raw)
        {
            if (!string.IsNullOrWhiteSpace(item) && allowed.Contains(item.Trim()))
                set.Add(item.Trim());
        }
        return [.. set];
    }

    internal static string FormatCoolingScopeLabel(string? scope) => scope switch
    {
        "split" => "CPU → GPU",
        "combined" => "CPU + GPU",
        "cpu" => L.T("только CPU", "CPU only", "仅 CPU"),
        "gpu" => L.T("только GPU", "GPU only", "仅 GPU"),
        _ => ""
    };

    internal static string FormatCoolingScopeTooltip(string? scope) => scope switch
    {
        "split" => L.T("CPU и GPU проверялись по очереди на полной мощности.", "CPU and GPU tested sequentially at full power.", "CPU 与 GPU 依次满载分别测试。"),
        "combined" => L.T("Совместная нагрузка CPU и GPU одновременно (общий нагрев и БП).", "Simultaneous CPU + GPU load (shared thermal loop and charger).", "CPU 与 GPU 同步双烤（共同散热与整机供电）。"),
        "cpu" => L.T("Проверен только процессор — в общий рейтинг охлаждения не идёт.", "CPU tested only — excluded from combined cooling rankings.", "仅测试了处理器 — 不计入综合散热排行。"),
        "gpu" => L.T("Проверена только видеокарта — в общий рейтинг охлаждения не идёт.", "GPU tested only — excluded from combined cooling rankings.", "仅测试了显卡 — 不计入综合散热排行。"),
        _ => L.T("Тест одного ядра не проверяет систему охлаждения.", "Single-core test does not evaluate cooling.", "单核测试不评估散热能力。")
    };

    internal static string FormatCoolingSummaryForReport(CoolingSummaryInfo info)
    {
        string unitW = L.T("Вт", "W", "W");
        if (info.Scope == "split" && info.SplitScore.HasValue)
        {
            string main = $"{info.SplitScore.Value}/100 (CPU → GPU)";
            return info.SustainedCombinedWatts is >= 1.0
                ? $"{main} · ⚡ {info.SustainedCombinedWatts.Value:0} {unitW} (CPU + GPU)"
                : main;
        }
        if (info.Scope == "combined" && info.CombinedScore.HasValue)
        {
            string main = $"{info.CombinedScore.Value}/100 (CPU + GPU)";
            return info.SustainedCombinedWatts is >= 1.0
                ? $"{main} · ⚡ {info.SustainedCombinedWatts.Value:0} {unitW}"
                : main;
        }
        if (info.Scope is "cpu" or "gpu" && info.SplitScore.HasValue)
            return $"{info.SplitScore.Value}/100 ({FormatCoolingScopeLabel(info.Scope)})";
        return "";
    }

    /// <summary>
    /// Единая сводка охлаждения по состоянию Мастера проверки (используется на карточке Шага 4,
    /// в сводке Шага 5, в HTML/TXT/PNG отчётах и при отправке в онлайн-таблицу):
    /// - никогда не подменяет раздельный балл CPU → GPU совместным баллом CPU + GPU;
    /// - проверяет совместимость слотов CPU и GPU перед склейкой в "split";
    /// - учитывает Stage 4 CPU + GPU (отвод тепла ⚡ Вт) только при завершённом полном замере;
    /// - одиночный Single-Core возвращает пустую сводку (не является тестом СО).
    /// </summary>
    internal static CoolingSummaryInfo ResolveEffectiveCoolingSummary(LaptopCheckupState state)
    {
        var rawCpuSlot = state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu);
        var rawGpuSlot = state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu);
        var rawComboSlot = state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu);

        static bool HasCooling(ThermalLoadTestResult? r)
            => r is not null
               && !r.InterruptedBySuspend
               && !r.GpuFallbackUnavailable
               && r.LoadProfile != ThermalLoadProfile.SingleCore
               && r.CoolingScore.HasValue;

        var cpuSlot = HasCooling(rawCpuSlot) ? rawCpuSlot : null;
        var gpuSlot = HasCooling(rawGpuSlot) ? rawGpuSlot : null;
        var comboSlot = HasCooling(rawComboSlot) ? rawComboSlot : null;
        var fallback = HasCooling(state.ThermalResult) ? state.ThermalResult : null;

        cpuSlot ??= fallback is { LoadProfile: ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light } ? fallback : null;
        gpuSlot ??= fallback is { LoadProfile: ThermalLoadProfile.GpuD3d11 } ? fallback : null;
        comboSlot ??= fallback is { LoadProfile: ThermalLoadProfile.CpuAndGpu } ? fallback : null;

        if (cpuSlot is not null && gpuSlot is not null && AreSlotsCompatibleForSplit(cpuSlot, gpuSlot))
        {
            int? split = CombineCoolingScores(cpuSlot.CoolingScore, gpuSlot.CoolingScore);
            bool comboComplete = comboSlot is not null
                && comboSlot.CompletedFullDuration
                && !IsCriticalThermalFailure(comboSlot)
                && AreSlotsCompatibleForSplit(cpuSlot, comboSlot)
                && AreSlotsCompatibleForSplit(gpuSlot, comboSlot);
            int? combined = comboComplete ? comboSlot!.CoolingScore : null;
            double? sustainedW = comboComplete
                ? ComputeSustainedCombinedWatts(comboSlot, fallbackIsDiscreteGpu: gpuSlot.GpuTargetIsDiscrete)
                : null;
            return new CoolingSummaryInfo(split, combined, "split", IsPartialSingleChip: false, SustainedCombinedWatts: sustainedW);
        }

        // Incompatible CPU & GPU slots (e.g. AC vs Battery or Smart vs Performance): fall back to latest run.
        var latest = fallback ?? comboSlot ?? gpuSlot ?? cpuSlot;
        if (latest is null)
            return new CoolingSummaryInfo(null, null, null, IsPartialSingleChip: false);

        return latest.LoadProfile switch
        {
            ThermalLoadProfile.CpuAndGpu => new CoolingSummaryInfo(
                null,
                latest.CoolingScore,
                "combined",
                IsPartialSingleChip: false,
                SustainedCombinedWatts: ComputeSustainedCombinedWatts(latest)),
            ThermalLoadProfile.GpuD3d11 => new CoolingSummaryInfo(latest.CoolingScore, null, "gpu", IsPartialSingleChip: true),
            ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => new CoolingSummaryInfo(latest.CoolingScore, null, "cpu", IsPartialSingleChip: true),
            _ => new CoolingSummaryInfo(null, null, null, IsPartialSingleChip: false)
        };
    }

    /// <summary>
    /// Основной честный балл охлаждения по состоянию Мастера проверки (CPU → GPU приоритетнее,
    /// без подмены на CPU + GPU).
    /// </summary>
    internal static int? ResolveEffectiveCoolingScore(LaptopCheckupState state)
        => ResolveEffectiveCoolingSummary(state).PrimaryScore;

    internal static bool IsCriticalThermalFailure(ThermalLoadTestResult? tr)
        => tr is not null
           && (tr.InterruptedBySuspend
               || tr.GpuDeviceRemovedTdr
               || tr.ThermalAutoStopped
               || tr.Verdict is CoolingVerdict.InterruptedBySuspend
                   or CoolingVerdict.GpuTdrDetected
                   or CoolingVerdict.OverheatAutoStop);

    internal static bool CanRecordBenchmarkHistory(ThermalLoadTestResult? tr)
        => tr is not null
           && tr.CompletedFullDuration
           && !IsCriticalThermalFailure(tr)
           && !HasRunIntegrityWarning(tr)
           && !tr.GpuFallbackUnavailable
           && (tr.PeakCpuTempC.HasValue || tr.PeakGpuTempC.HasValue || tr.CpuSingleScore is > 0);

    internal static bool CanSaveThermalBaseline(ThermalLoadTestResult? tr)
        => CanRecordBenchmarkHistory(tr)
           && tr!.LoadProfile != ThermalLoadProfile.SingleCore
           && tr.VramErrorCount == 0
           && (tr.PeakCpuTempC.HasValue || tr.PeakGpuTempC.HasValue);

    internal static bool TrySaveThermalBaselineFromResult(
        ThermalBaselineSlot slot,
        ThermalLoadTestResult? tr,
        string modelHint,
        string? pathOverride = null,
        string? sourceHistoryId = null)
    {
        if (!CanSaveThermalBaseline(tr))
            return false;
        try
        {
            var rec = CreateBaselineRecordFromResult(tr!, modelHint);
            if (!string.IsNullOrWhiteSpace(sourceHistoryId))
                rec = rec with { SourceHistoryId = sourceHistoryId };
            SaveThermalBaselineSlot(slot, rec, pathOverride);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Thermal baseline save failed", ex);
            return false;
        }
    }

    internal static ThermalLoadTestResult CreateSuspendedTestResult(ThermalLoadProfile profile, int targetLoadSec)
        => new(
            DurationSeconds: Math.Max(0, targetLoadSec),
            IdleCpuTempC: null,
            PeakCpuTempC: null,
            EndCpuTempC: null,
            RamPeakTempC: null,
            Fan1MaxRpm: null,
            Fan2MaxRpm: null,
            ScoreMopsPerSec: 0.0,
            OnAcPower: SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
            BatteryDrainedOnAc: false,
            BatteryDeltaPercent: null,
            CompletedFullDuration: false,
            LoadProfile: profile,
            Verdict: CoolingVerdict.InterruptedBySuspend,
            CoolingScore: null,
            BenchVersion: CurrentBenchVersion,
            InterruptedBySuspend: true);

    /// <summary>
    /// Computes clean benchmark scores strictly from standalone CPU (1C/MC) and standalone GPU (2560×1440) runs.
    /// The combined CPU+GPU thermal-soak stage never affects performance scores.
    /// </summary>
    internal static PerformanceBenchmarkSummary ComputeCleanPerformanceSummary(LaptopCheckupState state)
    {
        ThermalLoadTestResult? cpuRun = state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Cpu, out var cSlot)
            ? cSlot
            : (state.ThermalResult is { LoadProfile: ThermalLoadProfile.SingleCore or ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light } fCpu ? fCpu : null);
        if (IsCriticalThermalFailure(cpuRun))
            cpuRun = null;

        ThermalLoadTestResult? gpuRun = state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Gpu, out var gSlot)
            ? gSlot
            : (state.ThermalResult is { LoadProfile: ThermalLoadProfile.GpuD3d11 } fGpu ? fGpu : null);
        if (IsCriticalThermalFailure(gpuRun))
            gpuRun = null;

        int? cpuSingle = cpuRun?.CpuSingleScore;
        int? cpuMulti = cpuRun?.CpuMultiScore;
        int? cpuScore = (cpuSingle is > 0 || cpuMulti is > 0)
            ? ComputeCompositeCpuScore(cpuSingle, cpuMulti)
            : cpuRun?.CpuScore;
        int? gpuScore = gpuRun?.GpuScore;
        int? overall = ComputeOverallPerformanceScore(cpuSingle, cpuMulti, gpuScore);

        return new PerformanceBenchmarkSummary(cpuSingle, cpuMulti, cpuScore, gpuScore, overall);
    }

    internal static int ComputeSingleCorePhaseSeconds(ThermalLoadProfile profile, int loadDurationSeconds)
    {
        if (profile is not (ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light))
            return 0;
        if (loadDurationSeconds >= 30)
            return 12;
        if (loadDurationSeconds >= 15)
            return 5;
        return 0;
    }

    /// <summary>
    /// High-IPC deterministic Intel/AMD-fair CPU benchmark batch: 4 independent 128-bit Vector4 FMA lanes
    /// (no AVX-512 widening) + 2 independent 64-bit integer mixers + L1 table reads/writes (anti-DCE).
    /// Saturates superscalar execution pipelines so laptops reach full sustained TDP and fan ramp.
    /// </summary>
    internal static ulong ExecuteDeterministicCpuBatch(
        int steps,
        ulong seed,
        Span<float> vecTable,
        Span<ulong> intTable)
    {
        if (steps <= 0 || vecTable.Length < 4 || intTable.Length < 1)
            return seed;

        int vQuads = vecTable.Length / 4;
        bool vPow2 = vQuads >= 4 && BitOperations.IsPow2(vQuads);
        int vQuadMask = vQuads - 1;
        int iLen = intTable.Length;
        bool iPow2 = BitOperations.IsPow2(iLen);
        int iMask = iLen - 1;

        ulong h0 = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        ulong h1 = BitOperations.RotateLeft(h0 ^ 0xD1B54A32D192ED03UL, 23) + 0xBF58476D1CE4E5B9UL;

        float seedBias = (h0 & 0x3FUL) * 0.0078125f;
        var v0 = new Vector4(1.015625f + seedBias, 0.984375f, 1.140625f, 0.890625f);
        var v1 = new Vector4(0.953125f, 1.078125f + seedBias, 0.921875f, 1.109375f);
        var v2 = new Vector4(1.046875f, 0.9375f, 1.0625f + seedBias, 0.96875f);
        var v3 = new Vector4(0.90625f, 1.125f, 0.984375f, 1.03125f + seedBias);

        var k0 = new Vector4(0.9921875f, 1.0078125f, 0.99609375f, 1.00390625f);
        var k1 = new Vector4(1.005859375f, 0.994140625f, 1.001953125f, 0.998046875f);
        var k2 = new Vector4(0.9951171875f, 1.0048828125f, 0.9970703125f, 1.0029296875f);
        var k3 = new Vector4(1.00390625f, 0.99609375f, 1.0068359375f, 0.9931640625f);
        var c0 = new Vector4(0.0625f, 0.03125f, 0.046875f, 0.015625f);
        var c1 = new Vector4(0.03125f, 0.0625f, 0.015625f, 0.046875f);
        var vLo = new Vector4(0.25f);
        var vHi = new Vector4(4.0f);
        var vScale = new Vector4(0.5f);

        for (int s = 0; s < steps; s++)
        {
            int q0 = vPow2 ? ((int)h0 & vQuadMask) : (int)(h0 % (uint)vQuads);
            int q1 = vPow2 ? ((int)h1 & vQuadMask) : (int)(h1 % (uint)vQuads);
            int q2 = vPow2 ? ((q0 + 1) & vQuadMask) : ((q0 + 1) % vQuads);
            int q3 = vPow2 ? ((q1 + 1) & vQuadMask) : ((q1 + 1) % vQuads);

            int b0 = q0 * 4;
            int b1 = q1 * 4;
            int b2 = q2 * 4;
            int b3 = q3 * 4;

            var m0 = new Vector4(vecTable[b0], vecTable[b0 + 1], vecTable[b0 + 2], vecTable[b0 + 3]);
            var m1 = new Vector4(vecTable[b1], vecTable[b1 + 1], vecTable[b1 + 2], vecTable[b1 + 3]);
            var m2 = new Vector4(vecTable[b2], vecTable[b2 + 1], vecTable[b2 + 2], vecTable[b2 + 3]);
            var m3 = new Vector4(vecTable[b3], vecTable[b3 + 1], vecTable[b3 + 2], vecTable[b3 + 3]);

            // 4 independent Vector4 FMA chains x 4 fused rounds keep all SIMD ALU/FMA ports saturated.
            v0 = v0 * k0 + m0 * c0;
            v1 = v1 * k1 + m1 * c1;
            v2 = v2 * k2 + m2 * c0;
            v3 = v3 * k3 + m3 * c1;

            v0 = v0 * k1 + v2 * c1;
            v1 = v1 * k2 + v3 * c0;
            v2 = v2 * k3 + v0 * c0;
            v3 = v3 * k0 + v1 * c1;

            v0 = v0 * k2 + m1 * c1;
            v1 = v1 * k3 + m2 * c0;
            v2 = v2 * k0 + m3 * c1;
            v3 = v3 * k1 + m0 * c0;

            v0 = v0 * k3 + v1 * c0;
            v1 = v1 * k0 + v2 * c1;
            v2 = v2 * k1 + v3 * c0;
            v3 = v3 * k2 + v0 * c1;

            // Two independent 64-bit integer mixing lanes run in parallel on scalar ALU ports.
            int ii0 = iPow2 ? ((int)(h0 >> 7) & iMask) : (int)((h0 >> 7) % (ulong)iLen);
            int ii1 = iPow2 ? ((int)(h1 >> 9) & iMask) : (int)((h1 >> 9) % (ulong)iLen);
            ulong t0 = intTable[ii0];
            ulong t1 = intTable[ii1];
            h0 = BitOperations.RotateLeft((h0 ^ t0) * 0xBF58476D1CE4E5B9UL + 0x9E3779B97F4A7C15UL, 27) ^ (h0 >> 31);
            h1 = BitOperations.RotateLeft((h1 ^ t1) * 0x94D049BB133111EBUL + 0xD1B54A32D192ED03UL, 31) ^ (h1 >> 29);
            intTable[ii0] = h0 ^ h1;

            // Amortized branchless sqrt + bounding every 4th step prevents overflow/denormals without stalling FMA.
            if ((s & 3) == 3)
            {
                v0 = Vector4.SquareRoot(Vector4.Clamp(Vector4.Abs(v0), vLo, vHi) + c0) + vScale;
                v1 = Vector4.SquareRoot(Vector4.Clamp(Vector4.Abs(v1), vLo, vHi) + c1) + vScale;
                v2 = Vector4.SquareRoot(Vector4.Clamp(Vector4.Abs(v2), vLo, vHi) + c0) + vScale;
                v3 = Vector4.SquareRoot(Vector4.Clamp(Vector4.Abs(v3), vLo, vHi) + c1) + vScale;

                vecTable[b0] = v0.X;
                vecTable[b0 + 1] = v0.Y;
                vecTable[b0 + 2] = v0.Z;
                vecTable[b0 + 3] = v0.W;

                vecTable[b1] = v1.X;
                vecTable[b1 + 1] = v1.Y;
                vecTable[b1 + 2] = v1.Z;
                vecTable[b1 + 3] = v1.W;
            }
        }

        Vector4 mix = (v0 + v2) * k0 + (v1 + v3) * k1;
        ulong fold = (ulong)(uint)BitConverter.SingleToInt32Bits(mix.X)
                   ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(mix.Y) << 16)
                   ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(mix.Z) << 32)
                   ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(mix.W) << 48);
        ulong result = h0 ^ BitOperations.RotateLeft(h1, 17) ^ fold;
        return result == 0 ? 1UL : result;
    }

    internal static double? ComputeTgpPercent(double? actualWatts, double? powerLimitWatts)
        => actualWatts is > 0.1 && powerLimitWatts is >= 5.0
            ? Math.Round(actualWatts.Value / powerLimitWatts.Value * 100.0, 1)
            : null;

    internal static int? ComputeGpuScore(double? workUnitsPerSec, double? avgFps)
    {
        // v7 scale (÷25 vs v6): aligns dGPU (~14,000 for RTX 4060) and iGPU (~6,000 for Intel Arc)
        // with CPU Multi-Core (~9,400) while preserving 100% identical rankings and relative percentages.
        if (workUnitsPerSec is > 0.1)
            return Math.Max(1, (int)Math.Round(workUnitsPerSec.Value / 250.0));
        if (avgFps is > 0.1)
            return Math.Max(1, (int)Math.Round(avgFps.Value * 10.0));
        return null;
    }

    internal static async Task<(int? CpuTempC, int? GpuTempC)> CapturePreLoadIdleTempsAsync(
        GpuStressTarget? preferredGpuTarget = null,
        CancellationToken ct = default)
    {
        try
        {
            await TryRefreshEcSensorsForCheckupAsync(ct).ConfigureAwait(false);
            var (pt, _) = await Task.Run(() => TryReadLiveThermalSampleNoDgpuWake(
                0, false, 0,
                capturePassiveGpuTemp: true,
                gpuTargetForIdle: preferredGpuTarget)).ConfigureAwait(false);
            return (pt.CpuTempC, pt.GpuTempC);
        }
        catch
        {
            return (null, null);
        }
    }

    internal static async Task<ThermalLoadTestResult> RunCoolingStressTestAsync(
        ThermalLoadProfile profile,
        int loadDurationSeconds,
        int coolDownSeconds,
        CancellationToken token,
        Action<ThermalSamplePoint, int, bool>? onSample,
        GpuStressTarget gpuTarget = GpuStressTarget.Integrated,
        int warmupSeconds = 0,
        Action<ThermalSamplePoint, int, ThermalTestPhase>? onPhaseSample = null,
        bool gpuOcEnabled = false,
        int gpuCoreOffsetMhz = 0,
        int gpuMemOffsetMhz = 0,
        string? systemProfileName = null,
        ThermalSuspendInterruptGuard? externalSuspendGuard = null,
        bool overheatAutoStopEnabled = DefaultOverheatAutoStopEnabled,
        bool includeSingleCorePhase = true,
        int? sessionIdleCpuTempC = null,
        int? sessionIdleGpuTempC = null)
    {
        using var benchmarkGuard = BenchmarkGuard.Acquire();
        warmupSeconds = Math.Clamp(warmupSeconds, 0, 180);
        loadDurationSeconds = Math.Clamp(loadDurationSeconds, 5, 600);
        coolDownSeconds = Math.Clamp(coolDownSeconds, 0, 60);

        ThermalSuspendInterruptGuard? ownedSuspendGuard = externalSuspendGuard is null
            ? new ThermalSuspendInterruptGuard(token, hookSystemEvents: true)
            : null;
        var activeGuard = externalSuspendGuard ?? ownedSuspendGuard!;
        var effectiveToken = activeGuard.Token;

        bool runCpu = profile != ThermalLoadProfile.GpuD3d11;
        bool runGpu = profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        double? cpuBaseClockGhz = runCpu ? DiagnosticsService.ReadCpuBaseFrequencyGhz() : null;
        double? gpuPowerLimitWatts = null;
        double gpuWorkUnitsPerSec = 0.0;

        DiagnosticsService.WarmCpuLoadBaseline();
        // Refresh EC / WMI sensors BEFORE starting load threads so t = 0 reflects true idle temps
        // and both ActiveBiosPowerModeCode and PowerModeLabel reflect the mode at run start (never post-cooldown).
        // CRITICAL: keep .ConfigureAwait(true) so WinForms SynchronizationContext stays intact for onPhaseSample UI callbacks!
        await TryRefreshEcSensorsForCheckupAsync(effectiveToken).ConfigureAwait(true);
        int? startBiosPowerModeRawCode = HardwareSettings.ActiveBiosPowerModeCode;
        string startPowerModeKey = CaptureCurrentPowerModeKey();

        var (initialPt, initialBatTemp) = await Task.Run(() => TryReadLiveThermalSampleNoDgpuWake(
            0, false, 0,
            capturePassiveGpuTemp: runGpu,
            gpuTargetForIdle: runGpu ? gpuTarget : null)).ConfigureAwait(true);
        initialPt = initialPt with { IsWarmup = warmupSeconds > 0 };
        var samples = new List<ThermalSamplePoint>(warmupSeconds + loadDurationSeconds + coolDownSeconds + 2) { initialPt };

        bool onAcStart = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        int batStart = (int)Math.Round(Math.Clamp(SystemInformation.PowerStatus.BatteryLifePercent, 0f, 1f) * 100f);
        int? batStartMwh = onAcStart ? null : DiagnosticsService.ReadBatteryRemainingMwh();
        string? runDisplayOutput = GpuController.QueryActiveDisplayOutputSummary();
        // Capture t = 0 baseline audit snapshot BEFORE starting load threads (probeNvidiaOffsets: false -> never wakes D3cold)
        // so switching BIOS mode (Fn+P), AC, Turbo Boost, or power plan during the first second is always caught.
        var initialAuditSnap = await Task.Run(() =>
            CaptureRuntimeAuditSnapshot(onAcStart, probeNvidiaOffsets: false) with { BiosPowerModeKey = startPowerModeKey }).ConfigureAwait(true);

        using var workersCts = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
        var workerToken = workersCts.Token;
        long windowOps = 0;
        int singleCoreOnly = 0;

        Task[] workerTasks = [];
        if (runCpu)
        {
            int workerCount = profile == ThermalLoadProfile.SingleCore
                ? 1
                : (profile == ThermalLoadProfile.Light
                    ? Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
                    : Math.Clamp(Environment.ProcessorCount, 1, 64));

            workerTasks = Enumerable.Range(0, workerCount).Select(workerIdx => Task.Factory.StartNew(() =>
            {
                var prevPrio = Thread.CurrentThread.Priority;
                Thread.CurrentThread.Priority = ThreadPriority.Normal;
                _ = ProcessEfficiency.OptBenchmarkWorkerThreadOutOfEfficiencyMode();
                try
                {
                    var vecTable = new float[1024];
                    var intTable = new ulong[512];
                    for (int i = 0; i < vecTable.Length; i++)
                        vecTable[i] = 1.0f + ((i + workerIdx) & 63) * 0.015625f;
                    for (int i = 0; i < intTable.Length; i++)
                        intTable[i] = 0xD1B54A32D192ED03UL ^ ((ulong)(i + workerIdx * 131 + 1) * 0x9E3779B97F4A7C15UL);

                    ulong workerSeed = 0xA5A5F0F012345678UL ^ ((ulong)(workerIdx + 1) * 0x9E3779B97F4A7C15UL);
                    const int batchSteps = 16384;
                    long localOps = 0;

                    while (!workerToken.IsCancellationRequested)
                    {
                        if (workerIdx > 0 && Volatile.Read(ref singleCoreOnly) == 1)
                        {
                            if (localOps > 0)
                            {
                                Interlocked.Add(ref windowOps, localOps);
                                localOps = 0;
                            }
                            Thread.Sleep(5);
                            continue;
                        }

                        workerSeed = ExecuteDeterministicCpuBatch(batchSteps, workerSeed, vecTable, intTable);
                        Volatile.Write(ref _cpuAntiDceSink, workerSeed);
                        localOps += batchSteps;

                        if (localOps >= 131072)
                        {
                            Interlocked.Add(ref windowOps, localOps);
                            localOps = 0;
                        }
                    }

                    if (localOps > 0)
                        Interlocked.Add(ref windowOps, localOps);
                }
                finally
                {
                    Thread.CurrentThread.Priority = prevPrio;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        }

        string? gpuAdapterName = null;
        double latestGpuFps = 0.0;
        double latestGpuWorkUnitsPerSec = 0.0;
        int latestVramAllocatedMb = 0;
        int latestVramErrorCount = 0;
        int gpuTotalVramMb = 0;
        int gpuSharedVramMb = 0;
        int gpuRenderWidth = 0;
        int gpuRenderHeight = 0;
        Task<D3d11StressStatus>? gpuTask = null;
        using var gpuCoolDownHoldCts = (runGpu && gpuTarget == GpuStressTarget.Discrete && coolDownSeconds > 0)
            ? CancellationTokenSource.CreateLinkedTokenSource(effectiveToken)
            : null;
        var gpuLoadCompletedTcs = runGpu
            ? new TaskCompletionSource<D3d11StressStatus>(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        if (runGpu)
        {
            gpuTask = D3d11StressRunner.RunAsync(
                gpuTarget,
                workerToken,
                name => Volatile.Write(ref gpuAdapterName, name),
                fps => Volatile.Write(ref latestGpuFps, fps),
                (mb, errs) =>
                {
                    Volatile.Write(ref latestVramAllocatedMb, mb);
                    Volatile.Write(ref latestVramErrorCount, errs);
                },
                wups => Volatile.Write(ref latestGpuWorkUnitsPerSec, wups),
                runBoostTransientCheck: D3d11StressRunner.ShouldRunBoostTransientCheck(warmupSeconds),
                holdIdleAfterLoadCt: gpuCoolDownHoldCts?.Token ?? CancellationToken.None,
                onLoadCompleted: st => gpuLoadCompletedTcs?.TrySetResult(st));
        }

        bool gpuTdrDetected = false;
        string? gpuTdrReason = null;
        bool gpuFallbackUnavailable = false;
        string? gpuFallbackReason = null;
        var auditSnapshots = new List<ThermalRuntimeAuditSnapshot>(16) { initialAuditSnap };
        long lastAuditMs = -6000;
        const long AuditIntervalMs = 6000;

        var sw = Stopwatch.StartNew();
        long lastTickMs = 0;
        long lastEcPollMs = 0;
        long cpuOverheatStartMs = -1;
        long dgpuOverheatStartMs = -1;
        long batOverheatStartMs = -1;
        bool thermalAutoStopped = false;
        bool completedLoad = false;
        int scSeconds = (runCpu && includeSingleCorePhase) ? ComputeSingleCorePhaseSeconds(profile, loadDurationSeconds) : 0;
        int mcMeasureSeconds = loadDurationSeconds;
        int totalWindow = Math.Max(1, scSeconds + warmupSeconds + mcMeasureSeconds + coolDownSeconds);
        int batMeasureStart = batStart;

        bool probeNvAuditNow() => runGpu && gpuTarget == GpuStressTarget.Discrete && !gpuFallbackUnavailable;

        try
        {
            // Phase 0: Fixed Single-Core stage BEFORE Multi-Core warm-up so Single-Core runs on a fresh CPU
            // and Multi-Core warm-up transitions continuously into Multi-Core measure without a cooling/PL2 reset gap.
            if (scSeconds > 0 && !thermalAutoStopped && !gpuTdrDetected && !effectiveToken.IsCancellationRequested)
            {
                Volatile.Write(ref singleCoreOnly, 1);
                await Task.Delay(40, effectiveToken).ConfigureAwait(true);
                Interlocked.Exchange(ref windowOps, 0);
                lastTickMs = sw.ElapsedMilliseconds;
                double scStartElapsed = sw.Elapsed.TotalSeconds;

                while (!thermalAutoStopped && !gpuTdrDetected
                       && (sw.Elapsed.TotalSeconds - scStartElapsed) < scSeconds && !effectiveToken.IsCancellationRequested)
                {
                    await Task.Delay(1000, effectiveToken).ConfigureAwait(true);

                    long nowMs = sw.ElapsedMilliseconds;
                    double dt = Math.Max(0.25, (nowMs - lastTickMs) / 1000.0);
                    lastTickMs = nowMs;

                    if (nowMs - lastEcPollMs >= 1500)
                    {
                        lastEcPollMs = nowMs;
                        TriggerBackgroundEcPollIfIdle();
                    }

                    double instantMops = Interlocked.Exchange(ref windowOps, 0) / dt / 1_000_000.0;
                    double elapsedSec = sw.Elapsed.TotalSeconds;
                    if (nowMs - lastAuditMs >= AuditIntervalMs)
                    {
                        lastAuditMs = nowMs;
                        bool onAcAudit = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                        var auditSnap = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcAudit, probeNvidiaOffsets: false)).ConfigureAwait(true);
                        auditSnapshots.Add(auditSnap);
                    }
                    var (pt, batTemp) = await Task.Run(() => TryReadLiveThermalSampleNoDgpuWake(elapsedSec, false, instantMops)).ConfigureAwait(true);
                    pt = pt with { IsWarmup = false, IsSingleCore = true };
                    samples.Add(pt);

                    int pct = Math.Clamp((int)Math.Round(elapsedSec / totalWindow * 100.0), 0, 100);
                    onSample?.Invoke(pt, pct, false);
                    onPhaseSample?.Invoke(pt, pct, ThermalTestPhase.SingleCore);

                    if (EvaluateThermalAutoStop(ref cpuOverheatStartMs, ref dgpuOverheatStartMs, ref batOverheatStartMs, sw.ElapsedMilliseconds, pt.CpuTempC, null, batTemp, overheatAutoStopEnabled, gpuIsIntegrated: gpuTarget == GpuStressTarget.Integrated))
                    {
                        thermalAutoStopped = true;
                        break;
                    }
                }

                Volatile.Write(ref singleCoreOnly, 0);
                Interlocked.Exchange(ref windowOps, 0);
                lastTickMs = sw.ElapsedMilliseconds;
            }

            // Phase 1: Warm-up (excluded from final metrics, scores, and baseline).
            double warmupStartElapsed = sw.Elapsed.TotalSeconds;
            while (warmupSeconds > 0 && !thermalAutoStopped && !gpuTdrDetected
                   && (sw.Elapsed.TotalSeconds - warmupStartElapsed) < warmupSeconds && !effectiveToken.IsCancellationRequested)
            {
                await Task.Delay(1000, effectiveToken).ConfigureAwait(true);

                if (gpuTask is { IsCompleted: true })
                {
                    var st = await gpuTask.ConfigureAwait(true);
                    if (!string.IsNullOrWhiteSpace(st.AdapterName))
                        gpuAdapterName = gpuTarget == GpuStressTarget.Integrated
                            ? HardwarePassportCollector.ResolveExactIntegratedGpuName(st.AdapterName, HardwareCapabilities.Current.CpuName, st.VendorId, st.DeviceId)
                            : st.AdapterName;
                    if (st.DeviceRemovedTdr)
                    {
                        gpuTdrDetected = true;
                        gpuTdrReason ??= st.TdrReason;
                        break;
                    }
                    if (!st.HardwareAvailable)
                    {
                        gpuFallbackUnavailable = true;
                        gpuFallbackReason = st.FallbackReason;
                        if (profile == ThermalLoadProfile.GpuD3d11)
                            break;
                    }
                }

                long nowMs = sw.ElapsedMilliseconds;
                double dt = Math.Max(0.25, (nowMs - lastTickMs) / 1000.0);
                lastTickMs = nowMs;

                if (nowMs - lastEcPollMs >= 1500)
                {
                    lastEcPollMs = nowMs;
                    TriggerBackgroundEcPollIfIdle();
                }

                double instantMops = runCpu ? Interlocked.Exchange(ref windowOps, 0) / dt / 1_000_000.0 : 0.0;
                double elapsedSec = sw.Elapsed.TotalSeconds;
                double gpuFpsNow = runGpu ? Volatile.Read(ref latestGpuFps) : 0.0;
                double gpuWuNow = runGpu ? Volatile.Read(ref latestGpuWorkUnitsPerSec) : 0.0;

                if (nowMs - lastAuditMs >= AuditIntervalMs)
                {
                    lastAuditMs = nowMs;
                    bool onAcAudit = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                    bool probeNv = probeNvAuditNow();
                    var auditSnap = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcAudit, probeNv)).ConfigureAwait(true);
                    auditSnapshots.Add(auditSnap);
                }

                var (pt, batTemp, dgpuTemp, dgpuWatts, dgpuTgp, dgpuClockMhz) = await Task.Run(() =>
                {
                    var (basePt, bt) = TryReadLiveThermalSampleNoDgpuWake(elapsedSec, false, instantMops, captureIgpuWatts: runGpu && gpuTarget == GpuStressTarget.Integrated);
                    int? gt = null;
                    double? gw = null;
                    double? tgp = null;
                    int? gclk = null;
                    if (runGpu && gpuTarget == GpuStressTarget.Discrete && !gpuFallbackUnavailable)
                    {
                        var g = DiagnosticsService.ReadActiveDgpuSampleFullForStress();
                        gt = g.TempC;
                        gw = g.Watts;
                        tgp = g.PowerLimitWatts;
                        gclk = g.ClockMhz;
                    }
                    else if (runGpu && gpuTarget == GpuStressTarget.Integrated && !gpuFallbackUnavailable)
                    {
                        var ig = IntegratedGpuMonitor.ReadLiveSample(bypassCache: true);
                        gt = ig.TempC ?? (profile == ThermalLoadProfile.GpuD3d11 ? basePt.CpuTempC : null);
                        gw = ig.PowerWatts ?? basePt.GpuWatts ?? (profile == ThermalLoadProfile.GpuD3d11 ? basePt.CpuWatts : null);
                        gclk = ig.ClockMhz;
                    }
                    return (basePt, bt, gt, gw, tgp, gclk);
                }).ConfigureAwait(true);

                if (dgpuTgp.HasValue && (!gpuPowerLimitWatts.HasValue || dgpuTgp.Value > gpuPowerLimitWatts.Value))
                    gpuPowerLimitWatts = dgpuTgp;

                pt = pt with { IsWarmup = true, GpuTempC = runGpu ? dgpuTemp : null, GpuWatts = runGpu ? (dgpuWatts ?? pt.GpuWatts) : null, GpuFps = runGpu ? gpuFpsNow : 0.0, GpuWorkUnitsPerSec = runGpu ? gpuWuNow : 0.0, GpuClockMhz = runGpu ? dgpuClockMhz : null };
                samples.Add(pt);

                int pct = Math.Clamp((int)Math.Round(elapsedSec / totalWindow * 100.0), 0, 100);
                onSample?.Invoke(pt, pct, false);
                onPhaseSample?.Invoke(pt, pct, ThermalTestPhase.Warmup);

                if (EvaluateThermalAutoStop(ref cpuOverheatStartMs, ref dgpuOverheatStartMs, ref batOverheatStartMs, sw.ElapsedMilliseconds, pt.CpuTempC, dgpuTemp, batTemp, overheatAutoStopEnabled, gpuIsIntegrated: gpuTarget == GpuStressTarget.Integrated))
                {
                    thermalAutoStopped = true;
                    break;
                }
            }

            // Reset throughput counter so Multi-Core / GPU measurement starts cleanly right after warm-up (zero gap).
            batMeasureStart = (int)Math.Round(Math.Clamp(SystemInformation.PowerStatus.BatteryLifePercent, 0f, 1f) * 100f);
            double measureStartElapsed = sw.Elapsed.TotalSeconds;
            Interlocked.Exchange(ref windowOps, 0);
            lastTickMs = sw.ElapsedMilliseconds;

            // Phase 2: Multi-Core (and/or GPU) measurement window.
            while (!thermalAutoStopped && !gpuTdrDetected && !(profile == ThermalLoadProfile.GpuD3d11 && gpuFallbackUnavailable)
                   && (sw.Elapsed.TotalSeconds - measureStartElapsed) < mcMeasureSeconds && !effectiveToken.IsCancellationRequested)
            {
                await Task.Delay(1000, effectiveToken).ConfigureAwait(true);

                if (gpuTask is { IsCompleted: true })
                {
                    var st = await gpuTask.ConfigureAwait(true);
                    if (!string.IsNullOrWhiteSpace(st.AdapterName))
                        gpuAdapterName = gpuTarget == GpuStressTarget.Integrated
                            ? HardwarePassportCollector.ResolveExactIntegratedGpuName(st.AdapterName, HardwareCapabilities.Current.CpuName, st.VendorId, st.DeviceId)
                            : st.AdapterName;
                    if (st.WorkUnitsPerSec > gpuWorkUnitsPerSec)
                        gpuWorkUnitsPerSec = st.WorkUnitsPerSec;
                    if (st.RenderWidth > 0 && st.RenderHeight > 0)
                    {
                        gpuRenderWidth = st.RenderWidth;
                        gpuRenderHeight = st.RenderHeight;
                    }
                    if (st.DeviceRemovedTdr)
                    {
                        gpuTdrDetected = true;
                        gpuTdrReason ??= st.TdrReason;
                        break;
                    }
                    if (!st.HardwareAvailable)
                    {
                        gpuFallbackUnavailable = true;
                        gpuFallbackReason = st.FallbackReason;
                        if (profile == ThermalLoadProfile.GpuD3d11)
                            break;
                    }
                }

                long nowMs = sw.ElapsedMilliseconds;
                double dt = Math.Max(0.25, (nowMs - lastTickMs) / 1000.0);
                lastTickMs = nowMs;

                if (nowMs - lastEcPollMs >= 1500)
                {
                    lastEcPollMs = nowMs;
                    TriggerBackgroundEcPollIfIdle();
                }

                double instantMops = runCpu ? Interlocked.Exchange(ref windowOps, 0) / dt / 1_000_000.0 : 0.0;
                double elapsedSec = sw.Elapsed.TotalSeconds;
                double gpuFpsNow = runGpu ? Volatile.Read(ref latestGpuFps) : 0.0;
                double gpuWuNow = runGpu ? Volatile.Read(ref latestGpuWorkUnitsPerSec) : 0.0;

                if (nowMs - lastAuditMs >= AuditIntervalMs)
                {
                    lastAuditMs = nowMs;
                    bool onAcAudit = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                    bool probeNv = probeNvAuditNow();
                    var auditSnap = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcAudit, probeNv)).ConfigureAwait(true);
                    auditSnapshots.Add(auditSnap);
                }

                var (pt, batTemp, dgpuTemp, dgpuWatts, dgpuTgp, dgpuClockMhz) = await Task.Run(() =>
                {
                    var (basePt, bt) = TryReadLiveThermalSampleNoDgpuWake(elapsedSec, false, instantMops, captureIgpuWatts: runGpu && gpuTarget == GpuStressTarget.Integrated);
                    int? gt = null;
                    double? gw = null;
                    double? tgp = null;
                    int? gclk = null;
                    if (runGpu && gpuTarget == GpuStressTarget.Discrete && !gpuFallbackUnavailable)
                    {
                        var g = DiagnosticsService.ReadActiveDgpuSampleFullForStress();
                        gt = g.TempC;
                        gw = g.Watts;
                        tgp = g.PowerLimitWatts;
                        gclk = g.ClockMhz;
                    }
                    else if (runGpu && gpuTarget == GpuStressTarget.Integrated && !gpuFallbackUnavailable)
                    {
                        var ig = IntegratedGpuMonitor.ReadLiveSample(bypassCache: true);
                        gt = ig.TempC ?? (profile == ThermalLoadProfile.GpuD3d11 ? basePt.CpuTempC : null);
                        gw = ig.PowerWatts ?? basePt.GpuWatts ?? (profile == ThermalLoadProfile.GpuD3d11 ? basePt.CpuWatts : null);
                        gclk = ig.ClockMhz;
                    }
                    return (basePt, bt, gt, gw, tgp, gclk);
                }).ConfigureAwait(true);

                if (dgpuTgp.HasValue && (!gpuPowerLimitWatts.HasValue || dgpuTgp.Value > gpuPowerLimitWatts.Value))
                    gpuPowerLimitWatts = dgpuTgp;

                if (runGpu)
                    pt = pt with { GpuTempC = dgpuTemp, GpuWatts = dgpuWatts ?? pt.GpuWatts, GpuFps = gpuFpsNow, GpuWorkUnitsPerSec = gpuWuNow, GpuClockMhz = dgpuClockMhz, IsWarmup = false };
                if (profile == ThermalLoadProfile.SingleCore)
                    pt = pt with { IsSingleCore = true };

                samples.Add(pt);

                int pct = Math.Clamp((int)Math.Round(elapsedSec / totalWindow * 100.0), 0, 100);
                onSample?.Invoke(pt, pct, false);
                onPhaseSample?.Invoke(pt, pct, ThermalTestPhase.Measure);

                if (EvaluateThermalAutoStop(ref cpuOverheatStartMs, ref dgpuOverheatStartMs, ref batOverheatStartMs, sw.ElapsedMilliseconds, pt.CpuTempC, dgpuTemp, batTemp, overheatAutoStopEnabled, gpuIsIntegrated: gpuTarget == GpuStressTarget.Integrated))
                {
                    thermalAutoStopped = true;
                    break;
                }
            }

            if (!effectiveToken.IsCancellationRequested && !activeGuard.WasSuspended && !gpuTdrDetected)
            {
                bool onAcFinalAudit = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                bool probeNvFinal = probeNvAuditNow();
                var finalAudit = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcFinalAudit, probeNvFinal)).ConfigureAwait(true);
                auditSnapshots.Add(finalAudit);
            }

            completedLoad = !effectiveToken.IsCancellationRequested && !activeGuard.WasSuspended && !thermalAutoStopped && !gpuTdrDetected && !(profile == ThermalLoadProfile.GpuD3d11 && gpuFallbackUnavailable);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            workersCts.Cancel();
            if (workerTasks.Length > 0)
            {
                try { await Task.WhenAll(workerTasks).ConfigureAwait(true); } catch { }
            }
            if (gpuTask is not null)
            {
                try
                {
                    // #97: Wait for workload completion (not full device disposal yet) so discrete GPU stays in idle D0
                    // during the upcoming cool-down phase instead of dropping to D3cold in 2s.
                    D3d11StressStatus st;
                    if (gpuLoadCompletedTcs is not null && gpuCoolDownHoldCts is not null)
                    {
                        var finished = await Task.WhenAny(gpuLoadCompletedTcs.Task, gpuTask).ConfigureAwait(true);
                        st = finished == gpuLoadCompletedTcs.Task
                            ? await gpuLoadCompletedTcs.Task.ConfigureAwait(true)
                            : await gpuTask.ConfigureAwait(true);
                    }
                    else
                    {
                        st = await gpuTask.ConfigureAwait(true);
                    }
                    if (!string.IsNullOrWhiteSpace(st.AdapterName))
                        gpuAdapterName = gpuTarget == GpuStressTarget.Integrated
                            ? HardwarePassportCollector.ResolveExactIntegratedGpuName(st.AdapterName, HardwareCapabilities.Current.CpuName, st.VendorId, st.DeviceId)
                            : st.AdapterName;
                    if (st.WorkUnitsPerSec > gpuWorkUnitsPerSec)
                        gpuWorkUnitsPerSec = st.WorkUnitsPerSec;
                    if (st.VramAllocatedMb > latestVramAllocatedMb)
                        latestVramAllocatedMb = st.VramAllocatedMb;
                    if (st.VramErrorCount > latestVramErrorCount)
                        latestVramErrorCount = st.VramErrorCount;
                    if (st.DedicatedVramMb > gpuTotalVramMb)
                        gpuTotalVramMb = st.DedicatedVramMb;
                    if (st.SharedVramMb > gpuSharedVramMb)
                        gpuSharedVramMb = st.SharedVramMb;
                    if (st.RenderWidth > 0 && st.RenderHeight > 0)
                    {
                        gpuRenderWidth = st.RenderWidth;
                        gpuRenderHeight = st.RenderHeight;
                    }
                    if (st.DeviceRemovedTdr)
                    {
                        gpuTdrDetected = true;
                        gpuTdrReason ??= st.TdrReason;
                    }
                    if (!st.HardwareAvailable && !gpuFallbackUnavailable)
                    {
                        gpuFallbackUnavailable = true;
                        gpuFallbackReason = st.FallbackReason;
                    }
                }
                catch { }
            }
        }

        bool interruptedBySuspend = activeGuard.WasSuspended;
        double loadElapsed = sw.Elapsed.TotalSeconds;
        bool runCoolDown = coolDownSeconds > 0 && !effectiveToken.IsCancellationRequested && !interruptedBySuspend && !gpuFallbackUnavailable && (loadElapsed >= 8.0 || thermalAutoStopped || gpuTdrDetected);
        try
        {
            if (!runCoolDown || gpuTdrDetected || gpuFallbackUnavailable)
                gpuCoolDownHoldCts?.Cancel();

            if (runCoolDown)
            {
                bool trackDgpuCoolDown = runGpu && gpuTarget == GpuStressTarget.Discrete && !gpuFallbackUnavailable;
                bool trackIgpuCoolDown = runGpu && gpuTarget == GpuStressTarget.Integrated && !gpuFallbackUnavailable;
                var coolSw = Stopwatch.StartNew();
                long coolLastEcMs = 0;
                long coolLastAuditMs = 0;
                try
                {
                    while (coolSw.Elapsed.TotalSeconds < coolDownSeconds && !effectiveToken.IsCancellationRequested)
                    {
                        await Task.Delay(1000, effectiveToken).ConfigureAwait(true);
                        long nowMs = coolSw.ElapsedMilliseconds;
                        if (nowMs - coolLastEcMs >= 1500)
                        {
                            coolLastEcMs = nowMs;
                            TriggerBackgroundEcPollIfIdle();
                        }
                        // Audit power/BIOS/CPU settings during cool-down too so Fn+P / mode switches
                        // cannot artificially inflate cool-down recovery drop.
                        if (nowMs - coolLastAuditMs >= AuditIntervalMs)
                        {
                            coolLastAuditMs = nowMs;
                            bool onAcCoolAudit = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                            var coolAuditSnap = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcCoolAudit, probeNvidiaOffsets: false)).ConfigureAwait(true);
                            auditSnapshots.Add(coolAuditSnap);
                        }

                        double elapsedSec = loadElapsed + coolSw.Elapsed.TotalSeconds;
                        var (pt, _) = await Task.Run(() =>
                        {
                            var (basePt, bt) = TryReadLiveThermalSampleNoDgpuWake(elapsedSec, true, 0);
                            if (trackDgpuCoolDown)
                            {
                                var g = DiagnosticsService.ReadActiveDgpuSampleFullForStress();
                                basePt = BuildCoolDownSample(basePt, true, g.TempC, g.Watts, g.ClockMhz);
                            }
                            else if (trackIgpuCoolDown)
                            {
                                var ig = IntegratedGpuMonitor.ReadLiveSample(bypassCache: true);
                                int? igTemp = ig.TempC ?? (profile == ThermalLoadProfile.GpuD3d11 ? basePt.CpuTempC : null);
                                double? igW = ig.PowerWatts ?? basePt.GpuWatts;
                                basePt = BuildCoolDownSample(basePt, true, igTemp, igW, ig.ClockMhz);
                            }
                            return (basePt, bt);
                        }).ConfigureAwait(true);
                        samples.Add(pt);

                        int pct = Math.Clamp((int)Math.Round((scSeconds + warmupSeconds + mcMeasureSeconds + coolSw.Elapsed.TotalSeconds) / totalWindow * 100.0), 0, 100);
                        onSample?.Invoke(pt, pct, true);
                        onPhaseSample?.Invoke(pt, pct, ThermalTestPhase.CoolDown);
                    }
                    if (!effectiveToken.IsCancellationRequested && !activeGuard.WasSuspended)
                    {
                        bool onAcPostCool = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                        var postCoolAudit = await Task.Run(() => CaptureRuntimeAuditSnapshot(onAcPostCool, probeNvidiaOffsets: false)).ConfigureAwait(true);
                        auditSnapshots.Add(postCoolAudit);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        finally
        {
            // Release idle D3D11 device handle strictly after cool-down finishes so dGPU returns to D3cold.
            gpuCoolDownHoldCts?.Cancel();
            if (gpuTask is not null)
            {
                try { await gpuTask.ConfigureAwait(true); } catch { }
            }
        }

        interruptedBySuspend = interruptedBySuspend || activeGuard.WasSuspended;
        ownedSuspendGuard?.Dispose();

        int batEnd = (int)Math.Round(Math.Clamp(SystemInformation.PowerStatus.BatteryLifePercent, 0f, 1f) * 100f);
        bool onAcEnd = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        int? batEndMwh = (!onAcStart || !onAcEnd) ? DiagnosticsService.ReadBatteryRemainingMwh() : null;
        int? batFullMwh = ExtendedTools.BatteryHealthReader.Read()?.FullMwh;
        string powerModeKey = !string.IsNullOrWhiteSpace(startPowerModeKey) ? startPowerModeKey : CaptureCurrentPowerModeKey();
        string? resolvedProfileName = systemProfileName ?? SystemProfileService.ActiveProfileFullName;
        var auditOutcome = EvaluateRuntimeAuditSnapshots(auditSnapshots, checkGpuOffsets: runGpu && gpuTarget == GpuStressTarget.Discrete);
        var auditRef = auditSnapshots.Count > 0 ? auditSnapshots[0] : CaptureRuntimeAuditSnapshot(onAcStart, probeNvidiaOffsets: false);
        var (regIgpuDrv, regDgpuDrv) = ReadGpuDriversPassiveFromRegistry();
        string? testedGpuDriver = runGpu
            ? (gpuTarget == GpuStressTarget.Discrete ? (regDgpuDrv ?? regIgpuDrv) : (regIgpuDrv ?? regDgpuDrv))
            : null;
        string? resolvedPowerPlan = ResolvePowerPlanName(auditRef.ActivePowerSchemeGuid);
        // When live NVAPI offsets were actually queried during the run, trust live truth over stale MagicTray cache
        // (e.g. user reset OC to 0/0 in Afterburner before starting the test).
        bool mergedOcEnabled = auditOutcome.GpuOffsetsVerified
            ? auditOutcome.DetectedGpuOc
            : (gpuOcEnabled || auditOutcome.DetectedGpuOc);
        int mergedCoreOffset = auditOutcome.GpuOffsetsVerified
            ? auditOutcome.DetectedGpuCoreOffsetMhz
            : (auditOutcome.DetectedGpuOc ? auditOutcome.DetectedGpuCoreOffsetMhz : gpuCoreOffsetMhz);
        int mergedMemOffset = auditOutcome.GpuOffsetsVerified
            ? auditOutcome.DetectedGpuMemOffsetMhz
            : (auditOutcome.DetectedGpuOc ? auditOutcome.DetectedGpuMemOffsetMhz : gpuMemOffsetMhz);
        bool hadLiveGpuClockAudit = auditSnapshots.Any(s => s.GpuClockLimitMhz.HasValue || s.ExternalGpuClockLimitMhz.HasValue);
        int effectiveGpuClockCap = hadLiveGpuClockAudit
            ? auditOutcome.DetectedGpuClockLimitMhz
            : GpuOverclockController.LastKnownClockLimitMhz;

        bool actualGpuIsDiscrete = runGpu && ResolveActualGpuTargetIsDiscrete(gpuTarget, gpuAdapterName);
        var analyzed = AnalyzeCoolingSamples(
            samples,
            profile,
            loadDurationSeconds,
            runCoolDown ? coolDownSeconds : 0,
            onAcStart,
            onAcEnd,
            batMeasureStart,
            batEnd,
            completedLoad && !interruptedBySuspend,
            thermalAutoStopped,
            gpuAdapterName,
            gpuTdrDetected,
            gpuFallbackUnavailable,
            gpuFallbackReason,
            cpuBaseClockGhz,
            gpuPowerLimitWatts,
            gpuWorkUnitsPerSec > 0.0 ? gpuWorkUnitsPerSec : null,
            warmupSeconds: warmupSeconds,
            initialBatteryTempC: initialBatTemp,
            systemProfileName: resolvedProfileName,
            gpuOcEnabled: actualGpuIsDiscrete && mergedOcEnabled,
            gpuCoreOffsetMhz: actualGpuIsDiscrete ? mergedCoreOffset : 0,
            gpuMemOffsetMhz: actualGpuIsDiscrete ? mergedMemOffset : 0,
            vramAllocatedMb: latestVramAllocatedMb,
            vramErrorCount: latestVramErrorCount,
            gpuTargetIsDiscrete: runGpu ? actualGpuIsDiscrete : null,
            gpuRenderWidth: gpuRenderWidth,
            gpuRenderHeight: gpuRenderHeight,
            interruptedBySuspend: interruptedBySuspend,
            gpuTdrReason: gpuTdrReason,
            settingsChangedDuringTest: auditOutcome.SettingsChangedDuringTest || (onAcStart != onAcEnd),
            cpuTurboBoostMode: auditRef.CpuBoostMode,
            cpuMaxFreqMhz: auditRef.CpuMaxFreqMhz,
            gpuClockLimitMhz: actualGpuIsDiscrete ? effectiveGpuClockCap : 0,
            powerModeLabel: powerModeKey,
            dualFanExpected: GpuController.HasDiscreteGpu(),
            sessionIdleCpuTempC: sessionIdleCpuTempC,
            sessionIdleGpuTempC: sessionIdleGpuTempC,
            startBiosPowerModeRawCode: startBiosPowerModeRawCode);

        double totalElapsedSec = loadElapsed + (runCoolDown ? coolDownSeconds : 0);
        var (dropPct, dropWh) = ComputeBatteryRunDrop(
            onAcStart && onAcEnd,
            batStart,
            batEnd,
            batStartMwh,
            batEndMwh,
            batFullMwh,
            analyzed.AvgBatteryDischargeWatts,
            totalElapsedSec);

        return analyzed with
        {
            PowerModeLabel = powerModeKey,
            PowerPlanName = resolvedPowerPlan,
            CpuTurboBoostMode = auditRef.CpuBoostMode,
            CpuMaxThrottlePercent = auditRef.CpuMaxThrottlePercent,
            CpuMaxFreqMhz = auditRef.CpuMaxFreqMhz,
            CpuEppPercent = auditRef.CpuEppPercent,
            GpuDriverVersion = testedGpuDriver,
            BatteryDropPct = dropPct,
            BatteryDropWh = dropWh,
            DisplayOutput = runDisplayOutput,
            GpuTotalVramMb = gpuTotalVramMb,
            GpuSharedVramMb = gpuSharedVramMb,
            IgpuPowerMode = auditRef.IgpuPowerMode
        };
    }

    internal static ThermalLoadTestResult AnalyzeCoolingSamples(
        IReadOnlyList<ThermalSamplePoint> samples,
        ThermalLoadProfile profile,
        int targetLoadSec,
        int targetCoolDownSec,
        bool onAcStart,
        bool onAcEnd,
        int batStartPct,
        int batEndPct,
        bool completedFullDuration,
        bool thermalAutoStopped,
        string? gpuAdapterName = null,
        bool gpuDeviceRemovedTdr = false,
        bool gpuFallbackUnavailable = false,
        string? gpuFallbackReason = null,
        double? cpuBaseClockGhz = null,
        double? gpuPowerLimitWatts = null,
        double? gpuWorkUnitsPerSec = null,
        int warmupSeconds = 0,
        int? initialBatteryTempC = null,
        string? systemProfileName = null,
        bool gpuOcEnabled = false,
        int gpuCoreOffsetMhz = 0,
        int gpuMemOffsetMhz = 0,
        int? batteryDesignMwh = null,
        int vramAllocatedMb = 0,
        int vramErrorCount = 0,
        bool? gpuTargetIsDiscrete = null,
        int gpuRenderWidth = 0,
        int gpuRenderHeight = 0,
        bool interruptedBySuspend = false,
        string? gpuTdrReason = null,
        bool settingsChangedDuringTest = false,
        bool? warmupAnomalyOverride = null,
        int? cpuTurboBoostMode = null,
        int? cpuMaxFreqMhz = null,
        int gpuClockLimitMhz = 0,
        string? powerModeLabel = null,
        bool dualFanExpected = true,
        int? sessionIdleCpuTempC = null,
        int? sessionIdleGpuTempC = null,
        int? startBiosPowerModeRawCode = null)
    {
        // Strictly exclude warm-up samples from final metrics, scores, and baseline comparisons.
        // Separate Single-Core phase so it never skews Multi-Core throttling drop or peak thermal metrics.
        var singleCoreSamples = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.IsSingleCore).ToList();
        var multiCoreSamples = samples.Where(s => !s.IsWarmup && !s.IsCoolDown && !s.IsSingleCore).ToList();
        var loadSamples = multiCoreSamples.Count > 0 ? multiCoreSamples : samples.Where(s => !s.IsWarmup && !s.IsCoolDown).ToList();
        var coolSamples = samples.Where(s => s.IsCoolDown).ToList();

        // Honest pre-load t = 0 idle reading (never fall back to heated mid-run samples).
        int? firstZeroCpu = samples.Count > 0 && samples[0].ElapsedSeconds <= 0.5 ? samples[0].CpuTempC : null;
        int? firstZeroGpu = samples.Count > 0 && samples[0].ElapsedSeconds <= 0.5 ? samples[0].GpuTempC : null;
        int? initialCpu = sessionIdleCpuTempC
            ?? firstZeroCpu
            ?? samples.FirstOrDefault(s => s.ElapsedSeconds <= 1.5 && s.CpuTempC.HasValue)?.CpuTempC;
        int? initialGpu = sessionIdleGpuTempC
            ?? firstZeroGpu
            ?? samples.FirstOrDefault(s => s.ElapsedSeconds <= 1.5 && s.GpuTempC.HasValue)?.GpuTempC;
        int? idleCpu = initialCpu;
        var loadTemps = loadSamples.Where(s => s.CpuTempC.HasValue).Select(s => s.CpuTempC!.Value).ToList();
        int? peakCpu = loadTemps.Count > 0 ? loadTemps.Max() : idleCpu;
        int? endCpu = loadSamples.LastOrDefault(s => s.CpuTempC.HasValue)?.CpuTempC ?? peakCpu;

        int? sustainedCpu = null;
        if (loadTemps.Count >= 3)
        {
            int tailCount = Math.Max(3, (int)Math.Ceiling(loadTemps.Count * 0.35));
            sustainedCpu = (int)Math.Round(loadTemps.TakeLast(tailCount).Average());
        }

        var gpuTemps = loadSamples.Where(s => s.GpuTempC.HasValue).Select(s => s.GpuTempC!.Value).ToList();
        int? peakGpu = gpuTemps.Count > 0 ? gpuTemps.Max() : null;
        int? endGpu = loadSamples.LastOrDefault(s => s.GpuTempC.HasValue)?.GpuTempC ?? peakGpu;
        int? avgGpuTemp = gpuTemps.Count > 0 ? (int)Math.Round(gpuTemps.Average()) : null;

        var gpuWattsVals = loadSamples.Where(s => s.GpuWatts is > 0.1).Select(s => s.GpuWatts!.Value).ToList();
        double? peakGpuWatts = gpuWattsVals.Count > 0 ? gpuWattsVals.Max() : null;
        double? avgGpuWatts = gpuWattsVals.Count >= 3
            ? gpuWattsVals.TakeLast(Math.Max(2, (int)Math.Ceiling(gpuWattsVals.Count * 0.4))).Average()
            : peakGpuWatts;

        double? gpuPackageWatts = null;
        if (profile == ThermalLoadProfile.GpuD3d11 && gpuTargetIsDiscrete == false)
        {
            var pkgVals = loadSamples.Where(s => s.CpuWatts is > 1.0).Select(s => s.CpuWatts!.Value).ToList();
            double? avgPkg = pkgVals.Count >= 3
                ? pkgVals.TakeLast(Math.Max(2, (int)Math.Ceiling(pkgVals.Count * 0.4))).Average()
                : (pkgVals.Count > 0 ? pkgVals.Average() : null);
            if (avgPkg is >= 1.0 && (!avgGpuWatts.HasValue || avgPkg.Value >= avgGpuWatts.Value * 0.95))
                gpuPackageWatts = Math.Round(avgPkg.Value, 1, MidpointRounding.AwayFromZero);
            else if (avgGpuWatts is >= 1.0)
                gpuPackageWatts = Math.Round(avgGpuWatts.Value, 1, MidpointRounding.AwayFromZero);
        }

        var gpuWuVals = loadSamples.Where(s => s.GpuWorkUnitsPerSec > 0.1).Select(s => s.GpuWorkUnitsPerSec).ToList();
        double? effectiveGpuWorkUnitsPerSec = gpuWuVals.Count > 0 ? gpuWuVals.Average() : gpuWorkUnitsPerSec;

        var gpuFpsVals = loadSamples.Where(s => s.GpuFps > 0.1).Select(s => s.GpuFps).ToList();
        double? avgGpuFps = gpuFpsVals.Count > 0 ? gpuFpsVals.Average() : null;
        double? gpuDrop = null;
        var gpuDropSeries = gpuWuVals.Count >= 8 ? gpuWuVals : gpuFpsVals;
        if (gpuDropSeries.Count >= 8)
        {
            int earlyStart = 2;
            int earlyEnd = Math.Max(earlyStart + 1, Math.Min(8, gpuDropSeries.Count / 3));
            double earlyAvg = gpuDropSeries.Skip(earlyStart).Take(Math.Max(1, earlyEnd - earlyStart)).Average();
            int lateCount = Math.Max(2, (int)Math.Ceiling(gpuDropSeries.Count * 0.30));
            double lateAvg = gpuDropSeries.TakeLast(lateCount).Average();
            if (earlyAvg > 0.1)
                gpuDrop = Math.Clamp((earlyAvg - lateAvg) / earlyAvg * 100.0, 0.0, 100.0);
        }

        var coolTemps = coolSamples.Where(s => s.CpuTempC.HasValue).Select(s => s.CpuTempC!.Value).ToList();
        int? coolEndCpu = coolTemps.Count > 0 ? coolTemps.Min() : null;
        int? coolDownDrop;
        if (profile == ThermalLoadProfile.GpuD3d11 && endGpu.HasValue)
        {
            var coolGpuTemps = coolSamples.Where(s => s.GpuTempC.HasValue).Select(s => s.GpuTempC!.Value).ToList();
            int? coolEndGpu = coolGpuTemps.Count > 0 ? coolGpuTemps.Min() : null;
            coolDownDrop = coolEndGpu.HasValue
                ? Math.Max(0, endGpu.Value - coolEndGpu.Value)
                : null;
        }
        else
        {
            coolDownDrop = endCpu.HasValue && coolEndCpu.HasValue
                ? Math.Max(0, endCpu.Value - coolEndCpu.Value)
                : null;
        }

        int? ramPeak = loadSamples.Where(s => s.RamTempC.HasValue).Select(s => s.RamTempC).DefaultIfEmpty(null).Max();
        int? fan1Max = loadSamples.Where(s => s.Fan1Rpm.HasValue).Select(s => s.Fan1Rpm).DefaultIfEmpty(null).Max();
        int? fan2Max = loadSamples.Where(s => s.Fan2Rpm.HasValue).Select(s => s.Fan2Rpm).DefaultIfEmpty(null).Max();
        int? fanPwmMax = loadSamples.Where(s => s.FanPwmPercent.HasValue).Select(s => s.FanPwmPercent).DefaultIfEmpty(null).Max();

        var loadWatts = loadSamples.Where(s => s.CpuWatts is > 0.1).Select(s => s.CpuWatts!.Value).ToList();
        double? peakWatts = loadWatts.Count > 0 ? loadWatts.Max() : null;
        double? sustainedWatts = loadWatts.Count >= 3
            ? loadWatts.TakeLast(Math.Max(2, (int)Math.Ceiling(loadWatts.Count * 0.4))).Average()
            : peakWatts;

        var loadGhz = loadSamples.Where(s => s.CpuGhz is > 0.1).Select(s => s.CpuGhz!.Value).ToList();
        double? peakGhz = loadGhz.Count > 0 ? loadGhz.Max() : null;
        double? sustainedGhz = loadGhz.Count >= 3
            ? loadGhz.TakeLast(Math.Max(2, (int)Math.Ceiling(loadGhz.Count * 0.4))).Average()
            : peakGhz;

        var mopsVals = loadSamples.Where(s => s.InstantMopsPerSec > 0.01).Select(s => s.InstantMopsPerSec).ToList();
        double avgMops = mopsVals.Count > 0 ? mopsVals.Average() : 0.0;

        double? throughputDrop = null;
        if (mopsVals.Count >= 8)
        {
            int earlyStart = 2;
            int earlyEnd = Math.Max(earlyStart + 1, Math.Min(8, mopsVals.Count / 3));
            double earlyAvg = mopsVals.Skip(earlyStart).Take(Math.Max(1, earlyEnd - earlyStart)).Average();
            int lateCount = Math.Max(2, (int)Math.Ceiling(mopsVals.Count * 0.30));
            double lateAvg = mopsVals.TakeLast(lateCount).Average();
            if (earlyAvg > 0.1)
                throughputDrop = Math.Clamp((earlyAvg - lateAvg) / earlyAvg * 100.0, 0.0, 100.0);
        }

        bool anySampleHadFan1 = samples.Any(s => (s.Fan1Rpm ?? 0) > 200);
        bool anySampleHadFan2 = samples.Any(s => (s.Fan2Rpm ?? 0) > 200);
        bool treatAsDualFan = dualFanExpected || (anySampleHadFan1 && anySampleHadFan2);
        if (!treatAsDualFan && fan1Max is > 200 && fan2Max is <= 0)
            fan2Max = null;
        else if (!treatAsDualFan && fan2Max is > 200 && fan1Max is <= 0)
            fan1Max = null;

        bool fanAsymmetry = treatAsDualFan
            && peakCpu is >= 70
            && fan1Max.HasValue && fan2Max.HasValue
            && Math.Max(fan1Max.Value, fan2Max.Value) >= 1800
            && Math.Min(fan1Max.Value, fan2Max.Value) <= 200;

        bool fansNotSpinning = peakCpu is >= 80
            && (fan1Max.HasValue || fan2Max.HasValue)
            && (fan1Max ?? 0) <= 500 && (fan2Max ?? 0) <= 500;

        bool acWholeTest = onAcStart && onAcEnd;
        double? minBatWattsOnAc = null;
        bool sustainedAcDrain = false;
        if (acWholeTest)
        {
            var acWatts = loadSamples.Where(s => s.BatteryWatts.HasValue).Select(s => s.BatteryWatts!.Value).ToList();
            if (acWatts.Count > 0)
            {
                minBatWattsOnAc = acWatts.Min();
                sustainedAcDrain = acWatts.Count(w => w <= -2.0) >= 3;
            }
        }

        int batDelta = batEndPct - batStartPct;
        bool drainedOnAc = acWholeTest && (batDelta <= -2 || sustainedAcDrain);

        int loadDur = loadSamples.Count >= 2
            ? Math.Max(1, (int)Math.Round(loadSamples[^1].ElapsedSeconds - loadSamples[0].ElapsedSeconds + 1.0))
            : targetLoadSec;
        int coolDur = coolSamples.Count > 0
            ? Math.Max(1, (int)Math.Round(coolSamples[^1].ElapsedSeconds - (loadSamples.Count > 0 ? loadSamples[^1].ElapsedSeconds : 0)))
            : targetCoolDownSec;

        var measureStats = ComputeMeasurePhaseStats(samples);
        int? effectiveGpuMedian = measureStats.GpuTempC?.Median ?? avgGpuTemp;
        int? coolInitForStage = profile == ThermalLoadProfile.GpuD3d11
            ? (initialGpu ?? initialCpu)
            : initialCpu;

        double? baseClkPct = profile == ThermalLoadProfile.GpuD3d11
            ? null
            : ComputeBaseClockPercent(sustainedGhz, cpuBaseClockGhz);
        bool healthyHighPowerCpuCeiling = IsHealthyHighPowerThermalCeiling(
            profile, peakCpu, sustainedCpu, throughputDrop, baseClkPct, sustainedWatts, coolDownDrop, coolDur,
            IsCpuIntentionallyCapped(cpuTurboBoostMode, cpuMaxFreqMhz), initialCpu);
        // Single-Core is a brief 1-core turbo boost (4.5-5.5 GHz on 1 P-core where 95-100 C is normal OEM boost behavior):
        // only flag thermal throttling on SingleCore when hitting critical >=103 C or real throughput drop >=15%.
        bool cpuThermalThrottle = profile == ThermalLoadProfile.SingleCore
            ? (peakCpu is >= 103 || throughputDrop is >= 15.0)
            : (sustainedCpu is >= 107
               || peakCpu is >= 109
               || (sustainedCpu is >= 95 && !healthyHighPowerCpuCeiling)
               || (peakCpu is >= 95 && throughputDrop is >= 12.0)
               || (sustainedCpu is >= 92 && throughputDrop is >= 12.0));
        bool isIntegratedGpu = gpuTargetIsDiscrete == false;
        bool gpuThermalThrottle = isIntegratedGpu
            ? (effectiveGpuMedian is >= 98 || peakGpu is >= 102 || (effectiveGpuMedian is >= 96 && gpuDrop is >= 10.0) || gpuDrop is >= 15.0)
            : (effectiveGpuMedian is >= 87 || peakGpu is >= 92 || gpuDrop is >= 20.0);
        int? coolPeakForVerdict = profile == ThermalLoadProfile.GpuD3d11
            ? (peakGpu ?? peakCpu)
            : peakCpu;
        bool coolDownOkForExcellent = ComputeCoolDownRecoveryRatio(coolPeakForVerdict, coolDownDrop, coolDur, coolInitForStage) is null or >= 0.36;

        var verdict = CoolingVerdict.Unknown;
        if (interruptedBySuspend)
        {
            completedFullDuration = false;
            verdict = CoolingVerdict.InterruptedBySuspend;
        }
        else if (thermalAutoStopped)
            verdict = CoolingVerdict.OverheatAutoStop;
        else if (gpuDeviceRemovedTdr)
            verdict = CoolingVerdict.GpuTdrDetected;
        else if (vramErrorCount > 0)
            verdict = CoolingVerdict.VramErrorsDetected;
        else if (fanAsymmetry || fansNotSpinning)
            verdict = CoolingVerdict.FanAnomaly;
        else if (drainedOnAc)
            verdict = CoolingVerdict.WeakCharger;
        else if (cpuThermalThrottle || gpuThermalThrottle)
            verdict = CoolingVerdict.ThermalThrottling;
        else if (!peakCpu.HasValue && throughputDrop is >= 30.0)
            verdict = CoolingVerdict.ThermalThrottling;
        else if (profile == ThermalLoadProfile.GpuD3d11 && gpuFallbackUnavailable)
            verdict = CoolingVerdict.Unknown;
        else if ((peakCpu is null or <= 82) && (peakCpu.HasValue || peakGpu.HasValue) && (peakGpu is null or <= 80) && coolDownOkForExcellent)
            verdict = CoolingVerdict.Excellent;
        else if (peakCpu.HasValue || peakGpu.HasValue || avgGpuFps.HasValue || throughputDrop is null or < 30.0)
            verdict = CoolingVerdict.Normal;

        var batDisSamples = !onAcEnd
            ? loadSamples.Where(s => s.BatteryWatts is < -0.1).Select(s => Math.Abs(s.BatteryWatts!.Value)).ToList()
            : [];
        double? avgBatDisW = batDisSamples.Count > 0 ? Math.Round(batDisSamples.Average(), 1) : null;
        double? peakBatDisW = batDisSamples.Count > 0 ? Math.Round(batDisSamples.Max(), 1) : null;
        bool batDropWarn = EvaluateBatteryStressDropWarning(onAcEnd, batDelta, loadDur);

        var scMopsVals = singleCoreSamples.Where(s => s.InstantMopsPerSec > 0.01).Select(s => s.InstantMopsPerSec).ToList();
        double singleCoreMops = scMopsVals.Count >= 4
            ? scMopsVals.Skip(1).Average()
            : (scMopsVals.Count > 0 ? scMopsVals.Average() : 0.0);
        int? cpuSingleScore = ComputeCpuSingleScore(singleCoreMops);
        int? cpuMultiScore = profile == ThermalLoadProfile.SingleCore ? null : ComputeCpuMultiScore(avgMops);
        int? cpuScore = profile == ThermalLoadProfile.SingleCore
            ? cpuSingleScore
            : ComputeCompositeCpuScore(cpuSingleScore, cpuMultiScore);
        double? tgpPct = ComputeTgpPercent(avgGpuWatts ?? peakGpuWatts, gpuPowerLimitWatts);
        int? gpuScore = ComputeGpuScore(effectiveGpuWorkUnitsPerSec, avgGpuFps);
        // Combined CPU+GPU thermal soak evaluates cooling & PSU stability only — never performance score.
        int? comboScore = profile == ThermalLoadProfile.CpuAndGpu
            ? null
            : ComputeOverallPerformanceScore(cpuSingleScore, cpuMultiScore, gpuScore);
        int coolingScore = ComputeCoolingScore(
            profile, peakCpu, sustainedCpu, peakGpu,
            throughputDrop, gpuDrop, baseClkPct, tgpPct,
            coolDownDrop, coolDur, drainedOnAc, thermalAutoStopped,
            fanAsymmetry, fansNotSpinning, gpuDeviceRemovedTdr, vramErrorCount,
            avgGpuTempC: effectiveGpuMedian,
            gpuTargetIsDiscrete: gpuTargetIsDiscrete,
            cpuIntentionallyCapped: IsCpuIntentionallyCapped(cpuTurboBoostMode, cpuMaxFreqMhz),
            sustainedCpuWatts: sustainedWatts,
            onAcPower: onAcEnd,
            gpuClockLimitMhz: gpuClockLimitMhz,
            powerModeLabel: powerModeLabel,
            dualFanExpected: dualFanExpected,
            initialTempC: coolInitForStage);
        int? finalCoolingScore = (interruptedBySuspend || profile == ThermalLoadProfile.SingleCore) ? null : coolingScore;
        if (interruptedBySuspend)
        {
            cpuSingleScore = null;
            cpuMultiScore = null;
            cpuScore = null;
            gpuScore = null;
            comboScore = null;
        }

        bool batRecalSuspected = false;
        if (!onAcEnd && avgBatDisW.HasValue && loadDur >= 30)
        {
            double expectedPct = (avgBatDisW.Value * (loadDur / 3600.0)) / ((batteryDesignMwh is > 1000 ? batteryDesignMwh.Value : 60000) / 1000.0) * 100.0;
            int actualDropPct = Math.Max(0, -batDelta);
            if (expectedPct >= 2.0 && (actualDropPct == 0 || actualDropPct >= expectedPct * 2.0 || expectedPct >= actualDropPct * 2.5))
                batRecalSuspected = true;
        }

        var warmOnlySamples = samples.Where(s => s.IsWarmup).ToList();
        int measuredWarmupSec = warmOnlySamples.Count >= 2
            ? Math.Max(1, (int)Math.Round(warmOnlySamples[^1].ElapsedSeconds - warmOnlySamples[0].ElapsedSeconds + 1.0))
            : (warmOnlySamples.Count == 1 ? Math.Max(warmupSeconds, 1) : warmupSeconds);

        // Observation-only warm-up drop telemetry (strictly excluded from CoolingScore per Rule 16.9).
        static double? ComputeSeriesWarmupDrop(List<double> series)
        {
            if (series.Count < 4) return null;
            int slice = Math.Max(1, series.Count / 4);
            double early = series.Skip(1).Take(slice).DefaultIfEmpty(0).Average();
            double late = series.TakeLast(slice).Average();
            if (early <= 0.01) return null;
            return Math.Round(Math.Clamp((early - late) / early * 100.0, 0.0, 100.0), 1, MidpointRounding.AwayFromZero);
        }

        double? cpuWarmupDropPct = null;
        if (profile != ThermalLoadProfile.GpuD3d11 && profile != ThermalLoadProfile.SingleCore && warmOnlySamples.Count >= 4)
        {
            var warmCpuMops = warmOnlySamples.Where(s => s.InstantMopsPerSec > 0.01).Select(s => s.InstantMopsPerSec).ToList();
            var warmCpuGhz = warmOnlySamples.Where(s => s.CpuGhz is > 0.1).Select(s => s.CpuGhz!.Value).ToList();
            cpuWarmupDropPct = warmCpuMops.Count >= 4
                ? ComputeSeriesWarmupDrop(warmCpuMops)
                : ComputeSeriesWarmupDrop(warmCpuGhz);
        }
        double? gpuWarmupDropPct = null;
        if (profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu && warmOnlySamples.Count >= 4)
        {
            var warmGpuWu = warmOnlySamples.Where(s => s.GpuWorkUnitsPerSec > 0.1).Select(s => s.GpuWorkUnitsPerSec).ToList();
            var warmGpuMhz = warmOnlySamples.Where(s => s.GpuClockMhz is > 50).Select(s => (double)s.GpuClockMhz!.Value).ToList();
            var warmGpuFps = warmOnlySamples.Where(s => s.GpuFps > 0.1).Select(s => s.GpuFps).ToList();
            gpuWarmupDropPct = warmGpuWu.Count >= 4
                ? ComputeSeriesWarmupDrop(warmGpuWu)
                : (warmGpuMhz.Count >= 4 ? ComputeSeriesWarmupDrop(warmGpuMhz) : ComputeSeriesWarmupDrop(warmGpuFps));
        }

        return new ThermalLoadTestResult(
            DurationSeconds: loadDur,
            IdleCpuTempC: idleCpu,
            PeakCpuTempC: peakCpu,
            EndCpuTempC: endCpu,
            RamPeakTempC: ramPeak,
            Fan1MaxRpm: fan1Max,
            Fan2MaxRpm: fan2Max,
            ScoreMopsPerSec: avgMops,
            OnAcPower: onAcEnd,
            BatteryDrainedOnAc: drainedOnAc,
            BatteryDeltaPercent: batDelta,
            CompletedFullDuration: completedFullDuration,
            SustainedCpuTempC: sustainedCpu,
            CoolDownEndCpuTempC: coolEndCpu,
            CoolDownDropC: coolDownDrop,
            CoolDownDurationSeconds: coolDur,
            PeakCpuWatts: peakWatts,
            SustainedCpuWatts: sustainedWatts,
            PeakCpuGhz: peakGhz,
            SustainedCpuGhz: sustainedGhz,
            ThroughputDropPercent: throughputDrop,
            FanPwmMaxPercent: fanPwmMax,
            MinBatteryWattsOnAc: minBatWattsOnAc,
            ThermalAutoStopped: thermalAutoStopped,
            FanAsymmetryDetected: fanAsymmetry,
            FansNotSpinningUnderLoad: fansNotSpinning,
            LoadProfile: profile,
            Verdict: verdict,
            Samples: samples.ToList(),
            PeakGpuTempC: peakGpu,
            AvgGpuFps: avgGpuFps,
            GpuThroughputDropPercent: gpuDrop,
            GpuAdapterName: string.IsNullOrWhiteSpace(gpuAdapterName) ? null : SanitizeHardwareIdentity(gpuAdapterName),
            GpuDeviceRemovedTdr: gpuDeviceRemovedTdr,
            GpuFallbackUnavailable: gpuFallbackUnavailable,
            GpuFallbackReason: string.IsNullOrWhiteSpace(gpuFallbackReason) ? null : SanitizeReportText(gpuFallbackReason),
            CpuBaseClockGhz: cpuBaseClockGhz is > 0.1 ? Math.Round(cpuBaseClockGhz.Value, 2) : null,
            CpuBaseClockPercent: baseClkPct,
            CpuScore: cpuScore,
            AvgGpuWatts: avgGpuWatts,
            PeakGpuWatts: peakGpuWatts,
            GpuPowerLimitWatts: gpuPowerLimitWatts is >= 5.0 ? Math.Round(gpuPowerLimitWatts.Value, 1) : null,
            GpuTgpPercent: tgpPct,
            GpuScore: gpuScore,
            AvgBatteryDischargeWatts: avgBatDisW,
            PeakBatteryDischargeWatts: peakBatDisW,
            BatteryDropWarning: batDropWarn,
            InitialCpuTempC: initialCpu,
            InitialGpuTempC: initialGpu,
            InitialBatteryTempC: initialBatteryTempC,
            AvgGpuTempC: avgGpuTemp,
            ComboScore: comboScore,
            CoolingScore: finalCoolingScore,
            WarmupDurationSeconds: Math.Max(warmupSeconds, measuredWarmupSec),
            SystemProfileName: string.IsNullOrWhiteSpace(systemProfileName) ? null : SanitizeReportText(systemProfileName),
            GpuOcEnabled: gpuOcEnabled,
            GpuCoreOffsetMhz: gpuCoreOffsetMhz,
            GpuMemOffsetMhz: gpuMemOffsetMhz,
            BatteryRecalibrationSuspected: batRecalSuspected,
            VramAllocatedMb: Math.Max(0, vramAllocatedMb),
            VramErrorCount: Math.Max(0, vramErrorCount),
            BenchVersion: CurrentBenchVersion,
            GpuTargetIsDiscrete: gpuTargetIsDiscrete,
            CpuSingleScore: cpuSingleScore,
            CpuMultiScore: cpuMultiScore,
            SingleCoreMopsPerSec: singleCoreMops,
            GpuRenderWidth: Math.Max(0, gpuRenderWidth),
            GpuRenderHeight: Math.Max(0, gpuRenderHeight),
            InterruptedBySuspend: interruptedBySuspend,
            GpuTdrReason: string.IsNullOrWhiteSpace(gpuTdrReason) ? null : SanitizeReportText(gpuTdrReason),
            SettingsChangedDuringTest: settingsChangedDuringTest,
            WarmupAnomalyDetected: warmupAnomalyOverride ?? DetectWarmupThroughputAnomaly(samples, profile),
            MedianGpuClockMhz: measureStats.GpuClockMhz?.Median,
            PeakGpuClockMhz: measureStats.GpuClockMhz?.Max,
            MeasureStats: measureStats,
            GpuClockLimitMhz: Math.Max(0, gpuClockLimitMhz),
            GpuPackageWatts: gpuPackageWatts,
            CpuWarmupDropPercent: cpuWarmupDropPct,
            GpuWarmupDropPercent: gpuWarmupDropPct,
            StartBiosPowerModeRawCode: startBiosPowerModeRawCode);
    }

    internal static string FormatWifiLinkQuality(WifiLinkQualityInfo? info)
    {
        if (info is null)
            return L.T("Wi-Fi линк: нет данных", "Wi-Fi link: unavailable", "Wi-Fi 连接：无数据");
        if (!info.IsRadioOn)
            return L.T("Wi-Fi выключен", "Wi-Fi is off", "Wi-Fi 已关闭");
        if (!info.IsConnected)
            return L.T("Wi-Fi не подключён", "Wi-Fi disconnected", "Wi-Fi 未连接");

        var parts = new List<string>(3);
        if (info.SignalQualityPercent.HasValue)
            parts.Add(L.T($"сигнал {info.SignalQualityPercent.Value}%", $"signal {info.SignalQualityPercent.Value}%", $"信号 {info.SignalQualityPercent.Value}%"));
        if (!string.IsNullOrWhiteSpace(info.BandLabel))
            parts.Add(info.BandLabel);
        if (info.RxRateMbps.HasValue || info.TxRateMbps.HasValue)
            parts.Add($"{info.RxRateMbps?.ToString() ?? "?"}/{info.TxRateMbps?.ToString() ?? "?"} {L.T("Мбит/с", "Mbps", "Mbps")}");
        return parts.Count > 0 ? string.Join(" • ", parts) : L.T("Wi-Fi подключён", "Wi-Fi connected", "Wi-Fi 已连接");
    }

    internal static bool IsSsdReadSpeedSlow(double readMbPerSec, bool isNvme)
        => readMbPerSec > 0 && readMbPerSec < (isNvme ? 150.0 : 80.0);

    internal static string? TryGetDriveLetter(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root))
                return null;
            return root.TrimEnd('\\', '/');
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsFixedDrivePath(string? path, long minFreeBytes = 0)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                return false;
            var di = new DriveInfo(root);
            return di.IsReady
                   && di.DriveType == DriveType.Fixed
                   && (minFreeBytes <= 0 || di.AvailableFreeSpace >= minFreeBytes);
        }
        catch
        {
            return false;
        }
    }

    internal static string ResolveFixedDiskProbeDirectory(
        string? directoryOverride = null,
        bool? isPortableOverride = null,
        string? dataDirOverride = null,
        string? tempDirOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(directoryOverride))
            return directoryOverride;

        const long MinFreeBytes = 128L * 1024L * 1024L;
        bool isPortable = isPortableOverride ?? AppPaths.IsPortable;
        string dataDir = dataDirOverride ?? AppPaths.DataDir;
        string tempDir = tempDirOverride ?? Path.GetTempPath();

        // In portable mode AppPaths.DataDir sits on the USB flash drive; always test an internal fixed disk instead.
        if (!isPortable && IsFixedDrivePath(dataDir, MinFreeBytes))
            return dataDir;

        if (IsFixedDrivePath(tempDir, MinFreeBytes))
            return Path.Combine(tempDir, "MagicTraySsdProbe");

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (IsFixedDrivePath(localAppData, MinFreeBytes))
            return Path.Combine(localAppData, "MagicTray", "SsdProbe");

        string? sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
        if (!string.IsNullOrWhiteSpace(sysRoot) && IsFixedDrivePath(sysRoot, MinFreeBytes))
            return Path.Combine(sysRoot, "MagicTraySsdProbe");

        try
        {
            foreach (var di in DriveInfo.GetDrives())
            {
                if (di.IsReady && di.DriveType == DriveType.Fixed && di.AvailableFreeSpace >= MinFreeBytes)
                    return Path.Combine(di.RootDirectory.FullName, "MagicTraySsdProbe");
            }
        }
        catch { }

        return tempDir;
    }

    internal static bool ResolveIsNvmeForProbeDirectory(
        string probeDir,
        IReadOnlyList<HardwareHealthCheckService.DiskStatus> disks)
    {
        if (disks.Count == 0)
            return false;
        if (disks.Count == 1)
            return disks[0].BusType?.Contains("NVMe", StringComparison.OrdinalIgnoreCase) == true;

        try
        {
            string? driveLetter = TryGetDriveLetter(probeDir);
            if (!string.IsNullOrWhiteSpace(driveLetter))
            {
                string ld = driveLetter.TrimEnd('\\');
                using var partSearcher = new ManagementObjectSearcher(
                    $"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{ld}'}} WHERE AssocClass=Win32_LogicalDiskToPartition");
                foreach (ManagementObject part in partSearcher.Get())
                {
                    using (part)
                    {
                        string partId = part["DeviceID"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(partId))
                            continue;
                        using var driveSearcher = new ManagementObjectSearcher(
                            $"ASSOCIATORS OF {{Win32_DiskPartition.DeviceID='{partId.Replace("'", "\\'")}'}} WHERE AssocClass=Win32_DiskDriveToDiskPartition");
                        foreach (ManagementObject drive in driveSearcher.Get())
                        {
                            using (drive)
                            {
                                string pnp = drive["PNPDeviceID"]?.ToString() ?? "";
                                string iface = drive["InterfaceType"]?.ToString() ?? "";
                                string model = drive["Model"]?.ToString() ?? "";
                                if (pnp.Contains("NVME", StringComparison.OrdinalIgnoreCase)
                                    || iface.Contains("NVME", StringComparison.OrdinalIgnoreCase))
                                    return true;
                                var match = disks.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Model) && model.Contains(d.Model, StringComparison.OrdinalIgnoreCase));
                                if (match is not null)
                                    return match.BusType?.Contains("NVMe", StringComparison.OrdinalIgnoreCase) == true;
                                if (pnp.Contains("SATA", StringComparison.OrdinalIgnoreCase) || iface.Contains("IDE", StringComparison.OrdinalIgnoreCase))
                                    return false;
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return disks.Any(d => d.BusType?.Contains("NVMe", StringComparison.OrdinalIgnoreCase) == true);
    }

    internal static Task<SsdSpeedTestResult> RunQuickSsdReadTestAsync(
        bool isNvme,
        string? directoryOverride = null,
        int testSizeMb = 64,
        CancellationToken ct = default)
        => Task.Run(() =>
        {
            string dir = ResolveFixedDiskProbeDirectory(directoryOverride);
            string? driveLetter = TryGetDriveLetter(dir);
            bool createdProbeDir = !string.IsNullOrWhiteSpace(dir)
                                   && !Directory.Exists(dir)
                                   && dir.EndsWith("SsdProbe", StringComparison.OrdinalIgnoreCase);
            int sizeMb = Math.Clamp(testSizeMb, 4, 128);
            string tempFile = Path.Combine(dir, $"ssd_read_probe_{Guid.NewGuid():N}.bin");
            bool usedBufferedFallback = false;
            try
            {
                Directory.CreateDirectory(dir);
                byte[] buf = new byte[1024 * 1024];
                for (int i = 0; i < buf.Length; i += 4096)
                    buf[i] = (byte)(i / 4096);

                using (var ws = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, buf.Length, FileOptions.WriteThrough))
                {
                    for (int m = 0; m < sizeMb; m++)
                    {
                        ct.ThrowIfCancellationRequested();
                        ws.Write(buf, 0, buf.Length);
                    }
                    ws.Flush(flushToDisk: true);
                }

                // Prefer unbuffered sequential read to avoid RAM cache inflation; fall back cleanly if filesystem rejects it.
                const FileOptions FileFlagNoBuffering = (FileOptions)0x20000000;
                FileStream rs;
                try
                {
                    rs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length, FileFlagNoBuffering | FileOptions.SequentialScan);
                }
                catch
                {
                    usedBufferedFallback = true;
                    rs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length, FileOptions.SequentialScan);
                }

                long totalRead = 0;
                var sw = Stopwatch.StartNew();
                using (rs)
                {
                    while (sw.Elapsed.TotalSeconds < 2.2)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = rs.Read(buf, 0, buf.Length);
                        if (n <= 0)
                            break;
                        totalRead += n;
                    }
                }
                sw.Stop();

                double sec = Math.Max(0.01, sw.Elapsed.TotalSeconds);
                double mbPerSec = Math.Round((totalRead / (1024.0 * 1024.0)) / sec, 1);
                bool slow = IsSsdReadSpeedSlow(mbPerSec, isNvme);
                return new SsdSpeedTestResult(
                    ReadSpeedMbPerSec: mbPerSec,
                    TestedMegabytes: Math.Max(1, (int)Math.Round(totalRead / (1024.0 * 1024.0))),
                    DurationSeconds: Math.Round(sec, 2),
                    IsSlowWarning: slow,
                    SkippedReadOnly: false,
                    Note: null,
                    IsNvmeDrive: isNvme,
                    TestedDriveLetter: driveLetter,
                    UsedBufferedFallback: usedBufferedFallback);
            }
            catch (OperationCanceledException)
            {
                return new SsdSpeedTestResult(0, 0, 0, false, true, L.T("отменён", "cancelled", "已取消"), isNvme, driveLetter);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return new SsdSpeedTestResult(
                    0, 0, 0, false, true,
                    L.T("пропущен (диск недоступен для записи)", "skipped (directory is read-only or unavailable)", "已跳过（目录只读或不可写）"),
                    isNvme,
                    driveLetter);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempFile))
                        File.Delete(tempFile);
                    if (createdProbeDir && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, recursive: false);
                }
                catch { }
            }
        }, ct);

    internal static string FormatSsdSpeedResult(SsdSpeedTestResult res)
    {
        if (res.SkippedReadOnly)
        {
            string drvTag = !string.IsNullOrWhiteSpace(res.TestedDriveLetter) ? $" ({res.TestedDriveLetter})" : "";
            return L.T(
                $"Тест чтения SSD{drvTag}: {res.Note ?? "пропущен"}.",
                $"SSD read test{drvTag}: {res.Note ?? "skipped"}.",
                $"SSD 读取测试{drvTag}：{res.Note ?? "已跳过"}。");
        }

        string kind = res.IsNvmeDrive ? "NVMe" : "SATA/SSD";
        string drivePart = !string.IsNullOrWhiteSpace(res.TestedDriveLetter) ? $", {res.TestedDriveLetter}" : "";
        string cachePart = res.UsedBufferedFallback
            ? L.T(" (кэш ОС)", " (OS cache)", "（系统缓存）")
            : "";
        string warn = res.IsSlowWarning
            ? L.T(" — ⚠ аномально низкая скорость, проверьте здоровье SSD/режим шины", " — ⚠ unusually slow, check SSD health/bus mode", " — ⚠ 速度偏低，请检查硬盘健康与接口模式")
            : L.T(" — норма", " — OK", " — 正常");
        return L.T(
            $"Чтение SSD ({kind}{drivePart}): {res.ReadSpeedMbPerSec:0.0} МБ/с{cachePart} ({res.TestedMegabytes} МБ за {res.DurationSeconds:0.0} с){warn}",
            $"SSD read ({kind}{drivePart}): {res.ReadSpeedMbPerSec:0.0} MB/s{cachePart} ({res.TestedMegabytes} MB in {res.DurationSeconds:0.0}s){warn}",
            $"SSD 读取 ({kind}{drivePart})：{res.ReadSpeedMbPerSec:0.0} MB/s{cachePart}（{res.DurationSeconds:0.0} 秒读取 {res.TestedMegabytes} MB）{warn}");
    }

    internal static (double? DropPct, double? DropWh) ComputeBatteryRunDrop(
        bool onAcPower,
        int? batStartPct,
        int? batEndPct,
        int? batStartMwh,
        int? batEndMwh,
        int? batFullMwh,
        double? avgDischargeWatts,
        double totalElapsedSeconds)
    {
        if (onAcPower)
            return (null, null);

        double? dropWh = null;
        bool hasValidMwhDelta = batStartMwh is >= 0 && batEndMwh is >= 0 && batStartMwh.Value >= batEndMwh.Value;
        if (hasValidMwhDelta)
        {
            dropWh = (batStartMwh!.Value - batEndMwh!.Value) / 1000.0;
        }
        else if (avgDischargeWatts is > 0.1 && totalElapsedSeconds > 0.0)
        {
            dropWh = avgDischargeWatts.Value * totalElapsedSeconds / 3600.0;
        }
        else if (batStartPct.HasValue && batEndPct.HasValue && batFullMwh is > 0)
        {
            int pctDiff = Math.Max(0, batStartPct.Value - batEndPct.Value);
            dropWh = (pctDiff / 100.0) * (batFullMwh.Value / 1000.0);
        }

        double? dropPct = null;
        if (hasValidMwhDelta && batFullMwh is > 0)
        {
            dropPct = (batStartMwh!.Value - batEndMwh!.Value) * 100.0 / batFullMwh.Value;
        }
        else if (batStartPct.HasValue && batEndPct.HasValue)
        {
            dropPct = Math.Max(0, batStartPct.Value - batEndPct.Value);
        }
        else if (dropWh.HasValue && batFullMwh is > 0)
        {
            dropPct = dropWh.Value * 1000.0 * 100.0 / batFullMwh.Value;
        }

        return (
            dropPct.HasValue ? Math.Round(dropPct.Value, 1, MidpointRounding.AwayFromZero) : null,
            dropWh.HasValue ? Math.Round(dropWh.Value, 2, MidpointRounding.AwayFromZero) : null);
    }

    internal static string FormatPowerSourceForReport(
        bool onAcPower,
        double? batteryDropPct,
        double? batteryDropWh,
        string? chargerPowerNote)
    {
        if (onAcPower)
        {
            string ac = L.T("Сеть (AC)", "AC Power", "插电 (AC)");
            return string.IsNullOrWhiteSpace(chargerPowerNote) ? ac : $"{ac} • {chargerPowerNote.Trim()}";
        }

        string bat = L.T("Батарея", "Battery", "电池");
        var loss = new List<string>(2);
        if (batteryDropPct is > 0.0)
            loss.Add(string.Create(CultureInfo.InvariantCulture, $"−{batteryDropPct.Value:0.0}%"));
        if (batteryDropWh is > 0.0)
            loss.Add(string.Create(CultureInfo.InvariantCulture, $"{batteryDropWh.Value:0.00} {L.T("Вт·ч", "Wh", "Wh")}"));
        return loss.Count > 0 ? $"{bat} ({string.Join(" / ", loss)})" : bat;
    }

    internal static string FormatDisplayOutputLabel(string? displayOutput)
    {
        if (string.IsNullOrWhiteSpace(displayOutput))
            return L.T("не определён", "unknown", "未知");
        string loc = FormatDisplayOutputLocalized(displayOutput);
        return string.IsNullOrWhiteSpace(loc) ? displayOutput.Trim() : loc;
    }

    internal static bool EvaluateBatteryStressDropWarning(bool onAcPower, int? batteryDeltaPercent, int durationSeconds)
    {
        if (onAcPower || !batteryDeltaPercent.HasValue || durationSeconds <= 0)
            return false;
        int drop = -batteryDeltaPercent.Value;
        if (drop < 4)
            return false;
        if (durationSeconds <= 60 && drop >= 4)
            return true;
        if (durationSeconds <= 120 && drop >= 7)
            return true;
        double ratePerMin = drop / (durationSeconds / 60.0);
        return ratePerMin >= 5.0;
    }

    internal static string? FormatBatteryStressDropSummary(ThermalLoadTestResult tr)
    {
        if (tr.OnAcPower)
            return null;
        if (!tr.AvgBatteryDischargeWatts.HasValue && !tr.BatteryDeltaPercent.HasValue)
            return null;

        var parts = new List<string>(2);
        if (tr.AvgBatteryDischargeWatts.HasValue)
        {
            string wText = tr.PeakBatteryDischargeWatts.HasValue && tr.PeakBatteryDischargeWatts.Value > tr.AvgBatteryDischargeWatts.Value + 0.5
                ? $"{tr.AvgBatteryDischargeWatts.Value:0.0} / {tr.PeakBatteryDischargeWatts.Value:0.0} W"
                : $"{tr.AvgBatteryDischargeWatts.Value:0.0} W";
            parts.Add(L.T($"разряд {wText}", $"draw {wText}", $"放电 {wText}"));
        }
        if (tr.BatteryDeltaPercent is { } d && d < 0)
            parts.Add($"{d}%");

        string core = L.T($"АКБ под нагрузкой: {string.Join(" • ", parts)}", $"Battery under load: {string.Join(" • ", parts)}", $"负载下电池：{string.Join(" • ", parts)}");
        return tr.BatteryDropWarning
            ? core + L.T(" — ⚠ резкая просадка заряда, возможна деградация ячеек", " — ⚠ rapid charge drop, cell wear likely", " — ⚠ 掉电过快，可能存在电芯老化")
            : core;
    }

    internal static string FormatCoolingVerdict(ThermalLoadTestResult tr) => tr.Verdict switch
    {
        CoolingVerdict.Excellent => L.T(
            "✓ Отличное охлаждение — уверенный запас по температуре",
            "✓ Excellent cooling — solid thermal headroom",
            "✓ 散热优秀 — 温度余量充足"),
        CoolingVerdict.Normal => IsHealthyHighPowerThermalCeiling(tr)
            ? L.T(
                "✓ Штатный тепловой потолок Turbo (стабильная мощность без просадки — охлаждение справляется)",
                "✓ Normal Turbo thermal ceiling (steady power without throttling — cooling is healthy)",
                "✓ 正常睿频温度上限（功耗稳定无降频，散热工作正常）")
            : L.T(
                "✓ Нормальное охлаждение (штатная работа под нагрузкой)",
                "✓ Normal cooling performance under load",
                "✓ 散热正常（满载表现符合预期）"),
        CoolingVerdict.ThermalThrottling => L.T(
            "⚠ Признаки перегрева / троттлинга — возможна пыль или высохшая термопаста",
            "⚠ Thermal throttling detected — dust or aged thermal paste likely",
            "⚠ 检测到降频 / 过热迹象 — 可能存在积灰或硅脂老化"),
        CoolingVerdict.OverheatAutoStop => L.T(
            "⛔ Автоостановка по перегреву (критическая температура CPU / dGPU / АКБ)",
            "⛔ Thermal auto-stop triggered (critical CPU / dGPU / battery temperature)",
            "⛔ 触发过热自动保护（CPU / 独显 / 电池达到临界温度）"),
        CoolingVerdict.InterruptedBySuspend => L.T(
            "⛔ Тест прерван уходом системы в сон (возможен перегрев, закрытие крышки или таймаут питания) — результат не засчитан",
            "⛔ Test aborted because the system entered sleep (possible overheat, lid close, or power timeout) — result not counted",
            "⛔ 系统进入休眠导致测试中断（可能因过热、合盖或电源超时）— 本次结果无效"),
        CoolingVerdict.GpuTdrDetected => L.T(
            $"⛔ Произошёл сброс видеодрайвера (TDR) под нагрузкой{(!string.IsNullOrWhiteSpace(tr.GpuTdrReason) ? $" ({tr.GpuTdrReason})" : "")} — проверьте перегрев GPU, нестабильный разгон или драйвер",
            $"⛔ GPU driver reset (TDR) occurred under load{(!string.IsNullOrWhiteSpace(tr.GpuTdrReason) ? $" ({tr.GpuTdrReason})" : "")} — check GPU temperatures, unstable overclock, or graphics driver",
            $"⛔ 负载下发生显卡驱动重置 (TDR){(!string.IsNullOrWhiteSpace(tr.GpuTdrReason) ? $"（{tr.GpuTdrReason}）" : "")} — 请检查显卡温度、不稳定超频或驱动程序"),
        CoolingVerdict.VramErrorsDetected => L.T(
            "⚠ Обнаружены ошибки видеопамяти (VRAM) — снизьте разгон памяти GPU или проверьте охлаждение чипов памяти",
            "⚠ Video memory (VRAM) errors detected — reduce GPU memory overclock or inspect VRAM chip cooling",
            "⚠ 检测到显存 (VRAM) 错误 — 请降低 GPU 显存超频或检查显存颗粒散热"),
        CoolingVerdict.FanAnomaly => tr.FansNotSpinningUnderLoad
            ? L.T("⛔ Аномалия кулеров: обороты не выросли под высокой нагрузкой", "⛔ Fan anomaly: fans stayed idle under heavy load", "⛔ 风扇异常：高负载下转速未拉升")
            : L.T("⛔ Аномалия кулеров: один из вентиляторов не раскручивается", "⛔ Fan anomaly: one fan is stalled while the other spins fast", "⛔ 风扇异常：单侧风扇停转"),
        CoolingVerdict.WeakCharger => L.T(
            "⚠ Слабый блок питания или износ разъёма: разряд АКБ при работе от сети",
            "⚠ Weak charger or adapter issue: battery drained while plugged in",
            "⚠ 电源功率不足或适配器异常：插电满载时电池掉电"),
        _ => tr.GpuFallbackUnavailable && !string.IsNullOrWhiteSpace(tr.GpuFallbackReason)
            ? $"ℹ {tr.GpuFallbackReason}"
            : L.T("Оценка недоступна (недостаточно данных датчиков)", "Verdict unavailable (insufficient sensor data)", "评估不可用（传感器数据不足）")
    };

    internal static (int TotalMb, int ChunkMb, int ChunkCount) ComputeQuickRamPlan(long availablePhysicalMb, int? overrideSizeMb = null)
    {
        if (overrideSizeMb.HasValue)
        {
            int clamped = Math.Clamp(overrideSizeMb.Value, 8, 512);
            if (clamped < 16)
                return (clamped, clamped, 1);
            int chunks = Math.Max(1, clamped / 16);
            return (chunks * 16, 16, chunks);
        }

        int targetMb = availablePhysicalMb < 512
            ? 128
            : Math.Clamp((int)(availablePhysicalMb / 6), 256, 512);
        int count = Math.Max(1, targetMb / 16);
        return (count * 16, 16, count);
    }

    /// <summary>
    /// Быстрый безопасный тест ОЗУ: выделяет и удерживает пул 256–512 МБ (чанки по 16 МБ) одновременно,
    /// чтобы гарантированно вытеснить L3-кэш процессора и проверить физическую DRAM двумя инверсными проходами.
    /// </summary>
    internal static Task<RamQuickTestResult> RunQuickRamTestAsync(int? overrideSizeMb = null, CancellationToken ct = default)
        => Task.Run(() =>
        {
            long availMb = 1024;
            if (!overrideSizeMb.HasValue)
            {
                try
                {
                    var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                    if (GlobalMemoryStatusEx(ref mem) && mem.ullAvailPhys > 0)
                        availMb = (long)(mem.ullAvailPhys / (1024UL * 1024UL));
                }
                catch { }
            }

            var (_, chunkMb, targetChunkCount) = ComputeQuickRamPlan(availMb, overrideSizeMb);
            int ulongsPerChunk = chunkMb * 1024 * 1024 / sizeof(ulong);
            var chunks = new List<ulong[]>(targetChunkCount);

            try
            {
                for (int b = 0; b < targetChunkCount; b++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        chunks.Add(new ulong[ulongsPerChunk]);
                    }
                    catch (OutOfMemoryException) when (chunks.Count > 0)
                    {
                        break;
                    }
                }

                int testedMb = chunks.Count * chunkMb;
                int errors = 0;
                var sw = Stopwatch.StartNew();

                // Проход 1 (0x5555...): сначала записываем весь пул (вытесняет L3), затем сверяем все чанки из DRAM.
                for (int b = 0; b < chunks.Count; b++)
                {
                    ct.ThrowIfCancellationRequested();
                    ulong[] buf = chunks[b];
                    ulong seed = (ulong)b * 0x9E3779B97F4A7C15UL;
                    for (int i = 0; i < buf.Length; i++)
                        buf[i] = 0x5555555555555555UL ^ seed ^ (ulong)i;
                }
                for (int b = 0; b < chunks.Count; b++)
                {
                    ct.ThrowIfCancellationRequested();
                    ulong[] buf = chunks[b];
                    ulong seed = (ulong)b * 0x9E3779B97F4A7C15UL;
                    for (int i = 0; i < buf.Length; i++)
                    {
                        if (buf[i] != (0x5555555555555555UL ^ seed ^ (ulong)i))
                            errors++;
                    }
                }

                // Проход 2 (0xAAAA...): инверсная запись всего пула и повторная проверка из физической DRAM.
                for (int b = 0; b < chunks.Count; b++)
                {
                    ct.ThrowIfCancellationRequested();
                    ulong[] buf = chunks[b];
                    ulong seed = (ulong)b * 0x9E3779B97F4A7C15UL;
                    for (int i = 0; i < buf.Length; i++)
                        buf[i] = 0xAAAAAAAAAAAAAAAAUL ^ seed ^ (ulong)i;
                }
                for (int b = 0; b < chunks.Count; b++)
                {
                    ct.ThrowIfCancellationRequested();
                    ulong[] buf = chunks[b];
                    ulong seed = (ulong)b * 0x9E3779B97F4A7C15UL;
                    for (int i = 0; i < buf.Length; i++)
                    {
                        if (buf[i] != (0xAAAAAAAAAAAAAAAAUL ^ seed ^ (ulong)i))
                            errors++;
                    }
                }

                double elapsed = Math.Max(0.01, sw.Elapsed.TotalSeconds);
                // 2 прохода × (запись + чтение) = 4 × testedMb
                double totalGb = (testedMb * 4.0) / 1024.0;
                return new RamQuickTestResult(testedMb, errors, totalGb / elapsed, elapsed, errors == 0);
            }
            finally
            {
                chunks.Clear();
            }
        }, ct);

    /// <summary>
    /// Генерирует 16-bit PCM stereo WAV в памяти (без временных файлов) для проверки левого/правого динамика.
    /// </summary>
    internal static byte[] BuildStereoTestWav(bool leftChannel, bool rightChannel, double freqHz = 523.25, int durationMs = 520)
    {
        const int sampleRate = 44100;
        const short channels = 2;
        const short bitsPerSample = 16;
        int totalSamples = Math.Max(1, sampleRate * durationMs / 1000);
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        int dataBytes = totalSamples * blockAlign;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        WriteWavHeader(bw, channels, sampleRate, bitsPerSample, dataBytes);

        int fadeSamples = Math.Min(totalSamples / 6, sampleRate / 40);
        for (int i = 0; i < totalSamples; i++)
        {
            double env = 1.0;
            if (i < fadeSamples) env = (double)i / fadeSamples;
            else if (i > totalSamples - fadeSamples) env = (double)(totalSamples - i) / fadeSamples;

            double t = (double)i / sampleRate;
            short sample = (short)Math.Clamp(Math.Sin(2.0 * Math.PI * freqHz * t) * env * 12000.0, short.MinValue, short.MaxValue);
            bw.Write(leftChannel ? sample : (short)0);
            bw.Write(rightChannel ? sample : (short)0);
        }

        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Генерирует логарифмический частотный свип (stereo WAV) для проверки хрипа и дребезга динамиков.
    /// </summary>
    internal static byte[] BuildSweepTestWav(double startHz = 150.0, double endHz = 2200.0, int durationMs = 2000)
    {
        const int sampleRate = 44100;
        const short channels = 2;
        const short bitsPerSample = 16;
        double durSec = Math.Max(0.2, durationMs / 1000.0);
        int totalSamples = Math.Max(1, (int)(sampleRate * durSec));
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        int dataBytes = totalSamples * blockAlign;

        double k = Math.Max(1.01, endHz / Math.Max(20.0, startHz));
        double lnK = Math.Log(k);

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        WriteWavHeader(bw, channels, sampleRate, bitsPerSample, dataBytes);

        int fadeSamples = Math.Min(totalSamples / 8, sampleRate / 25);
        for (int i = 0; i < totalSamples; i++)
        {
            double env = 1.0;
            if (i < fadeSamples) env = (double)i / fadeSamples;
            else if (i > totalSamples - fadeSamples) env = (double)(totalSamples - i) / fadeSamples;

            double t = (double)i / sampleRate;
            double phase = 2.0 * Math.PI * startHz * durSec / lnK * (Math.Pow(k, t / durSec) - 1.0);
            short sample = (short)Math.Clamp(Math.Sin(phase) * env * 11500.0, short.MinValue, short.MaxValue);
            bw.Write(sample);
            bw.Write(sample);
        }

        bw.Flush();
        return ms.ToArray();
    }

    private static void WriteWavHeader(BinaryWriter bw, short channels, int sampleRate, short bitsPerSample, int dataBytes)
    {
        int byteRate = sampleRate * channels * (bitsPerSample / 8);
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
    }

    /// <summary>
    /// Короткая запись с микрофона в память через winmm.dll (без временных файлов) для проверки звука.
    /// </summary>
    internal static async Task<byte[]?> RecordMicLoopbackWavAsync(int durationMs = 3000, CancellationToken ct = default)
    {
        durationMs = Math.Clamp(durationMs, 500, 6000);
        const int sampleRate = 44100;
        const short channels = 1;
        const short bitsPerSample = 16;
        int byteCount = (int)(sampleRate * channels * (bitsPerSample / 8) * (durationMs / 1000.0));

        byte[] pcm = new byte[byteCount];
        GCHandle pin = GCHandle.Alloc(pcm, GCHandleType.Pinned);
        IntPtr hwi = IntPtr.Zero;
        WAVEHDR hdr = default;
        bool prepared = false;

        try
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = (ushort)channels,
                nSamplesPerSec = sampleRate,
                wBitsPerSample = (ushort)bitsPerSample,
                nBlockAlign = (ushort)(channels * (bitsPerSample / 8)),
                nAvgBytesPerSec = (uint)(sampleRate * channels * (bitsPerSample / 8)),
                cbSize = 0
            };

            if (waveInOpen(out hwi, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, CallbackNull) != 0 || hwi == IntPtr.Zero)
                return null;

            hdr = new WAVEHDR
            {
                lpData = pin.AddrOfPinnedObject(),
                dwBufferLength = (uint)pcm.Length
            };
            uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
            if (waveInPrepareHeader(hwi, ref hdr, hdrSize) != 0)
                return null;
            prepared = true;

            if (waveInAddBuffer(hwi, ref hdr, hdrSize) != 0)
                return null;
            if (waveInStart(hwi) != 0)
                return null;

            await Task.Delay(durationMs, ct).ConfigureAwait(false);
            _ = waveInStop(hwi);
            _ = waveInReset(hwi);

            int recorded = (int)Math.Clamp(hdr.dwBytesRecorded, 0u, (uint)pcm.Length);
            if (recorded < 400)
                recorded = pcm.Length;

            using var ms = new MemoryStream(44 + recorded);
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
            WriteWavHeader(bw, channels, sampleRate, bitsPerSample, recorded);
            bw.Write(pcm, 0, recorded);
            bw.Flush();
            return ms.ToArray();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hwi != IntPtr.Zero)
            {
                try { _ = waveInStop(hwi); } catch { }
                try { _ = waveInReset(hwi); } catch { }
                if (prepared)
                {
                    try { _ = waveInUnprepareHeader(hwi, ref hdr, (uint)Marshal.SizeOf<WAVEHDR>()); } catch { }
                }
                try { _ = waveInClose(hwi); } catch { }
            }
            if (pin.IsAllocated)
                pin.Free();
        }
    }

    // ---------- B6: 3-слотовый эталон охлаждения, контроль условий и перекрёстная диагностика ----------

    internal static ThermalBaselineSlot ResolveBaselineSlot(ThermalLoadProfile profile) => profile switch
    {
        ThermalLoadProfile.GpuD3d11 => ThermalBaselineSlot.Gpu,
        ThermalLoadProfile.CpuAndGpu => ThermalBaselineSlot.CpuAndGpu,
        _ => ThermalBaselineSlot.Cpu
    };

    internal static string FormatBaselineSlotLabel(ThermalBaselineSlot slot) => slot switch
    {
        ThermalBaselineSlot.Gpu => "GPU",
        ThermalBaselineSlot.CpuAndGpu => "CPU + GPU",
        _ => "CPU"
    };

    internal static string ResolvePowerModeKey(
        bool hasHonorWmi,
        bool supportsHonorWinModes,
        HonorBiosPowerMode? honorFiveMode,
        bool honorHunterActive,
        bool honorPerformanceActive,
        string? windowsOverlayLabel,
        string? activePowerPlanName,
        bool isHuaweiDevice = false)
    {
        if (hasHonorWmi)
        {
            string baseModeKey = isHuaweiDevice ? "Balanced" : "Smart";
            if (supportsHonorWinModes && honorFiveMode.HasValue)
            {
                return honorFiveMode.Value switch
                {
                    HonorBiosPowerMode.UltimateHunter => "Ultimate HUNTER",
                    HonorBiosPowerMode.Hunter => "HUNTER",
                    HonorBiosPowerMode.Performance => "Performance",
                    HonorBiosPowerMode.SilentPerformance => "Silent Performance",
                    HonorBiosPowerMode.Custom => "Custom",
                    _ => baseModeKey
                };
            }
            if (honorHunterActive)
                return "HUNTER";
            return honorPerformanceActive ? "Performance" : baseModeKey;
        }

        // Non-HONOR laptops (ASUS, Lenovo, MSI, Dell, HP, Acer, generic Windows):
        // Never emit HONOR's "Smart" label — use the active non-default power plan (e.g. Turbo, High Performance, Power Saver)
        // or the Windows 11 Power Mode overlay (Best Performance / Balanced / Power Efficiency).
        string? canonicalPlan = NormalizeCanonicalPowerPlanName(activePowerPlanName);
        if (!string.IsNullOrWhiteSpace(canonicalPlan)
            && !canonicalPlan.Equals("Balanced", StringComparison.OrdinalIgnoreCase))
        {
            return canonicalPlan;
        }
        if (!string.IsNullOrWhiteSpace(activePowerPlanName))
        {
            string trimmed = SanitizeReportText(activePowerPlanName).Trim();
            bool isDefaultBalanced = trimmed.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("сбалансир", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("平衡", StringComparison.Ordinal)
                || trimmed.Equals("Custom", StringComparison.OrdinalIgnoreCase);
            if (!isDefaultBalanced && trimmed.Length >= 2)
                return trimmed.Length > 36 ? trimmed[..36].TrimEnd() : trimmed;
        }

        return windowsOverlayLabel switch
        {
            "BestPerformance" => "Best Performance",
            "BestPowerEfficiency" => "Power Efficiency",
            _ => "Balanced"
        };
    }

    internal static string CaptureCurrentPowerModeKey()
    {
        try
        {
            var cap = HardwareCapabilities.Current;
            if (cap.HasHonorWmi)
            {
                HonorBiosPowerMode? fiveMode = cap.SupportsHonorWinModes
                    ? BiosPowerModeController.GetCurrentMode(isFiveMode: true)
                    : null;
                return ResolvePowerModeKey(
                    hasHonorWmi: true,
                    supportsHonorWinModes: cap.SupportsHonorWinModes,
                    honorFiveMode: fiveMode,
                    honorHunterActive: HardwareSettings.HunterModeActive,
                    honorPerformanceActive: HardwareSettings.PerformanceModeActive,
                    windowsOverlayLabel: null,
                    activePowerPlanName: null,
                    isHuaweiDevice: cap.IsHuaweiDevice);
            }

            string overlay = GpuController.GetActivePowerOverlayLabel();
            string? planName = ResolvePowerPlanName(GpuController.GetActivePowerSchemeGuid());
            return ResolvePowerModeKey(
                hasHonorWmi: false,
                supportsHonorWinModes: false,
                honorFiveMode: null,
                honorHunterActive: false,
                honorPerformanceActive: false,
                windowsOverlayLabel: overlay,
                activePowerPlanName: planName);
        }
        catch
        {
            var cap = HardwareCapabilities.Current;
            return cap.HasHonorWmi && !cap.IsHuaweiDevice ? "Smart" : "Balanced";
        }
    }

    internal static string NormalizePowerModeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        string trimmed = raw.Trim();
        string s = trimmed.ToLowerInvariant();

        // Preserve specific cross-brand and 5-mode keys before broad HONOR substring matching.
        if (s.Contains("ultimate") && s.Contains("hunter"))
            return "Ultimate HUNTER";
        if ((s.Contains("silent") && s.Contains("perf")) || s.Contains("тихая произв"))
            return "Silent Performance";
        if (s is "best performance" or "bestperformance")
            return "Best Performance";
        if (s is "high performance" or "высокая производительность")
            return "High Performance";
        if (s is "ultimate performance" or "максимальная производительность")
            return "Ultimate Performance";
        if (s is "power efficiency" or "best power efficiency" or "bestpowerefficiency")
            return "Power Efficiency";
        if (s is "power saver" or "powersave" or "powersaver" or "экономия энергии" or "节能")
            return "Power Saver";
        if (s is "balanced" or "сбалансированный" or "сбалансированная" or "平衡")
            return "Balanced";
        if (s is "turbo" or "турбо")
            return "Turbo";

        if (s.Contains("hunter") || s.Contains("игров") || s.Contains("狂暴"))
            return "HUNTER";
        if (s is "performance" or "производительный" or "произв." or "性能")
            return "Performance";
        if (s is "quiet" or "тихий" or "安静")
            return "Quiet";
        if (s is "smart" or "умный" or "智能")
            return "Smart";

        // Preserve custom OEM power mode names (e.g. "Legion Performance", "ROG Turbo", "Extreme Performance").
        return trimmed;
    }

    internal static string FormatPowerModeLabel(string? raw) => NormalizePowerModeKey(raw) switch
    {
        "Ultimate HUNTER" => "Ultimate HUNTER",
        "HUNTER" => "HUNTER",
        "Performance" => L.T("Производительный", "Performance", "性能"),
        "Silent Performance" => L.T("Тихая произв.", "Silent Performance", "静音性能"),
        "Best Performance" => L.T("Макс. произв. (Win)", "Best Performance", "最佳性能"),
        "High Performance" => L.T("Высокая произв.", "High Performance", "高性能"),
        "Ultimate Performance" => L.T("Макс. произв.", "Ultimate Performance", "卓越性能"),
        "Balanced" => L.T("Сбалансированный", "Balanced", "平衡"),
        "Power Efficiency" => L.T("Энергоэффективность", "Power Efficiency", "最佳能效"),
        "Power Saver" => L.T("Экономия энергии", "Power Saver", "节能"),
        "Quiet" => L.T("Тихий", "Quiet", "安静"),
        "Smart" => L.T("Умный", "Smart", "智能"),
        { Length: > 0 } other => other,
        _ => L.T("не указан", "unspecified", "未指定")
    };

    private static string FormatPowerSourceText(bool onAc, string? modeKey)
    {
        string acText = onAc
            ? L.T("от сети", "on AC", "插电")
            : L.T("от батареи", "on battery", "电池");
        string norm = NormalizePowerModeKey(modeKey);
        return string.IsNullOrEmpty(norm)
            ? acText
            : $"{FormatPowerModeLabel(norm)} ({acText})";
    }

    internal static ThermalBaselineStore LoadThermalBaselineStore(string? pathOverride = null)
    {
        try
        {
            string path = pathOverride ?? BaselinePath;
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(path, static s => !string.IsNullOrWhiteSpace(s));
            if (string.IsNullOrWhiteSpace(json))
                return new ThermalBaselineStore();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            bool isMultiSlot = root.ValueKind == JsonValueKind.Object
                && (root.TryGetProperty("FormatVersion", out _)
                    || root.TryGetProperty("Cpu", out _)
                    || root.TryGetProperty("Gpu", out _)
                    || root.TryGetProperty("CpuAndGpu", out _));

            if (isMultiSlot)
                return JsonSerializer.Deserialize<ThermalBaselineStore>(json) ?? new ThermalBaselineStore();

            // Soft migration from legacy single-slot thermal_baseline.json into CPU slot.
            var legacy = JsonSerializer.Deserialize<ThermalBaselineRecord>(json);
            var store = new ThermalBaselineStore();
            if (legacy is not null)
                store.SetSlot(ResolveBaselineSlot(legacy.LoadProfile), legacy);
            return store;
        }
        catch
        {
            return new ThermalBaselineStore();
        }
    }

    internal static void SaveThermalBaselineStore(ThermalBaselineStore store, string? pathOverride = null)
    {
        try
        {
            string path = pathOverride ?? BaselinePath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            store.FormatVersion = 3;
            string json = JsonSerializer.Serialize(store, new JsonSerializerOptions { WriteIndented = true });
            AtomicFileWriter.WriteAllTextAtomic(path, json);
        }
        catch (Exception ex)
        {
            AppLog.Error("Thermal baseline store save failed", ex);
        }
    }

    internal static ThermalBaselineRecord? LoadThermalBaseline(string? pathOverride = null)
        => LoadThermalBaselineStore(pathOverride).Cpu;

    internal static ThermalBaselineRecord? LoadThermalBaseline(ThermalBaselineSlot slot, string? pathOverride = null)
        => LoadThermalBaselineStore(pathOverride).GetSlot(slot);

    internal static void SaveThermalBaseline(ThermalBaselineRecord record, string? pathOverride = null)
        => SaveThermalBaselineSlot(ResolveBaselineSlot(record.LoadProfile), record, pathOverride);

    internal static void SaveThermalBaselineSlot(ThermalBaselineSlot slot, ThermalBaselineRecord record, string? pathOverride = null)
    {
        var store = LoadThermalBaselineStore(pathOverride);
        store.SetSlot(slot, record);
        SaveThermalBaselineStore(store, pathOverride);
    }

    internal static bool DeleteThermalBaselineSlot(ThermalBaselineSlot slot, string? pathOverride = null)
    {
        var store = LoadThermalBaselineStore(pathOverride);
        if (store.GetSlot(slot) is null)
            return false;
        store.SetSlot(slot, null);
        SaveThermalBaselineStore(store, pathOverride);
        return true;
    }

    internal static bool ClearAllThermalBaselines(string? pathOverride = null)
    {
        var store = LoadThermalBaselineStore(pathOverride);
        if (store.Cpu is null && store.Gpu is null && store.CpuAndGpu is null)
            return false;
        store.Cpu = null;
        store.Gpu = null;
        store.CpuAndGpu = null;
        SaveThermalBaselineStore(store, pathOverride);
        return true;
    }

    internal const string BenchmarkHistoryFileName = "benchmark_history.json";
    private const int MaxBenchmarkHistoryEntries = 50;

    internal static string GetBenchmarkHistoryPath(string? pathOverride = null)
        => pathOverride ?? AppPaths.GetDataFile(BenchmarkHistoryFileName);

    internal static List<BenchmarkHistoryEntry> LoadBenchmarkHistory(string? pathOverride = null)
    {
        string path = GetBenchmarkHistoryPath(pathOverride);
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(path, s => !string.IsNullOrWhiteSpace(s));
            if (string.IsNullOrWhiteSpace(json))
                return [];
            var list = JsonSerializer.Deserialize<List<BenchmarkHistoryEntry>>(json);
            if (list is null)
                return [];
            return list
                .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Id))
                .OrderByDescending(e => e.CapturedAtUtc)
                .Take(MaxBenchmarkHistoryEntries)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark history load failed", ex);
            return [];
        }
    }

    internal static void SaveBenchmarkHistory(IReadOnlyList<BenchmarkHistoryEntry> entries, string? pathOverride = null)
    {
        try
        {
            string path = GetBenchmarkHistoryPath(pathOverride);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            var trimmed = entries
                .OrderByDescending(e => e.CapturedAtUtc)
                .Take(MaxBenchmarkHistoryEntries)
                .ToList();
            string json = JsonSerializer.Serialize(trimmed, new JsonSerializerOptions { WriteIndented = true });
            AtomicFileWriter.WriteAllTextAtomic(path, json);
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark history save failed", ex);
        }
    }

    private static readonly JsonSerializerOptions HistoryIntegrityJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Вычисляет HMAC-SHA256 по ВСЕМУ сериализованному содержимому записи истории (кроме локальной заметки Note и самой подписи),
    /// чтобы ручная правка любого поля телеметрии, частот, ватт, лимитов или паспорта в benchmark_history.json немедленно снимала верификацию.
    /// </summary>
    internal static string? ComputeHistoryEntryIntegritySig(BenchmarkHistoryEntry e, string? hmacKeyOverride = null)
    {
        string? key = string.IsNullOrWhiteSpace(hmacKeyOverride) ? GetEmbeddedLeaderboardHmacKey() : hmacKeyOverride;
        if (string.IsNullOrWhiteSpace(key))
            return null;
        string canonical = JsonSerializer.Serialize(e with { Note = null, IntegritySig = null }, HistoryIntegrityJsonOptions);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
    }

    internal static bool VerifyHistoryEntryIntegritySig(BenchmarkHistoryEntry e, string? hmacKeyOverride = null)
    {
        if (string.IsNullOrWhiteSpace(e.IntegritySig))
            return false;
        string? expected = ComputeHistoryEntryIntegritySig(e, hmacKeyOverride);
        if (string.IsNullOrWhiteSpace(expected))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(e.IntegritySig.Trim().ToLowerInvariant()),
            Encoding.ASCII.GetBytes(expected));
    }

    internal static BenchmarkHistoryEntry CreateHistoryEntryFromResult(
        ThermalLoadTestResult tr,
        string modelHint,
        LaptopCheckupSnapshot? snapshot = null)
    {
        bool ocEnabled = tr.GpuOcEnabled || tr.GpuCoreOffsetMhz != 0 || tr.GpuMemOffsetMhz != 0;
        bool isCpuStage = tr.LoadProfile != ThermalLoadProfile.GpuD3d11;
        bool isGpuStage = tr.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        int? maxFan = (tr.Fan1MaxRpm, tr.Fan2MaxRpm) switch
        {
            (int f1, int f2) => Math.Max(f1, f2),
            (int f1, null) => f1,
            (null, int f2) => f2,
            _ => null
        };
        var rawEntry = new BenchmarkHistoryEntry(
            Id: Guid.NewGuid().ToString("N")[..12],
            CapturedAtUtc: DateTime.UtcNow,
            ModelHint: SanitizeHardwareIdentity(modelHint),
            Slot: ResolveBaselineSlot(tr.LoadProfile),
            LoadProfile: tr.LoadProfile,
            IsDiscreteGpu: tr.GpuTargetIsDiscrete == true,
            DurationSeconds: tr.DurationSeconds,
            CpuSingleScore: tr.CpuSingleScore,
            CpuMultiScore: tr.CpuMultiScore,
            CpuScore: tr.CpuScore,
            GpuScore: tr.GpuScore,
            ComboScore: tr.CpuScore is > 0 && tr.GpuScore is > 0 ? tr.ComboScore : null,
            CoolingScore: tr.CoolingScore,
            PeakCpuTempC: tr.PeakCpuTempC,
            SustainedCpuTempC: tr.MeasureStats?.CpuTempC?.Median ?? tr.SustainedCpuTempC,
            PeakGpuTempC: tr.PeakGpuTempC,
            AvgGpuTempC: tr.MeasureStats?.GpuTempC?.Median ?? tr.AvgGpuTempC,
            SustainedCpuWatts: tr.SustainedCpuWatts,
            AvgGpuWatts: tr.AvgGpuWatts,
            SustainedCpuGhz: tr.MeasureStats?.CpuClockGhz?.Median ?? tr.SustainedCpuGhz,
            CoolDownDropC: tr.CoolDownDropC,
            OnAcPower: tr.OnAcPower,
            PowerModeLabel: NormalizePowerModeKey(tr.PowerModeLabel),
            VerdictLabel: FormatCoolingVerdict(tr),
            MedianGpuClockMhz: tr.MedianGpuClockMhz ?? tr.MeasureStats?.GpuClockMhz?.Median,
            GpuOcEnabled: isGpuStage && ocEnabled,
            GpuOcLabel: isGpuStage && ocEnabled ? $"{tr.GpuCoreOffsetMhz:+0;-0;0}/{tr.GpuMemOffsetMhz:+0;-0;0} MHz" : null,
            PresetLabel: ResolveLeaderboardPresetName(tr) ?? (tr.LoadProfile == ThermalLoadProfile.SingleCore ? "SingleCore" : $"{tr.DurationSeconds}s"),
            Note: null,
            CpuTurboBoostMode: tr.CpuTurboBoostMode,
            CpuMaxFreqMhz: tr.CpuMaxFreqMhz,
            CpuMaxThrottlePercent: tr.CpuMaxThrottlePercent,
            CpuEppPercent: tr.CpuEppPercent,
            GpuClockLimitMhz: isGpuStage ? tr.GpuClockLimitMhz : 0,
            GpuCoreOffsetMhz: isGpuStage ? tr.GpuCoreOffsetMhz : 0,
            GpuMemOffsetMhz: isGpuStage ? tr.GpuMemOffsetMhz : 0,
            BenchVersion: tr.BenchVersion > 0 ? tr.BenchVersion : CurrentBenchVersion,
            PeakCpuWatts: tr.MeasureStats?.CpuPowerWatts?.Max ?? tr.PeakCpuWatts,
            PeakCpuGhz: tr.MeasureStats?.CpuClockGhz?.Max ?? tr.PeakCpuGhz,
            PeakGpuWatts: tr.MeasureStats?.GpuPowerWatts?.Max ?? tr.PeakGpuWatts,
            PeakGpuClockMhz: tr.PeakGpuClockMhz ?? tr.MeasureStats?.GpuClockMhz?.Max,
            GpuTotalVramMb: isGpuStage ? tr.GpuTotalVramMb : 0,
            DisplayOutput: tr.DisplayOutput ?? snapshot?.DisplayOutput,
            CpuStabilityPercent: isCpuStage && tr.LoadProfile != ThermalLoadProfile.SingleCore ? ComputeStabilityPercent(tr.ThroughputDropPercent) : null,
            GpuStabilityPercent: isGpuStage ? ComputeStabilityPercent(tr.GpuThroughputDropPercent) : null,
            FanMaxRpm: maxFan,
            CpuName: snapshot is not null ? SanitizeHardwareIdentity(snapshot.CpuName) : null,
            GpuAdapterName: !string.IsNullOrWhiteSpace(tr.GpuAdapterName) ? SanitizeHardwareIdentity(tr.GpuAdapterName) : null,
            RamSummary: snapshot is not null ? SanitizeReportText(snapshot.RamSummary) : null,
            GpuSharedVramMb: isGpuStage ? tr.GpuSharedVramMb : 0,
            InitialCpuTempC: tr.InitialCpuTempC,
            InitialGpuTempC: tr.InitialGpuTempC,
            GpuPowerLimitWatts: isGpuStage ? tr.GpuPowerLimitWatts : null,
            SystemFamily: snapshot is not null ? NormalizeSmbiosLabel(snapshot.SystemFamily) : null,
            PowerPlanName: tr.PowerPlanName ?? snapshot?.PowerPlanName,
            GpuDriverVersion: tr.GpuDriverVersion,
            ChargerPowerNote: tr.ChargerPowerNote ?? snapshot?.ChargerPowerNote,
            BatteryDropPct: tr.BatteryDropPct,
            BatteryDropWh: tr.BatteryDropWh,
            VramAllocatedMb: isGpuStage ? tr.VramAllocatedMb : 0,
            VramErrorCount: isGpuStage ? tr.VramErrorCount : 0,
            ExtendedPassport: snapshot?.ExtendedPassport,
            GpuPackageWatts: isGpuStage && tr.GpuTargetIsDiscrete == false ? tr.GpuPackageWatts : null,
            OnboardDgpu: ResolveOnboardDgpuInfo(isGpuStage && tr.GpuTargetIsDiscrete == true, snapshot).Name,
            OnboardDgpuState: ResolveOnboardDgpuInfo(isGpuStage && tr.GpuTargetIsDiscrete == true, snapshot).State,
            IgpuPowerMode: tr.IgpuPowerMode ?? snapshot?.IgpuPowerMode,
            CoolingScope: tr.LoadProfile switch
            {
                ThermalLoadProfile.CpuAndGpu => tr.CoolingScore.HasValue ? "combined" : null,
                ThermalLoadProfile.GpuD3d11 => tr.CoolingScore.HasValue ? "gpu" : null,
                ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => tr.CoolingScore.HasValue ? "cpu" : null,
                _ => null
            },
            CombinedCoolingScore: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? tr.CoolingScore : null,
            CoolDownCpuC: tr.LoadProfile is ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light ? tr.CoolDownDropC : null,
            CoolDownGpuC: tr.LoadProfile == ThermalLoadProfile.GpuD3d11 ? tr.CoolDownDropC : null,
            Fan1MaxRpm: tr.Fan1MaxRpm,
            Fan2MaxRpm: tr.Fan2MaxRpm,
            FanPwmMaxPct: tr.FanPwmMaxPercent,
            CpuBaseGhz: isCpuStage && tr.CpuBaseClockGhz is > 0.1 ? Math.Round(tr.CpuBaseClockGhz.Value, 2, MidpointRounding.AwayFromZero) : null,
            CpuWarmupDropPct: isCpuStage && tr.LoadProfile != ThermalLoadProfile.SingleCore ? tr.CpuWarmupDropPercent : null,
            GpuWarmupDropPct: isGpuStage ? tr.GpuWarmupDropPercent : null,
            CoolingFlags: CollectCoolingFlags(tr),
            ComboCpuMedianC: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? (tr.MeasureStats?.CpuTempC?.Median ?? tr.SustainedCpuTempC) : null,
            ComboGpuMedianC: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? (tr.MeasureStats?.GpuTempC?.Median ?? tr.AvgGpuTempC) : null,
            ComboCpuAvgW: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu && tr.SustainedCpuWatts is > 0.1 ? Math.Round(tr.SustainedCpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null,
            ComboGpuAvgW: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu && tr.AvgGpuWatts is > 0.1 ? Math.Round(tr.AvgGpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null,
            ComboStabilityPct: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? ComputeStabilityPercent(Math.Max(tr.ThroughputDropPercent ?? 0.0, tr.GpuThroughputDropPercent ?? 0.0)) : null,
            ComboCoolDownC: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? tr.CoolDownDropC : null,
            AppVersion: GetAppVersionThreePart());
        return rawEntry with { IntegritySig = ComputeHistoryEntryIntegritySig(rawEntry) };
    }

    internal static BenchmarkHistoryEntry CreateComboHistoryEntry(
        ThermalLoadTestResult? cpuScRun,
        ThermalLoadTestResult cpuMcRun,
        ThermalLoadTestResult gpuRun,
        string modelHint,
        LaptopCheckupSnapshot? snapshot = null,
        ThermalLoadTestResult? comboRun = null)
    {
        int? sc = cpuScRun?.CpuSingleScore ?? cpuMcRun.CpuSingleScore;
        int? mc = cpuMcRun.CpuMultiScore ?? cpuMcRun.CpuScore;
        int? compCpu = ComputeCompositeCpuScore(sc, mc);
        int? gpuScore = gpuRun.GpuScore;
        int? comboScore = ComputeOverallPerformanceScore(sc, mc, gpuScore);
        int? cooling = CombineCoolingScores(cpuMcRun.CoolingScore, gpuRun.CoolingScore);
        int? fan1Max = new[] { cpuMcRun.Fan1MaxRpm, gpuRun.Fan1MaxRpm, comboRun?.Fan1MaxRpm }
            .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Max();
        int? fan2Max = new[] { cpuMcRun.Fan2MaxRpm, gpuRun.Fan2MaxRpm, comboRun?.Fan2MaxRpm }
            .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Max();
        int? maxFan = Math.Max(fan1Max.Value, fan2Max.Value) is > 0 and var mf ? mf : null;
        int? maxPwm = new[] { cpuMcRun.FanPwmMaxPercent, gpuRun.FanPwmMaxPercent, comboRun?.FanPwmMaxPercent }
            .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(-1).Max();
        int? coolDrop = (cpuMcRun.CoolDownDropC, gpuRun.CoolDownDropC) switch
        {
            (int d1, int d2) => Math.Max(d1, d2),
            (int d1, null) => d1,
            (null, int d2) => d2,
            _ => null
        };
        bool comboCompleted = comboRun is not null && comboRun.CompletedFullDuration && !IsCriticalThermalFailure(comboRun);
        double? comboDropRaw = comboCompleted && (comboRun!.ThroughputDropPercent.HasValue || comboRun.GpuThroughputDropPercent.HasValue)
            ? Math.Max(comboRun.ThroughputDropPercent ?? 0.0, comboRun.GpuThroughputDropPercent ?? 0.0)
            : null;
        bool ocEnabled = gpuRun.GpuOcEnabled || gpuRun.GpuCoreOffsetMhz != 0 || gpuRun.GpuMemOffsetMhz != 0;
        var worstVerdictRun = SelectWorstCoolingVerdictRun(cpuMcRun, gpuRun, comboRun) ?? cpuMcRun;
        string verdict = FormatCoolingVerdict(worstVerdictRun);

        var rawComboEntry = new BenchmarkHistoryEntry(
            Id: Guid.NewGuid().ToString("N")[..12],
            CapturedAtUtc: DateTime.UtcNow,
            ModelHint: SanitizeHardwareIdentity(modelHint),
            Slot: ThermalBaselineSlot.CpuAndGpu,
            LoadProfile: ThermalLoadProfile.CpuAndGpu,
            IsDiscreteGpu: gpuRun.GpuTargetIsDiscrete == true,
            DurationSeconds: Math.Max(cpuMcRun.DurationSeconds, gpuRun.DurationSeconds),
            CpuSingleScore: sc,
            CpuMultiScore: mc,
            CpuScore: compCpu,
            GpuScore: gpuScore,
            ComboScore: comboScore,
            CoolingScore: cooling,
            PeakCpuTempC: cpuMcRun.PeakCpuTempC,
            SustainedCpuTempC: cpuMcRun.MeasureStats?.CpuTempC?.Median ?? cpuMcRun.SustainedCpuTempC,
            PeakGpuTempC: gpuRun.PeakGpuTempC,
            AvgGpuTempC: gpuRun.MeasureStats?.GpuTempC?.Median ?? gpuRun.AvgGpuTempC,
            SustainedCpuWatts: cpuMcRun.SustainedCpuWatts,
            AvgGpuWatts: gpuRun.AvgGpuWatts,
            SustainedCpuGhz: cpuMcRun.MeasureStats?.CpuClockGhz?.Median ?? cpuMcRun.SustainedCpuGhz,
            CoolDownDropC: coolDrop,
            OnAcPower: cpuMcRun.OnAcPower && gpuRun.OnAcPower,
            PowerModeLabel: NormalizePowerModeKey(gpuRun.PowerModeLabel ?? cpuMcRun.PowerModeLabel),
            VerdictLabel: verdict,
            MedianGpuClockMhz: gpuRun.MedianGpuClockMhz ?? gpuRun.MeasureStats?.GpuClockMhz?.Median,
            GpuOcEnabled: ocEnabled,
            GpuOcLabel: ocEnabled ? $"{gpuRun.GpuCoreOffsetMhz:+0;-0;0}/{gpuRun.GpuMemOffsetMhz:+0;-0;0} MHz" : null,
            PresetLabel: ResolveLeaderboardPresetName(gpuRun) ?? ResolveLeaderboardPresetName(cpuMcRun) ?? $"{gpuRun.DurationSeconds}s",
            Note: null,
            CpuTurboBoostMode: cpuMcRun.CpuTurboBoostMode,
            CpuMaxFreqMhz: cpuMcRun.CpuMaxFreqMhz,
            CpuMaxThrottlePercent: cpuMcRun.CpuMaxThrottlePercent,
            CpuEppPercent: cpuMcRun.CpuEppPercent,
            GpuClockLimitMhz: gpuRun.GpuClockLimitMhz,
            GpuCoreOffsetMhz: gpuRun.GpuCoreOffsetMhz,
            GpuMemOffsetMhz: gpuRun.GpuMemOffsetMhz,
            BenchVersion: gpuRun.BenchVersion > 0 ? gpuRun.BenchVersion : CurrentBenchVersion,
            PeakCpuWatts: cpuMcRun.MeasureStats?.CpuPowerWatts?.Max ?? cpuMcRun.PeakCpuWatts,
            PeakCpuGhz: cpuMcRun.MeasureStats?.CpuClockGhz?.Max ?? cpuMcRun.PeakCpuGhz,
            PeakGpuWatts: gpuRun.MeasureStats?.GpuPowerWatts?.Max ?? gpuRun.PeakGpuWatts,
            PeakGpuClockMhz: gpuRun.PeakGpuClockMhz ?? gpuRun.MeasureStats?.GpuClockMhz?.Max,
            GpuTotalVramMb: gpuRun.GpuTotalVramMb,
            DisplayOutput: gpuRun.DisplayOutput ?? cpuMcRun.DisplayOutput ?? snapshot?.DisplayOutput,
            CpuStabilityPercent: ComputeStabilityPercent(cpuMcRun.ThroughputDropPercent),
            GpuStabilityPercent: ComputeStabilityPercent(gpuRun.GpuThroughputDropPercent),
            FanMaxRpm: maxFan,
            CpuName: snapshot is not null ? SanitizeHardwareIdentity(snapshot.CpuName) : null,
            GpuAdapterName: !string.IsNullOrWhiteSpace(gpuRun.GpuAdapterName) ? SanitizeHardwareIdentity(gpuRun.GpuAdapterName) : null,
            RamSummary: snapshot is not null ? SanitizeReportText(snapshot.RamSummary) : null,
            GpuSharedVramMb: gpuRun.GpuSharedVramMb,
            InitialCpuTempC: cpuMcRun.InitialCpuTempC,
            InitialGpuTempC: gpuRun.InitialGpuTempC,
            GpuPowerLimitWatts: gpuRun.GpuPowerLimitWatts,
            SystemFamily: snapshot is not null ? NormalizeSmbiosLabel(snapshot.SystemFamily) : null,
            PowerPlanName: cpuMcRun.PowerPlanName ?? gpuRun.PowerPlanName ?? snapshot?.PowerPlanName,
            GpuDriverVersion: gpuRun.GpuDriverVersion,
            ChargerPowerNote: gpuRun.ChargerPowerNote ?? cpuMcRun.ChargerPowerNote ?? snapshot?.ChargerPowerNote,
            BatteryDropPct: gpuRun.BatteryDropPct ?? cpuMcRun.BatteryDropPct,
            BatteryDropWh: gpuRun.BatteryDropWh ?? cpuMcRun.BatteryDropWh,
            VramAllocatedMb: gpuRun.VramAllocatedMb,
            VramErrorCount: Math.Max(gpuRun.VramErrorCount, comboRun?.VramErrorCount ?? 0),
            ExtendedPassport: snapshot?.ExtendedPassport,
            GpuPackageWatts: gpuRun.GpuTargetIsDiscrete == false ? gpuRun.GpuPackageWatts : null,
            OnboardDgpu: ResolveOnboardDgpuInfo(gpuRun.GpuTargetIsDiscrete == true, snapshot).Name,
            OnboardDgpuState: ResolveOnboardDgpuInfo(gpuRun.GpuTargetIsDiscrete == true, snapshot).State,
            IgpuPowerMode: gpuRun.IgpuPowerMode ?? cpuMcRun.IgpuPowerMode ?? snapshot?.IgpuPowerMode,
            CoolingScope: cooling.HasValue ? "split" : null,
            CombinedCoolingScore: comboCompleted ? comboRun!.CoolingScore : null,
            CoolDownCpuC: cpuMcRun.CoolDownDropC,
            CoolDownGpuC: gpuRun.CoolDownDropC,
            Fan1MaxRpm: fan1Max > 0 ? fan1Max : null,
            Fan2MaxRpm: fan2Max > 0 ? fan2Max : null,
            FanPwmMaxPct: maxPwm >= 0 ? maxPwm : null,
            CpuBaseGhz: cpuMcRun.CpuBaseClockGhz is > 0.1 ? Math.Round(cpuMcRun.CpuBaseClockGhz.Value, 2, MidpointRounding.AwayFromZero) : null,
            CpuWarmupDropPct: cpuMcRun.CpuWarmupDropPercent,
            GpuWarmupDropPct: gpuRun.GpuWarmupDropPercent,
            CoolingFlags: CollectCoolingFlags(cpuMcRun, gpuRun, comboRun),
            ComboCpuMedianC: comboCompleted ? (comboRun!.MeasureStats?.CpuTempC?.Median ?? comboRun.SustainedCpuTempC) : null,
            ComboGpuMedianC: comboCompleted ? (comboRun!.MeasureStats?.GpuTempC?.Median ?? comboRun.AvgGpuTempC) : null,
            ComboCpuAvgW: comboCompleted && comboRun!.SustainedCpuWatts is > 0.1 ? Math.Round(comboRun.SustainedCpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null,
            ComboGpuAvgW: comboCompleted && comboRun!.AvgGpuWatts is > 0.1 ? Math.Round(comboRun.AvgGpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null,
            ComboStabilityPct: ComputeStabilityPercent(comboDropRaw),
            ComboCoolDownC: comboCompleted ? comboRun!.CoolDownDropC : null,
            AppVersion: GetAppVersionThreePart());
        return rawComboEntry with { IntegritySig = ComputeHistoryEntryIntegritySig(rawComboEntry) };
    }

    internal static BenchmarkHistoryEntry? RecordCompletedRunAndAutoBaseline(
        ThermalLoadTestResult tr,
        string modelHint,
        out bool autoSavedBaseline,
        string? historyPathOverride = null,
        string? baselinePathOverride = null,
        LaptopCheckupSnapshot? snapshot = null)
    {
        autoSavedBaseline = false;
        if (!CanRecordBenchmarkHistory(tr))
            return null;

        var entry = CreateHistoryEntryFromResult(tr, modelHint, snapshot);
        try
        {
            var history = LoadBenchmarkHistory(historyPathOverride);
            history.Insert(0, entry);
            SaveBenchmarkHistory(history, historyPathOverride);

            if (CanSaveThermalBaseline(tr))
            {
                var slot = ResolveBaselineSlot(tr.LoadProfile);
                var store = LoadThermalBaselineStore(baselinePathOverride);
                if (store.GetSlot(slot) is null)
                {
                    var rec = CreateBaselineRecordFromResult(tr, modelHint) with { SourceHistoryId = entry.Id };
                    store.SetSlot(slot, rec);
                    SaveThermalBaselineStore(store, baselinePathOverride);
                    autoSavedBaseline = true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark history/baseline persistence failed", ex);
        }

        return entry;
    }

    internal static BenchmarkHistoryEntry? RecordCompletedComboAndAutoBaselines(
        ThermalLoadTestResult? cpuScRun,
        ThermalLoadTestResult cpuMcRun,
        ThermalLoadTestResult gpuRun,
        string modelHint,
        out bool autoSavedAnyBaseline,
        string? historyPathOverride = null,
        string? baselinePathOverride = null,
        LaptopCheckupSnapshot? snapshot = null,
        ThermalLoadTestResult? comboRun = null)
    {
        autoSavedAnyBaseline = false;
        if (!CanRecordBenchmarkHistory(cpuMcRun) || !CanRecordBenchmarkHistory(gpuRun))
            return null;
        // Anti-cheat: refuse to forge a unified "split" combo entry if AC/Battery, BIOS mode, preset, or limits changed between stages.
        if (!AreSlotsCompatibleForSplit(cpuMcRun, gpuRun))
            return null;
        if (cpuScRun is not null && (!CanRecordBenchmarkHistory(cpuScRun) || !AreSlotsCompatibleForSplit(cpuScRun, cpuMcRun, comparePreset: false)))
            cpuScRun = null;
        // Preserve hardware faults on Stage 4 (ThermalAutoStopped / GpuDeviceRemovedTdr) so the saved history entry
        // carries the fault flag and CANNOT bypass leaderboard eligibility or overwrite baselines.
        bool comboFaulted = comboRun is not null && (comboRun.ThermalAutoStopped || comboRun.GpuDeviceRemovedTdr);
        if (comboRun is not null && !comboFaulted
            && (!CanRecordBenchmarkHistory(comboRun)
                || !AreSlotsCompatibleForSplit(cpuMcRun, comboRun)
                || !AreSlotsCompatibleForSplit(gpuRun, comboRun)))
        {
            comboRun = null;
        }

        var entry = CreateComboHistoryEntry(cpuScRun, cpuMcRun, gpuRun, modelHint, snapshot, comboRun);
        try
        {
            var history = LoadBenchmarkHistory(historyPathOverride);
            history.Insert(0, entry);
            SaveBenchmarkHistory(history, historyPathOverride);

            if (!comboFaulted)
            {
                var store = LoadThermalBaselineStore(baselinePathOverride);
                bool dirty = false;
                if (CanSaveThermalBaseline(cpuMcRun))
                {
                    var existingCpu = store.GetSlot(ThermalBaselineSlot.Cpu);
                    if (existingCpu is null)
                    {
                        var mergedCpu = cpuScRun?.CpuSingleScore is > 0
                            ? cpuMcRun with { CpuSingleScore = cpuScRun.CpuSingleScore, CpuScore = ComputeCompositeCpuScore(cpuScRun.CpuSingleScore, cpuMcRun.CpuMultiScore) }
                            : cpuMcRun;
                        store.SetSlot(ThermalBaselineSlot.Cpu, CreateBaselineRecordFromResult(mergedCpu, modelHint) with { SourceHistoryId = entry.Id });
                        dirty = true;
                    }
                    else if (existingCpu.CpuSingleScore is null && cpuScRun?.CpuSingleScore is > 0)
                    {
                        store.SetSlot(ThermalBaselineSlot.Cpu, existingCpu with
                        {
                            CpuSingleScore = cpuScRun.CpuSingleScore,
                            CpuScore = ComputeCompositeCpuScore(cpuScRun.CpuSingleScore, existingCpu.CpuMultiScore ?? cpuMcRun.CpuMultiScore)
                        });
                        dirty = true;
                    }
                }
                if (CanSaveThermalBaseline(gpuRun) && store.GetSlot(ThermalBaselineSlot.Gpu) is null)
                {
                    store.SetSlot(ThermalBaselineSlot.Gpu, CreateBaselineRecordFromResult(gpuRun, modelHint) with { SourceHistoryId = entry.Id });
                    dirty = true;
                }
                var existingCombo = store.GetSlot(ThermalBaselineSlot.CpuAndGpu);
                if (comboRun is not null && CanSaveThermalBaseline(comboRun))
                {
                    var freshComboRec = CreateBaselineRecordFromHistoryEntry(entry) with
                    {
                        CombinedCoolingScore = comboRun.CoolingScore,
                        ComboCpuAvgW = entry.ComboCpuAvgW,
                        ComboGpuAvgW = entry.ComboGpuAvgW,
                        ComboCpuMedianC = entry.ComboCpuMedianC,
                        ComboGpuMedianC = entry.ComboGpuMedianC
                    };
                    if (existingCombo is null)
                    {
                        store.SetSlot(ThermalBaselineSlot.CpuAndGpu, freshComboRec);
                        dirty = true;
                    }
                    else if (AreBaselineRecordsCompatibleForMerge(existingCombo, freshComboRec)
                        && (existingCombo.CombinedCoolingScore is null
                            || (existingCombo.ComboCpuAvgW is null && entry.ComboCpuAvgW.HasValue)
                            || (existingCombo.ComboCpuMedianC is null && entry.ComboCpuMedianC.HasValue)))
                    {
                        // Preserve existing Performance Combo baseline metrics & SourceHistoryId; attach Stage 4 metrics only under matching conditions.
                        store.SetSlot(ThermalBaselineSlot.CpuAndGpu, existingCombo with
                        {
                            CombinedCoolingScore = existingCombo.CombinedCoolingScore ?? comboRun.CoolingScore,
                            ComboCpuAvgW = existingCombo.ComboCpuAvgW ?? entry.ComboCpuAvgW,
                            ComboGpuAvgW = existingCombo.ComboGpuAvgW ?? entry.ComboGpuAvgW,
                            ComboCpuMedianC = existingCombo.ComboCpuMedianC ?? entry.ComboCpuMedianC,
                            ComboGpuMedianC = existingCombo.ComboGpuMedianC ?? entry.ComboGpuMedianC,
                            CoolingScope = existingCombo.CoolingScope ?? entry.CoolingScope
                        });
                        dirty = true;
                    }
                }
                else if (entry.ComboScore is > 0)
                {
                    var freshComboRec = CreateBaselineRecordFromHistoryEntry(entry);
                    if (existingCombo is null)
                    {
                        store.SetSlot(ThermalBaselineSlot.CpuAndGpu, freshComboRec);
                        dirty = true;
                    }
                    else if (existingCombo.ComboScore is null && AreBaselineRecordsCompatibleForMerge(existingCombo, freshComboRec))
                    {
                        // Earlier 3-stage Cooling Combo under matching conditions had no SC/ComboScore; fill performance metrics while keeping Stage 4 telemetry.
                        store.SetSlot(ThermalBaselineSlot.CpuAndGpu, freshComboRec with
                        {
                            CombinedCoolingScore = existingCombo.CombinedCoolingScore,
                            ComboCpuAvgW = existingCombo.ComboCpuAvgW,
                            ComboGpuAvgW = existingCombo.ComboGpuAvgW,
                            ComboCpuMedianC = existingCombo.ComboCpuMedianC,
                            ComboGpuMedianC = existingCombo.ComboGpuMedianC
                        });
                        dirty = true;
                    }
                }
                if (dirty)
                {
                    SaveThermalBaselineStore(store, baselinePathOverride);
                    autoSavedAnyBaseline = true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Benchmark combo history/baseline persistence failed", ex);
        }

        return entry;
    }

    internal static bool IsHistoryEntryCurrentBaseline(BenchmarkHistoryEntry e, ThermalBaselineStore? store)
    {
        if (store is null)
            return false;

        static bool MatchesRecord(ThermalBaselineRecord? rec, BenchmarkHistoryEntry entry)
        {
            if (rec is null)
                return false;
            if (!string.IsNullOrWhiteSpace(rec.SourceHistoryId))
                return string.Equals(rec.SourceHistoryId, entry.Id, StringComparison.OrdinalIgnoreCase);
            if (Math.Abs((rec.SavedAtUtc - entry.CapturedAtUtc).TotalSeconds) > 5.0)
                return false;
            if (rec.LoadProfile == ThermalLoadProfile.GpuD3d11 && entry.GpuScore.HasValue)
                return rec.GpuScore == entry.GpuScore;
            if (rec.LoadProfile != ThermalLoadProfile.GpuD3d11 && entry.CpuMultiScore.HasValue)
                return rec.CpuMultiScore == entry.CpuMultiScore;
            return false;
        }

        return MatchesRecord(store.Cpu, e) || MatchesRecord(store.Gpu, e) || MatchesRecord(store.CpuAndGpu, e);
    }

    internal static bool IsHistoryEntryEligibleForLeaderboard(BenchmarkHistoryEntry e)
    {
        if (e.LoadProfile == ThermalLoadProfile.SingleCore)
            return false;
        if (e.CoolingFlags is { Length: > 0 } flags
            && flags.Any(f => string.Equals(f, "thermal_autostop", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(f, "gpu_tdr", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        // In signed official builds, reject tampered or pre-v1.7.6 history entries lacking valid integrity signature.
        if (!string.IsNullOrWhiteSpace(GetEmbeddedLeaderboardHmacKey()))
        {
            if (string.IsNullOrWhiteSpace(e.AppVersion) || !VerifyHistoryEntryIntegritySig(e))
                return false;
        }
        bool validPreset = string.Equals(e.PresetLabel, "Standard", StringComparison.OrdinalIgnoreCase)
            || string.Equals(e.PresetLabel, "Deep", StringComparison.OrdinalIgnoreCase)
            || e.DurationSeconds >= 105;
        bool hasScore = e.ComboScore is > 0
            || e.CpuMultiScore is > 0
            || e.CpuScore is > 0
            || e.GpuScore is > 0
            || (e.CoolingScope == "combined" && (e.CombinedCoolingScore is not null || e.CoolingScore is not null));
        return validPreset && hasScore;
    }

    internal static bool DeleteBenchmarkHistoryEntry(string entryId, string? pathOverride = null)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return false;
        var history = LoadBenchmarkHistory(pathOverride);
        int removed = history.RemoveAll(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
            return false;
        SaveBenchmarkHistory(history, pathOverride);
        return true;
    }

    internal static bool ClearBenchmarkHistory(string? pathOverride = null)
    {
        var history = LoadBenchmarkHistory(pathOverride);
        if (history.Count == 0)
            return false;
        SaveBenchmarkHistory([], pathOverride);
        return true;
    }

    internal static int? ResolvePrimaryScoreForHistory(BenchmarkHistoryEntry e) => e.LoadProfile switch
    {
        ThermalLoadProfile.SingleCore => e.CpuSingleScore ?? e.CpuScore,
        ThermalLoadProfile.GpuD3d11 => e.GpuScore,
        ThermalLoadProfile.CpuAndGpu => e.ComboScore ?? e.CoolingScore,
        _ => e.CpuMultiScore ?? e.CpuScore
    };

    internal static int? ResolvePeakTempForHistory(BenchmarkHistoryEntry e)
    {
        if (e.LoadProfile == ThermalLoadProfile.GpuD3d11)
            return e.PeakGpuTempC ?? e.PeakCpuTempC;
        if (e.LoadProfile == ThermalLoadProfile.CpuAndGpu)
        {
            if (e.PeakCpuTempC.HasValue && e.PeakGpuTempC.HasValue)
                return Math.Max(e.PeakCpuTempC.Value, e.PeakGpuTempC.Value);
            return e.PeakCpuTempC ?? e.PeakGpuTempC;
        }
        return e.PeakCpuTempC;
    }

    internal static double? ResolvePowerWattsForHistory(BenchmarkHistoryEntry e)
    {
        if (e.LoadProfile == ThermalLoadProfile.GpuD3d11)
            return ResolveEffectiveGpuWattsForEfficiency(e.IsDiscreteGpu, e.AvgGpuWatts, e.GpuPackageWatts);
        if (e.LoadProfile == ThermalLoadProfile.CpuAndGpu)
            return ComputeSustainedCombinedWatts(e.IsDiscreteGpu, e.ComboCpuAvgW, e.ComboGpuAvgW);
        return e.SustainedCpuWatts;
    }

    internal static string FormatHistoryModeShort(BenchmarkHistoryEntry e) => e.LoadProfile switch
    {
        ThermalLoadProfile.SingleCore => "CPU SC",
        ThermalLoadProfile.GpuD3d11 => e.IsDiscreteGpu ? "dGPU" : "iGPU",
        ThermalLoadProfile.CpuAndGpu => e.ComboScore is > 0
            ? (e.IsDiscreteGpu ? L.T("Комбо (dGPU)", "Combo (dGPU)", "组合 (dGPU)") : L.T("Комбо (iGPU)", "Combo (iGPU)", "组合 (iGPU)"))
            : (e.IsDiscreteGpu ? "CPU+dGPU" : "CPU+iGPU"),
        _ => "CPU MC"
    };

    internal static List<BenchmarkHistoryEntry> FilterAndSortBenchmarkHistory(
        IReadOnlyList<BenchmarkHistoryEntry> source,
        BenchmarkHistoryModeFilter modeFilter,
        BenchmarkHistoryConditionFilter conditionFilter,
        BenchmarkHistorySortColumn sortColumn = BenchmarkHistorySortColumn.Date,
        bool descending = true)
    {
        IEnumerable<BenchmarkHistoryEntry> q = source;

        q = modeFilter switch
        {
            BenchmarkHistoryModeFilter.SingleCore => q.Where(e => e.LoadProfile == ThermalLoadProfile.SingleCore),
            BenchmarkHistoryModeFilter.MultiCore => q.Where(e => e.LoadProfile is ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light),
            BenchmarkHistoryModeFilter.DiscreteGpu => q.Where(e => e.LoadProfile == ThermalLoadProfile.GpuD3d11 && e.IsDiscreteGpu),
            BenchmarkHistoryModeFilter.IntegratedGpu => q.Where(e => e.LoadProfile == ThermalLoadProfile.GpuD3d11 && !e.IsDiscreteGpu),
            BenchmarkHistoryModeFilter.CpuAndGpu => q.Where(e => e.LoadProfile == ThermalLoadProfile.CpuAndGpu),
            _ => q
        };

        q = conditionFilter switch
        {
            BenchmarkHistoryConditionFilter.AcOnly => q.Where(e => e.OnAcPower),
            BenchmarkHistoryConditionFilter.BatteryOnly => q.Where(e => !e.OnAcPower),
            BenchmarkHistoryConditionFilter.StockOnly => q.Where(e => !e.GpuOcEnabled),
            BenchmarkHistoryConditionFilter.OcOnly => q.Where(e => e.GpuOcEnabled),
            _ => q
        };

        static int CompareNullableDouble(double? a, double? b, bool desc)
        {
            if (!a.HasValue && !b.HasValue) return 0;
            if (!a.HasValue) return 1;  // nulls always last
            if (!b.HasValue) return -1;
            int cmp = a.Value.CompareTo(b.Value);
            return desc ? -cmp : cmp;
        }

        static int CompareNullableInt(int? a, int? b, bool desc)
            => CompareNullableDouble(a, b, desc);

        var list = q.ToList();
        list.Sort((a, b) =>
        {
            int cmp = sortColumn switch
            {
                BenchmarkHistorySortColumn.Mode => (descending ? -1 : 1) * string.Compare(FormatHistoryModeShort(a), FormatHistoryModeShort(b), StringComparison.OrdinalIgnoreCase),
                BenchmarkHistorySortColumn.Score => CompareNullableInt(ResolvePrimaryScoreForHistory(a), ResolvePrimaryScoreForHistory(b), descending),
                BenchmarkHistorySortColumn.CoolingScore => CompareNullableInt(a.CoolingScore, b.CoolingScore, descending),
                BenchmarkHistorySortColumn.PeakTemp => CompareNullableInt(ResolvePeakTempForHistory(a), ResolvePeakTempForHistory(b), descending),
                BenchmarkHistorySortColumn.PowerWatts => CompareNullableDouble(ResolvePowerWattsForHistory(a), ResolvePowerWattsForHistory(b), descending),
                _ => (descending ? -1 : 1) * a.CapturedAtUtc.CompareTo(b.CapturedAtUtc)
            };
            if (cmp != 0)
                return cmp;
            return b.CapturedAtUtc.CompareTo(a.CapturedAtUtc);
        });
        return list;
    }

    internal static string SanitizeHistoryNote(
        string? rawNote,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rawNote))
            return string.Empty;
        string cleaned = SanitizeReportText(rawNote, userNameOverride, machineNameOverride)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        return cleaned.Length > 60 ? cleaned[..60].TrimEnd() : cleaned;
    }

    internal static bool UpdateBenchmarkHistoryNote(
        string entryId,
        string? rawNote,
        string? pathOverride = null,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return false;
        var history = LoadBenchmarkHistory(pathOverride);
        int idx = history.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
            return false;
        string sanitized = SanitizeHistoryNote(rawNote, userNameOverride, machineNameOverride);
        history[idx] = history[idx] with { Note = sanitized.Length == 0 ? null : sanitized };
        SaveBenchmarkHistory(history, pathOverride);
        return true;
    }

    internal static ThermalBaselineRecord CreateBaselineRecordFromHistoryEntry(BenchmarkHistoryEntry e)
        => new(
            SavedAtUtc: e.CapturedAtUtc,
            ModelHint: e.ModelHint,
            LoadDurationSeconds: e.DurationSeconds,
            IdleCpuTempC: null,
            PeakCpuTempC: e.PeakCpuTempC ?? 0,
            RamPeakTempC: null,
            Fan1MaxRpm: null,
            Fan2MaxRpm: null,
            OnAcPower: e.OnAcPower,
            SustainedCpuTempC: e.SustainedCpuTempC,
            CoolDownDropC: e.CoolDownDropC,
            AvgCpuWatts: e.SustainedCpuWatts,
            LoadProfile: e.LoadProfile,
            CpuScore: e.CpuScore,
            GpuScore: e.GpuScore,
            PowerModeLabel: NormalizePowerModeKey(e.PowerModeLabel),
            PeakGpuTempC: e.PeakGpuTempC,
            AvgGpuWatts: e.AvgGpuWatts,
            AvgGpuTempC: e.AvgGpuTempC,
            SustainedCpuGhz: e.SustainedCpuGhz,
            ComboScore: e.ComboScore,
            CoolingScore: e.CoolingScore,
            GpuOcEnabled: e.GpuOcEnabled,
            CpuSingleScore: e.CpuSingleScore,
            CpuMultiScore: e.CpuMultiScore,
            MedianGpuClockMhz: e.MedianGpuClockMhz,
            GpuTargetIsDiscrete: e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu ? e.IsDiscreteGpu : null,
            SourceHistoryId: e.Id,
            CombinedCoolingScore: e.CombinedCoolingScore ?? (e.CoolingScope == "combined" ? e.CoolingScore : null),
            ComboCpuAvgW: e.ComboCpuAvgW,
            ComboGpuAvgW: e.ComboGpuAvgW,
            ComboCpuMedianC: e.ComboCpuMedianC,
            ComboGpuMedianC: e.ComboGpuMedianC,
            CoolingScope: e.CoolingScope);

    internal static bool IsCompositeComboBaseline(ThermalBaselineRecord baseline)
        => baseline.LoadProfile == ThermalLoadProfile.CpuAndGpu
           && (string.Equals(baseline.CoolingScope, "split", StringComparison.OrdinalIgnoreCase)
               || (!string.Equals(baseline.CoolingScope, "combined", StringComparison.OrdinalIgnoreCase)
                   && (baseline.ComboScore is > 0
                       || (baseline.CoolingScore.HasValue && baseline.CombinedCoolingScore.HasValue && baseline.CoolingScore != baseline.CombinedCoolingScore))));

    internal static bool AreBaselineRecordsCompatibleForMerge(ThermalBaselineRecord a, ThermalBaselineRecord b)
    {
        if (a.OnAcPower != b.OnAcPower)
            return false;
        string modeA = NormalizePowerModeKey(a.PowerModeLabel);
        string modeB = NormalizePowerModeKey(b.PowerModeLabel);
        if (modeA.Length > 0 && modeB.Length > 0 && !string.Equals(modeA, modeB, StringComparison.OrdinalIgnoreCase))
            return false;
        if (a.GpuTargetIsDiscrete.HasValue && b.GpuTargetIsDiscrete.HasValue
            && a.GpuTargetIsDiscrete.Value != b.GpuTargetIsDiscrete.Value)
            return false;
        if (a.GpuOcEnabled != b.GpuOcEnabled)
            return false;
        return true;
    }

    internal static bool CanPromoteHistoryEntryToBaseline(BenchmarkHistoryEntry? entry)
    {
        if (entry is null || entry.LoadProfile == ThermalLoadProfile.SingleCore)
            return false;
        if (entry.VramErrorCount > 0)
            return false;
        if (entry.CoolingFlags is { Length: > 0 } flags
            && flags.Any(f => string.Equals(f, "thermal_autostop", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(f, "gpu_tdr", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(f, "settings_changed", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }
        return true;
    }

    internal static bool PromoteHistoryEntryToBaseline(
        string entryId,
        out ThermalBaselineSlot promotedSlot,
        string? historyPathOverride = null,
        string? baselinePathOverride = null)
    {
        promotedSlot = ThermalBaselineSlot.Cpu;
        if (string.IsNullOrWhiteSpace(entryId))
            return false;
        var history = LoadBenchmarkHistory(historyPathOverride);
        var entry = history.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
        if (!CanPromoteHistoryEntryToBaseline(entry))
            return false;
        promotedSlot = ResolveBaselineSlot(entry!.LoadProfile);
        if (entry.LoadProfile == ThermalLoadProfile.CpuAndGpu && (entry.ComboScore is > 0 || entry.CoolingScope == "split"))
        {
            var store = LoadThermalBaselineStore(baselinePathOverride);
            var existingCpu = store.GetSlot(ThermalBaselineSlot.Cpu);
            var existingCombo = store.GetSlot(ThermalBaselineSlot.CpuAndGpu);
            if (entry.CpuMultiScore is > 0 || entry.CpuScore is > 0)
            {
                var cpuRec = CreateBaselineRecordFromHistoryEntry(entry with
                {
                    LoadProfile = ThermalLoadProfile.AllCoreCooling,
                    Slot = ThermalBaselineSlot.Cpu,
                    CoolingScore = null
                });
                if (cpuRec.CpuSingleScore is null && existingCpu?.CpuSingleScore is > 0 && AreBaselineRecordsCompatibleForMerge(existingCpu, cpuRec))
                    cpuRec = cpuRec with { CpuSingleScore = existingCpu.CpuSingleScore };
                store.SetSlot(ThermalBaselineSlot.Cpu, cpuRec);
            }
            if (entry.GpuScore is > 0)
            {
                store.SetSlot(ThermalBaselineSlot.Gpu, CreateBaselineRecordFromHistoryEntry(entry with
                {
                    LoadProfile = ThermalLoadProfile.GpuD3d11,
                    Slot = ThermalBaselineSlot.Gpu,
                    CoolingScore = null
                }));
            }
            var comboRec = CreateBaselineRecordFromHistoryEntry(entry);
            if (existingCombo is not null && AreBaselineRecordsCompatibleForMerge(existingCombo, comboRec))
            {
                if (comboRec.ComboScore is null && existingCombo.ComboScore is > 0)
                    comboRec = comboRec with { ComboScore = existingCombo.ComboScore };
                if (comboRec.CombinedCoolingScore is null && existingCombo.CombinedCoolingScore is not null)
                    comboRec = comboRec with { CombinedCoolingScore = existingCombo.CombinedCoolingScore };
                if (comboRec.ComboCpuAvgW is null && existingCombo.ComboCpuAvgW is not null)
                    comboRec = comboRec with { ComboCpuAvgW = existingCombo.ComboCpuAvgW, ComboGpuAvgW = existingCombo.ComboGpuAvgW };
                if (comboRec.ComboCpuMedianC is null && existingCombo.ComboCpuMedianC is not null)
                    comboRec = comboRec with { ComboCpuMedianC = existingCombo.ComboCpuMedianC };
                if (comboRec.ComboGpuMedianC is null && existingCombo.ComboGpuMedianC is not null)
                    comboRec = comboRec with { ComboGpuMedianC = existingCombo.ComboGpuMedianC };
            }
            store.SetSlot(ThermalBaselineSlot.CpuAndGpu, comboRec);
            SaveThermalBaselineStore(store, baselinePathOverride);
            return true;
        }
        var rec = CreateBaselineRecordFromHistoryEntry(entry);
        SaveThermalBaselineSlot(promotedSlot, rec, baselinePathOverride);
        return true;
    }

    internal static string BuildBenchmarkHistoryCsv(
        LaptopCheckupState state,
        IReadOnlyList<BenchmarkHistoryEntry> history,
        string? userNameOverride = null,
        string? machineNameOverride = null,
        ThermalBaselineStore? baselineStore = null)
    {
        string S(string? value)
        {
            string clean = SanitizeReportText(value, userNameOverride, machineNameOverride)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' or '\t')
                clean = "'" + clean;
            if (clean.IndexOfAny([';', '"']) >= 0)
                return $"\"{clean.Replace("\"", "\"\"")}\"";
            return clean;
        }
        string SHw(string? value)
        {
            string clean = SanitizeHardwareIdentity(value, userNameOverride, machineNameOverride)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' or '\t')
                clean = "'" + clean;
            if (clean.IndexOfAny([';', '"']) >= 0)
                return $"\"{clean.Replace("\"", "\"\"")}\"";
            return clean;
        }

        static string Num(double? v, string fmt = "0.0")
            => v.HasValue ? v.Value.ToString(fmt, CultureInfo.InvariantCulture) : "";

        static string IntS(int? v)
            => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";

        string ResolveFullModel(BenchmarkHistoryEntry e)
        {
            string model = string.IsNullOrWhiteSpace(e.ModelHint) ? state.Snapshot.SystemModel : e.ModelHint;
            string fam = !string.IsNullOrWhiteSpace(e.SystemFamily) ? e.SystemFamily : state.Snapshot.SystemFamily;
            if (!string.IsNullOrWhiteSpace(fam) && !model.Contains(fam, StringComparison.OrdinalIgnoreCase))
                return $"{fam} ({model})";
            return model;
        }

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";",
        [
            S(L.T("Дата (локаль)", "Date (local)", "日期")),
            S(L.T("Эталон", "Baseline", "基准")),
            S(L.T("Модель ноутбука", "Laptop Model", "笔记本型号")),
            "CPU",
            "GPU",
            S(L.T("Тип GPU", "GPU Type", "显卡类型")),
            "VRAM",
            S(L.T("ОЗУ", "RAM", "内存")),
            S(L.T("Режим теста", "Test Mode", "测试模式")),
            S(L.T("Длит. (с)", "Duration (s)", "时长 (秒)")),
            "Combo Score",
            "CPU SC",
            "CPU MC",
            "CPU Score",
            "GPU Score",
            S(L.T("Охлаждение", "Cooling", "散热评分")),
            S(L.T("Схема охл.", "Cooling Scope", "散热方案")),
            S(L.T("Теплопакет (CPU+GPU, Вт)", "Thermal Budget (CPU+GPU, W)", "双烤功耗 (W)")),
            S(L.T("CPU Стаб. %", "CPU Stab. %", "CPU 稳定性 %")),
            S(L.T("GPU Стаб. %", "GPU Stab. %", "GPU 稳定性 %")),
            "CPU Med C",
            "CPU Peak C",
            "GPU Med C",
            "GPU Peak C",
            "CPU W (med)",
            "CPU W (max)",
            "GPU W (med)",
            "GPU W (max)",
            "CPU GHz (med)",
            "CPU GHz (max)",
            "GPU MHz (med)",
            "GPU MHz (max)",
            "CoolDown dT",
            "Fan Max RPM",
            S(L.T("Лимиты CPU", "CPU Limits", "CPU 限制")),
            S(L.T("Тюнинг GPU", "GPU Tuning", "GPU 调节")),
            S(L.T("Питание", "Power", "供电")),
            S(L.T("Режим BIOS", "BIOS Mode", "BIOS 模式")),
            S(L.T("Экран", "Display", "显示器")),
            S(L.T("Пресет", "Preset", "预设")),
            S(L.T("Версия", "Version", "版本")),
            S(L.T("Вердикт", "Verdict", "结论")),
            S(L.T("Заметка", "Note", "备注"))
        ]));

        foreach (var e in history)
        {
            bool isCpuStage = e.LoadProfile != ThermalLoadProfile.GpuD3d11;
            bool isGpuStage = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
            bool hasBothCpuAndGpu = (e.CpuScore is > 0 || e.CpuSingleScore is > 0 || e.CpuMultiScore is > 0)
                && e.GpuScore is > 0;
            int? csvCombo = hasBothCpuAndGpu ? e.ComboScore : null;
            string cpuLimCsv = FormatCpuLimitsShort(e.CpuTurboBoostMode, e.CpuMaxFreqMhz, e.CpuMaxThrottlePercent, e.CpuEppPercent, includeTurboMode: isCpuStage);
            string gpuTunCsv = isGpuStage
                ? FormatGpuTuningShort(e.GpuOcEnabled, e.GpuCoreOffsetMhz, e.GpuMemOffsetMhz, e.GpuClockLimitMhz, e.GpuOcLabel)
                : "";
            string gpuNameCsv = isGpuStage
                ? (!string.IsNullOrWhiteSpace(e.GpuAdapterName) ? e.GpuAdapterName : CleanGpuNameForLeaderboard(state.Snapshot.GpuSummary, e.IsDiscreteGpu ? "dGPU" : "iGPU"))
                : "";
            string gpuTypeCsv = isGpuStage ? (e.IsDiscreteGpu ? "dGPU" : "iGPU") : "";
            int? vramGb = ConvertDedicatedVramMbToGb(e.GpuTotalVramMb);
            int? sharedGb = ConvertDedicatedVramMbToGb(e.GpuSharedVramMb);
            string vramCsv = !isGpuStage
                ? ""
                : e.IsDiscreteGpu
                    ? (vramGb.HasValue ? $"{vramGb.Value} GB" : "")
                    : (sharedGb.HasValue ? L.T($"Общая (до {sharedGb.Value} ГБ)", $"Shared (up to {sharedGb.Value} GB)", $"共享（最高 {sharedGb.Value} GB）") : L.T("Общая (ОЗУ)", "Shared (RAM)", "共享内存"));
            bool isBase = IsHistoryEntryCurrentBaseline(e, baselineStore);

            string csvMode = e.LoadProfile switch
            {
                ThermalLoadProfile.SingleCore => "CPU Single-Core",
                ThermalLoadProfile.GpuD3d11 => e.IsDiscreteGpu ? "dGPU" : "iGPU",
                ThermalLoadProfile.CpuAndGpu => e.ComboScore is > 0
                    ? (e.IsDiscreteGpu ? "Combo (dGPU)" : "Combo (iGPU)")
                    : (e.IsDiscreteGpu ? "CPU+dGPU" : "CPU+iGPU"),
                _ => "CPU Multi-Core"
            };

            string? csvScope = e.CoolingScope ?? e.LoadProfile switch
            {
                ThermalLoadProfile.CpuAndGpu => e.ComboScore is > 0 ? "split" : (e.CoolingScore.HasValue ? "combined" : null),
                ThermalLoadProfile.GpuD3d11 => e.CoolingScore.HasValue ? "gpu" : null,
                ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => e.CoolingScore.HasValue ? "cpu" : null,
                _ => null
            };
            int? csvSplitCool = csvScope == "combined" ? (e.CombinedCoolingScore ?? e.CoolingScore) : e.CoolingScore;
            double? csvSustainedW = ComputeSustainedCombinedWatts(e.IsDiscreteGpu, e.ComboCpuAvgW, e.ComboGpuAvgW);

            sb.AppendLine(string.Join(";",
            [
                S(e.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
                isBase ? "★" : "",
                SHw(ResolveFullModel(e)),
                SHw(!string.IsNullOrWhiteSpace(e.CpuName) ? e.CpuName : state.Snapshot.CpuName),
                SHw(gpuNameCsv),
                gpuTypeCsv,
                S(vramCsv),
                S(!string.IsNullOrWhiteSpace(e.RamSummary) ? e.RamSummary : state.Snapshot.RamSummary),
                S(csvMode),
                IntS(e.DurationSeconds),
                IntS(csvCombo),
                IntS(e.CpuSingleScore),
                IntS(e.CpuMultiScore),
                IntS(e.CpuScore),
                IntS(e.GpuScore),
                IntS(csvSplitCool),
                S(FormatCoolingScopeLabel(csvScope)),
                Num(csvSustainedW),
                Num(e.CpuStabilityPercent),
                Num(e.GpuStabilityPercent),
                isCpuStage ? IntS(e.SustainedCpuTempC) : "",
                isCpuStage ? IntS(e.PeakCpuTempC) : "",
                isGpuStage ? IntS(e.AvgGpuTempC) : "",
                isGpuStage ? IntS(e.PeakGpuTempC) : "",
                isCpuStage ? Num(e.SustainedCpuWatts) : "",
                isCpuStage ? Num(e.PeakCpuWatts) : "",
                isGpuStage ? Num(e.AvgGpuWatts) : "",
                isGpuStage ? Num(e.PeakGpuWatts) : "",
                isCpuStage ? Num(e.SustainedCpuGhz, "0.00") : "",
                isCpuStage ? Num(e.PeakCpuGhz, "0.00") : "",
                isGpuStage ? IntS(e.MedianGpuClockMhz) : "",
                isGpuStage ? IntS(e.PeakGpuClockMhz) : "",
                IntS(e.CoolDownDropC),
                IntS(e.FanMaxRpm),
                S(cpuLimCsv),
                S(gpuTunCsv),
                e.OnAcPower ? "AC" : "Battery",
                S(FormatPowerModeLabel(e.PowerModeLabel)),
                S(FormatDisplayOutputLocalized(e.DisplayOutput, compact: true)),
                S(FormatHistoryPresetLabel(e.PresetLabel, e.LoadProfile, e.DurationSeconds)),
                e.BenchVersion > 0 ? $"v{e.BenchVersion}" : "",
                S(e.VerdictLabel),
                S(e.Note)
            ]));
        }

        return sb.ToString();
    }

    internal static string BuildBenchmarkHistoryHtml(
        LaptopCheckupState state,
        IReadOnlyList<BenchmarkHistoryEntry> history,
        string? userNameOverride = null,
        string? machineNameOverride = null,
        ThermalBaselineStore? baselineStore = null)
    {
        static string H(string value) => WebUtility.HtmlEncode(value);
        string S(string? value) => H(SanitizeReportText(value, userNameOverride, machineNameOverride));
        string SHw(string? value) => H(SanitizeHardwareIdentity(value, userNameOverride, machineNameOverride));

        static string PairInt(int? med, int? max, string unit) => (med, max) switch
        {
            (int a, int b) => $"{a}/{b} {unit}",
            (int a, null) => $"{a} {unit}",
            (null, int b) => $"{b} {unit}",
            _ => "—"
        };
        static string PairDbl(double? med, double? max, string fmt, string unit) => (med, max) switch
        {
            (double a, double b) => $"{a.ToString(fmt, CultureInfo.InvariantCulture)}/{b.ToString(fmt, CultureInfo.InvariantCulture)} {unit}",
            (double a, null) => $"{a.ToString(fmt, CultureInfo.InvariantCulture)} {unit}",
            (null, double b) => $"{b.ToString(fmt, CultureInfo.InvariantCulture)} {unit}",
            _ => "—"
        };

        static string FmtScore(int? val) => val.HasValue
            ? val.Value.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "\u00A0")
            : "—";

        string unitW = L.T("Вт", "W", "W");
        string unitGhz = L.T("ГГц", "GHz", "GHz");
        string unitMhz = L.T("МГц", "MHz", "MHz");
        string unitEff = L.T("б/Вт", "pts/W", "分/W");

        var rows = new StringBuilder();
        foreach (var e in history)
        {
            bool isCpuStage = e.LoadProfile != ThermalLoadProfile.GpuD3d11;
            bool isGpuStage = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
            bool isBase = IsHistoryEntryCurrentBaseline(e, baselineStore);
            string condHtml = FormatHistoryConditionsSummary(e);
            string modelDisp = string.IsNullOrWhiteSpace(e.ModelHint) ? state.Snapshot.SystemModel : e.ModelHint;
            string fam = !string.IsNullOrWhiteSpace(e.SystemFamily) ? e.SystemFamily : state.Snapshot.SystemFamily;
            if (!string.IsNullOrWhiteSpace(fam) && !modelDisp.Contains(fam, StringComparison.OrdinalIgnoreCase))
                modelDisp = $"{fam} ({modelDisp})";
            string gpuNameDisp = isGpuStage
                ? (!string.IsNullOrWhiteSpace(e.GpuAdapterName) ? e.GpuAdapterName : (e.IsDiscreteGpu ? "dGPU" : "iGPU"))
                : "—";
            string stabStr = e.LoadProfile == ThermalLoadProfile.GpuD3d11
                ? (e.GpuStabilityPercent.HasValue ? $"{e.GpuStabilityPercent.Value:0.0}%" : "—")
                : e.LoadProfile == ThermalLoadProfile.CpuAndGpu
                    ? string.Join(" / ", new[] { e.CpuStabilityPercent?.ToString("0.0", CultureInfo.InvariantCulture) is { } cs ? $"{cs}%" : null, e.GpuStabilityPercent?.ToString("0.0", CultureInfo.InvariantCulture) is { } gs ? $"{gs}%" : null }.Where(x => x is not null)) is { Length: > 0 } joined ? joined : "—"
                    : (e.CpuStabilityPercent.HasValue ? $"{e.CpuStabilityPercent.Value:0.0}%" : "—");

            double? cpuEff = ComputeEfficiencyPtsPerWatt(e.CpuMultiScore, e.SustainedCpuWatts ?? e.PeakCpuWatts);
            double? effGpuWatts = ResolveEffectiveGpuWattsForEfficiency(e.IsDiscreteGpu, e.AvgGpuWatts, e.GpuPackageWatts);
            double? gpuEff = ComputeEfficiencyPtsPerWatt(e.GpuScore, effGpuWatts ?? e.PeakGpuWatts);
            string cpuWattCell = isCpuStage
                ? H(PairDbl(e.SustainedCpuWatts, e.PeakCpuWatts, "0.0", unitW))
                  + (cpuEff.HasValue ? $"<div class=\"eff\">⚡ {cpuEff.Value:0} {H(unitEff)}</div>" : "")
                : "—";
            string gpuWattCell = isGpuStage
                ? H(PairDbl(e.AvgGpuWatts, e.PeakGpuWatts, "0.0", unitW))
                  + (gpuEff.HasValue ? $"<div class=\"eff\">⚡ {gpuEff.Value:0} {H(unitEff)}</div>" : "")
                : "—";
            string clockCell = e.LoadProfile == ThermalLoadProfile.CpuAndGpu
                ? string.Join("<br/>", new[]
                {
                    e.SustainedCpuGhz.HasValue || e.PeakCpuGhz.HasValue ? H(PairDbl(e.SustainedCpuGhz, e.PeakCpuGhz, "0.00", unitGhz)) : null,
                    e.MedianGpuClockMhz.HasValue || e.PeakGpuClockMhz.HasValue ? H(PairInt(e.MedianGpuClockMhz, e.PeakGpuClockMhz, unitMhz)) : null
                }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } cl ? cl : "—"
                : isCpuStage
                    ? H(PairDbl(e.SustainedCpuGhz, e.PeakCpuGhz, "0.00", unitGhz))
                    : (isGpuStage ? H(PairInt(e.MedianGpuClockMhz, e.PeakGpuClockMhz, unitMhz)) : "—");

            string? htmlScope = e.CoolingScope ?? e.LoadProfile switch
            {
                ThermalLoadProfile.CpuAndGpu => e.ComboScore is > 0 ? "split" : (e.CoolingScore.HasValue ? "combined" : null),
                ThermalLoadProfile.GpuD3d11 => e.CoolingScore.HasValue ? "gpu" : null,
                ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => e.CoolingScore.HasValue ? "cpu" : null,
                _ => null
            };
            bool htmlSingleChip = htmlScope is "cpu" or "gpu";
            int? htmlMainCool = htmlScope == "combined" ? (e.CombinedCoolingScore ?? e.CoolingScore) : e.CoolingScore;
            string htmlCoolCell;
            if (htmlMainCool.HasValue)
            {
                string scLbl = FormatCoolingScopeLabel(htmlScope);
                string mainSpan = htmlSingleChip
                    ? $"<span class=\"muted\">{htmlMainCool.Value}</span>"
                    : $"<strong>{htmlMainCool.Value}</strong>";
                string scopeSub = !string.IsNullOrWhiteSpace(scLbl) ? $"<div class=\"muted\" style=\"font-size:10px\">{H(scLbl)}</div>" : "";
                double? htmlCombW = ComputeSustainedCombinedWatts(e.IsDiscreteGpu, e.ComboCpuAvgW, e.ComboGpuAvgW);
                string wattsSub = htmlCombW is >= 1.0
                    ? $"<div class=\"eff\" style=\"margin-top:2px\">⚡ {htmlCombW.Value:0} {H(unitW)}</div>"
                    : "";
                string cdSub = (e.CoolDownCpuC is > 0 && e.CoolDownGpuC is > 0)
                    ? $"<div class=\"muted\" style=\"font-size:10px\">−{e.CoolDownCpuC.Value}°/−{e.CoolDownGpuC.Value}°</div>"
                    : (e.CoolDownDropC is > 0 ? $"<div class=\"muted\" style=\"font-size:10px\">−{e.CoolDownDropC.Value}°</div>" : "");
                htmlCoolCell = mainSpan + scopeSub + wattsSub + cdSub;
            }
            else
            {
                htmlCoolCell = "—";
            }

            rows.AppendLine("<tr>"
                + $"<td class=\"nowrap\">{(isBase ? "★ " : "")}{H(e.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}</td>"
                + $"<td class=\"wrap-col\">{SHw(modelDisp)}</td>"
                + $"<td>{S(FormatHistoryModeShort(e))}</td>"
                + $"<td class=\"wrap-col\">{SHw(gpuNameDisp)}</td>"
                + $"<td class=\"num score\">{H(FmtScore(e.ComboScore))}</td>"
                + $"<td class=\"num\">{H(FmtScore(e.CpuSingleScore))} / <strong>{H(FmtScore(e.CpuMultiScore))}</strong></td>"
                + $"<td class=\"num score-gpu\">{H(FmtScore(e.GpuScore))}</td>"
                + $"<td class=\"num\">{htmlCoolCell}</td>"
                + $"<td class=\"num\">{H(stabStr)}</td>"
                + $"<td class=\"num\">{H(isCpuStage ? PairInt(e.SustainedCpuTempC, e.PeakCpuTempC, "°C") : "—")}</td>"
                + $"<td class=\"num\">{H(isGpuStage ? PairInt(e.AvgGpuTempC, e.PeakGpuTempC, "°C") : "—")}</td>"
                + $"<td class=\"num\">{cpuWattCell}</td>"
                + $"<td class=\"num\">{gpuWattCell}</td>"
                + $"<td class=\"num\">{clockCell}</td>"
                + $"<td class=\"wrap-col muted\">{S(condHtml)}</td>"
                + $"<td class=\"wrap-col\">{S(e.VerdictLabel)}</td>"
                + $"<td class=\"wrap-col muted\">{S(e.Note ?? "")}</td>"
                + "</tr>");
        }

        if (history.Count == 0)
        {
            rows.AppendLine($"<tr><td colspan=\"17\">{H(L.T("История прогонов пока пуста.", "No benchmark runs saved yet.", "暂无已保存的测试记录。"))}</td></tr>");
        }

        string histAppVer = GetAppVersionThreePart();
        string title = H(L.T($"MagicTray v{histAppVer} — Таблица прогонов бенчмарка", $"MagicTray v{histAppVer} — Benchmark History Table", $"MagicTray v{histAppVer} — 基准测试历史表"));
        string footer = H(L.T(
            "Обезличенный экспорт MagicTray: без серийных номеров, имён пользователей, путей профиля, IP/MAC и имён ПК.",
            "Anonymized MagicTray export: contains no serial numbers, usernames, profile paths, IP/MAC addresses, or hostnames.",
            "MagicTray 脱敏导出：不包含序列号、用户名、目录路径、IP/MAC 地址或计算机名。"));
        string brandFooterHtml = $"MagicTray v{H(histAppVer)} by beskrov · <a style=\"color:#38bdf8;text-decoration:none\" href=\"{GitHubRepoUrl}\" target=\"_blank\" rel=\"noopener noreferrer\">github.com/Beskrov/MagicTray</a> · <a style=\"color:#38bdf8;text-decoration:none\" href=\"{LeaderboardSiteUrl}\" target=\"_blank\" rel=\"noopener noreferrer\">{H(L.T("Онлайн-таблица ноутбуков", "Online Laptop Leaderboard", "在线笔记本榜单"))}</a>";

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>{{title}}</title>
<style>
  * { box-sizing: border-box; }
  body { font-family: "Segoe UI", system-ui, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 16px; }
  .card { max-width: 1620px; margin: 0 auto; background: #1e293b; border: 1px solid #334155; border-radius: 12px; padding: 18px 20px; }
  h1 { margin: 0 0 6px 0; font-size: 19px; }
  .sub { color: #94a3b8; font-size: 12.5px; margin-bottom: 12px; line-height: 1.4; }
  .tbl-scroll { width: 100%; overflow-x: auto; -webkit-overflow-scrolling: touch; border: 1px solid #334155; border-radius: 8px; }
  table { width: 100%; border-collapse: collapse; font-size: 11.5px; line-height: 1.35; }
  th, td { text-align: left; padding: 6px 5px; border-bottom: 1px solid #334155; vertical-align: top; }
  th { color: #cbd5e1; background: #0f172a; white-space: nowrap; font-weight: 600; }
  td.nowrap { white-space: nowrap; }
  td.wrap-col { white-space: normal; min-width: 72px; max-width: 155px; word-break: break-word; }
  @media (max-width: 1360px) { body { padding: 10px; } .card { padding: 14px; } table { font-size: 11px; } th, td { padding: 5px 4px; } td.wrap-col { min-width: 60px; max-width: 130px; } }
  td.muted { color: #94a3b8; }
  td.num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
  td.score { font-weight: 700; color: #38bdf8; }
  td.score-gpu { font-weight: 700; color: #4ade80; }
  .eff { font-size: 10.5px; color: #4ade80; margin-top: 2px; }
  tbody tr:nth-child(even) { background: rgba(15, 23, 42, 0.45); }
  .foot { margin-top: 12px; font-size: 12px; color: #94a3b8; }
</style>
</head>
<body>
  <div class="card">
    <h1>{{title}}</h1>
    <div class="sub">{{SHw(state.Snapshot.SystemFamily)}} {{SHw(state.Snapshot.SystemModel)}} • {{SHw(state.Snapshot.CpuName)}} • {{SHw(state.Snapshot.GpuSummary)}} • {{S(state.Snapshot.RamSummary)}}</div>
    <div class="tbl-scroll">
    <table>
      <thead>
        <tr>
          <th>{{H(L.T("Дата / ★", "Date / ★", "日期 / ★"))}}</th>
          <th>{{H(L.T("Модель", "Model", "型号"))}}</th>
          <th>{{H(L.T("Режим", "Mode", "模式"))}}</th>
          <th>GPU</th>
          <th>Combo</th>
          <th>CPU SC / MC</th>
          <th>GPU</th>
          <th>{{H(L.T("Охл.", "Cool", "散热"))}}</th>
          <th>{{H(L.T("Стаб.", "Stab.", "稳定"))}}</th>
          <th>CPU °C</th>
          <th>GPU °C</th>
          <th>{{H(L.T("CPU Вт", "CPU W", "CPU W"))}}</th>
          <th>{{H(L.T("GPU Вт", "GPU W", "GPU W"))}}</th>
          <th>{{H(L.T("Частота", "Clock", "频率"))}}</th>
          <th>{{H(L.T("Условия", "Conditions", "条件"))}}</th>
          <th>{{H(L.T("Вердикт", "Verdict", "结论"))}}</th>
          <th>{{H(L.T("Заметка", "Note", "备注"))}}</th>
        </tr>
      </thead>
      <tbody>
{{rows}}      </tbody>
    </table>
    </div>
    <div class="foot">{{footer}}</div>
    <div class="foot" style="margin-top:6px">{{brandFooterHtml}}</div>
  </div>
</body>
</html>
""";
    }

    internal static ThermalBaselineRecord CreateBaselineRecordFromResult(ThermalLoadTestResult tr, string modelHint)
        => new(
            SavedAtUtc: DateTime.UtcNow,
            ModelHint: SanitizeHardwareIdentity(modelHint),
            LoadDurationSeconds: tr.DurationSeconds,
            IdleCpuTempC: tr.IdleCpuTempC,
            PeakCpuTempC: tr.PeakCpuTempC ?? 0,
            RamPeakTempC: tr.RamPeakTempC,
            Fan1MaxRpm: tr.Fan1MaxRpm,
            Fan2MaxRpm: tr.Fan2MaxRpm,
            OnAcPower: tr.OnAcPower,
            SustainedCpuTempC: tr.SustainedCpuTempC,
            CoolDownDropC: tr.CoolDownDropC,
            AvgCpuWatts: tr.SustainedCpuWatts,
            LoadProfile: tr.LoadProfile,
            CpuScore: tr.CpuScore,
            CpuBaseClockGhz: tr.CpuBaseClockGhz,
            GpuScore: tr.GpuScore,
            GpuPowerLimitWatts: tr.GpuPowerLimitWatts,
            PowerModeLabel: string.IsNullOrWhiteSpace(tr.PowerModeLabel) ? CaptureCurrentPowerModeKey() : NormalizePowerModeKey(tr.PowerModeLabel),
            CpuBaseClockPercent: tr.CpuBaseClockPercent,
            PeakGpuTempC: tr.PeakGpuTempC,
            AvgGpuWatts: tr.AvgGpuWatts ?? tr.PeakGpuWatts,
            GpuTgpPercent: tr.GpuTgpPercent,
            InitialCpuTempC: tr.InitialCpuTempC ?? tr.IdleCpuTempC,
            InitialGpuTempC: tr.InitialGpuTempC,
            InitialBatteryTempC: tr.InitialBatteryTempC,
            AvgGpuTempC: tr.AvgGpuTempC,
            FanPwmMaxPercent: tr.FanPwmMaxPercent,
            PeakCpuWatts: tr.PeakCpuWatts,
            PeakCpuGhz: tr.PeakCpuGhz,
            SustainedCpuGhz: tr.SustainedCpuGhz,
            ComboScore: tr.ComboScore,
            CoolingScore: tr.CoolingScore,
            WarmupDurationSeconds: tr.WarmupDurationSeconds,
            SystemProfileName: tr.SystemProfileName,
            GpuOcEnabled: tr.GpuOcEnabled,
            GpuCoreOffsetMhz: tr.GpuCoreOffsetMhz,
            GpuMemOffsetMhz: tr.GpuMemOffsetMhz,
            VramAllocatedMb: tr.VramAllocatedMb,
            VramErrorCount: tr.VramErrorCount,
            BenchVersion: tr.BenchVersion,
            CpuSingleScore: tr.CpuSingleScore,
            CpuMultiScore: tr.CpuMultiScore,
            MedianGpuClockMhz: tr.MedianGpuClockMhz,
            GpuTargetIsDiscrete: tr.GpuTargetIsDiscrete,
            CombinedCoolingScore: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu ? tr.CoolingScore : null,
            ComboCpuAvgW: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu && tr.SustainedCpuWatts is > 0.1 ? Math.Round(tr.SustainedCpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null,
            ComboGpuAvgW: tr.LoadProfile == ThermalLoadProfile.CpuAndGpu && tr.AvgGpuWatts is > 0.1 ? Math.Round(tr.AvgGpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null);

    internal static bool AreBaselineModelsIncompatible(string? baselineModel, string? currentModel)
    {
        static string Clean(string? raw)
        {
            string s = NormalizeSmbiosLabel(raw ?? "");
            if (string.IsNullOrWhiteSpace(s)
                || s == "—"
                || string.Equals(s, "Windows Laptop", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Model", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            return s;
        }

        string b = Clean(baselineModel);
        string c = Clean(currentModel);
        return b.Length > 0 && c.Length > 0 && !string.Equals(b, c, StringComparison.OrdinalIgnoreCase);
    }

    internal static ThermalConditionMismatch EvaluateConditionMismatch(
        ThermalBaselineRecord baseline,
        bool? currentOnAcPower,
        string? currentPowerMode,
        int? currentDurationSeconds,
        bool? currentGpuOcEnabled = null,
        int? currentInitialCpuTempC = null,
        ThermalLoadProfile? currentLoadProfile = null,
        int? currentBenchVersion = null,
        string? currentModelHint = null,
        int? currentWarmupSeconds = null)
    {
        bool powerSrcDiffers = currentOnAcPower.HasValue && currentOnAcPower.Value != baseline.OnAcPower;
        string baseMode = NormalizePowerModeKey(baseline.PowerModeLabel);
        string curMode = NormalizePowerModeKey(currentPowerMode);
        bool powerModeDiffers = !string.IsNullOrEmpty(baseMode)
            && !string.IsNullOrEmpty(curMode)
            && !string.Equals(baseMode, curMode, StringComparison.OrdinalIgnoreCase);
        int baseDur = baseline.LoadDurationSeconds;
        int curDur = currentDurationSeconds ?? 0;
        bool durDiffers = baseDur > 0 && curDur > 0 && Math.Abs(curDur - baseDur) >= 10;
        bool gpuOcDiffers = currentGpuOcEnabled.HasValue && currentGpuOcEnabled.Value != baseline.GpuOcEnabled;
        // Skip initial-temperature mismatch when BOTH runs had >= 30s warm-up (warm-up exists specifically to equalize start temp).
        bool bothWarmedUp = baseline.WarmupDurationSeconds >= 30 && currentWarmupSeconds is >= 30;
        bool initialTempDiffers = !bothWarmedUp
            && baseline.InitialCpuTempC.HasValue
            && currentInitialCpuTempC.HasValue
            && Math.Abs(currentInitialCpuTempC.Value - baseline.InitialCpuTempC.Value) >= 8;
        bool isGpuProfile = (currentLoadProfile ?? baseline.LoadProfile) is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        int curVer = currentBenchVersion ?? CurrentBenchVersion;
        bool benchVersionDiffers = currentBenchVersion.HasValue && curVer != baseline.BenchVersion;
        bool modelDiffers = AreBaselineModelsIncompatible(baseline.ModelHint, currentModelHint);

        return new ThermalConditionMismatch(
            PowerSourceDiffers: powerSrcDiffers,
            PowerModeDiffers: powerModeDiffers,
            DurationDiffers: durDiffers,
            BaselinePowerText: FormatPowerSourceText(baseline.OnAcPower, baseline.PowerModeLabel),
            CurrentPowerText: FormatPowerSourceText(currentOnAcPower ?? baseline.OnAcPower, currentPowerMode),
            BaselineDurationSeconds: baseDur,
            CurrentDurationSeconds: curDur,
            BaselineOnAcPower: baseline.OnAcPower,
            BaselinePowerModeKey: baseline.PowerModeLabel,
            CurrentOnAcPower: currentOnAcPower ?? baseline.OnAcPower,
            CurrentPowerModeKey: currentPowerMode,
            GpuOcDiffers: gpuOcDiffers,
            InitialTempDiffers: initialTempDiffers,
            BaselineGpuOcEnabled: baseline.GpuOcEnabled,
            CurrentGpuOcEnabled: currentGpuOcEnabled,
            BaselineInitialCpuTempC: baseline.InitialCpuTempC,
            CurrentInitialCpuTempC: currentInitialCpuTempC,
            BenchVersionDiffers: benchVersionDiffers,
            BaselineBenchVersion: baseline.BenchVersion,
            CurrentBenchVersion: curVer,
            ModelDiffers: modelDiffers,
            BaselineModelHint: string.IsNullOrWhiteSpace(baseline.ModelHint) ? null : baseline.ModelHint,
            CurrentModelHint: string.IsNullOrWhiteSpace(currentModelHint) ? null : currentModelHint);
    }

    internal static string FormatConditionMismatchWarning(ThermalConditionMismatch mismatch)
    {
        if (!mismatch.HasAny)
            return string.Empty;

        if (mismatch.HasOnlyBenchVersionDiff)
        {
            int bVer = mismatch.BaselineBenchVersion ?? 1;
            int cVer = mismatch.CurrentBenchVersion ?? CurrentBenchVersion;
            return L.T(
                $"ℹ Методика теста обновилась (v{bVer} → v{cVer}: усиленная нагрузка CPU и обновлённая шкала) — сравнение со старым эталоном ориентировочное, рекомендуется обновить или сбросить эталон.",
                $"ℹ Benchmark methodology updated (v{bVer} → v{cVer}: enhanced CPU workload and updated scoring) — comparison against the older baseline is approximate; consider updating or resetting the baseline.",
                $"ℹ 测试方法已更新（v{bVer} → v{cVer}：增强 CPU 负载与评分方法）— 与旧基准对比仅供参考，建议更新或重置基准。");
        }

        string baseText = mismatch.BaselineOnAcPower.HasValue
            ? FormatPowerSourceText(mismatch.BaselineOnAcPower.Value, mismatch.BaselinePowerModeKey)
            : mismatch.BaselinePowerText;
        string curText = mismatch.CurrentOnAcPower.HasValue
            ? FormatPowerSourceText(mismatch.CurrentOnAcPower.Value, mismatch.CurrentPowerModeKey)
            : mismatch.CurrentPowerText;

        var notes = new List<string>(5);
        if (mismatch.ModelDiffers)
        {
            notes.Add(L.T(
                $"эталон от другой модели ({mismatch.BaselineModelHint ?? "?"} ≠ {mismatch.CurrentModelHint ?? "?"})",
                $"baseline belongs to another model ({mismatch.BaselineModelHint ?? "?"} ≠ {mismatch.CurrentModelHint ?? "?"})",
                $"基准来自其他机型（{mismatch.BaselineModelHint ?? "?"} ≠ {mismatch.CurrentModelHint ?? "?"}）"));
        }
        if (mismatch.PowerSourceDiffers || mismatch.PowerModeDiffers)
        {
            notes.Add(L.T(
                $"Эталон снят: {baseText}, сейчас: {curText}",
                $"Baseline used {baseText}, current run is {curText}",
                $"基准条件为 {baseText}，当前为 {curText}"));
        }
        if (mismatch.GpuOcDiffers)
        {
            string bOc = mismatch.BaselineGpuOcEnabled == true ? L.T("с разгоном GPU", "with GPU OC", "开启 GPU 超频") : L.T("GPU штатно", "GPU stock", "GPU 默认");
            string cOc = mismatch.CurrentGpuOcEnabled == true ? L.T("с разгоном GPU", "with GPU OC", "开启 GPU 超频") : L.T("GPU штатно", "GPU stock", "GPU 默认");
            notes.Add(L.T($"эталон: {bOc}, сейчас: {cOc}", $"baseline: {bOc}, current: {cOc}", $"基准：{bOc}，当前：{cOc}"));
        }
        if (mismatch.DurationDiffers)
        {
            notes.Add(L.T(
                $"длительность {mismatch.BaselineDurationSeconds} с vs {mismatch.CurrentDurationSeconds} с",
                $"duration {mismatch.BaselineDurationSeconds}s vs {mismatch.CurrentDurationSeconds}s",
                $"时长 {mismatch.BaselineDurationSeconds}秒 对比 {mismatch.CurrentDurationSeconds}秒"));
        }
        if (mismatch.InitialTempDiffers && mismatch.BaselineInitialCpuTempC.HasValue && mismatch.CurrentInitialCpuTempC.HasValue)
        {
            notes.Add(L.T(
                $"стартовая t° {mismatch.CurrentInitialCpuTempC.Value}°C vs {mismatch.BaselineInitialCpuTempC.Value}°C",
                $"start temp {mismatch.CurrentInitialCpuTempC.Value}°C vs {mismatch.BaselineInitialCpuTempC.Value}°C",
                $"初始温度 {mismatch.CurrentInitialCpuTempC.Value}°C 对比 {mismatch.BaselineInitialCpuTempC.Value}°C"));
        }
        if (mismatch.BenchVersionDiffers)
        {
            int bVer = mismatch.BaselineBenchVersion ?? 1;
            int cVer = mismatch.CurrentBenchVersion ?? CurrentBenchVersion;
            notes.Add(L.T(
                $"методика теста обновилась (v{bVer} → v{cVer})",
                $"benchmark methodology updated (v{bVer} → v{cVer})",
                $"测试方法已更新（v{bVer} → v{cVer}）"));
        }

        return L.T(
            $"⚠ {string.Join("; ", notes)} — сравнение может быть неточным.",
            $"⚠ {string.Join("; ", notes)} — comparison may be inaccurate.",
            $"⚠ {string.Join("；", notes)} — 对比结果可能不够准确。");
    }

    private static double? ComputeRelativeDeltaPercent(double? current, double? baseline)
    {
        if (!current.HasValue || !baseline.HasValue || baseline.Value <= 0.01)
            return null;
        return Math.Round((current.Value - baseline.Value) / baseline.Value * 100.0, 1);
    }

    internal static bool IsBetterThanBaseline(
        ThermalBaselineRecord? baseline,
        ThermalLoadTestResult current,
        ThermalConditionMismatch? mismatch)
    {
        if (baseline is null
            || !current.CompletedFullDuration
            || IsCriticalThermalFailure(current)
            || HasRunIntegrityWarning(current)
            || current.VramErrorCount > 0
            || mismatch?.HasAny == true)
        {
            return false;
        }

        var slot = ResolveBaselineSlot(current.LoadProfile);
        double? cpuScoreDelta = ComputeRelativeDeltaPercent(current.CpuScore, baseline.CpuScore);
        double? gpuScoreDelta = ComputeRelativeDeltaPercent(current.GpuScore, baseline.GpuScore);
        double? gpuTgpDelta = ComputeRelativeDeltaPercent(current.GpuTgpPercent, baseline.GpuTgpPercent);

        if (slot == ThermalBaselineSlot.Gpu)
        {
            bool gpuCooler = current.PeakGpuTempC.HasValue && baseline.PeakGpuTempC.HasValue
                && (baseline.PeakGpuTempC.Value - current.PeakGpuTempC.Value) >= 3
                && (gpuScoreDelta is null or >= -3.0)
                && (gpuTgpDelta is null or >= -3.0);
            bool gpuTempNotWorse = !current.PeakGpuTempC.HasValue || !baseline.PeakGpuTempC.HasValue
                || (current.PeakGpuTempC.Value - baseline.PeakGpuTempC.Value) <= 1;
            bool gpuPerfBetter = gpuTempNotWorse && ((gpuScoreDelta is >= 5.0) || (gpuTgpDelta is >= 5.0));
            return gpuCooler || gpuPerfBetter;
        }

        if (slot == ThermalBaselineSlot.CpuAndGpu)
        {
            if (IsCompositeComboBaseline(baseline))
            {
                int? curComboCpuC = current.MeasureStats?.CpuTempC?.Median ?? current.SustainedCpuTempC ?? current.PeakCpuTempC;
                int? curComboGpuC = current.MeasureStats?.GpuTempC?.Median ?? current.AvgGpuTempC ?? current.PeakGpuTempC;
                double? curTotalW = ComputeSustainedCombinedWatts(current.GpuTargetIsDiscrete, current.SustainedCpuWatts, current.AvgGpuWatts);
                double? baseTotalW = ComputeSustainedCombinedWatts(baseline.GpuTargetIsDiscrete ?? current.GpuTargetIsDiscrete, baseline.ComboCpuAvgW, baseline.ComboGpuAvgW);
                if (!baseline.ComboCpuMedianC.HasValue && !baseline.ComboGpuMedianC.HasValue && !baseTotalW.HasValue)
                    return false;
                double? totalWDelta = ComputeRelativeDeltaPercent(curTotalW, baseTotalW);
                bool cOk = !curComboCpuC.HasValue || baseline.ComboCpuMedianC is not > 0 || (curComboCpuC.Value - baseline.ComboCpuMedianC.Value) <= 1;
                bool gOk = !curComboGpuC.HasValue || baseline.ComboGpuMedianC is not > 0 || (curComboGpuC.Value - baseline.ComboGpuMedianC.Value) <= 1;
                bool coolerStage4 = cOk && gOk
                    && ((curComboCpuC.HasValue && baseline.ComboCpuMedianC is > 0 && (baseline.ComboCpuMedianC.Value - curComboCpuC.Value) >= 3)
                        || (curComboGpuC.HasValue && baseline.ComboGpuMedianC is > 0 && (baseline.ComboGpuMedianC.Value - curComboGpuC.Value) >= 3))
                    && (totalWDelta is null or >= -3.0);
                bool powerBetter = cOk && gOk && totalWDelta is >= 5.0;
                return coolerStage4 || powerBetter;
            }
            bool cpuOkTemp = !current.PeakCpuTempC.HasValue || baseline.PeakCpuTempC <= 0 || (current.PeakCpuTempC.Value - baseline.PeakCpuTempC) <= 1;
            bool gpuOkTemp = !current.PeakGpuTempC.HasValue || !baseline.PeakGpuTempC.HasValue || (current.PeakGpuTempC.Value - baseline.PeakGpuTempC.Value) <= 1;
            bool coolerBoth = cpuOkTemp && gpuOkTemp
                && ((current.PeakCpuTempC.HasValue && baseline.PeakCpuTempC > 0 && (baseline.PeakCpuTempC - current.PeakCpuTempC.Value) >= 3)
                    || (current.PeakGpuTempC.HasValue && baseline.PeakGpuTempC.HasValue && (baseline.PeakGpuTempC.Value - current.PeakGpuTempC.Value) >= 3))
                && (cpuScoreDelta is null or >= -3.0)
                && (gpuScoreDelta is null or >= -3.0)
                && (gpuTgpDelta is null or >= -3.0);
            bool perfBetter = cpuOkTemp && gpuOkTemp
                && ((cpuScoreDelta is >= 5.0) || (gpuScoreDelta is >= 5.0) || (gpuTgpDelta is >= 5.0));
            return coolerBoth || perfBetter;
        }

        bool cpuCooler = current.PeakCpuTempC.HasValue && baseline.PeakCpuTempC > 0
            && (baseline.PeakCpuTempC - current.PeakCpuTempC.Value) >= 3
            && (cpuScoreDelta is null or >= -3.0);
        bool cpuTempNotWorse = !current.PeakCpuTempC.HasValue || baseline.PeakCpuTempC <= 0
            || (current.PeakCpuTempC.Value - baseline.PeakCpuTempC) <= 1;
        bool cpuPerfBetter = cpuTempNotWorse && (cpuScoreDelta is >= 5.0);
        return cpuCooler || cpuPerfBetter;
    }

    internal static ThermalDeltaResult EvaluateThermalDelta(
        ThermalBaselineRecord? baseline,
        int currentPeakC,
        int? currentIdleC,
        bool? currentOnAcPower = null)
    {
        if (baseline is null)
        {
            return new ThermalDeltaResult(
                ThermalDeltaVerdict.NoBaseline,
                PeakDeltaC: 0,
                IdleDeltaC: null,
                Baseline: new ThermalBaselineRecord(DateTime.UtcNow, "", 0, null, currentPeakC, null, null, null, currentOnAcPower ?? true),
                CurrentPeakC: currentPeakC,
                CurrentIdleC: currentIdleC,
                CurrentOnAcPower: currentOnAcPower);
        }

        int peakDelta = currentPeakC - baseline.PeakCpuTempC;
        int? idleDelta = currentIdleC.HasValue && baseline.IdleCpuTempC.HasValue
            ? currentIdleC.Value - baseline.IdleCpuTempC.Value
            : null;
        var mismatch = EvaluateConditionMismatch(baseline, currentOnAcPower, currentPowerMode: null, currentDurationSeconds: null);

        var verdict = peakDelta switch
        {
            <= -4 => ThermalDeltaVerdict.Improved,
            < 5 => ThermalDeltaVerdict.Normal,
            < 8 => ThermalDeltaVerdict.Notice,
            _ => ThermalDeltaVerdict.MaintenanceRecommended
        };

        return new ThermalDeltaResult(
            verdict, peakDelta, idleDelta, baseline, currentPeakC, currentIdleC, currentOnAcPower,
            ConditionMismatch: mismatch.HasAny ? mismatch : null);
    }

    internal static ThermalDeltaResult EvaluateThermalDelta(
        ThermalBaselineRecord? baseline,
        ThermalLoadTestResult current,
        string? currentModelHint = null)
    {
        var slot = ResolveBaselineSlot(current.LoadProfile);
        int curCpuPeak = current.PeakCpuTempC ?? 0;
        int? curGpuPeak = current.PeakGpuTempC;

        if (baseline is null)
        {
            return new ThermalDeltaResult(
                ThermalDeltaVerdict.NoBaseline,
                PeakDeltaC: 0,
                IdleDeltaC: null,
                Baseline: CreateBaselineRecordFromResult(current, ""),
                CurrentPeakC: curCpuPeak,
                CurrentIdleC: current.IdleCpuTempC,
                CurrentOnAcPower: current.OnAcPower,
                CurrentGpuPeakC: curGpuPeak,
                CurrentPowerModeLabel: current.PowerModeLabel,
                CurrentDurationSeconds: current.DurationSeconds);
        }

        bool isCompositeComboBase = slot == ThermalBaselineSlot.CpuAndGpu && IsCompositeComboBaseline(baseline);
        int? idleDelta = current.IdleCpuTempC.HasValue && baseline.IdleCpuTempC.HasValue
            ? current.IdleCpuTempC.Value - baseline.IdleCpuTempC.Value
            : null;

        int peakDelta;
        int? gpuPeakDelta;
        double? cpuScoreDelta;
        double? gpuScoreDelta;
        double? cpuBaseDelta;
        double? gpuTgpDelta;
        int primaryTempDelta;
        double worstPerfDrop = 0.0;
        double? comboWattsDelta = null;
        double? curComboWattsOut = null;
        double? baseComboWattsOut = null;
        int displayedCurCpuC = curCpuPeak;
        int? displayedCurGpuC = curGpuPeak;

        if (isCompositeComboBase)
        {
            // Full Combo baseline stores standalone Stage 2/3 peaks & scores in PeakCpuTempC/PeakGpuTempC/CpuScore/GpuScore,
            // while Stage 4 simultaneous load metrics live in ComboCpuMedianC/ComboGpuMedianC/ComboCpuAvgW/ComboGpuAvgW.
            // Compare Stage 4 strictly apples-to-apples against Stage 4 so shared-budget runs never trigger false overheat verdicts.
            int? curComboCpuC = current.MeasureStats?.CpuTempC?.Median ?? current.SustainedCpuTempC ?? current.PeakCpuTempC;
            int? curComboGpuC = current.MeasureStats?.GpuTempC?.Median ?? current.AvgGpuTempC ?? current.PeakGpuTempC;
            double? curTotalW = ComputeSustainedCombinedWatts(current.GpuTargetIsDiscrete, current.SustainedCpuWatts, current.AvgGpuWatts);
            double? baseTotalW = ComputeSustainedCombinedWatts(baseline.GpuTargetIsDiscrete ?? current.GpuTargetIsDiscrete, baseline.ComboCpuAvgW, baseline.ComboGpuAvgW);

            if (!baseline.ComboCpuMedianC.HasValue && !baseline.ComboGpuMedianC.HasValue && !baseTotalW.HasValue)
            {
                return new ThermalDeltaResult(
                    ThermalDeltaVerdict.NoBaseline,
                    PeakDeltaC: 0,
                    IdleDeltaC: idleDelta,
                    Baseline: baseline,
                    CurrentPeakC: curCpuPeak,
                    CurrentIdleC: current.IdleCpuTempC,
                    CurrentOnAcPower: current.OnAcPower,
                    CurrentGpuPeakC: curGpuPeak,
                    CurrentPowerModeLabel: current.PowerModeLabel,
                    CurrentDurationSeconds: current.DurationSeconds);
            }

            displayedCurCpuC = curComboCpuC ?? curCpuPeak;
            displayedCurGpuC = curComboGpuC ?? curGpuPeak;
            curComboWattsOut = curTotalW;
            baseComboWattsOut = baseTotalW;
            peakDelta = curComboCpuC.HasValue && baseline.ComboCpuMedianC is > 0
                ? curComboCpuC.Value - baseline.ComboCpuMedianC.Value
                : 0;
            gpuPeakDelta = curComboGpuC.HasValue && baseline.ComboGpuMedianC is > 0
                ? curComboGpuC.Value - baseline.ComboGpuMedianC.Value
                : null;
            primaryTempDelta = gpuPeakDelta.HasValue
                ? (baseline.ComboCpuMedianC is > 0 ? Math.Max(peakDelta, gpuPeakDelta.Value) : gpuPeakDelta.Value)
                : peakDelta;
            comboWattsDelta = ComputeRelativeDeltaPercent(curTotalW, baseTotalW);
            if (comboWattsDelta.HasValue)
                worstPerfDrop = Math.Min(worstPerfDrop, comboWattsDelta.Value);
            cpuScoreDelta = null;
            gpuScoreDelta = null;
            cpuBaseDelta = null;
            gpuTgpDelta = null;
        }
        else
        {
            peakDelta = current.PeakCpuTempC.HasValue && baseline.PeakCpuTempC > 0
                ? current.PeakCpuTempC.Value - baseline.PeakCpuTempC
                : 0;
            gpuPeakDelta = curGpuPeak.HasValue && baseline.PeakGpuTempC.HasValue
                ? curGpuPeak.Value - baseline.PeakGpuTempC.Value
                : null;

            cpuScoreDelta = ComputeRelativeDeltaPercent(current.CpuScore, baseline.CpuScore);
            gpuScoreDelta = ComputeRelativeDeltaPercent(current.GpuScore, baseline.GpuScore);
            cpuBaseDelta = ComputeRelativeDeltaPercent(current.CpuBaseClockPercent, baseline.CpuBaseClockPercent);
            gpuTgpDelta = ComputeRelativeDeltaPercent(current.GpuTgpPercent, baseline.GpuTgpPercent);

            primaryTempDelta = slot switch
            {
                ThermalBaselineSlot.Gpu when gpuPeakDelta.HasValue => gpuPeakDelta.Value,
                ThermalBaselineSlot.CpuAndGpu when gpuPeakDelta.HasValue => Math.Max(peakDelta, gpuPeakDelta.Value),
                _ => peakDelta
            };

            if (slot != ThermalBaselineSlot.Gpu)
            {
                if (cpuScoreDelta.HasValue) worstPerfDrop = Math.Min(worstPerfDrop, cpuScoreDelta.Value);
                if (cpuBaseDelta.HasValue) worstPerfDrop = Math.Min(worstPerfDrop, cpuBaseDelta.Value);
            }
            if (slot != ThermalBaselineSlot.Cpu)
            {
                if (gpuScoreDelta.HasValue) worstPerfDrop = Math.Min(worstPerfDrop, gpuScoreDelta.Value);
                if (gpuTgpDelta.HasValue) worstPerfDrop = Math.Min(worstPerfDrop, gpuTgpDelta.Value);
            }
        }

        ThermalDeltaVerdict verdict;
        if (primaryTempDelta >= 8 || worstPerfDrop <= -20.0 || (primaryTempDelta >= 5 && worstPerfDrop <= -12.0))
            verdict = ThermalDeltaVerdict.MaintenanceRecommended;
        else if (primaryTempDelta >= 5 || worstPerfDrop <= -12.0)
            verdict = ThermalDeltaVerdict.Notice;
        else if ((primaryTempDelta <= -4 && worstPerfDrop > -5.0) || (isCompositeComboBase && comboWattsDelta is >= 8.0 && primaryTempDelta <= 1))
            verdict = ThermalDeltaVerdict.Improved;
        else
            verdict = ThermalDeltaVerdict.Normal;

        var mismatch = EvaluateConditionMismatch(
            baseline,
            current.OnAcPower,
            current.PowerModeLabel,
            current.DurationSeconds,
            currentGpuOcEnabled: current.LoadProfile != ThermalLoadProfile.AllCoreCooling && current.LoadProfile != ThermalLoadProfile.Light ? current.GpuOcEnabled : null,
            currentInitialCpuTempC: current.InitialCpuTempC,
            currentLoadProfile: current.LoadProfile,
            currentBenchVersion: current.BenchVersion,
            currentModelHint: currentModelHint,
            currentWarmupSeconds: current.WarmupDurationSeconds);
        bool isBetter = IsBetterThanBaseline(baseline, current, mismatch);

        return new ThermalDeltaResult(
            verdict,
            peakDelta,
            idleDelta,
            baseline,
            displayedCurCpuC,
            current.IdleCpuTempC,
            current.OnAcPower,
            GpuPeakDeltaC: gpuPeakDelta,
            CurrentGpuPeakC: displayedCurGpuC,
            CpuScoreDeltaPercent: cpuScoreDelta,
            GpuScoreDeltaPercent: gpuScoreDelta,
            CpuBaseClockDeltaPercent: cpuBaseDelta,
            GpuTgpDeltaPercent: gpuTgpDelta,
            CurrentPowerModeLabel: current.PowerModeLabel,
            CurrentDurationSeconds: current.DurationSeconds,
            ConditionMismatch: mismatch.HasAny ? mismatch : null,
            IsBetterThanBaseline: isBetter,
            ComboWattsDeltaPercent: comboWattsDelta,
            CurrentComboWatts: curComboWattsOut,
            BaselineComboWatts: baseComboWattsOut);
    }

    internal static bool IsSlotDegraded(ThermalDeltaResult? delta)
        => delta is { Verdict: ThermalDeltaVerdict.Notice or ThermalDeltaVerdict.MaintenanceRecommended };

    internal static CrossThermalDiagnosis EvaluateCrossThermalDiagnosis(
        ThermalDeltaResult? cpuDelta,
        ThermalDeltaResult? gpuDelta,
        ThermalDeltaResult? combinedDelta)
    {
        bool hasCpu = cpuDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline };
        bool hasGpu = gpuDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline };
        bool hasComb = combinedDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline };
        if (!hasCpu && !hasGpu && !hasComb)
            return new CrossThermalDiagnosis(CrossThermalDiagnosisKind.None, false, false, false, false, false, false, false);

        bool cpuBad = hasCpu && IsSlotDegraded(cpuDelta);
        bool gpuBad = hasGpu && IsSlotDegraded(gpuDelta);
        bool combBad = hasComb && IsSlotDegraded(combinedDelta);
        bool anyMismatch = (hasCpu && cpuDelta!.ConditionMismatch?.HasAny == true)
            || (hasGpu && gpuDelta!.ConditionMismatch?.HasAny == true)
            || (hasComb && combinedDelta!.ConditionMismatch?.HasAny == true);

        CrossThermalDiagnosisKind kind;
        if ((cpuBad && gpuBad) || combBad)
            kind = CrossThermalDiagnosisKind.GeneralCoolingDustFirst;
        else if (cpuBad && hasGpu && !gpuBad)
            kind = CrossThermalDiagnosisKind.CpuInterfaceSuspected;
        else if (gpuBad && hasCpu && !cpuBad)
            kind = CrossThermalDiagnosisKind.GpuInterfaceSuspected;
        else if (cpuBad || gpuBad)
            kind = CrossThermalDiagnosisKind.SingleSlotDegraded;
        else
            kind = CrossThermalDiagnosisKind.Healthy;

        return new CrossThermalDiagnosis(kind, cpuBad, gpuBad, combBad, hasCpu, hasGpu, hasComb, anyMismatch);
    }

    internal static string FormatCrossThermalDiagnosis(CrossThermalDiagnosis diagnosis) => diagnosis.Kind switch
    {
        CrossThermalDiagnosisKind.CpuInterfaceSuspected => L.T(
            "Перекрёстный диагноз: просел только CPU (GPU в норме) — вероятна проблема термопасты или прижима именно на процессоре.",
            "Cross-diagnosis: only CPU degraded (GPU is healthy) — suspect thermal paste or mounting pressure on the CPU.",
            "交叉诊断：仅 CPU 退化（GPU 正常）— 怀疑处理器硅脂老化或散热器压合不足。"),
        CrossThermalDiagnosisKind.GpuInterfaceSuspected => L.T(
            "Перекрёстный диагноз: просел только GPU (CPU в норме) — вероятна проблема термопасты или термопрокладок на видеочипе.",
            "Cross-diagnosis: only GPU degraded (CPU is healthy) — suspect thermal paste or pads on the GPU.",
            "交叉诊断：仅 GPU 退化（CPU 正常）— 怀疑显卡硅脂或导热垫老化。"),
        CrossThermalDiagnosisKind.GeneralCoolingDustFirst => L.T(
            "Перекрёстный диагноз: просело общее охлаждение — сначала почистите систему охлаждения от пыли и повторите прогон; если не помогло, меняйте термоинтерфейс.",
            "Cross-diagnosis: overall cooling degraded — clean dust from fans/heatsink first and re-run; if unchanged, replace thermal paste/pads.",
            "交叉诊断：整体散热退化 — 请先清理风扇与散热鳍片灰尘并复测；若无改善再更换硅脂/导热垫。"),
        CrossThermalDiagnosisKind.SingleSlotDegraded => L.T(
            "Перекрёстный диагноз: ухудшился один тест — выполните второй слот (CPU / GPU), чтобы точно локализовать причину.",
            "Cross-diagnosis: one slot degraded — run the other slot (CPU / GPU) to pinpoint the cause.",
            "交叉诊断：单项测试退化 — 建议补测另一项（CPU / GPU）以精确定位原因。"),
        CrossThermalDiagnosisKind.Healthy => L.T(
            "Перекрёстный диагноз: охлаждение соответствует эталону.",
            "Cross-diagnosis: cooling matches the saved baseline.",
            "交叉诊断：散热表现与基准一致。"),
        _ => string.Empty
    };

    internal static IReadOnlyList<ThermalAdviceItem> BuildThermalAdvice(
        ThermalLoadTestResult? tr,
        ThermalDeltaResult? delta = null,
        CrossThermalDiagnosis? crossDiag = null)
    {
        var items = new List<ThermalAdviceItem>(4);
        if (tr is null)
            return items;

        // 1. Suspend abort / Overheat / throttling / auto-stop / fan anomaly / TDR
        if (tr.InterruptedBySuspend || tr.Verdict == CoolingVerdict.InterruptedBySuspend)
        {
            items.Add(new(
                L.T("Тест прерван уходом системы в сон",
                    "Test aborted by system sleep",
                    "测试因系统休眠而中断"),
                L.T("Во время нагрузки система перешла в спящий режим (возможен критический перегрев, закрытие крышки или таймаут питания). Продолжение после пробуждения отключено, результат не засчитан.",
                    "The system entered sleep during load (possible overheat, lid close, or power timeout). Resuming after wake is disabled and the result is not counted.",
                    "负载期间系统进入休眠（可能因过热、合盖或电源超时）。唤醒后已禁止继续测试，本次结果无效。"),
                L.T("Проверьте температуру, отключите автосон на время теста, не закрывайте крышку и запустите тест заново от сети.",
                    "Check temperatures, disable sleep timeouts during testing, keep the lid open, and re-run on AC power.",
                    "请检查散热温度、测试期间关闭自动休眠、保持合盖打开并在插电状态下重新测试。"),
                StepBadgeLevel.Risk));
        }

        if (tr.ThermalAutoStopped || tr.GpuDeviceRemovedTdr || tr.FansNotSpinningUnderLoad || tr.FanAsymmetryDetected
            || tr.Verdict == CoolingVerdict.ThermalThrottling)
        {
            string tdrCode = !string.IsNullOrWhiteSpace(tr.GpuTdrReason) ? $" ({tr.GpuTdrReason})" : "";
            string found = tr.ThermalAutoStopped
                ? L.T("Аварийная остановка по перегреву", "Emergency overheat auto-stop", "触发过热保护自动停止")
                : tr.GpuDeviceRemovedTdr
                    ? L.T($"Произошёл сброс видеодрайвера (TDR){tdrCode}", $"GPU driver reset (TDR){tdrCode}", $"发生显卡驱动重置 (TDR){tdrCode}")
                    : tr.FansNotSpinningUnderLoad || tr.FanAsymmetryDetected
                        ? L.T("Аномалия работы вентиляторов", "Fan anomaly under load", "满载风扇异常")
                        : L.T("Перегрев / троттлинг под нагрузкой", "Overheat / throttling under load", "满载过热 / 降频");

            string meaning = tr.GpuDeviceRemovedTdr
                ? L.T("Видеокарта не удержала нагрузку — возможен перегрев GPU, нестабильный разгон или сбой видеодрайвера.", "The GPU could not sustain load — check GPU overheat, unstable overclock, or driver fault.", "显卡无法稳定完成负载 — 可能存在 GPU 过热、超频不稳定或驱动故障。")
                : tr.FansNotSpinningUnderLoad || tr.FanAsymmetryDetected
                    ? L.T("Один или оба кулера не выходят на рабочие обороты.", "One or both fans failed to ramp up properly.", "一个或多个风扇未达到正常转速。")
                    : L.T("Система охлаждения не успевает отводить тепло — частоты падают для защиты чипов.", "Cooling cannot dissipate heat fast enough — clocks drop to protect the chips.", "散热不足导致芯片降频保护。");

            string action = tr.GpuDeviceRemovedTdr
                ? L.T("Проверьте температуру GPU, сбросьте разгон памяти/ядра и обновите видеодрайвер, затем повторите тест.", "Check GPU temperatures, reset core/memory overclock, update the graphics driver, and re-run the test.", "请检查 GPU 温度、恢复核心/显存默认频率并更新显卡驱动后复测。")
                : tr.FansNotSpinningUnderLoad || tr.FanAsymmetryDetected
                    ? L.T("Проверьте, не заблокированы ли крыльчатки, и выполните осмотр в сервисе.", "Check for blocked fan blades or have the cooling assembly serviced.", "检查风扇是否卡滞，必要时送修。")
                    : crossDiag is { Kind: not CrossThermalDiagnosisKind.None and not CrossThermalDiagnosisKind.Healthy }
                        ? FormatCrossThermalDiagnosis(crossDiag)
                        : L.T("Очистите решётки/вентиляторы от пыли; если не поможет — замените термоинтерфейс.", "Clean dust from vents/fans; if unchanged, replace thermal paste/pads.", "清理出风口与风扇灰尘；若无改善请更换硅脂/导热垫。");

            items.Add(new(found, meaning, action,
                tr.ThermalAutoStopped || tr.GpuDeviceRemovedTdr || tr.FansNotSpinningUnderLoad ? StepBadgeLevel.Risk : StepBadgeLevel.Warning));
        }

        // 1b. VRAM integrity errors
        if (tr.VramErrorCount > 0)
        {
            items.Add(new(
                L.T($"Обнаружены ошибки видеопамяти (VRAM): {tr.VramErrorCount}",
                    $"Video memory (VRAM) errors detected: {tr.VramErrorCount}",
                    $"检测到显存 (VRAM) 错误：{tr.VramErrorCount}"),
                L.T("Проверка целостности буфера VRAM выявила искажения данных — память работает нестабильно или перегревается.",
                    "VRAM integrity verification detected data corruption — video memory is unstable or overheating.",
                    "显存完整性校验发现数据损坏 — 显存运行不稳定或温度过高。"),
                L.T("Обнаружены ошибки видеопамяти (VRAM) — снизьте разгон памяти GPU или проверьте охлаждение чипов памяти.",
                    "Video memory (VRAM) errors detected — reduce GPU memory overclock or inspect VRAM chip cooling.",
                    "检测到显存 (VRAM) 错误 — 请降低 GPU 显存超频幅度或检查显存芯片散热。"),
                StepBadgeLevel.Risk));
        }

        // 2. Low power / clock realization at moderate temps
        bool moderateCpu = tr.PeakCpuTempC is null or < 85;
        bool moderateGpu = tr.PeakGpuTempC is null or < 80;
        bool lowBase = tr.LoadProfile != ThermalLoadProfile.GpuD3d11 && tr.CpuBaseClockPercent is < 90.0 && moderateCpu;
        bool lowTgp = tr.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu && tr.GpuTgpPercent is < 80.0 && moderateGpu;
        if (lowBase || lowTgp)
        {
            string found = lowBase && lowTgp
                ? L.T($"Низкие % базы CPU ({tr.CpuBaseClockPercent:0}%) и TGP GPU ({tr.GpuTgpPercent:0}%) при умеренном нагреве",
                    $"Low CPU base clock ({tr.CpuBaseClockPercent:0}%) and GPU TGP ({tr.GpuTgpPercent:0}%) at moderate temps",
                    $"温度不高但 CPU 基准占比（{tr.CpuBaseClockPercent:0}%）与 GPU TGP（{tr.GpuTgpPercent:0}%）偏低")
                : lowBase
                    ? L.T($"Низкий % базовой частоты CPU ({tr.CpuBaseClockPercent:0}%) при умеренной температуре",
                        $"Low CPU base clock ({tr.CpuBaseClockPercent:0}%) at moderate temp",
                        $"温度不高但 CPU 基准频率占比偏低（{tr.CpuBaseClockPercent:0}%）")
                    : L.T($"Низкий % TGP видеокарты ({tr.GpuTgpPercent:0}%) при умеренной температуре",
                        $"Low GPU TGP ({tr.GpuTgpPercent:0}%) at moderate temp",
                        $"温度不高但显卡 TGP 占比偏低（{tr.GpuTgpPercent:0}%）");
            items.Add(new(
                found,
                L.T("Чипы упираются в лимит питания/прошивки, а не в температуру.", "Chips are held back by power/firmware limits rather than temperature.", "芯片受限于功耗墙或固件策略，而非温度。"),
                L.T("Проверьте подключение сети, выберите режим HUNTER / Производительный и отключите тихий лимит.", "Verify AC power, switch to HUNTER / Performance mode, and disable quiet power limits.", "确认已插电，切换至 HUNTER / 性能模式并关闭静音限功耗。"),
                StepBadgeLevel.Warning));
        }

        // 3. Sluggish cooldown
        if (tr.CoolDownDropC is < 8 && tr.CoolDownDurationSeconds >= 15 && tr.PeakCpuTempC is >= 75)
        {
            items.Add(new(
                L.T($"Медленное остывание (−{tr.CoolDownDropC.Value}°C за {tr.CoolDownDurationSeconds} с)",
                    $"Slow cool-down (−{tr.CoolDownDropC.Value}°C in {tr.CoolDownDurationSeconds}s)",
                    $"降温缓慢（{tr.CoolDownDurationSeconds} 秒仅降 {tr.CoolDownDropC.Value}°C）"),
                L.T("Затруднён отвод тепла после снятия нагрузки (пыльный радиатор или закрытые воздухозаборники).", "Residual heat is slow to escape (dusty fins or blocked air intake).", "撤去负载后余热散出偏慢（散热鳍片积灰或进风口受阻）。"),
                L.T("Обеспечьте свободный приток воздуха снизу и продуйте радиатор.", "Ensure unobstructed bottom airflow and clean dust from the heatsink.", "保持底部进风畅通并清理散热片灰尘。"),
                StepBadgeLevel.Warning));
        }

        // 4. Battery drain on AC
        if (tr.BatteryDrainedOnAc)
        {
            items.Add(new(
                L.T("Разряд АКБ при работе от сети", "Battery drained while plugged into AC", "插电状态下电池仍掉电"),
                L.T("Блок питания не покрывает пиковое потребление ноутбука под нагрузкой.", "The charger cannot supply peak load power.", "电源适配器功率不足以覆盖满载功耗。"),
                L.T("Используйте оригинальный зарядный блок номинальной мощности и проверьте кабель.", "Use the original rated charger and check the power cable.", "请使用原装足额功率充电器并检查线材。"),
                StepBadgeLevel.Warning));
        }

        // 5. Condition mismatch vs baseline (calm BenchVersion info note is shown separately, not as warning advice).
        if (tr.SettingsChangedDuringTest)
        {
            items.Add(new(
                L.T("Во время теста изменились настройки питания/разгона",
                    "Power or overclock settings changed during the test",
                    "测试期间电源或超频设置发生变化"),
                L.T("Смена схемы питания, режима BIOS, лимита CPU, Turbo Boost или смещений частот GPU искажает сравнение и блокирует отправку в таблицу ноутбуков.",
                    "Changing power plan, BIOS mode, CPU limit, Turbo Boost, or GPU clock offsets invalidates comparisons and blocks leaderboard submission.",
                    "切换电源计划、BIOS 模式、CPU 限制、睿频或 GPU 频率偏移会影响对比并阻止提交榜单。"),
                L.T("Выполните чистый прогон без изменения настроек и стороннего разгона.",
                    "Run a clean test without modifying settings or external overclocking.",
                    "请在不更改设置与第三方超频的情况下重新进行完整测试。"),
                StepBadgeLevel.Warning));
        }
        if (tr.WarmupAnomalyDetected)
        {
            items.Add(new(
                L.T("Резкий скачок скорости после прогрева (> +25%)",
                    "Sudden throughput jump after warm-up (> +25%)",
                    "预热后性能突然跃升（> +25%）"),
                L.T("Медианная скорость в начале замера выросла более чем на 25% относительно конца прогрева — результат помечен как нестабильный и не допускается в таблицу ноутбуков.",
                    "Median throughput at the start of measurement jumped by over 25% compared to late warm-up — marked unstable and excluded from the leaderboard.",
                    "测量初期中位性能较预热末期跃升超过 25% — 结果已标记为不稳定且不可提交至榜单。"),
                L.T("Закройте фоновые задачи, не меняйте питание/лимиты во время прогрева и повторите прогон.",
                    "Close background apps, avoid changing power/limits during warm-up, and re-run.",
                    "请关闭后台任务，勿在预热期间改变供电或功耗限制后复测。"),
                StepBadgeLevel.Warning));
        }
        if (delta?.ConditionMismatch is { HasAny: true } mm && !mm.HasOnlyBenchVersionDiff)
        {
            string mismatchAction = mm.ModelDiffers
                ? L.T("Сбросьте старый эталон или сохраните новый эталон для этой модели ноутбука.",
                    "Reset the old baseline or save a new baseline for this laptop model.",
                    "请重置旧基准或为当前机型保存新基准。")
                : (mm.InitialTempDiffers && !mm.PowerSourceDiffers && !mm.PowerModeDiffers && !mm.GpuOcDiffers && !mm.DurationDiffers)
                    ? L.T("Дайте ноутбуку остыть пару минут перед тестом или используйте пресет с прогревом 60 с.",
                        "Let the laptop cool down briefly before testing, or use a preset with 60s warm-up.",
                        "建议测试前先静置降温几分钟，或使用包含 60 秒预热的模式。")
                    : L.T("Повторите тест при тех же условиях (питание, режим BIOS, разгон GPU и длительность) для точного сравнения.",
                        "Re-run under identical AC, BIOS mode, GPU OC, and duration settings for an accurate comparison.",
                        "请在相同的供电、BIOS 模式、超频状态与时长下复测以保证对比准确。");
            items.Add(new(
                L.T("Условия прогона отличаются от эталона", "Run conditions differ from baseline", "测试条件与基准不一致"),
                FormatConditionMismatchWarning(mm).TrimStart('⚠', ' '),
                mismatchAction,
                StepBadgeLevel.Warning));
        }

        return items;
    }

    internal static string FormatThermalAdviceBlock(IReadOnlyList<ThermalAdviceItem> items)
    {
        if (items.Count == 0)
            return string.Empty;

        var lines = new List<string>(items.Count);
        foreach (var item in items)
        {
            lines.Add(L.T(
                $"• Что найдено: {item.Found}\n  Что значит: {item.Meaning}\n  Что сделать: {item.Action}",
                $"• Found: {item.Found}\n  Meaning: {item.Meaning}\n  Action: {item.Action}",
                $"• 发现：{item.Found}\n  说明：{item.Meaning}\n  建议：{item.Action}"));
        }
        return string.Join("\n", lines);
    }

    internal static BatteryRecalibrationAssessment EvaluateBatteryRecalibration(
        LaptopCheckupSnapshot snapshot,
        ThermalLoadTestResult? thermalResult = null,
        IReadOnlyList<BatteryPassportEntry>? passportHistory = null,
        BatteryProtectionMode? protectionMode = null,
        DateTime? lastFullCalibrationUtc = null,
        DateTime? nowUtc = null)
    {
        var reasons = new List<string>(3);
        var h = snapshot.HardwareHealth;
        var now = nowUtc ?? DateTime.UtcNow;

        // Sign A: Unplugged stress test energy vs OS % drop mismatch.
        if (thermalResult is { OnAcPower: false } tr && tr.AvgBatteryDischargeWatts.HasValue && tr.DurationSeconds >= 30)
        {
            int designMwh = snapshot.BatteryDesignMwh is > 1000 ? snapshot.BatteryDesignMwh.Value : 60000;
            double expectedPct = (tr.AvgBatteryDischargeWatts.Value * (tr.DurationSeconds / 3600.0)) / (designMwh / 1000.0) * 100.0;
            int actualDropPct = Math.Max(0, -(tr.BatteryDeltaPercent ?? 0));
            if (tr.BatteryRecalibrationSuspected || (expectedPct >= 2.0 && (actualDropPct == 0 || actualDropPct >= expectedPct * 2.0 || expectedPct >= actualDropPct * 2.5)))
            {
                reasons.Add(L.T(
                    $"Расход энергии в стресс-тесте ({tr.AvgBatteryDischargeWatts.Value:0.0} Вт) расходится с падением % заряда (−{actualDropPct}%).",
                    $"Stress-test energy draw ({tr.AvgBatteryDischargeWatts.Value:0.0} W) diverges from OS battery drop (−{actualDropPct}%).",
                    $"压测能耗（{tr.AvgBatteryDischargeWatts.Value:0.0} W）与系统电量下降（−{actualDropPct}%）明显不符。"));
            }
        }

        // Sign B: Unrealistic capacity / health vs cycle count.
        bool overCapacity = snapshot.BatteryFullMwh.HasValue && snapshot.BatteryDesignMwh is > 0
            && snapshot.BatteryFullMwh.Value > snapshot.BatteryDesignMwh.Value * 1.03
            && h.BatteryCycles is > 50;
        bool fullHealthHighCycles = h.BatteryHealthPercent is >= 100 && h.BatteryCycles is >= 150;
        if (overCapacity || fullHealthHighCycles)
        {
            reasons.Add(L.T(
                "Ёмкость или здоровье АКБ выглядят завышенными для текущего числа циклов.",
                "Reported battery capacity/health looks unrealistically high for the cycle count.",
                "结合循环次数看，当前报告的满电容量/健康度偏高。"));
        }

        // Sign C: Sharp FullMwh jump (>= 8%) in passport history OR long Home/Office limit without calibration.
        var history = passportHistory;
        if (history is not null && history.Count >= 2)
        {
            for (int i = 1; i < history.Count; i++)
            {
                int prev = history[i - 1].FullMwh;
                int curr = history[i].FullMwh;
                if (prev > 0 && curr > 0 && Math.Abs(curr - prev) / (double)prev >= 0.08)
                {
                    reasons.Add(L.T(
                        "В истории паспорта АКБ зафиксирован резкий скачок полной ёмкости (≥8%).",
                        "Battery passport history shows a sharp jump (≥8%) in full charge capacity.",
                        "电池历史记录中满电容量出现剧烈跳变（≥8%）。"));
                    break;
                }
            }
        }
        bool longLimit = protectionMode is BatteryProtectionMode.Home or BatteryProtectionMode.Office
            && h.BatteryCycles is >= 30
            && lastFullCalibrationUtc.HasValue
            && (now - lastFullCalibrationUtc.Value).TotalDays >= 90;
        if (longLimit)
        {
            reasons.Add(L.T(
                "Долго активен лимит заряда (Дом/Офис) без полной калибровки (≥90 дн.).",
                "Charge limit (Home/Office) has been active ≥90 days without a full calibration cycle.",
                "长期开启充电上限（家用/办公）且已超过 90 天未完整校准。"));
        }

        return new BatteryRecalibrationAssessment(reasons.Count > 0, reasons);
    }

    internal static string FormatThermalDeltaSummary(ThermalDeltaResult delta)
    {
        if (delta.Verdict == ThermalDeltaVerdict.NoBaseline)
            return L.T("Эталон ещё не сохранён.", "No baseline saved yet.", "尚未保存温度基准。");

        var slot = ResolveBaselineSlot(delta.Baseline.LoadProfile);
        string dateStr = delta.Baseline.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string status = delta.Verdict switch
        {
            ThermalDeltaVerdict.Improved => L.T("охлаждение улучшилось", "cooling improved", "散热性能改善"),
            ThermalDeltaVerdict.Normal => L.T("в пределах нормы", "within normal range", "在正常范围内"),
            ThermalDeltaVerdict.Notice => L.T("заметен рост нагрева — проверьте вентиляционные решётки", "noticeable temp rise — check air vents", "温度明显上升 — 请检查出风口"),
            ThermalDeltaVerdict.MaintenanceRecommended => L.T("рекомендуется чистка от пыли / замена термопасты", "dust cleaning / repaste recommended", "建议清灰 / 更换硅脂"),
            _ => ""
        };

        bool isCompositeCombo = slot == ThermalBaselineSlot.CpuAndGpu && IsCompositeComboBaseline(delta.Baseline);
        int baseCpuTemp = isCompositeCombo ? (delta.Baseline.ComboCpuMedianC ?? 0) : delta.Baseline.PeakCpuTempC;
        int? baseGpuTemp = isCompositeCombo ? delta.Baseline.ComboGpuMedianC : delta.Baseline.PeakGpuTempC;

        var metricParts = new List<string>(5);
        if (slot != ThermalBaselineSlot.Gpu && baseCpuTemp > 0 && delta.CurrentPeakC > 0)
        {
            string s = delta.PeakDeltaC > 0 ? "+" : "";
            metricParts.Add($"CPU {delta.CurrentPeakC}°C vs {baseCpuTemp}°C ({s}{delta.PeakDeltaC}°C)");
        }
        if (slot != ThermalBaselineSlot.Cpu && delta.GpuPeakDeltaC.HasValue && delta.CurrentGpuPeakC.HasValue && baseGpuTemp is > 0)
        {
            string s = delta.GpuPeakDeltaC.Value > 0 ? "+" : "";
            metricParts.Add($"GPU {delta.CurrentGpuPeakC.Value}°C vs {baseGpuTemp.Value}°C ({s}{delta.GpuPeakDeltaC.Value}°C)");
        }
        if (delta.ComboWattsDeltaPercent.HasValue
            && (Math.Abs(delta.ComboWattsDeltaPercent.Value) >= 3.0 || metricParts.Count == 0))
        {
            string wUnit = L.T(" Вт", " W", " W");
            string pctText = delta.ComboWattsDeltaPercent.Value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";
            if (delta.CurrentComboWatts.HasValue && delta.BaselineComboWatts.HasValue)
            {
                string curW = Math.Round(delta.CurrentComboWatts.Value, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                string basW = Math.Round(delta.BaselineComboWatts.Value, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
                metricParts.Add($"⚡ {curW}{wUnit} vs {basW}{wUnit} ({pctText})");
            }
            else
            {
                metricParts.Add($"⚡ {pctText}");
            }
        }
        if (metricParts.Count == 0 && !isCompositeCombo)
        {
            string s = delta.PeakDeltaC > 0 ? "+" : "";
            metricParts.Add($"{delta.CurrentPeakC}°C vs {delta.Baseline.PeakCpuTempC}°C ({s}{delta.PeakDeltaC}°C)");
        }
        if (delta.CpuScoreDeltaPercent.HasValue && Math.Abs(delta.CpuScoreDeltaPercent.Value) >= 3.0)
            metricParts.Add($"CPU Score {delta.CpuScoreDeltaPercent.Value:+0.0;-0.0;0.0}%");
        if (delta.GpuScoreDeltaPercent.HasValue && Math.Abs(delta.GpuScoreDeltaPercent.Value) >= 3.0)
            metricParts.Add($"GPU Score {delta.GpuScoreDeltaPercent.Value:+0.0;-0.0;0.0}%");
        if (delta.GpuTgpDeltaPercent.HasValue && Math.Abs(delta.GpuTgpDeltaPercent.Value) >= 3.0)
            metricParts.Add($"TGP {delta.GpuTgpDeltaPercent.Value:+0.0;-0.0;0.0}%");

        string mismatchNote = delta.ConditionMismatch is { HasAny: true } mm
            ? " " + FormatConditionMismatchWarning(mm)
            : delta.CurrentOnAcPower.HasValue && delta.CurrentOnAcPower.Value != delta.Baseline.OnAcPower
                ? L.T(" (внимание: разный режим питания сеть/АКБ)", " (note: AC/battery source differs from baseline)", "（注意：供电方式与基准不同）")
                : "";

        return L.T(
            $"[{FormatBaselineSlotLabel(slot)}] {string.Join(" • ", metricParts)} ({dateStr}) — {status}.{mismatchNote}",
            $"[{FormatBaselineSlotLabel(slot)}] {string.Join(" • ", metricParts)} ({dateStr}) — {status}.{mismatchNote}",
            $"[{FormatBaselineSlotLabel(slot)}] {string.Join(" • ", metricParts)}（{dateStr}）— {status}。{mismatchNote}");
    }

    internal static CheckStepOutcome EvaluateCoreOutcome(LaptopCheckupState state)
    {
        var h = state.Snapshot.HardwareHealth;
        bool hasCriticalPnp = h.DeviceErrors.Any(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        bool hasDiskWarn = h.Disks.Any(d => d.Warning);
        bool ramFailed = state.RamTestResult is { Passed: false };

        if (hasCriticalPnp || hasDiskWarn || ramFailed)
            return CheckStepOutcome.Failed;
        if (h.BatteryHealthPercent is < 65)
            return CheckStepOutcome.Warning;
        return CheckStepOutcome.Passed;
    }

    internal static CheckStepOutcome EvaluateThermalOutcome(ThermalLoadTestResult? tr)
    {
        if (tr is null)
            return CheckStepOutcome.NotTested;
        return tr.Verdict switch
        {
            CoolingVerdict.OverheatAutoStop or CoolingVerdict.FanAnomaly or CoolingVerdict.GpuTdrDetected or CoolingVerdict.InterruptedBySuspend => CheckStepOutcome.Failed,
            CoolingVerdict.ThermalThrottling or CoolingVerdict.WeakCharger or CoolingVerdict.VramErrorsDetected => CheckStepOutcome.Warning,
            CoolingVerdict.Excellent or CoolingVerdict.Normal => CheckStepOutcome.Passed,
            _ => CheckStepOutcome.NotTested
        };
    }

    internal static OverallCheckupVerdict EvaluateOverallVerdict(LaptopCheckupState state)
    {
        CheckStepOutcome core = EvaluateCoreOutcome(state);
        CheckStepOutcome therm = EvaluateThermalOutcome(state.ThermalResult);
        var outcomes = new[] { core, state.ScreenOutcome, state.KeyboardOutcome, state.MediaOutcome, therm };
        int completed = outcomes.Count(o => o is not CheckStepOutcome.NotTested and not CheckStepOutcome.Skipped);

        CheckStepOutcome overall;
        if (outcomes.Any(o => o == CheckStepOutcome.Failed))
            overall = CheckStepOutcome.Failed;
        else if (outcomes.Any(o => o == CheckStepOutcome.Warning))
            overall = CheckStepOutcome.Warning;
        else if (completed > 0)
            overall = CheckStepOutcome.Passed;
        else
            overall = CheckStepOutcome.NotTested;

        string headline = overall switch
        {
            CheckStepOutcome.Failed => L.T($"Обнаружены критичные замечания ({completed}/5 шагов)", $"Critical issues found ({completed}/5 steps)", $"发现严重问题（已完成 {completed}/5 步）"),
            CheckStepOutcome.Warning => L.T($"Есть замечания — проверьте детали ({completed}/5 шагов)", $"Warnings detected — review details ({completed}/5 steps)", $"发现注意事项 — 请查看详情（已完成 {completed}/5 步）"),
            CheckStepOutcome.Passed => L.T($"Проверенные узлы в порядке ({completed}/5 шагов)", $"Tested components look healthy ({completed}/5 steps)", $"已检测项目均正常（已完成 {completed}/5 步）"),
            _ => L.T("Проверка ещё не завершена", "Checkup not completed yet", "检测尚未完成")
        };

        return new OverallCheckupVerdict(overall, completed, 5, headline);
    }

    internal static string FormatOutcomeLabel(CheckStepOutcome outcome) => outcome switch
    {
        CheckStepOutcome.Passed => L.T("OK", "OK", "正常"),
        CheckStepOutcome.Warning => L.T("Замечание", "Warning", "注意"),
        CheckStepOutcome.Failed => L.T("Дефект", "Issue", "异常"),
        CheckStepOutcome.Skipped => L.T("Пропущено", "Skipped", "已跳过"),
        _ => L.T("Не проверено", "Not tested", "未测试")
    };

    internal static readonly int[] MotionClaritySpeedsPxPerSec = [480, 960, 1440];

    internal static IReadOnlyList<ScreenTestModeInfo> GetScreenTestModes() =>
    [
        new(Color.Black, ScreenTestPatternKind.Solid,
            "Чёрный", "Black", "黑色",
            "Проверьте засветы по краям (backlight bleed), свечение IPS и яркие «горячие» субпиксели.",
            "Check edge backlight bleed, IPS glow, and bright stuck subpixels.",
            "检查边缘漏光、IPS 发光以及亮点/坏点。"),
        new(Color.White, ScreenTestPatternKind.Solid,
            "Белый", "White", "白色",
            "Проверьте равномерность белого, цветовой тинт, пятна/пыль под матрицей и тёмные битые пиксели.",
            "Check white uniformity, color tint, dust spots under the panel, and dark dead pixels.",
            "检查白屏均匀度、偏色、灰尘斑点及暗点/坏点。"),
        new(Color.Red, ScreenTestPatternKind.Solid,
            "Красный", "Red", "红色",
            "Ищите точки другого цвета (битые или залипшие красные субпиксели) и вертикальные полосы.",
            "Look for off-color dots (dead or stuck red subpixels) and vertical banding.",
            "查找异色点（红色坏点或常亮点）及竖纹。"),
        new(Color.Lime, ScreenTestPatternKind.Solid,
            "Зелёный", "Green", "绿色",
            "Зелёный канал самый заметный — внимательно осмотрите углы и центр на тёмные точки и пятна.",
            "Green is the brightest channel — inspect corners and center for dark dots or patches.",
            "绿色最显眼，请重点观察四角与中心是否有暗点或斑块。"),
        new(Color.Blue, ScreenTestPatternKind.Solid,
            "Синий", "Blue", "蓝色",
            "Проверьте равномерность синего цвета, отсутствие тёмных пикселей и пятен.",
            "Check blue uniformity and look for dark dead pixels or patches.",
            "检查蓝色均匀度，确认无暗点或色块。"),
        new(Color.FromArgb(128, 128, 128), ScreenTestPatternKind.Solid,
            "Серый 50%", "Gray 50%", "50% 灰",
            "Лучший фон для проверки эффекта «грязного экрана» (DSE), полос и остаточного изображения (выгорания OLED).",
            "Best pattern to spot dirty screen effect (DSE), vertical bands, and OLED burn-in.",
            "最适合检查脏屏效应 (DSE)、竖纹及 OLED 残影/烧屏。"),
        new(Color.Black, ScreenTestPatternKind.Gradient,
            "Градиент", "Gradient", "渐变",
            "Оцените плавность переходов: резкие «ступеньки» (бандинг) указывают на ограниченный битрейт или 6-битную матрицу.",
            "Check smooth tonal transitions: sharp steps (banding) indicate 6-bit panel limits or LUT issues.",
            "检查色彩过渡是否平滑，明显阶梯纹（色阶断层）代表色深受限或校色异常。"),
        new(Color.FromArgb(24, 24, 24), ScreenTestPatternKind.Grid,
            "Сетка", "Grid", "网格",
            "Проверьте геометрию линий, отсутствие искажений и чёткость пикселей по всему полю экрана.",
            "Check line geometry, absence of distortion, and pixel sharpness across the display.",
            "检查线条笔直度、无畸变及全屏像素清晰度。"),
        new(Color.FromArgb(20, 24, 34), ScreenTestPatternKind.UfoGhosting,
            "Шлейфы и отклик", "Ghosting & response", "拖影与响应",
            "Следите взглядом за ракетой и полосами позади неё (1/2/3 — скорость) на тёмном, сером и светлом фоне: тёмный хвост — медленный отклик, светлый ореол — переразгон пикселей (overshoot).",
            "Track the rocket and trailing contrast bars (1/2/3 — speed) on dark, gray, and light bands: dark trails = slow response, bright halos = overshoot.",
            "目光跟随移动火箭与尾部对比条（1/2/3 调速）对比深/灰/浅背景：暗色拖尾为响应慢，亮色光晕为过冲。"),
        new(Color.FromArgb(14, 18, 26), ScreenTestPatternKind.UfoFrameSkipping,
            "Пропуск кадров (фото-тест)", "Frame skipping (camera test)", "跳帧检测（相机实拍）",
            "Фото-тест для камеры телефона (выдержка 1/10 с): глазами мигание выглядит быстрым — это нормально. На фото горящие клетки 12×5 должны идти подряд без пробелов.",
            "Camera photo test (1/10 s shutter): rapid flashing is normal to the eye. In the photo, lit cells on the 12×5 grid must form an unbroken streak with no gaps.",
            "手机相机实拍测试（1/10 秒快门）：肉眼看闪烁很快属正常。照片中 12×5 网格亮起的方块应连续无空缺。"),
        new(Color.FromArgb(18, 22, 30), ScreenTestPatternKind.UfoMotionClarity,
            "Чёткость в движении (сравнение FPS)", "Motion clarity (FPS comparison)", "动态清晰度（帧率对比）",
            "Сравните 3 полосы FPS (Макс. Гц / 60 / 24 или 60 / 30 / 15 на 60 Гц экранах). Клавиши 1/2/3 или ↑/↓ меняют скорость, справа сверху — живые FPS и джиттер.",
            "Compare 3 FPS lanes (Max Hz / 60 / 24, or 60 / 30 / 15 on 60 Hz panels). Press 1/2/3 or ↑/↓ to switch speed; live FPS & jitter are top-right.",
            "对比三条帧率轨道（高刷屏为 最高/60/24，60 Hz 屏为 60/30/15）。按 1/2/3 或 ↑/↓ 切换速度，右上角显示实时 FPS 与抖动。")
    ];

    internal static string FormatStepBadgeStatus(StepBadgeLevel level) => level switch
    {
        StepBadgeLevel.Normal => L.T("Норма", "Normal", "正常"),
        StepBadgeLevel.Warning => L.T("Внимание", "Warning", "注意"),
        StepBadgeLevel.Risk => L.T("Риск", "Risk", "风险"),
        _ => L.T("Не проверено", "Not tested", "未测试")
    };

    private static StepBadgeLevel MaxLevel(StepBadgeLevel a, StepBadgeLevel b)
        => (StepBadgeLevel)Math.Max((int)a, (int)b);

    private static StepBadgeLevel OutcomeToBadge(CheckStepOutcome outcome) => outcome switch
    {
        CheckStepOutcome.Passed => StepBadgeLevel.Normal,
        CheckStepOutcome.Warning => StepBadgeLevel.Warning,
        CheckStepOutcome.Failed => StepBadgeLevel.Risk,
        _ => StepBadgeLevel.NotTested
    };

    internal static IReadOnlyDictionary<CoreCardGroup, CoreGroupEvaluation> EvaluateCoreGroups(LaptopCheckupState state)
    {
        var s = state.Snapshot;
        var h = s.HardwareHealth;

        // 1. System & Security
        bool hasCriticalPnp = h.DeviceErrors.Any(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        bool hasWhea = s.Stability is { ReadSucceeded: true, WheaLoggerCount: > 0 };
        bool hasCrashWarn = s.Stability is { ReadSucceeded: true } st && (st.KernelPower41Count + st.BugCheck1001Count > 0);
        StepBadgeLevel sysLevel = (s.WindowsLocks?.RiskLevel == LockRiskLevel.Risk || hasCriticalPnp || hasWhea)
            ? StepBadgeLevel.Risk
            : (s.WindowsLocks?.RiskLevel == LockRiskLevel.Notice || hasCrashWarn)
                ? StepBadgeLevel.Warning
                : StepBadgeLevel.Normal;
        string sysTip = sysLevel switch
        {
            StepBadgeLevel.Risk => L.T("Обнаружен риск: корпоративная блокировка MDM, критические ошибки устройств или аппаратные сбои WHEA.", "Risk found: corporate MDM lock, critical device errors, or WHEA hardware errors.", "发现风险：企业 MDM 锁、关键设备错误或 WHEA 硬件报错。"),
            StepBadgeLevel.Warning => L.T("Есть предупреждения: нештатные выключения/BSOD за 30 дней или BitLocker/активация требуют внимания.", "Notice: unexpected shutdowns/BSOD in 30d, or BitLocker/activation requires review.", "存在提醒：近 30 天有异常关机/蓝屏，或需检查 BitLocker/激活状态。"),
            _ => L.T("ОС, защита загрузки и журнал сбоев за 30 дней в норме.", "OS, boot security, and 30-day crash log look clean.", "系统、启动安全与近 30 天稳定性记录正常。")
        };

        // 2. CPU, GPU & RAM
        bool isSingleChannel = s.RamDetails is { } rd
            && (rd.ChannelMode.Contains("Single", StringComparison.OrdinalIgnoreCase)
                || rd.ChannelMode.Contains("однокан", StringComparison.OrdinalIgnoreCase));
        StepBadgeLevel cpuRamLevel = state.RamTestResult is { Passed: false }
            ? StepBadgeLevel.Risk
            : (isSingleChannel || h.RamTempC is >= 70)
                ? StepBadgeLevel.Warning
                : StepBadgeLevel.Normal;
        string cpuRamTip = cpuRamLevel switch
        {
            StepBadgeLevel.Risk => L.T("Тест оперативной памяти выявил ошибки — вероятна неисправность модуля ОЗУ.", "RAM quick test reported errors — memory module may be faulty.", "内存快速测试发现错误，内存条可能存在故障。"),
            StepBadgeLevel.Warning => L.T("Одноканальный режим ОЗУ снижает производительность iGPU/CPU либо повышена температура ОЗУ (≥70 °C).", "Single-channel RAM limits performance or RAM temperature is ≥70 °C.", "单通道内存会限制性能，或内存温度 ≥70 °C。"),
            _ => L.T("Процессор, графика и ОЗУ без замечаний.", "CPU, GPU, and RAM look healthy.", "CPU、显卡与内存状态正常。")
        };

        // 3. SSD Storage
        StepBadgeLevel ssdLevel = h.Disks.Any(d => d.Warning)
            ? StepBadgeLevel.Risk
            : state.SsdSpeedResult is { IsSlowWarning: true }
                ? StepBadgeLevel.Warning
                : StepBadgeLevel.Normal;
        string ssdTip = ssdLevel switch
        {
            StepBadgeLevel.Risk => L.T("SMART накопителя сообщает о предупреждении или износе — сохраните важные данные.", "SMART reported a disk warning or high wear — back up data.", "SMART 报告硬盘预警或损耗过高，请及时备份数据。"),
            StepBadgeLevel.Warning => L.T("Низкая скорость последовательного чтения SSD — проверьте заполненность, нагрев или интерфейс.", "Low sequential SSD read speed — check free space, heat, or bus link.", "SSD 连续读取速度偏低，请检查剩余空间、温度或接口。"),
            _ => L.T("Накопители SSD в норме (SMART без ошибок).", "SSD storage looks healthy (SMART clean).", "SSD 状态正常（SMART 无报错）。")
        };

        // 4. Battery & Cooling
        StepBadgeLevel batLevel = (h.BatteryHealthPercent is < 50 || h.BatteryTempC is >= 45)
            ? StepBadgeLevel.Risk
            : (h.BatteryHealthPercent is >= 50 and < 75 || h.BatteryTempC is >= 40)
                ? StepBadgeLevel.Warning
                : StepBadgeLevel.Normal;
        string batTip = batLevel switch
        {
            StepBadgeLevel.Risk => L.T("Критический износ АКБ (<50%) или сильный нагрев батареи (≥45 °C).", "Severe battery wear (<50%) or high battery temperature (≥45 °C).", "电池严重损耗（<50%）或温度过高（≥45 °C）。"),
            StepBadgeLevel.Warning => L.T("Заметный износ АКБ (50–74%) или повышенная температура (40–44 °C).", "Notable battery wear (50–74%) or warm battery (40–44 °C).", "电池有一定损耗（50–74%）或温度偏高（40–44 °C）。"),
            _ => L.T("Здоровье и температура аккумулятора в норме.", "Battery health and temperature look normal.", "电池健康度与温度正常。")
        };

        // 5. Network
        StepBadgeLevel netLevel = s.WifiLink is { IsRadioOn: true, IsConnected: true, SignalQualityPercent: < 35 }
            ? StepBadgeLevel.Warning
            : StepBadgeLevel.Normal;
        string netTip = netLevel == StepBadgeLevel.Warning
            ? L.T("Слабый сигнал Wi-Fi (<35%) — проверьте расстояние до роутера или антенны ноутбука.", "Weak Wi-Fi signal (<35%) — check distance to router or laptop antennas.", "Wi-Fi 信号较弱（<35%），请靠近路由器或检查天线。")
            : L.T("Сетевой адаптер и параметры линка в норме (SSID/MAC скрыты).", "Network adapter and link parameters look normal (SSID/MAC hidden).", "无线网卡与连接参数正常（已隐藏 SSID/MAC）。");

        return new Dictionary<CoreCardGroup, CoreGroupEvaluation>
        {
            [CoreCardGroup.SystemSecurity] = new(CoreCardGroup.SystemSecurity, sysLevel, sysTip),
            [CoreCardGroup.CpuGpuRam] = new(CoreCardGroup.CpuGpuRam, cpuRamLevel, cpuRamTip),
            [CoreCardGroup.StorageSsd] = new(CoreCardGroup.StorageSsd, ssdLevel, ssdTip),
            [CoreCardGroup.BatteryCooling] = new(CoreCardGroup.BatteryCooling, batLevel, batTip),
            [CoreCardGroup.Network] = new(CoreCardGroup.Network, netLevel, netTip)
        };
    }

    internal static StepTabEvaluation EvaluateStepTab(int stepIndex, LaptopCheckupState state, bool isInitialScanning = false)
    {
        switch (stepIndex)
        {
            case 0:
            {
                if (isInitialScanning)
                {
                    return new(0, StepBadgeLevel.NotTested, FormatStepBadgeStatus(StepBadgeLevel.NotTested), null,
                        L.T("Идёт пассивное сканирование узлов и датчиков.", "Passive hardware and sensor scan is running.", "正在进行被动硬件与传感器扫描。"));
                }
                var groups = EvaluateCoreGroups(state);
                int normalCount = groups.Values.Count(g => g.Level == StepBadgeLevel.Normal);
                StepBadgeLevel level = OutcomeToBadge(EvaluateCoreOutcome(state));
                foreach (var g in groups.Values)
                    level = MaxLevel(level, g.Level);
                return new(0, level, FormatStepBadgeStatus(level), $"{normalCount}/5",
                    L.T($"Узлы: {FormatStepBadgeStatus(level)} ({normalCount}/5 групп в норме). Без пробуждения dGPU.",
                        $"Core hardware: {FormatStepBadgeStatus(level)} ({normalCount}/5 groups normal). D3cold-safe.",
                        $"核心硬件：{FormatStepBadgeStatus(level)}（{normalCount}/5 项正常），不唤醒独显。"));
            }
            case 1:
            {
                var lvl = OutcomeToBadge(state.ScreenOutcome);
                string? score = state.ScreenOutcome switch
                {
                    CheckStepOutcome.Passed => "100%",
                    CheckStepOutcome.Warning => "70%",
                    CheckStepOutcome.Failed => "0%",
                    _ => null
                };
                return new(1, lvl, FormatStepBadgeStatus(lvl), score,
                    L.T("Экран: 11 режимов (заливки, градиент, сетка и 3 теста плавности/отклика до 360 Гц).",
                        "Display: 11 modes (solid fills, gradient, grid, and 3 motion/response tests up to 360 Hz).",
                        "屏幕检测：11 种模式（纯色、渐变、网格及 3 项高达 360 Hz 动态响应测试）。"));
            }
            case 2:
            {
                var lvl = OutcomeToBadge(state.KeyboardOutcome);
                if (lvl == StepBadgeLevel.Normal && (!string.IsNullOrWhiteSpace(state.KeyChatterWarning) || !string.IsNullOrWhiteSpace(state.MouseDoubleClickWarning)))
                    lvl = StepBadgeLevel.Warning;
                string? score = (state.TestedKeysCount > 0 || state.IsTouchpadVerified)
                    ? L.T($"{state.TestedKeysCount} кл.", $"{state.TestedKeysCount} keys", $"{state.TestedKeysCount} 键")
                    : null;
                return new(2, lvl, FormatStepBadgeStatus(lvl), score,
                    L.T("Клавиатура (вкл. L/R-модификаторы и детектор дребезга) и тест тачпада/мыши.",
                        "Keyboard (incl. L/R modifiers and chatter detector) plus touchpad/mouse check.",
                        "键盘（含左右修饰键与连击抖动检测）及触控板/鼠标测试。"));
            }
            case 3:
            {
                var lvl = OutcomeToBadge(state.MediaOutcome);
                string? score = (state.MicPeakPercent >= 8 || state.MicLoopbackVerified)
                    ? $"🎙 {state.MicPeakPercent}%"
                    : null;
                return new(3, lvl, FormatStepBadgeStatus(lvl), score,
                    L.T("Проверка стереодинамиков, свипа дребезга, микрофона (пик + 3 с запись) и камеры.",
                        "Stereo speakers, rattle sweep, microphone (peak + 3s loopback), and camera check.",
                        "立体声扬声器、破音扫频、麦克风（峰值 + 3 秒回放）与摄像头检测。"));
            }
            case 4:
            {
                var lvl = OutcomeToBadge(EvaluateThermalOutcome(state.ThermalResult));
                var coolInfo = ResolveEffectiveCoolingSummary(state);
                int? effCool = coolInfo.PrimaryScore;
                string? score = state.ThermalResult is { } tr
                    ? (effCool.HasValue
                        ? (coolInfo.IsPartialSingleChip
                            ? $"{effCool.Value}/100 ({(coolInfo.Scope == "gpu" ? "GPU" : "CPU")})"
                            : $"{effCool.Value}/100")
                        : (tr.PeakCpuTempC.HasValue ? $"{tr.PeakCpuTempC.Value}°C" : null))
                    : null;
                string coolFormatted = FormatCoolingSummaryForReport(coolInfo);
                string tip = !string.IsNullOrWhiteSpace(coolFormatted)
                    ? L.T($"Бенчмарк CPU / GPU • охлаждение: {coolFormatted}.",
                        $"CPU / GPU Benchmark • cooling: {coolFormatted}.",
                        $"CPU / GPU 基准测试 • 散热：{coolFormatted}。")
                    : L.T("Бенчмарк CPU / GPU, графики телеметрии и сравнение с эталоном модели.",
                        "CPU / GPU Benchmark, live charts, and baseline comparison.",
                        "CPU / GPU 基准测试、实时曲线与基准对比。");
                return new(4, lvl, FormatStepBadgeStatus(lvl), score, tip);
            }
            default:
            {
                var ov = EvaluateOverallVerdict(state);
                var lvl = OutcomeToBadge(ov.OverallOutcome);
                return new(5, lvl, FormatStepBadgeStatus(lvl), $"{ov.CompletedSteps}/{ov.TotalSteps}",
                    L.T($"Итоговый отчёт: {ov.Headline}. Экспорт в HTML, PNG или текст (без личных данных).",
                        $"Summary report: {ov.Headline}. Export to sanitized HTML, PNG, or text.",
                        $"综合报告：{ov.Headline}。可导出脱敏 HTML、PNG 或文本。"));
            }
        }
    }

    internal static IReadOnlyList<StepTabEvaluation> EvaluateAllStepTabs(LaptopCheckupState state, bool isInitialScanning = false)
    {
        var list = new List<StepTabEvaluation>(6);
        for (int i = 0; i < 6; i++)
            list.Add(EvaluateStepTab(i, state, isInitialScanning));
        return list;
    }

    private static string BuildBatteryLine(LaptopCheckupSnapshot s)
    {
        var r = s.HardwareHealth;
        if (!r.BatteryHealthPercent.HasValue)
            return L.T("нет данных", "unavailable", "未知");
        int hp = r.BatteryHealthPercent.Value;
        int wear = Math.Max(0, 100 - hp);
        string cyc = r.BatteryCycles.HasValue ? L.T($", {r.BatteryCycles} циклов", $", {r.BatteryCycles} cycles", $"，{r.BatteryCycles} 次循环") : "";
        string mwh = s.BatteryFullMwh.HasValue && s.BatteryDesignMwh.HasValue
            ? $" ({s.BatteryFullMwh.Value}/{s.BatteryDesignMwh.Value} mWh)"
            : "";
        return L.T($"{hp}% (износ {wear}%{cyc}){mwh}", $"{hp}% (wear {wear}%{cyc}){mwh}", $"{hp}%（损耗 {wear}%{cyc}）{mwh}");
    }

    internal static string? FormatVramStatusTag(ThermalLoadTestResult tr)
    {
        if (tr.VramAllocatedMb <= 0 && tr.VramErrorCount <= 0)
            return null;

        if (tr.VramErrorCount > 0)
        {
            return tr.VramAllocatedMb > 0
                ? L.T($"VRAM {tr.VramAllocatedMb} МБ (⚠ ошибок: {tr.VramErrorCount})",
                    $"VRAM {tr.VramAllocatedMb} MB (⚠ errors: {tr.VramErrorCount})",
                    $"显存 {tr.VramAllocatedMb} MB（⚠ 错误：{tr.VramErrorCount}）")
                : L.T($"VRAM (⚠ ошибок: {tr.VramErrorCount})",
                    $"VRAM (⚠ errors: {tr.VramErrorCount})",
                    $"显存（⚠ 错误：{tr.VramErrorCount}）");
        }

        return L.T($"VRAM {tr.VramAllocatedMb} МБ (целостность OK)",
            $"VRAM {tr.VramAllocatedMb} MB (integrity OK)",
            $"显存 {tr.VramAllocatedMb} MB（校验正常）");
    }

    internal static string GetAppVersionThreePart()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v is null)
            return "1.7.0";
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    internal static string? ResolveLeaderboardPresetName(ThermalLoadTestResult tr)
    {
        if (tr.DurationSeconds >= 270)
            return "Deep";
        if (tr.DurationSeconds >= 105)
            return "Standard";
        return null;
    }

    internal static LeaderboardEligibility EvaluateLeaderboardEligibility(LaptopCheckupState state)
    {
        if (!state.Snapshot.IsLaptop)
        {
            return new LeaderboardEligibility(
                false,
                true,
                L.T("Таблица ноутбуков предназначена только для ноутбуков (обнаружен стационарный ПК).",
                    "The laptop leaderboard is for laptops only (desktop PC detected).",
                    "笔记本性能榜仅适用于笔记本电脑（当前为台式机）。"));
        }

        if (IsCriticalThermalFailure(state.ThermalResult))
        {
            string blockReason = state.ThermalResult!.InterruptedBySuspend
                ? L.T("Отправка заблокирована: тест прерван уходом системы в сон, результат не засчитан.",
                    "Submission blocked: test was aborted by system sleep; result not counted.",
                    "已禁止提交：测试因系统休眠中断，结果无效。")
                : state.ThermalResult.GpuDeviceRemovedTdr
                    ? L.T("Отправка заблокирована: во время теста произошёл сброс видеодрайвера (TDR).",
                        "Submission blocked: a GPU driver reset (TDR) occurred during the test.",
                        "已禁止提交：测试期间发生显卡驱动重置 (TDR)。")
                    : L.T("Отправка заблокирована: тест завершился аварийной остановкой.",
                        "Submission blocked: test ended with an emergency stop.",
                        "已禁止提交：测试触发紧急保护中止。");
            return new LeaderboardEligibility(false, false, blockReason);
        }

        var integrityRuns = new List<ThermalLoadTestResult>(4);
        if (state.ThermalResult is not null)
            integrityRuns.Add(state.ThermalResult);
        integrityRuns.AddRange(state.ThermalSlotResults.Values);

        if (integrityRuns.Any(r => r.SettingsChangedDuringTest))
        {
            return new LeaderboardEligibility(
                false,
                false,
                L.T("Отправка заблокирована: во время теста менялись настройки питания, режима или частот. Для публикации нужен чистый прогон без изменения настроек.",
                    "Submission blocked: power, mode, or clock settings changed during the test. A clean run without setting changes is required for leaderboard submission.",
                    "已禁止提交：测试期间供电、模式或频率设置发生了变化。提交榜单需要不更改设置的纯净测试。"));
        }

        if (integrityRuns.Any(r => r.WarmupAnomalyDetected))
        {
            return new LeaderboardEligibility(
                false,
                false,
                L.T("Отправка заблокирована: обнаружен резкий скачок скорости после прогрева (> +25%). Для публикации нужен чистый стабильный прогон.",
                    "Submission blocked: a sudden throughput jump (> +25%) occurred after warm-up. A clean, stable run is required for leaderboard submission.",
                    "已禁止提交：预热后检测到性能异常跃升（> +25%）。提交榜单需要稳定的纯净测试。"));
        }

        var candidates = new List<ThermalLoadTestResult>(4);
        candidates.AddRange(state.ThermalSlotResults.Values);
        if (state.ThermalResult is not null)
            candidates.Add(state.ThermalResult);

        bool eligible = candidates.Any(IsRunEligibleForLeaderboard);
        return eligible
            ? new LeaderboardEligibility(true, false, null)
            : new LeaderboardEligibility(
                false,
                false,
                L.T("Доступно после завершённого полного прогона (от сети или от батареи).",
                    "Available after a completed full run (on AC or Battery).",
                    "完成完整测试后可用（插电或电池均可）。"));
    }

    private static bool IsRunEligibleForLeaderboard(ThermalLoadTestResult r)
        => r.CompletedFullDuration
           && !r.GpuFallbackUnavailable
           && !IsCriticalThermalFailure(r)
           && !HasRunIntegrityWarning(r)
           && ResolveLeaderboardPresetName(r) is not null
           && (r.CpuScore is > 0 || r.GpuScore is > 0 || r.ComboScore is > 0
               || (r.LoadProfile == ThermalLoadProfile.CpuAndGpu && r.CoolingScore is not null));

    internal static string ResolveLeaderboardGpuType(ThermalLoadTestResult? gpuRun, string? gpuName)
    {
        if (gpuRun?.GpuTargetIsDiscrete.HasValue == true)
            return gpuRun.GpuTargetIsDiscrete.Value ? "dGPU" : "iGPU";

        string g = gpuName ?? "";
        if (g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || g.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
            || g.Contains("RTX", StringComparison.OrdinalIgnoreCase)
            || g.Contains("GTX", StringComparison.OrdinalIgnoreCase)
            || g.Contains("Quadro", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(g, @"\bRX\s*\d{3,4}", RegexOptions.IgnoreCase)
            || Regex.IsMatch(g, @"\bArc\s+[AB]\d{3}", RegexOptions.IgnoreCase))
        {
            return "dGPU";
        }
        return "iGPU";
    }

    internal static int NormalizeNominalRamGb(double rawGb)
    {
        if (rawGb <= 0.1 || double.IsNaN(rawGb) || double.IsInfinity(rawGb))
            return 0;
        ReadOnlySpan<int> nominals = [4, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256];
        foreach (int nom in nominals)
        {
            if (rawGb >= nom * 0.85 && rawGb <= nom * 1.03)
                return nom;
        }
        return (int)Math.Round(rawGb, MidpointRounding.AwayFromZero);
    }

    private static string CleanGpuNameForLeaderboard(string? rawGpu, string preferredType)
    {
        if (string.IsNullOrWhiteSpace(rawGpu))
            return "";
        string s = rawGpu.Trim();
        if (s.Contains(" + ", StringComparison.Ordinal))
        {
            var parts = s.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (preferredType == "dGPU" && parts.Length >= 2)
                s = parts[^1];
            else if (parts.Length >= 1)
                s = parts[0];
        }
        s = Regex.Replace(s, @"\s*\((?:D3cold|active|активна|disabled|откл\.|passive|пассивный|not present|нет|休眠|运行中|已禁用|未检测到|被动)[^)]*\)\s*$", "", RegexOptions.IgnoreCase).Trim();
        return s;
    }

    internal const int MaxLeaderboardIssueUrlLength = 4500;
    private const string LeaderboardHmacMetadataKey = "MagicTray.LeaderboardHmacKey";

    internal static readonly string[] AllowedLeaderboardTags =
    [
        "age_1_2y",
        "age_2_3y",
        "age_3y_plus",
        "age_6_12m",
        "age_lt_6m",
        "brand_new",
        "cooling_pad",
        "custom_power_limits",
        "dust_cleaned",
        "repaste_cpu",
        "repaste_gpu",
        "stock_unserviced",
        "thermal_mod",
        "undervolt"
    ];

    private static readonly JsonSerializerOptions LeaderboardIndentedJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions LeaderboardCompactJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static string[] NormalizeLeaderboardTags(IEnumerable<string>? rawTags)
    {
        if (rawTags is null)
            return [];
        var allowed = new HashSet<string>(AllowedLeaderboardTags, StringComparer.Ordinal);
        return rawTags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(allowed.Contains)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToArray();
    }

    internal static string? GetEmbeddedLeaderboardHmacKey()
    {
        try
        {
            var attrs = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>();
            foreach (var attr in attrs)
            {
                if (string.Equals(attr.Key, LeaderboardHmacMetadataKey, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(attr.Value))
                {
                    return attr.Value;
                }
            }
        }
        catch { }
        return null;
    }

    internal static LeaderboardSubmissionPayload BuildLeaderboardPayload(
        LaptopCheckupState state,
        string? userNameOverride = null,
        string? machineNameOverride = null,
        IEnumerable<string>? tags = null,
        string? hmacKeyOverride = null)
    {
        string S(string? val) => SanitizeReportText(val, userNameOverride, machineNameOverride).Trim();
        string SHw(string? val) => SanitizeHardwareIdentity(val, userNameOverride, machineNameOverride).Trim();
        static string? NonEmpty(string? val) => string.IsNullOrWhiteSpace(val) ? null : val.Trim();

        ThermalLoadTestResult? cpuRun = state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Cpu, out var cSlot) && IsRunEligibleForLeaderboard(cSlot) ? cSlot : null;
        ThermalLoadTestResult? gpuRun = state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Gpu, out var gSlot) && IsRunEligibleForLeaderboard(gSlot) ? gSlot : null;
        ThermalLoadTestResult? comboRun = state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.CpuAndGpu, out var mSlot) && IsRunEligibleForLeaderboard(mSlot) ? mSlot : null;
        ThermalLoadTestResult? fallback = state.ThermalResult is not null && IsRunEligibleForLeaderboard(state.ThermalResult) ? state.ThermalResult : null;

        // Clean performance scores strictly come from standalone CPU (1C/MC) and standalone GPU runs — never from CpuAndGpu soak.
        ThermalLoadTestResult? cleanCpuFallback = fallback is { LoadProfile: ThermalLoadProfile.SingleCore or ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light } ? fallback : null;
        ThermalLoadTestResult? cleanGpuFallback = fallback is { LoadProfile: ThermalLoadProfile.GpuD3d11 } ? fallback : null;
        ThermalLoadTestResult? cleanCpuRun = cpuRun ?? cleanCpuFallback;
        ThermalLoadTestResult? cleanGpuRun = gpuRun ?? cleanGpuFallback;
        comboRun ??= fallback is { LoadProfile: ThermalLoadProfile.CpuAndGpu } ? fallback : null;

        // Do not merge incompatible CPU and GPU runs (e.g. AC vs Battery, Smart vs Performance, Standard vs Deep).
        bool cpuAndGpuCompatible = cleanCpuRun is not null && cleanGpuRun is not null && AreSlotsCompatibleForSplit(cleanCpuRun, cleanGpuRun);
        if (cleanCpuRun is not null && cleanGpuRun is not null && !cpuAndGpuCompatible)
        {
            if (fallback is { LoadProfile: ThermalLoadProfile.GpuD3d11 })
                cleanCpuRun = null;
            else if (fallback is { LoadProfile: ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light or ThermalLoadProfile.SingleCore })
                cleanGpuRun = null;
            else
                cleanCpuRun = null;
        }
        if (comboRun is not null)
        {
            if (cleanCpuRun is not null && cleanGpuRun is not null)
            {
                if (!AreSlotsCompatibleForSplit(cleanCpuRun, comboRun) || !AreSlotsCompatibleForSplit(cleanGpuRun, comboRun))
                    comboRun = null;
            }
            else if (cleanCpuRun is not null || cleanGpuRun is not null)
            {
                // Never mix coolingScope="combined" with standalone CPU/GPU scores (server rejects mixed payloads).
                if (ReferenceEquals(fallback, comboRun))
                {
                    cleanCpuRun = null;
                    cleanGpuRun = null;
                }
                else
                {
                    comboRun = null;
                }
            }
        }

        ThermalLoadTestResult? activeFallback = ReferenceEquals(fallback, cleanCpuRun)
            || ReferenceEquals(fallback, cleanGpuRun)
            || ReferenceEquals(fallback, comboRun)
            ? fallback
            : null;
        var primary = activeFallback ?? comboRun ?? cleanGpuRun ?? cleanCpuRun;
        string preset = primary is not null ? (ResolveLeaderboardPresetName(primary) ?? "Standard") : "Standard";

        string rawVendor = state.Snapshot.SystemVendor?.Trim() ?? "";
        string rawModel = state.Snapshot.SystemModel?.Trim() ?? "";
        string laptopModel = string.IsNullOrWhiteSpace(rawVendor)
            || rawModel.Contains(rawVendor, StringComparison.OrdinalIgnoreCase)
                ? rawModel
                : $"{rawVendor} {rawModel}".Trim();

        var gpuSource = cleanGpuRun ?? comboRun ?? primary;
        string rawGpu = !string.IsNullOrWhiteSpace(gpuSource?.GpuAdapterName)
            ? gpuSource.GpuAdapterName!
            : state.Snapshot.GpuSummary;
        string gpuType = ResolveLeaderboardGpuType(gpuSource, rawGpu);
        string gpuName = CleanGpuNameForLeaderboard(rawGpu, gpuType);
        if (gpuType == "iGPU")
            gpuName = HardwarePassportCollector.ResolveExactIntegratedGpuName(gpuName, state.Snapshot.CpuName);

        int ramGb = 0;
        if (state.Snapshot.RamDetails is { TotalGb: > 0 } rd)
        {
            ramGb = NormalizeNominalRamGb(rd.TotalGb);
        }
        else if (!string.IsNullOrWhiteSpace(state.Snapshot.RamSummary))
        {
            var m = Regex.Match(state.Snapshot.RamSummary, @"(\d+(?:[.,]\d+)?)");
            if (m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedGb))
                ramGb = NormalizeNominalRamGb(parsedGb);
        }

        string? ramType = NonEmpty(state.Snapshot.RamDetails?.MemoryType);
        int? ramMhz = state.Snapshot.RamDetails?.SpeedMhz is > 0 ? state.Snapshot.RamDetails.SpeedMhz : null;
        string? ramChannels = NormalizeLeaderboardRamChannels(state.Snapshot.RamDetails);
        string? displaySpec = FormatLeaderboardDisplaySpec(state.Snapshot.DisplaySummary);
        string? ssdModel = BuildLeaderboardSsdModel(state.Snapshot.HardwareHealth?.Disks, userNameOverride, machineNameOverride);
        string? osVersion = NonEmpty(S(state.Snapshot.OsVersion));
        if (osVersion is null && !string.IsNullOrWhiteSpace(state.Snapshot.OsSummary))
        {
            var bm = Regex.Match(state.Snapshot.OsSummary, @"build\s+(\d+)", RegexOptions.IgnoreCase);
            osVersion = bm.Success && int.TryParse(bm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bld)
                ? FormatShortOsVersion(bld, null)
                : NonEmpty(S(state.Snapshot.OsSummary));
        }
        string? gpuDriver = NonEmpty(SanitizeDriverVersion(
            gpuSource?.GpuDriverVersion
            ?? (gpuType == "dGPU" ? state.Snapshot.DgpuDriverVersion : state.Snapshot.IgpuDriverVersion),
            userNameOverride,
            machineNameOverride));

        int? cpuSingleScore = cleanCpuRun?.CpuSingleScore;
        int? cpuMultiScore = cleanCpuRun?.CpuMultiScore;
        int? cpuScore = (cpuSingleScore is > 0 || cpuMultiScore is > 0)
            ? ComputeCompositeCpuScore(cpuSingleScore, cpuMultiScore)
            : cleanCpuRun?.CpuScore;
        int? gpuScore = cleanGpuRun?.GpuScore;
        int? comboScore = ComputeOverallPerformanceScore(cpuSingleScore, cpuMultiScore, gpuScore);

        // Cooling scope & non-overlapping split vs combined cooling scores (v1.7.6):
        // - Single-Core alone never produces a cooling score (null / null).
        // - Sequential CPU + GPU produces scope="split" + coolingScore = Combine(cpu, gpu), and optional combinedCoolingScore from 3rd stage.
        // - Combined-only soak produces scope="combined", coolingScore = null, combinedCoolingScore = comboRun.CoolingScore.
        // - Single-chip CPU or GPU produces scope="cpu" / "gpu" + coolingScore = chip score (never included in site medians).
        ThermalLoadTestResult? coolCpuRun = cleanCpuRun is { LoadProfile: not ThermalLoadProfile.SingleCore, CoolingScore: not null } ? cleanCpuRun : null;
        ThermalLoadTestResult? coolGpuRun = cleanGpuRun is { CoolingScore: not null } ? cleanGpuRun : null;
        ThermalLoadTestResult? coolComboRun = comboRun is { CoolingScore: not null } ? comboRun : null;

        string? coolingScope;
        int? coolingScore;
        int? combinedCoolingScore;
        if (coolCpuRun is not null && coolGpuRun is not null)
        {
            coolingScope = "split";
            coolingScore = CombineCoolingScores(coolCpuRun.CoolingScore, coolGpuRun.CoolingScore);
            combinedCoolingScore = coolComboRun?.CoolingScore;
        }
        else if (coolComboRun is not null && cleanCpuRun is null && cleanGpuRun is null)
        {
            coolingScope = "combined";
            coolingScore = null;
            combinedCoolingScore = coolComboRun.CoolingScore;
        }
        else if (coolCpuRun is not null)
        {
            coolingScope = "cpu";
            coolingScore = coolCpuRun.CoolingScore;
            combinedCoolingScore = null;
        }
        else if (coolGpuRun is not null)
        {
            coolingScope = "gpu";
            coolingScore = coolGpuRun.CoolingScore;
            combinedCoolingScore = null;
        }
        else
        {
            coolingScope = null;
            coolingScore = null;
            combinedCoolingScore = null;
        }

        static int? BoundInt(int? v, int min, int max) => v.HasValue && v.Value >= min && v.Value <= max ? v : null;
        static double? BoundDbl(double? v, double min, double max, int digits)
            => v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value) && v.Value >= min && v.Value <= max
                ? Math.Round(v.Value, digits, MidpointRounding.AwayFromZero)
                : null;

        int? coolDownCpuC = BoundInt(coolCpuRun?.CoolDownDropC, -20, 90);
        int? coolDownGpuC = BoundInt(coolGpuRun?.CoolDownDropC, -20, 90);
        int? comboCoolDownC = BoundInt(coolComboRun?.CoolDownDropC, -20, 90);
        int? coolDownDropC = BoundInt((coolDownGpuC, coolDownCpuC, comboCoolDownC) switch
        {
            (int g, int c, _) => Math.Max(g, c),
            (int g, null, _) => g,
            (null, int c, _) => c,
            (null, null, int cd) => cd,
            _ => primary?.LoadProfile == ThermalLoadProfile.SingleCore ? null : primary?.CoolDownDropC
        }, -20, 90);

        // Trap #1 fix: isolate CPU telemetry strictly to CPU-tested runs and GPU telemetry strictly to GPU-tested runs
        // so idle CPU watts/temps during a GPU-only test never pollute CPU medians on the online leaderboard.
        var cpuTelSrc = cleanCpuRun ?? comboRun;
        var gpuTelSrc = cleanGpuRun ?? comboRun;

        int? cpuPeakC = BoundInt(cpuTelSrc?.PeakCpuTempC, 15, 120);
        int? cpuMedianC = BoundInt(cpuTelSrc?.MeasureStats?.CpuTempC?.Median ?? cpuTelSrc?.SustainedCpuTempC, 15, 120);
        int? gpuPeakC = BoundInt(gpuTelSrc?.PeakGpuTempC, 15, 115);
        int? gpuMedianC = BoundInt(gpuTelSrc?.MeasureStats?.GpuTempC?.Median ?? gpuTelSrc?.AvgGpuTempC, 15, 115);
        double? cpuAvgW = BoundDbl(cpuTelSrc?.SustainedCpuWatts ?? cpuTelSrc?.MeasureStats?.CpuPowerWatts?.Median, 0.5, 350.0, 1);
        double? cpuMaxW = BoundDbl(cpuTelSrc?.PeakCpuWatts ?? cpuTelSrc?.MeasureStats?.CpuPowerWatts?.Max, 0.5, 450.0, 1);
        double? cpuMedianGhz = BoundDbl(cpuTelSrc?.MeasureStats?.CpuClockGhz?.Median ?? cpuTelSrc?.SustainedCpuGhz, 0.2, 9.0, 2);
        double? cpuMaxGhz = BoundDbl(cpuTelSrc?.MeasureStats?.CpuClockGhz?.Max ?? cpuTelSrc?.PeakCpuGhz, 0.2, 9.0, 2);
        double? cpuBaseGhz = BoundDbl(cpuTelSrc?.CpuBaseClockGhz, 0.2, 8.0, 2);
        double? cpuStabilityPct = ComputeStabilityPercent(cpuTelSrc?.ThroughputDropPercent);
        double? cpuWarmupDropPct = BoundDbl(coolCpuRun?.CpuWarmupDropPercent ?? (coolComboRun is not null && coolCpuRun is null ? coolComboRun.CpuWarmupDropPercent : null), 0.0, 100.0, 1);
        double? gpuAvgW = BoundDbl(gpuTelSrc?.AvgGpuWatts ?? gpuTelSrc?.MeasureStats?.GpuPowerWatts?.Median, 1.0, 450.0, 1);
        double? gpuMaxW = BoundDbl(gpuTelSrc?.PeakGpuWatts ?? gpuTelSrc?.MeasureStats?.GpuPowerWatts?.Max, 1.0, 600.0, 1);
        int? gpuMedianMhz = BoundInt(gpuTelSrc?.MedianGpuClockMhz ?? gpuTelSrc?.MeasureStats?.GpuClockMhz?.Median, 50, 5000);
        int? gpuMaxMhz = BoundInt(gpuTelSrc?.PeakGpuClockMhz ?? gpuTelSrc?.MeasureStats?.GpuClockMhz?.Max, 50, 5000);
        double? gpuStabilityPct = ComputeStabilityPercent(gpuTelSrc?.GpuThroughputDropPercent);
        double? gpuWarmupDropPct = BoundDbl(coolGpuRun?.GpuWarmupDropPercent ?? (coolComboRun is not null && coolGpuRun is null ? coolComboRun.GpuWarmupDropPercent : null), 0.0, 100.0, 1);

        // Raw fan & PWM peak across all tested stages (clamped to verifier schema bounds 0..12000 RPM)
        int? fan1MaxRpm = new[] { cleanCpuRun?.Fan1MaxRpm, cleanGpuRun?.Fan1MaxRpm, comboRun?.Fan1MaxRpm, primary?.Fan1MaxRpm }
            .Where(x => x is > 0 and <= 12000).Select(x => x!.Value).DefaultIfEmpty(0).Max() is > 0 and var f1 ? f1 : null;
        int? fan2MaxRpm = new[] { cleanCpuRun?.Fan2MaxRpm, cleanGpuRun?.Fan2MaxRpm, comboRun?.Fan2MaxRpm, primary?.Fan2MaxRpm }
            .Where(x => x is > 0 and <= 12000).Select(x => x!.Value).DefaultIfEmpty(0).Max() is > 0 and var f2 ? f2 : null;
        int? fanPwmMaxPct = new[] { cleanCpuRun?.FanPwmMaxPercent, cleanGpuRun?.FanPwmMaxPercent, comboRun?.FanPwmMaxPercent, primary?.FanPwmMaxPercent }
            .Where(x => x is >= 0 and <= 100).Select(x => x!.Value).DefaultIfEmpty(-1).Max() is >= 0 and var fp ? fp : null;
        string[] coolingFlags = CollectCoolingFlags(coolCpuRun, coolGpuRun, coolComboRun);

        // Optional 3rd-stage simultaneous CPU+GPU raw telemetry (null when only split/single-chip ran)
        int? comboCpuMedianC = coolComboRun is not null ? BoundInt(coolComboRun.MeasureStats?.CpuTempC?.Median ?? coolComboRun.SustainedCpuTempC, 15, 120) : null;
        int? comboGpuMedianC = coolComboRun is not null ? BoundInt(coolComboRun.MeasureStats?.GpuTempC?.Median ?? coolComboRun.AvgGpuTempC, 15, 115) : null;
        double? comboCpuAvgW = BoundDbl(coolComboRun?.SustainedCpuWatts ?? coolComboRun?.MeasureStats?.CpuPowerWatts?.Median, 0.5, 350.0, 1);
        double? comboGpuAvgW = BoundDbl(coolComboRun?.AvgGpuWatts ?? coolComboRun?.MeasureStats?.GpuPowerWatts?.Median, 1.0, 450.0, 1);
        double? comboDropRaw = coolComboRun is not null && (coolComboRun.ThroughputDropPercent.HasValue || coolComboRun.GpuThroughputDropPercent.HasValue)
            ? Math.Max(coolComboRun.ThroughputDropPercent ?? 0.0, coolComboRun.GpuThroughputDropPercent ?? 0.0)
            : null;
        double? comboStabilityPct = ComputeStabilityPercent(comboDropRaw);

        int rawTotalVramMb = gpuTelSrc?.GpuTotalVramMb ?? 0;
        int rawSharedVramMb = gpuTelSrc?.GpuSharedVramMb ?? 0;
        int? gpuVramGb = gpuTelSrc is null
            ? null
            : gpuType == "dGPU"
                ? ConvertDedicatedVramMbToGb(rawTotalVramMb)
                : (rawTotalVramMb >= 1024 ? ConvertDedicatedVramMbToGb(rawTotalVramMb) : null);
        int? gpuSharedVramGb = gpuTelSrc is not null && gpuType == "iGPU" ? ConvertDedicatedVramMbToGb(rawSharedVramMb) : null;
        double? rawTgpW = gpuTelSrc?.GpuPowerLimitWatts;
        int? vbiosTgpW = gpuType == "dGPU" && rawTgpW is >= 5.0 and <= 350.0 ? (int)Math.Round(rawTgpW.Value, MidpointRounding.AwayFromZero) : null;
        double? rawGpuPkgW = gpuType == "iGPU" ? gpuTelSrc?.GpuPackageWatts : null;
        double? gpuPkgW = rawGpuPkgW is >= 1.0 and <= 350.0 ? Math.Round(rawGpuPkgW.Value, 1, MidpointRounding.AwayFromZero) : null;
        var (onboardDgpu, onboardDgpuState) = ResolveOnboardDgpuInfo(gpuType == "dGPU", state.Snapshot);
        int? initialCpuC = BoundInt(cpuTelSrc?.InitialCpuTempC, 10, 115);
        int? initialGpuC = BoundInt(gpuTelSrc?.InitialGpuTempC, 10, 110);
        string? powerPlan = NonEmpty(NormalizeCanonicalPowerPlanName(S(primary?.PowerPlanName ?? cleanCpuRun?.PowerPlanName ?? cleanGpuRun?.PowerPlanName ?? state.Snapshot.PowerPlanName)));
        string? biosMode = NonEmpty(NormalizePowerModeKey(primary?.PowerModeLabel ?? cleanCpuRun?.PowerModeLabel ?? cleanGpuRun?.PowerModeLabel ?? state.Snapshot.BiosModeKey));
        int? boostRaw = cleanCpuRun?.CpuTurboBoostMode ?? primary?.CpuTurboBoostMode ?? cleanGpuRun?.CpuTurboBoostMode ?? state.Snapshot.CpuTurboBoostMode;
        string? cpuTurboMode = FormatCpuTurboMode(boostRaw);
        int? cpuMaxPercent = cleanCpuRun?.CpuMaxThrottlePercent ?? primary?.CpuMaxThrottlePercent ?? cleanGpuRun?.CpuMaxThrottlePercent ?? state.Snapshot.CpuMaxThrottlePercent;
        int? cpuMaxMhz = cleanCpuRun?.CpuMaxFreqMhz ?? primary?.CpuMaxFreqMhz ?? cleanGpuRun?.CpuMaxFreqMhz ?? state.Snapshot.CpuMaxFreqMhz;
        int? cpuEppPercent = cleanCpuRun?.CpuEppPercent ?? primary?.CpuEppPercent ?? cleanGpuRun?.CpuEppPercent ?? state.Snapshot.CpuEppPercent;
        int rawGpuClockCap = cleanGpuRun?.GpuClockLimitMhz ?? comboRun?.GpuClockLimitMhz ?? primary?.GpuClockLimitMhz ?? 0;
        int? gpuClockLimitMhz = gpuType == "dGPU" && rawGpuClockCap > 0 ? rawGpuClockCap : null;

        bool isOnAc = primary?.OnAcPower ?? true;
        string powerSource = isOnAc ? "AC" : "Battery";
        string? chargerPowerNote = isOnAc ? NonEmpty(S(primary?.ChargerPowerNote ?? state.Snapshot.ChargerPowerNote)) : null;
        double? batteryDropPct = null;
        double? batteryDropWh = null;
        if (!isOnAc && primary is not null)
        {
            batteryDropPct = primary.BatteryDropPct;
            batteryDropWh = primary.BatteryDropWh;
            if (!batteryDropPct.HasValue || !batteryDropWh.HasValue)
            {
                int? fallbackEndPct = primary.BatteryDeltaPercent is < 0 ? Math.Max(0, 100 + primary.BatteryDeltaPercent.Value) : null;
                var (fbPct, fbWh) = ComputeBatteryRunDrop(
                    onAcPower: false,
                    batStartPct: fallbackEndPct.HasValue ? 100 : null,
                    batEndPct: fallbackEndPct,
                    batStartMwh: null,
                    batEndMwh: null,
                    batFullMwh: state.Snapshot.BatteryFullMwh,
                    avgDischargeWatts: primary.AvgBatteryDischargeWatts,
                    totalElapsedSeconds: primary.DurationSeconds + primary.WarmupDurationSeconds + primary.CoolDownDurationSeconds);
                batteryDropPct ??= fbPct;
                batteryDropWh ??= fbWh;
            }
        }
        string? displayOutput = NonEmpty(S(primary?.DisplayOutput ?? gpuSource?.DisplayOutput ?? state.Snapshot.DisplayOutput));

        int vramMb = Math.Max(cleanGpuRun?.VramAllocatedMb ?? 0, Math.Max(comboRun?.VramAllocatedMb ?? 0, primary?.VramAllocatedMb ?? 0));
        int vramErrors = Math.Max(cleanGpuRun?.VramErrorCount ?? 0, Math.Max(comboRun?.VramErrorCount ?? 0, primary?.VramErrorCount ?? 0));
        bool ocEnabled = (cleanGpuRun?.GpuOcEnabled == true)
            || (comboRun?.GpuOcEnabled == true)
            || (primary?.GpuOcEnabled == true)
            || (cleanGpuRun?.GpuCoreOffsetMhz is not (null or 0))
            || (cleanGpuRun?.GpuMemOffsetMhz is not (null or 0))
            || (comboRun?.GpuCoreOffsetMhz is not (null or 0))
            || (comboRun?.GpuMemOffsetMhz is not (null or 0));
        var ocSource = new[] { cleanGpuRun, comboRun, primary }
            .FirstOrDefault(r => r is not null && (r.GpuOcEnabled || r.GpuCoreOffsetMhz != 0 || r.GpuMemOffsetMhz != 0));
        int ocCoreMhz = ocSource?.GpuCoreOffsetMhz ?? 0;
        int ocMemMhz = ocSource?.GpuMemOffsetMhz ?? 0;

        var unsignedPayload = new LeaderboardSubmissionPayload(
            BenchVersion: CurrentBenchVersion,
            AppVersion: GetAppVersionThreePart(),
            LaptopModel: SHw(laptopModel),
            Cpu: SHw(state.Snapshot.CpuName),
            Gpu: SHw(gpuName),
            GpuType: gpuType,
            RamGb: ramGb,
            Preset: preset,
            OcEnabled: ocEnabled,
            CpuScore: cpuScore,
            GpuScore: gpuScore,
            ComboScore: comboScore,
            CoolingScore: coolingScore,
            CpuPeakC: cpuPeakC,
            GpuPeakC: gpuPeakC,
            VramMb: vramMb,
            VramErrors: vramErrors,
            CpuSingleScore: cpuSingleScore,
            CpuMultiScore: cpuMultiScore,
            SystemFamily: NormalizeSmbiosLabel(state.Snapshot.SystemFamily, userNameOverride),
            GpuCoreOffsetMhz: ocCoreMhz,
            GpuMemOffsetMhz: ocMemMhz,
            RamType: ramType,
            RamMhz: ramMhz,
            RamChannels: ramChannels,
            DisplaySpec: displaySpec,
            SsdModel: ssdModel,
            OsVersion: osVersion,
            GpuDriver: gpuDriver,
            CpuAvgW: cpuAvgW,
            GpuAvgW: gpuAvgW,
            VbiosTgpW: vbiosTgpW,
            InitialCpuC: initialCpuC,
            InitialGpuC: initialGpuC,
            PowerPlan: powerPlan,
            BiosMode: biosMode,
            CpuTurboMode: cpuTurboMode,
            CpuMaxPercent: cpuMaxPercent,
            CpuMaxMhz: cpuMaxMhz,
            PowerSource: powerSource,
            ChargerPowerNote: chargerPowerNote,
            BatteryDropPct: batteryDropPct,
            BatteryDropWh: batteryDropWh,
            DisplayOutput: displayOutput,
            Tags: NormalizeLeaderboardTags(tags),
            Sig: null,
            CpuEppPercent: cpuEppPercent,
            GpuClockLimitMhz: gpuClockLimitMhz,
            CpuMedianC: cpuMedianC,
            CpuMaxW: cpuMaxW,
            CpuMedianGhz: cpuMedianGhz,
            CpuMaxGhz: cpuMaxGhz,
            GpuMedianC: gpuMedianC,
            GpuMaxW: gpuMaxW,
            GpuMedianMhz: gpuMedianMhz,
            GpuMaxMhz: gpuMaxMhz,
            GpuVramGb: gpuVramGb,
            GpuSharedVramGb: gpuSharedVramGb,
            CoolDownDropC: coolDownDropC,
            CpuStabilityPct: cpuStabilityPct,
            GpuStabilityPct: gpuStabilityPct,
            CpuTopology: NonEmpty(S(state.Snapshot.ExtendedPassport?.CpuTopology)),
            RamFormFactor: NonEmpty(S(state.Snapshot.ExtendedPassport?.RamFormFactor)),
            StorageSummary: NonEmpty(SHw(state.Snapshot.ExtendedPassport?.StorageSummary)),
            PanelInfo: NonEmpty(SHw(state.Snapshot.ExtendedPassport?.PanelInfo)),
            SupportedRefreshRates: NonEmpty(S(state.Snapshot.ExtendedPassport?.SupportedRefreshRates)),
            BiosVersion: NonEmpty(S(state.Snapshot.ExtendedPassport?.BiosVersion)),
            BatteryDesignWh: state.Snapshot.ExtendedPassport?.BatteryDesignWh is > 0 and <= 200 ? state.Snapshot.ExtendedPassport.BatteryDesignWh : null,
            WifiAdapter: NonEmpty(SHw(state.Snapshot.ExtendedPassport?.WifiAdapter)),
            VbsHvci: state.Snapshot.ExtendedPassport?.VbsHvci is "On" or "Off" ? state.Snapshot.ExtendedPassport.VbsHvci : null,
            GpuPkgW: gpuPkgW,
            OnboardDgpu: NonEmpty(SHw(onboardDgpu)),
            OnboardDgpuState: onboardDgpu is not null ? onboardDgpuState : null,
            IgpuPowerMode: NonEmpty(S(cleanGpuRun?.IgpuPowerMode ?? primary?.IgpuPowerMode ?? cleanCpuRun?.IgpuPowerMode ?? state.Snapshot.IgpuPowerMode)),
            CoolingScope: coolingScope,
            CombinedCoolingScore: combinedCoolingScore,
            CoolDownCpuC: coolDownCpuC,
            CoolDownGpuC: coolDownGpuC,
            Fan1MaxRpm: fan1MaxRpm,
            Fan2MaxRpm: fan2MaxRpm,
            FanPwmMaxPct: fanPwmMaxPct,
            CpuBaseGhz: cpuBaseGhz,
            CpuWarmupDropPct: cpuWarmupDropPct,
            GpuWarmupDropPct: gpuWarmupDropPct,
            CoolingFlags: coolingFlags,
            ComboCpuMedianC: comboCpuMedianC,
            ComboGpuMedianC: comboGpuMedianC,
            ComboCpuAvgW: comboCpuAvgW,
            ComboGpuAvgW: comboGpuAvgW,
            ComboStabilityPct: comboStabilityPct,
            ComboCoolDownC: comboCoolDownC);

        return SignLeaderboardPayload(unsignedPayload, hmacKeyOverride);
    }

    internal static LeaderboardSubmissionPayload BuildLeaderboardPayloadFromHistoryEntry(
        BenchmarkHistoryEntry entry,
        LaptopCheckupSnapshot snapshot,
        string? userNameOverride = null,
        string? machineNameOverride = null,
        IEnumerable<string>? tags = null,
        string? hmacKeyOverride = null)
    {
        // Clear live run-time tuning fields on effectiveSnapshot so current host settings NEVER leak into a historical run.
        var effectiveSnapshot = (entry.ExtendedPassport is not null
            ? snapshot with { ExtendedPassport = entry.ExtendedPassport }
            : snapshot) with
        {
            PowerPlanName = "",
            BiosModeKey = "",
            CpuTurboBoostMode = null,
            CpuMaxThrottlePercent = null,
            CpuMaxFreqMhz = null,
            CpuEppPercent = null,
            IgpuPowerMode = null,
            ChargerPowerNote = null,
            DisplayOutput = null
        };
        var tempState = new LaptopCheckupState(effectiveSnapshot);
        bool isSingleCoreOnly = entry.LoadProfile == ThermalLoadProfile.SingleCore
            && entry.CpuMultiScore is not > 0
            && entry.GpuScore is not > 0;
        // Standalone simultaneous CPU+GPU soak (scope="combined" or pre-v1.7.6 CpuAndGpu without ComboScore)
        // MUST NOT leak reduced concurrent performance numbers into clean CPU/GPU leaderboard columns.
        bool isPureCombinedSoak = entry.CoolingScope == "combined"
            || (entry.CoolingScope is null
                && entry.LoadProfile == ThermalLoadProfile.CpuAndGpu
                && entry.ComboScore is not > 0);
        bool hasCpu = !isPureCombinedSoak
            && entry.LoadProfile != ThermalLoadProfile.GpuD3d11
            && (entry.CpuSingleScore is > 0 || entry.CpuMultiScore is > 0 || entry.CpuScore is > 0);
        bool hasGpu = !isPureCombinedSoak
            && entry.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu
            && entry.GpuScore is > 0;
        bool hasPureCombined = isPureCombinedSoak
            || (entry.LoadProfile == ThermalLoadProfile.CpuAndGpu && !hasCpu && !hasGpu && (entry.CombinedCoolingScore.HasValue || entry.CoolingScore.HasValue));
        int dur = Math.Max(entry.DurationSeconds, string.Equals(entry.PresetLabel, "Deep", StringComparison.OrdinalIgnoreCase) ? 300 : 120);
        var histFlags = NormalizeCoolingFlags(entry.CoolingFlags);
        bool hasFanAsym = histFlags.Contains("fan_asymmetry");
        bool hasFansStopped = histFlags.Contains("fans_stopped");
        bool hasAcDrain = histFlags.Contains("ac_drain");
        bool hasAutoStop = histFlags.Contains("thermal_autostop");
        bool hasTdr = histFlags.Contains("gpu_tdr");

        if (hasCpu)
        {
            double? cpuDrop = entry.CpuStabilityPercent.HasValue ? Math.Clamp(100.0 - entry.CpuStabilityPercent.Value, 0.0, 100.0) : null;
            tempState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = new ThermalLoadTestResult(
                DurationSeconds: dur, IdleCpuTempC: null, PeakCpuTempC: entry.PeakCpuTempC, EndCpuTempC: entry.SustainedCpuTempC,
                RamPeakTempC: null, Fan1MaxRpm: entry.Fan1MaxRpm ?? entry.FanMaxRpm, Fan2MaxRpm: entry.Fan2MaxRpm, ScoreMopsPerSec: 0,
                OnAcPower: entry.OnAcPower, BatteryDrainedOnAc: hasAcDrain, BatteryDeltaPercent: 0, CompletedFullDuration: true,
                SustainedCpuTempC: entry.SustainedCpuTempC, CoolDownDropC: hasGpu ? entry.CoolDownCpuC : (entry.CoolDownCpuC ?? entry.CoolDownDropC),
                PeakCpuWatts: entry.PeakCpuWatts, SustainedCpuWatts: entry.SustainedCpuWatts,
                PeakCpuGhz: entry.PeakCpuGhz, SustainedCpuGhz: entry.SustainedCpuGhz,
                ThroughputDropPercent: cpuDrop,
                FanPwmMaxPercent: entry.FanPwmMaxPct,
                ThermalAutoStopped: hasAutoStop,
                FanAsymmetryDetected: hasFanAsym,
                FansNotSpinningUnderLoad: hasFansStopped,
                LoadProfile: isSingleCoreOnly ? ThermalLoadProfile.SingleCore : ThermalLoadProfile.AllCoreCooling,
                Verdict: CoolingVerdict.Normal,
                CpuBaseClockGhz: entry.CpuBaseGhz,
                CpuScore: entry.CpuScore, PowerModeLabel: entry.PowerModeLabel,
                InitialCpuTempC: entry.InitialCpuTempC, CoolingScore: isSingleCoreOnly ? null : entry.CoolingScore,
                BenchVersion: entry.BenchVersion > 0 ? entry.BenchVersion : CurrentBenchVersion,
                CpuSingleScore: entry.CpuSingleScore, CpuMultiScore: entry.CpuMultiScore,
                PowerPlanName: entry.PowerPlanName, CpuTurboBoostMode: entry.CpuTurboBoostMode,
                CpuMaxThrottlePercent: entry.CpuMaxThrottlePercent, CpuMaxFreqMhz: entry.CpuMaxFreqMhz,
                BatteryDropPct: entry.BatteryDropPct, BatteryDropWh: entry.BatteryDropWh,
                ChargerPowerNote: entry.ChargerPowerNote, DisplayOutput: entry.DisplayOutput,
                CpuEppPercent: entry.CpuEppPercent,
                IgpuPowerMode: entry.IgpuPowerMode,
                CpuWarmupDropPercent: entry.CpuWarmupDropPct);
        }

        if (hasGpu)
        {
            double? gpuDrop = entry.GpuStabilityPercent.HasValue ? Math.Clamp(100.0 - entry.GpuStabilityPercent.Value, 0.0, 100.0) : null;
            tempState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = new ThermalLoadTestResult(
                DurationSeconds: dur, IdleCpuTempC: null, PeakCpuTempC: null, EndCpuTempC: null,
                RamPeakTempC: null, Fan1MaxRpm: entry.Fan1MaxRpm ?? entry.FanMaxRpm, Fan2MaxRpm: entry.Fan2MaxRpm, ScoreMopsPerSec: 0,
                OnAcPower: entry.OnAcPower, BatteryDrainedOnAc: hasAcDrain, BatteryDeltaPercent: 0, CompletedFullDuration: true,
                CoolDownDropC: hasCpu ? entry.CoolDownGpuC : (entry.CoolDownGpuC ?? entry.CoolDownDropC),
                FanPwmMaxPercent: entry.FanPwmMaxPct,
                ThermalAutoStopped: hasAutoStop,
                FanAsymmetryDetected: hasFanAsym,
                FansNotSpinningUnderLoad: hasFansStopped,
                LoadProfile: ThermalLoadProfile.GpuD3d11, Verdict: CoolingVerdict.Normal,
                PeakGpuTempC: entry.PeakGpuTempC, GpuThroughputDropPercent: gpuDrop,
                GpuAdapterName: entry.GpuAdapterName,
                GpuDeviceRemovedTdr: hasTdr,
                AvgGpuWatts: entry.AvgGpuWatts, PeakGpuWatts: entry.PeakGpuWatts,
                GpuPowerLimitWatts: entry.GpuPowerLimitWatts, GpuScore: entry.GpuScore,
                PowerModeLabel: entry.PowerModeLabel, InitialGpuTempC: entry.InitialGpuTempC,
                AvgGpuTempC: entry.AvgGpuTempC, CoolingScore: entry.CoolingScore,
                GpuOcEnabled: entry.GpuOcEnabled, GpuCoreOffsetMhz: entry.GpuCoreOffsetMhz, GpuMemOffsetMhz: entry.GpuMemOffsetMhz,
                VramAllocatedMb: entry.VramAllocatedMb, VramErrorCount: entry.VramErrorCount,
                BenchVersion: entry.BenchVersion > 0 ? entry.BenchVersion : CurrentBenchVersion,
                GpuTargetIsDiscrete: entry.IsDiscreteGpu,
                PowerPlanName: entry.PowerPlanName, GpuDriverVersion: entry.GpuDriverVersion,
                BatteryDropPct: entry.BatteryDropPct, BatteryDropWh: entry.BatteryDropWh,
                ChargerPowerNote: entry.ChargerPowerNote, DisplayOutput: entry.DisplayOutput,
                MedianGpuClockMhz: entry.MedianGpuClockMhz, PeakGpuClockMhz: entry.PeakGpuClockMhz,
                GpuClockLimitMhz: entry.GpuClockLimitMhz, GpuTotalVramMb: entry.GpuTotalVramMb,
                GpuSharedVramMb: entry.GpuSharedVramMb, GpuPackageWatts: entry.GpuPackageWatts,
                IgpuPowerMode: entry.IgpuPowerMode,
                CpuTurboBoostMode: entry.CpuTurboBoostMode,
                CpuMaxThrottlePercent: entry.CpuMaxThrottlePercent,
                CpuMaxFreqMhz: entry.CpuMaxFreqMhz,
                CpuEppPercent: entry.CpuEppPercent,
                GpuWarmupDropPercent: entry.GpuWarmupDropPct);
        }

        if (entry.CombinedCoolingScore.HasValue || hasPureCombined)
        {
            double? comboDrop = entry.ComboStabilityPct.HasValue ? Math.Clamp(100.0 - entry.ComboStabilityPct.Value, 0.0, 100.0) : null;
            tempState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = new ThermalLoadTestResult(
                DurationSeconds: dur, IdleCpuTempC: null,
                PeakCpuTempC: hasPureCombined ? (entry.PeakCpuTempC ?? entry.ComboCpuMedianC) : entry.ComboCpuMedianC,
                EndCpuTempC: hasPureCombined ? (entry.ComboCpuMedianC ?? entry.SustainedCpuTempC) : entry.ComboCpuMedianC,
                RamPeakTempC: null, Fan1MaxRpm: entry.Fan1MaxRpm ?? entry.FanMaxRpm, Fan2MaxRpm: entry.Fan2MaxRpm, ScoreMopsPerSec: 0,
                OnAcPower: entry.OnAcPower, BatteryDrainedOnAc: hasAcDrain, BatteryDeltaPercent: 0, CompletedFullDuration: true,
                SustainedCpuTempC: hasPureCombined ? (entry.ComboCpuMedianC ?? entry.SustainedCpuTempC) : entry.ComboCpuMedianC,
                CoolDownDropC: hasPureCombined ? (entry.ComboCoolDownC ?? entry.CoolDownDropC) : entry.ComboCoolDownC,
                PeakCpuWatts: hasPureCombined ? entry.PeakCpuWatts : null,
                SustainedCpuWatts: hasPureCombined ? (entry.ComboCpuAvgW ?? entry.SustainedCpuWatts) : entry.ComboCpuAvgW,
                PeakCpuGhz: entry.PeakCpuGhz,
                SustainedCpuGhz: entry.SustainedCpuGhz,
                ThroughputDropPercent: comboDrop,
                FanPwmMaxPercent: entry.FanPwmMaxPct,
                ThermalAutoStopped: hasAutoStop,
                FanAsymmetryDetected: hasFanAsym,
                FansNotSpinningUnderLoad: hasFansStopped,
                LoadProfile: ThermalLoadProfile.CpuAndGpu, Verdict: CoolingVerdict.Normal,
                CpuBaseClockGhz: entry.CpuBaseGhz,
                PeakGpuTempC: hasPureCombined ? (entry.PeakGpuTempC ?? entry.ComboGpuMedianC) : entry.ComboGpuMedianC,
                GpuThroughputDropPercent: comboDrop,
                GpuAdapterName: entry.GpuAdapterName,
                GpuDeviceRemovedTdr: hasTdr,
                AvgGpuWatts: hasPureCombined ? (entry.ComboGpuAvgW ?? entry.AvgGpuWatts) : entry.ComboGpuAvgW,
                PeakGpuWatts: hasPureCombined ? entry.PeakGpuWatts : null,
                GpuPowerLimitWatts: entry.GpuPowerLimitWatts,
                PowerModeLabel: entry.PowerModeLabel,
                InitialCpuTempC: entry.InitialCpuTempC,
                InitialGpuTempC: entry.InitialGpuTempC,
                AvgGpuTempC: hasPureCombined ? (entry.ComboGpuMedianC ?? entry.AvgGpuTempC) : entry.ComboGpuMedianC,
                CoolingScore: entry.CombinedCoolingScore ?? entry.CoolingScore,
                GpuOcEnabled: entry.GpuOcEnabled,
                GpuCoreOffsetMhz: entry.GpuCoreOffsetMhz,
                GpuMemOffsetMhz: entry.GpuMemOffsetMhz,
                VramAllocatedMb: entry.VramAllocatedMb,
                VramErrorCount: entry.VramErrorCount,
                BenchVersion: entry.BenchVersion > 0 ? entry.BenchVersion : CurrentBenchVersion,
                GpuTargetIsDiscrete: entry.IsDiscreteGpu,
                PowerPlanName: entry.PowerPlanName,
                GpuDriverVersion: entry.GpuDriverVersion,
                CpuTurboBoostMode: entry.CpuTurboBoostMode,
                CpuMaxThrottlePercent: entry.CpuMaxThrottlePercent,
                CpuMaxFreqMhz: entry.CpuMaxFreqMhz,
                BatteryDropPct: entry.BatteryDropPct,
                BatteryDropWh: entry.BatteryDropWh,
                ChargerPowerNote: entry.ChargerPowerNote,
                DisplayOutput: entry.DisplayOutput,
                CpuEppPercent: entry.CpuEppPercent,
                MedianGpuClockMhz: entry.MedianGpuClockMhz,
                PeakGpuClockMhz: entry.PeakGpuClockMhz,
                GpuClockLimitMhz: entry.GpuClockLimitMhz,
                GpuTotalVramMb: entry.GpuTotalVramMb,
                GpuSharedVramMb: entry.GpuSharedVramMb,
                GpuPackageWatts: entry.GpuPackageWatts,
                IgpuPowerMode: entry.IgpuPowerMode,
                CpuWarmupDropPercent: entry.CpuWarmupDropPct,
                GpuWarmupDropPercent: entry.GpuWarmupDropPct);
        }

        if (tempState.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Gpu, out var gRes))
            tempState.ThermalResult = gRes;
        else if (tempState.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Cpu, out var cRes))
            tempState.ThermalResult = cRes;
        else if (tempState.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.CpuAndGpu, out var mRes))
            tempState.ThermalResult = mRes;

        static int? ClampHistInt(int? v, int min, int max) => v.HasValue && v.Value >= min && v.Value <= max ? v : null;
        static double? ClampHistDbl(double? v, double min, double max, int digits)
            => v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value) && v.Value >= min && v.Value <= max
                ? Math.Round(v.Value, digits, MidpointRounding.AwayFromZero)
                : null;

        var payload = BuildLeaderboardPayload(tempState, userNameOverride, machineNameOverride, tags, hmacKeyOverride);
        // Preserve exact recorded split/combined cooling score and raw history fields without double-combining,
        // while keeping every numeric sensor strictly within verifier schema bounds.
        var adjusted = payload with
        {
            CoolingScore = isPureCombinedSoak ? null : (isSingleCoreOnly ? null : (ClampHistInt(entry.CoolingScore, 0, 100) ?? payload.CoolingScore)),
            CombinedCoolingScore = isPureCombinedSoak
                ? (ClampHistInt(entry.CombinedCoolingScore ?? entry.CoolingScore, 0, 100) ?? payload.CombinedCoolingScore)
                : (ClampHistInt(entry.CombinedCoolingScore, 0, 100) ?? payload.CombinedCoolingScore),
            CoolingScope = isPureCombinedSoak ? "combined" : (entry.CoolingScope ?? payload.CoolingScope),
            CoolDownCpuC = isPureCombinedSoak ? null : (ClampHistInt(entry.CoolDownCpuC, -20, 90) ?? payload.CoolDownCpuC),
            CoolDownGpuC = isPureCombinedSoak ? null : (ClampHistInt(entry.CoolDownGpuC, -20, 90) ?? payload.CoolDownGpuC),
            Fan1MaxRpm = ClampHistInt(entry.Fan1MaxRpm, 1, 12000) ?? payload.Fan1MaxRpm,
            Fan2MaxRpm = ClampHistInt(entry.Fan2MaxRpm, 1, 12000) ?? payload.Fan2MaxRpm,
            FanPwmMaxPct = ClampHistInt(entry.FanPwmMaxPct, 0, 100) ?? payload.FanPwmMaxPct,
            CpuBaseGhz = ClampHistDbl(entry.CpuBaseGhz, 0.2, 8.0, 2) ?? payload.CpuBaseGhz,
            CpuWarmupDropPct = ClampHistDbl(entry.CpuWarmupDropPct, 0.0, 100.0, 1) ?? payload.CpuWarmupDropPct,
            GpuWarmupDropPct = ClampHistDbl(entry.GpuWarmupDropPct, 0.0, 100.0, 1) ?? payload.GpuWarmupDropPct,
            CoolingFlags = entry.CoolingFlags is not null ? NormalizeCoolingFlags(entry.CoolingFlags) : payload.CoolingFlags,
            ComboCpuMedianC = hasPureCombined ? (ClampHistInt(entry.ComboCpuMedianC, 15, 120) ?? payload.ComboCpuMedianC) : ClampHistInt(entry.ComboCpuMedianC, 15, 120),
            ComboGpuMedianC = hasPureCombined ? (ClampHistInt(entry.ComboGpuMedianC, 15, 115) ?? payload.ComboGpuMedianC) : ClampHistInt(entry.ComboGpuMedianC, 15, 115),
            ComboCpuAvgW = hasPureCombined ? (ClampHistDbl(entry.ComboCpuAvgW, 0.5, 350.0, 1) ?? payload.ComboCpuAvgW) : ClampHistDbl(entry.ComboCpuAvgW, 0.5, 350.0, 1),
            ComboGpuAvgW = hasPureCombined ? (ClampHistDbl(entry.ComboGpuAvgW, 1.0, 450.0, 1) ?? payload.ComboGpuAvgW) : ClampHistDbl(entry.ComboGpuAvgW, 1.0, 450.0, 1),
            ComboStabilityPct = ClampHistDbl(entry.ComboStabilityPct, 0.0, 100.0, 1) ?? payload.ComboStabilityPct,
            ComboCoolDownC = ClampHistInt(entry.ComboCoolDownC, -20, 90) ?? payload.ComboCoolDownC,
            OnboardDgpu = entry.OnboardDgpu is not null && payload.GpuType != "dGPU" ? SanitizeHardwareIdentity(entry.OnboardDgpu, userNameOverride, machineNameOverride) : payload.OnboardDgpu,
            OnboardDgpuState = entry.OnboardDgpu is not null && payload.GpuType != "dGPU" ? (entry.OnboardDgpuState ?? "idle") : payload.OnboardDgpuState,
            BenchVersion = entry.BenchVersion > 0 ? entry.BenchVersion : payload.BenchVersion,
            // Never stamp an old pre-v1.7.6 history entry as the current appVersion (prevents MIN_APP_VERSION bypass).
            AppVersion = !string.IsNullOrWhiteSpace(entry.AppVersion) ? entry.AppVersion : "1.7.0"
        };

        // Anti-tamper check for local benchmark_history.json:
        // - If entry carries IntegritySig, it MUST verify against the signing key (otherwise strip Sig).
        // - In official Release builds (embedded key, no test override), entries without IntegritySig are NEVER signed.
        bool integrityTampered = (!string.IsNullOrWhiteSpace(entry.IntegritySig) && !VerifyHistoryEntryIntegritySig(entry, hmacKeyOverride))
            || (string.IsNullOrWhiteSpace(entry.IntegritySig)
                && string.IsNullOrWhiteSpace(hmacKeyOverride)
                && !string.IsNullOrWhiteSpace(GetEmbeddedLeaderboardHmacKey()));
        return integrityTampered
            ? adjusted with { Sig = null }
            : SignLeaderboardPayload(adjusted, hmacKeyOverride);
    }

    internal static double? ComputeEfficiencyPtsPerWatt(int? score, double? watts)
    {
        if (score is not > 0 || watts is not >= 1.0 || double.IsNaN(watts.Value) || double.IsInfinity(watts.Value))
            return null;
        return Math.Round(score.Value / watts.Value, 1, MidpointRounding.AwayFromZero);
    }

    internal static double? ResolveEffectiveGpuWattsForEfficiency(bool isDiscreteGpu, double? avgGpuWatts, double? gpuPackageWatts)
    {
        if (isDiscreteGpu)
            return avgGpuWatts is >= 1.0 ? avgGpuWatts : null;
        if (gpuPackageWatts is >= 1.0)
            return gpuPackageWatts;
        return avgGpuWatts is >= 1.0 ? avgGpuWatts : null;
    }

    internal static string FormatEfficiencyPtsPerWatt(double? ptsPerWatt)
    {
        if (ptsPerWatt is not > 0)
            return "—";
        string unit = L.T("б/Вт", "pts/W", "分/W");
        string num = ptsPerWatt.Value >= 10.0
            ? Math.Round(ptsPerWatt.Value, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture)
            : ptsPerWatt.Value.ToString("0.0", CultureInfo.InvariantCulture);
        return $"{num} {unit}";
    }

    internal static (string? Name, string? State) ResolveOnboardDgpuInfo(bool testRanOnDiscreteGpu, LaptopCheckupSnapshot? snapshot)
    {
        if (testRanOnDiscreteGpu)
            return (null, null);

        string? dgpuName = null;
        bool hasDgpu = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        if (hasDgpu && !string.IsNullOrWhiteSpace(HardwareCapabilities.Current.DiscreteGpuName))
            dgpuName = SanitizeHardwareIdentity(HardwareCapabilities.Current.DiscreteGpuName);

        if (string.IsNullOrWhiteSpace(dgpuName) && snapshot is not null && !string.IsNullOrWhiteSpace(snapshot.GpuSummary))
        {
            foreach (string part in snapshot.GpuSummary.Split(['+', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                    || part.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                    || part.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                    || part.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase))
                {
                    dgpuName = SanitizeHardwareIdentity(part);
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(dgpuName))
            return (null, null);

        string state = snapshot?.HardwareHealth.DgpuState == GpuController.DgpuPowerState.Disabled
            ? "disabled"
            : "idle";
        return (dgpuName, state);
    }

    internal static string BuildCanonicalLeaderboardPayload(LeaderboardSubmissionPayload p)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            static void WriteNullableString(Utf8JsonWriter writer, string name, string? val)
            {
                if (val is null) writer.WriteNull(name);
                else writer.WriteString(name, val);
            }

            static void WriteNullableInt(Utf8JsonWriter writer, string name, int? val)
            {
                if (val.HasValue) writer.WriteNumber(name, val.Value);
                else writer.WriteNull(name);
            }

            static void WriteNullableDouble(Utf8JsonWriter writer, string name, double? val, int digits = 1)
            {
                if (!val.HasValue || double.IsNaN(val.Value) || double.IsInfinity(val.Value))
                {
                    writer.WriteNull(name);
                    return;
                }
                double rounded = Math.Round(val.Value, digits, MidpointRounding.AwayFromZero);
                if (rounded == Math.Truncate(rounded))
                    writer.WriteNumber(name, (long)rounded);
                else
                    writer.WriteNumber(name, rounded);
            }

            // Strictly alphabetical order of all 90 signed camelCase properties (excluding "sig").
            w.WriteStartObject();
            w.WriteString("appVersion", p.AppVersion ?? "");
            WriteNullableInt(w, "batteryDesignWh", p.BatteryDesignWh);
            WriteNullableDouble(w, "batteryDropPct", p.BatteryDropPct, 1);
            WriteNullableDouble(w, "batteryDropWh", p.BatteryDropWh, 2);
            w.WriteNumber("benchVersion", p.BenchVersion);
            WriteNullableString(w, "biosMode", p.BiosMode);
            WriteNullableString(w, "biosVersion", p.BiosVersion);
            WriteNullableString(w, "chargerPowerNote", p.ChargerPowerNote);
            WriteNullableInt(w, "combinedCoolingScore", p.CombinedCoolingScore);
            WriteNullableInt(w, "comboCoolDownC", p.ComboCoolDownC);
            WriteNullableDouble(w, "comboCpuAvgW", p.ComboCpuAvgW, 1);
            WriteNullableInt(w, "comboCpuMedianC", p.ComboCpuMedianC);
            WriteNullableDouble(w, "comboGpuAvgW", p.ComboGpuAvgW, 1);
            WriteNullableInt(w, "comboGpuMedianC", p.ComboGpuMedianC);
            WriteNullableInt(w, "comboScore", p.ComboScore);
            WriteNullableDouble(w, "comboStabilityPct", p.ComboStabilityPct, 1);
            WriteNullableInt(w, "coolDownCpuC", p.CoolDownCpuC);
            WriteNullableInt(w, "coolDownDropC", p.CoolDownDropC);
            WriteNullableInt(w, "coolDownGpuC", p.CoolDownGpuC);
            w.WritePropertyName("coolingFlags");
            w.WriteStartArray();
            foreach (string flag in NormalizeCoolingFlags(p.CoolingFlags))
                w.WriteStringValue(flag);
            w.WriteEndArray();
            WriteNullableString(w, "coolingScope", p.CoolingScope);
            WriteNullableInt(w, "coolingScore", p.CoolingScore);
            w.WriteString("cpu", p.Cpu ?? "");
            WriteNullableDouble(w, "cpuAvgW", p.CpuAvgW);
            WriteNullableDouble(w, "cpuBaseGhz", p.CpuBaseGhz, 2);
            WriteNullableInt(w, "cpuEppPercent", p.CpuEppPercent);
            WriteNullableDouble(w, "cpuMaxGhz", p.CpuMaxGhz, 2);
            WriteNullableInt(w, "cpuMaxMhz", p.CpuMaxMhz);
            WriteNullableInt(w, "cpuMaxPercent", p.CpuMaxPercent);
            WriteNullableDouble(w, "cpuMaxW", p.CpuMaxW);
            WriteNullableInt(w, "cpuMedianC", p.CpuMedianC);
            WriteNullableDouble(w, "cpuMedianGhz", p.CpuMedianGhz, 2);
            WriteNullableInt(w, "cpuMultiScore", p.CpuMultiScore);
            WriteNullableInt(w, "cpuPeakC", p.CpuPeakC);
            WriteNullableInt(w, "cpuScore", p.CpuScore);
            WriteNullableInt(w, "cpuSingleScore", p.CpuSingleScore);
            WriteNullableDouble(w, "cpuStabilityPct", p.CpuStabilityPct, 1);
            WriteNullableString(w, "cpuTopology", p.CpuTopology);
            WriteNullableString(w, "cpuTurboMode", p.CpuTurboMode);
            WriteNullableDouble(w, "cpuWarmupDropPct", p.CpuWarmupDropPct, 1);
            WriteNullableString(w, "displayOutput", p.DisplayOutput);
            WriteNullableString(w, "displaySpec", p.DisplaySpec);
            WriteNullableInt(w, "fan1MaxRpm", p.Fan1MaxRpm);
            WriteNullableInt(w, "fan2MaxRpm", p.Fan2MaxRpm);
            WriteNullableInt(w, "fanPwmMaxPct", p.FanPwmMaxPct);
            w.WriteString("gpu", p.Gpu ?? "");
            WriteNullableDouble(w, "gpuAvgW", p.GpuAvgW);
            WriteNullableInt(w, "gpuClockLimitMhz", p.GpuClockLimitMhz);
            w.WriteNumber("gpuCoreOffsetMhz", p.GpuCoreOffsetMhz);
            WriteNullableString(w, "gpuDriver", p.GpuDriver);
            WriteNullableInt(w, "gpuMaxMhz", p.GpuMaxMhz);
            WriteNullableDouble(w, "gpuMaxW", p.GpuMaxW);
            WriteNullableInt(w, "gpuMedianC", p.GpuMedianC);
            WriteNullableInt(w, "gpuMedianMhz", p.GpuMedianMhz);
            w.WriteNumber("gpuMemOffsetMhz", p.GpuMemOffsetMhz);
            WriteNullableInt(w, "gpuPeakC", p.GpuPeakC);
            WriteNullableDouble(w, "gpuPkgW", p.GpuPkgW);
            WriteNullableInt(w, "gpuScore", p.GpuScore);
            WriteNullableInt(w, "gpuSharedVramGb", p.GpuSharedVramGb);
            WriteNullableDouble(w, "gpuStabilityPct", p.GpuStabilityPct, 1);
            w.WriteString("gpuType", p.GpuType ?? "");
            WriteNullableInt(w, "gpuVramGb", p.GpuVramGb);
            WriteNullableDouble(w, "gpuWarmupDropPct", p.GpuWarmupDropPct, 1);
            WriteNullableString(w, "igpuPowerMode", p.IgpuPowerMode);
            WriteNullableInt(w, "initialCpuC", p.InitialCpuC);
            WriteNullableInt(w, "initialGpuC", p.InitialGpuC);
            w.WriteString("laptopModel", p.LaptopModel ?? "");
            w.WriteBoolean("ocEnabled", p.OcEnabled);
            WriteNullableString(w, "onboardDgpu", p.OnboardDgpu);
            WriteNullableString(w, "onboardDgpuState", p.OnboardDgpuState);
            WriteNullableString(w, "osVersion", p.OsVersion);
            WriteNullableString(w, "panelInfo", p.PanelInfo);
            WriteNullableString(w, "powerPlan", p.PowerPlan);
            w.WriteString("powerSource", string.IsNullOrWhiteSpace(p.PowerSource) ? "AC" : p.PowerSource);
            w.WriteString("preset", p.Preset ?? "");
            WriteNullableString(w, "ramChannels", p.RamChannels);
            WriteNullableString(w, "ramFormFactor", p.RamFormFactor);
            w.WriteNumber("ramGb", p.RamGb);
            WriteNullableInt(w, "ramMhz", p.RamMhz);
            WriteNullableString(w, "ramType", p.RamType);
            WriteNullableString(w, "ssdModel", p.SsdModel);
            WriteNullableString(w, "storageSummary", p.StorageSummary);
            WriteNullableString(w, "supportedRefreshRates", p.SupportedRefreshRates);
            w.WriteString("systemFamily", p.SystemFamily ?? "");
            w.WritePropertyName("tags");
            w.WriteStartArray();
            foreach (string tag in NormalizeLeaderboardTags(p.Tags))
                w.WriteStringValue(tag);
            w.WriteEndArray();
            WriteNullableInt(w, "vbiosTgpW", p.VbiosTgpW);
            WriteNullableString(w, "vbsHvci", p.VbsHvci);
            w.WriteNumber("vramErrors", p.VramErrors);
            w.WriteNumber("vramMb", p.VramMb);
            WriteNullableString(w, "wifiAdapter", p.WifiAdapter);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static string? ComputeLeaderboardSignature(LeaderboardSubmissionPayload payload, string? hmacKey)
    {
        if (string.IsNullOrWhiteSpace(hmacKey))
            return null;
        string canonical = BuildCanonicalLeaderboardPayload(payload);
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(hmacKey), Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    internal static LeaderboardSubmissionPayload SignLeaderboardPayload(
        LeaderboardSubmissionPayload payload,
        string? hmacKeyOverride = null)
    {
        string? key = hmacKeyOverride is null ? GetEmbeddedLeaderboardHmacKey() : hmacKeyOverride;
        return payload with { Sig = ComputeLeaderboardSignature(payload, key) };
    }

    internal static LeaderboardSubmissionPayload WithLeaderboardTags(
        LeaderboardSubmissionPayload payload,
        IEnumerable<string>? tags,
        string? hmacKeyOverride = null)
        => SignLeaderboardPayload(payload with { Tags = NormalizeLeaderboardTags(tags) }, hmacKeyOverride);

    internal static string SerializeLeaderboardJson(LeaderboardSubmissionPayload payload)
        => JsonSerializer.Serialize(payload, LeaderboardIndentedJsonOptions);

    internal static string SerializeLeaderboardCompactJson(LeaderboardSubmissionPayload payload)
        => JsonSerializer.Serialize(payload, LeaderboardCompactJsonOptions);

    internal static string BuildLeaderboardCompatibilityDiagnostics(
        LaptopCheckupState? state,
        LeaderboardSubmissionPayload payload,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        string S(string? val) => SanitizeReportText(val, userNameOverride, machineNameOverride).Trim();
        string SHw(string? val) => SanitizeHardwareIdentity(val, userNameOverride, machineNameOverride).Trim();
        var sb = new StringBuilder();
        string appVer = string.IsNullOrWhiteSpace(payload.AppVersion)
            ? (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.7.6")
            : payload.AppVersion;
        string storageMode = AppPaths.IsPortable ? "Portable-USB" : "Standard";
        string buildKind = File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll")) || (Environment.ProcessPath is { } ep && new FileInfo(ep).Length > 20 * 1024 * 1024)
            ? "Standalone"
            : "Lite";
        bool isAdmin = ExtendedTools.IsAdmin();
        long uptimeMin = Math.Max(0, Environment.TickCount64 / 60_000);
        string taskStatus = AppPaths.IsPortable ? "Skipped(Portable)" : (PrivilegedHardware.AreTasksAvailableCached() ? "Ready" : "NotInstalled");

        sb.AppendLine($"App: {appVer} | Storage: {storageMode} | Build: {buildKind} | Admin: {(isAdmin ? "Yes" : "No")} | SafeMode: {(SafeModeService.IsSafeMode ? "Yes" : "No")} | Task: {taskStatus} | Uptime: {uptimeMin}m");

        var cap = HardwareCapabilities.Current;
        string board = SHw(cap.BoardName);
        sb.AppendLine($"Platform: {SHw(payload.LaptopModel)} | Family: {SHw(payload.SystemFamily)} | Board: {(string.IsNullOrWhiteSpace(board) ? "n/a" : board)} | Archetype: {cap.Archetype} | BIOS: {S(payload.BiosVersion ?? "n/a")} | OS: {S(payload.OsVersion ?? "n/a")}");

        int? runStartBiosCode = state?.ThermalResult?.StartBiosPowerModeRawCode
            ?? state?.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu)?.StartBiosPowerModeRawCode
            ?? state?.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu)?.StartBiosPowerModeRawCode
            ?? state?.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu)?.StartBiosPowerModeRawCode;
        int? rawBiosCode = runStartBiosCode ?? HardwareSettings.ActiveBiosPowerModeCode;
        string rawBiosHex = rawBiosCode.HasValue ? $"0x{rawBiosCode.Value:X2}" : "n/a";
        string oemPcMgr = PcManagerCompatService.IsOfficialManagerInstalled()
            ? (PcManagerCompatService.ShouldYieldFirmwareHotkeys() ? "Running(Yield)" : "Installed")
            : "Absent";
        sb.AppendLine($"OEM/WMI: HWMI_0={(cap.HasHonorWmi ? "Yes" : "No")} | Modes={(cap.SupportsHonorWinModes ? "5" : (cap.HasHonorWmi ? "3" : "Generic"))} (raw={rawBiosHex}, label={S(payload.BiosMode)}) | PcManager={oemPcMgr} | PowerPlan={S(payload.PowerPlan ?? "n/a")}");

        var missing = new List<string>(8);
        if (payload.CpuMultiScore is > 0 && payload.CpuPeakC is null) missing.Add("CPU_Temp");
        if (payload.CpuMultiScore is > 0 && payload.CpuAvgW is null) missing.Add("CPU_Watts");
        if (payload.CpuMultiScore is > 0 && payload.CpuMedianGhz is null) missing.Add("CPU_Clock");
        if (payload.GpuScore is > 0 && payload.GpuPeakC is null) missing.Add("GPU_Temp");
        if (payload.GpuScore is > 0 && payload.GpuAvgW is null) missing.Add("GPU_Watts");
        if (payload.GpuScore is > 0 && payload.GpuMedianMhz is null) missing.Add("GPU_Clock");
        if (payload.GpuType == "dGPU" && payload.VbiosTgpW is null) missing.Add("dGPU_TGP");
        if (state?.Snapshot.HardwareHealth is { } hh && hh.Fan1Rpm is null && hh.Fan2Rpm is null) missing.Add("Fan_RPM");
        if (state?.Snapshot.HardwareHealth is { Disks.Count: > 0 } hhd && hhd.Disks.All(d => string.IsNullOrWhiteSpace(d.Details))) missing.Add("SSD_SMART");

        var flags = new List<string>(6);
        if (!isAdmin) flags.Add("no_admin");
        if (cap.HasHonorWmi && rawBiosCode is { } rc && rc is not (0 or 1 or 3 or 4 or 5))
            flags.Add($"unknown_bios_code=0x{rc:X2}");
        if (oemPcMgr != "Absent") flags.Add("pc_manager_present");
        if (payload.GpuType == "dGPU" && payload.VbiosTgpW is >= 90 && payload.GpuMaxW is > 0 and <= 68)
            flags.Add("dgpu_power_cap_low");
        if (state?.ThermalResult?.GpuDeviceRemovedTdr == true)
            flags.Add("tdr_detected");
        if (state?.ThermalResult?.SettingsChangedDuringTest == true)
            flags.Add("settings_changed_mid_test");

        sb.AppendLine($"Sensors: GPU={payload.GpuType} ({SHw(payload.Gpu)}) | Drv={S(payload.GpuDriver ?? "n/a")} | iGpuMode={S(payload.IgpuPowerMode ?? "n/a")} | DispOut={S(payload.DisplayOutput ?? "n/a")}");
        sb.AppendLine($"Missing: {(missing.Count > 0 ? string.Join(", ", missing) : "none")}");
        sb.AppendLine($"Flags: {(flags.Count > 0 ? string.Join(", ", flags) : "none")}");

        var issues = AppLog.GetSessionIssueSnapshot(8);
        if (issues.Count > 0)
        {
            sb.AppendLine("Errors(session):");
            foreach (var it in issues)
            {
                string exPart = string.IsNullOrWhiteSpace(it.ExceptionType) ? "" : $" [{it.ExceptionType}]";
                sb.AppendLine($"  [{it.Level}] (v{appVer}, x{it.Count}){exPart}: {S(it.Message)}");
            }
        }
        else
        {
            sb.AppendLine("Errors(session): none");
        }

        return sb.ToString().TrimEnd();
    }

    internal static string BuildLeaderboardClipboardBundle(string formattedJson, string? compatibilityDiagnostics)
    {
        if (string.IsNullOrWhiteSpace(compatibilityDiagnostics))
            return formattedJson;
        return $"```json\n{formattedJson}\n```\n\n<details>\n<summary>Technical compatibility summary (anonymized, not published on site)</summary>\n\n```text\n{compatibilityDiagnostics}\n```\n</details>";
    }

    internal static LeaderboardIssueUrlResult BuildLeaderboardIssueUrlResult(
        LeaderboardSubmissionPayload payload,
        int maxUrlLength = MaxLeaderboardIssueUrlLength,
        bool allowPayloadInUrl = false)
    {
        string rawTitle = $"[Benchmark] {payload.LaptopModel} ({payload.GpuType})";
        if (rawTitle.Length > 120)
            rawTitle = rawTitle[..120].TrimEnd();
        string baseUrl = $"{SettingsBackupService.GitHubNewIssueUrl}?template=leaderboard-submission.yml&title={Uri.EscapeDataString(rawTitle)}";
        string compactJson = SerializeLeaderboardCompactJson(payload);
        if (!allowPayloadInUrl)
            return new LeaderboardIssueUrlResult(baseUrl, false, compactJson);
        string fullUrl = $"{baseUrl}&payload={Uri.EscapeDataString(compactJson)}";
        return fullUrl.Length <= maxUrlLength
            ? new LeaderboardIssueUrlResult(fullUrl, true, compactJson)
            : new LeaderboardIssueUrlResult(baseUrl, false, compactJson);
    }

    internal static string BuildLeaderboardIssueUrl(LeaderboardSubmissionPayload payload)
        => BuildLeaderboardIssueUrlResult(payload).Url;

    private static string BuildThermalSummaryValue(ThermalLoadTestResult tr)
    {
        var parts = new List<string>();
        if (tr.PeakCpuTempC.HasValue)
        {
            string temp = $"CPU {tr.IdleCpuTempC?.ToString() ?? "—"}°C → {tr.PeakCpuTempC.Value}°C";
            if (tr.SustainedCpuTempC.HasValue)
                temp += L.T($" (уст. {tr.SustainedCpuTempC.Value}°C)", $" (sust. {tr.SustainedCpuTempC.Value}°C)", $"（稳定 {tr.SustainedCpuTempC.Value}°C）");
            if (tr.CoolDownDropC.HasValue && tr.CoolDownEndCpuTempC.HasValue)
                temp += L.T($", остыв. {tr.CoolDownEndCpuTempC.Value}°C (−{tr.CoolDownDropC.Value}°C)", $", cool {tr.CoolDownEndCpuTempC.Value}°C (−{tr.CoolDownDropC.Value}°C)", $"，降温至 {tr.CoolDownEndCpuTempC.Value}°C (−{tr.CoolDownDropC.Value}°C)");
            parts.Add(temp);
        }
        if (tr.SustainedCpuWatts.HasValue)
            parts.Add($"{tr.SustainedCpuWatts.Value:0.0}W");
        if (tr.SustainedCpuGhz.HasValue)
        {
            if (tr.CpuBaseClockGhz.HasValue && tr.CpuBaseClockPercent.HasValue)
            {
                parts.Add(L.T(
                    $"{tr.SustainedCpuGhz.Value:0.00} / {tr.CpuBaseClockGhz.Value:0.00} ГГц ({tr.CpuBaseClockPercent.Value:0}% базы)",
                    $"{tr.SustainedCpuGhz.Value:0.00} / {tr.CpuBaseClockGhz.Value:0.00} GHz ({tr.CpuBaseClockPercent.Value:0}% base)",
                    $"{tr.SustainedCpuGhz.Value:0.00} / {tr.CpuBaseClockGhz.Value:0.00} GHz（基准 {tr.CpuBaseClockPercent.Value:0}%）"));
            }
            else
            {
                parts.Add($"{tr.SustainedCpuGhz.Value:0.00} GHz");
            }
        }
        if (tr.Fan1MaxRpm.HasValue || tr.Fan2MaxRpm.HasValue)
        {
            string rpm = $"{tr.Fan1MaxRpm?.ToString() ?? "?"}/{tr.Fan2MaxRpm?.ToString() ?? "?"} RPM";
            if (tr.FanPwmMaxPercent.HasValue)
                rpm += $" (PWM {tr.FanPwmMaxPercent.Value}%)";
            parts.Add(rpm);
        }
        if (tr.ThroughputDropPercent is >= 1.0)
            parts.Add(L.T($"просадка {tr.ThroughputDropPercent.Value:0}%", $"drop {tr.ThroughputDropPercent.Value:0}%", $"性能下降 {tr.ThroughputDropPercent.Value:0}%"));
        if (tr.CpuScore is > 0)
        {
            string cpuDetail = tr.CpuSingleScore is > 0 && tr.CpuMultiScore is > 0
                ? $"1C {tr.CpuSingleScore.Value} / MC {tr.CpuMultiScore.Value}"
                : $"{tr.ScoreMopsPerSec:0.0} MOps/s";
            parts.Add($"CPU Score {tr.CpuScore.Value} ({cpuDetail})");
        }
        else if (tr.ScoreMopsPerSec > 0)
            parts.Add($"{tr.ScoreMopsPerSec:0.0} MOps/s");
        if (tr.PeakGpuTempC.HasValue || tr.AvgGpuFps.HasValue || tr.AvgGpuWatts.HasValue || tr.GpuScore is > 0 || tr.VramAllocatedMb > 0 || tr.VramErrorCount > 0 || tr.GpuDeviceRemovedTdr || tr.GpuFallbackUnavailable)
        {
            var gParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tr.GpuAdapterName)) gParts.Add(tr.GpuAdapterName);
            if (tr.PeakGpuTempC.HasValue) gParts.Add(L.T($"пик {tr.PeakGpuTempC.Value}°C", $"peak {tr.PeakGpuTempC.Value}°C", $"峰值 {tr.PeakGpuTempC.Value}°C"));
            if ((tr.AvgGpuWatts ?? tr.PeakGpuWatts) is { } gw)
            {
                if (tr.GpuPowerLimitWatts is { } tgp && tr.GpuTgpPercent is { } tgpPct)
                {
                    gParts.Add(L.T(
                        $"{gw:0} / {tgp:0} Вт ({tgpPct:0}% TGP)",
                        $"{gw:0} / {tgp:0} W ({tgpPct:0}% TGP)",
                        $"{gw:0} / {tgp:0} W（{tgpPct:0}% TGP）"));
                }
                else
                {
                    gParts.Add($"{gw:0.0} W");
                }
            }
            if (tr.AvgGpuFps.HasValue) gParts.Add($"{tr.AvgGpuFps.Value:0.0} FPS");
            if (tr.GpuRenderWidth > 0 && tr.GpuRenderHeight > 0) gParts.Add($"{tr.GpuRenderWidth}×{tr.GpuRenderHeight}");
            if (tr.GpuScore is > 0) gParts.Add($"GPU Score {tr.GpuScore.Value}");
            if (FormatVramStatusTag(tr) is { } vramTag) gParts.Add(vramTag);
            if (tr.GpuThroughputDropPercent is >= 1.0) gParts.Add(L.T($"просадка {tr.GpuThroughputDropPercent.Value:0}%", $"drop {tr.GpuThroughputDropPercent.Value:0}%", $"降幅 {tr.GpuThroughputDropPercent.Value:0}%"));
            if (tr.GpuDeviceRemovedTdr) gParts.Add(!string.IsNullOrWhiteSpace(tr.GpuTdrReason) ? $"TDR ({tr.GpuTdrReason})" : "TDR");
            if (tr.GpuFallbackUnavailable && gParts.Count == 0 && !string.IsNullOrWhiteSpace(tr.GpuFallbackReason)) gParts.Add(tr.GpuFallbackReason);
            if (gParts.Count > 0) parts.Add("GPU: " + string.Join(", ", gParts));
        }
        if (tr.InterruptedBySuspend)
            parts.Add(L.T("прерван сном (не засчитан)", "aborted by sleep (not counted)", "休眠中断（无效）"));
        return string.Join(" • ", parts);
    }

    private static string FormatProfileShortLabel(ThermalLoadProfile profile) => profile switch
    {
        ThermalLoadProfile.SingleCore => "CPU Single-Core",
        ThermalLoadProfile.AllCoreCooling => "CPU Multi-Core",
        ThermalLoadProfile.Light => L.T("CPU, лёгкий", "CPU light", "CPU 轻量"),
        ThermalLoadProfile.GpuD3d11 => "GPU (Direct3D 11)",
        ThermalLoadProfile.CpuAndGpu => L.T("CPU + GPU (совместный)", "CPU + GPU (combined)", "CPU + GPU 双烤"),
        _ => profile.ToString()
    };

    internal static string? BuildPassiveSensorsLine(HardwareHealthCheckService.HealthCheckReport h)
    {
        var parts = new List<string>(4);
        if (h.CpuTempC.HasValue)
            parts.Add($"CPU {h.CpuTempC.Value}°C");
        if (h.RamTempC.HasValue)
            parts.Add(L.T($"ОЗУ {h.RamTempC.Value}°C", $"RAM {h.RamTempC.Value}°C", $"内存 {h.RamTempC.Value}°C"));
        if (h.Fan1Rpm.HasValue || h.Fan2Rpm.HasValue)
            parts.Add($"{h.Fan1Rpm?.ToString() ?? "?"}/{h.Fan2Rpm?.ToString() ?? "?"} RPM" + (h.FanPwmPercent.HasValue ? $" (PWM {h.FanPwmPercent.Value}%)" : ""));
        else if (h.FanPwmPercent.HasValue)
            parts.Add($"PWM {h.FanPwmPercent.Value}%");
        return parts.Count > 0 ? string.Join(" • ", parts) : null;
    }

    internal sealed record UncheckedReportSummary(
        IReadOnlyList<string> UncheckedSteps,
        IReadOnlyList<string> AdminLimitedItems)
    {
        internal bool HasAny => UncheckedSteps.Count > 0 || AdminLimitedItems.Count > 0;
    }

    internal static UncheckedReportSummary CollectUncheckedReportItems(LaptopCheckupState state, bool? isAdminOverride = null)
    {
        bool isAdmin = isAdminOverride ?? ExtendedTools.IsAdmin();
        var h = state.Snapshot.HardwareHealth;
        var steps = new List<string>(7);
        var adminItems = new List<string>(4);

        if (state.ScreenOutcome is CheckStepOutcome.NotTested or CheckStepOutcome.Skipped)
            steps.Add(L.T("Экран", "Display", "屏幕"));
        if (state.KeyboardOutcome is CheckStepOutcome.NotTested or CheckStepOutcome.Skipped)
            steps.Add(L.T("Клавиатура и мышь", "Keyboard & Mouse", "键盘与鼠标"));
        if (state.MediaOutcome is CheckStepOutcome.NotTested or CheckStepOutcome.Skipped)
            steps.Add(L.T("Аудио и камера", "Audio & Camera", "音频与摄像头"));
        if (EvaluateThermalOutcome(state.ThermalResult) is CheckStepOutcome.NotTested or CheckStepOutcome.Skipped)
            steps.Add(L.T("Бенчмарк CPU/GPU", "CPU/GPU Benchmark", "CPU/GPU 基准"));
        if (state.RamTestResult is null)
            steps.Add(L.T("быстрый тест ОЗУ", "quick RAM test", "内存快测"));
        if (state.SsdSpeedResult is null or { SkippedReadOnly: true })
            steps.Add(L.T("тест чтения SSD", "SSD read test", "SSD 读速测试"));
        if (state.PhysicalInspection.CheckedCount == 0)
            steps.Add(L.T("осмотр корпуса", "physical inspection", "外观检查"));

        if (!isAdmin)
        {
            if (NeedsAdminForSsdWearDetails(isAdmin: false, h.Disks))
                adminItems.Add(L.T("ресурс и объём записи SSD (S.M.A.R.T.)", "SSD wear % & written data (S.M.A.R.T.)", "SSD 寿命与写入量 (S.M.A.R.T.)"));
            if (!h.Fan1Rpm.HasValue && !h.Fan2Rpm.HasValue && HardwareCapabilities.Current.HasHonorWmi)
                adminItems.Add(L.T("обороты кулеров (RPM)", "fan speeds (RPM)", "风扇转速 (RPM)"));
            if (!h.CpuTempC.HasValue)
                adminItems.Add(L.T("температура CPU", "CPU temperature", "CPU 温度"));
            if (state.Snapshot.Stability is { ReadSucceeded: false })
                adminItems.Add(L.T("журнал сбоев Windows", "Windows crash log", "Windows 崩溃日志"));
        }

        return new UncheckedReportSummary(steps, adminItems);
    }

    internal static string BuildPlainTextReport(
        LaptopCheckupState state,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        var s = state.Snapshot;
        var h = s.HardwareHealth;
        var ov = EvaluateOverallVerdict(state);
        string appVer = GetAppVersionThreePart();
        var sb = new StringBuilder();
        sb.AppendLine(L.T($"MagicTray v{appVer} — Отчёт проверки ноутбука", $"MagicTray v{appVer} — Laptop Checkup Report", $"MagicTray v{appVer} — 笔记本检测报告"));
        sb.AppendLine(L.T($"Итог: {ov.Headline}", $"Verdict: {ov.Headline}", $"总结：{ov.Headline}"));
        sb.AppendLine(L.T($"Дата: {s.CapturedAtLocal:yyyy-MM-dd HH:mm}", $"Date: {s.CapturedAtLocal:yyyy-MM-dd HH:mm}", $"日期：{s.CapturedAtLocal:yyyy-MM-dd HH:mm}"));
        string modelDisplay = FormatModelWithFamily(s.SystemModel, s.SystemFamily);
        sb.AppendLine(L.T($"Модель: {modelDisplay}", $"Model: {modelDisplay}", $"型号：{modelDisplay}"));
        sb.AppendLine(L.T($"Процессор: {s.CpuName}", $"CPU: {s.CpuName}", $"处理器：{s.CpuName}"));
        if (!string.IsNullOrWhiteSpace(s.GpuSummary))
            sb.AppendLine(L.T($"Видеокарта: {s.GpuSummary}", $"GPU: {s.GpuSummary}", $"显卡：{s.GpuSummary}"));
        sb.AppendLine(L.T($"ОЗУ (канал/слоты): {s.RamSummary}", $"RAM (channel/slots): {s.RamSummary}", $"内存（通道/插槽）：{s.RamSummary}"));
        if (state.RamTestResult is { } ramRes)
        {
            sb.AppendLine(L.T(
                $"Тест ОЗУ: {(ramRes.Passed ? "OK" : "ОШИБКИ")} ({ramRes.TestedMegabytes} МБ, {ramRes.ErrorCount} ош., {ramRes.BandwidthGbPerSec:0.0} ГБ/с)",
                $"RAM test: {(ramRes.Passed ? "OK" : "ERRORS")} ({ramRes.TestedMegabytes} MB, {ramRes.ErrorCount} err, {ramRes.BandwidthGbPerSec:0.0} GB/s)",
                $"内存测试：{(ramRes.Passed ? "正常" : "异常")}（{ramRes.TestedMegabytes} MB，{ramRes.ErrorCount} 错误，{ramRes.BandwidthGbPerSec:0.0} GB/s）"));
        }
        if (state.SsdSpeedResult is { SkippedReadOnly: false } ssdRes)
            sb.AppendLine(FormatSsdSpeedResult(ssdRes));
        string displayOutLoc = FormatDisplayOutputLocalized(s.DisplayOutput);
        string displayOutPart = !string.IsNullOrWhiteSpace(displayOutLoc) ? $" • {displayOutLoc}" : "";
        sb.AppendLine(L.T($"Экран: {s.DisplaySummary}{displayOutPart}", $"Display: {s.DisplaySummary}{displayOutPart}", $"屏幕：{s.DisplaySummary}{displayOutPart}"));
        if (!string.IsNullOrWhiteSpace(s.NetworkSummary))
        {
            string wifiQ = s.WifiLink is not null ? $" • {FormatWifiLinkQuality(s.WifiLink)}" : "";
            sb.AppendLine(L.T($"Сеть: {s.NetworkSummary}{wifiQ}", $"Network: {s.NetworkSummary}{wifiQ}", $"网络：{s.NetworkSummary}{wifiQ}"));
        }
        sb.AppendLine(L.T($"ОС: {s.OsSummary}", $"OS: {s.OsSummary}", $"系统：{s.OsSummary}"));
        sb.AppendLine(L.T($"Сбои (30 дн.): {FormatStabilitySummary(s.Stability)}", $"Crashes (30d): {FormatStabilitySummary(s.Stability)}", $"崩溃记录 (30天)：{FormatStabilitySummary(s.Stability)}"));
        sb.AppendLine(L.T($"Блокировки (MDM/BitLocker): {FormatWindowsLocksSummary(s.WindowsLocks)}", $"Locks (MDM/BitLocker): {FormatWindowsLocksSummary(s.WindowsLocks)}", $"安全锁 (MDM/BitLocker)：{FormatWindowsLocksSummary(s.WindowsLocks)}"));
        sb.AppendLine(L.T($"Батарея: {BuildBatteryLine(s)}", $"Battery: {BuildBatteryLine(s)}", $"电池：{BuildBatteryLine(s)}"));
        if (BuildPassiveSensorsLine(h) is { } sensorsLine)
            sb.AppendLine(L.T($"Термодатчики и кулеры: {sensorsLine}", $"Thermals & fans: {sensorsLine}", $"温度与风扇：{sensorsLine}"));

        if (h.Disks.Count == 0)
            sb.AppendLine(L.T("SSD/диски: нет данных", "Storage: unavailable", "硬盘：未知"));
        else
            foreach (var d in h.Disks)
                sb.AppendLine(L.T($"Диск: {d.Model} — {HardwareHealthCheckService.FormatDiskStatusLine(d)}", $"Disk: {d.Model} — {HardwareHealthCheckService.FormatDiskStatusLine(d)}", $"硬盘：{d.Model} — {HardwareHealthCheckService.FormatDiskStatusLine(d)}"));

        int critCount = h.DeviceErrors.Count(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        sb.AppendLine(L.T($"Ошибки устройств: {critCount}", $"Device errors: {critCount}", $"设备错误数：{critCount}"));

        string testedDispPart = string.IsNullOrWhiteSpace(state.ScreenTestedDisplayInfo) ? "" : $" • {state.ScreenTestedDisplayInfo}";
        sb.AppendLine(L.T($"Проверка экрана: {FormatOutcomeLabel(state.ScreenOutcome)}{testedDispPart}", $"Screen test: {FormatOutcomeLabel(state.ScreenOutcome)}{testedDispPart}", $"屏幕检测：{FormatOutcomeLabel(state.ScreenOutcome)}{testedDispPart}")
            + (string.IsNullOrWhiteSpace(state.ScreenNote) ? "" : $" ({state.ScreenNote})"));
        string tpPart = state.IsTouchpadVerified ? L.T(" • тачпад/мышь OK", " • touchpad/mouse OK", " • 触控板/鼠标正常") : "";
        string chatPart = !string.IsNullOrWhiteSpace(state.KeyChatterWarning) ? $" • {state.KeyChatterWarning}" : "";
        string dblPart = !string.IsNullOrWhiteSpace(state.MouseDoubleClickWarning) ? $" • {state.MouseDoubleClickWarning}" : "";
        sb.AppendLine(L.T($"Клавиатура: {FormatOutcomeLabel(state.KeyboardOutcome)} ({state.TestedKeysCount}){tpPart}{chatPart}{dblPart}", $"Keyboard: {FormatOutcomeLabel(state.KeyboardOutcome)} ({state.TestedKeysCount}){tpPart}{chatPart}{dblPart}", $"键盘：{FormatOutcomeLabel(state.KeyboardOutcome)} ({state.TestedKeysCount}){tpPart}{chatPart}{dblPart}"));

        var mediaExtras = new List<string>();
        if (state.MicPeakPercent > 0) mediaExtras.Add(L.T($"пик микр. {state.MicPeakPercent}%", $"mic peak {state.MicPeakPercent}%", $"麦克风峰值 {state.MicPeakPercent}%"));
        if (state.MicLoopbackVerified) mediaExtras.Add(L.T("запись 3 с проверена", "3s loopback verified", "3 秒回放已验证"));
        if (!string.IsNullOrWhiteSpace(state.MediaNote)) mediaExtras.Add(state.MediaNote);
        sb.AppendLine(L.T($"Динамики / микрофон / камера: {FormatOutcomeLabel(state.MediaOutcome)}", $"Speakers / Mic / Camera: {FormatOutcomeLabel(state.MediaOutcome)}", $"扬声器 / 麦克风 / 摄像头：{FormatOutcomeLabel(state.MediaOutcome)}")
            + (mediaExtras.Count > 0 ? $" ({string.Join(", ", mediaExtras)})" : ""));

        if (state.ThermalResult is { } tr)
        {
            string modeLabel = FormatProfileShortLabel(tr.LoadProfile);
            string ocTag = tr.LoadProfile != ThermalLoadProfile.AllCoreCooling && tr.LoadProfile != ThermalLoadProfile.Light
                ? $", {FormatGpuOcTag(tr.GpuOcEnabled, tr.GpuCoreOffsetMhz, tr.GpuMemOffsetMhz)}"
                : "";
            string warmTag = tr.WarmupDurationSeconds > 0
                ? L.T($", прогрев {tr.WarmupDurationSeconds} с", $", warmup {tr.WarmupDurationSeconds}s", $"，预热 {tr.WarmupDurationSeconds} 秒")
                : "";
            sb.AppendLine(L.T($"Тест охлаждения ({tr.DurationSeconds} с замер{warmTag}, {modeLabel}{ocTag}): {BuildThermalSummaryValue(tr)}",
                $"Cooling test ({tr.DurationSeconds}s measure{warmTag}, {modeLabel}{ocTag}): {BuildThermalSummaryValue(tr)}",
                $"散热测试（测量 {tr.DurationSeconds} 秒{warmTag}，{modeLabel}{ocTag}）：{BuildThermalSummaryValue(tr)}"));
            string runPowerText = FormatPowerSourceForReport(tr.OnAcPower, tr.BatteryDropPct, tr.BatteryDropWh, tr.ChargerPowerNote ?? s.ChargerPowerNote);
            string runDispOut = FormatDisplayOutputLocalized(tr.DisplayOutput ?? s.DisplayOutput);
            string dispTail = string.IsNullOrWhiteSpace(runDispOut) ? "" : $" • {L.T("Экран", "Display", "屏幕")}: {runDispOut}";
            sb.AppendLine(L.T($"Питание теста: {runPowerText}{dispTail}", $"Test Power: {runPowerText}{dispTail}", $"测试供电：{runPowerText}{dispTail}"));
            var txtCoolInfo = ResolveEffectiveCoolingSummary(state);
            string txtCoolStr = FormatCoolingSummaryForReport(txtCoolInfo);
            var txtCleanPerf = ComputeCleanPerformanceSummary(state);
            int? txtPerfScore = txtCleanPerf.OverallScore ?? tr.ComboScore;
            if (!string.IsNullOrWhiteSpace(txtCoolStr) || txtPerfScore.HasValue)
            {
                var scParts = new List<string>(2);
                if (txtPerfScore.HasValue) scParts.Add(L.T($"Производительность: {txtPerfScore.Value}", $"Performance Score: {txtPerfScore.Value}", $"性能评分：{txtPerfScore.Value}"));
                if (!string.IsNullOrWhiteSpace(txtCoolStr)) scParts.Add(L.T($"Охлаждение: {txtCoolStr}", $"Cooling Score: {txtCoolStr}", $"散热评分：{txtCoolStr}"));
                sb.AppendLine(string.Join(" • ", scParts));
            }
            if (tr.InitialCpuTempC.HasValue || tr.InitialGpuTempC.HasValue || tr.InitialBatteryTempC.HasValue)
            {
                var initParts = new List<string>(3);
                if (tr.InitialCpuTempC.HasValue) initParts.Add($"CPU {tr.InitialCpuTempC.Value}°C");
                if (tr.InitialGpuTempC.HasValue) initParts.Add($"GPU {tr.InitialGpuTempC.Value}°C");
                if (tr.InitialBatteryTempC.HasValue) initParts.Add(L.T($"АКБ {tr.InitialBatteryTempC.Value}°C", $"Bat {tr.InitialBatteryTempC.Value}°C", $"电池 {tr.InitialBatteryTempC.Value}°C"));
                sb.AppendLine(L.T($"Стартовые температуры: {string.Join(", ", initParts)}", $"Initial temperatures: {string.Join(", ", initParts)}", $"初始温度：{string.Join("，", initParts)}"));
            }
            if (tr.Verdict != CoolingVerdict.Unknown || tr.GpuFallbackUnavailable)
                sb.AppendLine(L.T($"Вердикт охлаждения: {FormatCoolingVerdict(tr)}", $"Cooling verdict: {FormatCoolingVerdict(tr)}", $"散热评估：{FormatCoolingVerdict(tr)}"));
            if (FormatBatteryStressDropSummary(tr) is { } batDropLine)
                sb.AppendLine(batDropLine);
            var advice = BuildThermalAdvice(tr, state.ThermalDelta, state.CrossThermalDiagnosis);
            if (advice.Count > 0)
            {
                sb.AppendLine(L.T("Рекомендации:", "Recommendations:", "建议："));
                sb.AppendLine(FormatThermalAdviceBlock(advice));
            }
        }
        var batRecal = EvaluateBatteryRecalibration(s, state.ThermalResult);
        if (batRecal.Suspected)
            sb.AppendLine($"⚠ {BatteryRecalibrationAssessment.Headline}");

        string usbNote = state.UsbDetectionsCount > 0
            ? L.T($" • USB-подключений подтверждено: {state.UsbDetectionsCount}", $" • USB plug-ins verified: {state.UsbDetectionsCount}", $" • 已验证 USB 插入：{state.UsbDetectionsCount}")
            : "";
        sb.AppendLine(L.T($"Осмотр корпуса: {FormatPhysicalInspectionSummary(state.PhysicalInspection)}{usbNote}", $"Physical inspection: {FormatPhysicalInspectionSummary(state.PhysicalInspection)}{usbNote}", $"外观与接口检查：{FormatPhysicalInspectionSummary(state.PhysicalInspection)}{usbNote}"));

        var uncheckedSum = CollectUncheckedReportItems(state);
        if (uncheckedSum.UncheckedSteps.Count > 0)
            sb.AppendLine(L.T(
                $"Не проверено: {string.Join(", ", uncheckedSum.UncheckedSteps)}",
                $"Not tested: {string.Join(", ", uncheckedSum.UncheckedSteps)}",
                $"未检测项：{string.Join("、", uncheckedSum.UncheckedSteps)}"));
        if (uncheckedSum.AdminLimitedItems.Count > 0)
            sb.AppendLine(L.T(
                $"Ограничено без прав администратора: {string.Join(", ", uncheckedSum.AdminLimitedItems)} (запустите от администратора для полной проверки)",
                $"Limited without administrator rights: {string.Join(", ", uncheckedSum.AdminLimitedItems)} (run as administrator for a complete check)",
                $"缺少管理员权限受限项：{string.Join("、", uncheckedSum.AdminLimitedItems)}（以管理员身份运行可获取完整数据）"));

        if (state.ThermalSlotDeltas.Count > 1)
        {
            foreach (var slot in new[] { ThermalBaselineSlot.Cpu, ThermalBaselineSlot.Gpu, ThermalBaselineSlot.CpuAndGpu })
            {
                if (state.ThermalSlotDeltas.TryGetValue(slot, out var sDelta) && sDelta.Verdict != ThermalDeltaVerdict.NoBaseline)
                    sb.AppendLine(L.T($"Эталон: {FormatThermalDeltaSummary(sDelta)}", $"Baseline: {FormatThermalDeltaSummary(sDelta)}", $"基准：{FormatThermalDeltaSummary(sDelta)}"));
            }
        }
        else if (state.ThermalDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline } td)
        {
            sb.AppendLine(L.T($"Эталон: {FormatThermalDeltaSummary(td)}", $"Baseline: {FormatThermalDeltaSummary(td)}", $"基准：{FormatThermalDeltaSummary(td)}"));
        }

        if (state.CrossThermalDiagnosis is { Kind: not CrossThermalDiagnosisKind.None } crossDiag)
            sb.AppendLine(FormatCrossThermalDiagnosis(crossDiag));

        sb.AppendLine(L.T("Примечание: отчёт очищен от серийных номеров, имён пользователей, путей, сетевых и системных идентификаторов.", "Note: sanitized (no serial numbers, usernames, paths, or network/device identifiers).", "说明：报告已脱敏，不含序列号、用户名、路径及网络与系统标识。"));
        sb.AppendLine(L.T(
            $"Сформировано в MagicTray v{appVer} by beskrov • https://github.com/Beskrov/MagicTray • Онлайн-таблица ноутбуков: https://beskrov.github.io/MagicTray/",
            $"Generated with MagicTray v{appVer} by beskrov • https://github.com/Beskrov/MagicTray • Online Laptop Leaderboard: https://beskrov.github.io/MagicTray/",
            $"由 MagicTray v{appVer} by beskrov 生成 • https://github.com/Beskrov/MagicTray • 在线笔记本榜单：https://beskrov.github.io/MagicTray/"));

        // Sanitize line-by-line so factory SMBIOS model/brand words (e.g. "HONOR MagicBook", "AMD Ryzen")
        // are not corrupted into "[device]" when the user named their PC after the laptop brand,
        // while custom hostnames, usernames, paths, GUIDs, MACs, IPs, and serials remain strictly redacted.
        string[] rawLines = sb.ToString().TrimEnd().Split(["\r\n", "\n"], StringSplitOptions.None);
        for (int i = 0; i < rawLines.Length; i++)
        {
            string line = rawLines[i];
            if (line.StartsWith("Модель:", StringComparison.Ordinal)
                || line.StartsWith("Model:", StringComparison.Ordinal)
                || line.StartsWith("型号：", StringComparison.Ordinal)
                || line.StartsWith("Процессор:", StringComparison.Ordinal)
                || line.StartsWith("CPU:", StringComparison.Ordinal)
                || line.StartsWith("处理器：", StringComparison.Ordinal)
                || line.StartsWith("Видеокарта:", StringComparison.Ordinal)
                || line.StartsWith("GPU:", StringComparison.Ordinal)
                || line.StartsWith("显卡：", StringComparison.Ordinal)
                || line.StartsWith("Тест охлаждения", StringComparison.Ordinal)
                || line.StartsWith("Cooling test", StringComparison.Ordinal)
                || line.StartsWith("散热测试", StringComparison.Ordinal))
            {
                rawLines[i] = SanitizeHardwareIdentity(line, userNameOverride, machineNameOverride);
            }
            else
            {
                rawLines[i] = SanitizeReportText(line, userNameOverride, machineNameOverride);
            }
        }
        return string.Join(Environment.NewLine, rawLines);
    }

    private static string BuildCoolingSvgChart(ThermalLoadTestResult tr)
    {
        var samples = tr.Samples;
        if (samples is null || samples.Count < 2)
            return string.Empty;

        const double W = 680.0;
        const double H = 190.0;
        const double padL = 42.0, padR = 46.0, padT = 18.0, padB = 26.0;
        double plotW = W - padL - padR;
        double plotH = H - padT - padB;
        double maxT = Math.Max(1.0, samples[^1].ElapsedSeconds);
        const double minTemp = 30.0, maxTemp = 105.0;

        double MapX(double t) => padL + Math.Clamp(t / maxT, 0.0, 1.0) * plotW;
        double MapTempY(double c) => padT + (1.0 - Math.Clamp((c - minTemp) / (maxTemp - minTemp), 0.0, 1.0)) * plotH;

        var firstMeasure = samples.FirstOrDefault(s => !s.IsWarmup && !s.IsCoolDown);
        var firstCool = samples.FirstOrDefault(s => s.IsCoolDown);
        double warmEndX = firstMeasure is not null && samples.Any(s => s.IsWarmup) ? MapX(firstMeasure.ElapsedSeconds) : padL;
        double splitX = firstCool is not null ? MapX(firstCool.ElapsedSeconds) : padL + plotW;

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"<svg viewBox=\"0 0 {W:0} {H:0}\" xmlns=\"http://www.w3.org/2000/svg\" style=\"width:100%;height:auto;background:#0f172a;border-radius:8px;border:1px solid #334155;margin-top:12px;\">");
        if (warmEndX > padL)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<rect x=\"{padL:0.#}\" y=\"{padT:0.#}\" width=\"{Math.Max(0, warmEndX - padL):0.#}\" height=\"{plotH:0.#}\" fill=\"rgba(148,163,184,0.12)\" />");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<rect x=\"{warmEndX:0.#}\" y=\"{padT:0.#}\" width=\"{Math.Max(0, splitX - warmEndX):0.#}\" height=\"{plotH:0.#}\" fill=\"rgba(239,68,68,0.08)\" />");
        if (splitX < padL + plotW)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<rect x=\"{splitX:0.#}\" y=\"{padT:0.#}\" width=\"{padL + plotW - splitX:0.#}\" height=\"{plotH:0.#}\" fill=\"rgba(56,189,248,0.08)\" />");

        foreach (int gridC in new[] { 40, 60, 80, 95 })
        {
            double y = MapTempY(gridC);
            string stroke = gridC == 95 ? "#ef4444" : "#334155";
            string dash = gridC == 95 ? " stroke-dasharray=\"5,4\"" : "";
            sb.AppendLine(CultureInfo.InvariantCulture, $"<line x1=\"{padL:0.#}\" y1=\"{y:0.#}\" x2=\"{padL + plotW:0.#}\" y2=\"{y:0.#}\" stroke=\"{stroke}\" stroke-width=\"1\"{dash} />");
            sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL - 6:0.#}\" y=\"{y + 4:0.#}\" fill=\"{(gridC == 95 ? "#fca5a5" : "#94a3b8")}\" font-size=\"10\" text-anchor=\"end\">{gridC}°</text>");
        }

        // Кривая мощности (Вт) или оборотов кулера (RPM)
        bool useWatts = samples.Any(s => s.CpuWatts is > 0.5);
        double maxSec = useWatts
            ? Math.Max(40.0, samples.Where(s => s.CpuWatts.HasValue).Select(s => s.CpuWatts!.Value).DefaultIfEmpty(40.0).Max() * 1.15)
            : Math.Max(3000.0, samples.Select(s => (double)Math.Max(s.Fan1Rpm ?? 0, s.Fan2Rpm ?? 0)).DefaultIfEmpty(3000.0).Max() * 1.1);

        var secPts = new StringBuilder();
        foreach (var pt in samples)
        {
            double? val = useWatts ? pt.CpuWatts : (pt.Fan1Rpm ?? pt.Fan2Rpm);
            if (!val.HasValue) continue;
            double x = MapX(pt.ElapsedSeconds);
            double y = padT + (1.0 - Math.Clamp(val.Value / maxSec, 0.0, 1.0)) * plotH;
            secPts.Append(CultureInfo.InvariantCulture, $"{x:0.#},{y:0.#} ");
        }
        if (secPts.Length > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<polyline fill=\"none\" stroke=\"#38bdf8\" stroke-width=\"1.8\" opacity=\"0.85\" points=\"{secPts}\" />");

        var tempPts = new StringBuilder();
        foreach (var pt in samples)
        {
            if (!pt.CpuTempC.HasValue) continue;
            double x = MapX(pt.ElapsedSeconds);
            double y = MapTempY(pt.CpuTempC.Value);
            tempPts.Append(CultureInfo.InvariantCulture, $"{x:0.#},{y:0.#} ");
        }
        if (tempPts.Length > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<polyline fill=\"none\" stroke=\"#f97316\" stroke-width=\"2.4\" points=\"{tempPts}\" />");

        var gpuPts = new StringBuilder();
        foreach (var pt in samples)
        {
            if (!pt.GpuTempC.HasValue) continue;
            double x = MapX(pt.ElapsedSeconds);
            double y = MapTempY(pt.GpuTempC.Value);
            gpuPts.Append(CultureInfo.InvariantCulture, $"{x:0.#},{y:0.#} ");
        }
        if (gpuPts.Length > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<polyline fill=\"none\" stroke=\"#c084fc\" stroke-width=\"2.0\" points=\"{gpuPts}\" />");

        string secUnit = useWatts
            ? L.T(string.Create(CultureInfo.InvariantCulture, $"{maxSec:0} Вт"), string.Create(CultureInfo.InvariantCulture, $"{maxSec:0}W"), string.Create(CultureInfo.InvariantCulture, $"{maxSec:0}W"))
            : string.Create(CultureInfo.InvariantCulture, $"{maxSec:0} RPM");
        string zeroSecLbl = WebUtility.HtmlEncode(L.T("0 с", "0s", "0秒"));
        string maxSecLbl = WebUtility.HtmlEncode(L.T(string.Create(CultureInfo.InvariantCulture, $"{maxT:0} с"), string.Create(CultureInfo.InvariantCulture, $"{maxT:0}s"), string.Create(CultureInfo.InvariantCulture, $"{maxT:0}秒")));
        sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL + plotW + 5:0.#}\" y=\"{padT + 8:0.#}\" fill=\"#38bdf8\" font-size=\"10\">{WebUtility.HtmlEncode(secUnit)}</text>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL:0.#}\" y=\"{H - 8:0.#}\" fill=\"#94a3b8\" font-size=\"10\">{zeroSecLbl}</text>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL + plotW:0.#}\" y=\"{H - 8:0.#}\" fill=\"#94a3b8\" font-size=\"10\" text-anchor=\"end\">{maxSecLbl}</text>");
        string legTemp = WebUtility.HtmlEncode(L.T("CPU °C", "CPU °C", "CPU 温度"));
        string legSec = WebUtility.HtmlEncode(useWatts ? L.T("Мощность Вт", "CPU Watts", "CPU 功耗") : L.T("Кулер RPM", "Fan RPM", "风扇转速"));
        sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL + 8:0.#}\" y=\"{padT + 12:0.#}\" fill=\"#fb923c\" font-size=\"10\">● {legTemp}</text>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL + 74:0.#}\" y=\"{padT + 12:0.#}\" fill=\"#38bdf8\" font-size=\"10\">● {legSec}</text>");
        if (gpuPts.Length > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"<text x=\"{padL + 168:0.#}\" y=\"{padT + 12:0.#}\" fill=\"#c084fc\" font-size=\"10\">● GPU °C</text>");
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    internal static string BuildHtmlReport(
        LaptopCheckupState state,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        static string H(string value) => WebUtility.HtmlEncode(value);
        string S(string? value) => H(SanitizeReportText(value, userNameOverride, machineNameOverride));
        string SHw(string? value) => H(SanitizeHardwareIdentity(value, userNameOverride, machineNameOverride));
        string SMultiline(string? value) => S(value).Replace("\r\n", "<br/>").Replace("\n", "<br/>");

        var s = state.Snapshot;
        var h = s.HardwareHealth;
        var ov = EvaluateOverallVerdict(state);
        var coreGroups = EvaluateCoreGroups(state);
        int critCount = h.DeviceErrors.Count(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));

        string BadgeFor(CheckStepOutcome o) => o switch
        {
            CheckStepOutcome.Passed => "ok",
            CheckStepOutcome.Warning => "warn",
            CheckStepOutcome.Failed => "bad",
            _ => "neutral"
        };
        string BadgeForLevel(StepBadgeLevel lvl) => lvl switch
        {
            StepBadgeLevel.Normal => "ok",
            StepBadgeLevel.Warning => "warn",
            StepBadgeLevel.Risk => "bad",
            _ => "neutral"
        };

        // --- Page 1: Concise 1-screen executive passport (for buyer/seller screenshots & instant triage) ---
        var sysLvl = coreGroups[CoreCardGroup.SystemSecurity].Level;
        var ramSsdLvl = (StepBadgeLevel)Math.Max((int)coreGroups[CoreCardGroup.CpuGpuRam].Level, (int)coreGroups[CoreCardGroup.StorageSsd].Level);
        var batLvl = coreGroups[CoreCardGroup.BatteryCooling].Level;
        var scrLvl = state.ScreenOutcome switch { CheckStepOutcome.Passed => StepBadgeLevel.Normal, CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };
        var kbLvl = state.KeyboardOutcome switch { CheckStepOutcome.Passed => (!string.IsNullOrWhiteSpace(state.KeyChatterWarning) || !string.IsNullOrWhiteSpace(state.MouseDoubleClickWarning) ? StepBadgeLevel.Warning : StepBadgeLevel.Normal), CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };
        var thOutcome = EvaluateThermalOutcome(state.ThermalResult);
        var thLvl = thOutcome switch { CheckStepOutcome.Passed => StepBadgeLevel.Normal, CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };

        static string FmtInt(int val) => val.ToString("N0", CultureInfo.InvariantCulture).Replace(",", "\u00A0");

        string sumSysText = critCount > 0
            ? L.T($"Ошибки драйверов: {critCount}", $"Driver errors: {critCount}", $"驱动错误：{critCount}")
            : FormatWindowsLocksSummary(s.WindowsLocks);
        string sumRamSsdText = string.Join(" · ", new[]
        {
            state.RamTestResult is { } rr ? (rr.Passed ? L.T($"ОЗУ {rr.BandwidthGbPerSec:0.0} ГБ/с", $"RAM {rr.BandwidthGbPerSec:0.0} GB/s", $"内存 {rr.BandwidthGbPerSec:0.0} GB/s") : L.T("Ошибки ОЗУ!", "RAM errors!", "内存错误！")) : s.RamSummary,
            state.SsdSpeedResult is { SkippedReadOnly: false } sr ? L.T($"SSD {sr.ReadSpeedMbPerSec:0} МБ/с", $"SSD {sr.ReadSpeedMbPerSec:0} MB/s", $"SSD {sr.ReadSpeedMbPerSec:0} MB/s") : (h.Disks.Count > 0 ? (h.Disks.Any(d => d.Warning) ? "SMART ⚠" : "SMART OK") : "")
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        string sumBatText = h.BatteryHealthPercent.HasValue
            ? L.T($"Здоровье {h.BatteryHealthPercent.Value}%", $"Health {h.BatteryHealthPercent.Value}%", $"健康度 {h.BatteryHealthPercent.Value}%")
              + (h.BatteryCycles.HasValue ? L.T($" · {h.BatteryCycles.Value} циклов", $" · {h.BatteryCycles.Value} cycles", $" · {h.BatteryCycles.Value} 次循环") : "")
            : L.T("Нет данных", "Unavailable", "未知");
        string sumScrText = FormatOutcomeLabel(state.ScreenOutcome)
            + (string.IsNullOrWhiteSpace(state.ScreenTestedDisplayInfo)
                ? (string.IsNullOrWhiteSpace(FormatDisplayOutputLocalized(s.DisplayOutput)) ? "" : $" · {FormatDisplayOutputLocalized(s.DisplayOutput)}")
                : $" · {state.ScreenTestedDisplayInfo}");
        string sumKbText = state.TestedKeysCount > 0 || state.IsTouchpadVerified
            ? L.T($"{FormatOutcomeLabel(state.KeyboardOutcome)} · {state.TestedKeysCount} кл.", $"{FormatOutcomeLabel(state.KeyboardOutcome)} · {state.TestedKeysCount} keys", $"{FormatOutcomeLabel(state.KeyboardOutcome)} · {state.TestedKeysCount} 键")
              + (state.IsTouchpadVerified ? L.T(" · Мышь OK", " · Mouse OK", " · 鼠标正常") : "")
            : FormatOutcomeLabel(state.KeyboardOutcome);
        var cleanPerf = ComputeCleanPerformanceSummary(state);
        var htmlCoolInfo = ResolveEffectiveCoolingSummary(state);
        int? htmlEffCool = htmlCoolInfo.PrimaryScore;
        string htmlCoolFmt = FormatCoolingSummaryForReport(htmlCoolInfo);
        // Partial single-chip test must not stamp the executive passport cooling tile as green "Normal" OR misleading "Not tested".
        string? coolTileBadgeOverride = htmlCoolInfo.IsPartialSingleChip && thLvl == StepBadgeLevel.Normal
            ? L.T(
                htmlCoolInfo.Scope == "gpu" ? "Частично (GPU)" : "Частично (CPU)",
                htmlCoolInfo.Scope == "gpu" ? "Partial (GPU)" : "Partial (CPU)",
                htmlCoolInfo.Scope == "gpu" ? "部分 (GPU)" : "部分 (CPU)")
            : null;
        var thTileLvl = coolTileBadgeOverride is not null ? StepBadgeLevel.NotTested : thLvl;
        string sumCoolText = state.ThermalResult is { } trSum
            ? string.Join(" · ", new[]
            {
                cleanPerf.OverallScore.HasValue ? L.T($"Балл {FmtInt(cleanPerf.OverallScore.Value)}", $"Score {FmtInt(cleanPerf.OverallScore.Value)}", $"总分 {FmtInt(cleanPerf.OverallScore.Value)}") : (trSum.ComboScore.HasValue ? L.T($"Балл {FmtInt(trSum.ComboScore.Value)}", $"Score {FmtInt(trSum.ComboScore.Value)}", $"分数 {FmtInt(trSum.ComboScore.Value)}") : ""),
                !string.IsNullOrWhiteSpace(htmlCoolFmt) ? L.T($"Охл. {htmlCoolFmt}", $"Cool {htmlCoolFmt}", $"散热 {htmlCoolFmt}") : "",
                trSum.PeakCpuTempC.HasValue ? $"CPU {trSum.PeakCpuTempC.Value}\u00A0°C" : "",
                trSum.PeakGpuTempC.HasValue ? $"GPU {trSum.PeakGpuTempC.Value}\u00A0°C" : ""
            }.Where(x => !string.IsNullOrWhiteSpace(x)))
            : FormatOutcomeLabel(state.MediaOutcome);

        var summaryTiles = new StringBuilder();
        void AddSummaryTile(string area, StepBadgeLevel lvl, string value, string? badgeTextOverride = null)
        {
            string cls = BadgeForLevel(lvl);
            string st = badgeTextOverride ?? FormatStepBadgeStatus(lvl);
            summaryTiles.AppendLine($"<div class=\"tile tile-{cls}\"><div class=\"tile-top\"><span class=\"tile-name\">{H(area)}</span><span class=\"badge {cls}\">{H(st)}</span></div><div class=\"tile-val\">{S(value)}</div></div>");
        }
        AddSummaryTile(L.T("Система и защита", "System & Security", "系统与安全"), sysLvl, sumSysText);
        AddSummaryTile(L.T("ОЗУ и накопитель", "RAM & Storage", "内存与硬盘"), ramSsdLvl, sumRamSsdText);
        AddSummaryTile(L.T("Батарея", "Battery", "电池"), batLvl, sumBatText);
        AddSummaryTile(L.T("Экран", "Display", "屏幕"), scrLvl, sumScrText);
        AddSummaryTile(L.T("Клавиатура и мышь", "Keyboard & Mouse", "键盘与鼠标"), kbLvl, sumKbText);
        AddSummaryTile(L.T("Охлаждение и баллы", "Cooling & Scores", "散热与评分"), thTileLvl, sumCoolText, coolTileBadgeOverride);

        var issues = new List<string>();
        if (s.WindowsLocks?.MdmEnrolled == true || s.WindowsLocks?.AutopilotRegistered == true)
            issues.Add(L.T("Система: обнаружена корпоративная привязка MDM / Autopilot.", "System: corporate MDM / Autopilot lock detected.", "系统：检测到企业 MDM / Autopilot 锁。"));
        if (critCount > 0)
            issues.Add(L.T($"Драйверы: {critCount} критических ошибок устройств.", $"Drivers: {critCount} critical device error(s).", $"驱动：{critCount} 项关键设备错误。"));
        if (h.Disks.Any(d => d.Warning))
            issues.Add(L.T("SSD: предупреждение S.M.A.R.T. по состоянию накопителя.", "SSD: S.M.A.R.T. drive health warning.", "SSD：S.M.A.R.T. 健康警告。"));
        if (state.RamTestResult is { Passed: false })
            issues.Add(L.T("ОЗУ: обнаружены ошибки памяти при тесте.", "RAM: memory errors detected during test.", "内存：测试发现错误。"));
        if (h.BatteryHealthPercent is < 65)
            issues.Add(L.T($"Батарея: заметный износ ({h.BatteryHealthPercent.Value}%).", $"Battery: notable wear ({h.BatteryHealthPercent.Value}%).", $"电池：明显损耗（{h.BatteryHealthPercent.Value}%）。"));
        if (state.ScreenOutcome is CheckStepOutcome.Warning or CheckStepOutcome.Failed)
            issues.Add(L.T($"Экран: {FormatOutcomeLabel(state.ScreenOutcome)}.", $"Display: {FormatOutcomeLabel(state.ScreenOutcome)}.", $"屏幕：{FormatOutcomeLabel(state.ScreenOutcome)}。"));
        if (!string.IsNullOrWhiteSpace(state.KeyChatterWarning))
            issues.Add(L.T($"Клавиатура: {state.KeyChatterWarning}.", $"Keyboard: {state.KeyChatterWarning}.", $"键盘：{state.KeyChatterWarning}。"));
        if (!string.IsNullOrWhiteSpace(state.MouseDoubleClickWarning))
            issues.Add(L.T($"Мышь/тачпад: {state.MouseDoubleClickWarning}.", $"Mouse/touchpad: {state.MouseDoubleClickWarning}.", $"鼠标/触控板：{state.MouseDoubleClickWarning}。"));
        if (state.ComboCoolingDiagnosis is { Kind: not (ComboCoolingDiagnosisKind.None or ComboCoolingDiagnosisKind.Healthy or ComboCoolingDiagnosisKind.CombinedPowerBudget) } ccd)
            issues.Add(ccd.GetSummary());
        else if (thOutcome is CheckStepOutcome.Warning or CheckStepOutcome.Failed && state.ThermalResult is { } trIss)
            issues.Add(L.T($"Охлаждение: {FormatCoolingVerdict(trIss)}.", $"Cooling: {FormatCoolingVerdict(trIss)}.", $"散热：{FormatCoolingVerdict(trIss)}。"));

        var uncheckedHtml = CollectUncheckedReportItems(state);
        var uncheckedNotes = new List<string>(2);
        if (uncheckedHtml.UncheckedSteps.Count > 0)
            uncheckedNotes.Add(L.T(
                $"Не проверено: {string.Join(", ", uncheckedHtml.UncheckedSteps)}.",
                $"Not tested: {string.Join(", ", uncheckedHtml.UncheckedSteps)}.",
                $"未检测项：{string.Join("、", uncheckedHtml.UncheckedSteps)}。"));
        if (uncheckedHtml.AdminLimitedItems.Count > 0)
            uncheckedNotes.Add(L.T(
                $"Без прав администратора недоступны: {string.Join(", ", uncheckedHtml.AdminLimitedItems)}.",
                $"Unavailable without administrator rights: {string.Join(", ", uncheckedHtml.AdminLimitedItems)}.",
                $"无管理员权限时无法读取：{string.Join("、", uncheckedHtml.AdminLimitedItems)}。"));

        string uncheckedHtmlBlock = uncheckedNotes.Count > 0
            ? $"<div class=\"callout\" style=\"background:#1e293b;border:1px solid #334155;color:#cbd5e1;margin-top:8px;\"><div class=\"callout-title\" style=\"color:#e2e8f0;\">{H(L.T("ℹ Полнота проверки", "ℹ Checkup Coverage", "ℹ 检测覆盖范围"))}</div><ul>"
              + string.Join("", uncheckedNotes.Select(n => $"<li>{S(n)}</li>"))
              + "</ul></div>"
            : "";

        string issuesBanner = (issues.Count > 0
            ? $"<div class=\"callout callout-warn\"><div class=\"callout-title\">{H(L.T("На что обратить внимание", "Key Findings to Review", "重点注意事项"))}</div><ul>"
              + string.Join("", issues.Select(it => $"<li>{S(it)}</li>"))
              + "</ul></div>"
            : $"<div class=\"callout callout-ok\"><div class=\"callout-title\">{H(L.T("✓ Критических проблем не обнаружено — подробные замеры на следующем листе", "✓ No critical issues found — detailed measurements are below", "✓ 未发现严重问题 — 详细数据见下一页"))}</div></div>")
            + uncheckedHtmlBlock;

        // --- Page 2+: Detailed table & telemetry chart ---
        var rows = new StringBuilder();
        void AddRow(string label, string val, string badgeClass = "neutral", bool multiline = false)
            => rows.AppendLine($"<tr><th>{H(label)}</th><td><span class=\"badge {badgeClass}\">{(multiline ? SMultiline(val) : S(val))}</span></td></tr>");
        void AddRawHtmlRow(string label, string encodedVal, string badgeClass = "neutral")
            => rows.AppendLine($"<tr><th>{H(label)}</th><td><span class=\"badge {badgeClass}\">{encodedVal}</span></td></tr>");

        AddRawHtmlRow(L.T("Модель", "Model", "型号"), SHw(FormatModelWithFamily(s.SystemModel, s.SystemFamily)));
        AddRawHtmlRow(L.T("Процессор", "CPU", "处理器"), SHw(s.CpuName));
        if (!string.IsNullOrWhiteSpace(s.GpuSummary))
            AddRawHtmlRow(L.T("Видеокарта", "GPU", "显卡"), SHw(s.GpuSummary));
        AddRow(L.T("ОЗУ (канал/слоты)", "RAM (channel/slots)", "内存（通道/插槽）"), s.RamSummary);
        string htmlDispOutLoc = FormatDisplayOutputLocalized(s.DisplayOutput);
        string htmlDispOut = !string.IsNullOrWhiteSpace(htmlDispOutLoc) ? $" • {htmlDispOutLoc}" : "";
        AddRow(L.T("Экран / ОС", "Display / OS", "屏幕 / 系统"), $"{s.DisplaySummary}{htmlDispOut} • {s.OsSummary}");
        if (!string.IsNullOrWhiteSpace(s.NetworkSummary))
        {
            string wifiQ = s.WifiLink is not null ? $" • {FormatWifiLinkQuality(s.WifiLink)}" : "";
            AddRow(L.T("Сеть (Wi-Fi / BT)", "Network (Wi-Fi / BT)", "网络 (Wi-Fi / BT)"), $"{s.NetworkSummary}{wifiQ}");
        }
        string stabBadge = s.Stability is { ReadSucceeded: true } st && (st.KernelPower41Count + st.BugCheck1001Count + st.WheaLoggerCount == 0) ? "ok" : (s.Stability is { ReadSucceeded: true } ? "warn" : "neutral");
        AddRow(L.T("Сбои (30 дн.)", "Crashes (30d)", "崩溃记录 (30天)"), FormatStabilitySummary(s.Stability), stabBadge);
        string lockBadge = s.WindowsLocks?.RiskLevel switch
        {
            LockRiskLevel.Clean => "ok",
            LockRiskLevel.Notice => "warn",
            LockRiskLevel.Risk => "bad",
            _ => "neutral"
        };
        AddRow(L.T("Блокировки (MDM/BitLocker)", "Locks (MDM/BitLocker)", "安全锁 (MDM/BitLocker)"), FormatWindowsLocksSummary(s.WindowsLocks), lockBadge);
        if (state.RamTestResult is { } ramRes)
            AddRow(L.T("Быстрый тест ОЗУ", "Quick RAM Test", "快速内存测试"),
                L.T($"{(ramRes.Passed ? "OK" : "ОШИБКИ")} • {ramRes.TestedMegabytes} МБ • {ramRes.BandwidthGbPerSec:0.0} ГБ/с",
                    $"{(ramRes.Passed ? "OK" : "ERR")} • {ramRes.TestedMegabytes} MB • {ramRes.BandwidthGbPerSec:0.0} GB/s",
                    $"{(ramRes.Passed ? "正常" : "异常")} • {ramRes.TestedMegabytes} MB • {ramRes.BandwidthGbPerSec:0.0} GB/s"),
                ramRes.Passed ? "ok" : "bad");
        if (state.SsdSpeedResult is { SkippedReadOnly: false } ssdHtml)
            AddRow(L.T("Чтение SSD", "SSD Read Speed", "SSD 读取速度"), FormatSsdSpeedResult(ssdHtml), ssdHtml.IsSlowWarning ? "warn" : "ok");
        AddRow(L.T("Батарея", "Battery", "电池"), BuildBatteryLine(s), h.BatteryHealthPercent is >= 80 ? "ok" : h.BatteryHealthPercent is >= 65 ? "warn" : "neutral");
        if (BuildPassiveSensorsLine(h) is { } htmlSensors)
            AddRow(L.T("Термодатчики и кулеры", "Thermals & Fans", "温度与风扇"), htmlSensors, h.CpuTempC is >= 80 || h.RamTempC is >= 70 ? "warn" : "ok");

        foreach (var d in h.Disks)
            AddRow(L.T("Накопитель", "Storage", "硬盘"), $"{d.Model} — {HardwareHealthCheckService.FormatDiskStatusLine(d)}", d.Warning ? "warn" : "ok");

        AddRow(L.T("Ошибки устройств", "Device Errors", "设备错误"),
            critCount == 0 ? L.T("Критических ошибок нет", "No critical errors", "无严重错误") : $"{critCount}",
            critCount == 0 ? "ok" : "bad");

        string testedDispHtml = string.IsNullOrWhiteSpace(state.ScreenTestedDisplayInfo) ? "" : $" ({state.ScreenTestedDisplayInfo})";
        AddRow(L.T("Экран", "Screen", "屏幕"),
            FormatOutcomeLabel(state.ScreenOutcome) + testedDispHtml + (string.IsNullOrWhiteSpace(state.ScreenNote) ? "" : $"\n{state.ScreenNote}"),
            BadgeFor(state.ScreenOutcome), multiline: true);
        AddRow(L.T("Клавиатура / Тачпад", "Keyboard / Touchpad", "键盘 / 触控板"),
            $"{FormatOutcomeLabel(state.KeyboardOutcome)} ({state.TestedKeysCount})"
            + (state.IsTouchpadVerified ? L.T(" • Тачпад/мышь OK", " • Touchpad/Mouse OK", " • 触控板/鼠标正常") : "")
            + (string.IsNullOrWhiteSpace(state.KeyChatterWarning) ? "" : $" • {state.KeyChatterWarning}")
            + (string.IsNullOrWhiteSpace(state.MouseDoubleClickWarning) ? "" : $" • {state.MouseDoubleClickWarning}"),
            BadgeFor(state.KeyboardOutcome));

        var mediaParts = new List<string> { FormatOutcomeLabel(state.MediaOutcome) };
        if (state.MicPeakPercent > 0) mediaParts.Add($"Mic {state.MicPeakPercent}%");
        if (state.MicLoopbackVerified) mediaParts.Add(L.T("запись OK", "loopback OK", "回放正常"));
        if (!string.IsNullOrWhiteSpace(state.MediaNote)) mediaParts.Add(state.MediaNote);
        AddRow(L.T("Динамики / Микрофон / Камера", "Audio / Mic / Camera", "音频 / 麦克风 / 摄像头"),
            string.Join(" • ", mediaParts),
            BadgeFor(state.MediaOutcome), multiline: true);

        string usbHtmlNote = state.UsbDetectionsCount > 0
            ? L.T($" • USB проверено: {state.UsbDetectionsCount}", $" • USB verified: {state.UsbDetectionsCount}", $" • USB 已验证：{state.UsbDetectionsCount}")
            : "";
        AddRow(L.T("Осмотр корпуса", "Physical Inspection", "外观与接口检查"),
            FormatPhysicalInspectionSummary(state.PhysicalInspection) + usbHtmlNote,
            state.PhysicalInspection.CheckedCount == PhysicalInspectionChecklist.TotalItems ? "ok" : "neutral");

        string svgBlock = "";
        if (state.ThermalResult is { } tr)
        {
            var tOutcome = EvaluateThermalOutcome(tr);
            string durTag = L.T($"({tr.DurationSeconds} с)", $"({tr.DurationSeconds}s)", $"({tr.DurationSeconds}秒)");
            AddRawHtmlRow(L.T("Тест охлаждения", "Cooling Test", "散热测试"), SHw($"{BuildThermalSummaryValue(tr)} {durTag}"), BadgeFor(tOutcome));
            string htmlRunPower = FormatPowerSourceForReport(tr.OnAcPower, tr.BatteryDropPct, tr.BatteryDropWh, tr.ChargerPowerNote ?? s.ChargerPowerNote);
            string htmlRunDisp = FormatDisplayOutputLocalized(tr.DisplayOutput ?? s.DisplayOutput);
            string htmlRunDispTail = string.IsNullOrWhiteSpace(htmlRunDisp) ? "" : $" • {L.T("Экран", "Display", "屏幕")}: {htmlRunDisp}";
            AddRow(L.T("Питание теста", "Test Power", "测试供电"), $"{htmlRunPower}{htmlRunDispTail}", tr.OnAcPower ? "ok" : (tr.BatteryDropWarning ? "warn" : "neutral"));
            if (!string.IsNullOrWhiteSpace(htmlCoolFmt) || tr.ComboScore.HasValue || cleanPerf.OverallScore.HasValue)
            {
                var scParts = new List<string>(4);
                int? mainScore = cleanPerf.OverallScore ?? tr.ComboScore;
                if (mainScore.HasValue) scParts.Add(L.T($"Производительность: {FmtInt(mainScore.Value)}", $"Performance: {FmtInt(mainScore.Value)}", $"性能：{FmtInt(mainScore.Value)}"));
                if (!string.IsNullOrWhiteSpace(htmlCoolFmt)) scParts.Add(L.T($"Охлаждение: {htmlCoolFmt}", $"Cooling: {htmlCoolFmt}", $"散热：{htmlCoolFmt}"));
                double? cpuEffHtml = ComputeEfficiencyPtsPerWatt(tr.CpuMultiScore, tr.SustainedCpuWatts ?? tr.PeakCpuWatts);
                double? gpuEffHtml = ComputeEfficiencyPtsPerWatt(tr.GpuScore, tr.AvgGpuWatts ?? tr.PeakGpuWatts);
                if (cpuEffHtml.HasValue) scParts.Add(L.T($"Эфф. CPU: {cpuEffHtml.Value:0} б/Вт", $"CPU eff.: {cpuEffHtml.Value:0} pts/W", $"CPU 能效：{cpuEffHtml.Value:0} 分/W"));
                if (gpuEffHtml.HasValue) scParts.Add(L.T($"Эфф. GPU: {gpuEffHtml.Value:0} б/Вт", $"GPU eff.: {gpuEffHtml.Value:0} pts/W", $"GPU 能效：{gpuEffHtml.Value:0} 分/W"));
                string scoreBadgeClass = htmlCoolInfo.IsPartialSingleChip || !htmlEffCool.HasValue
                    ? "neutral"
                    : (htmlEffCool is >= 80 ? "ok" : htmlEffCool is >= 60 ? "warn" : "bad");
                AddRow(L.T("Оценки", "Scores", "评分"), string.Join(" • ", scParts), scoreBadgeClass);
            }
            if (tr.Verdict != CoolingVerdict.Unknown || tr.GpuFallbackUnavailable)
                AddRow(L.T("Вердикт охлаждения", "Cooling Verdict", "散热评估"), FormatCoolingVerdict(tr), BadgeFor(tOutcome));
            if (FormatVramStatusTag(tr) is { } vramHtml)
                AddRow(L.T("Видеопамять (VRAM)", "Video Memory (VRAM)", "显存 (VRAM)"), vramHtml, tr.VramErrorCount > 0 ? "bad" : "ok");
            if (FormatBatteryStressDropSummary(tr) is { } batDropHtml)
                AddRow(L.T("Просадка АКБ", "Battery Load Drop", "电池负载掉电"), batDropHtml, tr.BatteryDropWarning ? "warn" : "neutral");
            var htmlAdvice = BuildThermalAdvice(tr, state.ThermalDelta, state.CrossThermalDiagnosis);
            if (htmlAdvice.Count > 0)
                AddRow(L.T("Рекомендации", "Recommendations", "建议"), FormatThermalAdviceBlock(htmlAdvice), "warn");
            svgBlock = BuildCoolingSvgChart(tr);
        }
        if (state.ComboCoolingDiagnosis is { Kind: not ComboCoolingDiagnosisKind.None } comboDiag)
        {
            string cbc = comboDiag.Kind is ComboCoolingDiagnosisKind.Healthy or ComboCoolingDiagnosisKind.CombinedPowerBudget ? "ok" : "warn";
            AddRow(L.T("Диагноз охлаждения", "Cooling Diagnosis", "散热诊断"), comboDiag.GetSummary(), cbc);
        }
        if (EvaluateBatteryRecalibration(s, state.ThermalResult).Suspected)
            AddRow(L.T("Калибровка АКБ", "Battery Calibration", "电池校准"), BatteryRecalibrationAssessment.Headline, "warn");

        if (state.ThermalSlotDeltas.Count > 1)
        {
            foreach (var slot in new[] { ThermalBaselineSlot.Cpu, ThermalBaselineSlot.Gpu, ThermalBaselineSlot.CpuAndGpu })
            {
                if (state.ThermalSlotDeltas.TryGetValue(slot, out var sDelta) && sDelta.Verdict != ThermalDeltaVerdict.NoBaseline)
                {
                    string bc = sDelta.Verdict switch
                    {
                        ThermalDeltaVerdict.Improved or ThermalDeltaVerdict.Normal => "ok",
                        ThermalDeltaVerdict.Notice => "warn",
                        ThermalDeltaVerdict.MaintenanceRecommended => "bad",
                        _ => "neutral"
                    };
                    AddRow(L.T($"Сравнение с эталоном ({FormatBaselineSlotLabel(slot)})", $"Baseline ({FormatBaselineSlotLabel(slot)})", $"基准对比 ({FormatBaselineSlotLabel(slot)})"), FormatThermalDeltaSummary(sDelta), bc);
                }
            }
        }
        else if (state.ThermalDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline } td)
        {
            string bc = td.Verdict switch
            {
                ThermalDeltaVerdict.Improved or ThermalDeltaVerdict.Normal => "ok",
                ThermalDeltaVerdict.Notice => "warn",
                ThermalDeltaVerdict.MaintenanceRecommended => "bad",
                _ => "neutral"
            };
            AddRow(L.T("Сравнение с эталоном", "Baseline Comparison", "温度基准对比"), FormatThermalDeltaSummary(td), bc);
        }

        if (state.CrossThermalDiagnosis is { Kind: not CrossThermalDiagnosisKind.None } crossDiag)
        {
            string cc = crossDiag.Kind switch
            {
                CrossThermalDiagnosisKind.Healthy => "ok",
                CrossThermalDiagnosisKind.SingleSlotDegraded => "warn",
                _ => "bad"
            };
            AddRow(L.T("Перекрёстный диагноз", "Cross-diagnosis", "交叉诊断"), FormatCrossThermalDiagnosis(crossDiag), cc);
        }

        string htmlAppVer = GetAppVersionThreePart();
        string title = H(L.T($"MagicTray v{htmlAppVer} — Паспорт проверки ноутбука", $"MagicTray v{htmlAppVer} — Laptop Checkup Passport", $"MagicTray v{htmlAppVer} — 笔记本验机报告"));
        string detailsHeading = H(L.T("Подробные результаты и телеметрия", "Detailed Results & Telemetry", "详细检测结果与遥测数据"));
        string page1Hint = H(L.T("Лист 1 — краткий паспорт · подробности ниже ↓", "Page 1 — summary passport · full details below ↓", "第 1 页 — 验机概览 · 下方为详细数据 ↓"));
        string footer = H(L.T(
            "Обезличенный отчёт MagicTray: не содержит серийных номеров, имён пользователей, путей профиля, сетевых и системных идентификаторов.",
            "Anonymized MagicTray report: contains no serial numbers, usernames, profile paths, or network/device identifiers.",
            "脱敏报告：不包含序列号、用户名、用户目录路径及网络与系统标识。"));
        string brandLineHtml = $"MagicTray v{H(htmlAppVer)} by beskrov · <a style=\"color:#38bdf8;text-decoration:none\" href=\"{GitHubRepoUrl}\" target=\"_blank\" rel=\"noopener noreferrer\">github.com/Beskrov/MagicTray</a> · <a style=\"color:#38bdf8;text-decoration:none\" href=\"{LeaderboardSiteUrl}\" target=\"_blank\" rel=\"noopener noreferrer\">{H(L.T("Онлайн-таблица ноутбуков", "Online Laptop Leaderboard", "在线笔记本榜单"))}</a>";

        string ovClass = BadgeFor(ov.OverallOutcome);
        string modelLine = SHw(FormatModelWithFamily(s.SystemModel, s.SystemFamily));
        string specLine = string.Join("  •  ", new[]
        {
            string.IsNullOrWhiteSpace(s.CpuName) ? null : SHw(s.CpuName),
            string.IsNullOrWhiteSpace(s.GpuSummary) ? null : SHw(s.GpuSummary),
            string.IsNullOrWhiteSpace(s.RamSummary) ? null : S(s.RamSummary),
            string.IsNullOrWhiteSpace(s.DisplaySummary) ? null : S(s.DisplaySummary),
            string.IsNullOrWhiteSpace(htmlDispOutLoc) ? null : S(htmlDispOutLoc)
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        string rawHtml = $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width,initial-scale=1" />
<title>{{title}}</title>
<style>
  body { font-family: "Segoe UI", system-ui, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 20px; }
  .card { max-width: 820px; margin: 0 auto 20px auto; background: #1e293b; border: 1px solid #334155; border-radius: 14px; padding: 20px 24px; }
  .sheet-summary { page-break-after: always; break-after: page; }
  .hdr { display: flex; justify-content: space-between; align-items: center; gap: 12px; flex-wrap: wrap; margin-bottom: 12px; }
  h1 { margin: 0; font-size: 20px; }
  h2 { margin: 0 0 12px 0; font-size: 16px; color: #cbd5e1; }
  .sub { color: #94a3b8; font-size: 12.5px; margin-top: 2px; }
  .verdict { padding: 8px 13px; border-radius: 8px; font-weight: 700; font-size: 13.5px; }
  .spec-box { background: #0f172a; border: 1px solid #334155; border-radius: 10px; padding: 10px 14px; margin-bottom: 14px; }
  .spec-model { font-weight: 700; font-size: 15px; color: #f8fafc; margin-bottom: 3px; }
  .spec-line { font-size: 12.5px; color: #94a3b8; line-height: 1.45; }
  .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); gap: 10px; margin-bottom: 14px; }
  .tile { background: #0f172a; border: 1px solid #334155; border-left: 4px solid #475569; border-radius: 9px; padding: 10px 12px; }
  .tile-ok { border-left-color: #22c55e; }
  .tile-warn { border-left-color: #eab308; }
  .tile-bad { border-left-color: #ef4444; }
  .tile-top { display: flex; justify-content: space-between; align-items: center; gap: 8px; margin-bottom: 5px; }
  .tile-name { font-weight: 600; font-size: 13px; color: #e2e8f0; }
  .tile-val { font-size: 12.5px; color: #cbd5e1; line-height: 1.35; }
  .callout { border-radius: 9px; padding: 10px 14px; font-size: 13px; }
  .callout-ok { background: #052e16; border: 1px solid #166534; color: #bbf7d0; }
  .callout-warn { background: #422006; border: 1px solid #854d0e; color: #fef08a; }
  .callout-title { font-weight: 600; }
  .callout ul { margin: 6px 0 0 18px; padding: 0; }
  .callout li { margin: 2px 0; }
  table { width: 100%; border-collapse: collapse; }
  th, td { text-align: left; padding: 8px 8px; border-bottom: 1px solid #334155; font-size: 13.5px; vertical-align: top; }
  th { width: 34%; color: #cbd5e1; font-weight: 600; }
  .badge { display: inline-block; padding: 2px 8px; border-radius: 6px; font-size: 12.5px; }
  .ok { background: #14532d; color: #bbf7d0; }
  .warn { background: #713f12; color: #fef08a; }
  .bad { background: #7f1d1d; color: #fecaca; }
  .neutral { background: #334155; color: #f1f5f9; }
  .foot { margin-top: 12px; font-size: 12px; color: #94a3b8; }
</style>
</head>
<body>
  <div class="card sheet-summary">
    <div class="hdr">
      <div>
        <h1>{{title}}</h1>
        <div class="sub">{{H(s.CapturedAtLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}}</div>
      </div>
      <div class="verdict {{ovClass}}">{{S(ov.Headline)}}</div>
    </div>
    <div class="spec-box">
      <div class="spec-model">{{modelLine}}</div>
      <div class="spec-line">{{specLine}}</div>
    </div>
    <div class="tiles">
{{summaryTiles}}    </div>
    {{issuesBanner}}
    <div class="foot">{{page1Hint}}</div>
    <div class="foot" style="margin-top:6px">{{brandLineHtml}}</div>
  </div>
  <div class="card sheet-details">
    <h2>{{detailsHeading}}</h2>
    <table>
{{rows}}    </table>
    {{svgBlock}}
    <div class="foot">{{footer}}</div>
    <div class="foot" style="margin-top:6px">{{brandLineHtml}}</div>
  </div>
</body>
</html>
""";
        return rawHtml;
    }

    internal static Bitmap RenderReportImage(
        LaptopCheckupState state,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        string text = BuildPlainTextReport(state, userNameOverride, machineNameOverride);
        string[] lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);
        var ov = EvaluateOverallVerdict(state);
        bool hasChart = state.ThermalResult?.Samples is { Count: >= 2 };

        const int width = 920;
        const int minLineH = 24;
        const int headerH = 66;
        const int pad = 28;
        int chartH = hasChart ? 186 : 0;

        using var titleFont = new Font("Segoe UI", 21f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var pillFont = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var bodyFont = new Font("Segoe UI", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var keyFont = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var smallFont = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);

        static (string? Key, string Value) SplitReportLine(string line)
        {
            int cAscii = line.IndexOf(':');
            int cZh = line.IndexOf('：');
            int sep = (cAscii > 0 && (cZh < 0 || cAscii < cZh)) ? cAscii : cZh;
            if (sep <= 0)
                return (null, line);
            if (sep < 38)
                return (line[..(sep + 1)], line[(sep + 1)..].TrimStart());
            int pOpen = line.IndexOfAny(['(', '（']);
            if (pOpen is > 2 and < 36 && pOpen < sep)
            {
                string keyPart = line[..pOpen].TrimEnd() + ":";
                string metaPart = line[pOpen..sep].Trim();
                string valPart = line[(sep + 1)..].TrimStart();
                return (keyPart, $"{metaPart} — {valPart}");
            }
            return (null, line);
        }

        static string PreventDegreeSplit(string text)
            => text.Replace("°C", "°\u2060C", StringComparison.Ordinal);

        static bool IsFooterLine(string line, int index, int totalCount)
            => index >= totalCount - 2 && (
                line.StartsWith("Примечание:", StringComparison.Ordinal) ||
                line.StartsWith("Note:", StringComparison.Ordinal) ||
                line.StartsWith("说明：", StringComparison.Ordinal) ||
                line.StartsWith("Сформировано ", StringComparison.Ordinal) ||
                line.StartsWith("Generated with ", StringComparison.Ordinal) ||
                line.StartsWith("由 MagicTray", StringComparison.Ordinal));

        int firstFooterIdx = lines.Length;
        for (int i = 2; i < lines.Length; i++)
        {
            if (IsFooterLine(lines[i], i, lines.Length))
            {
                firstFooterIdx = i;
                break;
            }
        }

        var lineHeights = new int[lines.Length];
        int totalBodyH = 0;
        using (var measureBmp = new Bitmap(1, 1))
        using (var mg = Graphics.FromImage(measureBmp))
        {
            for (int i = 2; i < lines.Length; i++)
            {
                string line = lines[i];
                if (i >= firstFooterIdx)
                {
                    float h = mg.MeasureString(line, smallFont, width - pad * 2).Height;
                    lineHeights[i] = Math.Max(18, (int)Math.Ceiling(h) + 4);
                }
                else
                {
                    var (k, v) = SplitReportLine(line);
                    float availW = k is not null ? width - pad * 2 - 276 : width - pad * 2;
                    string textToMeasure = PreventDegreeSplit(k is not null ? v : line);
                    float h = mg.MeasureString(textToMeasure, bodyFont, (int)Math.Max(120, availW)).Height;
                    lineHeights[i] = Math.Max(minLineH, (int)Math.Ceiling(h) + 4);
                }
                totalBodyH += lineHeights[i];
            }
        }

        int height = Math.Max(360, headerH + pad * 2 + totalBodyH + chartH + (hasChart ? 20 : 0) + 8);

        var bmp = new Bitmap(width, height);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Color.FromArgb(15, 23, 42));

        using var cardBrush = new SolidBrush(Color.FromArgb(30, 41, 59));
        using var borderPen = new Pen(Color.FromArgb(51, 65, 85), 1.5f);
        var cardRect = new Rectangle(16, 16, width - 32, height - 32);
        g.FillRectangle(cardBrush, cardRect);
        g.DrawRectangle(borderPen, cardRect);

        using var accentBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
        using var textBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
        using var keyBrush = new SolidBrush(Color.FromArgb(186, 200, 219));
        using var mutedBrush = new SolidBrush(Color.FromArgb(148, 163, 184));

        string header = lines.Length > 0 ? lines[0] : "MagicTray";
        g.DrawString(header, titleFont, accentBrush, pad, pad);

        Color pillBg = ov.OverallOutcome switch
        {
            CheckStepOutcome.Passed => Color.FromArgb(20, 83, 45),
            CheckStepOutcome.Warning => Color.FromArgb(113, 63, 18),
            CheckStepOutcome.Failed => Color.FromArgb(127, 29, 29),
            _ => Color.FromArgb(51, 65, 85)
        };
        Color pillFg = ov.OverallOutcome switch
        {
            CheckStepOutcome.Passed => Color.FromArgb(187, 247, 208),
            CheckStepOutcome.Warning => Color.FromArgb(254, 240, 138),
            CheckStepOutcome.Failed => Color.FromArgb(254, 202, 202),
            _ => Color.FromArgb(241, 245, 249)
        };
        string pillText = SanitizeReportText(ov.Headline, userNameOverride, machineNameOverride);
        var pillSize = g.MeasureString(pillText, pillFont);
        var pillRect = new RectangleF(width - pad - pillSize.Width - 22, pad + 2, pillSize.Width + 20, 28);
        using var pillBrush = new SolidBrush(pillBg);
        using var pillTextBrush = new SolidBrush(pillFg);
        g.FillRectangle(pillBrush, pillRect);
        g.DrawString(pillText, pillFont, pillTextBrush, pillRect.X + 10, pillRect.Y + 5);

        using var sepPen = new Pen(Color.FromArgb(51, 65, 85), 1f);
        g.DrawLine(sepPen, pad, pad + 44, width - pad, pad + 44);

        int y = pad + headerH - 6;
        bool chartDrawn = false;
        for (int i = 2; i < lines.Length; i++)
        {
            string line = lines[i];
            int rowH = lineHeights[i];
            if (i >= firstFooterIdx)
            {
                if (!chartDrawn && hasChart && state.ThermalResult is { Samples: { Count: >= 2 } chartSamples })
                {
                    DrawThermalMiniChart(g, new RectangleF(pad, y + 6, width - pad * 2, chartH - 12), chartSamples, smallFont);
                    y += chartH + 8;
                    chartDrawn = true;
                }
                g.DrawString(line, smallFont, mutedBrush, new RectangleF(pad, y + 2, width - pad * 2, rowH + 4));
                y += rowH;
                continue;
            }

            var (k, v) = SplitReportLine(line);
            if (k is not null)
            {
                g.DrawString(k, keyFont, keyBrush, new RectangleF(pad, y, 270, rowH + 2));
                g.DrawString(PreventDegreeSplit(v), bodyFont, textBrush, new RectangleF(pad + 276, y, width - pad * 2 - 276, rowH + 2));
            }
            else
            {
                g.DrawString(PreventDegreeSplit(line), bodyFont, textBrush, new RectangleF(pad, y, width - pad * 2, rowH + 2));
            }
            y += rowH;
        }
        if (!chartDrawn && hasChart && state.ThermalResult is { Samples: { Count: >= 2 } trailingSamples })
            DrawThermalMiniChart(g, new RectangleF(pad, y + 6, width - pad * 2, chartH - 12), trailingSamples, smallFont);

        return bmp;
    }

    private static void DrawThermalMiniChart(Graphics g, RectangleF rect, IReadOnlyList<ThermalSamplePoint> samples, Font font)
    {
        using var bg = new SolidBrush(Color.FromArgb(15, 23, 42));
        using var border = new Pen(Color.FromArgb(51, 65, 85), 1f);
        g.FillRectangle(bg, rect);
        g.DrawRectangle(border, rect.X, rect.Y, rect.Width, rect.Height);

        float padL = 40f, padR = 48f, padT = 18f, padB = 22f;
        var plot = new RectangleF(rect.X + padL, rect.Y + padT, Math.Max(40f, rect.Width - padL - padR), Math.Max(40f, rect.Height - padT - padB));
        double maxT = Math.Max(1.0, samples[^1].ElapsedSeconds);
        float MapX(double t) => plot.X + (float)(Math.Clamp(t / maxT, 0.0, 1.0) * plot.Width);
        float MapTempY(double c) => plot.Y + (float)((1.0 - Math.Clamp((c - 30.0) / 75.0, 0.0, 1.0)) * plot.Height);

        var firstCool = samples.FirstOrDefault(s => s.IsCoolDown);
        float splitX = firstCool is not null ? MapX(firstCool.ElapsedSeconds) : plot.Right;
        using var loadZone = new SolidBrush(Color.FromArgb(24, 239, 68, 68));
        using var coolZone = new SolidBrush(Color.FromArgb(24, 56, 189, 248));
        g.FillRectangle(loadZone, plot.X, plot.Y, Math.Max(0, splitX - plot.X), plot.Height);
        if (splitX < plot.Right)
            g.FillRectangle(coolZone, splitX, plot.Y, plot.Right - splitX, plot.Height);

        using var gridPen = new Pen(Color.FromArgb(51, 65, 85), 1f);
        using var dangerPen = new Pen(Color.FromArgb(239, 68, 68), 1f) { DashStyle = DashStyle.Dash };
        using var lblBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
        using var hotBrush = new SolidBrush(Color.FromArgb(252, 165, 165));
        foreach (int c in new[] { 40, 60, 80, 95 })
        {
            float y = MapTempY(c);
            g.DrawLine(c == 95 ? dangerPen : gridPen, plot.Left, y, plot.Right, y);
            g.DrawString($"{c}°", font, c == 95 ? hotBrush : lblBrush, rect.X + 4, y - 7);
        }

        bool useWatts = samples.Any(s => s.CpuWatts is > 0.5);
        double maxSec = useWatts
            ? Math.Max(40.0, samples.Where(s => s.CpuWatts.HasValue).Select(s => s.CpuWatts!.Value).DefaultIfEmpty(40.0).Max() * 1.15)
            : Math.Max(3000.0, samples.Select(s => (double)Math.Max(s.Fan1Rpm ?? 0, s.Fan2Rpm ?? 0)).DefaultIfEmpty(3000.0).Max() * 1.1);

        var secPts = samples
            .Select(pt => (Pt: pt, Val: useWatts ? pt.CpuWatts : (pt.Fan1Rpm ?? pt.Fan2Rpm)))
            .Where(x => x.Val.HasValue)
            .Select(x => new PointF(MapX(x.Pt.ElapsedSeconds), plot.Y + (float)((1.0 - Math.Clamp(x.Val!.Value / maxSec, 0.0, 1.0)) * plot.Height)))
            .ToArray();
        if (secPts.Length >= 2)
        {
            using var secPen = new Pen(Color.FromArgb(56, 189, 248), 2f);
            g.DrawLines(secPen, secPts);
        }

        var tempPts = samples
            .Where(pt => pt.CpuTempC.HasValue)
            .Select(pt => new PointF(MapX(pt.ElapsedSeconds), MapTempY(pt.CpuTempC!.Value)))
            .ToArray();
        if (tempPts.Length >= 2)
        {
            using var tempPen = new Pen(Color.FromArgb(249, 115, 22), 2.5f);
            g.DrawLines(tempPen, tempPts);
        }

        var gpuPts = samples
            .Where(pt => pt.GpuTempC.HasValue)
            .Select(pt => new PointF(MapX(pt.ElapsedSeconds), MapTempY(pt.GpuTempC!.Value)))
            .ToArray();
        if (gpuPts.Length >= 2)
        {
            using var gpuPen = new Pen(Color.FromArgb(192, 132, 252), 2.1f);
            g.DrawLines(gpuPen, gpuPts);
        }

        using var orangeBrush = new SolidBrush(Color.FromArgb(251, 146, 60));
        using var cyanBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
        using var purpleBrush = new SolidBrush(Color.FromArgb(192, 132, 252));
        string wUnit = L.T("Вт", "W", "W");
        g.DrawString("● CPU °C", font, orangeBrush, plot.Left + 6, rect.Y + 3);
        g.DrawString(useWatts ? $"● {wUnit}" : "● RPM", font, cyanBrush, plot.Left + 76, rect.Y + 3);
        if (gpuPts.Length >= 2)
            g.DrawString("● GPU °C", font, purpleBrush, plot.Left + 136, rect.Y + 3);
        g.DrawString(useWatts ? $"{maxSec:0} {wUnit}" : $"{maxSec:0}", font, cyanBrush, plot.Right + 3, plot.Top - 2);
        g.DrawString(L.T("0 с", "0s", "0秒"), font, lblBrush, plot.Left, plot.Bottom + 3);
        using var rightAlign = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(L.T($"{maxT:0} с", $"{maxT:0}s", $"{maxT:0}秒"), font, lblBrush, new RectangleF(plot.Right - 64, plot.Bottom + 3, 64, 16), rightAlign);
    }
}
