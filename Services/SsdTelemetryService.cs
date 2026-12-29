// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Passive SSD health and temperature reader without kernel drivers.
/// Uses NVMe Health Info Log Page 0x02 via IOCTL_STORAGE_QUERY_PROPERTY (metadata access),
/// falling back cleanly to Windows Storage WMI and StorageDeviceTemperatureProperty (51).
/// </summary>
internal static class SsdTelemetryService
{
    internal const int OverheatTempC = 70;
    internal const int CriticalWearUsedPercent = 90;
    private const long AlertCooldownMs = 60L * 60L * 1000L;
    private const long RareBackgroundPollMs = 15L * 60L * 1000L;

    private const uint FileShareRw = 3;
    private const uint OpenExisting = 3;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceProtocolSpecificProperty = 49;
    private const int StorageDeviceTemperatureProperty = 51;
    private const int ProtocolTypeNvme = 3;
    private const int NvmeDataTypeLogPage = 2;
    private const int NvmeLogPageHealthInfo = 0x02;
    private const int ProtocolSpecificDataSize = 40;
    private const int HealthLogPayloadSize = 512;

    private static readonly Lock AlertGate = new();
    private static readonly Dictionary<string, long> LastOverheatAlertTick = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, long> LastWearAlertTick = new(StringComparer.OrdinalIgnoreCase);
    private static long _lastBackgroundPollTick;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal sealed record SsdHealthInfo(
        string DeviceKey,
        string DisplayName,
        int? TemperatureC,
        int? PercentageUsed,
        double? WrittenTb,
        ulong? PowerOnHours,
        string Source)
    {
        internal int? RemainingPercent => PercentageUsed is { } u ? Math.Clamp(100 - u, 0, 100) : null;
    }

    internal static SsdHealthInfo? ParseNvmeHealthLogPayload(string deviceKey, string displayName, ReadOnlySpan<byte> log)
    {
        if (log.Length < 144)
            return null;

        ushort tempKelvin = BitConverter.ToUInt16(log.Slice(1, 2));
        int? tempC = tempKelvin > 0 ? tempKelvin - 273 : null;
        if (tempC is < 10 or > 115)
            tempC = null;

        int? usedPct = log[5] <= 255 ? Math.Clamp((int)log[5], 0, 100) : null;

        ulong dataUnitsLo = BitConverter.ToUInt64(log.Slice(48, 8));
        ulong dataUnitsHi = BitConverter.ToUInt64(log.Slice(56, 8));
        double? writtenTb = null;
        if (dataUnitsLo > 0 || dataUnitsHi > 0)
        {
            UInt128 units = new(dataUnitsHi, dataUnitsLo);
            writtenTb = (double)units * 512_000.0 / 1_000_000_000_000.0;
        }

        ulong hoursLo = BitConverter.ToUInt64(log.Slice(128, 8));
        ulong? powerOnHours = hoursLo > 0 ? hoursLo : null;

        if (!tempC.HasValue && !usedPct.HasValue && !writtenTb.HasValue && !powerOnHours.HasValue)
            return null;

        return new SsdHealthInfo(deviceKey, displayName, tempC, usedPct, writtenTb, powerOnHours, "NVMe");
    }

    internal static int? ReadMaxTemperatureOnlyC()
    {
        int? maxTemp = null;
        for (int idx = 0; idx < 4; idx++)
        {
            int? t = TryReadDeviceTemperatureProperty(idx);
            if (t.HasValue && (!maxTemp.HasValue || t.Value > maxTemp.Value))
                maxTemp = t.Value;
        }
        return maxTemp;
    }

    internal static IReadOnlyList<SsdHealthInfo> ReadAllDrivesHealth()
    {
        var byKey = new Dictionary<string, SsdHealthInfo>(StringComparer.OrdinalIgnoreCase);

        for (int idx = 0; idx < 4; idx++)
        {
            string key = $"PhysicalDrive{idx}";
            if (TryReadNvmeHealthLog(idx, key, out var nvme) && nvme is not null)
            {
                byKey[key] = nvme;
                continue;
            }

            int? fallbackTemp = TryReadDeviceTemperatureProperty(idx);
            if (fallbackTemp.HasValue)
            {
                byKey[key] = new SsdHealthInfo(key, key, fallbackTemp, null, null, null, "StorageTemp");
            }
        }

        MergeWmiReliabilityCounters(byKey);
        return byKey.Values.ToList();
    }

    internal static string FormatHealthSuffix(SsdHealthInfo info)
    {
        var parts = new List<string>(4);
        if (info.RemainingPercent is { } rem)
            parts.Add(L.T($"ресурс {rem}%", $"life {rem}%", $"剩余寿命 {rem}%"));
        if (info.WrittenTb is { } tb && tb >= 0.01)
            parts.Add(L.T(
                $"записано {tb.ToString("0.0", CultureInfo.InvariantCulture)} ТБ",
                $"{tb.ToString("0.0", CultureInfo.InvariantCulture)} TB written",
                $"已写入 {tb.ToString("0.0", CultureInfo.InvariantCulture)} TB"));
        if (info.PowerOnHours is { } hrs)
            parts.Add(L.T($"{hrs} ч", $"{hrs} h", $"{hrs} 小时"));
        if (info.TemperatureC is { } t)
            parts.Add($"{t} °C");
        return string.Join(", ", parts);
    }

    internal static bool ShouldEmitAlert(
        Dictionary<string, long> map,
        string deviceKey,
        long nowTick,
        long cooldownMs = AlertCooldownMs)
    {
        lock (AlertGate)
        {
            if (map.TryGetValue(deviceKey, out long prev) && (nowTick - prev) < cooldownMs)
                return false;
            map[deviceKey] = nowTick == 0 ? 1 : nowTick;
            return true;
        }
    }

    internal static void CheckBackgroundAlertsIfDue(Action<string, ToastIconKind>? notifyHud)
    {
        if (notifyHud is null)
            return;

        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastBackgroundPollTick);
        if (prev != 0 && (now - prev) < RareBackgroundPollMs)
            return;
        if (Interlocked.CompareExchange(ref _lastBackgroundPollTick, now == 0 ? 1 : now, prev) != prev)
            return;

        var drives = ReadAllDrivesHealth();
        foreach (var d in drives)
        {
            if (d.TemperatureC is >= OverheatTempC
                && ShouldEmitAlert(LastOverheatAlertTick, d.DeviceKey, now))
            {
                notifyHud(
                    L.T(
                        $"Перегрев SSD ({d.DisplayName}): {d.TemperatureC} °C — проверьте вентиляцию и нагрузку на диск.",
                        $"SSD overheating ({d.DisplayName}): {d.TemperatureC} °C — check airflow and disk load.",
                        $"SSD 过热 ({d.DisplayName})：{d.TemperatureC} °C — 请检查散热与磁盘负载。"),
                    ToastIconKind.Warning);
            }

            if (d.PercentageUsed is >= CriticalWearUsedPercent
                && ShouldEmitAlert(LastWearAlertTick, d.DeviceKey, now))
            {
                int rem = d.RemainingPercent ?? 0;
                notifyHud(
                    L.T(
                        $"Критический износ SSD ({d.DisplayName}): осталось {rem}% ресурса — сделайте резервную копию данных.",
                        $"Critical SSD wear ({d.DisplayName}): {rem}% life remaining — back up your data.",
                        $"SSD 寿命告急 ({d.DisplayName})：剩余 {rem}% — 请及时备份重要数据。"),
                    ToastIconKind.Warning);
            }
        }
    }

    private static bool TryReadNvmeHealthLog(int driveIndex, string deviceKey, out SsdHealthInfo? info)
    {
        info = null;
        IntPtr invalid = new(-1);
        IntPtr handle = CreateFileW($@"\\.\PhysicalDrive{driveIndex}", 0, FileShareRw, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == invalid)
            return false;

        try
        {
            byte[] buf = new byte[8 + ProtocolSpecificDataSize + HealthLogPayloadSize];
            BitConverter.GetBytes(StorageDeviceProtocolSpecificProperty).CopyTo(buf, 0);
            BitConverter.GetBytes(0).CopyTo(buf, 4); // PropertyStandardQuery
            BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(buf, 8);
            BitConverter.GetBytes(NvmeDataTypeLogPage).CopyTo(buf, 12);
            BitConverter.GetBytes(NvmeLogPageHealthInfo).CopyTo(buf, 16);
            BitConverter.GetBytes(0).CopyTo(buf, 20);
            BitConverter.GetBytes(ProtocolSpecificDataSize).CopyTo(buf, 24);
            BitConverter.GetBytes(HealthLogPayloadSize).CopyTo(buf, 28);

            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buf, buf.Length, buf, buf.Length, out int ret, IntPtr.Zero)
                || ret < 48 + 144)
                return false;

            int dataOffset = BitConverter.ToInt32(buf, 24);
            int dataLen = BitConverter.ToInt32(buf, 28);
            int logStart = 8 + dataOffset;
            if (dataOffset < ProtocolSpecificDataSize || dataLen < 144 || logStart + 144 > ret)
                return false;

            info = ParseNvmeHealthLogPayload(deviceKey, deviceKey, buf.AsSpan(logStart, Math.Min(dataLen, ret - logStart)));
            return info is not null;
        }
        catch
        {
            return false;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    private static int? TryReadDeviceTemperatureProperty(int driveIndex)
    {
        IntPtr invalid = new(-1);
        IntPtr handle = CreateFileW($@"\\.\PhysicalDrive{driveIndex}", 0, FileShareRw, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == invalid)
            return null;

        try
        {
            byte[] inBuf = new byte[12];
            BitConverter.GetBytes(StorageDeviceTemperatureProperty).CopyTo(inBuf, 0);
            byte[] outBuf = new byte[512];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, inBuf, inBuf.Length, outBuf, outBuf.Length, out int ret, IntPtr.Zero)
                || ret < 28)
                return null;

            int? maxTemp = null;
            ushort count = BitConverter.ToUInt16(outBuf, 12);
            for (int s = 0; s < count && (24 + s * 16 + 4) <= ret; s++)
            {
                short tempC = BitConverter.ToInt16(outBuf, 24 + s * 16 + 2);
                if (tempC is >= 10 and <= 115 && (!maxTemp.HasValue || tempC > maxTemp.Value))
                    maxTemp = tempC;
            }
            return maxTemp;
        }
        catch
        {
            return null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    private static void MergeWmiReliabilityCounters(Dictionary<string, SsdHealthInfo> byKey)
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();
            var modelByDevId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var pdSearch = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk")))
            {
                foreach (ManagementBaseObject pd in pdSearch.Get())
                {
                    using (pd)
                    {
                        string id = pd["DeviceId"]?.ToString()?.Trim() ?? "";
                        string name = pd["FriendlyName"]?.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(id))
                            modelByDevId[id] = name;
                    }
                }
            }

            using var rcSearch = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter"));
            foreach (ManagementBaseObject rc in rcSearch.Get())
            {
                using (rc)
                {
                    string devId = rc["DeviceId"]?.ToString()?.Trim() ?? "";
                    if (string.IsNullOrEmpty(devId))
                        continue;

                    string key = $"PhysicalDrive{devId}";
                    string display = modelByDevId.TryGetValue(devId, out var fn) && !string.IsNullOrWhiteSpace(fn) ? fn : key;
                    int? temp = TryReadInt(rc["Temperature"], 10, 115);
                    int? wear = TryReadInt(rc["Wear"], 0, 100);
                    ulong? hours = TryReadUlong(rc["PowerOnHours"]);

                    if (byKey.TryGetValue(key, out var existing))
                    {
                        byKey[key] = existing with
                        {
                            DisplayName = display,
                            TemperatureC = existing.TemperatureC ?? temp,
                            PercentageUsed = existing.PercentageUsed ?? wear,
                            PowerOnHours = existing.PowerOnHours ?? hours
                        };
                    }
                    else if (temp.HasValue || wear.HasValue || hours.HasValue)
                    {
                        byKey[key] = new SsdHealthInfo(key, display, temp, wear, null, hours, "StorageWMI");
                    }
                }
            }
        }
        catch
        {
            // Storage reliability counters may be denied without admin rights; fail silently.
        }
    }

    private static int? TryReadInt(object? raw, int min, int max)
    {
        if (raw is null) return null;
        try
        {
            int val = Convert.ToInt32(raw);
            return val >= min && val <= max ? val : null;
        }
        catch { return null; }
    }

    private static ulong? TryReadUlong(object? raw)
    {
        if (raw is null) return null;
        try
        {
            ulong val = Convert.ToUInt64(raw);
            return val > 0 ? val : null;
        }
        catch { return null; }
    }
}
