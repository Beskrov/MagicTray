// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

internal enum CopilotRemapMode
{
    Disabled = 0,
    RightCtrl = 1,
    MagicTrayAction = 2,
    RunApp = 3
}

/// <summary>
/// Single centralized low-level keyboard hook (WH_KEYBOARD_LL) for Copilot remapping
/// and temporary keyboard cleaning lock. Tags synthetic SendInput events via dwExtraInfo
/// to prevent recursion and suppresses original keys on partial SendInput.
/// </summary>
internal static class CentralKeyboardHook
{
    internal static readonly UIntPtr SyntheticExtraInfo = new(0x4D545259u); // "MTRY"

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const uint VkEscape = 0x1B;
    private const uint VkLShift = 0xA0;
    private const uint VkRShift = 0xA1;
    private const uint VkShift = 0x10;
    private const uint VkLControl = 0xA2;
    private const uint VkRControl = 0xA3;
    private const uint VkControl = 0x11;
    private const uint VkLMenu = 0xA4;
    private const uint VkRMenu = 0xA5;
    private const uint VkMenu = 0x12;
    private const uint VkLWin = 0x5B;
    private const uint VkRWin = 0x5C;
    private const uint VkF23 = 0x86;
    private const uint VkB = 0x42;
    private const uint VkR = 0x52;

    private const uint InputKeyboard = 1;
    private const uint KeyEventFExtendedKey = 0x0001;
    private const uint KeyEventFKeyUp = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawInput
    {
        public uint Type;
        public RawInputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct RawInputUnion
    {
        [FieldOffset(0)] public RawMouseInput Mouse;
        [FieldOffset(0)] public RawKeybdInput Keyboard;
        [FieldOffset(0)] public RawHardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawMouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawKeybdInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawHardwareInput
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, RawInput[] pInputs, int cbSize);

    private static readonly LowLevelKeyboardProc HookProc = OnLowLevelKey;
    private static IntPtr _hookHandle;
    private static Control? _uiDispatcher;
    private static Action<string, string?>? _actionCallback;
    private static volatile bool _cleaningLockActive;
    private static volatile bool _escHeldDuringClean;
    private static bool _powerSubscribed;
    private static bool _copilotSwallowedUp;

    internal static bool IsHookActive => _hookHandle != IntPtr.Zero;
    internal static bool IsEscHeldDuringClean => _escHeldDuringClean;
    internal static bool IsKeyDownNow(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Rule from PowerToys Input.h: pass original through only when SendInput sent 0 events.
    /// On partial SendInput (0 &lt; sent &lt; total) or full success, suppress original to avoid stuck modifiers.
    /// </summary>
    internal static bool ShouldSuppressOriginalAfterSendInput(int sentCount, int totalCount)
        => totalCount > 0 && sentCount > 0;

    internal static bool IsSyntheticEvent(UIntPtr extraInfo) => extraInfo == SyntheticExtraInfo;

    internal static bool IsCopilotChord(uint vkCode, bool winDown, bool shiftDown, bool altDown, bool ctrlDown)
        => vkCode == VkF23 && winDown && shiftDown && !altDown && !ctrlDown;

    internal static void Initialize(Control uiDispatcher, Action<string, string?> actionCallback)
    {
        _uiDispatcher = uiDispatcher;
        _actionCallback = actionCallback;
        if (!_powerSubscribed)
        {
            _powerSubscribed = true;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        SyncHookState();
    }

    internal static void Shutdown()
    {
        _cleaningLockActive = false;
        _escHeldDuringClean = false;
        if (_powerSubscribed)
        {
            _powerSubscribed = false;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
        _uiDispatcher = null;
        _actionCallback = null;
        UninstallHookOnCallingThread();
    }

    internal static void SetCleaningLockActive(bool active)
    {
        _cleaningLockActive = active;
        if (!active)
            _escHeldDuringClean = false;
        SyncHookState();
    }

    internal static void SyncHookState()
    {
        bool needHook = _cleaningLockActive
                        || ExperimentalFnTriggers.NeedsKeyboardHook
                        || (HardwareSettings.CopilotRemapMode != CopilotRemapMode.Disabled
                            && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnMultimediaHook));

        void Apply()
        {
            if (needHook && _hookHandle == IntPtr.Zero)
                InstallHookOnCallingThread();
            else if (!needHook && _hookHandle != IntPtr.Zero)
                UninstallHookOnCallingThread();
        }

        var disp = _uiDispatcher;
        if (disp is not null && !disp.IsDisposed && disp.IsHandleCreated && disp.InvokeRequired)
        {
            try { disp.BeginInvoke(Apply); } catch { }
            return;
        }
        Apply();
    }

    private static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || !SessionContext.IsActiveConsoleSession())
            return;

        // Re-register hook cleanly after sleep/wake.
        var disp = _uiDispatcher;
        if (disp is null || disp.IsDisposed || !disp.IsHandleCreated)
            return;
        try
        {
            disp.BeginInvoke(() =>
            {
                if (_hookHandle != IntPtr.Zero)
                    UninstallHookOnCallingThread();
                SyncHookState();
            });
        }
        catch { }
    }

    private static void InstallHookOnCallingThread()
    {
        if (_hookHandle != IntPtr.Zero)
            return;
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            using var mod = proc.MainModule;
            IntPtr hMod = GetModuleHandleW(mod?.ModuleName);
            _hookHandle = SetWindowsHookExW(WhKeyboardLl, HookProc, hMod, 0);
        }
        catch (Exception ex)
        {
            AppLog.Error("CentralKeyboardHook install failed", ex);
        }
    }

    private static void UninstallHookOnCallingThread()
    {
        IntPtr h = Interlocked.Exchange(ref _hookHandle, IntPtr.Zero);
        if (h != IntPtr.Zero)
        {
            try { _ = UnhookWindowsHookEx(h); } catch { }
        }
    }

    internal static async Task<bool> SendWinShiftRWhenModifiersReleasedAsync(int timeoutMs = 800)
    {
        if (Environment.OSVersion.Version.Build < 22621)
            return false;

        long deadline = Environment.TickCount64 + Math.Max(100, timeoutMs);
        while (Environment.TickCount64 < deadline)
        {
            bool anyHeld = IsKeyDownNow((int)VkControl) || IsKeyDownNow((int)VkLControl) || IsKeyDownNow((int)VkRControl)
                           || IsKeyDownNow((int)VkMenu) || IsKeyDownNow((int)VkLMenu) || IsKeyDownNow((int)VkRMenu)
                           || IsKeyDownNow((int)VkShift) || IsKeyDownNow((int)VkLShift) || IsKeyDownNow((int)VkRShift)
                           || IsKeyDownNow((int)VkLWin) || IsKeyDownNow((int)VkRWin);
            if (!anyHeld)
                break;
            await Task.Delay(20).ConfigureAwait(false);
        }

        var seq = new RawInput[]
        {
            MakeKeyInput((ushort)VkLWin, keyUp: false, extended: true),
            MakeKeyInput((ushort)VkLShift, keyUp: false, extended: false),
            MakeKeyInput((ushort)VkR, keyUp: false, extended: false),
            MakeKeyInput((ushort)VkR, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLShift, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLWin, keyUp: true, extended: true)
        };
        uint sent = SendInput((uint)seq.Length, seq, Marshal.SizeOf<RawInput>());
        return sent == seq.Length;
    }

    internal static bool SendVirtualKeyTap(ushort vk, bool extended = false)
    {
        var seq = new RawInput[]
        {
            MakeKeyInput(vk, keyUp: false, extended: extended),
            MakeKeyInput(vk, keyUp: true, extended: extended)
        };
        uint sent = SendInput((uint)seq.Length, seq, Marshal.SizeOf<RawInput>());
        return sent == seq.Length;
    }

    internal static bool SendWinCtrlShiftB()
    {
        var seq = new RawInput[]
        {
            MakeKeyInput((ushort)VkLWin, keyUp: false, extended: true),
            MakeKeyInput((ushort)VkLControl, keyUp: false, extended: false),
            MakeKeyInput((ushort)VkLShift, keyUp: false, extended: false),
            MakeKeyInput((ushort)VkB, keyUp: false, extended: false),
            MakeKeyInput((ushort)VkB, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLShift, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLControl, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLWin, keyUp: true, extended: true)
        };
        uint sent = SendInput((uint)seq.Length, seq, Marshal.SizeOf<RawInput>());
        return sent == seq.Length;
    }

    private static RawInput MakeKeyInput(ushort vk, bool keyUp, bool extended)
    {
        uint flags = 0;
        if (extended) flags |= KeyEventFExtendedKey;
        if (keyUp) flags |= KeyEventFKeyUp;
        return new RawInput
        {
            Type = InputKeyboard,
            Union = new RawInputUnion
            {
                Keyboard = new RawKeybdInput
                {
                    WVk = vk,
                    DwFlags = flags,
                    DwExtraInfo = SyntheticExtraInfo
                }
            }
        };
    }

    private static bool SendCopilotReleaseAndRightCtrl(bool sendRightCtrl)
    {
        var list = new List<RawInput>(4)
        {
            MakeKeyInput((ushort)VkLShift, keyUp: true, extended: false),
            MakeKeyInput((ushort)VkLWin, keyUp: true, extended: true)
        };
        if (sendRightCtrl)
        {
            list.Add(MakeKeyInput((ushort)VkRControl, keyUp: false, extended: true));
            list.Add(MakeKeyInput((ushort)VkRControl, keyUp: true, extended: true));
        }
        var arr = list.ToArray();
        uint sent = SendInput((uint)arr.Length, arr, Marshal.SizeOf<RawInput>());
        return ShouldSuppressOriginalAfterSendInput((int)sent, arr.Length);
    }

    private static IntPtr OnLowLevelKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            try
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if (IsSyntheticEvent(info.dwExtraInfo))
                    return CallNextHookEx(_hookHandle, nCode, wParam, lParam);

                int msg = wParam.ToInt32();
                bool isDown = msg is WmKeyDown or WmSysKeyDown;
                bool isUp = msg is WmKeyUp or WmSysKeyUp;

                if (_cleaningLockActive)
                {
                    if (info.vkCode == VkEscape)
                        _escHeldDuringClean = isDown;
                    return (IntPtr)1;
                }

                if (isDown && ExperimentalFnTriggers.HandleLowLevelKeyDown(info.vkCode))
                    return (IntPtr)1;

                var copilotMode = HardwareSettings.CopilotRemapMode;
                if (copilotMode != CopilotRemapMode.Disabled
                    && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnMultimediaHook)
                    && SessionContext.IsActiveConsoleSession())
                {
                    if (isUp && info.vkCode == VkF23 && _copilotSwallowedUp)
                    {
                        _copilotSwallowedUp = false;
                        return (IntPtr)1;
                    }

                    bool winDown = IsKeyDownNow((int)VkLWin) || IsKeyDownNow((int)VkRWin);
                    bool shiftDown = IsKeyDownNow((int)VkLShift) || IsKeyDownNow((int)VkRShift) || IsKeyDownNow((int)VkShift);
                    bool altDown = IsKeyDownNow((int)VkLMenu) || IsKeyDownNow((int)VkRMenu) || IsKeyDownNow((int)VkMenu);
                    bool ctrlDown = IsKeyDownNow((int)VkLControl) || IsKeyDownNow((int)VkRControl) || IsKeyDownNow((int)VkControl);

                    if (isDown && IsCopilotChord(info.vkCode, winDown, shiftDown, altDown, ctrlDown))
                    {
                        bool suppress = SendCopilotReleaseAndRightCtrl(copilotMode == CopilotRemapMode.RightCtrl);
                        if (suppress)
                            _copilotSwallowedUp = true;

                        if (copilotMode == CopilotRemapMode.MagicTrayAction)
                        {
                            string actionId = HardwareSettings.CopilotActionId;
                            if (!string.IsNullOrWhiteSpace(actionId))
                                DispatchAction(actionId, HardwareSettings.CopilotExePath);
                        }
                        else if (copilotMode == CopilotRemapMode.RunApp)
                        {
                            string? exe = HardwareSettings.CopilotExePath;
                            if (!string.IsNullOrWhiteSpace(exe))
                                DispatchAction("run_app", exe);
                        }

                        if (suppress)
                            return (IntPtr)1;
                    }
                }
            }
            catch
            {
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static void DispatchAction(string actionId, string? exePath)
    {
        var cb = _actionCallback;
        var disp = _uiDispatcher;
        if (cb is null) return;
        if (disp is not null && !disp.IsDisposed && disp.IsHandleCreated)
        {
            try { disp.BeginInvoke(() => cb(actionId, exePath)); } catch { }
            return;
        }
        cb(actionId, exePath);
    }
}
