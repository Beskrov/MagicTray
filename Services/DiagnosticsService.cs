using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace MagicTray;

internal sealed record TrayTelemetrySnapshot(
    string BiosModeShort,
    string BiosModeFull,
    string? ActiveProfileShort,
    int? CpuTempC,
    double? CpuFreqGhz,
    int? CpuLoadPercent,
    bool HasDiscreteGpu,
    GpuController.DgpuPowerState DgpuState,
    int? DgpuTempC,
    double? DgpuWatts,
    int? DgpuClockMhz,
    int? DgpuLoadPercent,
    string IgpuLabel,
    string BatteryProtectionText,
    double? BatteryWatts,
    int? BatteryTempC,
    int? Fan1Rpm,
    int? Fan2Rpm,
    int? Fan1TargetRpm,
    int? Fan2TargetRpm);

internal static class DiagnosticsService
{
    // NotifyIcon.Text не может быть длиннее 127 символов.
    internal const int MaxTooltipLength = 127;

    private const int PowerCacheMilliseconds = 2000;
    private const int TelemetryCacheMilliseconds = 1500;
    private const int NvmlCacheMilliseconds = 2500;

    /// <summary>Снимок мощности вместе со временем измерения: читается и пишется целиком.</summary>
    private sealed record PowerSample(double? Watts, long Ticks);
    private sealed record CpuSample(double? FreqGhz, int? LoadPercent, long Ticks);
    private sealed record DgpuLiveSample(int? TempC, double? Watts, int? ClockMhz, int? LoadPercent, long Ticks);

    private static PowerSample? _power;
    private static CpuSample? _cpuSample;
    private static DgpuLiveSample? _dgpuLive;
    private static int _nvmlRefreshInFlight;
    private static ulong _prevIdle;
    private static ulong _prevKernel;
    private static ulong _prevUser;
    private static readonly Lock CpuGate = new();

    [ThreadStatic] private static StringBuilder? _buffer;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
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
        [Out] ProcessorPowerInformation[] outputBuffer,
        uint outputBufferLength);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetTemperature")]
    private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetPowerUsage")]
    private static extern int NvmlDeviceGetPowerUsage(IntPtr device, out uint milliWatts);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetClockInfo")]
    private static extern int NvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint mhz);

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    private static extern int NvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    internal static TrayTelemetrySnapshot CaptureHoverTelemetrySnapshot()
    {
        var state = HardwareSettings.ReadTooltipState();
        var hasHardwareState = HardwareSensorSnapshot.TryParse(
            state.SensorSnapshot, out var hardwareState) && hardwareState.IsFresh;

        bool isFiveMode = HardwareCapabilities.Current.SupportsHonorWinModes;
        string biosModeFull = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Произв.", "Performance", "性能")
                    : L.T("Умный", "Smart", "智能");
        string biosModeShort = isFiveMode
            ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
            : state.HunterModeActive
                ? "HUNTER"
                : state.PerformanceModeActive
                    ? L.T("Турбо", "Perf", "性能")
                    : L.T("Умный", "Smart", "智能");

        string? activeProfileShort = SystemProfileService.ActiveProfileShortName;
        var protection = hasHardwareState && hardwareState.ChargeStart.HasValue && hardwareState.ChargeEnd.HasValue
            ? $"{hardwareState.ChargeStart}–{hardwareState.ChargeEnd}%"
            : state.BatteryProtection switch
            {
                BatteryProtectionMode.Home => "40–70%",
                BatteryProtectionMode.Office => "70–90%",
                BatteryProtectionMode.Travel => "95–100%",
                BatteryProtectionMode.Disabled => L.T("выкл.", "off", "关"),
                _ => "?"
            };

        var (cpuFreqGhz, cpuLoadPct) = ReadPassiveCpuMetrics();
        bool hasDgpu = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        var dgpuState = hasDgpu ? GpuController.GetDgpuPowerState() : GpuController.DgpuPowerState.NotPresent;

        DgpuLiveSample? dgpuLive = null;
        if (hasDgpu && dgpuState == GpuController.DgpuPowerState.Active)
        {
            dgpuLive = Volatile.Read(ref _dgpuLive);
            if (dgpuLive is null || Environment.TickCount64 - dgpuLive.Ticks >= NvmlCacheMilliseconds)
                TriggerAsyncActiveDgpuSample();
        }
        else
        {
            Volatile.Write(ref _dgpuLive, null);
        }

        string igpuLabel = HardwareCapabilities.Current.IgpuVendor switch
        {
            IntegratedGpuVendor.Intel => "Intel Arc/UHD",
            IntegratedGpuVendor.Amd => "AMD Radeon",
            _ => L.T("встроенная GPU", "Integrated GPU", "集成显卡")
        };

        return new TrayTelemetrySnapshot(
            BiosModeShort: biosModeShort,
            BiosModeFull: biosModeFull,
            ActiveProfileShort: activeProfileShort,
            CpuTempC: hasHardwareState ? hardwareState.CpuTemperature : null,
            CpuFreqGhz: cpuFreqGhz,
            CpuLoadPercent: cpuLoadPct,
            HasDiscreteGpu: hasDgpu,
            DgpuState: dgpuState,
            DgpuTempC: dgpuLive?.TempC,
            DgpuWatts: dgpuLive?.Watts,
            DgpuClockMhz: dgpuLive?.ClockMhz,
            DgpuLoadPercent: dgpuLive?.LoadPercent,
            IgpuLabel: igpuLabel,
            BatteryProtectionText: protection,
            BatteryWatts: ReadBatteryPowerWatts(),
            BatteryTempC: hasHardwareState ? hardwareState.BatteryTemperature : null,
            Fan1Rpm: hasHardwareState ? hardwareState.Fan1Rpm : null,
            Fan2Rpm: hasHardwareState ? hardwareState.Fan2Rpm : null,
            Fan1TargetRpm: hasHardwareState ? hardwareState.Fan1TargetRpm : null,
            Fan2TargetRpm: hasHardwareState ? hardwareState.Fan2TargetRpm : null);
    }

    internal static string BuildCompactToolTip()
        => BuildCompactToolTipFromSnapshot(CaptureHoverTelemetrySnapshot());

    internal static string BuildCompactToolTipFromSnapshot(TrayTelemetrySnapshot snap)
    {
        var text = _buffer ??= new StringBuilder(MaxTooltipLength + 32);
        text.Clear();

        // 1. Первая строка: режим ноутбука и сокращённый системный профиль (без слова "Режим:")
        text.Append(snap.BiosModeFull);
        if (!string.IsNullOrWhiteSpace(snap.ActiveProfileShort))
            text.Append(' ').Append(snap.ActiveProfileShort);

        // 2. Вторая строка: CPU (отдельная строка — °C, частота ГГц, загрузка %)
        AppendCpuLine(text, snap, includeLoad: true);

        // 3. Третья строка: dGPU (отдельная строка) или iGPU при отсутствии дискретной графики
        AppendGpuLine(text, snap, verbose: true);

        // 4. Четвёртая строка: лимит заряда и батарея (мощность + температура при наличии)
        int batStart = text.Length;
        text.Append('\n').Append(snap.BatteryProtectionText);
        if (snap.BatteryWatts.HasValue)
        {
            text.Append(" • ");
            AppendPower(text, snap.BatteryWatts.Value);
        }
        if (snap.BatteryTempC.HasValue)
        {
            int beforeBatTemp = text.Length;
            text.Append(' ');
            AppendTemperature(text, snap.BatteryTempC);
            if (text.Length > MaxTooltipLength)
                text.Length = beforeBatTemp;
        }

        // 5. Пятая строка: вентиляторы (если помещаются без обрезки чисел)
        if (snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue)
            AppendFans(text, snap);

        // Если подсказка переполнена, сначала аккуратно сокращаем второстепенные хвосты
        if (text.Length > MaxTooltipLength)
        {
            text.Clear();
            text.Append(snap.BiosModeShort);
            if (!string.IsNullOrWhiteSpace(snap.ActiveProfileShort))
                text.Append(' ').Append(snap.ActiveProfileShort);
            AppendCpuLine(text, snap, includeLoad: true);
            AppendGpuLine(text, snap, verbose: false);
            text.Append('\n').Append(snap.BatteryProtectionText);
            if (snap.BatteryWatts.HasValue)
            {
                text.Append(' ');
                AppendPower(text, snap.BatteryWatts.Value);
            }
            if (text.Length > MaxTooltipLength)
            {
                text.Length = batStart > MaxTooltipLength ? MaxTooltipLength : batStart;
            }
        }

        if (text.Length > MaxTooltipLength)
            text.Length = MaxTooltipLength;
        return text.ToString();
    }

    private static void AppendCpuLine(StringBuilder text, TrayTelemetrySnapshot snap, bool includeLoad)
    {
        text.Append('\n').Append("CPU:");
        bool hasAny = false;
        if (snap.CpuTempC.HasValue)
        {
            text.Append(' ').Append(snap.CpuTempC.Value).Append("°C");
            hasAny = true;
        }
        if (snap.CpuFreqGhz.HasValue)
        {
            text.Append(' ').Append(snap.CpuFreqGhz.Value.ToString("0.0")).Append("GHz");
            hasAny = true;
        }
        if (includeLoad && snap.CpuLoadPercent.HasValue)
        {
            text.Append(' ').Append(snap.CpuLoadPercent.Value).Append('%');
            hasAny = true;
        }
        if (!hasAny)
            text.Append(" —");
    }

    private static void AppendGpuLine(StringBuilder text, TrayTelemetrySnapshot snap, bool verbose)
    {
        text.Append('\n');
        if (!snap.HasDiscreteGpu)
        {
            text.Append("iGPU: ").Append(snap.IgpuLabel);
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
        bool hasMetrics = snap.DgpuTempC.HasValue || snap.DgpuWatts.HasValue || snap.DgpuClockMhz.HasValue;
        if (!hasMetrics)
        {
            text.Append(' ').Append(L.T("вкл", "on", "开"));
            return;
        }

        if (snap.DgpuTempC.HasValue)
            text.Append(' ').Append(snap.DgpuTempC.Value).Append("°C");
        if (snap.DgpuWatts.HasValue)
            text.Append(' ').Append(snap.DgpuWatts.Value.ToString("0")).Append(L.T("Вт", "W", "W"));
        if (verbose && snap.DgpuClockMhz.HasValue)
            text.Append(' ').Append(snap.DgpuClockMhz.Value).Append("MHz");
        if (snap.DgpuLoadPercent.HasValue)
            text.Append(' ').Append(snap.DgpuLoadPercent.Value).Append('%');
    }

    private static (double? FreqGhz, int? LoadPercent) ReadPassiveCpuMetrics()
    {
        var cached = Volatile.Read(ref _cpuSample);
        long now = Environment.TickCount64;
        if (cached is not null && now - cached.Ticks < TelemetryCacheMilliseconds)
            return (cached.FreqGhz, cached.LoadPercent);

        double? freqGhz = null;
        try
        {
            int count = Math.Clamp(Environment.ProcessorCount, 1, 64);
            var infos = new ProcessorPowerInformation[count];
            uint status = CallNtPowerInformation(
                11,
                IntPtr.Zero,
                0,
                infos,
                (uint)(Marshal.SizeOf<ProcessorPowerInformation>() * count));
            if (status == 0)
            {
                uint maxCurrent = 0;
                for (int i = 0; i < count; i++)
                {
                    if (infos[i].CurrentMhz > maxCurrent)
                        maxCurrent = infos[i].CurrentMhz;
                }
                if (maxCurrent > 0)
                    freqGhz = maxCurrent / 1000.0;
            }
        }
        catch { }

        int? loadPercent = null;
        try
        {
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                lock (CpuGate)
                {
                    if (_prevKernel != 0 || _prevUser != 0)
                    {
                        ulong dIdle = idle - _prevIdle;
                        ulong dKernel = kernel - _prevKernel;
                        ulong dUser = user - _prevUser;
                        ulong total = dKernel + dUser;
                        if (total > 0 && dIdle <= total)
                        {
                            double busy = (double)(total - dIdle) / total * 100.0;
                            loadPercent = (int)Math.Clamp(Math.Round(busy), 0, 100);
                        }
                    }
                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                }
            }
        }
        catch { }

        Volatile.Write(ref _cpuSample, new CpuSample(freqGhz, loadPercent, now));
        return (freqGhz, loadPercent);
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
                // Дополнительная проверка перед самым обращением к NVML: никогда не будить спящую dGPU.
                if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                    return;

                if (NvmlInit() != 0)
                    return;
                initialized = true;
                if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                    return;

                int? temp = NvmlDeviceGetTemperature(dev, 0, out uint t) == 0 ? (int)t : null;
                double? watts = NvmlDeviceGetPowerUsage(dev, out uint mw) == 0 ? mw / 1000.0 : null;
                int? clock = NvmlDeviceGetClockInfo(dev, 0, out uint mhz) == 0 ? (int)mhz : null;
                int? load = NvmlDeviceGetUtilizationRates(dev, out var util) == 0 ? (int)Math.Clamp(util.Gpu, 0u, 100u) : null;
                Volatile.Write(ref _dgpuLive, new DgpuLiveSample(temp, watts, clock, load, Environment.TickCount64));
            }
            catch
            {
                // nvml.dll может отсутствовать или быть заблокирована; тихо оставляем только базовый статус
            }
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

    /// <summary>
    /// Обороты вентиляторов вместе с целевыми, к которым их ведёт прошивка.
    /// Если строка с целью не влезает в подсказку, остаются одни фактические:
    /// обрезка посреди числа показала бы неверные обороты.
    /// </summary>
    private static void AppendFans(StringBuilder text, TrayTelemetrySnapshot snap)
    {
        var start = text.Length;
        text.Append('\n').Append(L.T("Вент.: ", "Fans: ", "风扇："));
        var valuesStart = text.Length;
        var target1 = snap.Fan1TargetRpm is > 0 ? snap.Fan1TargetRpm : null;
        var target2 = snap.Fan2TargetRpm is > 0 ? snap.Fan2TargetRpm : null;
        if (target1.HasValue || target2.HasValue)
        {
            AppendFan(text, snap.Fan1Rpm, target1);
            text.Append(" / ");
            AppendFan(text, snap.Fan2Rpm, target2);
            if (text.Length <= MaxTooltipLength)
                return;
            text.Length = valuesStart;
        }

        AppendFan(text, snap.Fan1Rpm, null);
        text.Append('/');
        AppendFan(text, snap.Fan2Rpm, null);
        text.Append(L.T(" об/мин", " RPM", " 转/分"));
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
