using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

internal readonly record struct GpuProcessInfo(int Pid, string Name);

internal static class GpuController
{
    private const string AppSettingsPath = @"Software\MagicTray";
    private const string KeyboardSettingsPath = @"Control Panel\Keyboard";

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct WdtInputBuffer
    {
        [FieldOffset(0)]  public byte Type;
        [FieldOffset(8)]  public uint DataLength;
        [FieldOffset(16)] public IntPtr DataPtr;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        ref WdtInputBuffer lpInBuffer, uint nInBufferSize,
        out uint lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, uint nInBufferSize,
        byte[] lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    // --- Настройки ---

    private static bool ReadAppBoolFlag(string valueName, bool defaultValue)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
            return Convert.ToInt32(key?.GetValue(valueName, defaultValue ? 1 : 0)) != 0;
        }
        catch { return defaultValue; }
    }

    private static void WriteAppBoolFlag(string valueName, bool value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
            key?.SetValue(valueName, value ? 1 : 0, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static int ReadAppIntFlag(string valueName, int defaultValue)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
            return Convert.ToInt32(key?.GetValue(valueName, defaultValue));
        }
        catch { return defaultValue; }
    }

    private static void WriteAppIntFlag(string valueName, int value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
            key?.SetValue(valueName, value, RegistryValueKind.DWord);
        }
        catch { }
    }

    public static bool AutoPowerModeEnabled
    {
        get => ReadAppBoolFlag("AutoGpuPowerMode", false);
        set => WriteAppBoolFlag("AutoGpuPowerMode", value);
    }

    public static bool AutoPowerDisableDgpu
    {
        get => ReadAppBoolFlag("AutoPowerDisableDgpu", true);
        set => WriteAppBoolFlag("AutoPowerDisableDgpu", value);
    }

    public static bool AutoPowerLowerRefreshRate
    {
        get => ReadAppBoolFlag("AutoPowerLowerRefreshRate", true);
        set => WriteAppBoolFlag("AutoPowerLowerRefreshRate", value);
    }

    public static bool AutoPowerLimitTurboBoost
    {
        get => ReadAppBoolFlag("AutoPowerLimitTurboBoost", true);
        set => WriteAppBoolFlag("AutoPowerLimitTurboBoost", value);
    }

    public static bool AutoPowerLimitIgpu
    {
        get => ReadAppBoolFlag("AutoPowerLimitIgpu", true);
        set => WriteAppBoolFlag("AutoPowerLimitIgpu", value);
    }

    public static bool AutoPowerPreferDrr
    {
        get => ReadAppBoolFlag("AutoPowerPreferDrr", false);
        set => WriteAppBoolFlag("AutoPowerPreferDrr", value);
    }

    public static bool AutoPowerEnableAdaptiveBrightness
    {
        get => ReadAppBoolFlag("AutoPowerEnableAdaptiveBrightness", false);
        set => WriteAppBoolFlag("AutoPowerEnableAdaptiveBrightness", value);
    }

    public static bool AutoPowerDimBrightness
    {
        get => ReadAppBoolFlag("AutoPowerDimBrightness", false);
        set => WriteAppBoolFlag("AutoPowerDimBrightness", value);
    }

    public static int AutoPowerBrightnessDropPercent
    {
        get => Math.Clamp(ReadAppIntFlag("AutoPowerBrightnessDropPercent", 20), 10, 50);
        set => WriteAppIntFlag("AutoPowerBrightnessDropPercent", Math.Clamp(value, 10, 50));
    }

    internal static bool EffectiveAutoTurboEnabled => AutoPowerModeEnabled && AutoPowerLimitTurboBoost;

    internal static string BuildAutoPowerTooltip(
        bool hasDgpu,
        bool hasMultiHz,
        bool disableDgpu,
        bool lowerHz,
        bool limitTurbo,
        bool limitIgpu,
        bool supportsDrr = false,
        bool preferDrr = false,
        bool hasAls = false,
        bool enableAls = false,
        bool dimBrightness = false,
        int brightnessDropPercent = 20)
    {
        var actions = new List<string>();
        if (hasDgpu && disableDgpu)
            actions.Add(L.T("• Отключает dGPU (через 10 сек, если нет игр)", "• Disables NVIDIA dGPU (after 10s when idle)", "• 空闲 10 秒后关闭 NVIDIA 独显"));
        if (hasMultiHz && lowerHz)
        {
            if (supportsDrr && preferDrr)
                actions.Add(L.T("• Включает динамическую герцовку Windows (DRR)", "• Enables Windows Dynamic Refresh Rate (DRR)", "• 开启 Windows 动态刷新率 (DRR)"));
            else
                actions.Add(L.T("• Снижает частоту экрана до минимума (60 Гц)", "• Lowers display refresh rate to minimum (60 Hz)", "• 将屏幕刷新率降至最低 (60 Hz)"));
        }
        if (limitTurbo)
            actions.Add(L.T("• Ограничивает CPU Turbo Boost от батареи (Windows)", "• Limits CPU Turbo Boost on battery (Windows)", "• 使用电池时限制 CPU 睿频 (Windows)"));
        if (limitIgpu)
            actions.Add(L.T("• Переводит встроенную графику iGPU в «Экономию»", "• Switches integrated iGPU to Max Battery", "• 将核显切换为省电模式"));
        if (hasAls && enableAls)
            actions.Add(L.T("• Включает автояркость экрана по датчику света (ALS)", "• Enables Adaptive Brightness via ambient light sensor (ALS)", "• 开启环境光自适应亮度 (ALS)"));
        if (dimBrightness)
        {
            int drop = Math.Clamp(brightnessDropPercent, 10, 50);
            actions.Add(L.T(
                $"• Снижает яркость экрана на {drop}% (не ниже минимума)",
                $"• Lowers display brightness by {drop}% (clamped above minimum)",
                $"• 将屏幕亮度降低 {drop}%（不低于安全下限）"));
        }

        if (actions.Count == 0)
        {
            return L.T(
                "Ни одно действие от батареи не выбрано. Нажмите ⚙ (или «Сервис → Автоэкономия…»), чтобы отметить нужные пункты.",
                "No battery actions selected. Click ⚙ (or Tools → Auto battery saver…) to choose actions.",
                "未选择任何电池省电动作。请点击 ⚙ 进行配置。");
        }

        string header = L.T("Через 10 сек на батарее:", "On battery (after 10s):", "拔掉电源 10 秒后：");
        string footer = L.T(
            "Запоминает состояние до отключения зарядки и возвращает его от сети (не включает dGPU, если вы выключили её вручную).",
            "Remembers your state before unplugging and restores it on AC (leaves dGPU off if manually disabled).",
            "记住拔电前状态并在插电时恢复（若此前手动关闭独显，插电后仍保持关闭）。");
        return $"{header}\n{string.Join('\n', actions)}\n\n{footer}";
    }

    public static bool PrintScreenOpensSnippingTool
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyboardSettingsPath);
                return Convert.ToInt32(key?.GetValue("PrintScreenKeyForSnippingEnabled", 1)) == 1;
            }
            catch { return true; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(KeyboardSettingsPath);
                key?.SetValue("PrintScreenKeyForSnippingEnabled", value ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    // Пользовательский хоткей (modifiers + virtual key)
    public static uint ScreenshotHotkeyModifiers
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
                return Convert.ToUInt32(key?.GetValue("ScreenshotHkMod", 0));
            }
            catch { return 0; }
        }
        private set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
                key?.SetValue("ScreenshotHkMod", unchecked((int)value), RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    public static uint ScreenshotHotkeyKey
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
                return Convert.ToUInt32(key?.GetValue("ScreenshotHkKey", 0));
            }
            catch { return 0; }
        }
        private set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
                key?.SetValue("ScreenshotHkKey", unchecked((int)value), RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    public static void SetCustomScreenshotHotkey(uint modifiers, uint vk)
    {
        ScreenshotHotkeyModifiers = modifiers;
        ScreenshotHotkeyKey = vk;
        UpdateScreenshotHotkey();
    }

    public static string GetCustomHotkeyLabel()
    {
        uint vk = ScreenshotHotkeyKey;
        if (vk == 0) return L.T("Выкл", "Off", "关闭");

        uint mod = ScreenshotHotkeyModifiers;
        var parts = new List<string>();
        if ((mod & 0x0002) != 0) parts.Add("Ctrl");
        if ((mod & 0x0001) != 0) parts.Add("Alt");
        if ((mod & 0x0004) != 0) parts.Add("Shift");
        parts.Add(CustomHotkeyManager.FormatKeyName((Keys)vk));
        return string.Join(" + ", parts);
    }

    public static bool ShowHotkeyPickerDialog()
    {
        using var captureSuspension = CustomHotkeyManager.SuspendAllHotkeysForCapture();
        using var form = new Form
        {
            Text = L.T("Хоткей скриншота", "Screenshot hotkey", "截图快捷键"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            KeyPreview = true
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        uint pickedMod = ScreenshotHotkeyModifiers;
        uint pickedKey = ScreenshotHotkeyKey;

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };

        var lblHint = new Label
        {
            Text = L.T("Нажмите нужное сочетание клавиш:", "Press the desired key combination:", "请按下所需的组合键："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var box = new TextBox
        {
            Width = ThemePalette.Scale(form, 320),
            ReadOnly = true,
            TextAlign = HorizontalAlignment.Center,
            Font = ThemePalette.TitleFont,
            Text = GetCustomHotkeyLabel(),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblStatus = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 320), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var btns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0)
        };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0), DialogResult = DialogResult.OK };
        var btnClear = new Button { Text = L.T("Отключить", "Disable", "禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnClear, btnCancel]);

        void UpdateStatus()
        {
            if (pickedKey == 0)
            {
                lblStatus.Text = L.T("Хоткей будет отключён.", "Hotkey will be disabled.", "快捷键将被禁用。");
                lblStatus.Tag = "muted";
                btnSave.Enabled = true;
            }
            else
            {
                var check = CustomHotkeyManager.ValidateCandidateHotkey(
                    pickedMod,
                    pickedKey,
                    "screenshot",
                    CustomHotkeyManager.TryProbeGlobalHotkeyFree);
                lblStatus.Text = CustomHotkeyManager.FormatValidationMessage(check);
                lblStatus.Tag = check.HasConflict ? "danger" : "success";
                btnSave.Enabled = check.Kind is CustomHotkeyManager.HotkeyConflictKind.None
                    or CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp;
            }
            ThemePalette.Apply(lblStatus);
            if (form.IsHandleCreated)
                ThemePalette.EnsureFormFitsContent(form);
        }

        btnClear.Click += (_, _) =>
        {
            pickedMod = 0;
            pickedKey = 0;
            box.Text = L.T("Выкл", "Off", "关闭");
            UpdateStatus();
        };

        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                form.DialogResult = DialogResult.Cancel;
                form.Close();
                return;
            }
            if (e.KeyCode == Keys.Return && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (btnSave.Enabled)
                {
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                }
                return;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;

            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;

            uint mod = 0;
            if (e.Control) mod |= 0x0002;
            if (e.Alt) mod |= 0x0001;
            if (e.Shift) mod |= 0x0004;

            if (mod == 0
                && !TextLayoutSwitchService.IsStandaloneKeyAllowed(e.KeyCode)
                && e.KeyCode != Keys.Snapshot)
            {
                box.Text = L.T("Нужен Ctrl, Alt, Shift (или PrintScreen / F1–F24)", "Requires Ctrl, Alt, Shift (or PrintScreen / F1–F24)", "需要 Ctrl、Alt、Shift（或 PrintScreen / F1–F24）");
                return;
            }

            pickedMod = mod;
            pickedKey = (uint)e.KeyCode;

            var parts = new List<string>();
            if (e.Control) parts.Add("Ctrl");
            if (e.Alt) parts.Add("Alt");
            if (e.Shift) parts.Add("Shift");
            parts.Add(CustomHotkeyManager.FormatKeyName(e.KeyCode));
            box.Text = string.Join(" + ", parts);
            UpdateStatus();
        };

        root.Controls.Add(lblHint);
        root.Controls.Add(box);
        root.Controls.Add(lblStatus);
        root.Controls.Add(btns);
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        UpdateStatus();
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);

        if (form.ShowDialog() == DialogResult.OK)
        {
            SetCustomScreenshotHotkey(pickedMod, pickedKey);
            return true;
        }
        return false;
    }

    // --- Глобальная горячая клавиша скриншота ---

    private static HotkeyWindow? _hotkeyWindow;

    public static void InitScreenshotHotkey()
    {
        _hotkeyWindow ??= new HotkeyWindow();
        UpdateScreenshotHotkey();
    }

    public static void DisposeScreenshotHotkey()
    {
        _hotkeyWindow?.Dispose();
        _hotkeyWindow = null;
    }

    public static void SuspendScreenshotHotkey()
        => _hotkeyWindow?.Suspend();

    public static void UpdateScreenshotHotkey()
    {
        _hotkeyWindow?.RegisterCustom(ScreenshotHotkeyModifiers, ScreenshotHotkeyKey);
    }

    public static void TakeScreenshot()
    {
        try
        {
            if (PrintScreenOpensSnippingTool)
            {
                Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
            }
            else
            {
                if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA && UiInvoke is { } uiInvoke)
                {
                    uiInvoke(TakeScreenshot);
                    return;
                }
                var bounds = SystemInformation.VirtualScreen;
                using var bmp = new Bitmap(bounds.Width, bounds.Height);
                using var g = Graphics.FromImage(bmp);
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                Clipboard.SetImage(bmp);
            }
        }
        catch { }
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WmHotkey = 0x0312;
        private const int HotkeyId = 0x484F;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        public void Suspend()
        {
            if (Handle == IntPtr.Zero) return;
            UnregisterHotKey(Handle, HotkeyId);
        }

        public void RegisterCustom(uint modifiers, uint vk)
        {
            if (Handle == IntPtr.Zero) return;
            UnregisterHotKey(Handle, HotkeyId);

            if (vk != 0 && !CustomHotkeyManager.TryGetReservedShortcutReason(modifiers, vk, out _))
                RegisterHotKey(Handle, HotkeyId, modifiers | 0x4000, vk);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
                TakeScreenshot();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                UnregisterHotKey(Handle, HotkeyId);
                DestroyHandle();
            }
        }
    }

    // --- Проверка наличия, состояния и активных процессов NVIDIA RTX ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    public static bool IsNvidiaDrivingAnyActiveDisplay()
    {
        try
        {
            var dev = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref dev, 0); i++)
            {
                if ((dev.StateFlags & 0x00000001) != 0 &&
                    dev.DeviceString != null &&
                    dev.DeviceString.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                dev.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
            }
        }
        catch { }
        return false;
    }

    internal enum DgpuPowerState
    {
        NotPresent,
        Disabled,
        Sleeping,
        Active,
        Unknown
    }

    private static bool? _cachedHasDiscreteGpu;
    private static DgpuPowerState _cachedDgpuState = DgpuPowerState.Unknown;
    private static long _cachedDgpuStateTick = -10_000;
    private const int DgpuStateCacheMilliseconds = 1500;

    public static bool HasDiscreteGpu()
    {
        if (_cachedHasDiscreteGpu.HasValue)
            return _cachedHasDiscreteGpu.Value;

        try
        {
            using var drvKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
            if (drvKey != null)
            {
                _cachedHasDiscreteGpu = true;
                return true;
            }

            using var pciKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            if (pciKey != null)
            {
                foreach (var name in pciKey.GetSubKeyNames())
                {
                    if (name.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    {
                        _cachedHasDiscreteGpu = true;
                        return true;
                    }
                }
            }
            _cachedHasDiscreteGpu = false;
            return false;
        }
        catch { return false; }
    }

    public static void InvalidateDgpuStateCache()
    {
        Volatile.Write(ref _cachedDgpuStateTick, -10_000);
    }

    internal static void PrimeDgpuStateCache(bool enabled)
    {
        _cachedDgpuState = enabled ? DgpuPowerState.Active : DgpuPowerState.Disabled;
        Volatile.Write(ref _cachedDgpuStateTick, Environment.TickCount64);
        if (!enabled)
            GpuOverclockController.ClearCachedOffsets();
    }

    public static bool IsDgpuEnabled(bool bypassCache = false)
    {
        var state = GetDgpuPowerState(bypassCache);
        return state is DgpuPowerState.Active or DgpuPowerState.Sleeping or DgpuPowerState.Unknown;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SpDevInfoDataPower
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [System.Runtime.InteropServices.DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsPower(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [System.Runtime.InteropServices.DllImport("setupapi.dll", EntryPoint = "SetupDiEnumDeviceInfo", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfoPower(IntPtr deviceInfoSet, uint memberIndex, ref SpDevInfoDataPower deviceInfoData);

    [System.Runtime.InteropServices.DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyPower(
        IntPtr deviceInfoSet, ref SpDevInfoDataPower deviceInfoData, uint property,
        out uint propertyRegDataType, byte[] propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    [System.Runtime.InteropServices.DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyPower(
        IntPtr deviceInfoSet, ref SpDevInfoDataPower deviceInfoData, ref DevPropKey propertyKey,
        out uint propertyType, byte[] propertyBuffer, uint propertyBufferSize, out uint requiredSize, uint flags);

    [System.Runtime.InteropServices.DllImport("setupapi.dll", EntryPoint = "SetupDiDestroyDeviceInfoList", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoListPower(IntPtr deviceInfoSet);

    [System.Runtime.InteropServices.DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint ulFlags);

    private static bool TryReadHardwareId(IntPtr hDevInfo, ref SpDevInfoDataPower devData, out string hardwareId)
    {
        const uint SpdrpHardwareId = 0x00000001;
        const int ErrorInsufficientBuffer = 122;

        hardwareId = string.Empty;
        byte[] buf = new byte[1024];
        if (!SetupDiGetDeviceRegistryPropertyPower(hDevInfo, ref devData, SpdrpHardwareId,
                out _, buf, (uint)buf.Length, out uint req))
        {
            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || req == 0 || req > 65536)
                return false;

            buf = new byte[req];
            if (!SetupDiGetDeviceRegistryPropertyPower(hDevInfo, ref devData, SpdrpHardwareId,
                    out _, buf, (uint)buf.Length, out req))
                return false;
        }

        int len = Math.Min((int)req, buf.Length);
        hardwareId = System.Text.Encoding.Unicode.GetString(buf, 0, len);
        return true;
    }

    internal static DgpuPowerState ParseCmPowerData(byte[] pwrBuf, uint pwrReq)
    {
        // CM_POWER_DATA: size = 56 bytes; offset 0 = PD_Size, offset 4 = PD_MostRecentPowerState
        // DEVICE_POWER_STATE: 0=Unspecified, 1=D0 (Active), 2=D1, 3=D2, 4=D3 (Sleep/D3cold)
        if (pwrReq < 56 || pwrBuf.Length < 56)
            return DgpuPowerState.Unknown;

        uint pdSize = BitConverter.ToUInt32(pwrBuf, 0);
        if (pdSize < 8)
            return DgpuPowerState.Unknown;

        int powerState = BitConverter.ToInt32(pwrBuf, 4);
        return powerState switch
        {
            1 => DgpuPowerState.Active,
            2 or 3 or 4 => DgpuPowerState.Sleeping,
            _ => DgpuPowerState.Unknown
        };
    }

    /// <summary>
    /// Пассивно определяет состояние dGPU через ядро PnP (SetupAPI + CfgMgr32) без WMI,
    /// NVAPI и nvidia-smi — не будит RTX из D3cold. При неопределённости работает fail-safe.
    /// </summary>
    internal static DgpuPowerState GetDgpuPowerState(bool bypassCache = false)
    {
        if (!HasDiscreteGpu())
            return DgpuPowerState.NotPresent;

        long now = Environment.TickCount64;
        if (!bypassCache && now - Volatile.Read(ref _cachedDgpuStateTick) < DgpuStateCacheMilliseconds)
            return _cachedDgpuState;

        var result = QueryDgpuPowerStatePassive();
        _cachedDgpuState = result;
        Volatile.Write(ref _cachedDgpuStateTick, now);
        return result;
    }

    private static DgpuPowerState QueryDgpuPowerStatePassive()
    {
        const uint DigcfPresent = 0x00000002;
        const uint SpdrpDevicePowerData = 0x0000001E;
        const uint CrSuccess = 0x00000000;
        const uint DnStarted = 0x00000008;
        const uint DnHasProblem = 0x00000400;

        Guid displayGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
        var powerDataKey = new DevPropKey
        {
            fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
            pid = 32 // DEVPKEY_Device_PowerData
        };

        IntPtr hDevInfo = SetupDiGetClassDevsPower(ref displayGuid, null, IntPtr.Zero, DigcfPresent);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            return DgpuPowerState.Unknown;

        try
        {
            var devData = new SpDevInfoDataPower
            {
                cbSize = (uint)Marshal.SizeOf<SpDevInfoDataPower>()
            };
            byte[] pwrBuf = new byte[128];

            for (uint i = 0; SetupDiEnumDeviceInfoPower(hDevInfo, i, ref devData); i++)
            {
                if (!TryReadHardwareId(hDevInfo, ref devData, out string hwId))
                    continue;

                if (hwId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (CM_Get_DevNode_Status(out uint status, out _, devData.DevInst, 0) == CrSuccess)
                {
                    if ((status & DnHasProblem) != 0 || (status & DnStarted) == 0)
                        continue;
                }

                if (SetupDiGetDevicePropertyPower(hDevInfo, ref devData, ref powerDataKey,
                        out _, pwrBuf, (uint)pwrBuf.Length, out uint pwrReq, 0))
                {
                    return ParseCmPowerData(pwrBuf, pwrReq);
                }

                if (SetupDiGetDeviceRegistryPropertyPower(hDevInfo, ref devData, SpdrpDevicePowerData,
                        out _, pwrBuf, (uint)pwrBuf.Length, out pwrReq))
                {
                    return ParseCmPowerData(pwrBuf, pwrReq);
                }

                return DgpuPowerState.Unknown;
            }

            return DgpuPowerState.Disabled;
        }
        catch
        {
            return DgpuPowerState.Unknown;
        }
        finally
        {
            SetupDiDestroyDeviceInfoListPower(hDevInfo);
        }
    }

    internal static string FormatPnpProblemCode(uint problemCode) => problemCode switch
    {
        0 => "OK",
        10 => L.T("Код 10 — не удалось запустить устройство", "Code 10 — device failed to start", "代码 10 — 设备启动失败"),
        22 => L.T("Код 22 — устройство отключено", "Code 22 — device is disabled", "代码 22 — 设备已禁用"),
        28 => L.T("Код 28 — драйвер не установлен", "Code 28 — driver not installed", "代码 28 — 未安装驱动"),
        31 => L.T("Код 31 — ошибка загрузки драйвера", "Code 31 — Windows could not load driver", "代码 31 — 无法加载驱动"),
        43 => L.T("Код 43 — сбой драйвера или GPU", "Code 43 — device reported hardware/driver error", "代码 43 — 显卡或驱动报告错误"),
        45 => L.T("Код 45 — устройство отключено от шины", "Code 45 — device not connected", "代码 45 — 设备未连接"),
        _ => L.T($"Код {problemCode} — ошибка PnP в Диспетчере устройств", $"Code {problemCode} — PnP error in Device Manager", $"代码 {problemCode} — 设备管理器错误")
    };

    /// <summary>
    /// Пассивно проверяет PnP-код ошибки дискретной видеокарты (Code 43/10/22 и др.) через CfgMgr32,
    /// не пробуждая спящую dGPU из D3cold.
    /// </summary>
    internal static bool TryGetDiscreteGpuProblemCode(out uint problemCode)
    {
        const uint DigcfPresent = 0x00000002;
        const uint CrSuccess = 0x00000000;
        const uint DnHasProblem = 0x00000400;

        problemCode = 0;
        Guid displayGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
        IntPtr hDevInfo = SetupDiGetClassDevsPower(ref displayGuid, null, IntPtr.Zero, DigcfPresent);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            return false;

        try
        {
            var devData = new SpDevInfoDataPower
            {
                cbSize = (uint)Marshal.SizeOf<SpDevInfoDataPower>()
            };

            for (uint i = 0; SetupDiEnumDeviceInfoPower(hDevInfo, i, ref devData); i++)
            {
                if (!TryReadHardwareId(hDevInfo, ref devData, out string hwId))
                    continue;
                if (hwId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (CM_Get_DevNode_Status(out uint status, out uint errCode, devData.DevInst, 0) == CrSuccess)
                {
                    if ((status & DnHasProblem) != 0 || errCode != 0)
                    {
                        problemCode = errCode;
                        return true;
                    }
                    problemCode = 0;
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            SetupDiDestroyDeviceInfoListPower(hDevInfo);
        }
    }

    /// <summary>
    /// Fail-safe проверка сна dGPU: возвращает true, если карта спит, отключена,
    /// отсутствует или её состояние питания не подтверждено как D0 (Active).
    /// </summary>
    public static bool IsDgpuSleeping(bool bypassCache = false)
        => GetDgpuPowerState(bypassCache) != DgpuPowerState.Active;

    public static string GetShortTooltipStatus()
    {
        return GetDgpuPowerState() switch
        {
            DgpuPowerState.NotPresent => L.T("dGPU: нет", "dGPU: none", "dGPU: 无"),
            DgpuPowerState.Disabled => L.T("dGPU: выкл", "dGPU: off", "dGPU: 关"),
            DgpuPowerState.Active => L.T("dGPU: вкл", "dGPU: on", "dGPU: 开"),
            _ => L.T("dGPU: спит", "dGPU: sleeping", "dGPU: 休眠")
        };
    }
    internal static List<GpuProcessInfo> ParseNvidiaSmiProcessInfos(string? output)
    {
        var result = new List<GpuProcessInfo>();
        if (string.IsNullOrWhiteSpace(output))
            return result;

        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm.exe", "explorer.exe", "csrss.exe", "nvcontainer.exe",
            "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
            "SearchHost.exe", "LockApp.exe", "System", "N/A"
        };

        var seenPids = new HashSet<int>();
        bool inProcesses = false;
        foreach (var rawLine in output.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Contains("Processes:")) { inProcesses = true; continue; }
            if (!inProcesses) continue;

            var match = Regex.Match(line, @"\|\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(?:C|G|C\+G|M\+C\+G)\s+(.+?)\s+(?:\d+MiB|N/A)\s*\|");
            if (match.Success && int.TryParse(match.Groups[1].Value, out int pid))
            {
                string procPath = match.Groups[2].Value.Trim();
                string procName = Path.GetFileName(procPath);
                if (!string.IsNullOrWhiteSpace(procName)
                    && !ignored.Contains(procName)
                    && seenPids.Add(pid))
                {
                    result.Add(new GpuProcessInfo(pid, procName));
                }
            }
        }

        return result;
    }

    internal static List<string> ParseNvidiaSmiProcesses(string? output)
    {
        var result = new List<string>();
        foreach (var info in ParseNvidiaSmiProcessInfos(output))
        {
            if (!result.Contains(info.Name))
                result.Add(info.Name);
        }
        return result;
    }

    internal static bool IsDgpuCurrentlySleeping() => IsDgpuSleeping(bypassCache: true);

    internal static bool ShouldSkipRedundantDgpuToggle(bool targetEnable, bool currentlyEnabled)
        => targetEnable == currentlyEnabled;

    internal static bool ShouldReapplyManualDgpuDisableOnStartup(
        bool manualDgpuDisabled,
        bool hasDiscreteGpu,
        bool dgpuCurrentlyEnabled,
        bool hasMonitorOnNvidia,
        bool hunterActive,
        int active3DAppsCount)
        => manualDgpuDisabled
            && hasDiscreteGpu
            && dgpuCurrentlyEnabled
            && !hasMonitorOnNvidia
            && !hunterActive
            && active3DAppsCount == 0;

    internal static bool ShouldAllowAutoAcDgpuRestore(
        bool manualDgpuDisabled,
        bool autoPowerModeEnabled,
        bool hasPendingAutoAcRestore)
        => !manualDgpuDisabled && autoPowerModeEnabled && hasPendingAutoAcRestore;

    internal static bool CanSafelyTerminateGpuProcess(string? processName, int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId || string.IsNullOrWhiteSpace(processName))
            return false;

        string cleanName = Path.GetFileName(processName.Trim());
        if (cleanName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleanName = cleanName[..^4];

        string[] protectedNames =
        [
            "System", "Idle", "csrss", "wininit", "winlogon", "services", "lsass", "smss",
            "svchost", "dwm", "explorer", "nvcontainer", "MagicTray"
        ];
        return !protectedNames.Contains(cleanName, StringComparer.OrdinalIgnoreCase);
    }

    internal static List<GpuProcessInfo> GetActiveGpuProcessInfos()
    {
        if (IsDgpuSleeping(bypassCache: true))
            return [];

        try
        {
            string smiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!File.Exists(smiPath)) smiPath = "nvidia-smi.exe";

            var psi = new ProcessStartInfo
            {
                FileName = smiPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return [];
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            return ParseNvidiaSmiProcessInfos(output);
        }
        catch
        {
            return [];
        }
    }

    public static List<string> GetActiveGpuProcesses()
    {
        var result = new List<string>();
        foreach (var info in GetActiveGpuProcessInfos())
        {
            if (!result.Contains(info.Name))
                result.Add(info.Name);
        }
        return result;
    }

    internal static bool ConfirmAndTerminateActive3DApps(IReadOnlyList<GpuProcessInfo> apps)
    {
        if (apps is null || apps.Count == 0)
            return true;

        using var form = new Form
        {
            Text = L.T("MagicTray — Активные 3D-приложения", "MagicTray — Active 3D Apps", "MagicTray — 正在运行的 3D 应用"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.Controls.Add(new Label
        {
            Text = L.T(
                "Следующие приложения сейчас используют дискретную видеокарту NVIDIA.\nПри отключении видеокарты без закрытия они могут аварийно завершиться:",
                "The following applications are currently using the NVIDIA discrete GPU.\nDisabling it while running may crash them:",
                "以下程序正在使用 NVIDIA 独立显卡。\n若不关闭直接禁用独显，程序可能会异常崩溃："),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        });

        var listBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Width = ThemePalette.Scale(form, 480),
            Height = ThemePalette.Scale(form, Math.Clamp(apps.Count * 22 + 12, 68, 160)),
            Text = string.Join(Environment.NewLine, apps.Select(a => $"• {a.Name} (PID {a.Pid})")),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 12)
        };
        root.Controls.Add(listBox);

        var btns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 4, 12, 4),
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(0)
        };
        var btnKillAndDisable = new Button
        {
            Text = L.T("⚠ Завершить задачи и отключить видеокарту", "⚠ End tasks and disable GPU", "⚠ 结束进程并关闭独显"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 4, 12, 4),
            DialogResult = DialogResult.Yes,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0)
        };
        btns.Controls.AddRange([btnCancel, btnKillAndDisable]);
        root.Controls.Add(btns);

        form.Controls.Add(root);
        form.CancelButton = btnCancel;
        form.AcceptButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);

        if (form.ShowDialog() != DialogResult.Yes)
            return false;

        foreach (var app in apps)
        {
            if (!CanSafelyTerminateGpuProcess(app.Name, app.Pid))
                continue;
            try
            {
                using var p = Process.GetProcessById(app.Pid);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(2000);
            }
            catch (Exception ex)
            {
                AppLog.Error($"ConfirmAndTerminateActive3DApps: failed to kill {app.Name} ({app.Pid})", ex);
            }
        }
        Thread.Sleep(400);
        return true;
    }

    // --- Прямое управление dGPU через Honor WMI ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]  public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    internal static bool IsNvidiaDisplayAdapter(uint stateFlags, string? deviceId, string? deviceString)
    {
        const uint DisplayDeviceAttachedToDesktop = 0x00000001;
        const uint DisplayDeviceMirroringDriver = 0x00000008;

        if ((stateFlags & DisplayDeviceAttachedToDesktop) == 0 ||
            (stateFlags & DisplayDeviceMirroringDriver) != 0)
            return false;

        return (deviceId?.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) == true) ||
               (deviceString?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true);
    }

    public static bool HasMonitorOnNvidia()
    {
        try
        {
            for (uint i = 0; ; i++)
            {
                var dev = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, i, ref dev, 0))
                    break;

                if (IsNvidiaDisplayAdapter(dev.StateFlags, dev.DeviceID, dev.DeviceString))
                    return true;
            }
        }
        catch { }

        return false;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ServiceStatusWin32
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, ref ServiceStatusWin32 lpServiceStatus);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, ref ServiceStatusWin32 lpServiceStatus);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    private static void ControlNvidiaServiceScm(bool start, bool restartIfRunning = false)
    {
        try
        {
            const uint ScManagerConnect = 0x0001;
            const uint ServiceAccess = 0x0004 | 0x0010 | 0x0020; // QUERY_STATUS | START | STOP
            const uint ServiceControlStop = 0x00000001;
            const uint ServiceStopped = 1;
            const uint ServiceRunning = 4;

            IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero) return;
            try
            {
                IntPtr svc = OpenServiceW(scm, "NVDisplay.ContainerLocalSystem", ServiceAccess);
                if (svc == IntPtr.Zero) return;
                try
                {
                    var st = new ServiceStatusWin32();
                    QueryServiceStatus(svc, ref st);

                    if (!start)
                    {
                        if (st.dwCurrentState == ServiceStopped) return;
                        bool stopOk = ControlService(svc, ServiceControlStop, ref st);
                        long deadline = Environment.TickCount64 + 10000;
                        while (Environment.TickCount64 < deadline && QueryServiceStatus(svc, ref st) && st.dwCurrentState != ServiceStopped)
                            Thread.Sleep(200);
                        AppLog.Info($"NvidiaService SCM stop: ok={stopOk}, state={st.dwCurrentState}");
                    }
                    else
                    {
                        if (st.dwCurrentState == ServiceRunning)
                        {
                            if (!restartIfRunning || HasMonitorOnNvidia())
                                return;

                            ControlService(svc, ServiceControlStop, ref st);
                            long stopDeadline = Environment.TickCount64 + 10000;
                            while (Environment.TickCount64 < stopDeadline && QueryServiceStatus(svc, ref st) && st.dwCurrentState != ServiceStopped)
                                Thread.Sleep(200);
                            Thread.Sleep(500);
                        }

                        bool startOk = StartServiceW(svc, 0, IntPtr.Zero);
                        long startDeadline = Environment.TickCount64 + 10000;
                        while (Environment.TickCount64 < startDeadline && QueryServiceStatus(svc, ref st) && st.dwCurrentState != ServiceRunning)
                            Thread.Sleep(200);
                        AppLog.Info($"NvidiaService SCM start: ok={startOk}, state={st.dwCurrentState}");
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }
        catch (Exception ex)
        {
            AppLog.Error($"ControlNvidiaServiceScm(start={start}) failed", ex);
        }
    }

    public static bool SetDgpuStateDirect(bool enable)
    {
        InvalidateDgpuStateCache();
        if (enable && IsDgpuEnabled(bypassCache: true)) return true;
        if (!enable && HasMonitorOnNvidia())
        {
            AppLog.Info("SetDgpuStateDirect(false): skipped (active monitor connected to NVIDIA)");
            string msg = L.T(
                "Нельзя отключить dGPU: к NVIDIA подключён активный монитор",
                "Cannot disable dGPU: an active monitor is connected to NVIDIA",
                "无法关闭独立显卡：有活动显示器连接到 NVIDIA");
            if (UiInvoke != null) UiInvoke(() => NotifyCallback?.Invoke(msg));
            else NotifyCallback?.Invoke(msg);
            return false;
        }
        if (!enable && HardwareSettings.HunterModeActive)
        {
            AppLog.Info("SetDgpuStateDirect(false): stepping down HUNTER before disabling dGPU.");
            bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
            if (isFiveMode)
            {
                byte smartCode = BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Smart, true);
                BiosPowerModeController.TrySetRawMode(smartCode);
            }
            else
            {
                var stepDownMode = PerformanceModePolicy.CanEnable(out _)
                    ? HonorBiosPowerMode.Performance
                    : HonorBiosPowerMode.Smart;
                byte stepCode = BiosPowerModeController.ToRawCode(stepDownMode, false);
                BiosPowerModeController.TrySetRawMode(stepCode);
            }
        }

        try
        {
            if (!enable)
            {
                if (GpuOverclockController.LastKnownClockLimitMhz > 0)
                {
                    try { GpuOverclockController.TrySetGpuClockLimitDirect(0, out _); }
                    catch { }
                }
                ControlNvidiaServiceScm(start: false);
            }

            // Байты little-endian: [0x06, 0x29, 0xAA, op] через OemWMIMethod.OemWMIfun (HWMI_0)
            ulong cmd = enable ? 0x01AA2906UL : 0x00AA2906UL;
            HonorWmi.Call(cmd);
            InvalidateDgpuStateCache();
            AppLog.Info($"SetDgpuStateDirect({enable}): OK via HonorWmi");

            if (enable)
            {
                Thread.Sleep(2500);
                ControlNvidiaServiceScm(start: true, restartIfRunning: true);
                InvalidateDgpuStateCache();
            }
            else
            {
                Thread.Sleep(250);
                InvalidateDgpuStateCache();
                if (IsDgpuEnabled(bypassCache: true))
                {
                    AppLog.Error("SetDgpuStateDirect(false): dGPU still active after WMI call; restoring NVIDIA service.");
                    ControlNvidiaServiceScm(start: true);
                    return false;
                }
            }

            if (!enable)
                GpuOverclockController.ClearCachedOffsets();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"SetDgpuStateDirect({enable}) failed via HonorWmi", ex);
            if (!enable)
                ControlNvidiaServiceScm(start: true);
            return false;
        }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    // --- Настройка клавиш Fn+F10, Fn+F11, Fn+F12 ---

    public static Action<Action>? UiInvoke;
    public static Action? ToggleDgpuCallback;
    public static Action? ToggleHunterCallback;
    public static Action? LaunchCircleSearchCallback;
    public static Action? OpenControlDeckCallback;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    internal static int GetDefaultFnKeyAction(string keyTag) => keyTag?.ToUpperInvariant() switch
    {
        "F10" => 11, // Открыть Пульт MagicTray
        "F11" => 10, // Обведи и найди (OCR)
        "F12" => 2,  // Скриншот в буфер обмена
        _ => 0
    };

    internal static int ResolveFnKeyAction(string keyTag, object? storedValue)
    {
        if (storedValue is null)
            return GetDefaultFnKeyAction(keyTag);

        try
        {
            int parsed = Convert.ToInt32(storedValue);
            return parsed >= 0 ? parsed : GetDefaultFnKeyAction(keyTag);
        }
        catch
        {
            return GetDefaultFnKeyAction(keyTag);
        }
    }

    public static int GetFnKeyAction(string keyTag)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
            object? raw = key?.GetValue($"FnKey_{keyTag}_Action", null);
            return ResolveFnKeyAction(keyTag, raw);
        }
        catch
        {
            return GetDefaultFnKeyAction(keyTag);
        }
    }

    public static string GetFnKeyExePath(string keyTag)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
            return key?.GetValue($"FnKey_{keyTag}_Exe", "")?.ToString() ?? "";
        }
        catch { return ""; }
    }

    private const int FnCustomActionSentinel = 100;

    internal static string? MapLegacyFnActionToCustomId(int legacyAction) => legacyAction switch
    {
        1 => "win_snip",
        2 => "win_screenshot_clip",
        3 => "win_calc",
        4 => "dgpu_toggle",
        5 => "screen_off",
        6 => "run_exe",
        7 => "comfort_display_cycle",
        8 => "hunter_toggle",
        9 => "shadow_boost_cycle",
        10 => "circle_search",
        11 => "open_dashboard",
        _ => null
    };

    internal static string? GetFnKeyCustomActionId(string keyTag)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
            return key?.GetValue($"FnKey_{keyTag}_CustomId", null)?.ToString();
        }
        catch { return null; }
    }

    public static void SetFnKeyConfig(string keyTag, int action, string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
            key?.SetValue($"FnKey_{keyTag}_Action", action, RegistryValueKind.DWord);
            key?.SetValue($"FnKey_{keyTag}_Exe", exePath ?? "", RegistryValueKind.String);
            if (action != FnCustomActionSentinel)
                key?.DeleteValue($"FnKey_{keyTag}_CustomId", throwOnMissingValue: false);
        }
        catch { }
    }

    internal static void SetFnKeyCustomAction(string keyTag, string? actionId, string? exePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
            if (string.IsNullOrWhiteSpace(actionId))
            {
                key?.SetValue($"FnKey_{keyTag}_Action", 0, RegistryValueKind.DWord);
                key?.DeleteValue($"FnKey_{keyTag}_CustomId", throwOnMissingValue: false);
                key?.SetValue($"FnKey_{keyTag}_Exe", "", RegistryValueKind.String);
                return;
            }
            key?.SetValue($"FnKey_{keyTag}_Action", FnCustomActionSentinel, RegistryValueKind.DWord);
            key?.SetValue($"FnKey_{keyTag}_CustomId", actionId, RegistryValueKind.String);
            key?.SetValue($"FnKey_{keyTag}_Exe", exePath ?? "", RegistryValueKind.String);
        }
        catch { }
    }

    public static bool HasCustomFnKeyAction(string keyTag) => GetFnKeyAction(keyTag) != 0;

    public static string GetFnKeyActionLabel(string keyTag)
    {
        int action = GetFnKeyAction(keyTag);
        if (action == FnCustomActionSentinel)
        {
            string? customId = GetFnKeyCustomActionId(keyTag);
            if (string.IsNullOrWhiteSpace(customId))
                return L.T("Выкл", "Off", "关闭");
            if (customId == "run_exe")
            {
                string exe = GetFnKeyExePath(keyTag);
                return string.IsNullOrWhiteSpace(exe)
                    ? L.T("Программа", "Program", "程序")
                    : Path.GetFileNameWithoutExtension(exe);
            }
            if (customId == "open_url")
            {
                string url = GetFnKeyExePath(keyTag);
                return string.IsNullOrWhiteSpace(url) ? "URL" : url;
            }
            var found = CustomHotkeyManager.Actions.FirstOrDefault(a => a.Id == customId);
            return string.IsNullOrWhiteSpace(found.Label) ? customId : found.Label;
        }
        return action switch
        {
            1 => L.T("Ножницы", "Snipping Tool", "截图工具"),
            2 => L.T("Скриншот в буфер", "Screenshot to clipboard", "截图到剪贴板"),
            3 => L.T("Калькулятор", "Calculator", "计算器"),
            4 => L.T("Переключить RTX", "Toggle RTX", "切换 RTX 显卡"),
            5 => L.T("Выключить экран", "Turn off display", "关闭屏幕"),
            6 => string.IsNullOrWhiteSpace(GetFnKeyExePath(keyTag))
                    ? L.T("Программа", "Program", "程序")
                    : Path.GetFileNameWithoutExtension(GetFnKeyExePath(keyTag)),
            7 => L.T("Защита глаз / Чтение", "Eye care / E-book", "护眼 / 电子书"),
            8 => L.T("Режим HUNTER", "HUNTER mode", "HUNTER 模式"),
            9 => L.T("Тени для шутеров (цикл)", "Shooter shadow boost (cycle)", "射击暗部提亮（循环）"),
            10 => L.T("Обведи и найди (OCR)", "Circle to Search (OCR)", "画圈搜索 (OCR)"),
            11 => L.T("Пульт MagicTray", "MagicTray Control Deck", "MagicTray 控制台"),
            _ => L.T("Выкл", "Off", "关闭")
        };
    }

    public static void ExecuteFnKeyAction(string keyTag)
    {
        int action = GetFnKeyAction(keyTag);
        if (action == 0) return;

        void Run()
        {
            try
            {
                if (action == FnCustomActionSentinel)
                {
                    string? customId = GetFnKeyCustomActionId(keyTag);
                    if (!string.IsNullOrWhiteSpace(customId))
                        CustomHotkeyManager.TriggerActionById(customId, GetFnKeyExePath(keyTag));
                    return;
                }
                switch (action)
                {
                    case 1:
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                using var _ = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
                            }
                            catch (Exception ex)
                            {
                                AppLog.Error("Screen snip launch failed", ex);
                            }
                        });
                        break;
                    case 2:
                        var bounds = SystemInformation.VirtualScreen;
                        using (var bmp = new Bitmap(bounds.Width, bounds.Height))
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                            Clipboard.SetImage(bmp);
                        }
                        ToastPopup.Show("MagicTray", L.T("Скриншот скопирован в буфер обмена.", "Screenshot copied to clipboard.", "截图已复制到剪贴板。"), ToastIconKind.Screenshot, durationMs: 1500);
                        break;
                    case 3:
                        Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
                        break;
                    case 4:
                        ToggleDgpuCallback?.Invoke();
                        break;
                    case 5:
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            // Даём пользователю полностью отпустить клавишу Fn+F11, чтобы key-up не разбудил экран сразу обратно,
                            // и отправляем команду в ShellWindow вместо HWND_BROADCAST (без мигания всех окон).
                            await System.Threading.Tasks.Task.Delay(900);
                            IntPtr target = GetShellWindow();
                            if (target == IntPtr.Zero)
                                target = (IntPtr)0xFFFF;
                            SendMessage(target, 0x0112, (IntPtr)0xF170, (IntPtr)2);
                        });
                        break;
                    case 6:
                        string exe = GetFnKeyExePath(keyTag);
                        if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                        break;
                    case 7:
                        CycleDisplayComfortMode();
                        break;
                    case 8:
                        CustomHotkeyManager.TriggerActionById("hunter_toggle", null);
                        break;
                    case 9:
                        DisplayShadowBoostController.Cycle(NotifyCallback);
                        break;
                    case 10:
                        LaunchCircleSearchCallback?.Invoke();
                        break;
                    case 11:
                        OpenControlDeckCallback?.Invoke();
                        break;
                }
            }
            catch { }
        }

        if (UiInvoke != null) UiInvoke(Run);
        else Run();
    }

    internal static Form BuildFnKeyActionDialogForTest(string keyTag = "F11")
        => CreateFnKeyActionDialog(keyTag, out _, out _);

    public static bool ShowFnKeyActionDialog(string keyTag)
    {
        using var form = CreateFnKeyActionDialog(keyTag, out var getSelectedId, out var txtExe);
        if (form.ShowDialog() == DialogResult.OK)
        {
            SetFnKeyCustomAction(keyTag, getSelectedId(), txtExe.Text.Trim());
            return true;
        }
        return false;
    }

    private static Form CreateFnKeyActionDialog(string keyTag, out Func<string?> getSelectedActionId, out TextBox txtExeOut)
    {
        var form = new Form
        {
            Text = L.T($"Настройка клавиши Fn + {keyTag}", $"Configure Fn + {keyTag}", $"设置快捷键 Fn + {keyTag}"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lbl = new Label
        {
            Text = L.T("Действие при нажатии:", "Action on press:", "按下时的操作："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };

        int curAction = GetFnKeyAction(keyTag);
        string? curActionId = curAction == FnCustomActionSentinel
            ? GetFnKeyCustomActionId(keyTag)
            : MapLegacyFnActionToCustomId(curAction);

        var (txtFilter, combo, selectedActionId, _) = CustomHotkeyManager.CreateSearchableActionPicker(
            form,
            includeNone: true,
            initialActionId: curActionId,
            preferredWidthLogicalPx: 440);
        getSelectedActionId = selectedActionId;

        txtFilter.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        txtFilter.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6);
        combo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        combo.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10);
        int targetW = combo.MinimumSize.Width;

        var txtExe = new TextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Text = GetFnKeyExePath(keyTag),
            PlaceholderText = L.T("Путь к .exe или URL...", "Path to .exe or URL...", ".exe 路径或网址..."),
            Enabled = selectedActionId() is "run_exe" or "open_url",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 12)
        };
        txtExeOut = txtExe;

        var btnBrowse = new Button
        {
            Text = L.T("Обзор...", "Browse...", "浏览..."),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Anchor = AnchorStyles.Right,
            Enabled = selectedActionId() == "run_exe",
            Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 12)
        };

        combo.SelectedIndexChanged += (_, _) =>
        {
            string? id = selectedActionId();
            bool isExe = id == "run_exe";
            bool isUrl = id == "open_url";
            txtExe.Enabled = isExe || isUrl;
            btnBrowse.Enabled = isExe;
            txtExe.PlaceholderText = isUrl
                ? "https://example.com"
                : L.T("Путь к .exe или файлу...", "Path to .exe or file...", ".exe 或文件路径...");
        };

        btnBrowse.Click += (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                Filter = L.T("Программы (*.exe)|*.exe|Все файлы (*.*)|*.*", "Programs (*.exe)|*.exe|All files (*.*)|*.*", "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*"),
                Title = L.T("Выберите программу для запуска", "Select program to launch", "选择要启动的程序")
            };
            if (ofd.ShowDialog(form) == DialogResult.OK)
                txtExe.Text = ofd.FileName;
        };

        var btnPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 0),
            DialogResult = DialogResult.Cancel
        };

        var btnSave = new Button
        {
            Text = L.T("Сохранить", "Save", "保存"),
            Tag = "primary",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            Margin = new Padding(0),
            DialogResult = DialogResult.OK
        };

        btnPanel.Controls.Add(btnCancel);
        btnPanel.Controls.Add(btnSave);

        root.Controls.Add(lbl, 0, 0);
        root.SetColumnSpan(lbl, 2);

        root.Controls.Add(txtFilter, 0, 1);
        root.SetColumnSpan(txtFilter, 2);

        root.Controls.Add(combo, 0, 2);
        root.SetColumnSpan(combo, 2);

        root.Controls.Add(txtExe, 0, 3);
        root.Controls.Add(btnBrowse, 1, 3);

        int btnRow = 4;
        bool compatYield = PcManagerCompatService.ShouldYieldFirmwareHotkeys();
        var compatLive = PcManagerCompatService.DetectLive();
        if (compatYield || compatLive.Detected)
        {
            string mgrName = string.IsNullOrWhiteSpace(compatLive.PrimaryAppName) ? "PC Manager" : compatLive.PrimaryAppName;
            var lblCompatWarn = new Label
            {
                Text = compatYield
                    ? L.T(
                        $"⚠ Сейчас активен режим совместимости с {mgrName}: MagicTray уступает клавишу Fn + {keyTag}, поэтому действие здесь не сработает, пока не включить «Полный контроль» (или не закрыть/удалить {mgrName}).",
                        $"⚠ Compatibility mode with {mgrName} is active: MagicTray yields Fn + {keyTag}, so this action will not fire until you enable Full Control (or close/uninstall {mgrName}).",
                        $"⚠ 当前与 {mgrName} 处于兼容模式：MagicTray 已让出 Fn + {keyTag}，在切换为“完全控制”或退出 {mgrName} 前此操作不会触发。")
                    : L.T(
                        $"⚠ Обнаружен {mgrName} (режим «Полный контроль»): нажатие Fn + {keyTag} может срабатывать одновременно в обеих программах.",
                        $"⚠ {mgrName} detected (Full Control mode): pressing Fn + {keyTag} may trigger in both apps simultaneously.",
                        $"⚠ 检测到 {mgrName}（完全控制模式）：按下 Fn + {keyTag} 可能会同时触发两个软件的操作。"),
                Font = ThemePalette.SmallFont,
                Tag = "warning",
                AutoSize = true,
                MaximumSize = new Size(targetW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
            };
            root.Controls.Add(lblCompatWarn, 0, btnRow);
            root.SetColumnSpan(lblCompatWarn, 2);
            btnRow++;
        }

        root.Controls.Add(btnPanel, 0, btnRow);
        root.SetColumnSpan(btnPanel, 2);

        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }

    // --- Управление Turbo Boost процессора (powrprof.dll / powercfg) ---

    internal enum CpuTurboMode
    {
        /// <summary>Стандартный буст (от сети Агрессивный; от батареи — Выкл при Авторежиме).</summary>
        Enabled = 0,
        /// <summary>Игровой лимит без фризов: Efficient Enabled (3) + адаптивный потолок частоты под CPU (≤3.0–4.4 ГГц).</summary>
        GamingCap = 1,
        /// <summary>Мягкий буст: Efficient Enabled (3) без жёсткого потолка частоты.</summary>
        Efficient = 2,
        /// <summary>Полностью отключён (PERFBOOSTMODE = 0): макс. тишина/батарея, возможны фризы в играх.</summary>
        Disabled = 3
    }

    internal readonly record struct TurboBoostPlanValues(
        uint AcBoostMode,
        uint DcBoostMode,
        uint AcMaxFreqMhz,
        uint DcMaxFreqMhz);

    private const uint DefaultGamingCapAcMhz = 3600;
    private static readonly Lazy<int> CachedCpuBaseClockMhz = new(ReadCpuBaseClockMhzFromRegistry);

    internal static int GetCpuBaseClockMhz() => CachedCpuBaseClockMhz.Value;

    private static int ReadCpuBaseClockMhzFromRegistry()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("~MHz") is { } raw)
            {
                int mhz = Convert.ToInt32(raw);
                if (mhz is >= 800 and <= 6500)
                    return mhz;
            }
        }
        catch { }
        return 0;
    }

    internal static uint ComputeAdaptiveGamingCapMhz(int baseClockMhz)
    {
        if (baseClockMhz <= 0)
            return DefaultGamingCapAcMhz;
        int raw = Math.Clamp(baseClockMhz + 600, 3000, 4400);
        return (uint)(((raw + 50) / 100) * 100);
    }

    internal static uint CurrentGamingCapAcMhz => ComputeAdaptiveGamingCapMhz(GetCpuBaseClockMhz());

    internal static string FormatGamingCapGhz(uint capMhz)
        => (capMhz / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    internal static string CurrentGamingCapGhzLabel => FormatGamingCapGhz(CurrentGamingCapAcMhz);

    internal enum IntegratedGpuPowerMode
    {
        MaxPerformance = 0,
        Balanced = 1,
        MaxBattery = 2
    }

    private static readonly Guid SubProcessorGuid = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid PerfBoostModeGuid = new("be337238-0d82-4146-a960-4f3749d470c7");
    private static readonly Guid ProcFreqMaxGuid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    private static readonly Guid ProcFreqMax1Guid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e101");
    private static readonly Guid ProcFreqMax2Guid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e102");
    private static readonly Guid PerfEppGuid = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid PerfEpp1Guid = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");
    private static readonly Guid PerfEpp2Guid = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865");
    private static readonly Guid ProcThrottleMaxGuid = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid ProcThrottleMax1Guid = new("bc5038f7-23e0-4960-96da-33abaf5935ed");
    private static readonly Guid ProcThrottleMax2Guid = new("bc5038f7-23e0-4960-96da-33abaf5935ee");
    private static readonly Guid ProcThrottleMinGuid = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid SysCoolPolGuid = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");

    private static readonly Guid[] HybridExtraFreqMaxGuids = [ProcFreqMax1Guid, ProcFreqMax2Guid];
    private static readonly Guid[] AllPerfEppGuids = [PerfEppGuid, PerfEpp1Guid, PerfEpp2Guid];
    private static readonly Guid[] AllProcThrottleMaxGuids = [ProcThrottleMaxGuid, ProcThrottleMax1Guid, ProcThrottleMax2Guid];
    private static readonly Guid SubPciExpressGuid = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid PcieAspmGuid = new("ee12f906-d277-404b-b6da-e5fa1a576df5");

    // Intel Graphics Power Plan (0=Max Battery, 1=Balanced, 2=Max Performance)
    private static readonly Guid SubIntelGraphicsGuid = new("44f3beca-a7c0-460e-9df2-bb8b99e0cba6");
    private static readonly Guid IntelGraphicsPlanGuid = new("3619c3f2-afb2-4afc-b0e9-e7fef372de36");

    // Switchable Dynamic Graphics / AMD iGPU (0=Force Power-Saving, 1=Optimize Power Savings, 2=Optimize Perf, 3=Maximize Perf)
    private static readonly Guid SubSwitchableGraphicsGuid = new("e276e160-7cb0-43c6-b20b-73f5dce39954");
    private static readonly Guid SwitchableGraphicsSettingGuid = new("a1662ab2-9d34-4e53-ba8b-2639b9e20857");

    // Windows Adaptive Brightness (SUB_VIDEO / ADAPTBRIGHT)
    private static readonly Guid SubVideoGuid = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid AdaptBrightGuid = new("fbd9aa66-9553-4097-ba44-ed6e9d65eab8");

    // Windows 11 Power Mode Overlay GUIDs (активируют AMD PMF и Intel Thread Director/EPP)
    internal static readonly Guid OverlayBestPowerEfficiencyGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    internal static readonly Guid OverlayBalancedGuid = Guid.Empty;
    internal static readonly Guid OverlayBestPerformanceGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
    private static extern uint PowerSetActiveOverlaySchemeNative(ref Guid overlaySchemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static Action<string>? NotifyCallback;

    internal static CpuTurboMode TurboBoostMode
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
                if (key?.GetValue("CpuTurboMode") is { } raw)
                {
                    int val = Convert.ToInt32(raw);
                    if (Enum.IsDefined(typeof(CpuTurboMode), val))
                        return (CpuTurboMode)val;
                }
                // Миграция со старого бинарного флага TurboBoostDisabled.
                return Convert.ToInt32(key?.GetValue("TurboBoostDisabled", 0)) == 1
                    ? CpuTurboMode.Disabled
                    : CpuTurboMode.Enabled;
            }
            catch { return CpuTurboMode.Enabled; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
                key?.SetValue("CpuTurboMode", (int)value, RegistryValueKind.DWord);
                key?.SetValue("TurboBoostDisabled", value == CpuTurboMode.Disabled ? 1 : 0, RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    public static bool TurboBoostForceDisabled
    {
        get => TurboBoostMode == CpuTurboMode.Disabled;
        set => TurboBoostMode = value ? CpuTurboMode.Disabled : CpuTurboMode.Enabled;
    }

    internal static TurboBoostPlanValues ResolveTurboBoostValues(
        CpuTurboMode mode,
        bool autoPowerModeEnabled,
        int? baseClockMhzOverride = null)
    {
        if (mode == CpuTurboMode.GamingCap)
        {
            int effectiveBase = baseClockMhzOverride ?? GetCpuBaseClockMhz();
            uint acMax = ComputeAdaptiveGamingCapMhz(effectiveBase);
            uint dcMax = (uint)Math.Clamp((int)acMax - 600, 2200, 3600);
            uint dcAutoMax = (uint)Math.Clamp((int)dcMax - 200, 2000, 3400);
            return new TurboBoostPlanValues(
                AcBoostMode: 3, // Efficient Enabled
                DcBoostMode: 3,
                AcMaxFreqMhz: acMax,
                DcMaxFreqMhz: autoPowerModeEnabled ? dcAutoMax : dcMax);
        }

        return mode switch
        {
            CpuTurboMode.Efficient => new TurboBoostPlanValues(
                AcBoostMode: 3, // Efficient Enabled
                DcBoostMode: 3,
                AcMaxFreqMhz: 0,
                DcMaxFreqMhz: 0),
            CpuTurboMode.Disabled => new TurboBoostPlanValues(
                AcBoostMode: 0, // Disabled
                DcBoostMode: 0,
                AcMaxFreqMhz: 0,
                DcMaxFreqMhz: 0),
            _ => new TurboBoostPlanValues(
                AcBoostMode: 2, // Aggressive
                DcBoostMode: autoPowerModeEnabled ? 0u : 2u,
                AcMaxFreqMhz: 0,
                DcMaxFreqMhz: 0)
        };
    }

    internal static string GetTurboBoostModeShortLabel(CpuTurboMode mode) => mode switch
    {
        CpuTurboMode.GamingCap => L.T($"Игровой (≤{CurrentGamingCapGhzLabel} ГГц)", $"Gaming (≤{CurrentGamingCapGhzLabel} GHz)", $"游戏限频 (≤{CurrentGamingCapGhzLabel} GHz)"),
        CpuTurboMode.Efficient => L.T("Мягкий (Efficient)", "Efficient", "高效节能"),
        CpuTurboMode.Disabled => L.T("Выкл.", "Off", "关闭"),
        _ => L.T("Полный", "Full", "全开")
    };

    internal static string GetTurboBoostModeToast(CpuTurboMode mode, bool autoPowerModeEnabled) => mode switch
    {
        CpuTurboMode.GamingCap => L.T(
            $"Turbo Boost: Игровой (до {CurrentGamingCapGhzLabel} ГГц, Efficient) — меньше нагрев без подвисаний.",
            $"Turbo Boost: Gaming cap (up to {CurrentGamingCapGhzLabel} GHz, Efficient) — cooler CPU without stutters.",
            $"CPU 睿频：游戏模式（最高 {CurrentGamingCapGhzLabel} GHz，高效）— 降温且不卡顿。"),
        CpuTurboMode.Efficient => L.T(
            "Turbo Boost: Мягкий (Efficient Enabled) — плавный буст без лишних пиков.",
            "Turbo Boost: Efficient Enabled — smoother boost without aggressive spikes.",
            "CPU 睿频：高效模式 — 平滑睿频，减少无谓功耗飙升。"),
        CpuTurboMode.Disabled => L.T(
            "Turbo Boost: отключён полностью (макс. тишина; в играх возможны фризы).",
            "Turbo Boost: fully disabled (max quiet; games may stutter).",
            "CPU 睿频：已完全关闭（最静音；游戏可能出现卡顿）。"),
        _ => autoPowerModeEnabled
            ? L.T(
                "Turbo Boost: Вкл. от сети, Выкл. от батареи (Автоэкономия от батареи).",
                "Turbo Boost: On on AC, Off on battery (Auto battery saver).",
                "CPU 睿频：插电开启，电池关闭（电池自动省电）。")
            : L.T(
                "Turbo Boost: Включён (стандартный).",
                "Turbo Boost: Enabled (standard).",
                "CPU 睿频：已开启（标准）。")
    };

    private static CpuTurboMode? _activeSessionTurboMode;
    private static int? _activeSessionCpuMaxFreqMhz;
    private static IntegratedGpuPowerMode? _activeSessionIgpuMode;

    internal static CpuTurboMode CurrentEffectiveTurboBoostMode => _activeSessionTurboMode ?? TurboBoostMode;
    internal static int? CurrentEffectiveCpuMaxFreqMhz => _activeSessionCpuMaxFreqMhz;
    internal static IntegratedGpuPowerMode CurrentEffectiveIgpuPowerMode => _activeSessionIgpuMode ?? IgpuPowerMode;

    internal static void SetSessionOverridesForTest(
        CpuTurboMode? turbo,
        int? maxFreqMhz,
        IntegratedGpuPowerMode? igpu)
    {
        _activeSessionTurboMode = turbo;
        _activeSessionCpuMaxFreqMhz = maxFreqMhz;
        _activeSessionIgpuMode = igpu;
    }

    public static void ApplyTurboBoostPolicy()
    {
        _activeSessionTurboMode = null;
        _activeSessionCpuMaxFreqMhz = null;
        var values = ResolveTurboBoostValues(TurboBoostMode, EffectiveAutoTurboEnabled);
        if (TryApplyTurboBoostViaPowrProf(values))
        {
            ResetBaselineProcessorPowerSettings();
            return;
        }

        try
        {
            const string subGroup = "54533251-82be-4824-96c1-47b60b740d00";
            const string boostGuid = "be337238-0d82-4146-a960-4f3749d470c7";
            string[] freqGuids =
            [
                "75b0ae3f-bce0-45a7-8c89-c9611c25e100",
                "75b0ae3f-bce0-45a7-8c89-c9611c25e101",
                "75b0ae3f-bce0-45a7-8c89-c9611c25e102"
            ];

            RunPowerCfg($"/setacvalueindex SCHEME_CURRENT {subGroup} {boostGuid} {values.AcBoostMode}");
            RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT {subGroup} {boostGuid} {values.DcBoostMode}");
            foreach (var freqGuid in freqGuids)
            {
                RunPowerCfg($"/setacvalueindex SCHEME_CURRENT {subGroup} {freqGuid} {values.AcMaxFreqMhz}");
                RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT {subGroup} {freqGuid} {values.DcMaxFreqMhz}");
            }
            ResetBaselineProcessorPowerSettings();
            RunPowerCfg("/setactive SCHEME_CURRENT");
        }
        catch { }
    }

    internal static Guid? GetActivePowerSchemeGuid()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return null;
            try
            {
                return Marshal.PtrToStructure<Guid>(ptr);
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    internal static int? GetActiveMinProcessorStatePercent(bool onAc)
        => ReadActivePowerPlanSetting(SubProcessorGuid, ProcThrottleMinGuid, onAc, 0, 100);

    internal static bool SetActiveMinProcessorStatePercent(uint percent)
        => WriteActivePowerPlanSetting(SubProcessorGuid, ProcThrottleMinGuid, Math.Clamp(percent, 0u, 100u));

    internal static int? GetActivePcieAspmMode(bool onAc)
        => ReadActivePowerPlanSetting(SubPciExpressGuid, PcieAspmGuid, onAc, 0, 2);

    internal static bool SetActivePcieAspmMode(uint mode)
        => WriteActivePowerPlanSetting(SubPciExpressGuid, PcieAspmGuid, Math.Clamp(mode, 0u, 2u));

    internal static bool IsAdaptiveBrightnessSupported()
        => AmbientLightSensor.IsSensorAvailable()
        && ReadActivePowerPlanSetting(SubVideoGuid, AdaptBrightGuid, onAc: true, 0, 1).HasValue;

    internal static bool? GetAdaptiveBrightnessEnabled(bool? forAc = null)
    {
        bool onAc = forAc ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
        int? val = ReadActivePowerPlanSetting(SubVideoGuid, AdaptBrightGuid, onAc, 0, 1);
        return val.HasValue ? val.Value == 1 : null;
    }

    internal static bool SetAdaptiveBrightnessEnabled(bool enabled, bool applyToAc = true, bool applyToDc = true)
    {
        if (!applyToAc && !applyToDc)
            return false;

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubVideoGuid;
                Guid adapt = AdaptBrightGuid;
                uint val = enabled ? 1u : 0u;
                bool ok = true;
                if (applyToAc)
                    ok &= PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref adapt, val) == 0;
                if (applyToDc)
                    ok &= PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref adapt, val) == 0;
                if (ok)
                    ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
                return ok;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    private static int? ReadActivePowerPlanSetting(Guid subGroup, Guid setting, bool onAc, uint minValid, uint maxValid)
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return null;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                uint rc = onAc
                    ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out uint val)
                    : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out val);
                if (rc != 0 || val < minValid || val > maxValid)
                    return null;
                return (int)val;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return null;
        }
    }

    private static bool WriteActivePowerPlanSetting(Guid subGroup, Guid setting, uint value)
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                bool ok = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value) == 0;
                if (ok)
                    ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
                return ok;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    internal static bool ShouldCommitCpuPowerPlan(bool boostOk, bool freqOk) => boostOk || freqOk;

    private static void WriteSubProcessorAcDcBestEffort(Guid scheme, IReadOnlyList<Guid> settings, uint acValue, uint dcValue)
    {
        Guid sub = SubProcessorGuid;
        foreach (var item in settings)
        {
            Guid setting = item;
            _ = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, acValue);
            _ = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dcValue);
        }
    }

    private static bool TryApplyTurboBoostViaPowrProf(TurboBoostPlanValues values)
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;

            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubProcessorGuid;
                Guid boost = PerfBoostModeGuid;
                Guid freq = ProcFreqMaxGuid;

                bool boostOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, values.AcBoostMode) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, values.DcBoostMode) == 0;
                bool freqOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freq, values.AcMaxFreqMhz) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freq, values.DcMaxFreqMhz) == 0;

                // PROCFREQMAX1/2 относятся к гибридным ядрам (Class 1/2) и могут отсутствовать на однородных CPU (AMD Ryzen), поэтому best-effort.
                WriteSubProcessorAcDcBestEffort(scheme, HybridExtraFreqMaxGuids, values.AcMaxFreqMhz, values.DcMaxFreqMhz);

                bool ok = ShouldCommitCpuPowerPlan(boostOk, freqOk);
                if (ok)
                    ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

                return ok;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    private static void RunPowerCfg(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powercfg.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(2000);
    }

    // --- Циклический режим: Защита глаз -> Электронная книга -> Выкл ---

    [StructLayout(LayoutKind.Sequential)]
    private struct MAGCOLOREFFECT
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 25)]
        public float[] transform;
    }

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool MagInitialize();

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool MagUninitialize();

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool MagSetFullscreenColorEffect(ref MAGCOLOREFFECT pEffect);

    private static bool _magInitialized;
    private static int _comfortMode; // 0 = Выкл, 1 = Защита глаз, 2 = Электронная книга
    private static int _magShadowLiftLevel; // 0 = Выкл, 1 = Мягко, 2 = Сильно

    public static void CycleDisplayComfortMode()
    {
        try
        {
            _comfortMode = (_comfortMode + 1) % 3;
            ApplyCombinedMagnificationMatrix();

            string msg = _comfortMode switch
            {
                1 => L.T("Режим экрана: Защита глаз", "Display mode: Eye care", "屏幕模式：护眼"),
                2 => L.T("Режим экрана: Электронная книга", "Display mode: E-book", "屏幕模式：电子书"),
                _ => L.T("Режим экрана: Обычный (Выкл)", "Display mode: Normal (Off)", "屏幕模式：标准（关）")
            };
            NotifyCallback?.Invoke(msg);
        }
        catch { }
    }

    internal static bool SetMagnificationShadowLift(int level)
    {
        try
        {
            _magShadowLiftLevel = Math.Clamp(level, 0, 2);
            return ApplyCombinedMagnificationMatrix();
        }
        catch
        {
            return false;
        }
    }

    public static void ResetDisplayComfortMode()
    {
        if (!_magInitialized) return;
        try
        {
            _comfortMode = 0;
            _magShadowLiftLevel = 0;
            ApplyCombinedMagnificationMatrix();
        }
        catch { }
        _magInitialized = false;
    }

    internal static float[] BuildCombinedMagnificationMatrix(int comfortMode, int shadowLiftLevel)
    {
        float[] comfort = comfortMode switch
        {
            1 =>
            [
                1.00f, 0.00f, 0.00f, 0.00f, 0.00f,
                0.00f, 0.90f, 0.00f, 0.00f, 0.00f,
                0.00f, 0.00f, 0.72f, 0.00f, 0.00f,
                0.00f, 0.00f, 0.00f, 1.00f, 0.00f,
                0.00f, 0.00f, 0.00f, 0.00f, 1.00f
            ],
            2 =>
            [
                0.299f, 0.281f, 0.251f, 0.00f, 0.00f,
                0.587f, 0.552f, 0.493f, 0.00f, 0.00f,
                0.114f, 0.107f, 0.096f, 0.00f, 0.00f,
                0.000f, 0.000f, 0.000f, 1.00f, 0.00f,
                0.000f, 0.000f, 0.000f, 0.00f, 1.00f
            ],
            _ =>
            [
                1.00f, 0.00f, 0.00f, 0.00f, 0.00f,
                0.00f, 1.00f, 0.00f, 0.00f, 0.00f,
                0.00f, 0.00f, 1.00f, 0.00f, 0.00f,
                0.00f, 0.00f, 0.00f, 1.00f, 0.00f,
                0.00f, 0.00f, 0.00f, 0.00f, 1.00f
            ]
        };

        if (shadowLiftLevel <= 0)
            return comfort;

        (float scale, float offset) = shadowLiftLevel >= 2 ? (0.84f, 0.14f) : (0.90f, 0.08f);
        float[] shadow =
        [
            scale,  0.00f,  0.00f,  0.00f, 0.00f,
            0.00f,  scale,  0.00f,  0.00f, 0.00f,
            0.00f,  0.00f,  scale,  0.00f, 0.00f,
            0.00f,  0.00f,  0.00f,  1.00f, 0.00f,
            offset, offset, offset, 0.00f, 1.00f
        ];

        // Комбинируем матрицы в порядке vector * shadow * comfort: сначала подъём теней, затем цветовой баланс.
        var combined = new float[25];
        for (int row = 0; row < 5; row++)
        {
            for (int col = 0; col < 5; col++)
            {
                float sum = 0f;
                for (int k = 0; k < 5; k++)
                    sum += shadow[row * 5 + k] * comfort[k * 5 + col];
                combined[row * 5 + col] = sum;
            }
        }
        return combined;
    }

    private static bool ApplyCombinedMagnificationMatrix()
    {
        bool needActive = _comfortMode != 0 || _magShadowLiftLevel != 0;
        if (!needActive)
        {
            if (!_magInitialized)
                return true;
            var identity = BuildCombinedMagnificationMatrix(0, 0);
            var eff = new MAGCOLOREFFECT { transform = identity };
            bool ok = MagSetFullscreenColorEffect(ref eff);
            MagUninitialize();
            _magInitialized = false;
            return ok;
        }

        if (!_magInitialized)
            _magInitialized = MagInitialize();
        if (!_magInitialized)
            return false;

        var effect = new MAGCOLOREFFECT { transform = BuildCombinedMagnificationMatrix(_comfortMode, _magShadowLiftLevel) };
        return MagSetFullscreenColorEffect(ref effect);
    }

    internal static IntegratedGpuPowerMode IgpuPowerMode
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(AppSettingsPath);
                if (key?.GetValue("IntegratedGpuPowerMode") is { } raw)
                {
                    int val = Convert.ToInt32(raw);
                    if (Enum.IsDefined(typeof(IntegratedGpuPowerMode), val))
                        return (IntegratedGpuPowerMode)val;
                }
            }
            catch { }
            return IntegratedGpuPowerMode.Balanced;
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(AppSettingsPath);
                key?.SetValue("IntegratedGpuPowerMode", (int)value, RegistryValueKind.DWord);
            }
            catch { }
        }
    }

    internal static string GetIgpuModeLabel(IntegratedGpuPowerMode mode) => mode switch
    {
        IntegratedGpuPowerMode.MaxPerformance => L.T("Макс. производительность", "Max performance", "最高性能"),
        IntegratedGpuPowerMode.MaxBattery => L.T("Экономия батареи", "Max battery", "最长续航"),
        _ => L.T("Сбалансированный", "Balanced", "平衡")
    };

    internal static Guid ResolvePowerOverlayGuid(IntegratedGpuPowerMode mode) => mode switch
    {
        IntegratedGpuPowerMode.MaxBattery => OverlayBestPowerEfficiencyGuid,
        IntegratedGpuPowerMode.MaxPerformance => OverlayBestPerformanceGuid,
        _ => OverlayBalancedGuid
    };

    /// <summary>
    /// Переключает системный слайдер режима питания Windows 11 (Overlay Power Mode),
    /// что напрямую управляет AMD PMF (PPT/STAPM/CPPC на Ryzen 7 7840HS) и Intel Core Ultra без сторонних драйверов.
    /// </summary>
    internal static bool TrySetPowerOverlayMode(IntegratedGpuPowerMode mode)
    {
        try
        {
            Guid overlay = ResolvePowerOverlayGuid(mode);
            return PowerSetActiveOverlaySchemeNative(ref overlay) == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Применяет режим питания встроенной графики (Intel Graphics Power Plan + AMD Switchable Graphics + Windows Overlay)
    /// через нативный powrprof.dll. При persist=false применяется временно без записи в реестр MagicTray.
    /// </summary>
    internal static bool ApplyIntegratedGpuPowerMode(IntegratedGpuPowerMode mode, bool persist = true)
    {
        if (persist)
        {
            IgpuPowerMode = mode;
            _activeSessionIgpuMode = null;
        }
        else
        {
            _activeSessionIgpuMode = mode;
        }

        bool overlayOk = TrySetPowerOverlayMode(mode);

        uint intelVal = mode switch
        {
            IntegratedGpuPowerMode.MaxBattery => 0u,
            IntegratedGpuPowerMode.MaxPerformance => 2u,
            _ => 1u
        };
        uint amdVal = mode switch
        {
            IntegratedGpuPowerMode.MaxBattery => 0u,
            IntegratedGpuPowerMode.MaxPerformance => 3u,
            _ => 2u
        };

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return overlayOk;

            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid subIntel = SubIntelGraphicsGuid;
                Guid setIntel = IntelGraphicsPlanGuid;
                Guid subAmd = SubSwitchableGraphicsGuid;
                Guid setAmd = SwitchableGraphicsSettingGuid;

                bool intelOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subIntel, ref setIntel, intelVal) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subIntel, ref setIntel, intelVal) == 0;
                bool amdOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subAmd, ref setAmd, amdVal) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subAmd, ref setAmd, amdVal) == 0;

                if (intelOk || amdOk)
                    PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                return intelOk || amdOk || overlayOk;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return overlayOk;
        }
    }

    internal readonly record struct IgpuMemoryInfo(ulong DedicatedBytes, ulong SharedBytes, bool IsFromD3dkmt);

    internal readonly record struct IgpuControlAppInfo(
        string DisplayName,
        string LaunchTarget,
        string LaunchArguments,
        bool IsStoreApp);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct D3DKMT_OPENADAPTERFROMGDIDISPLAYNAME
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public uint hAdapter;
        public long AdapterLuid;
        public uint VidPnSourceId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_SEGMENTSIZEINFO
    {
        public ulong DedicatedVideoMemorySize;
        public ulong DedicatedSystemMemorySize;
        public ulong SharedSystemMemorySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref D3DKMT_OPENADAPTERFROMGDIDISPLAYNAME pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static string? TryFindActiveIntegratedDisplayGdiName()
    {
        const uint DisplayDeviceAttachedToDesktop = 0x00000001;
        const uint DisplayDeviceMirroringDriver = 0x00000008;
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                var dev = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, i, ref dev, 0))
                    break;

                if ((dev.StateFlags & DisplayDeviceAttachedToDesktop) == 0
                    || (dev.StateFlags & DisplayDeviceMirroringDriver) != 0)
                    continue;

                string desc = dev.DeviceString ?? string.Empty;
                string id = dev.DeviceID ?? string.Empty;
                if (desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (desc.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Adreno", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(dev.DeviceName))
                        return dev.DeviceName;
                }
            }
        }
        catch { }
        return null;
    }

    private static IgpuMemoryInfo? _cachedIgpuMemInfo;
    private static readonly Dictionary<IntegratedGpuVendor, (IgpuControlAppInfo? App, long Tick)> _cachedIgpuControlApp = [];
    private static readonly Lock _igpuProbeLock = new();

    /// <summary>
    /// Пассивно получает реальный пул памяти встроенной графики (фиксированный резерв + динамическая WDDM-память из ОЗУ).
    /// Обращается ТОЛЬКО к активному Intel/AMD дисплею через D3DKMT и НИКОГДА не открывает и не будит дискретную NVIDIA (D3cold).
    /// </summary>
    internal static IgpuMemoryInfo GetIntegratedGpuMemoryInfo()
    {
        if (_cachedIgpuMemInfo is { } cached)
            return cached;

        var measured = ProbeIntegratedGpuMemoryInfo();
        _cachedIgpuMemInfo = measured;
        return measured;
    }

    private static IgpuMemoryInfo ProbeIntegratedGpuMemoryInfo()
    {
        try
        {
            string? igpuDisplay = TryFindActiveIntegratedDisplayGdiName();
            if (!string.IsNullOrWhiteSpace(igpuDisplay))
            {
                var open = new D3DKMT_OPENADAPTERFROMGDIDISPLAYNAME { DeviceName = igpuDisplay };
                if (D3DKMTOpenAdapterFromGdiDisplayName(ref open) == 0 && open.hAdapter != 0)
                {
                    try
                    {
                        int size = Marshal.SizeOf<D3DKMT_SEGMENTSIZEINFO>();
                        IntPtr ptr = Marshal.AllocHGlobal(size);
                        try
                        {
                            var q = new D3DKMT_QUERYADAPTERINFO
                            {
                                hAdapter = open.hAdapter,
                                Type = 3, // KMTQAITYPE_GETSEGMENTSIZE
                                pPrivateDriverData = ptr,
                                PrivateDriverDataSize = (uint)size
                            };
                            if (D3DKMTQueryAdapterInfo(ref q) == 0)
                            {
                                var seg = Marshal.PtrToStructure<D3DKMT_SEGMENTSIZEINFO>(ptr);
                                ulong dedicated = seg.DedicatedVideoMemorySize + seg.DedicatedSystemMemorySize;
                                if (seg.SharedSystemMemorySize > 0 || dedicated > 0)
                                    return new IgpuMemoryInfo(dedicated, seg.SharedSystemMemorySize, IsFromD3dkmt: true);
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(ptr);
                        }
                    }
                    finally
                    {
                        var close = new D3DKMT_CLOSEADAPTER { hAdapter = open.hAdapter };
                        _ = D3DKMTCloseAdapter(ref close);
                    }
                }
            }
        }
        catch { }

        // Запасной вариант без D3DKMT (например, если встроенный экран выключен): стандартный пул WDDM = 50% ОЗУ.
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                return new IgpuMemoryInfo(0, mem.ullTotalPhys / 2, IsFromD3dkmt: false);
        }
        catch { }

        return new IgpuMemoryInfo(0, 0, IsFromD3dkmt: false);
    }

    internal static string FormatByteSizeShort(ulong bytes)
    {
        const double gib = 1024.0 * 1024.0 * 1024.0;
        const double mib = 1024.0 * 1024.0;
        if (bytes >= 1024UL * 1024UL * 1024UL)
        {
            double gb = bytes / gib;
            double rounded = Math.Round(gb, 1);
            string num = Math.Abs(rounded - Math.Round(rounded)) < 0.05
                ? ((int)Math.Round(rounded)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : rounded.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            return L.T($"{num} ГБ", $"{num} GB", $"{num} GB");
        }

        ulong mb = (ulong)Math.Max(1, Math.Round(bytes / mib));
        return L.T($"{mb} МБ", $"{mb} MB", $"{mb} MB");
    }

    internal static string FormatIntegratedGpuMemorySummary(IgpuMemoryInfo info)
    {
        if (info.DedicatedBytes > 0 && info.SharedBytes > 0)
        {
            string ded = FormatByteSizeShort(info.DedicatedBytes);
            string shr = FormatByteSizeShort(info.SharedBytes);
            return L.T(
                $"Память iGPU: {ded} фикс. + до {shr} динамически",
                $"iGPU memory: {ded} fixed + up to {shr} shared",
                $"核显显存：{ded} 固定 + 最高 {shr} 动态共享");
        }

        if (info.SharedBytes > 0)
        {
            string shr = FormatByteSizeShort(info.SharedBytes);
            return L.T(
                $"Память iGPU: до {shr} динамически (из ОЗУ)",
                $"iGPU memory: up to {shr} dynamic (shared RAM)",
                $"核显显存：最高 {shr} 动态共享（系统内存）");
        }

        return string.Empty;
    }

    private static string? FindInstalledStorePackageFamily(string namePrefix)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (key is not null)
            {
                foreach (var sub in key.GetSubKeyNames())
                {
                    if (!sub.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var parts = sub.Split('_');
                    if (parts.Length >= 2)
                        return $"{parts[0]}_{parts[^1]}";
                }
            }
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications");
            if (key is not null)
            {
                foreach (var sub in key.GetSubKeyNames())
                {
                    if (!sub.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var parts = sub.Split('_');
                    if (parts.Length >= 2)
                        return $"{parts[0]}_{parts[^1]}";
                }
            }
        }
        catch { }

        return null;
    }

    internal static IgpuControlAppInfo? DetectIntegratedGpuControlApp(IntegratedGpuVendor vendor)
    {
        long now = Environment.TickCount64;
        lock (_igpuProbeLock)
        {
            if (_cachedIgpuControlApp.TryGetValue(vendor, out var entry) && now - entry.Tick < 60_000)
                return entry.App;
        }

        var detected = DetectIntegratedGpuControlApp(vendor, File.Exists, FindInstalledStorePackageFamily);
        lock (_igpuProbeLock)
        {
            _cachedIgpuControlApp[vendor] = (detected, Environment.TickCount64);
        }
        return detected;
    }

    internal static IgpuControlAppInfo? DetectIntegratedGpuControlApp(
        IntegratedGpuVendor vendor,
        Func<string, bool> fileExists,
        Func<string, string?> findStoreFamily)
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrWhiteSpace(pf))
            pf = @"C:\Program Files";

        if (vendor == IntegratedGpuVendor.Amd)
        {
            string adrenalin = Path.Combine(pf, "AMD", "CNext", "CNext", "RadeonSoftware.exe");
            if (fileExists(adrenalin))
                return new IgpuControlAppInfo("AMD Adrenalin", adrenalin, "", IsStoreApp: false);

            string radeonSettings = Path.Combine(pf, "AMD", "CNext", "CNext", "RadeonSettings.exe");
            if (fileExists(radeonSettings))
                return new IgpuControlAppInfo("AMD Radeon Settings", radeonSettings, "", IsStoreApp: false);

            string? amdStore = findStoreFamily("AdvancedMicroDevicesInc-2.AMDRadeonSoftware_");
            if (!string.IsNullOrWhiteSpace(amdStore))
                return new IgpuControlAppInfo("AMD Adrenalin", "explorer.exe", $@"shell:AppsFolder\{amdStore}!App", IsStoreApp: true);

            return null;
        }

        if (vendor == IntegratedGpuVendor.Intel)
        {
            string igs = Path.Combine(pf, "Intel", "Intel Graphics Software", "IntelGraphicsSoftware.exe");
            if (fileExists(igs))
                return new IgpuControlAppInfo("Intel Graphics Software", igs, "", IsStoreApp: false);

            string arcCtrl = Path.Combine(pf, "Intel", "Intel Arc Control", "IntelArcControl.exe");
            if (fileExists(arcCtrl))
                return new IgpuControlAppInfo("Intel Arc Control", arcCtrl, "", IsStoreApp: false);

            string arcAssist = Path.Combine(pf, "Intel", "Intel Arc Control", "ArcControlAssist.exe");
            if (fileExists(arcAssist))
                return new IgpuControlAppInfo("Intel Arc Control", arcAssist, "", IsStoreApp: false);

            string? igccStore = findStoreFamily("AppUp.IntelGraphicsExperience_");
            if (!string.IsNullOrWhiteSpace(igccStore))
                return new IgpuControlAppInfo("Intel Graphics Command Center", "explorer.exe", $@"shell:AppsFolder\{igccStore}!App", IsStoreApp: true);
        }

        return null;
    }

    internal static bool TryLaunchIntegratedGpuControlApp(IgpuControlAppInfo app)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = app.LaunchTarget,
                Arguments = app.LaunchArguments,
                UseShellExecute = true
            };
            using var proc = Process.Start(psi);
            return proc is not null || app.IsStoreApp;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to launch integrated GPU app '{app.DisplayName}'", ex);
            return false;
        }
    }

    /// <summary>
    /// Временно применяет расширенный профиль процессора (Turbo Boost, потолок МГц, EPP и макс. % нагрузки)
    /// без перезаписи пользовательского дефолта в реестре MagicTray.
    /// </summary>
    internal static bool ApplyTemporaryCpuProfile(
        CpuTurboMode boostMode,
        uint maxFreqMhz = 0,
        uint eppPercent = 50,
        uint maxThrottlePercent = 100,
        bool? passiveCooling = null)
    {
        var baseVals = ResolveTurboBoostValues(boostMode, autoPowerModeEnabled: false);
        uint acFreq = maxFreqMhz > 0 ? maxFreqMhz : baseVals.AcMaxFreqMhz;
        uint dcFreq = maxFreqMhz > 0 ? maxFreqMhz : baseVals.DcMaxFreqMhz;
        uint clampedEpp = Math.Min(100u, eppPercent);
        uint clampedThrottle = Math.Clamp(maxThrottlePercent, 30u, 100u);

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;

            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubProcessorGuid;
                Guid boost = PerfBoostModeGuid;
                Guid freq = ProcFreqMaxGuid;

                bool boostOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, baseVals.AcBoostMode) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref boost, baseVals.DcBoostMode) == 0;
                bool freqOk = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freq, acFreq) == 0
                    && PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref freq, dcFreq) == 0;

                // PROCFREQMAX1/2, PERFEPP/1/2, PROCTHROTTLEMAX/1/2 и SYSCOOLPOL (0 = пассивное охлаждение, 1 = активное)
                // применяем best-effort ко всем классам гибридных ядер Intel (P / E / LP-E), т.к. Class 1/2 отсутствуют на однородных CPU.
                WriteSubProcessorAcDcBestEffort(scheme, HybridExtraFreqMaxGuids, acFreq, dcFreq);
                WriteSubProcessorAcDcBestEffort(scheme, AllPerfEppGuids, clampedEpp, clampedEpp);
                WriteSubProcessorAcDcBestEffort(scheme, AllProcThrottleMaxGuids, clampedThrottle, clampedThrottle);
                if (passiveCooling.HasValue)
                {
                    uint coolVal = passiveCooling.Value ? 0u : 1u;
                    WriteSubProcessorAcDcBestEffort(scheme, [SysCoolPolGuid], coolVal, coolVal);
                }

                bool ok = ShouldCommitCpuPowerPlan(boostOk, freqOk);
                if (ok)
                    ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

                if (ok)
                {
                    _activeSessionTurboMode = boostMode;
                    _activeSessionCpuMaxFreqMhz = maxFreqMhz > 0 ? (int)maxFreqMhz : null;
                }

                return ok;
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Сбрасывает временные ограничения профиля ЦП на сбалансированные значения Windows
    /// для всех классов гибридных ядер: PROCTHROTTLEMAX/1/2 = 100%, PERFEPP/1/2 = 50%, SYSCOOLPOL = 1.
    /// </summary>
    internal static bool ResetBaselineProcessorPowerSettings()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                    WriteSubProcessorAcDcBestEffort(scheme, AllProcThrottleMaxGuids, 100u, 100u);
                    WriteSubProcessorAcDcBestEffort(scheme, AllPerfEppGuids, 50u, 50u);
                    WriteSubProcessorAcDcBestEffort(scheme, [SysCoolPolGuid], 1u, 1u);
                    return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
                }
                finally
                {
                    LocalFree(ptr);
                }
            }
        }
        catch { }

        try
        {
            const string subGroup = "54533251-82be-4824-96c1-47b60b740d00";
            foreach (var guid in AllProcThrottleMaxGuids)
            {
                RunPowerCfg($"/setacvalueindex SCHEME_CURRENT {subGroup} {guid} 100");
                RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT {subGroup} {guid} 100");
            }
            foreach (var guid in AllPerfEppGuids)
            {
                RunPowerCfg($"/setacvalueindex SCHEME_CURRENT {subGroup} {guid} 50");
                RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT {subGroup} {guid} 50");
            }
            RunPowerCfg($"/setacvalueindex SCHEME_CURRENT {subGroup} {SysCoolPolGuid} 1");
            RunPowerCfg($"/setdcvalueindex SCHEME_CURRENT {subGroup} {SysCoolPolGuid} 1");
            RunPowerCfg("/setactive SCHEME_CURRENT");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyList<int>? _cachedRefreshRates;
    private static long _refreshRatesCacheTick;
    private const long RefreshRatesCacheTtlMs = 5_000;

    internal static void InvalidateRefreshRatesCache()
    {
        Interlocked.Exchange(ref _refreshRatesCacheTick, 0);
        _cachedRefreshRates = null;
    }

    internal static IReadOnlyList<int> GetSupportedRefreshRates()
    {
        long now = Environment.TickCount64;
        long cachedAt = Interlocked.Read(ref _refreshRatesCacheTick);
        if (_cachedRefreshRates is { } cached && cachedAt != 0 && (now - cachedAt) < RefreshRatesCacheTtlMs)
            return cached;

        var result = new SortedSet<int>();
        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
                return [];

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(dev, -1, ref current))
                return [];

            var probe = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            for (int i = 0; EnumDisplaySettings(dev, i, ref probe); i++)
            {
                if (probe.dmPelsWidth == current.dmPelsWidth
                    && probe.dmPelsHeight == current.dmPelsHeight
                    && probe.dmBitsPerPel == current.dmBitsPerPel
                    && probe.dmDisplayFrequency >= 48)
                {
                    result.Add(probe.dmDisplayFrequency);
                }
            }
            if (result.Count > 0)
            {
                int min = result.Min;
                int max = result.Max;
                if (HardwareSettings.BuiltInMinRefreshHz != min)
                    HardwareSettings.BuiltInMinRefreshHz = min;
                if (HardwareSettings.BuiltInMaxRefreshHz != max)
                    HardwareSettings.BuiltInMaxRefreshHz = max;
            }
        }
        catch { }
        var list = result.ToList();
        _cachedRefreshRates = list;
        Interlocked.Exchange(ref _refreshRatesCacheTick, now == 0 ? 1 : now);
        return list;
    }

    internal static int GetCurrentRefreshRate()
    {
        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
                return 0;

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            return EnumDisplaySettings(dev, -1, ref current) ? current.dmDisplayFrequency : 0;
        }
        catch { return 0; }
    }

    private static bool TryApplyDisplayFrequency(string dev, DEVMODE current, int targetHz)
    {
        InvalidateRefreshRatesCache();
        current.dmDisplayFrequency = targetHz;
        current.dmFields = 0x00400000;
        int rc;
        using (TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
            rc = ChangeDisplaySettingsEx(dev, ref current, IntPtr.Zero, 0x00000001, IntPtr.Zero);
        if (rc == 0)
        {
            InvalidateRefreshRatesCache();
            ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(1000);
            return true;
        }

        int fallbackRc = rc;
        var probe = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        for (int i = 0; EnumDisplaySettings(dev, i, ref probe); i++)
        {
            if (probe.dmPelsWidth == current.dmPelsWidth
                && probe.dmPelsHeight == current.dmPelsHeight
                && probe.dmBitsPerPel == current.dmBitsPerPel
                && probe.dmDisplayFrequency == targetHz)
            {
                probe.dmFields = 0x005C0000;
                using (TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                    fallbackRc = ChangeDisplaySettingsEx(dev, ref probe, IntPtr.Zero, 0x00000001, IntPtr.Zero);
                if (fallbackRc == 0)
                {
                    InvalidateRefreshRatesCache();
                    ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(1000);
                    return true;
                }
                break;
            }
        }

        AppLog.Info($"ChangeDisplaySettingsEx({dev}, {targetHz}Hz) failed: rc={rc}, fallbackRc={fallbackRc}");
        return false;
    }

    internal static int SetDisplayRefreshRateExact(int desiredHz)
    {
        if (desiredHz <= 0)
            return GetCurrentRefreshRate();

        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
                return 0;

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(dev, -1, ref current))
                return 0;

            var supported = GetSupportedRefreshRates();
            if (supported.Count == 0)
                return current.dmDisplayFrequency;

            int targetHz = supported.OrderBy(h => Math.Abs(h - desiredHz)).First();
            if (targetHz != current.dmDisplayFrequency && !TryApplyDisplayFrequency(dev, current, targetHz))
                return 0;

            return targetHz;
        }
        catch { return 0; }
    }

    internal static int SelectDisplayRefreshRateTarget(IReadOnlyList<int> supportedRates, bool highRefresh, int currentHz)
    {
        if (supportedRates is null || supportedRates.Count == 0)
            return currentHz;

        var valid = supportedRates.Where(static r => r >= 48).Distinct().OrderBy(static r => r).ToArray();
        if (valid.Length == 0)
            return currentHz;

        return highRefresh ? valid[^1] : valid[0];
    }

    public static int SetDisplayRefreshRate(bool highRefresh)
    {
        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
                return 0;

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(dev, -1, ref current)) return 0;

            var supported = GetSupportedRefreshRates();
            int targetHz = SelectDisplayRefreshRateTarget(supported, highRefresh, current.dmDisplayFrequency);

            if (targetHz != current.dmDisplayFrequency && !TryApplyDisplayFrequency(dev, current, targetHz))
                return 0;

            return targetHz;
        }
        catch { return 0; }
    }

    // --- Динамическая герцовка Windows 11 (DRR) через CCD API ---

    private const uint QdcOnlyActivePaths = 0x00000002u;
    private const uint QdcVirtualModeAware = 0x00000010u;
    private const uint QdcVirtualRefreshRateAware = 0x00000040u;
    private const uint DisplayConfigPathBoostRefreshRate = 0x00000010u;
    private const uint DisplayConfigOutputTechnologyInternal = 0x80000000u;
    private const uint SdcUseSuppliedDisplayConfig = 0x00000020u;
    private const uint SdcValidate = 0x00000040u;
    private const uint SdcApply = 0x00000080u;
    private const uint SdcSaveToDatabase = 0x00000200u;
    private const uint SdcVirtualModeAware = 0x00008000u;
    private const uint SdcVirtualRefreshRateAware = 0x00020000u;

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigLuid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public DisplayConfigLuid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public DisplayConfigLuid adapterId;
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
    private unsafe struct DisplayConfigModeInfo
    {
        public uint infoType;
        public uint id;
        public DisplayConfigLuid adapterId;
        public fixed byte modeInfo[48];
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        [In] DisplayConfigPathInfo[] pathArray,
        uint numModeInfoArrayElements,
        [In] DisplayConfigModeInfo[] modeInfoArray,
        uint flags);

    private static bool? _cachedDrrSupported;
    private static long _cachedDrrCheckedTick = -60_000;
    private const long DrrCacheTtlMilliseconds = 60_000;

    private static bool TryQueryActiveDisplayPaths(
        out DisplayConfigPathInfo[] paths,
        out DisplayConfigModeInfo[] modes,
        out int internalPathIndex)
    {
        paths = [];
        modes = [];
        internalPathIndex = -1;

        try
        {
            const uint qdcFlags = QdcOnlyActivePaths | QdcVirtualModeAware | QdcVirtualRefreshRateAware;
            if (GetDisplayConfigBufferSizes(qdcFlags, out uint pCount, out uint mCount) != 0 || pCount == 0)
                return false;

            var pArr = new DisplayConfigPathInfo[pCount];
            var mArr = new DisplayConfigModeInfo[mCount];
            if (QueryDisplayConfig(qdcFlags, ref pCount, pArr, ref mCount, mArr, IntPtr.Zero) != 0 || pCount == 0)
                return false;

            if (pCount < pArr.Length)
                Array.Resize(ref pArr, (int)pCount);
            if (mCount < mArr.Length)
                Array.Resize(ref mArr, (int)mCount);

            int idx = 0;
            for (int i = 0; i < pArr.Length; i++)
            {
                if (pArr[i].targetInfo.outputTechnology == DisplayConfigOutputTechnologyInternal)
                {
                    idx = i;
                    break;
                }
            }

            paths = pArr;
            modes = mArr;
            internalPathIndex = idx;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsDynamicRefreshRateSupported(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        if (!bypassCache && _cachedDrrSupported.HasValue && (now - Volatile.Read(ref _cachedDrrCheckedTick)) < DrrCacheTtlMilliseconds)
            return _cachedDrrSupported.Value;

        bool supported = ProbeDynamicRefreshRateSupport();
        _cachedDrrSupported = supported;
        Volatile.Write(ref _cachedDrrCheckedTick, now);
        return supported;
    }

    private static bool ProbeDynamicRefreshRateSupport()
    {
        if (Environment.OSVersion.Version.Build < 22000)
            return false;

        var rates = GetSupportedRefreshRates();
        if (rates.Count <= 1 || rates[^1] < 120)
            return false;

        if (!TryQueryActiveDisplayPaths(out var paths, out var modes, out int idx) || idx < 0)
            return false;

        if ((paths[idx].flags & DisplayConfigPathBoostRefreshRate) != 0)
            return true;

        try
        {
            var testPaths = (DisplayConfigPathInfo[])paths.Clone();
            testPaths[idx].flags |= DisplayConfigPathBoostRefreshRate;
            uint validateFlags = SdcValidate | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
            return SetDisplayConfig((uint)testPaths.Length, testPaths, (uint)modes.Length, modes, validateFlags) == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsDynamicRefreshRateEnabled()
    {
        if (!TryQueryActiveDisplayPaths(out var paths, out _, out int idx) || idx < 0)
            return false;
        return (paths[idx].flags & DisplayConfigPathBoostRefreshRate) != 0;
    }

    internal static bool SetDynamicRefreshRate(bool enabled)
    {
        try
        {
            if (!TryQueryActiveDisplayPaths(out var paths, out var modes, out int idx) || idx < 0)
                return false;

            if (enabled)
                paths[idx].flags |= DisplayConfigPathBoostRefreshRate;
            else
                paths[idx].flags &= ~DisplayConfigPathBoostRefreshRate;

            uint validateFlags = SdcValidate | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
            if (SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, validateFlags) != 0)
                return false;

            uint applyFlags = SdcUseSuppliedDisplayConfig | SdcApply | SdcSaveToDatabase | SdcVirtualModeAware | SdcVirtualRefreshRateAware;
            int rc;
            using (TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                rc = SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, applyFlags);

            if (rc == 0)
            {
                _cachedDrrSupported = enabled ? true : _cachedDrrSupported;
                Volatile.Write(ref _cachedDrrCheckedTick, enabled ? Environment.TickCount64 : -DrrCacheTtlMilliseconds);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static (string FileName, string Arguments, bool IsUwp)? ResolveNvidiaControlPanelLaunchTarget(
        string? classicExePath = null,
        string? localAppDataPackagesDir = null)
    {
        try
        {
            string exePath = classicExePath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NVIDIA Corporation", "Control Panel Client", "nvcplui.exe");
            if (File.Exists(exePath))
                return (exePath, string.Empty, false);

            string packagesDir = localAppDataPackagesDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages");
            if (Directory.Exists(packagesDir))
            {
                string? pkgDir = Directory.EnumerateDirectories(packagesDir, "NVIDIACorp.NVIDIAControlPanel_*")
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(pkgDir))
                {
                    string family = Path.GetFileName(pkgDir);
                    return ("explorer.exe", $"shell:AppsFolder\\{family}!NVIDIACorp.NVIDIAControlPanel", true);
                }
            }

            if (HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
                return ("explorer.exe", @"shell:AppsFolder\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel", true);
        }
        catch { }

        return null;
    }

    internal static bool OpenNvidiaControlPanel(Action<string>? notify = null)
    {
        if (!HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
        {
            notify?.Invoke(L.T(
                "На этом ноутбуке нет дискретной видеокарты NVIDIA.",
                "This laptop does not have a discrete NVIDIA GPU.",
                "此笔记本未配备 NVIDIA 独立显卡。"));
            return false;
        }

        if (!IsDgpuEnabled(bypassCache: true))
        {
            notify?.Invoke(L.T(
                "Дискретная видеокарта NVIDIA отключена в BIOS — включите её, чтобы открыть Панель NVIDIA.",
                "Discrete NVIDIA GPU is disabled in BIOS — enable it first to open NVIDIA Control Panel.",
                "NVIDIA 独立显卡当前已在 BIOS 中禁用，请先开启后再打开控制面板。"));
            return false;
        }

        var target = ResolveNvidiaControlPanelLaunchTarget();
        if (target is null)
        {
            notify?.Invoke(L.T(
                "Панель управления NVIDIA не найдена в системе.",
                "NVIDIA Control Panel was not found on this PC.",
                "系统中未找到 NVIDIA 控制面板。"));
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(target.Value.FileName, target.Value.Arguments)
            {
                UseShellExecute = true
            };
            using var _ = Process.Start(psi);
            notify?.Invoke(L.T(
                "Панель NVIDIA открыта → «Параметры 3D → Управление режимом дисплея» (Optimus / Автовыбор / Только ГП NVIDIA).",
                "NVIDIA Control Panel opened → \"3D Settings → Manage Display Mode\" (Optimus / Automatic Select / NVIDIA GPU only).",
                "NVIDIA 控制面板已打开 →“3D 设置 → 管理显示模式”（Optimus / 自动选择 / 仅 NVIDIA GPU）。"));
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to launch NVIDIA Control Panel", ex);
            notify?.Invoke(L.T(
                $"Не удалось открыть Панель NVIDIA: {ex.Message}",
                $"Failed to open NVIDIA Control Panel: {ex.Message}",
                $"无法打开 NVIDIA 控制面板：{ex.Message}"));
            return false;
        }
    }

    internal static void ShowNvidiaDisplayModesGuide(IWin32Window? owner = null, Action<string>? notify = null)
    {
        using var form = new Form
        {
            Text = L.T(
                "Режимы видеокарты: Optimus / Advanced Optimus / Только dGPU",
                "GPU Display Modes: Optimus / Advanced Optimus / dGPU Only",
                "显卡显示模式：Optimus / Advanced Optimus / 独显直连"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false,
            TopMost = true
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 660, 560);
        form.MinimumSize = ThemePalette.ScaleSize(form, 520, 400);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var outer = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var introLbl = new Label
        {
            Text = L.T(
                "MagicTray умеет полностью отключать dGPU через BIOS (Гибридный режим ↔ Только iGPU). А переключение аппаратного MUX / Advanced Optimus («Выделенная видеокарта» / «Только ГП NVIDIA») выполняется напрямую драйвером в Панели управления NVIDIA → «Управление режимом дисплея» (NVIDIA закрыла прямой вызов этой функции в публичном NVAPI SDK).",
                "MagicTray toggles dGPU power via BIOS (Hybrid mode ↔ iGPU-only). Hardware MUX / Advanced Optimus display routing («NVIDIA GPU only») is switched by NVIDIA's driver in NVIDIA Control Panel → \"Manage Display Mode\" (NVIDIA restricts programmatic switching in public NVAPI SDK).",
                "MagicTray 支持通过 BIOS 直接硬开关独显（混合模式 ↔ 仅核显）。而硬件 MUX / Advanced Optimus 显示通道切换（仅 NVIDIA GPU / 独显直连）由于 NVIDIA 公共 SDK 限制，需在 NVIDIA 控制面板 →“管理显示模式”中设置。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 620), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        outer.Controls.Add(introLbl, 0, 0);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.None };
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };
        scroll.Controls.Add(stack);
        outer.Controls.Add(scroll, 0, 1);

        int cardW = ThemePalette.Scale(form, 608);
        void AddModeCard(string title, string badgeTag, string summary, string pros, string cons)
        {
            var card = new Panel
            {
                Tag = "card",
                Width = cardW,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(form, 12, 9, 12, 9),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            var box = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Tag = "card",
                Dock = DockStyle.Fill
            };
            int textW = cardW - ThemePalette.Scale(form, 26);
            box.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = badgeTag,
                AutoSize = true,
                MaximumSize = new Size(textW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 3)
            });
            box.Controls.Add(new Label
            {
                Text = $"{summary}\n{pros}\n{cons}",
                AutoSize = true,
                MaximumSize = new Size(textW, 0),
                Margin = new Padding(0)
            });
            card.Controls.Add(box);
            stack.Controls.Add(card);
        }

        AddModeCard(
            L.T("1. Только встроенная графика iGPU (отключение dGPU в MagicTray)",
                "1. iGPU Only (disable dGPU in MagicTray)",
                "1. 仅核显模式（在 MagicTray 中关闭独显）"),
            "accent",
            L.T("Зачем: максимальная тишина и время работы от батареи (работает на всех ноутбуках HONOR с dGPU).",
                "Purpose: maximum battery life and quiet cooling (supported on all HONOR dGPU laptops).",
                "用途：最长续航与极低发热噪音（支持所有带独显的 HONOR 机型）。"),
            L.T("✓ Плюсы: +2–4 часа автономности, −10…15 Вт лишнего тепла в простое, вентиляторы чаще молчат.",
                "✓ Pros: +2–4h battery runtime, −10…15 W idle heat, silent fans.",
                "✓ 优点：续航增加 2–4 小时、空闲功耗降低 10–15 W、风扇更安静。"),
            L.T("✕ Минусы: игры и CUDA/рендер работают только на встроенной графике до обратного включения dGPU.",
                "✕ Cons: 3D games and CUDA/rendering rely on iGPU until dGPU is re-enabled.",
                "✕ 缺点：开启前无法使用 RTX 运行大型游戏或 CUDA 加速。"));

        AddModeCard(
            L.T("2. Optimus (Гибридный режим — вывод через iGPU)",
                "2. Optimus (Hybrid — frames pass through iGPU)",
                "2. Optimus 混合模式（独显渲染、核显输出）"),
            "foreground",
            L.T("Зачем: совместимый режим без переключения матрицы (работает на ЛЮБОМ ноутбуке с dGPU, даже без MUX).",
                "Purpose: universal hybrid mode without display switching (works on ALL dGPU laptops, even without MUX).",
                "用途：通用混合输出，无需切换显示通路（支持所有独显本）。"),
            L.T("✓ Плюсы: хорошая автономность в простых задачах, нет моргания экрана при запуске игр.",
                "✓ Pros: good battery life at idle, zero screen blink when games launch.",
                "✓ 优点：日常省电、启动游戏时屏幕不黑屏闪烁。"),
            L.T("✕ Минусы: кадры RTX копируются через iGPU → −5…15% FPS в киберспортивных играх, чуть выше задержка ввода, на встроенном экране нет G-SYNC.",
                "✕ Cons: RTX frames copy through iGPU → −5…15% FPS overhead in esports games, slightly higher latency, no internal G-SYNC.",
                "✕ 缺点：帧数据需经核显转发 → 高帧率游戏性能损失 5–15%，延迟略高，内屏不支持 G-SYNC。"));

        AddModeCard(
            L.T("3. Автовыбор / Advanced Optimus (Dynamic Display Switch) — если есть аппаратный MUX",
                "3. Automatic Select / Advanced Optimus (DDS) — requires hardware MUX",
                "3. 自动选择 / Advanced Optimus — 需硬件 MUX 支持"),
            "success",
            L.T("Зачем: золотая середина на поддерживаемых ноутбуках — драйвер сам переключает экран на RTX при старте игры без перезагрузки.",
                "Purpose: best all-around mode on MUX laptops — dynamically switches panel directly to RTX when gaming without reboot.",
                "用途：支持硬件 MUX 机型的最佳自动方案 — 启动游戏时免重启无缝切换独显直连。"),
            L.T("✓ Плюсы: полный FPS и низкая задержка в играх, работает G-SYNC на матрице, в браузере/работе экономит заряд через iGPU.",
                "✓ Pros: full direct FPS & low latency in games + internal G-SYNC, yet saves battery on desktop via iGPU.",
                "✓ 优点：游戏时获得满血帧率与低延迟 + 内屏 G-SYNC，日常桌面切回核显省电。"),
            L.T("✕ Минусы: моргание экрана ~0.5–1 сек при старте/выходе из игры; некоторые оверлеи и браузеры могут блокировать автопереключение.",
                "✕ Cons: brief 0.5–1 s screen freeze/blink on transition; some overlays or hardware-accelerated apps can block auto-switch.",
                "✕ 缺点：进出游戏时屏幕短暂闪烁约 0.5–1 秒；部分后台程序或浮窗可能阻止自动切换。"));

        AddModeCard(
            L.T("4. Только ГП NVIDIA («Выделенная видеокарта» / прямой MUX) — если есть аппаратный MUX",
                "4. NVIDIA GPU Only (Direct MUX) — requires hardware MUX",
                "4. 仅 NVIDIA GPU（硬件独显直连）— 需硬件 MUX 支持"),
            "warning",
            L.T("Зачем: встроенный экран жёстко подключён напрямую к дискретной видеокарте NVIDIA (без посредника iGPU).",
                "Purpose: permanently wires the built-in panel straight to NVIDIA RTX (bypassing iGPU completely).",
                "用途：内置屏幕全程直连 NVIDIA 独显，完全绕过核显。"),
            L.T("✓ Плюсы: максимальный стабильный FPS и минимальный Input Lag, всегда активен G-SYNC и все настройки цвета NVIDIA, нет морганий при запуске игр.",
                "✓ Pros: peak FPS, lowest input lag, always-on G-SYNC & NVIDIA color controls, zero switch flicker.",
                "✓ 优点：极限帧率与最低输入延迟、全程支持 G-SYNC 与 NVIDIA 色彩控制、进游戏无切换闪烁。"),
            L.T("✕ Минусы: автономность от батареи падает на 40–60%, выше нагрев и шум вентиляторов даже в простое (RTX не засыпает в D3).",
                "✕ Cons: battery runtime drops by 40–60%, higher idle heat and fan noise (RTX stays awake instead of D3 sleep).",
                "✕ 缺点：电池续航下降 40–60%，日常待机发热与风扇噪音明显增加（独显无法休眠）。"));

        AddModeCard(
            L.T("Важно про внешние мониторы",
                "Important note on external monitors",
                "关于外接显示器的说明"),
            "muted",
            L.T("На части моделей (например, HONOR MagicBook Pro 16) физические порты HDMI / Type-C разведены к iGPU, а на других — к RTX. Поэтому режим Advanced Optimus / «Только ГП NVIDIA» даёт максимальный эффект прежде всего на встроенном экране ноутбука.",
                "Depending on laptop board wiring (e.g. HONOR MagicBook Pro 16), HDMI/USB-C ports may route through iGPU rather than RTX. Advanced Optimus / \"NVIDIA GPU only\" primarily accelerates the built-in display.",
                "根据主板走线设计（如部分 MagicBook Pro 16 机型），外接 HDMI/Type-C 可能连接至核显，因此“独显直连 / Advanced Optimus”主要提升笔记本内置屏幕性能。"),
            L.T("Совет: в пункте «Управление режимом дисплея» в Панели NVIDIA вы сразу увидите, поддерживает ли ваш ноутбук Advanced Optimus (доступен «Автовыбор» / «Только ГП NVIDIA») или работает только через Optimus.",
                "Tip: opening \"Manage Display Mode\" in NVIDIA Control Panel immediately reveals whether your hardware exposes Advanced Optimus / \"NVIDIA GPU only\" or Optimus only.",
                "提示：打开 NVIDIA 控制面板中的“管理显示模式”，可立即确认当前机型是否支持“自动选择”与“仅 NVIDIA GPU”。"),
            "");

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.Cancel
        };
        var btnOpenPanel = new Button
        {
            Text = L.T("Открыть Панель NVIDIA…", "Open NVIDIA Control Panel…", "打开 NVIDIA 控制面板…"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = ThemePalette.ScalePadding(form, 8, 0, 0, 0)
        };
        btnOpenPanel.Click += (_, _) => OpenNvidiaControlPanel(notify);
        footer.Controls.AddRange([btnClose, btnOpenPanel]);
        outer.Controls.Add(footer, 0, 2);

        form.Controls.Add(outer);
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);

        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    internal static string GetNvidiaServiceDiagnosticStatus()
    {
        try
        {
            const uint ScManagerConnect = 0x0001;
            const uint ServiceQueryStatus = 0x0004;

            IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == 5 ? "AccessDenied" : "Unavailable";

            try
            {
                IntPtr svc = OpenServiceW(scm, "NVDisplay.ContainerLocalSystem", ServiceQueryStatus);
                if (svc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    return err switch
                    {
                        1060 => "NotInstalled",
                        5 => "AccessDenied",
                        _ => "Unavailable"
                    };
                }

                try
                {
                    var st = new ServiceStatusWin32();
                    if (!QueryServiceStatus(svc, ref st))
                        return "Unavailable";

                    return st.dwCurrentState switch
                    {
                        1 => "Stopped",
                        2 => "StartPending",
                        3 => "StopPending",
                        4 => "Running",
                        5 => "ContinuePending",
                        6 => "PausePending",
                        7 => "Paused",
                        _ => $"State({st.dwCurrentState})"
                    };
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        }
        catch
        {
            return "Unavailable";
        }
    }
}