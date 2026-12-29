using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Компактное безрамочное стилизованное меню трея:
/// - верхний ряд маленьких иконок быстрых функций (до 6, порядок и состав настраиваются);
///   раскрываемые пункты подменяют список команд ниже (внутри текущей высоты меню);
/// - живая бегущая/сменная строка событий, статусов и полезных подсказок (таймер только при открытом меню);
/// - тонкий стилизованный скроллбар в цветах текущей темы (без системной светлой полосы);
/// - нижний ряд из 4 компактных иконок (Конструктор трея, Справка и контакты, Автозапуск, Выход).
/// </summary>
internal sealed class StyledTrayMenuPopup : Form
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private const int WmSetRedraw = 0x000B;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const int WmXButtonUp = 0x020C;
    private const int XButton1 = 1;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private const int HoverOpenDelayMs = 220;
    private const int HoverCloseDelayMs = 260;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private static float ResolveTargetMonitorDpiScale(Point targetPoint, Control fallbackControl)
    {
        if (ThemePalette.DpiScaleOverrideForTest is { } ov && ov > 0.1f)
            return ov;
        try
        {
            const uint MonitorDefaultToNearest = 2;
            const int MdtEffectiveDpi = 0;
            IntPtr hmon = MonitorFromPoint(targetPoint, MonitorDefaultToNearest);
            if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX >= 72)
                return Math.Max(1f, dpiX / 96f);
        }
        catch { }
        return fallbackControl.DeviceDpi > 0 ? Math.Max(1f, fallbackControl.DeviceDpi / 96f) : 1f;
    }

    internal sealed record QuickHeaderItem(
        string ActionId,
        string Tooltip,
        Action? OnClick,
        bool IsActive = false,
        IReadOnlyList<CapturedTrayMenuEntry>? Children = null,
        Func<IReadOnlyList<CapturedTrayMenuEntry>?>? ChildrenFactory = null)
    {
        private bool _lazyEvaluated;
        private IReadOnlyList<CapturedTrayMenuEntry>? _lazyChildren;

        internal bool HasChildren => (Children is { Count: > 0 }) || ChildrenFactory is not null;

        internal IReadOnlyList<CapturedTrayMenuEntry>? ResolveChildren()
        {
            if (Children is { Count: > 0 })
                return Children;
            if (!_lazyEvaluated)
            {
                _lazyEvaluated = true;
                _lazyChildren = ChildrenFactory?.Invoke();
            }
            return _lazyChildren;
        }
    }

    internal enum TickerPriority
    {
        Critical = 0,
        Warning = 1,
        Active = 2,
        Tip = 3
    }

    internal sealed record StatusPillItem(
        string Id,
        string ShortLabel,
        string Tooltip,
        Action OnClick,
        bool IsWarning = false);

    internal sealed record TickerItem(
        string Text,
        Action? OnClick = null,
        bool IsWarning = false,
        string? Id = null,
        TickerPriority Priority = TickerPriority.Active,
        bool CanDismiss = false,
        bool SnoozeOnDismiss = false,
        Action? OnDismiss = null,
        string? Tooltip = null,
        bool DismissOnClick = false);

    private readonly Action<Action>? _scheduleAction;
    private readonly System.Windows.Forms.Timer _focusTimer;
    private readonly System.Windows.Forms.Timer _hoverOpenTimer;
    private readonly System.Windows.Forms.Timer _hoverCloseTimer;
    private readonly long _ignoreDeactivateUntilTick;
    private readonly IReadOnlyList<QuickHeaderItem> _quickItems;
    private readonly IReadOnlyList<StatusPillItem> _statusPills;
    private readonly HardwareSettings.TrayHeaderMode _headerMode;
    private readonly IReadOnlyList<CapturedTrayMenuEntry> _entries;
    private readonly List<(string Title, IReadOnlyList<CapturedTrayMenuEntry> Entries)> _navStack = [];
    private readonly List<QuickIconButton> _quickButtons = [];
    private readonly ThemePalette.WrappedToolTip _tip;
    private readonly XButtonBackMessageFilter _xButtonFilter;
    private Panel? _iconsRow;
    private Panel? _pillsRow;
    private HeaderPillToggleButton? _pillToggleBtn;
    private bool _showingPills;

    private SubMenuFlyoutForm? _activeFlyout;
    private Control? _activeFlyoutAnchor;
    private string? _activeFlyoutTitle;
    private Control? _pendingHoverAnchor;
    private string? _pendingHoverTitle;
    private IReadOnlyList<CapturedTrayMenuEntry>? _pendingHoverEntries;
    private bool _showingFlyout;

    internal int NavigationDepthForTest => _navStack.Count;
    internal int ScrollOffsetForTest => _scrollOffset;
    internal bool IsHoverFlyoutOpenForTest => _activeFlyout is { IsDisposed: false, Visible: true };
    internal string? ActiveFlyoutTitleForTest => _activeFlyoutTitle;
    internal void ShowHoverFlyoutForTest(Control anchorRow, string title, IReadOnlyList<CapturedTrayMenuEntry> entries)
        => ShowHoverFlyout(anchorRow, title, entries);
    internal void CloseHoverFlyoutForTest() => CloseHoverFlyout();
    internal void OpenSubMenuForTest(string title, IReadOnlyList<CapturedTrayMenuEntry> entries) => NavigateIntoSubMenu(title, entries);
    internal void NavigateBackForTest() => NavigateBack();
    internal bool HandleXButton1BackForTest() => HandleXButton1Back();

    private int _expandedHeaderIndex = -1;
    private int _scrollOffset;
    private Control? _activeParentRow;
    private Control? _lastActiveChildRow;
    private TableLayoutPanel? _scrollFrame;
    private ViewportPanel? _viewport;
    private FlowLayoutPanel? _listPanel;
    private ThemedScrollTrack? _scrollTrack;
    private LiveTickerBar? _tickerBar;
    private Control? _iconStrip;
    private Control? _footerSep;
    private Control? _footerStrip;
    private bool _closed;

    internal int QuickButtonDimmedCountForTest => _quickButtons.Count(b => b.IsDimmedForTest);
    internal HardwareSettings.TrayHeaderMode HeaderModeForTest => _headerMode;
    internal bool IsShowingPillsForTest => _showingPills;
    internal bool PillToggleBadgeVisibleForTest => _pillToggleBtn is { Visible: true };
    internal void ToggleHeaderPillsForTest() => SetHeaderShowingPills(!_showingPills);
    internal bool TickerVisibleForTest => _tickerBar is { Visible: true };
    internal string? CurrentTickerTextForTest => _tickerBar?.CurrentItemText;
    internal int TickerCountForTest => _tickerBar?.ItemCount ?? 0;
    internal void DismissCurrentTickerForTest() => _tickerBar?.DismissCurrent();
    internal void ClickCurrentTickerForTest() => _tickerBar?.ClickCurrentForTest();
    internal void StepTickerForTest(int delta) => _tickerBar?.StepItem(delta);
    internal bool HasSearchTextBoxForTest => Controls.Cast<Control>().Any(ContainsTextBox);
    internal int ListViewportHeightForTest => _scrollFrame?.Height ?? 0;
    internal List<(string Text, bool IsDimmed, bool IsExpanded, int Indent)> GetRowStatesForTest()
    {
        var result = new List<(string, bool, bool, int)>();
        if (_listPanel is null)
            return result;
        foreach (Control c in _listPanel.Controls)
        {
            if (c is FlatMenuRowButton row)
                result.Add((row.Text, row.IsDimmedForTest, row.IsExpandedForTest, row.IndentForTest));
        }
        return result;
    }

    private static bool ContainsTextBox(Control root)
    {
        if (root is TextBox)
            return true;
        foreach (Control ch in root.Controls)
        {
            if (ContainsTextBox(ch))
                return true;
        }
        return false;
    }

    protected override bool ShowWithoutActivation => false;

    internal static Form CreateForLayoutTest()
    {
        var quick = new List<QuickHeaderItem>
        {
            new("open_deck", L.T("Открыть Пульт MagicTray", "Open Control Deck", "打开控制台"), static () => { }, IsActive: true),
            new("profiles", L.T("Профили сессии", "Session Profiles", "配置方案"), null, IsActive: false, Children:
            [
                new(L.T("Игровой", "Gaming", "游戏"), true, true, false, static () => { }, null, null),
                new(L.T("Тихий офис", "Quiet Office", "安静办公"), true, false, false, static () => { }, null, null)
            ]),
            new("dgpu_toggle", "dGPU ON/OFF", static () => { }, IsActive: false),
            new("charge_limit", L.T("Лимит заряда", "Charge limit", "充电限制"), null, IsActive: true, Children:
            [
                new(L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"), true, true, false, static () => { }, null, null)
            ]),
            new("live_mini_monitor", L.T("Мини-монитор", "Mini-Monitor", "迷你监控"), static () => { }, IsActive: false),
            new("apps_uninstall", L.T("Установка и удаление программ", "Programs & Apps", "应用与卸载"), static () => { }, IsActive: false)
        };
        var tickers = new List<TickerItem>
        {
            new(L.T("Профиль «Баланс» • Макс. ядра ≤ 1800 МГц • АКБ: 84%", "Profile: Balanced • Core cap ≤ 1800 MHz • Battery: 84%", "配置：平衡 • 核心上限 ≤ 1800 MHz"), static () => { }, IsWarning: false),
            new(L.T("⬆ Доступно обновление MagicTray v1.6.2", "⬆ MagicTray v1.6.2 update available", "⬆ 有可用更新 v1.6.2"), static () => { }, IsWarning: true)
        };
        var sampleEntries = new List<CapturedTrayMenuEntry>
        {
            new(L.T("Режим BIOS: Баланс", "BIOS Mode: Balanced", "BIOS 模式：平衡"), true, true, false, static () => { }, null, null),
            new(L.T("Подсветка клавиатуры", "Keyboard backlight", "键盘背光"), true, false, false, null,
                [new CapturedTrayMenuEntry(L.T("Выкл", "Off", "关闭"), true, true, false, static () => { }, null, null)],
                null),
            new(L.T("Доп. настройки", "More settings", "更多设置"), true, false, false, null,
                [new CapturedTrayMenuEntry(L.T("Установка и удаление программ...", "Programs & Apps...", "应用与程序卸载..."), true, false, false, static () => { }, null, null)],
                null,
                TrayMenuEntryRole.MoreSettingsSubMenu)
        };
        return new StyledTrayMenuPopup(
            quick,
            tickers,
            sampleEntries,
            onOpenConstructor: static () => { },
            onOpenHelp: static () => { },
            onToggleStartup: static () => { },
            startupEnabled: true,
            onExit: static () => { },
            scheduleAction: null);
    }

    internal static StyledTrayMenuPopup CreateForScreenshot()
    {
        var quick = new List<QuickHeaderItem>
        {
            new("open_deck", L.T("Пульт MagicTray", "Control Deck", "控制台"), static () => { }, IsActive: true),
            new("profiles", L.T("Профили", "Profiles", "配置"), null, IsActive: true, Children:
            [
                new(L.T("1. От батареи (Офис)", "1. Battery (Office)", "1. 电池办公"), true, false, false, static () => { }, null, null),
                new(L.T("3. Игровой", "3. Gaming", "3. 游戏模式"), true, true, false, static () => { }, null, null)
            ]),
            new("dgpu_toggle", "dGPU ON/OFF", static () => { }, IsActive: false),
            new("charge_limit", L.T("Заряд АКБ", "Charge limit", "充电限制"), null, IsActive: true, Children:
            [
                new(L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"), true, true, false, static () => { }, null, null)
            ]),
            new("live_mini_monitor", L.T("Мини-монитор", "Mini-Monitor", "迷你监控"), static () => { }, IsActive: false),
            new("apps_uninstall", L.T("Программы", "Programs", "程序"), static () => { }, IsActive: false)
        };
        var tickers = new List<TickerItem>
        {
            new(L.T(
                "Умный • АКБ 84% • dGPU спит (0 Вт) • v1.6.2",
                "Balanced • Battery 84% • dGPU asleep (0 W) • v1.6.2",
                "智能 • 电池 84% • 独显休眠 • v1.6.2"),
                static () => { },
                IsWarning: false)
        };
        var entries = new List<CapturedTrayMenuEntry>
        {
            new(L.T("⊞ Пульт MagicTray (вкладки)", "⊞ Control Deck (tabs)", "⊞ MagicTray 控制台"), true, false, false, static () => { }, null, null),
            new(L.T("Профили и производительность", "Profiles & Performance", "配置与性能"), true, true, false, null,
                [new CapturedTrayMenuEntry(L.T("Игровой", "Gaming", "游戏模式"), true, true, false, static () => { }, null, null)],
                null),
            new(L.T("Заряд батареи (Офис: 70–90%)", "Battery Charge Limit (Office: 70–90%)", "电池充电上限（办公：70–90%）"), true, true, false, null,
                [new CapturedTrayMenuEntry(L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"), true, true, false, static () => { }, null, null)],
                null),
            new(L.T("NVIDIA RTX 4060 (глубокий сон)", "NVIDIA RTX 4060 (deep sleep)", "NVIDIA RTX 4060（深度休眠）"), true, false, false, null,
                [new CapturedTrayMenuEntry(L.T("Включить dGPU", "Enable dGPU", "开启独显"), true, false, false, static () => { }, null, null)],
                null),
            new(L.T("Подсветка и клавиатура", "Keyboard & Backlight", "键盘与背光"), true, false, false, null,
                [new CapturedTrayMenuEntry(L.T("Авто ALS", "Auto ALS", "自动 ALS"), true, true, false, static () => { }, null, null)],
                null),
            new(L.T("Цветовые профили экрана", "Display Color Profiles", "屏幕色彩配置"), true, true, false, null,
                [new CapturedTrayMenuEntry("Native", true, true, false, static () => { }, null, null)],
                null),
            new(L.T("Обведи и найди (OCR)...", "Circle to Search (OCR)...", "画圈搜索 (OCR)..."), true, false, false, static () => { }, null, null),
            new(L.T("Установка и удаление программ...", "Programs & Apps...", "程序与卸载..."), true, false, false, static () => { }, null, null),
            new(L.T("Доп. настройки", "More settings", "更多设置"), true, false, false, null,
                [new CapturedTrayMenuEntry(L.T("Контроль шума...", "Power & noise...", "功耗与噪音..."), true, false, false, static () => { }, null, null)],
                null,
                TrayMenuEntryRole.MoreSettingsSubMenu)
        };
        return new StyledTrayMenuPopup(
            quick,
            tickers,
            entries,
            onOpenConstructor: static () => { },
            onOpenHelp: static () => { },
            onToggleStartup: static () => { },
            startupEnabled: true,
            onExit: static () => { },
            scheduleAction: null);
    }

    internal StyledTrayMenuPopup(
        IReadOnlyList<QuickHeaderItem> quickItems,
        IReadOnlyList<TickerItem> tickerItems,
        IReadOnlyList<CapturedTrayMenuEntry> entries,
        Action onOpenConstructor,
        Action onOpenHelp,
        Action onToggleStartup,
        bool startupEnabled,
        Action onExit,
        Action<Action>? scheduleAction,
        HardwareSettings.TrayHeaderMode headerMode = HardwareSettings.TrayHeaderMode.IconsAndPillsToggle,
        IReadOnlyList<StatusPillItem>? statusPills = null,
        Action<TickerItem>? onDismissTicker = null)
    {
        _quickItems = quickItems;
        _headerMode = headerMode;
        _statusPills = statusPills ?? [];
        _entries = FlattenEntriesToTwoLevels(entries);
        _scheduleAction = scheduleAction;
        _ignoreDeactivateUntilTick = Environment.TickCount64 + 350;
        _tip = new ThemePalette.WrappedToolTip
        {
            AutoPopDelay = 8000,
            InitialDelay = 650,
            ReshowDelay = 250,
            ShowAlways = true
        };

        _hoverOpenTimer = new System.Windows.Forms.Timer { Interval = HoverOpenDelayMs };
        _hoverOpenTimer.Tick += (_, _) =>
        {
            _hoverOpenTimer.Stop();
            if (_closed || IsDisposed || !Visible)
                return;
            var anchor = _pendingHoverAnchor;
            var title = _pendingHoverTitle;
            var children = _pendingHoverEntries;
            if (anchor is null || anchor.IsDisposed || !anchor.Visible || title is null || children is null || children.Count == 0)
                return;
            if (!IsPointerOnControl(anchor))
                return;
            ShowHoverFlyout(anchor, title, children);
        };
        _hoverCloseTimer = new System.Windows.Forms.Timer { Interval = HoverCloseDelayMs };
        _hoverCloseTimer.Tick += (_, _) =>
        {
            _hoverCloseTimer.Stop();
            if (_activeFlyout is { IsDisposed: false, Visible: true } fly && fly.Bounds.Contains(Cursor.Position))
                return;
            if (_activeFlyoutAnchor is { IsDisposed: false, Visible: true } anchor && IsPointerOnControl(anchor))
                return;
            CloseHoverFlyout();
        };

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = ThemePalette.ScalePadding(this, 6);

        int popupW = ThemePalette.Scale(this, 266);
        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Width = popupW,
            Margin = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        int row = 0;
        int maxHeaderIcons = TrayMenuVisibility.GetEffectiveMaxQuickHeaderIcons(_headerMode);
        int visibleIconCount = Math.Min(_quickItems.Count, maxHeaderIcons);
        bool showIconsInHeader = _headerMode is HardwareSettings.TrayHeaderMode.IconsAndPillsToggle or HardwareSettings.TrayHeaderMode.IconsOnly
            && visibleIconCount > 0;
        bool showPillsInHeader = (_headerMode == HardwareSettings.TrayHeaderMode.PillsOnly && _statusPills.Count > 0)
            || (_headerMode == HardwareSettings.TrayHeaderMode.IconsAndPillsToggle && _statusPills.Count > 0);
        if (showIconsInHeader || showPillsInHeader)
        {
            int btnSz = ThemePalette.Scale(this, 30);
            int headerRowH = Math.Max(btnSz + ThemePalette.Scale(this, 2), ThemePalette.Scale(this, 32));
            var headerHost = new Panel
            {
                Size = new Size(popupW, headerRowH),
                MinimumSize = new Size(popupW, headerRowH),
                MaximumSize = new Size(popupW, headerRowH),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            };

            if (showIconsInHeader)
            {
                var iconsRow = new Panel
                {
                    Name = "pnlTrayQuickIconsRow",
                    Size = new Size(popupW, headerRowH),
                    Location = Point.Empty,
                    Margin = Padding.Empty
                };

                HeaderPillToggleButton? toggleBtn = null;
                if (_headerMode == HardwareSettings.TrayHeaderMode.IconsAndPillsToggle && _statusPills.Count > 0)
                {
                    bool anyWarn = _statusPills.Any(p => p.IsWarning);
                    toggleBtn = new HeaderPillToggleButton($"● {_statusPills.Count}", anyWarn, ThemePalette.Scale(this, 24))
                    {
                        Name = "btnHeaderPillsToggle"
                    };
                    string tipLines = string.Join("\n", _statusPills.Select(p => "• " + p.Tooltip));
                    _tip.SetToolTip(toggleBtn, L.T("Активные режимы (клик — показать пилюли):\n", "Active modes (click to show pills):\n", "当前活跃模式（点击查看胶囊）：\n") + tipLines);
                    toggleBtn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                    toggleBtn.Click += (_, _) => SetHeaderShowingPills(true);
                    toggleBtn.Location = new Point(Math.Max(0, popupW - toggleBtn.Width), (headerRowH - toggleBtn.Height) / 2);
                    _pillToggleBtn = toggleBtn;
                }

                int sepGap = ThemePalette.Scale(this, 6);
                int divX = toggleBtn is not null ? toggleBtn.Left - sepGap - 1 : -1;
                int iconsAreaW = toggleBtn is not null
                    ? Math.Max(btnSz, divX - sepGap)
                    : popupW;
                int iconY = (headerRowH - btnSz) / 2;
                var tileSlots = ComputeQuickHeaderTileSlots(visibleIconCount, iconsAreaW, ThemePalette.Scale(this, 4));

                if (toggleBtn is not null && divX > 0)
                {
                    int capturedDivX = divX;
                    int divPadY = ThemePalette.Scale(this, 4);
                    iconsRow.Paint += (_, pe) =>
                    {
                        using var pen = new Pen(ThemePalette.Current.Border, 1f);
                        pe.Graphics.DrawLine(pen, capturedDivX, divPadY, capturedDivX, Math.Max(divPadY + 2, headerRowH - divPadY - 1));
                    };
                }

                for (int i = 0; i < visibleIconCount; i++)
                {
                    int capturedIdx = i;
                    var item = _quickItems[i];
                    bool hasChildren = item.HasChildren;
                    var slot = tileSlots[i];
                    var qBtn = new QuickIconButton(item.ActionId, item.IsActive, hasChildren)
                    {
                        Size = new Size(slot.Width, btnSz),
                        Location = new Point(slot.X, iconY)
                    };
                    if (!string.IsNullOrWhiteSpace(item.Tooltip))
                        _tip.SetToolTip(qBtn, item.Tooltip);
                    qBtn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                    qBtn.Click += (_, _) =>
                    {
                        if (hasChildren)
                            ToggleHeaderView(capturedIdx);
                        else if (item.OnClick is { } cb)
                            CloseAndRun(cb);
                    };
                    _quickButtons.Add(qBtn);
                    iconsRow.Controls.Add(qBtn);
                }

                if (toggleBtn is not null)
                    iconsRow.Controls.Add(toggleBtn);

                _iconsRow = iconsRow;
                headerHost.Controls.Add(iconsRow);
            }

            if (showPillsInHeader)
            {
                var pillsRow = new Panel
                {
                    Name = "pnlTrayStatusPillsRow",
                    Size = new Size(popupW, headerRowH),
                    Location = Point.Empty,
                    Margin = Padding.Empty,
                    Visible = _headerMode == HardwareSettings.TrayHeaderMode.PillsOnly
                };
                int pillH = ThemePalette.Scale(this, 24);
                int pillY = (headerRowH - pillH) / 2;
                int gapX = ThemePalette.Scale(this, 4);
                int curX = 0;
                if (_headerMode == HardwareSettings.TrayHeaderMode.IconsAndPillsToggle && showIconsInHeader)
                {
                    var backBtn = new HeaderPillToggleButton("‹", isWarning: false, pillH)
                    {
                        Name = "btnHeaderPillsBack",
                        Location = new Point(curX, pillY)
                    };
                    _tip.SetToolTip(backBtn, L.T("Вернуться к быстрым значкам", "Back to quick icons", "返回快捷图标"));
                    backBtn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                    backBtn.Click += (_, _) => SetHeaderShowingPills(false);
                    pillsRow.Controls.Add(backBtn);
                    curX += backBtn.Width + gapX;
                }

                int reserveMoreW = ThemePalette.Scale(this, 30);
                var overflowPills = new List<StatusPillItem>();
                for (int pi = 0; pi < _statusPills.Count; pi++)
                {
                    var capturedPill = _statusPills[pi];
                    var pBtn = new StatusPillButton(capturedPill.ShortLabel, capturedPill.IsWarning, pillH);
                    bool hasMoreAfter = pi < _statusPills.Count - 1;
                    int limitW = hasMoreAfter ? popupW - reserveMoreW : popupW;
                    if (curX > 0 && curX + pBtn.Width > limitW)
                    {
                        pBtn.Dispose();
                        overflowPills.Add(capturedPill);
                        continue;
                    }
                    pBtn.Location = new Point(curX, pillY);
                    if (!string.IsNullOrWhiteSpace(capturedPill.Tooltip))
                        _tip.SetToolTip(pBtn, capturedPill.Tooltip);
                    pBtn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                    pBtn.Click += (_, _) => CloseAndRun(capturedPill.OnClick);
                    pillsRow.Controls.Add(pBtn);
                    curX += pBtn.Width + gapX;
                }

                if (overflowPills.Count > 0)
                {
                    var firstHidden = overflowPills[0];
                    var moreBtn = new HeaderPillToggleButton($"+{overflowPills.Count}", overflowPills.Any(p => p.IsWarning), pillH);
                    moreBtn.Location = new Point(Math.Max(curX, popupW - moreBtn.Width), pillY);
                    string extraTip = string.Join("\n", overflowPills.Select(p => "• " + p.Tooltip));
                    _tip.SetToolTip(moreBtn, extraTip);
                    moreBtn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                    moreBtn.Click += (_, _) => CloseAndRun(firstHidden.OnClick);
                    pillsRow.Controls.Add(moreBtn);
                }

                _pillsRow = pillsRow;
                headerHost.Controls.Add(pillsRow);
                _showingPills = pillsRow.Visible;
            }

            _iconStrip = headerHost;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(headerHost, 0, row++);
        }

        if (tickerItems.Count > 0)
        {
            _tickerBar = new LiveTickerBar(
                tickerItems,
                item =>
                {
                    if (item.DismissOnClick)
                    {
                        onDismissTicker?.Invoke(item);
                        item.OnDismiss?.Invoke();
                    }
                    if (item.OnClick is { } cb)
                        CloseAndRun(cb);
                },
                item =>
                {
                    onDismissTicker?.Invoke(item);
                    item.OnDismiss?.Invoke();
                },
                onEmpty: () =>
                {
                    if (_tickerBar is { IsDisposed: false } tb)
                        tb.Visible = false;
                    FitAndPositionNearCursor(preserveSize: false, preserveLocation: true);
                },
                _tip)
            {
                Width = popupW,
                Height = ThemePalette.Scale(this, 22),
                Tag = "keep-color",
                Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 4)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(_tickerBar, 0, row++);
        }

        _scrollFrame = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Width = popupW,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4),
            Padding = new Padding(0)
        };
        _scrollFrame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _scrollFrame.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scrollFrame.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _viewport = new ViewportPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _listPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(0, 0),
            Margin = new Padding(0)
        };
        _viewport.Controls.Add(_listPanel);

        _scrollTrack = new ThemedScrollTrack
        {
            Dock = DockStyle.Fill,
            Width = ThemePalette.Scale(this, 7),
            Margin = ThemePalette.ScalePadding(this, 3, 2, 0, 2),
            Tag = "keep-color",
            Visible = false
        };
        _scrollTrack.ScrollRequested += nextOffset => ApplyScrollOffset(nextOffset);

        _scrollFrame.Controls.Add(_viewport, 0, 0);
        _scrollFrame.Controls.Add(_scrollTrack, 1, 0);

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_scrollFrame, 0, row++);

        var footerSep = new Panel
        {
            Height = 1,
            Width = popupW,
            Tag = "keep-color",
            BackColor = ThemePalette.Current.Border,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 3)
        };
        _footerSep = footerSep;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footerSep, 0, row++);

        var footerStrip = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 1,
            Width = popupW,
            Height = ThemePalette.Scale(this, 28),
            Margin = new Padding(0)
        };
        for (int c = 0; c < 4; c++)
            footerStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        footerStrip.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        FooterIconButton MakeFooterIcon(string footerId, bool active, Action onClick, string tooltip)
        {
            var btn = new FooterIconButton(footerId, active)
            {
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(this, 2, 0, 2, 0)
            };
            _tip.SetToolTip(btn, tooltip);
            btn.Click += (_, _) => CloseAndRun(onClick);
            return btn;
        }

        footerStrip.Controls.Add(MakeFooterIcon(
            "tray_constructor", false, onOpenConstructor,
            L.T("Конструктор меню трея", "Tray Menu Constructor", "托盘菜单自定义")), 0, 0);
        footerStrip.Controls.Add(MakeFooterIcon(
            "help_contacts", false, onOpenHelp,
            L.T("Справка и контакты", "Help & Contacts", "帮助与联系")), 1, 0);
        footerStrip.Controls.Add(MakeFooterIcon(
            "autostart", !AppPaths.IsPortable && startupEnabled, onToggleStartup,
            AppPaths.IsPortable
                ? StartupManager.PortableStartupBlockedMessage
                : startupEnabled
                    ? L.T("Автозапуск Windows: Включён (нажмите чтобы отключить)", "Windows Autostart: On (click to disable)", "开机自启：已开启（点击关闭）")
                    : L.T("Автозапуск Windows: Выключен (нажмите чтобы включить)", "Windows Autostart: Off (click to enable)", "开机自启：已关闭（点击开启）")), 2, 0);
        footerStrip.Controls.Add(MakeFooterIcon(
            "exit", false, onExit,
            L.T("Выход из MagicTray", "Exit MagicTray", "退出 MagicTray")), 3, 0);

        _footerStrip = footerStrip;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footerStrip, 0, row);

        Controls.Add(root);
        SuspendLayout();
        try
        {
            RebuildMenuList();
            ThemePalette.Apply(this);
            SyncChromeColors();
            FitAndPositionNearCursor(preserveSize: false, preserveLocation: false);
        }
        finally
        {
            ResumeLayout(false);
        }

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                if (_activeFlyout is { IsDisposed: false, Visible: true })
                    CloseHoverFlyout();
                else
                    CloseSafely();
            }
            else if (e.KeyCode == Keys.Back && (_navStack.Count > 0 || _expandedHeaderIndex >= 0))
            {
                e.Handled = true;
                NavigateBack();
            }
        };
        MouseWheel += (_, e) => HandleWheelDelta(e.Delta);
        Deactivate += (_, _) =>
        {
            if (_showingFlyout || Environment.TickCount64 < _ignoreDeactivateUntilTick)
                return;
            if (_activeFlyout is { IsDisposed: false, IsHandleCreated: true } fly && GetForegroundWindow() == fly.Handle)
                return;
            CloseSafely();
        };

        _focusTimer = new System.Windows.Forms.Timer { Interval = 200 };
        _focusTimer.Tick += (_, _) =>
        {
            if (IsDisposed || Disposing || !Visible || _showingFlyout)
                return;
            if (Environment.TickCount64 < _ignoreDeactivateUntilTick)
                return;
            IntPtr fg = GetForegroundWindow();
            if (fg == Handle)
                return;
            if (_activeFlyout is { IsDisposed: false, IsHandleCreated: true } fly && fg == fly.Handle)
                return;
            if (fg != IntPtr.Zero)
            {
                _ = GetWindowThreadProcessId(fg, out uint pid);
                if (pid == (uint)Environment.ProcessId)
                {
                    var fgCtrl = Control.FromHandle(fg);
                    if (fgCtrl == this || fgCtrl == _activeFlyout)
                        return;
                }
            }
            CloseSafely();
        };
        _focusTimer.Start();
        _xButtonFilter = new XButtonBackMessageFilter(this);
        Application.AddMessageFilter(_xButtonFilter);
        FormClosed += (_, _) =>
        {
            Application.RemoveMessageFilter(_xButtonFilter);
            _hoverOpenTimer.Stop();
            _hoverOpenTimer.Dispose();
            _hoverCloseTimer.Stop();
            _hoverCloseTimer.Dispose();
            CloseHoverFlyout();
            _focusTimer.Stop();
            _focusTimer.Dispose();
            _tip.Dispose();
        };
    }

    private void SyncChromeColors()
    {
        foreach (Control c in Controls)
            SyncBordersRecursive(c);
    }

    private static void SyncBordersRecursive(Control root)
    {
        if (root is Panel p && p.Height == 1 && Equals(p.Tag, "keep-color"))
            p.BackColor = ThemePalette.Current.Border;
        foreach (Control ch in root.Controls)
            SyncBordersRecursive(ch);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Re-clamp against the monitor working area after handle/DPI finalization so the footer never dips behind the taskbar.
        FitAndPositionNearCursor(preserveSize: true, preserveLocation: true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ThemePalette.Current.Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    internal static (int X, int Width)[] ComputeQuickHeaderTileSlots(int iconCount, int areaWidth, int gap)
    {
        if (iconCount <= 0)
            return [];

        int safeGap = Math.Max(0, gap);
        int totalGap = safeGap * Math.Max(0, iconCount - 1);
        int usable = Math.Max(iconCount * 16, areaWidth - totalGap);
        int baseW = usable / iconCount;
        int rem = usable - baseW * iconCount;

        var slots = new (int X, int Width)[iconCount];
        int x = 0;
        for (int i = 0; i < iconCount; i++)
        {
            int w = baseW + (i < rem ? 1 : 0);
            slots[i] = (x, w);
            x += w + safeGap;
        }
        return slots;
    }

    internal static int[] ComputeQuickHeaderIconOffsets(int iconCount, int iconSize, int areaWidth, int compactGap, int minGap)
    {
        if (iconCount <= 0)
            return [];
        var xs = new int[iconCount];
        if (iconCount == 1)
        {
            xs[0] = 0;
            return xs;
        }

        int free = areaWidth - (iconCount * iconSize);
        if (iconCount >= 4)
        {
            double gap = Math.Max(minGap, free / (double)(iconCount - 1));
            for (int i = 0; i < iconCount; i++)
                xs[i] = (int)Math.Round(i * (iconSize + gap));
            return xs;
        }

        // 2–3 icons: keep neatly left-aligned with a comfortable max gap while ● N stays right-aligned.
        int stepGap = Math.Clamp(free / iconCount, minGap, Math.Max(minGap, compactGap));
        for (int i = 0; i < iconCount; i++)
            xs[i] = i * (iconSize + stepGap);
        return xs;
    }

    private void SetHeaderShowingPills(bool showPills)
    {
        if (_iconsRow is null || _pillsRow is null || _showingPills == showPills)
            return;
        _showingPills = showPills;
        bool redrawLocked = IsHandleCreated && _iconStrip is { IsDisposed: false, IsHandleCreated: true };
        if (redrawLocked)
            _ = SendMessage(_iconStrip!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            _iconsRow.Visible = !showPills;
            _pillsRow.Visible = showPills;
        }
        finally
        {
            if (redrawLocked)
            {
                _ = SendMessage(_iconStrip!.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                _iconStrip!.Invalidate(true);
                _iconStrip!.Update();
            }
        }
    }

    private void ToggleHeaderView(int index)
    {
        if (index >= _quickItems.Count)
            return;

        if (index >= 0 && _expandedHeaderIndex != index)
        {
            var resolved = _quickItems[index].ResolveChildren();
            if (resolved is null || resolved.Count == 0)
            {
                if (_quickItems[index].OnClick is { } fallbackClick)
                    CloseAndRun(fallbackClick);
                return;
            }
        }

        CloseHoverFlyout();
        _navStack.Clear();
        _expandedHeaderIndex = (index < 0 || _expandedHeaderIndex == index) ? -1 : index;
        SyncQuickButtonStates();

        _scrollOffset = 0;
        RebuildMenuList();
        // Меню НЕ меняет свою высоту при раскрытии значка из шапки — список подменяется прямо на месте!
        FitAndPositionNearCursor(preserveSize: true, preserveLocation: true);
    }

    private void SyncQuickButtonStates()
    {
        bool inListSubmenu = _navStack.Count > 0;
        for (int i = 0; i < _quickButtons.Count; i++)
        {
            bool expanded = !inListSubmenu && i == _expandedHeaderIndex;
            _quickButtons[i].SetExpanded(expanded);
        }
    }

    private void NavigateIntoSubMenu(string title, IReadOnlyList<CapturedTrayMenuEntry> entries, int replaceFromDepth = -1)
    {
        CloseHoverFlyout();
        if (replaceFromDepth >= 0 && replaceFromDepth < _navStack.Count)
            _navStack.RemoveRange(replaceFromDepth, _navStack.Count - replaceFromDepth);
        _navStack.Add((title, entries));
        SyncQuickButtonStates();
        RebuildMenuList();
        ScrollActiveSubMenuIntoView();
        FitAndPositionNearCursor(preserveSize: true, preserveLocation: true);
    }

    private void ScrollActiveSubMenuIntoView()
    {
        if (_listPanel is null || _viewport is null || _activeParentRow is null)
            return;

        int viewH = Math.Max(1, _viewport.ClientSize.Height);
        int y = 0;
        int parentTop = -1;
        int blockBottom = -1;

        foreach (Control c in _listPanel.Controls)
        {
            int itemH = c.Height + c.Margin.Vertical;
            if (ReferenceEquals(c, _activeParentRow))
            {
                parentTop = y;
                blockBottom = y + itemH;
            }
            if (ReferenceEquals(c, _lastActiveChildRow))
            {
                blockBottom = y + itemH;
                break;
            }
            y += itemH;
        }

        if (parentTop < 0)
            return;
        if (blockBottom < parentTop)
            blockBottom = parentTop;

        int blockH = blockBottom - parentTop;
        int target = _scrollOffset;
        if (blockH >= viewH)
            target = parentTop;
        else if (blockBottom - _scrollOffset > viewH)
            target = blockBottom - viewH;
        else if (parentTop < _scrollOffset)
            target = parentTop;

        ApplyScrollOffset(target);
    }

    private bool HandleXButton1Back()
    {
        if (_activeFlyout is { IsDisposed: false, Visible: true })
        {
            CloseHoverFlyout();
            return true;
        }
        if (_navStack.Count == 0 && _expandedHeaderIndex < 0)
            return false;
        NavigateBack();
        return true;
    }

    internal static List<CapturedTrayMenuEntry> FlattenEntriesToTwoLevels(IReadOnlyList<CapturedTrayMenuEntry> source)
    {
        var result = new List<CapturedTrayMenuEntry>(source.Count);
        foreach (var entry in source)
        {
            if (entry.IsSeparator)
            {
                result.Add(entry);
                continue;
            }
            if (entry.Children is { Count: > 0 })
            {
                var flattenedChildren = FlattenSubEntriesToSingleLevel(entry.Children);
                result.Add(entry with { Children = flattenedChildren });
                continue;
            }
            if (entry.ChildrenFactory is { } lazyFactory)
            {
                // Preserve laziness: do not evaluate collapsed submenus when opening the tray popup.
                var capturedFactory = lazyFactory;
                result.Add(entry with
                {
                    Children = null,
                    ChildrenFactory = () => FlattenSubEntriesToSingleLevel(capturedFactory())
                });
                continue;
            }
            result.Add(entry);
        }
        return result;
    }

    private static List<CapturedTrayMenuEntry> FlattenSubEntriesToSingleLevel(IReadOnlyList<CapturedTrayMenuEntry> source)
    {
        var result = new List<CapturedTrayMenuEntry>();
        bool lastWasSep = true;

        void AppendFlattened(IReadOnlyList<CapturedTrayMenuEntry> items)
        {
            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    if (!lastWasSep)
                    {
                        result.Add(item);
                        lastWasSep = true;
                    }
                    continue;
                }

                if (item.Children is { Count: > 0 })
                {
                    var nested = FlattenSubEntriesToSingleLevel(item.Children);
                    if (!nested.Any(x => !x.IsSeparator))
                        continue;

                    if (!lastWasSep)
                    {
                        result.Add(new CapturedTrayMenuEntry("", false, false, true, null, null, null));
                        lastWasSep = true;
                    }
                    if (!string.IsNullOrWhiteSpace(item.Text))
                    {
                        result.Add(new CapturedTrayMenuEntry(item.Text.Trim(), Enabled: false, Checked: false, IsSeparator: false, Callback: null, Children: null, Tooltip: item.Tooltip));
                        lastWasSep = false;
                    }
                    AppendFlattened(nested);
                    if (!lastWasSep)
                    {
                        result.Add(new CapturedTrayMenuEntry("", false, false, true, null, null, null));
                        lastWasSep = true;
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(item.Text))
                        continue;
                    result.Add(item);
                    lastWasSep = false;
                }
            }
        }

        AppendFlattened(source);
        while (result.Count > 0 && result[^1].IsSeparator)
            result.RemoveAt(result.Count - 1);
        return result;
    }

    private sealed class XButtonBackMessageFilter(StyledTrayMenuPopup owner) : IMessageFilter
    {
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmXButtonUp || owner.IsDisposed || !owner.Visible)
                return false;
            int xButton = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (xButton != XButton1)
                return false;
            var target = Control.FromHandle(m.HWnd);
            var form = target?.FindForm();
            if (form is null || (form != owner && form != owner._activeFlyout))
                return false;
            return owner.HandleXButton1Back();
        }
    }

    private void CollapseToDepth(int targetDepth)
    {
        CloseHoverFlyout();
        if (targetDepth <= 0)
            _navStack.Clear();
        else if (targetDepth < _navStack.Count)
            _navStack.RemoveRange(targetDepth, _navStack.Count - targetDepth);
        SyncQuickButtonStates();
        _scrollOffset = 0;
        RebuildMenuList();
        FitAndPositionNearCursor(preserveSize: true, preserveLocation: true);
    }

    private void NavigateBack()
    {
        CloseHoverFlyout();
        if (_navStack.Count > 0)
        {
            _navStack.RemoveAt(_navStack.Count - 1);
            SyncQuickButtonStates();
            _scrollOffset = 0;
            RebuildMenuList();
            FitAndPositionNearCursor(preserveSize: true, preserveLocation: true);
            return;
        }
        if (_expandedHeaderIndex >= 0)
            ToggleHeaderView(-1);
    }

    private void HandleWheelDelta(int delta)
    {
        CloseHoverFlyout();
        int step = ThemePalette.Scale(this, 36);
        ApplyScrollOffset(_scrollOffset + (delta < 0 ? step : -step));
    }

    private int GetTotalListHeight()
    {
        if (_listPanel is null)
            return 0;
        int sum = 0;
        foreach (Control c in _listPanel.Controls)
            sum += c.Height + c.Margin.Vertical;
        return Math.Max(sum, _listPanel.PreferredSize.Height);
    }

    private void ApplyScrollOffset(int targetOffset)
    {
        if (_listPanel is null || _viewport is null)
            return;
        int maxScroll = Math.Max(0, GetTotalListHeight() - _viewport.ClientSize.Height);
        _scrollOffset = Math.Clamp(targetOffset, 0, maxScroll);
        _listPanel.Top = -_scrollOffset;
        _viewport.Invalidate(true);
        UpdateScrollTrack();
    }

    private void UpdateScrollTrack()
    {
        if (_listPanel is null || _viewport is null || _scrollTrack is null)
            return;
        int totalH = GetTotalListHeight();
        int viewH = Math.Max(1, _viewport.ClientSize.Height);
        bool needScroll = totalH > viewH + 2;
        if (_scrollTrack.Visible != needScroll)
        {
            _scrollTrack.Visible = needScroll;
            UpdateRowWidths();
        }
        _scrollTrack.UpdateMetrics(totalH, viewH, _scrollOffset);
    }

    private void UpdateRowWidths()
    {
        if (_listPanel is null || _scrollFrame is null)
            return;
        int trackW = _scrollTrack is { Visible: true } st ? st.Width + st.Margin.Horizontal : 0;
        int itemW = Math.Max(ThemePalette.Scale(this, 224), _scrollFrame.Width - trackW - 2);
        foreach (Control c in _listPanel.Controls)
        {
            if (c is FlatMenuRowButton)
                c.Width = itemW;
            else if (c is Panel sep && sep.Height == 1)
                sep.Width = Math.Max(40, itemW - sep.Margin.Horizontal);
        }
    }

    private void RebuildMenuList()
    {
        if (_listPanel is null || _scrollFrame is null)
            return;

        CloseHoverFlyout();
        _activeParentRow = null;
        _lastActiveChildRow = null;
        bool freezeRedraw = _listPanel.IsHandleCreated && !_listPanel.IsDisposed;
        if (freezeRedraw)
            _ = SendMessage(_listPanel.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        _listPanel.SuspendLayout();
        try
        {
            var oldControls = new Control[_listPanel.Controls.Count];
            _listPanel.Controls.CopyTo(oldControls, 0);
            _listPanel.Controls.Clear();
            foreach (var old in oldControls)
                old.Dispose();

            int trackW = _scrollTrack is { Visible: true } st ? st.Width + st.Margin.Horizontal : 0;
            int itemW = Math.Max(ThemePalette.Scale(this, 224), _scrollFrame.Width - trackW - 2);
            float scale = Math.Max(1f, DeviceDpi / 96f);

            void WireWheel(Control c) => c.MouseWheel += (_, e) => HandleWheelDelta(e.Delta);

            void AddBackHeader(string title, Action onBack, int indentLevel = 0, bool isDimmed = false)
            {
                var btnBack = new FlatMenuRowButton(
                    $"← {L.T("Назад", "Back", "返回")} • {title}",
                    isChecked: false,
                    hasSubMenu: false,
                    isExpanded: false,
                    indentLevel: indentLevel,
                    scale: scale,
                    isDimmed: isDimmed,
                    isDanger: false,
                    isAccentLabel: true)
                {
                    Width = itemW,
                    Margin = new Padding(0, 1, 0, 2)
                };
                btnBack.Click += (_, _) => onBack();
                WireWheel(btnBack);
                _listPanel.Controls.Add(btnBack);

                var div = new Panel
                {
                    Height = 1,
                    Width = Math.Max(40, itemW - 8),
                    BackColor = ThemePalette.Current.Border,
                    Tag = "keep-color",
                    Margin = ThemePalette.ScalePadding(this, 4, 1, 4, 3)
                };
                _listPanel.Controls.Add(div);
            }

            if (_navStack.Count > 0)
            {
                IReadOnlyList<CapturedTrayMenuEntry> rootSource =
                    (_expandedHeaderIndex >= 0 && _quickItems[_expandedHeaderIndex].ResolveChildren() is { Count: > 0 } headerChildren)
                        ? FlattenSubEntriesToSingleLevel(headerChildren)
                        : _entries;
                if (_expandedHeaderIndex >= 0)
                    AddBackHeader(_quickItems[_expandedHeaderIndex].Tooltip, () => ToggleHeaderView(-1), indentLevel: 0, isDimmed: true);
                AddMenuRowsHierarchical(rootSource, depth: 0, itemW, scale, WireWheel);
            }
            else if (_expandedHeaderIndex >= 0 && _quickItems[_expandedHeaderIndex].ResolveChildren() is { Count: > 0 } expandedChildren)
            {
                AddBackHeader(_quickItems[_expandedHeaderIndex].Tooltip, () => ToggleHeaderView(-1));
                AddMenuRowsFlat(FlattenSubEntriesToSingleLevel(expandedChildren), depth: 0, itemW, scale, WireWheel, isDimmed: false);
            }
            else
            {
                AddMenuRowsFlat(_entries, depth: 0, itemW, scale, WireWheel, isDimmed: false);
            }
        }
        finally
        {
            _listPanel.ResumeLayout(true);
            if (freezeRedraw && !_listPanel.IsDisposed && _listPanel.IsHandleCreated)
            {
                _ = SendMessage(_listPanel.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                _listPanel.Invalidate(true);
            }
            if (_viewport is { IsDisposed: false })
            {
                _viewport.Invalidate(true);
                if (_viewport.IsHandleCreated && Visible)
                    _viewport.Update();
            }
        }
        ApplyScrollOffset(_scrollOffset);
    }

    private static bool IsVisibleListEntry(CapturedTrayMenuEntry entry) =>
        entry.Role is not (TrayMenuEntryRole.DeckHeader
            or TrayMenuEntryRole.UpdateBanner
            or TrayMenuEntryRole.SafeModeBanner
            or TrayMenuEntryRole.ConstructorFooter
            or TrayMenuEntryRole.HelpFooter
            or TrayMenuEntryRole.StartupFooter
            or TrayMenuEntryRole.ExitFooter);

    private void AddMenuRowsHierarchical(
        IReadOnlyList<CapturedTrayMenuEntry> source,
        int depth,
        int itemW,
        float scale,
        Action<Control> wireWheel)
    {
        if (_listPanel is null)
            return;

        if (depth >= _navStack.Count)
        {
            AddMenuRowsFlat(source, depth, itemW, scale, wireWheel, isDimmed: false);
            return;
        }

        var activeFrame = _navStack[depth];
        bool matchedParent = false;
        bool lastWasSep = true;

        foreach (var entry in source)
        {
            if (!IsVisibleListEntry(entry))
                continue;

            if (entry.IsSeparator)
            {
                if (!lastWasSep)
                {
                    var sep = new Panel
                    {
                        Height = 1,
                        Width = Math.Max(40, itemW - 8),
                        BackColor = Color.FromArgb(110, ThemePalette.Current.Border),
                        Tag = "keep-color",
                        Margin = ThemePalette.ScalePadding(this, 4, 3, 4, 3)
                    };
                    _listPanel.Controls.Add(sep);
                    lastWasSep = true;
                }
                continue;
            }

            lastWasSep = false;
            bool hasChildren = entry.HasChildren;
            bool isActiveParent = !matchedParent && hasChildren &&
                (ReferenceEquals(entry.Children, activeFrame.Entries)
                 || string.Equals(entry.Text, activeFrame.Title, StringComparison.Ordinal));
            if (isActiveParent)
                matchedParent = true;

            bool isDeepestParent = depth == _navStack.Count - 1;
            bool rowDimmed = !isActiveParent || !isDeepestParent;
            var btn = new FlatMenuRowButton(
                entry.Text,
                entry.Checked,
                hasChildren,
                isExpanded: isActiveParent,
                indentLevel: depth,
                scale: scale,
                isDimmed: rowDimmed)
            {
                Width = itemW,
                Enabled = entry.Enabled,
                Margin = new Padding(0, 1, 0, 1)
            };
            wireWheel(btn);

            if (isActiveParent)
            {
                int targetDepth = isDeepestParent ? depth : depth + 1;
                btn.Click += (_, _) => CollapseToDepth(targetDepth);
                btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
            }
            else if (hasChildren)
            {
                var captured = entry;
                int replaceFrom = depth;
                if (entry.Enabled && !rowDimmed)
                    WireSubMenuHover(btn, captured.Text, () => captured.ResolveChildren());
                else
                    btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                btn.Click += (_, _) =>
                {
                    var kids = captured.ResolveChildren();
                    if (kids is { Count: > 0 })
                        NavigateIntoSubMenu(captured.Text, kids, replaceFromDepth: replaceFrom);
                };
            }
            else
            {
                btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                if (entry.Callback is { } cb)
                    btn.Click += (_, _) => CloseAndRun(cb);
            }

            _listPanel.Controls.Add(btn);

            if (isActiveParent)
            {
                if (isDeepestParent)
                    _activeParentRow = btn;
                AddMenuRowsHierarchical(activeFrame.Entries, depth + 1, itemW, scale, wireWheel);
                if (isDeepestParent && _listPanel.Controls.Count > 0)
                    _lastActiveChildRow = _listPanel.Controls[^1];
                lastWasSep = false;
            }
        }

        if (!matchedParent)
        {
            var btnBack = new FlatMenuRowButton(
                $"← {L.T("Назад", "Back", "返回")} • {activeFrame.Title}",
                isChecked: false,
                hasSubMenu: true,
                isExpanded: true,
                indentLevel: depth,
                scale: scale,
                isDimmed: depth < _navStack.Count - 1,
                isDanger: false,
                isAccentLabel: true)
            {
                Width = itemW,
                Margin = new Padding(0, 1, 0, 2)
            };
            int targetDepth = depth;
            btnBack.Click += (_, _) => CollapseToDepth(targetDepth);
            wireWheel(btnBack);
            _listPanel.Controls.Add(btnBack);

            if (depth == _navStack.Count - 1)
                _activeParentRow = btnBack;
            AddMenuRowsHierarchical(activeFrame.Entries, depth + 1, itemW, scale, wireWheel);
            if (depth == _navStack.Count - 1 && _listPanel.Controls.Count > 0)
                _lastActiveChildRow = _listPanel.Controls[^1];
        }
    }

    private void AddMenuRowsFlat(
        IReadOnlyList<CapturedTrayMenuEntry> source,
        int depth,
        int itemW,
        float scale,
        Action<Control> wireWheel,
        bool isDimmed)
    {
        if (_listPanel is null)
            return;

        bool lastWasSep = true;
        foreach (var entry in source)
        {
            if (!IsVisibleListEntry(entry))
                continue;

            if (entry.IsSeparator)
            {
                if (!lastWasSep)
                {
                    var sep = new Panel
                    {
                        Height = 1,
                        Width = Math.Max(40, itemW - 8),
                        BackColor = ThemePalette.Current.Border,
                        Tag = "keep-color",
                        Margin = ThemePalette.ScalePadding(this, 4, 3, 4, 3)
                    };
                    _listPanel.Controls.Add(sep);
                    lastWasSep = true;
                }
                continue;
            }

            lastWasSep = false;
            bool hasChildren = entry.HasChildren;
            var btn = new FlatMenuRowButton(
                entry.Text,
                entry.Checked,
                hasChildren,
                isExpanded: false,
                indentLevel: depth,
                scale: scale,
                isDimmed: isDimmed)
            {
                Width = itemW,
                Enabled = entry.Enabled,
                Margin = new Padding(0, 1, 0, 1)
            };
            wireWheel(btn);

            if (hasChildren)
            {
                var captured = entry;
                if (entry.Enabled && !isDimmed)
                    WireSubMenuHover(btn, captured.Text, () => captured.ResolveChildren());
                else
                    btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                btn.Click += (_, _) =>
                {
                    var kids = captured.ResolveChildren();
                    if (kids is { Count: > 0 })
                        NavigateIntoSubMenu(captured.Text, kids);
                };
            }
            else
            {
                btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                if (entry.Callback is { } cb)
                    btn.Click += (_, _) => CloseAndRun(cb);
            }

            _listPanel.Controls.Add(btn);
        }
    }

    internal static Point ComputePopupLocation(Point anchor, Size popupSize, Rectangle workArea, int marginPx, int gapPx)
    {
        int safeMargin = Math.Max(4, marginPx);
        int safeGap = Math.Max(2, gapPx);
        int minX = workArea.Left + safeMargin;
        int maxX = Math.Max(minX, workArea.Right - popupSize.Width - safeMargin);
        int minY = workArea.Top + safeMargin;
        int maxY = Math.Max(minY, workArea.Bottom - popupSize.Height - safeMargin);

        int x = Math.Clamp(anchor.X - popupSize.Width / 2, minX, maxX);
        int y = anchor.Y - popupSize.Height - safeGap;
        if (y < minY)
            y = anchor.Y + safeGap;
        y = Math.Clamp(y, minY, maxY);
        return new Point(x, y);
    }

    private void FitAndPositionNearCursor(bool preserveSize, bool preserveLocation)
    {
        if (_listPanel is null || _scrollFrame is null || _viewport is null)
            return;

        if (!preserveSize)
        {
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int maxH = Math.Max(ThemePalette.Scale(this, 300), (int)(wa.Height * 0.78));
            int nonScrollOverhead = Padding.Vertical + _scrollFrame.Margin.Vertical + ThemePalette.Scale(this, 4);
            if (_iconStrip is { Visible: true } strip)
            {
                Control? activeHeaderRow = _pillsRow is { Visible: true } ? _pillsRow : (_iconsRow is { Visible: true } ? _iconsRow : strip);
                activeHeaderRow.PerformLayout();
                nonScrollOverhead += Math.Max(activeHeaderRow.Height, activeHeaderRow.PreferredSize.Height) + strip.Margin.Vertical;
            }
            if (_tickerBar is { Visible: true } tb)
                nonScrollOverhead += tb.Height + tb.Margin.Vertical;
            if (_footerSep is { Visible: true } fs)
                nonScrollOverhead += fs.Height + fs.Margin.Vertical;
            if (_footerStrip is { Visible: true } ft)
                nonScrollOverhead += Math.Max(ft.Height, ft.PreferredSize.Height) + ft.Margin.Vertical;

            int listDesiredH = GetTotalListHeight() + ThemePalette.Scale(this, 4);
            int scrollMaxH = Math.Max(ThemePalette.Scale(this, 180), maxH - nonScrollOverhead);
            int minViewH = Math.Min(scrollMaxH, Math.Max(ThemePalette.Scale(this, 180), listDesiredH));
            _scrollFrame.Height = minViewH;
            _viewport.Height = minViewH;

            PerformLayout();
            var root = Controls.Count > 0 ? Controls[0] : null;
            int targetW = Math.Max(ThemePalette.Scale(this, 276), (root?.PreferredSize.Width ?? ThemePalette.Scale(this, 266)) + Padding.Horizontal);
            int targetH = Math.Min(maxH, Math.Max(nonScrollOverhead + minViewH, (root?.PreferredSize.Height ?? ThemePalette.Scale(this, 260)) + Padding.Vertical));
            ClientSize = new Size(Math.Min(targetW, wa.Width - 16), Math.Min(targetH, wa.Height - 16));
        }

        UpdateScrollTrack();

        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        int margin = ThemePalette.Scale(this, 8);
        int gap = ThemePalette.Scale(this, 8);
        if (!preserveLocation)
        {
            Location = ComputePopupLocation(Cursor.Position, Size, work, margin, gap);
        }
        else
        {
            int minX = work.Left + margin;
            int maxX = Math.Max(minX, work.Right - Width - margin);
            int minY = work.Top + margin;
            int maxY = Math.Max(minY, work.Bottom - Height - margin);
            Location = new Point(Math.Clamp(Left, minX, maxX), Math.Clamp(Top, minY, maxY));
        }
    }

    private void CloseAndRun(Action action)
    {
        CloseSafely();
        if (_scheduleAction is not null)
            _scheduleAction(action);
        else
            action();
    }

    private void CloseSafely()
    {
        if (_closed || IsDisposed)
            return;
        _closed = true;
        CloseHoverFlyout();
        Close();
    }

    private static bool IsPointerOnControl(Control ctrl)
    {
        if (ctrl.IsDisposed || !ctrl.Visible)
            return false;
        try
        {
            var topLeft = ctrl.PointToScreen(Point.Empty);
            var screenRect = new Rectangle(topLeft, ctrl.Size);
            return screenRect.Contains(Cursor.Position);
        }
        catch
        {
            return false;
        }
    }

    private void WireSubMenuHover(Control rowBtn, string title, Func<IReadOnlyList<CapturedTrayMenuEntry>?> childrenFactory)
    {
        rowBtn.MouseEnter += (_, _) =>
        {
            if (_closed || IsDisposed)
                return;
            var children = childrenFactory();
            if (children is not { Count: > 0 })
                return;
            _hoverCloseTimer.Stop();
            if (_activeFlyout is { IsDisposed: false, Visible: true } && ReferenceEquals(_activeFlyoutAnchor, rowBtn))
                return;
            _pendingHoverAnchor = rowBtn;
            _pendingHoverTitle = title;
            _pendingHoverEntries = children;
            _hoverOpenTimer.Stop();
            _hoverOpenTimer.Start();
        };
        rowBtn.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(_pendingHoverAnchor, rowBtn))
            {
                _hoverOpenTimer.Stop();
                _pendingHoverAnchor = null;
                _pendingHoverTitle = null;
                _pendingHoverEntries = null;
            }
            if (_activeFlyout is { IsDisposed: false, Visible: true } && ReferenceEquals(_activeFlyoutAnchor, rowBtn))
                ScheduleCloseHoverFlyout();
        };
    }

    private void ScheduleCloseHoverFlyout()
    {
        _hoverOpenTimer.Stop();
        _pendingHoverAnchor = null;
        _pendingHoverTitle = null;
        _pendingHoverEntries = null;
        if (_activeFlyout is { IsDisposed: false, Visible: true })
        {
            _hoverCloseTimer.Stop();
            _hoverCloseTimer.Start();
        }
    }

    private void CancelCloseHoverFlyout() => _hoverCloseTimer.Stop();

    internal static Rectangle ComputeFlyoutBounds(
        Rectangle mainBounds,
        int anchorScreenTop,
        Size flyoutSize,
        Rectangle workingArea,
        int gapPx,
        int edgePad = 8,
        int alignPad = 4)
    {
        int w = Math.Min(Math.Max(1, flyoutSize.Width), Math.Max(1, workingArea.Width - edgePad * 2));
        int h = Math.Min(Math.Max(1, flyoutSize.Height), Math.Max(1, workingArea.Height - edgePad * 2));

        int rightX = mainBounds.Right + gapPx;
        int leftX = mainBounds.Left - gapPx - w;
        int x;
        if (rightX + w <= workingArea.Right - edgePad)
            x = rightX;
        else if (leftX >= workingArea.Left + edgePad)
            x = leftX;
        else
            x = (workingArea.Right - mainBounds.Right) >= (mainBounds.Left - workingArea.Left)
                ? Math.Clamp(rightX, workingArea.Left + edgePad, Math.Max(workingArea.Left + edgePad, workingArea.Right - w - edgePad))
                : Math.Clamp(leftX, workingArea.Left + edgePad, Math.Max(workingArea.Left + edgePad, workingArea.Right - w - edgePad));

        int y = Math.Clamp(
            anchorScreenTop - alignPad,
            workingArea.Top + edgePad,
            Math.Max(workingArea.Top + edgePad, workingArea.Bottom - h - edgePad));
        return new Rectangle(x, y, w, h);
    }

    private void ShowHoverFlyout(Control anchorRow, string title, IReadOnlyList<CapturedTrayMenuEntry> entries)
    {
        if (_closed || IsDisposed || anchorRow.IsDisposed || entries.Count == 0)
            return;

        if (_activeFlyout is { IsDisposed: false, Visible: true } && ReferenceEquals(_activeFlyoutAnchor, anchorRow))
            return;

        CloseHoverFlyout();

        var anchorTop = anchorRow.IsHandleCreated
            ? anchorRow.PointToScreen(Point.Empty).Y
            : Top + Padding.Top;
        var wa = Screen.FromControl(this).WorkingArea;
        var probePoint = new Point(
            Bounds.Right + 24 <= wa.Right ? Bounds.Right + 24 : Math.Max(wa.Left, Bounds.Left - 24),
            Math.Clamp(anchorTop, wa.Top, Math.Max(wa.Top, wa.Bottom - 1)));
        float targetScale = ResolveTargetMonitorDpiScale(probePoint, this);
        var flyout = new SubMenuFlyoutForm(this, entries, targetScale);
        var bounds = ComputeFlyoutBounds(
            Bounds,
            anchorTop,
            flyout.Size,
            wa,
            gapPx: (int)Math.Round(4f * targetScale),
            edgePad: (int)Math.Round(8f * targetScale),
            alignPad: (int)Math.Round(4f * targetScale));
        flyout.Bounds = bounds;
        flyout.UpdateRowWidths();
        _activeFlyout = flyout;
        _activeFlyoutAnchor = anchorRow;
        _activeFlyoutTitle = title;
        _showingFlyout = true;
        try
        {
            if (!flyout.IsDisposed && !_closed && !IsDisposed)
                flyout.Show(this);
        }
        finally
        {
            _showingFlyout = false;
        }
    }

    private void CloseHoverFlyout()
    {
        _hoverOpenTimer.Stop();
        _hoverCloseTimer.Stop();
        _pendingHoverAnchor = null;
        _pendingHoverTitle = null;
        _pendingHoverEntries = null;
        _activeFlyoutAnchor = null;
        _activeFlyoutTitle = null;
        var fly = _activeFlyout;
        _activeFlyout = null;
        if (fly is not null && !fly.IsDisposed)
        {
            // Wait if called while handle creation is unwinding; avoid double-disposing after Close().
            try
            {
                if (fly.Visible)
                    fly.Close();
            }
            catch { }
            try
            {
                if (!fly.IsDisposed)
                    fly.Dispose();
            }
            catch { }
        }
    }

    private sealed class SubMenuFlyoutForm : Form
    {
        private readonly StyledTrayMenuPopup _owner;
        private readonly ViewportPanel _viewport;
        private readonly FlowLayoutPanel _listPanel;
        private readonly ThemedScrollTrack _scrollTrack;
        private readonly ThemePalette.WrappedToolTip _tip;
        private int _scrollOffset;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExNoActivate | WsExToolWindow | WsExTopMost;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmMouseActivate)
            {
                m.Result = (IntPtr)MaNoActivate;
                return;
            }
            base.WndProc(ref m);
        }

        internal SubMenuFlyoutForm(StyledTrayMenuPopup owner, IReadOnlyList<CapturedTrayMenuEntry> entries, float targetScale)
        {
            _owner = owner;
            _tip = new ThemePalette.WrappedToolTip { AutoPopDelay = 8000, InitialDelay = 550, ReshowDelay = 200, ShowAlways = true };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            var pal = ThemePalette.Current;
            BackColor = pal.Background;
            ForeColor = pal.Foreground;

            float scale = Math.Max(1f, targetScale);
            int S(int px) => (int)Math.Round(px * scale);
            Padding = new Padding(S(5));

            var wa = Screen.FromControl(owner).WorkingArea;
            int minW = S(210);
            int maxW = Math.Min(S(380), Math.Max(minW, wa.Width / 2));
            int measuredW = minW;
            using var measureFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            foreach (var e in entries)
            {
                if (e.IsSeparator || !IsVisibleListEntry(e) || string.IsNullOrWhiteSpace(e.Text))
                    continue;
                var sz = TextRenderer.MeasureText(
                    e.Text,
                    measureFont,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int rowW = sz.Width + S(54);
                if (rowW > measuredW)
                    measuredW = rowW;
            }
            int contentW = Math.Clamp(measuredW, minW, maxW);

            _viewport = new ViewportPanel { Dock = DockStyle.Fill, BackColor = pal.Background };
            _listPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(0, 0),
                BackColor = pal.Background,
                Margin = new Padding(0)
            };
            _scrollTrack = new ThemedScrollTrack
            {
                Width = Math.Max(5, S(7)),
                Dock = DockStyle.Right,
                Visible = false,
                Margin = new Padding(S(2), 0, 0, 0)
            };
            _scrollTrack.ScrollRequested += ApplyScrollOffset;

            void WireKeepOpen(Control c)
            {
                c.MouseEnter += (_, _) => _owner.CancelCloseHoverFlyout();
                c.MouseLeave += (_, _) => _owner.ScheduleCloseHoverFlyout();
                c.MouseWheel += (_, e) => HandleWheel(e.Delta);
            }

            WireKeepOpen(this);
            WireKeepOpen(_viewport);
            WireKeepOpen(_listPanel);
            WireKeepOpen(_scrollTrack);

            bool lastWasSep = true;
            foreach (var entry in entries)
            {
                if (!IsVisibleListEntry(entry))
                    continue;
                if (entry.IsSeparator)
                {
                    if (!lastWasSep)
                    {
                        var sep = new Panel
                        {
                            Height = 1,
                            Width = Math.Max(40, contentW - 8),
                            BackColor = pal.Border,
                            Tag = "keep-color",
                            Margin = new Padding(S(4), S(3), S(4), S(3))
                        };
                        WireKeepOpen(sep);
                        _listPanel.Controls.Add(sep);
                        lastWasSep = true;
                    }
                    continue;
                }

                lastWasSep = false;
                bool hasChildren = entry.HasChildren;
                var btn = new FlatMenuRowButton(
                    entry.Text,
                    entry.Checked,
                    hasChildren,
                    isExpanded: false,
                    indentLevel: 0,
                    scale: scale,
                    isDimmed: false)
                {
                    Width = contentW,
                    Enabled = entry.Enabled,
                    Margin = new Padding(0, 1, 0, 1)
                };
                if (!string.IsNullOrWhiteSpace(entry.Tooltip))
                    _tip.SetToolTip(btn, entry.Tooltip);
                WireKeepOpen(btn);
                if (hasChildren)
                {
                    var captured = entry;
                    btn.Click += (_, _) =>
                    {
                        if (_owner.IsDisposed || !_owner.IsHandleCreated) return;
                        _owner.BeginInvoke(() =>
                        {
                            if (!_owner.IsDisposed && !_owner._closed && captured.ResolveChildren() is { Count: > 0 } kids)
                                _owner.NavigateIntoSubMenu(captured.Text, kids);
                        });
                    };
                }
                else if (entry.Callback is { } cb)
                {
                    btn.Click += (_, _) =>
                    {
                        if (_owner.IsDisposed || !_owner.IsHandleCreated) return;
                        _owner.BeginInvoke(() =>
                        {
                            if (!_owner.IsDisposed && !_owner._closed)
                                _owner.CloseAndRun(cb);
                        });
                    };
                }
                _listPanel.Controls.Add(btn);
            }

            _viewport.Controls.Add(_listPanel);
            var frame = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                BackColor = pal.Background
            };
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            frame.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            frame.Controls.Add(_viewport, 0, 0);
            frame.Controls.Add(_scrollTrack, 1, 0);
            Controls.Add(frame);

            int totalH = GetTotalListHeight();
            int maxH = Math.Max(ThemePalette.Scale(owner, 180), (int)(wa.Height * 0.72));
            int needH = Math.Min(maxH, totalH + Padding.Vertical + ThemePalette.Scale(owner, 2));
            bool needScroll = totalH > needH - Padding.Vertical;
            _scrollTrack.Visible = needScroll;
            int trackW = needScroll ? _scrollTrack.Width + _scrollTrack.Margin.Horizontal : 0;
            ClientSize = new Size(contentW + trackW + Padding.Horizontal + 2, needH);
            _scrollTrack.UpdateMetrics(totalH, Math.Max(1, needH - Padding.Vertical), 0);

            FormClosed += (_, _) => _tip.Dispose();
        }

        internal void UpdateRowWidths()
        {
            int trackW = _scrollTrack.Visible ? _scrollTrack.Width + _scrollTrack.Margin.Horizontal : 0;
            int itemW = Math.Max(40, ClientSize.Width - Padding.Horizontal - trackW - 2);
            foreach (Control c in _listPanel.Controls)
            {
                if (c is FlatMenuRowButton)
                    c.Width = itemW;
                else if (c is Panel sep && sep.Height == 1)
                    sep.Width = Math.Max(40, itemW - sep.Margin.Horizontal);
            }
        }

        private int GetTotalListHeight()
        {
            int sum = 0;
            foreach (Control c in _listPanel.Controls)
                sum += c.Height + c.Margin.Vertical;
            return Math.Max(sum, _listPanel.PreferredSize.Height);
        }

        private void HandleWheel(int delta)
        {
            int step = ThemePalette.Scale(_owner, 36);
            ApplyScrollOffset(_scrollOffset + (delta < 0 ? step : -step));
        }

        private void ApplyScrollOffset(int targetOffset)
        {
            int maxScroll = Math.Max(0, GetTotalListHeight() - _viewport.ClientSize.Height);
            _scrollOffset = Math.Clamp(targetOffset, 0, maxScroll);
            _listPanel.Top = -_scrollOffset;
            _viewport.Invalidate(true);
            _scrollTrack.UpdateMetrics(GetTotalListHeight(), Math.Max(1, _viewport.ClientSize.Height), _scrollOffset);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int pref = DwmwcpRound;
            _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(ThemePalette.Current.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    internal static void ShowPopup(StyledTrayMenuPopup popup)
    {
        popup.Show();
        if (!popup.IsDisposed && popup.IsHandleCreated)
        {
            popup.Activate();
            SetForegroundWindow(popup.Handle);
        }
    }

    private sealed class ViewportPanel : Panel
    {
        internal ViewportPanel()
        {
            DoubleBuffered = true;
        }
    }

    private sealed class ThemedScrollTrack : Control
    {
        private int _totalH = 1;
        private int _viewH = 1;
        private int _offset;
        private bool _hovered;
        private bool _dragging;
        private int _dragGrabOffsetY;

        internal event Action<int>? ScrollRequested;

        internal ThemedScrollTrack()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void UpdateMetrics(int totalH, int viewH, int offset)
        {
            _totalH = Math.Max(1, totalH);
            _viewH = Math.Max(1, viewH);
            _offset = Math.Clamp(offset, 0, Math.Max(0, _totalH - _viewH));
            Invalidate();
        }

        private RectangleF ComputeThumbRect()
        {
            float h = Math.Max(1, Height);
            if (_totalH <= _viewH)
                return RectangleF.Empty;
            float thumbH = Math.Max(ThemePalette.Scale(this, 18), h * (_viewH / (float)_totalH));
            float travel = Math.Max(1f, h - thumbH);
            int maxOffset = Math.Max(1, _totalH - _viewH);
            float thumbY = travel * (_offset / (float)maxOffset);
            float padX = Math.Max(1f, Width * 0.16f);
            return new RectangleF(padX, thumbY, Math.Max(3f, Width - padX * 2f), thumbH);
        }

        private void ScrollFromThumbY(float targetThumbTop)
        {
            float h = Math.Max(1, Height);
            float thumbH = Math.Max(ThemePalette.Scale(this, 18), h * (_viewH / (float)_totalH));
            float travel = Math.Max(1f, h - thumbH);
            float ratio = Math.Clamp(targetThumbTop / travel, 0f, 1f);
            int nextOffset = (int)Math.Round(ratio * Math.Max(0, _totalH - _viewH));
            ScrollRequested?.Invoke(nextOffset);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var thumb = ComputeThumbRect();
            _dragging = true;
            _dragGrabOffsetY = thumb.Contains(e.Location) ? (int)(e.Y - thumb.Top) : (int)(thumb.Height * 0.5f);
            ScrollFromThumbY(e.Y - _dragGrabOffsetY);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
                ScrollFromThumbY(e.Y - _dragGrabOffsetY);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pal = ThemePalette.Current;
            g.Clear(pal.Background);

            var thumb = ComputeThumbRect();
            if (thumb.IsEmpty)
                return;

            Color thumbCol = (_dragging || _hovered) ? pal.Accent : Color.FromArgb(165, pal.MutedForeground);
            float rad = Math.Min(thumb.Width, thumb.Height) * 0.5f;
            float d = rad * 2f;
            using var gp = new GraphicsPath();
            gp.AddArc(thumb.X, thumb.Y, d, d, 180, 90);
            gp.AddArc(thumb.Right - d, thumb.Y, d, d, 270, 90);
            gp.AddArc(thumb.Right - d, thumb.Bottom - d, d, d, 0, 90);
            gp.AddArc(thumb.X, thumb.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            using var br = new SolidBrush(thumbCol);
            g.FillPath(br, gp);
        }
    }

    private sealed class QuickIconButton : Control
    {
        private readonly string _actionId;
        private readonly bool _isActive;
        private readonly bool _hasChildren;
        private bool _hovered;
        private bool _expanded;

        internal bool IsDimmedForTest => false;

        internal QuickIconButton(string actionId, bool isActive, bool hasChildren)
        {
            _actionId = actionId;
            _isActive = isActive;
            _hasChildren = hasChildren;
            Tag = "keep-color";
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void SetExpanded(bool expanded)
        {
            if (_expanded == expanded) return;
            _expanded = expanded;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            g.Clear(p.Background);

            var box = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
            float baseSz = Math.Min(Width, Height);
            float rad = Math.Max(4f, baseSz * 0.22f);
            Color fillCol = _expanded
                ? Color.FromArgb(p.IsDark ? 65 : 40, p.Accent)
                : _hovered
                    ? p.ButtonHover
                    : _isActive
                        ? Color.FromArgb(p.IsDark ? 36 : 24, p.Accent)
                        : p.ButtonBack;
            using (var gp = new GraphicsPath())
            {
                float d = rad * 2f;
                gp.AddArc(box.X, box.Y, d, d, 180, 90);
                gp.AddArc(box.Right - d, box.Y, d, d, 270, 90);
                gp.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                gp.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                using var br = new SolidBrush(fillCol);
                g.FillPath(br, gp);
                if (_expanded || _hovered)
                {
                    using var pen = new Pen(_expanded ? p.Accent : p.Border, 1f);
                    g.DrawPath(pen, gp);
                }
            }

            float glyphSz = baseSz * 0.60f;
            var glyphRect = new RectangleF((Width - glyphSz) / 2f, (Height - glyphSz) / 2f, glyphSz, glyphSz);
            TrayIconFactory.DrawQuickActionGlyph(g, glyphRect, _actionId, p.Foreground, p.Accent, _isActive || _expanded);

            if (_hasChildren)
            {
                float s = Math.Max(3.5f, baseSz * 0.14f);
                float cx = Width - s * 1.15f;
                float cy = Height - s * 1.0f;
                using var arrowPen = new Pen(_expanded ? p.Accent : p.MutedForeground, Math.Max(1.1f, baseSz * 0.045f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(arrowPen,
                [
                    new PointF(cx - s * 0.55f, cy - s * 0.2f),
                    new PointF(cx, cy + s * 0.3f),
                    new PointF(cx + s * 0.55f, cy - s * 0.2f)
                ]);
            }
        }
    }

    private sealed class FooterIconButton : Control
    {
        private readonly string _footerId;
        private readonly bool _isActive;
        private bool _hovered;

        internal FooterIconButton(string footerId, bool isActive)
        {
            _footerId = footerId;
            _isActive = isActive;
            Tag = "keep-color";
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            g.Clear(p.Background);

            if (_hovered)
            {
                float rad = Math.Max(4f, Math.Min(Width, Height) * 0.20f);
                float d = rad * 2f;
                var box = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
                Color fillCol = _footerId == "exit"
                    ? Color.FromArgb(p.IsDark ? 60 : 35, ThemePalette.DangerColor)
                    : p.ButtonHover;
                using var gp = new GraphicsPath();
                gp.AddArc(box.X, box.Y, d, d, 180, 90);
                gp.AddArc(box.Right - d, box.Y, d, d, 270, 90);
                gp.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                gp.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                using var br = new SolidBrush(fillCol);
                g.FillPath(br, gp);
            }

            float sz = Math.Min(Width, Height) * 0.62f;
            var rect = new RectangleF((Width - sz) * 0.5f, (Height - sz) * 0.5f, sz, sz);
            TrayIconFactory.DrawFooterActionGlyph(g, rect, _footerId, p.Foreground, p.Accent, _isActive);
            if (_isActive)
            {
                float scale = Math.Max(1f, DeviceDpi / 96f);
                TrayIconFactory.DrawCornerCheckmark(
                    g,
                    new RectangleF(0f, 0f, Width, Height),
                    p.Accent,
                    _hovered ? p.ButtonHover : p.Background,
                    scale);
            }
        }
    }

    private sealed class HeaderPillToggleButton : Control
    {
        private readonly string _text;
        private readonly bool _isWarning;
        private bool _hovered;
        private Font? _cachedFont;
        private float _cachedScale;
        private SolidBrush? _bgBrush;
        private SolidBrush? _fgBrush;
        private Pen? _borderPen;
        private Color _cachedBg;
        private Color _cachedFg;
        private Color _cachedBorder;

        internal HeaderPillToggleButton(string text, bool isWarning, int heightPx)
        {
            _text = text;
            _isWarning = isWarning;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = heightPx;
            Width = MeasureWidth();
        }

        private float GetScale() => Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

        private void EnsureFont()
        {
            float s = GetScale();
            if (_cachedFont is not null && Math.Abs(_cachedScale - s) < 0.01f)
                return;
            _cachedFont?.Dispose();
            _cachedScale = s;
            _cachedFont = new Font("Segoe UI", 11f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        private int MeasureWidth()
        {
            EnsureFont();
            float s = GetScale();
            using var g = CreateGraphics();
            int tw = (int)Math.Ceiling(g.MeasureString(_text, _cachedFont!).Width);
            return Math.Max((int)Math.Round(24 * s), tw + (int)Math.Round(10 * s));
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Height = (int)Math.Round(24 * GetScale());
            Width = MeasureWidth();
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cachedFont?.Dispose();
                _bgBrush?.Dispose();
                _fgBrush?.Dispose();
                _borderPen?.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            EnsureFont();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            float s = GetScale();

            Color accent = _isWarning ? ThemePalette.WarningColor : p.Accent;
            Color bg = _hovered ? p.ButtonHover : Color.FromArgb(p.IsDark ? 48 : 30, accent);
            Color fg = accent;
            Color bd = Color.FromArgb(p.IsDark ? 110 : 85, accent);
            if (_bgBrush is null || _cachedBg != bg) { _bgBrush?.Dispose(); _bgBrush = new SolidBrush(bg); _cachedBg = bg; }
            if (_fgBrush is null || _cachedFg != fg) { _fgBrush?.Dispose(); _fgBrush = new SolidBrush(fg); _cachedFg = fg; }
            if (_borderPen is null || _cachedBorder != bd) { _borderPen?.Dispose(); _borderPen = new Pen(bd, 1f); _cachedBorder = bd; }

            g.Clear(p.Background);
            float rad = Math.Max(4f, Height * 0.45f);
            float d = rad * 2f;
            var rf = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 2f), Math.Max(2f, Height - 2f));
            using var gp = new GraphicsPath();
            gp.AddArc(rf.X, rf.Y, d, d, 180, 90);
            gp.AddArc(rf.Right - d, rf.Y, d, d, 270, 90);
            gp.AddArc(rf.Right - d, rf.Bottom - d, d, d, 0, 90);
            gp.AddArc(rf.X, rf.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            g.FillPath(_bgBrush, gp);
            g.DrawPath(_borderPen, gp);

            var sz = g.MeasureString(_text, _cachedFont!);
            g.DrawString(_text, _cachedFont!, _fgBrush, (Width - sz.Width) * 0.5f, (Height - sz.Height) * 0.5f - 0.5f * s);
        }
    }

    private sealed class StatusPillButton : Control
    {
        private readonly string _text;
        private readonly bool _isWarning;
        private bool _hovered;
        private Font? _cachedFont;
        private float _cachedScale;
        private SolidBrush? _bgBrush;
        private SolidBrush? _fgBrush;
        private Pen? _borderPen;
        private Color _cachedBg;
        private Color _cachedFg;
        private Color _cachedBorder;

        internal StatusPillButton(string text, bool isWarning, int heightPx)
        {
            _text = text;
            _isWarning = isWarning;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = heightPx;
            Width = MeasureWidth();
        }

        private float GetScale() => Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

        private void EnsureFont()
        {
            float s = GetScale();
            if (_cachedFont is not null && Math.Abs(_cachedScale - s) < 0.01f)
                return;
            _cachedFont?.Dispose();
            _cachedScale = s;
            _cachedFont = new Font("Segoe UI", 10.6f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private int MeasureWidth()
        {
            EnsureFont();
            float s = GetScale();
            using var g = CreateGraphics();
            int tw = (int)Math.Ceiling(g.MeasureString(_text, _cachedFont!).Width);
            return Math.Min((int)Math.Round(160 * s), Math.Max((int)Math.Round(34 * s), tw + (int)Math.Round(12 * s)));
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Height = (int)Math.Round(24 * GetScale());
            Width = MeasureWidth();
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cachedFont?.Dispose();
                _bgBrush?.Dispose();
                _fgBrush?.Dispose();
                _borderPen?.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            EnsureFont();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            float s = GetScale();

            Color accent = _isWarning ? ThemePalette.WarningColor : p.Accent;
            Color bg = _hovered ? p.ButtonHover : Color.FromArgb(p.IsDark ? 42 : 24, accent);
            Color fg = _isWarning ? ThemePalette.WarningColor : p.Foreground;
            Color bd = Color.FromArgb(p.IsDark ? 95 : 70, accent);
            if (_bgBrush is null || _cachedBg != bg) { _bgBrush?.Dispose(); _bgBrush = new SolidBrush(bg); _cachedBg = bg; }
            if (_fgBrush is null || _cachedFg != fg) { _fgBrush?.Dispose(); _fgBrush = new SolidBrush(fg); _cachedFg = fg; }
            if (_borderPen is null || _cachedBorder != bd) { _borderPen?.Dispose(); _borderPen = new Pen(bd, 1f); _cachedBorder = bd; }

            g.Clear(p.Background);
            float rad = Math.Max(4f, Height * 0.45f);
            float d = rad * 2f;
            var rf = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 2f), Math.Max(2f, Height - 2f));
            using var gp = new GraphicsPath();
            gp.AddArc(rf.X, rf.Y, d, d, 180, 90);
            gp.AddArc(rf.Right - d, rf.Y, d, d, 270, 90);
            gp.AddArc(rf.Right - d, rf.Bottom - d, d, d, 0, 90);
            gp.AddArc(rf.X, rf.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            g.FillPath(_bgBrush, gp);
            g.DrawPath(_borderPen, gp);

            var rect = new RectangleF(5f * s, 0f, Math.Max(8f, Width - 10f * s), Height);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            g.DrawString(_text, _cachedFont!, _fgBrush, rect, sf);
        }
    }

    private sealed class LiveTickerBar : Control
    {
        private readonly List<TickerItem> _items;
        private readonly Action<TickerItem> _onClick;
        private readonly Action<TickerItem>? _onDismiss;
        private readonly Action? _onEmpty;
        private readonly ToolTip? _tip;
        private readonly System.Windows.Forms.Timer _rotateTimer;
        private readonly StringFormat _ellipsisFormat = new()
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private readonly StringFormat _centerFormat = new()
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        private int _index;
        private bool _hovered;
        private string? _lastTipText;
        private Font? _cachedFontRegular;
        private Font? _cachedFontBold;
        private Font? _cachedFontSmall;
        private float _cachedScale;
        private SolidBrush? _bgBrush;
        private SolidBrush? _dotBrush;
        private SolidBrush? _textBrush;
        private SolidBrush? _mutedBrush;
        private Color _cachedBg;
        private Color _cachedDot;
        private Color _cachedText;
        private Color _cachedMuted;
        private RectangleF _prevRect;
        private RectangleF _nextRect;
        private RectangleF _dismissRect;

        internal int ItemCount => _items.Count;
        internal string? CurrentItemText => _items.Count > 0 ? _items[_index % _items.Count].Text : null;

        internal LiveTickerBar(
            IReadOnlyList<TickerItem> items,
            Action<TickerItem> onClick,
            Action<TickerItem>? onDismiss = null,
            Action? onEmpty = null,
            ToolTip? tip = null)
        {
            _items = items.ToList();
            _onClick = onClick;
            _onDismiss = onDismiss;
            _onEmpty = onEmpty;
            _tip = tip;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _rotateTimer = new System.Windows.Forms.Timer { Interval = 5500 };
            _rotateTimer.Tick += (_, _) => OnRotateTick();
            if (_items.Count > 1)
                _rotateTimer.Start();
            Disposed += (_, _) =>
            {
                _rotateTimer.Stop();
                _rotateTimer.Dispose();
                _cachedFontRegular?.Dispose();
                _cachedFontBold?.Dispose();
                _cachedFontSmall?.Dispose();
                _bgBrush?.Dispose();
                _dotBrush?.Dispose();
                _textBrush?.Dispose();
                _mutedBrush?.Dispose();
                _ellipsisFormat.Dispose();
                _centerFormat.Dispose();
            };
            SyncTooltip();
        }

        private float GetScale() => Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

        private void EnsureFonts()
        {
            float s = GetScale();
            if (_cachedFontRegular is not null && Math.Abs(_cachedScale - s) < 0.01f)
                return;
            _cachedFontRegular?.Dispose();
            _cachedFontBold?.Dispose();
            _cachedFontSmall?.Dispose();
            _cachedScale = s;
            _cachedFontRegular = new Font("Segoe UI", 11.0f * s, FontStyle.Regular, GraphicsUnit.Pixel);
            _cachedFontBold = new Font("Segoe UI", 11.0f * s, FontStyle.Bold, GraphicsUnit.Pixel);
            _cachedFontSmall = new Font("Segoe UI", 10.2f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void SyncTooltip()
        {
            if (_tip is null || IsDisposed || _items.Count == 0)
                return;
            var item = _items[_index % _items.Count];
            string tipText = string.IsNullOrWhiteSpace(item.Tooltip) ? item.Text : item.Tooltip!;
            if (_items.Count > 1)
                tipText += $"\n({(_index % _items.Count) + 1}/{_items.Count} — ‹ › / {L.T("колесо мыши", "wheel", "滚轮")})";
            if (!string.Equals(_lastTipText, tipText, StringComparison.Ordinal))
            {
                _lastTipText = tipText;
                _tip.SetToolTip(this, tipText);
            }
        }

        private void OnRotateTick()
        {
            if (IsDisposed || !Visible || _hovered || _items.Count <= 1)
                return;
            var cur = _items[_index % _items.Count];
            if (cur.Priority == TickerPriority.Critical)
                return;
            _index = (_index + 1) % _items.Count;
            SyncTooltip();
            Invalidate();
        }

        internal void StepItem(int delta)
        {
            if (_items.Count <= 1)
                return;
            _index = ((_index + delta) % _items.Count + _items.Count) % _items.Count;
            SyncTooltip();
            Invalidate();
        }

        internal void DismissCurrent()
        {
            if (_items.Count == 0)
                return;
            int idx = _index % _items.Count;
            var item = _items[idx];
            if (!item.CanDismiss)
                return;
            _items.RemoveAt(idx);
            _onDismiss?.Invoke(item);
            if (_items.Count == 0)
            {
                _rotateTimer.Stop();
                _onEmpty?.Invoke();
                return;
            }
            if (_index >= _items.Count)
                _index = 0;
            if (_items.Count <= 1)
                _rotateTimer.Stop();
            SyncTooltip();
            Invalidate();
        }

        internal void ClickCurrentForTest()
        {
            if (_items.Count == 0)
                return;
            _onClick(_items[_index % _items.Count]);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            EnsureFonts();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_items.Count > 1 && e.Delta != 0)
                StepItem(e.Delta > 0 ? -1 : 1);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_items.Count == 0 || e.Button != MouseButtons.Left)
                return;
            var pt = e.Location;
            if (!_dismissRect.IsEmpty && _dismissRect.Contains(pt))
            {
                DismissCurrent();
                return;
            }
            if (!_prevRect.IsEmpty && _prevRect.Contains(pt))
            {
                StepItem(-1);
                return;
            }
            if (!_nextRect.IsEmpty && _nextRect.Contains(pt))
            {
                StepItem(+1);
                return;
            }
            _onClick(_items[_index % _items.Count]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_items.Count == 0)
                return;

            EnsureFonts();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            var item = _items[_index % _items.Count];
            float scale = GetScale();

            bool isCrit = item.Priority == TickerPriority.Critical;
            bool isWarn = item.IsWarning || item.Priority == TickerPriority.Warning;
            bool isTip = item.Priority == TickerPriority.Tip;

            Color dotColor = isCrit
                ? Color.FromArgb(239, 68, 68)
                : isWarn
                    ? ThemePalette.WarningColor
                    : isTip
                        ? p.MutedForeground
                        : p.Accent;

            Color tint = isCrit
                ? Color.FromArgb(p.IsDark ? 56 : 34, dotColor)
                : isWarn
                    ? Color.FromArgb(p.IsDark ? 48 : 30, dotColor)
                    : isTip
                        ? Color.FromArgb(p.IsDark ? 28 : 16, p.MutedForeground)
                        : Color.FromArgb(p.IsDark ? 36 : 22, p.Accent);
            if (_hovered)
                tint = p.ButtonHover;

            Color txtCol = isCrit ? dotColor : (isWarn ? ThemePalette.WarningColor : (isTip ? p.Foreground : p.Accent));
            Color mutedCol = p.MutedForeground;

            if (_bgBrush is null || _cachedBg != tint) { _bgBrush?.Dispose(); _bgBrush = new SolidBrush(tint); _cachedBg = tint; }
            if (_dotBrush is null || _cachedDot != dotColor) { _dotBrush?.Dispose(); _dotBrush = new SolidBrush(dotColor); _cachedDot = dotColor; }
            if (_textBrush is null || _cachedText != txtCol) { _textBrush?.Dispose(); _textBrush = new SolidBrush(txtCol); _cachedText = txtCol; }
            if (_mutedBrush is null || _cachedMuted != mutedCol) { _mutedBrush?.Dispose(); _mutedBrush = new SolidBrush(mutedCol); _cachedMuted = mutedCol; }

            g.Clear(p.Background);
            var box = new RectangleF(0f, 0f, Math.Max(2f, Width - 1f), Math.Max(2f, Height - 1f));
            float rad = 4f * scale;
            using (var gp = new GraphicsPath())
            {
                float d = rad * 2f;
                gp.AddArc(box.X, box.Y, d, d, 180, 90);
                gp.AddArc(box.Right - d, box.Y, d, d, 270, 90);
                gp.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                gp.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                g.FillPath(_bgBrush, gp);
            }

            float rightCursor = Width - 3f * scale;
            if (item.CanDismiss)
            {
                float dw = 15f * scale;
                _dismissRect = new RectangleF(rightCursor - dw, 0f, dw, Height);
                g.DrawString("×", _cachedFontSmall!, _hovered ? _textBrush : _mutedBrush, _dismissRect, _centerFormat);
                rightCursor -= dw;
            }
            else
            {
                _dismissRect = RectangleF.Empty;
            }

            if (_items.Count > 1)
            {
                float aw = 12f * scale;
                _nextRect = new RectangleF(rightCursor - aw, 0f, aw, Height);
                g.DrawString("›", _cachedFontSmall!, _hovered ? _textBrush : _mutedBrush, _nextRect, _centerFormat);
                rightCursor -= aw;

                if (_hovered)
                {
                    string cnt = $"{(_index % _items.Count) + 1}/{_items.Count}";
                    float cw = 20f * scale;
                    var cntRect = new RectangleF(rightCursor - cw, 0f, cw, Height);
                    g.DrawString(cnt, _cachedFontSmall!, _mutedBrush, cntRect, _centerFormat);
                    rightCursor -= cw;
                }

                _prevRect = new RectangleF(rightCursor - aw, 0f, aw, Height);
                g.DrawString("‹", _cachedFontSmall!, _hovered ? _textBrush : _mutedBrush, _prevRect, _centerFormat);
                rightCursor -= aw;
            }
            else
            {
                _prevRect = RectangleF.Empty;
                _nextRect = RectangleF.Empty;
            }

            float dotSz = 6f * scale;
            float dotX = 7f * scale;
            float dotY = (Height - dotSz) * 0.5f;
            g.FillEllipse(_dotBrush, dotX, dotY, dotSz, dotSz);

            float textX = dotX + dotSz + 5f * scale;
            float textW = Math.Max(12f, rightCursor - textX - 2f * scale);
            var textRect = new RectangleF(textX, 0f, textW, Height);
            g.DrawString(item.Text, (isCrit || isWarn) ? _cachedFontBold! : _cachedFontRegular!, _textBrush, textRect, _ellipsisFormat);
        }
    }

    private sealed class FlatMenuRowButton : Button
    {
        private readonly bool _checked;
        private readonly bool _hasSubMenu;
        private readonly bool _isExpanded;
        private readonly int _indent;
        private readonly bool _isDimmed;
        private readonly bool _isDanger;
        private readonly bool _isAccentLabel;
        private bool _hovered;

        internal bool IsDimmedForTest => _isDimmed;
        internal bool IsExpandedForTest => _isExpanded;
        internal int IndentForTest => _indent;

        internal FlatMenuRowButton(
            string text,
            bool isChecked,
            bool hasSubMenu,
            bool isExpanded,
            int indentLevel,
            float scale = 1f,
            bool isDimmed = false,
            bool isDanger = false,
            bool isAccentLabel = false)
        {
            Text = text;
            _checked = isChecked;
            _hasSubMenu = hasSubMenu;
            _isExpanded = isExpanded;
            _indent = indentLevel;
            _isDimmed = isDimmed;
            _isDanger = isDanger;
            _isAccentLabel = isAccentLabel;
            Tag = "keep-color";
            Font = (isAccentLabel || isExpanded) ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            TextAlign = ContentAlignment.MiddleLeft;
            ApplyScaledMetrics(Math.Max(1f, scale));
            Cursor = Cursors.Hand;
        }

        private void ApplyScaledMetrics(float scale)
        {
            int lp = (int)Math.Round((_checked ? 20 : 8) * scale + _indent * 12 * scale);
            int rp = (int)Math.Round((_hasSubMenu ? 18 : 8) * scale);
            Padding = new Padding(lp, (int)Math.Round(2 * scale), rp, (int)Math.Round(2 * scale));
            if (!AutoSize)
                Height = (int)Math.Round(25 * scale);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyScaledMetrics(Math.Max(1f, DeviceDpi / 96f));
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            var g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            float scale = Math.Max(1f, DeviceDpi / 96f);

            g.Clear(p.Background);
            if (_isExpanded && !_isDimmed)
            {
                float rad = 4f * scale;
                float d = rad * 2f;
                var rf = new RectangleF(1f, 0.5f, Width - 2f, Height - 1f);
                using var gp = new GraphicsPath();
                gp.AddArc(rf.X, rf.Y, d, d, 180, 90);
                gp.AddArc(rf.Right - d, rf.Y, d, d, 270, 90);
                gp.AddArc(rf.Right - d, rf.Bottom - d, d, d, 0, 90);
                gp.AddArc(rf.X, rf.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                Color bgTint = _hovered ? p.ButtonHover : Color.FromArgb(p.IsDark ? 34 : 22, p.Accent);
                using var br = new SolidBrush(bgTint);
                g.FillPath(br, gp);
                using var bar = new SolidBrush(p.Accent);
                float barX = Math.Max(2f, (2f + _indent * 12f) * scale);
                g.FillRectangle(bar, barX, 4f * scale, Math.Max(2f, 2.2f * scale), Math.Max(6f, Height - 8f * scale));
            }
            else if (_hovered && Enabled)
            {
                float rad = 4f * scale;
                float d = rad * 2f;
                var rf = new RectangleF(1f, 0.5f, Width - 2f, Height - 1f);
                using var gp = new GraphicsPath();
                gp.AddArc(rf.X, rf.Y, d, d, 180, 90);
                gp.AddArc(rf.Right - d, rf.Y, d, d, 270, 90);
                gp.AddArc(rf.Right - d, rf.Bottom - d, d, d, 0, 90);
                gp.AddArc(rf.X, rf.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                using var br = new SolidBrush(p.ButtonHover);
                g.FillPath(br, gp);
            }

            if (_indent > 0)
            {
                using var guidePen = new Pen(Color.FromArgb(p.IsDark ? 70 : 55, p.Border), Math.Max(1f, scale));
                for (int level = 1; level <= _indent; level++)
                {
                    float gx = (5f + (level - 1) * 12f) * scale;
                    g.DrawLine(guidePen, gx, 0f, gx, Height);
                }
            }

            Color fg = !Enabled
                ? p.MutedForeground
                : _isDimmed && !_hovered
                    ? Color.FromArgb(p.IsDark ? 125 : 140, p.MutedForeground)
                    : _isDanger
                        ? ThemePalette.DangerColor
                        : (_isAccentLabel || _isExpanded)
                            ? p.Accent
                            : p.Foreground;
            var textRect = new Rectangle(
                Padding.Left,
                0,
                Math.Max(10, Width - Padding.Left - Padding.Right),
                Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (_checked)
            {
                float sx = (5f + _indent * 12f) * scale;
                float cy = Height * 0.5f;
                float sz = 9.5f * scale;
                Color checkColor = _isDimmed && !_hovered ? Color.FromArgb(120, p.Accent) : p.Accent;
                using var pen = new Pen(checkColor, Math.Max(1.6f, 1.85f * scale))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen,
                [
                    new PointF(sx, cy),
                    new PointF(sx + sz * 0.35f, cy + sz * 0.35f),
                    new PointF(sx + sz * 0.90f, cy - sz * 0.35f)
                ]);
            }

            if (_hasSubMenu)
            {
                float rx = Width - 10f * scale;
                float cy = Height * 0.5f;
                float d = 3.0f * scale;
                Color arrowColor = (_isExpanded && !_isDimmed)
                    ? p.Accent
                    : _isDimmed && !_hovered
                        ? Color.FromArgb(115, p.MutedForeground)
                        : p.MutedForeground;
                using var arrowPen = new Pen(arrowColor, Math.Max(1.2f, 1.35f * scale))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                if (_isExpanded)
                    g.DrawLines(arrowPen, [new PointF(rx - d, cy - d * 0.4f), new PointF(rx, cy + d * 0.6f), new PointF(rx + d, cy - d * 0.4f)]);
                else
                    g.DrawLines(arrowPen, [new PointF(rx - d * 0.5f, cy - d), new PointF(rx + d * 0.5f, cy), new PointF(rx - d * 0.5f, cy + d)]);
            }
        }
    }
}
