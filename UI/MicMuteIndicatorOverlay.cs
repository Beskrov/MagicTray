// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Compact draggable always-on-top microphone status pill displayed during Meeting Mode.
/// Uses GraphicsUnit.Pixel + explicit DeviceDpi / 96f scaling and disposes completely when closed.
/// </summary>
internal sealed class MicMuteIndicatorOverlay : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;

    private readonly Action? _onToggleMute;
    private bool _muted;
    private bool _dragging;
    private Point _dragStartCursor;
    private Point _dragStartLocation;
    private bool _movedDuringDrag;

    internal MicMuteIndicatorOverlay(bool initialMuted, int opacityPercent, Action? onToggleMute = null)
    {
        _muted = initialMuted;
        _onToggleMute = onToggleMute;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Opacity = Math.Clamp(opacityPercent, 35, 100) / 100.0;

        Size = ComputeScaledSize();
        PositionOverlay();

        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw,
            true);

        MouseDown += OnOverlayMouseDown;
        MouseMove += OnOverlayMouseMove;
        MouseUp += OnOverlayMouseUp;
        DpiChanged += (_, _) =>
        {
            Size = ComputeScaledSize();
            ApplyRoundedRegion();
            Invalidate();
        };
        HandleCreated += (_, _) => ApplyRoundedRegion();
    }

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

    internal static Form CreateForLayoutTest()
        => new MicMuteIndicatorOverlay(initialMuted: true, opacityPercent: 85, onToggleMute: null);

    internal void UpdateState(bool muted, int opacityPercent)
    {
        if (IsDisposed || Disposing)
            return;

        _muted = muted;
        Opacity = Math.Clamp(opacityPercent, 35, 100) / 100.0;
        Size = ComputeScaledSize();
        ApplyRoundedRegion();
        Invalidate();
    }

    private float GetScale() => ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

    private Size ComputeScaledSize()
    {
        float scale = GetScale();
        string label = _muted
            ? L.T("Микр. выкл", "Mic muted", "麦克风静音")
            : L.T("Микр. вкл", "Mic live", "麦克风开启");
        using var font = new Font("Segoe UI", 11.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        var textSz = TextRenderer.MeasureText(label, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
        int w = (int)Math.Ceiling(textSz.Width + 36f * scale);
        int h = (int)Math.Ceiling(Math.Max(26f * scale, textSz.Height + 10f * scale));
        return new Size(w, h);
    }

    private void PositionOverlay()
    {
        var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int? savedX = HardwareSettings.MeetingMicOverlayX;
        int? savedY = HardwareSettings.MeetingMicOverlayY;
        if (savedX.HasValue && savedY.HasValue)
        {
            Location = new Point(
                Math.Clamp(savedX.Value, work.Left, Math.Max(work.Left, work.Right - Width)),
                Math.Clamp(savedY.Value, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        }
        else
        {
            int margin = ThemePalette.Scale(this, 18);
            Location = new Point(work.Right - Width - margin, work.Top + margin);
        }
    }

    private void ApplyRoundedRegion()
    {
        if (Width <= 2 || Height <= 2)
            return;
        using var path = new GraphicsPath();
        int r = Height;
        path.AddArc(0, 0, r, r, 90, 180);
        path.AddArc(Width - r - 1, 0, r, r, 270, 180);
        path.CloseFigure();
        Region?.Dispose();
        Region = new Region(path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = GetScale();
        var colors = ThemePalette.Current;

        Color accent = _muted ? ThemePalette.DangerColor : ThemePalette.SuccessColor;
        Color back = colors.IsDark ? Color.FromArgb(24, 28, 36) : Color.FromArgb(248, 249, 252);
        using (var fill = new SolidBrush(back))
            g.FillRectangle(fill, ClientRectangle);

        using var borderPen = new Pen(accent, Math.Max(1.2f, 1.5f * scale));
        float r = Height - 2f;
        using (var path = new GraphicsPath())
        {
            path.AddArc(1f, 1f, r, r, 90, 180);
            path.AddArc(Width - r - 1f, 1f, r, r, 270, 180);
            path.CloseFigure();
            g.DrawPath(borderPen, path);
        }

        // Vector microphone dot + stem.
        float cx = 14f * scale;
        float cy = Height * 0.5f;
        float dotR = 4.2f * scale;
        using (var dotBrush = new SolidBrush(accent))
            g.FillEllipse(dotBrush, cx - dotR, cy - dotR, dotR * 2f, dotR * 2f);

        string label = _muted
            ? L.T("Микр. выкл", "Mic muted", "麦克风静音")
            : L.T("Микр. вкл", "Mic live", "麦克风开启");
        using var font = new Font("Segoe UI", 11.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(colors.Foreground);
        var textRect = new RectangleF(24f * scale, 0f, Width - 30f * scale, Height);
        using var fmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        g.DrawString(label, font, textBrush, textRect, fmt);
    }

    private void OnOverlayMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = true;
        _movedDuringDrag = false;
        _dragStartCursor = Cursor.Position;
        _dragStartLocation = Location;
    }

    private void OnOverlayMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;
        var cur = Cursor.Position;
        int dx = cur.X - _dragStartCursor.X;
        int dy = cur.Y - _dragStartCursor.Y;
        if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
        {
            _movedDuringDrag = true;
            Location = new Point(_dragStartLocation.X + dx, _dragStartLocation.Y + dy);
        }
    }

    private void OnOverlayMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = false;
        if (_movedDuringDrag)
        {
            HardwareSettings.MeetingMicOverlayX = Left;
            HardwareSettings.MeetingMicOverlayY = Top;
        }
        else
        {
            _onToggleMute?.Invoke();
        }
    }
}
