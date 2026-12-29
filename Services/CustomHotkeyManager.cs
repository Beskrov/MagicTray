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
    private const int ProbeHotkeyId = 0x50FE;
    private const int BaseHotkeyId = 0x5100;

    internal enum HotkeyConflictKind
    {
        None = 0,
        ReservedSystemOrEditor = 1,
        UsedByMagicTray = 2,
        OccupiedByOtherApp = 3
    }

    internal readonly record struct HotkeyValidationResult(HotkeyConflictKind Kind, string? OwnerOrReason)
    {
        internal bool HasConflict => Kind != HotkeyConflictKind.None;
    }

    internal static bool TryGetReservedShortcutReason(uint mods, uint key, out string? reason)
    {
        reason = null;
        if (key == 0)
            return false;

        uint m = mods & 0x000Fu;
        var vk = (Keys)key;

        if (m == ModControl)
        {
            reason = vk switch
            {
                Keys.C => L.T("Системное копирование (Ctrl+C)", "System Copy (Ctrl+C)", "系统复制 (Ctrl+C)"),
                Keys.V => L.T("Системная вставка (Ctrl+V)", "System Paste (Ctrl+V)", "系统粘贴 (Ctrl+V)"),
                Keys.X => L.T("Системное вырезание (Ctrl+X)", "System Cut (Ctrl+X)", "系统剪切 (Ctrl+X)"),
                Keys.Z => L.T("Отмена действия (Ctrl+Z)", "Undo shortcut (Ctrl+Z)", "撤销操作 (Ctrl+Z)"),
                Keys.Y => L.T("Повтор действия (Ctrl+Y)", "Redo shortcut (Ctrl+Y)", "重做操作 (Ctrl+Y)"),
                Keys.A => L.T("Выделить всё (Ctrl+A)", "Select All (Ctrl+A)", "全选 (Ctrl+A)"),
                Keys.S => L.T("Сохранить файл (Ctrl+S)", "Save shortcut (Ctrl+S)", "保存文件 (Ctrl+S)"),
                Keys.F => L.T("Поиск в окнах (Ctrl+F)", "Find shortcut (Ctrl+F)", "查找 (Ctrl+F)"),
                Keys.H => L.T("Замена / История (Ctrl+H)", "Replace / History (Ctrl+H)", "替换 / 历史 (Ctrl+H)"),
                Keys.P => L.T("Печать (Ctrl+P)", "Print shortcut (Ctrl+P)", "打印 (Ctrl+P)"),
                Keys.N => L.T("Новое окно/документ (Ctrl+N)", "New window/file (Ctrl+N)", "新建窗口/文件 (Ctrl+N)"),
                Keys.O => L.T("Открыть файл (Ctrl+O)", "Open file (Ctrl+O)", "打开文件 (Ctrl+O)"),
                Keys.W => L.T("Закрыть вкладку (Ctrl+W)", "Close tab (Ctrl+W)", "关闭标签页 (Ctrl+W)"),
                Keys.T => L.T("Новая вкладка (Ctrl+T)", "New tab (Ctrl+T)", "新建标签页 (Ctrl+T)"),
                Keys.R => L.T("Обновить (Ctrl+R)", "Refresh shortcut (Ctrl+R)", "刷新 (Ctrl+R)"),
                Keys.L => L.T("Адресная строка (Ctrl+L)", "Address bar (Ctrl+L)", "地址栏 (Ctrl+L)"),
                Keys.Escape => L.T("Меню «Пуск» (Ctrl+Esc)", "Start Menu (Ctrl+Esc)", "开始菜单 (Ctrl+Esc)"),
                Keys.Tab => L.T("Переключение вкладок (Ctrl+Tab)", "Switch tabs (Ctrl+Tab)", "切换标签页 (Ctrl+Tab)"),
                Keys.Insert => L.T("Системное копирование (Ctrl+Insert)", "System Copy (Ctrl+Insert)", "系统复制 (Ctrl+Insert)"),
                Keys.Back or Keys.Delete => L.T("Удаление слова (Ctrl+Backspace/Del)", "Delete word (Ctrl+Backspace/Del)", "删除单词 (Ctrl+Backspace/Del)"),
                _ => null
            };
            return reason is not null;
        }

        if (m == ModAlt)
        {
            reason = vk switch
            {
                Keys.F4 => L.T("Закрытие окна (Alt+F4)", "Close window (Alt+F4)", "关闭窗口 (Alt+F4)"),
                Keys.Tab => L.T("Переключение окон (Alt+Tab)", "Switch windows (Alt+Tab)", "切换窗口 (Alt+Tab)"),
                Keys.Escape => L.T("Переключение окон (Alt+Esc)", "Cycle windows (Alt+Esc)", "切换窗口 (Alt+Esc)"),
                Keys.Space => L.T("Системное меню окна (Alt+Space)", "Window menu (Alt+Space)", "窗口系统菜单 (Alt+Space)"),
                Keys.Return => L.T("Свойства / полный экран (Alt+Enter)", "Properties / fullscreen (Alt+Enter)", "属性 / 全屏 (Alt+Enter)"),
                _ => null
            };
            return reason is not null;
        }

        if (m == ModShift)
        {
            bool isTypingChar =
                (vk >= Keys.A && vk <= Keys.Z)
                || (vk >= Keys.D0 && vk <= Keys.D9)
                || vk == Keys.Space
                || (vk >= Keys.Oem1 && vk <= Keys.OemClear);
            if (isTypingChar)
            {
                reason = L.T("Используется при наборе заглавных букв и символов (Shift+клавиша)", "Used for typing uppercase letters & symbols (Shift+key)", "用于输入大写字母与符号 (Shift+按键)");
                return true;
            }
            if (vk == Keys.Delete)
            {
                reason = L.T("Удаление без корзины (Shift+Delete)", "Permanent delete (Shift+Delete)", "永久删除 (Shift+Delete)");
                return true;
            }
            if (vk == Keys.Insert)
            {
                reason = L.T("Системная вставка (Shift+Insert)", "System Paste (Shift+Insert)", "系统粘贴 (Shift+Insert)");
                return true;
            }
            return false;
        }

        if (m == (ModControl | ModShift))
        {
            reason = vk switch
            {
                Keys.Escape => L.T("Диспетчер задач Windows (Ctrl+Shift+Esc)", "Windows Task Manager (Ctrl+Shift+Esc)", "Windows 任务管理器 (Ctrl+Shift+Esc)"),
                Keys.T => L.T("Восстановить закрытую вкладку (Ctrl+Shift+T)", "Reopen closed tab (Ctrl+Shift+T)", "恢复关闭的标签页 (Ctrl+Shift+T)"),
                _ => null
            };
            return reason is not null;
        }

        if (m == (ModControl | ModAlt) && vk == Keys.Delete)
        {
            reason = L.T("Экран безопасности Windows (Ctrl+Alt+Del)", "Windows Security screen (Ctrl+Alt+Del)", "Windows 安全选项 (Ctrl+Alt+Del)");
            return true;
        }

        return false;
    }

    internal static bool TryFindInternalMagicTrayOwner(uint mods, uint key, string? excludeOwnerKey, out string? ownerLabel)
    {
        ownerLabel = null;
        if (key == 0)
            return false;

        uint m = mods & 0x000Fu;
        static bool Match(uint candidateMod, uint candidateKey, uint m, uint key)
            => candidateKey == key && (candidateMod & 0x000Fu) == m && candidateKey != 0;

        if (!string.Equals(excludeOwnerKey, "clipboard", StringComparison.OrdinalIgnoreCase)
            && HardwareSettings.ClipboardHotkeyModifiers != 0
            && Match(HardwareSettings.ClipboardHotkeyModifiers, HardwareSettings.ClipboardHotkeyKey, m, key))
        {
            ownerLabel = L.T("История буфера обмена", "Clipboard History", "剪贴板历史");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "circle", StringComparison.OrdinalIgnoreCase)
            && HardwareSettings.CircleSearchHotkeyModifiers != 0
            && Match(HardwareSettings.CircleSearchHotkeyModifiers, HardwareSettings.CircleSearchHotkeyKey, m, key))
        {
            ownerLabel = L.T("Обведи и найди (OCR)", "Circle to Search (OCR)", "画圈搜索 (OCR)");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "text_layout", StringComparison.OrdinalIgnoreCase)
            && Match(HardwareSettings.TextLayoutHotkeyModifiers, HardwareSettings.TextLayoutHotkeyKey, m, key))
        {
            ownerLabel = L.T("Перевод раскладки текста (RU ↔ EN)", "Text layout switch (RU ↔ EN)", "文本布局转换 (RU ↔ EN)");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "text_case", StringComparison.OrdinalIgnoreCase)
            && Match(HardwareSettings.TextCaseHotkeyModifiers, HardwareSettings.TextCaseHotkeyKey, m, key))
        {
            ownerLabel = L.T("Смена регистра (CapsLock)", "Letter case toggle (CapsLock)", "大小写切换 (CapsLock)");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "mini_monitor", StringComparison.OrdinalIgnoreCase)
            && HardwareSettings.MiniMonitorHotkeyModifiers != 0
            && Match(HardwareSettings.MiniMonitorHotkeyModifiers, HardwareSettings.MiniMonitorHotkeyKey, m, key))
        {
            ownerLabel = L.T("Мини-монитор", "Mini-Monitor", "迷你监控");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "screenshot", StringComparison.OrdinalIgnoreCase)
            && Match(GpuController.ScreenshotHotkeyModifiers, GpuController.ScreenshotHotkeyKey, m, key))
        {
            ownerLabel = L.T("Скриншот экрана", "Screenshot", "屏幕截图");
            return true;
        }

        if (!string.Equals(excludeOwnerKey, "custom", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var entry in _entries)
            {
                if (Match(entry.Modifiers, entry.Key, m, key))
                {
                    ownerLabel = L.T($"Пользовательский хоткей ({GetActionLabel(entry)})", $"Custom hotkey ({GetActionLabel(entry)})", $"自定义快捷键 ({GetActionLabel(entry)})");
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool TryProbeGlobalHotkeyFree(uint mods, uint key)
    {
        if (_hwnd == IntPtr.Zero || key == 0)
            return true;

        bool free = RegisterHotKey(_hwnd, ProbeHotkeyId, (mods & 0x000Fu) | ModNoRepeat, key);
        if (free)
            _ = UnregisterHotKey(_hwnd, ProbeHotkeyId);
        return free;
    }

    internal static HotkeyValidationResult ValidateCandidateHotkey(
        uint mods,
        uint key,
        string? excludeOwnerKey,
        Func<uint, uint, bool>? externalProbe = null)
    {
        if (key == 0)
            return new HotkeyValidationResult(HotkeyConflictKind.None, null);

        if (TryGetReservedShortcutReason(mods, key, out string? reservedReason))
            return new HotkeyValidationResult(HotkeyConflictKind.ReservedSystemOrEditor, reservedReason);

        if (TryFindInternalMagicTrayOwner(mods, key, excludeOwnerKey, out string? internalOwner))
            return new HotkeyValidationResult(HotkeyConflictKind.UsedByMagicTray, internalOwner);

        if (externalProbe is not null && !externalProbe(mods, key))
            return new HotkeyValidationResult(HotkeyConflictKind.OccupiedByOtherApp, L.T("Другая программа в Windows", "Another app in Windows", "Windows 中的其他程序"));

        return new HotkeyValidationResult(HotkeyConflictKind.None, null);
    }

    internal static string FormatValidationMessage(HotkeyValidationResult result) => result.Kind switch
    {
        HotkeyConflictKind.ReservedSystemOrEditor => L.T(
            $"⚠ Запрещено: {result.OwnerOrReason}",
            $"⚠ Reserved: {result.OwnerOrReason}",
            $"⚠ 系统保留：{result.OwnerOrReason}"),
        HotkeyConflictKind.UsedByMagicTray => L.T(
            $"⚠ Уже используется в MagicTray: {result.OwnerOrReason}",
            $"⚠ Already used in MagicTray: {result.OwnerOrReason}",
            $"⚠ 已被 MagicTray 占用：{result.OwnerOrReason}"),
        HotkeyConflictKind.OccupiedByOtherApp => L.T(
            "⚠ Сочетание занято другой программой в Windows",
            "⚠ Shortcut is occupied by another app in Windows",
            "⚠ 此快捷键已被 Windows 中的其他程序占用"),
        _ => L.T("✓ Сочетание свободно", "✓ Shortcut is available", "✓ 快捷键可用")
    };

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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, MediaInput[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MediaInput
    {
        public uint Type;
        public MediaInputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct MediaInputUnion
    {
        [FieldOffset(0)] public MediaMouseInput Mouse;
        [FieldOffset(0)] public MediaKeybdInput Keyboard;
        [FieldOffset(0)] public MediaHardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MediaMouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MediaKeybdInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MediaHardwareInput
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    internal static int GetMediaInputStructSize() => Marshal.SizeOf<MediaInput>();

    private static bool SendMediaVirtualKey(ushort vk)
    {
        const uint InputKeyboard = 1;
        const uint KeyEventFExtendedKey = 0x0001;
        const uint KeyEventFKeyUp = 0x0002;
        var inputs = new MediaInput[]
        {
            new() { Type = InputKeyboard, Union = new MediaInputUnion { Keyboard = new MediaKeybdInput { WVk = vk, DwFlags = KeyEventFExtendedKey } } },
            new() { Type = InputKeyboard, Union = new MediaInputUnion { Keyboard = new MediaKeybdInput { WVk = vk, DwFlags = KeyEventFExtendedKey | KeyEventFKeyUp } } }
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<MediaInput>()) > 0;
    }

    internal sealed class HotkeyEntry
    {
        public uint Modifiers { get; set; }
        public uint Key { get; set; }
        public string ActionId { get; set; } = "";
        public string? ExePath { get; set; }
    }

    internal readonly record struct ActionDef(string Id, string Label);

    private static (AppLanguage Lang, ActionDef[] Items)? _cachedActions;

    internal static ActionDef[] Actions
    {
        get
        {
            var cur = L.Current;
            if (_cachedActions is { } cached && cached.Lang == cur)
                return cached.Items;
            var built = BuildLocalizedActions();
            _cachedActions = (cur, built);
            return built;
        }
    }

    internal static ActionDef[] BuildLocalizedActions() =>
    [
        // --- Профили настроек (5 слотов + сброс) ---
        new("profile_1", L.T("Профиль 1 (применить до перезагрузки)", "Profile 1 (apply for session)", "配置 1（本次会话生效）")),
        new("profile_2", L.T("Профиль 2 (применить до перезагрузки)", "Profile 2 (apply for session)", "配置 2（本次会话生效）")),
        new("profile_3", L.T("Профиль 3 (применить до перезагрузки)", "Profile 3 (apply for session)", "配置 3（本次会话生效）")),
        new("profile_4", L.T("Профиль 4 (применить до перезагрузки)", "Profile 4 (apply for session)", "配置 4（本次会话生效）")),
        new("profile_5", L.T("Профиль 5 (применить до перезагрузки)", "Profile 5 (apply for session)", "配置 5（本次会话生效）")),
        new("profile_reset", L.T("Профили: Сбросить активный профиль в сток", "Profiles: Reset active profile to baseline", "配置：重置当前配置为默认")),
        new("profile_next", L.T("Профили: Следующий профиль", "Profiles: Next profile", "配置：下一个配置")),
        new("profile_prev", L.T("Профили: Предыдущий профиль", "Profiles: Previous profile", "配置：上一个配置")),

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
        new("charge_limit_cycle", L.T("Батарея: Сменить лимит заряда (Дом / Офис / Дорога / Выкл)", "Battery: Cycle charge limit (Home / Office / Travel / Off)", "电池：循环切换充电上限")),
        new("charge_turbo_toggle", L.T("Быстрая зарядка (Charge Turbo)", "Fast charge (Charge Turbo)", "超级快充 (Charge Turbo)")),
        new("auto_power_toggle", L.T("Автоэкономия от батареи", "Auto battery saver", "电池自动省电")),
        new("battery_saver_toggle", L.T("Экономия батареи сейчас (вкл/выкл)", "Battery saver now (toggle)", "省电模式（立即开关）")),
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
        new("audio_output_cycle", L.T("Звук: Переключить устройство вывода (цикл + OSD)", "Audio: Switch output device (cycle + OSD)", "音频：循环切换输出设备（含屏幕提示）")),
        new("audio_input_cycle", L.T("Звук: Переключить микрофон (цикл + OSD)", "Audio: Switch microphone input (cycle + OSD)", "音频：循环切换麦克风输入（含屏幕提示）")),
        new("mute_all_mics", L.T("Звук: Заглушить все микрофоны", "Audio: Mute all microphones", "音频：静音所有麦克风")),
        new("meeting_mode", L.T("Звук: Режим созвона (вкл/выкл)", "Audio: Meeting Mode (toggle)", "音频：会议模式（开关）")),
        new("cleaning_mode", L.T("Сервис: Режим протирки экрана и клавиатуры", "Tools: Screen & keyboard cleaning mode", "工具：屏幕与键盘清洁模式")),
        new("media_play_pause", L.T("Медиа: Воспроизведение / Пауза", "Media: Play / Pause", "媒体：播放 / 暂停")),
        new("media_next_track", L.T("Медиа: Следующий трек", "Media: Next track", "媒体：下一曲")),
        new("media_prev_track", L.T("Медиа: Предыдущий трек", "Media: Previous track", "媒体：上一曲")),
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
        new("laptop_checkup", L.T("Открыть: Мастер проверки и диагностики ноутбука", "Open: Laptop Checkup & Hardware Diagnostics", "打开：笔记本验机与硬件诊断")),
        new("open_benchmark", L.T("Открыть бенчмарк CPU / GPU", "Open CPU / GPU Benchmark", "打开 CPU / GPU 基准测试")),
        new("open_leaderboard", L.T("Открыть: Онлайн-таблица ноутбуков", "Open: Online Laptop Leaderboard", "打开：在线笔记本榜单")),
        new("theme_toggle", L.T("MagicTray: Переключить Светлую / Тёмную тему", "MagicTray: Toggle Light / Dark theme", "MagicTray：切换浅色/深色主题")),
        new("keep_awake_toggle", L.T("Уснуть через 1 час (вкл/выкл таймера сна)", "Sleep in 1 hour (toggle sleep timer)", "1 小时后休眠（开关定时休眠）")),
        new("remote_work_toggle", L.T("Режим удалённой работы (вкл/выкл)", "Remote work mode (toggle)", "远程工作模式（开关）")),
        new("clipboard_history", L.T("Открыть: История буфера обмена", "Open: Clipboard History", "打开：剪贴板历史")),
        new("circle_search", L.T("Открыть: Обведи и найди (OCR с экрана)", "Open: Circle to Search (screen OCR)", "打开：画圈搜索（屏幕识别）")),
        new("text_layout_convert", L.T("Текст: Перевести раскладку (RU ↔ EN)", "Text: Convert keyboard layout (RU ↔ EN)", "文本：转换键盘布局 (RU ↔ EN)")),
        new("text_case_cycle", L.T("Текст: Сменить регистр (CapsLock)", "Text: Toggle letter case (CapsLock fix)", "文本：切换字母大小写 (修复 CapsLock)")),
        new("fan_noise_tester", L.T("Открыть: Контроль потребления и шума", "Open: Power & Noise Monitor", "打开：功耗与噪音监控")),
        new("live_mini_monitor", L.T("Показать/скрыть: Мини-монитор (FPS / CPU / GPU)", "Toggle: Mini-Monitor (FPS / CPU / GPU)", "显示/隐藏：迷你监控 (FPS / CPU / GPU)")),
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
        new("exp_kvm_toggle", L.T("[⚠ Эксперим.] Системник / KVM-станция (без гибернации от сети)", "[⚠ Exp.] Desktop / KVM Station (no hibernate on AC)", "[⚠ 实验性] 桌面 / KVM 工作站（插电不休眠）")),
        new("exp_touchpad_auto_toggle", L.T("[⚠ Эксперим.] Автоотключение тачпада при внешней мыши (вкл/выкл)", "[⚠ Exp.] Auto-disable touchpad on external mouse (toggle)", "[⚠ 实验性] 外接鼠标时自动禁用触控板（开关）")),
        new("exp_touchscreen_toggle", L.T("[⚠ Эксперим.] Сенсорный экран HID (вкл/выкл)", "[⚠ Exp.] Touchscreen HID toggle", "[⚠ 实验性] 触摸屏 HID（开关）")),
        new("exp_fan_full_speed_toggle", L.T("[⚠ Эксперим.] Турбо-обдув вентиляторов 100% (вкл/выкл)", "[⚠ Exp.] Full-speed 100% fan override (toggle)", "[⚠ 实验性] 强制全速风扇 100%（开关）")),
        new("exp_fan_curve_balanced", L.T("[⚠ Эксперим.] Кривая вентиляторов BIOS: Баланс", "[⚠ Exp.] BIOS fan curve: Balanced", "[⚠ 实验性] BIOS 风扇曲线：均衡")),
        new("exp_fan_curve_gaming", L.T("[⚠ Эксперим.] Кривая вентиляторов BIOS: Игровой", "[⚠ Exp.] BIOS fan curve: Gaming", "[⚠ 实验性] BIOS 风扇曲线：游戏")),
        new("exp_camera_bios_spoof_toggle", L.T("[⚠ Эксперим.] Подмена модели BIOS для камеры при Fn+F8 (вкл/выкл)", "[⚠ Exp.] Temporary camera BIOS model spoof on Fn+F8 (toggle)", "[⚠ 实验性] 关闭摄像头时临时切换 BIOS 机型名（开关）")),
        new("exp_bios_brightness_down", L.T("[⚠ Эксперим.] Яркость экрана через BIOS: − шаг", "[⚠ Exp.] BIOS screen brightness: − step", "[⚠ 实验性] BIOS 屏幕亮度：减一格")),
        new("exp_bios_brightness_up", L.T("[⚠ Эксперим.] Яркость экрана через BIOS: + шаг", "[⚠ Exp.] BIOS screen brightness: + step", "[⚠ 实验性] BIOS 屏幕亮度：加一格")),
        new("exp_legacy_backlight_toggle", L.T("[⚠ Эксперим.] Старые WMI-коды подсветки клавиатуры (вкл/выкл)", "[⚠ Exp.] Legacy keyboard backlight WMI codes (toggle)", "[⚠ 实验性] 旧版键盘背光扩展 WMI（开关）")),

        // --- Быстрые действия Windows и запуск ---
        new("win_volume_mixer", L.T("Windows: Микшер громкости", "Windows: Volume mixer", "Windows：音量合成器")),
        new("win_bluetooth", L.T("Windows: Устройства Bluetooth", "Windows: Bluetooth devices", "Windows：蓝牙设备")),
        new("win_sound", L.T("Windows: Параметры звука (выбор вывода)", "Windows: Sound settings (output device)", "Windows：声音设置（选择输出）")),
        new("win_nightlight", L.T("Windows: Ночной свет (Защита глаз)", "Windows: Night light (Eye care)", "Windows：夜间模式（护眼）")),
        new("win_hdr", L.T("Windows: Настройки HDR (яркость SDR)", "Windows: HDR settings (SDR brightness)", "Windows：HDR 设置（SDR 亮度）")),
        new("win_clear_clipboard", L.T("Windows: Очистить буфер обмена", "Windows: Clear clipboard", "Windows：清空剪贴板")),
        new("win_snip", L.T("Windows: Ножницы (скриншот области)", "Windows: Snipping Tool (area capture)", "Windows：截图工具（区域截图）")),
        new("win_screen_record", L.T("Windows: Запись области экрана (Win+Shift+R)", "Windows: Screen region recording (Win+Shift+R)", "Windows：区域录屏 (Win+Shift+R)")),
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

    private static string ConfigPath => AppPaths.GetDataFile("custom_hotkeys.json");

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
            if (TryGetReservedShortcutReason(entry.Modifiers, entry.Key, out _))
            {
                id++;
                continue;
            }
            if (RegisterHotKey(_hwnd, id, entry.Modifiers | ModNoRepeat, entry.Key))
                _registered[id] = entry;
            id++;
        }
    }

    internal static Func<IDisposable>? SuspendAllHotkeysForCaptureFactory { get; set; }

    private sealed class NoopDisposable : IDisposable
    {
        internal static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    internal static IDisposable SuspendAllHotkeysForCapture()
        => SuspendAllHotkeysForCaptureFactory?.Invoke() ?? NoopDisposable.Instance;

    internal static void ReloadFromDisk()
    {
        Load();
        RegisterAll();
    }

    internal static void ReRegisterAll() => RegisterAll();

    private static void Load()
    {
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(ConfigPath, static s => !string.IsNullOrWhiteSpace(s));
            if (json is not null)
                _entries = JsonSerializer.Deserialize<List<HotkeyEntry>>(json) ?? [];
        }
        catch { _entries = []; }
    }

    private static void Save()
    {
        try
        {
            AtomicFileWriter.WriteAllTextAtomic(ConfigPath, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private sealed class BlackoutCurtainForm : Form
    {
        private const int WmEraseBkgnd = 0x0014;

        internal BlackoutCurtainForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.Black;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
            UpdateStyles();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
            => e.Graphics.FillRectangle(Brushes.Black, ClientRectangle);

        protected override void OnPaint(PaintEventArgs e)
            => e.Graphics.FillRectangle(Brushes.Black, ClientRectangle);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmEraseBkgnd)
            {
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }
    }

    private static readonly List<BlackoutCurtainForm> _screenOverlays = [];
    private static bool _curtainCursorHidden;
    private static byte? _curtainSavedBrightness;

    internal static readonly HashSet<string> CuratedHotkeyActionIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "profile_1", "profile_2", "profile_3", "profile_4", "profile_5", "profile_reset", "profile_next", "profile_prev",
        "perf_mode_toggle", "hunter_toggle", "bios_mode_cycle",
        "dgpu_toggle", "gpu_oc_gaming", "gpu_oc_reset", "turbo_toggle", "igpu_mode_cycle",
        "charge_once_100", "battery_saver_toggle", "charge_limit_cycle", "charge_turbo_toggle",
        "kb_backlight_cycle", "kb_als_toggle", "fn_lock_toggle",
        "touchpad_haptics_cycle", "mic_mute_toggle", "camera_mute_toggle", "spatial_audio_toggle",
        "audio_output_cycle", "audio_input_cycle", "mute_all_mics", "meeting_mode", "cleaning_mode", "media_play_pause", "media_next_track", "media_prev_track",
        "refresh_rate_cycle", "color_cycle", "comfort_display_cycle", "shadow_boost_cycle",
        "toggle_builtin_display", "screen_off", "display_als_brightness_toggle", "display_drr_toggle",
        "open_dashboard", "laptop_checkup", "open_benchmark", "open_leaderboard", "keep_awake_toggle", "remote_work_toggle",
        "clipboard_history", "circle_search", "text_layout_convert", "text_case_cycle",
        "live_mini_monitor", "exp_fan_full_speed_toggle",
        "win_snip", "win_screen_record", "win_screenshot_clip", "win_sleep", "win_hibernate",
        "win_always_on_top", "win_apps_features", "win_appwiz", "win_devmgmt",
        "open_url", "run_exe"
    };

    internal static IReadOnlyList<ActionDef> GetHotkeyPickerActions(
        DeckLayoutSettings.DeckSupportSnapshot? support = null,
        string? preserveActionId = null)
    {
        var snap = support ?? DeckLayoutSettings.DeckSupportSnapshot.CaptureCurrent();
        var list = new List<ActionDef>(40);
        foreach (var act in BuildLocalizedActions())
        {
            bool keepLegacy = !string.IsNullOrWhiteSpace(preserveActionId)
                && string.Equals(act.Id, preserveActionId, StringComparison.OrdinalIgnoreCase);
            if (!keepLegacy && (!CuratedHotkeyActionIds.Contains(act.Id) || !DeckLayoutSettings.IsDeckActionSupported(act.Id, snap)))
                continue;
            list.Add(act);
        }
        return list;
    }

    internal static bool MatchesActionFilter(string? label, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;
        if (string.IsNullOrWhiteSpace(label))
            return false;

        foreach (string token in filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (label.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        }
        return true;
    }

    internal static IReadOnlyList<(string? Id, string Label)> GetSortedActionChoices(
        bool includeNone,
        string? filter = null,
        string? preserveActionId = null,
        DeckLayoutSettings.DeckSupportSnapshot? support = null)
    {
        var actions = GetHotkeyPickerActions(support, preserveActionId);
        var list = new List<(string? Id, string Label)>(actions.Count + 1);
        if (includeNone)
        {
            string noneLabel = L.T("Выкл (не назначено)", "Off (unassigned)", "关闭（未分配）");
            if (MatchesActionFilter(noneLabel, filter))
                list.Add((null, noneLabel));
        }

        var pinnedTop = new List<(string? Id, string Label)>();
        var regular = new List<(string? Id, string Label)>();
        foreach (var act in actions)
        {
            if (!MatchesActionFilter(act.Label, filter))
                continue;
            if (act.Id is "run_exe" or "open_url")
                pinnedTop.Add((act.Id, act.Label));
            else
                regular.Add((act.Id, act.Label));
        }

        regular.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.CurrentCultureIgnoreCase));
        list.AddRange(regular);
        list.AddRange(pinnedTop);
        return list;
    }

    internal static (TextBox FilterBox, ComboBox ActionCombo, Func<string?> GetSelectedId, Action<string?> SelectId)
        CreateSearchableActionPicker(
            Control dpiHost,
            bool includeNone,
            string? initialActionId,
            int preferredWidthLogicalPx = 360)
    {
        var txtFilter = new TextBox
        {
            PlaceholderText = L.T("🔍 Поиск действия (например: экран, GPU, звук)…", "🔍 Filter actions (e.g. display, GPU, sound)...", "🔍 搜索操作（例如：屏幕、显卡、音量）..."),
            Margin = ThemePalette.ScalePadding(dpiHost, 0, 0, 0, 4)
        };
        var cmb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0)
        };

        var currentChoices = new List<(string? Id, string Label)>();
        bool updating = false;

        int maxMeasuredW = 0;
        var allInitial = GetSortedActionChoices(includeNone, preserveActionId: initialActionId);
        foreach (var ch in allInitial)
            maxMeasuredW = Math.Max(maxMeasuredW, TextRenderer.MeasureText(ch.Label, cmb.Font).Width);
        int extraPad = (int)Math.Ceiling(56 * (dpiHost.DeviceDpi / 96.0));
        int minComboW = Math.Min(ThemePalette.Scale(dpiHost, preferredWidthLogicalPx), maxMeasuredW + extraPad);
        cmb.MinimumSize = new Size(Math.Max(ThemePalette.Scale(dpiHost, 200), minComboW), 0);
        cmb.DropDownWidth = Math.Min(ThemePalette.Scale(dpiHost, 540), maxMeasuredW + extraPad);
        txtFilter.MinimumSize = new Size(cmb.MinimumSize.Width, 0);

        string? selectedId = initialActionId;

        void Populate(string? preferredId)
        {
            updating = true;
            try
            {
                currentChoices.Clear();
                currentChoices.AddRange(GetSortedActionChoices(includeNone, txtFilter.Text, initialActionId));
                cmb.BeginUpdate();
                cmb.Items.Clear();
                foreach (var ch in currentChoices)
                    cmb.Items.Add(ch.Label);

                if (currentChoices.Count > 0)
                {
                    int idx = string.IsNullOrWhiteSpace(preferredId)
                        ? 0
                        : currentChoices.FindIndex(c => string.Equals(c.Id, preferredId, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0)
                        idx = 0;
                    cmb.SelectedIndex = idx;
                    selectedId = currentChoices[idx].Id;
                }
                else
                {
                    selectedId = null;
                }
                cmb.EndUpdate();
            }
            finally
            {
                updating = false;
            }
        }

        cmb.SelectedIndexChanged += (_, _) =>
        {
            if (updating)
                return;
            selectedId = cmb.SelectedIndex >= 0 && cmb.SelectedIndex < currentChoices.Count
                ? currentChoices[cmb.SelectedIndex].Id
                : null;
        };

        txtFilter.TextChanged += (_, _) => Populate(selectedId);
        Populate(initialActionId);

        string? GetId() => cmb.SelectedIndex >= 0 && cmb.SelectedIndex < currentChoices.Count
            ? currentChoices[cmb.SelectedIndex].Id
            : selectedId;

        void SetId(string? id)
        {
            selectedId = id;
            if (!string.IsNullOrEmpty(txtFilter.Text))
                txtFilter.Text = "";
            else
                Populate(id);
        }

        return (txtFilter, cmb, GetId, SetId);
    }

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

    private static void CloseAllScreenCurtains()
    {
        var existing = _screenOverlays.ToList();
        _screenOverlays.Clear();
        foreach (var overlay in existing)
        {
            if (!overlay.IsDisposed)
                overlay.Close();
        }
        if (_curtainCursorHidden)
        {
            _curtainCursorHidden = false;
            try { Cursor.Show(); } catch { }
        }
        if (_curtainSavedBrightness is { } saved)
        {
            _curtainSavedBrightness = null;
            _ = Task.Run(() => TrySetScreenBrightness(saved));
        }
    }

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
                    if (_screenOverlays.Any(o => !o.IsDisposed))
                    {
                        CloseAllScreenCurtains();
                        return true;
                    }

                    long openedAt = Environment.TickCount64;
                    bool closing = false;
                    void CloseCurtainsIfReady()
                    {
                        if (closing || Environment.TickCount64 - openedAt <= 480)
                            return;
                        closing = true;
                        CloseAllScreenCurtains();
                    }

                    var screens = Screen.AllScreens;
                    if (screens.Length == 0)
                        screens = [Screen.PrimaryScreen!];

                    foreach (var scr in screens)
                    {
                        var overlay = new BlackoutCurtainForm(scr.Bounds);
                        overlay.KeyDown += (_, _) => CloseCurtainsIfReady();
                        overlay.MouseDown += (_, _) => CloseCurtainsIfReady();
                        overlay.FormClosed += (_, _) =>
                        {
                            _screenOverlays.Remove(overlay);
                            if (!closing && _screenOverlays.Count == 0)
                            {
                                closing = true;
                                CloseAllScreenCurtains();
                            }
                        };
                        _screenOverlays.Add(overlay);
                    }

                    if (!_curtainCursorHidden)
                    {
                        _curtainCursorHidden = true;
                        try { Cursor.Hide(); } catch { }
                    }

                    foreach (var overlay in _screenOverlays)
                        overlay.Show();
                    if (_screenOverlays.Count > 0)
                        _screenOverlays[0].Activate();

                    // Убираем яркость встроенного экрана асинхронно уже ПОСЛЕ отрисовки чёрной шторки,
                    // чтобы избежать вспышки/дёргания перед скрытием рабочего стола.
                    _ = Task.Run(() =>
                    {
                        byte? saved = TryGetScreenBrightness();
                        _curtainSavedBrightness = saved;
                        if (saved.HasValue && saved.Value > 0)
                            TrySetScreenBrightness(0);
                    });
                    return true;
                case "open_url":
                    if (!string.IsNullOrWhiteSpace(entry.ExePath))
                    {
                        string url = entry.ExePath.Trim();
                        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            url = "https://" + url;
                        StartupManager.LaunchNonElevated(url);
                    }
                    return true;
                case "win_volume_mixer":
                    StartupManager.LaunchNonElevated("ms-settings:apps-volume");
                    return true;
                case "win_bluetooth":
                    StartupManager.LaunchNonElevated("ms-settings:bluetooth");
                    return true;
                case "win_sound":
                    StartupManager.LaunchNonElevated("ms-settings:sound");
                    return true;
                case "win_nightlight":
                    StartupManager.LaunchNonElevated("ms-settings:nightlight");
                    return true;
                case "win_hdr":
                    StartupManager.LaunchNonElevated("ms-settings:display-advancedgraphics");
                    return true;
                case "win_clear_clipboard":
                    Clipboard.Clear();
                    ToastPopup.Show("MagicTray", L.T("Буфер обмена очищен.", "Clipboard cleared.", "剪贴板已清空。"), ToastIconKind.None, durationMs: 1400);
                    return true;
                case "win_snip":
                    StartupManager.LaunchNonElevated("ms-screenclip:");
                    return true;
                case "win_screen_record":
                    if (Environment.OSVersion.Version.Build < 22621)
                    {
                        ToastPopup.Show(
                            "MagicTray",
                            L.T("Штатная запись области экрана («Ножницы») доступна только в Windows 11 (сборка 22621+).",
                                "Built-in screen region recording (Snipping Tool) requires Windows 11 (Build 22621+).",
                                "内置区域录屏（截图工具）仅支持 Windows 11（Build 22621+）。"),
                            ToastIconKind.Warning,
                            durationMs: 3600);
                        return false;
                    }
                    _ = CentralKeyboardHook.SendWinShiftRWhenModifiersReleasedAsync(800);
                    return true;
                case "win_screenshot_clip":
                    var bounds = SystemInformation.VirtualScreen;
                    using (var bmp = new Bitmap(bounds.Width, bounds.Height))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                        Clipboard.SetImage(bmp);
                    }
                    ToastPopup.Show("MagicTray", L.T("Скриншот скопирован в буфер обмена.", "Screenshot copied to clipboard.", "截图已复制到剪贴板。"), ToastIconKind.Screenshot, durationMs: 1500);
                    return true;
                case "win_calc":
                    StartupManager.LaunchNonElevated("calc.exe");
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
                    StartupManager.LaunchNonElevated("ms-settings:appsfeatures");
                    return true;
                case "win_appwiz":
                    StartupManager.LaunchNonElevated("appwiz.cpl");
                    return true;
                case "win_devmgmt":
                    StartupManager.LaunchNonElevated("devmgmt.msc");
                    return true;
                case "win_downloads_folder":
                {
                    string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    if (Directory.Exists(dl))
                        StartupManager.LaunchNonElevated(dl);
                    return true;
                }
                case "win_empty_recycle_bin":
                    _ = Task.Run(() => SHEmptyRecycleBinW(IntPtr.Zero, null, 0));
                    return true;
                case "run_exe":
                    if (!string.IsNullOrWhiteSpace(entry.ExePath) && File.Exists(entry.ExePath))
                        StartupManager.LaunchNonElevated(entry.ExePath);
                    return true;
                case "media_play_pause":
                    if (SendMediaVirtualKey(0xB3))
                        ToastPopup.Show("MagicTray", L.T("Воспроизведение / Пауза", "Play / Pause", "播放 / 暂停"), ToastIconKind.MediaPlayPause, durationMs: 1100);
                    return true;
                case "media_next_track":
                    if (SendMediaVirtualKey(0xB0))
                        ToastPopup.Show("MagicTray", L.T("Следующий трек", "Next track", "下一曲"), ToastIconKind.MediaNext, durationMs: 1100);
                    return true;
                case "media_prev_track":
                    if (SendMediaVirtualKey(0xB1))
                        ToastPopup.Show("MagicTray", L.T("Предыдущий трек", "Previous track", "上一曲"), ToastIconKind.MediaPrev, durationMs: 1100);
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
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.Up => "↑",
        Keys.Down => "↓",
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

    internal static IReadOnlyList<(string Combo, string Action, bool Active, HotkeyConflictKind ConflictKind)> GetConfiguredSummaryDetailed()
        => _entries.Select(e =>
        {
            bool active = _registered.Values.Contains(e);
            HotkeyConflictKind kind = active
                ? HotkeyConflictKind.None
                : TryGetReservedShortcutReason(e.Modifiers, e.Key, out _)
                    ? HotkeyConflictKind.ReservedSystemOrEditor
                    : TryFindInternalMagicTrayOwner(e.Modifiers, e.Key, "custom", out _)
                        ? HotkeyConflictKind.UsedByMagicTray
                        : HotkeyConflictKind.OccupiedByOtherApp;
            return (FormatHotkey(e.Modifiers, e.Key), GetActionLabel(e), active, kind);
        }).ToList();

    internal static IReadOnlyList<(string Combo, string Action, bool Active)> GetConfiguredSummary()
        => _entries.Select(e => (FormatHotkey(e.Modifiers, e.Key), GetActionLabel(e), _registered.Values.Contains(e))).ToList();

    internal static Form BuildHotkeysDialogForTest() => CreateHotkeysDialogForm();

    internal static void ShowDialog()
    {
        using var form = CreateHotkeysDialogForm();
        form.ShowDialog();
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateHotkeysDialogForm()
    {
        var form = new Form
        {
            Text = L.T("Пользовательские хоткеи", "Custom hotkeys", "自定义快捷键"),
            AutoScaleMode = AutoScaleMode.Dpi,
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
            MinimumSize = ThemePalette.ScaleSize(form, 0, 110),
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false
        };
        list.Columns.Add(L.T("Сочетание", "Shortcut", "快捷键"), ThemePalette.Scale(form, 175));
        list.Columns.Add(L.T("Действие", "Action", "操作"), ThemePalette.Scale(form, 370));
        list.Columns.Add(L.T("Статус", "Status", "状态"), ThemePalette.Scale(form, 110));
        ThemePalette.ApplyDarkListViewHeader(list);
        void SyncListCols()
        {
            if (list.IsDisposed || list.Columns.Count < 3) return;
            int avail = list.ClientSize.Width - 4;
            if (avail <= 0) return;
            int c0 = ThemePalette.Scale(form, 180);
            int c2 = ThemePalette.Scale(form, 115);
            int c1 = Math.Max(ThemePalette.Scale(form, 220), avail - c0 - c2);
            list.Columns[0].Width = c0;
            list.Columns[1].Width = c1;
            list.Columns[2].Width = c2;
        }
        list.Resize += (_, _) => SyncListCols();

        void RefreshList()
        {
            list.Items.Clear();
            foreach (var e in _entries)
            {
                bool active = _registered.Values.Contains(e);
                bool reserved = !active && TryGetReservedShortcutReason(e.Modifiers, e.Key, out _);
                bool internalDup = !active && !reserved && TryFindInternalMagicTrayOwner(e.Modifiers, e.Key, "custom", out _);
                var item = new ListViewItem(FormatHotkey(e.Modifiers, e.Key)) { UseItemStyleForSubItems = false };
                item.SubItems.Add(GetActionLabel(e));
                string statusText = active
                    ? L.T("● Активен", "● Active", "● 有效")
                    : reserved
                        ? L.T("● Системное", "● Reserved", "● 系统保留")
                        : internalDup
                            ? L.T("● Конфликт", "● Conflict", "● 冲突")
                            : L.T("● Занят", "● Busy", "● 冲突");
                var stSub = item.SubItems.Add(statusText);
                stSub.ForeColor = active ? ThemePalette.SuccessColor : ThemePalette.DangerColor;
                item.Tag = e;
                list.Items.Add(item);
            }
        }

        var inputGrid = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 3,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 10, 0, 8)
        };
        inputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ThemePalette.Scale(form, 250)));
        inputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblKey = new Label { Text = L.T("Сочетание (нажмите клавиши):", "Shortcut (press keys):", "组合键（请按下按键）："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4) };
        var lblAct = new Label { Text = L.T("Действие:", "Action:", "操作："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 4) };
        var keyBoxPanel = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6)
        };
        keyBoxPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        keyBoxPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var txtKey = new TextBox { Dock = DockStyle.Top, ReadOnly = true, PlaceholderText = L.T("Например: Ctrl + Alt + H", "e.g. Ctrl + Alt + H", "例如：Ctrl + Alt + H"), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4) };
        var lblKeyStatus = new Label
        {
            Text = "",
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 238), 0),
            Margin = new Padding(0),
            Visible = false
        };
        keyBoxPanel.Controls.Add(txtKey, 0, 0);
        keyBoxPanel.Controls.Add(lblKeyStatus, 0, 1);

        uint capturedMods = 0;
        uint capturedKey = 0;

        var (txtActFilter, cmbAct, getActionId, _) = CreateSearchableActionPicker(form, includeNone: false, initialActionId: null, preferredWidthLogicalPx: 410);
        txtActFilter.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4);
        cmbAct.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2);
        var actPickerPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 0, 0, 0, 5),
            Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 6)
        };
        bool syncingPicker = false;
        void SyncPickerLayout()
        {
            if (syncingPicker)
                return;
            syncingPicker = true;
            try
            {
                int w = Math.Max(cmbAct.MinimumSize.Width, actPickerPanel.ClientSize.Width);
                if (w > 0)
                {
                    if (txtActFilter.Width != w) txtActFilter.Width = w;
                    if (cmbAct.Width != w) cmbAct.Width = w;
                }
                actPickerPanel.PerformLayout();
                int minParentH = cmbAct.Bottom + actPickerPanel.Padding.Bottom;
                if (minParentH > 0 && actPickerPanel.MinimumSize.Height != minParentH)
                    actPickerPanel.MinimumSize = new Size(0, minParentH);
                inputGrid.PerformLayout();
            }
            finally
            {
                syncingPicker = false;
            }
        }
        actPickerPanel.SizeChanged += (_, _) => SyncPickerLayout();
        cmbAct.HandleCreated += (_, _) => SyncPickerLayout();
        cmbAct.FontChanged += (_, _) => { actPickerPanel.MinimumSize = Size.Empty; SyncPickerLayout(); };
        cmbAct.Resize += (_, _) => SyncPickerLayout();
        cmbAct.LocationChanged += (_, _) => SyncPickerLayout();
        actPickerPanel.Controls.Add(txtActFilter);
        actPickerPanel.Controls.Add(cmbAct);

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
            var selId = getActionId();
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
        inputGrid.Controls.Add(keyBoxPanel, 0, 1);
        inputGrid.Controls.Add(actPickerPanel, 1, 1);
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

        IDisposable? captureGuard = null;

        bool ProbeCustomCandidate(uint m, uint k)
        {
            if (captureGuard is null)
            {
                uint normM = m & 0x000Fu;
                if (_registered.Values.Any(e => (e.Modifiers & 0x000Fu) == normM && e.Key == k))
                    return true;
            }
            return TryProbeGlobalHotkeyFree(m, k);
        }

        void ReleaseCaptureGuard()
        {
            captureGuard?.Dispose();
            captureGuard = null;
        }

        void UpdateCapturedKeyStatus()
        {
            if (capturedKey == 0 || capturedMods == 0)
            {
                lblKeyStatus.Visible = false;
                btnAdd.Enabled = true;
                return;
            }

            var validation = ValidateCandidateHotkey(capturedMods, capturedKey, "custom", ProbeCustomCandidate);
            lblKeyStatus.Text = FormatValidationMessage(validation);
            lblKeyStatus.Tag = validation.HasConflict ? "danger" : "success";
            lblKeyStatus.Visible = true;
            ThemePalette.Apply(lblKeyStatus);
            btnAdd.Enabled = validation.Kind is HotkeyConflictKind.None or HotkeyConflictKind.OccupiedByOtherApp;
            ThemePalette.EnsureFormFitsContent(form);
        }

        txtKey.Enter += (_, _) =>
        {
            captureGuard ??= SuspendAllHotkeysForCapture();
        };
        txtKey.Leave += (_, _) => ReleaseCaptureGuard();
        form.FormClosed += (_, _) => ReleaseCaptureGuard();

        txtKey.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                form.DialogResult = DialogResult.OK;
                form.Close();
                return;
            }
            if (e.KeyCode == Keys.Return && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                return;
            }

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
                UpdateCapturedKeyStatus();
                return;
            }
            capturedMods = mod;
            capturedKey = (uint)e.KeyCode;
            txtKey.Text = FormatHotkey(capturedMods, capturedKey);
            UpdateCapturedKeyStatus();
        };

        btnAdd.Click += (_, _) =>
        {
            if (capturedKey == 0 || capturedMods == 0)
            {
                MessageBox.Show(form, L.T("Нажмите сочетание клавиш (с Ctrl, Alt или Shift) в поле слева.", "Press a shortcut (with Ctrl, Alt or Shift) in the left field.", "请在左侧框中按下组合键（含 Ctrl、Alt 或 Shift）。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var check = ValidateCandidateHotkey(capturedMods, capturedKey, "custom");
            if (check.Kind is HotkeyConflictKind.ReservedSystemOrEditor or HotkeyConflictKind.UsedByMagicTray)
            {
                MessageBox.Show(form, FormatValidationMessage(check), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string? actId = getActionId();
            if (string.IsNullOrWhiteSpace(actId))
                return;
            string? exe = (actId == "run_exe" || actId == "open_url") ? txtExe.Text.Trim() : null;
            if (actId == "run_exe" && string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show(form, L.T("Выберите программу через кнопку «Обзор...».", "Select a program using the Browse button.", "请通过“浏览...”按钮选择程序。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (actId == "open_url" && string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show(form, L.T("Введите адрес веб-сайта (URL).", "Enter a website URL.", "请输入网址 (URL)。"), L.T("Хоткей", "Hotkey", "快捷键"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ReleaseCaptureGuard();
            _entries.RemoveAll(x => x.Modifiers == capturedMods && x.Key == capturedKey);
            _entries.Add(new HotkeyEntry { Modifiers = capturedMods, Key = capturedKey, ActionId = actId, ExePath = exe });
            Save();
            RegisterAll();
            RefreshList();
            UpdateCapturedKeyStatus();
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
                "Системные горячие клавиши Windows (0% нагрузки CPU, безопасно для античитов).",
                "Native Windows system hotkeys (0% CPU overhead, anti-cheat safe).",
                "使用系统级快捷键（零 CPU 占用，对反作弊安全）。"),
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
        SyncListCols();
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            SyncListCols();
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            SyncListCols();
        };
        return form;
    }
}