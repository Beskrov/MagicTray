using System.Runtime.InteropServices;

namespace MagicTray;

internal sealed class ToastPopup : Form
{
    private static ToastPopup? _current;
    private static ToastPopup? _progressToast;
    private readonly System.Windows.Forms.Timer _closeTimer;
    private readonly System.Windows.Forms.Timer? _animTimer;
    private readonly ThemeColors _palette;
    private readonly Label _lblTitle;
    private readonly Label _lblText;
    private readonly bool _isProgressMode;
    private int? _progressPercent;
    private Color? _accentOverride;
    private int _marqueePhase;

    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            return cp;
        }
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
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = _isProgressMode
            ? ThemePalette.ScalePadding(this, 16, 10, 14, 14)
            : ThemePalette.ScalePadding(this, 16, 10, 14, 10);

        var panel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = colors.Back,
            Cursor = Cursors.Hand,
            MaximumSize = new Size(ThemePalette.Scale(this, 360), 0),
            Margin = new Padding(0)
        };

        _lblTitle = new Label
        {
            Text = title,
            Font = ThemePalette.BoldFont,
            ForeColor = colors.Title,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(this, 340), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
        };

        _lblText = new Label
        {
            Text = text,
            Font = ThemePalette.BaseFont,
            ForeColor = colors.Body,
            BackColor = Color.Transparent,
            Cursor = Cursors.Hand,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(this, 340), 0),
            Margin = new Padding(0)
        };

        panel.Controls.Add(_lblTitle);
        panel.Controls.Add(_lblText);
        Controls.Add(panel);

        Click += (_, _) => Close();
        panel.Click += (_, _) => Close();
        _lblTitle.Click += (_, _) => Close();
        _lblText.Click += (_, _) => Close();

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

    private void RepositionBottomRight()
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int margin = ThemePalette.Scale(this, 12);
        Location = new Point(wa.Right - Width - margin, wa.Bottom - Height - margin);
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

    internal static void Show(string title, string text, int durationMs = 3500)
    {
        Action showAction = () =>
        {
            try
            {
                _current?.Close();
                _current = new ToastPopup(title, text, durationMs);
                _current.Show();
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
                _progressToast.Show();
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
                _progressToast.Show();
            }
            catch { }
        };

        if (GpuController.UiInvoke is not null)
            GpuController.UiInvoke(completeAction);
        else
            completeAction();
    }
}