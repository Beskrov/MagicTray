using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MagicTray;

internal enum CpuVendor
{
    Unknown = 0,
    Intel = 1,
    Amd = 2,
    Arm = 3
}

internal enum IntegratedGpuVendor
{
    Unknown = 0,
    Intel = 1,
    Amd = 2,
    Qualcomm = 3
}

internal enum LaptopVendor
{
    Generic = 0,
    Honor = 1,
    Huawei = 2
}

internal enum HonorArchetype
{
    GenericWindowsLaptop = 0,
    FlagshipNvidiaDgpu = 1,
    FlagshipIntelIgpu = 2,
    UltrabookArt = 3,
    AmdIgpu = 4,
    ClassicIntelIgpu = 5
}

internal readonly record struct HardwareProbeInput(
    string ModelName,
    string BoardName,
    string Manufacturer,
    string CpuName,
    bool HasDiscreteNvidiaGpu,
    bool HasHonorWmi,
    bool HasGoodixTouchpad,
    bool HasSpatialAudioApo,
    int MinRefreshHz,
    int MaxRefreshHz,
    string DiscreteGpuName = "",
    bool? SupportsHonorWinModesOverride = null,
    string SystemFamily = "",
    IReadOnlyList<string>? DisplayAdapters = null);

internal sealed record HardwareProfile(
    string ModelName,
    string BoardName,
    string CpuName,
    CpuVendor CpuVendor,
    IntegratedGpuVendor IgpuVendor,
    bool HasDiscreteNvidiaGpu,
    bool IsHonorDevice,
    bool HasHonorWmi,
    bool HasGoodixTouchpad,
    bool HasSpatialAudioApo,
    bool HasMagneticCamera,
    int MinRefreshHz,
    int MaxRefreshHz,
    HonorArchetype Archetype,
    string DiscreteGpuName = "",
    bool? SupportsHonorWinModesOverride = null,
    LaptopVendor Vendor = LaptopVendor.Generic,
    string SystemFamily = "")
{
    internal bool IsHuaweiDevice => Vendor == LaptopVendor.Huawei;
    internal bool IsHonorOrHuaweiDevice => IsHonorDevice || IsHuaweiDevice;
    internal string VendorBrandName => Vendor switch
    {
        LaptopVendor.Huawei => "HUAWEI",
        LaptopVendor.Honor => "HONOR",
        _ => "Windows"
    };
    internal bool HasHighRefreshDisplay => MaxRefreshHz > MinRefreshHz && MaxRefreshHz >= 90;
    internal bool HasMultipleRefreshRates => MaxRefreshHz > MinRefreshHz;
    internal bool IsIgpuOnly => !HasDiscreteNvidiaGpu;
    internal bool SupportsHunterMode => HasHonorWmi && HasDiscreteNvidiaGpu;
    internal bool SupportsHonorWinModes => HasHonorWmi
        && (SupportsHonorWinModesOverride ?? BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask));
}

internal readonly record struct SmbiosIdentity(
    string Manufacturer,
    string ProductName,
    string Family,
    string BoardManufacturer,
    string BoardProduct);

internal readonly record struct HonorModelSpec(
    string DisplayName,
    string BoardHint,
    HardwareProbeInput Probe,
    HonorArchetype ExpectedArchetype);

/// <summary>
/// Определяет аппаратный профиль текущего ноутбука без пробуждения спящей dGPU (D3cold).
/// На основе возможностей железа формирует адаптивный стартовый набор меню и пресеты профилей.
/// </summary>
internal static class HardwareCapabilities
{
    private const uint RsmbSignature = 0x52534D42u; // 'RSMB' big-endian

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(
        uint firmwareTableProviderSignature,
        uint firmwareTableId,
        byte[]? pFirmwareTableBuffer,
        uint bufferSize);

    private static readonly Lock Gate = new();
    private static HardwareProfile? _cached;
    private static bool _smbiosProbed;
    private static SmbiosIdentity? _cachedSmbios;

    private static string CleanSmbiosField(string? value)
    {
        string s = (value ?? string.Empty).Trim();
        if (s.Length == 0)
            return string.Empty;
        if (s.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Default string", StringComparison.OrdinalIgnoreCase)
            || s.Equals("System Product Name", StringComparison.OrdinalIgnoreCase)
            || s.Equals("System manufacturer", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Not Specified", StringComparison.OrdinalIgnoreCase)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            || s.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return s;
    }

    internal static SmbiosIdentity? ParseRawSmbiosTable(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 8)
            return null;

        uint tableLen = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        int end = Math.Min(raw.Length, 8 + (int)Math.Min(tableLen, (uint)(raw.Length - 8)));
        int pos = 8;

        string manufacturer = "";
        string productName = "";
        string family = "";
        string boardManufacturer = "";
        string boardProduct = "";

        while (pos + 4 <= end)
        {
            byte type = raw[pos];
            int len = raw[pos + 1];
            if (len < 4 || pos + len > end)
                break;

            int strStart = pos + len;
            int strEnd = strStart;
            var strings = new List<string>(8);
            while (strEnd < end)
            {
                if (raw[strEnd] == 0)
                {
                    if (strEnd == strStart)
                    {
                        strEnd += (strEnd + 1 < end && raw[strEnd + 1] == 0) ? 2 : 1;
                        break;
                    }
                    strings.Add(Encoding.ASCII.GetString(raw.Slice(strStart, strEnd - strStart)));
                    strStart = strEnd + 1;
                    strEnd = strStart;
                    if (strEnd < end && raw[strEnd] == 0)
                    {
                        strEnd++;
                        break;
                    }
                }
                else
                {
                    strEnd++;
                }
            }

            string GetStr(int index)
                => index >= 1 && index <= strings.Count ? CleanSmbiosField(strings[index - 1]) : string.Empty;

            if (type == 1)
            {
                if (len > 4 && manufacturer.Length == 0) manufacturer = GetStr(raw[pos + 4]);
                if (len > 5 && productName.Length == 0) productName = GetStr(raw[pos + 5]);
                if (len > 26 && family.Length == 0) family = GetStr(raw[pos + 26]);
            }
            else if (type == 2)
            {
                if (len > 4 && boardManufacturer.Length == 0) boardManufacturer = GetStr(raw[pos + 4]);
                if (len > 5 && boardProduct.Length == 0) boardProduct = GetStr(raw[pos + 5]);
            }
            else if (type == 127)
            {
                break;
            }

            pos = strEnd;
        }

        if (manufacturer.Length == 0 && productName.Length == 0 && family.Length == 0
            && boardManufacturer.Length == 0 && boardProduct.Length == 0)
            return null;

        return new SmbiosIdentity(manufacturer, productName, family, boardManufacturer, boardProduct);
    }

    internal static SmbiosIdentity? TryReadSmbiosIdentity()
    {
        lock (Gate)
        {
            if (_smbiosProbed)
                return _cachedSmbios;
            _smbiosProbed = true;
            try
            {
                uint size = GetSystemFirmwareTable(RsmbSignature, 0, null, 0);
                if (size is < 8 or > 1_048_576)
                    return null;
                byte[] buffer = new byte[size];
                uint read = GetSystemFirmwareTable(RsmbSignature, 0, buffer, size);
                if (read < 8 || read > size)
                    return null;
                _cachedSmbios = ParseRawSmbiosTable(buffer.AsSpan(0, (int)read));
            }
            catch
            {
                _cachedSmbios = null;
            }
            return _cachedSmbios;
        }
    }

    /// <summary>
    /// Справочный каталог основных линеек HONOR MagicBook (2023–2026) + универсальный ноутбук
    /// для симуляционного тестирования всех аппаратных веток.
    /// </summary>
    internal static readonly HonorModelSpec[] KnownModelArchetypes =
    [
        new(
            "HONOR MagicBook Pro 16 HUNTER 2024 (RTX 4060)",
            "DRA-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H", true, true, true, true, 60, 165, "NVIDIA GeForce RTX 4060 Laptop GPU", false, "MagicBook Pro 16", ["Intel(R) Arc(TM) Graphics", "NVIDIA GeForce RTX 4060 Laptop GPU"]),
            HonorArchetype.FlagshipNvidiaDgpu),
        new(
            "HONOR MagicBook Pro 16 HUNTER 2025 / HONOR Win (RTX 5060, 5 modes)",
            "DRB-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 16 HUNTER 2025", "DRB-XX", "HONOR", "Intel(R) Core(TM) Ultra 9 285H", true, true, true, true, 60, 165, "NVIDIA GeForce RTX 5060 Laptop GPU", true, "MagicBook Pro 16", ["Intel(R) Arc(TM) Graphics", "NVIDIA GeForce RTX 5060 Laptop GPU"]),
            HonorArchetype.FlagshipNvidiaDgpu),
        new(
            "HONOR MagicBook Pro 14 (2025/2026, Intel Arc iGPU)",
            "FMB-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 14", "FMB-XX", "HONOR", "Intel(R) Core(TM) Ultra 9 285H", false, true, true, true, 60, 120, "", null, "MagicBook Pro 14", ["Intel(R) Arc(TM) Graphics"]),
            HonorArchetype.FlagshipIntelIgpu),
        new(
            "HONOR MagicBook Art 14 (2024/2025, OLED + Magnetic Camera)",
            "MRA-XX",
            new HardwareProbeInput("HONOR MagicBook Art 14", "MRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H", false, true, true, true, 60, 120, "", null, "MagicBook Art 14", ["Intel(R) Arc(TM) Graphics"]),
            HonorArchetype.UltrabookArt),
        new(
            "HONOR MagicBook X 14 Pro (AMD Ryzen 7 7840HS, Radeon 780M)",
            "BRN-XX",
            new HardwareProbeInput("HONOR MagicBook X 14 Pro", "BRN-XX", "HONOR", "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", false, true, false, false, 60, 120, "", null, "MagicBook X 14 Pro", ["AMD Radeon(TM) 780M Graphics"]),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X14 / X16 Plus AMD (Ryzen 7 8845HS, Radeon 780M)",
            "BRN-XX",
            new HardwareProbeInput("HONOR MagicBook X 16 Plus 2024", "BRN-XX", "HONOR", "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics", false, true, false, false, 60, 120, "", null, "MagicBook X 16 Plus", ["AMD Radeon(TM) 780M Graphics"]),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X16 AMD 2025 (Ryzen 5 6600H, 60 Hz)",
            "BRM-XX",
            new HardwareProbeInput("HONOR MagicBook X 16 2025", "BRM-XX", "HONOR", "AMD Ryzen 5 6600H with Radeon Graphics", false, true, false, false, 60, 60, "", null, "MagicBook X 16", ["AMD Radeon(TM) Graphics"]),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X14 / X16 Intel (2023–2026, i5-13420H / Core Series 3)",
            "FRI-XX",
            new HardwareProbeInput("HONOR MagicBook X 14 2024", "FRI-XX", "HONOR", "13th Gen Intel(R) Core(TM) i5-13420H", false, true, false, false, 60, 60, "", null, "MagicBook X 14", ["Intel(R) UHD Graphics"]),
            HonorArchetype.ClassicIntelIgpu),
        new(
            "HUAWEI MateBook X Pro 2024 (Intel Core Ultra, 120Hz)",
            "VGHH-XX",
            new HardwareProbeInput("HUAWEI MateBook X Pro", "VGHH-XX", "HUAWEI", "Intel(R) Core(TM) Ultra 9 185H", false, true, false, true, 60, 120, "", null, "MateBook X Pro", ["Intel(R) Arc(TM) Graphics"]),
            HonorArchetype.FlagshipIntelIgpu),
        new(
            "Generic Windows Laptop (Non-Honor Fallback)",
            "GENERIC",
            new HardwareProbeInput("Generic Laptop", "GENERIC-MB", "Contoso", "AMD Ryzen 7 7840U", false, false, false, false, 60, 120, "", null, "", ["AMD Radeon(TM) 780M Graphics"]),
            HonorArchetype.GenericWindowsLaptop)
    ];

    internal static CpuVendor DetectCpuVendor(string? cpuName)
    {
        if (string.IsNullOrWhiteSpace(cpuName))
            return CpuVendor.Unknown;
        if (cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return CpuVendor.Intel;
        if (cpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            return CpuVendor.Amd;
        if (cpuName.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("ARM", StringComparison.OrdinalIgnoreCase))
            return CpuVendor.Arm;
        return CpuVendor.Unknown;
    }

    internal static IntegratedGpuVendor DetectIgpuVendor(IReadOnlyCollection<string>? displayAdapters)
    {
        if (displayAdapters is null || displayAdapters.Count == 0)
            return IntegratedGpuVendor.Unknown;

        foreach (string raw in displayAdapters)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            // Skip NVIDIA discrete adapters and Microsoft Basic/WARP software renderers.
            if (raw.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("RTX", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("GTX", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Quadro", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                continue;

            if (raw.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("BasicDisplay", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("WARP", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("VEN_1414", StringComparison.OrdinalIgnoreCase))
                continue;

            if (raw.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Iris", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Arc", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("UHD", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase))
                return IntegratedGpuVendor.Intel;

            if (raw.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Vega", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase))
                return IntegratedGpuVendor.Amd;

            if (raw.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("Adreno", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("VEN_5143", StringComparison.OrdinalIgnoreCase)
                || raw.Contains("QCOM", StringComparison.OrdinalIgnoreCase))
                return IntegratedGpuVendor.Qualcomm;
        }

        return IntegratedGpuVendor.Unknown;
    }

    private static IntegratedGpuVendor DetectIgpuVendorFallback(bool hasDiscreteNvidiaGpu, string? cpuName)
    {
        // Never infer an iGPU on systems with a discrete NVIDIA GPU when real adapter list is absent
        // (protects iGPU-less CPUs like AMD Ryzen 7 7435HS + RTX 4060).
        if (hasDiscreteNvidiaGpu || string.IsNullOrWhiteSpace(cpuName))
            return IntegratedGpuVendor.Unknown;

        if (cpuName.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return IntegratedGpuVendor.Amd;
        if (cpuName.Contains("Iris", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("Arc", StringComparison.OrdinalIgnoreCase))
            return IntegratedGpuVendor.Intel;
        if (cpuName.Contains("Adreno", StringComparison.OrdinalIgnoreCase))
            return IntegratedGpuVendor.Qualcomm;
        return IntegratedGpuVendor.Unknown;
    }

    internal static HardwareProfile Classify(HardwareProbeInput probe)
    {
        string model = (probe.ModelName ?? "").Trim();
        string board = (probe.BoardName ?? "").Trim();
        string manufacturer = (probe.Manufacturer ?? "").Trim();
        string cpu = (probe.CpuName ?? "").Trim();

        bool isHuaweiExplicit = manufacturer.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase)
            || model.Contains("MateBook", StringComparison.OrdinalIgnoreCase)
            || model.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase)
            || board.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase);

        bool isHonorExplicit = manufacturer.Contains("HONOR", StringComparison.OrdinalIgnoreCase)
            || model.Contains("MagicBook", StringComparison.OrdinalIgnoreCase)
            || model.Contains("HONOR", StringComparison.OrdinalIgnoreCase);

        LaptopVendor vendor = isHuaweiExplicit && !isHonorExplicit
            ? LaptopVendor.Huawei
            : (isHonorExplicit || probe.HasHonorWmi ? LaptopVendor.Honor : LaptopVendor.Generic);

        bool isHonor = vendor == LaptopVendor.Honor;
        bool isHuawei = vendor == LaptopVendor.Huawei;

        var cpuVendor = DetectCpuVendor(cpu);
        var igpuVendor = probe.DisplayAdapters is not null
            ? DetectIgpuVendor(probe.DisplayAdapters)
            : DetectIgpuVendorFallback(probe.HasDiscreteNvidiaGpu, cpu);
        bool hasMagneticCamera = isHonor && model.Contains("Art 14", StringComparison.OrdinalIgnoreCase);

        HonorArchetype archetype;
        if (!isHonor && !isHuawei && !probe.HasHonorWmi)
        {
            archetype = HonorArchetype.GenericWindowsLaptop;
        }
        else if (probe.HasDiscreteNvidiaGpu)
        {
            archetype = HonorArchetype.FlagshipNvidiaDgpu;
        }
        else if (hasMagneticCamera)
        {
            archetype = HonorArchetype.UltrabookArt;
        }
        else if (cpuVendor == CpuVendor.Amd)
        {
            archetype = HonorArchetype.AmdIgpu;
        }
        else if (model.Contains("Pro", StringComparison.OrdinalIgnoreCase)
            || cpu.Contains("Ultra", StringComparison.OrdinalIgnoreCase)
            || probe.MaxRefreshHz >= 120)
        {
            archetype = HonorArchetype.FlagshipIntelIgpu;
        }
        else
        {
            archetype = HonorArchetype.ClassicIntelIgpu;
        }

        int minHz = probe.MinRefreshHz > 0 ? probe.MinRefreshHz : 60;
        int maxHz = Math.Max(minHz, probe.MaxRefreshHz > 0 ? probe.MaxRefreshHz : minHz);

        return new HardwareProfile(
            model,
            board,
            cpu,
            cpuVendor,
            igpuVendor,
            probe.HasDiscreteNvidiaGpu,
            isHonor,
            probe.HasHonorWmi,
            probe.HasGoodixTouchpad,
            probe.HasSpatialAudioApo,
            hasMagneticCamera,
            minHz,
            maxHz,
            archetype,
            (probe.DiscreteGpuName ?? "").Trim(),
            probe.SupportsHonorWinModesOverride,
            vendor,
            (probe.SystemFamily ?? "").Trim());
    }

    /// <summary>
    /// Возвращает стартовую раскладку меню трея на базе стандартной схемы по умолчанию:
    /// скрывает неподдерживаемые функции, а на моделях без dGPU выносит Turbo Boost и iGPU в основное меню.
    /// </summary>
    internal static Dictionary<string, TrayMenuPlacement> BuildInitialMenuLayout(HardwareProfile profile)
    {
        var layout = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in TrayMenuVisibility.Sections)
            layout[s.Id] = s.DefaultPlacement;

        // 1. Ноутбуки без дискретной NVIDIA (Intel Arc / Iris Xe / AMD Radeon)
        if (!profile.HasDiscreteNvidiaGpu)
        {
            layout["dgpu"] = TrayMenuPlacement.Hidden;
            layout["gpu_oc"] = TrayMenuPlacement.Hidden;
            layout["hunter_mode"] = TrayMenuPlacement.Hidden;

            // На моделях без dGPU выносим Turbo Boost и режим iGPU в основное меню.
            layout["turbo_boost"] = TrayMenuPlacement.Main;
            layout["igpu_mode"] = TrayMenuPlacement.Main;

            if (!profile.HasMultipleRefreshRates)
                layout["auto_power"] = TrayMenuPlacement.Hidden;
        }

        // 2. Ноутбуки без тачпада Goodix (например, MagicBook X14/X16)
        if (!profile.HasGoodixTouchpad)
            layout["touchpad"] = TrayMenuPlacement.Hidden;

        // 3. Ноутбуки без пространственного звука Honor APO
        if (!profile.HasSpatialAudioApo)
            layout["spatial_audio"] = TrayMenuPlacement.Hidden;

        // 4. Не-Honor ноутбуки (универсальный fallback-режим Windows)
        if (!profile.HasHonorWmi)
        {
            layout["charge_limit"] = TrayMenuPlacement.Hidden;
            layout["power_mode"] = TrayMenuPlacement.Hidden;
            layout["hunter_mode"] = TrayMenuPlacement.Hidden;
            layout["charge_turbo"] = TrayMenuPlacement.Hidden;
            layout["fan_dust_clean"] = TrayMenuPlacement.Hidden;
            layout["lid_power_on"] = TrayMenuPlacement.Hidden;
            layout["keyboard"] = TrayMenuPlacement.Hidden;
            layout["drivers"] = TrayMenuPlacement.Hidden;
            layout["fn_keys"] = TrayMenuPlacement.Hidden;
            layout["bios_brightness"] = TrayMenuPlacement.Hidden;
        }

        return layout;
    }

    /// <summary>Краткая локализованная сводка обнаруженного профиля железа.</summary>
    internal static string DescribeProfile(HardwareProfile p)
    {
        string gpuPart = p.HasDiscreteNvidiaGpu
            ? (!string.IsNullOrWhiteSpace(p.DiscreteGpuName) ? p.DiscreteGpuName : "NVIDIA dGPU")
            : p.IgpuVendor switch
            {
                IntegratedGpuVendor.Intel => "Intel iGPU",
                IntegratedGpuVendor.Amd => "AMD Radeon iGPU",
                IntegratedGpuVendor.Qualcomm => "Qualcomm Adreno",
                _ => "iGPU"
            };
        string hzUnit = L.T("Гц", "Hz", "Hz");
        string hzPart = p.HasMultipleRefreshRates ? $"{p.MinRefreshHz}/{p.MaxRefreshHz} {hzUnit}" : $"{p.MaxRefreshHz} {hzUnit}";
        string brandPart = p.SupportsHonorWinModes
            ? L.T("HONOR Win BIOS (5 режимов)", "HONOR Win BIOS (5 modes)", "HONOR Win BIOS（5 模式）")
            : p.HasHonorWmi
                ? "HONOR BIOS"
                : L.T("Универсальный Windows", "Generic Windows", "通用 Windows");
        return $"{brandPart} • {gpuPart} • {hzPart}";
    }

    internal static HardwareProfile Current
    {
        get
        {
            lock (Gate)
                return _cached ??= DetectLive();
        }
    }

    internal static void ResetCache()
    {
        lock (Gate)
        {
            _cached = null;
            _smbiosProbed = false;
            _cachedSmbios = null;
        }
    }

    private static HardwareProfile DetectLive()
    {
        var rsmb = TryReadSmbiosIdentity();
        string regModel = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "")) ?? "";
        string regBoard = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "")) ?? "";
        string regManufacturer = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", "")) ?? "";
        string regFamily = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemFamily", "")) ?? "";
        string model = !string.IsNullOrWhiteSpace(rsmb?.ProductName) ? rsmb.Value.ProductName : regModel;
        string board = !string.IsNullOrWhiteSpace(rsmb?.BoardProduct) ? rsmb.Value.BoardProduct : regBoard;
        string manufacturer = !string.IsNullOrWhiteSpace(rsmb?.Manufacturer) ? rsmb.Value.Manufacturer : regManufacturer;
        string systemFamily = !string.IsNullOrWhiteSpace(rsmb?.Family) ? rsmb.Value.Family : regFamily;
        string cpu = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "")) ?? "";

        bool hasNvidia = false;
        string nvidiaName = "";
        try
        {
            hasNvidia = GpuController.HasDiscreteGpu();
            if (hasNvidia)
                nvidiaName = ProbeDiscreteNvidiaName();
        }
        catch { }

        var displayAdapters = GpuController.EnumerateActiveDisplayAdapterDescriptions();
        if (displayAdapters.Count == 0)
            displayAdapters = ProbeDisplayAdaptersFromRegistry();

        bool hasHonorWmi = ProbeHonorWmiPresence();
        bool hasGoodix = ProbeGoodixPresence();
        bool hasApo = false;
        try { hasApo = SpatialAudioController.IsSupported(); } catch { }

        var rates = GpuController.GetSupportedRefreshRates();
        int minHz = rates.Count > 0 ? rates[0] : (HardwareSettings.BuiltInMinRefreshHz ?? 60);
        int maxHz = rates.Count > 0 ? rates[^1] : (HardwareSettings.BuiltInMaxRefreshHz ?? 60);

        return Classify(new HardwareProbeInput(
            model, board, manufacturer, cpu,
            hasNvidia, hasHonorWmi, hasGoodix, hasApo,
            minHz, maxHz, nvidiaName,
            SystemFamily: systemFamily,
            DisplayAdapters: displayAdapters));
    }

    private static IReadOnlyList<string> ProbeDisplayAdaptersFromRegistry()
    {
        var adapters = new List<string>();
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return adapters;
            foreach (var subName in cls.GetSubKeyNames())
            {
                if (!int.TryParse(subName, out _)) continue;
                using var sub = cls.OpenSubKey(subName);
                string desc = Convert.ToString(sub?.GetValue("DriverDesc")) ?? "";
                string matchId = Convert.ToString(sub?.GetValue("MatchingDeviceId")) ?? "";
                string entry = $"{desc} {matchId}".Trim();
                if (!string.IsNullOrWhiteSpace(entry))
                    adapters.Add(entry);
            }
        }
        catch { }
        return adapters;
    }

    /// <summary>
    /// Читает имя NVIDIA GPU из реестра адаптеров дисплея за &lt;1 мс без пробуждения спящей dGPU (D3cold).
    /// </summary>
    private static string ProbeDiscreteNvidiaName()
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return "";
            foreach (var subName in cls.GetSubKeyNames())
            {
                if (!int.TryParse(subName, out _)) continue;
                using var sub = cls.OpenSubKey(subName);
                string desc = Convert.ToString(sub?.GetValue("DriverDesc")) ?? "";
                if (desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                    return desc.Trim();
            }
        }
        catch { }
        return "";
    }

    private static bool ProbeHonorWmiPresence()
    {
        try
        {
            return HonorWmiSession.IsInterfacePresent()
                || HardwareSettings.BatteryProtection.HasValue;
        }
        catch
        {
            return false;
        }
    }

    private static bool ProbeGoodixPresence()
    {
        try
        {
            return HidDevice.Enumerate()
                .Any(d => TouchpadVendorLink.SupportedDevices.Contains((d.VendorId, d.ProductId))
                       && d.UsagePage >= 0xFF00);
        }
        catch
        {
            return false;
        }
    }
}
