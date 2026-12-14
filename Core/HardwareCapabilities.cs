using System.Runtime.InteropServices;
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
    bool? SupportsHonorWinModesOverride = null);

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
    LaptopVendor Vendor = LaptopVendor.Generic)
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
    private static readonly Lock Gate = new();
    private static HardwareProfile? _cached;

    /// <summary>
    /// Справочный каталог основных линеек HONOR MagicBook (2023–2026) + универсальный ноутбук
    /// для симуляционного тестирования всех аппаратных веток.
    /// </summary>
    internal static readonly HonorModelSpec[] KnownModelArchetypes =
    [
        new(
            "HONOR MagicBook Pro 16 HUNTER 2024 (RTX 4060)",
            "DRA-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H", true, true, true, true, 60, 165, "NVIDIA GeForce RTX 4060 Laptop GPU", false),
            HonorArchetype.FlagshipNvidiaDgpu),
        new(
            "HONOR MagicBook Pro 16 HUNTER 2025 / HONOR Win (RTX 5060, 5 modes)",
            "DRB-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 16 HUNTER 2025", "DRB-XX", "HONOR", "Intel(R) Core(TM) Ultra 9 285H", true, true, true, true, 60, 165, "NVIDIA GeForce RTX 5060 Laptop GPU", true),
            HonorArchetype.FlagshipNvidiaDgpu),
        new(
            "HONOR MagicBook Pro 14 (2025/2026, Intel Arc iGPU)",
            "FMB-XX",
            new HardwareProbeInput("HONOR MagicBook Pro 14", "FMB-XX", "HONOR", "Intel(R) Core(TM) Ultra 9 285H", false, true, true, true, 60, 120),
            HonorArchetype.FlagshipIntelIgpu),
        new(
            "HONOR MagicBook Art 14 (2024/2025, OLED + Magnetic Camera)",
            "MRA-XX",
            new HardwareProbeInput("HONOR MagicBook Art 14", "MRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H", false, true, true, true, 60, 120),
            HonorArchetype.UltrabookArt),
        new(
            "HONOR MagicBook X 14 Pro (AMD Ryzen 7 7840HS, Radeon 780M)",
            "BRN-XX",
            new HardwareProbeInput("HONOR MagicBook X 14 Pro", "BRN-XX", "HONOR", "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", false, true, false, false, 60, 120),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X14 / X16 Plus AMD (Ryzen 7 8845HS, Radeon 780M)",
            "BRN-XX",
            new HardwareProbeInput("HONOR MagicBook X 16 Plus 2024", "BRN-XX", "HONOR", "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics", false, true, false, false, 60, 120),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X16 AMD 2025 (Ryzen 5 6600H, 60 Hz)",
            "BRM-XX",
            new HardwareProbeInput("HONOR MagicBook X 16 2025", "BRM-XX", "HONOR", "AMD Ryzen 5 6600H with Radeon Graphics", false, true, false, false, 60, 60),
            HonorArchetype.AmdIgpu),
        new(
            "HONOR MagicBook X14 / X16 Intel (2023–2026, i5-13420H / Core Series 3)",
            "FRI-XX",
            new HardwareProbeInput("HONOR MagicBook X 14 2024", "FRI-XX", "HONOR", "13th Gen Intel(R) Core(TM) i5-13420H", false, true, false, false, 60, 60),
            HonorArchetype.ClassicIntelIgpu),
        new(
            "HUAWEI MateBook X Pro 2024 (Intel Core Ultra, 120Hz)",
            "VGHH-XX",
            new HardwareProbeInput("HUAWEI MateBook X Pro", "VGHH-XX", "HUAWEI", "Intel(R) Core(TM) Ultra 9 185H", false, true, false, true, 60, 120),
            HonorArchetype.FlagshipIntelIgpu),
        new(
            "Generic Windows Laptop (Non-Honor Fallback)",
            "GENERIC",
            new HardwareProbeInput("Generic Laptop", "GENERIC-MB", "Contoso", "AMD Ryzen 7 7840U", false, false, false, false, 60, 120),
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

    internal static IntegratedGpuVendor DetectIgpuVendor(CpuVendor cpuVendor, string? cpuName) => cpuVendor switch
    {
        CpuVendor.Intel => IntegratedGpuVendor.Intel,
        CpuVendor.Amd => IntegratedGpuVendor.Amd,
        CpuVendor.Arm => IntegratedGpuVendor.Qualcomm,
        _ when cpuName?.Contains("Radeon", StringComparison.OrdinalIgnoreCase) == true => IntegratedGpuVendor.Amd,
        _ when cpuName?.Contains("Iris", StringComparison.OrdinalIgnoreCase) == true
            || cpuName?.Contains("Arc", StringComparison.OrdinalIgnoreCase) == true => IntegratedGpuVendor.Intel,
        _ => IntegratedGpuVendor.Unknown
    };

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
        var igpuVendor = DetectIgpuVendor(cpuVendor, cpu);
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
            vendor);
    }

    /// <summary>
    /// Возвращает стартовую раскладку меню трея, адаптированную под конкретное железо ноутбука.
    /// Неприменимые функции скрываются, а на моделях без dGPU на передний план выходят
    /// профили производительности, управление CPU/iGPU и частота экрана.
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

            // Пользователям без dGPU важно быстро управлять CPU/iGPU и профилями для игр и батареи.
            layout["perf_profiles"] = TrayMenuPlacement.Main;
            layout["turbo_boost"] = TrayMenuPlacement.Main;
            layout["igpu_mode"] = TrayMenuPlacement.Main;

            if (!profile.HasMultipleRefreshRates)
                layout["auto_power"] = TrayMenuPlacement.Hidden;
        }
        else
        {
            layout["perf_profiles"] = TrayMenuPlacement.Main;
            layout["igpu_mode"] = TrayMenuPlacement.Extra;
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
        }
        else
        {
            // На ноутбуках HONOR настройка хоткеев и Fn+F10–F12 уже встроена в «Клавиатура и подсветка» (основное меню),
            // поэтому дублировать их в «Доп. настройках» по умолчанию не нужно.
            layout["fn_keys"] = TrayMenuPlacement.Hidden;
            layout["custom_hotkeys"] = TrayMenuPlacement.Hidden;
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
            _cached = null;
    }

    private static HardwareProfile DetectLive()
    {
        string model = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "")) ?? "";
        string board = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "")) ?? "";
        string manufacturer = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", "")) ?? "";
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
            minHz, maxHz, nvidiaName));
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
