using System.Runtime.InteropServices;

namespace MagicTray;

internal sealed class NativePopupMenu : IDisposable
{
    // Идентификаторы пунктов должны укладываться в 16 бит: WM_MENUSELECT
    // отдаёт их младшим словом WPARAM. Счётчик локальный для меню, поэтому
    // при многократном открытии трея он не переполняется.
    private const int FirstItemId = 1000;
    private const int LastItemId = 0xEFFF;

    /// <summary>Общее состояние корневого меню и всех его подменю.</summary>
    private sealed class MenuState
    {
        internal readonly Dictionary<int, Action> Callbacks = [];
        internal readonly Dictionary<int, string> Tooltips = [];
        internal readonly Dictionary<(IntPtr Menu, int Index), string> SubMenuTooltips = [];
        internal readonly List<IntPtr> OwnedBitmaps = [];
        internal int NextId = FirstItemId;
    }

    // Меню отслеживается только в UI-потоке, где создаётся и обрабатывается.
    [ThreadStatic] private static NativePopupMenu? _activeMenu;

    internal IntPtr Handle { get; }
    private readonly MenuState _state;
    private readonly bool _isRoot;
    private bool _ownsHandle;

    internal NativePopupMenu() : this(new MenuState(), ownsHandle: true, isRoot: true)
    {
    }

    private NativePopupMenu(MenuState state, bool ownsHandle, bool isRoot)
    {
        Handle = NativeMethods.CreatePopupMenu();
        _state = state;
        _ownsHandle = ownsHandle;
        _isRoot = isRoot;
    }

    internal int ItemCount => NativeMethods.GetMenuItemCount(Handle);
    internal int OwnedBitmapCount => _state.OwnedBitmaps.Count;

    internal NativePopupMenu CreateDetachedSubMenu() => new(_state, ownsHandle: true, isRoot: false);

    internal void AttachSubMenu(string text, NativePopupMenu subMenu, string? tooltip = null)
    {
        var index = NativeMethods.GetMenuItemCount(Handle);
        subMenu._ownsHandle = false;
        NativeMethods.AppendMenuW(Handle, NativeMethods.MfPopup | NativeMethods.MfString | NativeMethods.MfEnabled,
            subMenu.Handle, text);
        if (tooltip is not null)
            _state.SubMenuTooltips[(Handle, index)] = tooltip;
    }

    internal NativePopupMenu AddSubMenu(string text, string? tooltip = null)
    {
        var index = NativeMethods.GetMenuItemCount(Handle);
        var sub = new NativePopupMenu(_state, ownsHandle: false, isRoot: false);
        NativeMethods.AppendMenuW(Handle, NativeMethods.MfPopup | NativeMethods.MfString | NativeMethods.MfEnabled,
            sub.Handle, text);
        if (tooltip is not null)
            _state.SubMenuTooltips[(Handle, index)] = tooltip;
        return sub;
    }

    internal int AddItem(string text, Action? onClick, bool enabled = true, bool @checked = false, string? tooltip = null, IntPtr iconBitmap = default)
    {
        var id = _state.NextId++;
        if (_state.NextId > LastItemId)
            _state.NextId = FirstItemId;
        if (onClick != null)
            _state.Callbacks[id] = onClick;
        if (tooltip != null)
            _state.Tooltips[id] = tooltip;
        var flags = NativeMethods.MfString;
        if (enabled)
            flags |= NativeMethods.MfEnabled;
        else
            flags |= NativeMethods.MfGrayed | NativeMethods.MfDisabled;
        if (@checked)
            flags |= NativeMethods.MfChecked;
        NativeMethods.AppendMenuW(Handle, flags, id, text);
        if (iconBitmap != IntPtr.Zero)
        {
            _state.OwnedBitmaps.Add(iconBitmap);
            var mii = new NativeMethods.MenuItemInfo
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.MenuItemInfo>(),
                fMask = NativeMethods.MiimBitmap,
                hbmpItem = iconBitmap
            };
            NativeMethods.SetMenuItemInfo(Handle, (uint)id, fByPosition: false, ref mii);
        }
        return id;
    }

    internal void AddSeparator()
    {
        NativeMethods.AppendMenuW(Handle, NativeMethods.MfSeparator, 0, null);
    }

    internal int Show(IntPtr owner)
    {
        ThemePalette.ApplyProcessMenuTheme(owner);
        NativeMethods.SetForegroundWindow(owner);
        var pos = Control.MousePosition;
        _activeMenu = this;
        try
        {
            return NativeMethods.TrackPopupMenuEx(
                Handle,
                NativeMethods.TpmReturnCmd | NativeMethods.TpmLeftAlign | NativeMethods.TpmTopAlign | NativeMethods.TpmRightButton,
                pos.X, pos.Y,
                owner,
                IntPtr.Zero);
        }
        finally
        {
            if (_activeMenu == this)
                _activeMenu = null;
        }
    }

    internal Action? GetCallback(int commandId)
        => _state.Callbacks.GetValueOrDefault(commandId);

    internal static string? GetTooltip(int commandId)
        => _activeMenu is { } menu && menu._state.Tooltips.TryGetValue(commandId, out var text) ? text : null;

    internal static string? GetSubMenuTooltip(IntPtr menuHandle, int itemIndex)
        => _activeMenu is { } menu && menu._state.SubMenuTooltips.TryGetValue((menuHandle, itemIndex), out var text)
            ? text
            : null;

    public void Dispose()
    {
        // DestroyMenu рекурсивно уничтожает вложенные подменю.
        if (_ownsHandle && Handle != IntPtr.Zero)
            NativeMethods.DestroyMenu(Handle);
        // Общий список HBITMAP очищается только при освобождении корневого меню,
        // чтобы Dispose пустого detached-подменю не удалял значки основного меню.
        if (_isRoot)
        {
            foreach (var hbmp in _state.OwnedBitmaps)
            {
                if (hbmp != IntPtr.Zero)
                    NativeMethods.DeleteObject(hbmp);
            }
            _state.OwnedBitmaps.Clear();
        }
    }
}
