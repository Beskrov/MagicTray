using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal enum TrayMenuPlacement
{
    Main = 0,
    Extra = 1,
    Hidden = 2
}

internal enum ConstructorFilterMode
{
    All = 0,
    NoBackground = 1,
    BackgroundOnly = 2,
    AdminOnly = 3
}

/// <summary>
/// Гибкий конструктор меню трея 2.0:
/// - 3-позиционное размещение («Основное меню», «Доп. настройки», «Скрыто»);
/// - адаптивный стартовый набор под характеристики текущего ноутбука;
/// - краткие метки «Фон» (нужна работа приложения в фоне) и «Админ» (нужны права администратора);
/// - фильтр по фоновой активности и кнопка быстрого отключения всех фоновых сервисов.
/// </summary>
internal static class TrayMenuVisibility
{
    private const string SettingsPath = @"Software\MagicTray";
    private const string LegacyHiddenValueName = "TrayHiddenSections";
    private const string LayoutValueName = "TrayMenuLayout";

    internal readonly record struct SectionDef(
        string Id,
        string Group,
        string Ru,
        string En,
        string Zh,
        TrayMenuPlacement DefaultPlacement,
        bool RequiresBackground,
        bool RequiresAdmin);

    internal static readonly SectionDef[] Sections =
    [
        // --- Питание, батарея и производительность ---
        new("perf_profiles", "power", "Профили настроек и сценарии (5 слотов)", "Custom profiles & scenarios (5 slots)", "自定义配置与场景（5 个槽位）", TrayMenuPlacement.Main, RequiresBackground: true, RequiresAdmin: false),
        new("charge_limit", "power", "Ограничение заряда (+ 100% один раз)", "Charge limit (+ 100% once)", "充电限制（含单次 100%）", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: true),
        new("power_mode", "power", "Производительный режим (отдельно в меню)", "Performance mode (standalone item)", "性能模式（独立菜单项）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("dgpu", "power", "Дискретная видеокарта NVIDIA (dGPU)", "NVIDIA discrete GPU (dGPU)", "NVIDIA 独立显卡 (dGPU)", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: true),
        new("hunter_mode", "power", "Режим HUNTER (макс. мощность)", "HUNTER mode (max power)", "HUNTER 模式（最高性能）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("gpu_oc", "power", "Разгон NVIDIA GPU (NVAPI) и лимит FPS", "NVIDIA GPU Overclock (NVAPI) & FPS cap", "NVIDIA 显卡超频 (NVAPI) 与帧率上限", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: true),
        new("turbo_boost", "power", "Turbo Boost CPU (4 режима)", "CPU Turbo Boost (4 modes)", "CPU 睿频（4 档模式）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("igpu_mode", "power", "Встроенная графика iGPU (Intel / AMD)", "Integrated GPU power mode (Intel / AMD)", "核显功耗模式 (Intel / AMD)", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("auto_power", "power", "Автоэкономия от батареи", "Auto battery saver", "电池自动省电", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: true),
        new("app_profiles", "power", "Автопрофили игр и программ (.exe)", "Game & app auto-profiles (.exe)", "游戏与应用自动配置 (.exe)", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("charge_turbo", "power", "Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: true),
        new("fan_dust_clean", "power", "Продувка вентиляторов от пыли (BIOS)", "Fan dust cleaning (BIOS)", "风扇除尘模式 (BIOS)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("lid_power_on", "power", "Включение ноутбука при открытии крышки (BIOS)", "Power on by opening lid (BIOS)", "开盖自动开机 (BIOS)", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: true),
        new("lid_wake", "power", "Пробуждение из сна при открытии крышки (Windows)", "Wake from sleep on lid open (Windows)", "开盖唤醒（Windows 睡眠）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("reboot_bios", "power", "Перезагрузка сразу в BIOS (UEFI)...", "Reboot directly into BIOS (UEFI)...", "直接重启进入 BIOS (UEFI)...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),

        // --- Экран, клавиатура и тачпад ---
        new("keyboard", "io", "Клавиатура (подсветка, таймер, Fn-Lock)", "Keyboard (backlight, timeout, Fn-Lock)", "键盘（背光、超时、Fn 锁定）", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: true),
        new("touchpad", "io", "Тачпад (вибрация, чувствительность, жесты)", "Touchpad (haptics, sensitivity, gestures)", "触控板（振动、压感与手势）", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("color_profiles", "io", "Цветовые профили экрана", "Display color profiles", "屏幕色彩配置文件", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: false),
        new("builtin_display", "io", "Отключить встроенный экран (монитор / удалёнка)", "Toggle built-in display (monitor / remote)", "关闭内置屏幕（外接 / 远程）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("screenshot_mode", "io", "Клавиша PrintScreen (Ножницы / буфер)", "PrintScreen mode (Snipping / clipboard)", "PrintScreen 截图模式（截图工具 / 剪贴板）", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("fn_keys", "io", "Настройка клавиш Fn + F10 / F11 / F12", "Configure Fn + F10 / F11 / F12 keys", "配置 Fn + F10 / F11 / F12 快捷键", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("custom_hotkeys", "io", "Пользовательские хоткеи...", "Custom global hotkeys...", "自定义全局快捷键...", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("comfort_display", "io", "Защита глаз / Электронная книга (цикл)", "Eye care / E-book display mode (cycle)", "护眼 / 电子书屏幕模式（循环）", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: false),
        new("create_color_profiles", "io", "Создать базовые профили экрана (EDID / sRGB / P3)...", "Create base display profiles (EDID / sRGB / P3)...", "创建基础屏幕色彩配置 (EDID / sRGB / P3)...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),

        // --- Инструменты и обслуживание ---
        new("drivers", "tools", "Драйвера и BIOS HONOR", "HONOR Drivers & BIOS", "HONOR 驱动与 BIOS", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("keep_awake", "tools", "Уснуть через... (таймер сна)", "Sleep in... (sleep timer)", "定时休眠", TrayMenuPlacement.Main, RequiresBackground: true, RequiresAdmin: false),
        new("remote_work", "tools", "Режим удалённой работы (закрытая крышка)", "Remote work mode (lid closed on AC)", "远程工作模式（插电合盖）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("clipboard_history", "tools", "Буфер обмена Windows (панель и хоткей)", "Windows Clipboard History (flyout & hotkey)", "Windows 剪贴板历史（浮窗与快捷键）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("circle_search", "tools", "Обведи и найди (OCR и поиск с экрана)", "Circle to Search (screen OCR & search)", "画圈搜索（屏幕文字识别与搜索）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("fan_noise_tester", "tools", "Анализатор шума вентиляторов (тестер)...", "Fan noise analyzer (trigger tester)...", "风扇噪音与触发源分析器...", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("spatial_audio", "tools", "Пространственный звук Honor (Spatial Audio)", "Honor Spatial Audio", "荣耀空间音频", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("driver_backup", "tools", "Бэкап драйверов и калибровки (.zip)...", "Backup drivers & calibration (.zip)...", "备份驱动程序与校色文件 (.zip)...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("unified_backup", "tools", "Единый бэкап и восстановление...", "Unified Backup & Restore...", "统一备份与还原...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("office_license", "tools", "Исправить лицензию Office (OEM)...", "Repair Office license (OEM)...", "修复 Office (OEM) 许可证...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("shadow_boost", "io", "Высветление теней для шутеров (цикл)", "Shooter shadow boost (cycle)", "射击暗部提亮（循环）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("blackout_curtain", "io", "Чёрная шторка (погасить экран)", "Blackout screen", "黑屏遮罩（熄屏不休眠）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("display_als_brightness", "io", "Автояркость экрана по датчику света (ALS)", "Display Adaptive Brightness (ALS)", "屏幕自适应亮度 (ALS)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("display_drr", "io", "Автогерцовка Windows (DRR)", "Windows Dynamic Refresh Rate (DRR)", "Windows 动态刷新率 (DRR)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("mic_mute", "io", "Микрофон: Вкл / Выкл (F7)", "Microphone mute toggle (F7)", "麦克风静音切换 (F7)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("camera_mute", "io", "Камера: Шторка приватности (F8)", "Camera privacy toggle (F8)", "摄像头隐私开关 (F8)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("wifi_toggle", "io", "Сеть: Wi-Fi (вкл/выкл)", "Wi-Fi (toggle)", "网络：Wi-Fi（开关）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("theme_toggle", "tools", "Тема оформления (Светлая ↔ Тёмная)", "Theme (Light ↔ Dark)", "主题配色（浅色 ↔ 深色）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("deck_constructor", "tools", "[⚠ Эксперим.] Конструктор пульта...", "[⚠ Exp.] Control Deck constructor...", "[⚠ 实验性] 控制台布局设置...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("pc_manager_compat", "tools", "Режим совместимости (PC Manager / OSD)...", "Compatibility mode (PC Manager / OSD)...", "兼容模式（电脑管家 / OSD）...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("experimental", "tools", "Экспериментальное...", "Experimental features...", "实验性功能...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("kvm_station", "tools", "[⚠ Эксперим.] Системник / KVM-станция", "[⚠ Exp.] Desktop / KVM Station", "[⚠ 实验性] 桌面 / KVM 工作站", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("touchpad_auto", "io", "[⚠ Эксперим.] Автоотключение тачпада от мыши", "[⚠ Exp.] Auto-disable touchpad on mouse", "[⚠ 实验性] 外接鼠标时自动禁用触控板", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: true),
        new("touchscreen_toggle", "io", "[⚠ Эксперим.] Сенсорный экран (HID)", "[⚠ Exp.] Touchscreen (HID)", "[⚠ 实验性] 触摸屏 (HID)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("fan_full_speed", "power", "[⚠ Эксперим.] Турбо-обдув вентиляторов 100%", "[⚠ Exp.] Full-speed fan 100%", "[⚠ 实验性] 全速强冷风扇 100%", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("bios_brightness", "io", "[⚠ Эксперим.] Яркость экрана через BIOS WMI", "[⚠ Exp.] BIOS WMI screen brightness step", "[⚠ 实验性] BIOS WMI 亮度步进", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false)
    ];

    private static readonly Dictionary<string, SectionDef> SectionMap =
        Sections.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

    internal static bool MatchesFilter(SectionDef sec, ConstructorFilterMode filter) => filter switch
    {
        ConstructorFilterMode.NoBackground => !sec.RequiresBackground,
        ConstructorFilterMode.BackgroundOnly => sec.RequiresBackground,
        ConstructorFilterMode.AdminOnly => sec.RequiresAdmin,
        _ => true
    };

    internal static Dictionary<string, TrayMenuPlacement> HideAllBackgroundSections(IDictionary<string, TrayMenuPlacement> layout)
    {
        var next = new Dictionary<string, TrayMenuPlacement>(layout, StringComparer.OrdinalIgnoreCase);
        foreach (var sec in Sections)
        {
            if (sec.RequiresBackground)
                next[sec.Id] = TrayMenuPlacement.Hidden;
        }
        return next;
    }

    internal readonly record struct SupportSnapshot(
        HardwareProfile Hardware,
        bool? DustCleanSupported,
        bool? CustomFanCurveSupported,
        bool? ChargeTurboSupported,
        bool? LidPowerOnSupported,
        bool AdaptiveBrightnessSupported = true,
        bool DrrSupported = true,
        bool TouchscreenSupported = true,
        bool CompatTargetDetected = true)
    {
        internal static SupportSnapshot CaptureCurrent() => new(
            HardwareCapabilities.Current,
            HardwareSettings.DustCleanSupported,
            HardwareSettings.CustomFanCurveSupported,
            HardwareSettings.ChargeTurboSupported,
            HardwareSettings.LidPowerOnSupported,
            GpuController.IsAdaptiveBrightnessSupported(),
            GpuController.IsDynamicRefreshRateSupported(),
            ExperimentalController.IsTouchscreenSupported(),
            PcManagerCompatService.HasConflictingSoftwareOrOsd()
                || HardwareSettings.PcManagerCompatMode != PcManagerCompatMode.Auto);
    }

    internal static string? GetUnsupportedReason(string sectionId, SupportSnapshot s)
    {
        switch (sectionId)
        {
            case "dgpu":
            case "gpu_oc":
                if (!s.Hardware.HasDiscreteNvidiaGpu)
                    return L.T("нет NVIDIA dGPU", "no NVIDIA dGPU", "无 NVIDIA 独显");
                return null;

            case "hunter_mode":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                if (!s.Hardware.HasDiscreteNvidiaGpu)
                    return L.T("нет NVIDIA dGPU", "no NVIDIA dGPU", "无 NVIDIA 独显");
                return null;

            case "auto_power":
                if (!s.Hardware.HasDiscreteNvidiaGpu && !s.Hardware.HasHighRefreshDisplay)
                    return L.T("нет dGPU и 120+ Гц", "no dGPU or 120+ Hz", "无独显且无高刷屏");
                return null;

            case "touchpad":
                if (!s.Hardware.HasGoodixTouchpad)
                    return L.T("нет тачпада Goodix", "no Goodix touchpad", "无 Goodix 触控板");
                return null;

            case "spatial_audio":
                if (!s.Hardware.HasSpatialAudioApo)
                    return L.T("нет Spatial Audio", "no Spatial Audio", "无空间音频");
                return null;

            case "fan_dust_clean":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                if (s.DustCleanSupported != true && s.CustomFanCurveSupported != true)
                    return L.T("нет в BIOS", "not in BIOS", "BIOS 不支持");
                return null;

            case "charge_turbo":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                if (s.ChargeTurboSupported == false)
                    return L.T("нет в BIOS", "not in BIOS", "BIOS 不支持");
                return null;

            case "lid_power_on":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                if (s.LidPowerOnSupported == false)
                    return L.T("нет в BIOS", "not in BIOS", "BIOS 不支持");
                return null;

            case "display_als_brightness":
                if (!s.AdaptiveBrightnessSupported)
                    return L.T("нет датчика света (ALS)", "no ALS sensor", "无环境光传感器");
                return null;

            case "display_drr":
                if (!s.DrrSupported)
                    return L.T("экран без DRR", "display lacks DRR", "屏幕不支持 DRR");
                return null;

            case "touchscreen_toggle":
                if (!s.TouchscreenSupported)
                    return L.T("нет сенсорного экрана", "no touchscreen", "无触摸屏硬件");
                return null;

            case "fan_full_speed":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                if (s.CustomFanCurveSupported != true)
                    return L.T("нет в BIOS", "not in BIOS", "BIOS 不支持");
                return null;

            case "pc_manager_compat":
                if (!s.CompatTargetDetected)
                    return L.T("нет PC Manager / OSD", "no PC Manager / OSD", "未安装管家/OSD");
                return null;

            case "charge_limit":
            case "power_mode":
            case "keyboard":
            case "drivers":
            case "fn_keys":
            case "bios_brightness":
                if (!s.Hardware.HasHonorWmi)
                    return L.T("нет HONOR BIOS", "no HONOR BIOS", "无 HONOR BIOS");
                return null;

            default:
                return null;
        }
    }

    internal static string ShortenSectionTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "";

        string t = title.Trim();
        if (t.EndsWith("...", StringComparison.Ordinal))
            t = t[..^3].TrimEnd();

        foreach (var (open, close) in new[] { (" (", ")"), ("（", "）") })
        {
            int idx = t.IndexOf(open, StringComparison.Ordinal);
            if (idx > 0 && t.EndsWith(close, StringComparison.Ordinal))
                t = t[..idx].TrimEnd();
        }
        return t;
    }

    internal static string FormatUnsupportedSummary(SupportSnapshot s)
    {
        var names = new List<string>();
        foreach (var sec in Sections)
        {
            if (GetUnsupportedReason(sec.Id, s) is not null)
                names.Add(ShortenSectionTitle(L.T(sec.Ru, sec.En, sec.Zh)));
        }

        if (names.Count == 0)
            return L.T(
                "Все функции поддерживаются на этом ноутбуке.",
                "All features are supported on this laptop.",
                "当前机型支持全部功能。");

        return L.T(
            $"Не поддерживается на этом ноутбуке ({names.Count}): {string.Join(", ", names)}.",
            $"Not supported on this laptop ({names.Count}): {string.Join(", ", names)}.",
            $"当前机型不支持（{names.Count}）：{string.Join("、", names)}。");
    }

    internal static string FormatRequirementTags(SectionDef sec)
    {
        if (sec.RequiresBackground && sec.RequiresAdmin)
            return L.T("[Фон • Админ]", "[Bg • Admin]", "[后台 • 管理员]");
        if (sec.RequiresBackground)
            return L.T("[Фон]", "[Bg]", "[后台]");
        if (sec.RequiresAdmin)
            return L.T("[Админ]", "[Admin]", "[管理员]");
        return L.T("[Без фона]", "[No bg]", "[无需后台]");
    }

    internal static HashSet<string> ParseHiddenSet(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    internal static string SerializeHiddenSet(IEnumerable<string> hiddenIds)
        => string.Join(",", hiddenIds.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));

    internal static Dictionary<string, TrayMenuPlacement> ParseLayout(string? rawLayout, string? legacyHiddenRaw = null)
    {
        var result = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in Sections)
            result[s.Id] = s.DefaultPlacement;

        // Миграция из старого списка скрытых разделов, если новой раскладки ещё нет.
        if (string.IsNullOrWhiteSpace(rawLayout) && !string.IsNullOrWhiteSpace(legacyHiddenRaw))
        {
            foreach (var id in ParseHiddenSet(legacyHiddenRaw))
                if (result.ContainsKey(id))
                    result[id] = TrayMenuPlacement.Hidden;
            return result;
        }

        if (string.IsNullOrWhiteSpace(rawLayout))
            return result;

        foreach (var token in rawLayout.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = token.IndexOf('=');
            if (eq <= 0 || eq >= token.Length - 1)
                continue;
            string id = token[..eq].Trim();
            string val = token[(eq + 1)..].Trim();
            if (!result.ContainsKey(id))
                continue;

            result[id] = val.ToUpperInvariant() switch
            {
                "M" or "MAIN" => TrayMenuPlacement.Main,
                "E" or "EXTRA" => TrayMenuPlacement.Extra,
                "H" or "HIDDEN" => TrayMenuPlacement.Hidden,
                _ => result[id]
            };
        }
        return result;
    }

    internal static string SerializeLayout(IDictionary<string, TrayMenuPlacement> layout)
    {
        var parts = new List<string>();
        foreach (var s in Sections)
        {
            if (!layout.TryGetValue(s.Id, out var p) || p == s.DefaultPlacement)
                continue;
            string code = p switch
            {
                TrayMenuPlacement.Main => "M",
                TrayMenuPlacement.Extra => "E",
                _ => "H"
            };
            parts.Add($"{s.Id}={code}");
        }
        return string.Join(';', parts);
    }

    internal static Dictionary<string, TrayMenuPlacement> LoadLayout()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsPath);
            string? rawLayout = key?.GetValue(LayoutValueName) as string;
            string? legacyHidden = key?.GetValue(LegacyHiddenValueName) as string;

            // Первый запуск (пользователь ещё не сохранял раскладку) — подбираем под железо ноутбука.
            if (rawLayout is null && string.IsNullOrWhiteSpace(legacyHidden))
                return HardwareCapabilities.BuildInitialMenuLayout(HardwareCapabilities.Current);

            return ParseLayout(rawLayout, legacyHidden);
        }
        catch
        {
            return HardwareCapabilities.BuildInitialMenuLayout(HardwareCapabilities.Current);
        }
    }

    internal static void SaveLayout(IDictionary<string, TrayMenuPlacement> layout)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsPath);
            key?.SetValue(LayoutValueName, SerializeLayout(layout), RegistryValueKind.String);
            key?.DeleteValue(LegacyHiddenValueName, throwOnMissingValue: false);
        }
        catch { }
    }

    internal static TrayMenuPlacement GetPlacement(string sectionId, IDictionary<string, TrayMenuPlacement>? cached = null)
    {
        if (cached is not null && cached.TryGetValue(sectionId, out var p))
            return p;
        return LoadLayout().TryGetValue(sectionId, out var loaded)
            ? loaded
            : (SectionMap.TryGetValue(sectionId, out var def) ? def.DefaultPlacement : TrayMenuPlacement.Extra);
    }

    internal static bool IsVisible(string sectionId) => GetPlacement(sectionId) != TrayMenuPlacement.Hidden;

    internal static string GroupTitle(string groupId) => groupId switch
    {
        "power" => L.T("Питание, батарея и производительность", "Power, Battery & Performance", "电源、电池与性能"),
        "io" => L.T("Экран, клавиатура и тачпад", "Display, Keyboard & Touchpad", "屏幕、键盘与触控板"),
        _ => L.T("Инструменты и обслуживание", "Tools & Maintenance", "工具与维护")
    };

    internal static Form BuildDialogForTest()
        => CreateDialogCore(onDisableAllBackgroundServices: null, out _);

    internal static void ShowDialog(Action? onDisableAllBackgroundServices = null)
    {
        using var form = CreateDialogCore(onDisableAllBackgroundServices, out var commitOnOk);
        if (form.ShowDialog() == DialogResult.OK)
            commitOnOk();

        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateDialogCore(Action? onDisableAllBackgroundServices, out Action commitOnOk)
    {
        var current = LoadLayout();
        var hwProfile = HardwareCapabilities.Current;
        var support = SupportSnapshot.CaptureCurrent();

        var form = new Form
        {
            Text = L.T("MagicTray — Конструктор меню трея", "MagicTray — Tray Menu Constructor", "MagicTray — 托盘菜单自定义"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false,
            TopMost = true
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 820, 640);
        form.MinimumSize = ThemePalette.ScaleSize(form, 680, 480);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var outer = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 5,
            Dock = DockStyle.Fill
        };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblHeaderInfo = new Label
        {
            Text = L.T(
                $"Профиль железа: {HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                $"{FormatUnsupportedSummary(support)}\n" +
                "Метки: [Фон] — нужен запущенный MagicTray; [Админ] — один раз запросит UAC (создаст задачу), далее работает без прав; [Без фона] — в BIOS/Windows; [Не подд.] — нет в этом железе.",
                $"Hardware profile: {HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                $"{FormatUnsupportedSummary(support)}\n" +
                "Badges: [Bg] — requires MagicTray running; [Admin] — asks UAC once (registers task), then runs silently; [No bg] — persists in BIOS/Windows; [Unsupported] — unavailable on this hardware.",
                $"硬件配置：{HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                $"{FormatUnsupportedSummary(support)}\n" +
                "标记：[后台] 需保持运行；[管理员] 仅首次请求 UAC（注册任务），之后免提权静默生效；[无需后台] 写入 BIOS/Windows；[不支持] 当前硬件不可用。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 780), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        outer.Controls.Add(lblHeaderInfo, 0, 0);

        // Панель фильтра + быстрая кнопка «Отключить фоновые»
        var filterBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblFilter = new Label
        {
            Text = L.T("Фильтр:", "Filter:", "筛选："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 6, 4)
        };
        var cmbFilter = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 10, 4)
        };
        cmbFilter.Items.AddRange(new object[]
        {
            L.T("Все функции", "All features", "全部功能"),
            L.T("Без фоновой работы", "No background required", "无需后台运行"),
            L.T("Только фоновые [Фон]", "Background only [Bg]", "仅后台功能 [后台]"),
            L.T("Требуют прав [Админ]", "Admin required [Admin]", "需要管理员权限 [管理员]")
        });
        cmbFilter.Width = ThemePalette.MeasureComboWidth(cmbFilter, form, 220);
        cmbFilter.SelectedIndex = 0;

        var btnDisableBg = new Button
        {
            Text = L.T("Отключить всю фоновую активность", "Disable all background activity", "关闭所有后台活动"),
            Tag = "danger",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 2, 10, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        filterBar.Controls.AddRange([lblFilter, cmbFilter, btnDisableBg]);
        outer.Controls.Add(filterBar, 0, 1);

        var lblSummary = new Label
        {
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 780), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        outer.Controls.Add(lblSummary, 0, 2);

        var scroll = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BorderStyle = BorderStyle.None,
            Tag = "card",
            Padding = ThemePalette.ScalePadding(form, 10, 8, 10, 8)
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Tag = "card"
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ThemePalette.Scale(form, 22)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.SuspendLayout();

        string[] placeLabels =
        [
            L.T("Основное меню", "Main menu", "主菜单"),
            L.T("Доп. настройки", "Extra settings", "更多设置"),
            L.T("Скрыто", "Hidden", "隐藏")
        ];

        var rows = new List<(SectionDef Def, string? UnsupportedReason, Label Dot, Label Name, Label Badge, ComboBox Combo)>();
        var groupHeaders = new Dictionary<string, Label>(StringComparer.OrdinalIgnoreCase);
        bool unsupportedExpanded = false;
        Button? btnUnsupportedToggle = null;
        var tip = new ToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 300,
            ReshowDelay = 100,
            ShowAlways = true
        };
        form.Disposed += (_, _) => tip.Dispose();

        void UpdateSummaryAndDots()
        {
            int cMain = 0, cExtra = 0, cHidden = 0, cBgActive = 0, cUnsupported = 0;
            var palette = ThemePalette.Current;
            foreach (var (def, unsupportedReason, dot, name, badge, cmb) in rows)
            {
                if (unsupportedReason is not null)
                {
                    cUnsupported++;
                    dot.ForeColor = palette.MutedForeground;
                    name.ForeColor = palette.MutedForeground;
                    badge.ForeColor = ThemePalette.DangerColor;
                    continue;
                }

                var place = (TrayMenuPlacement)cmb.SelectedIndex;
                switch (place)
                {
                    case TrayMenuPlacement.Main:
                        cMain++;
                        dot.ForeColor = ThemePalette.SuccessColor;
                        if (def.RequiresBackground) cBgActive++;
                        break;
                    case TrayMenuPlacement.Extra:
                        cExtra++;
                        dot.ForeColor = palette.Accent;
                        if (def.RequiresBackground) cBgActive++;
                        break;
                    default:
                        cHidden++;
                        dot.ForeColor = palette.MutedForeground;
                        break;
                }
                badge.ForeColor = def.RequiresBackground
                    ? ThemePalette.WarningColor
                    : def.RequiresAdmin
                        ? palette.Accent
                        : palette.MutedForeground;
            }
            string unsupportedPart = cUnsupported > 0
                ? L.T($"   •   ✕ Не подд.: {cUnsupported}", $"   •   ✕ Unsupported: {cUnsupported}", $"   •   ✕ 不支持：{cUnsupported}")
                : "";
            lblSummary.Text = L.T(
                $"● Основное: {cMain}   •   ● Доп.: {cExtra}   •   ● Скрыто: {cHidden}   •   ⚡ Фоновых активно: {cBgActive}{unsupportedPart}",
                $"● Main: {cMain}   •   ● Extra: {cExtra}   •   ● Hidden: {cHidden}   •   ⚡ Background shown: {cBgActive}{unsupportedPart}",
                $"● 主菜单：{cMain}   •   ● 更多：{cExtra}   •   ● 隐藏：{cHidden}   •   ⚡ 已显示后台项：{cBgActive}{unsupportedPart}");
        }

        void UpdateUnsupportedHeaderLabel(int visibleUnsupportedCount)
        {
            if (btnUnsupportedToggle is null)
                return;
            string arrow = unsupportedExpanded ? "▾" : "▸";
            btnUnsupportedToggle.Text = unsupportedExpanded
                ? L.T($"{arrow} Не поддерживается на этом ноутбуке ({visibleUnsupportedCount}) — свернуть",
                      $"{arrow} Not supported on this laptop ({visibleUnsupportedCount}) — collapse",
                      $"{arrow} 当前机型不支持（{visibleUnsupportedCount}）— 点击收起")
                : L.T($"{arrow} Не поддерживается на этом ноутбуке ({visibleUnsupportedCount}) — развернуть",
                      $"{arrow} Not supported on this laptop ({visibleUnsupportedCount}) — expand",
                      $"{arrow} 当前机型不支持（{visibleUnsupportedCount}）— 点击展开");
        }

        void ApplyFilter()
        {
            var mode = cmbFilter.SelectedIndex is >= 0 and <= 3
                ? (ConstructorFilterMode)cmbFilter.SelectedIndex
                : ConstructorFilterMode.All;

            grid.SuspendLayout();
            var visibleGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int unsupportedMatches = 0;
            foreach (var (def, unsupportedReason, dot, name, badge, cmb) in rows)
            {
                bool matches = MatchesFilter(def, mode);
                if (unsupportedReason is null)
                {
                    dot.Visible = matches;
                    name.Visible = matches;
                    badge.Visible = matches;
                    cmb.Visible = matches;
                    if (matches)
                        visibleGroups.Add(def.Group);
                }
                else
                {
                    if (matches) unsupportedMatches++;
                    bool show = matches && unsupportedExpanded;
                    dot.Visible = show;
                    name.Visible = show;
                    badge.Visible = show;
                    cmb.Visible = show;
                }
            }
            foreach (var (grpId, hdr) in groupHeaders)
                hdr.Visible = visibleGroups.Contains(grpId);
            if (btnUnsupportedToggle is not null)
            {
                btnUnsupportedToggle.Visible = unsupportedMatches > 0;
                UpdateUnsupportedHeaderLabel(unsupportedMatches);
            }
            grid.ResumeLayout(true);
        }

        int rowComboWidth = 0;
        using (var probeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList })
        {
            probeCombo.Items.AddRange(placeLabels);
            rowComboWidth = ThemePalette.MeasureComboWidth(probeCombo, form, 155);
        }

        var supportedSections = new List<SectionDef>();
        var unsupportedSections = new List<(SectionDef Sec, string Reason)>();
        foreach (var sec in Sections)
        {
            string? reason = GetUnsupportedReason(sec.Id, support);
            if (reason is null)
                supportedSections.Add(sec);
            else
                unsupportedSections.Add((sec, reason));
        }

        string? lastGroup = null;
        int row = 0;

        void AddSectionRow(SectionDef sec, string? unsupportedReason)
        {
            bool supported = unsupportedReason is null;
            var dot = new Label
            {
                Text = supported ? "●" : "✕",
                Tag = "keep-color",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = ThemePalette.ScalePadding(form, 4, 5, 0, 4)
            };
            var lbl = new Label
            {
                Text = L.T(sec.Ru, sec.En, sec.Zh),
                Tag = supported ? null : "keep-color",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = ThemePalette.ScalePadding(form, 2, 5, 8, 4)
            };
            var badge = new Label
            {
                Text = unsupportedReason is not null
                    ? L.T($"[Не подд.: {unsupportedReason}]", $"[Unsupported: {unsupportedReason}]", $"[不支持：{unsupportedReason}]")
                    : FormatRequirementTags(sec),
                Font = ThemePalette.SmallFont,
                Tag = "keep-color",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = ThemePalette.ScalePadding(form, 4, 6, 8, 4)
            };
            var cmb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = rowComboWidth,
                Enabled = supported,
                Margin = ThemePalette.ScalePadding(form, 4, 2, 4, 2)
            };
            cmb.Items.AddRange(placeLabels);
            cmb.SelectedIndex = supported
                ? (int)current.GetValueOrDefault(sec.Id, sec.DefaultPlacement)
                : (int)TrayMenuPlacement.Hidden;
            cmb.SelectedIndexChanged += (_, _) => UpdateSummaryAndDots();
            rows.Add((sec, unsupportedReason, dot, lbl, badge, cmb));

            grid.Controls.Add(dot, 0, row);
            grid.Controls.Add(lbl, 1, row);
            grid.Controls.Add(badge, 2, row);
            grid.Controls.Add(cmb, 3, row);
            row++;
        }

        foreach (var sec in supportedSections)
        {
            if (sec.Group != lastGroup)
            {
                lastGroup = sec.Group;
                var hdr = new Label
                {
                    Text = GroupTitle(sec.Group),
                    Font = ThemePalette.BoldFont,
                    Tag = "accent",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(form, 2, row == 0 ? 2 : 10, 2, 4)
                };
                grid.Controls.Add(hdr, 0, row);
                grid.SetColumnSpan(hdr, 4);
                groupHeaders[sec.Group] = hdr;
                row++;
            }
            AddSectionRow(sec, null);
        }

        if (unsupportedSections.Count > 0)
        {
            btnUnsupportedToggle = new Button
            {
                TextAlign = ContentAlignment.MiddleLeft,
                Font = ThemePalette.SmallBoldFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(form, 8, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(form, 2, 12, 2, 4)
            };
            btnUnsupportedToggle.Click += (_, _) =>
            {
                unsupportedExpanded = !unsupportedExpanded;
                ApplyFilter();
            };
            grid.Controls.Add(btnUnsupportedToggle, 0, row);
            grid.SetColumnSpan(btnUnsupportedToggle, 4);
            row++;

            foreach (var (sec, reason) in unsupportedSections)
                AddSectionRow(sec, reason);
        }

        cmbFilter.SelectedIndexChanged += (_, _) => ApplyFilter();

        bool disableBackgroundOnSave = false;
        btnDisableBg.Click += (_, _) =>
        {
            foreach (var (def, unsupportedReason, _, _, _, cmb) in rows)
                if (unsupportedReason is null && def.RequiresBackground)
                    cmb.SelectedIndex = (int)TrayMenuPlacement.Hidden;
            disableBackgroundOnSave = true;
            cmbFilter.SelectedIndex = (int)ConstructorFilterMode.NoBackground;
            UpdateSummaryAndDots();
        };

        grid.ResumeLayout(false);
        scroll.Controls.Add(grid);
        outer.Controls.Add(scroll, 0, 3);

        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 10, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var leftBtns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = new Padding(0)
        };
        var btnHardwarePreset = new Button
        {
            Text = L.T("Под мой ноутбук", "Auto for laptop", "按机型自动推荐"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2)
        };
        tip.SetToolTip(btnHardwarePreset, L.T(
            "Сбросить раскладку меню под характеристики вашего ноутбука: скрывает неподдерживаемые пункты, выносит ключевое управление RTX или iGPU/CPU на первый план и убирает лишнее в «Доп. настройки».",
            "Reset menu layout to match this laptop's hardware: hides unsupported controls and surfaces key RTX or iGPU/CPU items automatically.",
            "按当前笔记本硬件配置重置推荐菜单布局：隐藏不支持的功能，并自动突出独显或核显/CPU 常用开关。"));
        btnHardwarePreset.Click += (_, _) =>
        {
            var auto = HardwareCapabilities.BuildInitialMenuLayout(hwProfile);
            foreach (var (def, unsupportedReason, _, _, _, cmb) in rows)
                if (unsupportedReason is null)
                    cmb.SelectedIndex = (int)auto.GetValueOrDefault(def.Id, def.DefaultPlacement);
            disableBackgroundOnSave = false;
            UpdateSummaryAndDots();
        };
        leftBtns.Controls.Add(btnHardwarePreset);

        var rightBtns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.Cancel
        };
        var btnSave = new Button
        {
            Text = L.T("Сохранить", "Save", "保存"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0),
            DialogResult = DialogResult.OK
        };
        rightBtns.Controls.AddRange([btnCancel, btnSave]);

        footer.Controls.Add(leftBtns, 0, 0);
        footer.Controls.Add(rightBtns, 1, 0);
        outer.Controls.Add(footer, 0, 4);

        void SyncWrapWidths()
        {
            int outerW = Math.Max(ThemePalette.Scale(form, 320), outer.ClientSize.Width - ThemePalette.Scale(form, 8));
            lblHeaderInfo.MaximumSize = new Size(outerW, 0);
            lblSummary.MaximumSize = new Size(outerW, 0);
            int scrollW = Math.Max(ThemePalette.Scale(form, 320),
                scroll.ClientSize.Width - scroll.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - ThemePalette.Scale(form, 16));
            int colDot = ThemePalette.Scale(form, 24);
            int maxBadgeW = 0;
            foreach (var (_, _, _, _, badge, _) in rows)
                maxBadgeW = Math.Max(maxBadgeW, badge.PreferredSize.Width + badge.Margin.Horizontal);
            int nameMaxW = Math.Max(ThemePalette.Scale(form, 180), scrollW - colDot - maxBadgeW - rowComboWidth - ThemePalette.Scale(form, 24));
            foreach (var (_, _, _, lbl, _, _) in rows)
                lbl.MaximumSize = new Size(nameMaxW, 0);
        }

        form.Controls.Add(outer);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        UpdateSummaryAndDots();
        ApplyFilter();
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => SyncWrapWidths();
        form.Resize += (_, _) => SyncWrapWidths();

        commitOnOk = () =>
        {
            var next = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
            foreach (var (def, unsupportedReason, _, _, _, cmb) in rows)
                next[def.Id] = unsupportedReason is not null
                    ? TrayMenuPlacement.Hidden
                    : (cmb.SelectedIndex is >= 0 and <= 2 ? (TrayMenuPlacement)cmb.SelectedIndex : def.DefaultPlacement);

            SaveLayout(next);
            if (disableBackgroundOnSave)
                onDisableAllBackgroundServices?.Invoke();

            ExtendedTools.Notify(disableBackgroundOnSave
                ? L.T("Фоновые функции отключены и скрыты из меню.", "Background features disabled and hidden.", "已关闭并隐藏所有后台功能。")
                : L.T("Конструктор меню трея сохранён.", "Tray menu layout saved.", "托盘菜单布局已保存。"));
        };
        return form;
    }
}
