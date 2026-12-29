using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Пассивный мониторинг встроенной графики (AMD Radeon / Intel Arc/UHD) через штатные системные API Windows:
/// 1) D3DKMT (gdi32.dll) — температура кристалла iGPU без прав администратора;
/// 2) PDH (\GPU Engine и \GPU Adapter Memory) — процент 3D/Media загрузки и занятая память (ГБ).
/// Никогда не перечисляет и не открывает адаптеры NVIDIA, чтобы не будить спящую dGPU (D3cold).
/// </summary>
internal static class IntegratedGpuMonitor
{
    internal readonly record struct IntegratedGpuSample(
        int? TempC,
        int? LoadPercent,
        double? UsedVramGb,
        int? ClockMhz = null,
        double? PowerWatts = null);

    private const uint KmtQueryAdapterRegistryInfo = 8;
    private const uint KmtQueryAdapterType = 15;
    private const uint KmtQueryAdapterPerfData = 62;
    private const uint KmtQueryNodePerfData = 63;
    private const uint AdapterTypeSoftwareFlag = 4;

    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private static readonly Lock Gate = new();
    private static bool _luidResolved;
    private static Luid _adapterLuid;
    private static bool _hasAdapterLuid;
    private static bool _adapterIsAmd;
    private static bool _adapterIsIntel;

    private static bool _pdhInitAttempted;
    private static IntPtr _pdhQuery;
    private static IntPtr _pdhEngineCounter;
    private static IntPtr _pdhDedMemCounter;
    private static IntPtr _pdhSharedMemCounter;

    // Optional user-mode AMD ADL2 (atiadlxx.dll) telemetry — never loads on Intel/NVIDIA, zero Ring0.
    private static bool _adlInitAttempted;
    private static IntPtr _adlLib;
    private static IntPtr _adlContext;
    private static int _adlAdapterIndex = -1;
    private static AdlMainMallocCallback? _adlMallocDelegate;
    private static Adl2MainControlDestroy? _adlDestroy;
    private static Adl2NewQueryPmLogDataGet? _adlPmLogGet;
    private static Adl2OverdriveNTemperatureGet? _adlOdNTempGet;
    private static Adl2Overdrive5TemperatureGet? _adlOd5TempGet;

    // Optional user-mode Intel IGCL (ControlLib.dll) telemetry — never loads on AMD/NVIDIA, zero Ring0.
    private const int IgclInitArgsSize = 36;
    private const int IgclPowerTelemetrySize = 608;
    private static bool _igclInitAttempted;
    private static IntPtr _igclLib;
    private static IntPtr _igclApi;
    private static IntPtr _igclDevice;
    private static CtlCloseDelegate? _igclClose;
    private static CtlPowerTelemetryGetDelegate? _igclTelemetryGet;
    private static double? _igclLastTimestampSec;
    private static double? _igclLastEnergyJ;
    private static double? _igclLastActivitySec;

    private static IntegratedGpuSample _cachedSample;
    private static long _cachedTick;

    internal static IntegratedGpuSample ReadLiveSample(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (!bypassCache && now - _cachedTick < 900 && _cachedTick != 0)
                return _cachedSample;

            IntegratedGpuSample sample = default;
            try
            {
                if (TryResolveIntegratedAdapterLuid(out var luid))
                {
                    int? tempC = ReadD3dKmtTemperatureC(luid);
                    int? clockMhz = ReadD3dKmtNodeClockMhz(luid);
                    double? powerW = null;
                    int? vendorLoadPct = null;

                    if (_adapterIsAmd)
                    {
                        var amd = ReadAmdAdlSampleLocked();
                        tempC ??= amd.TempC;
                        clockMhz ??= amd.ClockMhz;
                        powerW = amd.PowerWatts;
                        vendorLoadPct = amd.LoadPercent;
                    }
                    else if (_adapterIsIntel)
                    {
                        var intel = ReadIntelIgclSampleLocked();
                        tempC ??= intel.TempC;
                        clockMhz ??= intel.ClockMhz;
                        powerW = intel.PowerWatts;
                        vendorLoadPct = intel.LoadPercent;
                    }

                    var (pdhLoadPct, usedVramGb) = ReadPdhMetrics(luid);
                    sample = new IntegratedGpuSample(
                        tempC,
                        pdhLoadPct ?? vendorLoadPct,
                        usedVramGb,
                        clockMhz,
                        powerW);
                }
            }
            catch
            {
            }

            _cachedSample = sample;
            _cachedTick = Environment.TickCount64;
            return sample;
        }
    }

    internal static void InvalidateCache()
    {
        lock (Gate)
        {
            _cachedSample = default;
            _cachedTick = 0;
        }
    }

    internal static void DisposeQuery()
    {
        lock (Gate)
        {
            if (_pdhQuery != IntPtr.Zero)
            {
                try { _ = PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
            }
            _pdhEngineCounter = IntPtr.Zero;
            _pdhDedMemCounter = IntPtr.Zero;
            _pdhSharedMemCounter = IntPtr.Zero;
            _pdhInitAttempted = false;
            DisposeAmdAdlLocked();
            DisposeIntelIgclLocked();
        }
    }

    internal static (int? TempC, int? ClockMhz, double? PowerWatts, int? LoadPercent) ParseIntelIgclTelemetry(
        double? timestampSec,
        double? prevTimestampSec,
        double? energyJ,
        double? prevEnergyJ,
        double? clockMhzRaw,
        double? tempCRaw,
        double? activitySec,
        double? prevActivitySec)
    {
        int? clockMhz = clockMhzRaw is >= 50.0 and <= 5000.0 && !double.IsNaN(clockMhzRaw.Value)
            ? (int)Math.Round(clockMhzRaw.Value)
            : null;
        int? tempC = tempCRaw is >= 10.0 and <= 125.0 && !double.IsNaN(tempCRaw.Value)
            ? (int)Math.Round(tempCRaw.Value)
            : null;

        double? powerW = null;
        int? loadPct = null;
        if (timestampSec.HasValue && prevTimestampSec.HasValue)
        {
            double dt = timestampSec.Value - prevTimestampSec.Value;
            if (dt is >= 0.15 and <= 30.0)
            {
                if (energyJ.HasValue && prevEnergyJ.HasValue)
                {
                    double dE = energyJ.Value - prevEnergyJ.Value;
                    if (dE >= 0.0)
                    {
                        double w = dE / dt;
                        if (w is >= 0.1 and <= 250.0)
                            powerW = Math.Round(w, 1);
                    }
                }
                if (activitySec.HasValue && prevActivitySec.HasValue)
                {
                    double dAct = activitySec.Value - prevActivitySec.Value;
                    if (dAct >= 0.0)
                        loadPct = Math.Clamp((int)Math.Round((dAct / dt) * 100.0), 0, 100);
                }
            }
        }

        return (tempC, clockMhz, powerW, loadPct);
    }

    internal static int? ParseD3dKmtNodeClockMhz(ulong rawFrequencyHz)
    {
        if (rawFrequencyHz == 0)
            return null;
        double mhz = rawFrequencyHz >= 50_000_000UL
            ? rawFrequencyHz / 1_000_000.0
            : (rawFrequencyHz >= 50_000UL ? rawFrequencyHz / 1_000.0 : rawFrequencyHz);
        int rounded = (int)Math.Round(mhz);
        return rounded is >= 50 and <= 5000 ? rounded : null;
    }

    internal static (int? TempC, int? ClockMhz, double? PowerWatts, int? LoadPercent) ParseAmdPmLogSensors(
        ReadOnlySpan<(int Supported, int Value)> sensors)
    {
        static int? ReadSensor(ReadOnlySpan<(int Supported, int Value)> s, int idx)
            => idx >= 0 && idx < s.Length && s[idx].Supported != 0 ? s[idx].Value : null;

        // Official AMD ADL_PMLOG_SENSORS indices (adl_defines.h):
        // 1=CLK_GFXCLK (MHz), 8=TEMPERATURE_EDGE (C), 19=INFO_ACTIVITY_GFX (%),
        // 23=ASIC_POWER (W), 27=TEMPERATURE_HOTSPOT (C), 29=TEMPERATURE_SOC (C), 30=GFX_POWER (W).
        int? edgeC = ReadSensor(sensors, 8);
        int? hotspotC = ReadSensor(sensors, 27);
        int? socC = ReadSensor(sensors, 29);
        int? tempC = edgeC is >= 10 and <= 125 ? edgeC
            : (hotspotC is >= 10 and <= 125 ? hotspotC
            : (socC is >= 10 and <= 125 ? socC : null));

        int? rawClk = ReadSensor(sensors, 1);
        int? clockMhz = rawClk is >= 50 and <= 5000 ? rawClk : null;

        int? gfxW = ReadSensor(sensors, 30);
        int? asicW = ReadSensor(sensors, 23);
        double? powerW = gfxW is >= 1 and <= 250 ? gfxW.Value
            : (asicW is >= 1 and <= 250 ? asicW.Value : null);

        int? rawLoad = ReadSensor(sensors, 19);
        int? loadPct = rawLoad is >= 0 and <= 100 ? rawLoad : null;

        return (tempC, clockMhz, powerW, loadPct);
    }

    internal static int? ParseD3dKmtTemperatureC(uint rawTenthsC)
    {
        if (rawTenthsC is < 100 or > 1250)
            return null;
        return (int)Math.Round(rawTenthsC / 10.0);
    }

    internal static int? AggregateGpuEngineUtilization(IEnumerable<(string InstanceName, double Value)> samples)
    {
        Dictionary<string, double>? byEngine = null;
        bool sawAny = false;

        foreach (var (instanceName, value) in samples)
        {
            sawAny = true;
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
                continue;

            string key = "other";
            int engIdx = instanceName.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            if (engIdx >= 0)
            {
                key = instanceName[(engIdx + "engtype_".Length)..];
                if (key.Length == 0)
                    key = "other";
            }

            byEngine ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            byEngine.TryGetValue(key, out double cur);
            byEngine[key] = cur + value;
        }

        if (!sawAny)
            return null;
        if (byEngine is null || byEngine.Count == 0)
            return 0;

        double peak = 0.0;
        foreach (double total in byEngine.Values)
        {
            if (total > peak)
                peak = total;
        }
        return Math.Clamp((int)Math.Round(peak), 0, 100);
    }

    internal static string FormatIntegratedGpuRow(
        string fallbackLabel,
        int? tempC,
        int? loadPercent,
        double? watts,
        double? usedVramGb)
    {
        var parts = new List<string>(4);
        if (tempC.HasValue)
            parts.Add($"{tempC.Value}°C");
        if (loadPercent.HasValue)
            parts.Add($"{loadPercent.Value}%");
        if (watts is >= 0.2)
            parts.Add($"{watts.Value:0.0} {L.T("Вт", "W", "W")}");
        if (usedVramGb is >= 0.05)
            parts.Add($"{usedVramGb.Value:0.0} {L.T("ГБ", "GB", "GB")}");

        return parts.Count > 0 ? string.Join(" · ", parts) : fallbackLabel;
    }

    private static bool TryResolveIntegratedAdapterLuid(out Luid luid)
    {
        if (_luidResolved)
        {
            luid = _adapterLuid;
            return _hasAdapterLuid;
        }

        _luidResolved = true;
        _hasAdapterLuid = false;
        _adapterLuid = default;

        try
        {
            var enumData = new D3dkmtEnumAdapters2();
            if (D3DKMTEnumAdapters2(ref enumData) != 0 || enumData.NumAdapters == 0)
            {
                luid = default;
                return false;
            }

            int infoSize = Marshal.SizeOf<D3dkmtAdapterInfo>();
            int regSize = Marshal.SizeOf<D3dkmtAdapterRegistryInfo>();
            IntPtr adaptersPtr = Marshal.AllocHGlobal(infoSize * (int)enumData.NumAdapters);
            IntPtr regPtr = Marshal.AllocHGlobal(regSize);
            IntPtr typePtr = Marshal.AllocHGlobal(sizeof(uint));

            try
            {
                enumData.pAdapters = adaptersPtr;
                if (D3DKMTEnumAdapters2(ref enumData) != 0)
                {
                    luid = default;
                    return false;
                }

                for (int i = 0; i < enumData.NumAdapters; i++)
                {
                    var info = Marshal.PtrToStructure<D3dkmtAdapterInfo>(IntPtr.Add(adaptersPtr, i * infoSize));
                    try
                    {
                        var qType = new D3dkmtQueryAdapterInfo
                        {
                            hAdapter = info.hAdapter,
                            Type = KmtQueryAdapterType,
                            pPrivateDriverData = typePtr,
                            PrivateDriverDataSize = sizeof(uint)
                        };
                        uint flags = D3DKMTQueryAdapterInfo(ref qType) == 0
                            ? (uint)Marshal.ReadInt32(typePtr)
                            : 0u;
                        if ((flags & AdapterTypeSoftwareFlag) != 0)
                            continue;

                        var qReg = new D3dkmtQueryAdapterInfo
                        {
                            hAdapter = info.hAdapter,
                            Type = KmtQueryAdapterRegistryInfo,
                            pPrivateDriverData = regPtr,
                            PrivateDriverDataSize = (uint)regSize
                        };
                        string adapterName = D3DKMTQueryAdapterInfo(ref qReg) == 0
                            ? Marshal.PtrToStructure<D3dkmtAdapterRegistryInfo>(regPtr).AdapterString ?? string.Empty
                            : string.Empty;

                        if (string.IsNullOrWhiteSpace(adapterName)
                            || adapterName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                            || adapterName.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (!_hasAdapterLuid
                            && (adapterName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                                || adapterName.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                                || adapterName.Contains("Intel", StringComparison.OrdinalIgnoreCase)))
                        {
                            _adapterLuid = info.AdapterLuid;
                            _hasAdapterLuid = true;
                            _adapterIsAmd = adapterName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                                || adapterName.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
                            _adapterIsIntel = !_adapterIsAmd
                                && adapterName.Contains("Intel", StringComparison.OrdinalIgnoreCase);
                        }
                    }
                    finally
                    {
                        var close = new D3dkmtCloseAdapter { hAdapter = info.hAdapter };
                        _ = D3DKMTCloseAdapter(ref close);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(typePtr);
                Marshal.FreeHGlobal(regPtr);
                Marshal.FreeHGlobal(adaptersPtr);
            }
        }
        catch
        {
        }

        luid = _adapterLuid;
        return _hasAdapterLuid;
    }

    private static int? ReadD3dKmtTemperatureC(Luid luid)
    {
        var open = new D3dkmtOpenAdapterFromLuid { AdapterLuid = luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0 || open.hAdapter == 0)
            return null;

        int perfSize = Marshal.SizeOf<D3dkmtAdapterPerfData>();
        IntPtr perfPtr = Marshal.AllocHGlobal(perfSize);
        try
        {
            for (int i = 0; i < perfSize; i++)
                Marshal.WriteByte(perfPtr, i, 0);

            var query = new D3dkmtQueryAdapterInfo
            {
                hAdapter = open.hAdapter,
                Type = KmtQueryAdapterPerfData,
                pPrivateDriverData = perfPtr,
                PrivateDriverDataSize = (uint)perfSize
            };
            if (D3DKMTQueryAdapterInfo(ref query) != 0)
                return null;

            var perf = Marshal.PtrToStructure<D3dkmtAdapterPerfData>(perfPtr);
            return ParseD3dKmtTemperatureC(perf.Temperature);
        }
        finally
        {
            Marshal.FreeHGlobal(perfPtr);
            var close = new D3dkmtCloseAdapter { hAdapter = open.hAdapter };
            _ = D3DKMTCloseAdapter(ref close);
        }
    }

    private static int? ReadD3dKmtNodeClockMhz(Luid luid)
    {
        var open = new D3dkmtOpenAdapterFromLuid { AdapterLuid = luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0 || open.hAdapter == 0)
            return null;

        int nodeSize = Marshal.SizeOf<D3dkmtNodePerfData>();
        IntPtr nodePtr = Marshal.AllocHGlobal(nodeSize);
        try
        {
            int? bestMhz = null;
            for (uint node = 0; node < 6; node++)
            {
                for (int i = 0; i < nodeSize; i++)
                    Marshal.WriteByte(nodePtr, i, 0);
                Marshal.WriteInt32(nodePtr, 0, (int)node);

                var query = new D3dkmtQueryAdapterInfo
                {
                    hAdapter = open.hAdapter,
                    Type = KmtQueryNodePerfData,
                    pPrivateDriverData = nodePtr,
                    PrivateDriverDataSize = (uint)nodeSize
                };
                if (D3DKMTQueryAdapterInfo(ref query) != 0)
                    continue;

                var perf = Marshal.PtrToStructure<D3dkmtNodePerfData>(nodePtr);
                int? mhz = ParseD3dKmtNodeClockMhz(perf.Frequency);
                if (mhz.HasValue && (!bestMhz.HasValue || mhz.Value > bestMhz.Value))
                    bestMhz = mhz.Value;
            }
            return bestMhz;
        }
        finally
        {
            Marshal.FreeHGlobal(nodePtr);
            var close = new D3dkmtCloseAdapter { hAdapter = open.hAdapter };
            _ = D3DKMTCloseAdapter(ref close);
        }
    }

    private static (int? TempC, int? ClockMhz, double? PowerWatts, int? LoadPercent) ReadAmdAdlSampleLocked()
    {
        if (!EnsureAmdAdlInitializedLocked() || _adlContext == IntPtr.Zero || _adlAdapterIndex < 0)
            return default;

        int? tempC = null;
        int? clockMhz = null;
        double? powerW = null;
        int? loadPct = null;

        try
        {
            if (_adlPmLogGet is not null)
            {
                const int maxSensors = 256;
                int bufSize = 4 + maxSensors * 8;
                IntPtr ptr = Marshal.AllocHGlobal(bufSize);
                try
                {
                    for (int i = 0; i < bufSize; i++)
                        Marshal.WriteByte(ptr, i, 0);
                    Marshal.WriteInt32(ptr, 0, bufSize);

                    if (_adlPmLogGet(_adlContext, _adlAdapterIndex, ptr) == 0)
                    {
                        var sensors = new (int Supported, int Value)[maxSensors];
                        for (int i = 0; i < maxSensors; i++)
                        {
                            int off = 4 + i * 8;
                            sensors[i] = (Marshal.ReadInt32(ptr, off), Marshal.ReadInt32(ptr, off + 4));
                        }
                        (tempC, clockMhz, powerW, loadPct) = ParseAmdPmLogSensors(sensors);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }

            if (!tempC.HasValue && _adlOdNTempGet is not null)
            {
                if (_adlOdNTempGet(_adlContext, _adlAdapterIndex, 1 /* EDGE */, out int milliC) == 0)
                {
                    int c = (int)Math.Round(milliC / 1000.0);
                    if (c is >= 10 and <= 125)
                        tempC = c;
                }
            }

            if (!tempC.HasValue && _adlOd5TempGet is not null)
            {
                var t = new AdlTemperature { Size = Marshal.SizeOf<AdlTemperature>() };
                if (_adlOd5TempGet(_adlContext, _adlAdapterIndex, 0, ref t) == 0)
                {
                    int c = (int)Math.Round(t.Temperature / 1000.0);
                    if (c is >= 10 and <= 125)
                        tempC = c;
                }
            }
        }
        catch
        {
        }

        return (tempC, clockMhz, powerW, loadPct);
    }

    private static bool EnsureAmdAdlInitializedLocked()
    {
        if (_adlInitAttempted)
            return _adlContext != IntPtr.Zero && _adlAdapterIndex >= 0;

        _adlInitAttempted = true;
        try
        {
            if (!NativeLibrary.TryLoad("atiadlxx.dll", out IntPtr lib))
                return false;
            _adlLib = lib;

            if (!NativeLibrary.TryGetExport(lib, "ADL2_Main_Control_Create", out IntPtr createPtr)
                || !NativeLibrary.TryGetExport(lib, "ADL2_Main_Control_Destroy", out IntPtr destroyPtr)
                || !NativeLibrary.TryGetExport(lib, "ADL2_Adapter_NumberOfAdapters_Get", out IntPtr numPtr)
                || !NativeLibrary.TryGetExport(lib, "ADL2_Adapter_AdapterInfo_Get", out IntPtr infoPtr))
            {
                DisposeAmdAdlLocked();
                return false;
            }

            var create = Marshal.GetDelegateForFunctionPointer<Adl2MainControlCreate>(createPtr);
            _adlDestroy = Marshal.GetDelegateForFunctionPointer<Adl2MainControlDestroy>(destroyPtr);
            var getNum = Marshal.GetDelegateForFunctionPointer<Adl2AdapterNumberOfAdaptersGet>(numPtr);
            var getInfo = Marshal.GetDelegateForFunctionPointer<Adl2AdapterAdapterInfoGet>(infoPtr);

            if (NativeLibrary.TryGetExport(lib, "ADL2_New_QueryPMLogData_Get", out IntPtr pmPtr))
                _adlPmLogGet = Marshal.GetDelegateForFunctionPointer<Adl2NewQueryPmLogDataGet>(pmPtr);
            if (NativeLibrary.TryGetExport(lib, "ADL2_OverdriveN_Temperature_Get", out IntPtr odnPtr))
                _adlOdNTempGet = Marshal.GetDelegateForFunctionPointer<Adl2OverdriveNTemperatureGet>(odnPtr);
            if (NativeLibrary.TryGetExport(lib, "ADL2_Overdrive5_Temperature_Get", out IntPtr od5Ptr))
                _adlOd5TempGet = Marshal.GetDelegateForFunctionPointer<Adl2Overdrive5TemperatureGet>(od5Ptr);

            _adlMallocDelegate ??= static size => Marshal.AllocHGlobal(Math.Max(1, size));
            IntPtr mallocPtr = Marshal.GetFunctionPointerForDelegate(_adlMallocDelegate);

            if (create(mallocPtr, 1, out IntPtr ctx) != 0 || ctx == IntPtr.Zero)
            {
                DisposeAmdAdlLocked();
                return false;
            }
            _adlContext = ctx;

            if (getNum(ctx, out int count) != 0 || count <= 0 || count > 64)
            {
                DisposeAmdAdlLocked();
                return false;
            }

            const int adapterInfoSize = 1572; // Official ADL AdapterInfo struct size on Windows x64
            int totalBytes = adapterInfoSize * count;
            IntPtr buf = Marshal.AllocHGlobal(totalBytes);
            try
            {
                for (int i = 0; i < totalBytes; i++)
                    Marshal.WriteByte(buf, i, 0);

                if (getInfo(ctx, buf, totalBytes) != 0)
                {
                    DisposeAmdAdlLocked();
                    return false;
                }

                for (int i = 0; i < count; i++)
                {
                    IntPtr item = IntPtr.Add(buf, i * adapterInfoSize);
                    int adapterIdx = Marshal.ReadInt32(item, 4);
                    int vendorId = Marshal.ReadInt32(item, 4 + 4 + 256 + 12);
                    int present = Marshal.ReadInt32(item, 4 + 4 + 256 + 16 + 256 + 256);
                    if ((vendorId == 1002 || vendorId == 0x1002) && (present != 0 || _adlAdapterIndex < 0))
                    {
                        _adlAdapterIndex = adapterIdx;
                        if (present != 0)
                            break;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            if (_adlAdapterIndex < 0)
            {
                DisposeAmdAdlLocked();
                return false;
            }
            return true;
        }
        catch
        {
            DisposeAmdAdlLocked();
            return false;
        }
    }

    private static void DisposeAmdAdlLocked()
    {
        if (_adlContext != IntPtr.Zero && _adlDestroy is not null)
        {
            try { _ = _adlDestroy(_adlContext); } catch { }
        }
        _adlContext = IntPtr.Zero;
        _adlAdapterIndex = -1;
        _adlDestroy = null;
        _adlPmLogGet = null;
        _adlOdNTempGet = null;
        _adlOd5TempGet = null;
        if (_adlLib != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_adlLib); } catch { }
            _adlLib = IntPtr.Zero;
        }
    }

    private static (int? TempC, int? ClockMhz, double? PowerWatts, int? LoadPercent) ReadIntelIgclSampleLocked()
    {
        if (!EnsureIntelIgclInitializedLocked() || _igclTelemetryGet is null || _igclDevice == IntPtr.Zero)
            return default;

        IntPtr buf = Marshal.AllocHGlobal(IgclPowerTelemetrySize);
        try
        {
            for (int i = 0; i < IgclPowerTelemetrySize; i++)
                Marshal.WriteByte(buf, i, 0);
            Marshal.WriteInt32(buf, 0, IgclPowerTelemetrySize);
            Marshal.WriteByte(buf, 4, 0);

            if (_igclTelemetryGet(_igclDevice, buf) != 0)
                return default;

            static double? ReadItemDouble(IntPtr basePtr, int itemIndex)
            {
                int off = 8 + itemIndex * 24;
                if (Marshal.ReadByte(basePtr, off) == 0)
                    return null;
                int dataType = Marshal.ReadInt32(basePtr, off + 8);
                long raw = Marshal.ReadInt64(basePtr, off + 16);
                // ctl_data_type_t: 9 = DOUBLE, 8 = FLOAT, 4/5/6/7 = INT32/UINT32/INT64/UINT64
                return dataType switch
                {
                    9 => BitConverter.Int64BitsToDouble(raw),
                    8 => BitConverter.Int32BitsToSingle(unchecked((int)raw)),
                    4 or 6 => (double)raw,
                    5 or 7 => (double)unchecked((ulong)raw),
                    _ => BitConverter.Int64BitsToDouble(raw)
                };
            }

            double? ts = ReadItemDouble(buf, 0);
            double? energy = ReadItemDouble(buf, 1);
            double? clock = ReadItemDouble(buf, 3);
            double? temp = ReadItemDouble(buf, 4);
            double? act = ReadItemDouble(buf, 5) ?? ReadItemDouble(buf, 6);

            var parsed = ParseIntelIgclTelemetry(
                ts, _igclLastTimestampSec,
                energy, _igclLastEnergyJ,
                clock, temp,
                act, _igclLastActivitySec);

            if (ts.HasValue) _igclLastTimestampSec = ts;
            if (energy.HasValue) _igclLastEnergyJ = energy;
            if (act.HasValue) _igclLastActivitySec = act;

            return parsed;
        }
        catch
        {
            return default;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static bool EnsureIntelIgclInitializedLocked()
    {
        if (_igclApi != IntPtr.Zero && _igclDevice != IntPtr.Zero)
            return true;
        if (_igclInitAttempted)
            return false;
        _igclInitAttempted = true;

        try
        {
            if (!NativeLibrary.TryLoad("ControlLib.dll", out IntPtr lib))
                return false;
            _igclLib = lib;

            if (!NativeLibrary.TryGetExport(lib, "ctlInit", out IntPtr initPtr)
                || !NativeLibrary.TryGetExport(lib, "ctlClose", out IntPtr closePtr)
                || !NativeLibrary.TryGetExport(lib, "ctlEnumerateDevices", out IntPtr enumPtr)
                || !NativeLibrary.TryGetExport(lib, "ctlPowerTelemetryGet", out IntPtr telPtr))
            {
                DisposeIntelIgclLocked();
                return false;
            }

            var ctlInit = Marshal.GetDelegateForFunctionPointer<CtlInitDelegate>(initPtr);
            _igclClose = Marshal.GetDelegateForFunctionPointer<CtlCloseDelegate>(closePtr);
            var ctlEnumDevs = Marshal.GetDelegateForFunctionPointer<CtlEnumerateDevicesDelegate>(enumPtr);
            _igclTelemetryGet = Marshal.GetDelegateForFunctionPointer<CtlPowerTelemetryGetDelegate>(telPtr);

            IntPtr initArgs = Marshal.AllocHGlobal(IgclInitArgsSize);
            try
            {
                for (int i = 0; i < IgclInitArgsSize; i++)
                    Marshal.WriteByte(initArgs, i, 0);
                Marshal.WriteInt32(initArgs, 0, IgclInitArgsSize);
                Marshal.WriteInt32(initArgs, 8, 0x00010001);
                if (ctlInit(initArgs, out IntPtr api) != 0 || api == IntPtr.Zero)
                {
                    DisposeIntelIgclLocked();
                    return false;
                }
                _igclApi = api;
            }
            finally
            {
                Marshal.FreeHGlobal(initArgs);
            }

            uint count = 0;
            if (ctlEnumDevs(_igclApi, ref count, null) != 0 || count == 0 || count > 16)
            {
                DisposeIntelIgclLocked();
                return false;
            }
            var devs = new IntPtr[count];
            if (ctlEnumDevs(_igclApi, ref count, devs) != 0 || count == 0 || devs[0] == IntPtr.Zero)
            {
                DisposeIntelIgclLocked();
                return false;
            }
            _igclDevice = devs[0];
            return true;
        }
        catch
        {
            DisposeIntelIgclLocked();
            return false;
        }
    }

    private static void DisposeIntelIgclLocked()
    {
        if (_igclApi != IntPtr.Zero && _igclClose is not null)
        {
            try { _ = _igclClose(_igclApi); } catch { }
        }
        _igclApi = IntPtr.Zero;
        _igclDevice = IntPtr.Zero;
        _igclClose = null;
        _igclTelemetryGet = null;
        _igclLastTimestampSec = null;
        _igclLastEnergyJ = null;
        _igclLastActivitySec = null;
        if (_igclLib != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_igclLib); } catch { }
            _igclLib = IntPtr.Zero;
        }
    }

    private static (int? LoadPercent, double? UsedVramGb) ReadPdhMetrics(Luid luid)
    {
        string luidTag = $"luid_0x{luid.HighPart:x8}_0x{luid.LowPart:x8}";

        if (!_pdhInitAttempted)
        {
            _pdhInitAttempted = true;
            if (PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) == 0 && q != IntPtr.Zero)
            {
                _pdhQuery = q;
                if (PdhAddEnglishCounterW(q, $@"\GPU Engine(*{luidTag}_*)\Utilization Percentage", IntPtr.Zero, out IntPtr eng) == 0)
                    _pdhEngineCounter = eng;
                if (PdhAddEnglishCounterW(q, $@"\GPU Adapter Memory({luidTag}_phys_0)\Dedicated Usage", IntPtr.Zero, out IntPtr ded) == 0)
                    _pdhDedMemCounter = ded;
                if (PdhAddEnglishCounterW(q, $@"\GPU Adapter Memory({luidTag}_phys_0)\Shared Usage", IntPtr.Zero, out IntPtr shr) == 0)
                    _pdhSharedMemCounter = shr;

                // Первый прогревочный сбор для расчёта дельты rate-счётчика на следующем шаге.
                _ = PdhCollectQueryData(_pdhQuery);
            }
        }

        if (_pdhQuery == IntPtr.Zero || PdhCollectQueryData(_pdhQuery) != 0)
            return (null, null);

        int? loadPct = ReadPdhGpuEngineUtilization(_pdhEngineCounter);

        double totalMemBytes = 0;
        bool hasAnyMem = false;
        if (_pdhDedMemCounter != IntPtr.Zero
            && PdhGetFormattedCounterValue(_pdhDedMemCounter, PdhFmtDouble, IntPtr.Zero, out var dedVal) == 0
            && dedVal.CStatus == 0
            && dedVal.DoubleValue >= 0)
        {
            totalMemBytes += dedVal.DoubleValue;
            hasAnyMem = true;
        }
        if (_pdhSharedMemCounter != IntPtr.Zero
            && PdhGetFormattedCounterValue(_pdhSharedMemCounter, PdhFmtDouble, IntPtr.Zero, out var shrVal) == 0
            && shrVal.CStatus == 0
            && shrVal.DoubleValue >= 0)
        {
            totalMemBytes += shrVal.DoubleValue;
            hasAnyMem = true;
        }

        double? vramGb = hasAnyMem ? totalMemBytes / (1024.0 * 1024.0 * 1024.0) : null;
        return (loadPct, vramGb);
    }

    private static int? ReadPdhGpuEngineUtilization(IntPtr counter)
    {
        if (counter == IntPtr.Zero)
            return null;

        uint bufSize = 0;
        uint itemCount = 0;
        int st = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufSize, ref itemCount, IntPtr.Zero);
        if (st != PdhMoreData || bufSize == 0 || itemCount == 0 || bufSize > 4 * 1024 * 1024)
            return null;

        IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            st = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufSize, ref itemCount, buffer);
            if (st != 0 || itemCount == 0)
                return null;

            int stride = Marshal.SizeOf<PdhFmtCounterValueItem>();
            var items = new List<(string InstanceName, double Value)>((int)Math.Min(itemCount, 512u));
            for (uint i = 0; i < itemCount; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(IntPtr.Add(buffer, (int)i * stride));
                if (item.CStatus != 0)
                    continue;

                string instName = item.szName != IntPtr.Zero
                    ? Marshal.PtrToStringUni(item.szName) ?? string.Empty
                    : string.Empty;
                items.Add((instName, item.DoubleValue));
            }

            return AggregateGpuEngineUtilization(items);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtAdapterInfo
    {
        public uint hAdapter;
        public Luid AdapterLuid;
        public uint NumOfSources;
        public int bPresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtEnumAdapters2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtOpenAdapterFromLuid
    {
        public Luid AdapterLuid;
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtQueryAdapterInfo
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct D3dkmtAdapterRegistryInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string AdapterString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string BiosString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DacType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ChipType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtAdapterPerfData
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtNodePerfData
    {
        public uint NodeOrdinal;
        public uint PhysicalAdapterIndex;
        public ulong Frequency;
        public ulong MaxFrequency;
        public ulong MaxFrequencyOC;
        public uint Voltage;
        public uint VoltageMax;
        public uint VoltageMaxOC;
        public ulong MaxTransitionLatency;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdlTemperature
    {
        public int Size;
        public int Temperature;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr AdlMainMallocCallback(int size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2MainControlCreate(IntPtr callback, int enumConnectedAdapters, out IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2MainControlDestroy(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2AdapterNumberOfAdaptersGet(IntPtr context, out int numAdapters);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2AdapterAdapterInfoGet(IntPtr context, IntPtr info, int inputSize);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2NewQueryPmLogDataGet(IntPtr context, int adapterIndex, IntPtr pmLogDataOutput);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2OverdriveNTemperatureGet(IntPtr context, int adapterIndex, int temperatureType, out int temperature);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Adl2Overdrive5TemperatureGet(IntPtr context, int adapterIndex, int thermalControllerIndex, ref AdlTemperature temperature);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CtlInitDelegate(IntPtr initArgs, out IntPtr apiHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CtlCloseDelegate(IntPtr apiHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CtlEnumerateDevicesDelegate(IntPtr apiHandle, ref uint count, [Out] IntPtr[]? devices);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CtlPowerTelemetryGetDelegate(IntPtr deviceHandle, IntPtr telemetryInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtCloseAdapter
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)]
        public uint CStatus;
        [FieldOffset(8)]
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PdhFmtCounterValueItem
    {
        [FieldOffset(0)]
        public IntPtr szName;
        [FieldOffset(8)]
        public uint CStatus;
        [FieldOffset(16)]
        public double DoubleValue;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3dkmtEnumAdapters2 pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref D3dkmtOpenAdapterFromLuid pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3dkmtQueryAdapterInfo pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3dkmtCloseAdapter pData);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, IntPtr lpdwType, out PdhFmtCounterValue pValue);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        ref uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);
}
