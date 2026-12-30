using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

internal static class GpuOverclockController
{
    internal static int GetSafeMaxCoreMhz(string? gpuName)
    {
        if (!string.IsNullOrWhiteSpace(gpuName) &&
            gpuName.IndexOf("RTX 50", StringComparison.OrdinalIgnoreCase) >= 0)
            return 210;

        return 150;
    }

    internal static int GetSafeMaxMemMhz(string? gpuName)
    {
        if (!string.IsNullOrWhiteSpace(gpuName) &&
            gpuName.IndexOf("RTX 50", StringComparison.OrdinalIgnoreCase) >= 0)
            return 500;

        return 300;
    }

    internal static bool IsExtendedOcActive()
        => HardwareSettings.ExperimentalExtendedGpuOc && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.GpuOverclock);

    internal static bool IsUnderclockActive()
        => HardwareSettings.ExperimentalGpuUnderclockEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.GpuUnderclock);

    internal static int GetEffectiveMinCoreMhz()
        => IsUnderclockActive() ? HardMinUnderclockCoreMhz : 0;

    internal static int GetEffectiveMinMemMhz()
        => IsUnderclockActive() ? HardMinUnderclockMemMhz : 0;

    internal static string FormatSignedMhz(int mhz)
        => mhz > 0 ? $"+{mhz}" : mhz.ToString();

    /// <summary>
    /// Разумный экспериментальный предел по серии ноутбучной NVIDIA GPU
    /// (дополнительно ограничивается реальным driverMaxMhz из VBIOS через NVAPI).
    /// </summary>
    internal static int GetExtendedMaxCoreMhz(string? gpuName)
    {
        if (!string.IsNullOrWhiteSpace(gpuName))
        {
            if (gpuName.Contains("RTX 50", StringComparison.OrdinalIgnoreCase))
                return 300;
            if (gpuName.Contains("RTX 40", StringComparison.OrdinalIgnoreCase))
                return 255;
        }
        return 210;
    }

    internal static int GetExtendedMaxMemMhz(string? gpuName)
    {
        if (!string.IsNullOrWhiteSpace(gpuName))
        {
            if (gpuName.Contains("RTX 50", StringComparison.OrdinalIgnoreCase))
                return 1000;
            if (gpuName.Contains("RTX 40", StringComparison.OrdinalIgnoreCase))
                return 800;
        }
        return 600;
    }

    internal static int GetEffectiveMaxCoreMhz(string? gpuName, bool? extendedOverride = null)
        => (extendedOverride ?? IsExtendedOcActive())
            ? GetExtendedMaxCoreMhz(gpuName)
            : GetSafeMaxCoreMhz(gpuName);

    internal static int GetEffectiveMaxMemMhz(string? gpuName, bool? extendedOverride = null)
        => (extendedOverride ?? IsExtendedOcActive())
            ? GetExtendedMaxMemMhz(gpuName)
            : GetSafeMaxMemMhz(gpuName);

    internal static (int CoreMhz, int MemMhz) GetRecommendedGamingOffsets(string? gpuName)
    {
        if (!string.IsNullOrWhiteSpace(gpuName))
        {
            if (gpuName.Contains("RTX 50", StringComparison.OrdinalIgnoreCase))
                return (120, 400);
            if (gpuName.Contains("RTX 40", StringComparison.OrdinalIgnoreCase))
                return (90, 300);
            if (gpuName.Contains("RTX 30", StringComparison.OrdinalIgnoreCase)
                || gpuName.Contains("RTX 20", StringComparison.OrdinalIgnoreCase)
                || gpuName.Contains("GTX", StringComparison.OrdinalIgnoreCase))
                return (60, 200);
        }
        return (90, 300);
    }

    internal static string GetEffectiveGpuName()
        => !string.IsNullOrWhiteSpace(LastKnownGpuName)
            ? LastKnownGpuName
            : HardwareCapabilities.Current.DiscreteGpuName;

    internal const int SafeMaxMemMhz = 300;
    private const int CoreStep = 15;
    private const int MemStep = 25;

    internal static string LastKnownGpuName { get; private set; } = "";
    internal static int LastKnownCoreMhz { get; private set; }
    internal static int LastKnownMemMhz { get; private set; }
    internal static int LastKnownMaxGraphicsClockMhz { get; private set; }
    internal static int LastKnownClockLimitMhz { get; private set; }
    internal static uint LastKnownFpsCap { get; private set; }

    internal static readonly int[] ClockLimitPresetsMhz = [0, 1200, 1500, 1800, 1950, 2100, 2250, 2400, 2550];

    internal static int[] BuildClockLimitPresetsMhz(int maxGraphicsClockMhz)
    {
        if (maxGraphicsClockMhz is < 1200 or > 3600)
            return [.. ClockLimitPresetsMhz];

        var result = new SortedSet<int> { 0 };
        foreach (int anchor in new[] { 1200, 1500, 1800 })
        {
            if (anchor < maxGraphicsClockMhz - 120)
                result.Add(anchor);
        }

        int topStep = (int)Math.Floor(maxGraphicsClockMhz / 150.0) * 150;
        for (int mhz = Math.Max(1950, topStep - 750); mhz <= topStep; mhz += 150)
        {
            if (mhz <= maxGraphicsClockMhz)
                result.Add(mhz);
        }

        if (maxGraphicsClockMhz > topStep && maxGraphicsClockMhz - topStep >= 45)
            result.Add(maxGraphicsClockMhz);

        return [.. result];
    }

    internal static int[] GetEffectiveClockLimitPresetsMhz(int? includeExtraMhz = null)
    {
        if (LastKnownMaxGraphicsClockMhz <= 0)
            TryProbeMaxGraphicsClockIfAwake();

        int[] baseList = BuildClockLimitPresetsMhz(LastKnownMaxGraphicsClockMhz);
        if (includeExtraMhz is int extra && extra > 0 && Array.IndexOf(baseList, extra) < 0)
        {
            var set = new SortedSet<int>(baseList) { ClampGpuClockLimitMhz(extra) };
            return [.. set];
        }
        return baseList;
    }

    internal static bool TryProbeMaxGraphicsClockIfAwake()
    {
        if (!GpuController.HasDiscreteGpu()
            || !GpuController.IsDgpuEnabled()
            || GpuController.IsDgpuCurrentlySleeping())
        {
            return LastKnownMaxGraphicsClockMhz > 0;
        }

        if (DiagnosticsService.IsNvmlPaused())
            return LastKnownMaxGraphicsClockMhz > 0;

        lock (DiagnosticsService.NvmlGate)
        {
            if (DiagnosticsService.IsNvmlPaused())
                return LastKnownMaxGraphicsClockMhz > 0;
            if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                return LastKnownMaxGraphicsClockMhz > 0;

            bool initialized = false;
            try
            {
                if (NvmlInit() != 0)
                    return false;
                initialized = true;

                if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                    return false;

                if (NvmlDeviceGetMaxClockInfo(dev, 0u /* NVML_CLOCK_GRAPHICS */, out uint maxClock) == 0
                    && maxClock is >= 1200 and <= 3600)
                {
                    LastKnownMaxGraphicsClockMhz = (int)maxClock;
                    return true;
                }
            }
            catch
            {
            }
            finally
            {
                if (initialized)
                {
                    try { _ = NvmlShutdown(); } catch { }
                }
            }
        }
        return LastKnownMaxGraphicsClockMhz > 0;
    }

    internal static int ClampGpuClockLimitMhz(int mhz)
        => mhz <= 0 ? 0 : Math.Clamp(mhz, 900, 3600);

    internal static void ClearCachedOffsets()
    {
        LastKnownCoreMhz = 0;
        LastKnownMemMhz = 0;
        LastKnownClockLimitMhz = 0;
    }

    internal static void UpdateCachedClockLimit(int maxClockMhz)
    {
        int clamped = ClampGpuClockLimitMhz(maxClockMhz);
        LastKnownClockLimitMhz = clamped;
        if (clamped > 0)
            PendingClockLimitResetOnWake = false;
    }

    internal static void PrimeOffsetsForTest(int coreMhz, int memMhz)
    {
        LastKnownCoreMhz = coreMhz;
        LastKnownMemMhz = memMhz;
    }

    internal sealed class GpuOcCapabilities
    {
        public string GpuName { get; set; } = "NVIDIA GPU";
        public bool CoreEditable { get; set; }
        public bool MemEditable { get; set; }
        public int CurCoreMhz { get; set; }
        public int CurMemMhz { get; set; }
        public int MinCoreMhz { get; set; }
        public int MinMemMhz { get; set; }
        public int MaxCoreMhz { get; set; }
        public int MaxMemMhz { get; set; }
    }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr QueryInterface(uint id);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    private static extern int NvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceSetGpuLockedClocks")]
    private static extern int NvmlDeviceSetGpuLockedClocks(IntPtr device, uint minGpuClockMHz, uint maxGpuClockMHz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceResetGpuLockedClocks")]
    private static extern int NvmlDeviceResetGpuLockedClocks(IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetMaxClockInfo")]
    private static extern int NvmlDeviceGetMaxClockInfo(IntPtr device, uint clockType, out uint clockMHz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetClockInfo")]
    private static extern int NvmlDeviceGetClockInfo(IntPtr device, uint clockType, out uint clockMHz);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")]
    private static extern int NvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong clocksThrottleReasons);

    private const ulong NvmlThrottleReasonApplicationsClocksSetting = 0x0000000000000002UL;

    internal readonly record struct LiveGpuClockLimitObservation(
        int MagicTrayClockLimitMhz,
        int? ObservedExternalCapMhz,
        int? LiveGraphicsClockMhz);

    /// <summary>
    /// Пассивно считывает состояние потолка частот dGPU: кэшированный лимит MagicTray,
    /// живой флаг внешнего ограничения (например nvidia-smi -lgc) и текущую частоту ядра.
    /// Строго синхронизирован через DiagnosticsService.NvmlGate и IsNvmlPaused() без пробуждения спящей dGPU (D3cold).
    /// </summary>
    internal static LiveGpuClockLimitObservation ReadLiveClockLimitStateIfActive()
    {
        int known = LastKnownClockLimitMhz;
        if (!GpuController.HasDiscreteGpu()
            || !GpuController.IsDgpuEnabled()
            || GpuController.IsDgpuCurrentlySleeping()
            || DiagnosticsService.IsNvmlPaused())
        {
            return new LiveGpuClockLimitObservation(known, null, null);
        }

        lock (DiagnosticsService.NvmlGate)
        {
            if (DiagnosticsService.IsNvmlPaused()
                || GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
            {
                return new LiveGpuClockLimitObservation(known, null, null);
            }

            bool initialized = false;
            try
            {
                if (NvmlInit() != 0)
                    return new LiveGpuClockLimitObservation(known, null, null);
                initialized = true;
                if (NvmlDeviceGetHandleByIndex(0, out IntPtr dev) != 0 || dev == IntPtr.Zero)
                    return new LiveGpuClockLimitObservation(known, null, null);

                int? liveClock = null;
                if (NvmlDeviceGetClockInfo(dev, 0u /* NVML_CLOCK_GRAPHICS */, out uint curMhz) == 0 && curMhz >= 200)
                    liveClock = (int)curMhz;

                // If live graphics clock clearly exceeds MagicTray's cached cap, an external reset (nvidia-smi -rgc) cleared it.
                int effectiveKnown = (known > 0 && liveClock.HasValue && liveClock.Value > known + 60) ? 0 : known;

                int? externalCap = null;
                if (liveClock.HasValue
                    && liveClock.Value >= 400
                    && NvmlDeviceGetCurrentClocksThrottleReasons(dev, out ulong reasons) == 0
                    && (reasons & NvmlThrottleReasonApplicationsClocksSetting) != 0)
                {
                    bool nearMaxBoost = NvmlDeviceGetMaxClockInfo(dev, 0u, out uint maxMhz) == 0
                        && maxMhz >= 1200
                        && liveClock.Value >= maxMhz - 120;
                    if (!nearMaxBoost)
                    {
                        // Round to nearest 15 MHz (NVIDIA GPU Boost clock step).
                        externalCap = (int)Math.Round(liveClock.Value / 15.0) * 15;
                    }
                }

                return new LiveGpuClockLimitObservation(effectiveKnown, externalCap, liveClock);
            }
            catch
            {
                return new LiveGpuClockLimitObservation(known, null, null);
            }
            finally
            {
                if (initialized)
                {
                    try { _ = NvmlShutdown(); } catch { }
                }
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_Initialize();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_Unload();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_EnumPhysicalGPUs([Out] IntPtr[] gpuHandles, out int gpuCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_GPU_GetFullName(IntPtr gpuHandle, StringBuilder name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_GPU_GetPstates20(IntPtr gpuHandle, ref NV_GPU_PERF_PSTATES20_INFO_V1 pstatesInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_GPU_SetPstates20(IntPtr gpuHandle, ref NV_GPU_PERF_PSTATES20_INFO_V1 pstatesInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_CreateSession(out IntPtr hSession);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_DestroySession(IntPtr hSession);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_LoadSettings(IntPtr hSession);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_SaveSettings(IntPtr hSession);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_GetBaseProfile(IntPtr hSession, out IntPtr hProfile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_GetSetting(IntPtr hSession, IntPtr hProfile, uint settingId, byte[] pSetting);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvAPI_DRS_SetSetting(IntPtr hSession, IntPtr hProfile, byte[] pSetting);

    private const uint DrsSettingFrlFpsId = 0x10835002;
    private const int DrsSettingV1Size = 0x3020;
    private const uint DrsSettingV1Version = 0x00013020;
    private const int DrsSettingIdOffset = 0x1004;
    private const int DrsSettingTypeOffset = 0x1008;
    private const int DrsCurrentValueOffset = 0x201C;

    internal static uint ClampGlobalFpsCap(uint fps)
        => fps == 0 ? 0u : Math.Clamp(fps, 20u, 1000u);

    internal static bool TryGetGlobalFpsCap(out uint fps)
    {
        fps = 0;
        bool initialized = false;
        IntPtr session = IntPtr.Zero;
        try
        {
            initialized = InitNvApi(out _);
            if (!initialized) return false;

            var createPtr = QueryInterface(0x0694D52E);
            var destroyPtr = QueryInterface(0xDAD9CFF8);
            var loadPtr = QueryInterface(0x375DBD6B);
            var basePtr = QueryInterface(0xDA8466A0);
            var getPtr = QueryInterface(0x73BF8338);
            if (createPtr == IntPtr.Zero || destroyPtr == IntPtr.Zero || loadPtr == IntPtr.Zero
                || basePtr == IntPtr.Zero || getPtr == IntPtr.Zero)
                return false;

            var create = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_CreateSession>(createPtr);
            var load = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_LoadSettings>(loadPtr);
            var getBase = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_GetBaseProfile>(basePtr);
            var getSetting = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_GetSetting>(getPtr);

            if (create(out session) != 0 || session == IntPtr.Zero) return false;
            if (load(session) != 0) return false;
            if (getBase(session, out IntPtr profile) != 0 || profile == IntPtr.Zero) return false;

            byte[] buf = new byte[DrsSettingV1Size];
            BitConverter.GetBytes(DrsSettingV1Version).CopyTo(buf, 0);
            int st = getSetting(session, profile, DrsSettingFrlFpsId, buf);
            if (st == 0)
            {
                fps = BitConverter.ToUInt32(buf, DrsCurrentValueOffset);
                LastKnownFpsCap = fps;
                return true;
            }
            // -163 = NVAPI_SETTING_NOT_FOUND -> ограничение не задано (0 = Выкл).
            if (st == -163)
            {
                fps = 0;
                LastKnownFpsCap = 0;
                return true;
            }
            return false;
        }
        catch { return false; }
        finally
        {
            if (session != IntPtr.Zero)
            {
                try
                {
                    var destroyPtr = QueryInterface(0xDAD9CFF8);
                    if (destroyPtr != IntPtr.Zero)
                        Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_DestroySession>(destroyPtr)(session);
                }
                catch { }
            }
            if (initialized) UnloadNvApi();
        }
    }

    internal static bool TrySetGlobalFpsCap(uint fps, out int status)
    {
        status = -1;
        uint clamped = ClampGlobalFpsCap(fps);
        bool initialized = false;
        IntPtr session = IntPtr.Zero;
        try
        {
            initialized = InitNvApi(out status);
            if (!initialized) return false;

            var createPtr = QueryInterface(0x0694D52E);
            var destroyPtr = QueryInterface(0xDAD9CFF8);
            var loadPtr = QueryInterface(0x375DBD6B);
            var savePtr = QueryInterface(0xFCBC7E14);
            var basePtr = QueryInterface(0xDA8466A0);
            var setPtr = QueryInterface(0x577DD202);
            if (createPtr == IntPtr.Zero || destroyPtr == IntPtr.Zero || loadPtr == IntPtr.Zero
                || savePtr == IntPtr.Zero || basePtr == IntPtr.Zero || setPtr == IntPtr.Zero)
                return false;

            var create = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_CreateSession>(createPtr);
            var load = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_LoadSettings>(loadPtr);
            var save = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_SaveSettings>(savePtr);
            var getBase = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_GetBaseProfile>(basePtr);
            var setSetting = Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_SetSetting>(setPtr);

            status = create(out session);
            if (status != 0 || session == IntPtr.Zero) return false;
            status = load(session);
            if (status != 0) return false;
            status = getBase(session, out IntPtr profile);
            if (status != 0 || profile == IntPtr.Zero) return false;

            byte[] buf = new byte[DrsSettingV1Size];
            BitConverter.GetBytes(DrsSettingV1Version).CopyTo(buf, 0);
            BitConverter.GetBytes(DrsSettingFrlFpsId).CopyTo(buf, DrsSettingIdOffset);
            BitConverter.GetBytes(0u).CopyTo(buf, DrsSettingTypeOffset); // NVDRS_DWORD_TYPE
            BitConverter.GetBytes(clamped).CopyTo(buf, DrsCurrentValueOffset);

            status = setSetting(session, profile, buf);
            if (status != 0) return false;
            status = save(session);
            if (status == 0)
                LastKnownFpsCap = clamped;
            return status == 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("NVAPI TrySetGlobalFpsCap failed", ex);
            return false;
        }
        finally
        {
            if (session != IntPtr.Zero)
            {
                try
                {
                    var destroyPtr = QueryInterface(0xDAD9CFF8);
                    if (destroyPtr != IntPtr.Zero)
                        Marshal.GetDelegateForFunctionPointer<NvAPI_DRS_DestroySession>(destroyPtr)(session);
                }
                catch { }
            }
            if (initialized) UnloadNvApi();
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NV_GPU_PERF_PSTATES20_PARAM_DELTA
    {
        public int value;
        public int min;
        public int max;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NV_GPU_PSTATE20_CLOCK_ENTRY_V1
    {
        public uint domainId;
        public uint typeId;
        public uint bIsEditable;
        public NV_GPU_PERF_PSTATES20_PARAM_DELTA freqDelta_kHz;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)]
        public uint[] data;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1
    {
        public uint domainId;
        public uint bIsEditable;
        public uint volt_uV;
        public NV_GPU_PERF_PSTATES20_PARAM_DELTA voltDelta_uV;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NV_GPU_PSTATE20_INFO
    {
        public uint pstateId;
        public uint bIsEditable;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public NV_GPU_PSTATE20_CLOCK_ENTRY_V1[] clocks;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[] baseVoltages;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct NV_GPU_PERF_PSTATES20_INFO_V1
    {
        public uint version;
        public uint bIsEditable;
        public uint numPstates;
        public uint numClocks;
        public uint numBaseVoltages;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public NV_GPU_PSTATE20_INFO[] pstates;
    }

    private static NV_GPU_PERF_PSTATES20_INFO_V1 CreateEmptyInfo()
    {
        var info = new NV_GPU_PERF_PSTATES20_INFO_V1
        {
            pstates = new NV_GPU_PSTATE20_INFO[16]
        };
        for (int i = 0; i < 16; i++)
        {
            info.pstates[i].clocks = new NV_GPU_PSTATE20_CLOCK_ENTRY_V1[8];
            for (int c = 0; c < 8; c++)
                info.pstates[i].clocks[c].data = new uint[5];
            info.pstates[i].baseVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4];
        }
        info.version = (uint)(Marshal.SizeOf<NV_GPU_PERF_PSTATES20_INFO_V1>() | (1 << 16));
        return info;
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool InitNvApi(out int status)
    {
        status = -1;
        try
        {
            var initPtr = QueryInterface(0x0150E828);
            if (initPtr == IntPtr.Zero)
                return false;

            var init = Marshal.GetDelegateForFunctionPointer<NvAPI_Initialize>(initPtr);
            status = init();
            return status == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void UnloadNvApi()
    {
        try
        {
            var unloadPtr = QueryInterface(0xD22BDD7E);
            if (unloadPtr != IntPtr.Zero)
            {
                var unload = Marshal.GetDelegateForFunctionPointer<NvAPI_Unload>(unloadPtr);
                _ = unload();
            }
        }
        catch { }
    }

    private static void WakeNvidiaGpu()
    {
        try
        {
            string smiPath = System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!System.IO.File.Exists(smiPath)) smiPath = "nvidia-smi.exe";

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = smiPath,
                Arguments = "-L",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            proc?.WaitForExit(3000);
            System.Threading.Thread.Sleep(300);
        }
        catch { }
    }

    private static bool TryReadCapabilitiesInSession(out IntPtr handle, out GpuOcCapabilities caps, out int status)
    {
        handle = IntPtr.Zero;
        caps = new GpuOcCapabilities();
        status = -1;

        try
        {
            var enumPtr = QueryInterface(0xE5AC921F);
            var getPtr = QueryInterface(0x6FF81213);
            if (enumPtr == IntPtr.Zero || getPtr == IntPtr.Zero)
                return false;

            var enumGpus = Marshal.GetDelegateForFunctionPointer<NvAPI_EnumPhysicalGPUs>(enumPtr);
            var handles = new IntPtr[64];
            status = enumGpus(handles, out int count);
            if (status != 0 || count <= 0)
                return false;

            handle = handles[0];

            var namePtr = QueryInterface(0xCEEE8E9F);
            if (namePtr != IntPtr.Zero)
            {
                var getName = Marshal.GetDelegateForFunctionPointer<NvAPI_GPU_GetFullName>(namePtr);
                var sb = new StringBuilder(64);
                if (getName(handle, sb) == 0 && sb.Length > 0)
                    caps.GpuName = sb.ToString();
            }

            var getPstates = Marshal.GetDelegateForFunctionPointer<NvAPI_GPU_GetPstates20>(getPtr);
            var info = CreateEmptyInfo();
            status = getPstates(handle, ref info);
            if (status != 0)
                return false;

            bool globalEditable = info.bIsEditable != 0;
            for (int i = 0; i < info.numPstates; i++)
            {
                var ps = info.pstates[i];
                if (ps.pstateId != 0) continue;

                bool p0Editable = globalEditable && ps.bIsEditable != 0;
                for (int c = 0; c < info.numClocks; c++)
                {
                    var clk = ps.clocks[c];
                    int curMhz = clk.freqDelta_kHz.value / 1000;
                    int driverMinMhz = Math.Min(0, clk.freqDelta_kHz.min / 1000);
                    int driverMaxMhz = Math.Max(0, clk.freqDelta_kHz.max / 1000);
                    bool domEditable = p0Editable && clk.bIsEditable != 0;

                    if (clk.domainId == 0)
                    {
                        caps.CurCoreMhz = curMhz;
                        caps.MinCoreMhz = Math.Max(GetEffectiveMinCoreMhz(), driverMinMhz);
                        caps.MaxCoreMhz = Math.Min(GetEffectiveMaxCoreMhz(caps.GpuName), driverMaxMhz);
                        caps.CoreEditable = domEditable && (caps.MaxCoreMhz >= CoreStep || caps.MinCoreMhz <= -CoreStep);
                    }
                    else if (clk.domainId == 4)
                    {
                        caps.CurMemMhz = curMhz;
                        caps.MinMemMhz = Math.Max(GetEffectiveMinMemMhz(), driverMinMhz);
                        caps.MaxMemMhz = Math.Min(GetEffectiveMaxMemMhz(caps.GpuName), driverMaxMhz);
                        caps.MemEditable = domEditable && (caps.MaxMemMhz >= MemStep || caps.MinMemMhz <= -MemStep);
                    }
                }
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    internal static bool TryGetCapabilities(out GpuOcCapabilities caps)
    {
        caps = new GpuOcCapabilities();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt == 1)
            {
                if (!GpuController.IsDgpuEnabled())
                    break;
                WakeNvidiaGpu();
            }

            bool initialized = false;
            try
            {
                initialized = InitNvApi(out int st);
                if (initialized && TryReadCapabilitiesInSession(out _, out var readCaps, out st))
                {
                    caps = readCaps;
                    LastKnownGpuName = readCaps.GpuName;
                    LastKnownCoreMhz = readCaps.CoreEditable ? Math.Clamp(readCaps.CurCoreMhz, readCaps.MinCoreMhz, readCaps.MaxCoreMhz) : 0;
                    LastKnownMemMhz = readCaps.MemEditable ? Math.Clamp(readCaps.CurMemMhz, readCaps.MinMemMhz, readCaps.MaxMemMhz) : 0;
                    return true;
                }
                AppLog.Info($"NVAPI TryGetCapabilities attempt {attempt + 1} failed: status={st}");
            }
            catch (Exception ex)
            {
                AppLog.Error($"NVAPI TryGetCapabilities attempt {attempt + 1} error", ex);
            }
            finally
            {
                if (initialized) UnloadNvApi();
            }
        }
        return false;
    }

    internal static bool TrySetOffsetsDirect(int coreMhz, int memMhz, out int status)
    {
        status = -1;
        if (!IsSafeOffsetRequest(coreMhz, memMhz))
        {
            AppLog.Error($"NVAPI TrySetOffsetsDirect rejected out-of-range offsets: core={coreMhz}, mem={memMhz}");
            status = 2;
            return false;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt == 1)
            {
                if (!GpuController.IsDgpuEnabled())
                    break;
                WakeNvidiaGpu();
            }

            bool initialized = false;
            try
            {
                initialized = InitNvApi(out status);
                if (!initialized)
                {
                    AppLog.Info($"NVAPI Init attempt {attempt + 1} failed: status={status}");
                    continue;
                }

                if (!TryReadCapabilitiesInSession(out var handle, out var caps, out status))
                {
                    AppLog.Info($"NVAPI ReadCaps attempt {attempt + 1} failed: status={status}");
                    continue;
                }

                int clampedCore = caps.CoreEditable ? Math.Clamp(coreMhz, caps.MinCoreMhz, caps.MaxCoreMhz) : 0;
                int clampedMem = caps.MemEditable ? Math.Clamp(memMhz, caps.MinMemMhz, caps.MaxMemMhz) : 0;

                var setPtr = QueryInterface(0x0F4DAE6B);
                if (setPtr == IntPtr.Zero)
                {
                    status = -1;
                    continue;
                }

                var setPstates = Marshal.GetDelegateForFunctionPointer<NvAPI_GPU_SetPstates20>(setPtr);
                var info = CreateEmptyInfo();
                info.numPstates = 1;
                info.numBaseVoltages = 0;
                info.pstates[0].pstateId = 0;

                uint idx = 0;
                if (caps.CoreEditable)
                {
                    info.pstates[0].clocks[idx].domainId = 0;
                    info.pstates[0].clocks[idx].typeId = 0;
                    info.pstates[0].clocks[idx].freqDelta_kHz.value = clampedCore * 1000;
                    idx++;
                }
                if (caps.MemEditable)
                {
                    info.pstates[0].clocks[idx].domainId = 4;
                    info.pstates[0].clocks[idx].typeId = 0;
                    info.pstates[0].clocks[idx].freqDelta_kHz.value = clampedMem * 1000;
                    idx++;
                }

                if (idx == 0)
                {
                    status = -104; // Not supported / locked
                    return false;
                }

                info.numClocks = idx;
                status = setPstates(handle, ref info);
                if (status == 0)
                {
                    LastKnownCoreMhz = clampedCore;
                    LastKnownMemMhz = clampedMem;
                    AppLog.Info($"NVAPI SetPstates20(+{clampedCore}, +{clampedMem} MHz): OK");
                    return true;
                }

                AppLog.Info($"NVAPI SetPstates20({clampedCore}, {clampedMem}) attempt {attempt + 1} failed: status={status}");
            }
            catch (Exception ex)
            {
                AppLog.Error($"NVAPI TrySetOffsetsDirect attempt {attempt + 1} error", ex);
            }
            finally
            {
                if (initialized) UnloadNvApi();
            }
        }
        return false;
    }

    /// <summary>
    /// Читает фактические сдвиги частот из NVAPI ТОЛЬКО если dGPU уже активна (D0).
    /// Если видеокарта спит в D3cold или отключена, немедленно возвращает false и НЕ будит её.
    /// </summary>
    internal static bool TryReadLiveOffsetsIfActive(out int coreMhz, out int memMhz)
    {
        coreMhz = 0;
        memMhz = 0;
        if (!GpuController.HasDiscreteGpu()
            || GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
            return false;

        bool initialized = false;
        try
        {
            initialized = InitNvApi(out _);
            if (!initialized || !TryReadCapabilitiesInSession(out _, out var caps, out _))
                return false;

            coreMhz = caps.CoreEditable ? Math.Clamp(caps.CurCoreMhz, caps.MinCoreMhz, caps.MaxCoreMhz) : 0;
            memMhz = caps.MemEditable ? Math.Clamp(caps.CurMemMhz, caps.MinMemMhz, caps.MaxMemMhz) : 0;
            LastKnownGpuName = caps.GpuName;
            LastKnownCoreMhz = coreMhz;
            LastKnownMemMhz = memMhz;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (initialized) UnloadNvApi();
        }
    }
    internal static bool PendingOcResetOnWake { get; private set; }
    internal static bool PendingClockLimitResetOnWake { get; private set; }

    internal static void MarkPendingOcResetOnWake() => PendingOcResetOnWake = true;

    internal static void ClearPendingOcResetOnWake() => PendingOcResetOnWake = false;

    internal static void MarkPendingClockLimitResetOnWake() => PendingClockLimitResetOnWake = true;

    internal static void ClearPendingClockLimitResetOnWake() => PendingClockLimitResetOnWake = false;

    internal static bool FlushPendingOcResetIfAwake()
    {
        if (!PendingOcResetOnWake && !PendingClockLimitResetOnWake)
            return false;
        if (!GpuController.HasDiscreteGpu() || !GpuController.IsDgpuEnabled() || GpuController.IsDgpuCurrentlySleeping())
            return false;

        bool anyOk = false;
        if (PendingOcResetOnWake)
        {
            bool ocOk = PrivilegedHardware.TryRunGpuOcTaskSync(0, 0, Elevation.Never)
                || (IsAdministrator() && TrySetOffsetsDirect(0, 0, out _));
            if (ocOk)
            {
                PendingOcResetOnWake = false;
                UpdateCachedOffsets(0, 0);
                anyOk = true;
            }
        }

        if (PendingClockLimitResetOnWake)
        {
            bool limOk = PrivilegedHardware.TryRunGpuClockLimitTaskSync(0, Elevation.Never)
                || (IsAdministrator() && TrySetGpuClockLimitDirect(0, out _));
            if (limOk)
            {
                PendingClockLimitResetOnWake = false;
                UpdateCachedClockLimit(0);
                anyOk = true;
            }
        }
        return anyOk;
    }

    internal static void UpdateCachedOffsets(int coreMhz, int memMhz)
    {
        LastKnownCoreMhz = coreMhz;
        LastKnownMemMhz = memMhz;
        if (coreMhz != 0 || memMhz != 0)
            PendingOcResetOnWake = false;
    }

    internal const int HardMinUnderclockCoreMhz = -300;
    internal const int HardMinUnderclockMemMhz = -500;
    internal const int HardMaxCoreMhz = 300;
    internal const int HardMaxMemMhz = 1000;

    internal static void ClampBackToSafeIfActive()
    {
        string gpuName = GetEffectiveGpuName();
        int safeCore = GetSafeMaxCoreMhz(gpuName);
        int safeMem = GetSafeMaxMemMhz(gpuName);
        int minCore = GetEffectiveMinCoreMhz();
        int minMem = GetEffectiveMinMemMhz();
        if (LastKnownCoreMhz >= minCore && LastKnownCoreMhz <= safeCore
            && LastKnownMemMhz >= minMem && LastKnownMemMhz <= safeMem)
            return;

        if (GpuController.IsDgpuEnabled())
        {
            if (TrySetOffsetsWithElevation(Math.Clamp(LastKnownCoreMhz, minCore, safeCore), Math.Clamp(LastKnownMemMhz, minMem, safeMem), out _))
                return;
        }
        MarkPendingOcResetOnWake();
        UpdateCachedOffsets(0, 0);
    }

    internal static bool IsSafeOffsetRequest(int coreMhz, int memMhz)
    {
        int minCore = GetEffectiveMinCoreMhz();
        int minMem = GetEffectiveMinMemMhz();
        return coreMhz >= minCore && coreMhz <= HardMaxCoreMhz
            && memMhz >= minMem && memMhz <= HardMaxMemMhz;
    }

    internal static bool TrySetOffsetsWithElevation(int coreMhz, int memMhz, out int status)
    {
        if (IsAdministrator())
            return TrySetOffsetsDirect(coreMhz, memMhz, out status);

        if (PrivilegedHardware.TryRunGpuOcTaskSync(coreMhz, memMhz, Elevation.Never))
        {
            UpdateCachedOffsets(coreMhz, memMhz);
            status = 0;
            return true;
        }

        status = -1;
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return false;

            string extraFlags = SafeModeService.IsSafeMode
                ? $" {SafeModeService.SafeModeArg}"
                : string.Empty;
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = AppPaths.AppendPortableArg($"--set-gpu-oc {coreMhz},{memMhz}{extraFlags}"),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            proc.WaitForExit(15000);
            status = proc.ExitCode;
            if (status == 0)
            {
                PrivilegedHardware.ResetElevationDeclined();
                UpdateCachedOffsets(coreMhz, memMhz);
            }
            return status == 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            PrivilegedHardware.NoteElevationDeclined();
            status = 1223; // Пользователь отменил UAC
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static int RunCli(string value)
    {
        var parts = (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], out int core)
            || !int.TryParse(parts[1], out int mem)
            || !IsSafeOffsetRequest(core, mem))
            return 2;

        return TrySetOffsetsDirect(core, mem, out int status) ? 0 : (status == 0 ? 1 : status);
    }

    internal static bool TrySetGpuClockLimitDirect(int maxClockMhz, out int status)
    {
        status = -1;
        int clamped = ClampGpuClockLimitMhz(maxClockMhz);
        lock (DiagnosticsService.NvmlGate)
        {
            bool initialized = false;
            try
            {
                status = NvmlInit();
                if (status != 0)
                    return false;
                initialized = true;

                status = NvmlDeviceGetHandleByIndex(0, out IntPtr dev);
                if (status != 0 || dev == IntPtr.Zero)
                    return false;

                status = clamped == 0
                    ? NvmlDeviceResetGpuLockedClocks(dev)
                    : NvmlDeviceSetGpuLockedClocks(dev, 0u, (uint)clamped);

                if (status == 0)
                {
                    UpdateCachedClockLimit(clamped);
                    AppLog.Info(clamped == 0
                        ? "NVML ResetGpuLockedClocks: OK"
                        : $"NVML SetGpuLockedClocks(0, {clamped} MHz): OK");
                    return true;
                }

                AppLog.Info($"NVML GPU clock limit ({clamped} MHz) failed: status={status}");
                return false;
            }
            catch (Exception ex)
            {
                AppLog.Error($"NVML TrySetGpuClockLimitDirect({clamped}) error", ex);
                return false;
            }
            finally
            {
                if (initialized)
                {
                    try { _ = NvmlShutdown(); } catch { }
                }
            }
        }
    }

    internal static bool TrySetGpuClockLimitWithElevation(int maxClockMhz, out int status)
    {
        int clamped = ClampGpuClockLimitMhz(maxClockMhz);
        if (IsAdministrator())
            return TrySetGpuClockLimitDirect(clamped, out status);

        if (PrivilegedHardware.TryRunGpuClockLimitTaskSync(clamped, Elevation.Never))
        {
            UpdateCachedClockLimit(clamped);
            status = 0;
            return true;
        }

        status = -1;
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return false;

            string extraFlags = SafeModeService.IsSafeMode
                ? $" {SafeModeService.SafeModeArg}"
                : string.Empty;
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = AppPaths.AppendPortableArg($"--set-gpu-clock-limit {clamped}{extraFlags}"),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return false;

            proc.WaitForExit(15000);
            status = proc.ExitCode;
            if (status == 0)
            {
                PrivilegedHardware.ResetElevationDeclined();
                UpdateCachedClockLimit(clamped);
            }
            return status == 0;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            PrivilegedHardware.NoteElevationDeclined();
            status = 1223;
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static int RunClockLimitCli(string? value)
    {
        if (!int.TryParse((value ?? "").Trim(), out int maxMhz))
            return 2;

        return TrySetGpuClockLimitDirect(maxMhz, out int status) ? 0 : (status == 0 ? 1 : status);
    }

    internal static Form BuildDialogForTest()
    {
        var mockCaps = new GpuOcCapabilities
        {
            GpuName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            CoreEditable = true,
            MemEditable = true,
            CurCoreMhz = 90,
            CurMemMhz = 300,
            MinCoreMhz = -300,
            MinMemMhz = -500,
            MaxCoreMhz = 150,
            MaxMemMhz = 300
        };
        return BuildDialogCore(mockCaps, mockFpsSupported: true);
    }

    internal static void ShowDialog()
    {
        FlushPendingOcResetIfAwake();
        if (!TryGetCapabilities(out var caps))
        {
            MessageBox.Show(
                L.T("Не удалось подключиться к NVIDIA GPU через NVAPI.\nУбедитесь, что дискретная видеокарта включена.",
                    "Could not connect to NVIDIA GPU via NVAPI.\nMake sure the discrete GPU is enabled.",
                    "无法通过 NVAPI 连接到 NVIDIA 显卡。\n请确保独立显卡已启用。"),
                "MagicTray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        using var form = BuildDialogCore(caps, mockFpsSupported: null);
        form.ShowDialog();
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form BuildDialogCore(GpuOcCapabilities caps, bool? mockFpsSupported)
    {

        bool anyEditable = caps.CoreEditable || caps.MemEditable;
        int curCore = caps.CoreEditable ? Math.Clamp(caps.CurCoreMhz, caps.MinCoreMhz, caps.MaxCoreMhz) : 0;
        int curMem = caps.MemEditable ? Math.Clamp(caps.CurMemMhz, caps.MinMemMhz, caps.MaxMemMhz) : 0;

        var form = new Form
        {
            Text = L.T("Безопасный разгон NVIDIA GPU", "Safe NVIDIA GPU Overclock", "NVIDIA 显卡安全超频"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };

        var lblGpu = new Label
        {
            Text = caps.GpuName,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var coreHeaderPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 2)
        };

        var lblCorePrefix = new Label
        {
            Text = caps.CoreEditable
                ? L.T("Частота ядра (Core): ", "Core clock offset: ", "核心频率偏移：")
                : L.T("Частота ядра (Core): заблокировано в VBIOS", "Core clock: locked by VBIOS", "核心频率：已被 VBIOS 锁定"),
            AutoSize = true,
            Margin = new Padding(0)
        };
        var lblCoreVal = new Label
        {
            AutoSize = true,
            Visible = caps.CoreEditable,
            Margin = new Padding(0)
        };
        var lblCoreMax = new Label
        {
            Text = L.T($" (макс. +{caps.MaxCoreMhz})", $" (max +{caps.MaxCoreMhz})", $"（上限 +{caps.MaxCoreMhz}）"),
            AutoSize = true,
            Visible = caps.CoreEditable,
            Margin = new Padding(0)
        };

        coreHeaderPanel.Controls.Add(lblCorePrefix);
        coreHeaderPanel.Controls.Add(lblCoreVal);
        coreHeaderPanel.Controls.Add(lblCoreMax);

        var trkCore = new TrackBar
        {
            Minimum = caps.CoreEditable ? caps.MinCoreMhz / CoreStep : 0,
            Maximum = caps.CoreEditable ? caps.MaxCoreMhz / CoreStep : 0,
            Value = caps.CoreEditable ? curCore / CoreStep : 0,
            Enabled = caps.CoreEditable,
            TickFrequency = 1,
            Width = ThemePalette.Scale(form, 390),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };

        var lblCoreWarn = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 390), 0),
            Visible = false,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        int maxCoreLimit = Math.Max(CoreStep, caps.MaxCoreMhz);
        int greenMax = maxCoreLimit >= 200 ? 165 : 120;
        int warnThreshold = maxCoreLimit;

        void UpdateCoreUi(int mhz)
        {
            if (!caps.CoreEditable) return;

            lblCoreVal.Text = L.T($"{FormatSignedMhz(mhz)} МГц", $"{FormatSignedMhz(mhz)} MHz", $"{FormatSignedMhz(mhz)} MHz");
            if (mhz < 0)
            {
                lblCoreVal.ForeColor = ThemePalette.SuccessColor;
                lblCoreVal.Font = ThemePalette.BoldFont;
                lblCoreWarn.Visible = false;
            }
            else if (mhz == 0)
            {
                lblCoreVal.ForeColor = ThemePalette.Current.Foreground;
                lblCoreVal.Font = ThemePalette.BaseFont;
                lblCoreWarn.Visible = false;
            }
            else if (mhz <= greenMax)
            {
                lblCoreVal.ForeColor = ThemePalette.SuccessColor;
                lblCoreVal.Font = ThemePalette.BoldFont;
                lblCoreWarn.Visible = false;
            }
            else if (mhz < warnThreshold)
            {
                lblCoreVal.ForeColor = ThemePalette.WarningColor;
                lblCoreVal.Font = ThemePalette.BoldFont;
                lblCoreWarn.ForeColor = ThemePalette.WarningColor;
                lblCoreWarn.Font = ThemePalette.BaseFont;
                lblCoreWarn.Text = L.T(
                    "Повышенный сдвиг: возможна нестабильность в тяжёлых играх.",
                    "High offset: may be unstable in demanding games.",
                    "较高偏移：在大型游戏中可能出现不稳定。");
                lblCoreWarn.Visible = true;
            }
            else
            {
                lblCoreVal.ForeColor = ThemePalette.DangerColor;
                lblCoreVal.Font = ThemePalette.BoldFont;
                lblCoreWarn.ForeColor = ThemePalette.DangerColor;
                lblCoreWarn.Font = ThemePalette.BoldFont;
                lblCoreWarn.Text = L.T(
                    "Внимание: нестабильное значение — высокий риск вылета игр или сброса драйвера!",
                    "Warning: unstable offset — high risk of game crashes or GPU driver reset!",
                    "警告：不稳定数值——可能导致游戏崩溃或显卡驱动重置！");
                lblCoreWarn.Visible = true;
            }
        }
        UpdateCoreUi(curCore);
        trkCore.ValueChanged += (_, _) => UpdateCoreUi(trkCore.Value * CoreStep);
        var lblMem = new Label
        {
            Text = caps.MemEditable
                ? FormatMem(curMem, caps.MaxMemMhz)
                : L.T("Частота памяти (Memory): заблокировано в VBIOS", "Memory clock: locked by VBIOS", "显存频率：已被 VBIOS 锁定"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 2)
        };
        var trkMem = new TrackBar
        {
            Minimum = caps.MemEditable ? caps.MinMemMhz / MemStep : 0,
            Maximum = caps.MemEditable ? caps.MaxMemMhz / MemStep : 0,
            Value = caps.MemEditable ? curMem / MemStep : 0,
            Enabled = caps.MemEditable,
            TickFrequency = 1,
            Width = ThemePalette.Scale(form, 390),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        trkMem.ValueChanged += (_, _) => lblMem.Text = FormatMem(trkMem.Value * MemStep, caps.MaxMemMhz);

        // --- Глобальный лимит FPS (NVAPI DRS) ---
        uint curFpsCap = 0;
        bool fpsSupported = mockFpsSupported ?? TryGetGlobalFpsCap(out curFpsCap);
        uint[] fpsPresets = [0, 60, 90, 120, 144, 165];
        var fpsPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 8),
            Visible = fpsSupported
        };
        var lblFps = new Label
        {
            Text = L.T("Глобальный лимит FPS (NVIDIA):", "Global FPS limit (NVIDIA):", "全局 FPS 上限 (NVIDIA)："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0)
        };
        var cmbFps = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        int selectedFpsIdx = 0;
        for (int i = 0; i < fpsPresets.Length; i++)
        {
            uint val = fpsPresets[i];
            cmbFps.Items.Add(val == 0 ? L.T("Выкл (без лимита)", "Off (unlimited)", "关闭（无限制）") : $"{val} FPS");
            if (val == curFpsCap) selectedFpsIdx = i;
        }
        if (curFpsCap > 0 && !fpsPresets.Contains(curFpsCap))
        {
            cmbFps.Items.Add($"{curFpsCap} FPS");
            selectedFpsIdx = cmbFps.Items.Count - 1;
        }
        cmbFps.Width = ThemePalette.MeasureComboWidth(cmbFps, form, 145);
        cmbFps.SelectedIndex = selectedFpsIdx;
        var btnFpsApply = new Button
        {
            Text = L.T("Задать FPS", "Set FPS", "应用 FPS"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        btnFpsApply.Click += (_, _) =>
        {
            uint chosen = cmbFps.SelectedIndex < fpsPresets.Length ? fpsPresets[cmbFps.SelectedIndex] : curFpsCap;
            if (TrySetGlobalFpsCap(chosen, out int st))
            {
                ExtendedTools.Notify(chosen == 0
                    ? L.T("Глобальный лимит FPS NVIDIA отключён.", "NVIDIA global FPS limit disabled.", "已关闭 NVIDIA 全局 FPS 上限。")
                    : L.T($"Глобальный лимит FPS NVIDIA: {chosen} FPS.", $"NVIDIA global FPS limit: {chosen} FPS.", $"NVIDIA 全局 FPS 上限：{chosen} FPS。"));
            }
            else
            {
                MessageBox.Show(
                    L.T($"Не удалось применить лимит FPS (код NVAPI: {st}).", $"Failed to set FPS limit (NVAPI status: {st}).", $"无法应用 FPS 上限（NVAPI 状态码：{st}）。"),
                    "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        fpsPanel.Controls.AddRange([lblFps, cmbFps, btnFpsApply]);

        var lblFpsFgWarning = new Label
        {
            Text = L.T(
                "⚠ Не используйте лимит FPS при включённой генерации кадров (DLSS FG / FSR FG / Lossless Scaling) — это ломает плавность и сильно повышает задержку.",
                "⚠ Do not use an FPS cap with Frame Generation enabled (DLSS FG / FSR FG / Lossless Scaling) — it breaks frame pacing and adds heavy latency.",
                "⚠ 开启帧生成（DLSS FG / FSR FG / Lossless Scaling）时请勿使用 FPS 上限，否则会破坏帧节奏并大幅增加延迟。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 520), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8),
            Visible = fpsSupported
        };

        // --- Потолок частоты ядра GPU (NVML Clock Limit) ---
        var clockLimitPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 10)
        };
        var lblClockLimit = new Label
        {
            Text = L.T("Макс. частота ядра GPU (потолок):", "Max GPU core clock (cap):", "GPU 核心最高频率上限："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0)
        };
        var clockLimitPresets = GetEffectiveClockLimitPresetsMhz(LastKnownClockLimitMhz > 0 ? LastKnownClockLimitMhz : null);
        var cmbClockLimit = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        int curClockCap = LastKnownClockLimitMhz;
        int selectedClockIdx = 0;
        for (int i = 0; i < clockLimitPresets.Length; i++)
        {
            int val = clockLimitPresets[i];
            cmbClockLimit.Items.Add(val == 0
                ? L.T("Авто (без потолка)", "Auto (unlimited)", "自动（无上限）")
                : $"≤ {val} {L.T("МГц", "MHz", "MHz")}");
            if (val == curClockCap)
                selectedClockIdx = i;
        }
        cmbClockLimit.Width = ThemePalette.MeasureComboWidth(cmbClockLimit, form, 165);
        cmbClockLimit.SelectedIndex = selectedClockIdx;

        void SyncClockCapState()
        {
            bool capActive = cmbClockLimit.SelectedIndex > 0;
            if (capActive && caps.CoreEditable && trkCore.Value != 0)
                trkCore.Value = 0;
            trkCore.Enabled = caps.CoreEditable && !capActive;
            if (capActive)
            {
                int capVal = cmbClockLimit.SelectedIndex < clockLimitPresets.Length ? clockLimitPresets[cmbClockLimit.SelectedIndex] : 0;
                lblCoreVal.ForeColor = ThemePalette.Current.MutedForeground;
                lblCoreVal.Font = ThemePalette.BaseFont;
                lblCoreWarn.ForeColor = ThemePalette.Current.MutedForeground;
                lblCoreWarn.Font = ThemePalette.SmallFont;
                lblCoreWarn.Text = L.T(
                    $"Разгон ядра отключён: активен потолок частоты ядра ≤ {capVal} МГц.",
                    $"Core offset disabled while max core clock cap (≤ {capVal} MHz) is selected.",
                    $"已选择核心最高频率上限 (≤ {capVal} MHz)，核心超频偏移已禁用。");
                lblCoreWarn.Visible = true;
            }
            else
            {
                UpdateCoreUi(trkCore.Value * CoreStep);
            }
        }
        cmbClockLimit.SelectedIndexChanged += (_, _) => SyncClockCapState();
        SyncClockCapState();
        var btnClockLimitApply = new Button
        {
            Text = L.T("Задать МГц", "Set MHz", "应用上限"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        btnClockLimitApply.Click += (_, _) =>
        {
            int chosenMhz = cmbClockLimit.SelectedIndex >= 0 && cmbClockLimit.SelectedIndex < clockLimitPresets.Length
                ? clockLimitPresets[cmbClockLimit.SelectedIndex]
                : 0;
            if (TrySetGpuClockLimitWithElevation(chosenMhz, out int st))
            {
                ExtendedTools.Notify(chosenMhz == 0
                    ? L.T("Потолок частоты ядра dGPU снят.", "dGPU core clock limit cleared.", "已取消独立显卡核心频率上限。")
                    : L.T($"Потолок частоты ядра dGPU: до {chosenMhz} МГц.", $"dGPU core clock limit: up to {chosenMhz} MHz.", $"独立显卡核心频率上限：{chosenMhz} MHz。"));
            }
            else if (st != 1223)
            {
                MessageBox.Show(
                    L.T($"Не удалось задать потолок частоты (код NVML: {st}).", $"Failed to set GPU clock limit (NVML status: {st}).", $"无法设置核心频率上限（NVML 状态码：{st}）。"),
                    "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        clockLimitPanel.Controls.AddRange([lblClockLimit, cmbClockLimit, btnClockLimitApply]);

        var infoBox = new Panel
        {
            Tag = "card",
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = ThemePalette.ScalePadding(form, 12, 10, 12, 10),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 12)
        };

        var infoFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card"
        };
        infoFlow.Controls.Add(new Label
        {
            Text = L.T("О функции и рисках", "About & Risks", "说明与风险"),
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        });

        var lblInfo = new Label
        {
            Text = anyEditable
                ? L.T(
                    "• Что делает: сдвигает частоты ядра и памяти в игровом режиме P0 через NVIDIA NVAPI (аналог Hunter Camp).\n" +
                    "• Безопасность: напряжение не повышается, лимиты мощности и температуры VBIOS сохраняются. После перезагрузки Windows частоты всегда сбрасываются в 0 / 0.\n" +
                    "• Риски: при завышенных значениях возможны артефакты или вылет игры/драйвера — просто снизьте сдвиг или нажмите «Сбросить».\n" +
                    "• Совместимость: не используйте одновременно с кривой частот MSI Afterburner. Для применения требуются права администратора.\n" +
                    $"• Совет: для макс. мощности включите режим HUNTER. При нагреве не обязательно полностью отключать Turbo Boost CPU (это может снизить стабильность кадров в играх) — лучше ограничить процессор в Пульте MagicTray (режим «Игровой ≤{GpuController.CurrentGamingCapGhzLabel} ГГц» или «Мягкий / Efficient») либо задать лимит мощности/температуры через ThrottleStop / Intel XTU (для Intel) или Universal x86 Tuning Utility / UXTU (для AMD Ryzen).",
                    "• What it does: shifts P0 Core/Memory boost clocks via NVIDIA NVAPI (similar to Hunter Camp).\n" +
                    "• Safety: voltage is untouched; VBIOS power/thermal limits remain active. Clocks always reset to 0 / 0 on Windows reboot.\n" +
                    "• Risks: unstable offsets may cause artifacts or game/driver crashes — lower the offset or click Reset.\n" +
                    "• Compatibility: avoid using alongside MSI Afterburner VF-curve. Administrator rights are required to apply.\n" +
                    $"• Tip: enable HUNTER mode for max power limit. If temps run high, you don't need to fully disable CPU Turbo Boost (which can hurt 1% low FPS) — instead limit the CPU in MagicTray Control Deck (\"Gaming ≤{GpuController.CurrentGamingCapGhzLabel} GHz\" or \"Efficient\") or set power/thermal limits via ThrottleStop / Intel XTU (Intel) or Universal x86 Tuning Utility / UXTU (AMD Ryzen).",
                    "• 作用：通过 NVIDIA NVAPI 调整 P0 游戏状态的核心与显存频率（类似 Hunter Camp）。\n" +
                    "• 安全性：不提高电压，保留 VBIOS 功耗与温度限制。重启 Windows 后自动恢复默认 (0 / 0)。\n" +
                    "• 风险：频率过高可能导致画面花屏或游戏/驱动崩溃，降低数值或点击重置即可。\n" +
                    "• 兼容性：请勿与 MSI Afterburner 电压频率曲线同时使用。应用更改需要管理员权限。\n" +
                    $"• 建议：开启 HUNTER 模式以获取最大功耗上限。若温度较高，不必完全关闭 CPU 睿频（否则可能影响游戏最低帧），建议在 MagicTray 控制台限制 CPU 频率（“游戏限频 ≤{GpuController.CurrentGamingCapGhzLabel} GHz”或“高效模式”），或配合 ThrottleStop / Intel XTU（Intel）、Universal x86 Tuning Utility / UXTU（AMD Ryzen）限制功耗与温度。")
                : L.T(
                    "На этой модели ноутбука VBIOS видеокарты заблокировал изменение частот (bIsEditable = 0). Разгон через NVAPI недоступен.",
                    "The GPU VBIOS on this laptop locks clock adjustments (bIsEditable = 0). NVAPI overclocking is unavailable.",
                    "此笔记本的显卡 VBIOS 已锁定频率调节 (bIsEditable = 0)，无法通过 NVAPI 超频。"),
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 400), 0),
            Margin = new Padding(0)
        };
        infoFlow.Controls.Add(lblInfo);
        infoBox.Controls.Add(infoFlow);

        var btnPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            DialogResult = DialogResult.Cancel
        };
        var btnReset = new Button
        {
            Text = L.T("Сбросить (0 / 0)", "Reset (0 / 0)", "重置 (0 / 0)"),
            Tag = "danger",
            AutoSize = true,
            Enabled = anyEditable
        };
        var btnApply = new Button
        {
            Text = L.T("Применить", "Apply", "应用"),
            Tag = "primary",
            AutoSize = true,
            Enabled = anyEditable
        };

        btnApply.Click += (_, _) =>
        {
            int c = caps.CoreEditable ? trkCore.Value * CoreStep : 0;
            int m = caps.MemEditable ? trkMem.Value * MemStep : 0;
            if (c >= Math.Max(CoreStep, caps.MaxCoreMhz))
            {
                var confirm = MessageBox.Show(
                    L.T($"Вы выбрали разгон ядра +{c} МГц.\n\nНа этом значении возможна нестабильность, вылет игр или сброс видеодрайвера.\nДля стабильной работы рекомендуется +120…+135 МГц (для RTX 50 — до +195 МГц).\n\nВсё равно применить?",
                        $"You selected a Core clock offset of +{c} MHz.\n\nThis value may cause instability, game crashes, or GPU driver resets.\nFor stable operation, +120 to +135 MHz is recommended.\n\nApply anyway?",
                        $"您选择了核心超频 +{c} MHz。\n\n此数值可能导致系统不稳定、游戏崩溃或显卡驱动重置。\n建议设置为 +120…+135 MHz 以保持稳定。\n\n仍要应用吗？"),
                    "MagicTray",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes)
                    return;
            }
            if (TrySetOffsetsWithElevation(c, m, out int st))
            {
                MessageBox.Show(
                    L.T($"Применено: Ядро +{c} МГц, Память +{m} МГц.",
                        $"Applied: Core +{c} MHz, Memory +{m} MHz.",
                        $"已应用：核心 +{c} MHz，显存 +{m} MHz。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else if (st == 1223)
            {
                MessageBox.Show(
                    L.T("Действие отменено: для изменения частот GPU требуются права администратора.",
                        "Action cancelled: administrator rights are required to change GPU clocks.",
                        "操作已取消：调整显卡频率需要管理员权限。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    L.T($"Не удалось применить частоты (код NVAPI: {st}).",
                        $"Failed to apply clocks (NVAPI status: {st}).",
                        $"无法应用频率（NVAPI 状态码：{st}）。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };

        btnReset.Click += (_, _) =>
        {
            trkCore.Value = 0;
            trkMem.Value = 0;
            cmbClockLimit.SelectedIndex = 0;
            if (TrySetOffsetsWithElevation(0, 0, out int st))
            {
                if (LastKnownClockLimitMhz > 0)
                    _ = TrySetGpuClockLimitWithElevation(0, out _);
                MessageBox.Show(
                    L.T("Частоты GPU сброшены на стандартные (0 / 0 МГц).",
                        "GPU clocks reset to default (0 / 0 MHz).",
                        "显卡频率已重置为默认 (0 / 0 MHz)。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else if (st == 1223)
            {
                MessageBox.Show(
                    L.T("Действие отменено: для изменения частот GPU требуются права администратора.",
                        "Action cancelled: administrator rights are required to change GPU clocks.",
                        "操作已取消：调整显卡频率需要管理员权限。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    L.T($"Не удалось сбросить частоты (код NVAPI: {st}).",
                        $"Failed to reset clocks (NVAPI status: {st}).",
                        $"无法重置频率（NVAPI 状态码：{st}）。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };

        btnPanel.Controls.Add(btnClose);
        btnPanel.Controls.Add(btnReset);
        btnPanel.Controls.Add(btnApply);

        root.Controls.Add(lblGpu);
        root.Controls.Add(coreHeaderPanel);
        root.Controls.Add(trkCore);
        root.Controls.Add(lblCoreWarn);
        root.Controls.Add(lblMem);
        root.Controls.Add(trkMem);
        if (fpsSupported) root.Controls.Add(fpsPanel);
        if (fpsSupported) root.Controls.Add(lblFpsFgWarning);
        root.Controls.Add(clockLimitPanel);
        root.Controls.Add(infoBox);
        root.Controls.Add(btnPanel);

        form.Controls.Add(root);
        form.AcceptButton = btnApply;
        form.CancelButton = btnClose;
        lblCoreVal.Tag = "keep-color";
        lblCoreWarn.Tag = "keep-color";
        ThemePalette.Apply(form);
        UpdateCoreUi(trkCore.Value * CoreStep);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }

    private static string FormatCore(int mhz, int maxMhz)
        => L.T($"Частота ядра (Core): +{mhz} МГц (макс. +{maxMhz})",
               $"Core clock offset: +{mhz} MHz (max +{maxMhz})",
               $"核心频率偏移：+{mhz} MHz（上限 +{maxMhz}）");

    private static string FormatMem(int mhz, int maxMhz)
        => L.T($"Частота памяти (Memory): {FormatSignedMhz(mhz)} МГц (макс. +{maxMhz})",
               $"Memory clock offset: {FormatSignedMhz(mhz)} MHz (max +{maxMhz})",
               $"显存频率偏移：{FormatSignedMhz(mhz)} MHz（上限 +{maxMhz}）");
}