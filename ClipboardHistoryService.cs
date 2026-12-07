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
        [FieldOffset(8)] public KEYBDINPUT ki;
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

    private enum FilterMode { All = 0, Text = 1, Images = 2 }

    private sealed class ClipboardPopoverForm : Form
    {
        internal Action? CloseAnimated;

        public ClipboardPopoverForm()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(ThemePalette.Current.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    private readonly IntPtr _hwnd;
    private Action<string>? _notify;
    private bool _hotkeyRegistered;
    private static uint _activeMods;
    private static uint _activeKey;
    private ClipboardPopoverForm? _activeFlyout;
    private bool _modalOpen;
    private bool _disposed;

    internal static readonly (uint Mods, uint Key)[] DefaultFallbackCombos =
    [
        (ModControl | ModAlt, (uint)Keys.V),
        (ModAlt | ModShift, (uint)Keys.V),
        (ModControl | ModAlt, (uint)Keys.B)
    ];

    internal bool IsHotkeyActive => _hotkeyRegistered;
    internal bool IsHotkeyConflicted => !_hotkeyRegistered && HardwareSettings.ClipboardHotkeyModifiers != 0 && HardwareSettings.ClipboardHotkeyKey != 0;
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
        _activeMods = 0;
        _activeKey = 0;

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

        _hotkeyRegistered = RegisterHotKey(_hwnd, ClipboardHotkeyId, mods | ModNoRepeat, key);
        if (_hotkeyRegistered)
        {
            _activeMods = mods;
            _activeKey = key;
        }
        else
        {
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

        IntPtr targetWindow = GetForegroundWindow();
        var notifier = notify ?? _notify;

        var form = new ClipboardPopoverForm
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            TopMost = true,
            KeyPreview = true
        };
        _activeFlyout = form;

        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        var targetBounds = CalculateRightDrawerBounds(
            wa,
            ThemePalette.Scale(form, 480),
            ThemePalette.Scale(form, 680),
            ThemePalette.Scale(form, 10));

        form.Size = targetBounds.Size;
        form.Location = new Point(wa.Right, targetBounds.Y);
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        bool pinned = false;
        bool closingSlide = false;
        var slideTimer = new System.Windows.Forms.Timer { Interval = 10 };
        int slideStartX = wa.Right;
        int slideEndX = targetBounds.X;
        long slideStartTick = 0;
        int slideDurationMs = 150;
        bool closeAfterSlide = false;

        void StartSlide(int fromX, int toX, int durationMs, bool closeOnEnd)
        {
            slideStartX = fromX;
            slideEndX = toX;
            slideDurationMs = Math.Max(1, durationMs);
            closeAfterSlide = closeOnEnd;
            slideStartTick = Environment.TickCount64;
            slideTimer.Start();
        }

        void CloseWithSlide(bool instant = false)
        {
            if (form.IsDisposed)
                return;
            if (instant)
            {
                slideTimer.Stop();
                form.Close();
                return;
            }
            if (closingSlide)
                return;
            closingSlide = true;
            StartSlide(form.Left, wa.Right, 110, closeOnEnd: true);
        }

        form.CloseAnimated = () => CloseWithSlide(instant: false);
        slideTimer.Tick += (_, _) =>
        {
            if (form.IsDisposed)
            {
                slideTimer.Stop();
                return;
            }
            double t = Math.Clamp((Environment.TickCount64 - slideStartTick) / (double)slideDurationMs, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - t, 3.0);
            form.Left = (int)Math.Round(slideStartX + (slideEndX - slideStartX) * ease);
            if (t >= 1.0)
            {
                slideTimer.Stop();
                form.Left = slideEndX;
                if (closeAfterSlide)
                    form.Close();
            }
        };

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
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var titleFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var lblTitle = new Label
        {
            Text = L.T("Буфер обмена Windows", "Windows Clipboard", "Windows 剪贴板"),
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 0)
        };
        var lblCount = new Label
        {
            Text = "…",
            Tag = "muted",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 0, 0)
        };
        titleFlow.Controls.AddRange([lblTitle, lblCount]);

        var hdrBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
        var btnPin = new Button
        {
            Text = "📌",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var btnHotkey = new Button
        {
            Text = "⌨ " + FormatHotkeyLabel(),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var btnClear = new Button
        {
            Text = L.T("Очистить", "Clear", "清空"),
            Tag = "danger",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var btnClose = new Button
        {
            Text = "✕",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 7, 2, 7, 2),
            Margin = new Padding(0)
        };
        btnPin.Click += (_, _) =>
        {
            pinned = !pinned;
            btnPin.Tag = pinned ? "primary" : null;
            ThemePalette.Apply(btnPin);
        };
        btnClose.Click += (_, _) => CloseWithSlide();
        hdrBtns.Controls.AddRange([btnPin, btnHotkey, btnClear, btnClose]);

        header.Controls.Add(titleFlow, 0, 0);
        header.Controls.Add(hdrBtns, 1, 0);
        root.Controls.Add(header, 0, 0);

        // --- 2. Поиск ---
        var txtFilter = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = L.T("Поиск в истории Windows (Enter — вставить первый)...", "Search Windows history (Enter to paste top)...", "搜索剪贴板（Enter 粘贴第一条）..."),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        root.Controls.Add(txtFilter, 0, 1);

        // --- 3. Фильтры и Автовставка ---
        var filterBar = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var pillFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        FilterMode curFilter = FilterMode.All;
        var btnAll = new Button { Text = L.T("Все", "All", "全部"), Tag = "primary", Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0) };
        var btnText = new Button { Text = L.T("Текст", "Text", "文本"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0) };
        var btnImg = new Button { Text = L.T("Картинки", "Images", "图片"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = new Padding(0) };
        pillFlow.Controls.AddRange([btnAll, btnText, btnImg]);

        var cbAutoPaste = new CheckBox
        {
            Text = L.T("Автовставка", "Auto-paste", "自动粘贴"),
            Checked = HardwareSettings.ClipboardAutoPaste,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = ThemePalette.ScalePadding(form, 6, 3, 0, 0)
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

        form.Controls.Add(root);
        ThemePalette.Apply(form);

        var liveImages = new List<Image>();
        var allEntries = new List<WindowsClipboardEntry>();
        WindowsHistoryStatus lastStatus = WindowsHistoryStatus.Success;
        WindowsClipboardEntry? firstVisibleEntry = null;

        void DisposeImages()
        {
            foreach (var img in liveImages)
                img.Dispose();
            liveImages.Clear();
        }

        void RestoreEntry(WindowsClipboardEntry entry, bool allowPaste)
        {
            if (WindowsClipboardHistoryBridge.TryRestoreItem(entry.Id))
            {
                bool shouldPaste = allowPaste && HardwareSettings.ClipboardAutoPaste && targetWindow != IntPtr.Zero;
                if (shouldPaste)
                {
                    CloseWithSlide(instant: true);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(55);
                        TryPasteToWindow(targetWindow);
                    });
                }
                else
                {
                    if (!pinned)
                        CloseWithSlide(instant: true);
                    notifier?.Invoke(L.T("Скопировано в буфер обмена.", "Copied to clipboard.", "已复制到剪贴板。"));
                }
            }
        }

        int lastRenderedWidth = 0;

        void RenderCards()
        {
            feedFlow.SuspendLayout();
            DisposeImages();
            feedFlow.Controls.Clear();
            firstVisibleEntry = null;

            lastRenderedWidth = feedPanel.ClientSize.Width;
            int cardWidth = Math.Max(
                ThemePalette.Scale(form, 340),
                feedPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - ThemePalette.Scale(form, 10));

            if (lastStatus == WindowsHistoryStatus.Disabled)
            {
                var emptyCard = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 12),
                    Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 6)
                };
                var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
                box.Controls.Add(new Label
                {
                    Text = L.T(
                        "Встроенный журнал буфера обмена Windows (Win+V) сейчас отключён.\nMagicTray использует именно его — без фоновой слежки за паролями и без сохранения файлов на диск.",
                        "Windows built-in Clipboard History (Win+V) is currently disabled.\nMagicTray reads it directly without background password logging or disk files.",
                        "Windows 内置剪贴板历史 (Win+V) 当前未开启。\nMagicTray 直接读取系统历史记录，不在后台监听密码也不写入磁盘。"),
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
                });
                var btnEnable = new Button
                {
                    Text = L.T("Включить историю буфера Windows", "Enable Windows Clipboard History", "开启 Windows 剪贴板历史"),
                    Tag = "primary",
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4)
                };
                btnEnable.Click += (_, _) =>
                {
                    WindowsClipboardHistoryBridge.TryEnableHistoryInRegistry();
                    _ = LoadHistoryAsync();
                };
                box.Controls.Add(btnEnable);
                emptyCard.Controls.Add(box);
                feedFlow.Controls.Add(emptyCard);
                ThemePalette.Apply(emptyCard);
                feedFlow.ResumeLayout(true);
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
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(form, 6, 12, 6, 6)
                });
                ThemePalette.Apply(feedFlow);
                feedFlow.ResumeLayout(true);
                return;
            }

            firstVisibleEntry = filtered[0];

            foreach (var entry in filtered)
            {
                var captured = entry;
                var card = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 10, 8, 10, 8),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6),
                    Cursor = Cursors.Hand
                };

                var cardGrid = new TableLayoutPanel
                {
                    ColumnCount = 2,
                    RowCount = 2,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Dock = DockStyle.Fill,
                    Tag = "card"
                };
                cardGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                cardGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

                var metaLbl = new Label
                {
                    Text = entry.IsImage
                        ? $"🖼 {entry.ImageWidth}×{entry.ImageHeight}  •  {entry.Timestamp:HH:mm}"
                        : $"📝 {entry.Timestamp:HH:mm}",
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 4)
                };

                var actionFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                var btnCopyOnly = new Button
                {
                    Text = "📋",
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(form, 5, 1, 5, 1),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
                };
                btnCopyOnly.Click += (_, _) => RestoreEntry(captured, allowPaste: false);

                var btnDel = new Button
                {
                    Text = "✕",
                    Tag = "danger",
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(form, 5, 1, 5, 1),
                    Margin = new Padding(0)
                };
                btnDel.Click += (_, _) =>
                {
                    if (WindowsClipboardHistoryBridge.TryDeleteItem(captured.Id))
                    {
                        allEntries.RemoveAll(x => x.Id == captured.Id);
                        RenderCards();
                    }
                };
                actionFlow.Controls.AddRange([btnCopyOnly, btnDel]);

                cardGrid.Controls.Add(metaLbl, 0, 0);
                cardGrid.Controls.Add(actionFlow, 1, 0);

                Control bodyCtrl;
                if (entry.IsImage && entry.ImageBytes is { Length: > 0 } imgBytes)
                {
                    Image? thumb = null;
                    try
                    {
                        using var ms = new MemoryStream(imgBytes);
                        using var raw = Image.FromStream(ms);
                        thumb = new Bitmap(raw);
                        liveImages.Add(thumb);
                    }
                    catch { }

                    bodyCtrl = new PictureBox
                    {
                        Image = thumb,
                        Width = cardWidth - ThemePalette.Scale(form, 24),
                        Height = ThemePalette.Scale(form, 165),
                        SizeMode = PictureBoxSizeMode.Zoom,
                        Cursor = Cursors.Hand,
                        Margin = new Padding(0)
                    };
                }
                else
                {
                    bodyCtrl = new Label
                    {
                        Text = WindowsClipboardHistoryBridge.FormatPreviewText(entry.Text, maxLines: 5, maxChars: 340),
                        AutoSize = true,
                        MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                        Cursor = Cursors.Hand,
                        Margin = new Padding(0)
                    };
                }

                cardGrid.Controls.Add(bodyCtrl, 0, 1);
                cardGrid.SetColumnSpan(bodyCtrl, 2);
                card.Controls.Add(cardGrid);

                EventHandler clickPaste = (_, _) => RestoreEntry(captured, allowPaste: true);
                card.Click += clickPaste;
                cardGrid.Click += clickPaste;
                metaLbl.Click += clickPaste;
                bodyCtrl.Click += clickPaste;

                feedFlow.Controls.Add(card);
            }

            ThemePalette.Apply(feedFlow);
            feedFlow.ResumeLayout(true);
        }

        async Task LoadHistoryAsync()
        {
            feedFlow.Controls.Clear();
            feedFlow.Controls.Add(new Label
            {
                Text = L.T("Загрузка истории Windows...", "Loading Windows clipboard history...", "正在加载 Windows 剪贴板..."),
                Tag = "muted",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 6, 12, 6, 6)
            });
            ThemePalette.Apply(feedFlow);

            try
            {
                var (status, loaded) = await Task.Run(() => WindowsClipboardHistoryBridge.ReadHistory(25));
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
                allEntries.Clear();
                RenderCards();
            }
        };

        btnHotkey.Click += (_, _) =>
        {
            _modalOpen = true;
            try
            {
                if (ShowHotkeyPickerDialog(form))
                    btnHotkey.Text = "⌨ " + FormatHotkeyLabel();
            }
            finally
            {
                _modalOpen = false;
                if (!form.IsDisposed)
                    form.Activate();
            }
        };

        feedPanel.Resize += (_, _) =>
        {
            if (!form.IsDisposed && allEntries.Count > 0 && Math.Abs(feedPanel.ClientSize.Width - lastRenderedWidth) >= 4)
                RenderCards();
        };

        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CloseWithSlide();
            }
        };
        form.Deactivate += (_, _) =>
        {
            if (!_modalOpen && !pinned && !form.IsDisposed)
                CloseWithSlide();
        };
        form.FormClosed += (_, _) =>
        {
            slideTimer.Stop();
            slideTimer.Dispose();
            DisposeImages();
            if (ReferenceEquals(_activeFlyout, form))
                _activeFlyout = null;
            form.Dispose();
            ProcessEfficiency.TrimWorkingSet();
        };
        form.Shown += (_, _) =>
        {
            StartSlide(wa.Right, targetBounds.X, 150, closeOnEnd: false);
            txtFilter.Focus();
            _ = LoadHistoryAsync();
        };

        form.Show();
        SetForegroundWindow(form.Handle);
    }

    internal bool ShowHotkeyPickerDialog(IWin32Window? owner = null)
    {
        using var form = new Form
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

        uint pickedMod = HardwareSettings.ClipboardHotkeyModifiers;
        uint pickedKey = HardwareSettings.ClipboardHotkeyKey;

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
            Text = FormatHotkeyLabel(),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 12)
        };

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0), DialogResult = DialogResult.OK };
        var btnDisable = new Button { Text = L.T("Отключить", "Disable", "禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnDisable, btnCancel]);

        btnDisable.Click += (_, _) =>
        {
            pickedMod = 0;
            pickedKey = 0;
            box.Text = L.T("Выкл", "Off", "关闭");
        };

        form.KeyDown += (_, e) =>
        {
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
            var parts = new List<string>(4);
            if (e.Control) parts.Add("Ctrl");
            if (e.Alt) parts.Add("Alt");
            if (e.Shift) parts.Add("Shift");
            parts.Add(CustomHotkeyManager.FormatKeyName(e.KeyCode));
            box.Text = string.Join(" + ", parts);
        };

        root.Controls.Add(box);
        root.Controls.Add(btns);
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);

        if (form.ShowDialog(owner) == DialogResult.OK)
        {
            HardwareSettings.ClipboardHotkeyModifiers = pickedMod;
            HardwareSettings.ClipboardHotkeyKey = pickedKey;
            bool ok = RegisterHotkey();
            if (!ok && pickedMod != 0 && pickedKey != 0)
            {
                _notify?.Invoke(L.T(
                    "Сочетание клавиш занято другой программой.",
                    "Shortcut is already in use by another app.",
                    "此快捷键已被其他程序占用。"));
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
