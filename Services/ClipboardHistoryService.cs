using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Локальный магазин записей остаётся как лёгкая потокобезопасная структура для юнит-тестов.
/// Боевой режим буфера обмена теперь работает напрямую поверх встроенной истории Windows (без фонового перехвата Ctrl+C).
/// </summary>
internal sealed class ClipboardHistoryStore
{
    internal const int MaxItems = 25;
    internal const int MaxTextLength = 65_536;
    internal const long MaxImageCacheBytes = 12 * 1024 * 1024;

    internal sealed class Entry
    {
        public bool IsImage { get; init; }
        public string? Text { get; init; }
        public byte[]? ImagePngBytes { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public DateTime CapturedAt { get; init; } = DateTime.Now;

        public string Summary()
        {
            if (IsImage)
                return $"🖼 {L.T("Изображение", "Image", "图片")} ({Width}×{Height})  [{CapturedAt:HH:mm}]";

            string singleLine = (Text ?? "").Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (singleLine.Length > 72)
                singleLine = singleLine[..72] + "…";
            return $"{singleLine}  [{CapturedAt:HH:mm}]";
        }
    }

    private readonly List<Entry> _items = [];

    internal IReadOnlyList<Entry> Items => _items;

    internal void AddText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (text.Length > MaxTextLength)
            text = text[..MaxTextLength];

        _items.RemoveAll(e => !e.IsImage && string.Equals(e.Text, text, StringComparison.Ordinal));
        _items.Insert(0, new Entry { IsImage = false, Text = text, CapturedAt = DateTime.Now });
        TrimLimits();
    }

    internal void AddImage(byte[] pngBytes, int width, int height)
    {
        if (pngBytes is null || pngBytes.Length == 0 || pngBytes.Length > MaxImageCacheBytes)
            return;

        if (_items.Count > 0 && _items[0].IsImage && _items[0].ImagePngBytes is { } prev
            && prev.Length == pngBytes.Length && prev.AsSpan().SequenceEqual(pngBytes))
            return;

        _items.Insert(0, new Entry
        {
            IsImage = true,
            ImagePngBytes = pngBytes,
            Width = width,
            Height = height,
            CapturedAt = DateTime.Now
        });
        TrimLimits();
    }

    internal void Clear() => _items.Clear();

    private void TrimLimits()
    {
        while (_items.Count > MaxItems)
            _items.RemoveAt(_items.Count - 1);

        long totalImgBytes = _items.Where(e => e.IsImage).Sum(e => (long)(e.ImagePngBytes?.Length ?? 0));
        for (int i = _items.Count - 1; i >= 0 && totalImgBytes > MaxImageCacheBytes; i--)
        {
            if (_items[i].IsImage)
            {
                totalImgBytes -= _items[i].ImagePngBytes?.Length ?? 0;
                _items.RemoveAt(i);
            }
        }
    }
}

/// <summary>
/// Плавающая панель «Буфер обмена Windows»:
/// читает системную историю Win+V по требованию (без собственного фонового перехватчика Ctrl+C,
/// поэтому пароли из KeePass/Bitwarden и политика безопасности Windows полностью сохраняются),
/// поддерживает поиск, фильтры, миниатюры изображений, автовставку в активное окно и настраиваемый хоткей.
/// </summary>
internal sealed class ClipboardHistoryService : IDisposable
{
    private const int ClipboardHotkeyId = 0x5099;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    internal static int GetInputStructSize() => Marshal.SizeOf<INPUT>();

    private enum FilterMode { All = 0, Text = 1, Images = 2 }

    private sealed class ClipboardPopoverForm : Form
    {
        internal Action? CloseAnimated;

        public ClipboardPopoverForm()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (IsDisposed)
                return;
            ThemePalette.ClampFormToWorkingArea(this);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(ThemePalette.Current.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    internal static float ResolveMonitorDpiScaleAtPoint(Point pt, float fallbackDpi)
    {
        try
        {
            IntPtr hMon = MonitorFromPoint(new POINT { X = pt.X, Y = pt.Y }, 2); // MONITOR_DEFAULTTONEAREST
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                return Math.Max(1f, dpiX / 96f);
        }
        catch { }
        return Math.Max(1f, fallbackDpi / 96f);
    }

    private readonly IntPtr _hwnd;
    private Action<string>? _notify;
    private bool _hotkeyRegistered;
    private static uint _activeMods;
    private static uint _activeKey;
    private ClipboardPopoverForm? _activeFlyout;
    private bool _lastProbeConflicted;
    private bool _modalOpen;
    private bool _disposed;

    internal static readonly (uint Mods, uint Key)[] DefaultFallbackCombos =
    [
        (ModControl | ModAlt, (uint)Keys.V),
        (ModControl | ModAlt | ModShift, (uint)Keys.V),
        (ModControl | ModAlt, (uint)Keys.B)
    ];

    internal bool IsHotkeyActive => _hotkeyRegistered;
    internal CustomHotkeyManager.HotkeyValidationResult GetCurrentHotkeyConflict()
    {
        uint mods = HardwareSettings.ClipboardHotkeyModifiers;
        uint key = HardwareSettings.ClipboardHotkeyKey;
        if (mods == 0 || key == 0)
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reservedReason))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, reservedReason);

        if (CustomHotkeyManager.TryFindInternalMagicTrayOwner(mods, key, "clipboard", out string? internalOwner))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, internalOwner);

        if ((HardwareSettings.ClipboardHistoryEnabled && !_hotkeyRegistered)
            || (!HardwareSettings.ClipboardHistoryEnabled && _lastProbeConflicted))
        {
            return new CustomHotkeyManager.HotkeyValidationResult(
                CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp,
                L.T("Другая программа в Windows", "Another app in Windows", "Windows 中的其他程序"));
        }

        return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);
    }

    internal bool IsHotkeyConflicted => GetCurrentHotkeyConflict().HasConflict;
    internal bool UsedFallbackHotkey { get; private set; }

    internal static (uint Mods, uint Key, bool UsedFallback)? PickFirstAvailableHotkey(
        IReadOnlyList<(uint Mods, uint Key)> candidates,
        Func<uint, uint, bool> tryRegister)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            var (m, k) = candidates[i];
            if (tryRegister(m, k))
                return (m, k, i > 0);
        }
        return null;
    }

    internal static string FormatCombo(uint mod, uint key)
    {
        if (mod == 0 || key == 0)
            return L.T("Выкл", "Off", "关闭");

        var parts = new List<string>(4);
        if ((mod & ModControl) != 0) parts.Add("Ctrl");
        if ((mod & ModAlt) != 0) parts.Add("Alt");
        if ((mod & ModShift) != 0) parts.Add("Shift");
        parts.Add(CustomHotkeyManager.FormatKeyName((Keys)key));
        return string.Join(" + ", parts);
    }

    internal ClipboardHistoryService(IntPtr messageWindowHandle)
    {
        _hwnd = messageWindowHandle;
        RegisterHotkey();
    }

    internal void SetNotifier(Action<string> notify) => _notify = notify;

    internal void SyncListeningState() => RegisterHotkey();

    internal void OnClipboardUpdate() { }

    internal void SuspendHotkey()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;
        if (_hotkeyRegistered)
        {
            _ = UnregisterHotKey(_hwnd, ClipboardHotkeyId);
            _hotkeyRegistered = false;
        }
    }

    private bool ProbeHotkeyAvailability(uint mods, uint key)
    {
        if (_disposed || _hwnd == IntPtr.Zero || mods == 0 || key == 0)
            return true;

        bool wasRegistered = _hotkeyRegistered;
        if (wasRegistered)
        {
            _ = UnregisterHotKey(_hwnd, ClipboardHotkeyId);
            _hotkeyRegistered = false;
        }

        bool free = RegisterHotKey(_hwnd, ClipboardHotkeyId, mods | ModNoRepeat, key);
        if (free)
            _ = UnregisterHotKey(_hwnd, ClipboardHotkeyId);

        if (wasRegistered)
            _ = RegisterHotkey();

        return free;
    }

    internal bool RegisterHotkey()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return false;

        if (_hotkeyRegistered)
        {
            _ = UnregisterHotKey(_hwnd, ClipboardHotkeyId);
            _hotkeyRegistered = false;
        }

        UsedFallbackHotkey = false;
        _lastProbeConflicted = false;
        _activeMods = 0;
        _activeKey = 0;

        if (!HardwareSettings.ClipboardHistoryEnabled)
        {
            if (HardwareSettings.HasCustomClipboardHotkey
                && HardwareSettings.ClipboardHotkeyModifiers != 0
                && HardwareSettings.ClipboardHotkeyKey != 0)
            {
                if (CustomHotkeyManager.TryGetReservedShortcutReason(
                        HardwareSettings.ClipboardHotkeyModifiers,
                        HardwareSettings.ClipboardHotkeyKey,
                        out _)
                    || CustomHotkeyManager.TryFindInternalMagicTrayOwner(
                        HardwareSettings.ClipboardHotkeyModifiers,
                        HardwareSettings.ClipboardHotkeyKey,
                        "clipboard",
                        out _))
                {
                    _lastProbeConflicted = true;
                }
                else if (_hwnd != IntPtr.Zero)
                {
                    _lastProbeConflicted = !ProbeHotkeyAvailability(
                        HardwareSettings.ClipboardHotkeyModifiers,
                        HardwareSettings.ClipboardHotkeyKey);
                }
            }
            return false;
        }

        if (!HardwareSettings.HasCustomClipboardHotkey)
        {
            var picked = PickFirstAvailableHotkey(
                DefaultFallbackCombos,
                (m, k) => RegisterHotKey(_hwnd, ClipboardHotkeyId, m | ModNoRepeat, k));
            if (picked is { } p)
            {
                _hotkeyRegistered = true;
                UsedFallbackHotkey = p.UsedFallback;
                _activeMods = p.Mods;
                _activeKey = p.Key;
                if (p.UsedFallback)
                    AppLog.Info($"ClipboardHistoryService: default Ctrl + Alt + V is occupied by another app; registered fallback {FormatCombo(p.Mods, p.Key)}");
                return true;
            }

            AppLog.Info($"ClipboardHistoryService: all default clipboard hotkeys are occupied (err={Marshal.GetLastWin32Error()})");
            return false;
        }

        uint mods = HardwareSettings.ClipboardHotkeyModifiers;
        uint key = HardwareSettings.ClipboardHotkeyKey;
        if (mods == 0 || key == 0)
            return true;

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reserved))
        {
            _lastProbeConflicted = true;
            AppLog.Info($"ClipboardHistoryService: refused reserved shortcut {FormatCombo(mods, key)}: {reserved}");
            return false;
        }

        _hotkeyRegistered = RegisterHotKey(_hwnd, ClipboardHotkeyId, mods | ModNoRepeat, key);
        if (_hotkeyRegistered)
        {
            _activeMods = mods;
            _activeKey = key;
        }
        else
        {
            _lastProbeConflicted = true;
            AppLog.Info($"ClipboardHistoryService: RegisterHotKey failed for {FormatCombo(mods, key)} (err={Marshal.GetLastWin32Error()})");
        }
        return _hotkeyRegistered;
    }

    internal bool HandleHotkeyMessage(int id)
    {
        if (_disposed || id != ClipboardHotkeyId)
            return false;

        ToggleFlyout(nearCursor: true, _notify);
        return true;
    }

    internal static string FormatHotkeyLabel()
    {
        if (_activeMods != 0 && _activeKey != 0)
            return FormatCombo(_activeMods, _activeKey);

        return FormatCombo(HardwareSettings.ClipboardHotkeyModifiers, HardwareSettings.ClipboardHotkeyKey);
    }

    internal static Rectangle CalculateRightDrawerBounds(
        Rectangle workingArea,
        int minWidthPx,
        int maxWidthPx,
        int marginPx)
    {
        int desiredW = (int)Math.Round(workingArea.Width * 0.36);
        int capW = Math.Max(minWidthPx, Math.Min(maxWidthPx, workingArea.Width / 2));
        int width = Math.Clamp(desiredW, Math.Min(minWidthPx, workingArea.Width - marginPx * 2), capW);
        width = Math.Min(width, Math.Max(280, workingArea.Width - marginPx * 2));
        int height = Math.Max(320, workingArea.Height - marginPx * 2);
        int x = Math.Max(workingArea.Left + marginPx, workingArea.Right - width - marginPx);
        int y = workingArea.Top + marginPx;
        return new Rectangle(x, y, width, height);
    }

    internal static (int HeightPx, bool NeedsVerticalScrollBar) ComputeExpandedTextBoxLayout(
        string text,
        Font font,
        int widthPx,
        int minHeightPx,
        int maxHeightPx)
    {
        string normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
        var measured = TextRenderer.MeasureText(
            normalized.Length == 0 ? " " : normalized,
            font,
            new Size(Math.Max(80, widthPx - 26), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        int desired = measured.Height + Math.Max(16, font.Height / 2 + 12);
        bool needsScroll = desired > maxHeightPx;
        return (Math.Clamp(desired, Math.Min(minHeightPx, maxHeightPx), maxHeightPx), needsScroll);
    }

    private static bool TrySetClipboardText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static Form CreateFlyoutForLayoutTest(
        IReadOnlyList<WindowsClipboardEntry> sampleEntries,
        IReadOnlySet<string>? expandedIds = null,
        Rectangle? workingAreaOverride = null,
        float? dpiScaleOverride = null)
        => BuildFlyoutForm(
            ownerService: null,
            targetWindow: IntPtr.Zero,
            notifier: null,
            preloadedEntries: sampleEntries,
            initialExpandedIds: expandedIds,
            workingAreaOverride: workingAreaOverride,
            testMode: true,
            dpiScaleOverride: dpiScaleOverride);

    internal void ShowPopup(Action<string>? notify = null)
        => ToggleFlyout(nearCursor: false, notify ?? _notify);

    internal void ToggleFlyout(bool nearCursor, Action<string>? notify = null)
    {
        if (_disposed)
            return;

        if (_activeFlyout is { IsDisposed: false } existing)
        {
            if (existing.CloseAnimated is not null)
                existing.CloseAnimated();
            else
                existing.Close();
            return;
        }

        var form = BuildFlyoutForm(
            ownerService: this,
            targetWindow: GetForegroundWindow(),
            notifier: notify ?? _notify,
            preloadedEntries: null,
            initialExpandedIds: null,
            workingAreaOverride: null,
            testMode: false,
            dpiScaleOverride: null);
        _activeFlyout = form;

        form.Show();
        SetForegroundWindow(form.Handle);
    }

    private static ClipboardPopoverForm BuildFlyoutForm(
        ClipboardHistoryService? ownerService,
        IntPtr targetWindow,
        Action<string>? notifier,
        IReadOnlyList<WindowsClipboardEntry>? preloadedEntries,
        IReadOnlySet<string>? initialExpandedIds,
        Rectangle? workingAreaOverride,
        bool testMode,
        float? dpiScaleOverride)
    {
        var form = new ClipboardPopoverForm
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            TopMost = true,
            KeyPreview = true
        };

        var cursorPt = Cursor.Position;
        var wa = workingAreaOverride ?? Screen.FromPoint(cursorPt).WorkingArea;
        float effScale = dpiScaleOverride ?? ResolveMonitorDpiScaleAtPoint(cursorPt, form.DeviceDpi);
        int ScalePx(int logicalPx) => Math.Max(1, (int)Math.Round(logicalPx * effScale));
        Padding ScalePad(int l, int t, int r, int b) => new(
            (int)Math.Round(l * effScale),
            (int)Math.Round(t * effScale),
            (int)Math.Round(r * effScale),
            (int)Math.Round(b * effScale));

        Font? scaledTestBaseFont = dpiScaleOverride.HasValue
            ? new Font("Segoe UI", 9.0f * effScale, FontStyle.Regular)
            : null;
        Font? scaledTestSmallFont = dpiScaleOverride.HasValue
            ? new Font("Segoe UI", 8.25f * effScale, FontStyle.Regular)
            : null;
        Font? scaledTestBoldFont = dpiScaleOverride.HasValue
            ? new Font("Segoe UI", 9.5f * effScale, FontStyle.Bold)
            : null;
        Font uiBaseFont = scaledTestBaseFont ?? ThemePalette.BaseFont;
        Font uiSmallFont = scaledTestSmallFont ?? ThemePalette.SmallFont;
        Font uiBoldFont = scaledTestBoldFont ?? ThemePalette.BoldFont;
        if (scaledTestBaseFont is not null)
            form.Font = scaledTestBaseFont;

        var targetBounds = CalculateRightDrawerBounds(
            wa,
            ScalePx(480),
            ScalePx(680),
            ScalePx(10));

        form.Size = targetBounds.Size;
        form.Location = targetBounds.Location;
        form.Padding = ScalePad(14, 12, 14, 12);

        bool pinned = false;
        var cardTip = new ToolTip();

        void CloseFlyoutNow()
        {
            if (!form.IsDisposed)
                form.Close();
        }

        form.CloseAnimated = CloseFlyoutNow;

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // --- 1. Шапка ---
        var header = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ScalePad(0, 0, 0, 8)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var lblTitle = new Label
        {
            Text = L.T("Буфер обмена Windows", "Windows Clipboard", "Windows 剪贴板"),
            Font = uiBoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ScalePad(0, 4, 8, 0)
        };
        var lblCount = new Label
        {
            Text = "…",
            Tag = "muted",
            Font = uiSmallFont,
            AutoSize = true,
            Margin = ScalePad(0, 5, 0, 0)
        };
        titleFlow.Controls.AddRange([lblTitle, lblCount]);

        var hdrWinBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        var btnPin = new Button
        {
            Text = "📌",
            Font = uiSmallFont,
            AutoSize = true,
            Padding = ScalePad(6, 2, 6, 2),
            Margin = ScalePad(0, 0, 4, 0)
        };
        var btnHotkey = new Button
        {
            Text = "⌨ " + FormatHotkeyLabel(),
            Font = uiSmallFont,
            AutoSize = true,
            Padding = ScalePad(7, 2, 7, 2),
            Margin = ScalePad(0, 0, 4, 0)
        };
        var btnClear = new Button
        {
            Text = L.T("Очистить", "Clear", "清空"),
            Tag = "danger",
            Font = uiSmallFont,
            AutoSize = true,
            Padding = ScalePad(7, 2, 7, 2),
            Margin = new Padding(0)
        };
        var btnClose = new Button
        {
            Text = "✕",
            Font = uiSmallFont,
            AutoSize = true,
            Padding = ScalePad(7, 2, 7, 2),
            Margin = new Padding(0)
        };
        cardTip.SetToolTip(btnPin, L.T("Закрепить окно поверх всех окон", "Pin window on top", "置顶固定窗口"));
        cardTip.SetToolTip(btnClose, L.T("Закрыть (Esc)", "Close (Esc)", "关闭 (Esc)"));
        btnPin.Click += (_, _) =>
        {
            pinned = !pinned;
            btnPin.Tag = pinned ? "primary" : null;
            ThemePalette.Apply(btnPin);
        };
        btnClose.Click += (_, _) => CloseFlyoutNow();
        hdrWinBtns.Controls.AddRange([btnPin, btnClose]);

        var hdrToolFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ScalePad(0, 4, 0, 0)
        };
        hdrToolFlow.Controls.AddRange([btnHotkey, btnClear]);

        header.Controls.Add(titleFlow, 0, 0);
        header.Controls.Add(hdrWinBtns, 1, 0);
        header.Controls.Add(hdrToolFlow, 0, 1);
        header.SetColumnSpan(hdrToolFlow, 2);
        root.Controls.Add(header, 0, 0);

        // --- 2. Поиск ---
        var txtFilter = new TextBox
        {
            Dock = DockStyle.Fill,
            Font = uiBaseFont,
            PlaceholderText = L.T("Поиск в истории Windows (Enter — вставить первый)...", "Search Windows history (Enter to paste top)...", "搜索剪贴板（Enter 粘贴第一条）..."),
            Margin = ScalePad(0, 0, 0, 6)
        };
        root.Controls.Add(txtFilter, 0, 1);

        // --- 3. Фильтры и Автовставка ---
        var filterBar = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ScalePad(0, 0, 0, 8)
        };
        filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var pillFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        FilterMode curFilter = FilterMode.All;
        var btnAll = new Button { Text = L.T("Все", "All", "全部"), Tag = "primary", Font = uiSmallFont, AutoSize = true, Padding = ScalePad(8, 2, 8, 2), Margin = ScalePad(0, 0, 4, 0) };
        var btnText = new Button { Text = L.T("Текст", "Text", "文本"), Font = uiSmallFont, AutoSize = true, Padding = ScalePad(8, 2, 8, 2), Margin = ScalePad(0, 0, 4, 0) };
        var btnImg = new Button { Text = L.T("Картинки", "Images", "图片"), Font = uiSmallFont, AutoSize = true, Padding = ScalePad(8, 2, 8, 2), Margin = new Padding(0) };
        pillFlow.Controls.AddRange([btnAll, btnText, btnImg]);

        var cbAutoPaste = new CheckBox
        {
            Text = L.T("Автовставка", "Auto-paste", "自动粘贴"),
            Checked = HardwareSettings.ClipboardAutoPaste,
            Font = uiSmallFont,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = ScalePad(6, 3, 0, 0)
        };
        cbAutoPaste.CheckedChanged += (_, _) => HardwareSettings.ClipboardAutoPaste = cbAutoPaste.Checked;

        filterBar.Controls.Add(pillFlow, 0, 0);
        filterBar.Controls.Add(cbAutoPaste, 1, 0);
        root.Controls.Add(filterBar, 0, 2);

        // --- 4. Лента карточек ---
        var feedPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BorderStyle = BorderStyle.None
        };
        var feedFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };
        feedPanel.Controls.Add(feedFlow);
        root.Controls.Add(feedPanel, 0, 3);

        void EnsureButtonsFit(Control container)
        {
            foreach (Control c in container.Controls)
            {
                if (c is Button btn && !string.IsNullOrEmpty(btn.Text) && !btn.Text.Contains('\n'))
                {
                    var sz = TextRenderer.MeasureText(btn.Text, btn.Font ?? uiSmallFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
                    int minW = sz.Width + btn.Padding.Horizontal + 8;
                    int minH = sz.Height + btn.Padding.Vertical + 6;
                    btn.MinimumSize = new Size(Math.Max(btn.MinimumSize.Width, minW), Math.Max(btn.MinimumSize.Height, minH));
                }
                if (c.HasChildren)
                    EnsureButtonsFit(c);
            }
        }

        form.Controls.Add(root);
        ThemePalette.Apply(form);
        EnsureButtonsFit(form);

        var thumbCache = new Dictionary<string, Image>(StringComparer.Ordinal);
        var allEntries = new List<WindowsClipboardEntry>();
        var expandedIds = initialExpandedIds is not null
            ? new HashSet<string>(initialExpandedIds, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        WindowsHistoryStatus lastStatus = WindowsHistoryStatus.Success;
        WindowsClipboardEntry? firstVisibleEntry = null;

        Padding cardBtnPad = ScalePad(5, 1, 5, 1);
        Padding footerBtnPad = ScalePad(7, 1, 7, 1);
        Size MeasureButtonMinSize(string text, Padding pad)
        {
            var sz = TextRenderer.MeasureText(text, uiSmallFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
            return new Size(sz.Width + pad.Horizontal + 8, sz.Height + pad.Vertical + 6);
        }

        Size copyBtnMinSize = MeasureButtonMinSize("📋", cardBtnPad);
        Size delBtnMinSize = MeasureButtonMinSize("✕", cardBtnPad);
        Size selectBtnMinSize = MeasureButtonMinSize("✂", cardBtnPad);
        string copySelectionLabel = L.T("Копировать выделенное", "Copy selection", "复制选中");
        Size copySelectionMinSize = MeasureButtonMinSize(copySelectionLabel, footerBtnPad);

        static void SetRedraw(Control ctrl, bool enabled)
        {
            if (ctrl.IsHandleCreated && !ctrl.IsDisposed)
                _ = NativeMethods.SendMessage(ctrl.Handle, 0x000Bu, enabled ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
        }

        static void DisposeChildren(Control parent)
        {
            for (int i = parent.Controls.Count - 1; i >= 0; i--)
            {
                Control child = parent.Controls[i];
                parent.Controls.RemoveAt(i);
                child.Dispose();
            }
        }

        void DisposeImages()
        {
            foreach (var img in thumbCache.Values)
                img.Dispose();
            thumbCache.Clear();
        }

        Image? GetOrCreateThumb(WindowsClipboardEntry entry, int maxW, int maxH)
        {
            if (thumbCache.TryGetValue(entry.Id, out Image? cached))
                return cached;
            if (entry.ImageBytes is not { Length: > 0 } imgBytes)
                return null;

            try
            {
                using var ms = new MemoryStream(imgBytes);
                using var raw = Image.FromStream(ms);
                double ratio = Math.Min(maxW / (double)Math.Max(1, raw.Width), maxH / (double)Math.Max(1, raw.Height));
                double clampedRatio = Math.Min(1.0, Math.Max(0.05, ratio));
                int tw = Math.Max(1, (int)Math.Round(raw.Width * clampedRatio));
                int th = Math.Max(1, (int)Math.Round(raw.Height * clampedRatio));
                var thumb = new Bitmap(tw, th);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(raw, 0, 0, tw, th);
                }
                thumbCache[entry.Id] = thumb;
                return thumb;
            }
            catch
            {
                return null;
            }
        }

        void RestoreEntry(WindowsClipboardEntry entry, bool allowPaste)
        {
            if (WindowsClipboardHistoryBridge.TryRestoreItem(entry.Id))
            {
                bool shouldPaste = allowPaste && HardwareSettings.ClipboardAutoPaste && targetWindow != IntPtr.Zero;
                if (shouldPaste)
                {
                    CloseFlyoutNow();
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(55);
                        TryPasteToWindow(targetWindow);
                    });
                }
                else
                {
                    if (!pinned)
                        CloseFlyoutNow();
                    notifier?.Invoke(L.T("Скопировано в буфер обмена.", "Copied to clipboard.", "已复制到剪贴板。"));
                }
            }
        }

        void SetTextCardExpanded(
            WindowsClipboardEntry entry,
            Panel card,
            TableLayoutPanel cardGrid,
            Button btnSelect,
            int bodyWidth,
            bool expand,
            bool preserveOuterRedraw = false)
        {
            if (expand)
                expandedIds.Add(entry.Id);
            else
                expandedIds.Remove(entry.Id);

            if (!preserveOuterRedraw)
            {
                SetRedraw(feedPanel, false);
                feedPanel.SuspendLayout();
            }
            card.SuspendLayout();
            cardGrid.SuspendLayout();
            try
            {
                for (int i = cardGrid.Controls.Count - 1; i >= 0; i--)
                {
                    Control c = cardGrid.Controls[i];
                    if (cardGrid.GetRow(c) >= 1)
                    {
                        cardGrid.Controls.RemoveAt(i);
                        c.Dispose();
                    }
                }

                bool isLongText = WindowsClipboardHistoryBridge.IsTextTruncated(entry.Text, maxLines: 5, maxChars: 340);
                btnSelect.Visible = !expand && !isLongText;
                card.Cursor = expand ? Cursors.Default : Cursors.Hand;

                if (expand)
                {
                    string fullNormalized = (entry.Text ?? string.Empty)
                        .Replace("\r\n", "\n")
                        .Replace('\r', '\n')
                        .Replace("\n", Environment.NewLine);
                    var (boxH, needsScroll) = ComputeExpandedTextBoxLayout(
                        fullNormalized,
                        uiBaseFont,
                        bodyWidth,
                        ScalePx(48),
                        ScalePx(320));
                    var txtFull = new TextBox
                    {
                        Text = fullNormalized,
                        Font = uiBaseFont,
                        ReadOnly = true,
                        Multiline = true,
                        WordWrap = true,
                        ShortcutsEnabled = true,
                        HideSelection = false,
                        BorderStyle = BorderStyle.FixedSingle,
                        Cursor = Cursors.IBeam,
                        Width = bodyWidth,
                        Height = boxH,
                        ScrollBars = needsScroll ? ScrollBars.Vertical : ScrollBars.None,
                        Margin = ScalePad(0, 2, 0, 4)
                    };
                    cardGrid.Controls.Add(txtFull, 0, 1);
                    cardGrid.SetColumnSpan(txtFull, 2);

                    var cardFooter = new FlowLayoutPanel
                    {
                        FlowDirection = FlowDirection.LeftToRight,
                        WrapContents = true,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        MaximumSize = new Size(bodyWidth, 0),
                        Tag = "card",
                        Margin = ScalePad(0, 5, 0, 0)
                    };
                    var lnkCollapse = new LinkLabel
                    {
                        Text = L.T("Свернуть ▴", "Collapse ▴", "收起 ▴"),
                        Font = uiSmallFont,
                        AutoSize = true,
                        Margin = ScalePad(0, 4, 10, 0)
                    };
                    lnkCollapse.LinkClicked += (_, _) => SetTextCardExpanded(entry, card, cardGrid, btnSelect, bodyWidth, expand: false);

                    var btnCopySelection = new Button
                    {
                        Text = copySelectionLabel,
                        Font = uiSmallFont,
                        AutoSize = true,
                        MinimumSize = copySelectionMinSize,
                        Padding = footerBtnPad,
                        Margin = new Padding(0)
                    };
                    btnCopySelection.Click += (_, _) =>
                    {
                        if (!string.IsNullOrEmpty(txtFull.SelectedText))
                        {
                            if (TrySetClipboardText(txtFull.SelectedText))
                                notifier?.Invoke(L.T("Выделенный фрагмент скопирован.", "Selected text copied.", "已复制选中文本。"));
                        }
                        else
                        {
                            RestoreEntry(entry, allowPaste: false);
                        }
                    };
                    cardFooter.Controls.AddRange([lnkCollapse, btnCopySelection]);
                    cardGrid.Controls.Add(cardFooter, 0, 2);
                    cardGrid.SetColumnSpan(cardFooter, 2);

                    if (!preserveOuterRedraw)
                    {
                        ThemePalette.Apply(card);
                        txtFull.SelectionStart = 0;
                        txtFull.SelectionLength = 0;
                        if (!testMode)
                            txtFull.Focus();
                    }
                }
                else
                {
                    var lblPreview = new Label
                    {
                        Text = WindowsClipboardHistoryBridge.FormatPreviewText(entry.Text, maxLines: 5, maxChars: 340),
                        Font = uiBaseFont,
                        AutoSize = true,
                        MaximumSize = new Size(bodyWidth, 0),
                        Cursor = Cursors.Hand,
                        Margin = new Padding(0)
                    };
                    if (isLongText)
                        lblPreview.Click += (_, _) => SetTextCardExpanded(entry, card, cardGrid, btnSelect, bodyWidth, expand: true);
                    else
                        lblPreview.Click += (_, _) => RestoreEntry(entry, allowPaste: true);

                    cardGrid.Controls.Add(lblPreview, 0, 1);
                    cardGrid.SetColumnSpan(lblPreview, 2);

                    if (isLongText)
                    {
                        var lnkExpand = new LinkLabel
                        {
                            Text = L.T("Раскрыть ▾", "Expand ▾", "展开 ▾"),
                            Font = uiSmallFont,
                            AutoSize = true,
                            Margin = ScalePad(0, 4, 0, 0)
                        };
                        lnkExpand.LinkClicked += (_, _) => SetTextCardExpanded(entry, card, cardGrid, btnSelect, bodyWidth, expand: true);
                        cardGrid.Controls.Add(lnkExpand, 0, 2);
                        cardGrid.SetColumnSpan(lnkExpand, 2);
                    }

                    if (!preserveOuterRedraw)
                        ThemePalette.Apply(card);
                }
            }
            finally
            {
                cardGrid.ResumeLayout(true);
                card.ResumeLayout(true);
                if (!preserveOuterRedraw)
                {
                    feedFlow.PerformLayout();
                    feedPanel.ResumeLayout(true);
                    if (expand)
                        feedPanel.ScrollControlIntoView(card);
                    SetRedraw(feedPanel, true);
                    feedPanel.Invalidate(true);
                    feedPanel.Update();
                }
            }
        }

        void RenderCards()
        {
            SetRedraw(feedPanel, false);
            feedPanel.SuspendLayout();
            feedFlow.SuspendLayout();
            try
            {
                DisposeChildren(feedFlow);
                firstVisibleEntry = null;

                int panelW = feedPanel.Width > 0
                    ? feedPanel.Width
                    : Math.Max(ScalePx(200), targetBounds.Width - form.Padding.Horizontal);
                int cardWidth = Math.Max(
                    ScalePx(180),
                    panelW - SystemInformation.VerticalScrollBarWidth - ScalePx(10));

                if (lastStatus == WindowsHistoryStatus.Disabled)
                {
                    var emptyCard = new Panel
                    {
                        Tag = "card",
                        Width = cardWidth,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Padding = ScalePad(12, 12, 12, 12),
                        Margin = ScalePad(0, 4, 0, 6)
                    };
                    var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
                    box.Controls.Add(new Label
                    {
                        Text = L.T(
                            "Встроенный журнал буфера обмена Windows (Win+V) сейчас отключён.\nMagicTray использует именно его — без фоновой слежки за паролями и без сохранения файлов на диск.",
                            "Windows built-in Clipboard History (Win+V) is currently disabled.\nMagicTray reads it directly without background password logging or disk files.",
                            "Windows 内置剪贴板历史 (Win+V) 当前未开启。\nMagicTray 直接读取系统历史记录，不在后台监听密码也不写入磁盘。"),
                        Font = uiBaseFont,
                        AutoSize = true,
                        MaximumSize = new Size(cardWidth - ScalePx(24), 0),
                        Margin = ScalePad(0, 0, 0, 10)
                    });
                    var btnEnable = new Button
                    {
                        Text = L.T("Включить историю буфера Windows", "Enable Windows Clipboard History", "开启 Windows 剪贴板历史"),
                        Tag = "primary",
                        Font = uiBaseFont,
                        AutoSize = true,
                        Padding = ScalePad(10, 4, 10, 4)
                    };
                    btnEnable.Click += (_, _) =>
                    {
                        WindowsClipboardHistoryBridge.TryEnableHistoryInRegistry();
                        _ = LoadHistoryAsync(forceReload: true);
                    };
                    box.Controls.Add(btnEnable);
                    emptyCard.Controls.Add(box);
                    feedFlow.Controls.Add(emptyCard);
                    ThemePalette.Apply(emptyCard);
                    return;
                }

                if (lastStatus is WindowsHistoryStatus.AccessDenied or WindowsHistoryStatus.Unavailable)
                {
                    var errCard = new Panel
                    {
                        Tag = "card",
                        Width = cardWidth,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Padding = ScalePad(12, 12, 12, 12),
                        Margin = ScalePad(0, 4, 0, 6)
                    };
                    var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
                    box.Controls.Add(new Label
                    {
                        Text = L.T(
                            "Windows временно не дала доступ к истории буфера обмена (окно не успело стать активным).",
                            "Windows temporarily denied clipboard history access (focus switch in progress).",
                            "Windows 暂时拒绝访问剪贴板历史（正在切换窗口焦点）。"),
                        Font = uiBaseFont,
                        AutoSize = true,
                        MaximumSize = new Size(cardWidth - ScalePx(24), 0),
                        Margin = ScalePad(0, 0, 0, 10)
                    });
                    var btnRetry = new Button
                    {
                        Text = L.T("Обновить", "Retry", "重试"),
                        Tag = "primary",
                        Font = uiBaseFont,
                        AutoSize = true,
                        Padding = ScalePad(10, 4, 10, 4)
                    };
                    btnRetry.Click += (_, _) => _ = LoadHistoryAsync(forceReload: true);
                    box.Controls.Add(btnRetry);
                    errCard.Controls.Add(box);
                    feedFlow.Controls.Add(errCard);
                    ThemePalette.Apply(errCard);
                    return;
                }

                string q = txtFilter.Text.Trim();
                var filtered = allEntries.Where(e =>
                {
                    if (curFilter == FilterMode.Text && e.IsImage) return false;
                    if (curFilter == FilterMode.Images && !e.IsImage) return false;
                    if (q.Length > 0 && (e.IsImage || e.Text?.Contains(q, StringComparison.OrdinalIgnoreCase) != true))
                        return false;
                    return true;
                }).ToList();

                lblCount.Text = $"({filtered.Count})";

                if (filtered.Count == 0)
                {
                    feedFlow.Controls.Add(new Label
                    {
                        Text = L.T(
                            "История пуста — скопируйте текст или изображение.",
                            "History is empty — copy text or an image.",
                            "历史记录为空 — 请复制文本或图片。"),
                        Tag = "muted",
                        Font = uiBaseFont,
                        AutoSize = true,
                        Margin = ScalePad(6, 12, 6, 6)
                    });
                    ThemePalette.Apply(feedFlow);
                    return;
                }

                firstVisibleEntry = filtered[0];

                foreach (var entry in filtered)
                {
                    var captured = entry;
                    bool isLongText = !entry.IsImage && WindowsClipboardHistoryBridge.IsTextTruncated(entry.Text, maxLines: 5, maxChars: 340);
                    bool isExpanded = !entry.IsImage && expandedIds.Contains(entry.Id);

                    var card = new Panel
                    {
                        Tag = "card",
                        Width = cardWidth,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Padding = ScalePad(10, 8, 10, 8),
                        Margin = ScalePad(0, 0, 0, 6),
                        Cursor = isExpanded ? Cursors.Default : Cursors.Hand
                    };

                    var cardGrid = new TableLayoutPanel
                    {
                        ColumnCount = 2,
                        RowCount = entry.IsImage ? 2 : 3,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Dock = DockStyle.Fill,
                        Tag = "card"
                    };
                    cardGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                    cardGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

                    string metaText = entry.IsImage
                        ? $"🖼 {entry.ImageWidth}×{entry.ImageHeight}  •  {entry.Timestamp:HH:mm}"
                        : (isLongText
                            ? $"📝 {entry.Timestamp:HH:mm}  •  {entry.Text?.Length ?? 0} {L.T("симв.", "ch.", "字符")}"
                            : $"📝 {entry.Timestamp:HH:mm}");
                    var metaLbl = new Label
                    {
                        Text = metaText,
                        Font = uiSmallFont,
                        Tag = "muted",
                        AutoSize = true,
                        Margin = ScalePad(0, 2, 0, 4)
                    };

                    var actionFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = new Padding(0) };

                    var btnSelect = new Button
                    {
                        Text = "✂",
                        Font = uiSmallFont,
                        AutoSize = true,
                        MinimumSize = selectBtnMinSize,
                        Padding = cardBtnPad,
                        Margin = ScalePad(0, 0, 4, 0),
                        Visible = !entry.IsImage && !isLongText && !isExpanded
                    };

                    var btnCopyOnly = new Button
                    {
                        Text = "📋",
                        Font = uiSmallFont,
                        AutoSize = true,
                        MinimumSize = copyBtnMinSize,
                        Padding = cardBtnPad,
                        Margin = ScalePad(0, 0, 4, 0)
                    };
                    btnCopyOnly.Click += (_, _) => RestoreEntry(captured, allowPaste: false);

                    var btnDel = new Button
                    {
                        Text = "✕",
                        Tag = "danger",
                        Font = uiSmallFont,
                        AutoSize = true,
                        MinimumSize = delBtnMinSize,
                        Padding = cardBtnPad,
                        Margin = new Padding(0)
                    };
                    btnDel.Click += (_, _) =>
                    {
                        if (WindowsClipboardHistoryBridge.TryDeleteItem(captured.Id))
                        {
                            expandedIds.Remove(captured.Id);
                            allEntries.RemoveAll(x => x.Id == captured.Id);
                            if (thumbCache.Remove(captured.Id, out Image? removedImg))
                                removedImg.Dispose();
                            RenderCards();
                        }
                    };

                    if (!entry.IsImage)
                    {
                        int bodyWidthForSelect = Math.Max(ScalePx(180), cardWidth - ScalePx(24));
                        btnSelect.Click += (_, _) => SetTextCardExpanded(captured, card, cardGrid, btnSelect, bodyWidthForSelect, expand: true);
                        actionFlow.Controls.AddRange([btnSelect, btnCopyOnly, btnDel]);
                    }
                    else
                    {
                        actionFlow.Controls.AddRange([btnCopyOnly, btnDel]);
                    }

                    cardGrid.Controls.Add(metaLbl, 0, 0);
                    cardGrid.Controls.Add(actionFlow, 1, 0);

                    int bodyWidth = Math.Max(ScalePx(180), cardWidth - ScalePx(24));
                    if (entry.IsImage && entry.ImageBytes is { Length: > 0 })
                    {
                        int thumbMaxH = ScalePx(165);
                        var bodyCtrl = new PictureBox
                        {
                            Image = GetOrCreateThumb(entry, bodyWidth, thumbMaxH),
                            Width = bodyWidth,
                            Height = thumbMaxH,
                            SizeMode = PictureBoxSizeMode.Zoom,
                            Cursor = Cursors.Hand,
                            Margin = new Padding(0)
                        };
                        cardGrid.Controls.Add(bodyCtrl, 0, 1);
                        cardGrid.SetColumnSpan(bodyCtrl, 2);

                        EventHandler clickPaste = (_, _) => RestoreEntry(captured, allowPaste: true);
                        card.Click += clickPaste;
                        cardGrid.Click += clickPaste;
                        metaLbl.Click += clickPaste;
                        bodyCtrl.Click += clickPaste;
                    }
                    else
                    {
                        SetTextCardExpanded(captured, card, cardGrid, btnSelect, bodyWidth, expand: isExpanded, preserveOuterRedraw: true);

                        EventHandler onCardClick = (_, _) =>
                        {
                            if (expandedIds.Contains(captured.Id))
                                return;
                            if (isLongText)
                                SetTextCardExpanded(captured, card, cardGrid, btnSelect, bodyWidth, expand: true);
                            else
                                RestoreEntry(captured, allowPaste: true);
                        };
                        card.Click += onCardClick;
                        cardGrid.Click += onCardClick;
                        metaLbl.Click += onCardClick;
                    }

                    card.Controls.Add(cardGrid);
                    feedFlow.Controls.Add(card);
                }

                ThemePalette.Apply(feedFlow);
            }
            finally
            {
                feedFlow.ResumeLayout(true);
                feedPanel.ResumeLayout(true);
                SetRedraw(feedPanel, true);
                feedPanel.Invalidate(true);
                feedPanel.Update();
            }
        }

        async Task LoadHistoryAsync(bool forceReload = false)
        {
            if (forceReload || allEntries.Count == 0)
            {
                DisposeChildren(feedFlow);
                feedFlow.Controls.Add(new Label
                {
                    Text = L.T("Загрузка истории Windows...", "Loading Windows clipboard history...", "正在加载 Windows 剪贴板..."),
                    Tag = "muted",
                    Font = uiBaseFont,
                    AutoSize = true,
                    Margin = ScalePad(6, 12, 6, 6)
                });
                ThemePalette.Apply(feedFlow);
                feedPanel.Invalidate(true);
                feedPanel.Update();
            }

            try
            {
                var (status, loaded) = await Task.Run(() => WindowsClipboardHistoryBridge.ReadHistory(25));
                for (int attempt = 0; attempt < 2 && status == WindowsHistoryStatus.AccessDenied && !form.IsDisposed; attempt++)
                {
                    await Task.Delay(70);
                    if (form.IsDisposed)
                        return;
                    form.Activate();
                    SetForegroundWindow(form.Handle);
                    (status, loaded) = await Task.Run(() => WindowsClipboardHistoryBridge.ReadHistory(25));
                }

                if (form.IsDisposed)
                    return;
                lastStatus = status;
                allEntries = loaded;
                RenderCards();
            }
            catch (Exception ex)
            {
                AppLog.Error("Clipboard flyout load failed", ex);
                if (!form.IsDisposed)
                {
                    lastStatus = WindowsHistoryStatus.Unavailable;
                    allEntries = [];
                    RenderCards();
                }
            }
        }

        void SetFilter(FilterMode mode, Button activeBtn)
        {
            curFilter = mode;
            btnAll.Tag = ReferenceEquals(btnAll, activeBtn) ? "primary" : null;
            btnText.Tag = ReferenceEquals(btnText, activeBtn) ? "primary" : null;
            btnImg.Tag = ReferenceEquals(btnImg, activeBtn) ? "primary" : null;
            ThemePalette.Apply(pillFlow);
            RenderCards();
        }

        btnAll.Click += (_, _) => SetFilter(FilterMode.All, btnAll);
        btnText.Click += (_, _) => SetFilter(FilterMode.Text, btnText);
        btnImg.Click += (_, _) => SetFilter(FilterMode.Images, btnImg);
        txtFilter.TextChanged += (_, _) => RenderCards();
        txtFilter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && firstVisibleEntry is { } topItem)
            {
                e.SuppressKeyPress = true;
                RestoreEntry(topItem, allowPaste: true);
            }
        };

        btnClear.Click += (_, _) =>
        {
            if (WindowsClipboardHistoryBridge.TryClearHistory())
            {
                DisposeImages();
                expandedIds.Clear();
                allEntries.Clear();
                RenderCards();
            }
        };

        btnHotkey.Click += (_, _) =>
        {
            if (ownerService is null)
                return;
            ownerService._modalOpen = true;
            try
            {
                if (ownerService.ShowHotkeyPickerDialog(form))
                {
                    btnHotkey.MinimumSize = Size.Empty;
                    btnHotkey.Text = "⌨ " + FormatHotkeyLabel();
                    EnsureButtonsFit(hdrToolFlow);
                }
            }
            finally
            {
                ownerService._modalOpen = false;
                if (!form.IsDisposed)
                    form.Activate();
            }
        };

        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CloseFlyoutNow();
            }
        };
        form.Deactivate += (_, _) =>
        {
            if (!testMode && (ownerService is null || !ownerService._modalOpen) && !pinned && !form.IsDisposed)
                CloseFlyoutNow();
        };
        form.FormClosed += (_, _) =>
        {
            cardTip.Dispose();
            scaledTestBaseFont?.Dispose();
            scaledTestSmallFont?.Dispose();
            scaledTestBoldFont?.Dispose();
            DisposeImages();
            if (ownerService is not null && ReferenceEquals(ownerService._activeFlyout, form))
                ownerService._activeFlyout = null;
            form.Dispose();
        };

        if (preloadedEntries is not null)
        {
            lastStatus = WindowsHistoryStatus.Success;
            allEntries = [.. preloadedEntries];
            _ = form.Handle;
            form.PerformLayout();
            RenderCards();
        }
        else
        {
            form.Shown += (_, _) =>
            {
                form.Activate();
                SetForegroundWindow(form.Handle);
                txtFilter.Focus();
                _ = LoadHistoryAsync();
            };
        }

        return form;
    }

    internal Form BuildHotkeyPickerFormForTest()
        => CreateHotkeyPickerForm(owner: null, out _);

    private Form CreateHotkeyPickerForm(IWin32Window? owner, out Func<(uint Mods, uint Key)> getPickedCombo)
    {
        uint pickedMod = !HardwareSettings.HasCustomClipboardHotkey && _activeMods != 0 && _activeKey != 0
            ? _activeMods
            : HardwareSettings.ClipboardHotkeyModifiers;
        uint pickedKey = !HardwareSettings.HasCustomClipboardHotkey && _activeMods != 0 && _activeKey != 0
            ? _activeKey
            : HardwareSettings.ClipboardHotkeyKey;

        var form = new Form
        {
            Text = L.T("Хоткей буфера обмена", "Clipboard hotkey", "剪贴板快捷键"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            KeyPreview = true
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
            Text = L.T("Нажмите сочетание (Ctrl / Alt / Shift + клавиша):", "Press shortcut (Ctrl / Alt / Shift + key):", "请按下组合键（Ctrl / Alt / Shift + 按键）："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        });

        var box = new TextBox
        {
            Width = ThemePalette.Scale(form, 320),
            ReadOnly = true,
            TextAlign = HorizontalAlignment.Center,
            Font = ThemePalette.TitleFont,
            Text = FormatCombo(pickedMod, pickedKey),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblStatus = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 320), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0), DialogResult = DialogResult.OK };
        var btnDisable = new Button { Text = L.T("Отключить", "Disable", "禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnDisable, btnCancel]);

        void UpdateStatus()
        {
            if (pickedMod == 0 || pickedKey == 0)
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
                    "clipboard",
                    (m, k) => (_hotkeyRegistered && (m & 0x000Fu) == (_activeMods & 0x000Fu) && k == _activeKey)
                        || ProbeHotkeyAvailability(m, k));
                lblStatus.Text = CustomHotkeyManager.FormatValidationMessage(check);
                lblStatus.Tag = check.HasConflict ? "danger" : "success";
                btnSave.Enabled = check.Kind is CustomHotkeyManager.HotkeyConflictKind.None
                    or CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp;
            }
            ThemePalette.Apply(lblStatus);
            if (form.IsHandleCreated)
                ThemePalette.EnsureFormFitsContent(form);
        }

        btnDisable.Click += (_, _) =>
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
            if (e.Control) mod |= ModControl;
            if (e.Alt) mod |= ModAlt;
            if (e.Shift) mod |= ModShift;
            if (mod == 0)
            {
                box.Text = L.T("Нужен Ctrl, Alt или Shift", "Requires Ctrl, Alt or Shift", "需要 Ctrl、Alt 或 Shift");
                return;
            }

            pickedMod = mod;
            pickedKey = (uint)e.KeyCode;
            box.Text = FormatCombo(pickedMod, pickedKey);
            UpdateStatus();
        };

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

        getPickedCombo = () => (pickedMod, pickedKey);
        return form;
    }

    internal bool ShowHotkeyPickerDialog(IWin32Window? owner = null)
    {
        using var captureSuspension = CustomHotkeyManager.SuspendAllHotkeysForCapture();
        using var form = CreateHotkeyPickerForm(owner, out var getPickedCombo);

        if (ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK)
        {
            var (pickedMod, pickedKey) = getPickedCombo();
            HardwareSettings.ClipboardHotkeyModifiers = pickedMod;
            HardwareSettings.ClipboardHotkeyKey = pickedKey;
            if (pickedMod == 0 || pickedKey == 0)
            {
                _ = RegisterHotkey();
                _notify?.Invoke(L.T(
                    "Хоткей истории буфера обмена отключён.",
                    "Clipboard history hotkey disabled.",
                    "剪贴板历史快捷键已禁用。"));
                return true;
            }

            HardwareSettings.ClipboardHistoryEnabled = true;
            bool ok = RegisterHotkey();
            if (!ok)
            {
                _notify?.Invoke(L.T(
                    "Сочетание клавиш занято другой программой.",
                    "Shortcut is already in use by another app.",
                    "此快捷键已被其他程序占用。"));
            }
            else
            {
                _notify?.Invoke(L.T(
                    $"Хоткей истории буфера обмена: {FormatHotkeyLabel()}.",
                    $"Clipboard history hotkey: {FormatHotkeyLabel()}.",
                    $"剪贴板历史快捷键：{FormatHotkeyLabel()}。"));
            }
            return true;
        }
        return false;
    }

    private static void TryPasteToWindow(IntPtr targetHwnd)
    {
        try
        {
            if (targetHwnd == IntPtr.Zero)
                return;
            SetForegroundWindow(targetHwnd);
            Thread.Sleep(25);

            var inputs = new INPUT[4];
            inputs[0] = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl } };
            inputs[1] = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkV } };
            inputs[2] = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkV, dwFlags = KeyeventfKeyup } };
            inputs[3] = new INPUT { type = InputKeyboard, ki = new KEYBDINPUT { wVk = VkControl, dwFlags = KeyeventfKeyup } };
            _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_activeFlyout is { IsDisposed: false })
        {
            try { _activeFlyout.Close(); } catch { }
        }
        if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            _ = UnregisterHotKey(_hwnd, ClipboardHotkeyId);
            _hotkeyRegistered = false;
        }
        _activeMods = 0;
        _activeKey = 0;
    }
}
