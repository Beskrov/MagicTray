using System.Runtime.InteropServices;

namespace MagicTray;

internal enum TrayMenuEntryRole
{
    Standard = 0,
    DeckHeader = 1,
    UpdateBanner = 2,
    MoreSettingsSubMenu = 3,
    ConstructorFooter = 4,
    HelpFooter = 5,
    StartupFooter = 6,
    ExitFooter = 7,
    SafeModeBanner = 8
}

internal sealed record CapturedTrayMenuEntry(
    string Text,
    bool Enabled,
    bool Checked,
    bool IsSeparator,
    Action? Callback,
    IReadOnlyList<CapturedTrayMenuEntry>? Children,
    string? Tooltip,
    TrayMenuEntryRole Role = TrayMenuEntryRole.Standard,
    Func<IReadOnlyList<CapturedTrayMenuEntry>>? ChildrenFactory = null)
{
    private IReadOnlyList<CapturedTrayMenuEntry>? _resolvedChildren;
    private bool _childrenResolved;

    internal bool HasChildren => (Children is { Count: > 0 }) || ChildrenFactory is not null;

    internal IReadOnlyList<CapturedTrayMenuEntry>? ResolveChildren()
    {
        if (Children is { Count: > 0 })
            return Children;
        if (ChildrenFactory is null)
            return null;
        if (!_childrenResolved)
        {
            _resolvedChildren = ChildrenFactory();
            _childrenResolved = true;
        }
        return _resolvedChildren;
    }
}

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
        internal readonly List<CapturedTrayMenuEntry> RootEntries = [];
        internal int NextId = FirstItemId;
    }

    // Меню отслеживается только в UI-потоке, где создаётся и обрабатывается.
    [ThreadStatic] private static NativePopupMenu? _activeMenu;

    internal IntPtr Handle { get; }
    private readonly MenuState _state;
    private readonly List<CapturedTrayMenuEntry> _entries;
    private readonly bool _isRoot;
    private bool _ownsHandle;

    internal NativePopupMenu() : this(new MenuState(), ownsHandle: true, isRoot: true, entries: null)
    {
    }

    private NativePopupMenu(MenuState state, bool ownsHandle, bool isRoot, List<CapturedTrayMenuEntry>? entries)
    {
        Handle = NativeMethods.CreatePopupMenu();
        _state = state;
        _entries = entries ?? state.RootEntries;
        _ownsHandle = ownsHandle;
        _isRoot = isRoot;
    }

    internal int ItemCount => NativeMethods.GetMenuItemCount(Handle);
    internal int OwnedBitmapCount => _state.OwnedBitmaps.Count;
    internal IReadOnlyList<CapturedTrayMenuEntry> ExportEntries() => _entries;

    internal NativePopupMenu CreateDetachedSubMenu() => new(_state, ownsHandle: true, isRoot: false, entries: []);

    internal void AttachSubMenu(string text, NativePopupMenu subMenu, string? tooltip = null, TrayMenuEntryRole role = TrayMenuEntryRole.Standard)
    {
        var index = NativeMethods.GetMenuItemCount(Handle);
        subMenu._ownsHandle = false;
        NativeMethods.AppendMenuW(Handle, NativeMethods.MfPopup | NativeMethods.MfString | NativeMethods.MfEnabled,
            subMenu.Handle, text);
        _entries.Add(new CapturedTrayMenuEntry(text, true, false, false, null, subMenu._entries, tooltip, role));
        if (tooltip is not null)
            _state.SubMenuTooltips[(Handle, index)] = tooltip;
    }

    internal void AddLazySubMenuEntry(
        string text,
        Func<IReadOnlyList<CapturedTrayMenuEntry>> childrenFactory,
        string? tooltip = null,
        TrayMenuEntryRole role = TrayMenuEntryRole.Standard)
    {
        _entries.Add(new CapturedTrayMenuEntry(
            text,
            Enabled: true,
            Checked: false,
            IsSeparator: false,
            Callback: null,
            Children: null,
            Tooltip: tooltip,
            Role: role,
            ChildrenFactory: childrenFactory));
    }

    internal NativePopupMenu AddSubMenu(string text, string? tooltip = null, TrayMenuEntryRole role = TrayMenuEntryRole.Standard)
    {
        var index = NativeMethods.GetMenuItemCount(Handle);
        var childList = new List<CapturedTrayMenuEntry>();
        var sub = new NativePopupMenu(_state, ownsHandle: false, isRoot: false, entries: childList);
        NativeMethods.AppendMenuW(Handle, NativeMethods.MfPopup | NativeMethods.MfString | NativeMethods.MfEnabled,
            sub.Handle, text);
        _entries.Add(new CapturedTrayMenuEntry(text, true, false, false, null, childList, tooltip, role));
        if (tooltip is not null)
            _state.SubMenuTooltips[(Handle, index)] = tooltip;
        return sub;
    }

    internal int AddItem(string text, Action? onClick, bool enabled = true, bool @checked = false, string? tooltip = null, IntPtr iconBitmap = default, TrayMenuEntryRole role = TrayMenuEntryRole.Standard)
    {
        var id = _state.NextId++;
        if (_state.NextId > LastItemId)
            _state.NextId = FirstItemId;
        if (onClick != null)
            _state.Callbacks[id] = onClick;
        if (tooltip != null)
            _state.Tooltips[id] = tooltip;
        _entries.Add(new CapturedTrayMenuEntry(text, enabled, @checked, false, onClick, null, tooltip, role));
        var flags = NativeMethods.MfString;
        if (enabled)
            flags |= NativeMethods.MfEnabled;
        else
            flags |= NativeMethods.MfGrayed | NativeMethods.MfDisabled;
        if (@checked)
            flags |= NativeMethods.MfChecked;
        NativeMethods.AppendMenuW(Handle, flags, id, text);
        if (@checked && iconBitmap == IntPtr.Zero)
        {
            IntPtr checkBmp = TrayIconFactory.CreateAccentCheckmarkBitmap();
            if (checkBmp != IntPtr.Zero)
            {
                _state.OwnedBitmaps.Add(checkBmp);
                var chkMii = new NativeMethods.MenuItemInfo
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.MenuItemInfo>(),
                    fMask = NativeMethods.MiimCheckmarks,
                    hbmpChecked = checkBmp,
                    hbmpUnchecked = IntPtr.Zero
                };
                NativeMethods.SetMenuItemInfo(Handle, (uint)id, fByPosition: false, ref chkMii);
            }
        }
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
        _entries.Add(new CapturedTrayMenuEntry(string.Empty, false, false, true, null, null, null));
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
