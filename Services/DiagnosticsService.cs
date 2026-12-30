using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace MagicTray;

internal enum SystemPowerKind
{
    None = 0,
    BatteryTotal = 1,
    ChipsEstimate = 2
}

internal sealed record TrayTelemetrySnapshot(
    string BiosModeShort,
    string BiosModeFull,
    string? ActiveProfileShort,
    string? ActiveProfileFull,
    int? CpuTempC,
    double? CpuWatts,
    bool HasDiscreteGpu,
    GpuController.DgpuPowerState DgpuState,
    int? DgpuTempC,
    double? DgpuWatts,
    string IgpuLabel,
    double? IgpuWatts,
    string BatteryProtectionText,
    double? BatteryWatts,
    int? BatteryTempC,
    double? SystemWatts,
    SystemPowerKind SystemPowerKind,
    int? Fan1Rpm,
    int? Fan2Rpm,
    int? Fan1TargetRpm,
    int? Fan2TargetRpm,
    int? DgpuClockMhz = null,
    int? DgpuLoadPercent = null,
    int? IgpuTempC = null,
    int? IgpuLoadPercent = null,
    double? IgpuUsedVramGb = null,
    int? CpuLoadPercent = null,
    string? ReminderRemainingText = null,
    string? KeepAwakeRemainingText = null,
    BatteryChargePresentationState BatteryChargeState = BatteryChargePresentationState.Unknown,
    int? RamTempC = null,
    int? FanPwmDutyPercent = null,
    IReadOnlyList<BluetoothBatteryDevice>? BluetoothDevices = null,
    double? DgpuVramUsedGb = null,
    double? DgpuVramTotalGb = null,
    int? DgpuMemLoadPercent = null);

internal static class DiagnosticsService
{
    // NotifyIcon.Text не может быть длиннее 127 символов.
    internal const int MaxTooltipLength = 127;

    private const int PowerCacheMilliseconds = 2000;
    private const int CpuWattsCacheMilliseconds = 1500;
    private const int DgpuSustainedActiveMs = 3000;
    private const int NvmlCacheMilliseconds = 4000;
    private const uint PdhFmtDouble = 0x00000200;

    /// <summary>Снимок мощности вместе со временем измерения: читается и пишется целиком.</summary>
    private sealed record PowerSample(double? Watts, long Ticks);
    private sealed record PackagePowerSample(double? CpuWatts, double? IgpuWatts, long Ticks);
    private sealed record DgpuLiveSample(
        int? TempC,
        double? Watts,
        int? ClockMhz,
        int? LoadPercent,
        long Ticks,
        double? VramUsedGb = null,
        double? VramTotalGb = null,
        int? MemLoadPercent = null);

    internal static readonly Lock NvmlGate = new();
    private static PowerSample? _power;
    private static PackagePowerSample? _packagePower;
    private static DgpuLiveSample? _dgpuLive;
    private static long _dgpuActiveSinceTick;
    private static long _nvmlPauseUntilTick;
    private static int _nvmlSuspended;
    private static int _nvmlRefreshInFlight;
    private static int _pdhRefreshInFlight;
    private static int _batPowerRefreshInFlight;
    private static long _thermalCacheInvalidatedUtcTicks;

    internal static void PauseNvmlForSuspend()
    {
        Interlocked.Exchange(ref _nvmlSuspended, 1);
        Volatile.Write(ref _dgpuLive, null);
        Interlocked.Exchange(ref _dgpuActiveSinceTick, 0);
    }

    internal static void PauseNvmlForResume(int pauseMs = 9500)
    {
        Interlocked.Exchange(ref _nvmlSuspended, 0);
        ExtendNvmlPause(pauseMs);
        Volatile.Write(ref _dgpuLive, null);
        Interlocked.Exchange(ref _dgpuActiveSinceTick, 0);
    }

    internal static void PauseNvmlForDisplayChange(int pauseMs = 3000)
    {
        ExtendNvmlPause(pauseMs);
        Volatile.Write(ref _dgpuLive, null);
    }

    private static void ExtendNvmlPause(int pauseMs)
    {
        if (pauseMs <= 0)
            return;
        long target = Environment.TickCount64 + pauseMs;
        while (true)
        {
            long cur = Volatile.Read(ref _nvmlPauseUntilTick);
            if (target <= cur)
                return;
            if (Interlocked.CompareExchange(ref _nvmlPauseUntilTick, target, cur) == cur)
                return;
        }
    }

    internal static bool IsNvmlPaused(long? nowTickOverride = null)
    {
        if (Volatile.Read(ref _nvmlSuspended) != 0)
            return true;
        long now = nowTickOverride ?? Environment.TickCount64;
        return now < Volatile.Read(ref _nvmlPauseUntilTick);
    }

    internal static void ResetNvmlPauseForTest()
    {
        Interlocked.Exchange(ref _nvmlSuspended, 0);
        Interlocked.Exchange(ref _nvmlPauseUntilTick, 0);
    }

    internal static void InvalidateThermalCachesOnResume(DateTime? nowUtcOverride = null)
    {
        PauseNvmlForResume();
        Volatile.Write(ref _power, null);
        Volatile.Write(ref _packagePower, null);
        lock (CpuFreqGate)
        {
            _cachedCpuFreqGhz = null;
            _cachedCpuFreqTick = 0;
        }
        long ticks = (nowUtcOverride ?? DateTime.UtcNow).Ticks;
        Interlocked.Exchange(ref _thermalCacheInvalidatedUtcTicks, ticks);
        IntegratedGpuMonitor.InvalidateCache();
    }

    internal static bool IsThermalSampleStaleAfterResume(DateTime sampledAtUtc)
    {
        long invalidatedTicks = Volatile.Read(ref _thermalCacheInvalidatedUtcTicks);
        return invalidatedTicks != 0 && sampledAtUtc.Ticks <= invalidatedTicks;
    }

    internal static void ClearThermalInvalidationForTest()
        => Interlocked.Exchange(ref _thermalCacheInvalidatedUtcTicks, 0);

    private static readonly Lock PdhGate = new();
    private static bool _pdhInitAttempted;
    private static IntPtr _pdhQuery;
    private static IntPtr _pdhPkgCounter;
    private static IntPtr _pdhPp1Counter;

    private static readonly Lock CpuFreqGate = new();
    private static bool _cpuFreqPdhInitAttempted;
    private static bool _cpuFreqPdhPrimed;
    private static IntPtr _cpuFreqPdhQuery;
    private static IntPtr _cpuFreqActualCounter;
    private static IntPtr _cpuFreqPerfCounter;
    private static IntPtr _cpuFreqBaseCounter;
    private static double? _cachedCpuFreqGhz;
    private static long _cachedCpuFreqTick;

    [ThreadStatic] private static StringBuilder? _buffer;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    private static readonly Lock CpuLoadGate = new();
    private static bool _hasCpuLoadBaseline;
    private static ulong _prevCpuIdle;
    private static ulong _prevCpuKernel;
    private static ulong _prevCpuUser;
    private static int? _cachedCpuLoadPercent;
    private static long _cachedCpuLoadTick;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME_NATIVE
    {
        public uint DwLowDateTime;
        public uint DwHighDateTime;
        public ulong ToUInt64() => ((ulong)DwHighDateTime << 32) | DwLowDateTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FILETIME_NATIVE lpIdleTime,
        out FILETIME_NATIVE lpKernelTime,
        out FILETIME_NATIVE lpUserTime);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhExpandWildCardPathW(
        string? szDataSource,
        string szWildCardPath,
        IntPtr mszExpandedPathList,
        ref uint pcchPathListLength,
        uint dwFlags);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, IntPtr lpdwType, out PDH_FMT_COUNTERVALUE_DOUBLE pValue);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetMemoryInfo")]
    private static extern int NvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerUsage")]
    private static extern int NvmlDeviceGetPowerUsage(IntPtr device, out uint milliWatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerManagementLimit")]
    private static extern int NvmlDeviceGetPowerManagementLimit(IntPtr device, out uint limitMilliWatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerManagementDefaultLimit")]
    private static extern int NvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint defaultLimitMilliWatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerManagementLimitConstraints")]
    private static extern int NvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minLimitMilliWatts, out uint maxLimitMilliWatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetClockInfo")]
    private static extern int NvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint clockMhz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    private static extern int NvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    internal static TrayTelemetrySnapshot CaptureHoverTelemetrySnapshot()
    {
        var state = HardwareSettings.ReadTooltipState();
        bool parsedHardwareState = HardwareSensorSnapshot.TryParse(state.SensorSnapshot, out var hardwareState);
        var hasHardwareState = parsedHardwareState && hardwareState.IsFresh;
        // Для карточки при наведении принимаем кэш до 120 сек, чтобы строки CPU/батареи/кулеров
        // отображались сразу при открытии, пока фоновый опрос обновляет датчики.
        bool hasHoverHardwareState = parsedHardwareState
            && (DateTime.UtcNow - hardwareState.SampledAt) < TimeSpan.FromSeconds(120);
        bool thermalStaleAfterResume = parsedHardwareState && IsThermalSampleStaleAfterResume(hardwareState.SampledAt);

        bool isFiveMode = HardwareCapabilities.Current.SupportsHonorWinModes;
        string biosModeFull = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Производ.", "Performance", "性能")
                    : HardwareCapabilities.Current.IsHuaweiDevice
                        ? L.T("Сбалансированный", "Balanced", "平衡")
                        : L.T("Умный", "Smart", "智能");
        string biosModeShort = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Произв.", "Perf", "性能")
                    : BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart);

        string? activeProfileShort = SystemProfileService.ActiveProfileShortName;
        string? activeProfileFull = SystemProfileService.ActiveProfileFullName;
        var protection = hasHoverHardwareState && hardwareState.ChargeStart.HasValue && hardwareState.ChargeEnd.HasValue
            ? $"{hardwareState.ChargeStart}–{hardwareState.ChargeEnd}%"
            : state.BatteryProtection switch
            {
                BatteryProtectionMode.Home => "40–70%",
                BatteryProtectionMode.Office => "70–90%",
                BatteryProtectionMode.Travel => "95–100%",
                BatteryProtectionMode.Disabled => L.T("выкл.", "off", "关"),
                _ => "?"
            };

        var (cpuWatts, igpuWatts) = ReadPassiveCpuAndIgpuWatts(allowBlocking: false);
        int? cpuLoadPercent = ReadCpuLoadPercent();
        double? batWatts = ReadBatteryPowerWatts(allowBlocking: false);
        bool hasDgpu = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        var dgpuState = hasDgpu ? GpuController.GetDgpuPowerState() : GpuController.DgpuPowerState.NotPresent;

        DgpuLiveSample? dgpuLive = null;
        if (hasDgpu && dgpuState == GpuController.DgpuPowerState.Active)
        {
            long now = Environment.TickCount64;
            long firstSeen = Interlocked.CompareExchange(ref _dgpuActiveSinceTick, now, 0);
            if (firstSeen == 0)
                firstSeen = now;

            // Запрашиваем NVML только если dGPU держится активной >= 3 секунд подряд (реальная 3D-нагрузка),
            // чтобы не удерживать в D0 краткие 100мс пробуждения от системных процессов.
            if (now - firstSeen >= DgpuSustainedActiveMs)
            {
                dgpuLive = Volatile.Read(ref _dgpuLive);
                if (dgpuLive is null || now - dgpuLive.Ticks >= NvmlCacheMilliseconds)
                    TriggerAsyncActiveDgpuSample();
            }
        }
        else
        {
            Interlocked.Exchange(ref _dgpuActiveSinceTick, 0);
            Volatile.Write(ref _dgpuLive, null);
        }

        double? systemWatts = null;
        var systemPowerKind = SystemPowerKind.None;
        if (batWatts is < -0.1)
        {
            systemWatts = Math.Abs(batWatts.Value);
            systemPowerKind = SystemPowerKind.BatteryTotal;
        }
        else if (cpuWatts.HasValue)
        {
            systemWatts = cpuWatts.Value + (dgpuLive?.Watts is > 0.1 ? dgpuLive.Watts.Value : 0.0);
            systemPowerKind = SystemPowerKind.ChipsEstimate;
        }

        string igpuLabel = HardwareCapabilities.Current.IgpuVendor switch
        {
            IntegratedGpuVendor.Intel => "Intel Arc/UHD",
            IntegratedGpuVendor.Amd => "AMD Radeon",
            _ => L.T("встроенная GPU", "Integrated GPU", "集成显卡")
        };

        // Читаем телеметрию iGPU (D3DKMT + PDH) строго только на машинах без дискретной NVIDIA GPU,
        // чтобы не затрагивать подсистему питания D3cold на ноутбуках с dGPU.
        IntegratedGpuMonitor.IntegratedGpuSample igpuSample = !hasDgpu
            ? IntegratedGpuMonitor.ReadLiveSample()
            : default;

        var powerStatus = SystemInformation.PowerStatus;
        bool onAc = powerStatus.PowerLineStatus == PowerLineStatus.Online;
        int? batteryPercent = powerStatus.BatteryLifePercent is >= 0f and <= 1f
            ? Math.Clamp((int)Math.Round(powerStatus.BatteryLifePercent * 100f), 0, 100)
            : null;
        bool isCharging = (powerStatus.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
        var chargeState = BatteryProtectionService.EvaluateChargePresentationState(
            onAc: onAc,
            isCharging: isCharging,
            isDischarging: !onAc,
            batteryPercent: batteryPercent,
            batteryWatts: batWatts,
            activeMode: state.BatteryProtection,
            ecChargeStart: hasHoverHardwareState ? hardwareState.ChargeStart : null,
            ecChargeEnd: hasHoverHardwareState ? hardwareState.ChargeEnd : null,
            chargeOnceActive: HardwareSettings.ChargeOnceReturnMode.HasValue,
            inCalibrationHold: HardwareSettings.ChargeOnceFullReachedUtc.HasValue);

        return new TrayTelemetrySnapshot(
            BiosModeShort: biosModeShort,
            BiosModeFull: biosModeFull,
            ActiveProfileShort: activeProfileShort,
            ActiveProfileFull: activeProfileFull,
            CpuTempC: hasHoverHardwareState && !thermalStaleAfterResume ? hardwareState.CpuTemperature : null,
            CpuWatts: cpuWatts,
            HasDiscreteGpu: hasDgpu,
            DgpuState: dgpuState,
            DgpuTempC: dgpuLive?.TempC,
            DgpuWatts: dgpuLive?.Watts,
            IgpuLabel: igpuLabel,
            IgpuWatts: igpuWatts ?? igpuSample.PowerWatts,
            BatteryProtectionText: protection,
            BatteryWatts: batWatts,
            BatteryTempC: hasHoverHardwareState && !thermalStaleAfterResume ? hardwareState.BatteryTemperature : null,
            SystemWatts: systemWatts,
            SystemPowerKind: systemPowerKind,
            Fan1Rpm: hasHoverHardwareState ? hardwareState.Fan1Rpm : null,
            Fan2Rpm: hasHoverHardwareState ? hardwareState.Fan2Rpm : null,
            Fan1TargetRpm: hasHoverHardwareState ? hardwareState.Fan1TargetRpm : null,
            Fan2TargetRpm: hasHoverHardwareState ? hardwareState.Fan2TargetRpm : null,
            DgpuClockMhz: dgpuLive?.ClockMhz,
            DgpuLoadPercent: dgpuLive?.LoadPercent,
            IgpuTempC: igpuSample.TempC,
            IgpuLoadPercent: igpuSample.LoadPercent,
            IgpuUsedVramGb: igpuSample.UsedVramGb,
            CpuLoadPercent: cpuLoadPercent,
            BatteryChargeState: chargeState,
            RamTempC: hasHoverHardwareState && !thermalStaleAfterResume ? hardwareState.RamTemperature : null,
            FanPwmDutyPercent: hasHoverHardwareState ? hardwareState.FanPwmDutyPercent : null,
            DgpuVramUsedGb: dgpuLive?.VramUsedGb,
            DgpuVramTotalGb: dgpuLive?.VramTotalGb,
            DgpuMemLoadPercent: dgpuLive?.MemLoadPercent);
    }

    internal static string BuildCompactToolTip()
        => BuildCompactToolTipFromSnapshot(CaptureHoverTelemetrySnapshot());

    internal static string BuildCompactToolTipFromSnapshot(TrayTelemetrySnapshot snap)
    {
        var text = _buffer ??= new StringBuilder(MaxTooltipLength + 32);
        text.Clear();

        // 1. Первая строка: режим и активный профиль
        text.Append("⚡ ").Append(snap.BiosModeFull);
        string prof = string.IsNullOrWhiteSpace(snap.ActiveProfileShort)
            ? L.T("Штат.", "Def.", "默认")
            : snap.ActiveProfileShort;
        text.Append(" · ").Append(prof);

        // 2. Вторая строка: CPU (только температура и мощность)
        AppendCpuLine(text, snap);

        // 3. Третья строка: dGPU или iGPU (без частот и %)
        AppendGpuLine(text, snap);

        // 4. Четвёртая строка: единый порядок — температура, мощность, лимит
        int batStart = text.Length;
        text.Append('\n').Append(L.T("Бат:", "Bat:", "电池："));
        if (snap.BatteryTempC.HasValue)
        {
            text.Append(' ');
            AppendTemperature(text, snap.BatteryTempC);
        }
        if (snap.BatteryWatts.HasValue)
        {
            text.Append(' ');
            AppendPower(text, snap.BatteryWatts.Value);
        }
        int beforeBatLimit = text.Length;
        text.Append(' ').Append(snap.BatteryProtectionText);
        if (text.Length > MaxTooltipLength)
            text.Length = beforeBatLimit;

        // 5. Пятая строка: вентиляторы
        if (snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue)
            AppendFans(text, snap);

        if (text.Length > MaxTooltipLength)
        {
            text.Length = batStart > MaxTooltipLength ? MaxTooltipLength : batStart;
        }
        return text.ToString();
    }

    private static void AppendCpuLine(StringBuilder text, TrayTelemetrySnapshot snap)
    {
        text.Append('\n').Append("CPU:");
        bool hasAny = false;
        if (snap.CpuTempC.HasValue)
        {
            text.Append(' ').Append(snap.CpuTempC.Value).Append("°C");
            hasAny = true;
        }
        if (snap.CpuLoadPercent.HasValue)
        {
            text.Append(' ').Append(snap.CpuLoadPercent.Value).Append('%');
            hasAny = true;
        }
        if (snap.CpuWatts.HasValue)
        {
            text.Append(' ').Append(snap.CpuWatts.Value.ToString("0.0")).Append(L.T("Вт", "W", "W"));
            hasAny = true;
        }
        if (!hasAny)
            text.Append(" —");
    }

    private static void AppendGpuLine(StringBuilder text, TrayTelemetrySnapshot snap)
    {
        text.Append('\n');
        if (!snap.HasDiscreteGpu)
        {
            text.Append("iGPU:");
            bool anyIgpu = false;
            if (snap.IgpuTempC.HasValue)
            {
                text.Append(' ').Append(snap.IgpuTempC.Value).Append("°C");
                anyIgpu = true;
            }
            if (snap.IgpuLoadPercent.HasValue)
            {
                text.Append(' ').Append(snap.IgpuLoadPercent.Value).Append('%');
                anyIgpu = true;
            }
            if (snap.IgpuWatts is >= 0.05)
            {
                text.Append(' ').Append(snap.IgpuWatts.Value.ToString("0.0")).Append(L.T("Вт", "W", "W"));
                anyIgpu = true;
            }
            if (!anyIgpu)
                text.Append(' ').Append(snap.IgpuLabel);
            return;
        }

        if (snap.DgpuState != GpuController.DgpuPowerState.Active)
        {
            string stateText = snap.DgpuState switch
            {
                GpuController.DgpuPowerState.Disabled => L.T("выкл", "off", "关"),
                GpuController.DgpuPowerState.NotPresent => L.T("нет", "none", "无"),
                GpuController.DgpuPowerState.Sleeping => L.T("спит", "sleep", "休眠"),
                _ => "?"
            };
            text.Append("dGPU: ").Append(stateText);
            return;
        }

        text.Append("dGPU:");
        if (!snap.DgpuTempC.HasValue && !snap.DgpuWatts.HasValue)
        {
            text.Append(' ').Append(L.T("вкл", "on", "开"));
            return;
        }
        if (snap.DgpuTempC.HasValue)
            text.Append(' ').Append(snap.DgpuTempC.Value).Append("°C");
        if (snap.DgpuWatts.HasValue)
            text.Append(' ').Append(snap.DgpuWatts.Value.ToString("0.0")).Append(L.T("Вт", "W", "W"));
    }

    private const int SystemProcessorPowerInfo = 11;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_POWER_INFORMATION
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        IntPtr outputBuffer,
        uint outputBufferLength);

    internal static void WarmCpuLoadBaseline()
    {
        _ = ReadCpuLoadPercent();
        PrimeCpuFrequencyPdh();
    }

    internal static int? ReadCpuLoadPercentLive() => ReadCpuLoadPercent();

    internal static double? ComputeEffectiveCpuFrequencyGhz(double? processorFrequencyMhz, double? percentProcessorPerformance)
    {
        if (processorFrequencyMhz is not (>= 200.0 and <= 10000.0)
            || percentProcessorPerformance is not (>= 5.0 and <= 800.0))
            return null;

        double ghz = (processorFrequencyMhz.Value * (percentProcessorPerformance.Value / 100.0)) / 1000.0;
        return ghz is >= 0.3 and <= 8.0 ? Math.Round(ghz, 3) : null;
    }

    internal static double? ResolveEffectiveGpuPowerLimitWatts(
        uint? currentLimitMw,
        uint? defaultLimitMw,
        uint? maxConstraintMw,
        double? liveWatts)
    {
        static double? ToValidWatts(uint? mw)
            => mw is >= 5_000 and <= 1_000_000 ? Math.Round(mw.Value / 1000.0, 1) : null;

        double? curW = ToValidWatts(currentLimitMw);
        double? defW = ToValidWatts(defaultLimitMw);
        double? maxW = ToValidWatts(maxConstraintMw);
        double? baseW = curW ?? defW;

        // On NVIDIA laptops with Dynamic Boost 2.0, NVML may report base cTGP (e.g. 55 W)
        // while live draw scales up toward the VBIOS max constraint (e.g. 115 W).
        if (maxW.HasValue && baseW.HasValue && liveWatts is > 0.1 && liveWatts.Value > baseW.Value * 1.05 && maxW.Value > baseW.Value)
            return maxW.Value;

        return baseW ?? maxW;
    }

    internal static double? SelectCpuBaseFrequencyGhz(
        double? pdhBaseFreqMhz,
        int? registryNominalMhz,
        uint? ntMaxMhz,
        bool isHybridCpu = false)
    {
        double? pdhGhz = pdhBaseFreqMhz is >= 500.0 and <= 10000.0 ? Math.Round(pdhBaseFreqMhz.Value / 1000.0, 2) : null;
        double? regGhz = registryNominalMhz is >= 500 and <= 10000 ? Math.Round(registryNominalMhz.Value / 1000.0, 2) : null;
        double? ntGhz = ntMaxMhz is >= 500 and <= 10000 ? Math.Round(ntMaxMhz.Value / 1000.0, 2) : null;

        // On hybrid CPUs (e.g. Intel 12th+/Core Ultra P+E+LPE, AMD Zen 5+5c), PDH Processor Frequency is the
        // weighted base clock across all core classes. On non-hybrid CPUs without HWP, PDH Processor Frequency
        // can dip to an idle P-state (e.g. 800 MHz), so prefer nominal registry ~MHz / MaxMhz instead.
        if (isHybridCpu)
        {
            if (pdhGhz.HasValue && regGhz.HasValue)
                return Math.Min(pdhGhz.Value, regGhz.Value);
            return pdhGhz ?? regGhz ?? ntGhz;
        }

        return regGhz ?? ntGhz ?? pdhGhz;
    }

    internal static double? ReadCpuBaseFrequencyGhz()
    {
        int? regMhz = null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is { } raw)
                regMhz = Convert.ToInt32(raw);
        }
        catch { }

        uint? ntMaxMhz = null;
        bool isHybridCpu = false;
        int count = Math.Clamp(Environment.ProcessorCount, 1, 256);
        int itemSize = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
        uint bufSize = (uint)(count * itemSize);
        IntPtr ptr = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (CallNtPowerInformation(SystemProcessorPowerInfo, IntPtr.Zero, 0, ptr, bufSize) == 0)
            {
                uint maxMhz = 0;
                uint minMaxMhz = uint.MaxValue;
                uint maxCurMhz = 0;
                uint minCurMhz = uint.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(IntPtr.Add(ptr, i * itemSize));
                    if (info.MaxMhz > 0)
                    {
                        if (info.MaxMhz > maxMhz) maxMhz = info.MaxMhz;
                        if (info.MaxMhz < minMaxMhz) minMaxMhz = info.MaxMhz;
                    }
                    if (info.CurrentMhz > 0)
                    {
                        if (info.CurrentMhz > maxCurMhz) maxCurMhz = info.CurrentMhz;
                        if (info.CurrentMhz < minCurMhz) minCurMhz = info.CurrentMhz;
                    }
                }
                if (maxMhz > 0)
                    ntMaxMhz = maxMhz;
                // Heterogeneous core classes expose distinct MaxMhz (or static P/E/LPE CurrentMhz tiers).
                isHybridCpu = (minMaxMhz < uint.MaxValue && maxMhz > minMaxMhz)
                    || (minCurMhz < uint.MaxValue && maxCurMhz > minCurMhz && maxCurMhz - minCurMhz >= 200);
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(ptr); }

        double? pdhBaseMhz = isHybridCpu ? TryReadCpuBaseFrequencyMhzViaPdh() : null;
        return SelectCpuBaseFrequencyGhz(pdhBaseMhz, regMhz, ntMaxMhz, isHybridCpu);
    }

    private static double? TryReadCpuBaseFrequencyMhzViaPdh()
    {
        lock (CpuFreqGate)
        {
            EnsureCpuFrequencyPdhInitLocked();
            if (_cpuFreqPdhQuery == IntPtr.Zero || _cpuFreqBaseCounter == IntPtr.Zero)
                return null;
            try
            {
                if (PdhCollectQueryData(_cpuFreqPdhQuery) == 0)
                {
                    _cpuFreqPdhPrimed = true;
                    if (PdhGetFormattedCounterValue(_cpuFreqBaseCounter, PdhFmtDouble, IntPtr.Zero, out var freqVal) == 0
                        && freqVal.CStatus == 0
                        && freqVal.DoubleValue is >= 500.0 and <= 10000.0)
                        return freqVal.DoubleValue;
                }
            }
            catch { }
            return null;
        }
    }

    private static void EnsureCpuFrequencyPdhInitLocked()
    {
        if (_cpuFreqPdhInitAttempted)
            return;
        _cpuFreqPdhInitAttempted = true;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) == 0 && q != IntPtr.Zero)
            {
                // Primary on Windows 11+: direct kernel PPM effective clock (handles Intel/AMD hybrid cores natively).
                IntPtr actual = IntPtr.Zero;
                _ = PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\Actual Frequency", IntPtr.Zero, out actual);

                // Fallback on Windows 10: Processor Frequency × % Processor Performance / 100.
                IntPtr perf = IntPtr.Zero;
                IntPtr freq = IntPtr.Zero;
                bool hasPair = PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out perf) == 0
                    && PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out freq) == 0;

                if (actual != IntPtr.Zero || hasPair)
                {
                    _cpuFreqPdhQuery = q;
                    _cpuFreqActualCounter = actual;
                    _cpuFreqPerfCounter = hasPair ? perf : IntPtr.Zero;
                    _cpuFreqBaseCounter = hasPair ? freq : IntPtr.Zero;
                }
                else
                {
                    _ = PdhCloseQuery(q);
                }
            }
        }
        catch { }
    }

    private static void PrimeCpuFrequencyPdh()
    {
        lock (CpuFreqGate)
        {
            EnsureCpuFrequencyPdhInitLocked();
            if (_cpuFreqPdhQuery != IntPtr.Zero && !_cpuFreqPdhPrimed)
            {
                try
                {
                    if (PdhCollectQueryData(_cpuFreqPdhQuery) == 0)
                        _cpuFreqPdhPrimed = true;
                }
                catch { }
            }
        }
    }

    private static double? TryReadCpuFrequencyViaPdh()
    {
        lock (CpuFreqGate)
        {
            long now = Environment.TickCount64;
            if (_cachedCpuFreqGhz.HasValue && now - _cachedCpuFreqTick < 400)
                return _cachedCpuFreqGhz;

            EnsureCpuFrequencyPdhInitLocked();
            if (_cpuFreqPdhQuery == IntPtr.Zero)
                return null;

            try
            {
                if (PdhCollectQueryData(_cpuFreqPdhQuery) != 0)
                    return _cachedCpuFreqGhz;

                if (!_cpuFreqPdhPrimed)
                {
                    _cpuFreqPdhPrimed = true;
                    return _cachedCpuFreqGhz;
                }

                // 1) Windows 11+ Actual Frequency (direct MHz across hybrid P+E+LPE / Zen5+5c cores).
                if (_cpuFreqActualCounter != IntPtr.Zero
                    && PdhGetFormattedCounterValue(_cpuFreqActualCounter, PdhFmtDouble, IntPtr.Zero, out var actualVal) == 0
                    && actualVal.CStatus == 0
                    && actualVal.DoubleValue is >= 300.0 and <= 8000.0)
                {
                    double ghz = Math.Round(actualVal.DoubleValue / 1000.0, 3);
                    _cachedCpuFreqGhz = ghz;
                    _cachedCpuFreqTick = now;
                    return ghz;
                }

                // 2) Windows 10 fallback: Processor Frequency × % Processor Performance / 100.
                if (_cpuFreqBaseCounter != IntPtr.Zero
                    && _cpuFreqPerfCounter != IntPtr.Zero
                    && PdhGetFormattedCounterValue(_cpuFreqBaseCounter, PdhFmtDouble, IntPtr.Zero, out var freqVal) == 0
                    && freqVal.CStatus == 0
                    && PdhGetFormattedCounterValue(_cpuFreqPerfCounter, PdhFmtDouble, IntPtr.Zero, out var perfVal) == 0
                    && perfVal.CStatus == 0)
                {
                    double? ghz = ComputeEffectiveCpuFrequencyGhz(freqVal.DoubleValue, perfVal.DoubleValue);
                    if (ghz.HasValue)
                    {
                        _cachedCpuFreqGhz = ghz;
                        _cachedCpuFreqTick = now;
                        return ghz;
                    }
                }
            }
            catch { }

            return _cachedCpuFreqGhz;
        }
    }

    internal static double? ReadCpuAverageFrequencyGhz()
    {
        // Primary: live APERF/MPERF effective clock via PDH (matches Windows Task Manager on hybrid Intel HWP & AMD CPUs).
        double? pdhGhz = TryReadCpuFrequencyViaPdh();
        if (pdhGhz.HasValue)
            return pdhGhz;

        int count = Math.Clamp(Environment.ProcessorCount, 1, 256);
        int itemSize = Marshal.SizeOf<PROCESSOR_POWER_INFORMATION>();
        uint bufSize = (uint)(count * itemSize);
        IntPtr ptr = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (CallNtPowerInformation(SystemProcessorPowerInfo, IntPtr.Zero, 0, ptr, bufSize) != 0)
                return null;

            long sumMhz = 0;
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PROCESSOR_POWER_INFORMATION>(IntPtr.Add(ptr, i * itemSize));
                sumMhz += info.CurrentMhz;
            }
            return sumMhz > 0 ? (sumMhz / (double)count) / 1000.0 : null;
        }
        catch { return null; }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static int? ReadCpuLoadPercent()
    {
        lock (CpuLoadGate)
        {
            long now = Environment.TickCount64;
            if (_hasCpuLoadBaseline && now - _cachedCpuLoadTick < 400)
                return _cachedCpuLoadPercent;

            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
                return _cachedCpuLoadPercent;

            ulong idle = idleFt.ToUInt64();
            ulong kernel = kernelFt.ToUInt64();
            ulong user = userFt.ToUInt64();

            if (!_hasCpuLoadBaseline)
            {
                _prevCpuIdle = idle;
                _prevCpuKernel = kernel;
                _prevCpuUser = user;
                _hasCpuLoadBaseline = true;
                _cachedCpuLoadTick = now;
                return null;
            }

            ulong totalDelta = (kernel - _prevCpuKernel) + (user - _prevCpuUser);
            ulong idleDelta = idle - _prevCpuIdle;
            _prevCpuIdle = idle;
            _prevCpuKernel = kernel;
            _prevCpuUser = user;
            _cachedCpuLoadTick = now;

            if (totalDelta > 0)
            {
                double busy = (totalDelta - Math.Min(totalDelta, idleDelta)) * 100.0 / totalDelta;
                _cachedCpuLoadPercent = Math.Clamp((int)Math.Round(busy), 0, 100);
            }
            return _cachedCpuLoadPercent;
        }
    }

    internal static (string PkgCounterPath, string? IgpuCounterPath) SelectEnergyMeterCounters(IReadOnlyList<string> expandedPaths)
    {
        string? pkg = null;
        string? igpu = null;
        if (expandedPaths.Count > 0)
        {
            pkg = expandedPaths.FirstOrDefault(p => p.Contains("_PKG", StringComparison.OrdinalIgnoreCase))
                ?? expandedPaths.FirstOrDefault(p =>
                    p.Contains("PACKAGE", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("APU", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("CORE", StringComparison.OrdinalIgnoreCase));

            static bool IsExcludedGpuRail(string p, string? pkgPath)
                => string.Equals(p, pkgPath, StringComparison.OrdinalIgnoreCase)
                   || p.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                   || p.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                   || p.Contains("DGPU", StringComparison.OrdinalIgnoreCase);

            igpu = expandedPaths.FirstOrDefault(p => !IsExcludedGpuRail(p, pkg) && p.Contains("_PP1", StringComparison.OrdinalIgnoreCase))
                ?? expandedPaths.FirstOrDefault(p => !IsExcludedGpuRail(p, pkg) && p.Contains("_GFX", StringComparison.OrdinalIgnoreCase))
                ?? expandedPaths.FirstOrDefault(p => !IsExcludedGpuRail(p, pkg) && p.Contains("_IGPU", StringComparison.OrdinalIgnoreCase))
                ?? expandedPaths.FirstOrDefault(p => !IsExcludedGpuRail(p, pkg) && p.Contains("_GPU", StringComparison.OrdinalIgnoreCase))
                ?? expandedPaths.FirstOrDefault(p => !IsExcludedGpuRail(p, pkg) && p.Contains("_GT", StringComparison.OrdinalIgnoreCase));
        }

        pkg ??= @"\Energy Meter(RAPL_Package0_PKG)\Power";
        igpu ??= @"\Energy Meter(RAPL_Package0_PP1)\Power";
        return (pkg, igpu);
    }

    private static IReadOnlyList<string> ExpandEnergyMeterWildcardPaths()
    {
        const uint pdhMoreData = 0x800007D2;
        uint len = 0;
        uint status = PdhExpandWildCardPathW(null, @"\Energy Meter(*)\Power", IntPtr.Zero, ref len, 0);
        if ((status != pdhMoreData && status != 0) || len <= 1 || len > 65536)
            return [];

        IntPtr buf = Marshal.AllocHGlobal((int)len * sizeof(char));
        try
        {
            if (PdhExpandWildCardPathW(null, @"\Energy Meter(*)\Power", buf, ref len, 0) != 0 || len <= 1)
                return [];

            string multi = Marshal.PtrToStringUni(buf, (int)len) ?? string.Empty;
            return multi.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch
        {
            return [];
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    internal static (double? CpuWatts, double? IgpuWatts) ReadPassiveCpuAndIgpuWatts()
        => ReadPassiveCpuAndIgpuWatts(allowBlocking: true);

    internal static (double? CpuWatts, double? IgpuWatts) ReadPassiveCpuAndIgpuWatts(bool allowBlocking)
    {
        var cached = Volatile.Read(ref _packagePower);
        long now = Environment.TickCount64;
        if (cached is not null && now - cached.Ticks < CpuWattsCacheMilliseconds)
            return (cached.CpuWatts, cached.IgpuWatts);

        if (!allowBlocking)
        {
            TriggerAsyncPackagePowerSample();
            return cached is not null ? (cached.CpuWatts, cached.IgpuWatts) : (null, null);
        }

        return CollectPackagePowerSampleBlocking(now);
    }

    private static void TriggerAsyncPackagePowerSample()
    {
        if (Interlocked.CompareExchange(ref _pdhRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try { _ = CollectPackagePowerSampleBlocking(Environment.TickCount64); }
            catch { }
            finally { Interlocked.Exchange(ref _pdhRefreshInFlight, 0); }
        });
    }

    private static (double? CpuWatts, double? IgpuWatts) CollectPackagePowerSampleBlocking(long now)
    {
        double? cpuW = null;
        double? igpuW = null;
        lock (PdhGate)
        {
            try
            {
                if (!_pdhInitAttempted)
                {
                    _pdhInitAttempted = true;
                    if (PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) == 0 && q != IntPtr.Zero)
                    {
                        _pdhQuery = q;
                        var (pkgPath, igpuPath) = SelectEnergyMeterCounters(ExpandEnergyMeterWildcardPaths());
                        if (PdhAddEnglishCounterW(q, pkgPath, IntPtr.Zero, out IntPtr pkg) == 0)
                            _pdhPkgCounter = pkg;
                        if (!string.IsNullOrEmpty(igpuPath)
                            && PdhAddEnglishCounterW(q, igpuPath, IntPtr.Zero, out IntPtr pp1) == 0)
                            _pdhPp1Counter = pp1;
                    }
                }

                if (_pdhQuery != IntPtr.Zero && (_pdhPkgCounter != IntPtr.Zero || _pdhPp1Counter != IntPtr.Zero))
                {
                    if (PdhCollectQueryData(_pdhQuery) == 0)
                    {
                        if (_pdhPkgCounter != IntPtr.Zero
                            && PdhGetFormattedCounterValue(_pdhPkgCounter, PdhFmtDouble, IntPtr.Zero, out var valPkg) == 0
                            && valPkg.CStatus == 0)
                        {
                            double w = valPkg.DoubleValue / 1000.0;
                            if (w is >= 0.05 and <= 250.0)
                                cpuW = w;
                        }
                        if (_pdhPp1Counter != IntPtr.Zero
                            && PdhGetFormattedCounterValue(_pdhPp1Counter, PdhFmtDouble, IntPtr.Zero, out var valPp1) == 0
                            && valPp1.CStatus == 0)
                        {
                            double w = valPp1.DoubleValue / 1000.0;
                            if (w is >= 0.05 and <= 150.0)
                                igpuW = w;
                        }
                    }
                }
            }
            catch { }
        }

        Volatile.Write(ref _packagePower, new PackagePowerSample(cpuW, igpuW, now));
        return (cpuW, igpuW);
    }

    private static void TriggerAsyncActiveDgpuSample()
    {
        if (IsNvmlPaused())
            return;
        if (Interlocked.CompareExchange(ref _nvmlRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                if (IsNvmlPaused())
                    return;

                lock (NvmlGate)
                {
                    if (IsNvmlPaused())
                        return;
                    if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                        return;

                    bool initialized = false;
                    try
                    {
                        if (NvmlInit() != 0)
                            return;
                        initialized = true;
                        if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                            return;

                        int? temp = NvmlDeviceGetTemperature(dev, 0, out uint t) == 0 ? (int)t : null;
                        double? watts = NvmlDeviceGetPowerUsage(dev, out uint mw) == 0 ? mw / 1000.0 : null;
                        int? clockMhz = NvmlDeviceGetClockInfo(dev, 0, out uint mhz) == 0 && mhz > 0 ? (int)mhz : null;
                        bool utilOk = NvmlDeviceGetUtilizationRates(dev, out var util) == 0;
                        int? loadPct = utilOk ? Math.Clamp((int)util.Gpu, 0, 100) : null;
                        int? memLoadPct = utilOk ? Math.Clamp((int)util.Memory, 0, 100) : null;
                        double? vramUsedGb = null;
                        double? vramTotalGb = null;
                        if (NvmlDeviceGetMemoryInfo(dev, out var memInfo) == 0 && memInfo.Total > 0)
                        {
                            vramUsedGb = Math.Round(memInfo.Used / (1024.0 * 1024.0 * 1024.0), 1);
                            vramTotalGb = Math.Round(memInfo.Total / (1024.0 * 1024.0 * 1024.0), 1);
                        }
                        Volatile.Write(ref _dgpuLive, new DgpuLiveSample(temp, watts, clockMhz, loadPct, Environment.TickCount64, vramUsedGb, vramTotalGb, memLoadPct));
                    }
                    finally
                    {
                        if (initialized)
                        {
                            try { NvmlShutdown(); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _nvmlRefreshInFlight, 0);
            }
        });
    }

    /// <summary>
    /// Reads live dGPU telemetry via NVML only while dGPU is already active (never wakes D3cold).
    /// </summary>
    internal static (int? TempC, double? Watts, int? LoadPercent) ReadActiveDgpuSampleForStress()
    {
        var (tempC, watts, loadPercent, _) = ReadActiveDgpuSampleWithTgpForStress();
        return (tempC, watts, loadPercent);
    }

    /// <summary>
    /// Reads live dGPU telemetry and VBIOS power limit (TGP) via NVML only while dGPU is already active (never wakes D3cold).
    /// </summary>
    internal static (int? TempC, double? Watts, int? LoadPercent, double? PowerLimitWatts) ReadActiveDgpuSampleWithTgpForStress()
    {
        var (tempC, watts, loadPercent, powerLimitWatts, _) = ReadActiveDgpuSampleFullForStress();
        return (tempC, watts, loadPercent, powerLimitWatts);
    }

    /// <summary>
    /// Reads live dGPU telemetry, VBIOS power limit (TGP), and core clock via NVML only while dGPU is already active (never wakes D3cold).
    /// </summary>
    internal static (int? TempC, double? Watts, int? LoadPercent, double? PowerLimitWatts, int? ClockMhz) ReadActiveDgpuSampleFullForStress()
    {
        if (IsNvmlPaused())
            return (null, null, null, null, null);

        lock (NvmlGate)
        {
            if (IsNvmlPaused())
                return (null, null, null, null, null);
            if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                return (null, null, null, null, null);

            bool initialized = false;
            try
            {
                if (NvmlInit() != 0)
                    return (null, null, null, null, null);
                initialized = true;
                if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                    return (null, null, null, null, null);

                int? temp = NvmlDeviceGetTemperature(dev, 0, out uint t) == 0 ? (int)t : null;
                double? watts = NvmlDeviceGetPowerUsage(dev, out uint mw) == 0 ? mw / 1000.0 : null;
                int? loadPct = NvmlDeviceGetUtilizationRates(dev, out var util) == 0 ? Math.Clamp((int)util.Gpu, 0, 100) : null;
                int? clockMhz = NvmlDeviceGetClockInfo(dev, 0, out uint mhz) == 0 && mhz > 0 ? (int)mhz : null;
                uint? curLimitMw = NvmlDeviceGetPowerManagementLimit(dev, out uint limitMw) == 0 ? limitMw : null;
                uint? defLimitMw = NvmlDeviceGetPowerManagementDefaultLimit(dev, out uint defMw) == 0 ? defMw : null;
                uint? maxConstraintMw = NvmlDeviceGetPowerManagementLimitConstraints(dev, out _, out uint maxMw) == 0 ? maxMw : null;
                double? powerLimitWatts = ResolveEffectiveGpuPowerLimitWatts(curLimitMw, defLimitMw, maxConstraintMw, watts);
                return (temp, watts, loadPct, powerLimitWatts, clockMhz);
            }
            catch
            {
                return (null, null, null, null, null);
            }
            finally
            {
                if (initialized)
                {
                    try { NvmlShutdown(); } catch { }
                }
            }
        }
    }

    private static void AppendTemperature(StringBuilder text, int? value)
    {
        if (value.HasValue)
            text.Append(value.Value).Append("°C");
        else
            text.Append('?');
    }

    private static void AppendFans(StringBuilder text, TrayTelemetrySnapshot snap)
    {
        var start = text.Length;
        text.Append('\n').Append(L.T("Вент: ", "Fans: ", "风扇："));
        AppendFan(text, snap.Fan1Rpm, null);
        text.Append('/');
        AppendFan(text, snap.Fan2Rpm, null);
        text.Append(L.T(" об/м", " RPM", " 转"));
        if (text.Length > MaxTooltipLength)
            text.Length = start;
    }

    private static void AppendFan(StringBuilder text, int? value, int? target)
    {
        if (value.HasValue)
            text.Append(value.Value);
        else
            text.Append('?');
        if (target.HasValue)
            text.Append('→').Append(target.Value);
    }

    private static void AppendPower(StringBuilder text, double watts)
    {
        if (Math.Abs(watts) < 0.05)
        {
            text.Append(L.T("0 Вт", "0 W", "0 瓦"));
            return;
        }

        if (watts > 0)
            text.Append('+');
        text.Append(watts.ToString("0.0")).Append(L.T(" Вт", " W", " 瓦"));
    }

    internal static double? ReadBatteryPowerWatts()
        => ReadBatteryPowerWatts(allowBlocking: true);

    internal static double? ReadBatteryPowerWatts(bool allowBlocking)
    {
        var cached = Volatile.Read(ref _power);
        if (cached is not null && Environment.TickCount64 - cached.Ticks < PowerCacheMilliseconds)
            return cached.Watts;

        if (!allowBlocking)
        {
            TriggerAsyncBatteryPowerSample();
            return cached?.Watts;
        }

        return CollectBatteryPowerWattsBlocking();
    }

    private static void TriggerAsyncBatteryPowerSample()
    {
        if (Interlocked.CompareExchange(ref _batPowerRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try { _ = CollectBatteryPowerWattsBlocking(); }
            catch { }
            finally { Interlocked.Exchange(ref _batPowerRefreshInFlight, 0); }
        });
    }

    internal static void WarmupHoverProbes()
    {
        try
        {
            _ = CollectPackagePowerSampleBlocking(Environment.TickCount64);
            _ = CollectBatteryPowerWattsBlocking();
        }
        catch { }
    }

    private static double? CollectBatteryPowerWattsBlocking()
    {
        double? result = ExtendedTools.BatteryHealthReader.ReadLiveStatus()?.Watts;
        if (!result.HasValue)
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var searcher = new ManagementObjectSearcher(
                    scope, new ObjectQuery("SELECT ChargeRate, DischargeRate FROM BatteryStatus"));
                using var items = searcher.Get();
                foreach (ManagementBaseObject item in items)
                {
                    using (item)
                    {
                        var charge = Convert.ToInt64(item["ChargeRate"] ?? 0L);
                        var discharge = Convert.ToInt64(item["DischargeRate"] ?? 0L);
                        result = (charge - discharge) / 1000.0;
                    }
                    break;
                }
            }
            catch (Exception exception)
            {
                AppLog.Error("Could not read battery power", exception);
            }
        }

        Volatile.Write(ref _power, new PowerSample(result, Environment.TickCount64));
        return result;
    }

    internal static int? ReadBatteryRemainingMwh()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(
                scope, new ObjectQuery("SELECT RemainingCapacity FROM BatteryStatus"));
            using var items = searcher.Get();
            foreach (ManagementBaseObject item in items)
            {
                using (item)
                {
                    long rem = Convert.ToInt64(item["RemainingCapacity"] ?? 0L);
                    if (rem is > 0 and <= 500_000)
                        return (int)rem;
                }
                break;
            }
        }
        catch { }
        return null;
    }
}
