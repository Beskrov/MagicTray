// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// On-demand low-level mouse wheel hook running on a dedicated lightweight thread
/// strictly while the pointer hovers MagicTray's tray icon (0% idle threads/CPU,
/// never stalls OS mouse input when the WinForms UI thread builds menus).
/// </summary>
internal sealed class TrayWheelHookService : IMagicTrayModule
{
    private const int WhMouseLl = 14;
    private const int WmQuit = 0x0012;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int WmMButtonDown = 0x0207;
    private const int WmMouseWheel = 0x020A;
    private const int WheelDelta = 120;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private readonly Control _uiDispatcher;
    private readonly Action<int> _onWheelStep;
    private readonly Func<bool> _isEnabled;
    private readonly LowLevelMouseProc _proc;
    private readonly Lock _lifecycleGate = new();

    private IntPtr _hookHandle;
    private uint _hookThreadId;
    private int _wantArmed;
    private int _threadRunning;
    private int _boundLeft;
    private int _boundTop;
    private int _boundRight;
    private int _boundBottom;
    private int _accumulatedDelta;
    private volatile bool _disposed;

    internal TrayWheelHookService(Control uiDispatcher, Action<int> onWheelStep, Func<bool> isEnabled)
    {
        _uiDispatcher = uiDispatcher;
        _onWheelStep = onWheelStep;
        _isEnabled = isEnabled;
        _proc = HookCallback;
    }

    public string ModuleId => "tray_wheel_hook";
    public bool IsRunning => Volatile.Read(ref _threadRunning) != 0 && Volatile.Read(ref _wantArmed) != 0;
    internal bool IsArmed => Volatile.Read(ref _wantArmed) != 0 && Volatile.Read(ref _threadRunning) != 0;

    public void Start()
    {
        // Hook is intentionally armed only during active tray-icon hover.
    }

    public void Stop() => Disarm();

    public void UnloadContent() => Disarm();

    internal void ArmForTrayHover(Rectangle trayIconBounds)
    {
        if (_disposed || !_isEnabled() || !SessionContext.IsActiveConsoleSession())
        {
            Disarm();
            return;
        }

        if (trayIconBounds.Width <= 0 || trayIconBounds.Height <= 0)
            return;

        var inflated = Rectangle.Inflate(trayIconBounds, 6, 6);
        Volatile.Write(ref _boundLeft, inflated.Left);
        Volatile.Write(ref _boundTop, inflated.Top);
        Volatile.Write(ref _boundRight, inflated.Right);
        Volatile.Write(ref _boundBottom, inflated.Bottom);

        lock (_lifecycleGate)
        {
            if (_disposed)
                return;

            Volatile.Write(ref _wantArmed, 1);
            if (Volatile.Read(ref _threadRunning) != 0)
                return;

            Volatile.Write(ref _threadRunning, 1);
            var thread = new Thread(HookThreadMain)
            {
                Name = "MagicTray.WheelHook",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            thread.Start();
        }
    }

    internal void Disarm()
    {
        Volatile.Write(ref _wantArmed, 0);
        Volatile.Write(ref _accumulatedDelta, 0);
        uint tid;
        lock (_lifecycleGate)
            tid = _hookThreadId;

        if (tid != 0)
        {
            try { _ = PostThreadMessageW(tid, WmQuit, IntPtr.Zero, IntPtr.Zero); }
            catch { }
        }
    }

    private void HookThreadMain()
    {
        try
        {
            // Ensure this thread's message queue exists before exposing its thread ID.
            _ = PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
            uint tid = GetCurrentThreadId();

            while (!_disposed)
            {
                lock (_lifecycleGate)
                {
                    if (_disposed || Volatile.Read(ref _wantArmed) == 0)
                    {
                        _hookThreadId = 0;
                        Volatile.Write(ref _threadRunning, 0);
                        return;
                    }
                    _hookThreadId = tid;
                }

                _accumulatedDelta = 0;
                IntPtr module = GetModuleHandleW(null);
                IntPtr hhk = SetWindowsHookExW(WhMouseLl, _proc, module, 0);
                if (hhk == IntPtr.Zero)
                {
                    lock (_lifecycleGate)
                    {
                        _hookThreadId = 0;
                        Volatile.Write(ref _wantArmed, 0);
                        Volatile.Write(ref _threadRunning, 0);
                    }
                    return;
                }

                _hookHandle = hhk;
                try
                {
                    if (Volatile.Read(ref _wantArmed) == 0 || _disposed)
                    {
                        PostQuitMessage(0);
                    }

                    while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }
                }
                finally
                {
                    _hookHandle = IntPtr.Zero;
                    try { _ = UnhookWindowsHookEx(hhk); }
                    catch { }
                }

                // Loop back only if ArmForTrayHover re-armed while we were unwinding.
                lock (_lifecycleGate)
                {
                    _hookThreadId = 0;
                    if (_disposed || Volatile.Read(ref _wantArmed) == 0)
                    {
                        Volatile.Write(ref _threadRunning, 0);
                        return;
                    }
                }
            }
        }
        catch
        {
            lock (_lifecycleGate)
            {
                _hookThreadId = 0;
                Volatile.Write(ref _wantArmed, 0);
                Volatile.Write(ref _threadRunning, 0);
            }
        }
    }

    private bool ContainsPoint(int x, int y)
    {
        int left = Volatile.Read(ref _boundLeft);
        int top = Volatile.Read(ref _boundTop);
        int right = Volatile.Read(ref _boundRight);
        int bottom = Volatile.Read(ref _boundBottom);
        return x >= left && x < right && y >= top && y < bottom;
    }

    internal static int ConsumeWheelSteps(ref int accumulatedDelta, short rawDelta)
    {
        accumulatedDelta += rawDelta;
        int steps = accumulatedDelta / WheelDelta;
        accumulatedDelta -= steps * WheelDelta;
        return steps;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        IntPtr hhk = _hookHandle;
        if (nCode >= 0 && hhk != IntPtr.Zero)
        {
            if (Volatile.Read(ref _wantArmed) == 0 || _disposed)
            {
                PostQuitMessage(0);
                return CallNextHookEx(hhk, nCode, wParam, lParam);
            }

            int msg = wParam.ToInt32();
            if (msg is WmLButtonDown or WmRButtonDown or WmMButtonDown)
            {
                // Unwind hook on our own thread immediately on any click.
                Volatile.Write(ref _wantArmed, 0);
                PostQuitMessage(0);
                return CallNextHookEx(hhk, nCode, wParam, lParam);
            }

            if (msg == WmMouseMove)
            {
                var moveData = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (!ContainsPoint(moveData.pt.X, moveData.pt.Y))
                {
                    Volatile.Write(ref _wantArmed, 0);
                    PostQuitMessage(0);
                }
                return CallNextHookEx(hhk, nCode, wParam, lParam);
            }

            if (msg == WmMouseWheel)
            {
                if (!_isEnabled() || !SessionContext.IsActiveConsoleSession())
                {
                    Volatile.Write(ref _wantArmed, 0);
                    PostQuitMessage(0);
                    return CallNextHookEx(hhk, nCode, wParam, lParam);
                }

                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (ContainsPoint(data.pt.X, data.pt.Y))
                {
                    short delta = unchecked((short)((data.mouseData >> 16) & 0xFFFF));
                    int steps = ConsumeWheelSteps(ref _accumulatedDelta, delta);
                    if (steps != 0)
                    {
                        int stepCount = Math.Clamp(steps, -4, 4);
                        try
                        {
                            if (!_uiDispatcher.IsDisposed && _uiDispatcher.IsHandleCreated)
                            {
                                _uiDispatcher.BeginInvoke(() =>
                                {
                                    int dir = stepCount > 0 ? 1 : -1;
                                    int count = Math.Abs(stepCount);
                                    for (int i = 0; i < count; i++)
                                        _onWheelStep(dir);
                                });
                            }
                        }
                        catch (ObjectDisposedException) { }
                        catch (InvalidOperationException) { }
                    }
                    return (IntPtr)1;
                }

                Volatile.Write(ref _wantArmed, 0);
                PostQuitMessage(0);
            }
        }

        return CallNextHookEx(hhk, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Disarm();
    }
}
