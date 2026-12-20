using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Нативная обёртка над Win32 Shell_NotifyIconW (NOTIFYICON_VERSION_4), заменяющая WinForms NotifyIcon.
/// Главное преимущество: когда включена кастомная карточка телеметрии, флаг NIF_SHOWTIP полностью исключается
/// из uFlags — это гарантированно убирает пустую системную мини-подсказку Windows 11 поверх нашей карточки.
/// </summary>
internal sealed class ShellTrayIcon : IDisposable
{
    private const int WmTrayIcon = 0x8001;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonUp = 0x0208;
    private const int NinKeySelect = 0x0401;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifShowTip = 0x00000080;

    private const uint NinPopupOpen = 0x0406;
    private const uint NinPopupClose = 0x0407;
    private const uint NotifyIconVersion4 = 4;
    private const uint TrayIconId = 1;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    internal static int GetNotifyIconDataSize() => Marshal.SizeOf<NOTIFYICONDATAW>();

    private sealed class TrayCallbackWindow : NativeWindow
    {
        private readonly Action<int> _onTrayEvent;

        internal TrayCallbackWindow(Action<int> onTrayEvent)
        {
            _onTrayEvent = onTrayEvent;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmTrayIcon)
            {
                // Default v0/v3 layout: wParam = uID, lParam = raw mouse message.
                // (v4 packs LOWORD(lParam) = event and HIWORD(lParam) = uID.)
                int evt = ExtractTrayEventCode(m.WParam, m.LParam, version4: false);
                if (evt != 0)
                    _onTrayEvent(evt);
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal static int ExtractTrayEventCode(IntPtr wParam, IntPtr lParam, bool version4)
    {
        if (version4)
        {
            uint packedId = (uint)((lParam.ToInt64() >> 16) & 0xFFFF);
            if (packedId != 0 && packedId != TrayIconId)
                return 0;
            return (int)(lParam.ToInt64() & 0xFFFF);
        }
        if ((uint)(wParam.ToInt64() & 0xFFFFFFFF) != TrayIconId)
            return 0;
        return (int)(lParam.ToInt64() & 0xFFFF);
    }

    private readonly TrayCallbackWindow _window;
    private Icon? _icon;
    private string _text = string.Empty;
    private bool _visible;
    private bool _added;
    private bool _useNativeTooltip;
    private bool _disposed;

    internal event MouseEventHandler? MouseMove;
    internal event MouseEventHandler? MouseClick;

    internal ShellTrayIcon()
    {
        _window = new TrayCallbackWindow(HandleTrayEvent);
    }

    internal Icon? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value))
                return;
            _icon = value;
            if (_added)
                ModifyIcon(NifIcon);
        }
    }

    internal string Text
    {
        get => _text;
        set
        {
            string normalized = value ?? string.Empty;
            if (normalized.Length > 127)
                normalized = normalized[..127];
            if (string.Equals(_text, normalized, StringComparison.Ordinal))
                return;
            _text = normalized;
            if (_added && _useNativeTooltip)
                ModifyIcon(NifTip | NifShowTip);
        }
    }

    internal bool UseNativeTooltip
    {
        get => _useNativeTooltip;
        set
        {
            if (_useNativeTooltip == value)
                return;
            _useNativeTooltip = value;
            if (_added)
            {
                // Перерегистрация сбрасывает закэшированный в Explorer Windows 11 флаг NIF_SHOWTIP,
                // чтобы пустая системная подсказка не «залипала» после переключения режима.
                DeleteIcon();
                AddIcon();
            }
        }
    }

    internal bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value)
                return;
            _visible = value;
            if (_disposed)
                return;
            if (_visible)
                AddIcon();
            else
                DeleteIcon();
        }
    }

    internal void ReRegister()
    {
        if (_disposed || !_visible)
            return;
        DeleteIcon();
        AddIcon();
    }

    private void HandleTrayEvent(int evt)
    {
        if (_disposed)
            return;

        switch (evt)
        {
            case (int)NinPopupOpen:
            case (int)NinPopupClose:
                return;
            case WmMouseMove:
            {
                var pos = Control.MousePosition;
                MouseMove?.Invoke(this, new MouseEventArgs(MouseButtons.None, 0, pos.X, pos.Y, 0));
                break;
            }
            case WmLButtonUp:
            case NinKeySelect:
            {
                var pos = Control.MousePosition;
                MouseClick?.Invoke(this, new MouseEventArgs(MouseButtons.Left, 1, pos.X, pos.Y, 0));
                break;
            }
            case WmRButtonUp:
            {
                var pos = Control.MousePosition;
                MouseClick?.Invoke(this, new MouseEventArgs(MouseButtons.Right, 1, pos.X, pos.Y, 0));
                break;
            }
            case WmMButtonUp:
            {
                var pos = Control.MousePosition;
                MouseClick?.Invoke(this, new MouseEventArgs(MouseButtons.Middle, 1, pos.X, pos.Y, 0));
                break;
            }
        }
    }

    private NOTIFYICONDATAW BuildData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _window.Handle,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = WmTrayIcon,
        hIcon = _icon?.Handle ?? IntPtr.Zero,
        szTip = _useNativeTooltip ? _text : string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private void AddIcon()
    {
        if (_disposed || _window.Handle == IntPtr.Zero)
            return;

        uint flags = NifMessage | (_icon is not null ? NifIcon : 0u);
        if (_useNativeTooltip)
            flags |= NifTip | NifShowTip;

        var data = BuildData(flags);
        if (Shell_NotifyIconW(NimAdd, ref data))
        {
            _added = true;
            // Intentionally avoid NIM_SETVERSION=NOTIFYICON_VERSION_4: on Windows 11 Build 26300
            // v4 still draws an empty hover tooltip frame even with NIF_SHOWTIP omitted.
        }
    }

    private void ModifyIcon(uint flags)
    {
        if (_disposed || !_added || _window.Handle == IntPtr.Zero)
            return;

        var data = BuildData(flags);
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private void DeleteIcon()
    {
        if (!_added || _window.Handle == IntPtr.Zero)
            return;

        var data = BuildData(0);
        _ = Shell_NotifyIconW(NimDelete, ref data);
        _added = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DeleteIcon();
        _window.DestroyHandle();
    }
}
