using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace MagicTray;

internal enum ToastIconKind
{
    None,
    TouchpadOn,
    TouchpadOff,
    MicOn,
    MicOff,
    CameraOn,
    CameraOff,
    WifiOn,
    WifiOff,
    BacklightOff,
    BacklightLow,
    BacklightHigh,
    BacklightAuto,
    PowerSmart,
    PowerPerformance,
    PowerHunter,
    PowerWarning,
    RefreshRate,
    WinLockOn,
    WinLockOff,
    FnLockOn,
    FnLockOff,
    Screenshot,
    Display,
    AudioSpeakers,
    AudioHeadphones,
    MediaPlayPause,
    MediaNext,
    MediaPrev,
    Timer,
    Warning
}

internal sealed class ToastPopup : Form
{
    private static ToastPopup? _current;
    private static ToastPopup? _progressToast;
    private readonly System.Windows.Forms.Timer _closeTimer;
    private readonly System.Windows.Forms.Timer? _animTimer;
    private readonly ThemeColors _palette;
    private string _title;
    private string _text;
    private Rectangle _titleBounds;
    private Rectangle _textBounds;
    private Rectangle _textPanelBounds;
    private readonly bool _isProgressMode;
    private readonly bool _isDarkTheme;
    private ToastIconKind _icon;
    private int? _progressPercent;
    private Color? _accentOverride;
    private int _marqueePhase;
    private bool _emphasizeMarkedLine;
    private readonly Action? _onClick;
    private int _lockedEmphasizeWidth;
    private readonly List<StyledToastLine> _styledLines = [];

    private readonly record struct StyledToastLine(string Text, Rectangle Bounds, bool IsFeatured);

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
        if (string.IsNullOrWhiteSpace(text))
            return DefaultQuickDurationMs;

        string trimmed = text.Trim();
        int len = trimmed.Length;
        int cjkCount = 0;
        for (int i = 0; i < len; i++)
        {
            char c = trimmed[i];
            if (c is >= '\u4E00' and <= '\u9FFF')
                cjkCount++;
        }

        // CJK conveys roughly twice as many words per character as Cyrillic/Latin.
        int effectiveLen = (cjkCount * 10 >= len * 3) ? len * 2 : len;
        if (effectiveLen <= 40)
            return DefaultQuickDurationMs;
        if (effectiveLen <= 75)
            return 2300;
        if (effectiveLen <= 115)
            return 3000;
        if (effectiveLen <= 165)
            return 3800;
        if (effectiveLen <= 220)
            return 4600;
        return 5200;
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

    internal static Color ResolveDefaultAccent(ToastIconKind icon, ThemeColors palette) => icon switch
    {
        ToastIconKind.TouchpadOn
            or ToastIconKind.MicOn
            or ToastIconKind.CameraOn
            or ToastIconKind.WifiOn
            or ToastIconKind.WinLockOff => ThemePalette.SuccessColor,
        ToastIconKind.TouchpadOff
            or ToastIconKind.MicOff
            or ToastIconKind.CameraOff
            or ToastIconKind.WifiOff => ThemePalette.DangerColor,
        ToastIconKind.PowerPerformance
            or ToastIconKind.BacklightHigh
            or ToastIconKind.WinLockOn
            or ToastIconKind.PowerWarning
            or ToastIconKind.Warning => ThemePalette.WarningColor,
        ToastIconKind.PowerHunter => Color.FromArgb(232, 68, 58),
        ToastIconKind.BacklightOff => palette.IsDark
            ? Color.FromArgb(148, 156, 170)
            : Color.FromArgb(110, 118, 130),
        _ => palette.Accent
    };

    private ToastPopup(
        string title,
        string text,
        int durationMs,
        bool isProgressMode = false,
        int? progressPercent = null,
        Color? accentOverride = null,
        ToastIconKind icon = ToastIconKind.None,
        ThemeColors? paletteOverride = null,
        bool emphasizeMarkedLine = false,
        Action? onClick = null)
    {
        _palette = paletteOverride ?? ThemePalette.Current;
        _isDarkTheme = _palette.IsDark;
        _isProgressMode = isProgressMode;
        _title = title ?? string.Empty;
        _text = text ?? string.Empty;
        _icon = isProgressMode ? ToastIconKind.None : icon;
        _progressPercent = progressPercent;
        _accentOverride = accentOverride;
        _emphasizeMarkedLine = emphasizeMarkedLine;
        _onClick = onClick;
        var colors = ResolveColors(_palette);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);
        BackColor = colors.Back;
        ForeColor = colors.Title;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoSize = false;
        Cursor = (_isProgressMode || _onClick is not null) ? Cursors.Hand : Cursors.Default;

        RecalculateLayout();

        if (_isProgressMode || _onClick is not null)
        {
            MouseClick += (_, _) =>
            {
                var cb = _onClick;
                if (!IsDisposed) Close();
                cb?.Invoke();
            };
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
        RecalculateLayout();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (!IsDisposed)
            RecalculateLayout();
    }

    private Rectangle GetIconBounds()
    {
        int iconBox = ThemePalette.Scale(this, 34);
        int iconX = ThemePalette.Scale(this, 12);
        int iconY = Math.Max(ThemePalette.Scale(this, 6), (ClientSize.Height - iconBox) / 2);
        return new Rectangle(iconX, iconY, iconBox, iconBox);
    }

    private (Font TitleFont, Font BodyFont) CreateScaledPixelFonts()
    {
        float dpiScale = Math.Max(1f, DeviceDpi / 96f);
        float px = (_isProgressMode ? 9.0f : 8.5f) * (96f / 72f) * dpiScale;
        var titleFont = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
        var bodyFont = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
        return (titleFont, bodyFont);
    }

    private void RecalculateLayout()
    {
        bool hasIcon = !_isProgressMode && _icon != ToastIconKind.None;
        var pad = _isProgressMode
            ? ThemePalette.ScalePadding(this, 14, 8, 12, 12)
            : hasIcon
                ? ThemePalette.ScalePadding(this, 56, 8, 12, 8)
                : ThemePalette.ScalePadding(this, 12, 7, 12, 7);
        int minH = hasIcon ? ThemePalette.Scale(this, 50) : 0;
        int maxTextLogical = _isProgressMode
            ? 310
            : (_emphasizeMarkedLine ? 320 : (hasIcon && _text.Contains('\n') ? 296 : (hasIcon ? 244 : 252)));
        int maxTextWidth = ThemePalette.Scale(this, maxTextLogical);
        bool showTitle = ShouldShowTitle(_title, _isProgressMode);
        int titleGap = showTitle && !string.IsNullOrEmpty(_text) ? Math.Max(1, ThemePalette.Scale(this, 2)) : 0;

        using var fonts = CreateDisposableFonts();
        using var featuredFont = CreateScaledPixelFont(11.8f, FontStyle.Bold);
        using var mutedFont = CreateScaledPixelFont(7.6f, FontStyle.Regular);
        using var measBmp = new Bitmap(1, 1);
        using var measGraphics = Graphics.FromImage(measBmp);
        measGraphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var sf = new StringFormat(StringFormatFlags.LineLimit) { HotkeyPrefix = HotkeyPrefix.None };
        using var lineSf = new StringFormat(StringFormatFlags.NoWrap)
        {
            HotkeyPrefix = HotkeyPrefix.None,
            Trimming = StringTrimming.EllipsisCharacter
        };

        static Size MeasureStringPx(Graphics g, string text, Font font, int maxW, StringFormat fmt)
        {
            SizeF measured = g.MeasureString(text, font, new SizeF(maxW, 10000f), fmt);
            return new Size(
                Math.Max(1, (int)Math.Ceiling(measured.Width) + 2),
                Math.Max(1, (int)Math.Ceiling(measured.Height) + 2));
        }

        Size titleSize = showTitle && !string.IsNullOrWhiteSpace(_title)
            ? MeasureStringPx(measGraphics, _title, fonts.TitleFont, maxTextWidth, sf)
            : Size.Empty;

        _styledLines.Clear();
        Size textSize = Size.Empty;
        var stagedLines = new List<(string Text, Size Size, bool IsFeatured)>();
        if (_emphasizeMarkedLine && !string.IsNullOrEmpty(_text))
        {
            int pillPadX = ThemePalette.Scale(this, 6);
            int pillPadY = ThemePalette.Scale(this, 3);
            int lineGap = Math.Max(1, ThemePalette.Scale(this, 2));
            int totalH = 0;
            int minStableW = Math.Min(maxTextWidth, ThemePalette.Scale(this, 210));
            int maxPossibleFeaturedW = minStableW;
            int availFeaturedW = Math.Max(40, maxTextWidth - pillPadX * 2);

            foreach (string raw in _text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0)
                    continue;

                bool isFeatured = line.StartsWith("▸ ", StringComparison.Ordinal);
                string bareLine = isFeatured ? line[2..].TrimStart() : line.TrimStart();
                string asFeatured = "▸ " + bareLine;
                Size featFullSz = MeasureStringPx(measGraphics, asFeatured, featuredFont, int.MaxValue / 2, lineSf);
                maxPossibleFeaturedW = Math.Max(maxPossibleFeaturedW, Math.Min(maxTextWidth, featFullSz.Width + pillPadX * 2));

                Font f = isFeatured ? featuredFont : mutedFont;
                int availW = isFeatured ? availFeaturedW : maxTextWidth;
                Size sz = MeasureStringPx(measGraphics, line, f, availW, lineSf);
                int boxW = isFeatured ? Math.Min(maxTextWidth, sz.Width + pillPadX * 2) : Math.Min(maxTextWidth, sz.Width);
                int boxH = isFeatured ? sz.Height + pillPadY * 2 : sz.Height;
                if (stagedLines.Count > 0)
                    totalH += lineGap;
                totalH += boxH;
                stagedLines.Add((line, new Size(boxW, boxH), isFeatured));
            }
            if (stagedLines.Count > 0)
            {
                int stableW = Math.Min(maxTextWidth, Math.Max(_lockedEmphasizeWidth, maxPossibleFeaturedW));
                _lockedEmphasizeWidth = stableW;
                textSize = new Size(stableW, totalH);
            }
        }
        else if (!string.IsNullOrEmpty(_text))
        {
            textSize = MeasureStringPx(measGraphics, _text, fonts.BodyFont, maxTextWidth, sf);
        }

        int contentW = Math.Max(1, Math.Min(maxTextWidth, Math.Max(titleSize.Width, textSize.Width)));
        int contentH = Math.Max(1, titleSize.Height + titleGap + textSize.Height);

        int clientW = Math.Max(ThemePalette.Scale(this, 80), pad.Left + contentW + pad.Right);
        int progressExtra = _isProgressMode ? ThemePalette.Scale(this, 6) : 0;
        int clientH = Math.Max(minH, pad.Top + contentH + pad.Bottom + progressExtra);

        int textTop = Math.Max(pad.Top, (clientH - progressExtra - contentH) / 2);
        _titleBounds = showTitle && titleSize.Height > 0
            ? new Rectangle(pad.Left, textTop, contentW, titleSize.Height)
            : Rectangle.Empty;
        int bodyTop = showTitle && titleSize.Height > 0 ? textTop + titleSize.Height + titleGap : textTop;
        _textBounds = textSize.Height > 0
            ? new Rectangle(pad.Left, bodyTop, contentW, textSize.Height)
            : Rectangle.Empty;
        _textPanelBounds = new Rectangle(pad.Left, textTop, contentW, contentH);

        if (stagedLines.Count > 0)
        {
            int lineGap = Math.Max(1, ThemePalette.Scale(this, 2));
            int yCursor = bodyTop;
            foreach (var item in stagedLines)
            {
                _styledLines.Add(new StyledToastLine(item.Text, new Rectangle(pad.Left, yCursor, contentW, item.Size.Height), item.IsFeatured));
                yCursor += item.Size.Height + lineGap;
            }
        }

        if (ClientSize.Width != clientW || ClientSize.Height != clientH)
            ClientSize = new Size(clientW, clientH);
    }

    private Font CreateScaledPixelFont(float logicalPointSize, FontStyle style)
    {
        float dpiScale = Math.Max(1f, DeviceDpi / 96f);
        float px = logicalPointSize * (96f / 72f) * dpiScale;
        return new Font("Segoe UI", px, style, GraphicsUnit.Pixel);
    }

    private sealed class DisposableFontPair(Font titleFont, Font bodyFont) : IDisposable
    {
        internal Font TitleFont => titleFont;
        internal Font BodyFont => bodyFont;
        public void Dispose()
        {
            titleFont.Dispose();
            bodyFont.Dispose();
        }
    }

    private DisposableFontPair CreateDisposableFonts()
    {
        var (titleFont, bodyFont) = CreateScaledPixelFonts();
        return new DisposableFontPair(titleFont, bodyFont);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (!IsDisposed)
            RecalculateLayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var colors = ResolveColors(_palette);
        using (var bgBrush = new SolidBrush(colors.Back))
            e.Graphics.FillRectangle(bgBrush, ClientRectangle);

        Color accent = _accentOverride ?? ResolveDefaultAccent(_icon, _palette);
        using (var softTopGlow = new SolidBrush(Color.FromArgb(_palette.IsDark ? 16 : 10, accent)))
            e.Graphics.FillRectangle(softTopGlow, 0, 0, ClientSize.Width, ClientSize.Height);

        using var accentBrush = new SolidBrush(accent);
        e.Graphics.FillRectangle(accentBrush, 0, 0, Math.Max(3, ThemePalette.Scale(this, 4)), ClientSize.Height);

        if (!_isProgressMode && _icon != ToastIconKind.None)
            PaintToastIcon(e.Graphics, GetIconBounds(), _icon, accent, _palette.IsDark);

        using (var fonts = CreateDisposableFonts())
        {
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using var sf = new StringFormat(StringFormatFlags.LineLimit) { HotkeyPrefix = HotkeyPrefix.None };
            bool showTitle = ShouldShowTitle(_title, _isProgressMode);
            if (showTitle && !string.IsNullOrWhiteSpace(_title) && _titleBounds.Width > 0 && _titleBounds.Height > 0)
            {
                using var titleBrush = new SolidBrush(colors.Title);
                e.Graphics.DrawString(_title, fonts.TitleFont, titleBrush, _titleBounds, sf);
            }

            if (_emphasizeMarkedLine && _styledLines.Count > 0)
            {
                using var featuredFont = CreateScaledPixelFont(11.8f, FontStyle.Bold);
                using var mutedFont = CreateScaledPixelFont(7.6f, FontStyle.Regular);
                using var titleBrush = new SolidBrush(colors.Title);
                using var mutedBrush = new SolidBrush(_palette.MutedForeground);
                using var pillFill = new SolidBrush(Color.FromArgb(_palette.IsDark ? 42 : 24, accent));
                using var pillPen = new Pen(Color.FromArgb(_palette.IsDark ? 92 : 66, accent), 1f);
                int pillPadX = ThemePalette.Scale(this, 6);

                using var singleLineFmt = new StringFormat(StringFormatFlags.NoWrap)
                {
                    HotkeyPrefix = HotkeyPrefix.None,
                    Trimming = StringTrimming.EllipsisCharacter,
                    LineAlignment = StringAlignment.Center
                };

                foreach (var item in _styledLines)
                {
                    if (item.IsFeatured)
                    {
                        using var pillPath = CreateRoundedRectPath(
                            item.Bounds.X, item.Bounds.Y,
                            Math.Max(4, item.Bounds.Width - 1), Math.Max(4, item.Bounds.Height - 1),
                            ThemePalette.Scale(this, 5));
                        e.Graphics.FillPath(pillFill, pillPath);
                        e.Graphics.DrawPath(pillPen, pillPath);

                        var inner = new Rectangle(
                            item.Bounds.X + pillPadX,
                            item.Bounds.Y,
                            Math.Max(1, item.Bounds.Width - pillPadX * 2),
                            item.Bounds.Height);
                        e.Graphics.DrawString(item.Text, featuredFont, titleBrush, inner, singleLineFmt);
                    }
                    else
                    {
                        e.Graphics.DrawString(item.Text, mutedFont, mutedBrush, item.Bounds, singleLineFmt);
                    }
                }
            }
            else if (!string.IsNullOrEmpty(_text) && _textBounds.Width > 0 && _textBounds.Height > 0)
            {
                using var textBrush = new SolidBrush(showTitle ? colors.Body : colors.Title);
                e.Graphics.DrawString(_text, fonts.BodyFont, textBrush, _textBounds, sf);
            }
        }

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

    internal static void PaintToastIcon(Graphics g, Rectangle bounds, ToastIconKind icon, Color accent, bool isDark)
    {
        if (icon == ToastIconKind.None || bounds.Width < 8 || bounds.Height < 8)
            return;

        var saved = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float x = bounds.X;
            float y = bounds.Y;
            float w = bounds.Width;
            float h = bounds.Height;
            float cx = x + w * 0.5f;
            float cy = y + h * 0.5f;
            float sw = Math.Max(1.6f, w / 15f);

            using var badgeBrush = new SolidBrush(Color.FromArgb(isDark ? 48 : 26, accent));
            using var badgeBorder = new Pen(Color.FromArgb(isDark ? 95 : 70, accent), Math.Max(1f, w / 28f));
            using var softFillBrush = new SolidBrush(Color.FromArgb(isDark ? 58 : 34, accent));
            using var badgePath = CreateRoundedRectPath(x + 0.5f, y + 0.5f, w - 1f, h - 1f, w * 0.25f);
            g.FillPath(badgeBrush, badgePath);
            g.DrawPath(badgeBorder, badgePath);

            using var pen = new Pen(accent, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var thinPen = new Pen(accent, Math.Max(1.25f, sw * 0.78f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var fillBrush = new SolidBrush(accent);
            using var slashBackPen = new Pen(isDark ? Color.FromArgb(30, 32, 38) : Color.FromArgb(245, 247, 250), sw * 2.1f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            void DrawSlash()
            {
                float x1 = x + w * 0.22f, y1 = y + h * 0.78f;
                float x2 = x + w * 0.78f, y2 = y + h * 0.22f;
                g.DrawLine(slashBackPen, x1, y1, x2, y2);
                g.DrawLine(pen, x1, y1, x2, y2);
            }

            switch (icon)
            {
                case ToastIconKind.TouchpadOn:
                case ToastIconKind.TouchpadOff:
                {
                    float px = x + w * 0.18f, py = y + h * 0.24f, pw = w * 0.64f, ph = h * 0.52f;
                    using var tp = CreateRoundedRectPath(px, py, pw, ph, w * 0.09f);
                    g.FillPath(softFillBrush, tp);
                    g.DrawPath(pen, tp);
                    float splitY = py + ph * 0.68f;
                    g.DrawLine(thinPen, px + sw * 0.4f, splitY, px + pw - sw * 0.4f, splitY);
                    g.DrawLine(thinPen, cx, splitY, cx, py + ph - sw * 0.3f);
                    if (icon == ToastIconKind.TouchpadOn)
                    {
                        float dot = Math.Max(2.5f, w * 0.10f);
                        g.FillEllipse(fillBrush, cx - dot * 0.5f, py + ph * 0.34f - dot * 0.5f, dot, dot);
                    }
                    else
                    {
                        DrawSlash();
                    }
                    break;
                }
                case ToastIconKind.MicOn:
                case ToastIconKind.MicOff:
                {
                    float mw = w * 0.22f, mh = h * 0.34f;
                    using var cap = CreateRoundedRectPath(cx - mw * 0.5f, y + h * 0.17f, mw, mh, mw * 0.5f);
                    g.FillPath(softFillBrush, cap);
                    g.DrawPath(pen, cap);
                    float arcW = w * 0.42f, arcH = h * 0.34f;
                    g.DrawArc(pen, cx - arcW * 0.5f, y + h * 0.26f, arcW, arcH, 0f, 180f);
                    float cupBot = y + h * 0.60f;
                    g.DrawLine(pen, cx, cupBot, cx, y + h * 0.77f);
                    g.DrawLine(pen, cx - w * 0.14f, y + h * 0.77f, cx + w * 0.14f, y + h * 0.77f);
                    if (icon == ToastIconKind.MicOff)
                        DrawSlash();
                    break;
                }
                case ToastIconKind.CameraOn:
                case ToastIconKind.CameraOff:
                {
                    float bw = w * 0.62f, bh = h * 0.42f;
                    float bx = cx - bw * 0.5f, by = y + h * 0.34f;
                    using var body = CreateRoundedRectPath(bx, by, bw, bh, w * 0.09f);
                    g.FillPath(softFillBrush, body);
                    g.DrawPath(pen, body);
                    g.DrawLine(pen, cx - w * 0.14f, by, cx - w * 0.08f, y + h * 0.25f);
                    g.DrawLine(pen, cx - w * 0.08f, y + h * 0.25f, cx + w * 0.08f, y + h * 0.25f);
                    g.DrawLine(pen, cx + w * 0.08f, y + h * 0.25f, cx + w * 0.14f, by);
                    float lr = w * 0.13f;
                    g.DrawEllipse(pen, cx - lr, by + bh * 0.5f - lr, lr * 2f, lr * 2f);
                    if (icon == ToastIconKind.CameraOff)
                        DrawSlash();
                    break;
                }
                case ToastIconKind.WifiOn:
                case ToastIconKind.WifiOff:
                {
                    float dotY = y + h * 0.74f;
                    float r1 = w * 0.16f, r2 = w * 0.29f, r3 = w * 0.42f;
                    g.DrawArc(pen, cx - r3, dotY - r3, r3 * 2f, r3 * 2f, -135f, 90f);
                    g.DrawArc(pen, cx - r2, dotY - r2, r2 * 2f, r2 * 2f, -135f, 90f);
                    g.DrawArc(pen, cx - r1, dotY - r1, r1 * 2f, r1 * 2f, -135f, 90f);
                    float dot = Math.Max(2.6f, w * 0.10f);
                    g.FillEllipse(fillBrush, cx - dot * 0.5f, dotY - dot * 0.5f, dot, dot);
                    if (icon == ToastIconKind.WifiOff)
                        DrawSlash();
                    break;
                }
                case ToastIconKind.BacklightOff:
                case ToastIconKind.BacklightLow:
                case ToastIconKind.BacklightHigh:
                case ToastIconKind.BacklightAuto:
                {
                    float barY = y + h * 0.67f;
                    float barW = w * 0.60f;
                    using var barRect = CreateRoundedRectPath(cx - barW * 0.5f, barY, barW, h * 0.13f, w * 0.04f);
                    g.FillPath(softFillBrush, barRect);
                    g.DrawPath(thinPen, barRect);

                    if (icon == ToastIconKind.BacklightAuto)
                    {
                        using var f = new Font("Segoe UI", Math.Max(8f, w * 0.36f), FontStyle.Bold, GraphicsUnit.Pixel);
                        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString("A", f, fillBrush, new RectangleF(x, y + h * 0.15f, w, h * 0.45f), sf);
                    }
                    else
                    {
                        float rInner = w * 0.15f;
                        float rOuter = icon == ToastIconKind.BacklightHigh ? w * 0.37f : w * 0.27f;
                        float baseRayY = barY - h * 0.05f;
                        foreach (double deg in new[] { -145.0, -112.5, -90.0, -67.5, -35.0 })
                        {
                            double rad = deg * Math.PI / 180.0;
                            float cos = (float)Math.Cos(rad);
                            float sin = (float)Math.Sin(rad);
                            g.DrawLine(
                                icon == ToastIconKind.BacklightHigh ? pen : thinPen,
                                cx + cos * rInner, baseRayY + sin * rInner,
                                cx + cos * rOuter, baseRayY + sin * rOuter);
                        }
                        if (icon == ToastIconKind.BacklightLow)
                        {
                            float d = Math.Max(2.2f, w * 0.08f);
                            g.FillEllipse(fillBrush, cx - d * 0.5f, baseRayY - d * 0.6f, d, d);
                        }
                        else if (icon == ToastIconKind.BacklightHigh)
                        {
                            float d = Math.Max(2.2f, w * 0.08f);
                            g.FillEllipse(fillBrush, cx - w * 0.09f - d * 0.5f, baseRayY - d * 0.6f, d, d);
                            g.FillEllipse(fillBrush, cx + w * 0.09f - d * 0.5f, baseRayY - d * 0.6f, d, d);
                        }
                        if (icon == ToastIconKind.BacklightOff)
                            DrawSlash();
                    }
                    break;
                }
                case ToastIconKind.PowerSmart:
                {
                    float r = w * 0.33f;
                    float gy = y + h * 0.66f;
                    g.DrawArc(pen, cx - r, gy - r, r * 2f, r * 2f, -170f, 160f);
                    g.DrawLine(pen, cx, gy, cx + w * 0.14f, gy - h * 0.23f);
                    float dot = Math.Max(2.8f, w * 0.12f);
                    g.FillEllipse(fillBrush, cx - dot * 0.5f, gy - dot * 0.5f, dot, dot);
                    break;
                }
                case ToastIconKind.PowerPerformance:
                {
                    PointF[] bolt =
                    [
                        new(cx + w * 0.07f, y + h * 0.16f),
                        new(cx - w * 0.18f, y + h * 0.52f),
                        new(cx + w * 0.01f, y + h * 0.52f),
                        new(cx - w * 0.08f, y + h * 0.84f),
                        new(cx + w * 0.20f, y + h * 0.45f),
                        new(cx + w * 0.01f, y + h * 0.45f)
                    ];
                    g.FillPolygon(fillBrush, bolt);
                    break;
                }
                case ToastIconKind.PowerHunter:
                {
                    PointF[] topChevron =
                    [
                        new(cx - w * 0.25f, y + h * 0.48f),
                        new(cx, y + h * 0.20f),
                        new(cx + w * 0.25f, y + h * 0.48f)
                    ];
                    PointF[] botChevron =
                    [
                        new(cx - w * 0.25f, y + h * 0.74f),
                        new(cx, y + h * 0.46f),
                        new(cx + w * 0.25f, y + h * 0.74f)
                    ];
                    g.DrawLines(pen, topChevron);
                    g.DrawLines(pen, botChevron);
                    break;
                }
                case ToastIconKind.RefreshRate:
                {
                    float r = w * 0.28f;
                    g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, -145f, 130f);
                    g.DrawArc(pen, cx - r, cy - r, r * 2f, r * 2f, 35f, 130f);
                    // Стрелки на концах дуг
                    g.DrawLine(pen, cx + r * 0.86f, cy - r * 0.36f, cx + r * 0.96f, cy - r * 0.06f);
                    g.DrawLine(pen, cx + r * 0.62f, cy - r * 0.18f, cx + r * 0.96f, cy - r * 0.06f);
                    g.DrawLine(pen, cx - r * 0.86f, cy + r * 0.36f, cx - r * 0.96f, cy + r * 0.06f);
                    g.DrawLine(pen, cx - r * 0.62f, cy + r * 0.18f, cx - r * 0.96f, cy + r * 0.06f);
                    break;
                }
                case ToastIconKind.WinLockOn:
                case ToastIconKind.WinLockOff:
                {
                    float lw = w * 0.46f, lh = h * 0.34f;
                    float lx = cx - lw * 0.5f, ly = y + h * 0.45f;
                    using var lockBody = CreateRoundedRectPath(lx, ly, lw, lh, w * 0.06f);
                    g.DrawPath(pen, lockBody);
                    float sr = w * 0.14f;
                    if (icon == ToastIconKind.WinLockOn)
                    {
                        g.DrawArc(pen, cx - sr, ly - sr * 1.15f, sr * 2f, sr * 2.1f, 180f, 180f);
                        float dot = Math.Max(2.2f, w * 0.09f);
                        g.FillEllipse(fillBrush, cx - dot * 0.5f, ly + lh * 0.5f - dot * 0.5f, dot, dot);
                    }
                    else
                    {
                        g.DrawArc(pen, cx - sr, ly - sr * 1.45f, sr * 2f, sr * 2.1f, 180f, 130f);
                    }
                    break;
                }
                case ToastIconKind.FnLockOn:
                case ToastIconKind.FnLockOff:
                {
                    float kw = w * 0.68f, kh = h * 0.52f;
                    using var keycap = CreateRoundedRectPath(cx - kw * 0.5f, cy - kh * 0.5f, kw, kh, w * 0.10f);
                    if (icon == ToastIconKind.FnLockOn)
                    {
                        g.FillPath(softFillBrush, keycap);
                        float ledD = Math.Max(2.4f, w * 0.09f);
                        g.FillEllipse(fillBrush, cx + kw * 0.30f - ledD * 0.5f, cy - kh * 0.28f - ledD * 0.5f, ledD, ledD);
                    }
                    g.DrawPath(pen, keycap);
                    using var f = new Font("Segoe UI", Math.Max(7.5f, w * 0.33f), FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("Fn", f, fillBrush, new RectangleF(x, y, w, h), sf);
                    if (icon == ToastIconKind.FnLockOff)
                        DrawSlash();
                    break;
                }
                case ToastIconKind.Screenshot:
                {
                    float l = x + w * 0.22f, r = x + w * 0.78f, t = y + h * 0.24f, b = y + h * 0.76f;
                    float seg = w * 0.16f;
                    g.DrawLines(pen, new PointF[] { new(l, t + seg), new(l, t), new(l + seg, t) });
                    g.DrawLines(pen, new PointF[] { new(r - seg, t), new(r, t), new(r, t + seg) });
                    g.DrawLines(pen, new PointF[] { new(l, b - seg), new(l, b), new(l + seg, b) });
                    g.DrawLines(pen, new PointF[] { new(r - seg, b), new(r, b), new(r, b - seg) });
                    float dot = Math.Max(2.6f, w * 0.10f);
                    g.FillEllipse(fillBrush, cx - dot * 0.5f, cy - dot * 0.5f, dot, dot);
                    break;
                }
                case ToastIconKind.Display:
                {
                    float dw = w * 0.64f, dh = h * 0.44f;
                    using var disp = CreateRoundedRectPath(cx - dw * 0.5f, y + h * 0.23f, dw, dh, w * 0.06f);
                    g.DrawPath(pen, disp);
                    g.DrawLine(pen, cx, y + h * 0.67f, cx, y + h * 0.77f);
                    g.DrawLine(pen, cx - w * 0.16f, y + h * 0.77f, cx + w * 0.16f, y + h * 0.77f);
                    break;
                }
                case ToastIconKind.AudioSpeakers:
                {
                    PointF[] cone =
                    [
                        new(x + w * 0.20f, y + h * 0.41f),
                        new(x + w * 0.34f, y + h * 0.41f),
                        new(x + w * 0.50f, y + h * 0.24f),
                        new(x + w * 0.50f, y + h * 0.76f),
                        new(x + w * 0.34f, y + h * 0.59f),
                        new(x + w * 0.20f, y + h * 0.59f)
                    ];
                    g.FillPolygon(softFillBrush, cone);
                    g.DrawPolygon(pen, cone);
                    float arcX = x + w * 0.48f;
                    g.DrawArc(pen, arcX - w * 0.11f, cy - h * 0.16f, w * 0.24f, h * 0.32f, -55f, 110f);
                    g.DrawArc(pen, arcX - w * 0.16f, cy - h * 0.28f, w * 0.40f, h * 0.56f, -55f, 110f);
                    break;
                }
                case ToastIconKind.AudioHeadphones:
                {
                    g.DrawArc(pen, x + w * 0.22f, y + h * 0.22f, w * 0.56f, h * 0.56f, 180f, 180f);
                    using var leftCup = CreateRoundedRectPath(x + w * 0.20f, y + h * 0.48f, w * 0.17f, h * 0.28f, w * 0.06f);
                    using var rightCup = CreateRoundedRectPath(x + w * 0.63f, y + h * 0.48f, w * 0.17f, h * 0.28f, w * 0.06f);
                    g.FillPath(softFillBrush, leftCup);
                    g.FillPath(softFillBrush, rightCup);
                    g.DrawPath(pen, leftCup);
                    g.DrawPath(pen, rightCup);
                    break;
                }
                case ToastIconKind.MediaPlayPause:
                {
                    PointF[] tri =
                    [
                        new(x + w * 0.21f, y + h * 0.28f),
                        new(x + w * 0.49f, cy),
                        new(x + w * 0.21f, y + h * 0.72f)
                    ];
                    g.FillPolygon(fillBrush, tri);
                    g.DrawLine(pen, x + w * 0.61f, y + h * 0.30f, x + w * 0.61f, y + h * 0.70f);
                    g.DrawLine(pen, x + w * 0.76f, y + h * 0.30f, x + w * 0.76f, y + h * 0.70f);
                    break;
                }
                case ToastIconKind.MediaNext:
                {
                    PointF[] tri =
                    [
                        new(x + w * 0.25f, y + h * 0.27f),
                        new(x + w * 0.59f, cy),
                        new(x + w * 0.25f, y + h * 0.73f)
                    ];
                    g.FillPolygon(fillBrush, tri);
                    g.DrawLine(pen, x + w * 0.71f, y + h * 0.28f, x + w * 0.71f, y + h * 0.72f);
                    break;
                }
                case ToastIconKind.MediaPrev:
                {
                    g.DrawLine(pen, x + w * 0.29f, y + h * 0.28f, x + w * 0.29f, y + h * 0.72f);
                    PointF[] tri =
                    [
                        new(x + w * 0.75f, y + h * 0.27f),
                        new(x + w * 0.41f, cy),
                        new(x + w * 0.75f, y + h * 0.73f)
                    ];
                    g.FillPolygon(fillBrush, tri);
                    break;
                }
                case ToastIconKind.Timer:
                {
                    float r = Math.Min(w, h) * 0.28f;
                    float cyTimer = y + h * 0.56f;
                    g.DrawEllipse(pen, cx - r, cyTimer - r, r * 2f, r * 2f);
                    // Crown button and top stem.
                    g.DrawLine(pen, cx - r * 0.35f, cyTimer - r - h * 0.12f, cx + r * 0.35f, cyTimer - r - h * 0.12f);
                    g.DrawLine(pen, cx, cyTimer - r - h * 0.12f, cx, cyTimer - r);
                    // Hands.
                    g.DrawLine(pen, cx, cyTimer, cx, cyTimer - r * 0.56f);
                    g.DrawLine(pen, cx, cyTimer, cx + r * 0.44f, cyTimer + r * 0.20f);
                    break;
                }
                case ToastIconKind.PowerWarning:
                case ToastIconKind.Warning:
                default:
                {
                    PointF[] tri =
                    [
                        new(cx, y + h * 0.20f),
                        new(x + w * 0.80f, y + h * 0.76f),
                        new(x + w * 0.20f, y + h * 0.76f)
                    ];
                    g.DrawPolygon(pen, tri);
                    g.DrawLine(pen, cx, y + h * 0.39f, cx, y + h * 0.57f);
                    float dot = Math.Max(2.4f, w * 0.09f);
                    g.FillEllipse(fillBrush, cx - dot * 0.5f, y + h * 0.65f - dot * 0.5f, dot, dot);
                    break;
                }
            }
        }
        finally
        {
            g.Restore(saved);
        }
    }

    private static GraphicsPath CreateRoundedRectPath(float x, float y, float w, float h, float radius)
    {
        float d = Math.Min(Math.Min(w, h), Math.Max(1f, radius * 2f));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (IsDisposed)
            return;
        RecalculateLayout();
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

    private void UpdateQuickContent(
        string title,
        string text,
        ToastIconKind icon,
        Color? accentOverride,
        int durationMs,
        bool emphasizeMarkedLine = false)
    {
        if (IsDisposed)
            return;

        if (_icon != icon || !emphasizeMarkedLine)
            _lockedEmphasizeWidth = 0;
        _icon = icon;
        _accentOverride = accentOverride;
        _title = title ?? string.Empty;
        _text = text ?? string.Empty;
        _emphasizeMarkedLine = emphasizeMarkedLine;

        _closeTimer.Stop();
        _closeTimer.Interval = Math.Max(800, durationMs);
        _closeTimer.Start();

        RecalculateLayout();
        RepositionBottomRight();
        if (!IsHandleCreated)
            CreateHandle();
        SetWindowPos(
            Handle,
            HWND_TOPMOST,
            Left,
            Top,
            Width,
            Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        Invalidate();
        Refresh();
    }

    private void ShowNoActivate()
    {
        RecalculateLayout();
        RepositionBottomRight();
        if (!Visible)
            Show();
        SetWindowPos(
            Handle,
            HWND_TOPMOST,
            Left,
            Top,
            Width,
            Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        Invalidate();
        Refresh();
        if (_closeTimer.Interval > 0 && (!_isProgressMode || _accentOverride is not null))
            _closeTimer.Start();
        if (_animTimer is not null && _isProgressMode && _progressPercent is null && !_closeTimer.Enabled)
            _animTimer.Start();
    }

    private void UpdateProgressContent(string title, string text, int? progressPercent, Color? accentOverride, int autoCloseMs)
    {
        if (IsDisposed)
            return;

        _title = title ?? string.Empty;
        _text = text ?? string.Empty;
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

        RecalculateLayout();
        RepositionBottomRight();
        if (!IsHandleCreated)
            CreateHandle();
        SetWindowPos(
            Handle,
            HWND_TOPMOST,
            Left,
            Top,
            Width,
            Height,
            SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        Invalidate();
        Refresh();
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
        => Show(title, text, ToastIconKind.None, accentOverride: null, durationMs: durationMs);

    internal static void Show(
        string title,
        string text,
        ToastIconKind icon,
        Color? accentOverride = null,
        int durationMs = DefaultQuickDurationMs,
        bool emphasizeMarkedLine = false,
        Action? onClick = null)
    {
        if (string.IsNullOrWhiteSpace(text) && !ShouldShowTitle(title, isProgressMode: false))
            return;

        Action showAction = () =>
        {
            try
            {
                // При быстрой серии кликов обновляем существующий компактный тост на месте:
                // без очереди, без мерцания и с моментальным сбросом короткого таймера.
                if (onClick is null
                    && _current is { IsDisposed: false, _onClick: null } existing
                    && existing._isDarkTheme == ThemePalette.Current.IsDark)
                {
                    existing.UpdateQuickContent(title, text, icon, accentOverride, durationMs, emphasizeMarkedLine);
                    return;
                }

                _current?.Close();
                _current = new ToastPopup(title, text, durationMs, isProgressMode: false, progressPercent: null, accentOverride: accentOverride, icon: icon, emphasizeMarkedLine: emphasizeMarkedLine, onClick: onClick);
                _current.ShowNoActivate();
            }
            catch { }
        };

        if (GpuController.UiInvoke is not null)
            GpuController.UiInvoke(showAction);
        else if (CanShowDirectlyOnCurrentThread())
            showAction();
    }

    private static bool CanShowDirectlyOnCurrentThread()
        => Thread.CurrentThread.GetApartmentState() == ApartmentState.STA && Application.MessageLoop;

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
        else if (CanShowDirectlyOnCurrentThread())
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
        else if (CanShowDirectlyOnCurrentThread())
            completeAction();
    }

    internal (Rectangle IconBounds, Rectangle TextPanelBounds) GetLayoutBoundsForTest()
    {
        RecalculateLayout();
        return (!_isProgressMode && _icon != ToastIconKind.None ? GetIconBounds() : Rectangle.Empty, _textPanelBounds);
    }

    internal Bitmap RenderToBitmapForTest()
    {
        RecalculateLayout();
        var bmp = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        using var g = Graphics.FromImage(bmp);
        OnPaint(new PaintEventArgs(g, ClientRectangle));
        return bmp;
    }

    internal static ToastPopup CreateForLayoutTest(
        string title,
        string text,
        bool isProgressMode = false,
        int? progressPercent = null,
        ToastIconKind icon = ToastIconKind.None,
        ThemeColors? paletteOverride = null,
        bool emphasizeMarkedLine = false)
        => new(title, text, DefaultQuickDurationMs, isProgressMode, progressPercent, accentOverride: null, icon: icon, paletteOverride: paletteOverride, emphasizeMarkedLine: emphasizeMarkedLine);
}