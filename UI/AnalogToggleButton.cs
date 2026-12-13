using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Аналоговый тумблер ON/OFF с цветовой подсветкой (зелёный ON / красный OFF),
/// целиком рисуемый через GDI+ в единицах GraphicsUnit.Pixel для корректного Multi-DPI.
/// </summary>
internal sealed class AnalogToggleButton : Control
{
    private bool _checked;
    private bool _hovered;
    private bool _pressed;

    internal AnalogToggleButton()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.Selectable
            | ControlStyles.StandardClick,
            true);
        TabStop = true;
        Cursor = Cursors.Hand;
        Tag = "keep-color";
        Size = GetScaledTrackSize();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string OnText { get; set; } = "ON";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string OffText { get; set; } = "OFF";

    internal event EventHandler? CheckedChanged;

    private Size GetScaledTrackSize()
    {
        float scale = Math.Max(1f, DeviceDpi / 96f);
        return new Size(
            (int)Math.Ceiling(68f * scale),
            (int)Math.Ceiling(28f * scale));
    }

    public override Size GetPreferredSize(Size proposedSize) => GetScaledTrackSize();

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Size = GetScaledTrackSize();
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_pressed)
        {
            _pressed = false;
            Invalidate();
        }
    }

    protected override bool IsInputKey(Keys keyData)
        => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Parent?.BackColor ?? ThemePalette.Current.Surface);

        float scale = Math.Max(1f, DeviceDpi / 96f);
        float pad = 3f * scale;
        var outer = new RectangleF(pad, pad, Width - (pad * 2f) - 1f, Height - (pad * 2f) - 1f);
        if (outer.Width <= 10f || outer.Height <= 8f)
            return;

        Color fillTop;
        Color fillBottom;
        Color borderColor;

        if (!Enabled)
        {
            fillTop = Color.FromArgb(90, 92, 98);
            fillBottom = Color.FromArgb(72, 74, 80);
            borderColor = Color.FromArgb(115, 118, 124);
        }
        else if (_checked)
        {
            fillTop = _pressed ? Color.FromArgb(42, 94, 71) : Color.FromArgb(53, 114, 86);
            fillBottom = _pressed ? Color.FromArgb(34, 78, 59) : Color.FromArgb(43, 95, 72);
            borderColor = _hovered ? Color.FromArgb(95, 160, 130) : Color.FromArgb(74, 135, 107);
        }
        else
        {
            fillTop = _pressed ? Color.FromArgb(114, 56, 59) : Color.FromArgb(138, 69, 73);
            fillBottom = _pressed ? Color.FromArgb(95, 45, 48) : Color.FromArgb(115, 55, 59);
            borderColor = _hovered ? Color.FromArgb(178, 102, 106) : Color.FromArgb(152, 82, 86);
        }

        using (var trackPath = CreateCapsulePath(outer))
        using (var trackBrush = new LinearGradientBrush(outer, fillTop, fillBottom, LinearGradientMode.Vertical))
        using (var borderPen = new Pen(borderColor, Math.Max(1f, 1.2f * scale)))
        {
            g.FillPath(trackBrush, trackPath);
            g.DrawPath(borderPen, trackPath);
        }

        float knobMargin = 2.5f * scale;
        float knobSize = Math.Max(8f, outer.Height - (knobMargin * 2f));
        float knobX = _checked
            ? outer.Right - knobMargin - knobSize
            : outer.Left + knobMargin;
        var knobRect = new RectangleF(knobX, outer.Top + knobMargin, knobSize, knobSize);

        // Тень под бегунком для объёмного аналогового вида
        var shadowRect = new RectangleF(knobRect.X, knobRect.Y + (0.9f * scale), knobRect.Width, knobRect.Height);
        using (var shadowBrush = new SolidBrush(Color.FromArgb(55, 0, 0, 0)))
            g.FillEllipse(shadowBrush, shadowRect);

        using (var knobBrush = new LinearGradientBrush(
            knobRect,
            Enabled ? Color.White : Color.FromArgb(220, 220, 224),
            Enabled ? Color.FromArgb(236, 240, 244) : Color.FromArgb(190, 190, 196),
            LinearGradientMode.Vertical))
        using (var knobPen = new Pen(Color.FromArgb(70, 0, 0, 0), Math.Max(1f, 0.8f * scale)))
        {
            g.FillEllipse(knobBrush, knobRect);
            g.DrawEllipse(knobPen, knobRect);
        }

        string label = _checked ? OnText : OffText;
        RectangleF textRect = _checked
            ? new RectangleF(outer.Left + (4f * scale), outer.Top, Math.Max(1f, knobRect.Left - outer.Left - (3f * scale)), outer.Height)
            : new RectangleF(knobRect.Right, outer.Top, Math.Max(1f, outer.Right - knobRect.Right - (3f * scale)), outer.Height);

        using var labelFont = new Font("Segoe UI", 10.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelBrush = new SolidBrush(Enabled ? Color.White : Color.FromArgb(225, 225, 230));
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(label, labelFont, labelBrush, textRect, sf);

        if (Focused && ShowFocusCues)
        {
            var focusRect = Rectangle.Round(RectangleF.Inflate(outer, 1.5f * scale, 1.5f * scale));
            ControlPaint.DrawFocusRectangle(g, focusRect);
        }
    }

    private static GraphicsPath CreateCapsulePath(RectangleF rect)
    {
        float d = Math.Min(rect.Width, rect.Height);
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, d, d, 90f, 180f);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270f, 180f);
        path.CloseFigure();
        return path;
    }
}
