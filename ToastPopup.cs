using System.Runtime.InteropServices;

namespace MagicTray;

internal sealed class ToastPopup : Form
{
    private static ToastPopup? _current;
    private static ToastPopup? _progressToast;
    private readonly System.Windows.Forms.Timer _closeTimer;
    private readonly System.Windows.Forms.Timer? _animTimer;
    private readonly ThemeColors _palette;
    private readonly FlowLayoutPanel _panel;
    private readonly Label _lblTitle;
    private readonly Label _lblText;
    private readonly bool _isProgressMode;
    private readonly bool _isDarkTheme;
    private int? _progressPercent;
    private Color? _accentOverride;
    private int _marqueePhase;

    internal const int DefaultQuickDurationMs = 1700;

    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int WM_NCHITTEST = 0x0084;
    private const int HTTRANSPARENT = -1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            // Обычные быстрые уведомления пропускают клики насквозь, чтобы никогда не блокировать Пульт и полноэкранные приложения.
            if (!_isProgressMode)
                cp.ExStyle |= WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)MA_NOACTIVATE;
            return;
        }
        if (!_isProgressMode && m.Msg == WM_NCHITTEST)
        {
            m.Result = (IntPtr)HTTRANSPARENT;
            return;
        }
        base.WndProc(ref m);
    }

    internal static int ComputeQuickDurationMs(string? text)
    {
        int len = text?.Length ?? 0;
        if (len <= 70)
            return DefaultQuickDurationMs;
        if (len <= 140)
            return 2400;
        return 3200;
    }

    internal static bool ShouldShowTitle(string? title, bool isProgressMode)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;
        if (isProgressMode)
            return true;
        return !string.Equals(title.Trim(), "MagicTray", StringComparison.OrdinalIgnoreCase);
    }

    internal static Point ComputeCornerLocation(
        Rectangle workingArea,
        Size toastSize,
        int margin,
        Rectangle? openDeckBounds)
    {
        int defaultX = Math.Max(workingArea.Left + margin, workingArea.Right - toastSize.Width - margin);
        int defaultY = Math.Max(workingArea.Top + margin, workingArea.Bottom - toastSize.Height - margin);
        var defaultRect = new Rectangle(defaultX, defaultY, toastSize.Width, toastSize.Height);

        if (openDeckBounds is not { Width: > 0, Height: > 0 } deck || !defaultRect.IntersectsWith(deck))
            return new Point(defaultX, defaultY);

        int gap = Math.Max(6, margin / 2);

        // 1. Аккуратно ставим компактное уведомление прямо над открытым Пультом у правого края.
        int aboveY = deck.Top - toastSize.Height - gap;
        if (aboveY >= workingArea.Top + margin)
            return new Point(defaultX, aboveY);

        // 2. Если Пульт высокий и доходит до верха экрана — ставим слева от Пульта внизу.
        int leftX = deck.Left - toastSize.Width - gap;
        if (leftX >= workingArea.Left + margin)
            return new Point(leftX, defaultY);

        // 3. Запасной вариант — правый верхний угол рабочей области.
        return new Point(defaultX, workingArea.Top + margin);
    }

    internal static int ComputeProgressPercent(int processed, int total)
    {
        if (total <= 0 || processed <= 0)
            return 0;
        return Math.Clamp((int)Math.Round(processed * 100.0 / total), 0, 100);
    }

    internal static (Color Back, Color Title, Color Body, Color Border, Color Accent) ResolveColors(ThemeColors palette)
    {
        var back = palette.Surface;
        var title = palette.Foreground;
        var body = palette.IsDark
            ? Color.FromArgb(196, 202, 214)
            : Color.FromArgb(56, 62, 72);
        return (back, title, body, palette.Border, palette.Accent);
    }

    private ToastPopup(
        string title,
        string text,
        int durationMs,
        bool isProgressMode = false,
        int? progressPercent = null,
        Color? accentOverride = null)
    {
        _palette = ThemePalette.Current;
        _isDarkTheme = _palette.IsDark;
        _isProgressMode = isProgressMode;
        _progressPercent = progressPercent;
        _accentOverride = accentOverride;
        var colors = ResolveColors(_palette);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = colors.Back;
        ForeColor = colors.Title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        // Лёгкая полупрозрачность (WS_EX_LAYERED) даёт аккуратный HUD-вид поверх полноэкранных окон
        // и обеспечивает корректную работу сквозных кликов WS_EX_TRANSPARENT в DWM.
        Opacity = _isProgressMode ? 0.96 : 0.90;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = _isProgressMode
            ? ThemePalette.ScalePadding(this, 14, 8, 12, 12)
            : ThemePalette.ScalePadding(this, 11, 6, 10, 6);

        int maxPanelWidth = ThemePalette.Scale(this, _isProgressMode ? 330 : 270);
        int maxTextWidth = ThemePalette.Scale(this, _isProgressMode ? 310 : 252);
        bool showTitle = ShouldShowTitle(title, _isProgressMode);

        _panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = colors.Back,
            Cursor = _isProgressMode ? Cursors.Hand : Cursors.Default,
            MaximumSize = new Size(maxPanelWidth, 0),
            Margin = new Padding(0)
        };

        _lblTitle = new Label
        {
            Text = title,
            Font = _isProgressMode ? ThemePalette.BoldFont : ThemePalette.SmallBoldFont,
            ForeColor = colors.Title,
            BackColor = Color.Transparent,
            Cursor = _isProgressMode ? Cursors.Hand : Cursors.Default,
            AutoSize = true,
            Visible = showTitle,
            MaximumSize = new Size(maxTextWidth, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 1)
        };

        _lblText = new Label
        {
            Text = text,
            Font = _isProgressMode ? ThemePalette.BaseFont : ThemePalette.SmallFont,
            ForeColor = showTitle ? colors.Body : colors.Title,
            BackColor = Color.Transparent,
            Cursor = _isProgressMode ? Cursors.Hand : Cursors.Default,
            AutoSize = true,
            MaximumSize = new Size(maxTextWidth, 0),
            Margin = new Padding(0)
        };

        _panel.Controls.Add(_lblTitle);
        _panel.Controls.Add(_lblText);
        Controls.Add(_panel);

        if (_isProgressMode)
        {
            Click += (_, _) => Close();
            _panel.Click += (_, _) => Close();
            _lblTitle.Click += (_, _) => Close();
            _lblText.Click += (_, _) => Close();
        }

        _closeTimer = new System.Windows.Forms.Timer { Interval = Math.Max(800, durationMs) };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!IsDisposed) Close();
        };

        if (_isProgressMode)
        {
            _animTimer = new System.Windows.Forms.Timer { Interval = 40 };
            _animTimer.Tick += (_, _) =>
            {
                if (IsDisposed || _progressPercent is not null || _closeTimer.Enabled)
                    return;
                _marqueePhase = (_marqueePhase + 4) % 100;
                Invalidate();
            };
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color accent = _accentOverride ?? _palette.Accent;
        using var accentBrush = new SolidBrush(accent);
        e.Graphics.FillRectangle(accentBrush, 0, 0, Math.Max(3, ThemePalette.Scale(this, 3)), ClientSize.Height);

        if (_isProgressMode && ClientSize.Width > 4 && ClientSize.Height > 6)
        {
            int barH = Math.Max(3, ThemePalette.Scale(this, 4));
            int trackW = ClientSize.Width - 2;
            int y = ClientSize.Height - barH - 1;
            using var trackBrush = new SolidBrush(_palette.Border);
            e.Graphics.FillRectangle(trackBrush, 1, y, trackW, barH);

            if (_progressPercent is int pct)
            {
                int fillW = Math.Clamp(pct, 0, 100) * trackW / 100;
                if (fillW > 0)
                    e.Graphics.FillRectangle(accentBrush, 1, y, fillW, barH);
            }
            else
            {
                int segW = Math.Max(24, trackW / 3);
                int maxLeft = Math.Max(0, trackW - segW);
                int segLeft = 1 + (maxLeft * _marqueePhase) / 100;
                e.Graphics.FillRectangle(accentBrush, segLeft, y, segW, barH);
            }
        }

        using var borderPen = new Pen(_palette.Border, 1f);
        e.Graphics.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    private void ApplyDpiMetrics()
    {
        Padding = _isProgressMode
            ? ThemePalette.ScalePadding(this, 14, 8, 12, 12)
            : ThemePalette.ScalePadding(this, 11, 6, 10, 6);
        int maxPanelWidth = ThemePalette.Scale(this, _isProgressMode ? 330 : 270);
        int maxTextWidth = ThemePalette.Scale(this, _isProgressMode ? 310 : 252);
        _panel.MaximumSize = new Size(maxPanelWidth, 0);
        _lblTitle.MaximumSize = new Size(maxTextWidth, 0);
        _lblText.MaximumSize = new Size(maxTextWidth, 0);
        _lblTitle.Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 1);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed)
            return;
        ApplyDpiMetrics();
        PerformLayout();
        RepositionBottomRight();
        Invalidate();
    }

    internal static Rectangle ResolveTargetWorkingArea(Rectangle? openDeckBounds, Point cursorPos)
    {
        if (openDeckBounds is { Width: > 0, Height: > 0 } deck)
            return Screen.FromRectangle(deck).WorkingArea;

        return Screen.FromPoint(cursorPos).WorkingArea;
    }

    private void RepositionBottomRight()
    {
        var deck = TrayCommandPopup.GetVisibleBounds();
        var wa = ResolveTargetWorkingArea(deck, Cursor.Position);
        if (wa.Width <= 0 || wa.Height <= 0)
            wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int margin = ThemePalette.Scale(this, 10);
        Location = ComputeCornerLocation(wa, Size, margin, deck);
    }

    private void UpdateQuickContent(string title, string text, int durationMs)
    {
        if (IsDisposed)
            return;

        var colors = ResolveColors(_palette);
        bool showTitle = ShouldShowTitle(title, isProgressMode: false);
        _lblTitle.Text = title;
        _lblTitle.Visible = showTitle;
        _lblText.Text = text;
        _lblText.ForeColor = showTitle ? colors.Body : colors.Title;

        _closeTimer.Stop();
        _closeTimer.Interval = Math.Max(800, durationMs);
        _closeTimer.Start();

        PerformLayout();
        RepositionBottomRight();
        if (IsHandleCreated)
        {
            SetWindowPos(
                Handle,
                HWND_TOPMOST,
                Left,
                Top,
                Width,
                Height,
                SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        }
        Invalidate();
    }

    private void ShowNoActivate()
    {
        if (!IsHandleCreated)
            CreateHandle();
        PerformLayout();
        RepositionBottomRight();
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(
            Handle,
            HWND_TOPMOST,
            Left,
            Top,
            Width,
            Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        if (_closeTimer.Interval > 0 && (!_isProgressMode || _accentOverride is not null))
            _closeTimer.Start();
        if (_animTimer is not null && _isProgressMode && _progressPercent is null && !_closeTimer.Enabled)
            _animTimer.Start();
    }

    private void UpdateProgressContent(string title, string text, int? progressPercent, Color? accentOverride, int autoCloseMs)
    {
        if (IsDisposed)
            return;

        _lblTitle.Text = title;
        _lblText.Text = text;
        _progressPercent = progressPercent;
        _accentOverride = accentOverride;

        if (_animTimer is not null)
        {
            if (_isProgressMode && progressPercent is null && autoCloseMs <= 0)
                _animTimer.Start();
            else
                _animTimer.Stop();
        }

        if (autoCloseMs > 0)
        {
            _closeTimer.Stop();
            _closeTimer.Interval = Math.Max(800, autoCloseMs);
            _closeTimer.Start();
        }
        else
        {
            _closeTimer.Stop();
        }

        PerformLayout();
        RepositionBottomRight();
        if (IsHandleCreated)
        {
            SetWindowPos(
                Handle,
                HWND_TOPMOST,
                Left,
                Top,
                Width,
                Height,
                SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        }
        Invalidate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RepositionBottomRight();
        if (_closeTimer.Interval > 0 && (!_isProgressMode || _accentOverride is not null))
            _closeTimer.Start();
        if (_animTimer is not null && _isProgressMode && _progressPercent is null && !_closeTimer.Enabled)
            _animTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer?.Dispose();
            _closeTimer.Dispose();
        }
        if (ReferenceEquals(_current, this)) _current = null;
        if (ReferenceEquals(_progressToast, this)) _progressToast = null;
        base.Dispose(disposing);
    }

    internal static void Show(string title, string text, int durationMs = DefaultQuickDurationMs)
    {
        Action showAction = () =>
        {
            try
            {
                // При быстрой серии кликов обновляем существующий компактный тост на месте:
                // без очереди, без мерцания и с моментальным сбросом короткого таймера.
                if (_current is { IsDisposed: false } existing
                    && existing._isDarkTheme == ThemePalette.Current.IsDark)
                {
                    existing.UpdateQuickContent(title, text, durationMs);
                    return;
                }

                _current?.Close();
                _current = new ToastPopup(title, text, durationMs);
                _current.ShowNoActivate();
            }
            catch { }
        };

        if (GpuController.UiInvoke is not null)
            GpuController.UiInvoke(showAction);
        else
            showAction();
    }

    internal static void ShowProgress(string title, string text, int? progressPercent = null)
    {
        Action updateAction = () =>
        {
            try
            {
                if (_progressToast is { IsDisposed: false } existing)
                {
                    existing.UpdateProgressContent(title, text, progressPercent, accentOverride: null, autoCloseMs: 0);
                    return;
                }

                _current?.Close();
                _progressToast = new ToastPopup(title, text, durationMs: 800, isProgressMode: true, progressPercent: progressPercent);
                _progressToast.ShowNoActivate();
            }
            catch { }
        };

        if (GpuController.UiInvoke is not null)
            GpuController.UiInvoke(updateAction);
        else
            updateAction();
    }

    internal static void CompleteProgress(string title, string text, int durationMs = 3500, bool isError = false, bool isWarning = false)
    {
        Action completeAction = () =>
        {
            try
            {
                Color accent = isError
                    ? ThemePalette.DangerColor
                    : (isWarning ? ThemePalette.WarningColor : ThemePalette.SuccessColor);
                int pct = (isError || isWarning) ? 0 : 100;
                int closeMs = Math.Max(800, durationMs);

                if (_progressToast is { IsDisposed: false } existing)
                {
                    existing.UpdateProgressContent(title, text, pct, accent, closeMs);
                    return;
                }

                _current?.Close();
                _progressToast = new ToastPopup(title, text, closeMs, isProgressMode: true, progressPercent: pct, accentOverride: accent);
                _progressToast.ShowNoActivate();
            }
            catch { }
        };

        if (GpuController.UiInvoke is not null)
            GpuController.UiInvoke(completeAction);
        else
            completeAction();
    }

    internal static ToastPopup CreateForLayoutTest(string title, string text, bool isProgressMode = false, int? progressPercent = null)
        => new(title, text, DefaultQuickDurationMs, isProgressMode, progressPercent);
}