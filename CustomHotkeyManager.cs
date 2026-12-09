using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace MagicTray;

internal static class CustomHotkeyManager
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private const int BaseHotkeyId = 0x5100;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    internal sealed class HotkeyEntry
    {
        public uint Modifiers { get; set; }
        public uint Key { get; set; }
        public string ActionId { get; set; } = "";
        public string? ExePath { get; set; }
    }

    internal readonly record struct ActionDef(string Id, string Label);

    internal static readonly ActionDef[] Actions = BuildLocalizedActions();

    internal static ActionDef[] BuildLocalizedActions() =>
    [
        // --- Профили настроек (5 слотов + сброс) ---
        new("profile_1", L.T("Профиль 1 (применить до перезагрузки)", "Profile 1 (apply for session)", "配置 1（本次会话生效）")),
        new("profile_2", L.T("Профиль 2 (применить до перезагрузки)", "Profile 2 (apply for session)", "配置 2（本次会话生效）")),
        new("profile_3", L.T("Профиль 3 (применить до перезагрузки)", "Profile 3 (apply for session)", "配置 3（本次会话生效）")),
        new("profile_4", L.T("Профиль 4 (применить до перезагрузки)", "Profile 4 (apply for session)", "配置 4（本次会话生效）")),
        new("profile_5", L.T("Профиль 5 (применить до перезагрузки)", "Profile 5 (apply for session)", "配置 5（本次会话生效）")),
        new("profile_reset", L.T("Профили: Сбросить активный профиль в сток", "Profiles: Reset active profile to baseline", "配置：重置当前配置为默认")),

        // --- Питание, батарея и производительность ---
        new("perf_mode_toggle", L.T("Производительный режим / Fn+P (вкл/выкл)", "Performance mode / Fn+P (toggle)", "性能模式 / Fn+P（开关）")),
        new("hunter_toggle", L.T("Режим HUNTER (вкл/выкл)", "HUNTER mode (toggle)", "HUNTER 模式（开关）")),
        new("bios_mode_cycle", L.T("Режим BIOS (цикл: Умный → Произв. → HUNTER)", "BIOS mode (cycle: Smart → Perf → HUNTER)", "BIOS 性能模式（循环切换）")),
        new("dgpu_toggle", L.T("Переключить NVIDIA RTX (dGPU)", "Toggle NVIDIA RTX (dGPU)", "切换 NVIDIA RTX 独显")),
        new("gpu_oc_gaming", L.T("Разгон NVIDIA GPU: Игровой пресет (+реком.)", "NVIDIA GPU OC: Gaming preset (+rec.)", "NVIDIA 显卡超频：游戏预设")),
        new("gpu_oc_reset", L.T("Разгон NVIDIA GPU: Сбросить в сток (0 / 0 МГц)", "NVIDIA GPU OC: Reset to stock (0 / 0 MHz)", "NVIDIA 显卡超频：重置为默认")),
        new("turbo_toggle", L.T("Turbo Boost CPU (Вкл → Игровой → Мягкий → Выкл)", "CPU Turbo Boost (On → Gaming → Efficient → Off)", "CPU 睿频（开启 → 游戏限频 → 高效 → 关闭）")),
        new("igpu_mode_cycle", L.T("Встроенная графика iGPU (Макс. → Баланс → Экономия)", "Integrated GPU iGPU (Max → Balanced → Battery)", "核显功耗模式（最高性能 → 平衡 → 省电）")),
        new("charge_once_100", L.T("Батарея: Зарядить до 100% один раз", "Battery: Charge to 100% once", "电池：单次充至 100%")),
        new("charge_limit_cycle", L.T("Батарея: Сменить лимит заряда (Дом / Офис / Путешествия / Выкл)", "Battery: Cycle charge limit (Home / Office / Travel / Off)", "电池：循环切换充电上限")),
        new("charge_turbo_toggle", L.T("Быстрая зарядка (Charge Turbo)", "Fast charge (Charge Turbo)", "超级快充 (Charge Turbo)")),
        new("auto_power_toggle", L.T("Автоэкономия от батареи", "Auto battery saver", "电池自动省电")),
        new("fan_dust_clean", L.T("Охлаждение: Продувка вентиляторов от пыли (вкл/выкл)", "Cooling: Fan dust cleaning (toggle)", "散热：风扇除尘模式（开关）")),
        new("lid_power_on_toggle", L.T("BIOS: Включение при открытии крышки (вкл/выкл)", "BIOS: Power on by opening lid (toggle)", "BIOS：开盖自动开机（开关）")),
        new("lid_wake_toggle", L.T("Крышка: Пробуждение из сна при открытии (вкл/выкл)", "Lid: Wake from sleep on open (toggle)", "屏幕盖：开盖唤醒（开关）")),
        new("reboot_bios", L.T("Система: Перезагрузка в BIOS (UEFI)...", "System: Reboot to BIOS (UEFI)...", "系统：重启进入 BIOS (UEFI)...")),

        // --- Клавиатура, звук, камера и экран ---
        new("kb_backlight_cycle", L.T("Клавиатура: Подсветка (Выкл → Слабая → Сильная)", "Keyboard: Cycle backlight (Off → Weak → Strong)", "键盘：循环切换背光亮度")),
        new("kb_als_toggle", L.T("Клавиатура: Автоподсветка по датчику света ALS (вкл/выкл)", "Keyboard: Auto backlight by light sensor ALS (toggle)", "键盘：环境光自动背光 ALS（开关）")),
        new("fn_lock_toggle", L.T("Клавиатура: Fn-Lock (F1–F12 ↔ мультимедиа)", "Keyboard: Fn-Lock (F1–F12 ↔ media)", "键盘：Fn 锁定切换")),
        new("touchpad_haptics_cycle", L.T("Тачпад: Виброотклик (Слабо → Средне → Сильно)", "Touchpad: Haptics level (Soft → Medium → Strong)", "触控板：震动反馈强度（循环）")),
        new("mic_mute_toggle", L.T("Микрофон: Вкл / Выкл (+ индикатор F7)", "Microphone: Mute toggle (+ F7 LED)", "麦克风：静音切换（含 F7 指示灯）")),
        new("camera_mute_toggle", L.T("Камера: Шторка приватности (вкл/выкл F8)", "Camera: Privacy shutter toggle (F8)", "摄像头：隐私开关切换 (F8)")),
        new("wifi_toggle", L.T("Сеть: Wi-Fi (вкл/выкл)", "Network: Wi-Fi (toggle)", "网络：Wi-Fi（开/关）")),
        new("spatial_audio_toggle", L.T("Звук: Пространственный звук Honor (вкл/выкл)", "Audio: Honor Spatial Audio (toggle)", "音频：荣耀空间音频（开关）")),
        new("refresh_rate_cycle", L.T("Экран: Переключить частоту (60 Гц ↔ макс. Гц)", "Display: Toggle refresh rate (60 Hz ↔ max Hz)", "屏幕：切换刷新率（60 Hz ↔ 最高）")),
        new("color_cycle", L.T("Цветовой профиль (Native → sRGB → DCI-P3)", "Color profile (Native → sRGB → DCI-P3)", "色彩配置（Native → sRGB → DCI-P3）")),
        new("comfort_display_cycle", L.T("Экран: Защита глаз / Электронная книга (цикл)", "Display: Eye care / E-book (cycle)", "屏幕：护眼 / 电子书模式（循环）")),
        new("shadow_boost_cycle", L.T("Экран: Высветление теней для шутеров (Выкл → Мягко → Сильно)", "Display: Shooter shadow boost (Off → Soft → Strong)", "屏幕：射击游戏暗部提亮（关 → 柔和 → 强力）")),
        new("printscreen_mode_toggle", L.T("PrintScreen: Ножницы ↔ Сразу в буфер обмена", "PrintScreen: Snipping Tool ↔ Clipboard", "PrintScreen：截图工具 ↔ 剪贴板")),
        new("toggle_builtin_display", L.T("Экран: Отключить встроенную матрицу (внешний/удалёнка)", "Display: Toggle built-in panel (external/remote)", "屏幕：切换内置面板（外接/远程）")),
        new("screen_off", L.T("Экран: Чёрная шторка (выключить подсветку)", "Display: Blackout screen", "屏幕：黑屏关闭背光")),
        new("display_als_brightness_toggle", L.T("Экран: Автояркость по датчику света ALS (вкл/выкл)", "Display: Adaptive Brightness ALS (toggle)", "屏幕：环境光自适应亮度 ALS（开关）")),
        new("display_drr_toggle", L.T("Экран: Автогерцовка Windows DRR (вкл/выкл)", "Display: Windows Dynamic Refresh Rate DRR (toggle)", "屏幕：Windows 动态刷新率 DRR（开关）")),

        // --- Инструменты и окна MagicTray ---
        new("open_dashboard", L.T("Открыть: Пульт MagicTray", "Open: MagicTray Control Deck", "打开：MagicTray 控制台")),
        new("theme_toggle", L.T("MagicTray: Переключить Светлую / Тёмную тему", "MagicTray: Toggle Light / Dark theme", "MagicTray：切换浅色/深色主题")),
        new("keep_awake_toggle", L.T("Уснуть через 1 час (вкл/выкл таймера сна)", "Sleep in 1 hour (toggle sleep timer)", "1 小时后休眠（开关定时休眠）")),
        new("remote_work_toggle", L.T("Режим удалённой работы (вкл/выкл)", "Remote work mode (toggle)", "远程工作模式（开关）")),
        new("clipboard_history", L.T("Открыть: История буфера обмена", "Open: Clipboard History", "打开：剪贴板历史")),
        new("circle_search", L.T("Открыть: Обведи и найди (OCR с экрана)", "Open: Circle to Search (screen OCR)", "打开：画圈搜索（屏幕识别）")),
        new("text_layout_convert", L.T("Текст: Перевести раскладку (RU ↔ EN)", "Text: Convert keyboard layout (RU ↔ EN)", "文本：转换键盘布局 (RU ↔ EN)")),
        new("text_case_cycle", L.T("Текст: Сменить регистр (CapsLock)", "Text: Toggle letter case (CapsLock fix)", "文本：切换字母大小写 (修复 CapsLock)")),
        new("fan_noise_tester", L.T("Открыть: Анализатор шума вентиляторов", "Open: Fan Noise Analyzer", "打开：风扇噪音分析器")),
        new("auto_battery_saver_dialog", L.T("Открыть: Настройка автоэкономии от батареи", "Open: Auto Battery Saver Settings", "打开：电池自动省电设置")),
        new("profiles_dialog", L.T("Открыть: Редактор 5 профилей и сценариев", "Open: 5 Profiles & Scenarios Manager", "打开：5 组配置与场景编辑器")),
        new("app_profiles_dialog", L.T("Открыть: Автопрофили игр и программ", "Open: Game & App Auto-Profiles", "打开：游戏与应用自动配置")),
        new("keyboard_hub_dialog", L.T("Открыть: Подсветка клавиатуры, ALS и расписание", "Open: Keyboard Backlight, ALS & Schedule", "打开：键盘背光、光感与计划")),
        new("display_hub_dialog", L.T("Открыть: Экран и цветовые профили", "Open: Display & Color Profiles Hub", "打开：屏幕与色彩配置中心")),
        new("gpu_oc_dialog", L.T("Открыть: Разгон NVIDIA GPU (NVAPI) и FPS-лимит", "Open: NVIDIA GPU Overclock (NVAPI) & FPS cap", "打开：NVIDIA 显卡超频与帧率上限")),
        new("open_nvidia_panel", L.T("Открыть: Панель управления NVIDIA (Optimus / MUX)", "Open: NVIDIA Control Panel (Optimus / MUX)", "打开：NVIDIA 控制面板 (Optimus / 独显直连)")),
        new("pc_manager_compat_dialog", L.T("Открыть: Совместимость с HONOR PC Manager", "Open: HONOR PC Manager Compatibility", "打开：HONOR 电脑管家兼容设置")),
        new("tray_menu_dialog", L.T("Открыть: Конструктор меню трея", "Open: Tray Menu Constructor", "打开：托盘菜单自定义")),
        new("drivers_dialog", L.T("Открыть: Драйвера и BIOS", "Open: Drivers & BIOS", "打开：驱动程序与 BIOS")),
        new("help_dialog", L.T("Открыть: Справка и контакты", "Open: Help & Contacts", "打开：帮助与联系")),
        new("create_color_profiles", L.T("Инструмент: Создать базовые профили экрана (EDID/sRGB/P3)", "Tool: Create base display profiles (EDID/sRGB/P3)", "工具：创建基础屏幕色彩配置")),
        new("driver_backup", L.T("Инструмент: Бэкап драйверов и калибровки (.zip)", "Tool: Backup drivers & calibration (.zip)", "工具：备份驱动与校色文件 (.zip)")),
        new("office_license_fix", L.T("Инструмент: Исправить лицензию Office (OEM)", "Tool: Repair Office license (OEM)", "工具：修复 Office (OEM) 许可证")),
        new("experimental_dialog", L.T("Открыть: Экспериментальное", "Open: Experimental", "打开：实验性功能")),
        new("exp_kvm_toggle", L.T("[⚠ Эксперим.] Системник / KVM-станция (без S4 от сети, вкл/выкл)", "[⚠ Exp.] Desktop / KVM Station (keep S0 on AC, toggle)", "[⚠ 实验性] 桌面 / KVM 工作站（开关）")),
        new("exp_touchpad_auto_toggle", L.T("[⚠ Эксперим.] Автоотключение тачпада при внешней мыши (вкл/выкл)", "[⚠ Exp.] Auto-disable touchpad on external mouse (toggle)", "[⚠ 实验性] 外接鼠标时自动禁用触控板（开关）")),
        new("exp_touchscreen_toggle", L.T("[⚠ Эксперим.] Сенсорный экран HID (вкл/выкл)", "[⚠ Exp.] Touchscreen HID toggle", "[⚠ 实验性] 触摸屏 HID（开关）")),
        new("exp_fan_full_speed_toggle", L.T("[⚠ Эксперим.] Турбо-обдув вентиляторов 100% (вкл/выкл)", "[⚠ Exp.] Full-speed 100% fan override (toggle)", "[⚠ 实验性] 强制全速风扇 100%（开关）")),
        new("exp_fan_curve_balanced", L.T("[⚠ Эксперим.] Кривая вентиляторов BIOS: Баланс", "[⚠ Exp.] BIOS fan curve: Balanced", "[⚠ 实验性] BIOS 风扇曲线：均衡")),
        new("exp_fan_curve_gaming", L.T("[⚠ Эксперим.] Кривая вентиляторов BIOS: Игровой", "[⚠ Exp.] BIOS fan curve: Gaming", "[⚠ 实验性] BIOS 风扇曲线：游戏")),
        new("exp_camera_bios_spoof_toggle", L.T("[⚠ Эксперим.] Подмена модели BIOS для камеры при Fn+F8 (вкл/выкл)", "[⚠ Exp.] Temporary camera BIOS model spoof on Fn+F8 (toggle)", "[⚠ 实验性] 关闭摄像头时临时切换 BIOS 机型名（开关）")),
        new("exp_bios_brightness_down", L.T("[⚠ Эксперим.] Яркость экрана BIOS WMI (0x06 0x35): − шаг", "[⚠ Exp.] BIOS WMI brightness step − (0x06 0x35)", "[⚠ 实验性] BIOS WMI 亮度减一格 (0x06 0x35)")),
        new("exp_bios_brightness_up", L.T("[⚠ Эксперим.] Яркость экрана BIOS WMI (0x06 0x35): + шаг", "[⚠ Exp.] BIOS WMI brightness step + (0x06 0x35)", "[⚠ 实验性] BIOS WMI 亮度加一格 (0x06 0x35)")),
        new("exp_legacy_backlight_toggle", L.T("[⚠ Эксперим.] Старые WMI-коды подсветки клавиатуры (вкл/выкл)", "[⚠ Exp.] Legacy keyboard backlight WMI codes (toggle)", "[⚠ 实验性] 旧版键盘背光扩展 WMI（开关）")),

        // --- Быстрые действия Windows и запуск ---
        new("win_volume_mixer", L.T("Windows: Микшер громкости", "Windows: Volume mixer", "Windows：音量合成器")),
        new("win_bluetooth", L.T("Windows: Устройства Bluetooth", "Windows: Bluetooth devices", "Windows：蓝牙设备")),
        new("win_sound", L.T("Windows: Параметры звука (выбор вывода)", "Windows: Sound settings (output device)", "Windows：声音设置（选择输出）")),
        new("win_nightlight", L.T("Windows: Ночной свет (Защита глаз)", "Windows: Night light (Eye care)", "Windows：夜间模式（护眼）")),
        new("win_hdr", L.T("Windows: Настройки HDR (яркость SDR)", "Windows: HDR settings (SDR brightness)", "Windows：HDR 设置（SDR 亮度）")),
        new("win_clear_clipboard", L.T("Windows: Очистить буфер обмена", "Windows: Clear clipboard", "Windows：清空剪贴板")),
        new("win_snip", L.T("Windows: Ножницы (скриншот области)", "Windows: Snipping Tool (area capture)", "Windows：截图工具（区域截图）")),
        new("win_screenshot_clip", L.T("Windows: Скриншот экрана в буфер", "Windows: Full screenshot to clipboard", "Windows：全屏截图到剪贴板")),
        new("win_calc", L.T("Windows: Калькулятор", "Windows: Calculator", "Windows：计算器")),
        new("win_sleep", L.T("Windows: Перевести в сон", "Windows: Sleep", "Windows：睡眠")),
        new("win_hibernate", L.T("Windows: Гибернация", "Windows: Hibernate", "Windows：休眠")),
        new("win_always_on_top", L.T("Окно: Поверх всех окон (вкл/выкл)", "Window: Always on Top (toggle)", "窗口：置顶显示（开关）")),
        new("win_apps_features", L.T("Windows: Установленные приложения", "Windows: Installed Apps", "Windows：已安装的应用")),
        new("win_appwiz", L.T("Windows: Программы и компоненты (классика)", "Windows: Programs and Features (classic)", "Windows：程序和功能（经典）")),
        new("win_devmgmt", L.T("Windows: Диспетчер устройств", "Windows: Device Manager", "Windows：设备管理器")),
        new("win_downloads_folder", L.T("Папка: Открыть «Загрузки»", "Folder: Open Downloads", "文件夹：打开“下载”")),
        new("win_empty_recycle_bin", L.T("Windows: Очистить корзину", "Windows: Empty Recycle Bin", "Windows：清空回收站")),
        new("open_url", L.T("Открыть веб-ссылку (URL)...", "Open web link (URL)...", "打开网页链接 (URL)...")),
        new("run_exe", L.T("Запустить свою программу (.exe)...", "Launch custom program (.exe)...", "启动自定义程序 (.exe)..."))
    ];

    private static IntPtr _hwnd;
    private static Action<string, string?>? _dispatcher;
    private static List<HotkeyEntry> _entries = [];
    private static readonly Dictionary<int, HotkeyEntry> _registered = [];

    private static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicTray", "custom_hotkeys.json");

    internal static void Initialize(IntPtr hwnd, Action<string, string?> dispatcher)
    {
        _hwnd = hwnd;
        _dispatcher = dispatcher;
        Load();
        RegisterAll();
    }

    internal static void HandleHotkeyMessage(int id)
    {
        if (!_registered.TryGetValue(id, out var entry))
            return;

        if (ExecuteBuiltInWindowsAction(entry))
            return;

        _dispatcher?.Invoke(entry.ActionId, entry.ExePath);
    }

    internal static bool ExecuteAction(string actionId, string? exePath = null)
    {
        if (string.IsNullOrWhiteSpace(actionId))
            return false;

        var entry = new HotkeyEntry { ActionId = actionId, ExePath = exePath };
        if (ExecuteBuiltInWindowsAction(entry))
            return true;

        if (_dispatcher is null)
            return false;

        _dispatcher.Invoke(actionId, exePath);
        return true;
    }

    internal static void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (var id in _registered.Keys)
            UnregisterHotKey(_hwnd, id);
        _registered.Clear();
    }

    private static void RegisterAll()
    {
        UnregisterAll();
        if (_hwnd == IntPtr.Zero) return;

        int id = BaseHotkeyId;
        foreach (var entry in _entries)
        {
            if (RegisterHotKey(_hwnd, id, entry.Modifiers | ModNoRepeat, entry.Key))
                _registered[id] = entry;
            id++;
        }
    }

    internal static void ReloadFromDisk()
    {
        Load();
        RegisterAll();
    }

    private static void Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                _entries = JsonSerializer.Deserialize<List<HotkeyEntry>>(json) ?? [];
            }
        }
        catch { _entries = []; }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static Form? _screenOverlay;

    private static byte? TryGetScreenBrightness()
    {
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\wmi");
            using var searcher = new System.Management.ManagementObjectSearcher(
                scope, new System.Management.ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"));
            using var results = searcher.Get();
            foreach (System.Management.ManagementBaseObject mObj in results)
            {
                using (mObj)
                {
                    if (mObj["CurrentBrightness"] != null)
                        return Convert.ToByte(mObj["CurrentBrightness"]);
                }
            }
        }
        catch { }
        return null;
    }

    private static void TrySetScreenBrightness(byte level)
    {
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\wmi");
            using var searcher = new System.Management.ManagementObjectSearcher(
                scope, new System.Management.ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));
            using var results = searcher.Get();
            foreach (System.Management.ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (item is System.Management.ManagementObject mObj)
                        mObj.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, level });
                }
            }
        }
        catch { }
    }
    internal static void TriggerBuiltInScreenOff()
        => ExecuteBuiltInWindowsAction(new HotkeyEntry { ActionId = "screen_off" });

    internal static bool TriggerActionById(string actionId, string? exePath = null)
    {
        if (string.IsNullOrWhiteSpace(actionId))
            return false;

        var entry = new HotkeyEntry { ActionId = actionId, ExePath = exePath };
        if (ExecuteBuiltInWindowsAction(entry))
            return true;

        if (_dispatcher is not null)
        {
            _dispatcher.Invoke(actionId, exePath);
            return true;
        }
        return false;
    }

    private static void ToggleForegroundAlwaysOnTop()
    {
        const int GwlExStyle = -20;
        const long WsExTopmost = 0x00000008L;
        const uint SwpNosize = 0x0001;
        const uint SwpNomove = 0x0002;
        const uint SwpNoactivate = 0x0010;

        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return;

        var cls = new StringBuilder(64);
        _ = GetClassName(hwnd, cls, cls.Capacity);
        string className = cls.ToString();
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return;

        long exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        bool wasTopMost = (exStyle & WsExTopmost) != 0;
        IntPtr insertAfter = wasTopMost ? new IntPtr(-2) : new IntPtr(-1);
        if (!SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, SwpNosize | SwpNomove | SwpNoactivate))
            return;

        var titleBuf = new StringBuilder(128);
        _ = GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
        string title = titleBuf.ToString().Trim();
        if (title.Length > 48)
            title = title[..48] + "…";
        string suffix = string.IsNullOrEmpty(title) ? "" : $" — {title}";
        GpuController.NotifyCallback?.Invoke(!wasTopMost
            ? L.T($"Поверх всех окон: ВКЛ{suffix}", $"Always on Top: ON{suffix}", $"窗口置顶：开{suffix}")
            : L.T($"Поверх всех окон: ВЫКЛ{suffix}", $"Always on Top: OFF{suffix}", $"窗口置顶：关{suffix}"));
    }

    private static bool ExecuteBuiltInWindowsAction(HotkeyEntry entry)
    {
        try
        {
            switch (entry.ActionId)
            {
                case "screen_off":
                    if (_screenOverlay is { IsDisposed: false })
                    {
                        _screenOverlay.Close();
                        return true;
                    }

                    byte? savedBrightness = TryGetScreenBrightness();
                    if (savedBrightness.HasValue && savedBrightness.Value > 0)
                        TrySetScreenBrightness(0);

                    long openedAt = Environment.TickCount64;
                    bool cursorHidden = false;

                    var overlay = new Form
                    {
                        FormBorderStyle = FormBorderStyle.None,
                        BackColor = Color.Black,
                        TopMost = true,
                        ShowInTaskbar = false,
                        KeyPreview = true,
                        StartPosition = FormStartPosition.Manual,
                        Bounds = SystemInformation.VirtualScreen
                    };

                    void CloseIfReady()
                    {
                        if (Environment.TickCount64 - openedAt > 400)
                            overlay.Close();
                    }

                    overlay.KeyDown += (_, _) => CloseIfReady();
                    overlay.MouseDown += (_, _) => CloseIfReady();
                    overlay.Shown += (_, _) =>
                    {
                        Cursor.Hide();
                        cursorHidden = true;
                    };
                    overlay.FormClosed += (_, _) =>
                    {
                        if (cursorHidden) Cursor.Show();
                        if (savedBrightness.HasValue)
                            TrySetScreenBrightness(savedBrightness.Value);
                        if (ReferenceEquals(_screenOverlay, overlay))
                            _screenOverlay = null;
                    };

                    _screenOverlay = overlay;
                    overlay.Show();
                    overlay.Activate();
                    return true;
                case "open_url":
                    if (!string.IsNullOrWhiteSpace(entry.ExePath))
                    {
                        string url = entry.ExePath.Trim();
                        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            url = "https://" + url;
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    }
                    return true;
                case "win_volume_mixer":
                    Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true });
                    return true;
                case "win_bluetooth":
                    Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
                    return true;
                case "win_sound":
                    Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
                    return true;
                case "win_nightlight":
                    Process.Start(new ProcessStartInfo("ms-settings:nightlight") { UseShellExecute = true });
                    return true;
                case "win_hdr":
                    Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true });
                    return true;
                case "win_clear_clipboard":
                    Clipboard.Clear();
                    return true;
                case "win_snip":
                    Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
                    return true;
                case "win_screenshot_clip":
                    var bounds = SystemInformation.VirtualScreen;
                    using (var bmp = new Bitmap(bounds.Width, bounds.Height))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                        Clipboard.SetImage(bmp);
                    }
                    return true;
                case "win_calc":
                    Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
                    return true;
                case "win_sleep":
                    Application.SetSuspendState(PowerState.Suspend, false, false);
                    return true;
                case "win_hibernate":
                    Application.SetSuspendState(PowerState.Hibernate, false, false);
                    return true;
                case "win_always_on_top":
                    ToggleForegroundAlwaysOnTop();
                    return true;
                case "win_apps_features":
                    Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
                    return true;
                case "win_appwiz":
                    Process.Start(new ProcessStartInfo("appwiz.cpl") { UseShellExecute = true });
                    return true;
                case "win_devmgmt":
                    Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
                    return true;
                case "win_downloads_folder":
                {
                    string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    if (Directory.Exists(dl))
                        Process.Start(new ProcessStartInfo(dl) { UseShellExecute = true });
                    return true;
                }
                case "win_empty_recycle_bin":
                    _ = Task.Run(() => SHEmptyRecycleBinW(IntPtr.Zero, null, 0));
                    return true;
                case "run_exe":
                    if (!string.IsNullOrWhiteSpace(entry.ExePath) && File.Exists(entry.ExePath))
                        Process.Start(new ProcessStartInfo(entry.ExePath) { UseShellExecute = true });
                    return true;
                default:
                    return false;
            }
        }
        catch { return true; }
    }

    internal static string FormatKeyName(Keys key) => key switch
    {
        Keys.Oemtilde => L.T("` (Ё)", "` (~)", "` (~)"),
        Keys.Capital => "CapsLock",
        Keys.Pause => "Pause / Break",
        Keys.Scroll => "ScrollLock",
        Keys.Return => "Enter",
        Keys.Back => "Backspace",
        Keys.Escape => "Esc",
        Keys.Prior => "PageUp",
        Keys.Next => "PageDown",
        Keys.Snapshot => "PrintScreen",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemPipe => "\\",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.Oemcomma => ",",
        Keys.OemPeriod => ".",
        Keys.OemQuestion => "/",
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
        >= Keys.NumPad0 and <= Keys.NumPad9 => $"Num {(int)(key - Keys.NumPad0)}",
        _ => key.ToString()
    };

    internal static string FormatHotkey(uint mods, uint key)
    {
        var parts = new List<string>();
        if ((mods & ModControl) != 0) parts.Add("Ctrl");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModShift) != 0) parts.Add("Shift");
        if ((mods & ModWin) != 0) parts.Add("Win");
        parts.Add(FormatKeyName((Keys)key));
        return string.Join(" + ", parts);
    }

    private static string GetActionLabel(HotkeyEntry e)
    {
        var label = Actions.FirstOrDefault(a => a.Id == e.ActionId).Label ?? e.ActionId;
        if (e.ActionId == "open_url" && !string.IsNullOrWhiteSpace(e.ExePath))
            return L.T($"URL: {e.ExePath}", $"URL: {e.ExePath}", $"链接：{e.ExePath}");
        if (e.ActionId == "run_exe" && !string.IsNullOrWhiteSpace(e.ExePath))
            return L.T($"Запуск: {Path.GetFileName(e.ExePath)}", $"Launch: {Path.GetFileName(e.ExePath)}", $"启动：{Path.GetFileName(e.ExePath)}");
        return label;
    }

    internal static IReadOnlyList<(string Combo, string Action, bool Active)> GetConfiguredSummary()
        => _entries.Select(e => (FormatHotkey(e.Modifiers, e.Key), GetActionLabel(e), _registered.Values.Contains(e))).ToList();

    internal static void ShowDialog()
    {
        using var form = new Form
        {
            Text = L.T("Пользовательские хоткеи", "Custom hotkeys", "自定义快捷键"),
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = true,
            MinimizeBox = false,
            TopMost = true
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 700, 470);
        form.MinimumSize = ThemePalette.ScaleSize(form, 580, 400);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill
        };
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        list.Columns.Add(L.T("Сочетание", "Shortcut", "快捷键"), ThemePalette.Scale(form, 175));
        list.Columns.Add(L.T("Действие", "Action", "操作"), ThemePalette.Scale(form, 370));
        list.Columns.Add(L.T("Статус", "Status", "状态"), ThemePalette.Scale(form, 95));

        void RefreshList()
        {
            list.Items.Clear();
            foreach (var e in _entries)
            {
                bool active = _registered.Values.Contains(e);
                var item = new ListViewItem(FormatHotkey(e.Modifiers, e.Key)) { UseItemStyleForSubItems = false };
                item.SubItems.Add(GetActionLabel(e));
                var stSub = item.SubItems.Add(active ? L.T("● Активен", "● Active", "● 有效") : L.T("● Занят", "● Busy", "● 冲突"));
                stSub.ForeColor = active ? ThemePalette.SuccessColor : ThemePalette.DangerColor;
                item.Tag = e;
                list.Items.Add(item);
            }
        }

        var inputGrid = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 3,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 10, 0, 8)
        };
        inputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ThemePalette.Scale(form, 250)));
        inputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var lblKey = new Label { Text = L.T("Сочетание (нажмите клавиши):", "Shortcut (press keys):", "组合键（请按下按键）："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4) };
        var lblAct = new Label { Text = L.T("Действие:", "Action:", "操作："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 4) };
        var txtKey = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, PlaceholderText = L.T("Например: Ctrl + Alt + H", "e.g. Ctrl + Alt + H", "例如：Ctrl + Alt + H"), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6) };
        uint capturedMods = 0;
        uint capturedKey = 0;

        txtKey.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;

            uint mod = 0;
            if (e.Control) mod |= ModControl;
            if (e.Alt) mod |= ModAlt;
            if (e.Shift) mod |= ModShift;
            if (mod == 0)
            {
                txtKey.Text = L.T("Нужен Ctrl, Alt или Shift", "Requires Ctrl, Alt or Shift", "需要 Ctrl、Alt 或 Shift");
                capturedMods = 0;
                capturedKey = 0;
                return;
            }
            capturedMods = mod;
            capturedKey = (uint)e.KeyCode;
            txtKey.Text = FormatHotkey(capturedMods, capturedKey);
        };

        var cmbAct = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 6)
        };
        foreach (var a in Actions) cmbAct.Items.Add(a.Label);
        cmbAct.SelectedIndex = 0;

        var exePanel = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Visible = false,
            Margin = new Padding(0)
        };
        exePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        exePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var txtExe = new TextBox { Dock = DockStyle.Fill, PlaceholderText = L.T("Путь к .exe или URL...", "Path to .exe or URL...", ".exe 路径或网址..."), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var btnBrowse = new Button { Text = L.T("Обзор...", "Browse...", "浏览..."), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 2, 10, 2) };
        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog { Filter = L.T("Программы (*.exe)|*.exe|Все файлы (*.*)|*.*", "Programs (*.exe)|*.exe|All files (*.*)|*.*", "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*") };
            if (ofd.ShowDialog(form) == DialogResult.OK) txtExe.Text = ofd.FileName;
        };
        exePanel.Controls.Add(txtExe, 0, 0);
        exePanel.Controls.Add(btnBrowse, 1, 0);

        cmbAct.SelectedIndexChanged += (_, _) =>
        {
            var selId = Actions[cmbAct.SelectedIndex].Id;
            bool isExe = selId == "run_exe";
            bool isUrl = selId == "open_url";
            exePanel.Visible = isExe || isUrl;
            btnBrowse.Visible = isExe;
            txtExe.PlaceholderText = isUrl
                ? "https://example.com"
                : L.T("Путь к .exe или файлу...", "Path to .exe or file...", ".exe 或文件路径...");
        };

        inputGrid.Controls.Add(lblKey, 0, 0);
        inputGrid.Controls.Add(lblAct, 1, 0);
        inputGrid.Controls.Add(txtKey, 0, 1);
        inputGrid.Controls.Add(cmbAct, 1, 1);
        inputGrid.Controls.Add(exePanel, 0, 2);
        inputGrid.SetColumnSpan(exePanel, 2);

        var btnBar = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var leftBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        var btnAdd = new Button { Text = L.T("Добавить", "Add", "添加"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var btnDel = new Button { Text = L.T("Удалить выбранный", "Remove selected", "删除所选"), Tag = "danger", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3) };
        leftBtns.Controls.AddRange([btnAdd, btnDel]);
        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), DialogResult = DialogResult.OK };
        btnBar.Controls.Add(leftBtns, 0, 0);
        btnBar.Controls.Add(btnClose, 1, 0);

        btnAdd.Click += (_, _) =>
        {
            if (capturedKey == 0 || capturedMods == 0)
            {
                MessageBox.Show(form, L.T("Нажмите сочетание клавиш (с Ctrl, Alt или Shift) в поле слева.", "Press a shortcut (with Ctrl, Alt or Shift) in the left field.", "请在左侧框中按下组合键（含 Ctrl、Alt 或 Shift）。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var act = Actions[cmbAct.SelectedIndex];
            string? exe = (act.Id == "run_exe" || act.Id == "open_url") ? txtExe.Text.Trim() : null;
            if (act.Id == "run_exe" && string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show(form, L.T("Выберите программу через кнопку «Обзор...».", "Select a program using the Browse button.", "请通过“浏览...”按钮选择程序。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (act.Id == "open_url" && string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show(form, L.T("Введите адрес веб-сайта (URL).", "Enter a website URL.", "请输入网址 (URL)。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _entries.RemoveAll(x => x.Modifiers == capturedMods && x.Key == capturedKey);
            _entries.Add(new HotkeyEntry { Modifiers = capturedMods, Key = capturedKey, ActionId = act.Id, ExePath = exe });
            Save();
            RegisterAll();
            RefreshList();
        };

        btnDel.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == 0) return;
            if (list.SelectedItems[0].Tag is HotkeyEntry entry)
            {
                _entries.Remove(entry);
                Save();
                RegisterAll();
                RefreshList();
            }
        };

        var lblHint = new Label
        {
            Text = L.T(
                "Работает через Win32 RegisterHotKey (0% нагрузки CPU, безопасно для античитов).",
                "Uses Win32 RegisterHotKey (0% CPU overhead, anti-cheat safe).",
                "使用 Win32 RegisterHotKey（零 CPU 占用，对反作弊安全）。"),
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            Tag = "muted"
        };

        root.Controls.Add(list, 0, 0);
        root.Controls.Add(inputGrid, 0, 1);
        root.Controls.Add(btnBar, 0, 2);
        root.Controls.Add(lblHint, 0, 3);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        RefreshList();
        ThemePalette.ClampFormToWorkingArea(form);
        form.ShowDialog();
        ProcessEfficiency.TrimWorkingSet();
    }
}