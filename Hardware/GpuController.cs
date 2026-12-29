// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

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
        => AppSettingsStore.GetBool(valueName, defaultValue);

    private static void WriteAppBoolFlag(string valueName, bool value)
        => AppSettingsStore.SetBool(valueName, value);

    private static int ReadAppIntFlag(string valueName, int defaultValue)
        => AppSettingsStore.GetInt(valueName, defaultValue);

    private static void WriteAppIntFlag(string valueName, int value)
        => AppSettingsStore.SetInt(valueName, value);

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

    public static bool AutoPowerPauseRemoteWork
    {
        get => ReadAppBoolFlag("AutoPowerPauseRemoteWork", false);
        set => WriteAppBoolFlag("AutoPowerPauseRemoteWork", value);
    }

    public static bool AutoPowerEnableEnergySaver
    {
        get => ReadAppBoolFlag("AutoPowerEnableEnergySaver", true);
        set => WriteAppBoolFlag("AutoPowerEnableEnergySaver", value);
    }

    public static bool AutoPowerPauseKeepAwake
    {
        get => ReadAppBoolFlag("AutoPowerPauseKeepAwake", true);
        set => WriteAppBoolFlag("AutoPowerPauseKeepAwake", value);
    }

    public static bool AutoPowerSleepBackpackGuard
    {
        get => ReadAppBoolFlag("AutoPowerSleepBackpackGuard", true);
        set => WriteAppBoolFlag("AutoPowerSleepBackpackGuard", value);
    }

    public static bool AutoPowerDeepBusSleep
    {
        get => ReadAppBoolFlag("AutoPowerDeepBusSleep", false);
        set => WriteAppBoolFlag("AutoPowerDeepBusSleep", value);
    }

    public static bool AutoPowerPauseHwinfoExport
    {
        get => ReadAppBoolFlag("AutoPowerPauseHwinfoExport", true);
        set => WriteAppBoolFlag("AutoPowerPauseHwinfoExport", value);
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
        get => AppSettingsStore.GetUInt("ScreenshotHkMod", 0);
        private set => AppSettingsStore.SetInt("ScreenshotHkMod", unchecked((int)value));
    }

    public static uint ScreenshotHotkeyKey
    {
        get => AppSettingsStore.GetUInt("ScreenshotHkKey", 0);
        private set => AppSettingsStore.SetInt("ScreenshotHkKey", unchecked((int)value));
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
    private static int _dgpuStatePrimed;
    private static int _dgpuStateRefreshInFlight;
    private const int DgpuStateCacheMilliseconds = 4000;
    private static bool _cachedDgpuProblemPresent;
    private static uint _cachedDgpuProblemCode;
    private static long _cachedDgpuProblemTick;
    private static int _dgpuProblemRefreshInFlight;
    private const long DgpuProblemCacheTtlMs = 30_000;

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
        Volatile.Write(ref _dgpuStatePrimed, 0);
        Volatile.Write(ref _cachedDgpuStateTick, -10_000);
    }

    internal static void PrimeDgpuStateCache(bool enabled)
    {
        _cachedDgpuState = enabled ? DgpuPowerState.Active : DgpuPowerState.Disabled;
        Volatile.Write(ref _dgpuStatePrimed, 1);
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

    /// <summary>Пассивно определяет состояние питания dGPU без пробуждения карты.</summary>
    internal static DgpuPowerState GetDgpuPowerState(bool bypassCache = false)
    {
        if (!HasDiscreteGpu())
            return DgpuPowerState.NotPresent;

        long now = Environment.TickCount64;
        if (!bypassCache && now - Volatile.Read(ref _cachedDgpuStateTick) < DgpuStateCacheMilliseconds)
            return _cachedDgpuState;

        // Stale-while-revalidate: never block the UI thread on SetupDi when a prior sample exists.
        if (!bypassCache && Volatile.Read(ref _dgpuStatePrimed) != 0)
        {
            TriggerAsyncDgpuPowerStateRefresh();
            return _cachedDgpuState;
        }

        var result = QueryDgpuPowerStatePassive();
        _cachedDgpuState = result;
        Volatile.Write(ref _dgpuStatePrimed, 1);
        Volatile.Write(ref _cachedDgpuStateTick, now);
        return result;
    }

    private static void TriggerAsyncDgpuPowerStateRefresh()
    {
        if (Interlocked.CompareExchange(ref _dgpuStateRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                var result = QueryDgpuPowerStatePassive();
                _cachedDgpuState = result;
                Volatile.Write(ref _dgpuStatePrimed, 1);
                Volatile.Write(ref _cachedDgpuStateTick, Environment.TickCount64);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _dgpuStateRefreshInFlight, 0);
            }
        });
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
        _ => L.T($"Код {problemCode} — ошибка устройства в Диспетчере устройств", $"Code {problemCode} — error in Device Manager", $"代码 {problemCode} — 设备管理器错误")
    };

    internal static void InvalidateDiscreteGpuProblemCache()
    {
        Interlocked.Exchange(ref _cachedDgpuProblemTick, 0);
    }

    /// <summary>Возвращает кэшированный код ошибки dGPU без блокировки UI-потока; обновляет в фоне по TTL.</summary>
    internal static bool GetCachedDiscreteGpuProblemCode(out uint problemCode)
    {
        long now = Environment.TickCount64;
        long cachedAt = Volatile.Read(ref _cachedDgpuProblemTick);
        if ((cachedAt == 0 || now - cachedAt >= DgpuProblemCacheTtlMs)
            && Interlocked.CompareExchange(ref _dgpuProblemRefreshInFlight, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    bool found = TryGetDiscreteGpuProblemCode(out uint code);
                    _cachedDgpuProblemPresent = found;
                    _cachedDgpuProblemCode = found ? code : 0;
                    Volatile.Write(ref _cachedDgpuProblemTick, Environment.TickCount64 == 0 ? 1 : Environment.TickCount64);
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _dgpuProblemRefreshInFlight, 0);
                }
            });
        }
        problemCode = _cachedDgpuProblemCode;
        return _cachedDgpuProblemPresent;
    }

    /// <summary>Пассивно считывает код ошибки устройства dGPU без пробуждения карты.</summary>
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

    /// <summary>Возвращает true, если dGPU спит, отключена или неактивна.</summary>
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

    internal static Func<bool>? HasActiveIntegratedGpuOverrideForTest;
    internal static Func<bool>? HasMonitorOnNvidiaOverrideForTest;
    internal static Action<bool, bool>? ControlNvidiaServiceScmOverrideForTest;

    internal readonly record struct CpuPowerAuditState(
        Guid? ActiveSchemeGuid,
        int? BoostMode,
        int? MaxThrottlePercent,
        int? MaxFreqMhz,
        int? MaxFreq1Mhz = null,
        int? PerfEppPercent = null,
        IntegratedGpuPowerMode? IgpuPowerMode = null);

    internal static bool ShouldReapplyManualDgpuDisableOnStartup(
        bool manualDgpuDisabled,
        bool hasDiscreteGpu,
        bool dgpuCurrentlyEnabled,
        bool hasMonitorOnNvidia,
        bool hunterActive,
        int active3DAppsCount,
        bool hasActiveIntegratedGpu = true)
        => manualDgpuDisabled
            && hasDiscreteGpu
            && dgpuCurrentlyEnabled
            && hasActiveIntegratedGpu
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
            using var cts = new CancellationTokenSource(3000);
            string output;
            try
            {
                var readTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                var waitTask = proc.WaitForExitAsync(cts.Token);
                output = readTask.GetAwaiter().GetResult();
                waitTask.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                return [];
            }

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

    private static readonly Lock DgpuSwitchLock = new();

    internal static bool ResolveHasMonitorOnNvidiaFailClosed(
        bool enumSucceeded,
        bool enumFoundNvidia,
        bool displayConfigSucceeded,
        bool displayConfigFoundNvidia)
    {
        if (enumFoundNvidia || displayConfigFoundNvidia)
            return true;
        // Fail-closed: if neither display enumeration API could verify active outputs,
        // assume NVIDIA may be driving a display and block dGPU shutdown.
        if (!enumSucceeded && !displayConfigSucceeded)
            return true;
        return false;
    }

    private static unsafe bool TryCheckActiveDisplayOnNvidiaViaDisplayConfig(out bool hasNvidiaPath)
    {
        hasNvidiaPath = false;
        if (!TryQueryActiveDisplayPaths(out var paths, out _, out _))
            return false;

        var checkedAdapters = new HashSet<(uint Low, int High)>();
        bool anyAdapterResolved = false;
        for (int i = 0; i < paths.Length; i++)
        {
            var adapterId = paths[i].targetInfo.adapterId;
            if (!checkedAdapters.Add((adapterId.LowPart, adapterId.HighPart)))
                continue;

            try
            {
                var req = new DisplayConfigAdapterName
                {
                    header = new DisplayConfigDeviceInfoHeader
                    {
                        type = DisplayConfigDeviceInfoGetAdapterName,
                        size = sizeof(DisplayConfigAdapterName),
                        adapterId = adapterId,
                        id = 0
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref req) == 0)
                {
                    anyAdapterResolved = true;
                    string path = new string(req.adapterDevicePath);
                    if (path.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    {
                        hasNvidiaPath = true;
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        return anyAdapterResolved;
    }

    public static bool HasMonitorOnNvidia()
    {
        if (HasMonitorOnNvidiaOverrideForTest is { } ov)
            return ov();

        bool enumSucceeded = false;
        bool enumFoundNvidia = false;
        try
        {
            uint count = 0;
            for (uint i = 0; ; i++)
            {
                var dev = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, i, ref dev, 0))
                    break;

                count++;
                if (IsNvidiaDisplayAdapter(dev.StateFlags, dev.DeviceID, dev.DeviceString))
                {
                    enumFoundNvidia = true;
                    return true;
                }
            }
            enumSucceeded = count > 0;
        }
        catch
        {
            enumSucceeded = false;
        }

        bool configSucceeded = TryCheckActiveDisplayOnNvidiaViaDisplayConfig(out bool configFoundNvidia);
        return ResolveHasMonitorOnNvidiaFailClosed(enumSucceeded, enumFoundNvidia, configSucceeded, configFoundNvidia);
    }

    internal static bool IsActiveIntegratedDisplayAdapter(uint stateFlags, string? deviceId, string? deviceString)
    {
        const uint DisplayDeviceAttachedToDesktop = 0x00000001;
        const uint DisplayDeviceMirroringDriver = 0x00000008;

        if ((stateFlags & DisplayDeviceAttachedToDesktop) == 0
            || (stateFlags & DisplayDeviceMirroringDriver) != 0)
            return false;

        string id = deviceId ?? string.Empty;
        string desc = deviceString ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(desc))
            return false;

        if (id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return false;

        if (id.Contains("VEN_1414", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("BasicDisplay", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("WARP", StringComparison.OrdinalIgnoreCase))
            return false;

        return desc.Contains("Intel", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Adreno", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VEN_5143", StringComparison.OrdinalIgnoreCase)
            || id.Contains("QCOM", StringComparison.OrdinalIgnoreCase)
            || id.Contains(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasActiveIntegratedGpu()
    {
        if (HasActiveIntegratedGpuOverrideForTest is { } ov)
            return ov();
        return TryFindActiveIntegratedDisplayGdiName() is not null;
    }

    internal static string GetNoActiveIntegratedGpuReason() => L.T(
        "Нельзя отключить dGPU: не обнаружена активная встроенная графика (iGPU). Отключение приведёт к чёрному экрану.",
        "Cannot disable dGPU: no active integrated GPU (iGPU) detected. Disabling would cause a black screen.",
        "无法关闭独立显卡：未检测到活动的集成显卡 (iGPU)，关闭将导致黑屏。");

    internal static IReadOnlyList<string> EnumerateActiveDisplayAdapterDescriptions()
    {
        const uint DisplayDeviceAttachedToDesktop = 0x00000001;
        const uint DisplayDeviceMirroringDriver = 0x00000008;
        var list = new List<string>();
        try
        {
            for (uint i = 0; ; i++)
            {
                var dev = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, i, ref dev, 0))
                    break;

                if ((dev.StateFlags & DisplayDeviceAttachedToDesktop) == 0
                    || (dev.StateFlags & DisplayDeviceMirroringDriver) != 0)
                    continue;

                string entry = $"{dev.DeviceString ?? string.Empty} {dev.DeviceID ?? string.Empty}".Trim();
                if (!string.IsNullOrWhiteSpace(entry))
                    list.Add(entry);
            }
        }
        catch { }
        return list;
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
        if (ControlNvidiaServiceScmOverrideForTest is { } ov)
        {
            ov(start, restartIfRunning);
            return;
        }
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
        lock (DgpuSwitchLock)
        {
            DiagnosticsService.PauseNvmlForDisplayChange(3500);
            // Drain barrier: wait for any in-flight NVML sample to finish before touching the NVIDIA service or WMI.
            lock (DiagnosticsService.NvmlGate) { }
            return SetDgpuStateDirectLocked(enable);
        }
    }

    private static bool SetDgpuStateDirectLocked(bool enable)
    {
        InvalidateDgpuStateCache();
        if (enable && IsDgpuEnabled(bypassCache: true)) return true;
        if (!enable && !HasActiveIntegratedGpu())
        {
            AppLog.Info("SetDgpuStateDirect(false): skipped (no active integrated GPU)");
            string msg = GetNoActiveIntegratedGpuReason();
            if (UiInvoke != null) UiInvoke(() => NotifyCallback?.Invoke(msg));
            else NotifyCallback?.Invoke(msg);
            return false;
        }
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
            HonorBiosPowerMode stepDownMode;
            if (isFiveMode)
            {
                stepDownMode = HonorBiosPowerMode.Smart;
                byte smartCode = BiosPowerModeController.ToRawCode(stepDownMode, true);
                BiosPowerModeController.TrySetRawMode(smartCode);
            }
            else
            {
                stepDownMode = PerformanceModePolicy.CanEnable(out _)
                    ? HonorBiosPowerMode.Performance
                    : HonorBiosPowerMode.Smart;
                byte stepCode = BiosPowerModeController.ToRawCode(stepDownMode, false);
                BiosPowerModeController.TrySetRawMode(stepCode);
            }
            string targetLabel = stepDownMode == HonorBiosPowerMode.Performance
                ? L.T("Производительный", "Performance", "性能模式")
                : L.T("Умный", "Smart", "智能模式");
            string stepMsg = L.T(
                $"Режим HUNTER отключён (переведён в «{targetLabel}»), так как выключена дискретная видеокарта",
                $"HUNTER mode stepped down to {targetLabel} because the discrete GPU was disabled",
                $"由于独立显卡已关闭，HUNTER 模式已切换为{targetLabel}");
            if (UiInvoke != null) UiInvoke(() => NotifyCallback?.Invoke(stepMsg));
            else NotifyCallback?.Invoke(stepMsg);
        }

        try
        {
            if (!enable)
            {
                if (GpuOverclockController.LastKnownClockLimitMhz > 0)
                {
                    if (IsDgpuSleeping(bypassCache: true))
                    {
                        GpuOverclockController.MarkPendingClockLimitResetOnWake();
                    }
                    else
                    {
                        try { GpuOverclockController.TrySetGpuClockLimitDirect(0, out _); }
                        catch { }
                    }
                }
                ControlNvidiaServiceScm(start: false);
            }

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
                bool stillActive = true;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    Thread.Sleep(250);
                    InvalidateDgpuStateCache();
                    if (!IsDgpuEnabled(bypassCache: true))
                    {
                        stillActive = false;
                        break;
                    }
                }
                if (stillActive)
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
        "F12" => 1,  // Системные «Ножницы» (выделение области экрана)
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
            object? raw = AppSettingsStore.GetValue($"FnKey_{keyTag}_Action", null);
            return ResolveFnKeyAction(keyTag, raw);
        }
        catch
        {
            return GetDefaultFnKeyAction(keyTag);
        }
    }

    public static string GetFnKeyExePath(string keyTag)
        => AppSettingsStore.GetString($"FnKey_{keyTag}_Exe", "") ?? "";

    internal const int FnCustomActionSentinel = 100;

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
        => AppSettingsStore.GetString($"FnKey_{keyTag}_CustomId", null);

    public static void SetFnKeyConfig(string keyTag, int action, string exePath)
    {
        AppSettingsStore.SetInt($"FnKey_{keyTag}_Action", action);
        AppSettingsStore.SetString($"FnKey_{keyTag}_Exe", exePath ?? "");
        if (action != FnCustomActionSentinel)
            AppSettingsStore.DeleteValue($"FnKey_{keyTag}_CustomId");
    }

    internal static void SetFnKeyCustomAction(string keyTag, string? actionId, string? exePath = null)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            AppSettingsStore.SetInt($"FnKey_{keyTag}_Action", 0);
            AppSettingsStore.DeleteValue($"FnKey_{keyTag}_CustomId");
            AppSettingsStore.SetString($"FnKey_{keyTag}_Exe", "");
            return;
        }
        AppSettingsStore.SetInt($"FnKey_{keyTag}_Action", FnCustomActionSentinel);
        AppSettingsStore.SetString($"FnKey_{keyTag}_CustomId", actionId);
        AppSettingsStore.SetString($"FnKey_{keyTag}_Exe", exePath ?? "");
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
                            // Выдерживаем паузу после нажатия перед отключением экрана.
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
        /// <summary>Стандартный буст.</summary>
        Enabled = 0,
        /// <summary>Игровой лимит частоты.</summary>
        GamingCap = 1,
        /// <summary>Эффективный режим буста.</summary>
        Efficient = 2,
        /// <summary>Буст отключён.</summary>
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

    internal static readonly Guid SubProcessorGuid = new("54533251-82be-4824-96c1-47b60b740d00");
    internal static readonly Guid PerfBoostModeGuid = new("be337238-0d82-4146-a960-4f3749d470c7");
    internal static readonly Guid ProcFreqMaxGuid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    internal static readonly Guid ProcFreqMax1Guid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e101");
    internal static readonly Guid ProcFreqMax2Guid = new("75b0ae3f-bce0-45a7-8c89-c9611c25e102");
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
    private static readonly Guid SubEnergySaverGuid = new("de830923-a562-41af-a086-e3a2c6bad2da");
    private static readonly Guid EnergySaverThresholdGuid = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
    private static readonly Guid SubSleepGuid = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid RtcWakeGuid = new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
    private static readonly Guid HibernateIdleGuid = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    private static readonly Guid SubUsbGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspendGuid = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    internal const int BatterySaverHibernateTargetSeconds = 2700;

    // Параметры встроенной графики Intel
    private static readonly Guid SubIntelGraphicsGuid = new("44f3beca-a7c0-460e-9df2-bb8b99e0cba6");
    private static readonly Guid IntelGraphicsPlanGuid = new("3619c3f2-afb2-4afc-b0e9-e7fef372de36");

    // Параметры встроенной графики AMD
    private static readonly Guid SubSwitchableGraphicsGuid = new("e276e160-7cb0-43c6-b20b-73f5dce39954");
    private static readonly Guid SwitchableGraphicsSettingGuid = new("a1662ab2-9d34-4e53-ba8b-2639b9e20857");

    // Адаптивная яркость Windows
    private static readonly Guid SubVideoGuid = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid AdaptBrightGuid = new("fbd9aa66-9553-4097-ba44-ed6e9d65eab8");

    // Режимы питания Windows 11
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

    [DllImport("powrprof.dll", EntryPoint = "PowerGetActualOverlayScheme")]
    private static extern uint PowerGetActualOverlaySchemeNative(out Guid actualOverlayGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    internal interface IPowerPlanBackend
    {
        Guid? GetActiveScheme();
        bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value);
        bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value);
        uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting);
        uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting);
        bool SetActiveScheme(Guid scheme);
        Guid? GetActiveOverlayScheme() => null;
        bool SetActiveOverlayScheme(Guid overlayGuid) => false;
    }

    private sealed class NativePowerPlanBackend : IPowerPlanBackend
    {
        public Guid? GetActiveScheme()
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

        public bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value)
            => PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value) == 0;

        public bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value)
            => PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value) == 0;

        public uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting)
            => PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out uint val) == 0 ? val : null;

        public uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting)
            => PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out uint val) == 0 ? val : null;

        public bool SetActiveScheme(Guid scheme)
            => PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

        public Guid? GetActiveOverlayScheme()
        {
            try
            {
                return PowerGetActualOverlaySchemeNative(out Guid overlay) == 0 ? overlay : null;
            }
            catch
            {
                return null;
            }
        }

        public bool SetActiveOverlayScheme(Guid overlayGuid)
        {
            try
            {
                return PowerSetActiveOverlaySchemeNative(ref overlayGuid) == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    private static readonly IPowerPlanBackend DefaultPowerPlanBackend = new NativePowerPlanBackend();
    internal static IPowerPlanBackend? PowerPlanBackendOverrideForTest { get; set; }
    private static IPowerPlanBackend PowerPlanBackend => PowerPlanBackendOverrideForTest ?? DefaultPowerPlanBackend;

    public static Action<string>? NotifyCallback;

    internal static CpuTurboMode TurboBoostMode
    {
        get
        {
            try
            {
                if (AppSettingsStore.GetValue("CpuTurboMode") is { } raw)
                {
                    int val = Convert.ToInt32(raw);
                    if (Enum.IsDefined(typeof(CpuTurboMode), val))
                        return (CpuTurboMode)val;
                }
                // Миграция со старого бинарного флага TurboBoostDisabled.
                return AppSettingsStore.GetInt("TurboBoostDisabled", 0) == 1
                    ? CpuTurboMode.Disabled
                    : CpuTurboMode.Enabled;
            }
            catch { return CpuTurboMode.Enabled; }
        }
        set
        {
            AppSettingsStore.SetInt("CpuTurboMode", (int)value);
            AppSettingsStore.SetInt("TurboBoostDisabled", value == CpuTurboMode.Disabled ? 1 : 0);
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

    internal static void SetSessionOverrides(
        CpuTurboMode? turbo,
        int? maxFreqMhz,
        IntegratedGpuPowerMode? igpu)
    {
        _activeSessionTurboMode = turbo;
        _activeSessionCpuMaxFreqMhz = maxFreqMhz;
        _activeSessionIgpuMode = igpu;
    }

    internal static void ClearSessionOverrides()
    {
        _activeSessionTurboMode = null;
        _activeSessionCpuMaxFreqMhz = null;
        _activeSessionIgpuMode = null;
    }

    internal static void ClearSessionIgpuOverride() => _activeSessionIgpuMode = null;

    internal static void SetSessionOverridesForTest(
        CpuTurboMode? turbo,
        int? maxFreqMhz,
        IntegratedGpuPowerMode? igpu)
        => SetSessionOverrides(turbo, maxFreqMhz, igpu);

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

        if (PowerPlanBackendOverrideForTest is not null)
            return;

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

    internal static CpuTurboMode? ClassifyTurboBoostMode(int? boostMode, int? procFreqMaxMhz, int? procFreqMax1Mhz = null)
    {
        if (!boostMode.HasValue)
            return null;
        if (boostMode.Value == 0)
            return CpuTurboMode.Disabled;
        int effectiveCap = Math.Max(procFreqMaxMhz ?? 0, procFreqMax1Mhz ?? 0);
        return boostMode.Value switch
        {
            3 or 4 or 6 => effectiveCap > 0 ? CpuTurboMode.GamingCap : CpuTurboMode.Efficient,
            1 or 2 or 5 => CpuTurboMode.Enabled,
            _ => null
        };
    }

    internal static CpuTurboMode? ReadActivePowerPlanTurboBoostMode(bool? onAc = null)
    {
        bool ac = onAc ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
        var state = ReadCpuPowerAuditState(ac);
        return ClassifyTurboBoostMode(state.BoostMode, state.MaxFreqMhz, state.MaxFreq1Mhz);
    }

    internal static IntegratedGpuPowerMode? ReadActiveIgpuPowerMode(bool onAc)
    {
        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is { } scheme)
            {
                uint? intelRaw = onAc
                    ? backend.ReadAcValue(scheme, SubIntelGraphicsGuid, IntelGraphicsPlanGuid)
                    : backend.ReadDcValue(scheme, SubIntelGraphicsGuid, IntelGraphicsPlanGuid);
                if (intelRaw is <= 2u)
                {
                    return intelRaw.Value switch
                    {
                        0u => IntegratedGpuPowerMode.MaxBattery,
                        2u => IntegratedGpuPowerMode.MaxPerformance,
                        _ => IntegratedGpuPowerMode.Balanced
                    };
                }

                uint? amdRaw = onAc
                    ? backend.ReadAcValue(scheme, SubSwitchableGraphicsGuid, SwitchableGraphicsSettingGuid)
                    : backend.ReadDcValue(scheme, SubSwitchableGraphicsGuid, SwitchableGraphicsSettingGuid);
                if (amdRaw is <= 3u)
                {
                    return amdRaw.Value switch
                    {
                        0u => IntegratedGpuPowerMode.MaxBattery,
                        3u => IntegratedGpuPowerMode.MaxPerformance,
                        _ => IntegratedGpuPowerMode.Balanced
                    };
                }
            }

            if (backend.GetActiveOverlayScheme() is { } overlay)
            {
                if (overlay == OverlayBestPowerEfficiencyGuid) return IntegratedGpuPowerMode.MaxBattery;
                if (overlay == OverlayBestPerformanceGuid) return IntegratedGpuPowerMode.MaxPerformance;
                if (overlay == OverlayBalancedGuid || overlay == Guid.Empty) return IntegratedGpuPowerMode.Balanced;
            }
        }
        catch { }
        return null;
    }

    internal static CpuPowerAuditState ReadCpuPowerAuditState(bool onAc)
    {
        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is not { } scheme)
                return default;

            int? ReadOne(Guid setting, uint maxValid)
            {
                uint? raw = onAc
                    ? backend.ReadAcValue(scheme, SubProcessorGuid, setting)
                    : backend.ReadDcValue(scheme, SubProcessorGuid, setting);
                return raw is { } val && val <= maxValid ? (int)val : null;
            }

            int? freq0 = ReadOne(ProcFreqMaxGuid, 20000u);
            int? freq1 = ReadOne(ProcFreqMax1Guid, 20000u);
            int? effectiveFreq = freq0 is > 0 ? freq0 : (freq1 is > 0 ? freq1 : freq0 ?? freq1);
            int? epp0 = ReadOne(PerfEppGuid, 100u);
            int? epp1 = ReadOne(PerfEpp1Guid, 100u);
            int? effectiveEpp = epp0 ?? epp1;

            return new CpuPowerAuditState(
                scheme,
                ReadOne(PerfBoostModeGuid, 6u),
                ReadOne(ProcThrottleMaxGuid, 100u),
                effectiveFreq,
                freq1,
                effectiveEpp,
                ReadActiveIgpuPowerMode(onAc));
        }
        catch
        {
            return default;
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

    private static bool TryWriteDcPowerSettings(params (Guid SubGroup, Guid Setting, uint Value)[] entries)
    {
        if (entries.Length == 0)
            return false;

        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                bool anyWritten = false;
                foreach (var entry in entries)
                {
                    var sub = entry.SubGroup;
                    var setting = entry.Setting;
                    if (PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, entry.Value) == 0)
                        anyWritten = true;
                }
                if (anyWritten)
                    _ = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                return anyWritten;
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

    internal static bool TryApplyBatteryEnergySaverDc(out int? previousThreshold)
    {
        previousThreshold = null;
        int? cur = ReadActivePowerPlanSetting(SubEnergySaverGuid, EnergySaverThresholdGuid, onAc: false, 0, 100);
        if (!cur.HasValue || cur.Value >= 100)
            return false;

        if (!TryWriteDcPowerSettings((SubEnergySaverGuid, EnergySaverThresholdGuid, 100u)))
            return false;

        previousThreshold = cur.Value;
        return true;
    }

    internal static bool RestoreBatteryEnergySaverDc(int previousThreshold)
        => TryWriteDcPowerSettings((SubEnergySaverGuid, EnergySaverThresholdGuid, (uint)Math.Clamp(previousThreshold, 0, 100)));

    internal static bool TryApplySleepBackpackGuardDc(out int? previousRtcWake, out int? previousHibernateIdleSec)
    {
        previousRtcWake = null;
        previousHibernateIdleSec = null;
        var writes = new List<(Guid SubGroup, Guid Setting, uint Value)>(2);

        int? curRtc = ReadActivePowerPlanSetting(SubSleepGuid, RtcWakeGuid, onAc: false, 0, 2);
        if (curRtc.HasValue && curRtc.Value != 0)
            writes.Add((SubSleepGuid, RtcWakeGuid, 0u));

        int? curHib = ReadActivePowerPlanSetting(SubSleepGuid, HibernateIdleGuid, onAc: false, 0, 86_400);
        if (curHib.HasValue && (curHib.Value == 0 || curHib.Value > BatterySaverHibernateTargetSeconds))
            writes.Add((SubSleepGuid, HibernateIdleGuid, (uint)BatterySaverHibernateTargetSeconds));

        if (writes.Count == 0)
            return false;

        if (!TryWriteDcPowerSettings([.. writes]))
            return false;

        if (curRtc.HasValue && curRtc.Value != 0)
            previousRtcWake = curRtc.Value;
        if (curHib.HasValue && (curHib.Value == 0 || curHib.Value > BatterySaverHibernateTargetSeconds))
            previousHibernateIdleSec = curHib.Value;
        return true;
    }

    internal static bool RestoreSleepBackpackGuardDc(int? previousRtcWake, int? previousHibernateIdleSec)
    {
        var writes = new List<(Guid SubGroup, Guid Setting, uint Value)>(2);
        if (previousRtcWake.HasValue)
            writes.Add((SubSleepGuid, RtcWakeGuid, (uint)Math.Clamp(previousRtcWake.Value, 0, 2)));
        if (previousHibernateIdleSec.HasValue)
            writes.Add((SubSleepGuid, HibernateIdleGuid, (uint)Math.Clamp(previousHibernateIdleSec.Value, 0, 86_400)));
        return writes.Count > 0 && TryWriteDcPowerSettings([.. writes]);
    }

    internal static bool TryApplyDeepBusSleepDc(out int? previousAspm, out int? previousUsbSuspend)
    {
        previousAspm = null;
        previousUsbSuspend = null;
        var writes = new List<(Guid SubGroup, Guid Setting, uint Value)>(2);

        int? curAspm = ReadActivePowerPlanSetting(SubPciExpressGuid, PcieAspmGuid, onAc: false, 0, 2);
        if (curAspm.HasValue && curAspm.Value != 2)
            writes.Add((SubPciExpressGuid, PcieAspmGuid, 2u));

        int? curUsb = ReadActivePowerPlanSetting(SubUsbGuid, UsbSelectiveSuspendGuid, onAc: false, 0, 1);
        if (curUsb.HasValue && curUsb.Value != 1)
            writes.Add((SubUsbGuid, UsbSelectiveSuspendGuid, 1u));

        if (writes.Count == 0)
            return false;

        if (!TryWriteDcPowerSettings([.. writes]))
            return false;

        if (curAspm.HasValue && curAspm.Value != 2)
            previousAspm = curAspm.Value;
        if (curUsb.HasValue && curUsb.Value != 1)
            previousUsbSuspend = curUsb.Value;
        return true;
    }

    internal static bool RestoreDeepBusSleepDc(int? previousAspm, int? previousUsbSuspend)
    {
        var writes = new List<(Guid SubGroup, Guid Setting, uint Value)>(2);
        if (previousAspm.HasValue)
            writes.Add((SubPciExpressGuid, PcieAspmGuid, (uint)Math.Clamp(previousAspm.Value, 0, 2)));
        if (previousUsbSuspend.HasValue)
            writes.Add((SubUsbGuid, UsbSelectiveSuspendGuid, (uint)Math.Clamp(previousUsbSuspend.Value, 0, 1)));
        return writes.Count > 0 && TryWriteDcPowerSettings([.. writes]);
    }

    internal static bool ShouldCommitCpuPowerPlan(bool boostOk, bool freqOk) => boostOk || freqOk;

    private static void WriteSubProcessorAcDcBestEffort(IPowerPlanBackend backend, Guid scheme, IReadOnlyList<Guid> settings, uint acValue, uint dcValue)
    {
        foreach (var setting in settings)
        {
            _ = backend.WriteAcValue(scheme, SubProcessorGuid, setting, acValue);
            _ = backend.WriteDcValue(scheme, SubProcessorGuid, setting, dcValue);
        }
    }

    private static bool TryApplyTurboBoostViaPowrProf(TurboBoostPlanValues values)
    {
        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is not { } scheme)
                return false;

            bool boostAc = backend.WriteAcValue(scheme, SubProcessorGuid, PerfBoostModeGuid, values.AcBoostMode);
            bool boostDc = backend.WriteDcValue(scheme, SubProcessorGuid, PerfBoostModeGuid, values.DcBoostMode);
            bool boostOk = boostAc || boostDc;

            bool freq0Ac = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMaxGuid, values.AcMaxFreqMhz);
            bool freq0Dc = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMaxGuid, values.DcMaxFreqMhz);
            bool freq1Ac = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMax1Guid, values.AcMaxFreqMhz);
            bool freq1Dc = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMax1Guid, values.DcMaxFreqMhz);
            _ = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMax2Guid, values.AcMaxFreqMhz);
            _ = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMax2Guid, values.DcMaxFreqMhz);
            bool freqOk = freq0Ac || freq0Dc || freq1Ac || freq1Dc;

            bool ok = ShouldCommitCpuPowerPlan(boostOk, freqOk);
            if (ok)
                ok = backend.SetActiveScheme(scheme);

            return ok;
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

        // Последовательное применение матриц: тени, затем цветовой баланс.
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
                if (AppSettingsStore.GetValue("IntegratedGpuPowerMode") is { } raw)
                {
                    int val = Convert.ToInt32(raw);
                    if (Enum.IsDefined(typeof(IntegratedGpuPowerMode), val))
                        return (IntegratedGpuPowerMode)val;
                }
            }
            catch { }
            return IntegratedGpuPowerMode.Balanced;
        }
        set => AppSettingsStore.SetInt("IntegratedGpuPowerMode", (int)value);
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

    internal static string GetActivePowerOverlayLabel()
    {
        try
        {
            if (PowerPlanBackend.GetActiveOverlayScheme() is not { } g)
                return "N/A";
            if (g == OverlayBestPowerEfficiencyGuid) return "BestPowerEfficiency";
            if (g == OverlayBestPerformanceGuid) return "BestPerformance";
            if (g == OverlayBalancedGuid || g == Guid.Empty) return "Balanced";
            return g.ToString("D");
        }
        catch
        {
            return "N/A";
        }
    }

    /// <summary>Переключает системный профиль режима питания Windows.</summary>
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

    /// <summary>Применяет режим питания встроенной графики.</summary>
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

        bool overlayOk = PowerPlanBackendOverrideForTest is null && TrySetPowerOverlayMode(mode);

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
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is not { } scheme)
                return overlayOk;

            bool intelAc = backend.WriteAcValue(scheme, SubIntelGraphicsGuid, IntelGraphicsPlanGuid, intelVal);
            bool intelDc = backend.WriteDcValue(scheme, SubIntelGraphicsGuid, IntelGraphicsPlanGuid, intelVal);
            bool amdAc = backend.WriteAcValue(scheme, SubSwitchableGraphicsGuid, SwitchableGraphicsSettingGuid, amdVal);
            bool amdDc = backend.WriteDcValue(scheme, SubSwitchableGraphicsGuid, SwitchableGraphicsSettingGuid, amdVal);

            bool intelOk = intelAc || intelDc;
            bool amdOk = amdAc || amdDc;

            if (intelOk || amdOk)
                backend.SetActiveScheme(scheme);
            return intelOk || amdOk || overlayOk;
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
        try
        {
            for (uint i = 0; ; i++)
            {
                var dev = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, i, ref dev, 0))
                    break;

                if (IsActiveIntegratedDisplayAdapter(dev.StateFlags, dev.DeviceID, dev.DeviceString)
                    && !string.IsNullOrWhiteSpace(dev.DeviceName))
                {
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

    /// <summary>Пассивно считывает объём видеопамяти встроенной графики.</summary>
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

    /// <summary>Временно применяет расширенный профиль процессора без сохранения в настройки.</summary>
    internal static bool ApplyTemporaryCpuProfile(
        CpuTurboMode boostMode,
        uint maxFreqMhz = 0,
        uint eppPercent = 50,
        uint maxThrottlePercent = 100,
        bool? passiveCooling = null)
    {
        var baseVals = ResolveTurboBoostValues(boostMode, autoPowerModeEnabled: false);
        uint acFreq = maxFreqMhz > 0 ? maxFreqMhz : (boostMode == CpuTurboMode.GamingCap ? baseVals.AcMaxFreqMhz : 0u);
        uint dcFreq = maxFreqMhz > 0 ? maxFreqMhz : (boostMode == CpuTurboMode.GamingCap ? baseVals.DcMaxFreqMhz : 0u);
        uint clampedEpp = Math.Min(100u, eppPercent);
        uint clampedThrottle = Math.Clamp(maxThrottlePercent, 30u, 100u);

        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is not { } scheme)
                return false;

            bool boostAc = backend.WriteAcValue(scheme, SubProcessorGuid, PerfBoostModeGuid, baseVals.AcBoostMode);
            bool boostDc = backend.WriteDcValue(scheme, SubProcessorGuid, PerfBoostModeGuid, baseVals.DcBoostMode);
            bool boostOk = boostAc || boostDc;

            bool freq0Ac = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMaxGuid, acFreq);
            bool freq0Dc = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMaxGuid, dcFreq);
            bool freq1Ac = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMax1Guid, acFreq);
            bool freq1Dc = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMax1Guid, dcFreq);
            _ = backend.WriteAcValue(scheme, SubProcessorGuid, ProcFreqMax2Guid, acFreq);
            _ = backend.WriteDcValue(scheme, SubProcessorGuid, ProcFreqMax2Guid, dcFreq);
            bool freqOk = freq0Ac || freq0Dc || freq1Ac || freq1Dc;

            // Дополнительные классы гибридных ядер и охлаждение применяются best-effort.
            WriteSubProcessorAcDcBestEffort(backend, scheme, AllPerfEppGuids, clampedEpp, clampedEpp);
            WriteSubProcessorAcDcBestEffort(backend, scheme, AllProcThrottleMaxGuids, clampedThrottle, clampedThrottle);
            if (passiveCooling.HasValue)
            {
                uint coolVal = passiveCooling.Value ? 0u : 1u;
                WriteSubProcessorAcDcBestEffort(backend, scheme, [SysCoolPolGuid], coolVal, coolVal);
            }

            bool ok = ShouldCommitCpuPowerPlan(boostOk, freqOk);
            if (ok)
                ok = backend.SetActiveScheme(scheme);

            if (ok)
            {
                _activeSessionTurboMode = boostMode;
                _activeSessionCpuMaxFreqMhz = maxFreqMhz > 0 ? (int)maxFreqMhz : null;
            }

            return ok;
        }
        catch
        {
            return false;
        }
    }

    internal sealed record CpuBenchmarkPowerSnapshot(
        Guid SchemeGuid,
        CpuTurboMode? PrevSessionTurboMode,
        int? PrevSessionMaxFreqMhz,
        IReadOnlyList<(Guid Setting, uint? AcValue, uint? DcValue)> SavedSettings,
        bool OverlayChanged = false,
        Guid PrevOverlayGuid = default,
        IntegratedGpuPowerMode? PrevSessionIgpuMode = null);

    internal static bool IsCpuLimitedForBenchmark(bool? onAc = null)
    {
        if (CurrentEffectiveTurboBoostMode != CpuTurboMode.Enabled
            || CurrentEffectiveCpuMaxFreqMhz is > 0)
            return true;

        bool ac = onAc ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
        var audit = ReadCpuPowerAuditState(ac);
        if (IsCpuPowerAuditLimited(audit))
            return true;

        try
        {
            if (PowerPlanBackend.GetActiveOverlayScheme() is { } overlay
                && overlay != OverlayBestPerformanceGuid)
                return true;
        }
        catch { }

        return false;
    }

    internal static bool IsCpuPowerAuditLimited(CpuPowerAuditState audit)
    {
        if (audit.BoostMode is 0 or 3 or 4 or 6)
            return true;
        if (audit.MaxFreqMhz is > 0 || audit.MaxFreq1Mhz is > 0)
            return true;
        if (audit.MaxThrottlePercent is > 0 and < 100)
            return true;
        return false;
    }

    /// <summary>
    /// Temporarily unlocks CPU Turbo Boost / frequency cap / EPP / Windows Power Overlay for benchmarking and returns a lossless snapshot for restore.
    /// </summary>
    internal static CpuBenchmarkPowerSnapshot? TryUnlockCpuForBenchmark()
    {
        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is not { } scheme)
                return null;

            Guid[] tracked =
            [
                PerfBoostModeGuid,
                ProcFreqMaxGuid,
                ProcFreqMax1Guid,
                ProcFreqMax2Guid,
                PerfEppGuid,
                PerfEpp1Guid,
                PerfEpp2Guid,
                ProcThrottleMaxGuid,
                ProcThrottleMax1Guid,
                ProcThrottleMax2Guid,
                SysCoolPolGuid
            ];

            var saved = new List<(Guid Setting, uint? AcValue, uint? DcValue)>(tracked.Length);
            foreach (var guid in tracked)
            {
                saved.Add((
                    guid,
                    backend.ReadAcValue(scheme, SubProcessorGuid, guid),
                    backend.ReadDcValue(scheme, SubProcessorGuid, guid)));
            }

            Guid? prevOverlay = null;
            try { prevOverlay = backend.GetActiveOverlayScheme(); } catch { }
            var prevSessionTurbo = _activeSessionTurboMode;
            var prevSessionMaxFreq = _activeSessionCpuMaxFreqMhz;
            var prevSessionIgpu = _activeSessionIgpuMode;

            // #99: Switch Windows Power Overlay BEFORE writing SUB_PROCESSOR settings so Intel IPF / OEM scheme defaults
            // triggered by overlay transitions do not wipe PROCFREQMAX/PERFEPP afterwards.
            bool overlayChanged = false;
            Guid savedPrevOverlay = prevOverlay ?? OverlayBalancedGuid;
            if (prevOverlay.HasValue && prevOverlay.Value != OverlayBestPerformanceGuid)
            {
                try
                {
                    if (backend.SetActiveOverlayScheme(OverlayBestPerformanceGuid))
                    {
                        overlayChanged = true;
                        _activeSessionIgpuMode = IntegratedGpuPowerMode.MaxPerformance;
                    }
                }
                catch { }
            }

            bool ok = ApplyTemporaryCpuProfile(
                CpuTurboMode.Enabled,
                maxFreqMhz: 0,
                eppPercent: 0,
                maxThrottlePercent: 100,
                passiveCooling: false);

            if (!ok && !overlayChanged)
                return null;

            var snapshot = new CpuBenchmarkPowerSnapshot(
                scheme,
                prevSessionTurbo,
                prevSessionMaxFreq,
                saved,
                OverlayChanged: overlayChanged,
                PrevOverlayGuid: savedPrevOverlay,
                PrevSessionIgpuMode: prevSessionIgpu);

            bool onAcNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var verified = ReadCpuPowerAuditState(onAcNow);
            AppLog.Info($"Benchmark CPU unlock: planOk={ok}, overlayChanged={overlayChanged}, boost={verified.BoostMode}, maxFreq={verified.MaxFreqMhz ?? 0} MHz");
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    internal static void RestoreCpuAfterBenchmark(CpuBenchmarkPowerSnapshot? snapshot)
    {
        if (snapshot is null)
            return;

        try
        {
            var backend = PowerPlanBackend;
            Guid scheme = snapshot.SchemeGuid;
            // #99: Restore Power Overlay BEFORE restoring PROCFREQMAX/PERFEPP so overlay transition does not reset them.
            if (snapshot.OverlayChanged)
            {
                try { _ = backend.SetActiveOverlayScheme(snapshot.PrevOverlayGuid); }
                catch { }
            }
            foreach (var (setting, acVal, dcVal) in snapshot.SavedSettings)
            {
                if (acVal.HasValue)
                    _ = backend.WriteAcValue(scheme, SubProcessorGuid, setting, acVal.Value);
                if (dcVal.HasValue)
                    _ = backend.WriteDcValue(scheme, SubProcessorGuid, setting, dcVal.Value);
            }
            _ = backend.SetActiveScheme(scheme);
            _activeSessionTurboMode = snapshot.PrevSessionTurboMode;
            _activeSessionCpuMaxFreqMhz = snapshot.PrevSessionMaxFreqMhz;
            _activeSessionIgpuMode = snapshot.PrevSessionIgpuMode;
            AppLog.Info($"Benchmark CPU restore: overlayRestored={snapshot.OverlayChanged}, turbo={snapshot.PrevSessionTurboMode}, cap={snapshot.PrevSessionMaxFreqMhz ?? 0} MHz");
        }
        catch { }
    }

    /// <summary>Сбрасывает временные ограничения профиля ЦП на сбалансированные значения.</summary>
    internal static bool ResetBaselineProcessorPowerSettings()
    {
        try
        {
            var backend = PowerPlanBackend;
            if (backend.GetActiveScheme() is { } scheme)
            {
                WriteSubProcessorAcDcBestEffort(backend, scheme, AllProcThrottleMaxGuids, 100u, 100u);
                WriteSubProcessorAcDcBestEffort(backend, scheme, AllPerfEppGuids, 50u, 50u);
                WriteSubProcessorAcDcBestEffort(backend, scheme, [SysCoolPolGuid], 1u, 1u);
                return backend.SetActiveScheme(scheme);
            }
        }
        catch { }

        if (PowerPlanBackendOverrideForTest is not null)
            return false;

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
    private const long RefreshRatesCacheTtlMs = 30_000;
    private static int _cachedCurrentRefreshRate;
    private static long _currentRefreshRateCacheTick;
    private const long CurrentRefreshRateCacheTtlMs = 5_000;

    internal static void InvalidateRefreshRatesCache()
    {
        Interlocked.Exchange(ref _refreshRatesCacheTick, 0);
        Interlocked.Exchange(ref _currentRefreshRateCacheTick, 0);
        _cachedRefreshRates = null;
        Volatile.Write(ref _drrRefreshNeeded, 1);
    }

    internal static List<int> FilterCanonicalRefreshRates(IEnumerable<int> rawRates)
    {
        var set = new SortedSet<int>(rawRates.Where(r => r >= 48));
        // Drop NTSC fractional duplicates when the canonical integer rate is also present.
        if (set.Contains(60)) set.Remove(59);
        if (set.Contains(120)) set.Remove(119);
        if (set.Contains(240)) set.Remove(239);
        return set.ToList();
    }

    internal static IReadOnlyList<int> GetSupportedRefreshRates()
    {
        long now = Environment.TickCount64;
        long cachedAt = Interlocked.Read(ref _refreshRatesCacheTick);
        if (_cachedRefreshRates is { } cached && cachedAt != 0 && (now - cachedAt) < RefreshRatesCacheTtlMs)
            return cached;

        var rawRates = new HashSet<int>();
        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
            {
                _cachedRefreshRates = [];
                Interlocked.Exchange(ref _refreshRatesCacheTick, now == 0 ? 1 : now);
                return [];
            }

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(dev, -1, ref current))
            {
                _cachedRefreshRates = [];
                Interlocked.Exchange(ref _refreshRatesCacheTick, now == 0 ? 1 : now);
                return [];
            }

            const int dmInterlaced = 0x2;
            var probe = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            for (int i = 0; EnumDisplaySettings(dev, i, ref probe); i++)
            {
                if (probe.dmPelsWidth == current.dmPelsWidth
                    && probe.dmPelsHeight == current.dmPelsHeight
                    && probe.dmBitsPerPel == current.dmBitsPerPel
                    && (probe.dmDisplayFlags & dmInterlaced) == 0
                    && probe.dmDisplayFrequency >= 48)
                {
                    rawRates.Add(probe.dmDisplayFrequency);
                }
            }
            var filtered = FilterCanonicalRefreshRates(rawRates);
            if (filtered.Count > 0)
            {
                int min = filtered[0];
                int max = filtered[^1];
                if (HardwareSettings.BuiltInMinRefreshHz != min)
                    HardwareSettings.BuiltInMinRefreshHz = min;
                if (HardwareSettings.BuiltInMaxRefreshHz != max)
                    HardwareSettings.BuiltInMaxRefreshHz = max;
            }
            _cachedRefreshRates = filtered;
            Interlocked.Exchange(ref _refreshRatesCacheTick, now == 0 ? 1 : now);
            return filtered;
        }
        catch { }
        return [];
    }

    /// <summary>
    /// Fallback for hardware passport when the built-in laptop panel is disabled (external-monitor-only mode):
    /// enumerates canonical progressive refresh rates of the active primary display without altering built-in Hz settings.
    /// </summary>
    internal static IReadOnlyList<int> GetActivePrimaryDisplayRefreshRatesFallback()
    {
        var rawRates = new HashSet<int>();
        try
        {
            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(null, -1, ref current))
                return [];

            const int dmInterlaced = 0x2;
            var probe = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            for (int i = 0; EnumDisplaySettings(null, i, ref probe); i++)
            {
                if (probe.dmPelsWidth == current.dmPelsWidth
                    && probe.dmPelsHeight == current.dmPelsHeight
                    && probe.dmBitsPerPel == current.dmBitsPerPel
                    && (probe.dmDisplayFlags & dmInterlaced) == 0
                    && probe.dmDisplayFrequency >= 48)
                {
                    rawRates.Add(probe.dmDisplayFrequency);
                }
            }
            return FilterCanonicalRefreshRates(rawRates);
        }
        catch { }
        return [];
    }

    internal static int GetCurrentRefreshRate()
    {
        long now = Environment.TickCount64;
        long cachedAt = Interlocked.Read(ref _currentRefreshRateCacheTick);
        if (cachedAt != 0 && (now - cachedAt) < CurrentRefreshRateCacheTtlMs)
            return _cachedCurrentRefreshRate;

        try
        {
            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
            {
                _cachedCurrentRefreshRate = 0;
                Interlocked.Exchange(ref _currentRefreshRateCacheTick, now == 0 ? 1 : now);
                return 0;
            }

            var current = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            int hz = EnumDisplaySettings(dev, -1, ref current) ? current.dmDisplayFrequency : 0;
            _cachedCurrentRefreshRate = hz;
            Interlocked.Exchange(ref _currentRefreshRateCacheTick, now == 0 ? 1 : now);
            return hz;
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
            ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(120);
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
                    ExtendedTools.DisplayColorManager.ScheduleReapplyAfterDisplayChange(120);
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

    internal readonly record struct ActiveDisplayPathSummary(bool IsInternal, bool IsDiscreteGpu);

    private const uint DisplayConfigOutputTechnologyLvds = 6u;
    private const uint DisplayConfigOutputTechnologyDisplayPortEmbedded = 11u;
    private const uint DisplayConfigOutputTechnologyUdiEmbedded = 13u;
    private const int DisplayConfigDeviceInfoGetTargetName = 2;
    private const int DisplayConfigDeviceInfoGetAdapterName = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public int type;
        public int size;
        public DisplayConfigLuid adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DisplayConfigTargetDeviceName
    {
        public DisplayConfigDeviceInfoHeader header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        public fixed char monitorFriendlyDeviceName[64];
        public fixed char monitorDevicePath[128];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DisplayConfigAdapterName
    {
        public DisplayConfigDeviceInfoHeader header;
        public fixed char adapterDevicePath[128];
    }

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigAdapterName requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);

    private static IReadOnlyCollection<string>? _cachedWmiBrightnessPanelIds;
    private static long _cachedWmiBrightnessPanelTick;

    internal static string? ExtractMonitorEdidIdFromPath(string? pathOrInstance)
    {
        if (string.IsNullOrWhiteSpace(pathOrInstance))
            return null;
        string norm = pathOrInstance.Replace('#', '\\');
        int idx = norm.IndexOf("DISPLAY\\", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;
        int start = idx + "DISPLAY\\".Length;
        int end = norm.IndexOf('\\', start);
        string id = (end > start ? norm[start..end] : norm[start..]).Trim();
        return id.Length >= 3 ? id.ToUpperInvariant() : null;
    }

    internal static bool IsInternalDisplayTechnology(uint outputTechnology)
        => (outputTechnology & DisplayConfigOutputTechnologyInternal) != 0
           || outputTechnology is DisplayConfigOutputTechnologyDisplayPortEmbedded
               or DisplayConfigOutputTechnologyLvds
               or DisplayConfigOutputTechnologyUdiEmbedded;

    internal static bool IsInternalMonitorPathMatch(string? monitorDevicePath, IReadOnlyCollection<string>? wmiBrightnessPanelIds)
    {
        if (wmiBrightnessPanelIds is null || wmiBrightnessPanelIds.Count == 0)
            return false;
        string? edidId = ExtractMonitorEdidIdFromPath(monitorDevicePath);
        return !string.IsNullOrEmpty(edidId) && wmiBrightnessPanelIds.Contains(edidId);
    }

    private static IReadOnlyCollection<string> ReadBuiltInBrightnessPanelIdsCached()
    {
        long now = Environment.TickCount64;
        var cached = _cachedWmiBrightnessPanelIds;
        if (cached is not null && now - Interlocked.Read(ref _cachedWmiBrightnessPanelTick) < 30_000)
            return cached;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName FROM WmiMonitorBrightness WHERE Active=True");
            using var results = searcher.Get();
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    string? inst = Convert.ToString(item["InstanceName"]);
                    string? id = ExtractMonitorEdidIdFromPath(inst);
                    if (!string.IsNullOrEmpty(id))
                        set.Add(id);
                }
            }
        }
        catch { }

        _cachedWmiBrightnessPanelIds = set;
        Interlocked.Exchange(ref _cachedWmiBrightnessPanelTick, now);
        return set;
    }

    internal static string? FormatDisplayOutputTopology(IReadOnlyList<ActiveDisplayPathSummary> activePaths)
    {
        if (activePaths.Count == 0)
            return null;

        static string FormatOne(bool isInternal, bool isDgpu, int count)
        {
            string kind = isInternal ? "Internal" : "External";
            string gpu = isDgpu ? "dGPU" : "iGPU";
            return count > 1 ? $"{count}× {kind} ({gpu})" : $"{kind} ({gpu})";
        }

        if (activePaths.Count == 1)
        {
            var single = activePaths[0];
            return FormatOne(single.IsInternal, single.IsDiscreteGpu, 1);
        }

        // Preserve exact per-monitor GPU mapping (Internal first, then External; iGPU then dGPU).
        var orderedBuckets = new (bool IsInternal, bool IsDgpu)[]
        {
            (true, false),
            (true, true),
            (false, false),
            (false, true)
        };
        var parts = new List<string>(4);
        foreach (var (isInt, isDgpu) in orderedBuckets)
        {
            int cnt = 0;
            for (int i = 0; i < activePaths.Count; i++)
            {
                if (activePaths[i].IsInternal == isInt && activePaths[i].IsDiscreteGpu == isDgpu)
                    cnt++;
            }
            if (cnt > 0)
                parts.Add(FormatOne(isInt, isDgpu, cnt));
        }

        return parts.Count > 0 ? string.Join(" + ", parts) : null;
    }

    internal static unsafe string? QueryActiveDisplayOutputSummary()
    {
        if (!TryQueryActiveDisplayPaths(out var paths, out _, out _))
            return null;

        var seenTargets = new HashSet<(uint Low, int High, uint TargetId)>();
        var adapterCache = new Dictionary<(uint Low, int High), bool>();
        var summaries = new List<ActiveDisplayPathSummary>(paths.Length);

        for (int i = 0; i < paths.Length; i++)
        {
            var t = paths[i].targetInfo;
            var targetKey = (t.adapterId.LowPart, t.adapterId.HighPart, t.id);
            if (!seenTargets.Add(targetKey))
                continue;

            var adapterKey = (t.adapterId.LowPart, t.adapterId.HighPart);
            if (!adapterCache.TryGetValue(adapterKey, out bool isDgpu))
            {
                isDgpu = false;
                try
                {
                    var req = new DisplayConfigAdapterName
                    {
                        header = new DisplayConfigDeviceInfoHeader
                        {
                            type = DisplayConfigDeviceInfoGetAdapterName,
                            size = sizeof(DisplayConfigAdapterName),
                            adapterId = t.adapterId,
                            id = 0
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(ref req) == 0)
                    {
                        string path = new string(req.adapterDevicePath);
                        isDgpu = path.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                            || (path.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)
                                && HardwareCapabilities.Current.CpuVendor == CpuVendor.Intel);
                    }
                }
                catch { }
                adapterCache[adapterKey] = isDgpu;
            }

            bool isInternal = IsInternalDisplayTechnology(t.outputTechnology);
            if (!isInternal)
            {
                // NVIDIA Advanced Optimus / MUX switches can expose the built-in eDP laptop panel with
                // DisplayPort-External outputTechnology; verify against WmiMonitorBrightness (internal panels only).
                try
                {
                    var treq = new DisplayConfigTargetDeviceName
                    {
                        header = new DisplayConfigDeviceInfoHeader
                        {
                            type = DisplayConfigDeviceInfoGetTargetName,
                            size = sizeof(DisplayConfigTargetDeviceName),
                            adapterId = t.adapterId,
                            id = t.id
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(ref treq) == 0)
                    {
                        if (IsInternalDisplayTechnology(treq.outputTechnology))
                        {
                            isInternal = true;
                        }
                        else
                        {
                            string devPath = new string(treq.monitorDevicePath).TrimEnd('\0');
                            if (IsInternalMonitorPathMatch(devPath, ReadBuiltInBrightnessPanelIdsCached()))
                                isInternal = true;
                        }
                    }
                }
                catch { }
            }
            summaries.Add(new ActiveDisplayPathSummary(isInternal, isDgpu));
        }

        return FormatDisplayOutputTopology(summaries);
    }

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
    private static long _cachedDrrCheckedTick = -600_000;
    private static bool? _cachedDrrEnabled;
    private static long _cachedDrrEnabledTick = -15_000;
    private static int _drrRefreshNeeded;
    private static int _drrProbeInFlight;
    private static int _drrEnabledProbeInFlight;
    private const long DrrCacheTtlMilliseconds = 600_000;
    private const long DrrEnabledCacheTtlMilliseconds = 15_000;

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
        bool stale = Volatile.Read(ref _drrRefreshNeeded) != 0
            || (now - Volatile.Read(ref _cachedDrrCheckedTick)) >= DrrCacheTtlMilliseconds;

        if (!bypassCache && _cachedDrrSupported.HasValue)
        {
            if (stale)
                TriggerAsyncDrrSupportProbe();
            return _cachedDrrSupported.Value;
        }

        bool supported = ProbeDynamicRefreshRateSupport();
        _cachedDrrSupported = supported;
        Volatile.Write(ref _drrRefreshNeeded, 0);
        Volatile.Write(ref _cachedDrrCheckedTick, now);
        return supported;
    }

    private static void TriggerAsyncDrrSupportProbe()
    {
        if (Interlocked.CompareExchange(ref _drrProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                bool supported = ProbeDynamicRefreshRateSupport();
                _cachedDrrSupported = supported;
                Volatile.Write(ref _drrRefreshNeeded, 0);
                Volatile.Write(ref _cachedDrrCheckedTick, Environment.TickCount64);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _drrProbeInFlight, 0);
            }
        });
    }

    /// <summary>Прогревает кэши DRR/Hz/dGPU/ALS/совместимости в фоне при старте, чтобы открытие трея и Пульта не блокировало UI-поток.</summary>
    internal static void WarmupTrayCaches()
    {
        try
        {
            _ = GetSupportedRefreshRates();
            _ = IsDynamicRefreshRateSupported(bypassCache: true);
            _ = IsDynamicRefreshRateEnabled(bypassCache: true);
            if (HasDiscreteGpu())
                _ = GetDgpuPowerState(bypassCache: true);
            AmbientLightSensor.WarmupAvailability();
            SpatialAudioController.WarmupCache();
            PcManagerCompatService.WarmupCaches();
        }
        catch { }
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

        bool isEnabled = (paths[idx].flags & DisplayConfigPathBoostRefreshRate) != 0;
        _cachedDrrEnabled = isEnabled;
        Volatile.Write(ref _cachedDrrEnabledTick, Environment.TickCount64);
        if (isEnabled)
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

    internal static bool IsDynamicRefreshRateEnabled(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        bool stale = Volatile.Read(ref _drrRefreshNeeded) != 0
            || (now - Volatile.Read(ref _cachedDrrEnabledTick)) >= DrrEnabledCacheTtlMilliseconds;

        if (!bypassCache && _cachedDrrEnabled.HasValue)
        {
            if (stale)
                TriggerAsyncDrrEnabledProbe();
            return _cachedDrrEnabled.Value;
        }

        bool enabled = ProbeDynamicRefreshRateEnabled();
        _cachedDrrEnabled = enabled;
        Volatile.Write(ref _cachedDrrEnabledTick, now);
        return enabled;
    }

    private static bool ProbeDynamicRefreshRateEnabled()
    {
        if (!TryQueryActiveDisplayPaths(out var paths, out _, out int idx) || idx < 0)
            return false;
        return (paths[idx].flags & DisplayConfigPathBoostRefreshRate) != 0;
    }

    private static void TriggerAsyncDrrEnabledProbe()
    {
        if (Interlocked.CompareExchange(ref _drrEnabledProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                bool enabled = ProbeDynamicRefreshRateEnabled();
                _cachedDrrEnabled = enabled;
                Volatile.Write(ref _cachedDrrEnabledTick, Environment.TickCount64);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _drrEnabledProbeInFlight, 0);
            }
        });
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
                _cachedDrrEnabled = enabled;
                Volatile.Write(ref _cachedDrrEnabledTick, Environment.TickCount64);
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