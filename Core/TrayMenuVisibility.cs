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
        new("battery_saver_toggle", "power", "Экономия батареи (вкл/выкл)", "Battery saver (toggle)", "省电模式（开关）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("battery_card", "power", "Карточка и паспорт батареи...", "Battery Card & Passport...", "电池详情与寿命档案...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("wake_audit", "power", "Аудит пробуждений (Modern Standby)...", "Wake Audit (Modern Standby)...", "唤醒审计（现代待机）...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("app_profiles", "power", "Автопрофили игр и программ (.exe)", "Game & app auto-profiles (.exe)", "游戏与应用自动配置 (.exe)", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("charge_turbo", "power", "Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("remote_work", "power", "Режим удалённой работы (закрытая крышка)", "Remote work mode (lid closed on AC)", "远程工作模式（插电合盖）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("fan_dust_clean", "power", "Продувка вентиляторов от пыли (BIOS)", "Fan dust cleaning (BIOS)", "风扇除尘模式 (BIOS)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("lid_power_on", "power", "Включение ноутбука при открытии крышки (BIOS)", "Power on by opening lid (BIOS)", "开盖自动开机 (BIOS)", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: true),
        new("lid_wake", "power", "Пробуждение из сна при открытии крышки (Windows)", "Wake from sleep on lid open (Windows)", "开盖唤醒（Windows 睡眠）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),

        // --- Экран, клавиатура и тачпад ---
        new("keyboard", "io", "Клавиатура (подсветка, таймер, Fn-Lock)", "Keyboard (backlight, timeout, Fn-Lock)", "键盘（背光、超时、Fn 锁定）", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: true),
        new("touchpad", "io", "Тачпад (вибрация, чувствительность, жесты)", "Touchpad (haptics, sensitivity, gestures)", "触控板（振动、压感与手势）", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("color_profiles", "io", "Цветовые профили экрана", "Display color profiles", "屏幕色彩配置文件", TrayMenuPlacement.Main, RequiresBackground: false, RequiresAdmin: false),
        new("builtin_display", "io", "Отключить встроенный экран (монитор / удалёнка)", "Toggle built-in display (monitor / remote)", "关闭内置屏幕（外接 / 远程）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("screenshot_mode", "io", "Клавиша PrintScreen (Ножницы / буфер)", "PrintScreen mode (Snipping / clipboard)", "PrintScreen 截图模式（截图工具 / 剪贴板）", TrayMenuPlacement.Extra, RequiresBackground: true, RequiresAdmin: false),
        new("fn_keys", "io", "Настройка клавиш Fn + F10 / F11 / F12", "Configure Fn + F10 / F11 / F12 keys", "配置 Fn + F10 / F11 / F12 快捷键", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: false),
        new("custom_hotkeys", "io", "Пользовательские хоткеи...", "Custom global hotkeys...", "自定义全局快捷键...", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: false),
        new("comfort_display", "io", "Защита глаз / Электронная книга (цикл)", "Eye care / E-book display mode (cycle)", "护眼 / 电子书屏幕模式（循环）", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: false),
        new("create_color_profiles", "io", "Создать базовые профили экрана (EDID / sRGB / P3)...", "Create base display profiles (EDID / sRGB / P3)...", "创建基础屏幕色彩配置 (EDID / sRGB / P3)...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),

        // --- Инструменты и обслуживание ---
        new("drivers", "tools", "Драйвера и BIOS HONOR", "HONOR Drivers & BIOS", "HONOR 驱动与 BIOS", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("keep_awake", "tools", "Уснуть через... (таймер сна)", "Sleep in... (sleep timer)", "定时休眠", TrayMenuPlacement.Main, RequiresBackground: true, RequiresAdmin: false),
        new("clipboard_history", "tools", "Буфер обмена Windows (панель и хоткей)", "Windows Clipboard History (flyout & hotkey)", "Windows 剪贴板历史（浮窗与快捷键）", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("circle_search", "tools", "Обведи и найди (OCR и поиск с экрана)", "Circle to Search (screen OCR & search)", "画圈搜索（屏幕文字识别与搜索）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("fan_noise_tester", "tools", "Контроль потребления и шума...", "Power & noise control...", "功耗与噪音控制...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("laptop_checkup", "tools", "Мастер проверки ноутбука...", "Laptop Checkup Wizard...", "笔记本验机向导...", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("open_benchmark", "tools", "Бенчмарк CPU / GPU...", "CPU / GPU Benchmark...", "CPU / GPU 基准测试...", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("open_leaderboard", "tools", "Онлайн-таблица ноутбуков...", "Online Laptop Leaderboard...", "在线笔记本榜单...", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("meeting_mode", "tools", "Режим созвона", "Meeting Mode", "会议模式", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("privacy_history", "tools", "Журнал камеры и микрофона...", "Camera & mic access history...", "摄像头与麦克风访问记录...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("live_mini_monitor", "tools", "Мини-монитор (FPS / CPU / GPU)", "Mini-Monitor (FPS / CPU / GPU)", "迷你监控 (FPS / CPU / GPU)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("apps_uninstall", "tools", "Установка и удаление программ", "Programs & Apps (uninstall)", "应用与程序卸载", TrayMenuPlacement.Extra, RequiresBackground: false, RequiresAdmin: false),
        new("win_quick_tools", "tools", "Система Windows (Диспетчеры / Панель)", "Windows tools (Task / Device Mgr)", "Windows 系统工具", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("power_actions", "tools", "Питание ПК (Сон / Гибернация / BIOS)", "PC Power (Sleep / Hibernate / BIOS)", "电源操作（睡眠 / 休眠 / BIOS）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("text_layout", "tools", "Раскладка и регистр текста", "Text layout & case switch", "文本布局与大小写转换", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: false),
        new("spatial_audio", "tools", "Пространственный звук Honor (Spatial Audio)", "Honor Spatial Audio", "荣耀空间音频", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("driver_backup", "tools", "Бэкап драйверов и калибровки (.zip)...", "Backup drivers & calibration (.zip)...", "备份驱动程序与校色文件 (.zip)...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("unified_backup", "tools", "Единый бэкап и восстановление...", "Unified Backup & Restore...", "统一备份与还原...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("office_license", "tools", "Исправить лицензию Office (OEM)...", "Repair Office license (OEM)...", "修复 Office (OEM) 许可证...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("shadow_boost", "io", "Высветление теней для шутеров (цикл)", "Shooter shadow boost (cycle)", "射击暗部提亮（循环）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("blackout_curtain", "io", "Чёрная шторка (погасить экран)", "Blackout screen", "黑屏遮罩（熄屏不休眠）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("display_als_brightness", "io", "Автояркость экрана по датчику света (ALS)", "Display Adaptive Brightness (ALS)", "屏幕自适应亮度 (ALS)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("display_drr", "io", "Автогерцовка Windows (DRR)", "Windows Dynamic Refresh Rate (DRR)", "Windows 动态刷新率 (DRR)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("mic_mute", "io", "Микрофон: Вкл / Выкл (F7)", "Microphone mute toggle (F7)", "麦克风静音切换 (F7)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("mute_all_mics", "io", "Заглушить все микрофоны", "Mute all microphones", "静音全部麦克风", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("display_color_tone", "io", "Тон экрана / Автотон", "Screen Color Tone / Auto-Tone", "屏幕色温 / 自动色温", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("camera_mute", "io", "Камера: Шторка приватности (F8)", "Camera privacy toggle (F8)", "摄像头隐私开关 (F8)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("deck_constructor", "tools", "Конструктор пульта...", "Control Deck constructor...", "控制台布局设置...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("pc_manager_compat", "tools", "Режим совместимости (PC Manager / OSD)...", "Compatibility mode (PC Manager / OSD)...", "兼容模式（电脑管家 / OSD）...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("audio_output_cycle", "io", "Аудиовыход: Переключить (цикл)", "Audio output: Cycle device", "音频输出：切换设备", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("audio_input_cycle", "io", "Микрофон: Переключить (цикл)", "Microphone: Cycle input", "麦克风：切换输入", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("cleaning_mode", "tools", "Режим протирки экрана и клавиатуры", "Screen & keyboard cleaning mode", "屏幕与键盘清洁模式", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("win_screen_record", "tools", "Запись области экрана (Win+Shift+R)", "Screen area recording (Win+Shift+R)", "区域录屏 (Win+Shift+R)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("wifi_toggle", "tools", "Сеть: Wi-Fi (вкл/выкл)", "Wi-Fi (toggle)", "网络：Wi-Fi（开关）", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("theme_toggle", "tools", "Тема: Светлая / Тёмная", "Theme: Light / Dark", "主题：浅色 / 深色", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("bios_brightness", "io", "[⚠ Эксперим.] Яркость экрана BIOS WMI", "[⚠ Exp.] BIOS WMI brightness", "[⚠ 实验性] BIOS WMI 亮度", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("experimental", "tools", "Экспериментальное...", "Experimental features...", "实验性功能...", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: false),
        new("kvm_station", "tools", "[⚠ Эксперим.] Системник / KVM-станция", "[⚠ Exp.] Desktop / KVM Station", "[⚠ 实验性] 桌面 / KVM 工作站", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("touchpad_auto", "io", "[⚠ Эксперим.] Автоотключение тачпада от мыши", "[⚠ Exp.] Auto-disable touchpad on mouse", "[⚠ 实验性] 外接鼠标时自动禁用触控板", TrayMenuPlacement.Hidden, RequiresBackground: true, RequiresAdmin: true),
        new("touchscreen_toggle", "io", "[⚠ Эксперим.] Сенсорный экран (HID)", "[⚠ Exp.] Touchscreen (HID)", "[⚠ 实验性] 触摸屏 (HID)", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true),
        new("fan_full_speed", "power", "[⚠ Эксперим.] Турбо-обдув вентиляторов 100%", "[⚠ Exp.] Full-speed fan 100%", "[⚠ 实验性] 全速强冷风扇 100%", TrayMenuPlacement.Hidden, RequiresBackground: false, RequiresAdmin: true)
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
                if (!s.Hardware.HasDiscreteNvidiaGpu && !s.Hardware.HasMultipleRefreshRates)
                    return L.T("нет dGPU и 2+ частот экрана", "no dGPU or multi-Hz display", "无独显且无多刷新率屏幕");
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
            string? rawLayout = AppSettingsStore.GetString(LayoutValueName);
            string? legacyHidden = AppSettingsStore.GetString(LegacyHiddenValueName);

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
            AppSettingsStore.SetString(LayoutValueName, SerializeLayout(layout));
            AppSettingsStore.DeleteValue(LegacyHiddenValueName);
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

    internal const int MaxQuickHeaderIcons = 6;
    internal const int MaxQuickHeaderIconsWithPills = 5;

    internal static int GetEffectiveMaxQuickHeaderIcons(HardwareSettings.TrayHeaderMode mode)
        => mode == HardwareSettings.TrayHeaderMode.IconsOnly
            ? MaxQuickHeaderIcons
            : MaxQuickHeaderIconsWithPills;

    internal sealed record QuickHeaderOption(string Id, string Ru, string En, string Zh, bool IsExpandable);

    internal static readonly QuickHeaderOption[] QuickHeaderOptions =
    [
        new("open_deck", "Открыть Пульт MagicTray", "Open Control Deck", "打开控制台", false),
        new("profiles", "Профили сессии", "Session Profiles", "系统配置方案", true),
        new("power_mode", "Режим мощности BIOS", "BIOS Power Mode", "BIOS 性能模式", true),
        new("dgpu_toggle", "Видеокарта dGPU (вкл/выкл)", "Discrete GPU (toggle)", "独立显卡（开关）", false),
        new("igpu_mode", "Встроенная графика (iGPU)", "Integrated GPU (iGPU)", "核显功耗模式", true),
        new("charge_limit", "Лимит заряда батареи", "Battery Charge Limit", "电池充电上限", true),
        new("auto_power", "Автоэкономия от батареи", "Auto Battery Saver", "电池自动省电", false),
        new("battery_saver_toggle", "Экономия батареи (вкл/выкл)", "Battery Saver (toggle)", "省电模式（开关）", false),
        new("keyboard", "Подсветка клавиатуры", "Keyboard Backlight", "键盘背光", true),
        new("refresh_rate", "Частота экрана (Гц)", "Display Refresh Rate", "屏幕刷新率", true),
        new("color_profile", "Цветовой профиль экрана", "Display Color Profile", "屏幕色彩配置", true),
        new("comfort_display", "Защита глаз / Чтение (цикл)", "Eye Care / eBook (cycle)", "护眼 / 电子书（循环）", false),
        new("live_mini_monitor", "Мини-монитор (FPS/°C/Вт)", "Live Mini-Monitor", "迷你监控浮窗", false),
        new("fan_noise_tester", "Контроль потребления и шума", "Power & Noise Control", "功耗与噪音控制", false),
        new("mic_mute", "Микрофон (Вкл/Выкл F7)", "Microphone Mute (F7)", "麦克风开关 (F7)", false),
        new("camera_mute", "Камера (Шторка F8)", "Camera Privacy (F8)", "摄像头隐私 (F8)", false),
        new("circle_search", "Обведи и найди (OCR)", "Circle to Search (OCR)", "画圈搜索 (OCR)", false),
        new("clipboard_history", "История буфера обмена", "Clipboard History", "剪贴板历史", false),
        new("apps_uninstall", "Установка и удаление программ", "Programs & Apps", "应用与程序卸载", false),
        new("drivers", "Драйверы и BIOS HONOR", "HONOR Drivers & BIOS", "驱动与 BIOS", false),
        new("power_actions", "Питание ПК (сон/перезагрузка)", "PC Power Actions", "电脑电源控制", true),
        new("keep_awake", "Таймер сна (Уснуть через...)", "Sleep Timer", "定时休眠", true),
        new("screen_off", "Чёрная шторка (погасить экран)", "Blackout Curtain (screen off)", "黑屏熄屏幕布", false),
        new("audio_output_cycle", "Переключить аудиовыход", "Cycle Audio Output", "切换音频输出", false),
        new("audio_input_cycle", "Переключить микрофон", "Cycle Microphone", "切换麦克风", false),
        new("cleaning_mode", "Режим протирки", "Cleaning Mode", "清洁模式", false),
        new("win_screen_record", "Запись области экрана", "Screen Recording", "区域录屏", false),
        new("laptop_checkup", "Мастер проверки ноутбука", "Laptop Checkup Wizard", "笔记本验机向导", false),
        new("open_benchmark", "Бенчмарк CPU / GPU", "CPU / GPU Benchmark", "CPU / GPU 基准测试", false),
        new("open_leaderboard", "Онлайн-таблица ноутбуков", "Online Laptop Leaderboard", "在线笔记本榜单", false),
        new("meeting_mode", "Режим созвона", "Meeting Mode", "会议模式", false),
        new("mute_all_mics", "Заглушить все микрофоны", "Mute all microphones", "静音全部麦克风", false),
        new("privacy_history", "Журнал камеры и микрофона", "Camera & mic access history", "摄像头与麦克风访问记录", false),
        new("battery_card", "Карточка и паспорт батареи", "Battery Card & Passport", "电池详情与寿命档案", false),
        new("wake_audit", "Аудит пробуждений (Modern Standby)", "Wake Audit (Modern Standby)", "唤醒审计（现代待机）", false),
        new("display_color_tone", "Тон экрана / Автотон", "Screen Color Tone / Auto-Tone", "屏幕色温 / 自动色温", true),
        new("experimental", "Экспериментальные функции", "Experimental Features", "实验性功能", false)
    ];

    internal static readonly string[] DefaultQuickHeaderIds =
    [
        "circle_search",
        "live_mini_monitor",
        "comfort_display",
        "fan_noise_tester",
        "screen_off"
    ];

    private static readonly Dictionary<string, QuickHeaderOption> QuickHeaderMap =
        QuickHeaderOptions.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);

    internal static List<string> ParseQuickHeaderIds(string? raw, int max = MaxQuickHeaderIcons)
    {
        var result = new List<string>(max);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> tokens = string.IsNullOrWhiteSpace(raw)
            ? DefaultQuickHeaderIds
            : raw.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string tok in tokens)
        {
            if (result.Count >= max)
                break;
            if (QuickHeaderMap.TryGetValue(tok, out var opt) && seen.Add(opt.Id))
                result.Add(opt.Id);
        }
        return result;
    }

    internal static bool IsQuickHeaderSupported(string id, HardwareProfile? hw = null)
    {
        var profile = hw ?? HardwareCapabilities.Current;
        return id.ToLowerInvariant() switch
        {
            "dgpu_toggle" => profile.HasDiscreteNvidiaGpu,
            "power_mode" or "charge_limit" or "keyboard" or "drivers" => profile.HasHonorWmi,
            "auto_power" => profile.HasDiscreteNvidiaGpu || profile.HasMultipleRefreshRates,
            _ => QuickHeaderMap.ContainsKey(id)
        };
    }

    internal static bool IsQuickHeaderCustomizationEnabled() => true;

    internal static List<string> GetQuickHeaderIds(HardwareProfile? hw = null)
    {
        var parsed = ParseQuickHeaderIds(HardwareSettings.TrayQuickHeaderIds, MaxQuickHeaderIcons);
        var supported = parsed.Where(id => IsQuickHeaderSupported(id, hw)).ToList();
        if (supported.Count == 0 && string.IsNullOrWhiteSpace(HardwareSettings.TrayQuickHeaderIds))
        {
            foreach (var opt in QuickHeaderOptions)
            {
                if (supported.Count >= MaxQuickHeaderIcons)
                    break;
                if (IsQuickHeaderSupported(opt.Id, hw))
                    supported.Add(opt.Id);
            }
        }
        return supported;
    }

    internal static void SaveQuickHeaderIds(IReadOnlyList<string> ids)
    {
        var clean = ParseQuickHeaderIds(string.Join(",", ids), MaxQuickHeaderIcons);
        HardwareSettings.TrayQuickHeaderIds = clean.SequenceEqual(DefaultQuickHeaderIds, StringComparer.OrdinalIgnoreCase)
            ? null
            : string.Join(",", clean);
    }

    internal static Form BuildQuickHeaderDialogForTest()
        => CreateQuickHeaderDialogCore(onSaved: null);

    internal static void ShowQuickHeaderDialog(IWin32Window? owner = null, Action? onSaved = null)
    {
        using var form = CreateQuickHeaderDialogCore(onSaved);
        DialogResult res = ThemePalette.ShowDialogSafe(form, owner);
        if (res == DialogResult.OK && form.Tag is Action commit)
            commit();
        ProcessEfficiency.TrimWorkingSet();
    }

    private sealed class HeaderOptionEntry(QuickHeaderOption opt)
    {
        internal QuickHeaderOption Opt { get; } = opt;
        public override string ToString()
            => L.T(Opt.Ru, Opt.En, Opt.Zh) + (Opt.IsExpandable ? " [▾]" : "");
    }

    private static Form CreateQuickHeaderDialogCore(Action? onSaved)
    {
        var hw = HardwareCapabilities.Current;
        int effectiveMaxIcons = GetEffectiveMaxQuickHeaderIcons(HardwareSettings.HeaderMode);
        var selectedIds = GetQuickHeaderIds(hw);
        if (selectedIds.Count > effectiveMaxIcons)
            selectedIds = selectedIds.Take(effectiveMaxIcons).ToList();

        var form = new Form
        {
            Text = L.T("Значки шапки компактного меню", "Compact Menu Header Icons", "紧凑托盘菜单顶部图标"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        var lblDesc = new Label
        {
            Text = L.T(
                $"Выберите до {effectiveMaxIcons} быстрых значков и настройте их порядок (слева направо).\nВ режиме с пилюлей ● N помещается до {MaxQuickHeaderIconsWithPills} значков; 6 значков доступны в режиме «Только значки».\nЗначки с [▾] раскрывают подпункты прямо внутри меню трея.",
                $"Choose up to {effectiveMaxIcons} quick header icons and arrange their left-to-right order.\nUp to {MaxQuickHeaderIconsWithPills} icons fit with the ● N pill; 6 icons are available in Icons-only mode.\nItems marked [▾] expand submenus right inside the tray popup.",
                $"最多选择 {effectiveMaxIcons} 个顶部快捷图标并调整从左到右的顺序。\n带 ● N 胶囊模式最多 {MaxQuickHeaderIconsWithPills} 个图标；仅图标模式支持 6 个。\n带 [▾] 的项会在菜单内部直接展开子菜单。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 520), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var columns = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lblSelHdr = new Label
        {
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var lblAvailHdr = new Label
        {
            Text = L.T("Доступные функции", "Available features", "可选功能"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };

        int listW = ThemePalette.Scale(form, 248);
        int listH = ThemePalette.Scale(form, 196);
        int rowH = Math.Max(22, ThemePalette.Scale(form, 24));

        ListBox MakeOwnerList()
        {
            var lb = new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = rowH,
                Width = listW,
                Height = listH,
                IntegralHeight = false,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
            };
            lb.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= lb.Items.Count)
                    return;
                var pal = ThemePalette.Current;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                Color bg = sel ? pal.Accent : pal.InputBackground;
                Color fg = sel ? Color.White : pal.Foreground;
                Color ac = sel ? Color.White : pal.Accent;
                using (var br = new SolidBrush(bg))
                    e.Graphics.FillRectangle(br, e.Bounds);

                if (lb.Items[e.Index] is HeaderOptionEntry entry)
                {
                    int iconSz = Math.Max(14, e.Bounds.Height - 6);
                    var iconRect = new RectangleF(e.Bounds.Left + 5, e.Bounds.Top + (e.Bounds.Height - iconSz) * 0.5f, iconSz, iconSz);
                    TrayIconFactory.DrawQuickActionGlyph(e.Graphics, iconRect, entry.Opt.Id, fg, ac, isActive: false);
                    var txtRect = new Rectangle(
                        e.Bounds.Left + iconSz + 10,
                        e.Bounds.Top,
                        Math.Max(10, e.Bounds.Width - iconSz - 14),
                        e.Bounds.Height);
                    TextRenderer.DrawText(
                        e.Graphics,
                        entry.ToString(),
                        lb.Font,
                        txtRect,
                        fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            };
            return lb;
        }

        var lstSelected = MakeOwnerList();
        var lstAvailable = MakeOwnerList();

        var selBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var btnUp = new Button { Text = "↑", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0) };
        var btnDown = new Button { Text = "↓", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0) };
        var btnRemove = new Button { Text = L.T("✕ Убрать", "✕ Remove", "✕ 移除"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2) };
        selBtns.Controls.AddRange([btnUp, btnDown, btnRemove]);

        var btnAdd = new Button { Text = L.T("+ Добавить в шапку", "+ Add to header", "+ 添加到顶部"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 9, 2, 9, 2), Margin = new Padding(0) };

        void RebuildLists(string? preferSelId = null, string? preferAvailId = null)
        {
            var selSet = new HashSet<string>(selectedIds, StringComparer.OrdinalIgnoreCase);
            lstSelected.BeginUpdate();
            lstSelected.Items.Clear();
            foreach (string id in selectedIds)
                if (QuickHeaderMap.TryGetValue(id, out var opt) && IsQuickHeaderSupported(opt.Id, hw))
                    lstSelected.Items.Add(new HeaderOptionEntry(opt));
            lstSelected.EndUpdate();

            lstAvailable.BeginUpdate();
            lstAvailable.Items.Clear();
            foreach (var opt in QuickHeaderOptions)
                if (IsQuickHeaderSupported(opt.Id, hw) && !selSet.Contains(opt.Id))
                    lstAvailable.Items.Add(new HeaderOptionEntry(opt));
            lstAvailable.EndUpdate();

            lblSelHdr.Text = L.T($"В шапке (порядок: {selectedIds.Count}/{effectiveMaxIcons})", $"In header (order: {selectedIds.Count}/{effectiveMaxIcons})", $"已选顺序 ({selectedIds.Count}/{effectiveMaxIcons})");
            btnAdd.Enabled = selectedIds.Count < effectiveMaxIcons && lstAvailable.Items.Count > 0;
            btnUp.Enabled = lstSelected.Items.Count > 1;
            btnDown.Enabled = lstSelected.Items.Count > 1;
            btnRemove.Enabled = lstSelected.Items.Count > 0;

            if (!string.IsNullOrEmpty(preferSelId))
            {
                for (int i = 0; i < lstSelected.Items.Count; i++)
                    if (lstSelected.Items[i] is HeaderOptionEntry e && string.Equals(e.Opt.Id, preferSelId, StringComparison.OrdinalIgnoreCase))
                    { lstSelected.SelectedIndex = i; break; }
            }
            if (!string.IsNullOrEmpty(preferAvailId))
            {
                for (int i = 0; i < lstAvailable.Items.Count; i++)
                    if (lstAvailable.Items[i] is HeaderOptionEntry e && string.Equals(e.Opt.Id, preferAvailId, StringComparison.OrdinalIgnoreCase))
                    { lstAvailable.SelectedIndex = i; break; }
            }
        }

        void MoveSelected(int delta)
        {
            int idx = lstSelected.SelectedIndex;
            if (idx < 0) return;
            int next = idx + delta;
            if (next < 0 || next >= selectedIds.Count) return;
            string id = selectedIds[idx];
            selectedIds.RemoveAt(idx);
            selectedIds.Insert(next, id);
            RebuildLists(preferSelId: id);
        }

        void RemoveSelected()
        {
            if (lstSelected.SelectedItem is not HeaderOptionEntry entry) return;
            string id = entry.Opt.Id;
            selectedIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
            RebuildLists(preferAvailId: id);
        }

        void AddAvailable()
        {
            if (selectedIds.Count >= effectiveMaxIcons) return;
            if (lstAvailable.SelectedItem is not HeaderOptionEntry entry) return;
            string id = entry.Opt.Id;
            if (!selectedIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                selectedIds.Add(id);
            RebuildLists(preferSelId: id);
        }

        btnUp.Click += (_, _) => MoveSelected(-1);
        btnDown.Click += (_, _) => MoveSelected(1);
        btnRemove.Click += (_, _) => RemoveSelected();
        btnAdd.Click += (_, _) => AddAvailable();
        lstSelected.DoubleClick += (_, _) => RemoveSelected();
        lstAvailable.DoubleClick += (_, _) => AddAvailable();

        var leftCol = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 10, 0) };
        leftCol.Controls.Add(lblSelHdr, 0, 0);
        leftCol.Controls.Add(lstSelected, 0, 1);
        leftCol.Controls.Add(selBtns, 0, 2);

        var rightCol = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = new Padding(0) };
        rightCol.Controls.Add(lblAvailHdr, 0, 0);
        rightCol.Controls.Add(lstAvailable, 0, 1);
        rightCol.Controls.Add(btnAdd, 0, 2);

        columns.Controls.Add(leftCol, 0, 0);
        columns.Controls.Add(rightCol, 1, 0);

        RebuildLists();

        var footer = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var btnReset = new Button { Text = L.T("↺ По умолчанию", "↺ Defaults", "↺ 恢复默认"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 10, 0) };
        var btnOk = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), DialogResult = DialogResult.OK, Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btnReset.Click += (_, _) =>
        {
            selectedIds.Clear();
            foreach (string defId in DefaultQuickHeaderIds)
                if (IsQuickHeaderSupported(defId, hw) && selectedIds.Count < effectiveMaxIcons)
                    selectedIds.Add(defId);
            RebuildLists();
        };
        footer.Controls.AddRange([btnReset, btnOk, btnCancel]);

        root.Controls.Add(lblDesc, 0, 0);
        root.Controls.Add(columns, 0, 1);
        root.Controls.Add(footer, 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = btnOk;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) =>
        {
            int nextRowH = Math.Max(22, ThemePalette.Scale(form, 24));
            lstSelected.ItemHeight = nextRowH;
            lstAvailable.ItemHeight = nextRowH;
            ThemePalette.EnsureFormFitsContent(form);
        };

        form.Tag = (Action)(() =>
        {
            SaveQuickHeaderIds(selectedIds);
            onSaved?.Invoke();
        });
        return form;
    }

    internal static string GroupTitle(string groupId) => groupId switch
    {
        "power" => L.T("Питание, батарея и производительность", "Power, Battery & Performance", "电源、电池与性能"),
        "io" => L.T("Экран, клавиатура и тачпад", "Display, Keyboard & Touchpad", "屏幕、键盘与触控板"),
        _ => L.T("Инструменты и обслуживание", "Tools & Maintenance", "工具与维护")
    };

    internal static Form BuildDialogForTest()
        => CreateDialogCore();

    internal static void ShowDialog(Action? _unusedLegacyCallback = null)
    {
        _ = _unusedLegacyCallback;
        using var form = CreateDialogCore();
        if (form.ShowDialog() == DialogResult.OK)
        {
            if (form.Tag is Action commit)
                commit();
        }

        ProcessEfficiency.TrimWorkingSet();
    }

    private sealed class ZoneEntry(SectionDef def, string? unsupportedReason)
    {
        internal SectionDef Def { get; } = def;
        internal string? UnsupportedReason { get; } = unsupportedReason;
        internal bool Supported => UnsupportedReason is null;
        public override string ToString() => L.T(Def.Ru, Def.En, Def.Zh);
    }

    private static Form CreateDialogCore()
    {
        var current = LoadLayout();
        var hwProfile = HardwareCapabilities.Current;
        var support = SupportSnapshot.CaptureCurrent();

        var placements = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ZoneEntry>(Sections.Length);
        foreach (var sec in Sections)
        {
            string? reason = GetUnsupportedReason(sec.Id, support);
            entries.Add(new ZoneEntry(sec, reason));
            placements[sec.Id] = reason is not null
                ? TrayMenuPlacement.Hidden
                : current.GetValueOrDefault(sec.Id, sec.DefaultPlacement);
        }

        var form = new Form
        {
            Text = L.T("MagicTray — Конструктор меню трея", "MagicTray — Tray Menu Constructor", "MagicTray — 托盘菜单自定义"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false,
            TopMost = true
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 860, 580);
        form.MinimumSize = ThemePalette.ScaleSize(form, 660, 440);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var outer = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 6,
            Dock = DockStyle.Fill
        };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblHeaderInfo = new Label
        {
            Text = L.T(
                $"Профиль железа: {HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                "3 зоны: перенесите пункты между «Главное», «Ещё» и «Скрыто». [Фон] — нужен MagicTray; [Админ] — один запрос UAC.",
                $"Hardware profile: {HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                "3 zones: move items between Main, Extra, and Hidden. [Bg] — requires MagicTray running; [Admin] — asks UAC once.",
                $"硬件配置：{HardwareCapabilities.DescribeProfile(hwProfile)}\n" +
                "三区布局：在「主菜单」「更多」「隐藏」之间移动项目。[后台] 需运行；[管理员] 仅首次请求 UAC。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 820), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        outer.Controls.Add(lblHeaderInfo, 0, 0);

        var filterBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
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

        int headerCount = GetQuickHeaderIds(hwProfile).Count;
        string BuildQuickHeaderButtonText() => L.T(
            $"📌 Значки шапки ({headerCount}/{MaxQuickHeaderIcons})...",
            $"📌 Header icons ({headerCount}/{MaxQuickHeaderIcons})...",
            $"📌 顶部图标 ({headerCount}/{MaxQuickHeaderIcons})...");
        var btnQuickHeader = new Button
        {
            Text = BuildQuickHeaderButtonText(),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(form, 4, 0, 6, 4)
        };
        btnQuickHeader.Click += (_, _) => ShowQuickHeaderDialog(form, () =>
        {
            headerCount = GetQuickHeaderIds(hwProfile).Count;
            btnQuickHeader.Text = BuildQuickHeaderButtonText();
        });

        var chkShowUnsupported = new CheckBox
        {
            Text = L.T("Показать неподдерживаемые", "Show unsupported", "显示不支持项"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 4, 4, 0, 2)
        };

        filterBar.Controls.AddRange([lblFilter, cmbFilter, btnQuickHeader, chkShowUnsupported]);
        outer.Controls.Add(filterBar, 0, 1);

        var lblSummary = new Label
        {
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 820), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        outer.Controls.Add(lblSummary, 0, 2);

        var tip = new ToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 300,
            ReshowDelay = 100,
            ShowAlways = true
        };
        form.Disposed += (_, _) => tip.Dispose();
        tip.SetToolTip(btnQuickHeader, L.T(
            "Настроить до 6 быстрых значков и их порядок в шапке компактного меню трея.",
            "Configure up to 6 quick header icons and their order in the compact tray menu.",
            "配置紧凑托盘菜单顶部的最多 6 个快捷图标及顺序。"));

        var zones = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 3,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        zones.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        zones.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        zones.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        zones.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        zones.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        zones.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblMainHdr = new Label { Font = ThemePalette.BoldFont, Tag = "accent", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 2, 0, 6, 4) };
        var lblExtraHdr = new Label { Font = ThemePalette.BoldFont, Tag = "accent", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 6, 0, 6, 4) };
        var lblHiddenHdr = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 6, 0, 2, 4) };

        int rowH = Math.Max(22, ThemePalette.Scale(form, 24));
        var lblDetail = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            UseMnemonic = false,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 820), 0),
            Text = L.T(
                "Выберите пункт для просмотра полного названия и требований. Двойной клик быстро переносит между зонами.",
                "Select an item to see its full name and requirements. Double-click moves it between zones.",
                "选择项目查看完整名称与要求，双击可在区域间快速移动。"),
            Margin = ThemePalette.ScalePadding(form, 2, 6, 2, 0)
        };

        ListBox MakeZoneList(TrayMenuPlacement zone, Padding margin)
        {
            var lb = new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = rowH,
                IntegralHeight = false,
                SelectionMode = SelectionMode.MultiExtended,
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Margin = margin
            };
            lb.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= lb.Items.Count)
                    return;
                var pal = ThemePalette.Current;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                Color bg = sel ? pal.Accent : pal.InputBackground;
                Color fg = sel ? Color.White : pal.Foreground;
                using (var br = new SolidBrush(bg))
                    e.Graphics.FillRectangle(br, e.Bounds);

                if (lb.Items[e.Index] is not ZoneEntry entry)
                    return;

                float scale = ThemePalette.DpiScaleOverrideForTest ?? (form.DeviceDpi / 96f);
                if (scale <= 0.1f) scale = 1f;

                Color dotColor = !entry.Supported
                    ? pal.MutedForeground
                    : zone switch
                    {
                        TrayMenuPlacement.Main => ThemePalette.SuccessColor,
                        TrayMenuPlacement.Extra => pal.Accent,
                        _ => pal.MutedForeground
                    };
                if (sel) dotColor = Color.White;

                int dotSz = Math.Max(6, (int)Math.Round(7f * scale));
                int dotX = e.Bounds.Left + (int)Math.Round(6f * scale);
                int dotY = e.Bounds.Top + (e.Bounds.Height - dotSz) / 2;
                using (var dotBr = new SolidBrush(dotColor))
                    e.Graphics.FillEllipse(dotBr, dotX, dotY, dotSz, dotSz);

                string shortTag = !entry.Supported
                    ? L.T("[✕]", "[✕]", "[✕]")
                    : entry.Def.RequiresBackground && entry.Def.RequiresAdmin
                        ? L.T("[Ф+А]", "[B+A]", "[后+管]")
                        : entry.Def.RequiresBackground
                            ? L.T("[Ф]", "[B]", "[后]")
                            : entry.Def.RequiresAdmin
                                ? L.T("[А]", "[A]", "[管]")
                                : "";

                using var tagFont = new Font("Segoe UI", Math.Max(9f, 10.5f * scale), FontStyle.Regular, GraphicsUnit.Pixel);
                int tagW = shortTag.Length > 0
                    ? TextRenderer.MeasureText(e.Graphics, shortTag, tagFont, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(8f * scale)
                    : 0;

                int textX = dotX + dotSz + (int)Math.Round(6f * scale);
                int textW = Math.Max(20, e.Bounds.Right - textX - tagW - (int)Math.Round(4f * scale));
                var textRect = new Rectangle(textX, e.Bounds.Top, textW, e.Bounds.Height);
                Color textColor = !entry.Supported && !sel ? pal.MutedForeground : fg;
                TextRenderer.DrawText(
                    e.Graphics,
                    ShortenSectionTitle(L.T(entry.Def.Ru, entry.Def.En, entry.Def.Zh)),
                    lb.Font,
                    textRect,
                    textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (shortTag.Length > 0)
                {
                    var tagRect = new Rectangle(e.Bounds.Right - tagW - (int)Math.Round(3f * scale), e.Bounds.Top, tagW, e.Bounds.Height);
                    Color tagColor = sel
                        ? Color.White
                        : !entry.Supported
                            ? ThemePalette.DangerColor
                            : entry.Def.RequiresBackground
                                ? ThemePalette.WarningColor
                                : pal.Accent;
                    TextRenderer.DrawText(
                        e.Graphics,
                        shortTag,
                        tagFont,
                        tagRect,
                        tagColor,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            };
            return lb;
        }

        var lstMain = MakeZoneList(TrayMenuPlacement.Main, ThemePalette.ScalePadding(form, 0, 0, 5, 4));
        var lstExtra = MakeZoneList(TrayMenuPlacement.Extra, ThemePalette.ScalePadding(form, 5, 0, 5, 4));
        var lstHidden = MakeZoneList(TrayMenuPlacement.Hidden, ThemePalette.ScalePadding(form, 5, 0, 0, 4));

        var mainBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 0, 2, 5, 0) };
        var btnMainToExtra = new Button { Text = L.T("→ Ещё", "→ Extra", "→ 更多"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 2) };
        var btnMainToHidden = new Button { Text = L.T("→ Скрыто", "→ Hidden", "→ 隐藏"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2) };
        mainBtns.Controls.AddRange([btnMainToExtra, btnMainToHidden]);

        var extraBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 5, 2, 5, 0) };
        var btnExtraToMain = new Button { Text = L.T("← Главное", "← Main", "← 主菜单"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 2) };
        var btnExtraToHidden = new Button { Text = L.T("→ Скрыто", "→ Hidden", "→ 隐藏"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2) };
        extraBtns.Controls.AddRange([btnExtraToMain, btnExtraToHidden]);

        var hiddenBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 5, 2, 0, 0) };
        var btnHiddenToMain = new Button { Text = L.T("← Главное", "← Main", "← 主菜单"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 2) };
        var btnHiddenToExtra = new Button { Text = L.T("← Ещё", "← Extra", "← 更多"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2) };
        hiddenBtns.Controls.AddRange([btnHiddenToMain, btnHiddenToExtra]);

        zones.Controls.Add(lblMainHdr, 0, 0);
        zones.Controls.Add(lblExtraHdr, 1, 0);
        zones.Controls.Add(lblHiddenHdr, 2, 0);
        zones.Controls.Add(lstMain, 0, 1);
        zones.Controls.Add(lstExtra, 1, 1);
        zones.Controls.Add(lstHidden, 2, 1);
        zones.Controls.Add(mainBtns, 0, 2);
        zones.Controls.Add(extraBtns, 1, 2);
        zones.Controls.Add(hiddenBtns, 2, 2);
        outer.Controls.Add(zones, 0, 3);
        outer.Controls.Add(lblDetail, 0, 4);

        void UpdateDetail(ListBox source)
        {
            if (source.SelectedItem is not ZoneEntry entry)
                return;
            string req = entry.Supported
                ? FormatRequirementTags(entry.Def)
                : L.T($"[Не поддерживается: {entry.UnsupportedReason}]", $"[Unsupported: {entry.UnsupportedReason}]", $"[不支持：{entry.UnsupportedReason}]");
            lblDetail.Text = $"{L.T(entry.Def.Ru, entry.Def.En, entry.Def.Zh)}  •  {GroupTitle(entry.Def.Group)}  {req}";
        }

        void RefreshZones(string? selectId = null)
        {
            var mode = cmbFilter.SelectedIndex is >= 0 and <= 3
                ? (ConstructorFilterMode)cmbFilter.SelectedIndex
                : ConstructorFilterMode.All;
            bool showUnsupported = chkShowUnsupported.Checked;

            int cMain = 0, cExtra = 0, cHidden = 0, cBgActive = 0, cUnsupported = 0;
            foreach (var entry in entries)
            {
                if (!entry.Supported) { cUnsupported++; continue; }
                var p = placements.GetValueOrDefault(entry.Def.Id, entry.Def.DefaultPlacement);
                switch (p)
                {
                    case TrayMenuPlacement.Main:
                        cMain++;
                        if (entry.Def.RequiresBackground) cBgActive++;
                        break;
                    case TrayMenuPlacement.Extra:
                        cExtra++;
                        if (entry.Def.RequiresBackground) cBgActive++;
                        break;
                    default:
                        cHidden++;
                        break;
                }
            }

            lblMainHdr.Text = L.T($"● Главное ({cMain})", $"● Main ({cMain})", $"● 主菜单 ({cMain})");
            lblExtraHdr.Text = L.T($"● Ещё ({cExtra})", $"● Extra ({cExtra})", $"● 更多 ({cExtra})");
            lblHiddenHdr.Text = L.T($"● Скрыто ({cHidden})", $"● Hidden ({cHidden})", $"● 隐藏 ({cHidden})");
            lblSummary.Text = L.T(
                $"Главное: {cMain}   •   Ещё: {cExtra}   •   Скрыто: {cHidden}   •   ⚡ Фоновых активно: {cBgActive}"
                + (cUnsupported > 0 ? $"   •   Не подд.: {cUnsupported}" : ""),
                $"Main: {cMain}   •   Extra: {cExtra}   •   Hidden: {cHidden}   •   ⚡ Background shown: {cBgActive}"
                + (cUnsupported > 0 ? $"   •   Unsupported: {cUnsupported}" : ""),
                $"主菜单：{cMain}   •   更多：{cExtra}   •   隐藏：{cHidden}   •   ⚡ 已显示后台项：{cBgActive}"
                + (cUnsupported > 0 ? $"   •   不支持：{cUnsupported}" : ""));

            chkShowUnsupported.Visible = cUnsupported > 0;
            chkShowUnsupported.Text = L.T(
                $"Не подд. ({cUnsupported})",
                $"Unsupported ({cUnsupported})",
                $"不支持 ({cUnsupported})");

            void Fill(ListBox lb, TrayMenuPlacement target)
            {
                lb.BeginUpdate();
                lb.Items.Clear();
                foreach (var entry in entries)
                {
                    if (!MatchesFilter(entry.Def, mode))
                        continue;
                    if (!entry.Supported && !showUnsupported)
                        continue;
                    var p = entry.Supported ? placements.GetValueOrDefault(entry.Def.Id, entry.Def.DefaultPlacement) : TrayMenuPlacement.Hidden;
                    if (p == target)
                        lb.Items.Add(entry);
                }
                if (!string.IsNullOrEmpty(selectId))
                {
                    for (int i = 0; i < lb.Items.Count; i++)
                    {
                        if (lb.Items[i] is ZoneEntry ze && string.Equals(ze.Def.Id, selectId, StringComparison.OrdinalIgnoreCase))
                        {
                            lb.SelectedIndex = i;
                            break;
                        }
                    }
                }
                lb.EndUpdate();
            }

            Fill(lstMain, TrayMenuPlacement.Main);
            Fill(lstExtra, TrayMenuPlacement.Extra);
            Fill(lstHidden, TrayMenuPlacement.Hidden);
        }

        void MoveSelected(ListBox source, TrayMenuPlacement destination)
        {
            var selected = source.SelectedItems.OfType<ZoneEntry>().Where(e => e.Supported).ToList();
            if (selected.Count == 0)
                return;
            foreach (var entry in selected)
                placements[entry.Def.Id] = destination;
            RefreshZones(selected[^1].Def.Id);
        }

        btnMainToExtra.Click += (_, _) => MoveSelected(lstMain, TrayMenuPlacement.Extra);
        btnMainToHidden.Click += (_, _) => MoveSelected(lstMain, TrayMenuPlacement.Hidden);
        btnExtraToMain.Click += (_, _) => MoveSelected(lstExtra, TrayMenuPlacement.Main);
        btnExtraToHidden.Click += (_, _) => MoveSelected(lstExtra, TrayMenuPlacement.Hidden);
        btnHiddenToMain.Click += (_, _) => MoveSelected(lstHidden, TrayMenuPlacement.Main);
        btnHiddenToExtra.Click += (_, _) => MoveSelected(lstHidden, TrayMenuPlacement.Extra);

        lstMain.DoubleClick += (_, _) => MoveSelected(lstMain, TrayMenuPlacement.Extra);
        lstExtra.DoubleClick += (_, _) => MoveSelected(lstExtra, TrayMenuPlacement.Main);
        lstHidden.DoubleClick += (_, _) => MoveSelected(lstHidden, TrayMenuPlacement.Extra);

        lstMain.SelectedIndexChanged += (_, _) => UpdateDetail(lstMain);
        lstExtra.SelectedIndexChanged += (_, _) => UpdateDetail(lstExtra);
        lstHidden.SelectedIndexChanged += (_, _) => UpdateDetail(lstHidden);

        cmbFilter.SelectedIndexChanged += (_, _) => RefreshZones();
        chkShowUnsupported.CheckedChanged += (_, _) => RefreshZones();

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
            "Вернуть стандартную схему меню трея и скрыть неподдерживаемые функции.",
            "Reset the tray menu to the default scheme and hide unsupported features.",
            "恢复默认托盘菜单布局并隐藏不支持的功能。"));
        btnHardwarePreset.Click += (_, _) =>
        {
            var auto = HardwareCapabilities.BuildInitialMenuLayout(hwProfile);
            foreach (var entry in entries)
                placements[entry.Def.Id] = entry.Supported
                    ? auto.GetValueOrDefault(entry.Def.Id, entry.Def.DefaultPlacement)
                    : TrayMenuPlacement.Hidden;
            RefreshZones();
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
        outer.Controls.Add(footer, 0, 5);

        void SyncWrapWidths()
        {
            int outerW = Math.Max(ThemePalette.Scale(form, 320), outer.ClientSize.Width - ThemePalette.Scale(form, 8));
            lblHeaderInfo.MaximumSize = new Size(outerW, 0);
            lblSummary.MaximumSize = new Size(outerW, 0);
            lblDetail.MaximumSize = new Size(outerW, 0);
        }

        form.Controls.Add(outer);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        RefreshZones();
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            SyncWrapWidths();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.Resize += (_, _) => SyncWrapWidths();
        form.DpiChanged += (_, _) =>
        {
            int nextRowH = Math.Max(22, ThemePalette.Scale(form, 24));
            lstMain.ItemHeight = nextRowH;
            lstExtra.ItemHeight = nextRowH;
            lstHidden.ItemHeight = nextRowH;
            SyncWrapWidths();
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };

        form.Tag = (Action)(() =>
        {
            var next = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
                next[entry.Def.Id] = entry.Supported
                    ? placements.GetValueOrDefault(entry.Def.Id, entry.Def.DefaultPlacement)
                    : TrayMenuPlacement.Hidden;

            SaveLayout(next);
            ExtendedTools.Notify(L.T("Конструктор меню трея сохранён.", "Tray menu layout saved.", "托盘菜单布局已保存。"));
        });
        return form;
    }
}
