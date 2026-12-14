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
        double? UsedVramGb);

    private const uint KmtQueryAdapterRegistryInfo = 8;
    private const uint KmtQueryAdapterType = 15;
    private const uint KmtQueryAdapterPerfData = 62;
    private const uint AdapterTypeSoftwareFlag = 4;

    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private static readonly Lock Gate = new();
    private static bool _luidResolved;
    private static Luid _adapterLuid;
    private static bool _hasAdapterLuid;

    private static bool _pdhInitAttempted;
    private static IntPtr _pdhQuery;
    private static IntPtr _pdhEngineCounter;
    private static IntPtr _pdhDedMemCounter;
    private static IntPtr _pdhSharedMemCounter;

    private static IntegratedGpuSample _cachedSample;
    private static long _cachedTick;

    internal static IntegratedGpuSample ReadLiveSample()
    {
        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (now - _cachedTick < 900 && _cachedTick != 0)
                return _cachedSample;

            IntegratedGpuSample sample = default;
            try
            {
                if (TryResolveIntegratedAdapterLuid(out var luid))
                {
                    int? tempC = ReadD3dKmtTemperatureC(luid);
                    var (loadPct, usedVramGb) = ReadPdhMetrics(luid);
                    sample = new IntegratedGpuSample(tempC, loadPct, usedVramGb);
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
        }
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
