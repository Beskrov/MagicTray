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
    int? CpuLoadPercent = null);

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
    private sealed record DgpuLiveSample(int? TempC, double? Watts, int? ClockMhz, int? LoadPercent, long Ticks);

    private static PowerSample? _power;
    private static PackagePowerSample? _packagePower;
    private static DgpuLiveSample? _dgpuLive;
    private static long _dgpuActiveSinceTick;
    private static int _nvmlRefreshInFlight;

    private static readonly Lock PdhGate = new();
    private static bool _pdhInitAttempted;
    private static IntPtr _pdhQuery;
    private static IntPtr _pdhPkgCounter;
    private static IntPtr _pdhPp1Counter;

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

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerUsage")]
    private static extern int NvmlDeviceGetPowerUsage(IntPtr device, out uint milliWatts);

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

        bool isFiveMode = HardwareCapabilities.Current.SupportsHonorWinModes;
        string biosModeFull = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Производ.", "Performance", "性能")
                    : L.T("Умный", "Smart", "智能");
        string biosModeShort = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Произв.", "Perf", "性能")
                    : L.T("Умный", "Smart", "智能");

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

        var (cpuWatts, igpuWatts) = ReadPassiveCpuAndIgpuWatts();
        int? cpuLoadPercent = ReadCpuLoadPercent();
        double? batWatts = ReadBatteryPowerWatts();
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

        return new TrayTelemetrySnapshot(
            BiosModeShort: biosModeShort,
            BiosModeFull: biosModeFull,
            ActiveProfileShort: activeProfileShort,
            ActiveProfileFull: activeProfileFull,
            CpuTempC: hasHoverHardwareState ? hardwareState.CpuTemperature : null,
            CpuWatts: cpuWatts,
            HasDiscreteGpu: hasDgpu,
            DgpuState: dgpuState,
            DgpuTempC: dgpuLive?.TempC,
            DgpuWatts: dgpuLive?.Watts,
            IgpuLabel: igpuLabel,
            IgpuWatts: igpuWatts,
            BatteryProtectionText: protection,
            BatteryWatts: batWatts,
            BatteryTempC: hasHoverHardwareState ? hardwareState.BatteryTemperature : null,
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
            CpuLoadPercent: cpuLoadPercent);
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

    internal static void WarmCpuLoadBaseline() => _ = ReadCpuLoadPercent();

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

    private static (double? CpuWatts, double? IgpuWatts) ReadPassiveCpuAndIgpuWatts()
    {
        var cached = Volatile.Read(ref _packagePower);
        long now = Environment.TickCount64;
        if (cached is not null && now - cached.Ticks < CpuWattsCacheMilliseconds)
            return (cached.CpuWatts, cached.IgpuWatts);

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
        if (Interlocked.CompareExchange(ref _nvmlRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            bool initialized = false;
            try
            {
                if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                    return;

                if (NvmlInit() != 0)
                    return;
                initialized = true;
                if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                    return;

                int? temp = NvmlDeviceGetTemperature(dev, 0, out uint t) == 0 ? (int)t : null;
                double? watts = NvmlDeviceGetPowerUsage(dev, out uint mw) == 0 ? mw / 1000.0 : null;
                int? clockMhz = NvmlDeviceGetClockInfo(dev, 0, out uint mhz) == 0 && mhz > 0 ? (int)mhz : null;
                int? loadPct = NvmlDeviceGetUtilizationRates(dev, out var util) == 0 ? Math.Clamp((int)util.Gpu, 0, 100) : null;
                Volatile.Write(ref _dgpuLive, new DgpuLiveSample(temp, watts, clockMhz, loadPct, Environment.TickCount64));
            }
            catch { }
            finally
            {
                if (initialized)
                {
                    try { NvmlShutdown(); } catch { }
                }
                Interlocked.Exchange(ref _nvmlRefreshInFlight, 0);
            }
        });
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

    private static double? ReadBatteryPowerWatts()
    {
        var cached = Volatile.Read(ref _power);
        if (cached is not null && Environment.TickCount64 - cached.Ticks < PowerCacheMilliseconds)
            return cached.Watts;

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
}
