// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

/// <summary>HID vendor link for supported touchpads.</summary>
internal static class TouchpadVendorLink
{
    internal const byte ReportId = 0x0E;
    internal const byte PressSensitivityCommand = 0x01;
    internal const byte HapticsCommand = 0x02;
    /// <summary>Приходит во входящем репорте при свайпе вдоль края, значение - направление.</summary>
    internal const byte GestureEventCommand = 0x03;
    /// <summary>Приходит во входящем репорте при свайпе вдоль правого края (громкость).</summary>
    internal const byte RightEdgeVolumeCommand = 0x04;
    /// <summary>Приходит во входящем репорте при двойном стуке костяшкой по тачпаду.</summary>
    internal const byte KnuckleEventCommand = 0x06;
    internal const byte EdgeBrightnessCommand = 0x07;
    internal const byte EdgeVolumeCommand = 0x08;
    internal const byte CornerTapCommand = 0x0A;
    internal const byte KnuckleScreenshotCommand = 0x0B;

    private const int DefaultReportLength = 9;
    private const ushort VendorUsagePage = 0xFF00;
    private const ushort VendorUsage = 0x0001;

    /// <summary>VID/PID тачпадов Honor, с которыми работает vendor-протокол.</summary>
    internal static readonly (ushort Vendor, ushort Product)[] SupportedDevices =
    [
        (0x27C6, 0x0F9A),
        (0x35CC, 0x0104)
    ];

    // Кэшируем найденное устройство до WM_DEVICECHANGE или ошибки записи.
    private static readonly Lock CacheGate = new();
    private static HidDeviceInfo? _cachedDevice;
    private static bool _cacheValid;

    internal static bool IsSupported() => FindDevice() is not null;

    /// <summary>Сбрасывает кэш устройства: вызывается при подключении/отключении HID.</summary>
    internal static void InvalidateCache()
    {
        lock (CacheGate)
        {
            _cachedDevice = null;
            _cacheValid = false;
        }
    }

    /// <summary>
    /// Пишет подкоманду в прошивку. Бросает исключение, если устройство
    /// не найдено или репорт не удалось записать.
    /// </summary>
    internal static void Send(byte command, byte value)
    {
        // При устаревшем кэшированном пути сбрасываем кэш и повторяем поиск.
        for (var attempt = 0; ; attempt++)
        {
            var device = FindDevice()
                ?? throw new InvalidOperationException(L.T(
                    "Совместимый тачпад Honor не найден.",
                    "No compatible Honor touchpad was found.",
                    "未找到兼容的荣耀触控板。"));

            if (TrySend(device, command, value, out var error))
                return;

            InvalidateCache();
            if (attempt > 0)
                throw error;
        }
    }

    private static bool TrySend(HidDeviceInfo device, byte command, byte value, out Win32Exception error)
    {
        using var handle = Open(device.Path);
        if (handle.IsInvalid)
        {
            error = new Win32Exception(Marshal.GetLastWin32Error(), L.T(
                "Не удалось открыть тачпад для записи.",
                "Could not open the touchpad for writing.",
                "无法打开触控板进行写入。"));
            return false;
        }

        // Размер буфера репорта должен соответствовать дескриптору устройства.
        var length = device.OutputReportLength > 0 ? device.OutputReportLength : DefaultReportLength;
        var report = new byte[length];
        report[0] = ReportId;
        report[1] = command;
        report[2] = value;

        if (!NativeMethods.WriteFile(handle, report, (uint)report.Length, out var written, IntPtr.Zero)
            || written != report.Length)
        {
            error = new Win32Exception(Marshal.GetLastWin32Error(), L.T(
                "Не удалось записать настройку в тачпад.",
                "Could not write the setting to the touchpad.",
                "无法将设置写入触控板。"));
            return false;
        }

        error = null!;
        return true;
    }

    private static SafeFileHandle Open(string path) => NativeMethods.CreateFile(
        path, NativeMethods.GenericWrite,
        NativeMethods.FileShareRead | NativeMethods.FileShareWrite,
        IntPtr.Zero, NativeMethods.OpenExisting, 0, IntPtr.Zero);

    private static HidDeviceInfo? FindDevice()
    {
        lock (CacheGate)
        {
            if (_cacheValid)
                return _cachedDevice;

            _cachedDevice = FindDeviceCore();
            _cacheValid = true;
            return _cachedDevice;
        }
    }

    private static readonly Regex HwidVidPidRegex = new(
        @"VID_([0-9A-Fa-f]{4}).*?PID_([0-9A-Fa-f]{4})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] HwidRegistryPaths =
    [
        @"SOFTWARE\HONOR\HWID",
        @"SOFTWARE\Huawei\HWID"
    ];

    internal static IReadOnlyList<(ushort Vendor, ushort Product)> ParseHwidVendorProductPairs(IEnumerable<string> rawEntries)
    {
        var result = new List<(ushort Vendor, ushort Product)>();
        var seen = new HashSet<(ushort, ushort)>();
        foreach (string entry in rawEntries)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;
            foreach (Match m in HwidVidPidRegex.Matches(entry))
            {
                if (ushort.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort vid)
                    && ushort.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort pid)
                    && seen.Add((vid, pid)))
                {
                    result.Add((vid, pid));
                }
            }
        }
        return result;
    }

    private static IReadOnlyList<(ushort Vendor, ushort Product)> DiscoverDynamicForcePadDevices()
    {
        var raw = new List<string>();
        foreach (string regPath in HwidRegistryPaths)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(regPath);
                if (key is null)
                    continue;
                foreach (string name in key.GetValueNames())
                {
                    if (!name.StartsWith("GoodixForcePad", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("ForcePad", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (key.GetValue(name) is string str && !string.IsNullOrWhiteSpace(str))
                        raw.Add(str);
                }
            }
            catch { }
        }
        return ParseHwidVendorProductPairs(raw);
    }

    private static (ushort Vendor, ushort Product)[] GetCandidateDevices()
    {
        var dynamicDevices = DiscoverDynamicForcePadDevices();
        if (dynamicDevices.Count == 0)
            return SupportedDevices;

        var merged = new List<(ushort, ushort)>(dynamicDevices.Count + SupportedDevices.Length);
        var seen = new HashSet<(ushort, ushort)>();
        foreach (var d in dynamicDevices)
            if (seen.Add(d)) merged.Add(d);
        foreach (var d in SupportedDevices)
            if (seen.Add(d)) merged.Add(d);
        return merged.ToArray();
    }

    private static HidDeviceInfo? FindDeviceCore()
    {
        try
        {
            var candidates = GetCandidateDevices();
            return HidDevice.Enumerate().FirstOrDefault(device =>
                candidates.Contains((device.VendorId, device.ProductId))
                && device.UsagePage == VendorUsagePage
                && device.Usage == VendorUsage
                && device.OutputReportLength >= 3);
        }
        catch (Exception exception)
        {
            AppLog.Error("Failed to enumerate HID devices for the Honor touchpad", exception);
            return null;
        }
    }

    /// <summary>
    /// Компактный дамп подходящих HID-коллекций тачпада для блока «Копировать диагностику».
    /// </summary>
    internal static string BuildTouchpadHidDiagnosticDump()
    {
        try
        {
            var candidates = GetCandidateDevices();
            var items = HidDevice.Enumerate()
                .Where(d => candidates.Contains((d.VendorId, d.ProductId))
                    || d.UsagePage == 0x000D)
                .Select(d => $"VID={d.VendorId:X4},PID={d.ProductId:X4},UP={d.UsagePage:X4},U={d.Usage:X4},In={d.InputReportLength},Out={d.OutputReportLength}")
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return items.Length == 0 ? "none" : string.Join(" | ", items);
        }
        catch (Exception ex)
        {
            return $"error ({ex.Message})";
        }
    }
}
