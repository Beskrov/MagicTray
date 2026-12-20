// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Compact floating strip directly above the tray icon for 1-click profile switching.
/// Fully disposes all controls on close so zero UI tree stays in memory.
/// </summary>
internal sealed class ProfilePickerPopup : Form
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    internal sealed record ProfileSlotItem(int SlotIndex, string Name, bool IsActive);

    private readonly long _ignoreDeactivateUntilTick;
    private readonly Action<int> _onSelectSlot;
    private readonly Action _onReset;
    private readonly TableLayoutPanel _root;
    private readonly Label _caption;
    private readonly FlowLayoutPanel _row;
    private readonly List<string> _buttonCaptions = [];
    private readonly string _defaultCaption;
    private readonly bool _hasActiveProfile;
    private bool _closed;

    internal string CaptionTextForTest => _caption.Text;
    internal void SimulateButtonHoverForTest(int index)
    {
        if (index >= 0 && index < _buttonCaptions.Count)
            ApplyCaption(_buttonCaptions[index], muted: false);
    }
    internal void SimulateHoverLeaveForTest() => ApplyCaption(_defaultCaption, muted: !_hasActiveProfile);

    internal ProfilePickerPopup(
        IReadOnlyList<ProfileSlotItem> items,
        Action<int> onSelectSlot,
        Action onReset,
        Point? anchorPos = null)
    {
        _onSelectSlot = onSelectSlot;
        _onReset = onReset;
        _ignoreDeactivateUntilTick = Environment.TickCount64 + 140;

        var activeItem = items.FirstOrDefault(x => x.IsActive);
        _hasActiveProfile = activeItem is not null;
        _defaultCaption = activeItem is not null
            ? activeItem.Name
            : L.T("Без профиля", "No profile", "未启用配置");

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = ThemePalette.ScalePadding(this, 6, 4, 6, 5);

        _root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0),
            Padding = new Padding(0),
            Tag = "card"
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _row = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.None,
            Margin = new Padding(0),
            Padding = new Padding(0),
            Tag = "card"
        };

        int btnSz = ThemePalette.Scale(this, 32);
        foreach (var item in items)
        {
            int slot = item.SlotIndex;
            bool isActive = item.IsActive;
            string caption = item.Name;
            _buttonCaptions.Add(caption);
            var btn = new PickerIconButton(slot, isActive)
            {
                Size = new Size(btnSz, btnSz),
                Margin = ThemePalette.ScalePadding(this, 2, 0, 2, 0),
                Cursor = Cursors.Hand
            };
            btn.MouseEnter += (_, _) => ApplyCaption(caption, muted: false);
            btn.MouseLeave += (_, _) => ApplyCaption(_defaultCaption, muted: !_hasActiveProfile);
            btn.Click += (_, _) =>
            {
                if (_closed) return;
                CloseSafely();
                if (isActive)
                    _onReset();
                else
                    _onSelectSlot(slot);
            };
            _row.Controls.Add(btn);
        }

        string resetCaption = L.T("Сбросить профиль", "Clear profile", "清除配置");
        _buttonCaptions.Add(resetCaption);
        var btnReset = new PickerIconButton(-1, isActive: false, enabledVisual: _hasActiveProfile)
        {
            Size = new Size(btnSz, btnSz),
            Margin = ThemePalette.ScalePadding(this, 4, 0, 2, 0),
            Enabled = _hasActiveProfile,
            Cursor = _hasActiveProfile ? Cursors.Hand : Cursors.Default
        };
        btnReset.MouseEnter += (_, _) =>
        {
            if (_hasActiveProfile)
                ApplyCaption(resetCaption, muted: false);
        };
        btnReset.MouseLeave += (_, _) => ApplyCaption(_defaultCaption, muted: !_hasActiveProfile);
        btnReset.Click += (_, _) =>
        {
            if (_closed) return;
            CloseSafely();
            _onReset();
        };
        _row.Controls.Add(btnReset);

        _row.PerformLayout();
        int captionW = Math.Max(ThemePalette.Scale(this, 110), _row.PreferredSize.Width);
        _caption = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = ThemePalette.SmallFont,
            Width = captionW,
            Height = ThemePalette.Scale(this, 18),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3),
            Tag = "keep-color"
        };

        _root.Controls.Add(_caption, 0, 0);
        _root.Controls.Add(_row, 0, 1);
        Controls.Add(_root);
        ThemePalette.Apply(this);
        ApplyCaption(_defaultCaption, muted: !_hasActiveProfile);

        if (anchorPos is { } pt)
            PositionAbovePoint(pt);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                CloseSafely();
            }
        };
        Deactivate += (_, _) =>
        {
            if (Environment.TickCount64 >= _ignoreDeactivateUntilTick)
                CloseSafely();
        };
        Shown += (_, _) =>
        {
            SyncCaptionBounds();
            ThemePalette.EnsureFormFitsContent(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
        DpiChanged += (_, _) =>
        {
            int newSz = ThemePalette.Scale(this, 32);
            Padding = ThemePalette.ScalePadding(this, 6, 4, 6, 5);
            foreach (Control c in _row.Controls)
                c.Size = new Size(newSz, newSz);
            SyncCaptionBounds();
            ThemePalette.Apply(this);
            ApplyCaption(_defaultCaption, muted: !_hasActiveProfile);
            ThemePalette.EnsureFormFitsContent(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
    }

    private void SyncCaptionBounds()
    {
        _row.PerformLayout();
        _caption.Width = Math.Max(ThemePalette.Scale(this, 110), _row.PreferredSize.Width);
        _caption.Height = ThemePalette.Scale(this, 18);
        _caption.Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3);
    }

    private void ApplyCaption(string text, bool muted)
    {
        if (IsDisposed || _caption.IsDisposed)
            return;
        var pal = ThemePalette.Current;
        _caption.Font = ThemePalette.SmallFont;
        _caption.BackColor = pal.Surface;
        _caption.ForeColor = muted ? pal.MutedForeground : pal.Foreground;
        _caption.Text = text;
    }

    internal static ProfilePickerPopup CreateForLayoutTest()
    {
        var items = new List<ProfileSlotItem>
        {
            new(0, L.T("От батареи (Офис)", "Battery (Office)", "电池（办公）"), false),
            new(1, L.T("Тихий", "Quiet", "安静"), true),
            new(2, L.T("Игровой", "Gaming", "游戏"), false),
            new(3, L.T("Максимум (Работа)", "Max (Work)", "最大（工作）"), false),
            new(4, L.T("Очень длинное пользовательское название профиля", "Very long custom profile name for ellipsis", "非常长的自定义配置名称用于省略号测试"), false)
        };
        return new ProfilePickerPopup(items, static _ => { }, static () => { }, new Point(400, 600));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = DwmwcpRound;
            _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch { }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ThemePalette.Current.Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void PositionAbovePoint(Point anchor)
    {
        PerformLayout();
        var pref = GetPreferredSize(Size.Empty);
        int w = Math.Max(pref.Width, ThemePalette.Scale(this, 100));
        int h = Math.Max(pref.Height, ThemePalette.Scale(this, 60));
        var wa = Screen.FromPoint(anchor).WorkingArea;
        int margin = ThemePalette.Scale(this, 6);
        int x = Math.Clamp(anchor.X - (w / 2), wa.Left + margin, Math.Max(wa.Left + margin, wa.Right - w - margin));
        int yAbove = anchor.Y - h - ThemePalette.Scale(this, 14);
        int y = yAbove >= wa.Top + margin
            ? yAbove
            : Math.Min(anchor.Y + ThemePalette.Scale(this, 16), Math.Max(wa.Top + margin, wa.Bottom - h - margin));
        Location = new Point(x, y);
    }

    internal void CloseSafely()
    {
        if (_closed) return;
        _closed = true;
        try { Close(); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var old = _row.Controls.Cast<Control>().ToArray();
            _row.Controls.Clear();
            foreach (var c in old)
                c.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class PickerIconButton : Control
    {
        private readonly int _slot;
        private readonly bool _isActive;
        private readonly bool _enabledVisual;
        private bool _hovered;

        internal PickerIconButton(int slot, bool isActive, bool enabledVisual = true)
        {
            _slot = slot;
            _isActive = isActive;
            _enabledVisual = enabledVisual;
            Tag = "keep-color";
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.UserPaint,
                true);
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
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var pal = ThemePalette.Current;
            float s = ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

            g.Clear(pal.Surface);

            Color bg = _isActive
                ? pal.Accent
                : (_hovered && _enabledVisual ? pal.ButtonHover : pal.ButtonBack);
            Color fg = _isActive
                ? Color.White
                : (_enabledVisual ? pal.Foreground : pal.MutedForeground);

            var rect = new RectangleF(1f * s, 1f * s, Width - 2f * s, Height - 2f * s);
            using (var path = CreateRoundRect(rect, 6f * s))
            using (var br = new SolidBrush(bg))
            using (var border = new Pen(_isActive ? pal.Accent : pal.Border, Math.Max(1f, 1f * s)))
            {
                g.FillPath(br, path);
                g.DrawPath(border, path);
            }

            float cx = Width / 2f;
            float cy = Height / 2f;
            float r = Math.Min(Width, Height) * 0.25f;
            using var pen = new Pen(fg, Math.Max(1.4f, 1.6f * s))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            using var brush = new SolidBrush(fg);

            switch (_slot)
            {
                case -1: // Reset X
                    g.DrawLine(pen, cx - r * 0.7f, cy - r * 0.7f, cx + r * 0.7f, cy + r * 0.7f);
                    g.DrawLine(pen, cx + r * 0.7f, cy - r * 0.7f, cx - r * 0.7f, cy + r * 0.7f);
                    break;
                case 0: // Battery (Office)
                    var bat = new RectangleF(cx - r * 0.9f, cy - r * 0.52f, r * 1.65f, r * 1.04f);
                    g.DrawRectangle(pen, bat.X, bat.Y, bat.Width, bat.Height);
                    g.FillRectangle(brush, bat.Right + 1f * s, cy - r * 0.24f, r * 0.28f, r * 0.48f);
                    g.FillRectangle(brush, bat.X + r * 0.25f, bat.Y + r * 0.25f, bat.Width * 0.45f, bat.Height - r * 0.5f);
                    break;
                case 1: // Quiet (Moon)
                    g.DrawArc(pen, cx - r * 0.75f, cy - r * 0.75f, r * 1.5f, r * 1.5f, 40f, 250f);
                    g.DrawArc(pen, cx - r * 0.25f, cy - r * 0.75f, r * 1.1f, r * 1.1f, 80f, 180f);
                    break;
                case 2: // Gaming (Diamond)
                    g.DrawPolygon(pen,
                    [
                        new PointF(cx, cy - r * 0.85f),
                        new PointF(cx + r * 0.85f, cy),
                        new PointF(cx, cy + r * 0.85f),
                        new PointF(cx - r * 0.85f, cy)
                    ]);
                    g.FillEllipse(brush, cx - r * 0.22f, cy - r * 0.22f, r * 0.44f, r * 0.44f);
                    break;
                case 3: // Max (Bolt)
                    g.DrawPolygon(pen,
                    [
                        new PointF(cx + r * 0.15f, cy - r * 0.9f),
                        new PointF(cx - r * 0.55f, cy + r * 0.08f),
                        new PointF(cx + r * 0.05f, cy + r * 0.08f),
                        new PointF(cx - r * 0.15f, cy + r * 0.9f),
                        new PointF(cx + r * 0.55f, cy - r * 0.08f),
                        new PointF(cx - r * 0.05f, cy - r * 0.08f)
                    ]);
                    break;
                default: // Custom (Sliders)
                    g.DrawLine(pen, cx - r * 0.8f, cy - r * 0.42f, cx + r * 0.8f, cy - r * 0.42f);
                    g.FillEllipse(brush, cx - r * 0.35f, cy - r * 0.65f, r * 0.46f, r * 0.46f);
                    g.DrawLine(pen, cx - r * 0.8f, cy + r * 0.42f, cx + r * 0.8f, cy + r * 0.42f);
                    g.FillEllipse(brush, cx + r * 0.05f, cy + r * 0.19f, r * 0.46f, r * 0.46f);
                    break;
            }
        }

        private static GraphicsPath CreateRoundRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
