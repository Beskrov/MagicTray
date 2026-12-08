using System.Runtime.InteropServices;

namespace MagicTray;

internal readonly record struct AmbientLightReading(
    bool SensorFound,
    bool HasReading,
    float Lux,
    string? SensorName);

/// <summary>
/// Чтение датчика освещённости (ALS) через стандартный Windows Sensor COM API (sensorsapi.dll)
/// без тяжёлых WinRT-пакетов. Опрашивается только при включённой автоподсветке или открытом хабе.
/// </summary>
internal static class AmbientLightSensor
{
    private static readonly Guid ClsidSensorManager = new("77A1C827-FCD2-4689-8915-9D613CC5FA3E");
    private static readonly Guid SensorTypeAmbientLight = new("97F115C8-599A-4153-8894-D2D12899918A");
    private static readonly Guid LightLevelFmtId = new("E4C77CE2-DCB7-46E9-8439-4FEC548833A6");
    private const uint LightLevelLuxPid = 2;

    [ComImport, Guid("BD77DB67-45A8-42DC-8D00-6DCF15F8377A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensorManager
    {
        [PreserveSig]
        int GetSensorsByCategory(ref Guid sensorCategory, [MarshalAs(UnmanagedType.Interface)] out ISensorCollection? ppSensorsFound);

        [PreserveSig]
        int GetSensorsByType(ref Guid sensorType, [MarshalAs(UnmanagedType.Interface)] out ISensorCollection? ppSensorsFound);
    }

    [ComImport, Guid("23571E11-E545-4DD8-A337-B89BF44B10DF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensorCollection
    {
        [PreserveSig]
        int GetAt(uint ulIndex, [MarshalAs(UnmanagedType.Interface)] out ISensor? ppSensor);

        [PreserveSig]
        int GetCount(out uint pCount);
    }

    [ComImport, Guid("5FA08F80-2657-458E-AF75-46F73FA6AC5C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensor
    {
        [PreserveSig] int GetID(out Guid pID);
        [PreserveSig] int GetCategory(out Guid pSensorCategory);
        [PreserveSig] int GetType(out Guid pSensorType);
        [PreserveSig] int GetFriendlyName([MarshalAs(UnmanagedType.BStr)] out string pFriendlyName);
        [PreserveSig] int GetProperty(ref PROPERTYKEY key, out PROPVARIANT pProperty);
        [PreserveSig] int GetProperties(IntPtr pKeys, out IntPtr ppProperties);
        [PreserveSig] int GetSupportedDataFields(out IntPtr ppDataFields);
        [PreserveSig] int SetProperties(IntPtr pProperties, out IntPtr ppResults);
        [PreserveSig] int SupportsDataField(ref PROPERTYKEY key, out short pIsSupported);
        [PreserveSig] int GetState(out int pState);
        [PreserveSig] int GetData([MarshalAs(UnmanagedType.Interface)] out ISensorDataReport? ppDataReport);
    }

    [ComImport, Guid("0AB9DF9B-C4B5-4796-8898-0470706A2E1D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensorDataReport
    {
        [PreserveSig] int GetTimestamp(out long pTimeStamp);
        [PreserveSig] int GetSensorValue(ref PROPERTYKEY pKey, out PROPVARIANT pValue);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public float fltVal;
        [FieldOffset(8)] public double dblVal;
        [FieldOffset(8)] public int intVal;
        [FieldOffset(8)] public uint uintVal;
    }

    private const long NegativeSensorCacheTtlMs = 15_000;
    private static readonly Lock SensorCacheLock = new();
    private static bool? _cachedSensorAvailable;
    private static long _negativeCacheUntilTick;

    /// <summary>
    /// Кэшированная проверка наличия физического датчика освещённости (ALS) в системе.
    /// Положительный результат кэшируется на время жизни процесса, отрицательный — только на 15 с
    /// (на случай, если Intel ISH / HID-датчик ещё просыпается после загрузки или сна).
    /// </summary>
    internal static bool IsSensorAvailable()
    {
        long now = Environment.TickCount64;
        lock (SensorCacheLock)
        {
            if (_cachedSensorAvailable == true)
                return true;
            if (_cachedSensorAvailable == false && now < _negativeCacheUntilTick)
                return false;

            bool available = TryReadLux().SensorFound;
            _cachedSensorAvailable = available;
            _negativeCacheUntilTick = available ? 0 : now + NegativeSensorCacheTtlMs;
            return available;
        }
    }

    internal static AmbientLightReading TryReadLux()
    {
        ISensorManager? mgr = null;
        ISensorCollection? col = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidSensorManager);
            if (type is null)
                return default;

            mgr = Activator.CreateInstance(type) as ISensorManager;
            if (mgr is null)
                return default;

            Guid alsType = SensorTypeAmbientLight;
            int hr = mgr.GetSensorsByType(ref alsType, out col);
            if (hr != 0 || col is null)
                return default;

            if (col.GetCount(out uint count) != 0 || count == 0)
                return default;

            bool anyFound = false;
            string? fallbackName = null;
            for (uint i = 0; i < count; i++)
            {
                ISensor? sensor = null;
                ISensorDataReport? report = null;
                try
                {
                    if (col.GetAt(i, out sensor) != 0 || sensor is null)
                        continue;

                    anyFound = true;
                    string? friendly = null;
                    _ = sensor.GetFriendlyName(out friendly);
                    fallbackName ??= friendly;

                    if (sensor.GetData(out report) != 0 || report is null)
                        continue;

                    var key = new PROPERTYKEY { fmtid = LightLevelFmtId, pid = LightLevelLuxPid };
                    if (report.GetSensorValue(ref key, out var pv) != 0)
                        continue;

                    float? lux = pv.vt switch
                    {
                        4 => pv.fltVal,        // VT_R4
                        5 => (float)pv.dblVal, // VT_R8
                        3 => pv.intVal,        // VT_I4
                        19 => pv.uintVal,      // VT_UI4
                        _ => null
                    };

                    if (lux is { } v && float.IsFinite(v) && v >= 0f)
                        return new AmbientLightReading(SensorFound: true, HasReading: true, Lux: v, SensorName: friendly);
                }
                finally
                {
                    if (report is not null) Marshal.FinalReleaseComObject(report);
                    if (sensor is not null) Marshal.FinalReleaseComObject(sensor);
                }
            }

            return anyFound
                ? new AmbientLightReading(SensorFound: true, HasReading: false, Lux: 0f, SensorName: fallbackName)
                : default;
        }
        catch
        {
            return default;
        }
        finally
        {
            if (col is not null) Marshal.FinalReleaseComObject(col);
            if (mgr is not null) Marshal.FinalReleaseComObject(mgr);
        }
    }
}
