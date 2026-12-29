// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Sanitized, zero-PII extended hardware passport for benchmark cards and online leaderboard modals.
/// Never reads monitor/disk/motherboard serial numbers, MAC/SSID, hostnames, or wakes sleeping D3cold dGPU.
/// </summary>
internal sealed record ExtendedHardwarePassport(
    string? CpuTopology = null,
    string? RamFormFactor = null,
    string? StorageSummary = null,
    string? PanelInfo = null,
    string? SupportedRefreshRates = null,
    string? BiosVersion = null,
    int? BatteryDesignWh = null,
    string? WifiAdapter = null,
    string? VbsHvci = null);

internal static class HardwarePassportCollector
{
    private const uint VendorAmd = 0x1002;
    private const uint VendorIntel = 0x8086;

    /// <summary>
    /// Enriches generic Windows/DXGI integrated GPU names (e.g. "AMD Radeon(TM) Graphics", "Intel(R) Arc(TM) Graphics")
    /// into exact hardware models using PCI DeviceId and CPU model while preserving already-specific names.
    /// </summary>
    internal static string ResolveExactIntegratedGpuName(
        string? rawAdapterName,
        string? cpuName,
        uint vendorId = 0,
        uint deviceId = 0)
    {
        string raw = (rawAdapterName ?? "").Trim();
        string cpu = (cpuName ?? "").Trim();
        string rawClean = Regex.Replace(raw, @"\((?:TM|R)\)", "", RegexOptions.IgnoreCase).Trim();
        rawClean = Regex.Replace(rawClean, @"\s+", " ");

        bool isAmd = vendorId == VendorAmd
            || rawClean.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || rawClean.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
        bool isIntel = !isAmd && (vendorId == VendorIntel
            || rawClean.Contains("Intel", StringComparison.OrdinalIgnoreCase)
            || rawClean.Contains("Iris", StringComparison.OrdinalIgnoreCase)
            || rawClean.Contains("Arc", StringComparison.OrdinalIgnoreCase));

        if (isAmd)
        {
            // Keep already-specific model names like "AMD Radeon 780M Graphics", "AMD Radeon 680M", "AMD Radeon RX Vega 8".
            if (Regex.IsMatch(rawClean, @"\b(?:[56789]\d0M|Vega\s*\d+|RX\s+\d{3,4})\b", RegexOptions.IgnoreCase))
                return rawClean;

            string? resolved = ResolveAmdIgpuFromCpuAndDeviceId(cpu, deviceId);
            if (!string.IsNullOrWhiteSpace(resolved))
                return resolved;
        }
        else if (isIntel)
        {
            // Keep already-specific names like "Intel Arc 140V", "Intel Arc 140T", "Intel Iris Xe (96 EU)".
            if (Regex.IsMatch(rawClean, @"\b(?:1[34]0[VT]|8-Core|7-Core|4-Core|\d{2,3}\s*EU)\b", RegexOptions.IgnoreCase))
                return rawClean;

            string? resolved = ResolveIntelIgpuFromCpuAndDeviceId(cpu, rawClean, deviceId);
            if (!string.IsNullOrWhiteSpace(resolved))
                return resolved;
        }

        return string.IsNullOrWhiteSpace(rawClean) ? raw : rawClean;
    }

    private static string? ResolveAmdIgpuFromCpuAndDeviceId(string cpu, uint deviceId)
    {
        if (!string.IsNullOrWhiteSpace(cpu))
        {
            // Ryzen AI 300 (Strix Point / Krackan Point)
            if (Regex.IsMatch(cpu, @"\b(?:HX\s*37[05]|AI\s*9\s*HX\s*37\d)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 890M (16 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:AI\s*9\s*365)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 880M (12 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:AI\s*7\s*(?:PRO\s*)?350)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 860M (8 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:AI\s*5\s*(?:PRO\s*)?340)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 840M (4 CU)";

            // Ryzen 7040 / 8040 / Z1 (Phoenix / Hawk Point)
            if (Regex.IsMatch(cpu, @"\b(?:7840|7940|8840|8845|8945)\w*\b|Z1\s*Extreme", RegexOptions.IgnoreCase))
                return "AMD Radeon 780M (12 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:7640|8640|8645)\w*\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 760M (8 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:7540|7545|8540|8440)\w*\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 740M (4 CU)";

            // Ryzen 6000 / 7035 (Rembrandt)
            if (Regex.IsMatch(cpu, @"\b(?:6800|6900|6980|7735|7736)\w*\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 680M (12 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:6600|7535)\w*\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 660M (6 CU)";

            // Ryzen 7020 (Mendocino)
            if (Regex.IsMatch(cpu, @"\b(?:7520|7320|7220)\w*\b", RegexOptions.IgnoreCase))
                return "AMD Radeon 610M (2 CU)";

            // Ryzen 5000 / 7030 (Cezanne / Barcelo / Lucienne)
            if (Regex.IsMatch(cpu, @"\b(?:5700U|5800[UH]|5800HS|5825U|5900H\w*|5980H\w*|7730U)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 8 (8 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:5500U|5600[UH]|5600HS|5625U|7530U)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 7 (7 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:5300U|5425U|7330U)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 6 (6 CU)";

            // Ryzen 4000 (Renoir)
            if (Regex.IsMatch(cpu, @"\b(?:4800U|4900H\w*)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 8 (8 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:4700U|4800H\w*)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 7 (7 CU)";
            if (Regex.IsMatch(cpu, @"\b(?:4500U|4600[UH]|4600HS)\b", RegexOptions.IgnoreCase))
                return "AMD Radeon RX Vega 6 (6 CU)";
        }

        return deviceId switch
        {
            0x150E => "AMD Radeon 890M",
            0x15BF or 0x1900 => "AMD Radeon 780M (12 CU)",
            0x1681 => "AMD Radeon 680M (12 CU)",
            0x1506 => "AMD Radeon 610M (2 CU)",
            _ => null
        };
    }

    private static string? ResolveIntelIgpuFromCpuAndDeviceId(string cpu, string rawClean, uint deviceId)
    {
        if (!string.IsNullOrWhiteSpace(cpu))
        {
            // Core Ultra Series 2 Lunar Lake (200V)
            if (Regex.IsMatch(cpu, @"\b2[568][68]V\b", RegexOptions.IgnoreCase))
                return "Intel Arc 140V (8-Core)";
            if (Regex.IsMatch(cpu, @"\b2[23][68]V\b", RegexOptions.IgnoreCase))
                return "Intel Arc 130V (7-Core)";

            // Core Ultra Series 2 Arrow Lake (200H)
            if (Regex.IsMatch(cpu, @"\b2[568]5H\b", RegexOptions.IgnoreCase))
                return "Intel Arc 140T (8-Core)";
            if (Regex.IsMatch(cpu, @"\b2[23]5H\b", RegexOptions.IgnoreCase))
                return "Intel Arc 130T (7-Core)";

            // Core Ultra Series 1 Meteor Lake (100H / 100U)
            if (Regex.IsMatch(cpu, @"\b1[568]5H\b", RegexOptions.IgnoreCase))
                return "Intel Arc 8-Core (Xe-LPG, 128 EU)";
            if (Regex.IsMatch(cpu, @"\b1[23]5H\b", RegexOptions.IgnoreCase))
                return "Intel Arc 7-Core (Xe-LPG, 112 EU)";
            if (Regex.IsMatch(cpu, @"\b1[2356]5U\b", RegexOptions.IgnoreCase))
                return "Intel Graphics 4-Core (Xe-LPG, 64 EU)";

            // 11th-13th Gen Iris Xe
            if (rawClean.Contains("Iris", StringComparison.OrdinalIgnoreCase))
            {
                if (Regex.IsMatch(cpu, @"\bi[79]-1[123]\d{2,3}", RegexOptions.IgnoreCase))
                    return "Intel Iris Xe (96 EU)";
                if (Regex.IsMatch(cpu, @"\bi5-1[123]\d{2,3}", RegexOptions.IgnoreCase))
                    return "Intel Iris Xe (80 EU)";
            }
        }

        return deviceId switch
        {
            0x64A0 => "Intel Arc 140V (8-Core)",
            0x7D55 => "Intel Arc (Xe-LPG)",
            _ => null
        };
    }

    internal static ExtendedHardwarePassport CollectPassivePassport(
        RamDetailsSummary? ramDetails,
        IReadOnlyList<HardwareHealthCheckService.DiskStatus>? disks,
        int? batteryDesignMwh,
        string? wifiAdapterName,
        string? fallbackDisplaySummary)
    {
        string? cpuTopo = ReadCpuTopology();
        string? ramForm = ReadRamFormFactorSummary(ramDetails);
        string? storage = BuildAllInternalStorageSummary(disks);
        string? panel = ReadInternalPanelInfo(fallbackDisplaySummary);
        var rates = GpuController.GetSupportedRefreshRates();
        if (rates.Count == 0)
            rates = GpuController.GetActivePrimaryDisplayRefreshRatesFallback();
        string? supportedHz = FormatSupportedRefreshRates(rates);
        string? bios = ReadShortBiosVersion();
        int? batWh = batteryDesignMwh is > 1000 ? (int)Math.Round(batteryDesignMwh.Value / 1000.0) : null;
        string? wifi = NormalizeWifiAdapterLabel(wifiAdapterName);
        string? vbs = ReadVbsHvciStatus();

        return new ExtendedHardwarePassport(
            CpuTopology: cpuTopo,
            RamFormFactor: ramForm,
            StorageSummary: storage,
            PanelInfo: panel,
            SupportedRefreshRates: supportedHz,
            BiosVersion: bios,
            BatteryDesignWh: batWh,
            WifiAdapter: wifi,
            VbsHvci: vbs);
    }

    internal static string? FormatStorageCapacity(ulong? sizeBytes)
    {
        if (sizeBytes is null or 0)
            return null;
        double gb = sizeBytes.Value / 1_000_000_000.0;
        if (gb >= 900.0)
        {
            double tb = gb / 1000.0;
            double roundedTb = Math.Round(tb * 2.0) / 2.0; // 1 TB, 1.5 TB, 2 TB, 4 TB
            if (Math.Abs(tb - roundedTb) / Math.Max(0.5, tb) <= 0.08)
                return roundedTb == Math.Truncate(roundedTb)
                    ? $"{(int)roundedTb} TB"
                    : $"{roundedTb.ToString("0.0", CultureInfo.InvariantCulture)} TB";
            return $"{tb.ToString("0.0", CultureInfo.InvariantCulture)} TB";
        }
        int roundedGb = (int)Math.Round(gb);
        if (roundedGb is >= 480 and <= 540) return "512 GB";
        if (roundedGb is >= 235 and <= 270) return "256 GB";
        if (roundedGb is >= 115 and <= 135) return "128 GB";
        return roundedGb > 0 ? $"{roundedGb} GB" : null;
    }

    internal static string? BuildAllInternalStorageSummary(
        IReadOnlyList<HardwareHealthCheckService.DiskStatus>? disks,
        string? userNameOverride = null,
        string? machineNameOverride = null)
    {
        if (disks is null || disks.Count == 0)
            return null;

        var parts = new List<string>(disks.Count);
        foreach (var d in disks)
        {
            if (string.Equals(d.BusType, "USB", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(d.Model))
            {
                continue;
            }

            string? cleanModel = LaptopCheckupService.BuildLeaderboardSsdModel([d], userNameOverride, machineNameOverride);
            if (string.IsNullOrWhiteSpace(cleanModel))
                continue;

            string? cap = FormatStorageCapacity(d.SizeBytes);
            string? bus = !string.IsNullOrWhiteSpace(d.BusType) ? d.BusType.Trim() : null;
            string item = !string.IsNullOrWhiteSpace(bus)
                ? Regex.Replace(cleanModel, $@"\s*\({Regex.Escape(bus)}\)\s*$", "", RegexOptions.IgnoreCase).Trim()
                : cleanModel;
            if (!string.IsNullOrWhiteSpace(cap) && !item.Contains(cap, StringComparison.OrdinalIgnoreCase))
                item += $" {cap}";
            if (!string.IsNullOrWhiteSpace(bus) && !item.Contains($"({bus})", StringComparison.OrdinalIgnoreCase))
                item += $" ({bus})";
            parts.Add(item);
        }

        if (parts.Count == 0)
            return null;

        string joined = string.Join(" + ", parts.Take(4));
        return joined.Length > 140 ? joined[..140].TrimEnd(' ', '+') : joined;
    }

    internal static string? FormatSupportedRefreshRates(IReadOnlyList<int>? rates)
    {
        if (rates is null || rates.Count == 0)
            return null;
        var clean = rates.Where(r => r is >= 30 and <= 540).Distinct().OrderBy(r => r).ToList();
        if (clean.Count == 0)
            return null;
        return string.Join(" / ", clean) + " Hz";
    }

    internal static string? FormatRamFormFactorSummary(
        RamDetailsSummary? ramDetails,
        IReadOnlyList<int>? smbiosFormFactors)
    {
        string? slotsText = ramDetails is { UsedSlots: > 0, TotalSlots: > 0 }
            ? $"{ramDetails.UsedSlots}/{ramDetails.TotalSlots}"
            : (ramDetails is { UsedSlots: > 0 } ? $"{ramDetails.UsedSlots}" : null);

        string? memType = ramDetails?.MemoryType;
        bool isLpddr = !string.IsNullOrWhiteSpace(memType)
            && memType.Contains("LPDDR", StringComparison.OrdinalIgnoreCase);

        bool hasSodimm = smbiosFormFactors is not null && smbiosFormFactors.Any(f => f == 12);
        bool hasDimm = smbiosFormFactors is not null && smbiosFormFactors.Any(f => f == 8);
        bool hasSolderedCode = smbiosFormFactors is not null && smbiosFormFactors.Any(f => f is 0 or 2 or 13 or 14);

        string? kind = isLpddr ? "Soldered"
            : hasSodimm ? "SO-DIMM"
            : hasDimm ? "DIMM"
            : hasSolderedCode ? "Soldered"
            : null;

        if (kind is null && slotsText is null)
            return null;
        if (kind is not null && slotsText is not null)
            return $"{kind} ({slotsText})";
        return kind ?? $"Slots {slotsText}";
    }

    internal static string? FormatEdidPanelCode(ushort[]? manufacturerChars, ushort[]? productCodeChars)
    {
        string mfg = DecodeUshortAscii(manufacturerChars);
        string prod = DecodeUshortAscii(productCodeChars);
        string combined = (mfg + prod).Trim();
        if (combined.Length < 4 || combined.Length > 16)
            return null;
        // Strict alphanumeric vendor/model token (e.g. BOE0B9A, AUO849D, CSOT1602, SDC4171) — never a serial number.
        return Regex.IsMatch(combined, @"^[A-Za-z0-9_-]{4,16}$") ? combined.ToUpperInvariant() : null;
    }

    internal static string? FormatPanelDiagonalInches(int widthCm, int heightCm)
    {
        if (widthCm is < 15 or > 160 || heightCm is < 10 or > 100)
            return null;
        double diagInches = Math.Sqrt(widthCm * widthCm + heightCm * heightCm) / 2.54;
        if (diagInches is < 9.0 or > 55.0)
            return null;
        return $"{diagInches.ToString("0.0", CultureInfo.InvariantCulture)}\"";
    }

    private static string DecodeUshortAscii(ushort[]? arr)
    {
        if (arr is null || arr.Length == 0)
            return "";
        Span<char> chars = stackalloc char[Math.Min(arr.Length, 32)];
        int len = 0;
        for (int i = 0; i < arr.Length && len < chars.Length; i++)
        {
            ushort v = arr[i];
            if (v == 0) break;
            if (v is >= 32 and <= 126)
                chars[len++] = (char)v;
        }
        return new string(chars[..len]).Trim();
    }

    private static string? ReadCpuTopology()
    {
        try
        {
            int cores = 0;
            int logical = 0;
            using var s = new ManagementObjectSearcher("SELECT NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    cores += Convert.ToInt32(o["NumberOfCores"] ?? 0);
                    logical += Convert.ToInt32(o["NumberOfLogicalProcessors"] ?? 0);
                }
            }
            if (cores > 0 && logical >= cores)
                return $"{cores}C / {logical}T";
        }
        catch { }
        return Environment.ProcessorCount > 0 ? $"{Environment.ProcessorCount}T" : null;
    }

    private static string? ReadRamFormFactorSummary(RamDetailsSummary? ramDetails)
    {
        var forms = new List<int>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT FormFactor FROM Win32_PhysicalMemory");
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    if (o["FormFactor"] is not null)
                        forms.Add(Convert.ToInt32(o["FormFactor"]));
                }
            }
        }
        catch { }
        return FormatRamFormFactorSummary(ramDetails, forms);
    }

    internal static string NormalizeWmiMonitorInstanceKey(string? instanceName)
    {
        string raw = (instanceName ?? string.Empty).Trim();
        if (raw.Length == 0)
            return string.Empty;
        raw = Regex.Replace(raw, @"_\d+$", string.Empty);
        return raw.ToUpperInvariant();
    }

    internal static T? SelectPreferredMonitorValue<T>(
        IReadOnlyList<(string InstanceName, bool Active, T Value)> candidates,
        IReadOnlyCollection<string> internalInstanceKeys) where T : class
    {
        if (candidates.Count == 0)
            return null;

        if (internalInstanceKeys.Count > 0)
        {
            var normalizedInternal = internalInstanceKeys
                .Select(NormalizeWmiMonitorInstanceKey)
                .Where(k => k.Length > 0)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var c in candidates)
            {
                if (c.Active && normalizedInternal.Contains(NormalizeWmiMonitorInstanceKey(c.InstanceName)))
                    return c.Value;
            }
            foreach (var c in candidates)
            {
                if (normalizedInternal.Contains(NormalizeWmiMonitorInstanceKey(c.InstanceName)))
                    return c.Value;
            }
        }

        foreach (var c in candidates)
        {
            if (c.Active)
                return c.Value;
        }

        return null;
    }

    private static string? ReadInternalPanelInfo(string? fallbackDisplaySummary)
    {
        string? panelCode = null;
        string? diag = null;

        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();

            // WmiMonitorBrightness is exposed strictly by built-in laptop panels (not external HDMI/DP/Type-C monitors).
            var internalKeys = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var bs = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName FROM WmiMonitorBrightness"));
                foreach (ManagementBaseObject o in bs.Get())
                {
                    using (o)
                    {
                        string key = NormalizeWmiMonitorInstanceKey(Convert.ToString(o["InstanceName"]));
                        if (key.Length > 0)
                            internalKeys.Add(key);
                    }
                }
            }
            catch { }

            var idCandidates = new List<(string InstanceName, bool Active, string Value)>();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, ManufacturerName, ProductCodeID, Active FROM WmiMonitorID")))
            {
                foreach (ManagementBaseObject o in s.Get())
                {
                    using (o)
                    {
                        bool active = o["Active"] is not bool b || b;
                        string? code = FormatEdidPanelCode(o["ManufacturerName"] as ushort[], o["ProductCodeID"] as ushort[]);
                        if (!string.IsNullOrWhiteSpace(code))
                            idCandidates.Add((Convert.ToString(o["InstanceName"]) ?? string.Empty, active, code));
                    }
                }
            }
            panelCode = SelectPreferredMonitorValue(idCandidates, internalKeys);

            var diagCandidates = new List<(string InstanceName, bool Active, string Value)>();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, MaxHorizontalImageSize, MaxVerticalImageSize, Active FROM WmiMonitorBasicDisplayParams")))
            {
                foreach (ManagementBaseObject o in s.Get())
                {
                    using (o)
                    {
                        bool active = o["Active"] is not bool b || b;
                        int wCm = Convert.ToInt32(o["MaxHorizontalImageSize"] ?? 0);
                        int hCm = Convert.ToInt32(o["MaxVerticalImageSize"] ?? 0);
                        string? d = FormatPanelDiagonalInches(wCm, hCm);
                        if (!string.IsNullOrWhiteSpace(d))
                            diagCandidates.Add((Convert.ToString(o["InstanceName"]) ?? string.Empty, active, d));
                    }
                }
            }
            diag = SelectPreferredMonitorValue(diagCandidates, internalKeys);
        }
        catch { }

        var (bitsPerChannel, hdrSupported) = ReadPrimaryDisplayColorCapabilities();

        string? res = null;
        if (!string.IsNullOrWhiteSpace(fallbackDisplaySummary))
        {
            var m = Regex.Match(fallbackDisplaySummary, @"(\d{3,5})\s*[×xX]\s*(\d{3,5})");
            if (m.Success)
                res = $"{m.Groups[1].Value}x{m.Groups[2].Value}";
        }

        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(panelCode)) parts.Add(panelCode);
        if (!string.IsNullOrWhiteSpace(diag)) parts.Add(diag);
        if (!string.IsNullOrWhiteSpace(res)) parts.Add(res);
        if (bitsPerChannel is >= 6 and <= 16) parts.Add($"{bitsPerChannel}-bit");
        if (hdrSupported.HasValue) parts.Add(hdrSupported.Value ? "HDR" : "SDR");

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    internal static string? FormatShortBiosVersion(string? smbiosVersion, string? registryFallback)
    {
        string? raw = !string.IsNullOrWhiteSpace(smbiosVersion) ? smbiosVersion : registryFallback;
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        raw = LaptopCheckupService.SanitizeReportText(raw.Trim());
        raw = Regex.Replace(raw, @"\s+", " ").Trim();
        if (raw.Length == 0 || raw.Equals("—", StringComparison.Ordinal))
            return null;
        return raw.Length > 36 ? raw[..36].Trim() : raw;
    }

    private static string? ReadShortBiosVersion()
    {
        try
        {
            // Prefer true SMBIOS (Win32_BIOS.SMBIOSBIOSVersion via HardwareSettings.ReadCurrentBiosVersion)
            // over HKLM\HARDWARE\DESCRIPTION\System\BIOS\BIOSVersion so registry spoofs (e.g. GalaxyBookMask) cannot override it.
            string? smbios = HardwareSettings.ReadCurrentBiosVersion();
            if (!string.IsNullOrWhiteSpace(smbios))
                return FormatShortBiosVersion(smbios, null);

            string? regFallback = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion", ""))?.Trim();
            return FormatShortBiosVersion(null, regFallback);
        }
        catch { return null; }
    }

    internal static string? NormalizeWifiAdapterLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        string s = LaptopCheckupService.SanitizeReportText(raw.Trim());
        s = Regex.Replace(s, @"\s+", " ").Trim();
        s = Regex.Replace(s, @"\s+(?:WiFiCx|Wireless)?\s*Network\s+Adapter\s*$", "", RegexOptions.IgnoreCase).Trim();
        if (s.Length == 0 || s.Equals("—", StringComparison.Ordinal))
            return null;
        if (s.Length <= 80)
            return s;
        // Trim on word boundary when exceeding leaderboard 80-char limit so words are never cut mid-token.
        int cut = s.LastIndexOf(' ', 80);
        return (cut >= 48 ? s[..cut] : s[..80]).Trim();
    }

    internal static string? ResolveVbsHvciStatus(int? vbsStatus, int[]? servicesRunning, int? regHvciEnabled)
    {
        if (servicesRunning is not null && servicesRunning.Contains(2))
            return "On";
        if (vbsStatus == 2 && (regHvciEnabled is null or 1))
            return "On";
        if (vbsStatus is 0 or 1)
            return "Off";
        if (regHvciEnabled.HasValue)
            return regHvciEnabled.Value != 0 ? "On" : "Off";
        return null;
    }

    private static string? ReadVbsHvciStatus()
    {
        int? vbsStatus = null;
        int[]? services = null;
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\DeviceGuard");
            scope.Connect();
            using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard"));
            foreach (ManagementBaseObject o in s.Get())
            {
                using (o)
                {
                    if (o["VirtualizationBasedSecurityStatus"] is not null)
                        vbsStatus = Convert.ToInt32(o["VirtualizationBasedSecurityStatus"]);
                    if (o["SecurityServicesRunning"] is uint[] uarr)
                        services = Array.ConvertAll(uarr, static u => (int)u);
                    else if (o["SecurityServicesRunning"] is int[] iarr)
                        services = iarr;
                    break;
                }
            }
        }
        catch { }

        int? regHvci = null;
        try
        {
            object? val = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity",
                "Enabled",
                null);
            if (val is not null)
                regHvci = Convert.ToInt32(val);
        }
        catch { }

        return ResolveVbsHvciStatus(vbsStatus, services, regHvci);
    }

    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint DisplayConfigDeviceInfoGetAdvancedColorInfo = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DisplayConfigRational refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo sourceInfo;
        public DisplayConfigPathTargetInfo targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigModeInfo
    {
        public uint infoType;
        public uint id;
        public Luid adapterId;
        public ulong p0, p1, p2, p3, p4, p5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public uint type;
        public uint size;
        public Luid adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigGetAdvancedColorInfo
    {
        public DisplayConfigDeviceInfoHeader header;
        public uint value; // bit 0: advancedColorSupported, bit 1: advancedColorEnabled
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigGetAdvancedColorInfo requestPacket);

    private static (int? BitsPerChannel, bool? HdrSupported) ReadPrimaryDisplayColorCapabilities()
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
                return (null, null);

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[modeCount];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return (null, null);

            // Prefer internal panel (DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000), else first active path.
            int chosen = 0;
            for (int i = 0; i < pathCount; i++)
            {
                if (paths[i].targetInfo.outputTechnology == 0x80000000u)
                {
                    chosen = i;
                    break;
                }
            }

            var req = new DisplayConfigGetAdvancedColorInfo
            {
                header = new DisplayConfigDeviceInfoHeader
                {
                    type = DisplayConfigDeviceInfoGetAdvancedColorInfo,
                    size = (uint)Marshal.SizeOf<DisplayConfigGetAdvancedColorInfo>(),
                    adapterId = paths[chosen].targetInfo.adapterId,
                    id = paths[chosen].targetInfo.id
                }
            };
            if (DisplayConfigGetDeviceInfo(ref req) != 0)
                return (null, null);

            bool hdrSupported = (req.value & 0x1u) != 0;
            int? bits = req.bitsPerColorChannel is >= 6 and <= 16 ? (int)req.bitsPerColorChannel : null;
            return (bits, hdrSupported);
        }
        catch
        {
            return (null, null);
        }
    }
}
