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

    internal sealed record TickerItem(
        string Text,
        Action? OnClick = null,
        bool IsWarning = false);

    private readonly Action<Action>? _scheduleAction;
    private readonly System.Windows.Forms.Timer _focusTimer;
    private readonly System.Windows.Forms.Timer _hoverOpenTimer;
    private readonly System.Windows.Forms.Timer _hoverCloseTimer;
    private readonly long _ignoreDeactivateUntilTick;
    private readonly IReadOnlyList<QuickHeaderItem> _quickItems;
    private readonly IReadOnlyList<CapturedTrayMenuEntry> _entries;
    private readonly List<(string Title, IReadOnlyList<CapturedTrayMenuEntry> Entries)> _navStack = [];
    private readonly List<QuickIconButton> _quickButtons = [];
    private readonly ToolTip _tip;
    private readonly XButtonBackMessageFilter _xButtonFilter;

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
                "Balanced • Battery 84% • dGPU D3cold • v1.6.2",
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
            new(L.T("NVIDIA RTX 4060 (D3cold — спит)", "NVIDIA RTX 4060 (D3cold — sleeping)", "NVIDIA RTX 4060（D3cold 休眠）"), true, false, false, null,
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
        Action<Action>? scheduleAction)
    {
        _quickItems = quickItems;
        _entries = FlattenEntriesToTwoLevels(entries);
        _scheduleAction = scheduleAction;
        _ignoreDeactivateUntilTick = Environment.TickCount64 + 350;
        _tip = new ToolTip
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
        if (_quickItems.Count > 0)
        {
            var iconStrip = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(popupW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            };
            int btnSz = ThemePalette.Scale(this, 30);
            for (int i = 0; i < _quickItems.Count; i++)
            {
                int capturedIdx = i;
                var item = _quickItems[i];
                bool hasChildren = item.HasChildren;
                var qBtn = new QuickIconButton(item.ActionId, item.IsActive, hasChildren)
                {
                    Size = new Size(btnSz, btnSz),
                    Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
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
                iconStrip.Controls.Add(qBtn);
            }
            _iconStrip = iconStrip;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(iconStrip, 0, row++);
        }

        if (tickerItems.Count > 0)
        {
            _tickerBar = new LiveTickerBar(tickerItems, item =>
            {
                if (item.OnClick is { } cb)
                    CloseAndRun(cb);
            })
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
            L.T("Справка, батарея и контакты", "Help, Battery & Contacts", "帮助、电池与联系")), 1, 0);
        footerStrip.Controls.Add(MakeFooterIcon(
            "autostart", startupEnabled, onToggleStartup,
            startupEnabled
                ? L.T("Автозапуск Windows: Включён (нажмите чтобы отключить)", "Windows Autostart: On (click to disable)", "开机自启：已开启（点击关闭）")
                : L.T("Автозапуск Windows: Выключен (нажмите чтобы включить)", "Windows Autostart: Off (click to enable)", "开机自启：已关闭（点击开启）")), 2, 0);
        footerStrip.Controls.Add(MakeFooterIcon(
            "exit", false, onExit,
            L.T("Выход из MagicTray", "Exit MagicTray", "退出 MagicTray")), 3, 0);

        _footerStrip = footerStrip;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footerStrip, 0, row);

        Controls.Add(root);
        RebuildMenuList();
        ThemePalette.Apply(this);
        SyncChromeColors();
        FitAndPositionNearCursor(preserveSize: false, preserveLocation: false);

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

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ThemePalette.Current.Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
            if (entry.IsSeparator || entry.Children is not { Count: > 0 })
            {
                result.Add(entry);
                continue;
            }
            var flattenedChildren = FlattenSubEntriesToSingleLevel(entry.Children);
            result.Add(entry with { Children = flattenedChildren });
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
                if (_viewport.IsHandleCreated)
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
            bool hasChildren = entry.Children is { Count: > 0 };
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
                    WireSubMenuHover(btn, captured.Text, captured.Children!);
                else
                    btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                btn.Click += (_, _) => NavigateIntoSubMenu(captured.Text, captured.Children!, replaceFromDepth: replaceFrom);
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
            bool hasChildren = entry.Children is { Count: > 0 };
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
                    WireSubMenuHover(btn, captured.Text, captured.Children!);
                else
                    btn.MouseEnter += (_, _) => ScheduleCloseHoverFlyout();
                btn.Click += (_, _) => NavigateIntoSubMenu(captured.Text, captured.Children!);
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
                strip.PerformLayout();
                nonScrollOverhead += Math.Max(strip.Height, strip.PreferredSize.Height) + strip.Margin.Vertical;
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
        if (!preserveLocation)
        {
            var pt = Cursor.Position;
            int x = Math.Clamp(pt.X - Width / 2, work.Left + 8, Math.Max(work.Left + 8, work.Right - Width - 8));
            int y = pt.Y - Height - ThemePalette.Scale(this, 8);
            if (y < work.Top + 8)
                y = Math.Clamp(pt.Y + ThemePalette.Scale(this, 8), work.Top + 8, Math.Max(work.Top + 8, work.Bottom - Height - 8));
            Location = new Point(x, y);
        }
        else
        {
            int x = Math.Clamp(Left, work.Left + 8, Math.Max(work.Left + 8, work.Right - Width - 8));
            int y = Math.Clamp(Top, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - Height - 8));
            Location = new Point(x, y);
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

    private void WireSubMenuHover(Control rowBtn, string title, IReadOnlyList<CapturedTrayMenuEntry> children)
    {
        rowBtn.MouseEnter += (_, _) =>
        {
            if (_closed || IsDisposed || children.Count == 0)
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
        var flyout = new SubMenuFlyoutForm(this, entries);
        var wa = Screen.FromControl(this).WorkingArea;
        var bounds = ComputeFlyoutBounds(
            Bounds,
            anchorTop,
            flyout.Size,
            wa,
            gapPx: ThemePalette.Scale(this, 4),
            edgePad: ThemePalette.Scale(this, 8),
            alignPad: ThemePalette.Scale(this, 4));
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
        private readonly ToolTip _tip;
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

        internal SubMenuFlyoutForm(StyledTrayMenuPopup owner, IReadOnlyList<CapturedTrayMenuEntry> entries)
        {
            _owner = owner;
            _tip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 550, ReshowDelay = 200, ShowAlways = true };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            var pal = ThemePalette.Current;
            BackColor = pal.Background;
            ForeColor = pal.Foreground;
            Padding = ThemePalette.ScalePadding(owner, 5);

            float scale = Math.Max(1f, owner.DeviceDpi / 96f);
            var wa = Screen.FromControl(owner).WorkingArea;
            int minW = ThemePalette.Scale(owner, 210);
            int maxW = Math.Min(ThemePalette.Scale(owner, 380), Math.Max(minW, wa.Width / 2));
            int measuredW = minW;
            foreach (var e in entries)
            {
                if (e.IsSeparator || !IsVisibleListEntry(e) || string.IsNullOrWhiteSpace(e.Text))
                    continue;
                var sz = TextRenderer.MeasureText(
                    e.Text,
                    ThemePalette.BaseFont,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int rowW = sz.Width + ThemePalette.Scale(owner, 54);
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
                Width = Math.Max(5, ThemePalette.Scale(owner, 7)),
                Dock = DockStyle.Right,
                Visible = false,
                Margin = ThemePalette.ScalePadding(owner, 2, 0, 0, 0)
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
                            Margin = ThemePalette.ScalePadding(owner, 4, 3, 4, 3)
                        };
                        WireKeepOpen(sep);
                        _listPanel.Controls.Add(sep);
                        lastWasSep = true;
                    }
                    continue;
                }

                lastWasSep = false;
                bool hasChildren = entry.Children is { Count: > 0 };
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
                            if (!_owner.IsDisposed && !_owner._closed)
                                _owner.NavigateIntoSubMenu(captured.Text, captured.Children!);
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
            float rad = Math.Max(4f, Width * 0.22f);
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

            float pad = Width * 0.20f;
            var glyphRect = new RectangleF(pad, pad, Width - pad * 2f, Height - pad * 2f);
            TrayIconFactory.DrawQuickActionGlyph(g, glyphRect, _actionId, p.Foreground, p.Accent, _isActive || _expanded);

            if (_hasChildren)
            {
                float s = Math.Max(3.5f, Width * 0.14f);
                float cx = Width - s * 1.1f;
                float cy = Height - s * 1.0f;
                using var arrowPen = new Pen(_expanded ? p.Accent : p.MutedForeground, Math.Max(1.1f, Width * 0.045f))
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

    private sealed class LiveTickerBar : Control
    {
        private readonly IReadOnlyList<TickerItem> _items;
        private readonly Action<TickerItem> _onClick;
        private readonly System.Windows.Forms.Timer _animTimer;
        private int _index;
        private float _scrollPx;
        private int _pauseTicks = 35;
        private bool _hovered;
        private string? _cachedMeasureText;
        private int _cachedMeasureDpi;
        private float _cachedMeasureWidth;

        internal LiveTickerBar(IReadOnlyList<TickerItem> items, Action<TickerItem> onClick)
        {
            _items = items;
            _onClick = onClick;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

            _animTimer = new System.Windows.Forms.Timer { Interval = 35 };
            _animTimer.Tick += (_, _) => OnTick();
            _animTimer.Start();
            Disposed += (_, _) =>
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            };
        }

        private float MeasureCurrentTextWidth(string text)
        {
            int dpi = DeviceDpi;
            if (dpi == _cachedMeasureDpi && string.Equals(text, _cachedMeasureText, StringComparison.Ordinal))
                return _cachedMeasureWidth;

            using var g = CreateGraphics();
            float scale = Math.Max(1f, dpi / 96f);
            using var f = new Font("Segoe UI", 11.2f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _cachedMeasureText = text;
            _cachedMeasureDpi = dpi;
            _cachedMeasureWidth = g.MeasureString(text, f).Width;
            return _cachedMeasureWidth;
        }

        private void OnTick()
        {
            if (IsDisposed || !Visible || _hovered || _items.Count == 0)
                return;

            string text = _items[_index].Text;
            float avail = Math.Max(40f, Width - 14f);
            float textW = MeasureCurrentTextWidth(text);

            if (textW > avail + 4f)
            {
                if (_pauseTicks > 0)
                {
                    _pauseTicks--;
                    return;
                }
                _scrollPx += Math.Max(1.0f, DeviceDpi / 96f);
                if (_scrollPx >= textW - avail + 24f)
                {
                    _scrollPx = 0f;
                    _pauseTicks = 35;
                    if (_items.Count > 1)
                        _index = (_index + 1) % _items.Count;
                }
                Invalidate();
            }
            else if (_items.Count > 1)
            {
                _pauseTicks--;
                if (_pauseTicks <= -75)
                {
                    _pauseTicks = 35;
                    _scrollPx = 0f;
                    _index = (_index + 1) % _items.Count;
                    Invalidate();
                }
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (_items.Count > 0)
                _onClick(_items[_index % _items.Count]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_items.Count == 0)
                return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemePalette.Current;
            var item = _items[_index % _items.Count];
            float scale = Math.Max(1f, DeviceDpi / 96f);

            Color tint = item.IsWarning
                ? Color.FromArgb(p.IsDark ? 48 : 30, ThemePalette.WarningColor)
                : Color.FromArgb(p.IsDark ? 36 : 22, p.Accent);
            if (_hovered)
                tint = p.ButtonHover;

            g.Clear(p.Background);
            var box = new RectangleF(0f, 0f, Width - 1f, Height - 1f);
            float rad = 4f * scale;
            using (var gp = new GraphicsPath())
            {
                float d = rad * 2f;
                gp.AddArc(box.X, box.Y, d, d, 180, 90);
                gp.AddArc(box.Right - d, box.Y, d, d, 270, 90);
                gp.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                gp.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                using var br = new SolidBrush(tint);
                g.FillPath(br, gp);
            }

            float padX = 7f * scale;
            var clipRect = new RectangleF(padX, 0f, Math.Max(10f, Width - padX * 2f), Height);
            var gState = g.Save();
            g.SetClip(clipRect);

            using var f = new Font("Segoe UI", 11.2f * scale, item.IsWarning ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            Color txtCol = item.IsWarning ? ThemePalette.WarningColor : p.Accent;
            using var txtBr = new SolidBrush(txtCol);
            float txtH = g.MeasureString(item.Text, f).Height;
            float y = Math.Max(0f, (Height - txtH) * 0.5f);
            g.DrawString(item.Text, f, txtBr, padX - _scrollPx, y);

            g.Restore(gState);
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
