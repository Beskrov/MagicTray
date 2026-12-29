using System.Runtime.InteropServices;

namespace MagicTray;

internal readonly record struct AmbientLightReading(
    bool SensorFound,
    bool HasReading,
    float Lux,
    string? SensorName,
    float? ColorTempKelvin = null,
    float? ChromaticityX = null,
    float? ChromaticityY = null);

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
    private const uint LightColorTempKelvinPid = 3;
    private const uint LightChromaticityXPid = 4;
    private const uint LightChromaticityYPid = 5;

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
        [PreserveSig] int SupportsEvent(ref Guid eventGuid, out short pIsSupported);
        [PreserveSig] int GetEventInterest(out IntPtr ppValues, out uint pCount);
        [PreserveSig] int SetEventInterest(ref Guid pValues, uint count);
        [PreserveSig] int SetEventSink([MarshalAs(UnmanagedType.Interface)] ISensorEvents? pEvents);
    }

    [ComImport, Guid("5D8DCC91-4641-47E7-B7C3-B74F48A6C391"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensorEvents
    {
        [PreserveSig] int OnStateChanged([MarshalAs(UnmanagedType.Interface)] ISensor pSensor, int state);
        [PreserveSig] int OnDataUpdated([MarshalAs(UnmanagedType.Interface)] ISensor pSensor, [MarshalAs(UnmanagedType.Interface)] ISensorDataReport pNewData);
        [PreserveSig] int OnEvent([MarshalAs(UnmanagedType.Interface)] ISensor pSensor, ref Guid eventID, IntPtr pEventData);
        [PreserveSig] int OnLeave(ref Guid id);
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

    private sealed class SensorEventSink : ISensorEvents
    {
        public int OnStateChanged(ISensor pSensor, int state)
        {
            if (state != 0)
            {
                lock (EventStateLock)
                    _sensorNeedsRefresh = true;
            }
            return 0;
        }

        public int OnDataUpdated(ISensor pSensor, ISensorDataReport pNewData)
        {
            if (TryExtractReadingFields(pNewData, out float lux, out float? kelvin, out float? cx, out float? cy))
            {
                string? name;
                lock (EventStateLock)
                {
                    _lastEventLux = lux;
                    _lastEventKelvin = kelvin;
                    _lastEventCx = cx;
                    _lastEventCy = cy;
                    _hasEventReading = true;
                    _lastEventTick = Environment.TickCount64;
                    name = _subSensorName;
                }
                var callback = Volatile.Read(ref _readingUpdated);
                if (callback is not null)
                    try { callback(lux); } catch { }
                var fullCallback = Volatile.Read(ref _fullReadingUpdated);
                if (fullCallback is not null)
                    try { fullCallback(new AmbientLightReading(true, true, lux, name, kelvin, cx, cy)); } catch { }
            }
            return 0;
        }

        public int OnEvent(ISensor pSensor, ref Guid eventID, IntPtr pEventData) => 0;

        public int OnLeave(ref Guid id)
        {
            lock (EventStateLock)
                _sensorNeedsRefresh = true;
            return 0;
        }
    }

    private const long NegativeSensorCacheTtlMs = 15_000;
    private const long IdleSubscriptionReleaseMs = 30_000;
    private static readonly Lock SensorCacheLock = new();
    private static readonly Lock EventStateLock = new(); // Листовой замок без COM-вызовов внутри: исключает взаимную блокировку с STA/MTA потоками датчика.
    private static bool? _cachedSensorAvailable;
    private static long _negativeCacheUntilTick;

    private static ISensorManager? _subManager;
    private static ISensor? _subSensor;
    private static SensorEventSink? _subSink;
    private static string? _subSensorName;
    private static ApartmentState? _subApartment;
    private static bool _subKeepAlive;
    private static long _lastReadActivityTick;
    private static bool _hasEventReading;
    private static float _lastEventLux;
    private static float? _lastEventKelvin;
    private static float? _lastEventCx;
    private static float? _lastEventCy;
    private static long _lastEventTick;
    private static bool _sensorNeedsRefresh;
    private static readonly HashSet<string> ActiveOwners = new(StringComparer.Ordinal);
    private static Action<float>? _readingUpdated;
    private static Action<AmbientLightReading>? _fullReadingUpdated;

    internal static event Action<float>? ReadingUpdated
    {
        add => _readingUpdated += value;
        remove => _readingUpdated -= value;
    }

    internal static event Action<AmbientLightReading>? FullReadingUpdated
    {
        add => _fullReadingUpdated += value;
        remove => _fullReadingUpdated -= value;
    }

    internal static void SetPersistentSubscriptionActive(bool active)
        => SetPersistentSubscriptionOwner("smart_backlight", active);

    internal static void SetPersistentSubscriptionOwner(string ownerKey, bool active)
    {
        ISensor? relSensor = null;
        ISensorManager? relMgr = null;
        lock (SensorCacheLock)
        {
            if (active)
                ActiveOwners.Add(ownerKey);
            else
                ActiveOwners.Remove(ownerKey);

            bool shouldStayActive = ActiveOwners.Count > 0;
            _subKeepAlive = shouldStayActive;
            if (shouldStayActive)
            {
                _lastReadActivityTick = Environment.TickCount64;
                EnsureSubscribedLocked();
            }
            else if (_subSensor is not null)
            {
                DetachSubscriptionLocked(out relSensor, out relMgr);
            }
        }
        DisposeDetachedComObjects(relSensor, relMgr);
    }

    internal static void RefreshAfterResume()
    {
        ISensor? relSensor;
        ISensorManager? relMgr;
        bool keep;
        lock (SensorCacheLock)
        {
            keep = _subKeepAlive;
            DetachSubscriptionLocked(out relSensor, out relMgr);
        }
        DisposeDetachedComObjects(relSensor, relMgr);

        lock (EventStateLock)
        {
            _hasEventReading = false;
            _sensorNeedsRefresh = false;
        }

        if (keep)
        {
            lock (SensorCacheLock)
            {
                if (_subKeepAlive)
                    EnsureSubscribedLocked();
            }
        }
    }

    internal static void ReleaseSubscription()
    {
        ISensor? relSensor;
        ISensorManager? relMgr;
        lock (SensorCacheLock)
        {
            _subKeepAlive = false;
            DetachSubscriptionLocked(out relSensor, out relMgr);
        }
        DisposeDetachedComObjects(relSensor, relMgr);
    }

    private static int _availabilityProbeInFlight;

    /// <summary>
    /// Кэшированная проверка наличия физического датчика освещённости (ALS) в системе.
    /// Положительный результат кэшируется на время жизни процесса, отрицательный — только на 15 с
    /// (на случай, если Intel ISH / HID-датчик ещё просыпается после загрузки или сна),
    /// с асинхронным перечитыванием без блокировки UI-потока.
    /// </summary>
    internal static bool IsSensorAvailable()
    {
        long now = Environment.TickCount64;
        lock (SensorCacheLock)
        {
            if (_cachedSensorAvailable == true)
                return true;
            if (_cachedSensorAvailable == false)
            {
                if (now >= _negativeCacheUntilTick)
                    TriggerAsyncAvailabilityProbe();
                return false;
            }
        }

        return ProbeAndCacheSensorAvailability(now);
    }

    internal static void WarmupAvailability()
    {
        try
        {
            _ = ProbeAndCacheSensorAvailability(Environment.TickCount64);
        }
        catch { }
    }

    private static bool ProbeAndCacheSensorAvailability(long now)
    {
        bool available = TryReadLux().SensorFound;
        lock (SensorCacheLock)
        {
            _cachedSensorAvailable = available;
            _negativeCacheUntilTick = available ? 0 : now + NegativeSensorCacheTtlMs;
            return available;
        }
    }

    private static void TriggerAsyncAvailabilityProbe()
    {
        if (Interlocked.CompareExchange(ref _availabilityProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                _ = ProbeAndCacheSensorAvailability(Environment.TickCount64);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _availabilityProbeInFlight, 0);
            }
        });
    }

    private static bool TryGetFreshEventReading(long now, out float lux, out float? kelvin, out float? cx, out float? cy)
    {
        lock (EventStateLock)
        {
            if (_hasEventReading && now - _lastEventTick <= 15_000)
            {
                lux = _lastEventLux;
                kelvin = _lastEventKelvin;
                cx = _lastEventCx;
                cy = _lastEventCy;
                return true;
            }
            lux = 0f;
            kelvin = null;
            cx = null;
            cy = null;
            return false;
        }
    }

    internal static AmbientLightReading TryReadLux()
    {
        ISensor? staleSensor = null;
        ISensorManager? staleMgr = null;
        bool needRefresh;
        lock (EventStateLock)
        {
            needRefresh = _sensorNeedsRefresh;
            if (needRefresh)
                _sensorNeedsRefresh = false;
        }

        if (needRefresh)
        {
            lock (SensorCacheLock)
                DetachSubscriptionLocked(out staleSensor, out staleMgr);
            DisposeDetachedComObjects(staleSensor, staleMgr);
            staleSensor = null;
            staleMgr = null;
        }

        lock (SensorCacheLock)
        {
            long now = Environment.TickCount64;
            _lastReadActivityTick = now;

            if (_subSensor is not null && _subApartment == Thread.CurrentThread.GetApartmentState())
            {
                if (TryReadFromSensor(_subSensor, _subSensorName, out var activeReading))
                {
                    if (TryGetFreshEventReading(now, out float evLux, out float? evK, out float? evX, out float? evY))
                        return new AmbientLightReading(true, true, evLux, _subSensorName, evK, evX, evY);
                    if (activeReading.HasReading)
                        return activeReading;
                }
                else
                {
                    DetachSubscriptionLocked(out staleSensor, out staleMgr);
                }
            }
        }

        if (staleSensor is not null || staleMgr is not null)
        {
            DisposeDetachedComObjects(staleSensor, staleMgr);
            staleSensor = null;
            staleMgr = null;
        }

        lock (SensorCacheLock)
        {
            if (EnsureSubscribedLocked())
            {
                if (TryGetFreshEventReading(Environment.TickCount64, out float evLux, out float? evK, out float? evX, out float? evY))
                    return new AmbientLightReading(true, true, evLux, _subSensorName, evK, evX, evY);
                if (_subSensor is not null && TryReadFromSensor(_subSensor, _subSensorName, out var subReading))
                    return subReading;
            }
        }

        return TryReadLuxOneShotFallback();
    }

    private static float? ExtractNumericField(ISensorDataReport report, uint pid)
    {
        var key = new PROPERTYKEY { fmtid = LightLevelFmtId, pid = pid };
        if (report.GetSensorValue(ref key, out var pv) != 0)
            return null;

        float? candidate = pv.vt switch
        {
            4 => pv.fltVal,        // VT_R4
            5 => (float)pv.dblVal, // VT_R8
            3 => pv.intVal,        // VT_I4
            19 => pv.uintVal,      // VT_UI4
            _ => null
        };
        return candidate is { } v && float.IsFinite(v) ? v : null;
    }

    private static bool TryExtractLux(ISensorDataReport? report, out float lux)
    {
        lux = 0f;
        if (report is null)
            return false;

        if (ExtractNumericField(report, LightLevelLuxPid) is { } v && v >= 0f)
        {
            lux = v;
            return true;
        }
        return false;
    }

    private static bool TryExtractReadingFields(
        ISensorDataReport? report,
        out float lux,
        out float? kelvin,
        out float? cx,
        out float? cy)
    {
        kelvin = null;
        cx = null;
        cy = null;
        if (!TryExtractLux(report, out lux) || report is null)
            return false;

        if (ExtractNumericField(report, LightColorTempKelvinPid) is { } k and >= 2000f and <= 12000f)
            kelvin = k;
        if (ExtractNumericField(report, LightChromaticityXPid) is { } x and >= 0.05f and <= 0.85f)
            cx = x;
        if (ExtractNumericField(report, LightChromaticityYPid) is { } y and >= 0.05f and <= 0.85f)
            cy = y;
        return true;
    }

    private static bool TryReadFromSensor(ISensor sensor, string? friendly, out AmbientLightReading reading)
    {
        reading = default;
        ISensorDataReport? report = null;
        try
        {
            if (sensor.GetData(out report) != 0 || report is null)
                return false;
            if (!TryExtractReadingFields(report, out float lux, out float? k, out float? cx, out float? cy))
                return false;
            reading = new AmbientLightReading(SensorFound: true, HasReading: true, Lux: lux, SensorName: friendly, ColorTempKelvin: k, ChromaticityX: cx, ChromaticityY: cy);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (report is not null)
                try { Marshal.FinalReleaseComObject(report); } catch { }
        }
    }

    private static bool EnsureSubscribedLocked()
    {
        var curApt = Thread.CurrentThread.GetApartmentState();
        if (_subSensor is not null && _subApartment == curApt)
            return true;
        if (_subSensor is not null && _subApartment != curApt)
            return false;

        ISensorManager? mgr = null;
        ISensorCollection? col = null;
        ISensor? chosenSensor = null;
        string? chosenName = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidSensorManager);
            if (type is null)
                return false;
            mgr = Activator.CreateInstance(type) as ISensorManager;
            if (mgr is null)
                return false;

            Guid alsType = SensorTypeAmbientLight;
            if (mgr.GetSensorsByType(ref alsType, out col) != 0 || col is null)
                return false;
            if (col.GetCount(out uint count) != 0 || count == 0)
                return false;

            for (uint i = 0; i < count; i++)
            {
                ISensor? candidate = null;
                if (col.GetAt(i, out candidate) != 0 || candidate is null)
                    continue;
                string? friendly = null;
                _ = candidate.GetFriendlyName(out friendly);
                chosenSensor = candidate;
                chosenName = friendly;
                break;
            }

            if (chosenSensor is null)
                return false;

            var sink = new SensorEventSink();
            if (chosenSensor.SetEventSink(sink) != 0)
            {
                Marshal.FinalReleaseComObject(chosenSensor);
                return false;
            }

            _subManager = mgr;
            _subSensor = chosenSensor;
            _subSink = sink;
            _subSensorName = chosenName;
            _subApartment = curApt;
            mgr = null;
            chosenSensor = null;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (chosenSensor is not null) try { Marshal.FinalReleaseComObject(chosenSensor); } catch { }
            if (col is not null) try { Marshal.FinalReleaseComObject(col); } catch { }
            if (mgr is not null) try { Marshal.FinalReleaseComObject(mgr); } catch { }
        }
    }

    private static void DetachSubscriptionLocked(out ISensor? sensor, out ISensorManager? manager)
    {
        sensor = _subSensor;
        manager = _subManager;
        _subSensor = null;
        _subManager = null;
        _subSink = null;
        _subSensorName = null;
        _subApartment = null;
    }

    private static void DisposeDetachedComObjects(ISensor? sensor, ISensorManager? manager)
    {
        if (sensor is not null)
        {
            try { _ = sensor.SetEventSink(null); } catch { }
            try { Marshal.FinalReleaseComObject(sensor); } catch { }
        }
        if (manager is not null)
        {
            try { Marshal.FinalReleaseComObject(manager); } catch { }
        }
    }

    private static AmbientLightReading TryReadLuxOneShotFallback()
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

                    if (TryExtractLux(report, out float lux))
                        return new AmbientLightReading(SensorFound: true, HasReading: true, Lux: lux, SensorName: friendly);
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
