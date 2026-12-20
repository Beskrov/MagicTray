using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Экспериментальный обработчик расширенных триггеров Fn+ (WMI-события прошивки HONOR BIOS
/// и опциональный перехват системных мультимедиа-клавиш WH_KEYBOARD_LL) с поддержкой
/// нескольких действий (цепочки) на одно нажатие, несмотря на возможные дубли со штатным BIOS/Windows.
/// </summary>
internal static class ExperimentalFnTriggers
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int TriggerCooldownMs = 450;
    internal const int RapidAudioCycleCooldownMs = 40;

    internal static int ResolveRuleCooldownMs(IEnumerable<FnTriggerActionStep> steps) =>
        steps.Any(s => s.ActionId is "audio_output_cycle" or "audio_input_cycle")
            ? RapidAudioCycleCooldownMs
            : TriggerCooldownMs;

    internal sealed class FnTriggerActionStep
    {
        public string ActionId { get; set; } = "";
        public string? ExePath { get; set; }
    }

    internal sealed class FnTriggerRule
    {
        public string TriggerKey { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public List<FnTriggerActionStep> Actions { get; set; } = [];
    }

    internal readonly record struct TriggerPresetDef(
        string Key,
        string RuLabel,
        string EnLabel,
        string ZhLabel,
        bool RequiresHidHook)
    {
        internal string Label => L.T(RuLabel, EnLabel, ZhLabel);
    }

    internal static readonly TriggerPresetDef[] KnownPresets =
    [
        new("wmi:group:fn_p",
            "Fn + P — Переключение режима мощности BIOS (Умный / Произв. / HUNTER)",
            "Fn + P — BIOS power mode toggle (Smart / Perf / HUNTER)",
            "Fn + P — BIOS 性能模式切换（智能 / 高性能 / 狂暴）",
            false),
        new("wmi:0x02A8",
            "Fn + P → Вход в HUNTER (0x2A8)",
            "Fn + P → Entering HUNTER mode (0x2A8)",
            "Fn + P → 切换至狂暴模式 (0x2A8)",
            false),
        new("wmi:group:fn_space",
            "Fn + Пробел — Переключение подсветки клавиатуры (WMI)",
            "Fn + Space — Keyboard backlight cycle (WMI)",
            "Fn + 空格 — 键盘背光切换 (WMI)",
            false),
        new("wmi:0x0287",
            "Fn + F7 — Микрофон (WMI 0x287)",
            "Fn + F7 — Microphone key (WMI 0x287)",
            "Fn + F7 — 麦克风快捷键 (WMI 0x287)",
            false),
        new("wmi:0x0288",
            "Fn + F8 — Камера (WMI 0x288)",
            "Fn + F8 — Camera key (WMI 0x288)",
            "Fn + F8 — 摄像头快捷键 (WMI 0x288)",
            false),
        new("wmi:0x0289",
            "Fn + F9 — Wi-Fi / Проекция (WMI 0x289)",
            "Fn + F9 — Wi-Fi / Projection key (WMI 0x289)",
            "Fn + F9 — Wi-Fi / 投屏快捷键 (WMI 0x289)",
            false),
        new("wmi:0x02C0",
            "Fn + R — Частота экрана (если шлёт BIOS, WMI 0x2C0)",
            "Fn + R — Refresh rate toggle (if emitted by BIOS, WMI 0x2C0)",
            "Fn + R — 刷新率切换（若 BIOS 上报，WMI 0x2C0）",
            false),
        new("wmi:group:fn_win",
            "Fn + Win — Блокировка клавиши Win (WMI 0x28C/0x28D)",
            "Fn + Win — Win-key lock toggle (WMI 0x28C/0x28D)",
            "Fn + Win — Win 键锁定切换 (WMI 0x28C/0x28D)",
            false),
        new("wmi:group:touchpad",
            "Клавиша тачпада (на моделях с WMI 0x283/0x2A3)",
            "Touchpad toggle key (models with WMI 0x283/0x2A3)",
            "触控板开关按键（带 WMI 0x283/0x2A3 的机型）",
            false),
        new("vk:0xAD",
            "Fn + F3 / Mute — Без звука [требует HID-перехват]",
            "Fn + F3 / Volume Mute [requires HID hook]",
            "Fn + F3 / 静音 [需启用 HID 钩子]",
            true),
        new("vk:0xAE",
            "Fn + F4 / Громкость − [требует HID-перехват]",
            "Fn + F4 / Volume Down [requires HID hook]",
            "Fn + F4 / 音量 − [需启用 HID 钩子]",
            true),
        new("vk:0xAF",
            "Fn + F5 / Громкость + [требует HID-перехват]",
            "Fn + F5 / Volume Up [requires HID 钩子]",
            "Fn + F5 / 音量 + [需启用 HID 钩子]",
            true),
        new("vk:0xB3",
            "Play / Pause (мультимедиа) [требует HID-перехват]",
            "Media Play / Pause [requires HID hook]",
            "媒体播放 / 暂停 [需启用 HID 钩子]",
            true),
        new("vk:0xB1",
            "Предыдущий трек [требует HID-перехват]",
            "Media Previous Track [requires HID hook]",
            "上一曲 [需启用 HID 钩子]",
            true),
        new("vk:0xB0",
            "Следующий трек [требует HID-перехват]",
            "Media Next Track [requires HID hook]",
            "下一曲 [需启用 HID 钩子]",
            true)
    ];

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    private static readonly Lock Gate = new();
    private static readonly ConcurrentDictionary<string, long> LastFiredTick = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ActiveExecutions = new(StringComparer.OrdinalIgnoreCase);
    private static List<FnTriggerRule> _rules = [];
    private static Control? _uiDispatcher;
    private static Action<string>? _notify;
    private static IntPtr _hookHandle;
    private static LowLevelKeyboardProc? _hookProc;
    private static Action<uint>? _hidCaptureCallback;
    private static bool _rulesLoaded;

    private static string ConfigPath => AppPaths.GetDataFile("exp_fn_triggers.json");

    internal static void Initialize(Control uiDispatcher, Action<string> notify)
    {
        _uiDispatcher = uiDispatcher;
        _notify = notify;
        EnsureLoaded();
        SyncHookState();
    }

    internal static void Shutdown()
    {
        _hidCaptureCallback = null;
        UninstallKeyboardHook();
    }

    internal static IReadOnlyList<FnTriggerRule> GetRulesSnapshot()
    {
        EnsureLoaded();
        lock (Gate)
            return DeserializeRules(SerializeRules(_rules));
    }

    internal static int GetEnabledRuleCount()
    {
        EnsureLoaded();
        lock (Gate)
            return _rules.Count(r => r.Enabled && r.Actions.Count > 0);
    }

    internal static void SaveRules(IEnumerable<FnTriggerRule> rules)
    {
        var copy = DeserializeRules(SerializeRules(rules.ToList()));
        lock (Gate)
        {
            _rules = copy;
            _rulesLoaded = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
                File.WriteAllText(ConfigPath, SerializeRules(_rules));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to save experimental Fn triggers", ex);
            }
        }
        SyncHookState();
    }

    internal static string SerializeRules(IReadOnlyList<FnTriggerRule> rules)
        => JsonSerializer.Serialize(rules, new JsonSerializerOptions { WriteIndented = true });

    internal static List<FnTriggerRule> DeserializeRules(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<FnTriggerRule>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_rulesLoaded)
                return;
            _rulesLoaded = true;
            try
            {
                if (File.Exists(ConfigPath))
                    _rules = DeserializeRules(File.ReadAllText(ConfigPath));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to load experimental Fn triggers", ex);
                _rules = [];
            }
        }
    }

    /// <summary>
    /// Коды Fn+F10/F11/F12 (уже настраиваются во вкладке «Хоткеи»).
    /// </summary>
    internal static bool IsStandardHotkeyTabWmiCode(uint code)
        => code is 0x28A or 0x28B or 0x28E;

    /// <summary>
    /// Сервисные оповещения питания/датчиков BIOS (не клавиши).
    /// </summary>
    internal static bool IsNonKeyFirmwareAlertCode(uint code)
        => code is 0x293 or 0x294 or 0x296 or 0x2A5 or 0x2C2 or 0x2E0 or 0x2E1;

    internal static bool IsSupportedHookVirtualKey(uint vk)
        => vk is (>= 0xAD and <= 0xB7) // Volume Mute/Down/Up, Media Next/Prev/Stop/Play, Launch*
           or 0xFF;                     // Vendor Fn HID key code

    internal static bool MatchesWmiCode(string? triggerKey, uint code)
    {
        if (string.IsNullOrWhiteSpace(triggerKey))
            return false;

        string k = triggerKey.Trim();
        if (k.Equals("wmi:group:fn_p", StringComparison.OrdinalIgnoreCase))
            return code is 0x2A0 or 0x2A1 or 0x2A6 or 0x2A8;
        if (k.Equals("wmi:group:fn_space", StringComparison.OrdinalIgnoreCase))
            return code is 0x2B1 or 0x2B2 or 0x2B3 or 0x2B4;
        if (k.Equals("wmi:group:fn_win", StringComparison.OrdinalIgnoreCase))
            return code is 0x28C or 0x28D;
        if (k.Equals("wmi:group:touchpad", StringComparison.OrdinalIgnoreCase))
            return code is 0x283 or 0x2A3;

        return TryParseHexCode(k, "wmi:", out uint parsed) && parsed == code;
    }

    internal static bool MatchesVirtualKey(string? triggerKey, uint vk)
        => !string.IsNullOrWhiteSpace(triggerKey)
           && TryParseHexCode(triggerKey.Trim(), "vk:", out uint parsed)
           && parsed == vk;

    private static bool TryParseHexCode(string triggerKey, string prefix, out uint code)
    {
        code = 0;
        if (!triggerKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        string raw = triggerKey[prefix.Length..].Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            raw = raw[2..];
        return uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
    }

    internal static string DescribeTriggerKey(string? triggerKey)
    {
        if (string.IsNullOrWhiteSpace(triggerKey))
            return "?";

        foreach (var preset in KnownPresets)
        {
            if (preset.Key.Equals(triggerKey.Trim(), StringComparison.OrdinalIgnoreCase))
                return preset.Label;
        }

        if (TryParseHexCode(triggerKey.Trim(), "wmi:", out uint wmiCode))
            return L.T($"Клавиша BIOS (WMI 0x{wmiCode:X3})", $"BIOS key (WMI 0x{wmiCode:X3})", $"BIOS 按键 (WMI 0x{wmiCode:X3})");
        if (TryParseHexCode(triggerKey.Trim(), "vk:", out uint vk))
            return L.T($"Клавиша HID (VK 0x{vk:X2})", $"HID key (VK 0x{vk:X2})", $"HID 按键 (VK 0x{vk:X2})");

        return triggerKey.Trim();
    }

    internal static bool TryHandleWmiCode(uint code)
    {
        if (!HardwareSettings.ExperimentalFnTriggersEnabled || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnTriggers))
            return false;

        EnsureLoaded();
        List<FnTriggerRule> matching;
        lock (Gate)
        {
            matching = _rules
                .Where(r => r.Enabled && r.Actions.Count > 0 && MatchesWmiCode(r.TriggerKey, code))
                .ToList();
        }
        return DispatchMatchingRules(matching);
    }

    internal static bool TryHandleVirtualKey(uint vk, out bool suppressDefault)
    {
        suppressDefault = false;
        if (!HardwareSettings.ExperimentalFnTriggersEnabled
            || !HardwareSettings.ExperimentalFnMultimediaHookEnabled
            || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnMultimediaHook))
            return false;

        EnsureLoaded();
        List<FnTriggerRule> matching;
        lock (Gate)
        {
            matching = _rules
                .Where(r => r.Enabled && r.Actions.Count > 0 && MatchesVirtualKey(r.TriggerKey, vk))
                .ToList();
        }
        if (matching.Count == 0)
            return false;

        bool executed = DispatchMatchingRules(matching);
        if (executed && HardwareSettings.ExperimentalFnSuppressMultimediaDefault)
            suppressDefault = true;
        return executed;
    }

    private static bool DispatchMatchingRules(List<FnTriggerRule> matching)
    {
        if (matching.Count == 0)
            return false;

        long now = Environment.TickCount64;
        bool anyStarted = false;

        foreach (var rule in matching)
        {
            int cooldownMs = ResolveRuleCooldownMs(rule.Actions);
            long prev = LastFiredTick.GetOrAdd(rule.TriggerKey, -TriggerCooldownMs);
            if (now - prev < cooldownMs)
                continue;
            LastFiredTick[rule.TriggerKey] = now;

            var steps = rule.Actions
                .Where(a => !string.IsNullOrWhiteSpace(a.ActionId))
                .Select(a => new FnTriggerActionStep { ActionId = a.ActionId, ExePath = a.ExePath })
                .ToList();
            if (steps.Count == 0)
                continue;

            string keyCopy = rule.TriggerKey;
            anyStarted = true;
            ExecuteStepsAsync(keyCopy, steps);
        }

        return anyStarted;
    }

    internal static void ExecuteStepsForTest(string triggerKey, IReadOnlyList<FnTriggerActionStep> steps, Action<string, string?> executor)
    {
        lock (ActiveExecutions)
        {
            if (!ActiveExecutions.Add(triggerKey))
                return;
        }
        try
        {
            foreach (var step in steps)
            {
                if (!string.IsNullOrWhiteSpace(step.ActionId))
                    executor(step.ActionId, step.ExePath);
            }
        }
        finally
        {
            lock (ActiveExecutions)
                ActiveExecutions.Remove(triggerKey);
        }
    }

    private static void ExecuteStepsAsync(string triggerKey, List<FnTriggerActionStep> steps)
    {
        void RunAll()
        {
            ExecuteStepsForTest(triggerKey, steps, (actionId, exePath) =>
            {
                try
                {
                    CustomHotkeyManager.TriggerActionById(actionId, exePath);
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Experimental Fn trigger step '{actionId}' failed", ex);
                }
            });
        }

        var disp = _uiDispatcher;
        if (disp is not null && !disp.IsDisposed && disp.IsHandleCreated)
        {
            try
            {
                disp.BeginInvoke(RunAll);
                return;
            }
            catch { }
        }
        if (GpuController.UiInvoke is { } uiInvoke)
        {
            uiInvoke(RunAll);
            return;
        }
        _ = Task.Run(RunAll);
    }

    internal static bool IsHookActive => _hookHandle != IntPtr.Zero;

    internal static void SyncHookState()
    {
        bool needRuntimeHook = HardwareSettings.ExperimentalFnTriggersEnabled
            && HardwareSettings.ExperimentalFnMultimediaHookEnabled
            && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnMultimediaHook);
        bool needHook = needRuntimeHook || _hidCaptureCallback is not null;

        void ApplyOnUiThread()
        {
            if (needHook && _hookHandle == IntPtr.Zero)
                InstallKeyboardHook();
            else if (!needHook && _hookHandle != IntPtr.Zero)
                UninstallKeyboardHook();
        }

        var disp = _uiDispatcher;
        if (disp is not null && !disp.IsDisposed && disp.IsHandleCreated && disp.InvokeRequired)
        {
            try { disp.BeginInvoke(ApplyOnUiThread); } catch { }
            return;
        }
        ApplyOnUiThread();
    }

    private static void InstallKeyboardHook()
    {
        if (_hookHandle != IntPtr.Zero)
            return;
        _hookProc = HookCallback;
        // Для глобального WH_KEYBOARD_LL в .NET 8+/Windows 11 допускается hMod = IntPtr.Zero.
        _hookHandle = SetWindowsHookExW(WhKeyboardLl, _hookProc, IntPtr.Zero, 0);
        if (_hookHandle == IntPtr.Zero)
            AppLog.Error($"SetWindowsHookExW(WH_KEYBOARD_LL) failed: err={Marshal.GetLastWin32Error()}");
        else
            AppLog.Info("ExperimentalFnTriggers WH_KEYBOARD_LL installed.");
    }

    private static void UninstallKeyboardHook()
    {
        IntPtr h = Interlocked.Exchange(ref _hookHandle, IntPtr.Zero);
        if (h != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(h);
            AppLog.Info("ExperimentalFnTriggers WH_KEYBOARD_LL removed.");
        }
        _hookProc = null;
    }

    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WmKeyDown || wParam == (IntPtr)WmSysKeyDown))
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if (IsSupportedHookVirtualKey(info.vkCode))
            {
                if (_hidCaptureCallback is { } capture)
                {
                    capture(info.vkCode);
                    return (IntPtr)1;
                }

                if (TryHandleVirtualKey(info.vkCode, out bool suppress) && suppress)
                    return (IntPtr)1;
            }
        }
        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    internal static Form BuildEditorFormForTest()
        => CreateEditorForm(_ => { }, isTestMode: true);

    internal static void ShowEditorDialog(IWin32Window? owner, Action<string> notify)
    {
        using var form = CreateEditorForm(notify, isTestMode: false);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    private static Form CreateEditorForm(Action<string> notify, bool isTestMode)
    {
        var rules = GetRulesSnapshot().ToList();
        var pendingSteps = new List<FnTriggerActionStep>();
        bool capturing = false;

        var form = new Form
        {
            Text = L.T(
                "MagicTray — Экспериментальные Fn+ сочетания и мульти-действия",
                "MagicTray — Experimental Fn+ Triggers & Multi-Actions",
                "MagicTray — 实验性 Fn+ 触发器与多动作链"),
            AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 820, 640);
        form.MinimumSize = ThemePalette.ScaleSize(form, 660, 520);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblIntro = new Label
        {
            Text = L.T(
                "Назначьте на одно нажатие Fn+ кнопки (кроме Fn+F10–F12 из вкладки «Хоткеи») сразу одно или несколько действий.\n" +
                "Штатное действие BIOS/Windows продолжает работать параллельно — возможны дубли, поэтому функция находится в «Экспериментальном».",
                "Bind one or multiple chained actions to laptop Fn+ keys (excluding Fn+F10–F12 from Hotkeys).\n" +
                "Firmware/Windows built-in behavior still runs alongside your actions (double-triggers are possible).",
                "为笔记本 Fn+ 快捷键（不包含“快捷键”页中的 Fn+F10–F12）绑定单个或多个连续动作。\n" +
                "固件/系统原生行为仍会并行执行，因此可能出现双重触发。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 780), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        root.Controls.Add(lblIntro, 0, 0);

        var list = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            MultiSelect = false,
            Dock = DockStyle.Fill,
            MinimumSize = ThemePalette.ScaleSize(form, 0, 110),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        list.Columns.Add(L.T("Сочетание / Код", "Trigger / Code", "触发键 / 代码"), ThemePalette.Scale(form, 280));
        list.Columns.Add(L.T("Вкл", "On", "启用"), ThemePalette.Scale(form, 56));
        list.Columns.Add(L.T("Цепочка действий", "Action Chain", "动作链"), ThemePalette.Scale(form, 440));
        root.Controls.Add(list, 0, 1);

        var edGrid = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 4,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = ThemePalette.ScalePadding(form, 10),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8),
            Tag = "card"
        };
        edGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        edGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        edGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        edGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        edGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        edGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var triggerBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var cmbTrigger = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = ThemePalette.ScalePadding(form, 0, 2, 6, 2) };
        var triggerValues = new List<string>();
        foreach (var preset in KnownPresets)
        {
            triggerValues.Add(preset.Key);
            cmbTrigger.Items.Add(preset.Label);
        }
        foreach (var existing in rules)
        {
            if (!triggerValues.Contains(existing.TriggerKey, StringComparer.OrdinalIgnoreCase))
            {
                triggerValues.Add(existing.TriggerKey);
                cmbTrigger.Items.Add(DescribeTriggerKey(existing.TriggerKey));
            }
        }
        cmbTrigger.Width = ThemePalette.Scale(form, 370);
        if (cmbTrigger.Items.Count > 0)
            cmbTrigger.SelectedIndex = 0;

        var btnCapture = new Button
        {
            Text = L.T("🔍 Захватить кнопку Fn+", "🔍 Capture Fn+ key", "🔍 捕获 Fn+ 按键"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 1, 6, 2)
        };
        var cbRuleEnabled = new CheckBox
        {
            Text = L.T("Правило активно", "Rule enabled", "启用此规则"),
            Checked = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 4, 5, 0, 0)
        };
        var lblCaptureStatus = new Label
        {
            Text = "",
            Font = ThemePalette.SmallFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 740), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 4)
        };

        triggerBar.Controls.AddRange([cmbTrigger, btnCapture, cbRuleEnabled]);
        edGrid.Controls.Add(triggerBar, 0, 0);
        edGrid.SetColumnSpan(triggerBar, 2);
        edGrid.Controls.Add(lblCaptureStatus, 0, 1);
        edGrid.SetColumnSpan(lblCaptureStatus, 2);

        // Left: Current step chain
        var stepsBoxPanel = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill,
            MinimumSize = ThemePalette.ScaleSize(form, 0, 116),
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0)
        };
        stepsBoxPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stepsBoxPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        stepsBoxPanel.Controls.Add(new Label
        {
            Text = L.T("Цепочка действий на нажатие (по порядку):", "Chained actions on press (in order):", "按下后依次执行的动作链："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        }, 0, 0);
        var lstSteps = new ListBox
        {
            Dock = DockStyle.Fill,
            IntegralHeight = false
        };
        stepsBoxPanel.Controls.Add(lstSteps, 0, 1);
        edGrid.Controls.Add(stepsBoxPanel, 0, 2);

        // Right: Add step controls
        var addStepPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Tag = "card",
            Margin = new Padding(0)
        };
        addStepPanel.Controls.Add(new Label
        {
            Text = L.T("Добавить действие в цепочку:", "Add action to chain:", "向动作链添加操作："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        });
        var (txtActFilter, cmbActions, getSelectedActionId, _) = CustomHotkeyManager.CreateSearchableActionPicker(
            form,
            includeNone: false,
            initialActionId: null,
            preferredWidthLogicalPx: 310);
        txtActFilter.Width = ThemePalette.Scale(form, 310);
        txtActFilter.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4);
        cmbActions.Width = ThemePalette.Scale(form, 310);
        cmbActions.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4);

        var txtExe = new TextBox
        {
            Width = ThemePalette.Scale(form, 235),
            PlaceholderText = L.T("Путь к .exe или URL...", "Path to .exe or URL...", ".exe 路径或网址..."),
            Visible = false,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 4)
        };
        var btnBrowse = new Button
        {
            Text = "...",
            AutoSize = true,
            Visible = false,
            Padding = ThemePalette.ScalePadding(form, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var exeRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            Tag = "card",
            Margin = new Padding(0)
        };
        exeRow.Controls.AddRange([txtExe, btnBrowse]);

        cmbActions.SelectedIndexChanged += (_, _) =>
        {
            string? id = getSelectedActionId();
            bool isExe = id == "run_exe";
            bool isUrl = id == "open_url";
            exeRow.Visible = isExe || isUrl;
            txtExe.Visible = isExe || isUrl;
            btnBrowse.Visible = isExe;
        };
        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Filter = L.T("Программы (*.exe)|*.exe|Все файлы (*.*)|*.*", "Programs (*.exe)|*.exe|All files (*.*)|*.*", "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*")
            };
            if (ofd.ShowDialog(form) == DialogResult.OK)
                txtExe.Text = ofd.FileName;
        };

        var stepBtns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = new Padding(0)
        };
        var btnAddStep = new Button { Text = L.T("＋ Добавить", "＋ Add step", "＋ 添加"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 5, 3, 5, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 3, 2) };
        var btnUp = new Button { Text = "▲", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 5, 3, 5, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 3, 2) };
        var btnDown = new Button { Text = "▼", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 5, 3, 5, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 3, 2) };
        var btnDelStep = new Button { Text = L.T("✕ Убрать", "✕ Remove", "✕ 移除"), Tag = "danger", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 5, 3, 5, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2) };
        stepBtns.Controls.AddRange([btnAddStep, btnUp, btnDown, btnDelStep]);

        addStepPanel.Controls.AddRange([txtActFilter, cmbActions, exeRow, stepBtns]);
        edGrid.Controls.Add(addStepPanel, 1, 2);

        var ruleActionBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
        };
        var btnSaveRule = new Button { Text = L.T("Сохранить правило", "Save rule", "保存规则"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnDeleteRule = new Button { Text = L.T("Удалить правило", "Delete rule", "删除规则"), Tag = "danger", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnNewRule = new Button { Text = L.T("Очистить поля", "Clear editor", "清空编辑区"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = new Padding(0, 0, 0, 2) };
        ruleActionBar.Controls.AddRange([btnSaveRule, btnDeleteRule, btnNewRule]);
        edGrid.Controls.Add(ruleActionBar, 0, 3);
        edGrid.SetColumnSpan(ruleActionBar, 2);

        root.Controls.Add(edGrid, 0, 2);

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4), DialogResult = DialogResult.OK };
        footer.Controls.Add(btnClose);
        root.Controls.Add(footer, 0, 3);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        string FormatStep(FnTriggerActionStep step)
        {
            string name = CustomHotkeyManager.Actions.FirstOrDefault(a => a.Id == step.ActionId).Label;
            if (string.IsNullOrEmpty(name))
                name = step.ActionId;
            return string.IsNullOrWhiteSpace(step.ExePath) ? name : $"{name}: {step.ExePath}";
        }

        void RefreshStepsUi(int selectIndex = -1)
        {
            lstSteps.Items.Clear();
            for (int i = 0; i < pendingSteps.Count; i++)
                lstSteps.Items.Add($"{i + 1}. {FormatStep(pendingSteps[i])}");
            if (selectIndex >= 0 && selectIndex < lstSteps.Items.Count)
                lstSteps.SelectedIndex = selectIndex;
        }

        void RefreshRulesList(string? selectKey = null)
        {
            list.Items.Clear();
            foreach (var r in rules)
            {
                string summary = r.Actions.Count == 0
                    ? L.T("(нет действий)", "(no actions)", "（无动作）")
                    : string.Join(" → ", r.Actions.Select(FormatStep));
                var item = new ListViewItem(DescribeTriggerKey(r.TriggerKey)) { Tag = r };
                item.SubItems.Add(r.Enabled ? L.T("Да", "Yes", "是") : L.T("Нет", "No", "否"));
                item.SubItems.Add(summary);
                list.Items.Add(item);
                if (selectKey is not null && r.TriggerKey.Equals(selectKey, StringComparison.OrdinalIgnoreCase))
                    item.Selected = true;
            }
        }

        void SelectOrAddTriggerKey(string key)
        {
            int idx = triggerValues.FindIndex(v => v.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                triggerValues.Add(key);
                cmbTrigger.Items.Add(DescribeTriggerKey(key));
                idx = triggerValues.Count - 1;
            }
            cmbTrigger.SelectedIndex = idx;
        }

        void LoadSelectedTriggerIntoEditor()
        {
            if (cmbTrigger.SelectedIndex < 0 || cmbTrigger.SelectedIndex >= triggerValues.Count)
                return;
            string key = triggerValues[cmbTrigger.SelectedIndex];
            var match = rules.FirstOrDefault(r => r.TriggerKey.Equals(key, StringComparison.OrdinalIgnoreCase));
            pendingSteps.Clear();
            if (match is not null)
            {
                cbRuleEnabled.Checked = match.Enabled;
                foreach (var a in match.Actions)
                    pendingSteps.Add(new FnTriggerActionStep { ActionId = a.ActionId, ExePath = a.ExePath });
            }
            else
            {
                cbRuleEnabled.Checked = true;
            }
            RefreshStepsUi();
        }

        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not FnTriggerRule rule)
                return;
            SelectOrAddTriggerKey(rule.TriggerKey);
            LoadSelectedTriggerIntoEditor();
        };

        cmbTrigger.SelectedIndexChanged += (_, _) => LoadSelectedTriggerIntoEditor();

        btnAddStep.Click += (_, _) =>
        {
            string? actId = getSelectedActionId();
            if (string.IsNullOrWhiteSpace(actId))
                return;
            string? exe = (actId == "run_exe" || actId == "open_url") ? txtExe.Text.Trim() : null;
            if ((actId == "run_exe" || actId == "open_url") && string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show(form,
                    L.T("Укажите путь к программе или адрес URL.", "Enter an executable path or URL.", "请输入程序路径或网址。"),
                    "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            pendingSteps.Add(new FnTriggerActionStep { ActionId = actId, ExePath = exe });
            RefreshStepsUi(pendingSteps.Count - 1);
        };

        btnUp.Click += (_, _) =>
        {
            int i = lstSteps.SelectedIndex;
            if (i <= 0 || i >= pendingSteps.Count)
                return;
            (pendingSteps[i - 1], pendingSteps[i]) = (pendingSteps[i], pendingSteps[i - 1]);
            RefreshStepsUi(i - 1);
        };

        btnDown.Click += (_, _) =>
        {
            int i = lstSteps.SelectedIndex;
            if (i < 0 || i >= pendingSteps.Count - 1)
                return;
            (pendingSteps[i], pendingSteps[i + 1]) = (pendingSteps[i + 1], pendingSteps[i]);
            RefreshStepsUi(i + 1);
        };

        btnDelStep.Click += (_, _) =>
        {
            int i = lstSteps.SelectedIndex;
            if (i < 0 || i >= pendingSteps.Count)
                return;
            pendingSteps.RemoveAt(i);
            RefreshStepsUi(Math.Min(i, pendingSteps.Count - 1));
        };

        btnSaveRule.Click += (_, _) =>
        {
            if (cmbTrigger.SelectedIndex < 0 || cmbTrigger.SelectedIndex >= triggerValues.Count)
                return;
            if (pendingSteps.Count == 0)
            {
                MessageBox.Show(form,
                    L.T("Добавьте хотя бы одно действие в цепочку.", "Add at least one action to the chain.", "请至少添加一个动作。"),
                    "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string key = triggerValues[cmbTrigger.SelectedIndex];
            rules.RemoveAll(r => r.TriggerKey.Equals(key, StringComparison.OrdinalIgnoreCase));
            rules.Add(new FnTriggerRule
            {
                TriggerKey = key,
                DisplayName = DescribeTriggerKey(key),
                Enabled = cbRuleEnabled.Checked,
                Actions = pendingSteps.Select(s => new FnTriggerActionStep { ActionId = s.ActionId, ExePath = s.ExePath }).ToList()
            });
            SaveRules(rules);
            RefreshRulesList(key);
            notify(L.T($"Сохранено правило Fn+: {DescribeTriggerKey(key)} ({pendingSteps.Count} действ.).", $"Saved Fn+ rule: {DescribeTriggerKey(key)} ({pendingSteps.Count} step(s)).", $"已保存 Fn+ 规则（{pendingSteps.Count} 个动作）。"));
        };

        btnDeleteRule.Click += (_, _) =>
        {
            if (cmbTrigger.SelectedIndex < 0 || cmbTrigger.SelectedIndex >= triggerValues.Count)
                return;
            string key = triggerValues[cmbTrigger.SelectedIndex];
            int removed = rules.RemoveAll(r => r.TriggerKey.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveRules(rules);
                pendingSteps.Clear();
                RefreshStepsUi();
                RefreshRulesList();
            }
        };

        btnNewRule.Click += (_, _) =>
        {
            pendingSteps.Clear();
            cbRuleEnabled.Checked = true;
            RefreshStepsUi();
        };

        void StopCapture(string? statusText = null)
        {
            if (!capturing)
                return;
            capturing = false;
            PowerModeEventService.RawWmiCodeObserved -= OnCapturedWmi;
            _hidCaptureCallback = null;
            SyncHookState();
            if (!form.IsDisposed)
            {
                btnCapture.Text = L.T("🔍 Захватить кнопку Fn+", "🔍 Capture Fn+ key", "🔍 捕获 Fn+ 按键");
                btnCapture.Tag = null;
                ThemePalette.Apply(btnCapture);
                if (statusText is not null)
                    lblCaptureStatus.Text = statusText;
            }
        }

        void OnCapturedWmi(uint wmiCode)
        {
            if (!capturing || IsNonKeyFirmwareAlertCode(wmiCode) || form.IsDisposed || !form.IsHandleCreated)
                return;
            try
            {
                form.BeginInvoke(() =>
                {
                    if (!capturing || form.IsDisposed)
                        return;
                    if (IsStandardHotkeyTabWmiCode(wmiCode))
                    {
                        StopCapture(L.T(
                            $"Пойман код 0x{wmiCode:X3} (Fn+F10/F11/F12) — эта клавиша настраивается в основной вкладке «Хоткеи».",
                            $"Captured WMI 0x{wmiCode:X3} (Fn+F10/F11/F12) — configure this key in the main Hotkeys tab.",
                            $"捕获到 0x{wmiCode:X3} (Fn+F10/F11/F12) — 请在主窗口“快捷键”选项卡中设置。"));
                        return;
                    }
                    string key = $"wmi:0x{wmiCode:X4}";
                    SelectOrAddTriggerKey(key);
                    LoadSelectedTriggerIntoEditor();
                    StopCapture(L.T(
                        $"Захвачен код прошивки BIOS: WMI 0x{wmiCode:X3}. Добавьте действия ниже и нажмите «Сохранить правило».",
                        $"Captured BIOS firmware event: WMI 0x{wmiCode:X3}. Add actions below and click Save rule.",
                        $"已捕获 BIOS 固件事件：WMI 0x{wmiCode:X3}。请在下方添加动作后保存。"));
                });
            }
            catch { }
        }

        void OnCapturedHid(uint vkCode)
        {
            if (!capturing || form.IsDisposed || !form.IsHandleCreated)
                return;
            try
            {
                form.BeginInvoke(() =>
                {
                    if (!capturing || form.IsDisposed)
                        return;
                    string key = $"vk:0x{vkCode:X2}";
                    SelectOrAddTriggerKey(key);
                    LoadSelectedTriggerIntoEditor();
                    StopCapture(L.T(
                        $"Захвачена клавиша HID: VK 0x{vkCode:X2}. Для её срабатывания вне теста включите галочку «HID-перехват WH_KEYBOARD_LL».",
                        $"Captured HID key: VK 0x{vkCode:X2}. Enable the WH_KEYBOARD_LL checkbox in Experimental for live execution.",
                        $"已捕获 HID 按键：VK 0x{vkCode:X2}。请在“实验性功能”中勾选 HID 钩子以在后台生效。"));
                });
            }
            catch { }
        }

        btnCapture.Click += (_, _) =>
        {
            if (isTestMode)
                return;
            if (capturing)
            {
                StopCapture(L.T(
                    "Захват остановлен. Примечание: Fn+F1/F2 (яркость) контроллер часто отправляет напрямую в видеодрайвер в обход WMI и Windows.",
                    "Capture stopped. Note: Fn+F1/F2 brightness keys often go directly from EC to display driver bypassing WMI and Windows.",
                    "已停止捕获。提示：Fn+F1/F2 亮度键通常由固件直接发送给显卡驱动，不会上报 WMI 或系统。"));
                return;
            }
            capturing = true;
            btnCapture.Text = L.T("⏹ Остановить захват", "⏹ Stop capture", "⏹ 停止捕获");
            btnCapture.Tag = "warning";
            ThemePalette.Apply(btnCapture);
            lblCaptureStatus.Text = L.T(
                "Ожидание нажатия… Нажмите нужную Fn+ кнопку на ноутбуке (кроме яркости F1/F2, которую перехватывает драйвер).",
                "Listening… Press any laptop Fn+ key (note: F1/F2 display brightness may bypass Windows/WMI directly).",
                "正在监听… 请按下笔记本 Fn+ 快捷键（注意 F1/F2 屏幕亮度可能不经过系统与 WMI）。");
            PowerModeEventService.RawWmiCodeObserved += OnCapturedWmi;
            _hidCaptureCallback = OnCapturedHid;
            SyncHookState();
        };

        form.FormClosed += (_, _) => StopCapture();

        RefreshRulesList();
        LoadSelectedTriggerIntoEditor();
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }
}
