// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

/// <summary>
/// Passive wireless USB battery reader using standard Windows APIs only
/// (hid.dll, setupapi.dll, kernel32.dll, xinput1_4.dll).
/// Supports Logitech HID++ 2.0 (incl. Logi Bolt / Unifying / Lightspeed),
/// standard HID Battery usages (0x06/0x20, 0x84/0x66), and Xbox XInput controllers.
/// Zero UAC, zero dGPU wake, zero new timers, never touches foreign vendor pages.
/// </summary>
internal sealed class UsbWirelessBatteryService
{
    internal const ushort LogitechVendorId = 0x046D;
    internal const ushort LogitechHidppUsagePage = 0xFF00;
    internal const ushort LogitechHidppLongUsage = 0x0002;
    internal const ushort LogitechHidppShortUsage = 0x0001;

    internal const ushort HidBatteryUsagePageGeneric = 0x0006;
    internal const ushort HidBatteryUsageGeneric = 0x0020;
    internal const ushort HidBatteryUsagePagePower = 0x0084;
    internal const ushort HidBatteryUsagePower = 0x0066;

    internal const byte HidppShortReportId = 0x10;
    internal const int HidppShortLength = 7;
    internal const byte HidppLongReportId = 0x11;
    internal const int HidppLongLength = 20;
    internal const byte HidppSwId = 0x0A;

    internal const ushort HidppFeatureRoot = 0x0000;
    internal const ushort HidppFeatureDeviceName = 0x0005;
    internal const ushort HidppFeatureBatteryStatus = 0x1000;
    internal const ushort HidppFeatureBatteryVoltage = 0x1001;
    internal const ushort HidppFeatureUnifiedBattery = 0x1004;

    internal const byte XInputBatteryTypeDisconnected = 0x00;
    internal const byte XInputBatteryTypeWired = 0x01;
    internal const byte XInputBatteryTypeAlkaline = 0x02;
    internal const byte XInputBatteryTypeNimh = 0x03;
    private const byte XInputDevTypeGamepad = 0x00;

    internal static readonly int HidpValueCapsSize = Marshal.SizeOf<HIDP_VALUE_CAPS>();
    internal static readonly TimeSpan SleepCacheTtl = TimeSpan.FromMinutes(5);
    private const int ReadTimeoutMs = 200;

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint WaitObject0 = 0x00000000;
    private const uint ErrorIoPending = 997;
    private const int HidpStatusSuccess = 0x00110000;

    private static readonly IntPtr InvalidHandleValue = new(-1);
    private static readonly Lock DiagnosticCacheGate = new();
    private static string? _cachedDiagnosticSummary;

    private readonly Lock _cacheGate = new();
    private readonly SleepReadingCache _sleepCache = new();

    private sealed record HidCandidate(
        string Path,
        ushort VendorId,
        ushort ProductId,
        string GroupKey,
        ushort UsagePage,
        ushort Usage,
        ushort InputLen,
        ushort OutputLen,
        ushort FeatureLen,
        string ProductName,
        bool IsLogitechHidpp,
        bool IsStandardBattery);

    private enum HidppExchangeStatus
    {
        Ok = 0,
        SleepOrResourceError = 1,
        NotPairedOrInvalidIndex = 2,
        Timeout = 3,
        Error = 4
    }

    internal sealed class SleepReadingCache
    {
        private readonly Dictionary<string, (BluetoothBatteryDevice Device, DateTime RecordedUtc)> _entries = new(StringComparer.OrdinalIgnoreCase);

        internal int Count => _entries.Count;

        internal void RecordValid(string key, BluetoothBatteryDevice device, DateTime nowUtc)
        {
            if (string.IsNullOrWhiteSpace(key) || device.BatteryPercent is <= 0 or > 100)
                return;
            _entries[key] = (device, nowUtc);
        }

        internal bool TryGetCached(string key, DateTime nowUtc, out BluetoothBatteryDevice device)
        {
            device = null!;
            if (string.IsNullOrWhiteSpace(key) || !_entries.TryGetValue(key, out var entry))
                return false;

            if (nowUtc - entry.RecordedUtc <= SleepCacheTtl)
            {
                device = entry.Device;
                return true;
            }

            _entries.Remove(key);
            return false;
        }

        internal void Clear() => _entries.Clear();

        internal void Remove(string key)
        {
            if (!string.IsNullOrWhiteSpace(key))
                _entries.Remove(key);
        }

        internal void PruneAbsentReceivers(HashSet<string> activeReceiverPrefixes)
        {
            if (_entries.Count == 0)
                return;

            var toRemove = new List<string>();
            foreach (string key in _entries.Keys)
            {
                bool matches = false;
                foreach (string prefix in activeReceiverPrefixes)
                {
                    if (string.Equals(key, prefix, StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase))
                    {
                        matches = true;
                        break;
                    }
                }
                if (!matches)
                    toRemove.Add(key);
            }

            foreach (string key in toRemove)
                _entries.Remove(key);
        }
    }

    #region Native Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage;
        public byte ReportID;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort Reserved2_0;
        public ushort Reserved2_1;
        public ushort Reserved2_2;
        public ushort Reserved2_3;
        public ushort Reserved2_4;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        // Union: Range / NotRange (16 bytes total, natural alignment => total struct size = 72 bytes).
        public ushort UsageMinOrUsage;
        public ushort UsageMaxOrReserved1;
        public ushort StringMinOrStringIndex;
        public ushort StringMaxOrReserved2;
        public ushort DesignatorMinOrDesignatorIndex;
        public ushort DesignatorMaxOrReserved3;
        public ushort DataIndexMinOrDataIndex;
        public ushort DataIndexMaxOrReserved4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OVERLAPPED
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr hEvent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    private enum HidpReportType
    {
        Input = 0,
        Output = 1,
        Feature = 2
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, [Out] byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, [In, Out] byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(
        HidpReportType reportType,
        [Out] HIDP_VALUE_CAPS[] valueCaps,
        ref ushort valueCapsLength,
        IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(
        HidpReportType reportType,
        ushort usagePage,
        ushort linkCollection,
        ushort usage,
        out uint usageValue,
        IntPtr preparsedData,
        [In] byte[] report,
        uint reportLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEventW(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        ref OVERLAPPED lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        IntPtr lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        ref OVERLAPPED lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, ref OVERLAPPED lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle hFile, ref OVERLAPPED lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInformation);

    #endregion

    #region Pure Parsing & Filtering Helpers

    internal static bool IsRelevantDeviceChangePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            return false;

        string p = devicePath.ToLowerInvariant();
        return p.Contains("vid_046d")
            || p.Contains("hid#")
            || p.Contains("usb#")
            || p.Contains("xusb")
            || p.Contains("ig_")
            || p.Contains("bthenum")
            || p.Contains("bthle");
    }

    internal static byte[] BuildHidppRequest(
        bool useLongPacket,
        byte deviceIndex,
        byte featureIndex,
        byte functionId,
        byte swId = HidppSwId,
        byte p0 = 0,
        byte p1 = 0,
        byte p2 = 0)
    {
        var buf = new byte[useLongPacket ? HidppLongLength : HidppShortLength];
        buf[0] = useLongPacket ? HidppLongReportId : HidppShortReportId;
        buf[1] = deviceIndex;
        buf[2] = featureIndex;
        buf[3] = (byte)(((functionId & 0x0F) << 4) | (swId & 0x0F));
        buf[4] = p0;
        buf[5] = p1;
        buf[6] = p2;
        return buf;
    }

    internal static bool TryParseHidppUnifiedBattery(ReadOnlySpan<byte> payload, out int percent, out bool isCharging)
    {
        percent = 0;
        isCharging = false;
        if (payload.Length < 4)
            return false;

        byte status = payload[2];
        if (status >= 5)
            return false;

        isCharging = status is 1 or 2 or 3 || (payload[3] & 0x01) != 0;

        int directPct = payload[0];
        if (directPct is >= 1 and <= 100)
        {
            percent = directPct;
            return true;
        }

        // Fallback to levelMask when exact SOC is 0 (Full=0x08, Good=0x04, Low=0x02, Critical=0x01).
        byte levelMask = payload[1];
        if ((levelMask & 0x08) != 0) { percent = 90; return true; }
        if ((levelMask & 0x04) != 0) { percent = 50; return true; }
        if ((levelMask & 0x02) != 0) { percent = 20; return true; }
        if ((levelMask & 0x01) != 0) { percent = 5; return true; }
        return false;
    }

    internal static bool TryParseHidppBatteryStatus(ReadOnlySpan<byte> payload, out int percent, out bool isCharging)
    {
        percent = 0;
        isCharging = false;
        if (payload.Length < 3)
            return false;

        int directPct = payload[0];
        byte status = payload[2];
        if (directPct is < 1 or > 100 || status >= 5)
            return false;

        percent = directPct;
        isCharging = status is 1 or 2 or 3 or 4;
        return true;
    }

    internal static int? ConvertLiPoMillivoltsToPercent(int mv)
    {
        if (mv < 2500 || mv > 4500)
            return null;

        ReadOnlySpan<(int Mv, double Pct)> curve =
        [
            (3400, 1.0),
            (3500, 5.0),
            (3680, 20.0),
            (3760, 35.0),
            (3830, 50.0),
            (3950, 70.0),
            (4080, 90.0),
            (4180, 100.0)
        ];

        if (mv <= curve[0].Mv)
            return 1;
        if (mv >= curve[^1].Mv)
            return 100;

        for (int i = 1; i < curve.Length; i++)
        {
            if (mv <= curve[i].Mv)
            {
                var lo = curve[i - 1];
                var hi = curve[i];
                double t = (mv - lo.Mv) / (double)(hi.Mv - lo.Mv);
                return Math.Clamp((int)Math.Round(lo.Pct + t * (hi.Pct - lo.Pct)), 1, 100);
            }
        }

        return 100;
    }

    internal static bool TryParseHidppBatteryVoltage(ReadOnlySpan<byte> payload, out int percent, out bool isCharging)
    {
        percent = 0;
        isCharging = false;
        if (payload.Length < 3)
            return false;

        int mv = (payload[0] << 8) | payload[1];
        byte flags = payload[2];
        int? mapped = ConvertLiPoMillivoltsToPercent(mv);
        if (!mapped.HasValue)
            return false;

        isCharging = (flags & 0x80) != 0;
        percent = (flags & 0x83) == 0x83 ? 100 : mapped.Value;
        return true;
    }

    internal static BluetoothDeviceKind MapHidppDeviceType(byte deviceType) => deviceType switch
    {
        0 or 2 => BluetoothDeviceKind.Keyboard,
        3 or 4 or 5 or 6 => BluetoothDeviceKind.Mouse,
        8 => BluetoothDeviceKind.Headphones,
        10 => BluetoothDeviceKind.Gamepad,
        _ => BluetoothDeviceKind.Generic
    };

    internal static int? NormalizeHidBatteryValue(int rawValue, int logicalMin, int logicalMax)
    {
        if (logicalMax > logicalMin)
        {
            if (rawValue < logicalMin || rawValue > logicalMax)
                return null;
            double ratio = (rawValue - logicalMin) / (double)(logicalMax - logicalMin);
            int pct = (int)Math.Round(ratio * 100.0);
            return pct <= 0 ? null : Math.Clamp(pct, 1, 100);
        }

        if (rawValue is >= 1 and <= 100)
            return rawValue;
        if (rawValue is >= 101 and <= 255)
            return Math.Clamp((int)Math.Round(rawValue / 255.0 * 100.0), 1, 100);
        return null;
    }

    internal static int? MapXInputBatteryLevel(byte batteryType, byte batteryLevel)
    {
        if (batteryType is not (XInputBatteryTypeAlkaline or XInputBatteryTypeNimh))
            return null;

        return batteryLevel switch
        {
            0x00 => 5,
            0x01 => 25,
            0x02 => 65,
            0x03 => 100,
            _ => null
        };
    }

    #endregion

    #region Public / Internal Entry Points

    internal static string FormatMaskedDiagnosticSummary(
        IEnumerable<(ushort VendorId, ushort ProductId, string Protocol)> hidSources,
        int xinputCount)
    {
        var parts = new List<string>();
        foreach (var src in hidSources)
            parts.Add($"VID_{src.VendorId:X4}:PID_****({src.Protocol})");
        if (xinputCount > 0)
            parts.Add($"XInput({xinputCount})");
        return parts.Count == 0
            ? "none"
            : string.Join(", ", parts.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    internal static void UpdateDiagnosticSummaryCacheForTest(string? summary)
    {
        lock (DiagnosticCacheGate)
            _cachedDiagnosticSummary = summary;
    }

    internal static string BuildDiagnosticSummary()
    {
        // Never trigger live SetupDi/HID/XInput probing during diagnostic export.
        lock (DiagnosticCacheGate)
            return _cachedDiagnosticSummary ?? "none (not polled)";
    }

    internal void ClearSleepCache()
    {
        lock (_cacheGate)
            _sleepCache.Clear();
    }

    internal IReadOnlyList<BluetoothBatteryDevice> ReadConnectedDevices()
    {
        var results = new List<BluetoothBatteryDevice>();
        var activeReceivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diagHidSources = new List<(ushort VendorId, ushort ProductId, string Protocol)>();
        int xinputCount = 0;
        var nowUtc = DateTime.UtcNow;

        try
        {
            var candidates = EnumerateHidCandidates();
            foreach (var group in candidates.Where(c => c.IsLogitechHidpp).GroupBy(c => c.GroupKey, StringComparer.OrdinalIgnoreCase))
            {
                var best = group
                    .OrderByDescending(c => c.Usage == LogitechHidppLongUsage && c.OutputLen >= HidppLongLength && c.InputLen >= HidppLongLength)
                    .ThenByDescending(c => c.Usage == LogitechHidppLongUsage)
                    .First();
                bool isLong = best.Usage == LogitechHidppLongUsage && best.OutputLen >= HidppLongLength && best.InputLen >= HidppLongLength;
                diagHidSources.Add((best.VendorId, best.ProductId, isLong ? "HID++2.0" : "HID++2.0-short"));
            }
            foreach (var cand in candidates.Where(c => c.IsStandardBattery))
                diagHidSources.Add((cand.VendorId, cand.ProductId, "HID-Battery"));

            ProbeLogitechDevices(candidates, nowUtc, results, activeReceivers);
            ProbeStandardHidBatteryDevices(candidates, results);
        }
        catch (Exception ex)
        {
            AppLog.Error("UsbWirelessBatteryService HID scan failed", ex);
        }

        lock (_cacheGate)
            _sleepCache.PruneAbsentReceivers(activeReceivers);

        try
        {
            xinputCount = ProbeXInputDevices(results);
        }
        catch (Exception ex)
        {
            AppLog.Error("UsbWirelessBatteryService XInput scan failed", ex);
        }

        string maskedSummary = FormatMaskedDiagnosticSummary(diagHidSources, xinputCount);
        lock (DiagnosticCacheGate)
            _cachedDiagnosticSummary = maskedSummary;

        return results;
    }

    #endregion

    #region Native HID Enumeration & Probing

    private static List<HidCandidate> EnumerateHidCandidates()
    {
        var candidates = new List<HidCandidate>();
        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr devInfo = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == InvalidHandleValue)
            return candidates;

        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifData); index++)
            {
                SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize < 6 || reqSize > 4096)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    int cbSize = IntPtr.Size == 8 ? 8 : 6;
                    Marshal.WriteInt32(detailBuf, cbSize);
                    if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detailBuf, reqSize, out _, IntPtr.Zero))
                        continue;

                    string? path = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrWhiteSpace(path))
                        continue;

                    // Open metadata-only probe handle (desiredAccess = 0) so we never touch foreign vendor pages.
                    using var probeHandle = CreateFileW(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    if (probeHandle.IsInvalid)
                        continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(probeHandle, ref attrs))
                        continue;

                    if (!HidD_GetPreparsedData(probeHandle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                        continue;

                    try
                    {
                        if (HidP_GetCaps(preparsed, out var caps) != HidpStatusSuccess)
                            continue;

                        bool isLogitechHidpp = attrs.VendorID == LogitechVendorId
                            && caps.UsagePage == LogitechHidppUsagePage
                            && (caps.Usage == LogitechHidppLongUsage || caps.Usage == LogitechHidppShortUsage);

                        bool isStdBattery = (caps.UsagePage == HidBatteryUsagePageGeneric && caps.Usage == HidBatteryUsageGeneric)
                            || (caps.UsagePage == HidBatteryUsagePagePower && caps.Usage == HidBatteryUsagePower);

                        // Never touch unrelated vendor HID usage pages (FF01/FF02/FFBC, etc.).
                        if (!isLogitechHidpp && !isStdBattery)
                            continue;

                        string productName = ReadProductStringSafe(probeHandle);
                        int colIdx = path.IndexOf("&col", StringComparison.OrdinalIgnoreCase);
                        string prefix = colIdx > 0 ? path[..colIdx] : path;
                        string groupKey = $"{attrs.VendorID:X4}:{attrs.ProductID:X4}:{prefix}";

                        candidates.Add(new HidCandidate(
                            path, attrs.VendorID, attrs.ProductID, groupKey,
                            caps.UsagePage, caps.Usage,
                            caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength,
                            productName, isLogitechHidpp, isStdBattery));
                    }
                    finally
                    {
                        HidD_FreePreparsedData(preparsed);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        return candidates;
    }

    private static string ReadProductStringSafe(SafeFileHandle handle)
    {
        try
        {
            var buf = new byte[256];
            if (!HidD_GetProductString(handle, buf, (uint)buf.Length))
                return string.Empty;
            string raw = Encoding.Unicode.GetString(buf);
            int nul = raw.IndexOf('\0');
            return (nul >= 0 ? raw[..nul] : raw).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private void ProbeLogitechDevices(
        IReadOnlyList<HidCandidate> candidates,
        DateTime nowUtc,
        List<BluetoothBatteryDevice> results,
        HashSet<string> activeReceivers)
    {
        foreach (var group in candidates.Where(c => c.IsLogitechHidpp).GroupBy(c => c.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            // Prioritize Usage 0x0002 (20-byte long packets 0x11 for Logi Bolt / Unifying / Lightspeed).
            var best = group
                .OrderByDescending(c => c.Usage == LogitechHidppLongUsage && c.OutputLen >= HidppLongLength && c.InputLen >= HidppLongLength)
                .ThenByDescending(c => c.Usage == LogitechHidppLongUsage)
                .First();

            string receiverPrefix = $"hidpp:{best.VendorId:X4}:{best.ProductId:X4}";
            activeReceivers.Add(receiverPrefix);

            using var handle = CreateFileW(
                best.Path,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                FileFlagOverlapped,
                IntPtr.Zero);
            if (handle.IsInvalid)
                continue;

            bool useLong = best.Usage == LogitechHidppLongUsage && best.OutputLen >= HidppLongLength && best.InputLen >= HidppLongLength;
            int readLen = useLong ? HidppLongLength : HidppShortLength;

            // Try direct device index 0xFF first; if paired/responding, skip receiver slots 1..6.
            var directDev = QueryLogitechSlot(handle, best, receiverPrefix, useLong, readLen, 0xFF, nowUtc, out bool directActive);
            if (directDev is not null)
                results.Add(directDev);

            if (!directActive)
            {
                for (byte slot = 1; slot <= 6; slot++)
                {
                    var slotDev = QueryLogitechSlot(handle, best, receiverPrefix, useLong, readLen, slot, nowUtc, out _);
                    if (slotDev is not null)
                        results.Add(slotDev);
                }
            }
        }
    }

    private BluetoothBatteryDevice? QueryLogitechSlot(
        SafeFileHandle handle,
        HidCandidate cand,
        string receiverPrefix,
        bool useLong,
        int readLen,
        byte deviceIndex,
        DateTime nowUtc,
        out bool slotResponded)
    {
        slotResponded = false;
        string slotKey = $"{receiverPrefix}:s{deviceIndex}";

        int? batteryPercent = null;
        bool isCharging = false;
        bool sawSleepOrTimeout = false;
        bool sawInvalidIndex = false;

        // 1. Unified Battery (0x1004) — retry once on a transient timeout for previously active slots
        var (stUnified, featUnified) = QueryFeatureIndex(handle, useLong, readLen, deviceIndex, HidppFeatureUnifiedBattery);
        if (stUnified == HidppExchangeStatus.Timeout)
        {
            bool hadCached;
            lock (_cacheGate)
                hadCached = _sleepCache.TryGetCached(slotKey, nowUtc, out _);
            if (hadCached)
                (stUnified, featUnified) = QueryFeatureIndex(handle, useLong, readLen, deviceIndex, HidppFeatureUnifiedBattery);
        }
        if (stUnified == HidppExchangeStatus.NotPairedOrInvalidIndex)
        {
            sawInvalidIndex = true;
        }
        else if (stUnified == HidppExchangeStatus.Ok)
        {
            slotResponded = true;
            if (featUnified > 0)
            {
                var req = BuildHidppRequest(useLong, deviceIndex, featUnified, 0x01); // get_status
                var (st, resp) = ExchangeHidppOverlapped(handle, req, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
                if (st == HidppExchangeStatus.Ok && TryParseHidppUnifiedBattery(resp.AsSpan(4), out int pct, out bool chg))
                {
                    batteryPercent = pct;
                    isCharging = chg;
                }
                else if (st is HidppExchangeStatus.SleepOrResourceError or HidppExchangeStatus.Timeout)
                {
                    sawSleepOrTimeout = true;
                }
            }
        }
        else if (stUnified is HidppExchangeStatus.SleepOrResourceError or HidppExchangeStatus.Timeout)
        {
            sawSleepOrTimeout = true;
        }

        // 2. Battery Status (0x1000)
        if (!batteryPercent.HasValue && !sawSleepOrTimeout && !sawInvalidIndex)
        {
            var (stBat, featBat) = QueryFeatureIndex(handle, useLong, readLen, deviceIndex, HidppFeatureBatteryStatus);
            if (stBat == HidppExchangeStatus.NotPairedOrInvalidIndex)
            {
                sawInvalidIndex = true;
            }
            else if (stBat == HidppExchangeStatus.Ok && featBat > 0)
            {
                slotResponded = true;
                var req = BuildHidppRequest(useLong, deviceIndex, featBat, 0x00); // get_battery_level_status
                var (st, resp) = ExchangeHidppOverlapped(handle, req, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
                if (st == HidppExchangeStatus.Ok && TryParseHidppBatteryStatus(resp.AsSpan(4), out int pct, out bool chg))
                {
                    batteryPercent = pct;
                    isCharging = chg;
                }
                else if (st is HidppExchangeStatus.SleepOrResourceError or HidppExchangeStatus.Timeout)
                {
                    sawSleepOrTimeout = true;
                }
            }
        }

        // 3. Battery Voltage (0x1001)
        if (!batteryPercent.HasValue && !sawSleepOrTimeout && !sawInvalidIndex)
        {
            var (stVolt, featVolt) = QueryFeatureIndex(handle, useLong, readLen, deviceIndex, HidppFeatureBatteryVoltage);
            if (stVolt == HidppExchangeStatus.Ok && featVolt > 0)
            {
                slotResponded = true;
                var req = BuildHidppRequest(useLong, deviceIndex, featVolt, 0x00); // get_battery_voltage
                var (st, resp) = ExchangeHidppOverlapped(handle, req, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
                if (st == HidppExchangeStatus.Ok && TryParseHidppBatteryVoltage(resp.AsSpan(4), out int pct, out bool chg))
                {
                    batteryPercent = pct;
                    isCharging = chg;
                }
                else if (st is HidppExchangeStatus.SleepOrResourceError or HidppExchangeStatus.Timeout)
                {
                    sawSleepOrTimeout = true;
                }
            }
        }

        if (batteryPercent is > 0 and <= 100)
        {
            var (name, kindFromFeature) = QueryLogitechDeviceNameAndType(handle, useLong, readLen, deviceIndex);
            if (string.IsNullOrWhiteSpace(name))
                name = !string.IsNullOrWhiteSpace(cand.ProductName) ? cand.ProductName : "Logitech Device";
            var kind = kindFromFeature != BluetoothDeviceKind.Generic
                ? kindFromFeature
                : BluetoothBatteryService.ClassifyDeviceKind("USB_HIDPP", name);
            var dev = new BluetoothBatteryDevice(
                slotKey,
                name,
                batteryPercent.Value,
                kind,
                isCharging,
                WirelessDeviceTransport.UsbHidPlusPlus,
                BluetoothBatteryService.DetectBrand(slotKey, name));
            lock (_cacheGate)
                _sleepCache.RecordValid(slotKey, dev, nowUtc);
            return dev;
        }

        if (sawInvalidIndex)
        {
            lock (_cacheGate)
                _sleepCache.Remove(slotKey);
            return null;
        }

        if (sawSleepOrTimeout)
        {
            lock (_cacheGate)
            {
                if (_sleepCache.TryGetCached(slotKey, nowUtc, out var cached))
                    return cached;
            }
        }

        return null;
    }

    private static (HidppExchangeStatus Status, byte FeatureIndex) QueryFeatureIndex(
        SafeFileHandle handle,
        bool useLong,
        int readLen,
        byte deviceIndex,
        ushort featureId)
    {
        var req = BuildHidppRequest(useLong, deviceIndex, (byte)HidppFeatureRoot, 0x00, HidppSwId, (byte)(featureId >> 8), (byte)(featureId & 0xFF));
        var (st, resp) = ExchangeHidppOverlapped(handle, req, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
        if (st != HidppExchangeStatus.Ok)
            return (st, 0);

        if (resp.Length < HidppShortLength || resp[2] is 0xFF or 0x8F)
            return (HidppExchangeStatus.Error, 0);

        return (HidppExchangeStatus.Ok, resp[4]);
    }

    private static (string Name, BluetoothDeviceKind Kind) QueryLogitechDeviceNameAndType(
        SafeFileHandle handle,
        bool useLong,
        int readLen,
        byte deviceIndex)
    {
        var (st, featIdx) = QueryFeatureIndex(handle, useLong, readLen, deviceIndex, HidppFeatureDeviceName);
        if (st != HidppExchangeStatus.Ok || featIdx == 0)
            return (string.Empty, BluetoothDeviceKind.Generic);

        string name = string.Empty;
        var lenReq = BuildHidppRequest(useLong, deviceIndex, featIdx, 0x00); // getCount
        var (lenSt, lenResp) = ExchangeHidppOverlapped(handle, lenReq, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
        if (lenSt == HidppExchangeStatus.Ok && lenResp.Length >= 5)
        {
            int totalLen = Math.Clamp((int)lenResp[4], 0, 48);
            if (totalLen > 0)
            {
                int chunkCap = useLong ? 16 : 3;
                var sb = new StringBuilder(totalLen);
                for (int offset = 0; offset < totalLen; offset += chunkCap)
                {
                    var chunkReq = BuildHidppRequest(useLong, deviceIndex, featIdx, 0x01, HidppSwId, (byte)offset);
                    var (cSt, cResp) = ExchangeHidppOverlapped(handle, chunkReq, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
                    if (cSt != HidppExchangeStatus.Ok || cResp.Length <= 4)
                        break;
                    int avail = Math.Min(totalLen - offset, cResp.Length - 4);
                    var slice = cResp.AsSpan(4, avail);
                    int nul = slice.IndexOf((byte)0);
                    if (nul >= 0) slice = slice[..nul];
                    if (slice.Length > 0) sb.Append(Encoding.UTF8.GetString(slice));
                }
                name = sb.ToString().Trim();
            }
        }

        BluetoothDeviceKind kind = BluetoothDeviceKind.Generic;
        var typeReq = BuildHidppRequest(useLong, deviceIndex, featIdx, 0x02); // getDeviceType
        var (tSt, tResp) = ExchangeHidppOverlapped(handle, typeReq, readLen, deviceIndex, HidppSwId, ReadTimeoutMs);
        if (tSt == HidppExchangeStatus.Ok && tResp.Length >= 5)
            kind = MapHidppDeviceType(tResp[4]);

        return (name, kind);
    }

    private static (HidppExchangeStatus Status, byte[] Response) ExchangeHidppOverlapped(
        SafeFileHandle handle,
        byte[] request,
        int expectedReadLen,
        byte expectedDeviceIndex,
        byte expectedSwId,
        int timeoutMs)
    {
        IntPtr hEvent = CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (hEvent == IntPtr.Zero)
            return (HidppExchangeStatus.Error, []);

        var writeHandle = GCHandle.Alloc(request, GCHandleType.Pinned);
        var readBuf = new byte[Math.Max(HidppLongLength, expectedReadLen)];
        var readHandle = GCHandle.Alloc(readBuf, GCHandleType.Pinned);
        try
        {
            var sw = Stopwatch.StartNew();
            var ovWrite = new OVERLAPPED { hEvent = hEvent };
            if (!WriteFile(handle, writeHandle.AddrOfPinnedObject(), (uint)request.Length, out _, ref ovWrite))
            {
                if (Marshal.GetLastWin32Error() != ErrorIoPending)
                    return (HidppExchangeStatus.Error, []);

                if (WaitForSingleObject(hEvent, (uint)timeoutMs) != WaitObject0)
                {
                    CancelIoEx(handle, ref ovWrite);
                    GetOverlappedResult(handle, ref ovWrite, out _, bWait: true);
                    return (HidppExchangeStatus.Timeout, []);
                }
            }

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                int remaining = Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds);
                var ovRead = new OVERLAPPED { hEvent = hEvent };
                Array.Clear(readBuf, 0, readBuf.Length);

                if (!ReadFile(handle, readHandle.AddrOfPinnedObject(), (uint)expectedReadLen, out uint bytesRead, ref ovRead))
                {
                    if (Marshal.GetLastWin32Error() != ErrorIoPending)
                        return (HidppExchangeStatus.Error, []);

                    if (WaitForSingleObject(hEvent, (uint)remaining) != WaitObject0)
                    {
                        CancelIoEx(handle, ref ovRead);
                        GetOverlappedResult(handle, ref ovRead, out _, bWait: true);
                        return (HidppExchangeStatus.Timeout, []);
                    }

                    if (!GetOverlappedResult(handle, ref ovRead, out bytesRead, bWait: false))
                        return (HidppExchangeStatus.Error, []);
                }

                if (bytesRead < HidppShortLength)
                    continue;

                var span = readBuf.AsSpan(0, (int)bytesRead);
                if (span[0] != HidppShortReportId && span[0] != HidppLongReportId)
                    continue;
                if (span[1] != expectedDeviceIndex)
                    continue;

                if (span[2] is 0xFF or 0x8F)
                {
                    byte errCode = span.Length >= 6 ? span[5] : (byte)0;
                    if (errCode is 0x08 or 0x09)
                        return (HidppExchangeStatus.SleepOrResourceError, span.ToArray());
                    if (errCode is 0x06 or 0x07) // INVALID_DEVICE_INDEX / INVALID_ARGUMENT (unpaired slot)
                        return (HidppExchangeStatus.NotPairedOrInvalidIndex, span.ToArray());
                    return (HidppExchangeStatus.Error, span.ToArray());
                }

                if ((span[3] & 0x0F) == (expectedSwId & 0x0F))
                    return (HidppExchangeStatus.Ok, span.ToArray());
            }

            return (HidppExchangeStatus.Timeout, []);
        }
        catch
        {
            return (HidppExchangeStatus.Error, []);
        }
        finally
        {
            readHandle.Free();
            writeHandle.Free();
            CloseHandle(hEvent);
        }
    }

    private static void ProbeStandardHidBatteryDevices(
        IReadOnlyList<HidCandidate> candidates,
        List<BluetoothBatteryDevice> results)
    {
        foreach (var cand in candidates.Where(c => c.IsStandardBattery))
        {
            try
            {
                using var handle = CreateFileW(
                    cand.Path,
                    GenericRead,
                    FileShareRead | FileShareWrite,
                    IntPtr.Zero,
                    OpenExisting,
                    FileFlagOverlapped,
                    IntPtr.Zero);
                if (handle.IsInvalid)
                    continue;

                if (!HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                    continue;

                try
                {
                    int? pct = TryReadStandardBatteryReport(handle, preparsed, HidpReportType.Feature, cand.FeatureLen)
                        ?? TryReadStandardBatteryReport(handle, preparsed, HidpReportType.Input, cand.InputLen);
                    if (pct is not (> 0 and <= 100))
                        continue;

                    string name = !string.IsNullOrWhiteSpace(cand.ProductName)
                        ? cand.ProductName
                        : $"USB HID {cand.VendorId:X4}:{cand.ProductId:X4}";
                    var kind = BluetoothBatteryService.ClassifyDeviceKind("USB_HID_BAT", name);
                    string slotId = $"hidbat:{cand.VendorId:X4}:{cand.ProductId:X4}";
                    results.Add(new BluetoothBatteryDevice(
                        slotId,
                        name,
                        pct.Value,
                        kind,
                        IsCharging: false,
                        Transport: WirelessDeviceTransport.UsbHidBattery,
                        Brand: BluetoothBatteryService.DetectBrand(slotId, name)));
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }
            }
            catch
            {
            }
        }
    }

    private static int? TryReadStandardBatteryReport(
        SafeFileHandle handle,
        IntPtr preparsed,
        HidpReportType reportType,
        ushort reportLen)
    {
        if (reportLen < 2)
            return null;

        ushort capCount = 0;
        _ = HidP_GetValueCaps(reportType, [], ref capCount, preparsed);
        if (capCount == 0 || capCount > 64)
            return null;

        var caps = new HIDP_VALUE_CAPS[capCount];
        if (HidP_GetValueCaps(reportType, caps, ref capCount, preparsed) != HidpStatusSuccess)
            return null;

        foreach (var vc in caps.Take(capCount))
        {
            bool isTarget = (vc.UsagePage == HidBatteryUsagePageGeneric && vc.UsageMinOrUsage == HidBatteryUsageGeneric)
                || (vc.UsagePage == HidBatteryUsagePagePower && vc.UsageMinOrUsage == HidBatteryUsagePower);
            if (!isTarget)
                continue;

            var buf = new byte[reportLen];
            buf[0] = vc.ReportID;
            bool gotReport = reportType == HidpReportType.Feature
                ? HidD_GetFeature(handle, buf, (uint)buf.Length)
                : ReadSingleReportOverlapped(handle, buf, ReadTimeoutMs);
            if (!gotReport)
                continue;

            if (HidP_GetUsageValue(reportType, vc.UsagePage, vc.LinkCollection, vc.UsageMinOrUsage, out uint rawVal, preparsed, buf, (uint)buf.Length) != HidpStatusSuccess)
                continue;

            int? pct = NormalizeHidBatteryValue((int)rawVal, vc.LogicalMin, vc.LogicalMax);
            if (pct.HasValue)
                return pct;
        }

        return null;
    }

    private static bool ReadSingleReportOverlapped(SafeFileHandle handle, byte[] buffer, int timeoutMs)
    {
        IntPtr hEvent = CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (hEvent == IntPtr.Zero)
            return false;

        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var ov = new OVERLAPPED { hEvent = hEvent };
            if (!ReadFile(handle, pin.AddrOfPinnedObject(), (uint)buffer.Length, out uint read, ref ov))
            {
                if (Marshal.GetLastWin32Error() != ErrorIoPending)
                    return false;
                if (WaitForSingleObject(hEvent, (uint)timeoutMs) != WaitObject0)
                {
                    CancelIoEx(handle, ref ov);
                    GetOverlappedResult(handle, ref ov, out _, bWait: true);
                    return false;
                }
                if (!GetOverlappedResult(handle, ref ov, out read, bWait: false))
                    return false;
            }
            return read >= 2;
        }
        finally
        {
            pin.Free();
            CloseHandle(hEvent);
        }
    }

    private static int ProbeXInputDevices(List<BluetoothBatteryDevice> results)
    {
        int detected = 0;
        try
        {
            var found = new List<(uint Index, int Percent)>();
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetBatteryInformation(i, XInputDevTypeGamepad, out var info) != 0)
                    continue;
                int? pct = MapXInputBatteryLevel(info.BatteryType, info.BatteryLevel);
                if (pct.HasValue)
                    found.Add((i, pct.Value));
            }
            detected = found.Count;

            foreach (var (index, pct) in found)
            {
                string name = found.Count == 1 ? "Xbox Controller" : $"Xbox Controller {index + 1}";
                string slotId = $"xinput:{index}";
                results.Add(new BluetoothBatteryDevice(
                    slotId,
                    name,
                    pct,
                    BluetoothDeviceKind.Gamepad,
                    IsCharging: false,
                    Transport: WirelessDeviceTransport.XInput,
                    Brand: BluetoothBatteryService.DetectBrand(slotId, name)));
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
        return detected;
    }

    #endregion
}
