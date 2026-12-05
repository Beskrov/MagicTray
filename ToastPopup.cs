using System.Runtime.InteropServices;

namespace MagicTray;

internal sealed class ToastPopup : Form
{
    private static ToastPopup? _current;
    private readonly System.Windows.Forms.Timer _closeTimer;
    private readonly ThemeColors _palette;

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

    internal static (Color Back, Color Title, Color Body, Color Border, Color Accent) ResolveColors(ThemeColors palette)
    {
        var back = palette.Surface;
        var title = palette.Foreground;
        var body = palette.IsDark
            ? Color.FromArgb(196, 202, 214)
            : Color.FromArgb(56, 62, 72);
        return (back, title, body, palette.Border, palette.Accent);
    }

    private ToastPopup(string title, string text, int durationMs)
    {
        _palette = ThemePalette.Current;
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
        Padding = ThemePalette.ScalePadding(this, 16, 10, 14, 10);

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

        var lblTitle = new Label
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

        var lblText = new Label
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

        panel.Controls.Add(lblTitle);
        panel.Controls.Add(lblText);
        Controls.Add(panel);

        Click += (_, _) => Close();
        panel.Click += (_, _) => Close();
        lblTitle.Click += (_, _) => Close();
        lblText.Click += (_, _) => Close();

        _closeTimer = new System.Windows.Forms.Timer { Interval = Math.Max(800, durationMs) };
        _closeTimer.Tick += (_, _) => { _closeTimer.Stop(); Close(); };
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
        using var accentBrush = new SolidBrush(_palette.Accent);
        e.Graphics.FillRectangle(accentBrush, 0, 0, Math.Max(3, ThemePalette.Scale(this, 3)), ClientSize.Height);
        using var borderPen = new Pen(_palette.Border, 1f);
        e.Graphics.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int margin = ThemePalette.Scale(this, 12);
        Location = new Point(wa.Right - Width - margin, wa.Bottom - Height - margin);
        _closeTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _closeTimer.Dispose();
        if (ReferenceEquals(_current, this)) _current = null;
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
}