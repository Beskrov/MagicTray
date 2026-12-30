// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Пошаговый мастер проверки ноутбука перед покупкой/продажей (B2)
/// со встроенным тестом экрана (11 режимов, вкл. 3 аппаратных теста движения до 360 Гц), клавиатуры и тачпада, динамиков/свипа/микрофона/камеры,
/// полноценным многопоточным тестом охлаждения с живым графиком и эталоном B6,
/// а также экспортом санитизированных отчётов (HTML+SVG / PNG / текст).
/// </summary>
internal sealed class LaptopCheckupWizardForm : Form
{
    private const int StepCount = 6;
    private static readonly Guid IidAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private static float ResolveEffectiveDpiScale(Control c)
        => ThemePalette.DpiScaleOverrideForTest ?? (c.DeviceDpi > 0 ? c.DeviceDpi / 96f : 1f);

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float r = Math.Max(0.5f, Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f));
        float d = r * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color BlendColor(Color baseCol, Color accentCol, double weight)
    {
        int r = Math.Clamp((int)Math.Round(baseCol.R + (accentCol.R - baseCol.R) * weight), 0, 255);
        int g = Math.Clamp((int)Math.Round(baseCol.G + (accentCol.G - baseCol.G) * weight), 0, 255);
        int b = Math.Clamp((int)Math.Round(baseCol.B + (accentCol.B - baseCol.B) * weight), 0, 255);
        return Color.FromArgb(r, g, b);
    }

    private static Color GetBadgeAccentColor(StepBadgeLevel level, bool isDark) => level switch
    {
        StepBadgeLevel.Normal => isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61),
        StepBadgeLevel.Warning => isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9),
        StepBadgeLevel.Risk => isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(185, 28, 28),
        _ => isDark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(71, 85, 105)
    };

    private sealed class CoreCardIconBox : Control
    {
        private readonly CoreCardGroup _group;

        internal CoreCardIconBox(CoreCardGroup group)
        {
            _group = group;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(Width, Height) / 24f;
            var palette = ThemePalette.Current;
            Color accent = _group switch
            {
                CoreCardGroup.SystemSecurity => palette.Accent,
                CoreCardGroup.CpuGpuRam => palette.IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199),
                CoreCardGroup.StorageSsd => palette.IsDark ? Color.FromArgb(167, 139, 250) : Color.FromArgb(109, 40, 217),
                CoreCardGroup.BatteryCooling => palette.IsDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(22, 163, 74),
                _ => palette.IsDark ? Color.FromArgb(45, 212, 191) : Color.FromArgb(13, 148, 136)
            };

            using var bg = new SolidBrush(Color.FromArgb(palette.IsDark ? 42 : 28, accent));
            using var path = new GraphicsPath();
            float r = 6f * s;
            float d = r * 2f;
            var rect = new RectangleF(1f * s, 1f * s, 22f * s, 22f * s);
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);

            using var pen = new Pen(accent, Math.Max(1.3f, 1.7f * s))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            using var brush = new SolidBrush(accent);

            switch (_group)
            {
                case CoreCardGroup.SystemSecurity:
                {
                    PointF[] shield =
                    [
                        new(12f * s, 4.8f * s),
                        new(18.2f * s, 7.2f * s),
                        new(17.5f * s, 13.0f * s),
                        new(12f * s, 18.8f * s),
                        new(6.5f * s, 13.0f * s),
                        new(5.8f * s, 7.2f * s)
                    ];
                    g.DrawPolygon(pen, shield);
                    g.DrawLines(pen, [new PointF(9.2f * s, 11.7f * s), new PointF(11.2f * s, 13.7f * s), new PointF(15.0f * s, 9.6f * s)]);
                    break;
                }
                case CoreCardGroup.CpuGpuRam:
                {
                    g.DrawRectangle(pen, 7.5f * s, 7.5f * s, 9f * s, 9f * s);
                    g.FillRectangle(brush, 10.2f * s, 10.2f * s, 3.6f * s, 3.6f * s);
                    for (int i = 0; i < 3; i++)
                    {
                        float p = (9f + i * 3f) * s;
                        g.DrawLine(pen, p, 4.6f * s, p, 7.2f * s);
                        g.DrawLine(pen, p, 16.8f * s, p, 19.4f * s);
                        g.DrawLine(pen, 4.6f * s, p, 7.2f * s, p);
                        g.DrawLine(pen, 16.8f * s, p, 19.4f * s, p);
                    }
                    break;
                }
                case CoreCardGroup.StorageSsd:
                {
                    g.DrawRectangle(pen, 5.5f * s, 7.5f * s, 13f * s, 9f * s);
                    g.DrawLine(pen, 8f * s, 12f * s, 13f * s, 12f * s);
                    g.FillEllipse(brush, 15.2f * s, 10.8f * s, 2.2f * s, 2.2f * s);
                    break;
                }
                case CoreCardGroup.BatteryCooling:
                {
                    g.DrawRectangle(pen, 4.8f * s, 8.2f * s, 12.6f * s, 7.6f * s);
                    g.FillRectangle(brush, 17.8f * s, 10.2f * s, 1.8f * s, 3.6f * s);
                    g.FillRectangle(brush, 6.8f * s, 10.2f * s, 7.2f * s, 3.6f * s);
                    break;
                }
                case CoreCardGroup.Network:
                {
                    g.DrawArc(pen, 5.2f * s, 6.8f * s, 13.6f * s, 13.6f * s, 225, 90);
                    g.DrawArc(pen, 7.8f * s, 9.6f * s, 8.4f * s, 8.4f * s, 225, 90);
                    g.FillEllipse(brush, 10.8f * s, 14.5f * s, 2.4f * s, 2.4f * s);
                    break;
                }
            }
        }
    }

    private sealed class StatusPillControl : Control
    {
        private StepBadgeLevel _level = StepBadgeLevel.NotTested;
        private string _displayText = "";

        internal StatusPillControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Margin = new Padding(0);
        }

        internal void SetState(StepBadgeLevel level, string? detailText = null)
        {
            _level = level;
            string icon = level switch
            {
                StepBadgeLevel.Normal => "✓",
                StepBadgeLevel.Warning => "⚠",
                StepBadgeLevel.Risk => "✕",
                _ => "○"
            };
            string status = LaptopCheckupService.FormatStepBadgeStatus(level);
            _displayText = string.IsNullOrWhiteSpace(detailText)
                ? $"{icon} {status}"
                : $"{icon} {status} · {detailText}";
            UpdateMeasuredSize();
            Invalidate();
        }

        private Font? _cachedFont;
        private float _cachedFontScale;

        private Font EnsureFont(float scale)
        {
            if (_cachedFont is not null && Math.Abs(_cachedFontScale - scale) < 0.01f)
                return _cachedFont;
            _cachedFont?.Dispose();
            _cachedFontScale = scale;
            _cachedFont = new Font("Segoe UI", 11.2f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            return _cachedFont;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cachedFont?.Dispose();
                _cachedFont = null;
            }
            base.Dispose(disposing);
        }

        private void UpdateMeasuredSize()
        {
            float scale = ResolveEffectiveDpiScale(this);
            var font = EnsureFont(scale);
            var sz = TextRenderer.MeasureText(_displayText, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int padX = Math.Max(8, (int)Math.Round(10 * scale));
            int padY = Math.Max(3, (int)Math.Round(4 * scale));
            Size = new Size(sz.Width + padX * 2, sz.Height + padY * 2);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            UpdateMeasuredSize();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (string.IsNullOrEmpty(_displayText))
                return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = ResolveEffectiveDpiScale(this);
            var palette = ThemePalette.Current;
            Color accent = GetBadgeAccentColor(_level, palette.IsDark);
            Color fill = Color.FromArgb(palette.IsDark ? 44 : 26, accent);
            Color border = Color.FromArgb(palette.IsDark ? 120 : 95, accent);

            var rect = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f));
            float r = Math.Min(rect.Height / 2f, 9f * scale);
            float d = r * 2f;
            using var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            using var bg = new SolidBrush(fill);
            using var pen = new Pen(border, 1f);
            g.FillPath(bg, path);
            g.DrawPath(pen, path);

            var font = EnsureFont(scale);
            TextRenderer.DrawText(
                g,
                _displayText,
                font,
                new Rectangle(0, 0, Width, Height),
                accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
        [PreserveSig] int GetMeteringChannelCount(out int pnChannelCount);
        [PreserveSig] int GetChannelsPeakValues(int u32ChannelCount, [Out, MarshalAs(UnmanagedType.LPArray)] float[] afPeakValues);
        [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WmSetRedraw = 0x000B;

    internal enum CompareTableViewMode
    {
        FullCombo = 0,
        CpuOnly = 1,
        GpuOnly = 2
    }

    internal static CompareTableViewMode ResolveCompareViewMode(BenchmarkRunMode mode) => mode switch
    {
        BenchmarkRunMode.SingleCore or BenchmarkRunMode.MultiCore => CompareTableViewMode.CpuOnly,
        BenchmarkRunMode.DiscreteGpu or BenchmarkRunMode.IntegratedGpu => CompareTableViewMode.GpuOnly,
        _ => CompareTableViewMode.FullCombo
    };

    internal static CompareTableViewMode ResolveCompareViewMode(
        ThermalTestModeTab tab,
        ThermalLoadProfile selectedProfile,
        bool userExplicitSingleProfile)
    {
        if (tab == ThermalTestModeTab.Performance)
            return CompareTableViewMode.FullCombo;
        if (!userExplicitSingleProfile || selectedProfile == ThermalLoadProfile.CpuAndGpu)
            return CompareTableViewMode.FullCombo;
        return selectedProfile == ThermalLoadProfile.GpuD3d11
            ? CompareTableViewMode.GpuOnly
            : CompareTableViewMode.CpuOnly;
    }

    private sealed class BufferedTableLayoutPanel : TableLayoutPanel
    {
        internal BufferedTableLayoutPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
        }
    }

    private sealed class BufferedDataGridView : DataGridView
    {
        internal BufferedDataGridView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
        }
    }

    private sealed class BufferedPanel : Panel
    {
        internal BufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
        }
    }

    private sealed class NonJumpingScrollPanel : Panel
    {
        internal NonJumpingScrollPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
        }

        // Prevent WinForms ScrollableControl from jumping scroll position when child controls gain focus or relayout.
        // Return AutoScrollPosition (raw displayRect origin), NOT DisplayRectangle.Location (which includes Padding and shifts by Padding.Top per click!).
        protected override Point ScrollToControl(Control activeControl) => AutoScrollPosition;
    }

    private class BufferedFlowLayoutPanel : FlowLayoutPanel
    {
        internal BufferedFlowLayoutPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
        }
    }

    private sealed class RoundedCardFlowPanel : BufferedFlowLayoutPanel
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Func<Color>? TopAccentResolver { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Featured { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal float CornerRadiusDip { get; set; } = 10f;

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = ThemePalette.Current;
            Color outerBg = Parent?.BackColor ?? p.Surface;
            g.Clear(outerBg);

            if (Width < 4 || Height < 4)
                return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = ResolveEffectiveDpiScale(this);
            float rad = CornerRadiusDip * scale;
            var rect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));

            Color? accent = TopAccentResolver?.Invoke();
            Color fillCol = accent.HasValue
                ? BlendColor(p.Background, accent.Value, Featured ? (p.IsDark ? 0.14 : 0.08) : (p.IsDark ? 0.07 : 0.045))
                : p.Background;
            Color borderCol = accent.HasValue
                ? BlendColor(p.Border, accent.Value, Featured ? (p.IsDark ? 0.55 : 0.45) : (p.IsDark ? 0.28 : 0.22))
                : p.Border;

            using var gp = CreateRoundedRectPath(rect, rad);
            using var bgBr = new SolidBrush(fillCol);
            g.FillPath(bgBr, gp);

            if (accent.HasValue)
            {
                var prevClip = g.Clip;
                g.SetClip(gp, CombineMode.Intersect);
                float stripeH = Math.Max(2.5f, 3.2f * scale);
                using var barBr = new SolidBrush(accent.Value);
                g.FillRectangle(barBr, rect.X, rect.Y, rect.Width, stripeH);
                g.Clip = prevClip;
            }

            using var borderPen = new Pen(borderCol, 1f);
            g.DrawPath(borderPen, gp);
        }
    }

    private static float GetControlDpiScale(Control c)
    {
        float overrideScale = ThemePalette.DpiScaleOverrideForTest ?? 0f;
        if (overrideScale > 0.1f) return overrideScale;
        return c.DeviceDpi > 0 ? c.DeviceDpi / 96f : 1f;
    }

    private sealed class KeyboardCheckCanvas : Control
    {
        private static readonly (Keys Key, string Label, float Weight)[][] Rows =
        [
            [
                (Keys.Escape, "Esc", 1.1f), (Keys.F1, "F1", 1), (Keys.F2, "F2", 1), (Keys.F3, "F3", 1),
                (Keys.F4, "F4", 1), (Keys.F5, "F5", 1), (Keys.F6, "F6", 1), (Keys.F7, "F7", 1),
                (Keys.F8, "F8", 1), (Keys.F9, "F9", 1), (Keys.F10, "F10", 1), (Keys.F11, "F11", 1),
                (Keys.F12, "F12", 1), (Keys.PrintScreen, "Prt", 1), (Keys.Insert, "Ins", 1), (Keys.Delete, "Del", 1)
            ],
            [
                (Keys.Oemtilde, "`", 1), (Keys.D1, "1", 1), (Keys.D2, "2", 1), (Keys.D3, "3", 1), (Keys.D4, "4", 1),
                (Keys.D5, "5", 1), (Keys.D6, "6", 1), (Keys.D7, "7", 1), (Keys.D8, "8", 1), (Keys.D9, "9", 1),
                (Keys.D0, "0", 1), (Keys.OemMinus, "-", 1), (Keys.Oemplus, "=", 1), (Keys.Back, "Bksp", 1.9f), (Keys.Home, "Hm", 1.1f)
            ],
            [
                (Keys.Tab, "Tab", 1.4f), (Keys.Q, "Q", 1), (Keys.W, "W", 1), (Keys.E, "E", 1), (Keys.R, "R", 1),
                (Keys.T, "T", 1), (Keys.Y, "Y", 1), (Keys.U, "U", 1), (Keys.I, "I", 1), (Keys.O, "O", 1),
                (Keys.P, "P", 1), (Keys.OemOpenBrackets, "[", 1), (Keys.Oem6, "]", 1), (Keys.Oem5, "\\", 1.5f), (Keys.End, "End", 1.1f)
            ],
            [
                (Keys.Capital, "Caps", 1.7f), (Keys.A, "A", 1), (Keys.S, "S", 1), (Keys.D, "D", 1), (Keys.F, "F", 1),
                (Keys.G, "G", 1), (Keys.H, "H", 1), (Keys.J, "J", 1), (Keys.K, "K", 1), (Keys.L, "L", 1),
                (Keys.Oem1, ";", 1), (Keys.Oem7, "'", 1), (Keys.Enter, "Enter", 2.2f), (Keys.PageUp, "PgU", 1.1f)
            ],
            [
                (Keys.LShiftKey, "LSh", 1.9f), (Keys.Z, "Z", 1), (Keys.X, "X", 1), (Keys.C, "C", 1), (Keys.V, "V", 1),
                (Keys.B, "B", 1), (Keys.N, "N", 1), (Keys.M, "M", 1), (Keys.Oemcomma, ",", 1), (Keys.OemPeriod, ".", 1),
                (Keys.OemQuestion, "/", 1), (Keys.RShiftKey, "RSh", 1.6f), (Keys.Up, "↑", 1), (Keys.PageDown, "PgD", 1.1f)
            ],
            [
                (Keys.LControlKey, "LC", 1.2f), (Keys.LWin, "Win", 1.1f), (Keys.LMenu, "LA", 1.1f),
                (Keys.Space, "Space", 4.9f), (Keys.RMenu, "RA", 1.1f), (Keys.RControlKey, "RC", 1.2f),
                (Keys.Left, "←", 1), (Keys.Down, "↓", 1), (Keys.Right, "→", 1)
            ]
        ];

        private readonly HashSet<Keys> _testedKeys;
        private readonly HashSet<Keys> _heldKeys;
        private Font? _keyFont;
        private float _lastScale;
        private bool _showNumpad = true;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool ShowNumpad
        {
            get => _showNumpad;
            set
            {
                if (_showNumpad == value) return;
                _showNumpad = value;
                Invalidate();
            }
        }

        internal KeyboardCheckCanvas(HashSet<Keys> testedKeys, HashSet<Keys> heldKeys)
        {
            _testedKeys = testedKeys;
            _heldKeys = heldKeys;
            DoubleBuffered = true;
            TabStop = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = GetControlDpiScale(this);
            if (_keyFont is null || Math.Abs(_lastScale - scale) > 0.01f)
            {
                _keyFont?.Dispose();
                _keyFont = new Font("Segoe UI", 9.0f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                _lastScale = scale;
            }

            var p = ThemePalette.Current;
            g.Clear(p.Surface);

            float pad = 5f * scale;
            float gap = 3f * scale;
            float availH = Math.Max(40f, Height - pad * 2f);
            float rowH = (availH - gap * (Rows.Length - 1)) / Rows.Length;

            float totalW = Math.Max(120f, Width - pad * 2f);
            float numpadGap = _showNumpad ? 10f * scale : 0f;
            float numpadW = _showNumpad ? Math.Clamp(totalW * 0.21f, 96f * scale, 152f * scale) : 0f;
            float mainTotalW = Math.Max(80f, totalW - numpadGap - numpadW);

            using var heldBrush = new SolidBrush(Color.FromArgb(6, 182, 212));
            using var testedBrush = new SolidBrush(Color.FromArgb(22, 163, 74));
            using var idleBrush = new SolidBrush(p.ButtonBack);
            using var borderPen = new Pen(p.Border, Math.Max(1f, scale));
            using var activeText = new SolidBrush(Color.White);
            using var idleText = new SolidBrush(p.Foreground);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            void DrawKey(RectangleF rect, Keys key, string label)
            {
                bool held = _heldKeys.Contains(key);
                bool hit = _testedKeys.Contains(key);
                g.FillRectangle(held ? heldBrush : hit ? testedBrush : idleBrush, rect);
                g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width, rect.Height);
                g.DrawString(label, _keyFont!, (held || hit) ? activeText : idleText, rect, sf);
            }

            for (int r = 0; r < Rows.Length; r++)
            {
                var row = Rows[r];
                float totalWeight = row.Sum(k => k.Weight);
                float availW = Math.Max(60f, mainTotalW - gap * (row.Length - 1));
                float x = pad;
                float y = pad + r * (rowH + gap);

                foreach (var (key, label, weight) in row)
                {
                    float kw = availW * (weight / totalWeight);
                    DrawKey(new RectangleF(x, y, kw, rowH), key, label);
                    x += kw + gap;
                }
            }

            if (_showNumpad && numpadW >= 60f)
            {
                float nx0 = pad + mainTotalW + numpadGap;
                float cw = (numpadW - gap * 3f) / 4f;
                float RowY(int rowIdx) => pad + rowIdx * (rowH + gap);
                float ColX(int colIdx) => nx0 + colIdx * (cw + gap);

                // Row 0 header label above Numpad
                using var mutedBrush = new SolidBrush(p.MutedForeground);
                g.DrawString("NumPad", _keyFont!, mutedBrush, new RectangleF(nx0, RowY(0), numpadW, rowH), sf);

                // Row 1: NumLock, /, *, -
                DrawKey(new RectangleF(ColX(0), RowY(1), cw, rowH), Keys.NumLock, "NL");
                DrawKey(new RectangleF(ColX(1), RowY(1), cw, rowH), Keys.Divide, "/");
                DrawKey(new RectangleF(ColX(2), RowY(1), cw, rowH), Keys.Multiply, "*");
                DrawKey(new RectangleF(ColX(3), RowY(1), cw, rowH), Keys.Subtract, "-");

                // Row 2: 7, 8, 9, + (2 rows tall)
                DrawKey(new RectangleF(ColX(0), RowY(2), cw, rowH), Keys.NumPad7, "7");
                DrawKey(new RectangleF(ColX(1), RowY(2), cw, rowH), Keys.NumPad8, "8");
                DrawKey(new RectangleF(ColX(2), RowY(2), cw, rowH), Keys.NumPad9, "9");
                DrawKey(new RectangleF(ColX(3), RowY(2), cw, rowH * 2f + gap), Keys.Add, "+");

                // Row 3: 4, 5, 6
                DrawKey(new RectangleF(ColX(0), RowY(3), cw, rowH), Keys.NumPad4, "4");
                DrawKey(new RectangleF(ColX(1), RowY(3), cw, rowH), Keys.NumPad5, "5");
                DrawKey(new RectangleF(ColX(2), RowY(3), cw, rowH), Keys.NumPad6, "6");

                // Row 4: 1, 2, 3, NumEnter (2 rows tall; mapped via Keys.Separator for extended Enter)
                DrawKey(new RectangleF(ColX(0), RowY(4), cw, rowH), Keys.NumPad1, "1");
                DrawKey(new RectangleF(ColX(1), RowY(4), cw, rowH), Keys.NumPad2, "2");
                DrawKey(new RectangleF(ColX(2), RowY(4), cw, rowH), Keys.NumPad3, "3");
                DrawKey(new RectangleF(ColX(3), RowY(4), cw, rowH * 2f + gap), Keys.Separator, "Ent");

                // Row 5: 0 (2 cols wide), .
                DrawKey(new RectangleF(ColX(0), RowY(5), cw * 2f + gap, rowH), Keys.NumPad0, "0");
                DrawKey(new RectangleF(ColX(2), RowY(5), cw, rowH), Keys.Decimal, ".");
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _keyFont?.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class TouchpadTestPanel : Control
    {
        private const int DoubleClickChatterThresholdMs = 80;
        private readonly LaptopCheckupState _state;
        private readonly Action _onChanged;
        private readonly Dictionary<MouseButtons, long> _lastDownTickMs = [];
        private Font? _font;
        private Font? _infoFont;
        private float _lastScale;

        internal TouchpadTestPanel(LaptopCheckupState state, Action onChanged)
        {
            _state = state;
            _onChanged = onChanged;
            DoubleBuffered = true;
            TabStop = false;
            Cursor = Cursors.Cross;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void ResetClickCounters()
        {
            _lastDownTickMs.Clear();
            _state.MouseLeftClicks = 0;
            _state.MouseRightClicks = 0;
            _state.MouseMiddleClicks = 0;
            _state.MouseMinIntervalMs = null;
            _state.MouseDoubleClickWarning = null;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_state.TouchpadMoveOk)
            {
                _state.TouchpadMoveOk = true;
                _onChanged();
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            long nowMs = Environment.TickCount64;
            string? btnLabel = null;
            if (e.Button == MouseButtons.Left) { _state.TouchpadLeftOk = true; _state.MouseLeftClicks++; btnLabel = L.T("ЛКМ", "LMB", "左键"); }
            else if (e.Button == MouseButtons.Right) { _state.TouchpadRightOk = true; _state.MouseRightClicks++; btnLabel = L.T("ПКМ", "RMB", "右键"); }
            else if (e.Button == MouseButtons.Middle) { _state.TouchpadMiddleOk = true; _state.MouseMiddleClicks++; btnLabel = L.T("СКМ", "MMB", "中键"); }

            if (btnLabel is not null)
            {
                if (_lastDownTickMs.TryGetValue(e.Button, out long prevMs))
                {
                    int deltaMs = (int)Math.Clamp(nowMs - prevMs, 0, int.MaxValue);
                    if (deltaMs > 0 && (!_state.MouseMinIntervalMs.HasValue || deltaMs < _state.MouseMinIntervalMs.Value))
                        _state.MouseMinIntervalMs = deltaMs;
                    if (deltaMs is > 0 and < DoubleClickChatterThresholdMs)
                    {
                        _state.MouseDoubleClickWarning = L.T(
                            $"возможный даблклик {btnLabel} ({deltaMs} мс < {DoubleClickChatterThresholdMs} мс)",
                            $"possible double-click chatter on {btnLabel} ({deltaMs} ms < {DoubleClickChatterThresholdMs} ms)",
                            $"检测到 {btnLabel} 异常双击（{deltaMs} ms < {DoubleClickChatterThresholdMs} ms）");
                    }
                }
                _lastDownTickMs[e.Button] = nowMs;
                _onChanged();
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta != 0 && !_state.TouchpadScrollOk)
            {
                _state.TouchpadScrollOk = true;
                _onChanged();
                Invalidate();
            }
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = GetControlDpiScale(this);
            if (_font is null || _infoFont is null || Math.Abs(_lastScale - scale) > 0.01f)
            {
                _font?.Dispose();
                _infoFont?.Dispose();
                _font = new Font("Segoe UI", 10.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                _infoFont = new Font("Segoe UI", 9.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                _lastScale = scale;
            }

            var p = ThemePalette.Current;
            g.Clear(p.Surface);
            using var borderPen = new Pen(p.Border, Math.Max(1f, scale));
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

            bool hasDblWarn = !string.IsNullOrWhiteSpace(_state.MouseDoubleClickWarning);
            var items = new (string Label, bool Ok)[]
            {
                (L.T("Движение", "Move", "移动"), _state.TouchpadMoveOk),
                (_state.MouseLeftClicks > 0 ? $"{L.T("ЛКМ", "Left", "左键")} ({_state.MouseLeftClicks})" : L.T("ЛКМ", "Left", "左键"), _state.TouchpadLeftOk),
                (_state.MouseRightClicks > 0 ? $"{L.T("ПКМ", "Right", "右键")} ({_state.MouseRightClicks})" : L.T("ПКМ", "Right", "右键"), _state.TouchpadRightOk),
                (_state.MouseMiddleClicks > 0 ? $"{L.T("СКМ", "Mid", "中键")} ({_state.MouseMiddleClicks})" : L.T("СКМ", "Mid", "中键"), _state.TouchpadMiddleOk),
                (L.T("Колесо", "Scroll", "滚轮"), _state.TouchpadScrollOk)
            };

            float pad = 7f * scale;
            float gap = 6f * scale;
            float infoH = 18f * scale;
            float pillH = Math.Max(20f * scale, Height - pad * 2f - infoH - 3f * scale);
            float pillW = (Width - pad * 2f - gap * (items.Length - 1)) / items.Length;

            using var okBrush = new SolidBrush(Color.FromArgb(22, 163, 74));
            using var idleBrush = new SolidBrush(p.ButtonBack);
            using var okText = new SolidBrush(Color.White);
            using var idleText = new SolidBrush(p.Foreground);
            using var infoBrush = new SolidBrush(hasDblWarn ? ThemePalette.WarningColor : p.MutedForeground);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            for (int i = 0; i < items.Length; i++)
            {
                var r = new RectangleF(pad + i * (pillW + gap), pad, pillW, pillH);
                g.FillRectangle(items[i].Ok ? okBrush : idleBrush, r);
                g.DrawRectangle(borderPen, r.X, r.Y, r.Width, r.Height);
                g.DrawString(items[i].Label, _font, items[i].Ok ? okText : idleText, r, sf);
            }

            string minStr = _state.MouseMinIntervalMs.HasValue
                ? L.T($"мин. интервал: {_state.MouseMinIntervalMs.Value} мс", $"min interval: {_state.MouseMinIntervalMs.Value} ms", $"最短间隔：{_state.MouseMinIntervalMs.Value} ms")
                : L.T("кликайте ЛКМ/ПКМ/СКМ для проверки на даблклик (< 80 мс)", "click LMB/RMB/MMB to test double-click chatter (< 80 ms)", "连续点击左右中键以检测异常双击（< 80 ms）");
            string statusLine = hasDblWarn
                ? $"⚠ {_state.MouseDoubleClickWarning}"
                : L.T($"Детектор даблклика: норма ({minStr})", $"Double-click check: OK ({minStr})", $"双击检测：正常（{minStr}）");
            var infoRect = new RectangleF(pad, pad + pillH + 3f * scale, Width - pad * 2f, infoH);
            using var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(statusLine, _infoFont, infoBrush, infoRect, sfLeft);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font?.Dispose();
                _infoFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal enum ThermalChartMode
    {
        Temperatures = 0,
        PowerAndClocks = 1,
        Performance = 2,
        Cooling = 3
    }

    internal static Action<IWin32Window?>? OpenCpuSettingsHandler;
    internal static bool? IsAdminOverrideForTest;
    internal int CurrentStepIndex => _stepIndex;

    private static bool IsEffectiveAdmin() => IsAdminOverrideForTest ?? ExtendedTools.IsAdmin();

    internal sealed class BenchmarkModeTileButton : Control
    {
        private readonly BenchmarkRunMode _mode;
        private readonly string _title;
        private string _subtitle;
        private string _badgeText;
        private bool _isHero;
        private bool _selected;
        private bool _hovered;
        private Font? _titleFont;
        private Font? _subFont;
        private Font? _badgeFont;
        private float _cachedScale;

        internal BenchmarkRunMode Mode => _mode;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Selected
        {
            get => _selected;
            set { if (_selected != value) { _selected = value; Invalidate(); } }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal string Subtitle
        {
            get => _subtitle;
            set { if (_subtitle != value) { _subtitle = value; Invalidate(); } }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal string BadgeText
        {
            get => _badgeText;
            set { if (_badgeText != value) { _badgeText = value; Invalidate(); } }
        }

        internal void TriggerClickForTest() => OnClick(EventArgs.Empty);

        internal BenchmarkModeTileButton(BenchmarkRunMode mode, string title, string subtitle, bool selected, bool isHero = false, string badgeText = "")
        {
            _mode = mode;
            _title = title;
            _subtitle = subtitle;
            _badgeText = badgeText;
            _isHero = isHero;
            _selected = selected;
            Name = $"btnModeTile_{mode}";
            Tag = "keep-color";
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        private void EnsureFonts(float scale)
        {
            if (_titleFont is not null && _subFont is not null && _badgeFont is not null && Math.Abs(_cachedScale - scale) < 0.01f)
                return;
            _titleFont?.Dispose();
            _subFont?.Dispose();
            _badgeFont?.Dispose();
            _cachedScale = scale;
            _titleFont = new Font("Segoe UI", (_isHero ? 12.0f : 11.2f) * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _subFont = new Font("Segoe UI", 9.6f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _badgeFont = new Font("Segoe UI", 10.0f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = ResolveEffectiveDpiScale(this);
            EnsureFonts(scale);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var p = ThemePalette.Current;

            Color bg = !Enabled
                ? p.Background
                : _selected
                    ? Color.FromArgb(p.IsDark ? 56 : 30, p.Accent)
                    : _hovered ? p.ButtonHover : (_isHero ? Color.FromArgb(p.IsDark ? 24 : 12, p.Accent) : p.Surface);
            Color bd = !Enabled ? p.Border : (_selected ? p.Accent : (_isHero ? Color.FromArgb(120, p.Accent) : p.Border));
            Color fg = Enabled ? p.Foreground : p.MutedForeground;
            Color subFg = !Enabled
                ? p.MutedForeground
                : (_selected ? (p.IsDark ? Color.FromArgb(186, 230, 253) : Color.FromArgb(3, 105, 161)) : p.MutedForeground);
            Color glyphCol = !Enabled ? p.MutedForeground : (_selected ? p.Accent : p.Foreground);
            Color glyphAccent = !Enabled ? p.MutedForeground : p.Accent;

            g.Clear(Parent?.BackColor ?? p.Background);
            float rad = 9f * scale;
            var box = new RectangleF(1f, 1f, Math.Max(4f, Width - 3f), Math.Max(4f, Height - 3f));
            using var gp = CreateRoundedRectPath(box, rad);
            using var bgBr = new SolidBrush(bg);
            using var bdPen = new Pen(bd, Enabled && _selected ? Math.Max(1.6f, 1.8f * scale) : Math.Max(1f, scale));
            g.FillPath(bgBr, gp);
            g.DrawPath(bdPen, gp);

            // Vector mode glyph on left
            float iconSz = (_isHero ? 24f : 22f) * scale;
            var iconRect = new RectangleF(10f * scale, (Height - iconSz) * 0.5f, iconSz, iconSz);
            DrawModeGlyph(g, iconRect, _mode, glyphCol, glyphAccent, scale);

            float rightReserve = 8f * scale;
            if (_isHero && !string.IsNullOrWhiteSpace(_badgeText))
            {
                var badgeMeasure = g.MeasureString(_badgeText, _badgeFont!);
                float padX = 8f * scale;
                float badgeW = Math.Min(Width * 0.32f, badgeMeasure.Width + padX * 2f);
                float badgeH = 22f * scale;
                float bx = Width - badgeW - 10f * scale;
                float by = (Height - badgeH) * 0.5f;
                var badgeRect = new RectangleF(bx, by, badgeW, badgeH);
                using var badgePath = CreateRoundedRectPath(badgeRect, 6f * scale);
                using var badgeBg = new SolidBrush(Color.FromArgb(p.IsDark ? 55 : 28, p.Accent));
                using var badgePen = new Pen(Color.FromArgb(p.IsDark ? 140 : 110, p.Accent), Math.Max(1f, scale));
                using var badgeFg = new SolidBrush(p.IsDark ? Color.FromArgb(186, 230, 253) : Color.FromArgb(3, 105, 161));
                using var bsf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
                g.FillPath(badgeBg, badgePath);
                g.DrawPath(badgePen, badgePath);
                g.DrawString(_badgeText, _badgeFont!, badgeFg, badgeRect, bsf);
                rightReserve = badgeW + 18f * scale;
            }

            float tx = iconRect.Right + 8f * scale;
            float tw = Math.Max(20f, Width - tx - rightReserve);
            using var fgBr = new SolidBrush(fg);
            using var subBr = new SolidBrush(subFg);
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            float topY = _isHero ? 7f * scale : 6f * scale;
            float subY = _isHero ? 25f * scale : 23f * scale;
            g.DrawString(_title, _titleFont!, fgBr, new RectangleF(tx, topY, tw, 18f * scale), sf);
            g.DrawString(_subtitle, _subFont!, subBr, new RectangleF(tx, subY, tw, 15f * scale), sf);
        }

        private static void DrawModeGlyph(Graphics g, RectangleF r, BenchmarkRunMode mode, Color fg, Color accent, float scale)
        {
            using var pen = new Pen(fg, Math.Max(1.2f, 1.5f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var accBr = new SolidBrush(accent);
            using var accPen = new Pen(accent, Math.Max(1.2f, 1.5f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;

            switch (mode)
            {
                case BenchmarkRunMode.SingleCore:
                    g.DrawRectangle(pen, x + w * 0.18f, y + h * 0.18f, w * 0.64f, h * 0.64f);
                    g.FillRectangle(accBr, x + w * 0.36f, y + h * 0.36f, w * 0.28f, h * 0.28f);
                    break;
                case BenchmarkRunMode.MultiCore:
                    g.DrawRectangle(pen, x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f);
                    g.FillRectangle(accBr, x + w * 0.26f, y + h * 0.26f, w * 0.20f, h * 0.20f);
                    g.FillRectangle(accBr, x + w * 0.54f, y + h * 0.26f, w * 0.20f, h * 0.20f);
                    g.FillRectangle(accBr, x + w * 0.26f, y + h * 0.54f, w * 0.20f, h * 0.20f);
                    g.FillRectangle(accBr, x + w * 0.54f, y + h * 0.54f, w * 0.20f, h * 0.20f);
                    break;
                case BenchmarkRunMode.DiscreteGpu:
                    g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.24f, w * 0.84f, h * 0.52f);
                    g.DrawEllipse(accPen, x + w * 0.20f, y + h * 0.33f, w * 0.28f, h * 0.34f);
                    g.DrawEllipse(accPen, x + w * 0.54f, y + h * 0.33f, w * 0.28f, h * 0.34f);
                    break;
                case BenchmarkRunMode.IntegratedGpu:
                    g.DrawRectangle(pen, x + w * 0.15f, y + h * 0.22f, w * 0.70f, h * 0.56f);
                    g.DrawLine(accPen, x + w * 0.28f, y + h * 0.58f, x + w * 0.44f, y + h * 0.42f);
                    g.DrawLine(accPen, x + w * 0.44f, y + h * 0.42f, x + w * 0.58f, y + h * 0.54f);
                    g.DrawLine(accPen, x + w * 0.58f, y + h * 0.54f, x + w * 0.74f, y + h * 0.36f);
                    break;
                default: // ComboSequential (Full Combo speedometer)
                    g.DrawArc(pen, x + w * 0.12f, y + h * 0.20f, w * 0.76f, h * 0.72f, 180, 180);
                    g.DrawLine(accPen, x + w * 0.50f, y + h * 0.62f, x + w * 0.74f, y + h * 0.34f);
                    g.FillEllipse(accBr, x + w * 0.42f, y + h * 0.54f, w * 0.16f, h * 0.16f);
                    break;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont?.Dispose();
                _subFont?.Dispose();
                _badgeFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class BenchmarkStatusBanner : Control
    {
        private string _headline = "";
        private string _subtext = "";
        private int _progressPercent;
        private bool _showProgress;
        private Color _accent = Color.FromArgb(56, 189, 248);
        private Font? _headlineFont;
        private Font? _subFont;
        private float _lastScale;

        internal string HeadlineText => _headline;
        internal string SubtextText => _subtext;
        internal int ProgressPercent => _progressPercent;

        internal BenchmarkStatusBanner()
        {
            Name = "pnlBenchmarkStatusBanner";
            DoubleBuffered = true;
            TabStop = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        private void EnsureFonts()
        {
            float scale = ResolveEffectiveDpiScale(this);
            if (_headlineFont is not null && _subFont is not null && Math.Abs(_lastScale - scale) < 0.01f)
                return;
            _headlineFont?.Dispose();
            _subFont?.Dispose();
            _lastScale = scale;
            _headlineFont = new Font("Segoe UI", 14.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _subFont = new Font("Segoe UI", 11.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            EnsureFonts();
            SyncWidth(Width);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _headlineFont?.Dispose();
                _subFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        internal void UpdateState(string headline, string subtext, int progressPercent, Color accentColor, bool showProgress)
        {
            string nextHead = headline ?? "";
            string nextSub = subtext ?? "";
            int nextPct = Math.Clamp(progressPercent, 0, 100);
            bool changed = _headline != nextHead
                || _subtext != nextSub
                || _progressPercent != nextPct
                || _showProgress != showProgress
                || _accent != accentColor;
            if (!changed)
                return;

            _headline = nextHead;
            _subtext = nextSub;
            _progressPercent = nextPct;
            _showProgress = showProgress;
            _accent = accentColor;
            Text = nextHead;
            SyncWidth(Width);
            Invalidate();
        }

        internal void SyncWidth(int width)
        {
            EnsureFonts();
            float scale = Math.Max(0.75f, _lastScale);
            int targetW = Math.Max((int)Math.Ceiling(160f * scale), width);
            int padLeft = (int)Math.Ceiling(14f * scale);
            int padRight = (int)Math.Ceiling(12f * scale);
            int padTop = (int)Math.Ceiling(9f * scale);
            int padBottom = (int)Math.Ceiling(9f * scale);
            int textW = Math.Max(40, targetW - padLeft - padRight);

            int headH = TextRenderer.MeasureText(
                string.IsNullOrEmpty(_headline) ? " " : _headline,
                _headlineFont!,
                new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;

            int subH = 0;
            if (!string.IsNullOrWhiteSpace(_subtext))
            {
                subH = (int)Math.Ceiling(3f * scale) + TextRenderer.MeasureText(
                    _subtext,
                    _subFont!,
                    new Size(textW, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
            }

            int barH = _showProgress ? (int)Math.Ceiling(13f * scale) : 0;
            int totalH = Math.Max((int)Math.Ceiling(42f * scale), padTop + headH + subH + barH + padBottom);
            if (Width != targetW || Height != totalH)
                Size = new Size(targetW, totalH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            EnsureFonts();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float scale = Math.Max(0.75f, _lastScale);
            var palette = ThemePalette.Current;
            g.Clear(Parent?.BackColor ?? palette.Background);
            Color bg = Color.FromArgb(
                255,
                Math.Clamp((int)(palette.Surface.R * 0.86f + _accent.R * 0.14f), 0, 255),
                Math.Clamp((int)(palette.Surface.G * 0.86f + _accent.G * 0.14f), 0, 255),
                Math.Clamp((int)(palette.Surface.B * 0.86f + _accent.B * 0.14f), 0, 255));
            var bannerRect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));
            using var gp = CreateRoundedRectPath(bannerRect, 8f * scale);
            using var bgBrush = new SolidBrush(bg);
            g.FillPath(bgBrush, gp);

            var prevClip = g.Clip;
            g.SetClip(gp, CombineMode.Intersect);
            float stripeW = Math.Max(3f, 4f * scale);
            using var accentBrush = new SolidBrush(_accent);
            g.FillRectangle(accentBrush, bannerRect.X, bannerRect.Y, stripeW, bannerRect.Height);
            g.Clip = prevClip;

            using var borderPen = new Pen(Color.FromArgb(palette.IsDark ? 120 : 95, _accent), Math.Max(1f, scale));
            g.DrawPath(borderPen, gp);

            int padLeft = (int)Math.Ceiling(14f * scale);
            int padRight = (int)Math.Ceiling(12f * scale);
            int padTop = (int)Math.Ceiling(9f * scale);
            int textW = Math.Max(40, Width - padLeft - padRight);

            var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
            int headH = TextRenderer.MeasureText(
                string.IsNullOrEmpty(_headline) ? " " : _headline,
                _headlineFont!,
                new Size(textW, int.MaxValue),
                flags).Height;
            var headRect = new Rectangle(padLeft, padTop, textW, headH);
            TextRenderer.DrawText(g, _headline, _headlineFont!, headRect, palette.Foreground, flags);

            int curY = padTop + headH;
            if (!string.IsNullOrWhiteSpace(_subtext))
            {
                curY += (int)Math.Ceiling(3f * scale);
                int subH = TextRenderer.MeasureText(_subtext, _subFont!, new Size(textW, int.MaxValue), flags).Height;
                var subRect = new Rectangle(padLeft, curY, textW, subH);
                TextRenderer.DrawText(g, _subtext, _subFont!, subRect, palette.MutedForeground, flags);
                curY += subH;
            }

            if (_showProgress)
            {
                int barH = Math.Max(5, (int)Math.Round(6f * scale));
                int barY = Math.Max(curY + (int)Math.Ceiling(5f * scale), Height - barH - (int)Math.Ceiling(8f * scale));
                var trackRect = new Rectangle(padLeft, barY, textW, barH);
                using var trackBrush = new SolidBrush(Color.FromArgb(palette.IsDark ? 55 : 40, palette.Foreground));
                g.FillRectangle(trackBrush, trackRect);
                int fillW = (int)Math.Round(trackRect.Width * (Math.Clamp(_progressPercent, 0, 100) / 100.0));
                if (fillW > 0)
                    g.FillRectangle(accentBrush, new Rectangle(trackRect.X, trackRect.Y, fillW, trackRect.Height));
            }
        }
    }

    internal static string FormatBenchmarkBannerStatus(
        bool isRunning,
        int stageIndex,
        int stageCount,
        string stageLabel,
        ThermalTestPhase? phase,
        int remainingSeconds,
        bool warmupCompleted,
        ThermalLoadTestResult? lastResult,
        CoolingSummaryInfo? coolingSummary = null)
    {
        if (isRunning)
        {
            int clampedRem = Math.Max(0, remainingSeconds);
            string remText = $"{clampedRem / 60:00}:{clampedRem % 60:00}";
            string stageText = string.IsNullOrWhiteSpace(stageLabel) ? "Test" : stageLabel;
            string prefix = stageCount > 1
                ? L.T(
                    $"Этап {stageIndex + 1}/{stageCount}: {stageText} · ",
                    $"Stage {stageIndex + 1}/{stageCount}: {stageText} · ",
                    $"阶段 {stageIndex + 1}/{stageCount}：{stageText} · ")
                : (!string.IsNullOrWhiteSpace(stageLabel) ? $"{stageText} · " : "");

            if (phase is null)
            {
                return L.T(
                    $"{prefix}Фаза: Пауза остывания — осталось {remText}",
                    $"{prefix}Phase: Cool-down pause — {remText} left",
                    $"{prefix}阶段：冷却暂停 — 剩余 {remText}");
            }

            string phaseName = phase.Value switch
            {
                ThermalTestPhase.Warmup => L.T("Прогрев", "Warm-up", "预热"),
                ThermalTestPhase.SingleCore => L.T("Замер (Single-Core)", "Measure (Single-Core)", "单核测量"),
                ThermalTestPhase.CoolDown => L.T("Остывание", "Cool-down", "降温"),
                _ => L.T("Замер", "Measure", "测量")
            };

            string warmNote = warmupCompleted && phase.Value is ThermalTestPhase.Measure or ThermalTestPhase.SingleCore
                ? L.T(" (прогрев завершён)", " (warm-up done)", "（预热已完成）")
                : "";

            return L.T(
                $"{prefix}Фаза: {phaseName} — осталось {remText}{warmNote}",
                $"{prefix}Phase: {phaseName} — {remText} left{warmNote}",
                $"{prefix}阶段：{phaseName} — 剩余 {remText}{warmNote}");
        }

        if (lastResult is null)
        {
            return L.T(
                "Готов к запуску бенчмарка CPU / GPU",
                "Ready to start CPU / GPU benchmark",
                "已就绪，可开始 CPU / GPU 基准测试");
        }

        var parts = new List<string>(5);
        if (lastResult.CpuScore is > 0) parts.Add($"CPU {lastResult.CpuScore.Value}");
        if (lastResult.GpuScore is > 0) parts.Add($"GPU {lastResult.GpuScore.Value}");
        string coolBannerTxt = coolingSummary is not null ? LaptopCheckupService.FormatCoolingSummaryForReport(coolingSummary) : "";
        if (!string.IsNullOrWhiteSpace(coolBannerTxt))
            parts.Add(L.T($"Охл. {coolBannerTxt}", $"Cooling {coolBannerTxt}", $"散热 {coolBannerTxt}"));
        else if (lastResult.CoolingScore.HasValue)
            parts.Add(L.T($"Охл. {lastResult.CoolingScore.Value}/100", $"Cooling {lastResult.CoolingScore.Value}/100", $"散热 {lastResult.CoolingScore.Value}/100"));
        if (lastResult.PeakCpuTempC.HasValue) parts.Add($"CPU {lastResult.PeakCpuTempC.Value}°C");
        if (lastResult.PeakGpuTempC.HasValue) parts.Add($"GPU {lastResult.PeakGpuTempC.Value}°C");
        string metrics = parts.Count > 0 ? $" · {string.Join(" · ", parts)}" : "";
        string verdictWord = lastResult.Verdict switch
        {
            CoolingVerdict.Excellent => L.T("Отлично", "Excellent", "优秀"),
            CoolingVerdict.Normal => L.T("Норма", "Normal", "正常"),
            CoolingVerdict.ThermalThrottling => L.T("Троттлинг", "Throttling", "降频"),
            CoolingVerdict.OverheatAutoStop => L.T("Автостоп (перегрев)", "Overheat auto-stop", "过热保护停止"),
            CoolingVerdict.InterruptedBySuspend => L.T("Прерван сном", "Aborted by sleep", "因休眠中断"),
            CoolingVerdict.GpuTdrDetected => L.T("Сбой GPU (TDR)", "GPU TDR", "GPU 驱动重置"),
            _ => L.T("Завершено", "Completed", "已完成")
        };
        return L.T(
            $"Последний прогон: {verdictWord}{metrics}",
            $"Last run: {verdictWord}{metrics}",
            $"上次结果：{verdictWord}{metrics}");
    }

    internal static string BuildRestartElevatedArgsForStep(int currentPid, int stepIndex)
        => stepIndex == 4
            ? AppPaths.AppendPortableArg($"--restart-after {currentPid} {Program.OpenBenchmarkArg}")
            : TrayCommandPopup.BuildRestartElevatedArgs(currentPid);

    private static LaptopCheckupWizardForm? _activeInstance;

    private sealed class ThermalChartCanvas : Control
    {
        private readonly List<ThermalSamplePoint> _samples = [];
        private readonly Dictionary<string, bool> _seriesEnabled = new(StringComparer.Ordinal)
        {
            ["cpu_temp"] = true,
            ["gpu_temp"] = true,
            ["limit_95"] = true,
            ["cpu_w"] = true,
            ["gpu_w"] = true,
            ["cpu_ghz"] = true,
            ["cpu_perf"] = true,
            ["gpu_perf"] = true,
            ["plateau"] = true,
            ["fan1"] = true,
            ["fan2"] = true
        };
        private ThermalChartMode _mode = ThermalChartMode.Temperatures;
        private Font? _font;
        private float _lastScale;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal ThermalChartMode ChartMode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                Invalidate();
            }
        }

        internal bool IsSeriesEnabled(string key)
            => _seriesEnabled.TryGetValue(key, out bool on) && on;

        internal void SetSeriesEnabled(string key, bool enabled)
        {
            _seriesEnabled[key] = enabled;
            Invalidate();
        }

        internal ThermalChartCanvas()
        {
            Name = "thermalChartCanvas";
            DoubleBuffered = true;
            TabStop = false;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void SetSamples(IReadOnlyList<ThermalSamplePoint>? samples)
        {
            _samples.Clear();
            if (samples is not null)
                _samples.AddRange(samples);
            Invalidate();
        }

        internal void AddSample(ThermalSamplePoint sample)
        {
            _samples.Add(sample);
            Invalidate();
        }

        internal void ClearSamples()
        {
            _samples.Clear();
            Invalidate();
        }

        internal bool HasAnySamples => _samples.Count >= 2;

        internal bool HasDataForSeries(string key) => key switch
        {
            "cpu_temp" => _samples.Count(s => s.CpuTempC.HasValue) >= 2,
            "gpu_temp" => _samples.Count(s => s.GpuTempC.HasValue) >= 2,
            "limit_95" => true,
            "cpu_w" => _samples.Count(s => s.CpuWatts.HasValue) >= 2,
            "gpu_w" => _samples.Count(s => s.GpuWatts.HasValue) >= 2,
            "cpu_ghz" => _samples.Count(s => s.CpuGhz.HasValue) >= 2,
            "cpu_perf" => _samples.Count(s => s.InstantMopsPerSec > 0.1) >= 2,
            "gpu_perf" => _samples.Count(s => s.GpuWorkUnitsPerSec > 0.1 || s.GpuFps > 0.1) >= 2,
            "plateau" => _samples.Count(s => s.InstantMopsPerSec > 0.1) >= 2
                || _samples.Count(s => s.GpuWorkUnitsPerSec > 0.1 || s.GpuFps > 0.1) >= 2,
            "fan1" => _samples.Count(s => s.Fan1Rpm.HasValue) >= 2,
            "fan2" => _samples.Count(s => s.Fan2Rpm.HasValue) >= 2,
            _ => true
        };

        internal string? GetSeriesSummarySuffix(string key)
        {
            if (_samples.Count < 2)
                return null;
            switch (key)
            {
                case "cpu_temp":
                {
                    if (_samples.Count(s => s.CpuTempC.HasValue) < 2) return null;
                    int measMax = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.CpuTempC.HasValue).Select(s => s.CpuTempC!.Value).DefaultIfEmpty(0).Max();
                    int peak = measMax > 0 ? measMax : _samples.Where(s => s.CpuTempC.HasValue).Max(s => s.CpuTempC!.Value);
                    return L.T($" (макс. {peak}°)", $" (max {peak}°)", $" (最高 {peak}°)");
                }
                case "gpu_temp":
                {
                    if (_samples.Count(s => s.GpuTempC.HasValue) < 2) return null;
                    int measMax = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.GpuTempC.HasValue).Select(s => s.GpuTempC!.Value).DefaultIfEmpty(0).Max();
                    int peak = measMax > 0 ? measMax : _samples.Where(s => s.GpuTempC.HasValue).Max(s => s.GpuTempC!.Value);
                    return L.T($" (макс. {peak}°)", $" (max {peak}°)", $" (最高 {peak}°)");
                }
                case "cpu_w":
                {
                    var all = _samples.Where(s => s.CpuWatts.HasValue).Select(s => s.CpuWatts!.Value).ToList();
                    if (all.Count < 2) return null;
                    var meas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.CpuWatts.HasValue).Select(s => s.CpuWatts!.Value).ToList();
                    var src = meas.Count > 0 ? meas : all;
                    return L.T($" ({src.Average():0.0} / пик {src.Max():0})", $" ({src.Average():0.0} / peak {src.Max():0})", $" ({src.Average():0.0} / 峰 {src.Max():0})");
                }
                case "gpu_w":
                {
                    var all = _samples.Where(s => s.GpuWatts.HasValue).Select(s => s.GpuWatts!.Value).ToList();
                    if (all.Count < 2) return null;
                    var meas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.GpuWatts.HasValue).Select(s => s.GpuWatts!.Value).ToList();
                    var src = meas.Count > 0 ? meas : all;
                    return L.T($" ({src.Average():0.0} / пик {src.Max():0})", $" ({src.Average():0.0} / peak {src.Max():0})", $" ({src.Average():0.0} / 峰 {src.Max():0})");
                }
                case "cpu_ghz":
                {
                    var all = _samples.Where(s => s.CpuGhz.HasValue).Select(s => s.CpuGhz!.Value).ToList();
                    if (all.Count < 2) return null;
                    var meas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.CpuGhz.HasValue).Select(s => s.CpuGhz!.Value).ToList();
                    double avg = meas.Count > 0 ? meas.Average() : all.Average();
                    return $" ({avg:0.00})";
                }
                case "cpu_perf":
                {
                    var all = _samples.Where(s => s.InstantMopsPerSec > 0.1).Select(s => s.InstantMopsPerSec).ToList();
                    if (all.Count < 2) return null;
                    var meas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.InstantMopsPerSec > 0.1).Select(s => s.InstantMopsPerSec).ToList();
                    double avg = meas.Count > 0 ? meas.Average() : all.Average();
                    return $" ({avg:0})";
                }
                case "gpu_perf":
                {
                    bool useWu = _samples.Any(s => s.GpuWorkUnitsPerSec > 0.1);
                    var all = _samples.Select(s => useWu ? s.GpuWorkUnitsPerSec : s.GpuFps).Where(v => v > 0.1).ToList();
                    if (all.Count < 2) return null;
                    var meas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown).Select(s => useWu ? s.GpuWorkUnitsPerSec : s.GpuFps).Where(v => v > 0.1).ToList();
                    double avg = meas.Count > 0 ? meas.Average() : all.Average();
                    return avg >= 1000 ? $" ({avg / 1000.0:0.0}k)" : $" ({avg:0})";
                }
                case "fan1":
                {
                    var all = _samples.Where(s => s.Fan1Rpm.HasValue).Select(s => s.Fan1Rpm!.Value).ToList();
                    if (all.Count < 2) return null;
                    return L.T($" (макс. {all.Max()})", $" (max {all.Max()})", $" (最高 {all.Max()})");
                }
                case "fan2":
                {
                    var all = _samples.Where(s => s.Fan2Rpm.HasValue).Select(s => s.Fan2Rpm!.Value).ToList();
                    if (all.Count < 2) return null;
                    return L.T($" (макс. {all.Max()})", $" (max {all.Max()})", $" (最高 {all.Max()})");
                }
                default:
                    return null;
            }
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        private void DrawLineSeries(
            Graphics g,
            IReadOnlyList<ThermalSamplePoint> samples,
            Func<ThermalSamplePoint, double?> selector,
            Func<double, float> mapX,
            Func<double, float> mapY,
            Color solidColor,
            float widthPx,
            float scale)
        {
            using var warmPen = new Pen(Color.FromArgb(155, solidColor), Math.Max(1.3f, 1.5f * scale)) { DashStyle = DashStyle.Dash };
            using var mainPen = new Pen(solidColor, Math.Max(1.4f, widthPx * scale));

            PointF? prevPt = null;
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                double? val = selector(s);
                if (!val.HasValue)
                {
                    prevPt = null;
                    continue;
                }
                var curPt = new PointF(mapX(s.ElapsedSeconds), mapY(val.Value));
                if (prevPt.HasValue)
                {
                    // Draw strictly chronological segments so warm-up never creates backward lines or jumps.
                    g.DrawLine(s.IsWarmup ? warmPen : mainPen, prevPt.Value, curPt);
                }
                prevPt = curPt;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = GetControlDpiScale(this);
            if (_font is null || Math.Abs(_lastScale - scale) > 0.01f)
            {
                _font?.Dispose();
                _font = new Font("Segoe UI", 10.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                _lastScale = scale;
            }

            var p = ThemePalette.Current;
            g.Clear(Parent?.BackColor ?? p.Background);
            var frameRect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));
            using var frameGp = CreateRoundedRectPath(frameRect, 8f * scale);
            using var canvasBg = new SolidBrush(Color.FromArgb(15, 23, 42));
            g.FillPath(canvasBg, frameGp);
            using var borderPen = new Pen(p.Border, Math.Max(1f, scale));
            g.DrawPath(borderPen, frameGp);

            if (_samples.Count < 2)
            {
                using var muted = new SolidBrush(Color.FromArgb(148, 163, 184));
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(
                    L.T("Нажмите «Запустить бенчмарк», чтобы построить график",
                        "Click \"Start benchmark\" to plot live telemetry",
                        "点击“开始基准测试”以绘制实时曲线"),
                    _font, muted, new RectangleF(12 * scale, 0, Width - 24 * scale, Height), sf);
                return;
            }

            float padL = 48f * scale;
            float padR = 52f * scale;
            float padT = 10f * scale;
            float padB = 22f * scale;
            var plot = new RectangleF(padL, padT, Math.Max(60f, Width - padL - padR), Math.Max(50f, Height - padT - padB));

            double maxT = Math.Max(1.0, _samples[^1].ElapsedSeconds);
            float MapX(double t) => plot.X + (float)(Math.Clamp(t / maxT, 0.0, 1.0) * plot.Width);

            var firstWarm = _samples.FirstOrDefault(s => s.IsWarmup);
            var lastWarm = _samples.LastOrDefault(s => s.IsWarmup);
            var firstMeasure = _samples.FirstOrDefault(s => !s.IsWarmup && !s.IsCoolDown && !s.IsSingleCore);
            var firstCool = _samples.FirstOrDefault(s => s.IsCoolDown);
            bool hasWarmup = firstWarm is not null;
            float warmStartX = hasWarmup ? MapX(firstWarm!.ElapsedSeconds) : plot.X;
            float warmEndX = hasWarmup
                ? (firstMeasure is not null && firstMeasure.ElapsedSeconds >= firstWarm!.ElapsedSeconds
                    ? MapX(firstMeasure.ElapsedSeconds)
                    : (firstCool is not null ? MapX(firstCool.ElapsedSeconds) : MapX(lastWarm!.ElapsedSeconds)))
                : plot.X;
            float splitX = firstCool is not null ? MapX(firstCool.ElapsedSeconds) : plot.Right;
            if (hasWarmup && warmEndX > warmStartX)
            {
                using var warmZone = new SolidBrush(Color.FromArgb(28, 148, 163, 184));
                g.FillRectangle(warmZone, warmStartX, plot.Y, Math.Max(0, warmEndX - warmStartX), plot.Height);
                using var warmSep = new Pen(Color.FromArgb(115, 148, 163, 184), Math.Max(1f, scale)) { DashStyle = DashStyle.Dot };
                g.DrawLine(warmSep, warmEndX, plot.Top, warmEndX, plot.Bottom);
            }
            if (splitX > warmEndX)
            {
                using var loadZone = new SolidBrush(Color.FromArgb(20, 239, 68, 68));
                g.FillRectangle(loadZone, warmEndX, plot.Y, Math.Max(0, splitX - warmEndX), plot.Height);
            }
            if (splitX < plot.Right)
            {
                using var coolZone = new SolidBrush(Color.FromArgb(22, 56, 189, 248));
                g.FillRectangle(coolZone, splitX, plot.Y, plot.Right - splitX, plot.Height);
            }

            using var gridPen = new Pen(Color.FromArgb(51, 65, 85), Math.Max(1f, scale));
            using var lblBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
            bool drewAnySeries = false;

            void DrawHorizontalGridLines(int steps)
            {
                for (int i = 0; i <= steps; i++)
                {
                    float y = plot.Top + (plot.Height * i / steps);
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                }
            }

            switch (_mode)
            {
                case ThermalChartMode.Temperatures:
                {
                    const double minTemp = 30.0;
                    const double maxTemp = 105.0;
                    float MapTempY(double c) => plot.Y + (float)((1.0 - Math.Clamp((c - minTemp) / (maxTemp - minTemp), 0.0, 1.0)) * plot.Height);
                    using var dangerPen = new Pen(Color.FromArgb(239, 68, 68), Math.Max(1f, scale)) { DashStyle = DashStyle.Dash };
                    using var hotBrush = new SolidBrush(Color.FromArgb(252, 165, 165));

                    foreach (int gridC in new[] { 40, 60, 80, 100 })
                    {
                        float y = MapTempY(gridC);
                        bool isLimit = gridC == 100;
                        if (isLimit && !IsSeriesEnabled("limit_95"))
                            continue;
                        g.DrawLine(isLimit ? dangerPen : gridPen, plot.Left, y, plot.Right, y);
                        g.DrawString($"{gridC}°", _font, isLimit ? hotBrush : lblBrush, 6f * scale, y - 7f * scale);
                    }

                    if (IsSeriesEnabled("cpu_temp") && _samples.Count(s => s.CpuTempC.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(249, 115, 22);
                        DrawLineSeries(g, _samples, s => s.CpuTempC, MapX, MapTempY, c, 2.3f, scale);
                        drewAnySeries = true;
                    }
                    if (IsSeriesEnabled("gpu_temp") && _samples.Count(s => s.GpuTempC.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(192, 132, 252);
                        DrawLineSeries(g, _samples, s => s.GpuTempC, MapX, MapTempY, c, 2.1f, scale);
                        drewAnySeries = true;
                    }
                    if (IsSeriesEnabled("limit_95"))
                        drewAnySeries = true;
                    break;
                }
                case ThermalChartMode.PowerAndClocks:
                {
                    DrawHorizontalGridLines(3);
                    double maxW = Math.Max(40.0,
                        _samples.Select(s => Math.Max(s.CpuWatts ?? 0.0, s.GpuWatts ?? 0.0)).DefaultIfEmpty(40.0).Max() * 1.15);
                    double maxGhz = Math.Max(3.5,
                        _samples.Where(s => s.CpuGhz.HasValue).Select(s => s.CpuGhz!.Value).DefaultIfEmpty(3.5).Max() * 1.15);

                    float MapWY(double w) => plot.Y + (float)((1.0 - Math.Clamp(w / maxW, 0.0, 1.0)) * plot.Height);
                    float MapGhzY(double ghz) => plot.Y + (float)((1.0 - Math.Clamp(ghz / maxGhz, 0.0, 1.0)) * plot.Height);

                    bool showAnyW = false;
                    if (IsSeriesEnabled("cpu_w") && _samples.Count(s => s.CpuWatts.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(56, 189, 248);
                        DrawLineSeries(g, _samples, s => s.CpuWatts, MapX, MapWY, c, 2.2f, scale);
                        drewAnySeries = true;
                        showAnyW = true;
                    }
                    if (IsSeriesEnabled("gpu_w") && _samples.Count(s => s.GpuWatts.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(192, 132, 252);
                        DrawLineSeries(g, _samples, s => s.GpuWatts, MapX, MapWY, c, 2.1f, scale);
                        drewAnySeries = true;
                        showAnyW = true;
                    }
                    if (showAnyW)
                    {
                        using var cyanBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
                        g.DrawString($"{maxW:0}W", _font, cyanBrush, 4f * scale, plot.Top - 2f * scale);
                        g.DrawString("0W", _font, lblBrush, 4f * scale, plot.Bottom - 12f * scale);
                    }
                    if (IsSeriesEnabled("cpu_ghz") && _samples.Count(s => s.CpuGhz.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(74, 222, 128);
                        DrawLineSeries(g, _samples, s => s.CpuGhz, MapX, MapGhzY, c, 2.0f, scale);
                        using var greenBrush = new SolidBrush(c);
                        g.DrawString($"{maxGhz:0.0}G", _font, greenBrush, plot.Right + 4f * scale, plot.Top - 2f * scale);
                        g.DrawString("0G", _font, lblBrush, plot.Right + 4f * scale, plot.Bottom - 12f * scale);
                        drewAnySeries = true;
                    }
                    break;
                }
                case ThermalChartMode.Performance:
                {
                    DrawHorizontalGridLines(3);
                    var cpuMeas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && s.InstantMopsPerSec > 0.1).Select(s => s.InstantMopsPerSec).ToList();
                    bool useGpuWorkUnits = _samples.Any(s => s.GpuWorkUnitsPerSec > 0.1);
                    double GpuMetricVal(ThermalSamplePoint s) => useGpuWorkUnits ? s.GpuWorkUnitsPerSec : s.GpuFps;
                    var gpuMeas = _samples.Where(s => !s.IsWarmup && !s.IsCoolDown && GpuMetricVal(s) > 0.1).Select(GpuMetricVal).ToList();
                    double maxMops = Math.Max(50.0, _samples.Select(s => s.InstantMopsPerSec).DefaultIfEmpty(50.0).Max() * 1.15);
                    double maxGpuVal = Math.Max(30.0, _samples.Select(GpuMetricVal).DefaultIfEmpty(30.0).Max() * 1.15);

                    float MapMopsY(double v) => plot.Y + (float)((1.0 - Math.Clamp(v / maxMops, 0.0, 1.0)) * plot.Height);
                    float MapGpuY(double v) => plot.Y + (float)((1.0 - Math.Clamp(v / maxGpuVal, 0.0, 1.0)) * plot.Height);

                    if (IsSeriesEnabled("cpu_perf") && _samples.Count(s => s.InstantMopsPerSec > 0.1) >= 2)
                    {
                        var c = Color.FromArgb(251, 191, 36);
                        DrawLineSeries(g, _samples, s => s.InstantMopsPerSec > 0.1 ? s.InstantMopsPerSec : null, MapX, MapMopsY, c, 2.2f, scale);
                        using var b = new SolidBrush(c);
                        g.DrawString($"{maxMops:0}", _font, b, 4f * scale, plot.Top - 2f * scale);
                        g.DrawString("0", _font, lblBrush, 4f * scale, plot.Bottom - 12f * scale);
                        drewAnySeries = true;

                        if (IsSeriesEnabled("plateau") && cpuMeas.Count >= 1)
                        {
                            double avg = cpuMeas.Average();
                            float py = MapMopsY(avg);
                            using var dashPen = new Pen(Color.FromArgb(180, 251, 191, 36), Math.Max(1.1f, scale)) { DashStyle = DashStyle.Dash };
                            g.DrawLine(dashPen, warmEndX, py, splitX, py);
                        }
                    }
                    if (IsSeriesEnabled("gpu_perf") && _samples.Count(s => GpuMetricVal(s) > 0.1) >= 2)
                    {
                        var c = Color.FromArgb(56, 189, 248);
                        DrawLineSeries(g, _samples, s => GpuMetricVal(s) > 0.1 ? GpuMetricVal(s) : null, MapX, MapGpuY, c, 2.2f, scale);
                        using var b = new SolidBrush(c);
                        string maxLbl = useGpuWorkUnits ? (maxGpuVal >= 1000 ? $"{maxGpuVal / 1000.0:0.0}k" : $"{maxGpuVal:0}") : $"{maxGpuVal:0}f";
                        string zeroLbl = useGpuWorkUnits ? "0" : "0f";
                        g.DrawString(maxLbl, _font, b, plot.Right + 4f * scale, plot.Top - 2f * scale);
                        g.DrawString(zeroLbl, _font, lblBrush, plot.Right + 4f * scale, plot.Bottom - 12f * scale);
                        drewAnySeries = true;

                        if (IsSeriesEnabled("plateau") && gpuMeas.Count >= 1)
                        {
                            double avg = gpuMeas.Average();
                            float py = MapGpuY(avg);
                            using var dashPen = new Pen(Color.FromArgb(180, 56, 189, 248), Math.Max(1.1f, scale)) { DashStyle = DashStyle.Dash };
                            g.DrawLine(dashPen, warmEndX, py, splitX, py);
                        }
                    }
                    break;
                }
                case ThermalChartMode.Cooling:
                {
                    DrawHorizontalGridLines(3);
                    double maxRpm = Math.Max(3000.0,
                        _samples.Select(s => (double)Math.Max(s.Fan1Rpm ?? 0, s.Fan2Rpm ?? 0)).DefaultIfEmpty(3000.0).Max() * 1.15);
                    float MapRpmY(double rpm) => plot.Y + (float)((1.0 - Math.Clamp(rpm / maxRpm, 0.0, 1.0)) * plot.Height);

                    if (IsSeriesEnabled("fan1") && _samples.Count(s => s.Fan1Rpm.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(56, 189, 248);
                        DrawLineSeries(g, _samples, s => s.Fan1Rpm, MapX, MapRpmY, c, 2.2f, scale);
                        drewAnySeries = true;
                    }
                    if (IsSeriesEnabled("fan2") && _samples.Count(s => s.Fan2Rpm.HasValue) >= 2)
                    {
                        var c = Color.FromArgb(45, 212, 191);
                        DrawLineSeries(g, _samples, s => s.Fan2Rpm, MapX, MapRpmY, c, 2.1f, scale);
                        drewAnySeries = true;
                    }
                    if (drewAnySeries)
                    {
                        using var cyanBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
                        g.DrawString($"{maxRpm:0}", _font, cyanBrush, 4f * scale, plot.Top - 2f * scale);
                        g.DrawString("RPM", _font, lblBrush, 4f * scale, plot.Bottom - 12f * scale);
                    }
                    break;
                }
            }

            if (!drewAnySeries)
            {
                using var muted = new SolidBrush(Color.FromArgb(148, 163, 184));
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(
                    L.T("Нет данных для выбранных линий", "No data for selected series", "所选曲线暂无数据"),
                    _font, muted, plot, sf);
            }

            using var coolTextBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            if (warmEndX - plot.X >= 46f * scale)
                g.DrawString(L.T("Прогрев", "Warmup", "预热"), _font, lblBrush, plot.X + 4f * scale, plot.Bottom + 3f * scale);
            if (splitX - warmEndX >= 46f * scale)
                g.DrawString(L.T("Замер", "Measure", "测量"), _font, lblBrush, warmEndX + 4f * scale, plot.Bottom + 3f * scale);
            if (plot.Right - splitX >= 48f * scale)
                g.DrawString(L.T("Остыв.", "Cool", "降温"), _font, coolTextBrush, splitX + 4f * scale, plot.Bottom + 3f * scale);
            string endLabel = L.T($"{maxT:0} с", $"{maxT:0}s", $"{maxT:0}秒");
            g.DrawString(endLabel, _font, lblBrush, plot.Right - 34f * scale, plot.Bottom + 3f * scale);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _font?.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class ScreenPixelTestForm : Form
    {
        private readonly IReadOnlyList<ScreenTestModeInfo> _modes = LaptopCheckupService.GetScreenTestModes();
        private readonly Stopwatch _animSw = new();
        private readonly Stopwatch _frameSw = new();
        private readonly double[] _frameIntervalsMs = new double[30];
        private int _frameIntervalCount;
        private int _frameIntervalCursor;
        private int _modeIndex;
        private int _speedIndex = 1; // 960 px/s default
        private int _frameStepIndex;
        private bool _showHint = true;
        private CancellationTokenSource? _renderCts;
        private D3d11MotionTestRenderer? _d3dRenderer;
        private int _paintPending;
        private Font? _bandFont;
        private Font? _numFont;
        private Font? _guideFont;
        private Font? _bigFont;
        private Font? _smallFont;
        private Font? _speedFont;
        private Font? _fpsFont;
        private Font? _titleFont;
        private Font? _bodyFont;
        private float _cachedPatternFontScale;
        private Pen? _gridPen;
        private SolidBrush? _ufoDomeBrush;
        private SolidBrush? _ufoBodyBrush;
        private Pen? _ufoEdgePen;
        private SolidBrush? _ufoLightBrush;
        private SolidBrush[]? _bandBgBrushes;
        private SolidBrush[]? _bandLabelBrushes;
        private SolidBrush? _skipActiveBrush;
        private SolidBrush? _skipTrailBrush;
        private SolidBrush? _skipDimBrush;
        private Pen? _skipBorderPen;
        private SolidBrush? _motionWhiteBrush;
        private SolidBrush? _motionCyanBrush;
        private SolidBrush? _motionDarkBandBrush;
        private SolidBrush? _fpsBgBrush;
        private SolidBrush? _fpsFgBrush;
        private SolidBrush? _hintBgBrush;
        private Pen? _hintBorderPen;
        private SolidBrush? _skipNumActiveBrush;
        private SolidBrush? _skipNumDimBrush;
        private SolidBrush? _guideTextBrush;
        private StringFormat? _centerSf;
        private Bitmap? _ufoSpriteBmp;
        private readonly Bitmap?[] _rocketBandSprites = new Bitmap?[3];
        private readonly Bitmap?[] _motionLaneTiles = new Bitmap?[3];
        private int _nominalHz;
        private bool _needsFullRepaint = true;
        private int _lastPrevSkipIndex = -1;
        private Rectangle _lastFpsRect;
        private Rectangle _lastGuideRect;

        private void EnsurePatternFonts(float scale)
        {
            if (_bandFont is not null && Math.Abs(_cachedPatternFontScale - scale) < 0.01f)
                return;
            DisposePatternFonts();
            _bandFont = new Font("Segoe UI", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _numFont = new Font("Segoe UI", 14f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _guideFont = new Font("Segoe UI", 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _bigFont = new Font("Segoe UI", 22f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _smallFont = new Font("Segoe UI", 14f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _speedFont = new Font("Segoe UI", 13f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fpsFont = new Font("Consolas", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _titleFont = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _bodyFont = new Font("Segoe UI", 11.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);

            _gridPen = new Pen(Color.FromArgb(160, 160, 160), 1f);
            _ufoDomeBrush = new SolidBrush(Color.FromArgb(248, 250, 252));
            _ufoBodyBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            _ufoEdgePen = new Pen(Color.FromArgb(190, 15, 23, 42), Math.Max(1f, 1.5f * scale));
            _ufoLightBrush = new SolidBrush(Color.FromArgb(255, 250, 204, 21));
            _bandBgBrushes =
            [
                new SolidBrush(Color.FromArgb(28, 28, 28)),
                new SolidBrush(Color.FromArgb(128, 128, 128)),
                new SolidBrush(Color.FromArgb(224, 224, 224))
            ];
            _bandLabelBrushes =
            [
                new SolidBrush(Color.FromArgb(208, 208, 208)),
                new SolidBrush(Color.FromArgb(20, 20, 20)),
                new SolidBrush(Color.FromArgb(32, 32, 32))
            ];
            _skipActiveBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            _skipTrailBrush = new SolidBrush(Color.FromArgb(40, 52, 70));
            _skipDimBrush = new SolidBrush(Color.FromArgb(24, 30, 42));
            _skipBorderPen = new Pen(Color.FromArgb(71, 85, 105), 1f);
            _skipNumActiveBrush = new SolidBrush(Color.FromArgb(15, 23, 42));
            _skipNumDimBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
            _guideTextBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
            _centerSf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            _motionWhiteBrush = new SolidBrush(Color.White);
            _motionCyanBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            _motionDarkBandBrush = new SolidBrush(Color.FromArgb(30, 41, 59));
            _fpsBgBrush = new SolidBrush(Color.FromArgb(205, 15, 23, 42));
            _fpsFgBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            _hintBgBrush = new SolidBrush(Color.FromArgb(200, 15, 23, 42));
            _hintBorderPen = new Pen(Color.FromArgb(110, 148, 163, 184), 1f);

            // Pre-render MagicTray Space Rocket M sprites onto strictly neutral gray bands for fast GDI+ fallback blits.
            int gdiBandH = Math.Max(60, Height / 3);
            float rocketScale = MotionTestSprites.ComputeRocketScaleForBand(gdiBandH, scale);
            Color[] bandBgs = [Color.FromArgb(28, 28, 28), Color.FromArgb(128, 128, 128), Color.FromArgb(224, 224, 224)];
            for (int r = 0; r < 3; r++)
                _rocketBandSprites[r] = MotionTestSprites.RenderSpaceRocketSprite(rocketScale, bandBgs[r]);
            _ufoSpriteBmp = _rocketBandSprites[0];

            // Pre-render 3-lane MotionClarity tiles (Space Rocket M + crisp text) for GDI+ fallback.
            string sampleLine = L.T(
                "MagicTray • 0123456789 • Чёткость",
                "MagicTray • 0123456789 • Clarity",
                "MagicTray • 0123456789 • 清晰度");
            Color[] laneBgs = [Color.FromArgb(22, 24, 29), Color.FromArgb(32, 35, 42), Color.FromArgb(22, 24, 29)];
            using var laneBigFont = new Font("Segoe UI", Math.Max(20f * scale, rocketScale * 9.5f), FontStyle.Bold, GraphicsUnit.Pixel);
            int textW;
            using (var tmp = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(tmp))
                textW = (int)Math.Ceiling(mg.MeasureString(sampleLine, laneBigFont).Width);
            for (int r = 0; r < 3; r++)
            {
                using var spr = MotionTestSprites.RenderSpaceRocketSprite(rocketScale, laneBgs[r]);
                int tileW = Math.Max((int)Math.Ceiling(520f * scale), spr.Width + textW + (int)Math.Ceiling(120f * scale));
                int tileH = Math.Max(spr.Height + (int)Math.Ceiling(16f * scale), (int)Math.Ceiling(72f * scale));
                var tileBmp = new Bitmap(tileW, tileH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var tg = Graphics.FromImage(tileBmp))
                {
                    tg.SmoothingMode = SmoothingMode.AntiAlias;
                    tg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    tg.Clear(laneBgs[r]);
                    tg.DrawImageUnscaled(spr, (int)Math.Round(12f * scale), (tileH - spr.Height) / 2);
                    tg.DrawString(sampleLine, laneBigFont, _motionWhiteBrush!, spr.Width + 28f * scale, (tileH - laneBigFont.GetHeight(tg)) * 0.5f);
                }
                _motionLaneTiles[r] = tileBmp;
            }

            _cachedPatternFontScale = scale;
            _needsFullRepaint = true;
        }

        private void DisposePatternFonts()
        {
            _bandFont?.Dispose(); _bandFont = null;
            _numFont?.Dispose(); _numFont = null;
            _guideFont?.Dispose(); _guideFont = null;
            _bigFont?.Dispose(); _bigFont = null;
            _smallFont?.Dispose(); _smallFont = null;
            _speedFont?.Dispose(); _speedFont = null;
            _fpsFont?.Dispose(); _fpsFont = null;
            _titleFont?.Dispose(); _titleFont = null;
            _bodyFont?.Dispose(); _bodyFont = null;

            _gridPen?.Dispose(); _gridPen = null;
            _ufoDomeBrush?.Dispose(); _ufoDomeBrush = null;
            _ufoBodyBrush?.Dispose(); _ufoBodyBrush = null;
            _ufoEdgePen?.Dispose(); _ufoEdgePen = null;
            _ufoLightBrush?.Dispose(); _ufoLightBrush = null;
            if (_bandBgBrushes is not null)
            {
                foreach (var br in _bandBgBrushes) br.Dispose();
                _bandBgBrushes = null;
            }
            if (_bandLabelBrushes is not null)
            {
                foreach (var br in _bandLabelBrushes) br.Dispose();
                _bandLabelBrushes = null;
            }
            _skipActiveBrush?.Dispose(); _skipActiveBrush = null;
            _skipTrailBrush?.Dispose(); _skipTrailBrush = null;
            _skipDimBrush?.Dispose(); _skipDimBrush = null;
            _skipBorderPen?.Dispose(); _skipBorderPen = null;
            _skipNumActiveBrush?.Dispose(); _skipNumActiveBrush = null;
            _skipNumDimBrush?.Dispose(); _skipNumDimBrush = null;
            _guideTextBrush?.Dispose(); _guideTextBrush = null;
            _centerSf?.Dispose(); _centerSf = null;
            _ufoSpriteBmp = null;
            for (int r = 0; r < _rocketBandSprites.Length; r++)
            {
                _rocketBandSprites[r]?.Dispose();
                _rocketBandSprites[r] = null;
            }
            for (int r = 0; r < _motionLaneTiles.Length; r++)
            {
                _motionLaneTiles[r]?.Dispose();
                _motionLaneTiles[r] = null;
            }
            _motionWhiteBrush?.Dispose(); _motionWhiteBrush = null;
            _motionCyanBrush?.Dispose(); _motionCyanBrush = null;
            _motionDarkBandBrush?.Dispose(); _motionDarkBandBrush = null;
            _fpsBgBrush?.Dispose(); _fpsBgBrush = null;
            _fpsFgBrush?.Dispose(); _fpsFgBrush = null;
            _hintBgBrush?.Dispose(); _hintBgBrush = null;
            _hintBorderPen?.Dispose(); _hintBorderPen = null;
            _cachedPatternFontScale = 0f;
        }

        internal ScreenPixelTestForm(Screen targetScreen, int initialModeIndex = 0)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = targetScreen.Bounds;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            _modeIndex = ((initialModeIndex % _modes.Count) + _modes.Count) % _modes.Count;
            _nominalHz = MotionTestSprites.QueryMonitorRefreshRateHz(targetScreen);

            Shown += (_, _) => { _needsFullRepaint = true; SyncAnimationLoop(); };
            FormClosing += (_, _) => StopAnimationLoop();
        }

        private void InvalidateAnimatedDirtyRegions()
        {
            if (_needsFullRepaint)
            {
                Invalidate();
                return;
            }

            float scale = ResolveEffectiveDpiScale(this);
            var kind = _modes[_modeIndex].Kind;
            switch (kind)
            {
                case ScreenTestPatternKind.UfoGhosting:
                {
                    int bandH = Math.Max(60, Height / 3);
                    int stripH = (_ufoSpriteBmp?.Height ?? (int)Math.Ceiling(80f * scale)) + 12;
                    for (int row = 0; row < 3; row++)
                    {
                        int y0 = row * bandH;
                        int h = row == 2 ? Height - y0 : bandH;
                        int sy = Math.Max(y0, (int)(y0 + h * 0.5f - stripH * 0.5f));
                        Invalidate(new Rectangle(0, sy, Width, stripH));
                    }
                    if (!_lastFpsRect.IsEmpty) Invalidate(_lastFpsRect);
                    break;
                }
                case ScreenTestPatternKind.UfoFrameSkipping:
                {
                    const int cols = MotionTestSprites.FrameSkipCols;
                    const int total = MotionTestSprites.FrameSkipTotalCells;
                    int nextIdx = (_frameStepIndex + 1) % total;
                    int curIdx = _frameStepIndex;
                    int oldTrail = _lastPrevSkipIndex >= 0 ? _lastPrevSkipIndex : (_frameStepIndex - 1 + total) % total;
                    _lastPrevSkipIndex = curIdx;
                    _frameStepIndex = nextIdx;

                    var (startX, startY, cell, gap) = ComputeFrameSkipGrid(scale);
                    foreach (int idx in new[] { oldTrail, curIdx, nextIdx })
                    {
                        int r = idx / cols;
                        int c = idx % cols;
                        Invalidate(new Rectangle(
                            (int)Math.Floor(startX + c * (cell + gap)) - 2,
                            (int)Math.Floor(startY + r * (cell + gap)) - 2,
                            (int)Math.Ceiling(cell) + 4,
                            (int)Math.Ceiling(cell) + 4));
                    }
                    if (!_lastGuideRect.IsEmpty) Invalidate(_lastGuideRect);
                    if (!_lastFpsRect.IsEmpty) Invalidate(_lastFpsRect);
                    break;
                }
                case ScreenTestPatternKind.UfoMotionClarity:
                {
                    int bandH = Math.Max(80, Height / 3);
                    int stripH = (_motionLaneTiles[0]?.Height ?? (int)Math.Ceiling(84f * scale)) + 8;
                    for (int row = 0; row < 3; row++)
                    {
                        int y0 = row * bandH;
                        int h = row == 2 ? Height - y0 : bandH;
                        int sy = Math.Max(y0, (int)(y0 + h * 0.5f - stripH * 0.5f));
                        Invalidate(new Rectangle(0, sy, Width, stripH));
                    }
                    if (!_lastFpsRect.IsEmpty) Invalidate(_lastFpsRect);
                    break;
                }
                default:
                    Invalidate();
                    break;
            }
        }

        private (float StartX, float StartY, float Cell, float Gap) ComputeFrameSkipGrid(float scale)
        {
            const int cols = MotionTestSprites.FrameSkipCols;
            const int rows = MotionTestSprites.FrameSkipRows;
            float cell = Math.Min((Width - 120f * scale) / cols, (Height - 260f * scale) / rows);
            cell = Math.Clamp(cell, 26f * scale, 72f * scale);
            float gap = Math.Max(4f, 6f * scale);
            float gridW = cols * cell + (cols - 1) * gap;
            float gridH = rows * cell + (rows - 1) * gap;
            float startX = (Width - gridW) / 2f;
            float startY = Math.Max(130f * scale, (Height - gridH) / 2f);
            return (startX, startY, cell, gap);
        }

        private bool IsCurrentModeAnimated()
            => _modes[_modeIndex].Kind is ScreenTestPatternKind.UfoGhosting
                or ScreenTestPatternKind.UfoFrameSkipping
                or ScreenTestPatternKind.UfoMotionClarity;

        private void SyncAnimationLoop()
        {
            if (IsCurrentModeAnimated())
            {
                if (_d3dRenderer is not null)
                {
                    _d3dRenderer.UpdateState(_modeIndex, _speedIndex, _showHint);
                    return;
                }

                if (IsHandleCreated && Width >= 64 && Height >= 64)
                {
                    _d3dRenderer = D3d11MotionTestRenderer.TryCreate(
                        Handle, Width, Height, ResolveEffectiveDpiScale(this), _nominalHz,
                        _modes, _modeIndex, _speedIndex, _showHint);
                    if (_d3dRenderer is not null)
                    {
                        StopGdiFallbackLoop();
                        return;
                    }
                }

                _animSw.Restart();
                _frameSw.Restart();
                _frameIntervalCount = 0;
                _frameIntervalCursor = 0;
                StartAnimationLoop();
            }
            else
            {
                StopAnimationLoop();
            }
        }

        private void StopGdiFallbackLoop()
        {
            var cts = Interlocked.Exchange(ref _renderCts, null);
            if (cts is not null)
            {
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            Interlocked.Exchange(ref _paintPending, 0);
        }

        private void StartAnimationLoop()
        {
            StopGdiFallbackLoop();
            var cts = new CancellationTokenSource();
            _renderCts = cts;
            var token = cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested && !IsDisposed && !Disposing)
                    {
                        try
                        {
                            int hr = DwmFlush();
                            if (hr != 0)
                                await Task.Delay(8, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }
                        catch
                        {
                            try { await Task.Delay(16, token).ConfigureAwait(false); }
                            catch (OperationCanceledException) { break; }
                            catch (ObjectDisposedException) { break; }
                        }

                        if (token.IsCancellationRequested || IsDisposed || Disposing || !IsHandleCreated)
                            break;

                        if (Interlocked.Exchange(ref _paintPending, 1) == 0)
                        {
                            try
                            {
                                BeginInvoke(() =>
                                {
                                    Interlocked.Exchange(ref _paintPending, 0);
                                    if (!IsDisposed && !Disposing)
                                        InvalidateAnimatedDirtyRegions();
                                });
                            }
                            catch
                            {
                                Interlocked.Exchange(ref _paintPending, 0);
                                break;
                            }
                        }
                    }
                }
                finally
                {
                    cts.Dispose();
                }
            }, CancellationToken.None);
        }

        private void StopAnimationLoop()
        {
            var d3d = Interlocked.Exchange(ref _d3dRenderer, null);
            try { d3d?.Dispose(); } catch { }
            StopGdiFallbackLoop();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
                Step(-1);
            else if (e.Button == MouseButtons.Left)
                Step(1);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
                Close();
            else if (e.KeyCode == Keys.H)
            {
                _showHint = !_showHint;
                _needsFullRepaint = true;
                if (_d3dRenderer is not null)
                    _d3dRenderer.UpdateState(_modeIndex, _speedIndex, _showHint);
                else
                    Invalidate();
            }
            else if (e.KeyCode == Keys.Left)
                Step(-1);
            else if (e.KeyCode is Keys.Space or Keys.Right or Keys.Enter)
                Step(1);
            else if (_modes[_modeIndex].Kind is ScreenTestPatternKind.UfoMotionClarity or ScreenTestPatternKind.UfoGhosting)
            {
                int prevSpd = _speedIndex;
                if (e.KeyCode is Keys.D1 or Keys.NumPad1) _speedIndex = 0;
                else if (e.KeyCode is Keys.D2 or Keys.NumPad2) _speedIndex = 1;
                else if (e.KeyCode is Keys.D3 or Keys.NumPad3) _speedIndex = 2;
                else if (e.KeyCode == Keys.Up) _speedIndex = Math.Min(2, _speedIndex + 1);
                else if (e.KeyCode == Keys.Down) _speedIndex = Math.Max(0, _speedIndex - 1);
                if (_speedIndex != prevSpd)
                {
                    _needsFullRepaint = true;
                    if (_d3dRenderer is not null)
                        _d3dRenderer.UpdateState(_modeIndex, _speedIndex, _showHint);
                    else
                        Invalidate();
                }
            }
        }

        private void Step(int delta)
        {
            _modeIndex = (_modeIndex + delta + _modes.Count) % _modes.Count;
            _needsFullRepaint = true;
            _lastPrevSkipIndex = -1;
            SyncAnimationLoop();
            Invalidate();
        }

        private (double Fps, double AvgMs, double JitterMs) RecordFrameTiming()
        {
            double dtMs = _frameSw.Elapsed.TotalMilliseconds;
            _frameSw.Restart();
            if (dtMs is > 1.0 and < 250.0)
            {
                _frameIntervalsMs[_frameIntervalCursor] = dtMs;
                _frameIntervalCursor = (_frameIntervalCursor + 1) % _frameIntervalsMs.Length;
                if (_frameIntervalCount < _frameIntervalsMs.Length)
                    _frameIntervalCount++;
            }

            if (_frameIntervalCount == 0)
                return (0, 0, 0);

            double sum = 0;
            double min = double.MaxValue;
            double max = double.MinValue;
            for (int i = 0; i < _frameIntervalCount; i++)
            {
                double v = _frameIntervalsMs[i];
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            double avg = sum / _frameIntervalCount;
            double fps = avg > 0.1 ? 1000.0 / avg : 0;
            double jitter = (max - min) / 2.0;
            return (fps, avg, jitter);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_d3dRenderer is not null && IsCurrentModeAnimated())
                return;

            base.OnPaint(e);
            var g = e.Graphics;
            var clip = e.ClipRectangle;
            var mode = _modes[_modeIndex];
            bool full = _needsFullRepaint || (clip.Width >= Width - 4 && clip.Height >= Height - 4);
            _needsFullRepaint = false;

            float scale = ResolveEffectiveDpiScale(this);
            EnsurePatternFonts(scale);
            bool animated = IsCurrentModeAnimated();
            if (full || !animated)
                g.Clear(mode.BaseColor);

            (double fps, double avgMs, double jitterMs) timing = animated ? RecordFrameTiming() : (0, 0, 0);

            switch (mode.Kind)
            {
                case ScreenTestPatternKind.Grid:
                {
                    int step = Math.Max(24, (int)Math.Round(48 * scale));
                    for (int x = 0; x < Width; x += step)
                        g.DrawLine(_gridPen!, x, 0, x, Height);
                    for (int y = 0; y < Height; y += step)
                        g.DrawLine(_gridPen!, 0, y, Width, y);
                    break;
                }
                case ScreenTestPatternKind.Gradient:
                {
                    int bandH = Math.Max(1, Height / 4);
                    var bands = new (Color From, Color To)[]
                    {
                        (Color.Black, Color.White),
                        (Color.Black, Color.Red),
                        (Color.Black, Color.Lime),
                        (Color.Black, Color.Blue)
                    };
                    for (int i = 0; i < bands.Length; i++)
                    {
                        int y = i * bandH;
                        int h = i == bands.Length - 1 ? Height - y : bandH;
                        var rect = new Rectangle(0, y, Math.Max(1, Width), Math.Max(1, h));
                        using var br = new LinearGradientBrush(rect, bands[i].From, bands[i].To, LinearGradientMode.Horizontal);
                        g.FillRectangle(br, rect);
                    }
                    break;
                }
                case ScreenTestPatternKind.UfoGhosting:
                {
                    int speedPx = LaptopCheckupService.MotionClaritySpeedsPxPerSec[Math.Clamp(_speedIndex, 0, 2)];
                    double t = _animSw.Elapsed.TotalSeconds;
                    double speed = speedPx * scale;
                    int bandH = Math.Max(60, Height / 3);
                    int stripH = (_ufoSpriteBmp?.Height ?? (int)Math.Ceiling(80f * scale)) + 12;
                    float spacing = Math.Max(260f * scale, (_ufoSpriteBmp?.Width ?? 120) * 1.75f);
                    float baseOffset = (float)MotionTestSprites.ComputeCyclicOffset(t, speed, spacing);

                    for (int row = 0; row < 3; row++)
                    {
                        var sprite = _rocketBandSprites[row] ?? _ufoSpriteBmp!;
                        int y0 = row * bandH;
                        int h = row == 2 ? Height - y0 : bandH;
                        int sy = Math.Max(y0, (int)(y0 + h * 0.5f - stripH * 0.5f));
                        if (full)
                        {
                            g.FillRectangle(_bandBgBrushes![row], 0, y0, Width, h);
                            string lbl = row switch
                            {
                                0 => L.T($"Тёмно-серый фон ({speedPx} px/s)", $"Dark gray band ({speedPx} px/s)", $"深灰背景 ({speedPx} px/s)"),
                                1 => L.T($"Серый 50% ({speedPx} px/s)", $"50% gray band ({speedPx} px/s)", $"50% 灰背景 ({speedPx} px/s)"),
                                _ => L.T($"Светло-серый фон ({speedPx} px/s)", $"Light gray band ({speedPx} px/s)", $"浅灰背景 ({speedPx} px/s)")
                            };
                            g.DrawString(lbl, _bandFont!, _bandLabelBrushes![row], 16f * scale, y0 + h - 26f * scale);
                        }
                        else if (clip.IntersectsWith(new Rectangle(0, sy, Width, stripH)))
                        {
                            g.FillRectangle(_bandBgBrushes![row], 0, sy, Width, stripH);
                        }
                        else
                        {
                            continue;
                        }

                        int cy = (int)Math.Round(y0 + h * 0.5f - sprite.Height * 0.5f);
                        for (float x = baseOffset - spacing; x < Width + sprite.Width; x += spacing)
                            g.DrawImageUnscaled(sprite, (int)Math.Round(x), cy);
                    }
                    break;
                }
                case ScreenTestPatternKind.UfoFrameSkipping:
                {
                    const int cols = MotionTestSprites.FrameSkipCols;
                    const int rows = MotionTestSprites.FrameSkipRows;
                    const int total = MotionTestSprites.FrameSkipTotalCells;
                    var (startX, startY, cell, gap) = ComputeFrameSkipGrid(scale);
                    float gridH = rows * cell + (rows - 1) * gap;
                    int prev = (_frameStepIndex - 1 + total) % total;

                    for (int i = 0; i < total; i++)
                    {
                        int r = i / cols;
                        int c = i % cols;
                        var rect = new RectangleF(startX + c * (cell + gap), startY + r * (cell + gap), cell, cell);
                        if (!full && !clip.IntersectsWith(Rectangle.Ceiling(rect)))
                            continue;
                        g.FillRectangle(i == _frameStepIndex ? _skipActiveBrush! : i == prev ? _skipTrailBrush! : _skipDimBrush!, rect);
                        g.DrawRectangle(_skipBorderPen!, rect.X, rect.Y, rect.Width, rect.Height);
                        g.DrawString(
                            (i + 1).ToString(),
                            _numFont!,
                            i == _frameStepIndex ? _skipNumActiveBrush! : _skipNumDimBrush!,
                            rect,
                            _centerSf!);
                    }

                    int guideY = (int)(startY + gridH + 16f * scale);
                    int guideH = Math.Max(36, (int)Math.Ceiling(44f * scale));
                    var guideRect = new Rectangle(0, guideY, Width, guideH);
                    _lastGuideRect = guideRect;
                    if (full || clip.IntersectsWith(guideRect))
                    {
                        if (!full) g.FillRectangle(_bandBgBrushes![0], guideRect);
                        string guide = L.T(
                            $"Кадр #{_frameStepIndex + 1}/{total} • Фото-тест для камеры телефона (1/10 с): на фото горящие клетки должны идти подряд без пробелов",
                            $"Frame #{_frameStepIndex + 1}/{total} • Camera photo test (1/10 s): lit cells in the photo must form an unbroken line",
                            $"帧号 #{_frameStepIndex + 1}/{total} • 手机相机实拍测试（1/10 秒）：照片中亮起方块应连续无空缺");
                        g.DrawString(guide, _guideFont!, _guideTextBrush!, guideRect, _centerSf!);
                    }
                    break;
                }
                case ScreenTestPatternKind.UfoMotionClarity:
                {
                    int speedPx = LaptopCheckupService.MotionClaritySpeedsPxPerSec[Math.Clamp(_speedIndex, 0, 2)];
                    double t = _animSw.Elapsed.TotalSeconds;
                    double pxPerSec = speedPx * scale;
                    var lanes = MotionTestSprites.GetMotionClarityLanes(_nominalHz);
                    int bandH = Math.Max(80, Height / 3);
                    for (int row = 0; row < 3; row++)
                    {
                        var tile = _motionLaneTiles[row];
                        if (tile is null) continue;
                        int y0 = row * bandH;
                        int h = row == 2 ? Height - y0 : bandH;
                        int stripY = y0 + (h - tile.Height) / 2;
                        if (full)
                        {
                            using var laneBr = new SolidBrush(row == 1 ? Color.FromArgb(28, 36, 52) : Color.FromArgb(20, 26, 38));
                            g.FillRectangle(laneBr, 0, y0, Width, h);
                            string laneLbl = row == 0
                                ? $"{lanes[row].Label} • {speedPx} px/s (1: 480 · 2: 960 · 3: 1440)"
                                : lanes[row].Label;
                            using var lbr = new SolidBrush(lanes[row].AccentColor);
                            g.DrawString(laneLbl, _bandFont!, lbr, 16f * scale, y0 + h - 26f * scale);
                        }
                        var stripRect = new Rectangle(0, stripY, Width, tile.Height);
                        if (full || clip.IntersectsWith(stripRect))
                        {
                            double offset = MotionTestSprites.ComputeCyclicOffset(t, pxPerSec, tile.Width, lanes[row].TargetFps);
                            for (int x = (int)Math.Round(offset) - tile.Width; x < Width + tile.Width; x += tile.Width)
                                g.DrawImageUnscaled(tile, x, stripY);
                        }
                    }
                    break;
                }
            }

            if (animated)
            {
                string hzPart = _nominalHz > 0 ? $" / {_nominalHz} Hz" : "";
                string fpsText = timing.fps > 0.1
                    ? $"{timing.fps:0.0} FPS{hzPart} · {timing.avgMs:0.0} ms · ±{timing.jitterMs:0.0} ms"
                    : $"— FPS{hzPart}";
                float padX = 12f * scale;
                float padY = 6f * scale;
                float boxW = Math.Max(220f * scale, g.MeasureString(fpsText, _fpsFont!).Width + padX * 2f);
                float boxH = _fpsFont!.GetHeight(g) + padY * 2f;
                var rect = new RectangleF(Width - boxW - 18f * scale, 18f * scale, boxW, boxH);
                _lastFpsRect = Rectangle.Ceiling(rect);
                if (full || clip.IntersectsWith(_lastFpsRect))
                {
                    g.FillRectangle(_fpsBgBrush!, rect);
                    g.DrawString(fpsText, _fpsFont!, _fpsFgBrush!, rect.X + padX, rect.Y + padY);
                }
            }

            if (_showHint && (full || clip.IntersectsWith(new Rectangle(0, 0, (int)(520 * scale), (int)(220 * scale)))))
            {
                string title = $"{_modeIndex + 1}/{_modes.Count} · {mode.GetTitle()}";
                string body = mode.GetInspectionHint();
                string keys = L.T(
                    "ЛКМ/Пробел — далее · ПКМ — назад · H — скрыть подсказку · Esc — выход",
                    "LMB/Space — next · RMB — back · H — hide hint · Esc — exit",
                    "左键/空格 — 下一张 · 右键 — 上一张 · H — 隐藏提示 · Esc — 退出");

                float maxCardW = Math.Min(Width - 36f * scale, 470f * scale);
                float padX = 14f * scale;
                float padY = 10f * scale;
                int wrapW = (int)Math.Max(180f, maxCardW - padX * 2f);

                var szTitle = TextRenderer.MeasureText(title, _titleFont!, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
                var szBody = TextRenderer.MeasureText(body, _bodyFont!, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
                var szKeys = TextRenderer.MeasureText(keys, _bodyFont!, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
                float boxW = Math.Min(maxCardW, Math.Max(Math.Max(szTitle.Width, szBody.Width), szKeys.Width) + padX * 2f);
                float boxH = padY * 2f + szTitle.Height + szBody.Height + szKeys.Height + 8f * scale;

                var rect = new RectangleF(18f * scale, 18f * scale, boxW, boxH);
                g.FillRectangle(_hintBgBrush!, rect);
                g.DrawRectangle(_hintBorderPen!, rect.X, rect.Y, rect.Width, rect.Height);

                int tx = (int)(rect.X + padX);
                int ty = (int)(rect.Y + padY);
                TextRenderer.DrawText(g, title, _titleFont!, new Rectangle(tx, ty, wrapW, szTitle.Height + 2), Color.FromArgb(56, 189, 248), TextFormatFlags.WordBreak);
                ty += szTitle.Height + (int)(4f * scale);
                TextRenderer.DrawText(g, body, _bodyFont!, new Rectangle(tx, ty, wrapW, szBody.Height + 2), Color.White, TextFormatFlags.WordBreak);
                ty += szBody.Height + (int)(4f * scale);
                TextRenderer.DrawText(g, keys, _bodyFont!, new Rectangle(tx, ty, wrapW, szKeys.Height + 2), Color.FromArgb(148, 163, 184), TextFormatFlags.WordBreak);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopAnimationLoop();
                DisposePatternFonts();
            }
            base.Dispose(disposing);
        }
    }

    private readonly LaptopCheckupState _state;
    private readonly Action<string>? _notify;
    private readonly bool _isTestMode;
    private readonly HashSet<Keys> _testedKeys = [];
    private readonly HashSet<Keys> _heldKeys = [];
    private readonly Dictionary<Keys, long> _lastReleaseTicks = [];
    private readonly List<Button> _stepButtons = [];
    private readonly string[] _baseStepLabels;
    private readonly string[] _stepBadges = new string[StepCount];
    private readonly Button _btnTopLeaderboard;
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 14000, InitialDelay = 300, ReshowDelay = 150, ShowAlways = true };
    private readonly Panel _stepTopRow;
    private readonly Panel _stepBar;
    private readonly StatusPillControl _activeStepPill;
    private readonly Panel _updateBanner;
    private readonly TableLayoutPanel _updateBannerTable;
    private readonly Label _lblUpdateBanner;
    private readonly Button _btnUpdateBannerAction;
    private readonly Button _btnUpdateBannerClose;
    private bool _updateBannerDismissed;
    private ApplicationUpdate? _bannerUpdate;
    private ApplicationUpdate? _pendingBannerUpdate;
    private CancellationTokenSource? _updateCheckCts;
    private CancellationTokenSource? _bannerUpdateCts;
    private bool _bannerUpdateInProgress;
    private readonly Panel _contentHost;
    private bool _inSyncStepTopRow;

    private void SetTip(Control c, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            ThemePalette.SetToolTip(_toolTip, c, text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _resizeDebounceTimer?.Stop();
            _resizeDebounceTimer?.Dispose();
            _resizeDebounceTimer = null;
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool _isInitialScanning;
    private int _stepIndex;
    private ThermalTestModeTab _thermalTab = ThermalTestModeTab.Performance;
    private BenchmarkRunMode _selectedBenchmarkMode = BenchmarkRunMode.ComboSequential;
    private bool? _hasDiscreteGpuOverrideForTest;
    private bool? _dgpuDisabledOverrideForTest;
    private ThermalChartMode _thermalChartMode = ThermalChartMode.Temperatures;
    private readonly Dictionary<string, bool> _chartSeriesState = new(StringComparer.Ordinal)
    {
        ["cpu_temp"] = true,
        ["gpu_temp"] = true,
        ["limit_95"] = true,
        ["cpu_w"] = true,
        ["gpu_w"] = true,
        ["cpu_ghz"] = true,
        ["cpu_perf"] = true,
        ["gpu_perf"] = true,
        ["plateau"] = true,
        ["fan1"] = true,
        ["fan2"] = true
    };
    private bool _overheatAutoStopEnabled = LaptopCheckupService.DefaultOverheatAutoStopEnabled;
    private int _step5SubTabIndex;
    private bool _handlingContentResize;
    private bool _isUserResizing;
    private System.Windows.Forms.Timer? _resizeDebounceTimer;
    private int _lastSyncedInnerW;
    private Action<int>? _syncThermalResponsiveWidths;
    private Action? _refreshStep5SnapshotUi;
    private ThermalBaselineStore? _baselineStoreOverrideForTest;
    private IReadOnlyList<BenchmarkHistoryEntry>? _historyEntriesOverrideForTest;
    private string? _cachedPassiveDisplayOutput;
    private KeyboardCheckCanvas? _kbCanvas;
    private TouchpadTestPanel? _tpPanel;
    private bool _showNumpad = true;
    private bool _coreAutoProbesTriggered;
    private CancellationTokenSource? _coreAutoProbeCts;
    private Label? _lblKbCount;
    private Label? _lblChatterWarn;

    private System.Windows.Forms.Timer? _micTimer;
    private ProgressBar? _micLevelBar;
    private Label? _lblMicPeak;
    private IAudioMeterInformation? _micMeter;
    private CoreAudio.IMMDevice? _micDevice;
    private CoreAudio.IMMDeviceEnumerator? _micEnumerator;
    private CancellationTokenSource? _micLoopCts;

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevTypVolume = 0x00000002;
    private const int DbtDevTypDeviceInterface = 0x00000005;
    private static readonly Guid GuidDevInterfaceUsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_HDR
    {
        public uint dbch_size;
        public uint dbch_devicetype;
        public uint dbch_reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_VOLUME
    {
        public uint dbcv_size;
        public uint dbcv_devicetype;
        public uint dbcv_reserved;
        public uint dbcv_unitmask;
        public ushort dbcv_flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public uint dbcc_size;
        public uint dbcc_devicetype;
        public uint dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr notificationFilter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    private IntPtr _usbNotifyHandle;
    private long _lastUsbArrivalTick;
    private Label? _lblUsbDetector;

    private CancellationTokenSource? _loadCts;
    private bool _loadRunning;
    private byte? _pendingRestorePowerModeCode;
    private bool _pendingRestoreHunter3Mode;
    private GpuController.CpuBenchmarkPowerSnapshot? _pendingRestoreCpuSnapshot;
    private readonly Lock _audioLock = new();
    private int _audioPlayGen;
    private SoundPlayer? _activePlayer;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_isTestMode || _usbNotifyHandle != IntPtr.Zero)
            return;
        try
        {
            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = (uint)Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = DbtDevTypDeviceInterface,
                dbcc_classguid = GuidDevInterfaceUsbDevice
            };
            IntPtr ptr = Marshal.AllocHGlobal((int)filter.dbcc_size);
            try
            {
                Marshal.StructureToPtr(filter, ptr, false);
                _usbNotifyHandle = RegisterDeviceNotification(Handle, ptr, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_usbNotifyHandle != IntPtr.Zero)
        {
            try { UnregisterDeviceNotification(_usbNotifyHandle); } catch { }
            _usbNotifyHandle = IntPtr.Zero;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (!_isTestMode && m.Msg == WmDeviceChange)
        {
            int evt = m.WParam.ToInt32();
            if (evt == DbtDeviceArrival && m.LParam != IntPtr.Zero)
            {
                HandleUsbArrival(m.LParam);
            }
            else if (evt == DbtDeviceRemoveComplete)
            {
                if (_lblUsbDetector is { IsDisposed: false } lbl)
                {
                    lbl.Text = FormatUsbDetectorText(isRemovedNotice: true);
                    lbl.Tag = _state.UsbDetectionsCount > 0 ? "accent" : "muted";
                    ThemePalette.Apply(lbl);
                }
            }
        }
        base.WndProc(ref m);
    }

    private void HandleUsbArrival(IntPtr lParam)
    {
        try
        {
            var hdr = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
            string label = L.T("USB-устройство", "USB device", "USB 设备");
            if (hdr.dbch_devicetype == DbtDevTypVolume)
            {
                var vol = Marshal.PtrToStructure<DEV_BROADCAST_VOLUME>(lParam);
                string letters = DecodeDriveLetters(vol.dbcv_unitmask);
                label = string.IsNullOrEmpty(letters)
                    ? L.T("USB-накопитель", "USB drive", "U 盘")
                    : L.T($"USB-накопитель ({letters})", $"USB drive ({letters})", $"U 盘 ({letters})");
            }
            else if (hdr.dbch_devicetype != DbtDevTypDeviceInterface)
            {
                return;
            }

            long now = Environment.TickCount64;
            if (hdr.dbch_devicetype == DbtDevTypVolume || now - _lastUsbArrivalTick >= 800)
            {
                if (now - _lastUsbArrivalTick >= 800)
                    _state.UsbDetectionsCount++;
                _lastUsbArrivalTick = now;
                _state.LastUsbEventText = label;

                if (_lblUsbDetector is { IsDisposed: false } lbl)
                {
                    lbl.Text = FormatUsbDetectorText(isRemovedNotice: false);
                    lbl.Tag = "accent";
                    ThemePalette.Apply(lbl);
                }
            }
        }
        catch { }
    }

    private static string DecodeDriveLetters(uint unitMask)
    {
        var list = new List<string>(2);
        for (int i = 0; i < 26; i++)
        {
            if ((unitMask & (1u << i)) != 0)
                list.Add($"{(char)('A' + i)}:");
        }
        return string.Join(", ", list);
    }

    private string FormatUsbDetectorText(bool isRemovedNotice)
    {
        if (_state.UsbDetectionsCount <= 0)
        {
            return L.T(
                "🔌 Детектор портов: подключите флешку или USB-устройство в любой порт для проверки.",
                "🔌 Port detector: plug a flash drive or USB device into any port to verify.",
                "🔌 接口检测：将 U 盘或 USB 设备插入任意接口即可自动确认。");
        }

        string last = string.IsNullOrWhiteSpace(_state.LastUsbEventText)
            ? L.T("USB-устройство", "USB device", "USB 设备")
            : _state.LastUsbEventText;
        return isRemovedNotice
            ? L.T(
                $"🔌 Устройство отключено • проверено подключений: {_state.UsbDetectionsCount}",
                $"🔌 Device removed • verified plug-ins: {_state.UsbDetectionsCount}",
                $"🔌 设备已拔出 • 已验证插入次数：{_state.UsbDetectionsCount}")
            : L.T(
                $"🔌 Устройство обнаружено: {last} • проверено подключений: {_state.UsbDetectionsCount}",
                $"🔌 Device detected: {last} • verified plug-ins: {_state.UsbDetectionsCount}",
                $"🔌 检测到设备：{last} • 已验证插入次数：{_state.UsbDetectionsCount}");
    }

    internal static Form BuildDialogForTest(
        int initialStep = 0,
        bool seedStep5Results = true,
        ThermalTestModeTab thermalTab = ThermalTestModeTab.Performance,
        BenchmarkRunMode? runMode = null,
        bool? hasDiscreteGpuOverride = null,
        ThermalBaselineStore? baselineStoreOverride = null,
        bool? dgpuDisabledOverride = null,
        IReadOnlyList<BenchmarkHistoryEntry>? historyEntriesOverride = null)
    {
        var form = new LaptopCheckupWizardForm(LaptopCheckupService.CreateSyntheticSnapshotForTest(), notify: null, initialStep, isTestMode: true, initialScanning: false);
        form._thermalTab = thermalTab;
        if (runMode.HasValue)
            form._selectedBenchmarkMode = runMode.Value;
        form._hasDiscreteGpuOverrideForTest = hasDiscreteGpuOverride;
        form._dgpuDisabledOverrideForTest = dgpuDisabledOverride;
        form._baselineStoreOverrideForTest = baselineStoreOverride;
        form._historyEntriesOverrideForTest = historyEntriesOverride;
        if (initialStep == 0 || initialStep >= 4)
            form._state.SsdSpeedResult = new SsdSpeedTestResult(1840.5, 64, 0.04, false, false, null, IsNvmeDrive: true);
        if (initialStep >= 5 || (initialStep == 4 && seedStep5Results))
        {
            form._state.RamTestResult = new RamQuickTestResult(256, 0, 18.4, 0.7, true);
            form._state.UsbDetectionsCount = 2;
            form._state.LastUsbEventText = "USB drive (E:)";
            var synthCpu = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                PowerModeLabel = "Smart",
                OnAcPower = false,
                AvgBatteryDischargeWatts = 34.2,
                PeakBatteryDischargeWatts = 41.5,
                BatteryDeltaPercent = -5,
                BatteryDropWarning = true,
                InitialCpuTempC = 42,
                InitialGpuTempC = 39,
                CoolingScore = 84,
                ComboScore = 11045,
                WarmupDurationSeconds = 5,
                GpuOcEnabled = true,
                GpuCoreOffsetMhz = 120,
                GpuMemOffsetMhz = 300,
                CpuSingleScore = 1580,
                CpuMultiScore = 14200,
                CpuScore = 11045,
                Samples =
                [
                    new ThermalSamplePoint(1, false, 44, 28, 2.8, 70, 1800, 1750, 32, 38, -28, 120, IsWarmup: true),
                    new ThermalSamplePoint(5, false, 64, 52, 3.6, 98, 2600, 2500, 50, 40, -34, 195, IsWarmup: true),
                    new ThermalSamplePoint(10, false, 78, 56, 3.5, 98, 3200, 3100, 65, 42, -35, 210, IsWarmup: false),
                    new ThermalSamplePoint(15, false, 79, 54, 3.4, 98, 3300, 3200, 68, 43, -34, 206, IsWarmup: false),
                    new ThermalSamplePoint(20, true, 62, 12, 1.8, 12, 2200, 2100, 38, 42, -10, 0, IsWarmup: false)
                ]
            };
            var baseCpu = new ThermalBaselineRecord(
                DateTime.UtcNow.AddDays(-60), "Sample Laptop Pro", 120, 44, 72, 40, 3200, 3100, true,
                LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 1850, PowerModeLabel: "HUNTER",
                InitialCpuTempC: 40, CoolingScore: 91, WarmupDurationSeconds: 60);
            var baseGpu = new ThermalBaselineRecord(
                DateTime.UtcNow.AddDays(-60), "Sample Laptop Pro", 120, 44, 65, 40, 3200, 3100, true,
                LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 1200, PowerModeLabel: "HUNTER", PeakGpuTempC: 70, GpuTgpPercent: 92.0,
                InitialCpuTempC: 40, CoolingScore: 89, WarmupDurationSeconds: 60, GpuOcEnabled: false,
                VramAllocatedMb: 4096, VramErrorCount: 0, BenchVersion: LaptopCheckupService.CurrentBenchVersion);
            var synthGpu = synthCpu with
            {
                LoadProfile = ThermalLoadProfile.GpuD3d11,
                PeakGpuTempC = 71,
                GpuScore = 1190,
                GpuTgpPercent = 91.0,
                PowerModeLabel = "HUNTER",
                CoolingScore = 88,
                VramAllocatedMb = 4096,
                VramErrorCount = 0,
                GpuRenderWidth = 2560,
                GpuRenderHeight = 1440,
                BenchVersion = LaptopCheckupService.CurrentBenchVersion,
                GpuTargetIsDiscrete = true
            };
            var synthComboCool = synthCpu with
            {
                LoadProfile = ThermalLoadProfile.CpuAndGpu,
                PeakCpuTempC = 83,
                PeakGpuTempC = 75,
                ComboScore = null,
                CoolingScore = 82,
                PowerModeLabel = "HUNTER",
                OnAcPower = true,
                BatteryDropWarning = false,
                GpuRenderWidth = 2560,
                GpuRenderHeight = 1440
            };

            var cpuDelta = LaptopCheckupService.EvaluateThermalDelta(baseCpu, synthCpu);
            var gpuDelta = LaptopCheckupService.EvaluateThermalDelta(baseGpu, synthGpu);
            form._state.ThermalResult = synthCpu;
            form._state.ThermalDelta = cpuDelta;
            form._state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = synthCpu;
            form._state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = synthGpu;
            form._state.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = synthComboCool;
            form._state.ThermalSlotDeltas[ThermalBaselineSlot.Cpu] = cpuDelta;
            form._state.ThermalSlotDeltas[ThermalBaselineSlot.Gpu] = gpuDelta;
            form._state.CrossThermalDiagnosis = LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuDelta, gpuDelta, null);
            form.RenderStep();
            ThemePalette.Apply(form._contentHost);
        }
        else if (initialStep == 4)
        {
            form.RenderStep();
            ThemePalette.Apply(form._contentHost);
        }
        return form;
    }

    internal static Form BuildDirectStep5DialogForTest(
        HardwareProfile hwOverride,
        string? displayOutputOverride,
        ThermalBaselineStore? baselineOverride = null,
        ThermalTestModeTab thermalTab = ThermalTestModeTab.Performance,
        BenchmarkRunMode? runMode = null)
    {
        var snap = LaptopCheckupService.CreateInitialPlaceholderSnapshot(hwOverride, () => displayOutputOverride);
        var form = new LaptopCheckupWizardForm(snap, notify: null, initialStep: 4, isTestMode: true, initialScanning: false);
        form._baselineStoreOverrideForTest = baselineOverride;
        form._thermalTab = thermalTab;
        form._hasDiscreteGpuOverrideForTest = hwOverride.HasDiscreteNvidiaGpu;
        if (runMode.HasValue)
            form._selectedBenchmarkMode = runMode.Value;
        form.RenderStep();
        ThemePalette.Apply(form._contentHost);
        return form;
    }

    internal void ShowUpdateBannerForTest(Version version)
    {
        var fake = new ApplicationUpdate(
            version,
            new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
            new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
            0L,
            null,
            AppBuildFlavor.Lite);
        _updateBannerDismissed = false;
        ShowUpdateBanner(fake);
        SyncStepTopRowLayout();
    }

    internal void PopulateSyntheticThermalStateForTest(
        ThermalLoadTestResult? cpuRun,
        ThermalLoadTestResult? gpuRun,
        ThermalLoadTestResult? comboRun,
        BenchmarkRunMode mode,
        int targetStep = 4)
    {
        _state.ThermalSlotResults.Clear();
        if (cpuRun is not null) _state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        if (gpuRun is not null) _state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        if (comboRun is not null) _state.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = comboRun;
        _state.ThermalResult = comboRun ?? gpuRun ?? cpuRun;
        _state.ComboCoolingDiagnosis = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(cpuRun, gpuRun, comboRun);
        _selectedBenchmarkMode = mode;
        _stepIndex = Math.Clamp(targetStep, 0, StepCount - 1);
        RenderStep();
        ThemePalette.Apply(this);
        ApplyAdminTileColors(this);
        UpdateStepBarBadges();
        SyncStepTopRowLayout();
        if (_stepIndex == 4)
            SyncStep5WidthsSafe();
    }

    internal void ScrollToControlForTest(string controlName)
    {
        var target = Controls.Find(controlName, true).FirstOrDefault();
        if (target is null || _contentHost.IsDisposed)
            return;
        int y = -_contentHost.AutoScrollPosition.Y;
        for (Control? cur = target; cur is not null && cur != _contentHost; cur = cur.Parent)
            y += cur.Top;
        _contentHost.AutoScrollPosition = new Point(0, Math.Max(0, y - ThemePalette.Scale(this, 24)));
        _contentHost.PerformLayout();
        _contentHost.Invalidate(true);
    }

    internal Bitmap? CaptureControlBitmapForTest(string controlName)
    {
        var target = Controls.Find(controlName, true).FirstOrDefault();
        if (target is null || target.IsDisposed || target.Width <= 0 || target.Height <= 0)
            return null;
        var bmp = new Bitmap(target.Width, target.Height);
        target.DrawToBitmap(bmp, new Rectangle(0, 0, target.Width, target.Height));
        return bmp;
    }

    internal static Form BuildCoolingDetailsDialogForTest(
        ThermalLoadTestResult tr,
        ThermalLoadTestResult? cpuRun = null,
        ThermalLoadTestResult? gpuRun = null,
        string? scope = null,
        ThermalLoadTestResult? comboRun = null,
        ComboCoolingDiagnosis? comboDiag = null)
        => BuildCoolingDetailsDialog(tr, cpuRun, gpuRun, scope, comboRun, comboDiag);

    private static Form BuildCoolingDetailsDialog(
        ThermalLoadTestResult tr,
        ThermalLoadTestResult? cpuRun = null,
        ThermalLoadTestResult? gpuRun = null,
        string? scope = null,
        ThermalLoadTestResult? comboRun = null,
        ComboCoolingDiagnosis? comboDiag = null)
    {
        bool isSplit = string.Equals(scope, "split", StringComparison.Ordinal)
            && cpuRun is { CoolingScore: not null }
            && gpuRun is { CoolingScore: not null };
        string? effectiveScope = !string.IsNullOrWhiteSpace(scope)
            ? scope
            : tr.LoadProfile switch
            {
                ThermalLoadProfile.CpuAndGpu => "combined",
                ThermalLoadProfile.GpuD3d11 => "gpu",
                ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => "cpu",
                _ => null
            };
        bool isSingleChip = effectiveScope is "cpu" or "gpu";
        string scopeLabel = LaptopCheckupService.FormatCoolingScopeLabel(effectiveScope);
        string scopeSuffix = string.IsNullOrWhiteSpace(scopeLabel) ? "" : $" ({scopeLabel})";

        var report = isSplit
            ? LaptopCheckupService.BuildSplitCoolingDetailsReport(cpuRun!, gpuRun!, comboRun, comboDiag)
            : LaptopCheckupService.BuildCoolingDetailsReport(tr);

        string headerScoreText = isSplit
            ? L.T(
                $"Оценка охлаждения: {report.Score}/100 ({scopeLabel} · CPU {cpuRun!.CoolingScore}/GPU {gpuRun!.CoolingScore})",
                $"Cooling Score: {report.Score}/100 ({scopeLabel} · CPU {cpuRun!.CoolingScore}/GPU {gpuRun!.CoolingScore})",
                $"散热评分：{report.Score}/100（{scopeLabel} · CPU {cpuRun!.CoolingScore}/GPU {gpuRun!.CoolingScore}）")
            : L.T(
                $"Оценка охлаждения: {report.Score}/100{scopeSuffix}",
                $"Cooling Score: {report.Score}/100{scopeSuffix}",
                $"散热评分：{report.Score}/100{scopeSuffix}");

        bool isDark = ThemePalette.Current.IsDark;
        Color scoreColor = isSingleChip
            ? ThemePalette.Current.MutedForeground
            : report.Score < 60
                ? (isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(220, 38, 38))
                : report.Score >= 80
                    ? (isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(22, 163, 74))
                    : (isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6));

        var dlg = new Form
        {
            Text = L.T(
                $"Подробная оценка охлаждения — {report.Score}/100{scopeSuffix}",
                $"Cooling Details — {report.Score}/100{scopeSuffix}",
                $"散热详情 — {report.Score}/100{scopeSuffix}"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScroll = true
        };
        dlg.MinimumSize = ThemePalette.ScaleSize(dlg, 420, 260);
        dlg.Padding = ThemePalette.ScalePadding(dlg, 12);

        int innerW = ThemePalette.Scale(dlg, 460);
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        var lblScore = new Label
        {
            Name = "lblCoolingDetailsScore",
            Text = headerScoreText,
            Font = ThemePalette.BoldFont,
            ForeColor = scoreColor,
            Tag = "keep-color",
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
        };
        var lblVerdict = new Label
        {
            Text = report.VerdictLabel,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };
        stack.Controls.AddRange([lblScore, lblVerdict]);

        TableLayoutPanel? tbl = null;
        if (report.Metrics.Count > 0)
        {
            tbl = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = report.Metrics.Count,
                Width = innerW,
                MinimumSize = new Size(innerW, 0),
                MaximumSize = new Size(innerW, 0),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                CellBorderStyle = TableLayoutPanelCellBorderStyle.Single,
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56f));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44f));
            var p = ThemePalette.Current;
            for (int i = 0; i < report.Metrics.Count; i++)
            {
                tbl.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var (k, v) = report.Metrics[i];
                tbl.Controls.Add(new Label
                {
                    Text = k,
                    Font = ThemePalette.SmallFont,
                    ForeColor = p.Foreground,
                    BackColor = p.Surface,
                    Tag = "keep-color",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(dlg, 5, 3, 5, 3),
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    UseMnemonic = false
                }, 0, i);
                tbl.Controls.Add(new Label
                {
                    Text = v,
                    Font = ThemePalette.SmallBoldFont,
                    ForeColor = p.Accent,
                    BackColor = p.Surface,
                    Tag = "keep-color",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(dlg, 5, 3, 5, 3),
                    Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    UseMnemonic = false
                }, 1, i);
            }
            stack.Controls.Add(tbl);
        }

        var lblPenHdr = new Label
        {
            Text = L.T("Факторы и штрафы:", "Factors & penalties:", "扣分项与说明："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 2, 0, 3)
        };
        stack.Controls.Add(lblPenHdr);
        var penLabels = new List<Label>(report.Penalties.Count);
        foreach (string pen in report.Penalties)
        {
            var penLbl = new Label
            {
                Text = "• " + pen,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 4, 0, 0, 2)
            };
            penLabels.Add(penLbl);
            stack.Controls.Add(penLbl);
        }

        var btnOk = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            DialogResult = DialogResult.OK,
            Padding = ThemePalette.ScalePadding(dlg, 14, 4, 14, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 10, 0, 0)
        };
        btnOk.Click += (_, _) => dlg.Close();
        stack.Controls.Add(btnOk);

        dlg.Controls.Add(stack);
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnOk;
        dlg.ClientSize = new Size(innerW + dlg.Padding.Horizontal, stack.PreferredSize.Height + dlg.Padding.Vertical);
        ThemePalette.Apply(dlg);
        ThemePalette.EnsureFormFitsContent(dlg);
        ThemePalette.ClampFormToWorkingArea(dlg);
        dlg.DpiChanged += (_, _) =>
        {
            int w = ThemePalette.Scale(dlg, 460);
            dlg.MinimumSize = ThemePalette.ScaleSize(dlg, 420, 260);
            dlg.Padding = ThemePalette.ScalePadding(dlg, 12);
            stack.MaximumSize = new Size(w, 0);
            lblScore.MaximumSize = new Size(w, 0);
            lblVerdict.MaximumSize = new Size(w, 0);
            if (tbl is not null)
            {
                tbl.Width = w;
                tbl.MinimumSize = new Size(w, 0);
                tbl.MaximumSize = new Size(w, 0);
            }
            lblPenHdr.MaximumSize = new Size(w, 0);
            foreach (var pl in penLabels)
                pl.MaximumSize = new Size(w, 0);
            ThemePalette.Apply(dlg);
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
        };
        return dlg;
    }

    internal static void ShowOrActivate(IWin32Window? owner = null, Action<string>? notify = null, int initialStep = 0, BenchmarkRunMode? initialMode = null)
    {
        if (_activeInstance is { IsDisposed: false, Disposing: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized)
                existing.WindowState = FormWindowState.Normal;
            bool modeChanged = false;
            if (!existing._loadRunning && initialMode.HasValue && existing._selectedBenchmarkMode != initialMode.Value)
            {
                existing._selectedBenchmarkMode = initialMode.Value;
                modeChanged = true;
            }
            if (!existing._loadRunning && initialStep >= 0 && initialStep < StepCount && existing._stepIndex != initialStep)
                existing.NavigateToStep(initialStep);
            else if (modeChanged && existing._stepIndex == 4)
            {
                existing.RenderStep();
                ThemePalette.Apply(existing._contentHost);
                ApplyAdminTileColors(existing._contentHost);
            }
            existing.Show();
            existing.BringToFront();
            existing.Activate();
            return;
        }

        var placeholder = LaptopCheckupService.CreateInitialPlaceholderSnapshot();
        var form = new LaptopCheckupWizardForm(placeholder, notify, initialStep: initialStep, isTestMode: false, initialScanning: true, initialMode: initialMode);
        _activeInstance = form;
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_activeInstance, form))
                _activeInstance = null;
            try
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                ProcessEfficiency.TrimWorkingSet();
            }
            catch { }
        };
        form.Show();
        form.Activate();
        form.BringToFront();
    }

    internal static void ShowDialog(IWin32Window? owner, Action<string>? notify = null, int initialStep = 0, BenchmarkRunMode? initialMode = null)
        => ShowOrActivate(owner, notify, initialStep, initialMode);

    private LaptopCheckupWizardForm(
        LaptopCheckupSnapshot snapshot,
        Action<string>? notify,
        int initialStep,
        bool isTestMode,
        bool initialScanning,
        BenchmarkRunMode? initialMode = null)
    {
        _state = new LaptopCheckupState(snapshot);
        _notify = notify;
        _isTestMode = isTestMode;
        _isInitialScanning = initialScanning;
        _stepIndex = Math.Clamp(initialStep, 0, StepCount - 1);
        if (initialMode.HasValue)
            _selectedBenchmarkMode = initialMode.Value;

        Text = L.T("MagicTray — Проверка ноутбука", "MagicTray — Laptop Checkup Wizard", "MagicTray — 笔记本验机向导");
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = true;
        MinimizeBox = true;
        ShowInTaskbar = true;
        KeyPreview = true;
        if (!isTestMode)
        {
            try
            {
                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
                if (File.Exists(exePath))
                    Icon = Icon.ExtractAssociatedIcon(exePath);
            }
            catch { }
        }
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = ThemePalette.ScalePadding(this, 10, 8, 10, 6);
        MinimumSize = ThemePalette.ScaleSize(this, 680, 500);
        ClientSize = ThemePalette.ScaleSize(this, 820, 680);

        _stepTopRow = new Panel
        {
            Name = "pnlWizardStepTopRow",
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = ThemePalette.Scale(this, 36),
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        _stepBar = new Panel
        {
            AutoSize = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        _baseStepLabels =
        [
            L.T("1. Узлы", "1. Core", "1. 硬件"),
            L.T("2. Экран", "2. Screen", "2. 屏幕"),
            L.T("3. Ввод", "3. Input", "3. 输入"),
            L.T("4. Аудио/Камера", "4. Audio/Cam", "4. 影音"),
            L.T("5. Бенчмарк CPU / GPU", "5. CPU / GPU Benchmark", "5. CPU / GPU 基准测试"),
            L.T("6. Отчёт", "6. Report", "6. 报告")
        ];

        for (int i = 0; i < StepCount; i++)
        {
            int idx = i;
            var btn = new Button
            {
                Text = _baseStepLabels[i],
                Font = ThemePalette.SmallFont,
                AutoSize = false,
                Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                Margin = Padding.Empty
            };
            btn.Click += (_, _) => NavigateToStep(idx);
            _stepButtons.Add(btn);
            _stepBar.Controls.Add(btn);
        }

        // Variant A: compact always-visible Leaderboard shortcut right after Step 6 ("6. Report")
        _btnTopLeaderboard = new Button
        {
            Name = "btnWizardTopLeaderboard",
            Text = L.T("🌐 Таблица ↗", "🌐 Leaderboard ↗", "🌐 榜单 ↗"),
            Font = ThemePalette.SmallFont,
            AutoSize = false,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = Padding.Empty
        };
        _btnTopLeaderboard.Click += (_, _) =>
        {
            if (!_isTestMode)
                StartupManager.LaunchNonElevated(LaptopCheckupService.LeaderboardSiteUrl);
        };
        SetTip(_btnTopLeaderboard, L.T(
            "Открыть онлайн-таблицу ноутбуков: реальные баллы, частоты, ватты и качество охлаждения разных моделей.",
            "Open the online laptop leaderboard: real-world scores, clocks, wattages, and cooling quality.",
            "打开在线笔记本榜单：对比不同机型的实测性能、频率、功耗与散热表现。"));
        _stepBar.Controls.Add(_btnTopLeaderboard);

        _activeStepPill = new StatusPillControl
        {
            Name = "pillActiveStepStatus",
            Margin = new Padding(0)
        };
        _stepTopRow.Controls.Add(_stepBar);
        _stepTopRow.Controls.Add(_activeStepPill);
        _stepTopRow.Resize += (_, _) => SyncStepTopRowLayout();

        // Compact non-blocking update banner (visible only when a newer MagicTray release is detected)
        _updateBanner = new Panel
        {
            Name = "pnlWizardUpdateBanner",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false,
            Tag = "keep-color",
            Padding = ThemePalette.ScalePadding(this, 10, 6, 10, 6),
            Margin = Padding.Empty
        };
        _updateBannerTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        _updateBannerTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _updateBannerTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _updateBannerTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _lblUpdateBanner = new Label
        {
            Name = "lblWizardUpdateBannerText",
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Tag = "keep-color",
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 3, 10, 3)
        };
        _btnUpdateBannerAction = new Button
        {
            Name = "btnWizardUpdateNow",
            Text = L.T("Обновить", "Update", "立即更新"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "primary",
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Anchor = AnchorStyles.Right,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 0)
        };
        _btnUpdateBannerAction.Click += async (_, _) => await RunBannerAppUpdateAsync().ConfigureAwait(true);
        _btnUpdateBannerClose = new Button
        {
            Name = "btnWizardUpdateDismiss",
            Text = "×",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Anchor = AnchorStyles.Right,
            Padding = ThemePalette.ScalePadding(this, 4, 1, 4, 1),
            Margin = Padding.Empty
        };
        _btnUpdateBannerClose.Click += (_, _) =>
        {
            // Cancel any in-flight banner update download so closing the banner never leaves an invisible background restart pending.
            try { _bannerUpdateCts?.Cancel(); } catch (ObjectDisposedException) { }
            _updateBannerDismissed = true;
            _pendingBannerUpdate = null;
            _updateBanner.Visible = false;
            SyncStepTopRowLayout();
        };
        _updateBannerTable.Controls.Add(_lblUpdateBanner, 0, 0);
        _updateBannerTable.Controls.Add(_btnUpdateBannerAction, 1, 0);
        _updateBannerTable.Controls.Add(_btnUpdateBannerClose, 2, 0);
        _updateBanner.Controls.Add(_updateBannerTable);

        _contentHost = new NonJumpingScrollPanel
        {
            Tag = "card",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = ThemePalette.ScalePadding(this, 12, 10, 12, 10),
            Margin = Padding.Empty
        };
        _resizeDebounceTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _resizeDebounceTimer.Tick += (_, _) =>
        {
            _resizeDebounceTimer?.Stop();
            if (!IsDisposed && !Disposing && WindowState != FormWindowState.Minimized)
                SyncStep5WidthsSafe();
        };
        ResizeBegin += (_, _) => _isUserResizing = true;
        ResizeEnd += (_, _) =>
        {
            _isUserResizing = false;
            _resizeDebounceTimer?.Stop();
            if (!IsDisposed && !Disposing && WindowState != FormWindowState.Minimized)
            {
                SyncStepTopRowLayout();
                SyncStep5WidthsSafe();
            }
        };
        SizeChanged += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized || IsDisposed || Disposing)
                return;
            SyncStepTopRowLayout();
            int nowW = GetInnerWidth();
            if (nowW == _lastSyncedInnerW)
                return;
            if (_isUserResizing && IsHandleCreated)
            {
                _resizeDebounceTimer?.Stop();
                _resizeDebounceTimer?.Start();
                return;
            }
            SyncStep5WidthsSafe();
        };

        // Pure Dock layout: _contentHost (Fill) added first, then _updateBanner (Top), then _stepTopRow (Top)
        // so _stepTopRow stays at the very top, _updateBanner sits cleanly underneath when visible, and _contentHost fills below.
        Controls.Add(_contentHost);
        Controls.Add(_updateBanner);
        Controls.Add(_stepTopRow);

        KeyDown += OnWizardKeyDown;
        KeyUp += OnWizardKeyUp;
        FormClosing += (_, _) =>
        {
            StopMicMeter();
            CancelMicLoopback();
            CancelThermalLoad();
            try { _coreAutoProbeCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _updateCheckCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _bannerUpdateCts?.Cancel(); } catch (ObjectDisposedException) { }
            RestoreThermalTestOverrides();
            StopActiveAudio();
        };

        RenderStep();
        ThemePalette.Apply(this);
        ApplyAdminTileColors(this);
        ThemePalette.ClampFormToWorkingArea(this);
        Shown += (_, _) =>
        {
            SyncStepTopRowLayout();
            if (_isInitialScanning && !_isTestMode)
                _ = LoadInitialSnapshotAsync();
            if (!_isTestMode)
                _ = CheckWizardAppUpdateAsync();
        };
        DpiChanged += (_, _) =>
        {
            SyncStepTopRowLayout();
            if (_stepIndex == 4)
                _syncThermalResponsiveWidths?.Invoke(GetInnerWidth());
            ThemePalette.Apply(this);
            ApplyAdminTileColors(this);
            ApplyUpdateBannerTheme();
            ThemePalette.EnsureFormFitsContent(this);
            SyncStepTopRowLayout();
        };
    }

    private void ApplyUpdateBannerTheme()
    {
        if (_updateBanner.IsDisposed) return;
        bool isDark = ThemePalette.Current.IsDark;
        _updateBanner.BackColor = isDark ? Color.FromArgb(46, 38, 18) : Color.FromArgb(254, 249, 195);
        _lblUpdateBanner.ForeColor = isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(133, 77, 14);
        SyncUpdateBannerLayout();
    }

    private void SyncUpdateBannerLayout()
    {
        if (_updateBanner.IsDisposed || !_updateBanner.Visible) return;
        int availW = Math.Max(ThemePalette.Scale(this, 320), ClientSize.Width - Padding.Horizontal - _updateBanner.Padding.Horizontal);
        var actSz = TextRenderer.MeasureText(_btnUpdateBannerAction.Text, _btnUpdateBannerAction.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
        var clsSz = TextRenderer.MeasureText(_btnUpdateBannerClose.Text, _btnUpdateBannerClose.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
        int btnMinH = Math.Max(ThemePalette.Scale(this, 24), actSz.Height + ThemePalette.Scale(this, 8));
        _btnUpdateBannerAction.MinimumSize = new Size(actSz.Width + ThemePalette.Scale(this, 20), btnMinH);
        _btnUpdateBannerClose.MinimumSize = new Size(Math.Max(ThemePalette.Scale(this, 26), clsSz.Width + ThemePalette.Scale(this, 12)), btnMinH);
        int btnsW = _btnUpdateBannerAction.MinimumSize.Width + _btnUpdateBannerClose.MinimumSize.Width + ThemePalette.Scale(this, 24);
        int textMaxW = Math.Max(ThemePalette.Scale(this, 180), availW - btnsW);
        if (_lblUpdateBanner.MaximumSize.Width != textMaxW)
            _lblUpdateBanner.MaximumSize = new Size(textMaxW, 0);
    }

    private void ShowUpdateBanner(ApplicationUpdate update)
    {
        if (IsDisposed || Disposing || _updateBanner.IsDisposed || _updateBannerDismissed)
            return;
        if (_loadRunning)
        {
            _pendingBannerUpdate = update;
            return;
        }
        _bannerUpdate = update;
        _pendingBannerUpdate = null;
        string ver = update.Version.ToString(3);
        _lblUpdateBanner.Text = L.T(
            $"Доступна MagicTray v{ver} — обновитесь перед тестом, чтобы результат точно приняла онлайн-таблица.",
            $"MagicTray v{ver} is available — update before testing so the Online Leaderboard accepts your result.",
            $"MagicTray v{ver} 已发布 — 建议先更新再测试，以确保在线榜单正常接收成绩。");
        _btnUpdateBannerAction.Text = L.T("Обновить", "Update", "立即更新");
        _btnUpdateBannerAction.Enabled = true;
        _updateBanner.Visible = true;
        ApplyUpdateBannerTheme();
        SyncUpdateBannerLayout();
        PerformLayout();
    }

    private async Task CheckWizardAppUpdateAsync()
    {
        if (IsDisposed || Disposing || _updateBannerDismissed)
            return;

        // Instant zero-ms display from cached background/manual check.
        if (ApplicationUpdateWatcher.Available is { } cached)
        {
            ShowUpdateBanner(cached);
            return;
        }

        // Respect SafeMode / Shift-safe startup — never touch network automatically there.
        if (SafeModeService.IsSafeMode || SafeModeService.IsShiftSafeStartup)
            return;

        var cts = new CancellationTokenSource();
        _updateCheckCts = cts;
        try
        {
            var found = await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60), cts.Token).ConfigureAwait(true);
            if (!IsDisposed && !Disposing && found is not null)
                ShowUpdateBanner(found);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            if (ReferenceEquals(_updateCheckCts, cts))
                _updateCheckCts = null;
            try { cts.Dispose(); } catch { }
        }
    }

    private async Task RunBannerAppUpdateAsync()
    {
        if (_isTestMode || _bannerUpdateInProgress || _bannerUpdate is not { } update || IsDisposed || Disposing)
            return;
        if (_loadRunning)
        {
            _notify?.Invoke(L.T("Остановите тест перед обновлением.", "Stop the running test before updating.", "请先停止当前测试再更新。"));
            return;
        }
        var cts = new CancellationTokenSource();
        _bannerUpdateCts = cts;
        _bannerUpdateInProgress = true;
        _btnUpdateBannerAction.Enabled = false;
        _btnUpdateBannerAction.Text = L.T("Загрузка…", "Downloading…", "下载中…");
        SyncUpdateBannerLayout();
        try
        {
            var svc = new ApplicationUpdateService();
            var progress = new Progress<int>(pct =>
            {
                if (!IsDisposed && !Disposing && !_btnUpdateBannerAction.IsDisposed)
                {
                    _btnUpdateBannerAction.Text = pct > 0 ? $"{pct}%" : L.T("Загрузка…", "Downloading…", "下载中…");
                    SyncUpdateBannerLayout();
                }
            });
            await svc.DownloadAndRestartAsync(update, progress, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && !Disposing && !_btnUpdateBannerAction.IsDisposed)
            {
                _btnUpdateBannerAction.Enabled = true;
                _btnUpdateBannerAction.Text = L.T("Обновить", "Update", "立即更新");
                SyncUpdateBannerLayout();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Wizard banner update download failed", ex);
            if (!IsDisposed && !Disposing && !_btnUpdateBannerAction.IsDisposed)
            {
                _btnUpdateBannerAction.Enabled = true;
                _btnUpdateBannerAction.Text = L.T("Обновить", "Update", "立即更新");
                SyncUpdateBannerLayout();
                _notify?.Invoke(L.T("Не удалось скачать обновление — попробуйте в «Обновления и драйверы».", "Could not download update — try Updates & Drivers.", "无法下载更新 — 请在“更新与驱动”中重试。"));
            }
        }
        finally
        {
            _bannerUpdateInProgress = false;
            if (ReferenceEquals(_bannerUpdateCts, cts))
                _bannerUpdateCts = null;
            try { cts.Dispose(); } catch { }
        }
    }

    private async Task LoadInitialSnapshotAsync()
    {
        try
        {
            var snap = await LaptopCheckupService.CaptureSystemSnapshotAsync().ConfigureAwait(true);
            if (IsDisposed || Disposing)
                return;
            _state.Snapshot = snap;
            _isInitialScanning = false;
            UpdateStepBarBadges();
            if (_stepIndex == 4 && !_loadRunning && _refreshStep5SnapshotUi is not null)
            {
                _refreshStep5SnapshotUi();
            }
            else if (_stepIndex == 0 || _stepIndex == 3 || _stepIndex == 5)
            {
                RenderStep();
                ThemePalette.EnsureFormFitsContent(this);
            }
        }
        catch
        {
            _isInitialScanning = false;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_stepIndex == 2 && ActiveControl is not TextBoxBase)
        {
            Keys code = keyData & Keys.KeyCode;
            bool isExtended = (msg.LParam.ToInt64() & 0x01000000L) != 0;
            if (code == Keys.Return && isExtended)
            {
                RegisterKeyDown(Keys.Separator); // NumPad Enter
                return true;
            }
            if (code is Keys.Escape or Keys.Tab or Keys.Enter or Keys.Space
                or Keys.Up or Keys.Down or Keys.Left or Keys.Right
                or Keys.F10 or Keys.Menu or Keys.LMenu or Keys.RMenu
                or Keys.NumLock or Keys.Divide or Keys.Multiply or Keys.Subtract or Keys.Add or Keys.Decimal
                or Keys.NumPad0 or Keys.NumPad1 or Keys.NumPad2 or Keys.NumPad3 or Keys.NumPad4
                or Keys.NumPad5 or Keys.NumPad6 or Keys.NumPad7 or Keys.NumPad8 or Keys.NumPad9)
            {
                RegisterKeyDown(NormalizeDetailedKey(code));
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static Keys NormalizeDetailedKey(Keys code) => code switch
    {
        Keys.ShiftKey => (GetKeyState(0xA1) & 0x8000) != 0 ? Keys.RShiftKey : Keys.LShiftKey,
        Keys.ControlKey => (GetKeyState(0xA3) & 0x8000) != 0 ? Keys.RControlKey : Keys.LControlKey,
        Keys.Menu => (GetKeyState(0xA5) & 0x8000) != 0 ? Keys.RMenu : Keys.LMenu,
        Keys.Snapshot => Keys.PrintScreen,
        _ => code
    };

    private void RegisterKeyDown(Keys norm)
    {
        bool newlyHeld = _heldKeys.Add(norm);
        if (newlyHeld && _lastReleaseTicks.TryGetValue(norm, out long relTick))
        {
            long deltaMs = Environment.TickCount64 - relTick;
            if (deltaMs is >= 0 and < 35)
            {
                _state.KeyChatterWarning = L.T(
                    $"возможный дребезг {norm} ({deltaMs} мс)",
                    $"possible chatter on {norm} ({deltaMs} ms)",
                    $"检测到连击抖动 {norm}（{deltaMs} ms）");
                if (_lblChatterWarn is { IsDisposed: false })
                {
                    _lblChatterWarn.Text = $"⚠ {_state.KeyChatterWarning}";
                    _lblChatterWarn.Visible = true;
                }
            }
        }

        if (_testedKeys.Add(norm))
        {
            _state.TestedKeysCount = _testedKeys.Count;
            if (_state.KeyboardOutcome == CheckStepOutcome.NotTested && _testedKeys.Count >= 5)
                _state.KeyboardOutcome = CheckStepOutcome.Passed;
            if (_lblKbCount is { IsDisposed: false })
                _lblKbCount.Text = L.T($"Нажато уникальных клавиш: {_testedKeys.Count}", $"Unique keys tested: {_testedKeys.Count}", $"已测试按键数：{_testedKeys.Count}");
            UpdateStepBarBadges();
        }
        _kbCanvas?.Invalidate();
    }

    private void OnWizardKeyDown(object? sender, KeyEventArgs e)
    {
        if (_stepIndex == 2)
        {
            if (ActiveControl is TextBoxBase)
                return;
            RegisterKeyDown(NormalizeDetailedKey(e.KeyCode));
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift && ActiveControl is not ComboBox)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            Close();
            return;
        }

        if (e.Alt && !e.Control && e.KeyCode == Keys.Left && _stepIndex > 0)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            NavigateToStep(_stepIndex - 1);
            return;
        }

        if (e.Alt && !e.Control && e.KeyCode == Keys.Right && _stepIndex < StepCount - 1)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            NavigateToStep(_stepIndex + 1);
            return;
        }

        if (e.Control && !e.Alt && e.KeyCode == Keys.Tab)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            int next = (_stepIndex + (e.Shift ? StepCount - 1 : 1)) % StepCount;
            NavigateToStep(next);
        }
    }

    private void OnWizardKeyUp(object? sender, KeyEventArgs e)
    {
        if (_stepIndex != 2)
            return;
        Keys norm = NormalizeDetailedKey(e.KeyCode);
        if (_heldKeys.Remove(norm))
            _lastReleaseTicks[norm] = Environment.TickCount64;
        if (e.KeyCode == Keys.ShiftKey) { _heldKeys.Remove(Keys.LShiftKey); _heldKeys.Remove(Keys.RShiftKey); }
        if (e.KeyCode == Keys.ControlKey) { _heldKeys.Remove(Keys.LControlKey); _heldKeys.Remove(Keys.RControlKey); }
        if (e.KeyCode == Keys.Menu) { _heldKeys.Remove(Keys.LMenu); _heldKeys.Remove(Keys.RMenu); }
        if (e.KeyCode == Keys.Return) { _heldKeys.Remove(Keys.Enter); _heldKeys.Remove(Keys.Separator); }
        _kbCanvas?.Invalidate();
    }

    private void UpdateStepBarBadges()
    {
        var evals = LaptopCheckupService.EvaluateAllStepTabs(_state, _isInitialScanning);
        for (int i = 0; i < _stepButtons.Count && i < evals.Count; i++)
        {
            var ev = evals[i];
            _stepBadges[i] = ev.Level switch
            {
                StepBadgeLevel.Normal => " ✓",
                StepBadgeLevel.Warning => " ⚠",
                StepBadgeLevel.Risk => " ✕",
                _ => ""
            };
            string tipScore = string.IsNullOrWhiteSpace(ev.ScoreText) ? "" : $" ({ev.ScoreText})";
            SetTip(_stepButtons[i], $"{_baseStepLabels[i]} — {ev.StatusText}{tipScore} — {ev.TooltipText}");
        }

        if (_stepIndex >= 0 && _stepIndex < evals.Count)
        {
            var cur = evals[_stepIndex];
            _activeStepPill.SetState(cur.Level, cur.ScoreText);
            SetTip(_activeStepPill, cur.TooltipText);
        }
        SyncStepTopRowLayout();
    }

    private void SyncStepTopRowLayout()
    {
        if (_inSyncStepTopRow || _stepTopRow.IsDisposed || _stepBar.IsDisposed || _activeStepPill.IsDisposed || _btnTopLeaderboard.IsDisposed)
            return;
        _inSyncStepTopRow = true;
        try
        {
            SyncUpdateBannerLayout();
            int fallbackW = Math.Max(ThemePalette.Scale(this, 560), ClientSize.Width - Padding.Horizontal);
            int totalW = _stepTopRow.ClientSize.Width > 40 ? _stepTopRow.ClientSize.Width : fallbackW;
            int pillGap = ThemePalette.Scale(this, 8);
            var pillPref = _activeStepPill.PreferredSize;
            int pillW = Math.Max(pillPref.Width, ThemePalette.Scale(this, 52));
            int pillH = Math.Max(pillPref.Height, ThemePalette.Scale(this, 24));
            int availW = Math.Max(ThemePalette.Scale(this, 220), totalW - pillW - pillGap);

            var fullPad = ThemePalette.ScalePadding(this, 8, 3, 8, 3);
            var compactPad = ThemePalette.ScalePadding(this, 6, 3, 6, 3);
            int btnGap = ThemePalette.Scale(this, 4);
            int lbExtraGap = ThemePalette.Scale(this, 4);
            int chromePadW = ThemePalette.Scale(this, 10);
            int textH = TextRenderer.MeasureText("1. Узлы ✓", ThemePalette.SmallBoldFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Height;
            int btnH = Math.Max(ThemePalette.Scale(this, 28), textH + fullPad.Vertical + ThemePalette.Scale(this, 6));
            int rowH = Math.Max(btnH, pillH);
            int bottomGap = ThemePalette.Scale(this, 6);

            string lbFullText = L.T("🌐 Таблица ↗", "🌐 Leaderboard ↗", "🌐 榜单 ↗");
            const string lbCompactText = "🌐";

            int MeasureButtonW(string txt, Font font, Padding pad)
                => TextRenderer.MeasureText(txt, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine).Width + pad.Horizontal + chromePadW;

            var fullTexts = new string[_stepButtons.Count];
            var compactTexts = new string[_stepButtons.Count];
            var fullWs = new int[_stepButtons.Count];
            var compactWs = new int[_stepButtons.Count];
            int fullSum = 0;
            int compactSum = 0;
            for (int i = 0; i < _stepButtons.Count; i++)
            {
                var font = i == _stepIndex ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
                string badge = _stepBadges[i] ?? "";
                fullTexts[i] = _baseStepLabels[i] + badge;
                compactTexts[i] = $"{i + 1}{badge}";
                fullWs[i] = MeasureButtonW(fullTexts[i], font, fullPad);
                compactWs[i] = Math.Max(ThemePalette.Scale(this, 32), MeasureButtonW(compactTexts[i], font, compactPad));
                fullSum += fullWs[i] + btnGap;
                compactSum += compactWs[i] + btnGap;
            }
            int lbFullW = MeasureButtonW(lbFullText, ThemePalette.SmallFont, fullPad);
            int lbCompactW = Math.Max(ThemePalette.Scale(this, 34), MeasureButtonW(lbCompactText, ThemePalette.SmallFont, compactPad));

            // 3 responsive single-row tiers (never wraps to a 2nd row):
            // 0 = full labels on all tabs + "🌐 Таблица ↗"
            // 1 = active tab full label + inactive tabs numeric ("1 ✓", "2", ...) + "🌐"
            // 2 = all tabs numeric ("1 ✓", "2", ...) + "🌐"
            int tier0W = fullSum + lbExtraGap + lbFullW;
            int tier1W = (_stepIndex >= 0 && _stepIndex < _stepButtons.Count)
                ? compactSum - compactWs[_stepIndex] + fullWs[_stepIndex] + lbExtraGap + lbCompactW
                : compactSum + lbExtraGap + lbCompactW;
            int mode = tier0W <= availW ? 0 : (tier1W <= availW ? 1 : 2);

            _stepBar.SuspendLayout();
            try
            {
                int x = 0;
                int btnY = Math.Max(0, (rowH - btnH) / 2);
                for (int i = 0; i < _stepButtons.Count; i++)
                {
                    var btn = _stepButtons[i];
                    bool showFull = mode == 0 || (mode == 1 && i == _stepIndex);
                    string targetTxt = showFull ? fullTexts[i] : compactTexts[i];
                    var targetPad = showFull ? fullPad : compactPad;
                    int w = showFull ? fullWs[i] : compactWs[i];

                    if (btn.MinimumSize != Size.Empty) btn.MinimumSize = Size.Empty;
                    if (btn.Text != targetTxt) btn.Text = targetTxt;
                    if (btn.Padding != targetPad) btn.Padding = targetPad;
                    btn.SetBounds(x, btnY, w, btnH);
                    x += w + btnGap;
                }

                x += lbExtraGap;
                bool lbFull = mode == 0;
                string lbTxt = lbFull ? lbFullText : lbCompactText;
                var lbPad = lbFull ? fullPad : compactPad;
                int lbW = lbFull ? lbFullW : lbCompactW;
                if (_btnTopLeaderboard.MinimumSize != Size.Empty) _btnTopLeaderboard.MinimumSize = Size.Empty;
                if (_btnTopLeaderboard.Text != lbTxt) _btnTopLeaderboard.Text = lbTxt;
                if (_btnTopLeaderboard.Padding != lbPad) _btnTopLeaderboard.Padding = lbPad;
                _btnTopLeaderboard.SetBounds(x, btnY, lbW, btnH);
            }
            finally
            {
                _stepBar.ResumeLayout(false);
            }

            _stepBar.SetBounds(0, 0, availW, rowH);
            int pillY = Math.Max(0, (rowH - pillH) / 2);
            _activeStepPill.SetBounds(Math.Max(0, totalW - pillW), pillY, pillW, pillH);

            int targetTopRowH = rowH + bottomGap;
            if (_stepTopRow.Height != targetTopRowH)
                _stepTopRow.Height = targetTopRowH;
        }
        finally
        {
            _inSyncStepTopRow = false;
        }
    }

    private void NavigateToStep(int next)
    {
        int clamped = Math.Clamp(next, 0, StepCount - 1);
        if (clamped == _stepIndex)
            return;

        StopMicMeter();
        CancelMicLoopback();
        CancelThermalLoad();
        StopActiveAudio();
        _heldKeys.Clear();
        _stepIndex = clamped;
        RenderStep();
        ThemePalette.EnsureFormFitsContent(this);
    }

    private void RenderStep()
    {
        UpdateStepBarBadges();
        for (int i = 0; i < _stepButtons.Count; i++)
        {
            string? wantTag = i == _stepIndex ? "primary" : null;
            var wantFont = i == _stepIndex ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
            if (!Equals(_stepButtons[i].Tag, wantTag) || !ReferenceEquals(_stepButtons[i].Font, wantFont))
            {
                _stepButtons[i].Tag = wantTag;
                _stepButtons[i].Font = wantFont;
                ThemePalette.Apply(_stepButtons[i]);
            }
        }
        SyncStepTopRowLayout();

        bool freezeHost = _contentHost.IsHandleCreated && !_contentHost.IsDisposed;
        if (freezeHost)
            _ = SendMessage(_contentHost.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        _contentHost.SuspendLayout();
        try
        {
            for (int i = _contentHost.Controls.Count - 1; i >= 0; i--)
            {
                var c = _contentHost.Controls[i];
                _contentHost.Controls.RemoveAt(i);
                c.Dispose();
            }
            _kbCanvas = null;
            _lblKbCount = null;
            _lblChatterWarn = null;
            _micLevelBar = null;
            _lblMicPeak = null;
            _lblUsbDetector = null;
            _syncThermalResponsiveWidths = null;
            _refreshStep5SnapshotUi = null;

            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0)
            };

            flow.SuspendLayout();
            try
            {
                switch (_stepIndex)
                {
                    case 0: BuildStepCore(flow); break;
                    case 1: BuildStepScreen(flow); break;
                    case 2: BuildStepKeyboard(flow); break;
                    case 3: BuildStepMedia(flow); break;
                    case 4: BuildStepThermal(flow); break;
                    default: BuildStepReport(flow); break;
                }

                // Theme detached subtree BEFORE attaching to live _contentHost so controls have 0 HWNDs
                // and FlatStyle/BorderStyle changes never trigger RecreateHandle() or layout storms.
                ThemePalette.Apply(flow);
                ApplyAdminTileColors(flow);
            }
            finally
            {
                flow.ResumeLayout(false);
            }

            _contentHost.Controls.Add(flow);
        }
        finally
        {
            _contentHost.ResumeLayout(true);
            if (freezeHost && !_contentHost.IsDisposed && _contentHost.IsHandleCreated)
            {
                _ = SendMessage(_contentHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                _contentHost.Invalidate(true);
            }
        }
    }

    private void SyncStep5WidthsSafe()
    {
        if (_handlingContentResize || IsDisposed || Disposing || WindowState == FormWindowState.Minimized || _syncThermalResponsiveWidths is null)
            return;
        int innerW = GetInnerWidth();
        if (innerW == _lastSyncedInnerW)
            return;
        _handlingContentResize = true;
        bool freezeRedraw = _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated;
        if (freezeRedraw)
            _ = SendMessage(_contentHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            _lastSyncedInnerW = innerW;
            _syncThermalResponsiveWidths(innerW);
        }
        finally
        {
            _handlingContentResize = false;
            if (freezeRedraw && _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated)
            {
                _ = SendMessage(_contentHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                _contentHost.Invalidate(true);
            }
        }
    }

    private int GetInnerWidth()
    {
        int fallback = ThemePalette.Scale(this, 760);
        if (_contentHost is null || _contentHost.IsDisposed || _contentHost.Width <= 0)
            return fallback;
        // Use outer Width (not ClientSize.Width) so toggling the vertical scrollbar never causes a 17–34px width jump.
        int usable = _contentHost.Width
            - _contentHost.Padding.Horizontal
            - SystemInformation.VerticalScrollBarWidth
            - ThemePalette.Scale(this, 14);
        // Never force cards wider than the actual content host (e.g. narrow window at 200% DPI).
        return Math.Max(220, usable);
    }

    private Control BuildAdminSensorsTile()
    {
        if (IsEffectiveAdmin())
        {
            var badge = new Label
            {
                Name = "lblAdminSensorsFullAccess",
                Text = L.T("✓ Датчики: полный доступ", "✓ Sensors: full access", "✓ 传感器：完整权限"),
                Font = ThemePalette.SmallBoldFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 9, 4, 9, 4),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 3),
                Cursor = Cursors.Default,
                BorderStyle = BorderStyle.FixedSingle
            };
            bool isDark = ThemePalette.Current.IsDark;
            badge.BackColor = isDark ? Color.FromArgb(20, 83, 45) : Color.FromArgb(220, 252, 231);
            badge.ForeColor = isDark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(22, 101, 52);
            SetTip(badge, L.T(
                "Все датчики SMART и вентиляторов доступны.",
                "All SMART and fan sensors are accessible.",
                "已获得全部 SMART 与风扇传感器访问权限。"));
            return badge;
        }

        var btn = new Button
        {
            Name = "btnAdminSensorsTile",
            Text = L.T("🛡 Датчики (Админ) — перезапуск", "🛡 Sensors (Admin) — restart", "🛡 传感器（管理员）— 重启"),
            Font = ThemePalette.SmallBoldFont,
            Tag = "warning",
            AutoSize = true,
            Enabled = !_loadRunning && !BenchmarkGuard.IsActive,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 3)
        };
        SetTip(btn, L.T(
            "Перезапустит MagicTray от имени администратора для чтения защищённых датчиков Windows:\n• Температура процессора (CPU) и обороты кулеров (RPM)\n• Ресурс, износ и объём записи SSD (S.M.A.R.T.)\n• Журнал критических сбоев и синих экранов за 30 дней\n(Недоступно во время идущего теста.)",
            "Restarts MagicTray as Administrator to unlock protected Windows sensors:\n• CPU temperature and fan speeds (RPM)\n• SSD health, wear level and total writes (S.M.A.R.T.)\n• 30-day critical crash and BSOD history\n(Disabled while a test is running.)",
            "以管理员身份重启 MagicTray，解锁受保护的 Windows 硬件传感器：\n• CPU 温度与风扇转速 (RPM)\n• SSD 健康度、损耗与写入量 (S.M.A.R.T.)\n• 近 30 天严重崩溃与蓝屏记录\n（测试运行期间不可用。）"));
        btn.Click += (_, _) =>
        {
            if (_isTestMode || _loadRunning || BenchmarkGuard.IsActive) return;
            try
            {
                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
                Process.Start(new ProcessStartInfo(exePath, BuildRestartElevatedArgsForStep(Environment.ProcessId, _stepIndex))
                {
                    UseShellExecute = true,
                    Verb = "runas"
                });
                Close();
                Application.Exit();
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                _notify?.Invoke(L.T("Перезапуск от администратора отменён.", "Administrator restart cancelled.", "已取消管理员重启。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("LaptopCheckupWizardForm elevate restart failed", ex);
                _notify?.Invoke(ex.Message);
            }
        };
        _adminRestartButtons.Add(btn);
        return btn;
    }

    private readonly List<Button> _adminRestartButtons = [];
    private bool _skipTuningWarningThisSession;

    private void RestartElevatedOnCurrentStep()
    {
        if (_isTestMode || _loadRunning || BenchmarkGuard.IsActive) return;
        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
            Process.Start(new ProcessStartInfo(exePath, BuildRestartElevatedArgsForStep(Environment.ProcessId, _stepIndex))
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
            Application.Exit();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _notify?.Invoke(L.T("Перезапуск от администратора отменён.", "Administrator restart cancelled.", "已取消管理员重启。"));
        }
        catch (Exception ex)
        {
            AppLog.Error("LaptopCheckupWizardForm elevate restart failed", ex);
            _notify?.Invoke(ex.Message);
        }
    }

    private bool ConfirmPreRunTuningWarning(IReadOnlyList<string> tuningItems, bool missingAdmin)
    {
        if (_isTestMode || _skipTuningWarningThisSession || (tuningItems.Count == 0 && !missingAdmin))
            return true;

        using var dlg = new Form
        {
            Name = "PreRunTuningWarningDialog",
            Text = L.T(
                "Проверка условий перед стартом теста",
                "Pre-Run Benchmark Check",
                "开始测试前检查"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        int innerW = ThemePalette.Scale(dlg, 480);
        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(dlg, 16, 14, 16, 14)
        };

        if (missingAdmin)
        {
            root.Controls.Add(new Label
            {
                Text = L.T(
                    "🛡 Программа запущена без прав администратора:",
                    "🛡 MagicTray is running without administrator rights:",
                    "🛡 当前未以管理员权限运行 MagicTray："),
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
            });
            root.Controls.Add(new Label
            {
                Text = L.T(
                    "• Часть защищённых датчиков Windows будет недоступна (температура CPU и обороты кулеров RPM).\n• Вы можете перезапустить MagicTray от администратора прямо сейчас или продолжить без этих датчиков.",
                    "• Some protected Windows sensors will not be recorded (CPU temperature and fan RPM).\n• You can restart as Administrator right now or continue without those sensors.",
                    "• 部分受保护的 Windows 传感器（CPU 温度和风扇转速 RPM）将无法读取。\n• 您可以立即以管理员身份重启，或直接继续测试。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 4, 0, 0, tuningItems.Count > 0 ? 10 : 8)
            });
        }

        if (tuningItems.Count > 0)
        {
            root.Controls.Add(new Label
            {
                Text = L.T(
                    "⚠ Обнаружены активные ограничения или тюнинг чипов:",
                    "⚠ Active chip limits or custom tuning detected:",
                    "⚠ 检测到活跃的芯片限制或自定义调校："),
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 5)
            });
            root.Controls.Add(new Label
            {
                Text = string.Join("\n", tuningItems.Select(x => $"• {x}")),
                Font = ThemePalette.SmallBoldFont,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 4, 0, 0, 6)
            });
            root.Controls.Add(new Label
            {
                Text = L.T(
                    "Такой прогон получит пометку тюнинга (не «Сток») в истории и в онлайн-таблице, чтобы сравнение с заводскими настройками оставалось честным.",
                    "This run will carry a custom-tuning badge (instead of Stock) in your history and on the Online Leaderboard so factory comparisons stay fair.",
                    "本次测试将在本地历史与在线榜单中带有调校标记（非「默认」），以保证与原厂状态公平对比。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            });
        }

        var chkSkip = new CheckBox
        {
            Text = L.T("Не спрашивать повторно до закрытия окна", "Don't ask again until this window closes", "关闭窗口前不再提示"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 2, 0, 10)
        };

        bool wantAdminRestart = false;
        var btns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty
        };
        if (missingAdmin)
        {
            var btnRestartAdm = new Button
            {
                Text = L.T("🛡 Перезапустить от админа", "🛡 Restart as Admin", "🛡 管理员重启"),
                Tag = "warning",
                Font = ThemePalette.SmallBoldFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 11, 4, 11, 4),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 2)
            };
            btnRestartAdm.Click += (_, _) =>
            {
                wantAdminRestart = true;
                dlg.DialogResult = DialogResult.Cancel;
                dlg.Close();
            };
            btns.Controls.Add(btnRestartAdm);
        }
        var btnContinue = new Button
        {
            Text = L.T("Продолжить тест", "Continue test", "继续测试"),
            Tag = "primary",
            DialogResult = DialogResult.OK,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 2)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            Margin = Padding.Empty
        };
        btns.Controls.AddRange([btnContinue, btnCancel]);

        root.Controls.AddRange([chkSkip, btns]);
        dlg.Controls.Add(root);
        dlg.AcceptButton = btnContinue;
        dlg.CancelButton = btnCancel;
        ThemePalette.Apply(dlg);
        dlg.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
        };

        bool ok = dlg.ShowDialog(this) == DialogResult.OK;
        if (wantAdminRestart)
        {
            RestartElevatedOnCurrentStep();
            return false;
        }
        if (ok && chkSkip.Checked)
            _skipTuningWarningThisSession = true;
        return ok;
    }

    private void SetAdminRestartButtonsEnabled(bool enabled)
    {
        for (int i = _adminRestartButtons.Count - 1; i >= 0; i--)
        {
            var b = _adminRestartButtons[i];
            if (b.IsDisposed)
            {
                _adminRestartButtons.RemoveAt(i);
                continue;
            }
            b.Enabled = enabled;
        }
    }

    private static void ApplyAdminTileColors(Control root)
    {
        if (root.Name == "lblAdminSensorsFullAccess" && root is Label lbl)
        {
            bool isDark = ThemePalette.Current.IsDark;
            lbl.BackColor = isDark ? Color.FromArgb(20, 83, 45) : Color.FromArgb(220, 252, 231);
            lbl.ForeColor = isDark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(22, 101, 52);
            return;
        }
        foreach (Control child in root.Controls)
            ApplyAdminTileColors(child);
    }

    private Label MakeHeading(string text) => new()
    {
        Text = text,
        Font = ThemePalette.BoldFont,
        AutoSize = true,
        MaximumSize = new Size(GetInnerWidth(), 0),
        Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
    };

    private Label MakeBody(string text, string? tag = null) => new()
    {
        Text = text,
        Tag = tag,
        AutoSize = true,
        MaximumSize = new Size(GetInnerWidth(), 0),
        Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
    };

    private Control BuildOutcomeSelector(CheckStepOutcome current, Action<CheckStepOutcome> onSelect)
    {
        var row = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 8, 0, 0)
        };
        row.Controls.Add(new Label
        {
            Text = L.T("Оценка шага:", "Step result:", "本项结果："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 0)
        });

        var buttons = new List<(CheckStepOutcome Outcome, Button Btn)>();
        void Refresh(CheckStepOutcome active)
        {
            foreach (var (o, b) in buttons)
            {
                b.Tag = o == active ? "primary" : null;
                ThemePalette.Apply(b);
            }
            UpdateStepBarBadges();
        }

        foreach (var (outcome, text) in new (CheckStepOutcome, string)[]
        {
            (CheckStepOutcome.Passed, L.T("Норма", "Pass", "正常")),
            (CheckStepOutcome.Warning, L.T("Замечание", "Warning", "注意")),
            (CheckStepOutcome.Failed, L.T("Дефект", "Issue", "异常")),
            (CheckStepOutcome.Skipped, L.T("Пропустить", "Skip", "跳过"))
        })
        {
            var captured = outcome;
            var btn = new Button
            {
                Text = text,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
            };
            btn.Click += (_, _) =>
            {
                onSelect(captured);
                Refresh(captured);
            };
            buttons.Add((captured, btn));
            row.Controls.Add(btn);
        }
        Refresh(current);
        return row;
    }

    private (Panel Card, StatusPillControl Pill) BuildCoreCard(
        string name,
        CoreCardGroup group,
        string title,
        CoreGroupEvaluation eval,
        string primaryLine,
        string? secondaryLine,
        string cardTooltip,
        int cardW,
        Control[]? extraControls = null)
    {
        int innerW = cardW - ThemePalette.Scale(this, 24);
        var card = new Panel
        {
            Name = name,
            Tag = "deck-card",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(cardW, 0),
            MaximumSize = new Size(cardW, 0),
            Padding = ThemePalette.ScalePadding(this, 10, 7, 10, 8),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        card.Paint += (_, pe) =>
        {
            var palette = ThemePalette.Current;
            Color accent = GetBadgeAccentColor(eval.Level, palette.IsDark);
            Color borderColor = eval.Level == StepBadgeLevel.Normal
                ? palette.Border
                : Color.FromArgb(palette.IsDark ? 105 : 85, accent);
            using var pen = new Pen(borderColor, 1f);
            pe.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, card.Width - 1), Math.Max(0, card.Height - 1));
        };

        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };
        card.SuspendLayout();
        stack.SuspendLayout();
        try
        {

        var header = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Width = innerW,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int iconSize = ThemePalette.Scale(this, 24);
        var icon = new CoreCardIconBox(group)
        {
            Size = new Size(iconSize, iconSize),
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0)
        };
        var lblTitle = new Label
        {
            Text = title,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 0)
        };
        var pill = new StatusPillControl { Anchor = AnchorStyles.Right };
        pill.SetState(eval.Level);

        header.Controls.Add(icon, 0, 0);
        header.Controls.Add(lblTitle, 1, 0);
        header.Controls.Add(pill, 2, 0);
        stack.Controls.Add(header);

        var lblPrimary = new Label
        {
            Text = primaryLine,
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(this, 2, 0, 0, string.IsNullOrWhiteSpace(secondaryLine) ? 0 : 2)
        };
        stack.Controls.Add(lblPrimary);

        Label? lblSecondary = null;
        if (!string.IsNullOrWhiteSpace(secondaryLine))
        {
            lblSecondary = new Label
            {
                Text = secondaryLine,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 2, 0, 0, 0)
            };
            stack.Controls.Add(lblSecondary);
        }

        if (extraControls is { Length: > 0 })
        {
            foreach (var ec in extraControls)
                stack.Controls.Add(ec);
        }

        card.Controls.Add(stack);
        SetTip(card, cardTooltip);
        SetTip(lblTitle, cardTooltip);
        SetTip(lblPrimary, cardTooltip);
        if (lblSecondary is not null)
            SetTip(lblSecondary, cardTooltip);
        SetTip(pill, $"{LaptopCheckupService.FormatStepBadgeStatus(eval.Level)}: {eval.SummaryTooltip}");
        return (card, pill);
        }
        finally
        {
            stack.ResumeLayout(false);
            card.ResumeLayout(false);
        }
    }

    private void BuildStepCore(FlowLayoutPanel flow)
    {
        var s = _state.Snapshot;
        var h = s.HardwareHealth;
        if (_isInitialScanning)
        {
            flow.Controls.Add(MakeBody(L.T("⏳ Сканирование узлов и датчиков…", "⏳ Scanning hardware and sensors…", "⏳ 正在扫描硬件与传感器…"), "accent"));
            return;
        }

        var groups = LaptopCheckupService.EvaluateCoreGroups(_state);
        int cardW = Math.Max(ThemePalette.Scale(this, 360), GetInnerWidth() - ThemePalette.Scale(this, 10));
        int cardInnerW = cardW - ThemePalette.Scale(this, 24);

        // Верхняя панель действий (пересканировать + датчики с правами админа — сразу под рукой)
        var topActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(cardW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        var btnRescan = new Button
        {
            Text = L.T("↻ Пересканировать", "↻ Rescan", "↻ 重新检测"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 3)
        };
        SetTip(btnRescan, L.T("Повторно проверить железо и датчики.", "Re-read hardware and sensors.", "重新检测硬件与传感器。"));
        btnRescan.Click += async (_, _) =>
        {
            if (_isTestMode) return;
            btnRescan.Enabled = false;
            try
            {
                _state.Snapshot = await LaptopCheckupService.CaptureSystemSnapshotAsync().ConfigureAwait(true);
                if (!IsDisposed && !Disposing)
                {
                    RenderStep();
                    ThemePalette.Apply(_contentHost);
                    ApplyAdminTileColors(_contentHost);
                }
            }
            finally
            {
                if (!btnRescan.IsDisposed) btnRescan.Enabled = true;
            }
        };
        topActions.Controls.Add(btnRescan);
        topActions.Controls.Add(BuildAdminSensorsTile());
        flow.Controls.Add(topActions);

        // 1. Система и безопасность
        int critPnpCount = h.DeviceErrors.Count(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        int benignPnpCount = h.DeviceErrors.Count - critPnpCount;
        string pnpText = critPnpCount > 0
            ? L.T($"Ошибки драйверов: {critPnpCount}", $"Driver errors: {critPnpCount}", $"驱动错误：{critPnpCount}")
            : benignPnpCount > 0
                ? L.T("Драйверы: без критических ошибок", "Drivers: no critical errors", "驱动：无严重错误")
                : L.T("Ошибки драйверов: нет", "Driver errors: none", "驱动错误：无");
        string sysPrimary = $"{s.OsSummary}  •  {s.SystemModel}";
        string sysSecondary = L.T(
            $"Сбои (30 дн.): {LaptopCheckupService.FormatStabilitySummary(s.Stability)}\nЗащита: {LaptopCheckupService.FormatWindowsLocksSummary(s.WindowsLocks)}  •  {pnpText}",
            $"Crashes (30d): {LaptopCheckupService.FormatStabilitySummary(s.Stability)}\nSecurity: {LaptopCheckupService.FormatWindowsLocksSummary(s.WindowsLocks)}  •  {pnpText}",
            $"崩溃 (30天)：{LaptopCheckupService.FormatStabilitySummary(s.Stability)}\n安全：{LaptopCheckupService.FormatWindowsLocksSummary(s.WindowsLocks)}  •  {pnpText}");
        string sysTip = L.T(
            "Показывает недавние сбои Windows, корпоративные блокировки, шифрование BitLocker, Secure Boot и ошибки драйверов.",
            "Shows recent Windows crashes, corporate locks, BitLocker, Secure Boot, and driver errors.",
            "显示近期 Windows 崩溃记录、企业锁、BitLocker、安全启动与驱动错误。");
        string? sysAdviceText = LaptopCheckupService.BuildSystemSecurityPlainAdvice(s);
        string? benignFwNote = LaptopCheckupService.BuildBenignFirmwareNote(s);
        var sysExtraList = new List<Control>(2);
        if (!string.IsNullOrWhiteSpace(sysAdviceText))
        {
            sysExtraList.Add(new Label
            {
                Text = sysAdviceText,
                Font = ThemePalette.SmallFont,
                Tag = groups[CoreCardGroup.SystemSecurity].Level == StepBadgeLevel.Normal ? "muted" : "warning",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 2, 4, 0, 0)
            });
        }
        if (!string.IsNullOrWhiteSpace(benignFwNote))
        {
            sysExtraList.Add(new Label
            {
                Text = benignFwNote,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 2, 3, 0, 0)
            });
        }
        Control[]? sysExtras = sysExtraList.Count > 0 ? sysExtraList.ToArray() : null;
        flow.Controls.Add(BuildCoreCard(
            "cardCoreSystem", CoreCardGroup.SystemSecurity,
            L.T("Система и безопасность", "System & Security", "系统与安全"),
            groups[CoreCardGroup.SystemSecurity], sysPrimary, sysSecondary, sysTip, cardW, sysExtras).Card);

        // 2. Процессор, графика и ОЗУ
        string dgpuState = h.DgpuState switch
        {
            GpuController.DgpuPowerState.Sleeping => L.T("dGPU в глубоком сне", "dGPU deep sleep", "独显深度休眠"),
            GpuController.DgpuPowerState.Disabled => L.T("dGPU отключена", "dGPU disabled", "独显已禁用"),
            GpuController.DgpuPowerState.Active => L.T("dGPU активна", "dGPU active", "独显运行中"),
            _ => L.T("без пробуждения dGPU", "no dGPU wake", "不唤醒独显")
        };
        string ddrsPart = h.RamTempC.HasValue ? $"  •  {L.T("ОЗУ (датчик)", "RAM sensor", "内存温度")}: {h.RamTempC.Value} °C" : "";
        string cpuPrimary = $"{s.CpuName}";
        bool gpuSummaryHasState = !string.IsNullOrWhiteSpace(s.GpuSummary)
            && (s.GpuSummary.Contains("(активна)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(active)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(в сне)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(sleeping)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(отключена)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(disabled)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(运行中)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(休眠)", StringComparison.OrdinalIgnoreCase)
                || s.GpuSummary.Contains("(已禁用)", StringComparison.OrdinalIgnoreCase));
        string gpuLine = string.IsNullOrWhiteSpace(s.GpuSummary)
            ? dgpuState
            : (gpuSummaryHasState ? s.GpuSummary : $"{s.GpuSummary} ({dgpuState})");
        string cpuSecondary = $"{gpuLine}\n{s.RamSummary}{ddrsPart}  •  {s.DisplaySummary}";

        var lblRamRes = new Label
        {
            Text = FormatRamTestResult(),
            Font = ThemePalette.SmallFont,
            Tag = _state.RamTestResult is { Passed: false } ? "warning" : (_state.RamTestResult is { Passed: true } ? "accent" : "muted"),
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 2, 3, 0, 0)
        };
        var btnRamTest = new Button
        {
            Text = L.T("🧪 Быстрый тест ОЗУ", "🧪 Quick RAM test", "🧪 快速内存测试"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };
        SetTip(btnRamTest, L.T(
            "Быстро проверяет 256 МБ памяти на ошибки и скорость.",
            "Quickly tests 256 MB of RAM for errors and speed.",
            "快速检测 256 MB 内存错误与带宽。"));
        StatusPillControl? cpuRamPill = null;
        btnRamTest.Click += async (_, _) =>
        {
            btnRamTest.Enabled = false;
            lblRamRes.Text = L.T("⏳ Проверка памяти (два инверсных прохода)…", "⏳ Testing RAM (dual inverse pattern pass)…", "⏳ 正在测试内存（双重反相校验）…");
            try
            {
                var res = await LaptopCheckupService.RunQuickRamTestAsync().ConfigureAwait(true);
                if (IsDisposed || Disposing) return;
                _state.RamTestResult = res;
                lblRamRes.Text = FormatRamTestResult();
                lblRamRes.Tag = res.Passed ? "accent" : "warning";
                ThemePalette.Apply(lblRamRes);
                cpuRamPill?.SetState(LaptopCheckupService.EvaluateCoreGroups(_state)[CoreCardGroup.CpuGpuRam].Level);
                UpdateStepBarBadges();
            }
            catch { }
            finally
            {
                if (!btnRamTest.IsDisposed) btnRamTest.Enabled = true;
            }
        };
        string cpuTip = L.T(
            "Два канала памяти ускоряют систему и встроенную графику.",
            "Dual-channel RAM improves system and integrated GPU speed.",
            "双通道内存可提升系统与核显性能。");
        var cpuCard = BuildCoreCard(
            "cardCoreCpuRam", CoreCardGroup.CpuGpuRam,
            L.T("Процессор, графика и ОЗУ", "CPU, Graphics & RAM", "处理器、显卡与内存"),
            groups[CoreCardGroup.CpuGpuRam], cpuPrimary, cpuSecondary, cpuTip, cardW,
            [lblRamRes, btnRamTest]);
        cpuRamPill = cpuCard.Pill;
        flow.Controls.Add(cpuCard.Card);

        // 3. Накопители SSD
        string ssdPrimary = h.Disks.Count == 0
            ? L.T("Накопители не определены", "No disks detected", "未检测到存储设备")
            : string.Join("\n", h.Disks.Select(HardwareHealthCheckService.FormatDiskStatusLine));
        string? ssdSecondary = LaptopCheckupService.NeedsAdminForSsdWearDetails(ExtendedTools.IsAdmin(), h.Disks)
            ? L.T("ℹ Для % ресурса и объёма записи запустите от имени администратора.", "ℹ Run as administrator to view SSD health % and total data written.", "ℹ 如需查看 SSD 剩余寿命 % 与累计写入量，请以管理员身份运行。")
            : null;
        var lblSsdRes = new Label
        {
            Text = _state.SsdSpeedResult is { } sr0
                ? LaptopCheckupService.FormatSsdSpeedResult(sr0)
                : L.T("Тест чтения SSD: ещё не запускался.", "SSD read test: not run yet.", "SSD 读取测试：尚未运行。"),
            Font = ThemePalette.SmallFont,
            Tag = _state.SsdSpeedResult is { IsSlowWarning: true } ? "warning" : (_state.SsdSpeedResult is { SkippedReadOnly: false } ? "accent" : "muted"),
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 2, 3, 0, 0)
        };
        var btnSsdTest = new Button
        {
            Text = L.T("💾 Тест чтения SSD", "💾 SSD read test", "💾 SSD 读取测试"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };
        SetTip(btnSsdTest, L.T(
            "Быстрый тест чтения файла 64 МБ; файл сразу удаляется.",
            "Quick 64 MB read speed check; the temp file is deleted right away.",
            "快速 64 MB 读取测试，测试文件随后立即删除。"));
        StatusPillControl? ssdPill = null;
        btnSsdTest.Click += async (_, _) =>
        {
            if (_isTestMode) return;
            btnSsdTest.Enabled = false;
            lblSsdRes.Text = L.T("⏳ Измерение скорости чтения SSD (~2 с)…", "⏳ Measuring sequential SSD read speed (~2s)…", "⏳ 正在测试 SSD 连续读取速度（约 2 秒）…");
            try
            {
                string probeDir = LaptopCheckupService.ResolveFixedDiskProbeDirectory();
                bool isNvme = await Task.Run(() => LaptopCheckupService.ResolveIsNvmeForProbeDirectory(probeDir, h.Disks)).ConfigureAwait(true);
                var res = await LaptopCheckupService.RunQuickSsdReadTestAsync(isNvme, directoryOverride: probeDir).ConfigureAwait(true);
                if (IsDisposed || Disposing) return;
                _state.SsdSpeedResult = res;
                lblSsdRes.Text = LaptopCheckupService.FormatSsdSpeedResult(res);
                lblSsdRes.Tag = res.IsSlowWarning ? "warning" : (res.SkippedReadOnly ? "muted" : "accent");
                ThemePalette.Apply(lblSsdRes);
                ssdPill?.SetState(LaptopCheckupService.EvaluateCoreGroups(_state)[CoreCardGroup.StorageSsd].Level);
                UpdateStepBarBadges();
            }
            catch { }
            finally
            {
                if (!btnSsdTest.IsDisposed) btnSsdTest.Enabled = true;
            }
        };
        string ssdTip = L.T(
            "Показывает тип диска, скорость и остаток ресурса (если доступно).",
            "Shows drive type, speed, and remaining life when available.",
            "显示硬盘类型、速度与剩余寿命（若可读取）。");
        var ssdCard = BuildCoreCard(
            "cardCoreStorage", CoreCardGroup.StorageSsd,
            L.T("Накопители SSD", "SSD Storage", "固态硬盘 (SSD)"),
            groups[CoreCardGroup.StorageSsd], ssdPrimary, ssdSecondary, ssdTip, cardW,
            [lblSsdRes, btnSsdTest]);
        ssdPill = ssdCard.Pill;
        flow.Controls.Add(ssdCard.Card);

        // 4. Батарея и охлаждение
        string mwh = s.BatteryFullMwh.HasValue && s.BatteryDesignMwh.HasValue
            ? $"{s.BatteryFullMwh.Value} / {s.BatteryDesignMwh.Value} mWh"
            : "";
        string batHealth = h.BatteryHealthPercent.HasValue
            ? L.T($"Здоровье: {h.BatteryHealthPercent.Value}%", $"Health: {h.BatteryHealthPercent.Value}%", $"健康度：{h.BatteryHealthPercent.Value}%")
            : L.T("Здоровье: н/д", "Health: n/a", "健康度：未知");
        string batCycles = h.BatteryCycles.HasValue ? L.T($"  •  Циклы: {h.BatteryCycles.Value}", $"  •  Cycles: {h.BatteryCycles.Value}", $"  •  循环：{h.BatteryCycles.Value}") : "";
        string batW = s.BatteryWatts.HasValue ? $"  •  {s.BatteryWatts.Value:+0.0;-0.0;0.0} W" : "";
        string batPrimary = $"{batHealth}{batCycles}{batW}";
        string pwmPart = h.FanPwmPercent.HasValue ? $"PWM: {h.FanPwmPercent.Value}%" : L.T("PWM: н/д", "PWM: n/a", "PWM：未知");
        string fanPart = (h.Fan1Rpm.HasValue || h.Fan2Rpm.HasValue)
            ? $"{h.Fan1Rpm?.ToString() ?? "—"} / {h.Fan2Rpm?.ToString() ?? "—"} RPM"
            : L.T("RPM: н/д", "RPM: n/a", "RPM：未知");
        string cpuTempPart = h.CpuTempC.HasValue ? $"CPU: {h.CpuTempC.Value} °C" : "CPU: —";
        string batTempPart = h.BatteryTempC.HasValue ? L.T($"АКБ: {h.BatteryTempC.Value} °C", $"Battery: {h.BatteryTempC.Value} °C", $"电池：{h.BatteryTempC.Value} °C") : "";
        string batSecondary = string.Join("  •  ", new[] { mwh, cpuTempPart, batTempPart, fanPart, pwmPart }.Where(x => !string.IsNullOrWhiteSpace(x)));
        string batTip = L.T(
            "Здоровье АКБ — доля оставшейся ёмкости от новой. Ниже — текущие температуры и вентиляторы.",
            "Battery health is remaining capacity vs. factory new. Also shows current temps and fans.",
            "电池健康度为当前容量占设计容量的比例，下方显示当前温度与风扇转速。");
        var batRecal = _isTestMode
            ? LaptopCheckupService.EvaluateBatteryRecalibration(s, _state.ThermalResult)
            : LaptopCheckupService.EvaluateBatteryRecalibration(
                s, _state.ThermalResult,
                BatteryInsightsService.LoadPassportHistory(),
                HardwareSettings.BatteryProtection,
                HardwareSettings.LastBatteryFullCalibrationUtc);
        var batExtras = new List<Control>();
        if (batRecal.Suspected)
        {
            var lblBatRecal = new Label
            {
                Text = "⚠ " + BatteryRecalibrationAssessment.Headline,
                AutoSize = true,
                MaximumSize = new Size(Math.Max(180, cardW - ThemePalette.Scale(this, 36)), 0),
                Font = ThemePalette.SmallFont,
                Tag = "warning",
                Margin = ThemePalette.ScalePadding(this, 0, 3, 0, 0)
            };
            SetTip(lblBatRecal, string.Join("\n", batRecal.Reasons));
            batExtras.Add(lblBatRecal);
        }
        flow.Controls.Add(BuildCoreCard(
            "cardCoreBattery", CoreCardGroup.BatteryCooling,
            L.T("Батарея и охлаждение", "Battery & Cooling", "电池与散热"),
            groups[CoreCardGroup.BatteryCooling], batPrimary, batSecondary, batTip, cardW,
            batExtras.Count > 0 ? batExtras.ToArray() : null).Card);

        // 5. Сеть
        string wifiLink = s.WifiLink is not null
            ? LaptopCheckupService.FormatWifiLinkQuality(s.WifiLink)
            : L.T("Линк Wi-Fi недоступен", "Wi-Fi link unavailable", "Wi-Fi 连接信息不可用");
        string netPrimary = string.IsNullOrWhiteSpace(s.NetworkSummary) ? wifiLink : s.NetworkSummary;
        string netSecondary = string.IsNullOrWhiteSpace(s.NetworkSummary) ? "" : wifiLink;
        string netTip = L.T(
            "Показывает уровень сигнала, диапазон и скорость Wi-Fi. Имя сети и MAC скрыты.",
            "Shows Wi-Fi signal, band, and speed. Network name and MAC are hidden.",
            "仅显示 Wi-Fi 信号、频段与速率，已隐藏网络名称与 MAC 地址。");
        flow.Controls.Add(BuildCoreCard(
            "cardCoreNetwork", CoreCardGroup.Network,
            L.T("Сеть (Wi-Fi)", "Network (Wi-Fi)", "网络 (Wi-Fi)"),
            groups[CoreCardGroup.Network], netPrimary, netSecondary, netTip, cardW).Card);

        _syncThermalResponsiveWidths = innerW =>
        {
            if (flow.IsDisposed) return;
            int targetCardW = Math.Clamp(innerW - ThemePalette.Scale(this, 10), ThemePalette.Scale(this, 360), ThemePalette.Scale(this, 1140));
            int targetInnerW = targetCardW - ThemePalette.Scale(this, 24);
            flow.SuspendLayout();
            try
            {
                foreach (Control c in flow.Controls)
                {
                    if (c is Panel p && Equals(p.Tag, "deck-card"))
                    {
                        p.MinimumSize = new Size(targetCardW, 0);
                        p.MaximumSize = new Size(targetCardW, 0);
                        p.Width = targetCardW;
                        foreach (Control child in p.Controls)
                        {
                            if (child is FlowLayoutPanel st)
                            {
                                foreach (Control sc in st.Controls)
                                {
                                    if (sc is TableLayoutPanel hdr) hdr.Width = targetInnerW;
                                    else if (sc is Label lbl && !lbl.MaximumSize.IsEmpty) lbl.MaximumSize = new Size(targetInnerW, 0);
                                }
                            }
                        }
                    }
                    else if (c is FlowLayoutPanel topFlp)
                    {
                        topFlp.MaximumSize = new Size(targetCardW, 0);
                    }
                }
            }
            finally { flow.ResumeLayout(true); }
        };

        // Автоматическая фоновая экспресс-проверка ОЗУ + SSD при первом открытии Шага 1 (не мешает прямому запуску Шага 5)
        if (!_isTestMode && !_coreAutoProbesTriggered && (_state.RamTestResult is null || _state.SsdSpeedResult is null))
        {
            _coreAutoProbesTriggered = true;
            var probeCts = new CancellationTokenSource();
            var prevCts = Interlocked.Exchange(ref _coreAutoProbeCts, probeCts);
            try { prevCts?.Cancel(); } catch (ObjectDisposedException) { }
            var ct = probeCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (_state.RamTestResult is null && !ct.IsCancellationRequested)
                    {
                        if (!IsDisposed && !Disposing && !lblRamRes.IsDisposed)
                            BeginInvoke(() => { if (!lblRamRes.IsDisposed) lblRamRes.Text = L.T("⏳ Быстрая автопроверка ОЗУ…", "⏳ Running quick RAM check…", "⏳ 正在快速检测内存…"); });
                        var ramRes = await LaptopCheckupService.RunQuickRamTestAsync(ct: ct).ConfigureAwait(false);
                        if (!ct.IsCancellationRequested && !IsDisposed && !Disposing)
                        {
                            BeginInvoke(() =>
                            {
                                if (IsDisposed || Disposing) return;
                                _state.RamTestResult = ramRes;
                                if (!lblRamRes.IsDisposed)
                                {
                                    lblRamRes.Text = FormatRamTestResult();
                                    lblRamRes.Tag = ramRes.Passed ? "accent" : "warning";
                                    ThemePalette.Apply(lblRamRes);
                                }
                                if (cpuRamPill is { IsDisposed: false })
                                    cpuRamPill.SetState(LaptopCheckupService.EvaluateCoreGroups(_state)[CoreCardGroup.CpuGpuRam].Level);
                                UpdateStepBarBadges();
                            });
                        }
                    }

                    if (_state.SsdSpeedResult is null && !ct.IsCancellationRequested)
                    {
                        if (!IsDisposed && !Disposing && !lblSsdRes.IsDisposed)
                            BeginInvoke(() => { if (!lblSsdRes.IsDisposed) lblSsdRes.Text = L.T("⏳ Быстрая автопроверка чтения SSD…", "⏳ Running quick SSD read check…", "⏳ 正在快速测试 SSD 读取…"); });
                        string probeDir = LaptopCheckupService.ResolveFixedDiskProbeDirectory();
                        bool isNvme = LaptopCheckupService.ResolveIsNvmeForProbeDirectory(probeDir, h.Disks);
                        var ssdRes = await LaptopCheckupService.RunQuickSsdReadTestAsync(isNvme, directoryOverride: probeDir, ct: ct).ConfigureAwait(false);
                        if (!ct.IsCancellationRequested && !IsDisposed && !Disposing)
                        {
                            BeginInvoke(() =>
                            {
                                if (IsDisposed || Disposing) return;
                                _state.SsdSpeedResult = ssdRes;
                                if (!lblSsdRes.IsDisposed)
                                {
                                    lblSsdRes.Text = LaptopCheckupService.FormatSsdSpeedResult(ssdRes);
                                    lblSsdRes.Tag = ssdRes.IsSlowWarning ? "warning" : (ssdRes.SkippedReadOnly ? "muted" : "accent");
                                    ThemePalette.Apply(lblSsdRes);
                                }
                                if (ssdPill is { IsDisposed: false })
                                    ssdPill.SetState(LaptopCheckupService.EvaluateCoreGroups(_state)[CoreCardGroup.StorageSsd].Level);
                                UpdateStepBarBadges();
                            });
                        }
                    }
                }
                catch { }
                finally
                {
                    if (ReferenceEquals(Interlocked.CompareExchange(ref _coreAutoProbeCts, null, probeCts), probeCts))
                        probeCts.Dispose();
                    else
                        probeCts.Dispose();
                }
            }, CancellationToken.None);
        }
    }

    private string FormatRamTestResult()
    {
        if (_state.RamTestResult is not { } r)
            return L.T("Тест ОЗУ: ещё не запускался.", "RAM test: not run yet.", "内存测试：尚未运行。");
        return r.Passed
            ? L.T($"✓ Тест ОЗУ пройден: {r.TestedMegabytes} МБ, 0 ошибок, {r.BandwidthGbPerSec:0.0} ГБ/с ({r.DurationSeconds:0.0} с)",
                  $"✓ RAM test passed: {r.TestedMegabytes} MB, 0 errors, {r.BandwidthGbPerSec:0.0} GB/s ({r.DurationSeconds:0.0}s)",
                  $"✓ 内存测试通过：{r.TestedMegabytes} MB，0 错误，{r.BandwidthGbPerSec:0.0} GB/s（{r.DurationSeconds:0.0} 秒）")
            : L.T($"✕ Ошибки ОЗУ: {r.ErrorCount} в {r.TestedMegabytes} МБ!",
                  $"✕ RAM errors detected: {r.ErrorCount} in {r.TestedMegabytes} MB!",
                  $"✕ 检测到内存错误：{r.TestedMegabytes} MB 中发现 {r.ErrorCount} 处错误！");
    }

    private void BuildStepScreen(FlowLayoutPanel flow)
    {
        flow.Controls.Add(MakeHeading(L.T("Проверка экрана (11 режимов)", "Screen Check (11 modes)", "屏幕检测（11 种模式）")));
        flow.Controls.Add(MakeBody(L.T(
            "Полноэкранный тест с подсказкой на каждой заливке: чёрный, белый, RGB, серый 50%, градиент, сетка и 3 аппаратных теста движения и отклика (до 360 Гц). ЛКМ/Пробел — далее, ПКМ — назад, 1/2/3 — скорость, H — скрыть подсказку, Esc — выход.",
            "Fullscreen test with an inspection hint on every pattern: black, white, RGB, gray 50%, gradient, grid, and 3 hardware motion/response tests (up to 360 Hz). LMB/Space next, RMB back, 1/2/3 speed, H hides hint, Esc exits.",
            "全屏测试并在每种画面角落显示检测说明：黑、白、RGB、50% 灰、渐变、网格及 3 项硬件动态与响应测试（最高 360 Hz）。左键/空格下一张，右键上一张，1/2/3 调速，H 隐藏提示，Esc 退出。"), "muted"));

        var lblTestedDisplay = MakeBody(
            string.IsNullOrWhiteSpace(_state.ScreenTestedDisplayInfo)
                ? L.T(
                    $"Текущий монитор окна: {LaptopCheckupService.DescribeTestedDisplay(Screen.FromControl(this), _state.Snapshot.DisplayOutput)}",
                    $"Current window monitor: {LaptopCheckupService.DescribeTestedDisplay(Screen.FromControl(this), _state.Snapshot.DisplayOutput)}",
                    $"当前窗口所在屏幕：{LaptopCheckupService.DescribeTestedDisplay(Screen.FromControl(this), _state.Snapshot.DisplayOutput)}")
                : L.T(
                    $"Проверен экран: {_state.ScreenTestedDisplayInfo}",
                    $"Tested display: {_state.ScreenTestedDisplayInfo}",
                    $"已测屏幕：{_state.ScreenTestedDisplayInfo}"),
            "accent");

        void LaunchPattern(int modeIndex)
        {
            var scr = Screen.FromControl(this);
            _state.ScreenTestedDisplayInfo = LaptopCheckupService.DescribeTestedDisplay(scr, _state.Snapshot.DisplayOutput);
            lblTestedDisplay.Text = L.T(
                $"Проверен экран: {_state.ScreenTestedDisplayInfo}",
                $"Tested display: {_state.ScreenTestedDisplayInfo}",
                $"已测屏幕：{_state.ScreenTestedDisplayInfo}");
            using var screenForm = new ScreenPixelTestForm(scr, modeIndex);
            screenForm.ShowDialog(this);
        }

        var btnLaunch = new Button
        {
            Text = L.T("Запустить тест экрана (все 11 режимов)", "Launch fullscreen screen test (11 modes)", "启动全屏屏幕测试（11 种模式）"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 6)
        };
        SetTip(btnLaunch, L.T("Начинает с чёрной заливки для проверки засветов и проходит по всем 11 режимам.", "Starts on black for backlight bleed and steps through all 11 patterns.", "从纯黑漏光检测开始，依次遍历全部 11 种模式。"));
        btnLaunch.Click += (_, _) => LaunchPattern(0);
        flow.Controls.Add(btnLaunch);
        flow.Controls.Add(lblTestedDisplay);

        var ufoRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        ufoRow.Controls.Add(new Label
        {
            Text = L.T("Быстрый запуск тестов движения:", "Quick motion tests:", "快速启动动态测试："),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 2)
        });
        var btnGhost = new Button { Name = "btnUfoGhosting", Text = L.T("Шлейфы и отклик", "Ghosting & response", "拖影与响应"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
        var btnSkip = new Button { Name = "btnUfoFrameSkip", Text = L.T("Пропуск кадров (фото)", "Frame skipping (camera)", "跳帧检测（相机）"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
        var btnClarity = new Button { Name = "btnUfoMotionClarity", Text = L.T("Чёткость и FPS", "Motion & FPS", "动态清晰度与帧率"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2) };
        SetTip(btnGhost, L.T("Движущаяся ракета с контрастными полосами на 3 фонах (1/2/3 — скорость).", "Moving rocket with contrast bars across 3 backgrounds (1/2/3 — speed).", "三背景移动火箭与对比条（1/2/3 调速）。"));
        SetTip(btnSkip, L.T("Сетка 12×5: снимите на телефон с выдержкой 1/10 с, чтобы проверить пропуск кадров.", "12×5 grid: photograph at 1/10 s shutter speed to detect skipped frames.", "12×5 网格：手机 1/10 秒快门拍摄检查是否跳帧。"));
        SetTip(btnClarity, L.T("3 полосы сравнения FPS (Макс / 60 / 24 или 60 / 30 / 15) со сменой скорости 1/2/3.", "3 FPS comparison lanes (Max / 60 / 24 or 60 / 30 / 15) with 1/2/3 speed switch.", "三轨帧率对比（最高 / 60 / 24 或 60 / 30 / 15），按 1/2/3 调速。"));
        btnGhost.Click += (_, _) => LaunchPattern(8);
        btnSkip.Click += (_, _) => LaunchPattern(9);
        btnClarity.Click += (_, _) => LaunchPattern(10);
        ufoRow.Controls.AddRange([btnGhost, btnSkip, btnClarity]);
        flow.Controls.Add(ufoRow);

        flow.Controls.Add(new Label { Text = L.T("Заметка (необязательно):", "Note (optional):", "备注（可选）："), AutoSize = true });
        var tbNote = new TextBox
        {
            Text = _state.ScreenNote,
            Multiline = true,
            WordWrap = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Width = Math.Min(ThemePalette.Scale(this, 560), GetInnerWidth()),
            Height = ThemePalette.Scale(this, 76),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        SetTip(tbNote, L.T("Например: «лёгкий засвет в левом нижнем углу» — можно писать в несколько строк, попадёт в отчёт.", "E.g., 'minor bleed bottom-left' — multi-line note included in the report.", "例如“左下角轻微漏光”——支持多行备注，将写入最终报告。"));
        tbNote.TextChanged += (_, _) => _state.ScreenNote = tbNote.Text.Trim();
        flow.Controls.Add(tbNote);

        flow.Controls.Add(BuildOutcomeSelector(_state.ScreenOutcome, o => _state.ScreenOutcome = o));
    }

    private void BuildStepKeyboard(FlowLayoutPanel flow)
    {
        flow.Controls.Add(MakeHeading(L.T("Клавиатура и тачпад", "Keyboard & Touchpad", "键盘与触控板")));
        flow.Controls.Add(MakeBody(L.T(
            "Зажатая клавиша подсвечивается голубым, проверенная — зелёным. Esc, Tab, Enter и стрелки перехватываются для проверки (закрыть окно можно крестиком × в углу).",
            "Held keys light cyan; verified keys turn green. Esc, Tab, Enter, and arrows are captured on this step (use the × button to close).",
            "按住时显示青色，已测试显示绿色。本步会捕获 Esc、Tab、Enter 与方向键（请使用右上角 × 关闭窗口）。"), "muted"));

        _kbCanvas = new KeyboardCheckCanvas(_testedKeys, _heldKeys)
        {
            ShowNumpad = _showNumpad,
            Width = Math.Min(ThemePalette.Scale(this, 680), GetInnerWidth()),
            Height = ThemePalette.Scale(this, 184),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 5)
        };
        flow.Controls.Add(_kbCanvas);

        var rowInfo = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(GetInnerWidth(), 0) };
        _lblKbCount = new Label
        {
            Text = L.T($"Нажато уникальных клавиш: {_testedKeys.Count}", $"Unique keys tested: {_testedKeys.Count}", $"已测试按键数：{_testedKeys.Count}"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 10, 0)
        };
        SetTip(_kbCanvas, L.T("Нажимайте клавиши (вкл. Numpad): зелёный — проверена, голубой — зажата.", "Press keys (incl. Numpad): green = tested, cyan = held.", "逐个按键（含数字小键盘）：绿色=已测，青色=按住中。"));
        var chkNumpad = new CheckBox
        {
            Name = "chkShowNumpad",
            Text = L.T("Цифровой блок (Numpad)", "Numpad block", "显示数字小键盘"),
            Checked = _showNumpad,
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 10, 0)
        };
        chkNumpad.CheckedChanged += (_, _) =>
        {
            _showNumpad = chkNumpad.Checked;
            if (_kbCanvas is { IsDisposed: false })
                _kbCanvas.ShowNumpad = _showNumpad;
        };
        var btnReset = new Button
        {
            Text = L.T("Сбросить", "Reset", "重置"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2)
        };
        SetTip(btnReset, L.T("Очистить отметки проверенных клавиш, счётчики кликов и предупреждения о дребезге.", "Clear tested keys, mouse click counters, and chatter warnings.", "清除已测按键、点击计数和连击警告。"));
        btnReset.Click += (_, _) =>
        {
            _testedKeys.Clear();
            _heldKeys.Clear();
            _lastReleaseTicks.Clear();
            _state.TestedKeysCount = 0;
            _state.KeyChatterWarning = null;
            _tpPanel?.ResetClickCounters();
            if (_lblKbCount is { IsDisposed: false })
                _lblKbCount.Text = L.T("Нажато уникальных клавиш: 0", "Unique keys tested: 0", "已测试按键数：0");
            if (_lblChatterWarn is { IsDisposed: false })
                _lblChatterWarn.Visible = false;
            _kbCanvas?.Invalidate();
            UpdateStepBarBadges();
        };
        rowInfo.Controls.AddRange([_lblKbCount, chkNumpad, btnReset]);
        flow.Controls.Add(rowInfo);

        _lblChatterWarn = MakeBody(string.IsNullOrWhiteSpace(_state.KeyChatterWarning) ? "" : $"⚠ {_state.KeyChatterWarning}", "warning");
        _lblChatterWarn.Visible = !string.IsNullOrWhiteSpace(_state.KeyChatterWarning);
        flow.Controls.Add(_lblChatterWarn);

        flow.Controls.Add(new Label
        {
            Text = L.T("Проверка тачпада / мыши и даблклика (проведите, кликните несколько раз и прокрутите внутри рамки):", "Touchpad / Mouse & double-click check (move, click repeatedly & scroll inside):", "触控板 / 鼠标与双击检测（在框内移动、连续点击和滚轮）："),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 2)
        });
        _tpPanel = new TouchpadTestPanel(_state, UpdateStepBarBadges)
        {
            Width = Math.Min(ThemePalette.Scale(this, 680), GetInnerWidth()),
            Height = ThemePalette.Scale(this, 66),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        SetTip(_tpPanel, L.T("Проведите курсором, покликайте ЛКМ/ПКМ/СКМ (ловит паразитный даблклик < 80 мс) и покрутите колесо.", "Move cursor, click LMB/RMB/MMB (detects chatter < 80 ms), and scroll inside.", "移动光标、点击左右中键（检测 < 80 ms 异常双击）并滚动滚轮。"));
        flow.Controls.Add(_tpPanel);

        flow.Controls.Add(BuildOutcomeSelector(_state.KeyboardOutcome, o => _state.KeyboardOutcome = o));
    }

    private void StopActiveAudio()
    {
        SoundPlayer? player;
        lock (_audioLock)
        {
            _audioPlayGen++;
            player = _activePlayer;
            _activePlayer = null;
        }
        if (player is not null)
        {
            try { player.Stop(); } catch { }
            try { player.Dispose(); } catch { }
        }
    }

    private Task PlayWavBytesAsync(byte[] wav)
    {
        int gen;
        SoundPlayer? oldPlayer;
        lock (_audioLock)
        {
            gen = ++_audioPlayGen;
            oldPlayer = _activePlayer;
            _activePlayer = null;
        }
        if (oldPlayer is not null)
        {
            try { oldPlayer.Stop(); } catch { }
            try { oldPlayer.Dispose(); } catch { }
        }

        return Task.Run(() =>
        {
            if (Volatile.Read(ref _audioPlayGen) != gen)
                return;
            SoundPlayer? sp = null;
            try
            {
                using var ms = new MemoryStream(wav);
                sp = new SoundPlayer(ms);
                lock (_audioLock)
                {
                    if (_audioPlayGen != gen)
                    {
                        sp.Dispose();
                        sp = null;
                        return;
                    }
                    _activePlayer = sp;
                }
                sp.PlaySync();
            }
            catch { }
            finally
            {
                if (sp is not null)
                {
                    lock (_audioLock)
                    {
                        if (ReferenceEquals(_activePlayer, sp))
                            _activePlayer = null;
                    }
                    try { sp.Dispose(); } catch { }
                }
            }
        });
    }

    private void BuildStepMedia(FlowLayoutPanel flow)
    {
        flow.Controls.Add(MakeHeading(L.T("Динамики, микрофон и камера", "Speakers, Microphone & Camera", "扬声器、麦克风与摄像头")));

        var spkRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };

        var btnL = new Button { Text = L.T("🔊 Левый", "🔊 Left", "🔊 左声道"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        var btnR = new Button { Text = L.T("🔊 Правый", "🔊 Right", "🔊 右声道"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        var btnS = new Button { Text = L.T("🔊 Стерео", "🔊 Stereo", "🔊 立体声"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        var btnSweep = new Button { Text = L.T("〰 Дребезг (свип)", "〰 Sweep test", "〰 扫频破音"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2) };
        SetTip(btnL, L.T("Тон 440 Гц только в левый канал.", "440 Hz tone in left channel only.", "仅左声道播放 440 Hz 提示音。"));
        SetTip(btnR, L.T("Тон 587 Гц только в правый канал.", "587 Hz tone in right channel only.", "仅右声道播放 587 Hz 提示音。"));
        SetTip(btnS, L.T("Одновременный тон в оба канала.", "Simultaneous tone in both channels.", "双声道同时播放测试音。"));
        SetTip(btnSweep, L.T("Плавный тон 150 → 2200 Гц для проверки хрипа динамиков.", "Smooth 150 → 2200 Hz sweep to spot speaker rattle.", "150 → 2200 Hz 扫频以听出破音或杂音。"));
        btnL.Click += (_, _) => PlayWavBytesAsync(LaptopCheckupService.BuildStereoTestWav(true, false, 440.0, 520));
        btnR.Click += (_, _) => PlayWavBytesAsync(LaptopCheckupService.BuildStereoTestWav(false, true, 587.33, 520));
        btnS.Click += (_, _) => PlayWavBytesAsync(LaptopCheckupService.BuildStereoTestWav(true, true, 523.25, 520));
        btnSweep.Click += (_, _) => PlayWavBytesAsync(LaptopCheckupService.BuildSweepTestWav(150.0, 2200.0, 2000));
        spkRow.Controls.AddRange([btnL, btnR, btnS, btnSweep]);
        flow.Controls.Add(MakeBody(L.T($"Вывод: {_state.Snapshot.AudioOutputName}", $"Output: {_state.Snapshot.AudioOutputName}", $"输出设备：{_state.Snapshot.AudioOutputName}")));
        flow.Controls.Add(spkRow);

        flow.Controls.Add(MakeBody(L.T($"Микрофон: {_state.Snapshot.AudioInputName}", $"Microphone: {_state.Snapshot.AudioInputName}", $"麦克风：{_state.Snapshot.AudioInputName}")));
        _micLevelBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = _isTestMode ? 35 : 0,
            Width = Math.Min(ThemePalette.Scale(this, 440), GetInnerWidth()),
            Height = ThemePalette.Scale(this, 16),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
        };
        SetTip(_micLevelBar, L.T("Живой уровень громкости микрофона по умолчанию.", "Live input peak level from the default microphone.", "默认麦克风实时输入电平。"));
        flow.Controls.Add(_micLevelBar);

        _lblMicPeak = MakeBody(FormatMicPeakLine(), _state.MicPeakPercent >= 8 ? "accent" : "muted");
        flow.Controls.Add(_lblMicPeak);

        var btnLoop = new Button
        {
            Text = L.T("🎙 Запись 3 с и воспроизведение", "🎙 Record 3s & playback", "🎙 录音 3 秒并回放"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        SetTip(btnLoop, L.T("Запишет 3 с в память (без файлов) и сразу воспроизведёт.", "Records 3 seconds in RAM and plays it back.", "在内存中录音 3 秒并立即回放。"));
        btnLoop.Click += async (_, _) =>
        {
            if (_isTestMode) return;
            CancelMicLoopback();
            var cts = new CancellationTokenSource();
            _micLoopCts = cts;
            btnLoop.Enabled = false;
            btnLoop.Text = L.T("● Идёт запись (3 с)…", "● Recording (3s)…", "● 正在录音 (3 秒)…");
            try
            {
                byte[]? wav = await LaptopCheckupService.RecordMicLoopbackWavAsync(3000, cts.Token).ConfigureAwait(true);
                if (IsDisposed || Disposing || cts.IsCancellationRequested)
                    return;
                if (wav is not null)
                {
                    _state.MicLoopbackVerified = true;
                    btnLoop.Text = L.T("▶ Воспроизведение…", "▶ Playing back…", "▶ 正在回放…");
                    await PlayWavBytesAsync(wav).ConfigureAwait(true);
                    _notify?.Invoke(L.T("Запись с микрофона воспроизведена.", "Microphone loopback finished.", "麦克风回放完成。"));
                }
                else
                {
                    _notify?.Invoke(L.T("Не удалось записать звук с микрофона.", "Could not record from microphone.", "无法录制麦克风音频。"));
                }
            }
            finally
            {
                if (!btnLoop.IsDisposed)
                {
                    btnLoop.Enabled = true;
                    btnLoop.Text = L.T("🎙 Запись 3 с и воспроизведение", "🎙 Record 3s & playback", "🎙 录音 3 秒并回放");
                }
                if (ReferenceEquals(_micLoopCts, cts))
                    _micLoopCts = null;
                cts.Dispose();
            }
        };
        flow.Controls.Add(btnLoop);

        string camList = _state.Snapshot.CameraDevices.Count > 0
            ? string.Join(", ", _state.Snapshot.CameraDevices)
            : L.T("не обнаружена", "not detected", "未检测到");
        flow.Controls.Add(MakeBody(L.T($"Камера: {camList}", $"Camera: {camList}", $"摄像头：{camList}")));
        if (_state.Snapshot.CameraSoftMuted)
        {
            flow.Controls.Add(MakeBody(L.T(
                "⚠ Камера сейчас заглушена программно (F8 / приватность Windows) — включите её перед проверкой.",
                "⚠ Camera is currently soft-muted (F8 / Windows privacy) — unmute before testing.",
                "⚠ 摄像头当前已软件静音（F8 / Windows 隐私设置），请先开启再测试。"), "warning"));
        }

        var btnCam = new Button
        {
            Text = L.T("Открыть «Камеру» Windows", "Open Windows Camera", "打开 Windows 相机"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        SetTip(btnCam, L.T("Запускает встроенное приложение «Камера» для проверки картинки, фокуса и шторки.", "Opens the built-in Windows Camera app to check image quality and shutter.", "打开系统自带“相机”应用以验证画面与镜头遮挡。"));
        btnCam.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("ms-camera:") { UseShellExecute = true }); }
            catch { }
        };
        flow.Controls.Add(btnCam);

        flow.Controls.Add(new Label { Text = L.T("Заметка (необязательно):", "Note (optional):", "备注（可选）："), AutoSize = true });
        var tbNote = new TextBox
        {
            Text = _state.MediaNote,
            Multiline = true,
            WordWrap = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Width = Math.Min(ThemePalette.Scale(this, 560), GetInnerWidth()),
            Height = ThemePalette.Scale(this, 76),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        tbNote.TextChanged += (_, _) => _state.MediaNote = tbNote.Text.Trim();
        flow.Controls.Add(tbNote);

        flow.Controls.Add(BuildOutcomeSelector(_state.MediaOutcome, o => _state.MediaOutcome = o));

        if (!_isTestMode)
            StartMicMeter();
    }

    private string FormatMicPeakLine()
        => _state.MicPeakPercent >= 8
            ? L.T($"Пик: {_state.MicPeakPercent}%  ✓ Сигнал обнаружен", $"Peak: {_state.MicPeakPercent}%  ✓ Signal detected", $"峰值：{_state.MicPeakPercent}%  ✓ 检测到信号")
            : L.T($"Пик: {_state.MicPeakPercent}% (произнесите пару слов)", $"Peak: {_state.MicPeakPercent}% (speak to test)", $"峰值：{_state.MicPeakPercent}%（请说话测试）");

    private void CancelMicLoopback()
    {
        try { _micLoopCts?.Cancel(); } catch { }
    }

    private void StartMicMeter()
    {
        StopMicMeter();
        try
        {
            _micEnumerator = CoreAudio.CreateEnumerator();
            if (CoreAudio.IsComSuccess(_micEnumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowCapture, CoreAudio.RoleConsole, out _micDevice)) && _micDevice is not null)
            {
                Guid iid = IidAudioMeterInformation;
                if (CoreAudio.IsComSuccess(_micDevice.Activate(ref iid, CoreAudio.ClsCtxInprocServer, IntPtr.Zero, out object? meterObj)) && meterObj is IAudioMeterInformation meter)
                    _micMeter = meter;
            }
        }
        catch { }

        if (_micMeter is null)
        {
            if (_lblMicPeak is { IsDisposed: false })
            {
                _lblMicPeak.Text = L.T(
                    "Микрофон недоступен или доступ запрещён в настройках Windows.",
                    "Microphone unavailable or blocked in Windows privacy settings.",
                    "麦克风不可用或已被 Windows 隐私设置阻止。");
                _lblMicPeak.Tag = "warning";
                ThemePalette.Apply(_lblMicPeak);
            }
            return;
        }

        _micTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _micTimer.Tick += (_, _) =>
        {
            if (_micMeter is null || _micLevelBar is null || _micLevelBar.IsDisposed)
                return;
            try
            {
                if (CoreAudio.IsComSuccess(_micMeter.GetPeakValue(out float peak)))
                {
                    int val = Math.Clamp((int)Math.Round(peak * 100f), 0, 100);
                    _micLevelBar.Value = val;
                    if (val > _state.MicPeakPercent)
                    {
                        _state.MicPeakPercent = val;
                        if (_lblMicPeak is { IsDisposed: false })
                        {
                            _lblMicPeak.Text = FormatMicPeakLine();
                            if (val >= 8)
                            {
                                _lblMicPeak.Tag = "accent";
                                ThemePalette.Apply(_lblMicPeak);
                            }
                        }
                    }
                }
            }
            catch { }
        };
        _micTimer.Start();
    }

    private void StopMicMeter()
    {
        if (_micTimer is not null)
        {
            _micTimer.Stop();
            _micTimer.Dispose();
            _micTimer = null;
        }
        if (_micMeter is not null)
        {
            try { Marshal.ReleaseComObject(_micMeter); } catch { }
            _micMeter = null;
        }
        if (_micDevice is not null)
        {
            try { Marshal.ReleaseComObject(_micDevice); } catch { }
            _micDevice = null;
        }
        if (_micEnumerator is not null)
        {
            try { Marshal.ReleaseComObject(_micEnumerator); } catch { }
            _micEnumerator = null;
        }
    }

    private void BuildStepThermal(FlowLayoutPanel flow)
    {
        flow.SuspendLayout();
        try
        {
            BuildStepThermalCore(flow);
        }
        finally
        {
            flow.ResumeLayout(false);
        }
    }

    private void BuildStepThermalCore(FlowLayoutPanel flow)
    {
        (int DashboardW, int LeftColW, int RightColW, bool SideBySide) ComputeStep5LayoutWidths(int innerW)
        {
            int dashboardW = Math.Max(ThemePalette.Scale(this, 260), Math.Min(innerW, ThemePalette.Scale(this, 1240)));
            bool sideBySide = dashboardW >= ThemePalette.Scale(this, 900);
            int gapW = ThemePalette.Scale(this, 10);
            int leftColW = sideBySide
                ? Math.Max(ThemePalette.Scale(this, 360), (int)Math.Round((dashboardW - gapW) * 0.43))
                : dashboardW;
            int rightColW = sideBySide
                ? Math.Max(ThemePalette.Scale(this, 420), dashboardW - gapW - leftColW)
                : dashboardW;
            return (dashboardW, leftColW, rightColW, sideBySide);
        }

        BufferedFlowLayoutPanel CreateDashboardCard(string name, int width, Padding padding, Padding margin)
        {
            return new RoundedCardFlowPanel
            {
                Name = name,
                Tag = "deck-card",
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(width, 0),
                MaximumSize = new Size(width, 0),
                Padding = padding,
                Margin = margin
            };
        }

        var initLayout = ComputeStep5LayoutWidths(GetInnerWidth());
        int initContentW = initLayout.DashboardW;
        int cardPadX = ThemePalette.Scale(this, 11);
        int cardPadY = ThemePalette.Scale(this, 9);
        int initCardInnerW = Math.Max(ThemePalette.Scale(this, 220), initContentW - cardPadX * 2 - ThemePalette.Scale(this, 2));
        int initLeftColW = initLayout.LeftColW;
        int initRightColW = initLayout.RightColW;

        var hwCap = HardwareCapabilities.Current;
        bool effectiveHasDgpu = _hasDiscreteGpuOverrideForTest ?? hwCap.HasDiscreteNvidiaGpu;
        bool IsDgpuDisabledNow()
        {
            if (!effectiveHasDgpu)
                return false;
            if (_dgpuDisabledOverrideForTest.HasValue)
                return _dgpuDisabledOverrideForTest.Value;
            if (_isTestMode)
                return false;
            return !LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.GetDgpuPowerState());
        }
        bool IsDgpuUsableNow() => effectiveHasDgpu && !IsDgpuDisabledNow();

        var modeOptions = LaptopCheckupService.GetAvailableBenchmarkModes(effectiveHasDgpu);
        if (!modeOptions.Any(o => o.Mode == _selectedBenchmarkMode))
            _selectedBenchmarkMode = BenchmarkRunMode.ComboSequential;
        if (_selectedBenchmarkMode == BenchmarkRunMode.DiscreteGpu && !IsDgpuUsableNow())
            _selectedBenchmarkMode = BenchmarkRunMode.IntegratedGpu;

        // ==================== CARD 1: Unified Launch & Controls Card ====================
        var pnlLaunchCard = CreateDashboardCard(
            "pnlStep5LaunchCard",
            initContentW,
            new Padding(cardPadX, cardPadY, cardPadX, cardPadY),
            ThemePalette.ScalePadding(this, 0, 0, 0, 8));

        var banner = new BenchmarkStatusBanner
        {
            Width = initCardInnerW,
            Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 2)
        };

        // Visual mode selector tiles: 1 full-width Hero "Full Combo" tile on top + balanced row of single-chip tiles below.
        var modeTilesPanel = new FlowLayoutPanel
        {
            Name = "pnlThermalModeTiles",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initCardInnerW, 0),
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };

        string BuildTileTitle(BenchmarkRunMode m) => m switch
        {
            BenchmarkRunMode.SingleCore => "CPU Single-Core",
            BenchmarkRunMode.MultiCore => "CPU Multi-Core",
            BenchmarkRunMode.DiscreteGpu => L.T("dGPU (дискретная)", "dGPU (discrete)", "dGPU 独显"),
            BenchmarkRunMode.IntegratedGpu => L.T("iGPU (встроенная)", "iGPU (integrated)", "iGPU 核显"),
            _ => L.T("◆ Полный Комбо", "◆ Full Combo", "◆ 完整组合测试")
        };

        string BuildTileBadge(BenchmarkRunMode m)
        {
            if (m != BenchmarkRunMode.ComboSequential)
                return "";
            bool dgpuUsable = IsDgpuUsableNow();
            string dur = LaptopCheckupService.FormatEstimatedDurationShort(m, false, dgpuUsable);
            return $"⏱ {dur}";
        }

        string BuildTileSubtitle(BenchmarkRunMode m)
        {
            bool dgpuUsable = IsDgpuUsableNow();
            string dur = LaptopCheckupService.FormatEstimatedDurationShort(m, false, dgpuUsable);
            return m switch
            {
                BenchmarkRunMode.SingleCore => L.T($"1 ядро · {dur}", $"1 core · {dur}", $"单核 · {dur}"),
                BenchmarkRunMode.MultiCore => L.T($"Все ядра · {dur}", $"All cores · {dur}", $"全核心 · {dur}"),
                BenchmarkRunMode.DiscreteGpu => dgpuUsable
                    ? $"D3D11 1440p · {dur}"
                    : L.T("Отключена (ECO)", "Disabled (ECO)", "已禁用 (ECO)"),
                BenchmarkRunMode.IntegratedGpu => $"D3D11 1440p · {dur}",
                _ => dgpuUsable
                    ? L.T("4 этапа: SC → MC → dGPU → CPU + dGPU · все баллы, охлаждение и ⚡ Вт",
                          "4 stages: SC → MC → dGPU → CPU + dGPU · scores, cooling & ⚡ W",
                          "4 阶段：SC → MC → 独显 → 双烤 · 性能分、散热与 ⚡ W")
                    : L.T("4 этапа: SC → MC → iGPU → CPU + iGPU · все баллы, охлаждение и ⚡ Вт",
                          "4 stages: SC → MC → iGPU → CPU + iGPU · scores, cooling & ⚡ W",
                          "4 阶段：SC → MC → 核显 → 双烤 · 性能分、散热与 ⚡ W")
            };
        }

        string BuildTileTooltip(BenchmarkRunMode m)
        {
            bool dgpuUsable = IsDgpuUsableNow();
            return m switch
            {
                BenchmarkRunMode.SingleCore => L.T("Быстрая проверка пиковой скорости 1 ядра (~35 с).", "Quick single-core speed test (~35s).", "快速单核性能测试（约 35 秒）。"),
                BenchmarkRunMode.MultiCore => L.T("Полная нагрузка всех ядер CPU: 60 с прогрев, 120 с замер и 20 с остывание.", "Full all-core CPU load: 60s warm-up, 120s measure, and 20s cool-down.", "全核 CPU 压力测试：60 秒预热、120 秒测量与 20 秒降温。"),
                BenchmarkRunMode.DiscreteGpu => dgpuUsable
                    ? L.T("Тест дискретной видеокарты (2560×1440, 3D + вычисления) + проверка VRAM.", "Discrete GPU stress (2560×1440, 3D + compute) + VRAM check.", "独立显卡压力测试（2560×1440，3D + 计算）与显存校验。")
                    : L.T("Дискретная видеокарта отключена (режим ЭКО / экономия батареи). Включите dGPU в трее или Пульте, чтобы протестировать её.", "Discrete GPU is disabled (ECO / battery saver). Enable dGPU in tray or Control Deck to test it.", "独立显卡当前已禁用（ECO/省电模式）。请在托盘或控制台中启用独显后再测试。"),
                BenchmarkRunMode.IntegratedGpu => L.T("Тест встроенной графики без пробуждения дискретной dGPU.", "Integrated GPU test without waking sleeping dGPU.", "核显测试，不唤醒休眠独显。"),
                _ => dgpuUsable
                    ? L.T("Рекомендуемый единый тест (4 этапа, ~11 мин): SC → MC → dGPU → совместный CPU + dGPU. Сразу даёт чистые баллы, единую оценку охлаждения 0–100 и стабильный общий теплопакет ⚡ Вт.",
                          "Recommended all-in-one benchmark (4 stages, ~11 min): SC → MC → dGPU → simultaneous CPU + dGPU. Delivers clean scores, unified 0–100 cooling score, and sustained thermal budget ⚡ W.",
                          "推荐全能测试（4 阶段，约 11 分钟）：SC → MC → 独显 → 双烤。一次获得纯净性能分、统一散热评分及持续整机散热功耗 ⚡ W。")
                    : L.T("Рекомендуемый единый тест (4 этапа, ~11 мин): SC → MC → iGPU → совместный CPU + iGPU (dGPU отключена). Даёт чистые баллы, единую оценку охлаждения 0–100 и стабильный теплопакет ⚡ Вт.",
                          "Recommended all-in-one benchmark (4 stages, ~11 min): SC → MC → iGPU → simultaneous CPU + iGPU (dGPU disabled). Delivers clean scores, unified 0–100 cooling score, and sustained thermal budget ⚡ W.",
                          "推荐全能测试（4 阶段，约 11 分钟）：SC → MC → 核显 → 双烤（独显已禁用）。一次获得纯净性能分、统一散热评分及持续散热功耗 ⚡ W。")
            };
        }

        var modeTiles = new List<BenchmarkModeTileButton>(modeOptions.Count);
        Action? onModeTileSelected = null;

        void SyncModeTileSizes(int areaW)
        {
            int gap = ThemePalette.Scale(this, 6);
            int usableW = Math.Max(ThemePalette.Scale(this, 220), areaW);
            int heroH = ThemePalette.Scale(this, 48);
            int tileH = ThemePalette.Scale(this, 44);
            modeTilesPanel.MinimumSize = new Size(usableW, 0);
            modeTilesPanel.MaximumSize = new Size(usableW, 0);

            var singleTiles = modeTiles.Where(t => t.Mode != BenchmarkRunMode.ComboSequential).ToList();
            foreach (var hero in modeTiles.Where(t => t.Mode == BenchmarkRunMode.ComboSequential))
            {
                hero.Size = new Size(usableW, heroH);
                hero.Margin = new Padding(0, 0, 0, gap);
            }

            int singleCount = singleTiles.Count;
            if (singleCount == 0)
                return;
            int cols = singleCount >= 4
                ? (usableW >= ThemePalette.Scale(this, 680) ? 4 : 2)
                : (usableW >= ThemePalette.Scale(this, 500) ? singleCount : 2);
            int tileW = Math.Max(ThemePalette.Scale(this, 105), (usableW - gap * (cols - 1)) / cols);
            int lastColW = Math.Max(tileW, usableW - (tileW + gap) * (cols - 1));
            for (int i = 0; i < singleCount; i++)
            {
                var tile = singleTiles[i];
                bool spanFullBottom = singleCount == 3 && cols == 2 && i == 2;
                bool lastInRow = spanFullBottom || (((i + 1) % cols) == 0);
                int w = spanFullBottom ? usableW : (lastInRow ? lastColW : tileW);
                bool lastRow = i >= singleCount - (spanFullBottom ? 1 : (singleCount % cols == 0 ? cols : singleCount % cols));
                tile.Size = new Size(w, tileH);
                tile.Margin = new Padding(0, 0, lastInRow ? 0 : gap, lastRow ? 0 : gap);
            }
        }

        void SyncModeTileAvailability()
        {
            bool dgpuUsable = IsDgpuUsableNow();
            if (!dgpuUsable && _selectedBenchmarkMode == BenchmarkRunMode.DiscreteGpu)
                _selectedBenchmarkMode = BenchmarkRunMode.IntegratedGpu;

            foreach (var tile in modeTiles)
            {
                if (tile.IsDisposed) continue;
                bool available = tile.Mode != BenchmarkRunMode.DiscreteGpu || dgpuUsable;
                if (!_loadRunning)
                {
                    tile.Enabled = available;
                    tile.Cursor = available ? Cursors.Hand : Cursors.Default;
                }
                tile.Selected = tile.Mode == _selectedBenchmarkMode;
                tile.Subtitle = BuildTileSubtitle(tile.Mode);
                tile.BadgeText = BuildTileBadge(tile.Mode);
                SetTip(tile, BuildTileTooltip(tile.Mode));
            }
        }

        foreach (var opt in modeOptions)
        {
            var capturedMode = opt.Mode;
            bool isHeroTile = capturedMode == BenchmarkRunMode.ComboSequential;
            var tile = new BenchmarkModeTileButton(
                capturedMode,
                BuildTileTitle(capturedMode),
                BuildTileSubtitle(capturedMode),
                capturedMode == _selectedBenchmarkMode,
                isHero: isHeroTile,
                badgeText: BuildTileBadge(capturedMode));
            SetTip(tile, BuildTileTooltip(capturedMode));
            tile.Click += (_, _) =>
            {
                if (_loadRunning || !tile.Enabled || _selectedBenchmarkMode == capturedMode)
                    return;
                _selectedBenchmarkMode = capturedMode;
                foreach (var t in modeTiles)
                    t.Selected = t.Mode == capturedMode;
                onModeTileSelected?.Invoke();
            };
            modeTiles.Add(tile);
            modeTilesPanel.Controls.Add(tile);
        }
        SyncModeTileAvailability();
        SyncModeTileSizes(initCardInnerW);

        var launchDivider = new Panel
        {
            Height = 1,
            Width = initCardInnerW,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        launchDivider.Paint += (_, pe) =>
        {
            using var pen = new Pen(ThemePalette.Current.Border, 1f);
            pe.Graphics.DrawLine(pen, 0, 0, launchDivider.Width, 0);
        };

        var controlsRow = new FlowLayoutPanel
        {
            Name = "pnlThermalControlsRow",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 2)
        };

        var btnRunPerf = new Button { Name = "btnThermalRunPerf", Text = L.T("▶ Запустить тест", "▶ Start test", "▶ 开始测试"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 3) };
        var btnStop = new Button { Text = L.T("■ Стоп", "■ Stop", "■ 停止"), Enabled = false, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 3) };
        controlsRow.Controls.AddRange([btnRunPerf, btnStop]);

        SetTip(btnRunPerf, L.T("Запускает выбранный режим бенчмарка по единому стандарту замера.", "Runs the selected benchmark mode using the unified measurement standard.", "按统一测量标准运行当前所选基准测试模式。"));

        // Settings bar: quick links to NVIDIA OC & CPU / Turbo Boost + max mode / CPU cap unlock + Admin sensors tile (strictly D3cold-safe).
        (bool NeedsBiosMax, bool NeedsCpuUnlock) ResolveMaxPrepState()
        {
            if (_isTestMode)
                return (false, false);
            bool biosNeeds = hwCap.HasHonorWmi && !LaptopCheckupService.IsCurrentPowerModeMax();
            bool cpuNeeds = GpuController.IsCpuLimitedForBenchmark();
            return (biosNeeds, cpuNeeds);
        }
        var initialMaxPrep = ResolveMaxPrepState();
        var settingsBar = new FlowLayoutPanel
        {
            Name = "pnlThermalSettingsBar",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        var btnOpenGpuOc = new Button
        {
            Name = "btnThermalOpenGpuOc",
            Text = L.T("Разгон GPU…", "GPU Overclock…", "GPU 超频…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 3),
            Visible = hwCap.HasDiscreteNvidiaGpu
        };
        SetTip(btnOpenGpuOc, L.T("Открыть окно разгона и лимитов NVIDIA GPU.", "Open NVIDIA GPU overclock and limit settings.", "打开 NVIDIA GPU 超频与限制设置。"));
        var btnOpenCpuSettings = new Button
        {
            Name = "btnThermalOpenCpuSettings",
            Text = L.T("CPU / Turbo…", "CPU / Turbo…", "CPU / 睿频…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 3)
        };
        SetTip(btnOpenCpuSettings, L.T("Открыть настройки режима BIOS, Turbo Boost и графики.", "Open BIOS mode, Turbo Boost, and graphics settings.", "打开 BIOS 模式、睿频与显卡设置。"));
        var btnPrepMaxMode = new Button
        {
            Name = "btnThermalPrepMaxMode",
            Text = L.T("⚡ Макс. режим на тест", "⚡ Max mode for test", "⚡ 测试切换最高模式"),
            Font = ThemePalette.SmallBoldFont,
            Tag = "keep-color",
            FlatStyle = FlatStyle.Flat,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 3),
            Visible = initialMaxPrep.NeedsBiosMax || initialMaxPrep.NeedsCpuUnlock
        };
        var lblCpuUnlockedBadge = new Label
        {
            Name = "lblThermalCpuUnlocked",
            AutoSize = true,
            Font = ThemePalette.SmallBoldFont,
            Tag = "keep-color",
            Padding = ThemePalette.ScalePadding(this, 8, 4, 8, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 3),
            Visible = false
        };
        void ApplyPrepMaxModeButtonColors()
        {
            if (btnPrepMaxMode.IsDisposed)
                return;
            bool isDark = ThemePalette.Current.IsDark;
            btnPrepMaxMode.BackColor = isDark ? Color.FromArgb(72, 48, 18) : Color.FromArgb(254, 243, 199);
            btnPrepMaxMode.ForeColor = isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(146, 64, 14);
            btnPrepMaxMode.FlatAppearance.BorderSize = 1;
            btnPrepMaxMode.FlatAppearance.BorderColor = isDark ? Color.FromArgb(217, 155, 38) : Color.FromArgb(217, 119, 6);
            btnPrepMaxMode.FlatAppearance.MouseOverBackColor = isDark ? Color.FromArgb(92, 60, 22) : Color.FromArgb(253, 230, 138);
            btnPrepMaxMode.FlatAppearance.MouseDownBackColor = isDark ? Color.FromArgb(110, 72, 26) : Color.FromArgb(252, 211, 77);
            if (!lblCpuUnlockedBadge.IsDisposed)
            {
                lblCpuUnlockedBadge.BackColor = isDark ? Color.FromArgb(20, 62, 42) : Color.FromArgb(220, 252, 231);
                lblCpuUnlockedBadge.ForeColor = isDark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(22, 101, 52);
            }
        }
        void SyncPrepMaxModeButton()
        {
            if (btnPrepMaxMode.IsDisposed)
                return;
            var (needsBios, needsCpu) = ResolveMaxPrepState();
            bool visible = needsBios || needsCpu;
            if (needsBios && needsCpu)
            {
                btnPrepMaxMode.Text = L.T("⚡ Макс. режим + CPU на тест", "⚡ Max mode + CPU for test", "⚡ 测试开启最高模式与 CPU");
                SetTip(btnPrepMaxMode, L.T(
                    "Включает макс. режим BIOS, режим питания Windows «Макс. производительность» и снимает лимит частоты/Turbo CPU на время теста, потом возвращает прежние настройки.",
                    "Enables max BIOS mode, Windows Best Performance power mode, and unlocks CPU Turbo/frequency caps for the test, then restores previous settings.",
                    "测试期间开启最高 BIOS 模式、Windows 最佳性能模式并解除 CPU 睿频/频率限制，测后自动恢复。"));
            }
            else if (needsCpu)
            {
                btnPrepMaxMode.Text = L.T("⚡ Снять лимит CPU на тест", "⚡ Unlock CPU cap for test", "⚡ 测试期间解除 CPU 限制");
                SetTip(btnPrepMaxMode, L.T(
                    "Временно включает полный Turbo Boost, режим питания Windows «Макс. производительность» и снимает потолок частоты CPU (например, от игрового профиля) на время теста, потом возвращает обратно.",
                    "Temporarily enables full Turbo Boost, Windows Best Performance power mode, and removes the CPU frequency cap (e.g. from Gaming profile) for the test, then restores it.",
                    "测试期间临时开启完整睿频、Windows 最佳性能模式并解除 CPU 频率上限（如游戏模式限制），测后自动恢复。"));
            }
            else
            {
                btnPrepMaxMode.Text = L.T("⚡ Макс. режим на тест", "⚡ Max mode for test", "⚡ 测试切换最高模式");
                SetTip(btnPrepMaxMode, L.T(
                    "Включает максимальный режим на время теста, потом возвращает прежний.",
                    "Enables max power mode for the test and restores it afterward.",
                    "测试期间切换最高模式，结束后自动恢复。"));
            }
            ApplyPrepMaxModeButtonColors();
            btnPrepMaxMode.Visible = visible;
            if (!lblCpuUnlockedBadge.IsDisposed)
            {
                bool hasCpuUnlock = _pendingRestoreCpuSnapshot is not null;
                bool hasBiosUnlock = _pendingRestorePowerModeCode.HasValue;
                bool showBadge = hasCpuUnlock || hasBiosUnlock;
                if (showBadge)
                {
                    lblCpuUnlockedBadge.Text = (hasBiosUnlock && hasCpuUnlock)
                        ? L.T("✓ Макс. режим и лимит CPU сняты (до конца теста)", "✓ Max mode & CPU unlocked (until test ends)", "✓ 已开启最高模式并解除 CPU 限制（测后恢复）")
                        : hasCpuUnlock
                            ? L.T("✓ Лимит CPU снят (до конца теста)", "✓ CPU cap unlocked (until test ends)", "✓ 已解除 CPU 限制（测后恢复）")
                            : L.T("✓ Макс. режим BIOS активен (до конца теста)", "✓ Max BIOS mode active (until test ends)", "✓ 已开启最高 BIOS 模式（测后恢复）");
                    SetTip(lblCpuUnlockedBadge, L.T(
                        "Временное снятие ограничений на время одного прогона. Прежние настройки профиля и режима питания Windows вернутся автоматически после теста или закрытия окна.",
                        "Temporary unlock for the upcoming benchmark run. Your previous profile and Windows power mode will restore automatically after the test or when closing this window.",
                        "本次测试期间已临时解除限制。测试结束或关闭窗口后将自动恢复原有配置与 Windows 电源模式。"));
                }
                lblCpuUnlockedBadge.Visible = showBadge;
            }
        }
        SyncPrepMaxModeButton();
        var adminTile = BuildAdminSensorsTile();
        controlsRow.Controls.AddRange([btnPrepMaxMode, lblCpuUnlockedBadge]);

        var lblLiveSettings = new Label
        {
            Name = "lblThermalLiveSettings",
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 2, 2, 0, 0)
        };

        string FormatLiveSettingsSummary()
        {
            string bios = LaptopCheckupService.FormatPowerModeLabel(LaptopCheckupService.CaptureCurrentPowerModeKey());
            bool onAcNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var cpuAudit = _isTestMode ? default : GpuController.ReadCpuPowerAuditState(onAcNow);
            var effectiveTurbo = GpuController.CurrentEffectiveTurboBoostMode;
            if (!_isTestMode && effectiveTurbo == GpuController.CpuTurboMode.Enabled
                && GpuController.ClassifyTurboBoostMode(cpuAudit.BoostMode, cpuAudit.MaxFreqMhz, cpuAudit.MaxFreq1Mhz) is { } planTurbo)
                effectiveTurbo = planTurbo;
            string turbo = FormatTurboModeShort(effectiveTurbo);
            int? effCapMhz = GpuController.CurrentEffectiveCpuMaxFreqMhz is { } sc && sc > 0
                ? sc
                : (cpuAudit.MaxFreqMhz is > 0 ? cpuAudit.MaxFreqMhz : (cpuAudit.MaxFreq1Mhz is > 0 ? cpuAudit.MaxFreq1Mhz : null));
            string cpuCap = effCapMhz is > 0
                ? $"{effCapMhz.Value} MHz"
                : L.T("без лимита", "no cap", "无限制");
            var parts = new List<string>(6)
            {
                L.T($"BIOS: {bios}", $"BIOS: {bios}", $"BIOS：{bios}"),
                L.T($"Turbo: {turbo}", $"Turbo: {turbo}", $"睿频：{turbo}"),
                L.T($"Лимит CPU: {cpuCap}", $"CPU cap: {cpuCap}", $"CPU 上限：{cpuCap}")
            };
            if (!_isTestMode && cpuAudit.MaxThrottlePercent is > 0 and < 100)
                parts.Add($"CPU ≤{cpuAudit.MaxThrottlePercent.Value}%");
            if (!_isTestMode && cpuAudit.PerfEppPercent is >= 65 and <= 100)
                parts.Add($"EPP {cpuAudit.PerfEppPercent.Value}%");
            if (effectiveHasDgpu)
            {
                if (IsDgpuDisabledNow())
                {
                    parts.Add(L.T("dGPU: отключена (ECO)", "dGPU: disabled (ECO)", "dGPU：已禁用 (ECO)"));
                }
                else
                {
                    int cMhz = GpuOverclockController.LastKnownCoreMhz;
                    int mMhz = GpuOverclockController.LastKnownMemMhz;
                    int limMhz = GpuOverclockController.LastKnownClockLimitMhz;
                    string gpuTuning = LaptopCheckupService.FormatGpuTuningShort(cMhz != 0 || mMhz != 0, cMhz, mMhz, limMhz);
                    parts.Add(gpuTuning == L.T("Сток", "Stock", "默认")
                        ? L.T("GPU: сток", "GPU: stock", "GPU：默认")
                        : gpuTuning);
                }
            }
            return string.Join("  •  ", parts);
        }
        lblLiveSettings.Text = FormatLiveSettingsSummary();

        var chkOverheatAutoStop = new CheckBox
        {
            Name = "chkOverheatAutoStop",
            Text = L.T("Автостоп ≥105°", "Auto-stop ≥105°", "过热停止 ≥105°"),
            Checked = _overheatAutoStopEnabled,
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(this, 4, 4, 0, 2)
        };
        chkOverheatAutoStop.CheckedChanged += (_, _) => _overheatAutoStopEnabled = chkOverheatAutoStop.Checked;
        SetTip(chkOverheatAutoStop, L.T(
            "У CPU и BIOS уже есть встроенная аппаратная защита от перегрева. Включите эту опцию для бережной проверки б/у ноутбука (остановит тест при CPU ≥ 105 °C, dGPU ≥ 92 °C, iGPU ≥ 102 °C или АКБ ≥ 50 °C 10 секунд подряд).",
            "Your CPU and BIOS already have built-in hardware overheat protection. Enable this for a gentle used-laptop check (stops if CPU ≥ 105 °C, dGPU ≥ 92 °C, iGPU ≥ 102 °C, or battery ≥ 50 °C for 10s straight).",
            "CPU 与 BIOS 已内置硬件过热保护。检测二手笔记本时可勾选此项以启用温和保护（CPU ≥ 105 °C、dGPU ≥ 92 °C、iGPU ≥ 102 °C 或电池 ≥ 50 °C 持续 10 秒时停止）。"));
        settingsBar.Controls.AddRange([btnOpenGpuOc, btnOpenCpuSettings, adminTile, chkOverheatAutoStop]);

        var launchActionWrap = new FlowLayoutPanel
        {
            Name = "pnlThermalActionStrip",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initCardInnerW, 0),
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = Padding.Empty
        };
        launchActionWrap.Controls.AddRange([controlsRow, settingsBar]);

        pnlLaunchCard.Controls.AddRange([modeTilesPanel, launchDivider, launchActionWrap, banner, lblLiveSettings]);
        flow.Controls.Add(pnlLaunchCard);

        // ==================== CARD 2: Unified Chart Card ====================
        var pnlChartCard = CreateDashboardCard(
            "pnlStep5ChartCard",
            initContentW,
            new Padding(cardPadX, cardPadY, cardPadX, cardPadY),
            ThemePalette.ScalePadding(this, 0, 0, 0, 8));

        var chartHeaderWrap = new FlowLayoutPanel
        {
            Name = "pnlThermalChartHeader",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initCardInnerW, 0),
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };

        // Chart mode tabs inside card header
        var chartModeBar = new FlowLayoutPanel
        {
            Name = "pnlThermalChartModes",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 12, 2)
        };
        var btnModeTemps = new Button { Name = "btnChartModeTemps", Text = L.T("Температуры", "Temperatures", "温度"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
        var btnModePower = new Button { Name = "btnChartModePower", Text = L.T("Мощность и частоты", "Power & Clocks", "功耗与频率"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
        var btnModePerf = new Button { Name = "btnChartModePerf", Text = L.T("Производительность", "Performance", "性能"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
        var btnModeCool = new Button { Name = "btnChartModeCooling", Text = L.T("Кулеры (RPM)", "Fans (RPM)", "风扇转速 (RPM)"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2) };
        SetTip(btnModeTemps, L.T("График нагрева CPU, GPU и порога 100 °C.", "CPU, GPU temps and the 100 °C line.", "CPU、GPU 温度及 100 °C 警戒线。"));
        SetTip(btnModePower, L.T("Мощность CPU/GPU (Вт) и частота CPU (ГГц).", "CPU/GPU wattage and CPU clock (GHz).", "CPU/GPU 功耗与 CPU 频率。"));
        SetTip(btnModePerf, L.T("Динамика производительности (MOps/s, FPS) и линия плато.", "Throughput (MOps/s, FPS) and plateau line.", "性能曲线（MOps/s、FPS）与稳态平均线。"));
        SetTip(btnModeCool, L.T("Обороты кулеров (RPM) во времени.", "Fan speeds (RPM) over time.", "风扇转速（RPM）变化曲线。"));
        chartModeBar.Controls.AddRange([btnModeTemps, btnModePower, btnModePerf, btnModeCool]);

        var chartSeriesRow = new FlowLayoutPanel
        {
            Name = "pnlThermalChartSeries",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 3, 0, 2)
        };
        chartHeaderWrap.Controls.AddRange([chartModeBar, chartSeriesRow]);

        var chart = new ThermalChartCanvas
        {
            Width = initCardInnerW,
            Height = ThemePalette.Scale(this, 185),
            Margin = Padding.Empty,
            ChartMode = _thermalChartMode
        };
        foreach (var kv in _chartSeriesState)
            chart.SetSeriesEnabled(kv.Key, kv.Value);
        if (_state.ThermalResult?.Samples is { Count: >= 2 } existingSamples)
            chart.SetSamples(existingSamples);

        pnlChartCard.Controls.AddRange([chartHeaderWrap, chart]);

        Color ResolveSeriesAccentColor(string key)
        {
            bool isDark = ThemePalette.Current.IsDark;
            return key switch
            {
                "cpu_temp" => isDark ? Color.FromArgb(251, 146, 60) : Color.FromArgb(194, 65, 12),
                "gpu_temp" => isDark ? Color.FromArgb(192, 132, 252) : Color.FromArgb(126, 34, 206),
                "limit_95" => isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(185, 28, 28),
                "cpu_w" => isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(3, 105, 161),
                "gpu_w" => isDark ? Color.FromArgb(192, 132, 252) : Color.FromArgb(126, 34, 206),
                "cpu_ghz" => isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61),
                "cpu_perf" => isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9),
                "gpu_perf" => isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(3, 105, 161),
                "plateau" => isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(161, 98, 7),
                "fan1" => isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(3, 105, 161),
                "fan2" => isDark ? Color.FromArgb(45, 212, 191) : Color.FromArgb(15, 118, 110),
                _ => ThemePalette.Current.Foreground
            };
        }

        int lastChartSeriesMask = -1;
        void SyncChartSeriesVisibility()
        {
            if (chartSeriesRow.IsDisposed || chart.IsDisposed)
                return;
            int mask = 0;
            int bit = 1;
            bool anyChanged = false;
            bool hasSamples = chart.HasAnySamples;
            foreach (Control ctrl in chartSeriesRow.Controls)
            {
                if (ctrl is CheckBox cb && cb.AccessibleDescription is { Length: > 0 } key)
                {
                    bool wantVis = !hasSamples || chart.HasDataForSeries(key);
                    if (wantVis) mask |= bit;
                    if (cb.Visible != wantVis)
                    {
                        cb.Visible = wantVis;
                        anyChanged = true;
                    }
                    string baseLabel = cb.AccessibleName ?? cb.Text;
                    string wantText = baseLabel + (wantVis ? (chart.GetSeriesSummarySuffix(key) ?? "") : "");
                    if (cb.Text != wantText)
                    {
                        cb.Text = wantText;
                        anyChanged = true;
                    }
                    bit <<= 1;
                }
            }
            if (anyChanged || mask != lastChartSeriesMask)
            {
                lastChartSeriesMask = mask;
                chartSeriesRow.PerformLayout();
            }
        }

        void RebuildChartSeriesCheckboxes()
        {
            chartSeriesRow.SuspendLayout();
            try
            {
                for (int i = chartSeriesRow.Controls.Count - 1; i >= 0; i--)
                {
                    var old = chartSeriesRow.Controls[i];
                    chartSeriesRow.Controls.RemoveAt(i);
                    old.Dispose();
                }

                (string Name, string Key, string Label)[] defs = _thermalChartMode switch
                {
                    ThermalChartMode.Temperatures =>
                    [
                        ("chkSeriesCpuTemp", "cpu_temp", "● CPU °C"),
                        ("chkSeriesGpuTemp", "gpu_temp", "● GPU °C"),
                        ("chkSeriesLimit95", "limit_95", L.T("● Линия 100 °C", "● 100 °C line", "● 100 °C 辅助线"))
                    ],
                    ThermalChartMode.PowerAndClocks =>
                    [
                        ("chkSeriesCpuWatts", "cpu_w", L.T("● CPU Вт", "● CPU W", "● CPU 功耗")),
                        ("chkSeriesGpuWatts", "gpu_w", L.T("● GPU Вт", "● GPU W", "● GPU 功耗")),
                        ("chkSeriesCpuGhz", "cpu_ghz", L.T("● CPU ГГц", "● CPU GHz", "● CPU 频率"))
                    ],
                    ThermalChartMode.Performance =>
                    [
                        ("chkSeriesCpuPerf", "cpu_perf", "● CPU MOps/s"),
                        ("chkSeriesGpuPerf", "gpu_perf", L.T("● GPU (раб. ед./с)", "● GPU (WU/s)", "● GPU（工作量/秒）")),
                        ("chkSeriesPlateau", "plateau", L.T("● Удержание плато", "● Plateau hold", "● 稳态基准线"))
                    ],
                    _ =>
                    [
                        ("chkSeriesFan1", "fan1", L.T("● Кулер 1 RPM", "● Fan 1 RPM", "● 风扇 1 RPM")),
                        ("chkSeriesFan2", "fan2", L.T("● Кулер 2 RPM", "● Fan 2 RPM", "● 风扇 2 RPM"))
                    ]
                };

                bool hasSamples = chart.HasAnySamples;
                foreach (var (name, key, label) in defs)
                {
                    var capturedKey = key;
                    var cb = new CheckBox
                    {
                        Name = name,
                        Text = label + (hasSamples ? (chart.GetSeriesSummarySuffix(key) ?? "") : ""),
                        AccessibleName = label,
                        AccessibleDescription = key,
                        Checked = _chartSeriesState.GetValueOrDefault(key, true),
                        Visible = !hasSamples || chart.HasDataForSeries(key),
                        AutoSize = true,
                        Font = ThemePalette.SmallFont,
                        Tag = "keep-color",
                        ForeColor = ResolveSeriesAccentColor(key),
                        BackColor = Color.Transparent,
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 12, 2)
                    };
                    cb.CheckedChanged += (_, _) =>
                    {
                        _chartSeriesState[capturedKey] = cb.Checked;
                        chart.SetSeriesEnabled(capturedKey, cb.Checked);
                    };
                    if (capturedKey == "limit_95")
                    {
                        SetTip(cb, L.T(
                            "Только отображает красную линию 100 °C на графике — тест не останавливает.",
                            "Only toggles the red 100 °C guide line on the chart — does not stop the test.",
                            "仅控制图表中的 100 °C 红色参考线显示，不会自动停止测试。"));
                    }
                    chartSeriesRow.Controls.Add(cb);
                }
                lastChartSeriesMask = -1;
            }
            finally
            {
                chartSeriesRow.ResumeLayout(true);
            }
        }

        void SetChartMode(ThermalChartMode mode)
        {
            _thermalChartMode = mode;
            chart.ChartMode = mode;
            btnModeTemps.Tag = mode == ThermalChartMode.Temperatures ? "primary" : null;
            btnModePower.Tag = mode == ThermalChartMode.PowerAndClocks ? "primary" : null;
            btnModePerf.Tag = mode == ThermalChartMode.Performance ? "primary" : null;
            btnModeCool.Tag = mode == ThermalChartMode.Cooling ? "primary" : null;
            ThemePalette.Apply(btnModeTemps);
            ThemePalette.Apply(btnModePower);
            ThemePalette.Apply(btnModePerf);
            ThemePalette.Apply(btnModeCool);
            RebuildChartSeriesCheckboxes();
        }

        btnModeTemps.Click += (_, _) => SetChartMode(ThermalChartMode.Temperatures);
        btnModePower.Click += (_, _) => SetChartMode(ThermalChartMode.PowerAndClocks);
        btnModePerf.Click += (_, _) => SetChartMode(ThermalChartMode.Performance);
        btnModeCool.Click += (_, _) => SetChartMode(ThermalChartMode.Cooling);
        SetChartMode(_thermalChartMode);

        // ==================== Always-Visible Hero Performance Score Strip (Above Chart) ====================
        // Order: CPU | dGPU | iGPU | Overall (Combo) on hybrid laptops; CPU | iGPU | Overall (Combo) on iGPU-only laptops.
        var pnlScores = new FlowLayoutPanel
        {
            Name = "pnlThermalScores",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initContentW, 0),
            MaximumSize = new Size(initContentW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 8),
            Visible = true
        };

        Color ResolveHeroComboAccent() => ThemePalette.Current.IsDark ? Color.FromArgb(96, 185, 255) : Color.FromArgb(2, 106, 196);
        Color ResolveHeroCpuAccent() => ThemePalette.Current.IsDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
        Color ResolveHeroDgpuAccent() => ThemePalette.Current.IsDark ? Color.FromArgb(196, 181, 253) : Color.FromArgb(109, 40, 217);
        Color ResolveHeroIgpuAccent() => ThemePalette.Current.IsDark ? Color.FromArgb(45, 212, 191) : Color.FromArgb(15, 118, 110);
        Color activeCoolingCardAccent = ThemePalette.Current.IsDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(22, 163, 74);

        BufferedFlowLayoutPanel CreateHeroKpiCard(string cardName, Func<Color> accentResolver, bool featured)
        {
            return new RoundedCardFlowPanel
            {
                Name = cardName,
                Tag = "deck-card",
                TopAccentResolver = accentResolver,
                Featured = featured,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(ThemePalette.Scale(this, 180), 0),
                MaximumSize = new Size(ThemePalette.Scale(this, 180), 0),
                Padding = ThemePalette.ScalePadding(this, 13, 12, 13, 10),
                Margin = Padding.Empty
            };
        }

        (BufferedFlowLayoutPanel Card, Label Title, Label Value, Label Sub) MakeKpiCard(
            string cardName,
            string titleText,
            Func<Color> accentResolver,
            Font valueFont,
            bool featured = false,
            string? valueName = null)
        {
            var card = CreateHeroKpiCard(cardName, accentResolver, featured);
            var lblT = new Label
            {
                Text = titleText,
                Font = ThemePalette.SmallBoldFont,
                Tag = "muted",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            };
            var lblV = new Label
            {
                Name = valueName ?? (cardName + "_Val"),
                Text = "—",
                Font = valueFont,
                Tag = "keep-color",
                ForeColor = accentResolver(),
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            };
            var lblS = new Label
            {
                Text = "",
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                Margin = Padding.Empty
            };
            card.Controls.AddRange([lblT, lblV, lblS]);
            return (card, lblT, lblV, lblS);
        }

        static string CleanShortGpuLabel(string? rawName, string fallback)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return fallback;
            string s = rawName
                .Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
                .Replace(" Laptop GPU", "", StringComparison.OrdinalIgnoreCase)
                .Replace(" Graphics", "", StringComparison.OrdinalIgnoreCase)
                .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
                .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                .Trim();
            if (s.Length > 18) s = s[..18].TrimEnd();
            return string.IsNullOrWhiteSpace(s) ? fallback : s;
        }

        ThermalLoadTestResult? sessionDgpuResult = null;
        ThermalLoadTestResult? sessionIgpuResult = null;
        bool comboRunInProgress = false;
        string? lastRecordedHistoryId = null;
        if (_state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.Gpu, out var initGpuSlot)
            && !LaptopCheckupService.IsCriticalThermalFailure(initGpuSlot))
        {
            bool initIsDgpu = initGpuSlot.GpuTargetIsDiscrete ?? effectiveHasDgpu;
            if (initIsDgpu) sessionDgpuResult = initGpuSlot;
            else sessionIgpuResult = initGpuSlot;
        }

        string ShortDgpuKpiTitle()
        {
            string? raw = sessionDgpuResult?.GpuAdapterName ?? hwCap.DiscreteGpuName;
            string clean = CleanShortGpuLabel(raw, "");
            return string.IsNullOrWhiteSpace(clean) ? "dGPU" : $"dGPU ({clean})";
        }

        string ShortIgpuKpiTitle()
        {
            string fallback = hwCap.IgpuVendor switch
            {
                IntegratedGpuVendor.Intel => "Intel Arc/UHD",
                IntegratedGpuVendor.Amd => "AMD Radeon",
                _ => ""
            };
            string clean = CleanShortGpuLabel(sessionIgpuResult?.GpuAdapterName, fallback);
            return string.IsNullOrWhiteSpace(clean) ? "iGPU" : $"iGPU ({clean})";
        }

        var kpiCpu = MakeKpiCard(
            "kpiCardCpu",
            L.T("Процессор (CPU)", "Processor (CPU)", "处理器 (CPU)"),
            ResolveHeroCpuAccent,
            ThemePalette.HeroMetricFont);
        kpiCpu.Sub.Font = ThemePalette.SmallBoldFont;
        kpiCpu.Sub.Tag = null;

        var kpiDgpu = effectiveHasDgpu
            ? MakeKpiCard("kpiCardGpu", ShortDgpuKpiTitle(), ResolveHeroDgpuAccent, ThemePalette.HeroMetricFont)
            : default;

        var kpiIgpu = MakeKpiCard(
            effectiveHasDgpu ? "kpiCardIgpu" : "kpiCardGpu",
            ShortIgpuKpiTitle(),
            ResolveHeroIgpuAccent,
            ThemePalette.HeroMetricFont);

        var kpiCombo = MakeKpiCard(
            "kpiCardCombo",
            L.T("Общий балл (Combo)", "Overall Score (Combo)", "综合得分 (Combo)"),
            ResolveHeroComboAccent,
            ThemePalette.HeroScoreFont,
            featured: true,
            valueName: "lblThermalPerfScore");
        var lblPerfScore = kpiCombo.Value;
        SetTip(kpiCombo.Card, L.T("Считается только при наличии связки CPU + GPU (как в 3DMark / PCMark).", "Calculated only when both CPU and GPU tests are present (like 3DMark / PCMark).", "仅在同时拥有 CPU 与 GPU 成绩时计算（与 3DMark / PCMark 一致）。"));

        // Cooling card lives in the bottom Summary left column (above Verdict & Diagnostics), keeping top strip focused on scores.
        var kpiCoolingCard = CreateHeroKpiCard("kpiCardCooling", () => activeCoolingCardAccent, featured: false);
        kpiCoolingCard.Margin = new Padding(0, 0, 0, ThemePalette.Scale(this, 8));
        kpiCoolingCard.Visible = false;
        var lblKpiCoolingTitle = new Label
        {
            Text = L.T("Охлаждение (детали ▾)", "Cooling (details ▾)", "散热评分（详情 ▾）"),
            Font = ThemePalette.SmallBoldFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
        };
        var lblCoolingScore = new Label
        {
            Name = "lblThermalCoolingScore",
            Font = ThemePalette.HeroMetricFont,
            AutoSize = true,
            Cursor = Cursors.Hand,
            Tag = "keep-color",
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2),
            Visible = false
        };
        var lblCoolingScope = new Label
        {
            Name = "lblThermalCoolingScope",
            Text = "",
            Font = ThemePalette.SmallBoldFont,
            Tag = "muted",
            AutoSize = true,
            Cursor = Cursors.Hand,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3),
            Visible = false
        };
        var lblCoolingWatts = new Label
        {
            Name = "lblThermalCoolingWatts",
            Text = "",
            Font = ThemePalette.BoldFont,
            Tag = "keep-color",
            AutoSize = true,
            Cursor = Cursors.Hand,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3),
            Visible = false
        };
        var lblKpiCoolingSub = new Label
        {
            Text = "",
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = Padding.Empty
        };
        var lblSingleCoreCoolingNote = new Label
        {
            Name = "lblSingleCoreCoolingNote",
            Text = L.T(
                "Не считается в тесте 1 ядра",
                "Excluded for 1-core runs",
                "单核测试不计算散热"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Visible = false,
            Margin = Padding.Empty
        };
        ThermalLoadTestResult? activeCoolingDetailsResult = null;
        ThermalLoadTestResult? activeCoolingDetailsCpu = null;
        ThermalLoadTestResult? activeCoolingDetailsGpu = null;
        ThermalLoadTestResult? activeCoolingDetailsCombo = null;
        string? activeCoolingDetailsScope = null;
        void OpenCoolingDetailsIfReady()
        {
            if (activeCoolingDetailsResult is not { CoolingScore: not null } tr)
                return;
            using var dlg = BuildCoolingDetailsDialog(
                tr,
                activeCoolingDetailsCpu,
                activeCoolingDetailsGpu,
                activeCoolingDetailsScope,
                activeCoolingDetailsCombo,
                _state.ComboCoolingDiagnosis);
            _ = ThemePalette.ShowDialogSafe(dlg, this);
        }
        lblCoolingScore.Click += (_, _) => OpenCoolingDetailsIfReady();
        lblCoolingScope.Click += (_, _) => OpenCoolingDetailsIfReady();
        lblCoolingWatts.Click += (_, _) => OpenCoolingDetailsIfReady();
        kpiCoolingCard.Click += (_, _) => OpenCoolingDetailsIfReady();
        lblKpiCoolingTitle.Click += (_, _) => OpenCoolingDetailsIfReady();
        lblKpiCoolingSub.Click += (_, _) => OpenCoolingDetailsIfReady();
        SetTip(lblCoolingScore, L.T("Нажмите для подробной статистики охлаждения (плато, остывание, кулеры, совместный теплопакет CPU + GPU).", "Click for detailed cooling statistics (plateau, cool-down, fans, sustained CPU + GPU thermal budget).", "点击查看详细散热统计（稳态温度、降温、风扇及双烤散热功耗）。"));
        SetTip(kpiCoolingCard, L.T("Нажмите для подробной статистики охлаждения (плато, остывание, кулеры, совместный теплопакет CPU + GPU).", "Click for detailed cooling statistics (plateau, cool-down, fans, sustained CPU + GPU thermal budget).", "点击查看详细散热统计（稳态温度、降温、风扇及双烤散热功耗）。"));
        kpiCoolingCard.Controls.AddRange([lblKpiCoolingTitle, lblCoolingScore, lblCoolingScope, lblCoolingWatts, lblKpiCoolingSub, lblSingleCoreCoolingNote]);

        BufferedFlowLayoutPanel[] allKpiCards = effectiveHasDgpu
            ? [kpiCpu.Card, kpiDgpu.Card, kpiIgpu.Card, kpiCombo.Card]
            : [kpiCpu.Card, kpiIgpu.Card, kpiCombo.Card];
        pnlScores.Controls.AddRange(allKpiCards);
        flow.Controls.Add(pnlScores);
        flow.Controls.Add(pnlChartCard);

        void SyncKpiCardSizes(int dashboardW)
        {
            int gap = ThemePalette.Scale(this, 8);
            int count = allKpiCards.Length;
            int cols = count == 3
                ? (dashboardW >= ThemePalette.Scale(this, 600) ? 3 : 2)
                : (dashboardW >= ThemePalette.Scale(this, 760) ? 4 : 2);
            int cardW = Math.Max(ThemePalette.Scale(this, 110), (dashboardW - gap * (cols - 1)) / cols);
            int lastW = Math.Max(cardW, dashboardW - (cardW + gap) * (cols - 1));
            int uniformH = ThemePalette.Scale(this, 94);

            pnlScores.SuspendLayout();
            try
            {
                var panelMin = new Size(dashboardW, 0);
                if (pnlScores.MinimumSize != panelMin) pnlScores.MinimumSize = panelMin;
                if (pnlScores.MaximumSize != panelMin) pnlScores.MaximumSize = panelMin;

                for (int i = 0; i < count; i++)
                {
                    bool spanFullBottom = count == 3 && cols == 2 && i == 2;
                    bool lastInRow = spanFullBottom || (((i + 1) % cols) == 0);
                    int w = spanFullBottom ? dashboardW : (lastInRow ? lastW : cardW);
                    int innerW = Math.Max(ThemePalette.Scale(this, 88), w - ThemePalette.Scale(this, 24));
                    var wantMin = new Size(w, uniformH);
                    var wantMax = new Size(w, 0);
                    var wantMargin = new Padding(0, 0, lastInRow ? 0 : gap, (cols == 2 && i < 2) ? gap : 0);

                    if (allKpiCards[i].MinimumSize != wantMin) allKpiCards[i].MinimumSize = wantMin;
                    if (allKpiCards[i].MaximumSize != wantMax) allKpiCards[i].MaximumSize = wantMax;
                    if (allKpiCards[i].Margin != wantMargin) allKpiCards[i].Margin = wantMargin;
                    foreach (Control child in allKpiCards[i].Controls)
                    {
                        if (child is Label lbl && lbl.MaximumSize.Width != innerW)
                            lbl.MaximumSize = new Size(innerW, 0);
                    }
                }
            }
            finally
            {
                pnlScores.ResumeLayout(false);
            }
        }
        SyncKpiCardSizes(initContentW);

        var lblLive = MakeBody(FormatCurrentThermalResult());
        var lblVerdict = MakeBody(
            _state.ThermalResult is { Verdict: not CoolingVerdict.Unknown } vr ? LaptopCheckupService.FormatCoolingVerdict(vr) : "",
            _state.ThermalResult?.Verdict is CoolingVerdict.Excellent or CoolingVerdict.Normal ? "accent" : "warning");
        lblVerdict.Name = "lblThermalVerdict";
        lblVerdict.Visible = _state.ThermalResult is { Verdict: not CoolingVerdict.Unknown };
        if (!lblVerdict.Visible) lblVerdict.Text = "";

        var lblAdvice = MakeBody("", "warning");
        lblAdvice.Name = "lblThermalAdvice";
        lblAdvice.Visible = false;

        var baselineStore = _baselineStoreOverrideForTest
            ?? (_isTestMode ? new ThermalBaselineStore() : LaptopCheckupService.LoadThermalBaselineStore());
        if (_baselineStoreOverrideForTest is null && _isTestMode && _state.ThermalDelta is { Verdict: not ThermalDeltaVerdict.NoBaseline } seededDelta)
            baselineStore.SetSlot(LaptopCheckupService.ResolveBaselineSlot(seededDelta.Baseline.LoadProfile), seededDelta.Baseline);

        bool lastCmpDark = ThemePalette.Current.IsDark;
        var cmpRowCells = new List<Label[]>();
        bool lastStatsDark = ThemePalette.Current.IsDark;
        var statsRowCells = new List<Label[]>();

        BenchmarkRunMode SelectedMode() => _selectedBenchmarkMode;

        ThermalBaselineSlot SelectedSlot() => SelectedMode() switch
        {
            BenchmarkRunMode.DiscreteGpu or BenchmarkRunMode.IntegratedGpu => ThermalBaselineSlot.Gpu,
            _ => ThermalBaselineSlot.Cpu
        };

        List<ThermalBaselineSlot> ResolveSaveableSlots()
        {
            var mode = SelectedMode();
            var slots = new List<ThermalBaselineSlot>(3);
            if (mode == BenchmarkRunMode.ComboSequential)
            {
                foreach (var s in new[] { ThermalBaselineSlot.Cpu, ThermalBaselineSlot.Gpu, ThermalBaselineSlot.CpuAndGpu })
                {
                    if (_state.ThermalSlotResults.TryGetValue(s, out var sr) && LaptopCheckupService.CanSaveThermalBaseline(sr))
                        slots.Add(s);
                }
            }
            else
            {
                var target = SelectedSlot();
                var res = _state.ThermalSlotResults.GetValueOrDefault(target)
                    ?? (_state.ThermalResult is { } curTr && LaptopCheckupService.ResolveBaselineSlot(curTr.LoadProfile) == target ? curTr : null);
                if (LaptopCheckupService.CanSaveThermalBaseline(res))
                    slots.Add(target);
            }

            if (slots.Count == 0 && LaptopCheckupService.CanSaveThermalBaseline(_state.ThermalResult))
                slots.Add(LaptopCheckupService.ResolveBaselineSlot(_state.ThermalResult!.LoadProfile));
            return slots;
        }

        // Separate visual panel: "Telemetry (Measurement Phase: Min | Median | Max)"
        var pnlTelemetryStats = CreateDashboardCard(
            "pnlThermalTelemetryStats",
            initLeftColW,
            ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            new Padding(0, 0, 0, ThemePalette.Scale(this, 8)));
        int statsInnerW = Math.Max(ThemePalette.Scale(this, 220), initLeftColW - ThemePalette.Scale(this, 24));
        var lblStatsHeader = new Label
        {
            Name = "lblThermalTelemetryHeader",
            Text = L.T(
                "Телеметрия фазы замера (прогрев исключён)",
                "Measurement-phase telemetry (warm-up excluded)",
                "测量阶段遥测数据（已排除预热）"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(statsInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };
        static void AttachHorizontalRowDividers(TableLayoutPanel tbl)
        {
            tbl.CellPaint += (_, ce) =>
            {
                var p = ThemePalette.Current;
                Color bg = ce.Row == 0
                    ? (p.IsDark ? Color.FromArgb(36, 40, 49) : Color.FromArgb(238, 242, 248))
                    : p.Background;
                using (var br = new SolidBrush(bg))
                    ce.Graphics.FillRectangle(br, ce.CellBounds);
                if (ce.Row < tbl.RowCount - 1)
                {
                    Color lineCol = ce.Row == 0
                        ? p.Border
                        : Color.FromArgb(p.IsDark ? 110 : 140, p.Border);
                    using var pen = new Pen(lineCol, 1f);
                    int y = ce.CellBounds.Bottom - 1;
                    ce.Graphics.DrawLine(pen, ce.CellBounds.Left, y, ce.CellBounds.Right, y);
                }
            };
        }

        var tblTelemetry = new BufferedTableLayoutPanel
        {
            Name = "tblThermalTelemetryStats",
            ColumnCount = 4,
            RowCount = 0,
            Dock = DockStyle.None,
            Width = statsInnerW,
            MinimumSize = new Size(statsInnerW, 0),
            MaximumSize = new Size(statsInnerW, 0),
            AutoSize = false,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        AttachHorizontalRowDividers(tblTelemetry);
        tblTelemetry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
        tblTelemetry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        tblTelemetry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        tblTelemetry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        pnlTelemetryStats.Controls.AddRange([lblStatsHeader, tblTelemetry]);

        // Separate visual panel: "This Model & Baseline Comparison"
        var pnlCompare = CreateDashboardCard(
            "pnlModelBaselineCompare",
            initRightColW,
            ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            new Padding(0, 0, 0, ThemePalette.Scale(this, 6)));
        int cmpInnerW = Math.Max(ThemePalette.Scale(this, 220), initRightColW - ThemePalette.Scale(this, 24));
        var lblCmpHeader = new Label
        {
            Name = "lblModelBaselineHeader",
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(cmpInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        var lblRunConditions = new Label
        {
            Name = "lblThermalRunConditions",
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cmpInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        var tblCompare = new BufferedTableLayoutPanel
        {
            Name = "tblModelBaselineCompare",
            ColumnCount = 4,
            RowCount = 0,
            Dock = DockStyle.None,
            Width = cmpInnerW,
            MinimumSize = new Size(cmpInnerW, 0),
            MaximumSize = new Size(cmpInnerW, 0),
            AutoSize = false,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        AttachHorizontalRowDividers(tblCompare);
        tblCompare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        tblCompare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21f));
        tblCompare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22f));
        tblCompare.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21f));
        pnlCompare.Controls.AddRange([lblCmpHeader, lblRunConditions, tblCompare]);

        var pnlVerdictCard = CreateDashboardCard(
            "pnlThermalVerdictCard",
            initLeftColW,
            ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            new Padding(0, 0, 0, ThemePalette.Scale(this, 6)));
        pnlVerdictCard.Visible = false;
        var lblVerdictCardHeader = new Label
        {
            Name = "lblThermalVerdictHeader",
            Text = L.T("Вердикт и диагностика", "Verdict & Diagnostics", "结论与诊断"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(statsInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };

        var lblMismatchWarn = MakeBody("", "warning");
        lblMismatchWarn.Name = "lblThermalMismatchWarn";
        lblMismatchWarn.MaximumSize = new Size(statsInnerW, 0);
        lblMismatchWarn.Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2);
        lblMismatchWarn.Visible = false;
        var lblCrossDiag = MakeBody("", "muted");
        lblCrossDiag.Name = "lblThermalCrossDiag";
        lblCrossDiag.MaximumSize = new Size(statsInnerW, 0);
        lblCrossDiag.Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2);
        lblCrossDiag.Visible = false;
        lblVerdict.MaximumSize = new Size(statsInnerW, 0);
        lblVerdict.Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3);
        lblLive.MaximumSize = new Size(statsInnerW, 0);
        lblLive.Font = ThemePalette.SmallFont;
        lblLive.Tag = "muted";
        lblLive.Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2);
        lblAdvice.MaximumSize = new Size(statsInnerW, 0);
        lblAdvice.Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2);

        pnlVerdictCard.Controls.AddRange([lblVerdictCardHeader, lblVerdict, lblCrossDiag, lblLive, lblMismatchWarn, lblAdvice]);

        var pnlLeftColumnStack = new BufferedFlowLayoutPanel
        {
            Name = "pnlThermalLeftColumn",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initLeftColW, 0),
            MaximumSize = new Size(initLeftColW, 0),
            Margin = new Padding(0, 0, initLayout.SideBySide ? ThemePalette.Scale(this, 10) : 0, 0)
        };
        pnlLeftColumnStack.Controls.AddRange([pnlTelemetryStats, kpiCoolingCard, pnlVerdictCard]);

        var tablesPairRow = new FlowLayoutPanel
        {
            Name = "pnlThermalTablesPair",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initContentW, 0),
            MaximumSize = new Size(initContentW, 0),
            Margin = new Padding(0)
        };
        tablesPairRow.Controls.AddRange([pnlLeftColumnStack, pnlCompare]);

        var lblStep5EmptyHint = MakeBody(
            L.T(
                "Нажмите «▶ Запустить тест» — после первого прогона здесь появятся оценки, таблицы замера, сравнение с эталоном и отправка в онлайн-таблицу.",
                "Click “▶ Start test” — scores, measurement tables, baseline comparison, and online leaderboard submission will appear here after the first run.",
                "点击“▶ 开始测试”后，此处将显示评分、测量表格、基准对比及在线榜单提交。"),
            "muted");
        lblStep5EmptyHint.Name = "lblStep5EmptyHint";
        lblStep5EmptyHint.MaximumSize = new Size(initContentW, 0);
        lblStep5EmptyHint.Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 6);

        var baselineActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(Math.Max(ThemePalette.Scale(this, 260), initCardInnerW), 0),
            Margin = Padding.Empty
        };

        var btnSaveBaseline = new Button
        {
            Name = "btnThermalSaveBaseline",
            Text = L.T("Сохранить эталон", "Save baseline", "保存基准"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            Visible = true,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        var btnUpdateBetterBaseline = new Button
        {
            Name = "btnThermalUpdateBetterBaseline",
            Text = "",
            Font = ThemePalette.SmallFont,
            Tag = "primary",
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        var btnResetBaseline = new Button
        {
            Name = "btnThermalResetBaseline",
            Text = L.T("🗑 Сбросить эталон", "🗑 Reset baseline", "🗑 重置基准"),
            Font = ThemePalette.SmallFont,
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        var btnSubmitLeaderboard = new Button
        {
            Name = "btnThermalSubmitLeaderboard",
            Text = L.T("🏆 Отправить результат в онлайн-таблицу…", "🏆 Submit Result to Online Leaderboard…", "🏆 提交结果到在线榜单…"),
            Font = ThemePalette.SmallBoldFont,
            Tag = "primary",
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 14, 5, 14, 5),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2)
        };
        btnSubmitLeaderboard.Click += (_, _) => ShowLeaderboardSubmitDialog();

        var btnOpenLeaderboardDirect = new Button
        {
            Name = "btnThermalOpenLeaderboard",
            Text = L.T("🌐 Онлайн-таблица", "🌐 Online Leaderboard", "🌐 在线榜单"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 2)
        };
        btnOpenLeaderboardDirect.Click += (_, _) =>
        {
            if (_isTestMode)
                return;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(LaptopCheckupService.LeaderboardSiteUrl) { UseShellExecute = true });
            }
            catch { }
        };
        SetTip(btnOpenLeaderboardDirect, L.T(
            "Открыть сайт с реальными баллами и температурами ноутбуков для сравнения перед покупкой или после теста.",
            "Open the community leaderboard with real laptop benchmark scores and temperatures.",
            "打开社区在线榜单，查看各机型实测性能与散热温度。"));

        var lblLeaderboardHint = MakeBody("", "muted");
        lblLeaderboardHint.Name = "lblThermalLeaderboardHint";
        lblLeaderboardHint.MaximumSize = new Size(Math.Max(ThemePalette.Scale(this, 220), initCardInnerW), 0);
        lblLeaderboardHint.Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0);
        lblLeaderboardHint.Visible = false;

        var pnlLeaderboardHero = CreateDashboardCard(
            "pnlLeaderboardHero",
            initContentW,
            ThemePalette.ScalePadding(this, 11, 8, 11, 8),
            ThemePalette.ScalePadding(this, 0, 2, 0, 6));
        var heroRowFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initCardInnerW, 0),
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = Padding.Empty
        };
        var heroLeftFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initCardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 10, 0)
        };
        var lblLeaderboardHeroNote = MakeBody(
            L.T("Обезличенно · отправка через бесплатный аккаунт GitHub", "Sanitized · submit via free GitHub account", "脱敏数据 · 需免费 GitHub 账号提交"),
            "muted");
        lblLeaderboardHeroNote.Margin = ThemePalette.ScalePadding(this, 2, 5, 4, 2);
        heroLeftFlow.Controls.AddRange([btnSubmitLeaderboard, btnOpenLeaderboardDirect, lblLeaderboardHeroNote]);

        heroRowFlow.Controls.AddRange([heroLeftFlow, baselineActions]);
        pnlLeaderboardHero.Controls.AddRange([heroRowFlow, lblLeaderboardHint]);

        void SyncHeroSplitLayout(int innerCardW)
        {
            var rowSize = new Size(innerCardW, 0);
            if (heroRowFlow.MinimumSize != rowSize) heroRowFlow.MinimumSize = rowSize;
            if (heroRowFlow.MaximumSize != rowSize) heroRowFlow.MaximumSize = rowSize;
            if (heroLeftFlow.MaximumSize != rowSize) heroLeftFlow.MaximumSize = rowSize;
            if (!IsHandleCreated)
                return;
            int leftW = heroLeftFlow.GetPreferredSize(rowSize).Width;
            int rightW = baselineActions.GetPreferredSize(rowSize).Width;
            int extra = innerCardW - leftW - rightW - ThemePalette.Scale(this, 12);
            var wantMargin = extra > 0
                ? new Padding(extra, ThemePalette.Scale(this, 1), 0, 0)
                : ThemePalette.ScalePadding(this, 0, 4, 0, 0);
            if (baselineActions.Margin != wantMargin) baselineActions.Margin = wantMargin;
        }

        var historyEntries = _historyEntriesOverrideForTest is not null
            ? new List<BenchmarkHistoryEntry>(_historyEntriesOverrideForTest)
            : (_isTestMode ? [] : LaptopCheckupService.LoadBenchmarkHistory());
        BenchmarkHistoryEntry? compareOverrideEntry = null;
        var histModeFilter = BenchmarkHistoryModeFilter.All;
        var histCondFilter = BenchmarkHistoryConditionFilter.All;
        var histSortCol = BenchmarkHistorySortColumn.Date;
        bool histSortDesc = true;
        List<BenchmarkHistoryEntry> displayedHistory = LaptopCheckupService.FilterAndSortBenchmarkHistory(historyEntries, histModeFilter, histCondFilter, histSortCol, histSortDesc);

        var step5SubTabBar = new FlowLayoutPanel
        {
            Name = "pnlStep5SubTabBar",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initContentW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 4)
        };
        var btnStep5SubSummary = new Button
        {
            Name = "btnStep5SubSummary",
            Text = L.T("📊 Итоги и сравнение", "📊 Summary & Baseline", "📊 结果与基准对比"),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2)
        };
        var btnStep5SubHistory = new Button
        {
            Name = "btnStep5SubHistory",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2)
        };
        var btnBaselineGuide = new Button
        {
            Name = "btnThermalBaselineGuide",
            Text = L.T("💡 Эталон?", "💡 Baseline tips", "💡 基准建议"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        string baselineTipsText = L.T(
            "Как снять чистый эталонный замер:\n\n" +
            "1. Подключите блок питания (AC) и включите нужный режим питания (например, максимальный в BIOS).\n" +
            "2. Закройте браузеры, игры, торренты и лишние программы — загрузка CPU в простое должна быть ниже 5%.\n" +
            "3. Поставьте ноутбук на твёрдую ровную поверхность, не перекрывая забор воздуха снизу.\n" +
            "4. Дайте ноутбуку остыть 1–2 минуты после предыдущей нагрузки и снимите временные лимиты частот.\n" +
            "5. Лучше всего сохранить эталон на новом ноутбуке или сразу после чистки от пыли и замены термопасты — тогда через 6–12 месяцев сразу будет виден износ охлаждения.",
            "How to record a clean baseline benchmark:\n\n" +
            "1. Plug in AC power and select your target power mode (e.g. max BIOS mode).\n" +
            "2. Close browsers, games, downloads, and background apps — idle CPU load should be under 5%.\n" +
            "3. Place the laptop on a hard flat surface so bottom air intakes stay unobstructed.\n" +
            "4. Let the laptop cool down for 1–2 minutes after prior load and remove temporary clock/power caps.\n" +
            "5. Capture your baseline on a new laptop or right after dust cleaning / repasting so cooling wear is easy to spot 6–12 months later.",
            "如何测出干净的基准成绩：\n\n" +
            "1. 插上电源适配器（AC），并切换到目标电源模式（如 BIOS 最高性能模式）。\n" +
            "2. 关闭浏览器、游戏、下载和后台软件，使空闲 CPU 占用低于 5%。\n" +
            "3. 将笔记本放在坚硬平整的桌面，避免遮挡底部进风口。\n" +
            "4. 若刚运行过高负载，请静置降温 1–2 分钟，并取消临时频率/功耗限制。\n" +
            "5. 建议在新机或刚清灰换硅脂后保存基准，方便 6–12 个月后一眼对比散热衰减。");
        SetTip(btnBaselineGuide, L.T(
            "Рекомендации для чистого эталонного замера (нажмите для подробностей).",
            "Tips for recording a clean baseline benchmark (click for details).",
            "干净基准测试建议（点击查看详情）。"));
        btnBaselineGuide.Click += (_, _) =>
        {
            if (_isTestMode)
                return;
            MessageBox.Show(
                this,
                baselineTipsText,
                L.T("Рекомендации для эталонного теста", "Baseline Benchmark Tips", "基准测试建议"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };
        step5SubTabBar.Controls.AddRange([btnStep5SubSummary, btnStep5SubHistory, btnBaselineGuide]);

        var pnlCompareOverrideBanner = new FlowLayoutPanel
        {
            Name = "pnlCompareOverrideBanner",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initContentW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4),
            Visible = false
        };
        var lblCompareOverrideInfo = MakeBody("", "accent");
        lblCompareOverrideInfo.Margin = ThemePalette.ScalePadding(this, 0, 4, 8, 2);
        var btnClearCompareOverride = new Button
        {
            Name = "btnClearCompareOverride",
            Text = L.T("↩ Вернуть эталон модели", "↩ Back to model baseline", "↩ 恢复本机基准"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = new Padding(0)
        };
        pnlCompareOverrideBanner.Controls.AddRange([lblCompareOverrideInfo, btnClearCompareOverride]);

        var pnlHistoryFilters = new FlowLayoutPanel
        {
            Name = "pnlThermalHistoryFilters",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initContentW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        var cmbHistModeFilter = new ComboBox
        {
            Name = "cmbHistoryModeFilter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        cmbHistModeFilter.Items.AddRange([
            L.T("Все режимы", "All modes", "全部模式"),
            "CPU SC",
            "CPU MC",
            "dGPU",
            "iGPU",
            "CPU + GPU"
        ]);
        cmbHistModeFilter.Width = ThemePalette.MeasureComboWidth(cmbHistModeFilter, this, 130);
        cmbHistModeFilter.SelectedIndex = 0;

        var cmbHistCondFilter = new ComboBox
        {
            Name = "cmbHistoryCondFilter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        cmbHistCondFilter.Items.AddRange([
            L.T("Все условия", "All conditions", "全部条件"),
            L.T("От сети (AC)", "AC power", "插电 (AC)"),
            L.T("От батареи", "Battery", "电池"),
            L.T("GPU сток", "GPU stock", "GPU 默认"),
            L.T("GPU OC", "GPU OC", "GPU 超频")
        ]);
        cmbHistCondFilter.Width = ThemePalette.MeasureComboWidth(cmbHistCondFilter, this, 140);
        cmbHistCondFilter.SelectedIndex = 0;

        var cmbHistSort = new ComboBox
        {
            Name = "cmbHistorySort",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        cmbHistSort.Items.AddRange([
            L.T("Сорт.: Дата", "Sort: Date", "排序：日期"),
            L.T("Сорт.: Общий балл", "Sort: Overall score", "排序：综合分"),
            L.T("Сорт.: Охлаждение", "Sort: Cooling", "排序：散热评分"),
            L.T("Сорт.: ⚡ Теплопакет (Вт)", "Sort: ⚡ Thermal budget (W)", "排序：⚡ 双烤功耗 (W)"),
            L.T("Сорт.: Пик °C", "Sort: Peak °C", "排序：峰值温度")
        ]);
        cmbHistSort.Width = ThemePalette.MeasureComboWidth(cmbHistSort, this, 168);
        cmbHistSort.SelectedIndex = 0;
        bool syncingHistSortCombo = false;

        var btnResetHistFilters = new Button
        {
            Name = "btnResetHistoryFilters",
            Text = L.T("✕ Сбросить", "✕ Reset", "✕ 重置"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Enabled = false,
            Visible = false,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 2)
        };
        var lblHistCount = new Label
        {
            Name = "lblHistoryCount",
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 2)
        };
        pnlHistoryFilters.Controls.AddRange([cmbHistModeFilter, cmbHistCondFilter, cmbHistSort, btnResetHistFilters, lblHistCount]);

        var dgvHistory = new BufferedDataGridView
        {
            Name = "dgvThermalHistory",
            Width = initContentW,
            Height = ThemePalette.Scale(this, 224),
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoGenerateColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = ThemePalette.Scale(this, 32),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        dgvHistory.RowTemplate.Height = ThemePalette.Scale(this, 32);
        dgvHistory.DefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 5, 3, 5, 3);
        dgvHistory.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        dgvHistory.ColumnHeadersDefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 5, 4, 5, 4);
        dgvHistory.ColumnHeadersDefaultCellStyle.Font = ThemePalette.SmallBoldFont;
        dgvHistory.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        dgvHistory.ShowCellToolTips = true;

        var colHistCmp = new DataGridViewTextBoxColumn { Name = "colHistCmp", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 36), MinimumWidth = ThemePalette.Scale(this, 32), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter, Font = ThemePalette.SmallBoldFont, Padding = Padding.Empty } };
        var colHistDate = new DataGridViewTextBoxColumn { Name = "colHistDate", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 108), MinimumWidth = ThemePalette.Scale(this, 96) };
        var colHistMode = new DataGridViewTextBoxColumn { Name = "colHistMode", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 114), MinimumWidth = ThemePalette.Scale(this, 92), DefaultCellStyle = { Font = ThemePalette.SmallBoldFont } };
        var colHistCombo = new DataGridViewTextBoxColumn { Name = "colHistCombo", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 76), MinimumWidth = ThemePalette.Scale(this, 66), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Font = ThemePalette.SmallBoldFont } };
        var colHistCpuSc = new DataGridViewTextBoxColumn { Name = "colHistCpuSc", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 70), MinimumWidth = ThemePalette.Scale(this, 60), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Font = ThemePalette.SmallBoldFont } };
        var colHistCpu = new DataGridViewTextBoxColumn { Name = "colHistCpu", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 82), MinimumWidth = ThemePalette.Scale(this, 70), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Font = ThemePalette.SmallBoldFont } };
        var colHistGpu = new DataGridViewTextBoxColumn { Name = "colHistGpu", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 78), MinimumWidth = ThemePalette.Scale(this, 68), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight, Font = ThemePalette.SmallBoldFont } };
        var colHistCool = new DataGridViewTextBoxColumn { Name = "colHistCool", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 130), MinimumWidth = ThemePalette.Scale(this, 108), DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } };
        var colHistTelemetry = new DataGridViewTextBoxColumn { Name = "colHistTelemetry", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 252), MinimumWidth = ThemePalette.Scale(this, 188), DefaultCellStyle = { Padding = ThemePalette.ScalePadding(this, 12, 3, 6, 3) } };
        var colHistCond = new DataGridViewTextBoxColumn { Name = "colHistCond", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 194), MinimumWidth = ThemePalette.Scale(this, 146), DefaultCellStyle = { Padding = ThemePalette.ScalePadding(this, 8, 3, 6, 3) } };
        var colHistNote = new DataGridViewTextBoxColumn { Name = "colHistNote", SortMode = DataGridViewColumnSortMode.NotSortable, Width = ThemePalette.Scale(this, 80), MinimumWidth = ThemePalette.Scale(this, 64) };
        dgvHistory.Columns.AddRange([colHistCmp, colHistDate, colHistMode, colHistCombo, colHistCpuSc, colHistCpu, colHistGpu, colHistCool, colHistTelemetry, colHistCond, colHistNote]);
        colHistCmp.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
        colHistCmp.HeaderCell.Style.Padding = Padding.Empty;
        colHistCombo.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        colHistCpuSc.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        colHistCpu.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        colHistGpu.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        colHistCool.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        colHistTelemetry.HeaderCell.Style.Padding = ThemePalette.ScalePadding(this, 12, 4, 6, 4);
        colHistCond.HeaderCell.Style.Padding = ThemePalette.ScalePadding(this, 8, 4, 6, 4);

        string? compareBaseHistoryId = null;

        static int? ResolveHistoryMetricForColumn(BenchmarkHistoryEntry e, int colIdx) => colIdx switch
        {
            3 => e.ComboScore is > 0 ? e.ComboScore : null,
            4 => e.LoadProfile == ThermalLoadProfile.GpuD3d11
                ? null
                : (e.CpuSingleScore is > 0 ? e.CpuSingleScore : null),
            5 => e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.SingleCore
                ? null
                : (e.CpuMultiScore is > 0 ? e.CpuMultiScore : (e.CpuScore is > 0 ? e.CpuScore : null)),
            6 => e.GpuScore is > 0 ? e.GpuScore : null,
            _ => null
        };

        static double? ComputeHistoryColumnDeltaPct(BenchmarkHistoryEntry row, BenchmarkHistoryEntry? baseEntry, int colIdx)
        {
            if (baseEntry is null)
                return null;
            int? rScore = ResolveHistoryMetricForColumn(row, colIdx);
            int? bScore = ResolveHistoryMetricForColumn(baseEntry, colIdx);
            if (rScore is not > 0 || bScore is not > 0)
                return null;
            return Math.Round((rScore.Value - bScore.Value) * 100.0 / bScore.Value, 1, MidpointRounding.AwayFromZero);
        }

        static string FmtHistIntPair(int? med, int? max, string unit) => (med, max) switch
        {
            (int a, int b) when a != b => $"{a}/{b}{unit}",
            (int a, _) => $"{a}{unit}",
            (null, int b) => $"{b}{unit}",
            _ => ""
        };

        static string FmtHistDblPair(double? med, double? max, string fmt, string unit)
        {
            var cur = System.Globalization.CultureInfo.CurrentCulture;
            return (med, max) switch
            {
                (double a, double b) when Math.Abs(a - b) >= 0.05 => $"{a.ToString(fmt, cur)}/{b.ToString(fmt, cur)}{unit}",
                (double a, _) => $"{a.ToString(fmt, cur)}{unit}",
                (null, double b) => $"{b.ToString(fmt, cur)}{unit}",
                _ => ""
            };
        }

        SolidBrush? histBarPosFill = null, histBarPosEdge = null, histBarNegFill = null, histBarNegEdge = null, histBarBaseFill = null, histBarBaseEdge = null;
        bool histBrushesDark = false;
        void EnsureHistoryCompareBrushes(bool dark)
        {
            if (histBarPosFill is not null && histBrushesDark == dark)
                return;
            histBarPosFill?.Dispose(); histBarPosEdge?.Dispose();
            histBarNegFill?.Dispose(); histBarNegEdge?.Dispose();
            histBarBaseFill?.Dispose(); histBarBaseEdge?.Dispose();
            histBrushesDark = dark;
            histBarPosFill = new SolidBrush(dark ? Color.FromArgb(46, 34, 197, 94) : Color.FromArgb(40, 22, 163, 74));
            histBarPosEdge = new SolidBrush(dark ? Color.FromArgb(225, 74, 222, 128) : Color.FromArgb(225, 22, 163, 74));
            histBarNegFill = new SolidBrush(dark ? Color.FromArgb(48, 239, 68, 68) : Color.FromArgb(38, 220, 38, 38));
            histBarNegEdge = new SolidBrush(dark ? Color.FromArgb(225, 248, 113, 113) : Color.FromArgb(225, 220, 38, 38));
            histBarBaseFill = new SolidBrush(dark ? Color.FromArgb(42, 56, 189, 248) : Color.FromArgb(34, 2, 132, 199));
            histBarBaseEdge = new SolidBrush(dark ? Color.FromArgb(225, 56, 189, 248) : Color.FromArgb(225, 2, 132, 199));
        }
        dgvHistory.Disposed += (_, _) =>
        {
            histBarPosFill?.Dispose(); histBarPosEdge?.Dispose();
            histBarNegFill?.Dispose(); histBarNegEdge?.Dispose();
            histBarBaseFill?.Dispose(); histBarBaseEdge?.Dispose();
        };

        int lastHistoryGridW = -1;
        float lastHistoryDpiScale = -1f;
        void SyncHistoryRowHeights()
        {
            if (dgvHistory.Rows.Count == 0)
                return;
            var defPad = dgvHistory.DefaultCellStyle.Padding;
            var telPad = colHistTelemetry.DefaultCellStyle.Padding;
            var condPad = colHistCond.DefaultCellStyle.Padding;
            int minSingleH = ThemePalette.Scale(this, 32);
            int minMultiH = ThemePalette.Scale(this, 48);
            int extraV = ThemePalette.Scale(this, 8);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;

            int MeasureCol(int colIdx, DataGridViewRow row, Font font, Padding pad, string? prefix = null)
            {
                string? raw = row.Cells[colIdx].Value as string;
                if (string.IsNullOrEmpty(raw))
                    return 0;
                string txt = prefix is not null && !raw.StartsWith(prefix, StringComparison.Ordinal) ? prefix + raw : raw;
                int innerW = Math.Max(20, dgvHistory.Columns[colIdx].Width - pad.Horizontal - 2);
                return TextRenderer.MeasureText(txt, font, new Size(innerW, int.MaxValue), flags).Height + pad.Vertical + extraV;
            }

            foreach (DataGridViewRow row in dgvHistory.Rows)
            {
                bool hasMulti = false;
                for (int c = 2; c <= 10; c++)
                {
                    if (row.Cells[c].Value is string s && s.Contains('\n'))
                    {
                        hasMulti = true;
                        break;
                    }
                }
                int h = hasMulti ? minMultiH : minSingleH;
                h = Math.Max(h, MeasureCol(2, row, ThemePalette.SmallBoldFont, defPad, "◆ "));
                h = Math.Max(h, MeasureCol(3, row, ThemePalette.SmallBoldFont, defPad));
                h = Math.Max(h, MeasureCol(4, row, ThemePalette.SmallBoldFont, defPad));
                h = Math.Max(h, MeasureCol(5, row, ThemePalette.SmallBoldFont, defPad));
                h = Math.Max(h, MeasureCol(6, row, ThemePalette.SmallBoldFont, defPad));
                h = Math.Max(h, MeasureCol(7, row, ThemePalette.SmallBoldFont, defPad));
                h = Math.Max(h, MeasureCol(8, row, ThemePalette.SmallBoldFont, telPad));
                h = Math.Max(h, MeasureCol(9, row, ThemePalette.SmallFont, condPad));
                h = Math.Max(h, MeasureCol(10, row, ThemePalette.SmallFont, defPad));
                if (row.Height != h)
                    row.Height = h;
            }
        }

        void SyncHistoryColumnWidths(int gridWidth, bool force = false)
        {
            float dpiScale = ThemePalette.DpiScaleOverrideForTest ?? (DeviceDpi > 0 ? DeviceDpi / 96f : 1f);
            if (!force && gridWidth == lastHistoryGridW && Math.Abs(dpiScale - lastHistoryDpiScale) < 0.01f && dgvHistory.Rows.Count > 0)
                return;
            lastHistoryGridW = gridWidth;
            lastHistoryDpiScale = dpiScale;

            dgvHistory.ColumnHeadersHeight = ThemePalette.Scale(this, 32);
            dgvHistory.RowTemplate.Height = ThemePalette.Scale(this, 34);
            dgvHistory.DefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 5, 3, 5, 3);
            dgvHistory.ColumnHeadersDefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 5, 4, 5, 4);
            colHistCmp.DefaultCellStyle.Padding = Padding.Empty;
            colHistCmp.HeaderCell.Style.Padding = Padding.Empty;
            colHistTelemetry.DefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 12, 3, 6, 3);
            colHistTelemetry.HeaderCell.Style.Padding = ThemePalette.ScalePadding(this, 12, 4, 6, 4);
            colHistCond.DefaultCellStyle.Padding = ThemePalette.ScalePadding(this, 8, 3, 6, 3);
            colHistCond.HeaderCell.Style.Padding = ThemePalette.ScalePadding(this, 8, 4, 6, 4);

            int cmpW = ThemePalette.Scale(this, 36);
            int dateW = ThemePalette.Scale(this, 104);
            int modeMin = ThemePalette.Scale(this, 90);
            int modeIdeal = ThemePalette.Scale(this, 110);
            int comboW = ThemePalette.Scale(this, 72);
            int cpuScW = ThemePalette.Scale(this, 64);
            int cpuW = ThemePalette.Scale(this, 76);
            int gpuW = ThemePalette.Scale(this, 72);
            int coolW = ThemePalette.Scale(this, 128);
            int telMin = ThemePalette.Scale(this, 200);
            int telIdeal = ThemePalette.Scale(this, 304);
            int condMin = ThemePalette.Scale(this, 148);
            int condIdeal = ThemePalette.Scale(this, 196);
            bool anyNote = false;
            for (int i = 0; i < dgvHistory.Rows.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(dgvHistory.Rows[i].Cells[10].Value as string))
                {
                    anyNote = true;
                    break;
                }
            }
            int noteMin = ThemePalette.Scale(this, anyNote ? 82 : 66);
            int noteIdeal = ThemePalette.Scale(this, anyNote ? 118 : 74);

            colHistCmp.MinimumWidth = ThemePalette.Scale(this, 32);
            colHistDate.MinimumWidth = ThemePalette.Scale(this, 96);
            colHistMode.MinimumWidth = modeMin;
            colHistCombo.MinimumWidth = ThemePalette.Scale(this, 66);
            colHistCpuSc.MinimumWidth = ThemePalette.Scale(this, 60);
            colHistCpu.MinimumWidth = ThemePalette.Scale(this, 70);
            colHistGpu.MinimumWidth = ThemePalette.Scale(this, 68);
            colHistCool.MinimumWidth = ThemePalette.Scale(this, 108);
            colHistTelemetry.MinimumWidth = telMin;
            colHistCond.MinimumWidth = condMin;
            colHistNote.MinimumWidth = ThemePalette.Scale(this, 62);

            void ApplyWidthsForScroll(bool hasVScroll)
            {
                int reserveRight = hasVScroll ? SystemInformation.VerticalScrollBarWidth + 2 : 2;
                int availW = Math.Max(0, gridWidth - reserveRight);
                int fixedW = cmpW + dateW + comboW + cpuScW + cpuW + gpuW + coolW;
                int flexMinSum = modeMin + telMin + condMin + noteMin;
                int modeW = modeMin, telW = telMin, condW = condMin, noteW = noteMin;
                int extra = availW - fixedW - flexMinSum;
                if (extra > 0)
                {
                    int addTel = Math.Min(extra, telIdeal - telW); telW += addTel; extra -= addTel;
                    int addCond = Math.Min(extra, condIdeal - condW); condW += addCond; extra -= addCond;
                    int addMode = Math.Min(extra, modeIdeal - modeW); modeW += addMode; extra -= addMode;
                    int addNote = Math.Min(extra, noteIdeal - noteW); noteW += addNote; extra -= addNote;

                    if (extra > 0)
                    {
                        int telExtraCap = ThemePalette.Scale(this, 76);
                        int telShare = Math.Min(telExtraCap, (int)Math.Round(extra * 0.42));
                        int condShare = (int)Math.Round(extra * (anyNote ? 0.34 : 0.42));
                        int noteShare = Math.Max(0, extra - telShare - condShare);
                        telW += telShare;
                        condW += condShare;
                        noteW += noteShare;
                    }
                }

                colHistCmp.Width = cmpW;
                colHistDate.Width = dateW;
                colHistMode.Width = modeW;
                colHistCombo.Width = comboW;
                colHistCpuSc.Width = cpuScW;
                colHistCpu.Width = cpuW;
                colHistGpu.Width = gpuW;
                colHistCool.Width = coolW;
                colHistTelemetry.Width = telW;
                colHistCond.Width = condW;
                colHistNote.Width = noteW;
            }

            int estRowsH = dgvHistory.ColumnHeadersHeight + dgvHistory.Rows.Count * ThemePalette.Scale(this, 48);
            bool initialVScroll = estRowsH > Math.Max(0, dgvHistory.Height - 2);
            ApplyWidthsForScroll(initialVScroll);
            SyncHistoryRowHeights();

            int actualRowsH = dgvHistory.ColumnHeadersHeight;
            for (int i = 0; i < dgvHistory.Rows.Count; i++)
                actualRowsH += dgvHistory.Rows[i].Height;
            bool actualVScroll = actualRowsH > Math.Max(0, dgvHistory.Height - 2);
            if (actualVScroll != initialVScroll)
            {
                ApplyWidthsForScroll(actualVScroll);
                SyncHistoryRowHeights();
            }
        }
        SyncHistoryColumnWidths(initContentW, force: true);

        var pnlHistoryActions = new FlowLayoutPanel
        {
            Name = "pnlThermalHistoryActions",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(initContentW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        var btnHistDetails = new Button
        {
            Name = "btnHistDetails",
            Text = L.T("🔍 Подробнее", "🔍 Details", "🔍 详情"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnHistSubmitLeaderboard = new Button
        {
            Name = "btnHistSubmitLeaderboard",
            Text = L.T("🏆 В онлайн-таблицу…", "🏆 Submit to Leaderboard…", "🏆 提交到榜单…"),
            Font = ThemePalette.SmallBoldFont,
            Tag = "primary",
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnHistPromoteBaseline = new Button
        {
            Name = "btnHistPromoteBaseline",
            Text = L.T("★ Сделать эталоном", "★ Set as baseline", "★ 设为基准"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnHistCompareWithCurrent = new Button
        {
            Name = "btnHistCompareWithCurrent",
            Text = L.T("⇄ Сравнить с текущим", "⇄ Compare with current", "⇄ 与当前对比"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnHistEditNote = new Button
        {
            Name = "btnHistEditNote",
            Text = L.T("✎ Заметка…", "✎ Note…", "✎ 备注…"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnDeleteHistoryRun = new Button
        {
            Name = "btnThermalDeleteHistoryRun",
            Text = L.T("🗑 Удалить", "🗑 Delete", "🗑 删除"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnClearAllHistory = new Button
        {
            Name = "btnThermalClearHistory",
            Text = L.T("🗑 Очистить всё", "🗑 Clear all", "🗑 清空全部"),
            Font = ThemePalette.SmallFont,
            Enabled = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnExportBenchTable = new Button
        {
            Name = "btnThermalExportTable",
            Text = L.T("📊 Экспорт (.csv / .html)…", "📊 Export (.csv / .html)…", "📊 导出 (.csv / .html)…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
        };
        var btnOpenHistoryFolder = new Button
        {
            Name = "btnThermalOpenHistoryFolder",
            Text = L.T("📂 Папка", "📂 Folder", "📂 文件夹"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        SetTip(btnOpenHistoryFolder, L.T(
            $"Открыть папку с историей прогонов и эталонами:\n{AppPaths.DataDir}",
            $"Open folder with saved benchmark history and baselines:\n{AppPaths.DataDir}",
            $"打开保存测试历史与基准数据的文件夹：\n{AppPaths.DataDir}"));
        btnOpenHistoryFolder.Click += (_, _) =>
        {
            if (_isTestMode)
                return;
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataDir) { UseShellExecute = true });
            }
            catch { }
        };
        var btnQuickExportTable = new Button
        {
            Name = "btnThermalQuickExportTable",
            Text = L.T("Экспорт (.csv / .html)…", "Export (.csv / .html)…", "导出 (.csv / .html)…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 2)
        };
        pnlHistoryActions.Controls.AddRange([btnHistDetails, btnHistSubmitLeaderboard, btnHistPromoteBaseline, btnHistCompareWithCurrent, btnHistEditNote, btnDeleteHistoryRun, btnClearAllHistory, btnExportBenchTable, btnOpenHistoryFolder]);

        BenchmarkHistoryEntry? GetSelectedHistoryEntry()
            => dgvHistory.SelectedRows.Count > 0 ? dgvHistory.SelectedRows[0].Tag as BenchmarkHistoryEntry : null;

        void UpdateHistoryHeaderLabels()
        {
            string Arrow(BenchmarkHistorySortColumn col)
                => histSortCol == col ? (histSortDesc ? " ▼" : " ▲") : "";
            colHistCmp.HeaderText = "☑";
            colHistCmp.ToolTipText = L.T("Выберите строку для сравнения остальных в %", "Select a row to compare others in %", "勾选一行以百分比对比其他记录");
            colHistDate.HeaderText = L.T("Дата", "Date", "日期") + Arrow(BenchmarkHistorySortColumn.Date);
            colHistMode.HeaderText = L.T("Режим", "Mode", "模式") + Arrow(BenchmarkHistorySortColumn.Mode);
            colHistCombo.HeaderText = L.T("Общий", "Combo", "综合") + Arrow(BenchmarkHistorySortColumn.Score);
            colHistCpuSc.HeaderText = "CPU SC";
            colHistCpu.HeaderText = "CPU MC";
            colHistGpu.HeaderText = "GPU";
            colHistCool.HeaderText = histSortCol == BenchmarkHistorySortColumn.PowerWatts
                ? L.T("Охлаждение (Вт)", "Cooling (W)", "散热 (W)") + Arrow(BenchmarkHistorySortColumn.PowerWatts)
                : L.T("Охлаждение", "Cooling", "散热") + Arrow(BenchmarkHistorySortColumn.CoolingScore);
            colHistTelemetry.HeaderText = L.T("Телеметрия (CPU / GPU)", "Telemetry (CPU / GPU)", "遥测 (CPU / GPU)");
            colHistCond.HeaderText = L.T("Условия", "Conditions", "条件");
            colHistNote.HeaderText = L.T("Заметка", "Note", "备注");
            syncingHistSortCombo = true;
            try
            {
                int wantSortIdx = histSortCol switch
                {
                    BenchmarkHistorySortColumn.Score => 1,
                    BenchmarkHistorySortColumn.CoolingScore => 2,
                    BenchmarkHistorySortColumn.PowerWatts => 3,
                    BenchmarkHistorySortColumn.PeakTemp => 4,
                    _ => 0
                };
                if (cmbHistSort.SelectedIndex != wantSortIdx)
                    cmbHistSort.SelectedIndex = wantSortIdx;
            }
            finally
            {
                syncingHistSortCombo = false;
            }
        }

        void SyncHistorySelectionButtons()
        {
            var sel = GetSelectedHistoryEntry();
            bool hasSel = sel is not null;
            btnHistDetails.Enabled = hasSel;
            bool canSubmitSel = !_loadRunning && hasSel && _state.Snapshot.IsLaptop && LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(sel!);
            btnHistSubmitLeaderboard.Enabled = canSubmitSel;
            SetTip(btnHistSubmitLeaderboard, !hasSel
                ? L.T("Выберите прогон в таблице для отправки в онлайн-таблицу.", "Select a saved run to submit to the online leaderboard.", "在列表中选择一条记录以提交至在线榜单。")
                : !_state.Snapshot.IsLaptop
                    ? L.T("Онлайн-таблица принимает результаты только с ноутбуков.", "Online leaderboard accepts laptop results only.", "在线榜单仅接受笔记本测试结果。")
                    : !LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(sel!)
                        ? L.T("В таблицу отправляются завершённые прогоны CPU MC, GPU или Полного Комбо без аппаратных сбоев.", "Leaderboard accepts completed CPU MC, GPU, or Full Combo runs without hardware faults.", "在线榜单仅接受无硬件异常的完整 CPU 多核、GPU 或完整组合测试。")
                        : L.T("Отправить выбранный сохранённый прогон в онлайн-таблицу ноутбуков.", "Submit this saved run to the online laptop leaderboard.", "将选中的历史记录提交到在线笔记本榜单。"));
            bool canPromoteSel = !_loadRunning && hasSel && LaptopCheckupService.CanPromoteHistoryEntryToBaseline(sel);
            btnHistPromoteBaseline.Enabled = canPromoteSel;
            SetTip(btnHistPromoteBaseline, !hasSel
                ? L.T("Выберите прогон, чтобы сделать его локальным эталоном модели.", "Select a saved run to set it as the local model baseline.", "选择一条记录设为本地机型基准。")
                : !LaptopCheckupService.CanPromoteHistoryEntryToBaseline(sel)
                    ? L.T("Нельзя назначить эталоном одиночный тест 1 ядра или прогон с аппаратным сбоем / ошибками VRAM.", "Cannot promote a Single-Core run or a run with hardware faults / VRAM errors to baseline.", "不能将单核测试或存在硬件异常 / 显存错误的记录设为基准。")
                    : L.T("Сделать выбранный прогон текущим эталоном для сравнения.", "Set the selected run as the active comparison baseline.", "将所选记录设为当前对比基准。"));
            btnHistCompareWithCurrent.Enabled = !_loadRunning && hasSel;
            btnHistEditNote.Enabled = !_loadRunning && hasSel;
            btnDeleteHistoryRun.Enabled = !_loadRunning && hasSel;
            btnClearAllHistory.Enabled = !_loadRunning && historyEntries.Count > 0;
        }

        void RefreshHistoryGrid()
        {
            if (IsDisposed || Disposing || dgvHistory.IsDisposed || btnResetHistFilters.IsDisposed)
                return;
            bool hasFilter = histModeFilter != BenchmarkHistoryModeFilter.All || histCondFilter != BenchmarkHistoryConditionFilter.All;
            btnResetHistFilters.Enabled = hasFilter;
            btnResetHistFilters.Visible = hasFilter;
            displayedHistory = LaptopCheckupService.FilterAndSortBenchmarkHistory(historyEntries, histModeFilter, histCondFilter, histSortCol, histSortDesc);
            if (!string.IsNullOrEmpty(compareBaseHistoryId) && !displayedHistory.Any(x => string.Equals(x.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase)))
                compareBaseHistoryId = null;
            var compareBaseEntry = string.IsNullOrEmpty(compareBaseHistoryId)
                ? null
                : displayedHistory.FirstOrDefault(x => string.Equals(x.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase));

            string tabCountText = hasFilter && displayedHistory.Count != historyEntries.Count
                ? $"{displayedHistory.Count}/{historyEntries.Count}"
                : $"{historyEntries.Count}";
            btnStep5SubHistory.Text = L.T(
                $"📋 История прогонов ({tabCountText})",
                $"📋 Run History ({tabCountText})",
                $"📋 测试历史 ({tabCountText})");
            step5SubTabBar.PerformLayout();
            btnStep5SubHistory.Invalidate();

            bool hiddenByFilter = hasFilter && displayedHistory.Count == 0 && historyEntries.Count > 0;
            lblHistCount.Text = hiddenByFilter
                ? L.T(
                    $"По фильтру 0 из {historyEntries.Count} — нажмите «Сбросить»",
                    $"0 of {historyEntries.Count} match filter — click Reset",
                    $"筛选结果 0 / {historyEntries.Count} — 点击重置")
                : hasFilter
                    ? L.T($"Показано {displayedHistory.Count} из {historyEntries.Count}", $"Showing {displayedHistory.Count} of {historyEntries.Count}", $"显示 {displayedHistory.Count} / {historyEntries.Count}")
                    : L.T($"Записей: {historyEntries.Count}", $"Entries: {historyEntries.Count}", $"共 {historyEntries.Count} 条");
            string wantCountTag = hiddenByFilter ? "warning" : "muted";
            if (!Equals(lblHistCount.Tag, wantCountTag))
            {
                lblHistCount.Tag = wantCountTag;
                ThemePalette.Apply(lblHistCount);
            }

            string? prevSelectedId = GetSelectedHistoryEntry()?.Id;
            dgvHistory.SuspendLayout();
            try
            {
                UpdateHistoryHeaderLabels();
                dgvHistory.Rows.Clear();
                int restoreIdx = -1;
                string unitW = L.T(" Вт", " W", " W");
                string unitGhz = L.T(" ГГц", " GHz", " GHz");
                string unitMhz = L.T(" МГц", " MHz", " MHz");

                string AppendCompareBadge(string main, BenchmarkHistoryEntry rowEntry, int colIdx, bool isCmpBaseRow)
                {
                    if (main == "—")
                        return main;
                    if (isCmpBaseRow)
                        return ResolveHistoryMetricForColumn(rowEntry, colIdx).HasValue ? $"{main}\n100%" : main;
                    if (compareBaseEntry is not null)
                    {
                        double? dp = ComputeHistoryColumnDeltaPct(rowEntry, compareBaseEntry, colIdx);
                        if (dp.HasValue)
                            return $"{main}\n{dp.Value:+0.0;-0.0;0.0}%";
                    }
                    return main;
                }

                foreach (var e in displayedHistory)
                {
                    bool isBase = LaptopCheckupService.IsHistoryEntryCurrentBaseline(e, baselineStore);
                    bool isCmpBase = string.Equals(e.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase);
                    var curCulture = System.Globalization.CultureInfo.CurrentCulture;

                    string comboText = e.ComboScore is > 0 ? e.ComboScore.Value.ToString("N0", curCulture) : "—";
                    comboText = AppendCompareBadge(comboText, e, 3, isCmpBase);

                    string cpuScText = e.LoadProfile != ThermalLoadProfile.GpuD3d11 && e.CpuSingleScore is > 0
                        ? e.CpuSingleScore.Value.ToString("N0", curCulture)
                        : "—";
                    cpuScText = AppendCompareBadge(cpuScText, e, 4, isCmpBase);

                    int? cpuMcVal = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.SingleCore
                        ? null
                        : (e.CpuMultiScore ?? e.CpuScore);
                    string cpuText = cpuMcVal is > 0 ? cpuMcVal.Value.ToString("N0", curCulture) : "—";
                    cpuText = AppendCompareBadge(cpuText, e, 5, isCmpBase);

                    string gpuText = e.GpuScore is > 0 ? e.GpuScore.Value.ToString("N0", curCulture) : "—";
                    gpuText = AppendCompareBadge(gpuText, e, 6, isCmpBase);

                    double? stabPct = e.LoadProfile == ThermalLoadProfile.GpuD3d11
                        ? e.GpuStabilityPercent
                        : e.LoadProfile == ThermalLoadProfile.CpuAndGpu
                            ? (e.CpuStabilityPercent.HasValue && e.GpuStabilityPercent.HasValue
                                ? Math.Min(e.CpuStabilityPercent.Value, e.GpuStabilityPercent.Value)
                                : e.CpuStabilityPercent ?? e.GpuStabilityPercent)
                            : e.CpuStabilityPercent;
                    string stabTxt = stabPct.HasValue
                        ? (stabPct.Value >= 99.95 ? "100%" : $"{stabPct.Value:0.0}%")
                        : "";
                    static string? ResolveHistScope(BenchmarkHistoryEntry x) => x.CoolingScope ?? x.LoadProfile switch
                    {
                        ThermalLoadProfile.CpuAndGpu => x.ComboScore is > 0 ? "split" : (x.CoolingScore.HasValue ? "combined" : null),
                        ThermalLoadProfile.GpuD3d11 => x.CoolingScore.HasValue ? "gpu" : null,
                        ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => x.CoolingScore.HasValue ? "cpu" : null,
                        _ => null
                    };
                    string? histScope = ResolveHistScope(e);
                    bool histIsSingleChip = histScope is "cpu" or "gpu";
                    int? histMainCool = histScope == "combined" ? (e.CombinedCoolingScore ?? e.CoolingScore) : e.CoolingScore;
                    double? histCombW = LaptopCheckupService.ComputeSustainedCombinedWatts(e.IsDiscreteGpu, e.ComboCpuAvgW, e.ComboGpuAvgW);

                    string? baseScope = compareBaseEntry is not null ? ResolveHistScope(compareBaseEntry) : null;
                    bool baseIsSingleChip = baseScope is "cpu" or "gpu";
                    int? baseMainCool = compareBaseEntry is not null
                        ? (baseScope == "combined" ? (compareBaseEntry.CombinedCoolingScore ?? compareBaseEntry.CoolingScore) : compareBaseEntry.CoolingScore)
                        : null;
                    double? baseCombW = compareBaseEntry is not null
                        ? LaptopCheckupService.ComputeSustainedCombinedWatts(compareBaseEntry.IsDiscreteGpu, compareBaseEntry.ComboCpuAvgW, compareBaseEntry.ComboGpuAvgW)
                        : null;

                    string histScopeShort = histScope switch
                    {
                        "cpu" => "CPU",
                        "gpu" => "GPU",
                        "combined" => "CPU+GPU",
                        _ => ""
                    };
                    string coolDeltaStr = "";
                    if (!isCmpBase && compareBaseEntry is not null && !histIsSingleChip && !baseIsSingleChip
                        && string.Equals(histScope, baseScope, StringComparison.Ordinal)
                        && histMainCool.HasValue && baseMainCool.HasValue)
                    {
                        int dc = histMainCool.Value - baseMainCool.Value;
                        if (dc != 0)
                            coolDeltaStr = $" ({dc:+0;-0;0})";
                    }
                    string coolBaseStr = histMainCool.HasValue
                        ? (string.IsNullOrEmpty(histScopeShort) ? $"{histMainCool.Value}/100{coolDeltaStr}" : $"{histMainCool.Value}/100 ({histScopeShort}){coolDeltaStr}")
                        : "";
                    bool hasCoolFlags = e.CoolingFlags is { Length: > 0 };
                    string coolLine1 = (coolBaseStr.Length > 0, stabTxt.Length > 0) switch
                    {
                        (true, true) => $"{(hasCoolFlags ? "⚠ " : "")}{coolBaseStr} · {stabTxt}",
                        (true, false) => $"{(hasCoolFlags ? "⚠ " : "")}{coolBaseStr}",
                        (false, true) => stabTxt,
                        _ => "—"
                    };
                    var coolSubParts = new List<string>(3);
                    if (histCombW is >= 1.0)
                    {
                        string wDelta = "";
                        if (!isCmpBase && compareBaseEntry is not null && !histIsSingleChip && !baseIsSingleChip && baseCombW is >= 1.0)
                        {
                            int dw = (int)Math.Round(histCombW.Value - baseCombW.Value, MidpointRounding.AwayFromZero);
                            if (dw != 0)
                                wDelta = $" ({dw:+0;-0;0})";
                        }
                        coolSubParts.Add($"⚡ {histCombW.Value:0}{unitW}{wDelta}");
                    }
                    if (e.CoolDownCpuC is > 0 && e.CoolDownGpuC is > 0)
                        coolSubParts.Add($"−{e.CoolDownCpuC.Value}°/−{e.CoolDownGpuC.Value}°");
                    else if (e.CoolDownDropC is > 0)
                        coolSubParts.Add($"−{e.CoolDownDropC.Value}°");
                    else if (e.FanMaxRpm is > 0)
                        coolSubParts.Add($"{e.FanMaxRpm.Value} RPM");
                    string coolStr = coolSubParts.Count > 0 ? $"{coolLine1}\n{string.Join(" · ", coolSubParts)}" : coolLine1;

                    string BuildChipLine(string prefix, string temp, string watts, string clk, string eff)
                    {
                        var items = new List<string>(4);
                        if (!string.IsNullOrEmpty(temp)) items.Add(temp);
                        if (!string.IsNullOrEmpty(watts)) items.Add(watts);
                        if (!string.IsNullOrEmpty(clk)) items.Add(clk);
                        if (!string.IsNullOrEmpty(eff)) items.Add(eff);
                        if (items.Count == 0) return "";
                        return string.IsNullOrEmpty(prefix) ? string.Join(" · ", items) : $"{prefix} {string.Join(" · ", items)}";
                    }

                    double? cpuEff = e.LoadProfile != ThermalLoadProfile.GpuD3d11
                        ? LaptopCheckupService.ComputeEfficiencyPtsPerWatt(e.CpuMultiScore ?? e.CpuScore, e.SustainedCpuWatts)
                        : null;
                    double? gpuEffW = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu
                        ? LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(e.IsDiscreteGpu, e.AvgGpuWatts, e.GpuPackageWatts)
                        : null;
                    double? gpuEff = gpuEffW.HasValue
                        ? LaptopCheckupService.ComputeEfficiencyPtsPerWatt(e.GpuScore, gpuEffW)
                        : null;
                    string cpuEffInline = cpuEff.HasValue ? "⚡ " + LaptopCheckupService.FormatEfficiencyPtsPerWatt(cpuEff) : "";
                    string gpuEffInline = gpuEff.HasValue ? "⚡ " + LaptopCheckupService.FormatEfficiencyPtsPerWatt(gpuEff) : "";

                    string cpuLine = e.LoadProfile != ThermalLoadProfile.GpuD3d11
                        ? BuildChipLine(
                            e.LoadProfile == ThermalLoadProfile.CpuAndGpu ? "CPU:" : "",
                            FmtHistIntPair(e.SustainedCpuTempC, e.PeakCpuTempC, "°"),
                            FmtHistDblPair(e.SustainedCpuWatts, e.PeakCpuWatts, "0", unitW),
                            FmtHistDblPair(e.SustainedCpuGhz, e.PeakCpuGhz, "0.00", unitGhz),
                            cpuEffInline)
                        : "";
                    string gpuLine = e.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu
                        ? BuildChipLine(
                            e.LoadProfile == ThermalLoadProfile.CpuAndGpu ? "GPU:" : "",
                            FmtHistIntPair(e.AvgGpuTempC, e.PeakGpuTempC, "°"),
                            FmtHistDblPair(e.AvgGpuWatts, e.PeakGpuWatts, "0", unitW),
                            FmtHistIntPair(e.MedianGpuClockMhz, e.PeakGpuClockMhz, unitMhz),
                            gpuEffInline)
                        : "";

                    string telemetryStr = (cpuLine.Length > 0, gpuLine.Length > 0) switch
                    {
                        (true, true) => $"{cpuLine}\n{gpuLine}",
                        (true, false) => cpuLine,
                        (false, true) => gpuLine,
                        _ => "—"
                    };

                    string dateText = (isBase ? "★ " : "") + e.CapturedAtUtc.ToLocalTime().ToString("dd.MM.yy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                    string condGridStr = LaptopCheckupService.FormatHistoryConditionsForGrid(e);
                    string condTooltipStr = LaptopCheckupService.FormatHistoryConditionsSummary(e);
                    int rowIdx = dgvHistory.Rows.Add(
                        isCmpBase ? "☑" : "☐",
                        dateText,
                        LaptopCheckupService.FormatHistoryModeShort(e),
                        comboText,
                        cpuScText,
                        cpuText,
                        gpuText,
                        coolStr,
                        telemetryStr,
                        condGridStr,
                        e.Note ?? "");
                    var rowObj = dgvHistory.Rows[rowIdx];
                    rowObj.Tag = e;
                    rowObj.Cells[0].ToolTipText = L.T("Нажмите, чтобы сравнить остальные прогоны с этой строкой в %", "Click to compare other runs against this row in %", "点击以百分比对比其余记录");
                    rowObj.Cells[1].ToolTipText = e.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                        + (isBase ? " — " + L.T("★ Текущий эталон модели", "★ Current model baseline", "★ 当前本机基准") : "");
                    string effTip = "";
                    if (cpuEff.HasValue || gpuEff.HasValue)
                    {
                        var effParts = new List<string>(2);
                        if (cpuEff.HasValue) effParts.Add($"CPU: {LaptopCheckupService.FormatEfficiencyPtsPerWatt(cpuEff)}");
                        if (gpuEff.HasValue) effParts.Add($"GPU: {LaptopCheckupService.FormatEfficiencyPtsPerWatt(gpuEff)}");
                        effTip = "\n⚡ " + L.T("Эффективность", "Efficiency", "能效") + ": " + string.Join(" · ", effParts);
                    }
                    var coolTipLines = new List<string>(4);
                    string scopeTipLbl = LaptopCheckupService.FormatCoolingScopeLabel(histScope);
                    if (histMainCool.HasValue)
                        coolTipLines.Add(L.T("Охлаждение", "Cooling", "散热评分") + $": {histMainCool.Value}/100" + (string.IsNullOrEmpty(scopeTipLbl) ? "" : $" ({scopeTipLbl})"));
                    if (histCombW is >= 1.0)
                    {
                        string wBreak = e.IsDiscreteGpu && e.ComboCpuAvgW is >= 1.0 && e.ComboGpuAvgW is >= 1.0
                            ? $" (CPU {e.ComboCpuAvgW.Value:0.0} + GPU {e.ComboGpuAvgW.Value:0.0}{unitW})"
                            : (!e.IsDiscreteGpu ? L.T(" (общий пакет SoC/APU)", " (total SoC/APU package)", "（整片 SoC/APU 功耗）") : "");
                        coolTipLines.Add(L.T("Стабильный теплопакет (CPU + GPU)", "Sustained thermal budget (CPU + GPU)", "持续双烤功耗 (CPU + GPU)") + $": ⚡ {histCombW.Value:0}{unitW}{wBreak}");
                    }
                    if (e.FanMaxRpm is > 0)
                        coolTipLines.Add(L.T("Кулеры (макс.)", "Max fans", "最高转速") + $": {e.FanMaxRpm.Value} RPM");
                    if (hasCoolFlags)
                        coolTipLines.Add($"⚠ {e.VerdictLabel}");
                    if (coolTipLines.Count > 0)
                        rowObj.Cells[7].ToolTipText = string.Join("\n", coolTipLines);
                    rowObj.Cells[8].ToolTipText = telemetryStr + effTip;
                    rowObj.Cells[9].ToolTipText = condTooltipStr;
                    if (prevSelectedId is not null && string.Equals(e.Id, prevSelectedId, StringComparison.OrdinalIgnoreCase))
                        restoreIdx = rowIdx;
                }
                if (dgvHistory.Rows.Count > 0)
                    dgvHistory.Rows[restoreIdx >= 0 ? restoreIdx : 0].Selected = true;
                SyncHistoryColumnWidths(dgvHistory.Width > 0 ? dgvHistory.Width : initContentW, force: true);
            }
            finally
            {
                dgvHistory.ResumeLayout();
            }
            SyncHistorySelectionButtons();
        }
        RefreshHistoryGrid();

        dgvHistory.CellFormatting += (_, fe) =>
        {
            if (fe.RowIndex < 0 || fe.RowIndex >= dgvHistory.Rows.Count || fe.CellStyle is null)
                return;
            if (dgvHistory.Rows[fe.RowIndex].Tag is not BenchmarkHistoryEntry entry)
                return;

            bool dark = ThemePalette.Current.IsDark;
            Color cCombo = dark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
            Color cDgpu = dark ? Color.FromArgb(192, 132, 252) : Color.FromArgb(126, 34, 206);
            Color cIgpu = dark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9);
            Color cCpu = dark ? Color.FromArgb(34, 211, 238) : Color.FromArgb(14, 116, 144);
            Color cGood = dark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61);
            Color cWarn = dark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9);
            Color cBad = dark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(185, 28, 28);
            Color cGold = dark ? Color.FromArgb(250, 204, 21) : Color.FromArgb(180, 83, 9);

            Color modeColor = entry.Slot == ThermalBaselineSlot.CpuAndGpu
                ? cCombo
                : entry.LoadProfile == ThermalLoadProfile.GpuD3d11
                    ? (entry.IsDiscreteGpu ? cDgpu : cIgpu)
                    : cCpu;

            if (fe.ColumnIndex == 0)
            {
                bool isCmpBase = string.Equals(entry.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase);
                fe.CellStyle.ForeColor = isCmpBase ? cCombo : ThemePalette.Current.MutedForeground;
            }
            else if (fe.ColumnIndex == 1 && fe.Value is string dateTxt && dateTxt.StartsWith("★ ", StringComparison.Ordinal))
            {
                fe.CellStyle.ForeColor = cGold;
                fe.CellStyle.Font = ThemePalette.SmallBoldFont;
            }
            else if (fe.ColumnIndex == 2 && fe.Value is string modeText)
            {
                string glyph = entry.Slot == ThermalBaselineSlot.CpuAndGpu
                    ? "◆ "
                    : entry.LoadProfile == ThermalLoadProfile.GpuD3d11
                        ? (entry.IsDiscreteGpu ? "▲ " : "● ")
                        : "■ ";
                if (!modeText.StartsWith(glyph, StringComparison.Ordinal))
                    fe.Value = glyph + modeText;
                fe.CellStyle.ForeColor = modeColor;
                fe.FormattingApplied = true;
            }
            else if (fe.ColumnIndex is 3 or 4 or 5 or 6 && fe.Value is string scoreTxt && scoreTxt != "—")
            {
                Color defaultColColor = fe.ColumnIndex switch
                {
                    3 => cCombo,
                    4 or 5 => cCpu,
                    _ => entry.IsDiscreteGpu ? cDgpu : cIgpu
                };
                if (!string.IsNullOrEmpty(compareBaseHistoryId))
                {
                    if (string.Equals(entry.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase))
                    {
                        fe.CellStyle.ForeColor = cCombo;
                    }
                    else
                    {
                        var baseRow = displayedHistory.FirstOrDefault(x => string.Equals(x.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase));
                        double? dp = ComputeHistoryColumnDeltaPct(entry, baseRow, fe.ColumnIndex);
                        fe.CellStyle.ForeColor = dp > 0.05 ? cGood : (dp < -0.05 ? cBad : defaultColColor);
                    }
                }
                else
                {
                    fe.CellStyle.ForeColor = defaultColColor;
                }
            }
            else if (fe.ColumnIndex == 7 && (entry.CoolingScore ?? entry.CombinedCoolingScore) is { } cs)
            {
                string? rowScope = entry.CoolingScope ?? entry.LoadProfile switch
                {
                    ThermalLoadProfile.CpuAndGpu => entry.ComboScore is > 0 ? "split" : "combined",
                    ThermalLoadProfile.GpuD3d11 => "gpu",
                    ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => "cpu",
                    _ => null
                };
                bool rowSingleChip = rowScope is "cpu" or "gpu";
                fe.CellStyle.ForeColor = rowSingleChip
                    ? ThemePalette.Current.MutedForeground
                    : (cs >= 80 ? cGood : (cs >= 60 ? cWarn : cBad));
                fe.CellStyle.Font = ThemePalette.SmallBoldFont;
            }
            else if (fe.ColumnIndex == 8)
            {
                int? pt = LaptopCheckupService.ResolvePeakTempForHistory(entry);
                if (pt.HasValue)
                {
                    bool dgpuOnly = entry.LoadProfile == ThermalLoadProfile.GpuD3d11 && entry.IsDiscreteGpu;
                    bool hot = dgpuOnly ? pt.Value >= 88 : pt.Value >= 95;
                    bool warm = dgpuOnly ? pt.Value >= 78 : pt.Value >= 85;
                    if (hot)
                    {
                        fe.CellStyle.ForeColor = cBad;
                        fe.CellStyle.Font = ThemePalette.SmallBoldFont;
                    }
                    else if (warm)
                    {
                        fe.CellStyle.ForeColor = cWarn;
                    }
                }
            }
            else if (fe.ColumnIndex == 9 && fe.Value is string condTxt)
            {
                string icon = entry.OnAcPower ? "⚡ " : "🔋 ";
                if (!condTxt.StartsWith("⚡ ", StringComparison.Ordinal) && !condTxt.StartsWith("🔋 ", StringComparison.Ordinal))
                {
                    fe.Value = icon + condTxt;
                    fe.FormattingApplied = true;
                }
                bool hasPosOc = (entry.GpuCoreOffsetMhz > 0 || entry.GpuMemOffsetMhz > 0)
                    || (entry.GpuOcEnabled && entry.GpuCoreOffsetMhz == 0 && entry.GpuMemOffsetMhz == 0
                        && !LaptopCheckupService.IsGpuNegativeOffsetOnly(entry.GpuCoreOffsetMhz, entry.GpuMemOffsetMhz)
                        && !(entry.GpuOcLabel?.TrimStart().StartsWith("-", StringComparison.Ordinal) == true));
                bool hasCapOrDownclock = entry.GpuClockLimitMhz > 0
                    || LaptopCheckupService.IsGpuNegativeOffsetOnly(entry.GpuCoreOffsetMhz, entry.GpuMemOffsetMhz)
                    || LaptopCheckupService.IsCpuIntentionallyCapped(entry.CpuTurboBoostMode, entry.CpuMaxFreqMhz, entry.CpuMaxThrottlePercent)
                    || entry.CpuEppPercent is >= 65;
                if (hasPosOc)
                    fe.CellStyle.ForeColor = cDgpu;
                else if (hasCapOrDownclock)
                    fe.CellStyle.ForeColor = cWarn;
            }
        };

        dgvHistory.CellPainting += (_, pe) =>
        {
            if (pe.RowIndex < 0 || pe.RowIndex >= dgvHistory.Rows.Count || pe.ColumnIndex is not (3 or 4 or 5 or 6) || string.IsNullOrEmpty(compareBaseHistoryId))
                return;
            if (dgvHistory.Rows[pe.RowIndex].Tag is not BenchmarkHistoryEntry rowEntry)
                return;
            bool isBaseRow = string.Equals(rowEntry.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase);
            if (isBaseRow && !ResolveHistoryMetricForColumn(rowEntry, pe.ColumnIndex).HasValue)
                return;
            var baseEntry = displayedHistory.FirstOrDefault(x => string.Equals(x.Id, compareBaseHistoryId, StringComparison.OrdinalIgnoreCase));
            double? deltaPct = isBaseRow ? 0.0 : ComputeHistoryColumnDeltaPct(rowEntry, baseEntry, pe.ColumnIndex);
            if (!isBaseRow && !deltaPct.HasValue)
                return;
            if (pe.Graphics is null)
                return;

            pe.PaintBackground(pe.ClipBounds, true);
            EnsureHistoryCompareBrushes(ThemePalette.Current.IsDark);
            int pad = ThemePalette.Scale(this, 2);
            int barH = Math.Max(2, ThemePalette.Scale(this, 2));
            int availW = Math.Max(4, pe.CellBounds.Width - pad * 2);
            int availH = Math.Max(4, pe.CellBounds.Height - pad * 2);

            if (isBaseRow)
            {
                pe.Graphics.FillRectangle(histBarBaseFill!, pe.CellBounds.X + pad, pe.CellBounds.Y + pad, availW, availH);
                pe.Graphics.FillRectangle(histBarBaseEdge!, pe.CellBounds.X + pad, pe.CellBounds.Bottom - barH - 1, availW, barH);
            }
            else if (deltaPct is > 0.05)
            {
                int fillW = Math.Max(6, (int)Math.Round(availW * Math.Clamp(deltaPct.Value / 50.0, 0.12, 1.0)));
                pe.Graphics.FillRectangle(histBarPosFill!, pe.CellBounds.X + pad, pe.CellBounds.Y + pad, fillW, availH);
                pe.Graphics.FillRectangle(histBarPosEdge!, pe.CellBounds.X + pad, pe.CellBounds.Bottom - barH - 1, fillW, barH);
            }
            else if (deltaPct is < -0.05)
            {
                int fillW = Math.Max(6, (int)Math.Round(availW * Math.Clamp(-deltaPct.Value / 50.0, 0.12, 1.0)));
                pe.Graphics.FillRectangle(histBarNegFill!, pe.CellBounds.X + pad, pe.CellBounds.Y + pad, fillW, availH);
                pe.Graphics.FillRectangle(histBarNegEdge!, pe.CellBounds.X + pad, pe.CellBounds.Bottom - barH - 1, fillW, barH);
            }

            pe.PaintContent(pe.ClipBounds);
            pe.Handled = true;
        };

        dgvHistory.CellClick += (_, ce) =>
        {
            if (ce.RowIndex < 0 || ce.RowIndex >= dgvHistory.Rows.Count || ce.ColumnIndex != 0)
                return;
            if (dgvHistory.Rows[ce.RowIndex].Tag is not BenchmarkHistoryEntry clicked)
                return;
            compareBaseHistoryId = string.Equals(compareBaseHistoryId, clicked.Id, StringComparison.OrdinalIgnoreCase)
                ? null
                : clicked.Id;
            RefreshHistoryGrid();
        };

        void OpenHistoryEntryDetails(BenchmarkHistoryEntry entry)
        {
            if (_isTestMode)
                return;
            ShowHistoryEntryDetailsDialog(entry, baselineStore);
        }

        dgvHistory.CellDoubleClick += (_, ce) =>
        {
            if (ce.RowIndex < 0 || ce.RowIndex >= dgvHistory.Rows.Count || ce.ColumnIndex == 0)
                return;
            if (dgvHistory.Rows[ce.RowIndex].Tag is BenchmarkHistoryEntry entry)
                OpenHistoryEntryDetails(entry);
        };

        btnHistDetails.Click += (_, _) =>
        {
            if (GetSelectedHistoryEntry() is { } sel)
                OpenHistoryEntryDetails(sel);
        };

        btnHistSubmitLeaderboard.Click += (_, _) =>
        {
            var sel = GetSelectedHistoryEntry();
            if (sel is null || !_state.Snapshot.IsLaptop || !LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(sel))
                return;
            var payload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(sel, _state.Snapshot);
            using var dlg = BuildLeaderboardPreviewDialog(payload, _isTestMode, _notify, checkupState: null);
            dlg.ShowDialog(this);
        };

        dgvHistory.SelectionChanged += (_, _) => SyncHistorySelectionButtons();
        dgvHistory.ColumnHeaderMouseClick += (_, ce) =>
        {
            var clickedCol = ce.ColumnIndex switch
            {
                1 => (BenchmarkHistorySortColumn?)BenchmarkHistorySortColumn.Date,
                2 => BenchmarkHistorySortColumn.Mode,
                3 => BenchmarkHistorySortColumn.Score,
                4 => BenchmarkHistorySortColumn.Score,
                5 => BenchmarkHistorySortColumn.Score,
                6 => BenchmarkHistorySortColumn.Score,
                7 => histSortCol == BenchmarkHistorySortColumn.PowerWatts ? BenchmarkHistorySortColumn.PowerWatts : BenchmarkHistorySortColumn.CoolingScore,
                8 => BenchmarkHistorySortColumn.PeakTemp,
                _ => null
            };
            if (!clickedCol.HasValue)
                return;
            if (histSortCol == clickedCol.Value)
                histSortDesc = !histSortDesc;
            else
            {
                histSortCol = clickedCol.Value;
                histSortDesc = clickedCol.Value != BenchmarkHistorySortColumn.Mode;
            }
            RefreshHistoryGrid();
        };

        cmbHistModeFilter.SelectedIndexChanged += (_, _) =>
        {
            histModeFilter = (BenchmarkHistoryModeFilter)Math.Clamp(cmbHistModeFilter.SelectedIndex, 0, 5);
            RefreshHistoryGrid();
        };
        cmbHistCondFilter.SelectedIndexChanged += (_, _) =>
        {
            histCondFilter = (BenchmarkHistoryConditionFilter)Math.Clamp(cmbHistCondFilter.SelectedIndex, 0, 4);
            RefreshHistoryGrid();
        };
        cmbHistSort.SelectedIndexChanged += (_, _) =>
        {
            if (syncingHistSortCombo)
                return;
            histSortCol = cmbHistSort.SelectedIndex switch
            {
                1 => BenchmarkHistorySortColumn.Score,
                2 => BenchmarkHistorySortColumn.CoolingScore,
                3 => BenchmarkHistorySortColumn.PowerWatts,
                4 => BenchmarkHistorySortColumn.PeakTemp,
                _ => BenchmarkHistorySortColumn.Date
            };
            histSortDesc = true;
            RefreshHistoryGrid();
        };
        btnResetHistFilters.Click += (_, _) =>
        {
            cmbHistModeFilter.SelectedIndex = 0;
            cmbHistCondFilter.SelectedIndex = 0;
            histModeFilter = BenchmarkHistoryModeFilter.All;
            histCondFilter = BenchmarkHistoryConditionFilter.All;
            RefreshHistoryGrid();
        };

        void DoExportBenchmarkTable(IReadOnlyList<BenchmarkHistoryEntry> entriesToExport)
        {
            using var sfd = new SaveFileDialog
            {
                Filter = L.T(
                    "Excel CSV (*.csv)|*.csv|HTML-таблица (*.html)|*.html",
                    "Excel CSV (*.csv)|*.csv|HTML table (*.html)|*.html",
                    "Excel CSV (*.csv)|*.csv|HTML 表格 (*.html)|*.html"),
                DefaultExt = "csv",
                FileName = $"MagicTray-Benchmark-{DateTime.Now:yyyyMMdd-HHmm}.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                if (sfd.FileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                {
                    string html = LaptopCheckupService.BuildBenchmarkHistoryHtml(_state, entriesToExport, baselineStore: baselineStore);
                    File.WriteAllText(sfd.FileName, html, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
                else
                {
                    string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(_state, entriesToExport, baselineStore: baselineStore);
                    File.WriteAllText(sfd.FileName, csv, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                }
                _notify?.Invoke(L.T(
                    $"Таблица прогонов сохранена ({entriesToExport.Count}): {Path.GetFileName(sfd.FileName)}",
                    $"Benchmark table exported ({entriesToExport.Count}): {Path.GetFileName(sfd.FileName)}",
                    $"测试表格已导出（{entriesToExport.Count} 条）：{Path.GetFileName(sfd.FileName)}"));
            }
            catch (Exception ex)
            {
                _notify?.Invoke(ex.Message);
            }
        }

        btnExportBenchTable.Click += (_, _) => DoExportBenchmarkTable(displayedHistory);
        btnQuickExportTable.Click += (_, _) => DoExportBenchmarkTable(historyEntries);

        btnDeleteHistoryRun.Click += (_, _) =>
        {
            var sel = GetSelectedHistoryEntry();
            if (sel is null)
                return;
            var confirm = MessageBox.Show(
                this,
                L.T(
                    $"Удалить выбранный прогон от {sel.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({LaptopCheckupService.FormatHistoryModeShort(sel)})?\nЭто действие нельзя отменить.",
                    $"Delete the selected run from {sel.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({LaptopCheckupService.FormatHistoryModeShort(sel)})?\nThis cannot be undone.",
                    $"确定删除 {sel.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}（{LaptopCheckupService.FormatHistoryModeShort(sel)}）的测试记录？\n此操作无法撤销。"),
                L.T("Удаление прогона", "Delete run", "删除记录"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes)
                return;
            if (!_isTestMode)
                _ = LaptopCheckupService.DeleteBenchmarkHistoryEntry(sel.Id);
            historyEntries.RemoveAll(e => string.Equals(e.Id, sel.Id, StringComparison.OrdinalIgnoreCase));
            if (compareOverrideEntry is not null && string.Equals(compareOverrideEntry.Id, sel.Id, StringComparison.OrdinalIgnoreCase))
                compareOverrideEntry = null;
            RefreshHistoryGrid();
            // #95: If active filter now hides all remaining runs, reset filters so user immediately sees why total count > 0.
            bool filterHidesRemaining = (histModeFilter != BenchmarkHistoryModeFilter.All || histCondFilter != BenchmarkHistoryConditionFilter.All)
                && displayedHistory.Count == 0 && historyEntries.Count > 0;
            if (filterHidesRemaining)
            {
                cmbHistModeFilter.SelectedIndex = 0;
                cmbHistCondFilter.SelectedIndex = 0;
                histModeFilter = BenchmarkHistoryModeFilter.All;
                histCondFilter = BenchmarkHistoryConditionFilter.All;
                RefreshHistoryGrid();
            }
            RefreshBaselineUi();
            _notify?.Invoke(filterHidesRemaining
                ? L.T("Прогон удалён; фильтры сброшены, чтобы показать оставшиеся записи.", "Run removed; filters reset to show remaining entries.", "已删除该记录；已重置筛选以显示其余记录。")
                : L.T("Запись прогона удалена из истории.", "Benchmark run removed from history.", "已从历史记录中删除该次测试。"));
        };

        btnClearAllHistory.Click += (_, _) =>
        {
            if (historyEntries.Count == 0)
                return;
            int totalToClear = historyEntries.Count;
            if (!_isTestMode)
            {
                var confirm = MessageBox.Show(
                    this,
                    L.T(
                        $"Удалить всю историю прогонов ({totalToClear} записей)?\nЭталоны модели сохранятся, но список истории нельзя будет восстановить.",
                        $"Clear the entire benchmark run history ({totalToClear} entries)?\nSaved model baselines are kept, but history entries cannot be restored.",
                        $"确定清空全部测试历史记录（共 {totalToClear} 条）？\n已保存的本机基准会保留，但历史列表无法恢复。"),
                    L.T("Очистка истории прогонов", "Clear run history", "清空测试历史"),
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes)
                    return;
                _ = LaptopCheckupService.ClearBenchmarkHistory();
            }
            historyEntries.Clear();
            compareOverrideEntry = null;
            histModeFilter = BenchmarkHistoryModeFilter.All;
            histCondFilter = BenchmarkHistoryConditionFilter.All;
            if (cmbHistModeFilter.SelectedIndex != 0) cmbHistModeFilter.SelectedIndex = 0;
            if (cmbHistCondFilter.SelectedIndex != 0) cmbHistCondFilter.SelectedIndex = 0;
            RefreshHistoryGrid();
            RefreshBaselineUi();
            _notify?.Invoke(L.T("История прогонов очищена.", "Benchmark run history cleared.", "测试历史记录已清空。"));
        };

        btnHistEditNote.Click += (_, _) =>
        {
            var sel = GetSelectedHistoryEntry();
            if (sel is null)
                return;
            using var dlg = new Form
            {
                Text = L.T("Заметка к прогону", "Run note", "测试备注"),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.Dpi,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            int dlgW = ThemePalette.Scale(dlg, 360);
            var noteRoot = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(dlg, 12, 10, 12, 10),
                Margin = Padding.Empty
            };
            var lblNoteHint = new Label
            {
                Text = L.T("Короткая пометка (до 60 символов, например: «после чистки»):", "Short label (up to 60 chars, e.g. 'after cleaning'):", "简短备注（最多 60 字符，如“清灰后”）："),
                AutoSize = true,
                MaximumSize = new Size(dlgW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
            };
            var tbNote = new TextBox
            {
                Text = sel.Note ?? "",
                MaxLength = 60,
                Width = dlgW,
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            };
            var noteBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = dlgW, Margin = Padding.Empty };
            var bOk = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", DialogResult = DialogResult.OK, AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3) };
            var bCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), DialogResult = DialogResult.Cancel, AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 0) };
            noteBtns.Controls.AddRange([bOk, bCancel]);
            noteRoot.Controls.AddRange([lblNoteHint, tbNote, noteBtns]);
            dlg.Controls.Add(noteRoot);
            dlg.AcceptButton = bOk;
            dlg.CancelButton = bCancel;
            dlg.DpiChanged += (_, _) =>
            {
                int w = ThemePalette.Scale(dlg, 360);
                noteRoot.Padding = ThemePalette.ScalePadding(dlg, 12, 10, 12, 10);
                lblNoteHint.MaximumSize = new Size(w, 0);
                lblNoteHint.Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6);
                tbNote.Width = w;
                tbNote.Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8);
                noteBtns.Width = w;
                bOk.Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3);
                bCancel.Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3);
                bCancel.Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 0);
                ThemePalette.Apply(dlg);
                ThemePalette.EnsureFormFitsContent(dlg);
                ThemePalette.ClampFormToWorkingArea(dlg);
            };
            ThemePalette.Apply(dlg);
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
            if (ThemePalette.ShowDialogSafe(dlg, this) != DialogResult.OK)
                return;
            string cleaned = LaptopCheckupService.SanitizeHistoryNote(tbNote.Text);
            if (!_isTestMode)
                _ = LaptopCheckupService.UpdateBenchmarkHistoryNote(sel.Id, tbNote.Text);
            int idx = historyEntries.FindIndex(e => string.Equals(e.Id, sel.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                historyEntries[idx] = historyEntries[idx] with { Note = cleaned.Length == 0 ? null : cleaned };
            RefreshHistoryGrid();
        };

        var pnlStep5SummaryHost = new FlowLayoutPanel
        {
            Name = "pnlStep5SummaryHost",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Visible = _step5SubTabIndex == 0
        };
        var pnlStep5HistoryHost = new FlowLayoutPanel
        {
            Name = "pnlStep5HistoryHost",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Visible = _step5SubTabIndex == 1
        };
        pnlStep5HistoryHost.Controls.AddRange([pnlHistoryFilters, dgvHistory, pnlHistoryActions]);

        void SelectStep5SubTab(int subIdx)
        {
            int nextIdx = subIdx == 1 ? 1 : 0;
            bool changed = _step5SubTabIndex != nextIdx || pnlStep5SummaryHost.Visible != (nextIdx == 0) || pnlStep5HistoryHost.Visible != (nextIdx == 1);
            _step5SubTabIndex = nextIdx;
            if (!changed)
                return;

            bool freeze = _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated;
            if (freeze)
                _ = SendMessage(_contentHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            flow.SuspendLayout();
            try
            {
                pnlStep5SummaryHost.Visible = _step5SubTabIndex == 0;
                pnlStep5HistoryHost.Visible = _step5SubTabIndex == 1;
                btnStep5SubSummary.Tag = _step5SubTabIndex == 0 ? "primary" : null;
                btnStep5SubSummary.Font = _step5SubTabIndex == 0 ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
                btnStep5SubHistory.Tag = _step5SubTabIndex == 1 ? "primary" : null;
                btnStep5SubHistory.Font = _step5SubTabIndex == 1 ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
                ThemePalette.Apply(step5SubTabBar);
            }
            finally
            {
                flow.ResumeLayout(true);
                if (freeze && _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated)
                {
                    _ = SendMessage(_contentHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    _contentHost.Invalidate(true);
                }
            }
        }
        btnStep5SubSummary.Click += (_, _) => SelectStep5SubTab(0);
        btnStep5SubHistory.Click += (_, _) => SelectStep5SubTab(1);
        btnStep5SubSummary.Tag = _step5SubTabIndex == 0 ? "primary" : null;
        btnStep5SubHistory.Tag = _step5SubTabIndex == 1 ? "primary" : null;
        baselineActions.Controls.AddRange([btnSaveBaseline, btnUpdateBetterBaseline, btnResetBaseline, btnQuickExportTable]);

        void RebuildTelemetryStatsPanel(ThermalBaselineSlot slot, ThermalLoadTestResult? slotResult)
        {
            int curCardW = ComputeStep5LayoutWidths(GetInnerWidth()).LeftColW;
            if (pnlTelemetryStats.MinimumSize.Width != curCardW || pnlTelemetryStats.MaximumSize.Width != curCardW)
            {
                pnlTelemetryStats.MinimumSize = new Size(curCardW, 0);
                pnlTelemetryStats.MaximumSize = new Size(curCardW, 0);
            }
            int curTblW = Math.Max(ThemePalette.Scale(this, 220), curCardW - ThemePalette.Scale(this, 24));
            if (lblStatsHeader.MaximumSize.Width != curTblW)
                lblStatsHeader.MaximumSize = new Size(curTblW, 0);

            var viewMode = ResolveCompareViewMode(SelectedMode());
            var resCpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu)
                ?? (slot == ThermalBaselineSlot.Cpu ? slotResult : null);
            var resGpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu)
                ?? (slot == ThermalBaselineSlot.Gpu ? slotResult : null);
            var resCombo = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu)
                ?? (slot == ThermalBaselineSlot.CpuAndGpu ? slotResult : null);

            ThermalMeasureStats GetStats(ThermalLoadTestResult? res)
                => res?.MeasureStats ?? LaptopCheckupService.ComputeMeasurePhaseStats(res?.Samples);

            var cpuSrc = viewMode == CompareTableViewMode.FullCombo ? (resCpu ?? resCombo ?? slotResult) : slotResult;
            var gpuSrc = viewMode == CompareTableViewMode.FullCombo ? (resGpu ?? resCombo ?? slotResult) : slotResult;
            var cpuStats = GetStats(cpuSrc);
            var gpuStats = GetStats(gpuSrc);

            var desired = new List<(string Metric, string Min, string Med, string Max, bool IsHeader)>(8)
            {
                (
                    L.T("Показатель", "Metric", "指标"),
                    L.T("Мин.", "Min", "最小"),
                    L.T("Медиана", "Median", "中位"),
                    L.T("Макс.", "Max", "最大"),
                    true)
            };

            string FmtInt(int? v, string suffix) => v.HasValue ? $"{v.Value}{suffix}" : "—";
            string FmtDbl(double? v, string fmt, string suffix) => v.HasValue ? $"{v.Value.ToString(fmt, System.Globalization.CultureInfo.CurrentCulture)}{suffix}" : "—";

            string uGhz = L.T(" ГГц", " GHz", " GHz");
            string uW = L.T(" Вт", " W", " W");
            string uMhz = L.T(" МГц", " MHz", " MHz");

            if (viewMode is CompareTableViewMode.FullCombo or CompareTableViewMode.CpuOnly)
            {
                desired.Add((L.T("Температура CPU (°C)", "CPU Temp (°C)", "CPU 温度 (°C)"), FmtInt(cpuStats.CpuTempC?.Min, " °C"), FmtInt(cpuStats.CpuTempC?.Median, " °C"), FmtInt(cpuStats.CpuTempC?.Max, " °C"), false));
                desired.Add((L.T("Частота CPU (ГГц)", "CPU Clock (GHz)", "CPU 频率 (GHz)"), FmtDbl(cpuStats.CpuClockGhz?.Min, "0.00", uGhz), FmtDbl(cpuStats.CpuClockGhz?.Median, "0.00", uGhz), FmtDbl(cpuStats.CpuClockGhz?.Max, "0.00", uGhz), false));
                desired.Add((L.T("Мощность CPU (Вт)", "CPU Power (W)", "CPU 功耗 (W)"), FmtDbl(cpuStats.CpuPowerWatts?.Min, "0.0", uW), FmtDbl(cpuStats.CpuPowerWatts?.Median, "0.0", uW), FmtDbl(cpuStats.CpuPowerWatts?.Max, "0.0", uW), false));
            }
            if (viewMode is CompareTableViewMode.FullCombo or CompareTableViewMode.GpuOnly)
            {
                desired.Add((L.T("Температура GPU (°C)", "GPU Temp (°C)", "GPU 温度 (°C)"), FmtInt(gpuStats.GpuTempC?.Min, " °C"), FmtInt(gpuStats.GpuTempC?.Median, " °C"), FmtInt(gpuStats.GpuTempC?.Max, " °C"), false));
                desired.Add((L.T("Частота GPU (МГц)", "GPU Clock (MHz)", "GPU 频率 (MHz)"), FmtInt(gpuStats.GpuClockMhz?.Min, uMhz), FmtInt(gpuStats.GpuClockMhz?.Median, uMhz), FmtInt(gpuStats.GpuClockMhz?.Max, uMhz), false));
                desired.Add((L.T("Мощность GPU (Вт)", "GPU Power (W)", "GPU 功耗 (W)"), FmtDbl(gpuStats.GpuPowerWatts?.Min, "0.0", uW), FmtDbl(gpuStats.GpuPowerWatts?.Median, "0.0", uW), FmtDbl(gpuStats.GpuPowerWatts?.Max, "0.0", uW), false));
            }

            bool isDark = ThemePalette.Current.IsDark;
            bool themeChanged = lastStatsDark != isDark;
            lastStatsDark = isDark;
            bool rowCountChanged = statsRowCells.Count != desired.Count;
            bool widthChanged = tblTelemetry.Width != curTblW || tblTelemetry.MinimumSize.Width != curTblW || tblTelemetry.MaximumSize.Width != curTblW;

            int[] colWidths = ComputeAbsoluteColumnWidths(curTblW, [40f, 20f, 20f, 20f]);
            var cellPad = ThemePalette.ScalePadding(this, 6, 5, 6, 5);
            bool anyChanged = rowCountChanged || widthChanged || themeChanged;
            int minCellH = ThemePalette.Scale(this, 26);
            var cellSurface = ThemePalette.Current.Background;

            bool useRedrawFreeze = rowCountChanged && pnlTelemetryStats.IsHandleCreated;
            if (useRedrawFreeze)
                _ = SendMessage(pnlTelemetryStats.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);

            tblTelemetry.SuspendLayout();
            try
            {
                while (statsRowCells.Count > desired.Count)
                {
                    int lastIdx = statsRowCells.Count - 1;
                    var cells = statsRowCells[lastIdx];
                    statsRowCells.RemoveAt(lastIdx);
                    for (int c = 0; c < cells.Length; c++)
                    {
                        tblTelemetry.Controls.Remove(cells[c]);
                        cells[c].Dispose();
                    }
                    if (tblTelemetry.RowStyles.Count > lastIdx)
                        tblTelemetry.RowStyles.RemoveAt(lastIdx);
                    tblTelemetry.RowCount = statsRowCells.Count;
                }

                bool addedRows = false;
                while (statsRowCells.Count < desired.Count)
                {
                    int r = tblTelemetry.RowCount++;
                    tblTelemetry.RowStyles.Add(new RowStyle(SizeType.Absolute, minCellH));
                    var cells = new Label[4];
                    for (int c = 0; c < 4; c++)
                    {
                        var lbl = new Label
                        {
                            AutoSize = false,
                            Dock = DockStyle.Fill,
                            Margin = Padding.Empty,
                            Padding = cellPad,
                            TextAlign = c == 0 ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight,
                            BackColor = Color.Transparent,
                            Tag = "keep-color",
                            Visible = true,
                            UseMnemonic = false
                        };
                        cells[c] = lbl;
                        tblTelemetry.Controls.Add(lbl, c, r);
                    }
                    statsRowCells.Add(cells);
                    addedRows = true;
                }
                if (addedRows)
                    anyChanged = true;

                var fgColor = ThemePalette.Current.Foreground;
                var mutedColor = ThemePalette.Current.MutedForeground;
                var accentColor = ThemePalette.Current.Accent;

                int totalRowH = 0;
                for (int r = 0; r < desired.Count; r++)
                {
                    var row = desired[r];
                    var cells = statsRowCells[r];
                    string[] vals = [row.Metric, row.Min, row.Med, row.Max];
                    var wantFont = row.IsHeader ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
                    Font[] rowFonts =
                    [
                        wantFont,
                        wantFont,
                        !row.IsHeader ? ThemePalette.SmallBoldFont : wantFont,
                        wantFont
                    ];
                    for (int c = 0; c < 4; c++)
                    {
                        var lbl = cells[c];
                        if (lbl.Text != vals[c]) { lbl.Text = vals[c]; anyChanged = true; }
                        if (!ReferenceEquals(lbl.Font, rowFonts[c])) { lbl.Font = rowFonts[c]; anyChanged = true; }
                        if (lbl.Padding != cellPad) { lbl.Padding = cellPad; anyChanged = true; }
                        if (lbl.BackColor != Color.Transparent) { lbl.BackColor = Color.Transparent; anyChanged = true; }
                        Color wantColor = row.IsHeader
                            ? mutedColor
                            : (c == 0 ? fgColor : (c == 2 && vals[c] != "—" ? accentColor : mutedColor));
                        if (lbl.ForeColor != wantColor) { lbl.ForeColor = wantColor; anyChanged = true; }
                    }
                    int rowH = MeasureTableRowHeight(vals, rowFonts, colWidths, cellPad, minCellH);
                    if (tblTelemetry.RowStyles[r].SizeType != SizeType.Absolute || Math.Abs(tblTelemetry.RowStyles[r].Height - rowH) > 0.5f)
                    {
                        tblTelemetry.RowStyles[r].SizeType = SizeType.Absolute;
                        tblTelemetry.RowStyles[r].Height = rowH;
                        anyChanged = true;
                    }
                    totalRowH += rowH;
                }

                int totalTblH = desired.Count > 0 ? totalRowH + 2 : 0;
                if (widthChanged || tblTelemetry.Height != totalTblH || tblTelemetry.MinimumSize.Height != totalTblH || tblTelemetry.MaximumSize.Height != totalTblH)
                {
                    tblTelemetry.MinimumSize = new Size(curTblW, totalTblH);
                    tblTelemetry.MaximumSize = new Size(curTblW, totalTblH);
                    tblTelemetry.Size = new Size(curTblW, totalTblH);
                    anyChanged = true;
                }

                if (themeChanged || addedRows || tblTelemetry.BackColor != cellSurface)
                    tblTelemetry.BackColor = cellSurface;
            }
            finally
            {
                bool hasHandle = tblTelemetry.IsHandleCreated;
                tblTelemetry.ResumeLayout(anyChanged && hasHandle);
                if (anyChanged && hasHandle)
                {
                    tblTelemetry.PerformLayout();
                    pnlTelemetryStats.PerformLayout();
                }
                if (useRedrawFreeze)
                {
                    _ = SendMessage(pnlTelemetryStats.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    pnlTelemetryStats.Invalidate(true);
                }
                else if (anyChanged && hasHandle)
                {
                    tblTelemetry.Invalidate(true);
                }
            }
        }

        void RebuildComparisonPanel(ThermalBaselineSlot slot, ThermalBaselineRecord? slotBase, ThermalLoadTestResult? slotResult)
        {
            string slotMarks =
                $"CPU {(baselineStore.Cpu is not null ? "✓" : "—")}  ·  " +
                $"GPU {(baselineStore.Gpu is not null ? "✓" : "—")}  ·  " +
                $"CPU+GPU {(baselineStore.CpuAndGpu is not null ? "✓" : "—")}";
            int curCardW = ComputeStep5LayoutWidths(GetInnerWidth()).RightColW;
            if (pnlCompare.MinimumSize.Width != curCardW || pnlCompare.MaximumSize.Width != curCardW)
            {
                pnlCompare.MinimumSize = new Size(curCardW, 0);
                pnlCompare.MaximumSize = new Size(curCardW, 0);
            }
            int curTblW = Math.Max(ThemePalette.Scale(this, 220), curCardW - ThemePalette.Scale(this, 24));
            if (lblCmpHeader.MaximumSize.Width != curTblW)
                lblCmpHeader.MaximumSize = new Size(curTblW, 0);

            string rawModel = LaptopCheckupService.NormalizeSmbiosLabel(_state.Snapshot.SystemModel);
            if (string.IsNullOrWhiteSpace(rawModel) || rawModel == "—")
            {
                rawModel = LaptopCheckupService.NormalizeSmbiosLabel(hwCap.ModelName);
                if (string.IsNullOrWhiteSpace(rawModel))
                    rawModel = LaptopCheckupService.ReadFastBiosModelFromRegistry();
                if (string.IsNullOrWhiteSpace(rawModel))
                    rawModel = "Windows Laptop";
            }
            string modelDisplay = LaptopCheckupService.FormatModelWithFamily(rawModel, _state.Snapshot.SystemFamily);
            if (string.IsNullOrWhiteSpace(modelDisplay))
                modelDisplay = rawModel;

            string wantHeader = L.T(
                $"Сравнение с эталоном — {modelDisplay}",
                $"Baseline Comparison — {modelDisplay}",
                $"本机与基准对比 — {modelDisplay}");
            if (lblCmpHeader.Text != wantHeader)
                lblCmpHeader.Text = wantHeader;

            // Explicit run conditions (passive QueryDisplayConfig lookup avoids waking a sleeping dGPU).
            string? effectiveDisplayOutput = slotResult?.DisplayOutput ?? _state.Snapshot.DisplayOutput;
            if (string.IsNullOrWhiteSpace(effectiveDisplayOutput) && !_isTestMode)
                effectiveDisplayOutput = _cachedPassiveDisplayOutput ??= GpuController.QueryActiveDisplayOutputSummary();

            bool onAc = slotResult?.OnAcPower ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
            string powerSrc = LaptopCheckupService.FormatPowerSourceForReport(
                onAc,
                slotResult?.BatteryDropPct,
                slotResult?.BatteryDropWh,
                slotResult?.ChargerPowerNote ?? _state.Snapshot.ChargerPowerNote);
            string dispOut = LaptopCheckupService.FormatDisplayOutputLabel(effectiveDisplayOutput);
            string biosLabel = LaptopCheckupService.FormatPowerModeLabel(slotResult?.PowerModeLabel ?? LaptopCheckupService.CaptureCurrentPowerModeKey());
            var cpuCondSrc = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu) ?? slotResult;
            var gpuCondSrc = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu) ?? slotResult;
            string turboLabel = cpuCondSrc?.CpuTurboBoostMode is { } boostRaw
                ? (LaptopCheckupService.FormatCpuTurboModeLocalized(boostRaw) ?? FormatTurboModeShort(GpuController.CurrentEffectiveTurboBoostMode))
                : FormatTurboModeShort(GpuController.CurrentEffectiveTurboBoostMode);
            string cpuExtraCaps = LaptopCheckupService.FormatCpuLimitsShort(
                null,
                cpuCondSrc?.CpuMaxFreqMhz,
                cpuCondSrc?.CpuMaxThrottlePercent,
                cpuCondSrc?.CpuEppPercent,
                includeTurboMode: false);
            int effGpuCore = gpuCondSrc is { GpuOcEnabled: true } ? gpuCondSrc.GpuCoreOffsetMhz
                : (effectiveHasDgpu && !IsDgpuDisabledNow() ? GpuOverclockController.LastKnownCoreMhz : 0);
            int effGpuMem = gpuCondSrc is { GpuOcEnabled: true } ? gpuCondSrc.GpuMemOffsetMhz
                : (effectiveHasDgpu && !IsDgpuDisabledNow() ? GpuOverclockController.LastKnownMemMhz : 0);
            int effGpuCap = gpuCondSrc is { GpuClockLimitMhz: > 0 } ? gpuCondSrc.GpuClockLimitMhz
                : (effectiveHasDgpu && !IsDgpuDisabledNow() ? GpuOverclockController.LastKnownClockLimitMhz : 0);
            string gpuTuningLabel = LaptopCheckupService.FormatGpuTuningShort(
                effGpuCore != 0 || effGpuMem != 0 || (gpuCondSrc?.GpuOcEnabled == true),
                effGpuCore, effGpuMem, effGpuCap);

            if (lblRunConditions.MaximumSize.Width != curTblW)
                lblRunConditions.MaximumSize = new Size(curTblW, 0);
            var condParts = new List<string>(7)
            {
                powerSrc,
                dispOut,
                L.T($"BIOS: {biosLabel}", $"BIOS: {biosLabel}", $"BIOS：{biosLabel}"),
                L.T($"Turbo: {turboLabel}", $"Turbo: {turboLabel}", $"睿频：{turboLabel}")
            };
            if (!string.IsNullOrWhiteSpace(cpuExtraCaps))
                condParts.Add(cpuExtraCaps);
            condParts.Add(gpuTuningLabel == L.T("Сток", "Stock", "默认")
                ? L.T("GPU: сток", "GPU: stock", "GPU：默认")
                : gpuTuningLabel);
            string wantConditions = $"{string.Join(" • ", condParts)}  ({slotMarks})";
            if (lblRunConditions.Text != wantConditions)
                lblRunConditions.Text = wantConditions;

            var viewMode = ResolveCompareViewMode(SelectedMode());
            var refBaseForHeader = compareOverrideEntry is not null
                ? LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(compareOverrideEntry)
                : (viewMode == CompareTableViewMode.FullCombo
                    ? (baselineStore.Cpu ?? baselineStore.Gpu ?? baselineStore.CpuAndGpu ?? slotBase)
                    : slotBase);
            string refColHeader;
            if (compareOverrideEntry is not null)
            {
                string dStr = compareOverrideEntry.CapturedAtUtc.ToLocalTime().ToString("dd.MM", System.Globalization.CultureInfo.InvariantCulture);
                refColHeader = L.T($"Прогон ({dStr})", $"History ({dStr})", $"历史 ({dStr})");
            }
            else if (refBaseForHeader is not null && refBaseForHeader.SavedAtUtc.Year >= 2020)
            {
                string dStr = refBaseForHeader.SavedAtUtc.ToLocalTime().ToString("dd.MM", System.Globalization.CultureInfo.InvariantCulture);
                bool foreignModel = LaptopCheckupService.AreBaselineModelsIncompatible(refBaseForHeader.ModelHint, rawModel);
                refColHeader = foreignModel
                    ? L.T($"Эталон ({refBaseForHeader.ModelHint}, {dStr})", $"Baseline ({refBaseForHeader.ModelHint}, {dStr})", $"基准 ({refBaseForHeader.ModelHint}, {dStr})")
                    : L.T($"Эталон ({dStr})", $"Baseline ({dStr})", $"本机基准 ({dStr})");
            }
            else
            {
                refColHeader = L.T("Эталон этой модели", "Model Baseline", "本机基准");
            }

            var desiredRows = new List<(string Metric, string Current, string Reference, string Delta, int DeltaSign, bool IsHeader)>(12)
            {
                (
                    L.T("Показатель", "Metric", "指标"),
                    L.T("Текущий", "Current", "当前"),
                    refColHeader,
                    L.T("Разница (+ / −)", "Delta (+ / −)", "差值 (+ / −)"),
                    0,
                    true)
            };

            (string dText, int dSign) FormatIntDelta(int? cur, int? bas, bool higherIsBetter, string suffix = "", bool asPercent = false, double neutralBand = 0.0)
            {
                if (!cur.HasValue || !bas.HasValue || (asPercent && bas.Value == 0))
                    return ("—", 0);
                int diff = cur.Value - bas.Value;
                if (diff == 0) return ($"0{suffix}", 0);
                double pct = asPercent ? (diff * 100.0 / bas.Value) : diff;
                int sign = Math.Abs(pct) <= neutralBand ? 0 : (higherIsBetter ? Math.Sign(diff) : -Math.Sign(diff));
                string txt = asPercent
                    ? $"{pct:+0.0;-0.0;0.0}%"
                    : $"{diff:+0;-0;0}{suffix}";
                return (txt, sign);
            }
            (string dText, int dSign) FormatDoubleDelta(double? cur, double? bas, bool higherIsBetter, string fmt, string suffix, double neutralBand = 0.0)
            {
                if (!cur.HasValue || !bas.HasValue)
                    return ("—", 0);
                double diff = cur.Value - bas.Value;
                if (Math.Abs(diff) < 0.05) return ($"0{suffix}", 0);
                int sign = Math.Abs(diff) <= neutralBand ? 0 : (higherIsBetter ? Math.Sign(diff) : -Math.Sign(diff));
                return ($"{diff.ToString(fmt, System.Globalization.CultureInfo.CurrentCulture)}{suffix}", sign);
            }

            var cleanPerf = LaptopCheckupService.ComputeCleanPerformanceSummary(_state);
            var resCpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu)
                ?? (slot == ThermalBaselineSlot.Cpu ? slotResult : null);
            var resGpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu)
                ?? (slot == ThermalBaselineSlot.Gpu ? slotResult : null);
            var resCombo = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu)
                ?? (slot == ThermalBaselineSlot.CpuAndGpu ? slotResult : null);

            var baseCpu = baselineStore.Cpu;
            var baseGpu = baselineStore.Gpu;
            var baseCombo = baselineStore.CpuAndGpu;

            void AddScoreRow(string name, int? cur, int? bas)
            {
                var d = FormatIntDelta(cur, bas, higherIsBetter: true, asPercent: true, neutralBand: 1.5);
                desiredRows.Add((name, cur?.ToString() ?? "—", bas?.ToString() ?? "—", d.dText, d.dSign, false));
            }
            void AddCoolingRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec, string? scopeOverride = null, int? curOverride = null, int? basOverride = null)
            {
                int? curScore = curOverride ?? src?.CoolingScore;
                int? basScore = basOverride ?? basRec?.CoolingScore;
                string? scope = scopeOverride ?? (src?.LoadProfile switch
                {
                    ThermalLoadProfile.AllCoreCooling => "cpu",
                    ThermalLoadProfile.GpuD3d11 => "gpu",
                    ThermalLoadProfile.CpuAndGpu => "combined",
                    _ => null
                });
                string scopeTag = !string.IsNullOrWhiteSpace(scope)
                    ? $" ({LaptopCheckupService.FormatCoolingScopeLabel(scope)})"
                    : "";
                var coolD = FormatIntDelta(curScore, basScore, higherIsBetter: true, neutralBand: 1.0);
                desiredRows.Add((
                    L.T("Охлаждение", "Cooling", "散热") + scopeTag,
                    curScore is { } ccs ? $"{ccs}/100" : "—",
                    basScore is { } bcs ? $"{bcs}/100" : "—",
                    coolD.dText, coolD.dSign, false));
            }
            void AddPeakCpuRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                int? basPeakCpu = basRec is { PeakCpuTempC: > 0 } ? basRec.PeakCpuTempC : null;
                var cpuTD = FormatIntDelta(src?.PeakCpuTempC, basPeakCpu, higherIsBetter: false, suffix: " °C", neutralBand: 1.0);
                desiredRows.Add((
                    L.T("Пик CPU °C", "Peak CPU °C", "CPU 峰值温度"),
                    src?.PeakCpuTempC is { } cpt ? $"{cpt} °C" : "—",
                    basPeakCpu.HasValue ? $"{basPeakCpu.Value} °C" : "—",
                    cpuTD.dText, cpuTD.dSign, false));
            }
            void AddPeakGpuRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                var gpuTD = FormatIntDelta(src?.PeakGpuTempC, basRec?.PeakGpuTempC, higherIsBetter: false, suffix: " °C", neutralBand: 1.0);
                desiredRows.Add((
                    L.T("Пик GPU °C", "Peak GPU °C", "GPU 峰值温度"),
                    src?.PeakGpuTempC is { } gpt ? $"{gpt} °C" : "—",
                    basRec?.PeakGpuTempC is { } bgt ? $"{bgt} °C" : "—",
                    gpuTD.dText, gpuTD.dSign, false));
            }
            void AddCpuPowerRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                double? curW = src?.SustainedCpuWatts;
                double? basW = basRec?.AvgCpuWatts;
                var wD = FormatDoubleDelta(curW, basW, higherIsBetter: true, "+0.0;-0.0;0.0", L.T(" Вт", " W", " W"), neutralBand: 1.0);
                desiredRows.Add((
                    L.T("Мощность CPU", "CPU Power", "CPU 功耗"),
                    curW.HasValue ? $"{curW.Value:0.0}{L.T(" Вт", " W", " W")}" : "—",
                    basW.HasValue ? $"{basW.Value:0.0}{L.T(" Вт", " W", " W")}" : "—",
                    wD.dText, wD.dSign, false));
            }
            void AddGpuPowerRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                double? curW = src?.AvgGpuWatts ?? src?.PeakGpuWatts;
                double? basW = basRec?.AvgGpuWatts;
                var wD = FormatDoubleDelta(curW, basW, higherIsBetter: true, "+0.0;-0.0;0.0", L.T(" Вт", " W", " W"), neutralBand: 1.0);
                desiredRows.Add((
                    L.T("Мощность GPU", "GPU Power", "GPU 功耗"),
                    curW.HasValue ? $"{curW.Value:0.0}{L.T(" Вт", " W", " W")}" : "—",
                    basW.HasValue ? $"{basW.Value:0.0}{L.T(" Вт", " W", " W")}" : "—",
                    wD.dText, wD.dSign, false));
            }
            void AddCpuClockRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                var ghzD = FormatDoubleDelta(src?.SustainedCpuGhz, basRec?.SustainedCpuGhz, higherIsBetter: true, "+0.00;-0.00;0.00", L.T(" ГГц", " GHz", " GHz"), neutralBand: 0.05);
                desiredRows.Add((
                    L.T("Частота CPU", "CPU Clock", "CPU 频率"),
                    src?.SustainedCpuGhz is { } cg ? $"{cg:0.00}{L.T(" ГГц", " GHz", " GHz")}" : "—",
                    basRec?.SustainedCpuGhz is { } bg ? $"{bg:0.00}{L.T(" ГГц", " GHz", " GHz")}" : "—",
                    ghzD.dText, ghzD.dSign, false));
            }
            void AddGpuClockRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec)
            {
                int? curMhz = src?.MedianGpuClockMhz ?? src?.MeasureStats?.GpuClockMhz?.Median;
                int? basMhz = basRec?.MedianGpuClockMhz;
                string mhzUnit = L.T(" МГц", " MHz", " MHz");
                var mhzD = FormatIntDelta(curMhz, basMhz, higherIsBetter: true, suffix: mhzUnit, neutralBand: 25.0);
                desiredRows.Add((
                    L.T("Частота GPU (МГц)", "GPU Clock (MHz)", "GPU 频率 (MHz)"),
                    curMhz.HasValue ? $"{curMhz.Value}{mhzUnit}" : "—",
                    basMhz.HasValue ? $"{basMhz.Value}{mhzUnit}" : "—",
                    mhzD.dText, mhzD.dSign, false));
            }

            void AddThermalBudgetRow(ThermalLoadTestResult? src, ThermalBaselineRecord? basRec, bool? fallbackIsDiscrete)
            {
                double? curW = LaptopCheckupService.ComputeSustainedCombinedWatts(src, fallbackIsDiscreteGpu: fallbackIsDiscrete);
                double? basW = basRec is not null
                    ? LaptopCheckupService.ComputeSustainedCombinedWatts(basRec.GpuTargetIsDiscrete ?? fallbackIsDiscrete, basRec.ComboCpuAvgW, basRec.ComboGpuAvgW)
                    : null;
                if (!curW.HasValue && !basW.HasValue)
                    return;
                string wUnit = L.T(" Вт", " W", " W");
                var wD = FormatDoubleDelta(curW, basW, higherIsBetter: true, "+0;-0;0", wUnit, neutralBand: 2.0);
                desiredRows.Add((
                    L.T("Теплопакет (CPU + GPU)", "Thermal budget (CPU + GPU)", "双烤功耗 (CPU + GPU)"),
                    curW.HasValue ? $"⚡ {curW.Value:0}{wUnit}" : "—",
                    basW.HasValue ? $"⚡ {basW.Value:0}{wUnit}" : "—",
                    wD.dText, wD.dSign, false));
            }
            if (viewMode == CompareTableViewMode.FullCombo)
            {
                var resolvedBases = ResolveComparisonBaselineSlots(baselineStore, compareOverrideEntry);
                var coolSrc = resCombo ?? slotResult;
                var coolBase = resolvedBases.Combo ?? slotBase;
                var cpuSrc = resCpu ?? resCombo ?? slotResult;
                var cpuBase = resolvedBases.Cpu ?? resolvedBases.Combo;
                var gpuSrc = resGpu ?? resCombo ?? slotResult;
                var gpuBase = resolvedBases.Gpu ?? resolvedBases.Combo;
                int? baselineComboScore = LaptopCheckupService.ComputeBaselineComboScore(resolvedBases.Cpu, resolvedBases.Gpu, resolvedBases.Combo);

                var coolSummary = LaptopCheckupService.ResolveEffectiveCoolingSummary(_state);
                int? baseSplitCool = LaptopCheckupService.CombineCoolingScores(resolvedBases.Cpu?.CoolingScore, resolvedBases.Gpu?.CoolingScore);
                int? comboFallbackSplitCool = resolvedBases.Combo is { } cb
                    && (string.Equals(cb.CoolingScope, "split", StringComparison.OrdinalIgnoreCase)
                        || cb.ComboScore is > 0
                        || cb.CombinedCoolingScore is null)
                    ? cb.CoolingScore
                    : null;
                int? baseCombinedCool = resolvedBases.Combo?.CombinedCoolingScore;
                int? primaryBaseCool = coolSummary.Scope switch
                {
                    "split" => baseSplitCool ?? comboFallbackSplitCool,
                    "combined" => baseCombinedCool,
                    "cpu" => resolvedBases.Cpu?.CoolingScore,
                    "gpu" => resolvedBases.Gpu?.CoolingScore,
                    _ => coolBase?.CoolingScore
                };

                AddScoreRow("Combo Score", resCombo?.ComboScore ?? cleanPerf.OverallScore, baselineComboScore);
                AddScoreRow("CPU Score", resCpu?.CpuScore ?? cleanPerf.CpuScore ?? resCombo?.CpuScore, resolvedBases.Cpu?.CpuScore ?? resolvedBases.Combo?.CpuScore);
                AddScoreRow("CPU Single-Core (SC)", resCpu?.CpuSingleScore ?? cleanPerf.CpuSingleScore, resolvedBases.Cpu?.CpuSingleScore ?? resolvedBases.Combo?.CpuSingleScore);
                AddScoreRow("CPU Multi-Core (MC)", resCpu?.CpuMultiScore ?? cleanPerf.CpuMultiScore, resolvedBases.Cpu?.CpuMultiScore ?? resolvedBases.Combo?.CpuMultiScore);
                AddScoreRow("GPU Score", resGpu?.GpuScore ?? cleanPerf.GpuScore ?? resCombo?.GpuScore, resolvedBases.Gpu?.GpuScore ?? resolvedBases.Combo?.GpuScore);
                if (coolSummary.PrimaryScore.HasValue)
                {
                    AddCoolingRow(coolSrc, coolBase, scopeOverride: coolSummary.Scope, curOverride: coolSummary.PrimaryScore, basOverride: primaryBaseCool);
                }
                else
                {
                    AddCoolingRow(coolSrc, coolBase);
                }
                AddThermalBudgetRow(resCombo, resolvedBases.Combo, resGpu?.GpuTargetIsDiscrete ?? resolvedBases.Gpu?.GpuTargetIsDiscrete);
                AddPeakCpuRow(cpuSrc, cpuBase);
                AddPeakGpuRow(gpuSrc, gpuBase);
                AddCpuPowerRow(cpuSrc, cpuBase);
                AddGpuPowerRow(gpuSrc, gpuBase);
                AddCpuClockRow(cpuSrc, cpuBase);
                AddGpuClockRow(gpuSrc, gpuBase);
            }
            else if (viewMode == CompareTableViewMode.CpuOnly)
            {
                AddScoreRow("CPU Score", slotResult?.CpuScore ?? cleanPerf.CpuScore, slotBase?.CpuScore);
                AddScoreRow("CPU Single-Core (SC)", slotResult?.CpuSingleScore ?? cleanPerf.CpuSingleScore, slotBase?.CpuSingleScore);
                AddScoreRow("CPU Multi-Core (MC)", slotResult?.CpuMultiScore ?? cleanPerf.CpuMultiScore, slotBase?.CpuMultiScore);
                AddCoolingRow(slotResult, slotBase);
                AddPeakCpuRow(slotResult, slotBase);
                AddCpuPowerRow(slotResult, slotBase);
                AddCpuClockRow(slotResult, slotBase);
            }
            else
            {
                AddScoreRow("GPU Score", slotResult?.GpuScore ?? cleanPerf.GpuScore, slotBase?.GpuScore);
                AddCoolingRow(slotResult, slotBase);
                AddPeakGpuRow(slotResult, slotBase);
                AddGpuPowerRow(slotResult, slotBase);
                AddGpuClockRow(slotResult, slotBase);
            }

            bool isDark = ThemePalette.Current.IsDark;
            bool themeChanged = lastCmpDark != isDark;
            lastCmpDark = isDark;
            bool rowCountChanged = cmpRowCells.Count != desiredRows.Count;
            bool widthChanged = tblCompare.Width != curTblW || tblCompare.MinimumSize.Width != curTblW || tblCompare.MaximumSize.Width != curTblW;

            int[] colWidths = ComputeAbsoluteColumnWidths(curTblW, [36f, 21f, 22f, 21f]);
            var cmpCellPad = ThemePalette.ScalePadding(this, 6, 5, 6, 5);
            bool anyCmpChanged = rowCountChanged || widthChanged || themeChanged;
            int minCmpCellH = ThemePalette.Scale(this, 26);
            var cmpSurface = ThemePalette.Current.Background;

            bool useRedrawFreeze = rowCountChanged && pnlCompare.IsHandleCreated;
            if (useRedrawFreeze)
                _ = SendMessage(pnlCompare.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);

            tblCompare.SuspendLayout();
            try
            {
                // Remove excess trailing rows when narrowing to CPU-only or GPU-only.
                while (cmpRowCells.Count > desiredRows.Count)
                {
                    int lastIdx = cmpRowCells.Count - 1;
                    var cells = cmpRowCells[lastIdx];
                    cmpRowCells.RemoveAt(lastIdx);
                    for (int c = 0; c < cells.Length; c++)
                    {
                        tblCompare.Controls.Remove(cells[c]);
                        cells[c].Dispose();
                    }
                    if (tblCompare.RowStyles.Count > lastIdx)
                        tblCompare.RowStyles.RemoveAt(lastIdx);
                    tblCompare.RowCount = cmpRowCells.Count;
                }

                // Append missing rows without recreating existing cells.
                bool addedRows = false;
                while (cmpRowCells.Count < desiredRows.Count)
                {
                    int r = tblCompare.RowCount++;
                    tblCompare.RowStyles.Add(new RowStyle(SizeType.Absolute, minCmpCellH));
                    var cells = new Label[4];
                    for (int c = 0; c < 4; c++)
                    {
                        var lbl = new Label
                        {
                            AutoSize = false,
                            Dock = DockStyle.Fill,
                            Margin = Padding.Empty,
                            Padding = cmpCellPad,
                            TextAlign = c == 0 ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight,
                            BackColor = Color.Transparent,
                            Tag = "keep-color",
                            Visible = true,
                            UseMnemonic = false
                        };
                        cells[c] = lbl;
                        tblCompare.Controls.Add(lbl, c, r);
                    }
                    cmpRowCells.Add(cells);
                    addedRows = true;
                }
                if (addedRows)
                    anyCmpChanged = true;

                var goodColor = isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61);
                var badColor = isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(185, 28, 28);
                var fgColor = ThemePalette.Current.Foreground;
                var mutedColor = ThemePalette.Current.MutedForeground;

                int totalCmpRowH = 0;
                // Diff-update every cell's Text, Font, ForeColor, BackColor and measured row height only on actual change.
                for (int r = 0; r < desiredRows.Count; r++)
                {
                    var row = desiredRows[r];
                    var cells = cmpRowCells[r];
                    string[] vals = [row.Metric, row.Current, row.Reference, row.Delta];
                    var baseFont = row.IsHeader ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
                    Font[] rowFonts =
                    [
                        baseFont,
                        (!row.IsHeader && vals[1] != "—") ? ThemePalette.SmallBoldFont : baseFont,
                        baseFont,
                        (!row.IsHeader && row.DeltaSign != 0) ? ThemePalette.SmallBoldFont : baseFont
                    ];

                    for (int c = 0; c < 4; c++)
                    {
                        var lbl = cells[c];
                        if (lbl.Text != vals[c]) { lbl.Text = vals[c]; anyCmpChanged = true; }
                        if (!ReferenceEquals(lbl.Font, rowFonts[c])) { lbl.Font = rowFonts[c]; anyCmpChanged = true; }
                        if (lbl.Padding != cmpCellPad) { lbl.Padding = cmpCellPad; anyCmpChanged = true; }
                        if (lbl.BackColor != Color.Transparent) { lbl.BackColor = Color.Transparent; anyCmpChanged = true; }

                        Color wantColor = c == 3 && !row.IsHeader && row.DeltaSign != 0
                            ? (row.DeltaSign > 0 ? goodColor : badColor)
                            : (row.IsHeader ? mutedColor : (c is 0 or 1 ? fgColor : mutedColor));
                        if (lbl.ForeColor != wantColor) { lbl.ForeColor = wantColor; anyCmpChanged = true; }
                    }
                    int rowH = MeasureTableRowHeight(vals, rowFonts, colWidths, cmpCellPad, minCmpCellH);
                    if (tblCompare.RowStyles[r].SizeType != SizeType.Absolute || Math.Abs(tblCompare.RowStyles[r].Height - rowH) > 0.5f)
                    {
                        tblCompare.RowStyles[r].SizeType = SizeType.Absolute;
                        tblCompare.RowStyles[r].Height = rowH;
                        anyCmpChanged = true;
                    }
                    totalCmpRowH += rowH;
                }

                int totalCmpTblH = desiredRows.Count > 0 ? totalCmpRowH + 2 : 0;
                if (widthChanged || tblCompare.Height != totalCmpTblH || tblCompare.MinimumSize.Height != totalCmpTblH || tblCompare.MaximumSize.Height != totalCmpTblH)
                {
                    tblCompare.MinimumSize = new Size(curTblW, totalCmpTblH);
                    tblCompare.MaximumSize = new Size(curTblW, totalCmpTblH);
                    tblCompare.Size = new Size(curTblW, totalCmpTblH);
                    anyCmpChanged = true;
                }

                if (themeChanged || addedRows || tblCompare.BackColor != cmpSurface)
                    tblCompare.BackColor = cmpSurface;
            }
            finally
            {
                bool hasHandle = tblCompare.IsHandleCreated;
                tblCompare.ResumeLayout(anyCmpChanged && hasHandle);
                if (anyCmpChanged && hasHandle)
                {
                    tblCompare.PerformLayout();
                    pnlCompare.PerformLayout();
                }
                if (useRedrawFreeze)
                {
                    _ = SendMessage(pnlCompare.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    pnlCompare.Invalidate(true);
                }
                else if (anyCmpChanged && hasHandle)
                {
                    tblCompare.Invalidate(true);
                }
            }
        }

        string BuildVerdictTelemetryBullets()
        {
            var lines = new List<string>(3);
            var resCpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu);
            var resGpu = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu);
            var resCombo = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu);
            var vramSrc = resGpu ?? resCombo ?? _state.ThermalResult;
            if (vramSrc is { VramAllocatedMb: > 0 })
            {
                string vramStatus = vramSrc.VramErrorCount > 0
                    ? L.T($"обнаружены ошибки ({vramSrc.VramErrorCount})", $"errors detected ({vramSrc.VramErrorCount})", $"检测到错误 ({vramSrc.VramErrorCount})")
                    : L.T("целостность OK (0 ошибок)", "integrity OK (0 errors)", "完整性正常（0 错误）");
                lines.Add(L.T(
                    $"• Видеопамять (VRAM): {vramSrc.VramAllocatedMb} МБ, {vramStatus}.",
                    $"• Video memory (VRAM): {vramSrc.VramAllocatedMb} MB, {vramStatus}.",
                    $"• 显存 (VRAM)：{vramSrc.VramAllocatedMb} MB，{vramStatus}。"));
            }
            var fanParts = new List<string>(2);
            if (resCpu is { Fan1MaxRpm: > 0 })
            {
                string f = resCpu.Fan2MaxRpm is > 0 ? $"{resCpu.Fan1MaxRpm}/{resCpu.Fan2MaxRpm} RPM" : $"{resCpu.Fan1MaxRpm} RPM";
                fanParts.Add($"CPU {f}");
            }
            if (resGpu is { Fan1MaxRpm: > 0 })
            {
                string f = resGpu.Fan2MaxRpm is > 0 ? $"{resGpu.Fan1MaxRpm}/{resGpu.Fan2MaxRpm} RPM" : $"{resGpu.Fan1MaxRpm} RPM";
                fanParts.Add($"GPU {f}");
            }
            if (fanParts.Count == 0 && (resCombo ?? _state.ThermalResult) is { Fan1MaxRpm: > 0 } fb)
            {
                string f = fb.Fan2MaxRpm is > 0 ? $"{fb.Fan1MaxRpm}/{fb.Fan2MaxRpm} RPM" : $"{fb.Fan1MaxRpm} RPM";
                fanParts.Add(f);
            }
            if (fanParts.Count > 0)
            {
                lines.Add(L.T(
                    $"• Кулеры (пик): {string.Join(" · ", fanParts)}.",
                    $"• Fans (peak): {string.Join(" · ", fanParts)}.",
                    $"• 风扇峰值：{string.Join(" · ", fanParts)}。"));
            }
            return string.Join(Environment.NewLine, lines);
        }

        void SyncLeftRightColumnHeights()
        {
            var lay = ComputeStep5LayoutWidths(GetInnerWidth());
            var coolSize = new Size(lay.LeftColW, 0);
            if (kpiCoolingCard.MinimumSize != coolSize) kpiCoolingCard.MinimumSize = coolSize;
            if (kpiCoolingCard.MaximumSize != coolSize) kpiCoolingCard.MaximumSize = coolSize;
            int coolInnerW = Math.Max(ThemePalette.Scale(this, 180), lay.LeftColW - ThemePalette.Scale(this, 24));
            foreach (Control child in kpiCoolingCard.Controls)
            {
                if (child is Label lbl && lbl != lblCoolingScore && lbl.MaximumSize.Width != coolInnerW)
                    lbl.MaximumSize = new Size(coolInnerW, 0);
            }
            if (!lay.SideBySide || !pnlCompare.Visible || !pnlVerdictCard.Visible)
            {
                var resetMin = new Size(lay.LeftColW, 0);
                if (pnlVerdictCard.MinimumSize != resetMin)
                    pnlVerdictCard.MinimumSize = resetMin;
                return;
            }
            int statsH = (tblTelemetry.Height > 0 ? tblTelemetry.Height + lblStatsHeader.Height + pnlTelemetryStats.Padding.Vertical + ThemePalette.Scale(this, 10) : pnlTelemetryStats.Height)
                + pnlTelemetryStats.Margin.Vertical;
            int coolH = kpiCoolingCard.Visible
                ? Math.Max(ThemePalette.Scale(this, 78), kpiCoolingCard.Height) + kpiCoolingCard.Margin.Vertical
                : 0;
            int cmpH = tblCompare.Height > 0
                ? tblCompare.Height + lblCmpHeader.Height + lblRunConditions.Height + pnlCompare.Padding.Vertical + ThemePalette.Scale(this, 16)
                : pnlCompare.Height;
            int targetVerdictH = Math.Max(ThemePalette.Scale(this, 96), cmpH - statsH - coolH);
            var wantMin = new Size(lay.LeftColW, targetVerdictH);
            if (pnlVerdictCard.MinimumSize != wantMin)
                pnlVerdictCard.MinimumSize = wantMin;
        }

        void RefreshBaselineUi()
        {
            if (IsDisposed || Disposing || btnSubmitLeaderboard.IsDisposed || tblCompare.IsDisposed || lblLiveSettings.IsDisposed)
                return;
            var mode = SelectedMode();
            _selectedBenchmarkMode = mode;

            var slot = SelectedSlot();
            string slotLabel = LaptopCheckupService.FormatBaselineSlotLabel(slot);
            var resolvedSlotBases = ResolveComparisonBaselineSlots(baselineStore, compareOverrideEntry);
            var slotBase = slot switch
            {
                ThermalBaselineSlot.Cpu => resolvedSlotBases.Cpu,
                ThermalBaselineSlot.Gpu => resolvedSlotBases.Gpu,
                _ => resolvedSlotBases.Combo
            };
            if (compareOverrideEntry is not null)
            {
                lblCompareOverrideInfo.Text = L.T(
                    $"Сравнение с прогоном из истории: {compareOverrideEntry.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({LaptopCheckupService.FormatHistoryModeShort(compareOverrideEntry)})",
                    $"Comparing against history run: {compareOverrideEntry.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({LaptopCheckupService.FormatHistoryModeShort(compareOverrideEntry)})",
                    $"正在与历史记录对比：{compareOverrideEntry.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}（{LaptopCheckupService.FormatHistoryModeShort(compareOverrideEntry)}）");
                pnlCompareOverrideBanner.Visible = true;
            }
            else
            {
                pnlCompareOverrideBanner.Visible = false;
            }
            var slotDelta = _state.ThermalSlotDeltas.TryGetValue(slot, out var sd) ? sd : null;
            var slotResult = _state.ThermalSlotResults.TryGetValue(slot, out var sr)
                ? sr
                : (_state.ThermalResult is { } curTr && LaptopCheckupService.ResolveBaselineSlot(curTr.LoadProfile) == slot ? curTr : null);

            lblLiveSettings.Text = FormatLiveSettingsSummary();
            SyncModeTileAvailability();
            SyncPrepMaxModeButton();
            RebuildTelemetryStatsPanel(slot, slotResult);
            RebuildComparisonPanel(slot, slotBase, slotResult);
            if (!_loadRunning && !banner.IsDisposed)
            {
                Color idleAccent = _state.ThermalResult switch
                {
                    { Verdict: CoolingVerdict.Excellent or CoolingVerdict.Normal } => Color.FromArgb(34, 197, 94),
                    { Verdict: CoolingVerdict.OverheatAutoStop or CoolingVerdict.GpuTdrDetected or CoolingVerdict.FanAnomaly or CoolingVerdict.InterruptedBySuspend } => Color.FromArgb(239, 68, 68),
                    { Verdict: CoolingVerdict.ThermalThrottling or CoolingVerdict.WeakCharger or CoolingVerdict.VramErrorsDetected } => Color.FromArgb(245, 158, 11),
                    _ => ThemePalette.Current.Accent
                };
                string idleHead = FormatBenchmarkBannerStatus(false, 0, 0, "", null, 0, false, _state.ThermalResult, LaptopCheckupService.ResolveEffectiveCoolingSummary(_state));
                string idleSub = _state.ThermalResult is null
                    ? L.T(
                        "Выберите режим и нажмите запуск — прогрев исключается из итогового замера.",
                        "Pick a mode and click Start — warm-up is excluded from final metrics.",
                        "选择模式并点击开始 — 预热阶段不计入最终成绩。")
                    : L.T(
                        "Для нового замера нажмите кнопку запуска выше.",
                        "Click a Start button above to run a new benchmark.",
                        "点击上方开始按钮可重新测试。");
                banner.UpdateState(idleHead, idleSub, _state.ThermalResult?.CompletedFullDuration == true ? 100 : 0, idleAccent, _state.ThermalResult is not null);
            }

            var cleanPerf = LaptopCheckupService.ComputeCleanPerformanceSummary(_state);
            var resCpuKpi = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu);
            var resGpuKpi = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu);

            static string FmtScore(int value) => value.ToString("#,0", System.Globalization.CultureInfo.CurrentCulture);
            Color SoftRefColor(Color accent) => BlendColor(ThemePalette.Current.MutedForeground, accent, 0.58);
            var resolvedBasesKpi = ResolveComparisonBaselineSlots(baselineStore, compareOverrideEntry);
            bool anySessionPerfRan = cleanPerf.CpuSingleScore is > 0 || cleanPerf.CpuMultiScore is > 0 || cleanPerf.CpuScore is > 0
                || sessionDgpuResult?.GpuScore is > 0 || sessionIgpuResult?.GpuScore is > 0 || cleanPerf.GpuScore is > 0;

            void ApplyDeltaTag(Label lbl, int currentVal, int baseVal)
            {
                double pct = (currentVal - baseVal) * 100.0 / baseVal;
                lbl.Text = Math.Abs(pct) <= 1.5
                    ? L.T("~0% к эталону", "~0% vs baseline", "与基准持平")
                    : L.T($"{pct:+0.0;-0.0;0.0}% к эталону", $"{pct:+0.0;-0.0;0.0}% vs baseline", $"较基准 {pct:+0.0;-0.0;0.0}%");
                lbl.Tag = pct > 1.5 ? "success" : (pct < -5.0 ? "warning" : "muted");
                ThemePalette.Apply(lbl);
            }

            // KPI Card 1: CPU (Current run -> Baseline -> Latest history -> Empty)
            var cpuBaseKpi = resolvedBasesKpi.Cpu;
            var histCpuMc = historyEntries.FirstOrDefault(e => e.LoadProfile is ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light && (e.CpuMultiScore is > 0 || e.CpuScore is > 0));
            var histCpuSc = historyEntries.FirstOrDefault(e => e.CpuSingleScore is > 0);
            if (cleanPerf.CpuMultiScore is > 0)
            {
                kpiCpu.Value.Text = $"MC {FmtScore(cleanPerf.CpuMultiScore.Value)}";
                kpiCpu.Value.ForeColor = ResolveHeroCpuAccent();
                int? baseMc = cpuBaseKpi?.CpuMultiScore ?? cpuBaseKpi?.CpuScore;
                if (cleanPerf.CpuSingleScore is > 0 && baseMc is > 0)
                {
                    double pct = (cleanPerf.CpuMultiScore.Value - baseMc.Value) * 100.0 / baseMc.Value;
                    string dStr = Math.Abs(pct) <= 1.5 ? "~0%" : $"{pct:+0.0;-0.0;0.0}%";
                    kpiCpu.Sub.Text = L.T($"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · {dStr} к эталону",
                                          $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · {dStr} vs base",
                                          $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · {dStr}");
                    kpiCpu.Sub.Tag = pct > 1.5 ? "success" : (pct < -5.0 ? "warning" : null);
                    ThemePalette.Apply(kpiCpu.Sub);
                }
                else if (cleanPerf.CpuSingleScore is > 0)
                {
                    kpiCpu.Sub.Text = cleanPerf.CpuScore is > 0
                        ? L.T($"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · Сводн. {FmtScore(cleanPerf.CpuScore.Value)}",
                              $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · Comp. {FmtScore(cleanPerf.CpuScore.Value)}",
                              $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)} · 综合 {FmtScore(cleanPerf.CpuScore.Value)}")
                        : $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)}";
                    kpiCpu.Sub.Tag = null;
                    ThemePalette.Apply(kpiCpu.Sub);
                }
                else if (baseMc is > 0)
                {
                    ApplyDeltaTag(kpiCpu.Sub, cleanPerf.CpuMultiScore.Value, baseMc.Value);
                }
                else if (resCpuKpi is { SustainedCpuWatts: > 0 } rcw)
                {
                    double? cpuEff = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(cleanPerf.CpuMultiScore, rcw.SustainedCpuWatts);
                    string effPart = cpuEff.HasValue ? $" · {LaptopCheckupService.FormatEfficiencyPtsPerWatt(cpuEff)}" : "";
                    kpiCpu.Sub.Text = $"{rcw.SustainedCpuWatts.Value:0.0} {L.T("Вт", "W", "W")}{effPart}";
                    kpiCpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiCpu.Sub);
                }
                else
                {
                    kpiCpu.Sub.Text = "Multi-Core";
                    kpiCpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiCpu.Sub);
                }
            }
            else if (cleanPerf.CpuSingleScore is > 0)
            {
                kpiCpu.Value.Text = $"SC {FmtScore(cleanPerf.CpuSingleScore.Value)}";
                kpiCpu.Value.ForeColor = ResolveHeroCpuAccent();
                if (cpuBaseKpi?.CpuSingleScore is > 0)
                {
                    ApplyDeltaTag(kpiCpu.Sub, cleanPerf.CpuSingleScore.Value, cpuBaseKpi.CpuSingleScore.Value);
                }
                else
                {
                    kpiCpu.Sub.Text = resCpuKpi is { SustainedCpuWatts: > 0 } rcw
                        ? $"Single-Core · {rcw.SustainedCpuWatts.Value:0.0} {L.T("Вт", "W", "W")}"
                        : "Single-Core";
                    kpiCpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiCpu.Sub);
                }
            }
            else if (cpuBaseKpi is not null && (cpuBaseKpi.CpuMultiScore is > 0 || cpuBaseKpi.CpuScore is > 0 || cpuBaseKpi.CpuSingleScore is > 0))
            {
                kpiCpu.Value.ForeColor = SoftRefColor(ResolveHeroCpuAccent());
                if (cpuBaseKpi.CpuMultiScore is > 0)
                {
                    kpiCpu.Value.Text = $"MC {FmtScore(cpuBaseKpi.CpuMultiScore.Value)}";
                    kpiCpu.Sub.Text = cpuBaseKpi.CpuSingleScore is > 0
                        ? L.T($"Эталон · SC {FmtScore(cpuBaseKpi.CpuSingleScore.Value)}", $"Baseline · SC {FmtScore(cpuBaseKpi.CpuSingleScore.Value)}", $"基准 · SC {FmtScore(cpuBaseKpi.CpuSingleScore.Value)}")
                        : L.T("Эталон (CPU)", "Baseline (CPU)", "基准 (CPU)");
                }
                else if (cpuBaseKpi.CpuScore is > 0)
                {
                    kpiCpu.Value.Text = FmtScore(cpuBaseKpi.CpuScore.Value);
                    kpiCpu.Sub.Text = L.T("Эталон (CPU)", "Baseline (CPU)", "基准 (CPU)");
                }
                else
                {
                    kpiCpu.Value.Text = $"SC {FmtScore(cpuBaseKpi.CpuSingleScore!.Value)}";
                    kpiCpu.Sub.Text = L.T("Эталон (SC)", "Baseline (SC)", "基准 (SC)");
                }
                kpiCpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCpu.Sub);
            }
            else if (histCpuMc is not null)
            {
                int v = histCpuMc.CpuMultiScore ?? histCpuMc.CpuScore ?? 0;
                kpiCpu.Value.Text = $"MC {FmtScore(v)}";
                kpiCpu.Value.ForeColor = SoftRefColor(ResolveHeroCpuAccent());
                kpiCpu.Sub.Text = histCpuSc?.CpuSingleScore is > 0
                    ? L.T($"Последний · SC {FmtScore(histCpuSc.CpuSingleScore.Value)}", $"Latest · SC {FmtScore(histCpuSc.CpuSingleScore.Value)}", $"最近 · SC {FmtScore(histCpuSc.CpuSingleScore.Value)}")
                    : L.T("Последний · CPU", "Latest · CPU", "最近 · CPU");
                kpiCpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCpu.Sub);
            }
            else
            {
                kpiCpu.Value.Text = "—";
                kpiCpu.Value.ForeColor = ThemePalette.Current.MutedForeground;
                kpiCpu.Sub.Text = L.T("Нет замера CPU", "No CPU run yet", "暂无 CPU 成绩");
                kpiCpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCpu.Sub);
            }

            // KPI Card 2 (hybrid only): dGPU (Current -> Baseline -> History -> ECO/Empty)
            var gpuBaseKpi = resolvedBasesKpi.Gpu;
            bool baseGpuIsDiscrete = LaptopCheckupService.IsBaselineGpuDiscrete(gpuBaseKpi, effectiveHasDgpu);
            var dgpuBaseRec = effectiveHasDgpu && baseGpuIsDiscrete && gpuBaseKpi?.GpuScore is > 0 ? gpuBaseKpi : null;
            var igpuBaseRec = !baseGpuIsDiscrete && gpuBaseKpi?.GpuScore is > 0 ? gpuBaseKpi : null;

            if (effectiveHasDgpu && kpiDgpu.Card is not null)
            {
                kpiDgpu.Title.Text = ShortDgpuKpiTitle();
                bool dgpuOff = IsDgpuDisabledNow();
                var histDgpu = historyEntries.FirstOrDefault(e => e.LoadProfile == ThermalLoadProfile.GpuD3d11 && e.IsDiscreteGpu && e.GpuScore is > 0);
                if (sessionDgpuResult is { GpuScore: > 0 } curDgpu)
                {
                    kpiDgpu.Value.Text = FmtScore(curDgpu.GpuScore.Value);
                    kpiDgpu.Value.ForeColor = ResolveHeroDgpuAccent();
                    if (dgpuBaseRec?.GpuScore is > 0)
                    {
                        ApplyDeltaTag(kpiDgpu.Sub, curDgpu.GpuScore.Value, dgpuBaseRec.GpuScore.Value);
                    }
                    else if (curDgpu is { AvgGpuWatts: > 0.5 })
                    {
                        double? dgpuEff = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(curDgpu.GpuScore, curDgpu.AvgGpuWatts);
                        string effPart = dgpuEff.HasValue ? $" · {LaptopCheckupService.FormatEfficiencyPtsPerWatt(dgpuEff)}" : "";
                        kpiDgpu.Sub.Text = curDgpu.GpuPowerLimitWatts is >= 5.0
                            ? $"{curDgpu.AvgGpuWatts.Value:0.0}/{curDgpu.GpuPowerLimitWatts.Value:0} {L.T("Вт", "W", "W")}{effPart}"
                            : $"{curDgpu.AvgGpuWatts.Value:0.0} {L.T("Вт", "W", "W")}{effPart}";
                        kpiDgpu.Sub.Tag = "muted";
                        ThemePalette.Apply(kpiDgpu.Sub);
                    }
                    else
                    {
                        kpiDgpu.Sub.Text = L.T("D3D11 2560×1440", "D3D11 2560×1440", "D3D11 2560×1440");
                        kpiDgpu.Sub.Tag = "muted";
                        ThemePalette.Apply(kpiDgpu.Sub);
                    }
                }
                else if (dgpuBaseRec?.GpuScore is > 0)
                {
                    kpiDgpu.Value.Text = FmtScore(dgpuBaseRec.GpuScore.Value);
                    kpiDgpu.Value.ForeColor = SoftRefColor(ResolveHeroDgpuAccent());
                    kpiDgpu.Sub.Text = dgpuOff
                        ? L.T("Эталон · откл. (ECO)", "Baseline · ECO off", "基准 · ECO 已禁用")
                        : L.T("Эталон (dGPU)", "Baseline (dGPU)", "基准 (dGPU)");
                    kpiDgpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiDgpu.Sub);
                }
                else if (histDgpu?.GpuScore is > 0)
                {
                    kpiDgpu.Value.Text = FmtScore(histDgpu.GpuScore.Value);
                    kpiDgpu.Value.ForeColor = SoftRefColor(ResolveHeroDgpuAccent());
                    kpiDgpu.Sub.Text = dgpuOff
                        ? L.T("Последний · ECO", "Latest · ECO off", "最近 · ECO 已禁用")
                        : L.T("Последний (dGPU)", "Latest (dGPU)", "最近 (dGPU)");
                    kpiDgpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiDgpu.Sub);
                }
                else
                {
                    kpiDgpu.Value.Text = "—";
                    kpiDgpu.Value.ForeColor = ThemePalette.Current.MutedForeground;
                    kpiDgpu.Sub.Text = dgpuOff
                        ? L.T("Отключена (ECO)", "Disabled (ECO)", "已禁用 (ECO)")
                        : L.T("Нет замера dGPU", "No dGPU run yet", "暂无 dGPU 成绩");
                    kpiDgpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiDgpu.Sub);
                }
            }

            // KPI Card 3 (or 2 on iGPU-only): iGPU (Current -> Baseline -> History -> Empty)
            kpiIgpu.Title.Text = ShortIgpuKpiTitle();
            var histIgpu = historyEntries.FirstOrDefault(e => e.LoadProfile == ThermalLoadProfile.GpuD3d11 && !e.IsDiscreteGpu && e.GpuScore is > 0);
            if (sessionIgpuResult is { GpuScore: > 0 } curIgpu)
            {
                kpiIgpu.Value.Text = FmtScore(curIgpu.GpuScore.Value);
                kpiIgpu.Value.ForeColor = ResolveHeroIgpuAccent();
                if (igpuBaseRec?.GpuScore is > 0)
                {
                    ApplyDeltaTag(kpiIgpu.Sub, curIgpu.GpuScore.Value, igpuBaseRec.GpuScore.Value);
                }
                else if (LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(false, curIgpu.AvgGpuWatts, curIgpu.GpuPackageWatts ?? curIgpu.SustainedCpuWatts) is { } igW)
                {
                    double? igEff = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(curIgpu.GpuScore, igW);
                    string effPart = igEff.HasValue ? $" · {LaptopCheckupService.FormatEfficiencyPtsPerWatt(igEff)}" : "";
                    kpiIgpu.Sub.Text = $"{igW:0.0} {L.T("Вт", "W", "W")}{effPart}";
                    kpiIgpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiIgpu.Sub);
                }
                else
                {
                    kpiIgpu.Sub.Text = L.T("D3D11 2560×1440", "D3D11 2560×1440", "D3D11 2560×1440");
                    kpiIgpu.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiIgpu.Sub);
                }
            }
            else if (igpuBaseRec?.GpuScore is > 0)
            {
                kpiIgpu.Value.Text = FmtScore(igpuBaseRec.GpuScore.Value);
                kpiIgpu.Value.ForeColor = SoftRefColor(ResolveHeroIgpuAccent());
                kpiIgpu.Sub.Text = L.T("Эталон (iGPU)", "Baseline (iGPU)", "基准 (iGPU)");
                kpiIgpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiIgpu.Sub);
            }
            else if (histIgpu?.GpuScore is > 0)
            {
                kpiIgpu.Value.Text = FmtScore(histIgpu.GpuScore.Value);
                kpiIgpu.Value.ForeColor = SoftRefColor(ResolveHeroIgpuAccent());
                kpiIgpu.Sub.Text = L.T("Последний (iGPU)", "Latest (iGPU)", "最近 (iGPU)");
                kpiIgpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiIgpu.Sub);
            }
            else
            {
                kpiIgpu.Value.Text = "—";
                kpiIgpu.Value.ForeColor = ThemePalette.Current.MutedForeground;
                kpiIgpu.Sub.Text = L.T("Нет замера iGPU", "No iGPU run yet", "暂无 iGPU 成绩");
                kpiIgpu.Sub.Tag = "muted";
                ThemePalette.Apply(kpiIgpu.Sub);
            }

            // KPI Card 4: Strict 3-component Overall / Combo Score (SC + MC + GPU only — never partial or cross-GPU delta!)
            int? sessionComboVal = cleanPerf.OverallScore;
            int? baseComboVal = LaptopCheckupService.ComputeBaselineComboScore(resolvedBasesKpi.Cpu, resolvedBasesKpi.Gpu, resolvedBasesKpi.Combo);
            if (_loadRunning && comboRunInProgress && sessionComboVal is not > 0)
            {
                if (baseComboVal is > 0)
                {
                    lblPerfScore.Text = FmtScore(baseComboVal.Value);
                    lblPerfScore.ForeColor = SoftRefColor(ResolveHeroComboAccent());
                }
                else
                {
                    lblPerfScore.Text = "—";
                    lblPerfScore.ForeColor = ThemePalette.Current.MutedForeground;
                }
                kpiCombo.Sub.Text = L.T("Идут этапы 1–3…", "Stages 1–3…", "正在进行阶段 1–3…");
                kpiCombo.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCombo.Sub);
            }
            else if (sessionComboVal is > 0)
            {
                lblPerfScore.Text = FmtScore(sessionComboVal.Value);
                lblPerfScore.ForeColor = ResolveHeroComboAccent();
                bool sessionComboIsDiscrete = resGpuKpi?.GpuTargetIsDiscrete ?? (sessionDgpuResult is not null);
                bool baseComboIsDiscrete = resolvedBasesKpi.Combo?.GpuTargetIsDiscrete
                    ?? LaptopCheckupService.IsBaselineGpuDiscrete(resolvedBasesKpi.Gpu, effectiveHasDgpu);
                bool canCompareComboDelta = baseComboVal is > 0 && sessionComboIsDiscrete == baseComboIsDiscrete;
                if (canCompareComboDelta)
                {
                    ApplyDeltaTag(kpiCombo.Sub, sessionComboVal.Value, baseComboVal!.Value);
                }
                else
                {
                    string gpuKindTag = sessionComboIsDiscrete ? "dGPU" : "iGPU";
                    kpiCombo.Sub.Text = L.T($"по SC + MC + {gpuKindTag}", $"SC + MC + {gpuKindTag}", $"综合 SC + MC + {gpuKindTag}");
                    kpiCombo.Sub.Tag = "muted";
                    ThemePalette.Apply(kpiCombo.Sub);
                }
            }
            else if (baseComboVal is > 0)
            {
                lblPerfScore.Text = FmtScore(baseComboVal.Value);
                lblPerfScore.ForeColor = SoftRefColor(ResolveHeroComboAccent());
                kpiCombo.Sub.Text = anySessionPerfRan
                    ? L.T("Эталон · нужен Комбо", "Baseline · run Combo", "基准 · 需完整组合")
                    : L.T("Эталон (SC+MC+GPU)", "Baseline (SC+MC+GPU)", "基准 (SC+MC+GPU)");
                kpiCombo.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCombo.Sub);
            }
            else
            {
                lblPerfScore.Text = "—";
                lblPerfScore.ForeColor = ThemePalette.Current.MutedForeground;
                kpiCombo.Sub.Text = anySessionPerfRan
                    ? L.T("Нужны SC + MC + GPU", "Needs SC + MC + GPU", "需要 SC + MC + GPU")
                    : L.T("Запустите Комбо", "Run Combo test", "运行组合测试");
                kpiCombo.Sub.Tag = "muted";
                ThemePalette.Apply(kpiCombo.Sub);
            }

            // Bottom Cooling Card (left Summary column, above Verdict & Diagnostics)
            var coolSummary = mode == BenchmarkRunMode.SingleCore
                ? new CoolingSummaryInfo(null, null, null, false)
                : LaptopCheckupService.ResolveEffectiveCoolingSummary(_state);
            var comboSlotKpi = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu);
            ThermalLoadTestResult? coolSrc = mode == BenchmarkRunMode.SingleCore
                ? null
                : (mode == BenchmarkRunMode.ComboSequential
                    ? (resGpuKpi ?? resCpuKpi ?? comboSlotKpi ?? _state.ThermalResult)
                    : (slotResult ?? _state.ThermalResult));
            if (coolSrc is { LoadProfile: ThermalLoadProfile.SingleCore })
                coolSrc = null;

            // Resolve displayed scope, single 0-100 score, and Stage 4 sustained thermal budget (W).
            int? displayedCoolScore;
            double? displayedSustainedWatts = null;
            string? displayedScope;
            bool displayedPartialSingleChip;
            if (mode == BenchmarkRunMode.ComboSequential)
            {
                displayedCoolScore = coolSummary.PrimaryScore;
                displayedScope = coolSummary.Scope;
                displayedPartialSingleChip = coolSummary.IsPartialSingleChip;
                displayedSustainedWatts = coolSummary.SustainedCombinedWatts;
            }
            else if (coolSrc is { CoolingScore: { } singleCs })
            {
                displayedCoolScore = singleCs;
                displayedScope = coolSrc.LoadProfile switch
                {
                    ThermalLoadProfile.CpuAndGpu => "combined",
                    ThermalLoadProfile.GpuD3d11 => "gpu",
                    ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => "cpu",
                    _ => null
                };
                displayedPartialSingleChip = displayedScope is "cpu" or "gpu";
                if (displayedScope == "combined")
                    displayedSustainedWatts = LaptopCheckupService.ComputeSustainedCombinedWatts(coolSrc);
            }
            else
            {
                displayedCoolScore = null;
                displayedScope = null;
                displayedPartialSingleChip = false;
            }

            activeCoolingDetailsResult = coolSrc?.CoolingScore.HasValue == true ? coolSrc : (comboSlotKpi?.CoolingScore.HasValue == true ? comboSlotKpi : null);
            activeCoolingDetailsScope = displayedScope;
            activeCoolingDetailsCpu = displayedScope == "split" && resCpuKpi?.CoolingScore.HasValue == true ? resCpuKpi : null;
            activeCoolingDetailsGpu = displayedScope == "split" && resGpuKpi?.CoolingScore.HasValue == true ? resGpuKpi : null;
            activeCoolingDetailsCombo = displayedScope == "split" && comboSlotKpi is not null
                && (comboSlotKpi.CompletedFullDuration || comboSlotKpi.ThermalAutoStopped || comboSlotKpi.GpuDeviceRemovedTdr)
                && (resCpuKpi is null || LaptopCheckupService.AreSlotsCompatibleForSplit(resCpuKpi, comboSlotKpi))
                && (resGpuKpi is null || LaptopCheckupService.AreSlotsCompatibleForSplit(resGpuKpi, comboSlotKpi))
                ? comboSlotKpi
                : null;
            bool showCoolingBadge = activeCoolingDetailsResult is not null && displayedCoolScore.HasValue;
            if (activeCoolingDetailsResult is { } cs && displayedCoolScore is { } cScore)
            {
                bool isDarkBadge = ThemePalette.Current.IsDark;
                static Color ScoreAccent(int sc, bool dark)
                    => sc < 60
                        ? (dark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(220, 38, 38))
                        : sc >= 80
                            ? (dark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(22, 163, 74))
                            : (dark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(217, 119, 6));

                var verdictSrc = displayedScope == "split"
                    ? (LaptopCheckupService.SelectWorstCoolingVerdictRun(resCpuKpi, resGpuKpi, activeCoolingDetailsCombo) ?? cs)
                    : cs;
                bool isCriticalFault = verdictSrc.Verdict is CoolingVerdict.OverheatAutoStop or CoolingVerdict.GpuTdrDetected or CoolingVerdict.FanAnomaly;
                bool hasStage4Warning = activeCoolingDetailsCombo is not null
                    && (activeCoolingDetailsCombo.BatteryDrainedOnAc
                        || activeCoolingDetailsCombo.ThermalAutoStopped
                        || activeCoolingDetailsCombo.GpuDeviceRemovedTdr
                        || activeCoolingDetailsCombo.FansNotSpinningUnderLoad
                        || activeCoolingDetailsCombo.FanAsymmetryDetected
                        || activeCoolingDetailsCombo.VramErrorCount > 0);
                string shortVerdict = verdictSrc.Verdict switch
                {
                    CoolingVerdict.Excellent => L.T("Отлично", "Excellent", "优秀"),
                    CoolingVerdict.Normal => L.T("Норма", "Normal", "正常"),
                    CoolingVerdict.ThermalThrottling => L.T("Троттлинг", "Throttling", "降频"),
                    CoolingVerdict.OverheatAutoStop => L.T("Перегрев", "Overheat", "过热"),
                    CoolingVerdict.GpuTdrDetected => "TDR",
                    CoolingVerdict.FanAnomaly => L.T("Кулеры", "Fans", "风扇异常"),
                    CoolingVerdict.WeakCharger => L.T("Слабый БП", "Weak PSU", "电源不足"),
                    _ => L.T("Охлаждение", "Cooling", "散热")
                };
                if (hasStage4Warning)
                    shortVerdict = "⚠ " + shortVerdict;
                // Single-chip (CPU-only / GPU-only) cooling badge stays neutral gray so it is never mistaken for full-laptop cooling.
                // Full runs strictly follow the unified 80+ green / 60-79 amber / <60 red scale (with red/amber override on Stage 4 faults).
                activeCoolingCardAccent = displayedPartialSingleChip
                    ? ThemePalette.Current.MutedForeground
                    : (isCriticalFault
                        ? ScoreAccent(50, isDarkBadge)
                        : (hasStage4Warning && cScore >= 80 ? ScoreAccent(70, isDarkBadge) : ScoreAccent(cScore, isDarkBadge)));

                lblCoolingScore.Text = $"❄ {cScore}/100 ▾";
                lblCoolingScore.BackColor = Color.Transparent;
                lblCoolingScore.ForeColor = activeCoolingCardAccent;
                lblCoolingScore.Visible = true;
                kpiCoolingCard.Cursor = Cursors.Hand;

                string scopeLabel = LaptopCheckupService.FormatCoolingScopeLabel(displayedScope);
                string scopeTip = LaptopCheckupService.FormatCoolingScopeTooltip(displayedScope);
                lblCoolingScope.Text = scopeLabel;
                lblCoolingScope.Visible = !string.IsNullOrWhiteSpace(scopeLabel);
                SetTip(lblCoolingScope, scopeTip);
                SetTip(lblCoolingScore, $"{scopeTip}\n{L.T("Нажмите для подробной статистики охлаждения и этапа CPU + GPU.", "Click for detailed cooling and CPU + GPU statistics.", "点击查看详细散热与双烤统计。")}");

                if (displayedSustainedWatts is >= 1.0)
                {
                    bool isDgpuBudget = (activeCoolingDetailsCombo?.GpuTargetIsDiscrete ?? resGpuKpi?.GpuTargetIsDiscrete ?? cs.GpuTargetIsDiscrete) == true;
                    string uW = L.T("Вт", "W", "W");
                    string wattSub = isDgpuBudget ? "CPU + GPU" : "SoC / APU";
                    lblCoolingWatts.Text = $"⚡ {displayedSustainedWatts.Value:0} {uW} · {wattSub}";
                    lblCoolingWatts.ForeColor = isDarkBadge ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
                    lblCoolingWatts.Visible = true;
                    string wTip = isDgpuBudget && activeCoolingDetailsCombo?.SustainedCpuWatts is >= 1.0 && activeCoolingDetailsCombo.AvgGpuWatts is >= 1.0
                        ? L.T(
                            $"Стабильный общий теплопакет CPU + GPU: {displayedSustainedWatts.Value:0} {uW} (CPU {activeCoolingDetailsCombo.SustainedCpuWatts.Value:0.0} + GPU {activeCoolingDetailsCombo.AvgGpuWatts.Value:0.0} {uW}). Нажмите для подробностей.",
                            $"Sustained combined CPU + GPU thermal budget: {displayedSustainedWatts.Value:0} {uW} (CPU {activeCoolingDetailsCombo.SustainedCpuWatts.Value:0.0} + GPU {activeCoolingDetailsCombo.AvgGpuWatts.Value:0.0} {uW}). Click for details.",
                            $"双烤持续总散热功耗：{displayedSustainedWatts.Value:0} {uW}（CPU {activeCoolingDetailsCombo.SustainedCpuWatts.Value:0.0} + GPU {activeCoolingDetailsCombo.AvgGpuWatts.Value:0.0} {uW}）。点击查看详情。")
                        : L.T(
                            $"Стабильный общий теплопакет чипа (CPU + iGPU): {displayedSustainedWatts.Value:0} {uW}. Нажмите для подробностей.",
                            $"Sustained total SoC/APU thermal budget (CPU + iGPU): {displayedSustainedWatts.Value:0} {uW}. Click for details.",
                            $"整片 SoC/APU 持续散热功耗（CPU + 核显）：{displayedSustainedWatts.Value:0} {uW}。点击查看详情。");
                    SetTip(lblCoolingWatts, wTip);
                }
                else
                {
                    lblCoolingWatts.Text = "";
                    lblCoolingWatts.Visible = false;
                }

                var drops = new List<string>(2);
                if (displayedScope == "split")
                {
                    if (resCpuKpi is { CoolDownDropC: > 0 } cdCpu) drops.Add($"−{cdCpu.CoolDownDropC}°");
                    if (resGpuKpi is { CoolDownDropC: > 0 } cdGpu) drops.Add($"−{cdGpu.CoolDownDropC}°");
                }
                if (drops.Count == 0 && cs.CoolDownDropC is > 0) drops.Add($"−{cs.CoolDownDropC}°");
                lblKpiCoolingSub.Text = drops.Count > 0
                    ? L.T($"{shortVerdict} · Остывание {string.Join(" / ", drops)}", $"{shortVerdict} · Cool-down {string.Join(" / ", drops)}", $"{shortVerdict} · 降温 {string.Join(" / ", drops)}")
                    : shortVerdict;
                lblKpiCoolingSub.ForeColor = ThemePalette.Current.Foreground;
                lblKpiCoolingSub.Visible = true;
            }
            else
            {
                activeCoolingCardAccent = ThemePalette.Current.MutedForeground;
                lblCoolingScore.Text = "";
                lblCoolingScore.Visible = false;
                lblCoolingScope.Text = "";
                lblCoolingScope.Visible = false;
                lblCoolingWatts.Text = "";
                lblCoolingWatts.Visible = false;
                kpiCoolingCard.Cursor = Cursors.Default;
                lblKpiCoolingSub.Text = "";
                lblKpiCoolingSub.Visible = false;
            }
            bool showSingleCoreNote = mode == BenchmarkRunMode.SingleCore && (slotResult is not null || cleanPerf.CpuSingleScore is > 0);
            lblSingleCoreCoolingNote.Visible = showSingleCoreNote;
            kpiCoolingCard.Visible = showCoolingBadge || showSingleCoreNote;
            pnlScores.Visible = true;
            foreach (var c in allKpiCards)
                c.Invalidate();
            kpiCoolingCard.Invalidate();

            bool hasAnyRunData = _loadRunning
                || _state.ThermalResult is not null
                || _state.ThermalSlotResults.Count > 0
                || compareOverrideEntry is not null;
            lblStep5EmptyHint.Visible = !hasAnyRunData;
            tablesPairRow.Visible = hasAnyRunData;
            pnlLeaderboardHero.Visible = true;
            if (!_loadRunning)
            {
                string bullets = BuildVerdictTelemetryBullets();
                lblLive.Text = bullets;
                lblLive.Visible = hasAnyRunData && !string.IsNullOrWhiteSpace(bullets);
            }
            else
            {
                lblLive.Visible = true;
            }
            btnQuickExportTable.Visible = historyEntries.Count > 0;
            baselineActions.Visible = hasAnyRunData || historyEntries.Count > 0;

            if (slotDelta?.ConditionMismatch is { HasAny: true } mm)
            {
                lblMismatchWarn.Text = LaptopCheckupService.FormatConditionMismatchWarning(mm);
                lblMismatchWarn.Tag = mm.HasOnlyBenchVersionDiff ? "muted" : "warning";
                lblMismatchWarn.Visible = true;
                ThemePalette.Apply(lblMismatchWarn);
            }
            else
            {
                lblMismatchWarn.Text = "";
                lblMismatchWarn.Visible = false;
            }

            if (_state.ComboCoolingDiagnosis is { Kind: not ComboCoolingDiagnosisKind.None } comboDiag)
            {
                lblCrossDiag.Text = comboDiag.GetSummary();
                lblCrossDiag.Tag = comboDiag.Kind is ComboCoolingDiagnosisKind.Healthy or ComboCoolingDiagnosisKind.CombinedPowerBudget ? "accent" : "warning";
                lblCrossDiag.Visible = true;
                ThemePalette.Apply(lblCrossDiag);
            }
            else if (_state.CrossThermalDiagnosis is { Kind: not CrossThermalDiagnosisKind.None } diag)
            {
                lblCrossDiag.Text = LaptopCheckupService.FormatCrossThermalDiagnosis(diag);
                lblCrossDiag.Tag = diag.Kind == CrossThermalDiagnosisKind.Healthy ? "accent" : "warning";
                lblCrossDiag.Visible = true;
                ThemePalette.Apply(lblCrossDiag);
            }
            else
            {
                lblCrossDiag.Text = "";
                lblCrossDiag.Visible = false;
            }

            var saveableSlots = ResolveSaveableSlots();
            btnSaveBaseline.Visible = hasAnyRunData;
            btnSaveBaseline.Text = saveableSlots.Count > 1
                ? L.T($"Сохранить эталон ({saveableSlots.Count} сл.)", $"Save baseline ({saveableSlots.Count} slots)", $"保存基准（{saveableSlots.Count} 项）")
                : L.T($"Сохранить эталон ({slotLabel})", $"Save {slotLabel} baseline", $"保存 {slotLabel} 基准");
            btnSaveBaseline.Enabled = !_loadRunning && saveableSlots.Count > 0;

            bool hasAnySavedBaseline = baselineStore.Cpu is not null || baselineStore.Gpu is not null || baselineStore.CpuAndGpu is not null;
            btnResetBaseline.Visible = hasAnySavedBaseline;
            btnResetBaseline.Enabled = !_loadRunning && hasAnySavedBaseline;
            baselineActions.Visible = hasAnyRunData || historyEntries.Count > 0 || hasAnySavedBaseline;
            pnlLeaderboardHero.Visible = true;

            if (slotDelta is { IsBetterThanBaseline: true } && slotResult is not null && LaptopCheckupService.CanSaveThermalBaseline(slotResult))
            {
                btnUpdateBetterBaseline.Text = L.T(
                    $"✨ Лучше эталона ({slotLabel}) — обновить?",
                    $"✨ Better than baseline ({slotLabel}) — update?",
                    $"✨ 优于基准 ({slotLabel}) — 是否更新？");
                btnUpdateBetterBaseline.Visible = true;
            }
            else
            {
                btnUpdateBetterBaseline.Text = "";
                btnUpdateBetterBaseline.Visible = false;
            }

            // Avoid duplicating the condition-mismatch warning in both lblMismatchWarn and lblAdvice.
            var adviceItems = LaptopCheckupService.BuildThermalAdvice(slotResult, slotDelta, _state.CrossThermalDiagnosis);
            if (lblMismatchWarn.Visible)
            {
                adviceItems = adviceItems
                    .Where(it => it.Found is not ("Условия прогона отличаются от эталона"
                        or "Run conditions differ from baseline"
                        or "测试条件与基准不一致"))
                    .ToList();
            }
            if (adviceItems.Count > 0)
            {
                lblAdvice.Text = LaptopCheckupService.FormatThermalAdviceBlock(adviceItems);
                lblAdvice.Visible = true;
            }
            else
            {
                lblAdvice.Text = "";
                lblAdvice.Visible = false;
            }

            pnlVerdictCard.Visible = hasAnyRunData && (lblVerdict.Visible || lblCrossDiag.Visible || lblMismatchWarn.Visible || lblAdvice.Visible || lblLive.Visible);
            SyncKpiCardSizes(ComputeStep5LayoutWidths(GetInnerWidth()).DashboardW);
            SyncLeftRightColumnHeights();

            var lbElig = LaptopCheckupService.EvaluateLeaderboardEligibility(_state);
            btnSubmitLeaderboard.Enabled = !_loadRunning && lbElig.CanSubmit;
            SetTip(btnSubmitLeaderboard, lbElig.Reason ?? L.T(
                "Открыть предпросмотр JSON для отправки в таблицу ноутбуков.",
                "Preview sanitized JSON for the laptop leaderboard.",
                "预览脱敏 JSON 并提交至榜单。"));
            bool hasIntegrityWarning = LaptopCheckupService.HasRunIntegrityWarning(_state.ThermalResult)
                || _state.ThermalSlotResults.Values.Any(LaptopCheckupService.HasRunIntegrityWarning);
            if ((lbElig.IsDesktopBlocked || hasIntegrityWarning) && !string.IsNullOrWhiteSpace(lbElig.Reason))
            {
                lblLeaderboardHint.Text = lbElig.Reason;
                lblLeaderboardHint.Tag = lbElig.IsDesktopBlocked ? "muted" : "warning";
                lblLeaderboardHint.Visible = true;
                ThemePalette.Apply(lblLeaderboardHint);
            }
            else
            {
                lblLeaderboardHint.Text = "";
                lblLeaderboardHint.Visible = false;
            }
        }

        btnOpenGpuOc.Click += (_, _) =>
        {
            if (_isTestMode || _loadRunning) return;
            GpuOverclockController.ShowDialog();
            if (!IsDisposed && !Disposing)
                RefreshBaselineUi();
        };
        btnOpenCpuSettings.Click += (_, _) =>
        {
            if (_isTestMode || _loadRunning) return;
            var handler = OpenCpuSettingsHandler ?? (o => HubDialogs.ShowCpuTurboBoostDialog(o, _notify));
            handler(this);
            if (!IsDisposed && !Disposing)
                RefreshBaselineUi();
        };
        btnPrepMaxMode.Click += async (_, _) =>
        {
            if (_isTestMode || _loadRunning) return;
            btnPrepMaxMode.Enabled = false;
            try
            {
                var (ok, reason) = await TryEnableMaxPowerModeForTestAsync().ConfigureAwait(true);
                if (IsDisposed || Disposing) return;
                if (ok)
                {
                    SyncPrepMaxModeButton();
                    _notify?.Invoke(L.T(
                        "Включён максимум на время теста (автооткат после завершения).",
                        "Max settings enabled for the test (auto-restores afterward).",
                        "已开启测试最高性能设置（测后自动恢复）。"));
                    RefreshBaselineUi();
                    flow.PerformLayout();
                    _contentHost.PerformLayout();
                }
                else if (!string.IsNullOrWhiteSpace(reason))
                {
                    _notify?.Invoke(reason);
                }
            }
            finally
            {
                if (!btnPrepMaxMode.IsDisposed) btnPrepMaxMode.Enabled = true;
            }
        };

        BenchmarkHistoryEntry? FindMatchingHistoryEntryForBaselineSave(IReadOnlyList<ThermalBaselineSlot> slots)
        {
            if (!string.IsNullOrWhiteSpace(lastRecordedHistoryId))
            {
                var exact = historyEntries.FirstOrDefault(e => string.Equals(e.Id, lastRecordedHistoryId, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                    return exact;
            }

            if (historyEntries.Count == 0)
                return null;

            bool savingBoth = slots.Contains(ThermalBaselineSlot.Cpu) && slots.Contains(ThermalBaselineSlot.Gpu);
            var cpuRes = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu);
            var gpuRes = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu);

            if (savingBoth)
            {
                var comboMatch = historyEntries.FirstOrDefault(e =>
                    e.LoadProfile == ThermalLoadProfile.CpuAndGpu
                    && e.ComboScore is > 0
                    && (cpuRes?.CpuMultiScore is null || e.CpuMultiScore == cpuRes.CpuMultiScore)
                    && (gpuRes?.GpuScore is null || e.GpuScore == gpuRes.GpuScore));
                if (comboMatch is not null)
                    return comboMatch;
            }

            if (slots.Count == 1)
            {
                var s = slots[0];
                var sr = _state.ThermalSlotResults.GetValueOrDefault(s) ?? _state.ThermalResult;
                if (sr is not null)
                {
                    return historyEntries.FirstOrDefault(e =>
                        e.Slot == s
                        && (s == ThermalBaselineSlot.Gpu
                            ? (sr.GpuScore is > 0 && e.GpuScore == sr.GpuScore)
                            : (sr.CpuMultiScore is > 0 && e.CpuMultiScore == sr.CpuMultiScore)));
                }
            }
            return null;
        }

        void SaveBaselineSlots(IReadOnlyList<ThermalBaselineSlot> slots)
        {
            if (slots.Count == 0)
                return;

            var matchedHistory = FindMatchingHistoryEntryForBaselineSave(slots);
            string? matchedHistoryId = matchedHistory?.Id;

            ThermalDeltaResult? lastDelta = null;
            var savedLabels = new List<string>(slots.Count + 1);
            bool savingUnifiedCombo = slots.Contains(ThermalBaselineSlot.Cpu) && slots.Contains(ThermalBaselineSlot.Gpu);
            foreach (var slot in slots)
            {
                // When saving a full Combo (Cpu + Gpu + optional Stage 4 CpuAndGpu), build the unified composite CpuAndGpu record below
                // so Stage 4 raw telemetry never overwrites ComboScore or split CoolingScore.
                if (savingUnifiedCombo && slot == ThermalBaselineSlot.CpuAndGpu)
                    continue;

                var slotResult = _state.ThermalSlotResults.TryGetValue(slot, out var sr)
                    ? sr
                    : (_state.ThermalResult is { } curTr && LaptopCheckupService.ResolveBaselineSlot(curTr.LoadProfile) == slot ? curTr : null);
                if (!LaptopCheckupService.CanSaveThermalBaseline(slotResult))
                    continue;

                var rec = LaptopCheckupService.CreateBaselineRecordFromResult(slotResult!, _state.Snapshot.SystemModel);
                if (!string.IsNullOrWhiteSpace(matchedHistoryId))
                    rec = rec with { SourceHistoryId = matchedHistoryId };
                if (!_isTestMode)
                {
                    if (!LaptopCheckupService.TrySaveThermalBaselineFromResult(slot, slotResult, _state.Snapshot.SystemModel, sourceHistoryId: matchedHistoryId))
                        continue;
                }
                baselineStore.SetSlot(slot, rec);
                var updatedDelta = LaptopCheckupService.EvaluateThermalDelta(rec, slotResult!, _state.Snapshot.SystemModel);
                _state.ThermalSlotDeltas[slot] = updatedDelta;
                lastDelta = updatedDelta;
                savedLabels.Add(LaptopCheckupService.FormatBaselineSlotLabel(slot));
            }

            // When saving a Full Combo (CPU + GPU [+ Stage 4 CPU+GPU]), always persist a unified composite CpuAndGpu baseline record
            // preserving ComboScore, split CoolingScore, Stage 4 thermal budget (ComboCpuAvgW/ComboGpuAvgW), and SourceHistoryId.
            if (savingUnifiedCombo)
            {
                var stage4Res = _state.ThermalSlotResults.TryGetValue(ThermalBaselineSlot.CpuAndGpu, out var s4)
                    && LaptopCheckupService.CanSaveThermalBaseline(s4)
                    ? s4
                    : null;
                ThermalBaselineRecord? comboRec = null;
                if (matchedHistory is { LoadProfile: ThermalLoadProfile.CpuAndGpu, ComboScore: > 0 })
                {
                    comboRec = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(matchedHistory);
                }
                else
                {
                    var cBase = baselineStore.Cpu;
                    var gBase = baselineStore.Gpu;
                    int? strictCombo = LaptopCheckupService.ComputeOverallPerformanceScore(cBase?.CpuSingleScore, cBase?.CpuMultiScore, gBase?.GpuScore);
                    int? splitCool = LaptopCheckupService.CombineCoolingScores(cBase?.CoolingScore, gBase?.CoolingScore);
                    if (cBase is not null && gBase is not null && (strictCombo is > 0 || splitCool.HasValue))
                    {
                        comboRec = gBase with
                        {
                            LoadProfile = ThermalLoadProfile.CpuAndGpu,
                            CpuSingleScore = cBase.CpuSingleScore,
                            CpuMultiScore = cBase.CpuMultiScore,
                            CpuScore = cBase.CpuScore,
                            GpuScore = gBase.GpuScore,
                            ComboScore = strictCombo,
                            CoolingScore = splitCool ?? gBase.CoolingScore,
                            PeakCpuTempC = cBase.PeakCpuTempC,
                            SustainedCpuTempC = cBase.SustainedCpuTempC,
                            AvgCpuWatts = cBase.AvgCpuWatts,
                            SustainedCpuGhz = cBase.SustainedCpuGhz,
                            SourceHistoryId = matchedHistoryId,
                            CoolingScope = splitCool.HasValue ? "split" : null
                        };
                    }
                }
                if (comboRec is not null)
                {
                    if (stage4Res is not null)
                    {
                        comboRec = comboRec with
                        {
                            CombinedCoolingScore = comboRec.CombinedCoolingScore ?? stage4Res.CoolingScore,
                            ComboCpuAvgW = comboRec.ComboCpuAvgW ?? (stage4Res.SustainedCpuWatts is > 0.1 ? Math.Round(stage4Res.SustainedCpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null),
                            ComboGpuAvgW = comboRec.ComboGpuAvgW ?? (stage4Res.AvgGpuWatts is > 0.1 ? Math.Round(stage4Res.AvgGpuWatts.Value, 1, MidpointRounding.AwayFromZero) : null),
                            ComboCpuMedianC = comboRec.ComboCpuMedianC ?? (stage4Res.MeasureStats?.CpuTempC?.Median ?? stage4Res.SustainedCpuTempC),
                            ComboGpuMedianC = comboRec.ComboGpuMedianC ?? (stage4Res.MeasureStats?.GpuTempC?.Median ?? stage4Res.AvgGpuTempC),
                            CoolingScope = comboRec.CoolingScope ?? "split"
                        };
                    }
                    if (!_isTestMode)
                        LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.CpuAndGpu, comboRec);
                    baselineStore.SetSlot(ThermalBaselineSlot.CpuAndGpu, comboRec);
                    if (stage4Res is not null)
                    {
                        var updatedComboDelta = LaptopCheckupService.EvaluateThermalDelta(comboRec, stage4Res, _state.Snapshot.SystemModel);
                        _state.ThermalSlotDeltas[ThermalBaselineSlot.CpuAndGpu] = updatedComboDelta;
                        lastDelta = updatedComboDelta;
                        savedLabels.Add(LaptopCheckupService.FormatBaselineSlotLabel(ThermalBaselineSlot.CpuAndGpu));
                    }
                }
            }

            if (savedLabels.Count == 0)
                return;

            if (lastDelta is not null)
                _state.ThermalDelta = lastDelta;
            _state.CrossThermalDiagnosis = LaptopCheckupService.EvaluateCrossThermalDiagnosis(
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu),
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu),
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu));

            RefreshBaselineUi();
            RefreshHistoryGrid();
            baselineActions.PerformLayout();
            flow.PerformLayout();
            _contentHost.PerformLayout();
            string joined = string.Join(", ", savedLabels);
            _notify?.Invoke(L.T(
                $"Эталон термозамера ({joined}) сохранён.",
                $"Thermal baseline ({joined}) saved.",
                $"温度基准 ({joined}) 已保存。"));
        }

        btnSaveBaseline.Click += (_, _) => SaveBaselineSlots(ResolveSaveableSlots());
        btnUpdateBetterBaseline.Click += (_, _) => SaveBaselineSlots(
            SelectedMode() == BenchmarkRunMode.ComboSequential ? ResolveSaveableSlots() : [SelectedSlot()]);

        btnResetBaseline.Click += (_, _) =>
        {
            var modeNow = SelectedMode();
            bool clearAll = modeNow == BenchmarkRunMode.ComboSequential
                || baselineStore.GetSlot(SelectedSlot()) is null;

            var targetSlots = new List<ThermalBaselineSlot>(3);
            if (clearAll)
            {
                if (baselineStore.Cpu is not null) targetSlots.Add(ThermalBaselineSlot.Cpu);
                if (baselineStore.Gpu is not null) targetSlots.Add(ThermalBaselineSlot.Gpu);
                if (baselineStore.CpuAndGpu is not null) targetSlots.Add(ThermalBaselineSlot.CpuAndGpu);
            }
            else
            {
                targetSlots.Add(SelectedSlot());
            }

            if (targetSlots.Count == 0)
                return;

            string slotsText = string.Join(", ", targetSlots.Select(LaptopCheckupService.FormatBaselineSlotLabel));
            var confirm = MessageBox.Show(
                this,
                L.T(
                    $"Сбросить сохранённый эталон ({slotsText})?\nИстория прогонов сохранится, а следующий завершённый тест станет новым эталоном.",
                    $"Reset saved baseline ({slotsText})?\nRun history will stay intact, and the next completed run will become the new baseline.",
                    $"确定重置已保存的基准（{slotsText}）？\n历史测试记录会保留，下一次完成的测试将成为新基准。"),
                L.T("Сброс эталона", "Reset baseline", "重置基准"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes)
                return;

            if (!_isTestMode)
            {
                if (clearAll)
                    _ = LaptopCheckupService.ClearAllThermalBaselines();
                else
                    _ = LaptopCheckupService.DeleteThermalBaselineSlot(targetSlots[0]);
            }

            foreach (var s in targetSlots)
            {
                baselineStore.SetSlot(s, null);
                _state.ThermalSlotDeltas.Remove(s);
            }
            compareOverrideEntry = null;
            _state.ThermalDelta = _state.ThermalSlotDeltas.TryGetValue(SelectedSlot(), out var remD) ? remD : null;
            _state.CrossThermalDiagnosis = LaptopCheckupService.EvaluateCrossThermalDiagnosis(
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu),
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu),
                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu));

            RefreshBaselineUi();
            RefreshHistoryGrid();
            baselineActions.PerformLayout();
            flow.PerformLayout();
            _contentHost.PerformLayout();
            _notify?.Invoke(L.T(
                $"Эталон ({slotsText}) сброшен.",
                $"Baseline ({slotsText}) reset.",
                $"已重置基准（{slotsText}）。"));
        };

        btnClearCompareOverride.Click += (_, _) =>
        {
            compareOverrideEntry = null;
            RefreshBaselineUi();
        };

        btnHistPromoteBaseline.Click += (_, _) =>
        {
            var sel = GetSelectedHistoryEntry();
            if (sel is null || sel.LoadProfile == ThermalLoadProfile.SingleCore)
                return;
            var targetSlot = LaptopCheckupService.ResolveBaselineSlot(sel.LoadProfile);
            if (!_isTestMode)
            {
                if (!LaptopCheckupService.PromoteHistoryEntryToBaseline(sel.Id, out targetSlot))
                    return;
                baselineStore = LaptopCheckupService.LoadThermalBaselineStore();
            }
            else
            {
                var rec = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(sel);
                baselineStore.SetSlot(targetSlot, rec);
            }
            compareOverrideEntry = null;
            RefreshBaselineUi();
            RefreshHistoryGrid();
            _notify?.Invoke(L.T(
                $"Прогон назначен эталоном ({LaptopCheckupService.FormatBaselineSlotLabel(targetSlot)}).",
                $"Run promoted to baseline ({LaptopCheckupService.FormatBaselineSlotLabel(targetSlot)}).",
                $"已将该次记录设为基准（{LaptopCheckupService.FormatBaselineSlotLabel(targetSlot)}）。"));
        };

        btnHistCompareWithCurrent.Click += (_, _) =>
        {
            var sel = GetSelectedHistoryEntry();
            if (sel is null)
                return;
            compareOverrideEntry = sel;
            SelectStep5SubTab(0);
            RefreshBaselineUi();
        };

        void ApplyModeSelection()
        {
            _selectedBenchmarkMode = SelectedMode();
            bool freeze = _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated;
            if (freeze)
                _ = SendMessage(_contentHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            flow.SuspendLayout();
            try
            {
                RefreshBaselineUi();
            }
            finally
            {
                flow.ResumeLayout(true);
                controlsRow.PerformLayout();
                _contentHost?.PerformLayout();
                if (freeze && _contentHost is not null && !_contentHost.IsDisposed && _contentHost.IsHandleCreated)
                {
                    _ = SendMessage(_contentHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    _contentHost.Invalidate(true);
                }
            }
        }

        onModeTileSelected = ApplyModeSelection;

        _refreshStep5SnapshotUi = () =>
        {
            if (IsDisposed || Disposing || _loadRunning || pnlCompare.IsDisposed)
                return;
            RefreshBaselineUi();
        };

        _syncThermalResponsiveWidths = innerW =>
        {
            if (chart.IsDisposed || pnlCompare.IsDisposed || pnlTelemetryStats.IsDisposed || banner.IsDisposed) return;
            flow.SuspendLayout();
            pnlStep5SummaryHost.SuspendLayout();
            try
            {
                var lay = ComputeStep5LayoutWidths(innerW);
                int contentW = lay.DashboardW;
                int innerCardW = Math.Max(ThemePalette.Scale(this, 220), contentW - cardPadX * 2 - ThemePalette.Scale(this, 2));
                var contentSize = new Size(contentW, 0);
                var innerCardSize = new Size(innerCardW, 0);

                if (pnlLaunchCard.MinimumSize != contentSize) pnlLaunchCard.MinimumSize = contentSize;
                if (pnlLaunchCard.MaximumSize != contentSize) pnlLaunchCard.MaximumSize = contentSize;
                SyncModeTileSizes(innerCardW);
                if (launchDivider.Width != innerCardW) launchDivider.Width = innerCardW;
                if (launchActionWrap.MinimumSize != innerCardSize) launchActionWrap.MinimumSize = innerCardSize;
                if (launchActionWrap.MaximumSize != innerCardSize) launchActionWrap.MaximumSize = innerCardSize;
                if (controlsRow.MaximumSize != innerCardSize) controlsRow.MaximumSize = innerCardSize;
                if (settingsBar.MaximumSize != innerCardSize) settingsBar.MaximumSize = innerCardSize;
                if (IsHandleCreated)
                {
                    int ctrlPrefW = controlsRow.GetPreferredSize(innerCardSize).Width;
                    int setPrefW = settingsBar.GetPreferredSize(innerCardSize).Width;
                    int extraActionSpace = innerCardW - ctrlPrefW - setPrefW - ThemePalette.Scale(this, 10);
                    var wantSetMargin = extraActionSpace > 0
                        ? new Padding(extraActionSpace, 0, 0, ThemePalette.Scale(this, 2))
                        : ThemePalette.ScalePadding(this, 0, 0, 0, 2);
                    if (settingsBar.Margin != wantSetMargin) settingsBar.Margin = wantSetMargin;
                }
                banner.SyncWidth(innerCardW);
                if (lblLiveSettings.MaximumSize != innerCardSize) lblLiveSettings.MaximumSize = innerCardSize;

                if (pnlChartCard.MinimumSize != contentSize) pnlChartCard.MinimumSize = contentSize;
                if (pnlChartCard.MaximumSize != contentSize) pnlChartCard.MaximumSize = contentSize;
                if (chartHeaderWrap.MinimumSize != innerCardSize) chartHeaderWrap.MinimumSize = innerCardSize;
                if (chartHeaderWrap.MaximumSize != innerCardSize) chartHeaderWrap.MaximumSize = innerCardSize;
                if (chartModeBar.MaximumSize != innerCardSize) chartModeBar.MaximumSize = innerCardSize;
                if (chartSeriesRow.MaximumSize != innerCardSize) chartSeriesRow.MaximumSize = innerCardSize;
                if (IsHandleCreated)
                {
                    int modePrefW = chartModeBar.GetPreferredSize(innerCardSize).Width;
                    int seriesPrefW = chartSeriesRow.GetPreferredSize(innerCardSize).Width;
                    int extraChartHdrSpace = innerCardW - modePrefW - seriesPrefW - ThemePalette.Scale(this, 12);
                    var wantSeriesMargin = extraChartHdrSpace > 0
                        ? new Padding(extraChartHdrSpace, ThemePalette.Scale(this, 3), 0, ThemePalette.Scale(this, 2))
                        : ThemePalette.ScalePadding(this, 0, 3, 0, 2);
                    if (chartSeriesRow.Margin != wantSeriesMargin) chartSeriesRow.Margin = wantSeriesMargin;
                }
                if (chart.Width != innerCardW) chart.Width = innerCardW;

                if (step5SubTabBar.MaximumSize != contentSize) step5SubTabBar.MaximumSize = contentSize;
                SyncKpiCardSizes(contentW);

                if (pnlLeaderboardHero.MinimumSize != contentSize) pnlLeaderboardHero.MinimumSize = contentSize;
                if (pnlLeaderboardHero.MaximumSize != contentSize) pnlLeaderboardHero.MaximumSize = contentSize;
                SyncHeroSplitLayout(innerCardW);
                var baseActMax = new Size(Math.Max(ThemePalette.Scale(this, 220), innerCardW), 0);
                if (baselineActions.MaximumSize != baseActMax) baselineActions.MaximumSize = baseActMax;
                var lbHintMax = new Size(Math.Max(ThemePalette.Scale(this, 200), innerCardW), 0);
                if (lblLeaderboardHint.MaximumSize != lbHintMax) lblLeaderboardHint.MaximumSize = lbHintMax;

                if (pnlCompareOverrideBanner.MaximumSize != contentSize) pnlCompareOverrideBanner.MaximumSize = contentSize;
                if (pnlHistoryFilters.MaximumSize != contentSize) pnlHistoryFilters.MaximumSize = contentSize;
                if (pnlHistoryActions.MaximumSize != contentSize) pnlHistoryActions.MaximumSize = contentSize;
                if (dgvHistory.Width != contentW) dgvHistory.Width = contentW;
                int histH = ThemePalette.Scale(this, 224);
                if (dgvHistory.Height != histH) dgvHistory.Height = histH;
                SyncHistoryColumnWidths(contentW);

                int leftInnerW = Math.Max(ThemePalette.Scale(this, 220), lay.LeftColW - ThemePalette.Scale(this, 24));
                var leftInnerSize = new Size(leftInnerW, 0);
                if (lblVerdictCardHeader.MaximumSize != leftInnerSize) lblVerdictCardHeader.MaximumSize = leftInnerSize;
                if (lblLive.MaximumSize != leftInnerSize) lblLive.MaximumSize = leftInnerSize;
                if (lblVerdict.MaximumSize != leftInnerSize) lblVerdict.MaximumSize = leftInnerSize;
                if (lblAdvice.MaximumSize != leftInnerSize) lblAdvice.MaximumSize = leftInnerSize;
                if (lblMismatchWarn.MaximumSize != leftInnerSize) lblMismatchWarn.MaximumSize = leftInnerSize;
                if (lblCrossDiag.MaximumSize != leftInnerSize) lblCrossDiag.MaximumSize = leftInnerSize;
                if (lblStep5EmptyHint.MaximumSize != contentSize) lblStep5EmptyHint.MaximumSize = contentSize;

                var leftColSize = new Size(lay.LeftColW, 0);
                var rightColSize = new Size(lay.RightColW, 0);
                if (tablesPairRow.MinimumSize != contentSize) tablesPairRow.MinimumSize = contentSize;
                if (tablesPairRow.MaximumSize != contentSize) tablesPairRow.MaximumSize = contentSize;
                var wantLeftMargin = new Padding(0, 0, lay.SideBySide ? ThemePalette.Scale(this, 10) : 0, 0);
                if (pnlLeftColumnStack.Margin != wantLeftMargin) pnlLeftColumnStack.Margin = wantLeftMargin;
                if (pnlLeftColumnStack.MinimumSize != leftColSize) pnlLeftColumnStack.MinimumSize = leftColSize;
                if (pnlLeftColumnStack.MaximumSize != leftColSize) pnlLeftColumnStack.MaximumSize = leftColSize;
                if (pnlTelemetryStats.MinimumSize != leftColSize) pnlTelemetryStats.MinimumSize = leftColSize;
                if (pnlTelemetryStats.MaximumSize != leftColSize) pnlTelemetryStats.MaximumSize = leftColSize;
                if (pnlVerdictCard.MaximumSize != leftColSize) pnlVerdictCard.MaximumSize = leftColSize;
                if (pnlCompare.MinimumSize != rightColSize) pnlCompare.MinimumSize = rightColSize;
                if (pnlCompare.MaximumSize != rightColSize) pnlCompare.MaximumSize = rightColSize;

                var slot = SelectedSlot();
                var slotRes = _state.ThermalSlotResults.TryGetValue(slot, out var sr)
                    ? sr
                    : (_state.ThermalResult is { } curTr && LaptopCheckupService.ResolveBaselineSlot(curTr.LoadProfile) == slot ? curTr : null);
                var resolvedEffBases = ResolveComparisonBaselineSlots(baselineStore, compareOverrideEntry);
                var effBase = slot switch
                {
                    ThermalBaselineSlot.Cpu => resolvedEffBases.Cpu,
                    ThermalBaselineSlot.Gpu => resolvedEffBases.Gpu,
                    _ => resolvedEffBases.Combo
                };
                RebuildTelemetryStatsPanel(slot, slotRes);
                RebuildComparisonPanel(slot, effBase, slotRes);
                SyncLeftRightColumnHeights();
            }
            finally
            {
                pnlStep5SummaryHost.ResumeLayout(false);
                flow.ResumeLayout(true);
            }
        };

        _lastSyncedInnerW = GetInnerWidth();

        pnlStep5SummaryHost.SuspendLayout();
        flow.SuspendLayout();
        try
        {
            pnlStep5SummaryHost.Controls.AddRange([lblStep5EmptyHint, pnlCompareOverrideBanner, pnlLeaderboardHero, tablesPairRow]);
            flow.Controls.AddRange([step5SubTabBar, pnlStep5SummaryHost, pnlStep5HistoryHost]);
            RefreshBaselineUi();
        }
        finally
        {
            pnlStep5SummaryHost.ResumeLayout(false);
            flow.ResumeLayout(false);
        }

        btnStop.Click += (_, _) => CancelThermalLoad();

        async Task RunThermalWorkflowAsync()
        {
            if (_loadRunning || _isTestMode)
                return;
            if (_bannerUpdateInProgress)
            {
                _notify?.Invoke(L.T(
                    "Идёт загрузка обновления MagicTray — дождитесь завершения перед запуском теста.",
                    "MagicTray update is downloading — please wait for it to finish before starting a test.",
                    "正在下载 MagicTray 更新 — 请等待更新完成后再开始测试。"));
                return;
            }

            // Acquire _loadRunning immediately BEFORE pre-flight awaits so a rapid second click
            // can never launch two concurrent benchmark workflows.
            _loadRunning = true;
            if (!btnRunPerf.IsDisposed)
                btnRunPerf.Enabled = false;

            bool startedActualRun = false;
            IReadOnlyList<(ThermalLoadProfile Profile, GpuStressTarget Target, string LabelRu, string LabelEn, string LabelZh)>? stages = null;
            try
            {
                bool dgpuUsableForRun = effectiveHasDgpu && (_dgpuDisabledOverrideForTest.HasValue
                    ? !_dgpuDisabledOverrideForTest.Value
                    : await Task.Run(() => LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.GetDgpuPowerState(bypassCache: true))).ConfigureAwait(true));
                if (IsDisposed || Disposing || btnRunPerf.IsDisposed)
                    return;

                if (SelectedMode() == BenchmarkRunMode.DiscreteGpu && !dgpuUsableForRun)
                {
                    SyncModeTileAvailability();
                    if (!lblLiveSettings.IsDisposed)
                        lblLiveSettings.Text = FormatLiveSettingsSummary();
                    _notify?.Invoke(L.T(
                        "Дискретная видеокарта отключена (ECO). Включите dGPU в трее или выберите тест iGPU.",
                        "Discrete GPU is disabled (ECO). Enable dGPU in tray or select the iGPU test.",
                        "独立显卡已禁用（ECO）。请在托盘中启用独显或改选核显测试。"));
                    return;
                }

                stages = LaptopCheckupService.BuildBenchmarkStagesForMode(SelectedMode(), dgpuUsableForRun);
                bool isMultiStage = stages.Count > 1;

                bool checkGpuTuningForRun = dgpuUsableForRun && SelectedMode() is not (BenchmarkRunMode.SingleCore or BenchmarkRunMode.MultiCore or BenchmarkRunMode.IntegratedGpu);
                var tuningWarnings = await Task.Run(() => LaptopCheckupService.CapturePreRunTuningWarnings(checkGpuTuningForRun)).ConfigureAwait(true);
                if (IsDisposed || Disposing || btnRunPerf.IsDisposed)
                    return;
                bool missingAdmin = !ExtendedTools.IsAdmin();
                if ((tuningWarnings.Count > 0 || missingAdmin) && !ConfirmPreRunTuningWarning(tuningWarnings, missingAdmin))
                    return;

                // Автолечение залипшего HUNTER после перезагрузки (возвращает полный теплопакет dGPU перед стартом теста).
                if (checkGpuTuningForRun && HardwareCapabilities.Current.HasHonorWmi)
                {
                    await Task.Run(() => BiosPowerModeController.TryHealStaleHunterAfterBoot()).ConfigureAwait(true);
                    if (IsDisposed || Disposing || btnRunPerf.IsDisposed)
                        return;
                }

                int activeCoreOc = dgpuUsableForRun ? GpuOverclockController.LastKnownCoreMhz : 0;
                int activeMemOc = dgpuUsableForRun ? GpuOverclockController.LastKnownMemMhz : 0;
                bool hasActiveGpuOc = dgpuUsableForRun && (activeCoreOc != 0 || activeMemOc != 0);

                startedActualRun = true;
                SetAdminRestartButtonsEnabled(false);
                btnRunPerf.Tag = null;
                btnRunPerf.BackColor = ThemePalette.Current.InputBackground;
                btnRunPerf.ForeColor = ThemePalette.Current.MutedForeground;
                btnStop.Enabled = true;
                btnSaveBaseline.Enabled = false;
                btnResetBaseline.Enabled = false;
                btnUpdateBetterBaseline.Visible = false;
                btnSubmitLeaderboard.Enabled = false;
                btnPrepMaxMode.Enabled = false;
                btnOpenGpuOc.Enabled = false;
                btnOpenCpuSettings.Enabled = false;
                chkOverheatAutoStop.Enabled = false;
                foreach (var t in modeTiles) t.Enabled = false;
                btnHistSubmitLeaderboard.Enabled = false;
                btnHistPromoteBaseline.Enabled = false;
                btnHistCompareWithCurrent.Enabled = false;
                btnHistEditNote.Enabled = false;
                btnDeleteHistoryRun.Enabled = false;
                btnClearAllHistory.Enabled = false;
                btnExportBenchTable.Enabled = false;
                btnQuickExportTable.Enabled = false;
                lblVerdict.Text = "";
                lblVerdict.Visible = false;
                lblMismatchWarn.Text = "";
                lblMismatchWarn.Visible = false;
                lblAdvice.Text = "";
                lblAdvice.Visible = false;
                lblStep5EmptyHint.Visible = false;
                tablesPairRow.Visible = true;
                pnlLeaderboardHero.Visible = true;
                lblLive.Visible = true;
                chart.ClearSamples();
                SyncChartSeriesVisibility();

                // Declare cts BEFORE suspendGuard so LIFO disposal always disposes suspendGuard before cts (Rule 16.8).
                using var cts = new CancellationTokenSource();
                using var workflowGuard = BenchmarkGuard.Acquire();
                using var suspendGuard = new ThermalSuspendInterruptGuard(cts.Token, hookSystemEvents: !_isTestMode);
                _loadCts = cts;
                bool isUnifiedComboHistory = SelectedMode() == BenchmarkRunMode.ComboSequential;
                // Clear stale slot results before starting a fresh run so stopped/partial runs never inherit prior Stage 4 telemetry.
                if (isUnifiedComboHistory)
                {
                    _state.ThermalSlotResults.Clear();
                    _state.ThermalSlotDeltas.Clear();
                    _state.ComboCoolingDiagnosis = null;
                    _state.CrossThermalDiagnosis = null;
                    _state.ThermalResult = null;
                    _state.ThermalDelta = null;
                }
                else
                {
                    _state.ThermalSlotResults.Remove(ThermalBaselineSlot.CpuAndGpu);
                    _state.ThermalSlotDeltas.Remove(ThermalBaselineSlot.CpuAndGpu);
                    _state.ComboCoolingDiagnosis = null;
                }
                comboRunInProgress = isUnifiedComboHistory;
                lastRecordedHistoryId = null;
                if (comboRunInProgress)
                    RefreshBaselineUi();
                ThermalLoadTestResult? comboStageSc = null;
                ThermalLoadTestResult? comboStageMc = null;
                ThermalLoadTestResult? comboStageGpu = null;
                ThermalLoadTestResult? comboStageCombined = null;
                // Precompute linear time-weighted offsets for smooth progress bar across heterogeneous stages (20s SC vs 200s MC/GPU/CPU+GPU).
                var stageStartSec = new int[stages.Count];
                var stageDurSec = new int[stages.Count];
                var stagePauseBeforeSec = new int[stages.Count];
                int totalWorkflowSec = 0;
                for (int i = 0; i < stages.Count; i++)
                {
                    int pSec = (isMultiStage && i > 0 && stages[i - 1].Profile != ThermalLoadProfile.SingleCore)
                        ? (stages[i].Profile == ThermalLoadProfile.CpuAndGpu ? 30 : 10)
                        : 0;
                    stagePauseBeforeSec[i] = pSec;
                    totalWorkflowSec += pSec;
                    stageStartSec[i] = totalWorkflowSec;
                    var sp = LaptopCheckupService.ResolvePresetForStage(SelectedMode(), stages[i].Profile, false);
                    int dSec = Math.Max(1, sp.WarmupSeconds + sp.MeasureSeconds + sp.CoolDownSeconds);
                    stageDurSec[i] = dSec;
                    totalWorkflowSec += dSec;
                }
                totalWorkflowSec = Math.Max(1, totalWorkflowSec);
                // Honest t = 0 capture before stages start (before Single-Core) so residual heat from earlier stages
                // never inflates CPU, GPU, or Stage 4 CPU+GPU cool-down baselines.
                GpuStressTarget comboPreferredGpuTarget = dgpuUsableForRun ? GpuStressTarget.Discrete : GpuStressTarget.Integrated;
                (int? sessionIdleCpu, int? sessionIdleGpu) = isUnifiedComboHistory
                    ? await LaptopCheckupService.CapturePreLoadIdleTempsAsync(comboPreferredGpuTarget, suspendGuard.Token).ConfigureAwait(true)
                    : (null, null);
                try
                {
                    for (int stageIdx = 0; stageIdx < stages.Count; stageIdx++)
                    {
                        if (cts.IsCancellationRequested || suspendGuard.WasSuspended || IsDisposed || Disposing || chart.IsDisposed)
                            break;

                    var (profile, gpuTarget, lblRu, lblEn, lblZh) = stages[stageIdx];
                    var runSlot = LaptopCheckupService.ResolveBaselineSlot(profile);
                    bool stageUsesDgpu = (profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu) && gpuTarget == GpuStressTarget.Discrete;
                    string stageDisplayLabel = !string.IsNullOrWhiteSpace(lblRu)
                        ? L.T(lblRu, lblEn, lblZh)
                        : (profile == ThermalLoadProfile.GpuD3d11 ? (gpuTarget == GpuStressTarget.Discrete ? "dGPU" : "iGPU") : "CPU");

                    var stagePreset = LaptopCheckupService.ResolvePresetForStage(SelectedMode(), profile, false);
                    int pauseSec = stagePauseBeforeSec[stageIdx];
                    if (pauseSec > 0)
                    {
                        int pauseStartGlobal = stageStartSec[stageIdx] - pauseSec;
                        for (int rem = pauseSec; rem > 0; rem--)
                        {
                            if (cts.IsCancellationRequested || suspendGuard.WasSuspended || IsDisposed || Disposing)
                                break;
                            int elapsedInPause = pauseSec - rem;
                            int pausePct = Math.Clamp((int)Math.Round((pauseStartGlobal + elapsedInPause) * 100.0 / totalWorkflowSec), 0, 100);
                            string pauseHead = FormatBenchmarkBannerStatus(true, stageIdx, stages.Count, stageDisplayLabel, null, rem, false, null);
                            string pauseSub = profile == ThermalLoadProfile.CpuAndGpu
                                ? L.T("Остывание перед совместным этапом CPU + GPU…", "Cooling down before simultaneous CPU + GPU stage…", "双烤阶段前正在降温…")
                                : L.T("Подготовка к следующему этапу…", "Preparing next stage…", "正在准备下一阶段…");
                            banner.UpdateState(pauseHead, pauseSub, pausePct, Color.FromArgb(20, 184, 166), true);
                            lblLive.Text = pauseHead;
                            try { await Task.Delay(1_000, suspendGuard.Token).ConfigureAwait(true); }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                        }

                        if (suspendGuard.WasSuspended && !IsDisposed && !Disposing)
                        {
                            var suspRes = LaptopCheckupService.CreateSuspendedTestResult(profile, stagePreset.MeasureSeconds);
                            _state.ThermalResult = suspRes;
                            _state.ThermalSlotResults[runSlot] = suspRes;
                            if (!lblLive.IsDisposed && !lblVerdict.IsDisposed)
                            {
                                lblLive.Text = FormatCurrentThermalResult();
                                lblVerdict.Text = LaptopCheckupService.FormatCoolingVerdict(suspRes);
                                lblVerdict.Tag = "warning";
                                lblVerdict.Visible = true;
                                ThemePalette.Apply(lblVerdict);
                                RefreshBaselineUi();
                                UpdateStepBarBadges();
                            }
                            _notify?.Invoke(LaptopCheckupService.FormatCoolingVerdict(suspRes));
                            break;
                        }
                        if (cts.IsCancellationRequested || IsDisposed || Disposing)
                            break;
                    }

                    chart.ClearSamples();
                    SyncChartSeriesVisibility();
                    int livePeak = 0;
                    int liveGpuPeak = 0;
                    string stagePrefix = isMultiStage ? $"[{stageIdx + 1}/{stages.Count} {stageDisplayLabel}] " : "";
                    int stageTotalSec = stagePreset.WarmupSeconds + stagePreset.MeasureSeconds + stagePreset.CoolDownSeconds;

                    var res = await LaptopCheckupService.RunCoolingStressTestAsync(
                        profile,
                        stagePreset.MeasureSeconds,
                        stagePreset.CoolDownSeconds,
                        cts.Token,
                        onSample: null,
                        gpuTarget: gpuTarget,
                        warmupSeconds: stagePreset.WarmupSeconds,
                        onPhaseSample: (pt, pct, phase) =>
                        {
                            void ApplySampleUi()
                            {
                                if (IsDisposed || Disposing || banner.IsDisposed || lblLive.IsDisposed || chart.IsDisposed)
                                    return;
                                chart.AddSample(pt);
                                SyncChartSeriesVisibility();
                                int overallPct = isMultiStage
                                    ? Math.Clamp((int)Math.Round((stageStartSec[stageIdx] + stageDurSec[stageIdx] * (pct / 100.0)) * 100.0 / totalWorkflowSec), 0, 100)
                                    : Math.Clamp(pct, 0, 100);
                                if (phase != ThermalTestPhase.Warmup)
                                {
                                    if (pt.CpuTempC.HasValue) livePeak = Math.Max(livePeak, pt.CpuTempC.Value);
                                    if (pt.GpuTempC.HasValue) liveGpuPeak = Math.Max(liveGpuPeak, pt.GpuTempC.Value);
                                }

                                int elapsedSec = (int)Math.Round(pt.ElapsedSeconds);
                                int remPhaseSec = phase switch
                                {
                                    ThermalTestPhase.Warmup => Math.Max(0, stagePreset.WarmupSeconds - elapsedSec),
                                    ThermalTestPhase.CoolDown => Math.Max(0, stageTotalSec - elapsedSec),
                                    _ => Math.Max(0, stagePreset.WarmupSeconds + stagePreset.MeasureSeconds - elapsedSec)
                                };
                                bool warmupDone = stagePreset.WarmupSeconds > 0 && phase == ThermalTestPhase.Measure;
                                Color phaseAccent = phase switch
                                {
                                    ThermalTestPhase.Warmup => Color.FromArgb(245, 158, 11),
                                    ThermalTestPhase.CoolDown => Color.FromArgb(20, 184, 166),
                                    _ => Color.FromArgb(56, 189, 248)
                                };
                                string bannerHead = FormatBenchmarkBannerStatus(true, stageIdx, stages.Count, stageDisplayLabel, phase, remPhaseSec, warmupDone, null);

                                string phaseText = phase switch
                                {
                                    ThermalTestPhase.Warmup => L.T("Прогрев (не в зачёт)", "Warm-up (excluded)", "预热（不计入）"),
                                    ThermalTestPhase.SingleCore => L.T("Замер (Single-Core)", "Measure (Single-Core)", "单核测量"),
                                    ThermalTestPhase.CoolDown => L.T("Остывание", "Cool-down", "降温"),
                                    _ => L.T("Замер", "Measure", "测量")
                                };
                                string peakLabel = L.T("пик", "peak", "峰值");
                                string tStr = pt.CpuTempC.HasValue
                                    ? (livePeak > 0 ? $"{pt.CpuTempC.Value}°C ({peakLabel} {livePeak}°C)" : $"{pt.CpuTempC.Value}°C")
                                    : "—";
                                string wStr = pt.CpuWatts.HasValue ? $" • {pt.CpuWatts.Value:0.0}W" : "";
                                string ghzStr = pt.CpuGhz.HasValue ? $" • {pt.CpuGhz.Value:0.00} GHz" : "";
                                string gpuStr = (pt.GpuTempC.HasValue || pt.GpuFps > 0.1 || pt.GpuClockMhz.HasValue)
                                    ? $" • GPU {(pt.GpuTempC.HasValue ? $"{pt.GpuTempC.Value}°C" : "—")}"
                                      + (pt.GpuClockMhz.HasValue ? $" {pt.GpuClockMhz.Value} MHz" : "")
                                      + (pt.GpuFps > 0.1 ? $" {pt.GpuFps:0.0} FPS" : "")
                                    : "";
                                string rpmStr = (pt.Fan1Rpm.HasValue || pt.Fan2Rpm.HasValue)
                                    ? $" • {pt.Fan1Rpm?.ToString() ?? "?"}/{pt.Fan2Rpm?.ToString() ?? "?"} RPM" + (pt.FanPwmPercent.HasValue ? $" ({pt.FanPwmPercent.Value}%)" : "")
                                    : "";
                                string batLabel = L.T("АКБ", "BAT", "电池");
                                string batStr = pt.BatteryWatts.HasValue ? $" • {batLabel} {pt.BatteryWatts.Value:+0.0;-0.0;0.0}W" : "";
                                string subLive = $"CPU {tStr}{wStr}{ghzStr}{gpuStr}{rpmStr}{batStr}";
                                banner.UpdateState(bannerHead, subLive, overallPct, phaseAccent, true);
                                lblLive.Text = $"{stagePrefix}{phaseText} {pct}%  •  {subLive}";
                            }
                            if (IsDisposed || Disposing)
                                return;
                            if (InvokeRequired)
                            {
                                if (IsHandleCreated)
                                    try { BeginInvoke((Action)ApplySampleUi); } catch { }
                            }
                            else
                            {
                                ApplySampleUi();
                            }
                        },
                        gpuOcEnabled: hasActiveGpuOc && stageUsesDgpu,
                        gpuCoreOffsetMhz: hasActiveGpuOc && stageUsesDgpu ? activeCoreOc : 0,
                        gpuMemOffsetMhz: hasActiveGpuOc && stageUsesDgpu ? activeMemOc : 0,
                        externalSuspendGuard: suspendGuard,
                        overheatAutoStopEnabled: _overheatAutoStopEnabled,
                        includeSingleCorePhase: false,
                        sessionIdleCpuTempC: isUnifiedComboHistory && profile is ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.CpuAndGpu ? sessionIdleCpu : null,
                        sessionIdleGpuTempC: isUnifiedComboHistory && profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu ? sessionIdleGpu : null).ConfigureAwait(true);

                    if (IsDisposed || Disposing || chart.IsDisposed || lblLive.IsDisposed)
                        break;

                    // If user manually stopped Stage 4 mid-run (without a hardware fault), do not pollute CpuAndGpu slot or card with partial warmup data.
                    bool partialManualStage4 = isUnifiedComboHistory
                        && profile == ThermalLoadProfile.CpuAndGpu
                        && !res.CompletedFullDuration
                        && !res.ThermalAutoStopped
                        && !res.GpuDeviceRemovedTdr
                        && !res.InterruptedBySuspend;

                    ThermalLoadTestResult mergedSlotRes;
                    if (partialManualStage4)
                    {
                        _state.ThermalSlotResults.Remove(ThermalBaselineSlot.CpuAndGpu);
                        _state.ThermalResult = comboStageGpu ?? comboStageMc ?? res;
                        mergedSlotRes = _state.ThermalResult;
                    }
                    else
                    {
                        _state.ThermalResult = res;
                        var prevSlotRes = _state.ThermalSlotResults.GetValueOrDefault(runSlot);
                        mergedSlotRes = LaptopCheckupService.MergeThermalSlotResult(prevSlotRes, res);
                        _state.ThermalSlotResults[runSlot] = mergedSlotRes;
                    }
                    if (res.LoadProfile == ThermalLoadProfile.GpuD3d11 && !LaptopCheckupService.IsCriticalThermalFailure(res) && res.GpuScore is > 0)
                    {
                        if (res.GpuTargetIsDiscrete == true) sessionDgpuResult = res;
                        else sessionIgpuResult = res;
                    }
                    if (isUnifiedComboHistory)
                    {
                        if (res.LoadProfile == ThermalLoadProfile.SingleCore) comboStageSc = res;
                        else if (res.LoadProfile == ThermalLoadProfile.GpuD3d11) comboStageGpu = res;
                        else if (res.LoadProfile == ThermalLoadProfile.CpuAndGpu && !partialManualStage4) comboStageCombined = res;
                        else if (res.LoadProfile != ThermalLoadProfile.CpuAndGpu) comboStageMc = res;
                    }
                    else if (!_isTestMode && LaptopCheckupService.CanRecordBenchmarkHistory(res))
                    {
                        var recorded = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(
                            res,
                            _state.Snapshot.SystemModel,
                            out bool autoSavedBaseline,
                            snapshot: _state.Snapshot);
                        if (recorded is not null)
                        {
                            lastRecordedHistoryId = recorded.Id;
                            historyEntries.Insert(0, recorded);
                            if (historyEntries.Count > 50)
                                historyEntries.RemoveAt(historyEntries.Count - 1);
                            RefreshHistoryGrid();
                        }
                        if (autoSavedBaseline && mergedSlotRes.CpuSingleScore is > 0 && res.CpuSingleScore is null)
                            _ = LaptopCheckupService.TrySaveThermalBaselineFromResult(runSlot, mergedSlotRes, _state.Snapshot.SystemModel, sourceHistoryId: recorded?.Id);
                        if (autoSavedBaseline)
                        {
                            baselineStore = LaptopCheckupService.LoadThermalBaselineStore();
                            RefreshHistoryGrid();
                            _notify?.Invoke(L.T(
                                $"Эталон ({LaptopCheckupService.FormatBaselineSlotLabel(runSlot)}) сохранён автоматически.",
                                $"Baseline ({LaptopCheckupService.FormatBaselineSlotLabel(runSlot)}) saved automatically.",
                                $"已自动保存 {LaptopCheckupService.FormatBaselineSlotLabel(runSlot)} 基准。"));
                        }
                    }
                    if (partialManualStage4)
                    {
                        _state.ThermalSlotDeltas.Remove(ThermalBaselineSlot.CpuAndGpu);
                        _state.ThermalDelta = _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu)
                            ?? _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu);
                    }
                    else
                    {
                        var slotDelta = LaptopCheckupService.EvaluateThermalDelta(baselineStore.GetSlot(runSlot), mergedSlotRes, _state.Snapshot.SystemModel);
                        _state.ThermalSlotDeltas[runSlot] = slotDelta;
                        _state.ThermalDelta = slotDelta;
                    }
                    _state.CrossThermalDiagnosis = LaptopCheckupService.EvaluateCrossThermalDiagnosis(
                        _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu),
                        _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu),
                        _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu));
                    _state.ComboCoolingDiagnosis = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(
                        _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu),
                        _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu),
                        _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu));

                    if (!chart.IsDisposed && res.Samples is { Count: >= 2 })
                    {
                        chart.SetSamples(res.Samples);
                        SyncChartSeriesVisibility();
                    }
                    if (!lblLive.IsDisposed)
                        lblLive.Text = FormatCurrentThermalResult();
                    var verdictDisplayRun = partialManualStage4 ? mergedSlotRes : res;
                    if (!lblVerdict.IsDisposed && (verdictDisplayRun.Verdict != CoolingVerdict.Unknown || verdictDisplayRun.GpuFallbackUnavailable))
                    {
                        lblVerdict.Text = LaptopCheckupService.FormatCoolingVerdict(verdictDisplayRun);
                        lblVerdict.Tag = verdictDisplayRun.Verdict is CoolingVerdict.Excellent or CoolingVerdict.Normal ? "accent" : "warning";
                        lblVerdict.Visible = true;
                        ThemePalette.Apply(lblVerdict);
                    }
                    if (!btnSubmitLeaderboard.IsDisposed)
                        RefreshBaselineUi();
                    UpdateStepBarBadges();

                    // Never continue subsequent stages after Suspend, TDR, or emergency overheat stop.
                    if (LaptopCheckupService.IsCriticalThermalFailure(res))
                    {
                        _notify?.Invoke(LaptopCheckupService.FormatCoolingVerdict(res));
                        break;
                    }
                }

                comboRunInProgress = false;

                // Persist Performance or 3-stage Cooling Combo as ONE unified ◆ Комбо history row (falling back to standalone stage rows if stopped halfway).
                if (isUnifiedComboHistory && !_isTestMode && !IsDisposed && !Disposing)
                {
                    if (comboStageMc is not null && comboStageGpu is not null
                        && LaptopCheckupService.CanRecordBenchmarkHistory(comboStageMc)
                        && LaptopCheckupService.CanRecordBenchmarkHistory(comboStageGpu))
                    {
                        bool stage4Faulted = comboStageCombined is not null
                            && (comboStageCombined.ThermalAutoStopped || comboStageCombined.GpuDeviceRemovedTdr);
                        bool stage4Valid = comboStageCombined is not null
                            && (stage4Faulted
                                || (LaptopCheckupService.CanRecordBenchmarkHistory(comboStageCombined)
                                    && LaptopCheckupService.AreSlotsCompatibleForSplit(comboStageMc, comboStageCombined)
                                    && LaptopCheckupService.AreSlotsCompatibleForSplit(comboStageGpu, comboStageCombined)));
                        var validCombined = stage4Valid ? comboStageCombined : null;
                        if (comboStageCombined is not null && !stage4Valid)
                        {
                            // Keep Step 4 Summary, History, and Leaderboard consistent: drop tampered/incomplete Stage 4
                            // from all session pointers (_state.ThermalResult/Delta/SlotResults) while preserving clean Stages 1-3.
                            _state.ThermalSlotResults.Remove(ThermalBaselineSlot.CpuAndGpu);
                            _state.ThermalSlotDeltas.Remove(ThermalBaselineSlot.CpuAndGpu);
                            _state.ThermalResult = comboStageGpu;
                            _state.ThermalDelta = _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu)
                                ?? _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu);
                            _state.ComboCoolingDiagnosis = null;
                            _state.CrossThermalDiagnosis = LaptopCheckupService.EvaluateCrossThermalDiagnosis(
                                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Cpu),
                                _state.ThermalSlotDeltas.GetValueOrDefault(ThermalBaselineSlot.Gpu),
                                null);
                            if (!lblLive.IsDisposed)
                                lblLive.Text = FormatCurrentThermalResult();
                            var fallbackVerdictRun = _state.ThermalResult;
                            if (!lblVerdict.IsDisposed && fallbackVerdictRun is not null && (fallbackVerdictRun.Verdict != CoolingVerdict.Unknown || fallbackVerdictRun.GpuFallbackUnavailable))
                            {
                                lblVerdict.Text = LaptopCheckupService.FormatCoolingVerdict(fallbackVerdictRun);
                                lblVerdict.Tag = fallbackVerdictRun.Verdict is CoolingVerdict.Excellent or CoolingVerdict.Normal ? "accent" : "warning";
                                lblVerdict.Visible = true;
                                ThemePalette.Apply(lblVerdict);
                            }
                            if (LaptopCheckupService.HasRunIntegrityWarning(comboStageCombined))
                            {
                                _notify?.Invoke(L.T(
                                    "Этап 4 (CPU + GPU) отброшен из-за изменения настроек во время замера — сохранены чистые результаты CPU и GPU.",
                                    "Stage 4 (CPU + GPU) was discarded because settings changed mid-run — clean CPU and GPU results were kept.",
                                    "第 4 阶段（CPU + GPU）因测试途中更改设置已丢弃，已保留纯净的 CPU 与 GPU 成绩。"));
                            }
                        }
                        var comboEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                            comboStageSc,
                            comboStageMc,
                            comboStageGpu,
                            _state.Snapshot.SystemModel,
                            out bool autoSavedAny,
                            snapshot: _state.Snapshot,
                            comboRun: validCombined);
                        if (comboEntry is not null)
                        {
                            lastRecordedHistoryId = comboEntry.Id;
                            historyEntries.Insert(0, comboEntry);
                            if (historyEntries.Count > 50)
                                historyEntries.RemoveAt(historyEntries.Count - 1);
                        }
                        if (autoSavedAny)
                        {
                            baselineStore = LaptopCheckupService.LoadThermalBaselineStore();
                            _notify?.Invoke(L.T(
                                "Эталон Комбо (CPU + GPU) сохранён автоматически.",
                                "Combo (CPU + GPU) baseline saved automatically.",
                                "已自动保存组合（CPU + GPU）基准。"));
                        }
                        if (!dgvHistory.IsDisposed)
                            RefreshHistoryGrid();
                        if (!btnSubmitLeaderboard.IsDisposed)
                            RefreshBaselineUi();
                    }
                    else
                    {
                        bool anyPartialSaved = false;
                        foreach (var part in new[] { comboStageSc, comboStageMc, comboStageGpu, comboStageCombined })
                        {
                            if (part is null || !LaptopCheckupService.CanRecordBenchmarkHistory(part))
                                continue;
                            var recPart = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(
                                part, _state.Snapshot.SystemModel, out bool autoPart, snapshot: _state.Snapshot);
                            if (recPart is not null)
                            {
                                historyEntries.Insert(0, recPart);
                                if (historyEntries.Count > 50)
                                    historyEntries.RemoveAt(historyEntries.Count - 1);
                                anyPartialSaved = true;
                            }
                            if (autoPart)
                                baselineStore = LaptopCheckupService.LoadThermalBaselineStore();
                        }
                        if (anyPartialSaved)
                        {
                            if (!dgvHistory.IsDisposed)
                                RefreshHistoryGrid();
                            if (!btnSubmitLeaderboard.IsDisposed)
                                RefreshBaselineUi();
                        }
                    }
                }

                if (!IsDisposed && !Disposing && !baselineActions.IsDisposed && !flow.IsDisposed && !_contentHost.IsDisposed)
                {
                    baselineActions.PerformLayout();
                    flow.PerformLayout();
                    _contentHost.PerformLayout();
                }
                }
                finally
                {
                    if (ReferenceEquals(_loadCts, cts))
                        _loadCts = null;
                }
            }
            finally
            {
                if (startedActualRun)
                    await RestoreThermalTestOverridesAsync().ConfigureAwait(true);
                comboRunInProgress = false;
                _loadRunning = false;
                if (_pendingBannerUpdate is { } deferredUpdate && !_updateBannerDismissed && !IsDisposed && !Disposing)
                    ShowUpdateBanner(deferredUpdate);
                if (startedActualRun)
                    SetAdminRestartButtonsEnabled(true);
                if (!btnRunPerf.IsDisposed)
                {
                    btnRunPerf.Enabled = true;
                    if (startedActualRun)
                    {
                        btnRunPerf.Tag = "primary";
                        ThemePalette.Apply(btnRunPerf);
                    }
                }
                if (startedActualRun)
                {
                    if (!btnStop.IsDisposed) btnStop.Enabled = false;
                    if (!btnPrepMaxMode.IsDisposed)
                    {
                        btnPrepMaxMode.Enabled = true;
                        SyncPrepMaxModeButton();
                    }
                    if (!btnOpenGpuOc.IsDisposed) btnOpenGpuOc.Enabled = true;
                    if (!btnOpenCpuSettings.IsDisposed) btnOpenCpuSettings.Enabled = true;
                    if (!chkOverheatAutoStop.IsDisposed) chkOverheatAutoStop.Enabled = true;
                    if (!flow.IsDisposed) SyncModeTileAvailability();
                    if (!btnExportBenchTable.IsDisposed) btnExportBenchTable.Enabled = true;
                    if (!btnQuickExportTable.IsDisposed) btnQuickExportTable.Enabled = true;
                    if (!dgvHistory.IsDisposed && !btnDeleteHistoryRun.IsDisposed)
                        SyncHistorySelectionButtons();
                    if (!IsDisposed && !Disposing && !btnSubmitLeaderboard.IsDisposed)
                        RefreshBaselineUi();
                    if (stages is not null && stages.Any(st => st.Profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu))
                    {
                        try
                        {
                            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                            ProcessEfficiency.TrimWorkingSet();
                        }
                        catch { }
                    }
                }
            }
        }

        btnRunPerf.Click += async (_, _) => await RunThermalWorkflowAsync().ConfigureAwait(true);
    }

    private static int[] ComputeAbsoluteColumnWidths(int totalW, float[] pcts)
    {
        int borders = pcts.Length + 1;
        int avail = Math.Max(pcts.Length * 40, totalW - borders);
        var widths = new int[pcts.Length];
        int used = 0;
        for (int i = 0; i < pcts.Length - 1; i++)
        {
            int w = Math.Max(36, (int)Math.Floor(avail * (pcts[i] / 100f)));
            widths[i] = w;
            used += w;
        }
        widths[^1] = Math.Max(36, avail - used);
        return widths;
    }

    private static int MeasureTableRowHeight(string[] vals, Font[] fonts, int[] colWidths, Padding cellPad, int minH)
    {
        int maxH = minH;
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        for (int c = 0; c < vals.Length && c < colWidths.Length; c++)
        {
            string text = vals[c];
            if (string.IsNullOrEmpty(text))
                continue;
            int wrapW = Math.Max(16, colWidths[c] - cellPad.Horizontal - 2);
            var sz = TextRenderer.MeasureText(text, fonts[c], new Size(wrapW, int.MaxValue), Flags);
            int need = sz.Height + cellPad.Vertical + 2;
            if (need > maxH)
                maxH = need;
        }
        return maxH;
    }

    private static string FormatTurboModeShort(GpuController.CpuTurboMode mode) => mode switch
    {
        GpuController.CpuTurboMode.Enabled => L.T("Вкл", "On", "开启"),
        GpuController.CpuTurboMode.GamingCap => L.T($"Игровой ≤{GpuController.CurrentGamingCapGhzLabel} ГГц", $"Gaming ≤{GpuController.CurrentGamingCapGhzLabel} GHz", $"游戏 ≤{GpuController.CurrentGamingCapGhzLabel} GHz"),
        GpuController.CpuTurboMode.Efficient => L.T("Мягкий", "Efficient", "高效"),
        GpuController.CpuTurboMode.Disabled => L.T("Выкл", "Off", "关闭"),
        _ => mode.ToString()
    };

    internal static (ThermalBaselineRecord? Cpu, ThermalBaselineRecord? Gpu, ThermalBaselineRecord? Combo) ResolveComparisonBaselineSlots(
        ThermalBaselineStore store,
        BenchmarkHistoryEntry? overrideEntry)
    {
        if (overrideEntry is null)
            return (store.Cpu, store.Gpu, store.CpuAndGpu);

        if (overrideEntry.LoadProfile == ThermalLoadProfile.CpuAndGpu
            && (overrideEntry.ComboScore is > 0 || string.Equals(overrideEntry.CoolingScope, "split", StringComparison.OrdinalIgnoreCase)))
        {
            var cpuRec = (overrideEntry.CpuMultiScore is > 0 || overrideEntry.CpuScore is > 0)
                ? LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(overrideEntry with
                {
                    LoadProfile = ThermalLoadProfile.AllCoreCooling,
                    Slot = ThermalBaselineSlot.Cpu,
                    CoolingScore = null
                })
                : null;
            var gpuRec = overrideEntry.GpuScore is > 0
                ? LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(overrideEntry with
                {
                    LoadProfile = ThermalLoadProfile.GpuD3d11,
                    Slot = ThermalBaselineSlot.Gpu,
                    CoolingScore = null
                })
                : null;
            var comboRec = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(overrideEntry);
            return (cpuRec, gpuRec, comboRec);
        }

        var overrideSlot = LaptopCheckupService.ResolveBaselineSlot(overrideEntry.LoadProfile);
        var overrideRec = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(overrideEntry);
        return (
            overrideSlot == ThermalBaselineSlot.Cpu ? overrideRec : store.Cpu,
            overrideSlot == ThermalBaselineSlot.Gpu ? overrideRec : store.Gpu,
            overrideSlot == ThermalBaselineSlot.CpuAndGpu ? overrideRec : store.CpuAndGpu);
    }

    internal static byte ResolveMaxPowerModeRawCode(bool isFiveMode, bool hasDiscreteNvidiaGpu)
    {
        if (isFiveMode)
            return BiosPowerModeController.ToRawCode(HonorBiosPowerMode.UltimateHunter, isFiveMode: true);
        return hasDiscreteNvidiaGpu
            ? BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Hunter, isFiveMode: false)
            : BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Performance, isFiveMode: false);
    }

    private async Task<(bool Ok, string? Reason)> TryEnableMaxPowerModeForTestAsync()
    {
        bool needsBios = HardwareCapabilities.Current.HasHonorWmi && !LaptopCheckupService.IsCurrentPowerModeMax();
        bool needsCpu = GpuController.IsCpuLimitedForBenchmark();
        if (!needsBios && !needsCpu)
            return (false, null);

        bool anyApplied = false;
        string? biosFailReason = null;

        if (needsBios)
        {
            if (!PerformanceModePolicy.CanEnable(out string? policyReason))
            {
                biosFailReason = policyReason ?? L.T("Сначала подключите питание от сети.", "Plug in AC power first.", "请先连接电源适配器。");
            }
            else
            {
                try
                {
                    bool isFiveMode = HardwareCapabilities.Current.SupportsHonorWinModes;
                    bool hasDgpu = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
                    byte targetCode = ResolveMaxPowerModeRawCode(isFiveMode, hasDgpu);
                    byte prevCode = (byte)(HardwareSettings.ActiveBiosPowerModeCode ?? 0);
                    bool alreadyMax = (!isFiveMode && hasDgpu && HardwareSettings.HunterModeActive)
                        || (prevCode == targetCode && (!isFiveMode || HardwareSettings.HunterModeActive));
                    if (!alreadyMax)
                    {
                        bool ok;
                        if (ExtendedTools.IsAdmin())
                            ok = await Task.Run(() => BiosPowerModeController.TrySetRawMode(targetCode)).ConfigureAwait(true);
                        else if (!isFiveMode && hasDgpu)
                            ok = await PrivilegedHardware.TryRunHunterTaskAsync(true).ConfigureAwait(true);
                        else
                            ok = await PrivilegedHardware.TryRunBiosPowerModeTaskAsync(targetCode).ConfigureAwait(true);

                        if (ok)
                        {
                            _pendingRestorePowerModeCode = prevCode;
                            _pendingRestoreHunter3Mode = !isFiveMode && hasDgpu;
                            anyApplied = true;
                        }
                        else
                        {
                            biosFailReason = L.T(
                                "Не удалось включить макс. режим — проверьте права администратора или подключите питание.",
                                "Could not enable max mode — check admin rights or AC power.",
                                "无法开启最高模式，请检查管理员权限或电源连接。");
                        }
                    }
                }
                catch (Exception ex)
                {
                    biosFailReason = ex.Message;
                }
            }
        }

        if (needsCpu && _pendingRestoreCpuSnapshot is null)
        {
            var snap = await Task.Run(GpuController.TryUnlockCpuForBenchmark).ConfigureAwait(true);
            if (snap is not null)
            {
                _pendingRestoreCpuSnapshot = snap;
                anyApplied = true;
            }
        }

        return anyApplied
            ? (true, null)
            : (false, biosFailReason ?? L.T(
                "Не удалось снять ограничение CPU — проверьте схему питания Windows.",
                "Could not unlock CPU power cap — check Windows power plan.",
                "无法解除 CPU 功耗/频率限制，请检查 Windows 电源计划。"));
    }

    private Task RestoreThermalTestOverridesAsync()
    {
        byte? prevCode = _pendingRestorePowerModeCode;
        bool restoreHunter3 = _pendingRestoreHunter3Mode;
        var cpuSnap = _pendingRestoreCpuSnapshot;
        if (!prevCode.HasValue && cpuSnap is null)
            return Task.CompletedTask;

        _pendingRestorePowerModeCode = null;
        _pendingRestoreHunter3Mode = false;
        _pendingRestoreCpuSnapshot = null;

        return Task.Run(() =>
        {
            try
            {
                if (prevCode.HasValue)
                {
                    if (ExtendedTools.IsAdmin())
                        BiosPowerModeController.TrySetRawMode(prevCode.Value);
                    else if (restoreHunter3 && prevCode.Value == 0)
                        _ = PrivilegedHardware.TryRunHunterTaskAsync(false).GetAwaiter().GetResult();
                    else
                        _ = PrivilegedHardware.TryRunBiosPowerModeTaskAsync(prevCode.Value).GetAwaiter().GetResult();
                }
            }
            catch { }

            try
            {
                if (cpuSnap is not null)
                    GpuController.RestoreCpuAfterBenchmark(cpuSnap);
            }
            catch { }
        });
    }

    private void RestoreThermalTestOverrides() => _ = RestoreThermalTestOverridesAsync();

    private string FormatCurrentThermalResult()
    {
        if (_state.ThermalResult is not { } tr)
            return L.T("Тест ещё не запускался.", "Test has not run yet.", "尚未运行测试。");

        var parts = new List<string>();
        bool isGpuOnly = tr.LoadProfile == ThermalLoadProfile.GpuD3d11;
        if (!isGpuOnly && tr.PeakCpuTempC.HasValue)
            parts.Add($"CPU {tr.IdleCpuTempC?.ToString() ?? "—"}→{tr.PeakCpuTempC.Value}°C" + (tr.CoolDownDropC.HasValue ? $" (−{tr.CoolDownDropC.Value}°C)" : ""));
        if (tr.Fan1MaxRpm.HasValue || tr.Fan2MaxRpm.HasValue)
            parts.Add(L.T($"Кулеры: {tr.Fan1MaxRpm?.ToString() ?? "?"}/{tr.Fan2MaxRpm?.ToString() ?? "?"} RPM", $"Fans: {tr.Fan1MaxRpm?.ToString() ?? "?"}/{tr.Fan2MaxRpm?.ToString() ?? "?"} RPM", $"风扇：{tr.Fan1MaxRpm?.ToString() ?? "?"}/{tr.Fan2MaxRpm?.ToString() ?? "?"} RPM"));
        if (tr.PeakGpuTempC.HasValue || tr.AvgGpuWatts.HasValue || tr.VramAllocatedMb > 0 || tr.VramErrorCount > 0)
        {
            string gpu = "GPU";
            if (tr.PeakGpuTempC.HasValue)
                gpu += $" {tr.PeakGpuTempC.Value}°C" + (isGpuOnly && tr.CoolDownDropC.HasValue ? $" (−{tr.CoolDownDropC.Value}°C)" : "");
            if ((tr.AvgGpuWatts ?? tr.PeakGpuWatts) is { } gw)
            {
                gpu += tr.GpuPowerLimitWatts is { } tgp && tr.GpuTgpPercent is { } tgpPct
                    ? L.T($" · {gw:0}/{tgp:0} Вт ({tgpPct:0}% TGP)", $" · {gw:0}/{tgp:0} W ({tgpPct:0}% TGP)", $" · {gw:0}/{tgp:0} W（{tgpPct:0}% TGP）")
                    : $" · {gw:0.0}{L.T(" Вт", " W", " W")}";
            }
            if (LaptopCheckupService.FormatVramStatusTag(tr) is { } vramTag) gpu += $" · {vramTag}";
            parts.Add(gpu);
        }
        else if (tr.ScoreMopsPerSec > 0) parts.Add($"{tr.ScoreMopsPerSec:0.0} MOps/s");
        string resLine = L.T($"Итог ({tr.DurationSeconds} с): ", $"Result ({tr.DurationSeconds}s): ", $"结果 ({tr.DurationSeconds} 秒)：") + string.Join(" • ", parts);
        if (LaptopCheckupService.FormatBatteryStressDropSummary(tr) is { } batDrop)
            resLine += "\n" + batDrop;
        return resLine;
    }

    private void CancelThermalLoad()
    {
        try { _loadCts?.Cancel(); } catch { }
    }

    private void BuildStepReport(FlowLayoutPanel flow)
    {
        var ov = LaptopCheckupService.EvaluateOverallVerdict(_state);
        var snap = _state.Snapshot;
        var health = snap.HardwareHealth;
        bool isDark = ThemePalette.Current.IsDark;
        int initW = Math.Clamp(GetInnerWidth(), ThemePalette.Scale(this, 360), ThemePalette.Scale(this, 1680));
        int heroInnerW = Math.Max(ThemePalette.Scale(this, 260), initW - ThemePalette.Scale(this, 32));

        (Color heroBg, Color heroAccent, Color heroFg, string heroIcon) = ov.OverallOutcome switch
        {
            CheckStepOutcome.Passed => isDark
                ? (Color.FromArgb(20, 34, 34), Color.FromArgb(34, 197, 94), Color.FromArgb(134, 239, 172), "✓ ")
                : (Color.FromArgb(236, 253, 245), Color.FromArgb(22, 163, 74), Color.FromArgb(21, 128, 61), "✓ "),
            CheckStepOutcome.Warning => isDark
                ? (Color.FromArgb(42, 34, 20), Color.FromArgb(234, 179, 8), Color.FromArgb(253, 224, 71), "⚠ ")
                : (Color.FromArgb(255, 251, 235), Color.FromArgb(217, 119, 6), Color.FromArgb(146, 64, 14), "⚠ "),
            CheckStepOutcome.Failed => isDark
                ? (Color.FromArgb(46, 24, 28), Color.FromArgb(239, 68, 68), Color.FromArgb(252, 165, 165), "✕ ")
                : (Color.FromArgb(254, 242, 242), Color.FromArgb(220, 38, 38), Color.FromArgb(153, 27, 27), "✕ "),
            _ => isDark
                ? (Color.FromArgb(24, 32, 46), Color.FromArgb(100, 116, 139), Color.FromArgb(203, 213, 225), "ℹ ")
                : (Color.FromArgb(241, 245, 249), Color.FromArgb(100, 116, 139), Color.FromArgb(51, 65, 85), "ℹ ")
        };

        var heroCard = new FlowLayoutPanel
        {
            Name = "pnlReportHeroCard",
            Tag = "keep-color",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(initW, 0),
            MaximumSize = new Size(initW, 0),
            BackColor = heroBg,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = ThemePalette.ScalePadding(this, 14, 10, 14, 9),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        };
        heroCard.Paint += (s, e) =>
        {
            if (s is not Control ctl) return;
            int barW = Math.Max(3, ThemePalette.Scale(this, 4));
            using var br = new SolidBrush(heroAccent);
            e.Graphics.FillRectangle(br, 0, 0, barW, ctl.Height);
        };

        var lblHeroTitle = new Label
        {
            Name = "lblReportHeroVerdict",
            Tag = "keep-color",
            Text = heroIcon + ov.Headline,
            Font = ThemePalette.TitleFont,
            ForeColor = heroFg,
            BackColor = Color.Transparent,
            AutoSize = true,
            MaximumSize = new Size(heroInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
        };
        heroCard.Controls.Add(lblHeroTitle);

        string modelSpec = LaptopCheckupService.FormatModelWithFamily(snap.SystemModel, snap.SystemFamily);
        string dispOutLoc = LaptopCheckupService.FormatDisplayOutputLocalized(snap.DisplayOutput);
        string hwLine = string.Join("  •  ", new[]
        {
            modelSpec,
            snap.CpuName,
            snap.GpuSummary,
            snap.RamSummary,
            snap.DisplaySummary
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var lblHeroSpec = new Label
        {
            Name = "lblReportHeroSpec",
            Tag = "keep-color",
            Text = hwLine,
            Font = ThemePalette.SmallFont,
            ForeColor = isDark ? Color.FromArgb(186, 200, 219) : Color.FromArgb(71, 85, 105),
            BackColor = Color.Transparent,
            AutoSize = true,
            MaximumSize = new Size(heroInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };
        heroCard.Controls.Add(lblHeroSpec);

        static string FmtReportScore(int val)
            => val.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(",", "\u00A0");

        var cleanRepPerf = LaptopCheckupService.ComputeCleanPerformanceSummary(_state);
        var repCoolSrc = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.CpuAndGpu) ?? _state.ThermalResult;
        FlowLayoutPanel? scoreStrip = null;
        if (cleanRepPerf.OverallScore.HasValue || cleanRepPerf.CpuSingleScore.HasValue || cleanRepPerf.CpuMultiScore.HasValue || cleanRepPerf.GpuScore.HasValue || repCoolSrc?.CoolingScore is not null)
        {
            scoreStrip = new FlowLayoutPanel
            {
                Name = "pnlReportScoreStrip",
                Tag = "keep-color",
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.Transparent,
                MaximumSize = new Size(heroInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 4)
            };

            void AddKpiChip(string text, Color chipBg, Color chipFg)
            {
                scoreStrip.Controls.Add(new Label
                {
                    Text = text,
                    Tag = "keep-color",
                    Font = ThemePalette.SmallBoldFont,
                    BackColor = chipBg,
                    ForeColor = chipFg,
                    BorderStyle = BorderStyle.FixedSingle,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                    Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4)
                });
            }

            Color blueBg = isDark ? Color.FromArgb(19, 44, 72) : Color.FromArgb(224, 242, 254);
            Color blueFg = isDark ? Color.FromArgb(125, 211, 252) : Color.FromArgb(3, 105, 161);
            Color neuBg = isDark ? Color.FromArgb(30, 41, 59) : Color.FromArgb(241, 245, 249);
            Color neuFg = isDark ? Color.FromArgb(226, 232, 240) : Color.FromArgb(30, 41, 59);
            Color gpuBg = isDark ? Color.FromArgb(20, 56, 44) : Color.FromArgb(220, 252, 231);
            Color gpuFg = isDark ? Color.FromArgb(110, 231, 183) : Color.FromArgb(21, 128, 61);

            if (cleanRepPerf.OverallScore.HasValue)
                AddKpiChip(L.T($"Общий балл: {FmtReportScore(cleanRepPerf.OverallScore.Value)}", $"Overall: {FmtReportScore(cleanRepPerf.OverallScore.Value)}", $"综合分：{FmtReportScore(cleanRepPerf.OverallScore.Value)}"), blueBg, blueFg);
            if (cleanRepPerf.CpuMultiScore is > 0)
            {
                string cpuText = cleanRepPerf.CpuSingleScore is > 0
                    ? $"CPU: {FmtReportScore(cleanRepPerf.CpuMultiScore.Value)} (1C: {FmtReportScore(cleanRepPerf.CpuSingleScore.Value)})"
                    : $"CPU: {FmtReportScore(cleanRepPerf.CpuMultiScore.Value)}";
                AddKpiChip(cpuText, neuBg, neuFg);
            }
            else if (cleanRepPerf.CpuSingleScore is > 0)
                AddKpiChip($"CPU 1C: {FmtReportScore(cleanRepPerf.CpuSingleScore.Value)}", neuBg, neuFg);
            if (cleanRepPerf.GpuScore is > 0)
                AddKpiChip($"GPU: {FmtReportScore(cleanRepPerf.GpuScore.Value)}", gpuBg, gpuFg);
            var repCoolInfo = LaptopCheckupService.ResolveEffectiveCoolingSummary(_state);
            (Color cBg, Color cFg) CoolingChipColors(int score)
                => score >= 80
                    ? (isDark ? (Color.FromArgb(20, 62, 42), Color.FromArgb(134, 239, 172)) : (Color.FromArgb(220, 252, 231), Color.FromArgb(22, 101, 52)))
                    : score >= 60
                        ? (isDark ? (Color.FromArgb(68, 52, 24), Color.FromArgb(253, 224, 71)) : (Color.FromArgb(254, 243, 199), Color.FromArgb(146, 64, 14)))
                        : (isDark ? (Color.FromArgb(68, 36, 38), Color.FromArgb(252, 165, 165)) : (Color.FromArgb(254, 226, 226), Color.FromArgb(153, 27, 27)));
            if (repCoolInfo.Scope == "split" && repCoolInfo.SplitScore is { } repSplit)
            {
                var (cBg, cFg) = CoolingChipColors(repSplit);
                AddKpiChip(L.T($"Охлаждение: {repSplit}/100 (CPU → GPU)", $"Cooling: {repSplit}/100 (CPU → GPU)", $"散热：{repSplit}/100 (CPU → GPU)"), cBg, cFg);
                if (repCoolInfo.SustainedCombinedWatts is >= 1.0)
                {
                    string uW = L.T("Вт", "W", "W");
                    AddKpiChip(L.T($"⚡ Теплопакет: {repCoolInfo.SustainedCombinedWatts.Value:0} {uW}", $"⚡ Thermal budget: {repCoolInfo.SustainedCombinedWatts.Value:0} {uW}", $"⚡ 双烤功耗：{repCoolInfo.SustainedCombinedWatts.Value:0} {uW}"), blueBg, blueFg);
                }
            }
            else if (repCoolInfo.Scope == "combined" && repCoolInfo.CombinedScore is { } repCombOnly)
            {
                var (cBg, cFg) = CoolingChipColors(repCombOnly);
                AddKpiChip(L.T($"Охлаждение: {repCombOnly}/100 (CPU + GPU)", $"Cooling: {repCombOnly}/100 (CPU + GPU)", $"散热：{repCombOnly}/100 (CPU + GPU)"), cBg, cFg);
                if (repCoolInfo.SustainedCombinedWatts is >= 1.0)
                {
                    string uW = L.T("Вт", "W", "W");
                    AddKpiChip($"⚡ {repCoolInfo.SustainedCombinedWatts.Value:0} {uW}", blueBg, blueFg);
                }
            }
            else if (repCoolInfo.IsPartialSingleChip && repCoolInfo.SplitScore is { } repPart)
            {
                string partLbl = LaptopCheckupService.FormatCoolingScopeLabel(repCoolInfo.Scope);
                AddKpiChip(L.T($"Охлаждение: {repPart}/100 ({partLbl})", $"Cooling: {repPart}/100 ({partLbl})", $"散热：{repPart}/100 ({partLbl})"), neuBg, neuFg);
            }
            var cpuEffSrc = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Cpu)
                ?? (repCoolSrc is { LoadProfile: not ThermalLoadProfile.CpuAndGpu } ? repCoolSrc : null);
            var gpuEffSrc = _state.ThermalSlotResults.GetValueOrDefault(ThermalBaselineSlot.Gpu)
                ?? (repCoolSrc is { LoadProfile: not ThermalLoadProfile.CpuAndGpu } ? repCoolSrc : null);
            double? repCpuEff = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(cpuEffSrc?.CpuMultiScore, cpuEffSrc?.SustainedCpuWatts ?? cpuEffSrc?.PeakCpuWatts);
            double? repGpuEff = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(gpuEffSrc?.GpuScore, gpuEffSrc?.AvgGpuWatts ?? gpuEffSrc?.PeakGpuWatts);
            if (repCpuEff.HasValue || repGpuEff.HasValue)
            {
                string effStr = (repCpuEff, repGpuEff) switch
                {
                    (double ce, double ge) => L.T($"⚡ {ce:0} / {ge:0} б/Вт", $"⚡ {ce:0} / {ge:0} pts/W", $"⚡ {ce:0} / {ge:0} 分/W"),
                    (double ce, null) => L.T($"⚡ CPU {ce:0} б/Вт", $"⚡ CPU {ce:0} pts/W", $"⚡ CPU {ce:0} 分/W"),
                    (null, double ge) => L.T($"⚡ GPU {ge:0} б/Вт", $"⚡ GPU {ge:0} pts/W", $"⚡ GPU {ge:0} 分/W"),
                    _ => ""
                };
                if (!string.IsNullOrWhiteSpace(effStr))
                    AddKpiChip(effStr, neuBg, isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61));
            }
            heroCard.Controls.Add(scoreStrip);
        }

        // 6-card visual passport grid mirroring HTML Passport Page 1 (3x2 on wide screens, 2x3 on narrow).
        var coreGroups = LaptopCheckupService.EvaluateCoreGroups(_state);
        int critCount = health.DeviceErrors.Count(e => !HardwareHealthCheckService.IsBenignDeviceWarning(e));
        var sysLvl = coreGroups[CoreCardGroup.SystemSecurity].Level;
        var ramSsdLvl = (StepBadgeLevel)Math.Max((int)coreGroups[CoreCardGroup.CpuGpuRam].Level, (int)coreGroups[CoreCardGroup.StorageSsd].Level);
        var batLvl = coreGroups[CoreCardGroup.BatteryCooling].Level;
        var scrLvl = _state.ScreenOutcome switch { CheckStepOutcome.Passed => StepBadgeLevel.Normal, CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };
        var kbLvl = _state.KeyboardOutcome switch { CheckStepOutcome.Passed => (!string.IsNullOrWhiteSpace(_state.KeyChatterWarning) || !string.IsNullOrWhiteSpace(_state.MouseDoubleClickWarning) ? StepBadgeLevel.Warning : StepBadgeLevel.Normal), CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };
        var thLvl = LaptopCheckupService.EvaluateThermalOutcome(_state.ThermalResult) switch { CheckStepOutcome.Passed => StepBadgeLevel.Normal, CheckStepOutcome.Warning => StepBadgeLevel.Warning, CheckStepOutcome.Failed => StepBadgeLevel.Risk, _ => StepBadgeLevel.NotTested };

        string tileSysVal = critCount > 0
            ? L.T($"Ошибки драйверов: {critCount}", $"Driver errors: {critCount}", $"驱动错误：{critCount}")
            : LaptopCheckupService.FormatWindowsLocksSummary(snap.WindowsLocks);
        string tileRamSsdVal = string.Join(" · ", new[]
        {
            _state.RamTestResult is { } rr ? (rr.Passed ? L.T($"ОЗУ {rr.BandwidthGbPerSec:0.0} ГБ/с", $"RAM {rr.BandwidthGbPerSec:0.0} GB/s", $"内存 {rr.BandwidthGbPerSec:0.0} GB/s") : L.T("Ошибки ОЗУ!", "RAM errors!", "内存错误！")) : snap.RamSummary,
            _state.SsdSpeedResult is { SkippedReadOnly: false } sr ? L.T($"SSD {sr.ReadSpeedMbPerSec:0} МБ/с", $"SSD {sr.ReadSpeedMbPerSec:0} MB/s", $"SSD {sr.ReadSpeedMbPerSec:0} MB/s") : (health.Disks.Count > 0 ? (health.Disks.Any(d => d.Warning) ? "SMART ⚠" : "SMART OK") : "")
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        string tileBatVal = health.BatteryHealthPercent.HasValue
            ? L.T($"Здоровье {health.BatteryHealthPercent.Value}%", $"Health {health.BatteryHealthPercent.Value}%", $"健康度 {health.BatteryHealthPercent.Value}%")
              + (health.BatteryCycles.HasValue ? L.T($" · {health.BatteryCycles.Value} циклов", $" · {health.BatteryCycles.Value} cycles", $" · {health.BatteryCycles.Value} 次循环") : "")
            : L.T("Нет данных", "Unavailable", "未知");
        string tileScrVal = LaptopCheckupService.FormatOutcomeLabel(_state.ScreenOutcome)
            + (string.IsNullOrWhiteSpace(_state.ScreenTestedDisplayInfo)
                ? (string.IsNullOrWhiteSpace(dispOutLoc) ? "" : $" · {dispOutLoc}")
                : $" · {_state.ScreenTestedDisplayInfo}");
        string tileKbVal = _state.TestedKeysCount > 0 || _state.IsTouchpadVerified
            ? L.T($"{LaptopCheckupService.FormatOutcomeLabel(_state.KeyboardOutcome)} · {_state.TestedKeysCount} кл.", $"{LaptopCheckupService.FormatOutcomeLabel(_state.KeyboardOutcome)} · {_state.TestedKeysCount} keys", $"{LaptopCheckupService.FormatOutcomeLabel(_state.KeyboardOutcome)} · {_state.TestedKeysCount} 键")
              + (_state.IsTouchpadVerified ? L.T(" · Мышь OK", " · Mouse OK", " · 鼠标正常") : "")
            : LaptopCheckupService.FormatOutcomeLabel(_state.KeyboardOutcome);
        var tileCoolInfo = LaptopCheckupService.ResolveEffectiveCoolingSummary(_state);
        string? tileCoolBadgeOverride = tileCoolInfo.IsPartialSingleChip && thLvl == StepBadgeLevel.Normal
            ? L.T(
                tileCoolInfo.Scope == "gpu" ? "Частично (GPU)" : "Частично (CPU)",
                tileCoolInfo.Scope == "gpu" ? "Partial (GPU)" : "Partial (CPU)",
                tileCoolInfo.Scope == "gpu" ? "部分 (GPU)" : "部分 (CPU)")
            : null;
        var thTileLvl = tileCoolBadgeOverride is not null ? StepBadgeLevel.NotTested : thLvl;
        string tileCoolFmt = LaptopCheckupService.FormatCoolingSummaryForReport(tileCoolInfo);
        string tileCoolVal = _state.ThermalResult is { } trSum
            ? string.Join(" · ", new[]
            {
                cleanRepPerf.OverallScore.HasValue ? L.T($"Балл {FmtReportScore(cleanRepPerf.OverallScore.Value)}", $"Score {FmtReportScore(cleanRepPerf.OverallScore.Value)}", $"总分 {FmtReportScore(cleanRepPerf.OverallScore.Value)}") : (trSum.ComboScore.HasValue ? L.T($"Балл {FmtReportScore(trSum.ComboScore.Value)}", $"Score {FmtReportScore(trSum.ComboScore.Value)}", $"分数 {FmtReportScore(trSum.ComboScore.Value)}") : ""),
                !string.IsNullOrWhiteSpace(tileCoolFmt) ? L.T($"Охл. {tileCoolFmt}", $"Cool {tileCoolFmt}", $"散热 {tileCoolFmt}") : "",
                trSum.PeakCpuTempC.HasValue ? $"CPU {trSum.PeakCpuTempC.Value}\u00A0°C" : "",
                trSum.PeakGpuTempC.HasValue ? $"GPU {trSum.PeakGpuTempC.Value}\u00A0°C" : ""
            }.Where(x => !string.IsNullOrWhiteSpace(x)))
            : L.T("Не проверено", "Not tested", "未测试");

        var stepBadgesBar = new FlowLayoutPanel
        {
            Name = "pnlReportStepBadges",
            Tag = "keep-color",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            MaximumSize = new Size(heroInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 0)
        };
        var stepEvals = LaptopCheckupService.EvaluateAllStepTabs(_state, _isInitialScanning);
        for (int i = 0; i < 5 && i < stepEvals.Count; i++)
        {
            var ev = stepEvals[i];
            (Color bg, Color fg) = ev.Level switch
            {
                StepBadgeLevel.Normal => isDark ? (Color.FromArgb(20, 62, 42), Color.FromArgb(134, 239, 172)) : (Color.FromArgb(220, 252, 231), Color.FromArgb(22, 101, 52)),
                StepBadgeLevel.Warning => isDark ? (Color.FromArgb(68, 52, 24), Color.FromArgb(253, 224, 71)) : (Color.FromArgb(254, 243, 199), Color.FromArgb(146, 64, 14)),
                StepBadgeLevel.Risk => isDark ? (Color.FromArgb(68, 36, 38), Color.FromArgb(252, 165, 165)) : (Color.FromArgb(254, 226, 226), Color.FromArgb(153, 27, 27)),
                _ => isDark ? (Color.FromArgb(36, 44, 58), Color.FromArgb(148, 163, 184)) : (Color.FromArgb(241, 245, 249), Color.FromArgb(71, 85, 105))
            };
            string shortTitle = i switch
            {
                0 => L.T("Узлы", "Core", "硬件"),
                1 => L.T("Экран", "Screen", "屏幕"),
                2 => L.T("Ввод", "Input", "输入"),
                3 => L.T("Аудио", "Audio", "影音"),
                _ => L.T("Бенчмарк", "Bench", "基准")
            };
            string icon = ev.Level switch
            {
                StepBadgeLevel.Normal => "✓ ",
                StepBadgeLevel.Warning => "⚠ ",
                StepBadgeLevel.Risk => "✕ ",
                _ => "○ "
            };
            var pill = new Label
            {
                Text = $"{icon}{shortTitle}: {ev.StatusText}",
                Tag = "keep-color",
                Font = ThemePalette.SmallBoldFont,
                BackColor = bg,
                ForeColor = fg,
                BorderStyle = BorderStyle.FixedSingle,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 3)
            };
            SetTip(pill, ev.TooltipText);
            stepBadgesBar.Controls.Add(pill);
        }
        heroCard.Controls.Add(stepBadgesBar);
        flow.Controls.Add(heroCard);

        var passportGrid = new FlowLayoutPanel
        {
            Name = "pnlReportPassportGrid",
            Tag = "keep-color",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            MinimumSize = new Size(initW, 0),
            MaximumSize = new Size(initW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        };
        var passportTiles = new List<(Panel Card, Label ValueLabel)>(6);
        var tileSpecs = new (string Title, StepBadgeLevel Level, string Value, string? BadgeOverride)[]
        {
            (L.T("Система и защита", "System & Security", "系统与安全"), sysLvl, tileSysVal, null),
            (L.T("ОЗУ и накопитель", "RAM & Storage", "内存与硬盘"), ramSsdLvl, tileRamSsdVal, null),
            (L.T("Батарея", "Battery", "电池"), batLvl, tileBatVal, null),
            (L.T("Экран", "Display", "屏幕"), scrLvl, tileScrVal, null),
            (L.T("Клавиатура и мышь", "Keyboard & Mouse", "键盘与鼠标"), kbLvl, tileKbVal, null),
            (L.T("Охлаждение и баллы", "Cooling & Scores", "散热与评分"), thTileLvl, tileCoolVal, tileCoolBadgeOverride),
        };
        Color tileSurface = isDark ? Color.FromArgb(18, 25, 38) : Color.FromArgb(255, 255, 255);
        Color tileTitleFg = isDark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(15, 23, 42);
        Color tileValFg = isDark ? Color.FromArgb(186, 200, 219) : Color.FromArgb(71, 85, 105);
        int tileGap = ThemePalette.Scale(this, 8);
        int initCols = initW >= ThemePalette.Scale(this, 700) ? 3 : 2;
        int initTileW = Math.Max(ThemePalette.Scale(this, 160), (initW - tileGap * (initCols - 1)) / initCols);
        int tileH = ThemePalette.Scale(this, 68);
        for (int ti = 0; ti < tileSpecs.Length; ti++)
        {
            var (tTitle, tLvl, tVal, tBadgeOverride) = tileSpecs[ti];
            (Color barCol, Color badgeBg, Color badgeFg) = tLvl switch
            {
                StepBadgeLevel.Normal => isDark
                    ? (Color.FromArgb(34, 197, 94), Color.FromArgb(20, 83, 45), Color.FromArgb(187, 247, 208))
                    : (Color.FromArgb(22, 163, 74), Color.FromArgb(220, 252, 231), Color.FromArgb(21, 128, 61)),
                StepBadgeLevel.Warning => isDark
                    ? (Color.FromArgb(234, 179, 8), Color.FromArgb(113, 63, 18), Color.FromArgb(254, 240, 138))
                    : (Color.FromArgb(217, 119, 6), Color.FromArgb(254, 243, 199), Color.FromArgb(146, 64, 14)),
                StepBadgeLevel.Risk => isDark
                    ? (Color.FromArgb(239, 68, 68), Color.FromArgb(127, 29, 29), Color.FromArgb(254, 202, 202))
                    : (Color.FromArgb(220, 38, 38), Color.FromArgb(254, 226, 226), Color.FromArgb(153, 27, 27)),
                _ => isDark
                    ? (Color.FromArgb(71, 85, 105), Color.FromArgb(51, 65, 85), Color.FromArgb(203, 213, 225))
                    : (Color.FromArgb(148, 163, 184), Color.FromArgb(241, 245, 249), Color.FromArgb(71, 85, 105))
            };
            var tile = new Panel
            {
                Tag = "keep-color",
                BackColor = tileSurface,
                BorderStyle = BorderStyle.FixedSingle,
                Size = new Size(initTileW, tileH),
                Padding = ThemePalette.ScalePadding(this, 12, 7, 10, 7),
                Margin = new Padding(0, 0, (ti % initCols == initCols - 1) ? 0 : tileGap, tileGap)
            };
            Color localBar = barCol;
            tile.Paint += (s, e) =>
            {
                if (s is not Control ctl) return;
                int bw = Math.Max(3, ThemePalette.Scale(this, 4));
                using var br = new SolidBrush(localBar);
                e.Graphics.FillRectangle(br, 0, 0, bw, ctl.Height);
            };
            var lblBadge = new Label
            {
                Text = tBadgeOverride ?? LaptopCheckupService.FormatStepBadgeStatus(tLvl),
                Tag = "keep-color",
                Font = ThemePalette.SmallBoldFont,
                BackColor = badgeBg,
                ForeColor = badgeFg,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 6, 1, 6, 1),
                Dock = DockStyle.Right
            };
            var lblT = new Label
            {
                Text = tTitle,
                Tag = "keep-color",
                Font = ThemePalette.SmallBoldFont,
                ForeColor = tileTitleFg,
                BackColor = Color.Transparent,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
            var hdrRow = new Panel
            {
                Tag = "keep-color",
                BackColor = Color.Transparent,
                Dock = DockStyle.Top,
                Height = ThemePalette.Scale(this, 22)
            };
            hdrRow.Controls.Add(lblT);
            hdrRow.Controls.Add(lblBadge);

            var lblV = new Label
            {
                Text = tVal,
                Tag = "keep-color",
                Font = ThemePalette.SmallFont,
                ForeColor = tileValFg,
                BackColor = Color.Transparent,
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Padding = ThemePalette.ScalePadding(this, 0, 3, 0, 0)
            };
            tile.Controls.Add(lblV);
            tile.Controls.Add(hdrRow);
            passportGrid.Controls.Add(tile);
            passportTiles.Add((tile, lblV));
        }
        flow.Controls.Add(passportGrid);

        if (_state.ThermalResult is { } critTr && LaptopCheckupService.IsCriticalThermalFailure(critTr))
            flow.Controls.Add(MakeBody(LaptopCheckupService.FormatCoolingVerdict(critTr), "warning"));

        if (_state.ThermalResult is { } repVramTr && LaptopCheckupService.FormatVramStatusTag(repVramTr) is { } repVramTag)
            flow.Controls.Add(MakeBody(repVramTag, repVramTr.VramErrorCount > 0 ? "warning" : "accent"));

        if (_state.CrossThermalDiagnosis is { Kind: not CrossThermalDiagnosisKind.None } crossDiag)
        {
            flow.Controls.Add(MakeBody(
                LaptopCheckupService.FormatCrossThermalDiagnosis(crossDiag),
                crossDiag.Kind == CrossThermalDiagnosisKind.Healthy ? "accent" : "warning"));
        }

        var repAdvice = LaptopCheckupService.BuildThermalAdvice(_state.ThermalResult, _state.ThermalDelta, _state.CrossThermalDiagnosis);
        if (repAdvice.Count > 0)
            flow.Controls.Add(MakeBody(LaptopCheckupService.FormatThermalAdviceBlock(repAdvice), "warning"));

        var repBatRecal = _isTestMode
            ? LaptopCheckupService.EvaluateBatteryRecalibration(_state.Snapshot, _state.ThermalResult)
            : LaptopCheckupService.EvaluateBatteryRecalibration(
                _state.Snapshot, _state.ThermalResult,
                BatteryInsightsService.LoadPassportHistory(),
                HardwareSettings.BatteryProtection,
                HardwareSettings.LastBatteryFullCalibrationUtc);
        if (repBatRecal.Suspected)
            flow.Controls.Add(MakeBody("⚠ " + BatteryRecalibrationAssessment.Headline, "warning"));

        flow.Controls.Add(MakeBody(
            L.T("Физический осмотр (необязательно — сохраняется в отчёт и PNG-паспорт):",
                "Physical inspection (optional — saved to reports & PNG passport):",
                "外观与接口检查（可选 — 写入报告与 PNG 验机单）："), "muted"));

        var rtbReport = new RichTextBox
        {
            Name = "rtbCheckupReport",
            Tag = "keep-color",
            ReadOnly = true,
            WordWrap = true,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            Font = ThemePalette.SmallFont,
            BackColor = ThemePalette.Current.InputBackground,
            ForeColor = ThemePalette.Current.Foreground,
            Width = initW,
            Height = ThemePalette.Scale(this, 185),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        ThemePalette.TrySetExplorerTheme(rtbReport, ThemePalette.Current.IsDark);
        _syncThermalResponsiveWidths = innerW =>
        {
            if (flow.IsDisposed || rtbReport.IsDisposed) return;
            int targetW = Math.Clamp(innerW - ThemePalette.Scale(this, 8), ThemePalette.Scale(this, 360), ThemePalette.Scale(this, 1680));
            int cardInner = Math.Max(ThemePalette.Scale(this, 240), targetW - ThemePalette.Scale(this, 32));
            int gap = ThemePalette.Scale(this, 8);
            int cols = targetW >= ThemePalette.Scale(this, 700) ? 3 : 2;
            int tW = Math.Max(ThemePalette.Scale(this, 160), (targetW - gap * (cols - 1)) / cols);
            int tH = ThemePalette.Scale(this, targetW >= ThemePalette.Scale(this, 900) ? 66 : 74);

            flow.SuspendLayout();
            try
            {
                heroCard.MinimumSize = new Size(targetW, 0);
                heroCard.MaximumSize = new Size(targetW, 0);
                lblHeroTitle.MaximumSize = new Size(cardInner, 0);
                lblHeroSpec.MaximumSize = new Size(cardInner, 0);
                if (scoreStrip is not null && !scoreStrip.IsDisposed)
                    scoreStrip.MaximumSize = new Size(cardInner, 0);
                stepBadgesBar.MaximumSize = new Size(cardInner, 0);

                passportGrid.MinimumSize = new Size(targetW, 0);
                passportGrid.MaximumSize = new Size(targetW, 0);
                for (int ti = 0; ti < passportTiles.Count; ti++)
                {
                    var card = passportTiles[ti].Card;
                    card.Size = new Size(tW, tH);
                    card.Margin = new Padding(0, 0, (ti % cols == cols - 1) ? 0 : gap, gap);
                }

                rtbReport.Width = targetW;
                foreach (Control c in flow.Controls)
                {
                    if (ReferenceEquals(c, heroCard) || ReferenceEquals(c, passportGrid)) continue;
                    if (c is Label lbl && !lbl.MaximumSize.IsEmpty)
                        lbl.MaximumSize = new Size(targetW, 0);
                    else if (c is FlowLayoutPanel flp && !flp.MaximumSize.IsEmpty)
                        flp.MaximumSize = new Size(targetW, 0);
                }

                // Dynamically expand detailed report to fill maximized QHD/4K screens without leaving empty void.
                int nonRtbH = ThemePalette.Scale(this, 24);
                foreach (Control c in flow.Controls)
                {
                    if (ReferenceEquals(c, rtbReport)) continue;
                    nonRtbH += c.GetPreferredSize(new Size(targetW, 0)).Height + c.Margin.Vertical;
                }
                int availH = _contentHost.ClientSize.Height - nonRtbH;
                rtbReport.Height = Math.Clamp(availH, ThemePalette.Scale(this, 135), ThemePalette.Scale(this, 760));
            }
            finally { flow.ResumeLayout(true); }
        };

        void PopulateColoredReport()
        {
            if (rtbReport.IsDisposed) return;
            var pal = ThemePalette.Current;
            Color colFg = pal.Foreground;
            Color colMuted = pal.MutedForeground;
            Color colAccent = pal.Accent;
            Color colOk = pal.IsDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61);
            Color colWarn = pal.IsDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9);
            Color colBad = pal.IsDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(185, 28, 28);

            rtbReport.BackColor = pal.InputBackground;
            rtbReport.Clear();

            void AppendStyled(string text, Color color, Font font)
            {
                rtbReport.SelectionStart = rtbReport.TextLength;
                rtbReport.SelectionLength = 0;
                rtbReport.SelectionColor = color;
                rtbReport.SelectionFont = font;
                rtbReport.AppendText(text);
            }

            void AppendSection(string title)
            {
                if (rtbReport.TextLength > 0)
                    AppendStyled("\n", colFg, ThemePalette.SmallFont);
                AppendStyled($"▸ {title}\n", colAccent, ThemePalette.SmallBoldFont);
            }

            Color ClassifyValueColor(string line)
            {
                string low = line.ToLowerInvariant();
                bool isExplicitClean = low.Contains("чисто") || low.Contains("clean")
                    || low.Contains("критических ошибок нет") || low.Contains("критических сбоев и синих экранов нет")
                    || low.Contains("no critical") || low.Contains("без критических") || low.Contains("无严重错误")
                    || low.Contains("без сбоев") || low.Contains("no crashes");
                if (low.Contains("ошибки озу") || low.Contains("ram errors") || (!isExplicitClean && low.Contains("критич"))
                    || low.Contains("перегрев") || low.Contains("риск") || low.Contains("risk")
                    || low.Contains("не пройдено") || low.Contains("failed") || low.Contains("tdr"))
                    return colBad;
                if (low.Contains("не проверено") || low.Contains("not tested") || low.Contains("未测试")
                    || low.Contains("не отмечено") || low.Contains("not marked") || low.Contains("⚠")
                    || low.Contains("троттлинг") || low.Contains("throttl") || low.Contains("замечан")
                    || low.Contains("внимание") || low.Contains("warning"))
                    return colWarn;
                if (isExplicitClean || low.Contains("исправен") || low.Contains("healthy")
                    || low.Contains("норма") || low.Contains("ok")
                    || low.Contains("отлично") || low.Contains("excellent") || low.Contains("ошибки устройств: 0")
                    || low.Contains("device errors: 0") || low.Contains("设备错误数：0"))
                    return colOk;
                return colFg;
            }

            string plain = LaptopCheckupService.BuildPlainTextReport(_state);
            string[] lines = plain.Replace("\r\n", "\n").Split('\n');
            int currentSection = -1;
            foreach (string rawLine in lines)
            {
                string line = rawLine.TrimEnd();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (line.StartsWith("===") || line.StartsWith("MagicTray —"))
                    continue;

                if (line.StartsWith("Примечание:") || line.StartsWith("Note:") || line.StartsWith("说明："))
                {
                    AppendStyled("\n" + line + "\n", colMuted, ThemePalette.SmallFont);
                    continue;
                }

                int nextSection = currentSection;
                if (line.StartsWith("Модель:") || line.StartsWith("Model:") || line.StartsWith("型号：")
                    || line.StartsWith("Процессор:") || line.StartsWith("CPU:") || line.StartsWith("处理器："))
                    nextSection = 0;
                else if (line.StartsWith("Диск:") || line.StartsWith("Disk:") || line.StartsWith("硬盘：")
                    || line.StartsWith("SSD/") || line.StartsWith("Storage:") || line.StartsWith("Ошибки устройств:") || line.StartsWith("Device errors:") || line.StartsWith("设备错误数："))
                    nextSection = 1;
                else if (line.StartsWith("Проверка экрана:") || line.StartsWith("Screen test:") || line.StartsWith("屏幕检测："))
                    nextSection = 2;
                else if (line.StartsWith("Тест охлаждения") || line.StartsWith("Cooling test") || line.StartsWith("散热测试"))
                    nextSection = 3;
                else if (line.StartsWith("Осмотр корпуса:") || line.StartsWith("Physical inspection:") || line.StartsWith("外观与接口检查："))
                    nextSection = 4;

                if (nextSection != currentSection && nextSection >= 0)
                {
                    currentSection = nextSection;
                    string secTitle = currentSection switch
                    {
                        0 => L.T("Оборудование и система", "Hardware & System", "硬件与系统"),
                        1 => L.T("Накопители и устройства", "Storage & Devices", "硬盘与设备"),
                        2 => L.T("Экран, ввод и мультимедиа", "Display, Input & Media", "屏幕、输入与影音"),
                        3 => L.T("Бенчмарк и охлаждение", "Benchmark & Cooling", "基准与散热"),
                        _ => L.T("Осмотр корпуса и эталон", "Chassis Inspection & Baseline", "外观检查与基准")
                    };
                    AppendSection(secTitle);
                }

                int colon = line.IndexOf(':');
                int zhColon = line.IndexOf('：');
                int sep = (colon > 0 && (zhColon < 0 || colon < zhColon)) ? colon : zhColon;
                if (sep > 0 && sep < 44)
                {
                    string key = line[..(sep + 1)];
                    string val = line[(sep + 1)..];
                    AppendStyled("  " + key, colFg, ThemePalette.SmallBoldFont);
                    AppendStyled(val + "\n", ClassifyValueColor(line), ThemePalette.SmallFont);
                }
                else
                {
                    AppendStyled("  " + line + "\n", ClassifyValueColor(line), ThemePalette.SmallFont);
                }
            }

            rtbReport.SelectionStart = 0;
            rtbReport.SelectionLength = 0;
        }
        PopulateColoredReport();

        var inspPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        void RefreshReport() => PopulateColoredReport();
        CheckBox MakeInspBox(string label, bool initial, Action<bool> set)
        {
            var cb = new CheckBox
            {
                Text = label,
                Checked = initial,
                AutoSize = true,
                Font = ThemePalette.SmallFont,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 10, 2)
            };
            cb.CheckedChanged += (_, _) =>
            {
                set(cb.Checked);
                RefreshReport();
            };
            return cb;
        }
        inspPanel.Controls.AddRange([
            MakeInspBox(L.T("Корпус без сколов", "Chassis undamaged", "机身无磕碰"), _state.PhysicalInspection.ChassisClean, v => _state.PhysicalInspection.ChassisClean = v),
            MakeInspBox(L.T("Петли экрана в норме", "Hinges solid", "转轴阻尼正常"), _state.PhysicalInspection.HingesOk, v => _state.PhysicalInspection.HingesOk = v),
            MakeInspBox(L.T("Нет следов вскрытия/залития", "No tamper/liquid signs", "无拆修/进液痕迹"), _state.PhysicalInspection.NoTamperOrLiquid, v => _state.PhysicalInspection.NoTamperOrLiquid = v),
            MakeInspBox(L.T("Порты USB/Type-C/HDMI исправны", "USB/Type-C/HDMI ports OK", "USB/Type-C/HDMI 接口正常"), _state.PhysicalInspection.PortsWorking, v => _state.PhysicalInspection.PortsWorking = v),
            MakeInspBox(L.T("Оригинальный блок питания", "Original charger", "原装电源适配器"), _state.PhysicalInspection.OriginalCharger, v => _state.PhysicalInspection.OriginalCharger = v)
        ]);
        flow.Controls.Add(inspPanel);
        _lblUsbDetector = MakeBody(FormatUsbDetectorText(isRemovedNotice: false), _state.UsbDetectionsCount > 0 ? "accent" : "muted");
        SetTip(_lblUsbDetector, L.T("Слушает подключения и отключения USB-устройств, пока открыто окно мастера (без сохранения серийных номеров).", "Listens for USB arrivals/removals while this wizard is open (no serial numbers logged).", "向导打开期间实时监听 USB 插拔事件（不记录序列号）。"));
        flow.Controls.Add(_lblUsbDetector);
        flow.Controls.Add(rtbReport);

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(GetInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };

        var btnHtml = new Button { Text = L.T("Сохранить HTML (+график)…", "Save HTML (+chart)…", "保存 HTML（含图表）…"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4) };
        var btnPng = new Button { Text = L.T("Сохранить PNG…", "Save PNG…", "保存 PNG…"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4) };
        var btnCopy = new Button { Text = L.T("Скопировать текст", "Copy text", "复制文本"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4) };
        var btnUsb = new Button { Text = L.T("Портативная на флешку…", "Portable USB copy…", "写入 U 盘便携版…"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4) };
        var repLbElig = LaptopCheckupService.EvaluateLeaderboardEligibility(_state);
        var btnSubmitLb = new Button
        {
            Name = "btnReportSubmitLeaderboard",
            Text = L.T("🏆 В таблицу ноутбуков (GitHub)…", "🏆 Submit to Leaderboard (GitHub)…", "🏆 提交至笔记本榜单 (GitHub)…"),
            Enabled = repLbElig.CanSubmit,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        SetTip(btnHtml, L.T("Сохранить HTML-отчёт с графиком (без личных данных).", "Save offline HTML report with chart (no personal data).", "保存含图表的脱敏 HTML 报告。"));
        SetTip(btnPng, L.T("Сохранить компактную PNG-карточку проверки.", "Save a compact PNG summary card.", "保存简洁的 PNG 检测卡。"));
        SetTip(btnCopy, L.T("Скопировать текстовый отчёт в буфер.", "Copy plain-text summary to clipboard.", "复制文本报告到剪贴板。"));
        SetTip(btnUsb, L.T("Создать портативную копию на флешку.", "Create an isolated portable copy on USB.", "生成隔离的 U 盘便携版。"));
        SetTip(btnSubmitLb, repLbElig.Reason ?? L.T(
            "Предпросмотр JSON для отправки в таблицу ноутбуков.",
            "Preview sanitized JSON for the laptop leaderboard.",
            "预览脱敏 JSON 并提交至榜单。"));

        btnHtml.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog
            {
                Filter = "HTML (*.html)|*.html",
                FileName = $"MagicTray-Checkup-{DateTime.Now:yyyyMMdd}.html"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                AtomicFileWriter.WriteAllTextAtomic(sfd.FileName, LaptopCheckupService.BuildHtmlReport(_state));
                _notify?.Invoke(L.T("HTML-отчёт сохранён.", "HTML report saved.", "HTML 报告已保存。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Checkup HTML report save failed", ex);
                _notify?.Invoke(L.T($"Не удалось сохранить HTML: {ex.Message}", $"Could not save HTML: {ex.Message}", $"无法保存 HTML：{ex.Message}"));
            }
        };

        btnPng.Click += (_, _) =>
        {
            using var sfd = new SaveFileDialog
            {
                Filter = "PNG (*.png)|*.png",
                FileName = $"MagicTray-Checkup-{DateTime.Now:yyyyMMdd}.png"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK)
                return;
            try
            {
                using var bmp = LaptopCheckupService.RenderReportImage(_state);
                bmp.Save(sfd.FileName, ImageFormat.Png);
                _notify?.Invoke(L.T("PNG-отчёт сохранён.", "PNG report saved.", "PNG 报告已保存。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Checkup PNG report save failed", ex);
                _notify?.Invoke(L.T($"Не удалось сохранить PNG: {ex.Message}", $"Could not save PNG: {ex.Message}", $"无法保存 PNG：{ex.Message}"));
            }
        };

        btnCopy.Click += (_, _) =>
        {
            if (ThemePalette.TrySetClipboardText(LaptopCheckupService.BuildPlainTextReport(_state)))
                _notify?.Invoke(L.T("Отчёт скопирован в буфер.", "Report copied to clipboard.", "报告已复制到剪贴板。"));
            else
                _notify?.Invoke(L.T("Не удалось скопировать отчёт: буфер обмена занят.", "Clipboard is busy — could not copy report.", "剪贴板被占用，无法复制报告。"));
        };

        btnUsb.Click += (_, _) => PortableExportService.ShowCreatePortableInteractive(this, _notify);
        btnSubmitLb.Click += (_, _) => ShowLeaderboardSubmitDialog();

        actions.Controls.AddRange([btnHtml, btnPng, btnCopy, btnUsb, btnSubmitLb]);
        flow.Controls.Add(actions);
        bool repHasIntegrityWarning = LaptopCheckupService.HasRunIntegrityWarning(_state.ThermalResult)
            || _state.ThermalSlotResults.Values.Any(LaptopCheckupService.HasRunIntegrityWarning);
        if ((!repLbElig.CanSubmit || repLbElig.IsDesktopBlocked || repHasIntegrityWarning) && !string.IsNullOrWhiteSpace(repLbElig.Reason))
        {
            var lblRepLbHint = MakeBody(repLbElig.Reason, repLbElig.IsDesktopBlocked || !repLbElig.CanSubmit ? "muted" : "warning");
            lblRepLbHint.Name = "lblReportLeaderboardHint";
            flow.Controls.Add(lblRepLbHint);
        }
    }

    internal Form BuildHistoryEntryDetailsDialogForTest(BenchmarkHistoryEntry entry, ThermalBaselineStore? baselineStore = null)
        => BuildHistoryEntryDetailsDialog(entry, baselineStore ?? new ThermalBaselineStore(), out _);

    private void ShowHistoryEntryDetailsDialog(BenchmarkHistoryEntry entry, ThermalBaselineStore baselineStore)
    {
        using var dlg = BuildHistoryEntryDetailsDialog(entry, baselineStore, out Func<bool> shouldOpenLeaderboard);
        _ = ThemePalette.ShowDialogSafe(dlg, this);
        if (shouldOpenLeaderboard() && _state.Snapshot.IsLaptop && LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(entry))
        {
            var payload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(entry, _state.Snapshot);
            using var lbDlg = BuildLeaderboardPreviewDialog(payload, _isTestMode, _notify, checkupState: null);
            lbDlg.ShowDialog(this);
        }
    }

    private Form BuildHistoryEntryDetailsDialog(BenchmarkHistoryEntry entry, ThermalBaselineStore baselineStore, out Func<bool> shouldOpenLeaderboard)
    {
        bool isBase = LaptopCheckupService.IsHistoryEntryCurrentBaseline(entry, baselineStore);
        bool canSubmit = _state.Snapshot.IsLaptop && LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(entry);

        var dlg = new Form
        {
            Name = "BenchmarkHistoryDetailsDialog",
            Text = L.T(
                $"Детали прогона — {LaptopCheckupService.FormatHistoryModeShort(entry)}",
                $"Run Details — {LaptopCheckupService.FormatHistoryModeShort(entry)}",
                $"测试详情 — {LaptopCheckupService.FormatHistoryModeShort(entry)}"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScroll = true,
            AutoSize = false
        };

        const int BaseInnerW = 540;
        const int BaseBoxH = 380;
        int innerW = ThemePalette.Scale(dlg, BaseInnerW);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(dlg, 14, 12, 14, 12),
            Margin = Padding.Empty
        };

        var rtb = new RichTextBox
        {
            Name = "rtbHistoryRunDetails",
            Tag = "keep-color",
            ReadOnly = true,
            WordWrap = true,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            Font = ThemePalette.SmallFont,
            BackColor = ThemePalette.Current.InputBackground,
            ForeColor = ThemePalette.Current.Foreground,
            Width = innerW,
            Height = ThemePalette.Scale(dlg, BaseBoxH),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 10)
        };
        ThemePalette.TrySetExplorerTheme(rtb, ThemePalette.Current.IsDark);

        var plainSummary = new System.Text.StringBuilder();
        var pal = ThemePalette.Current;

        void AddHeading(string title)
        {
            if (rtb.TextLength > 0)
            {
                rtb.SelectionStart = rtb.TextLength;
                rtb.SelectionFont = ThemePalette.SmallFont;
                rtb.AppendText("\n");
                plainSummary.AppendLine();
            }
            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionColor = pal.Accent;
            rtb.SelectionFont = ThemePalette.SmallBoldFont;
            rtb.AppendText($"▸ {title}\n");
            plainSummary.AppendLine($"=== {title} ===");
        }

        void AddRow(string key, string? val, Color? valColor = null)
        {
            if (string.IsNullOrWhiteSpace(val))
                return;
            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionColor = pal.MutedForeground;
            rtb.SelectionFont = ThemePalette.SmallBoldFont;
            rtb.AppendText($"  {key}: ");
            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionColor = valColor ?? pal.Foreground;
            rtb.SelectionFont = ThemePalette.SmallFont;
            rtb.AppendText($"{val}\n");
            plainSummary.AppendLine($"{key}: {val}");
        }

        string PairInt(int? med, int? max, string unit) => (med, max) switch
        {
            (int a, int b) => $"{a} / {b} {unit}",
            (int a, null) => $"{a} {unit}",
            (null, int b) => $"{b} {unit}",
            _ => ""
        };
        string PairDbl(double? med, double? max, string fmt, string unit)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return (med, max) switch
            {
                (double a, double b) => $"{a.ToString(fmt, inv)} / {b.ToString(fmt, inv)} {unit}",
                (double a, null) => $"{a.ToString(fmt, inv)} {unit}",
                (null, double b) => $"{b.ToString(fmt, inv)} {unit}",
                _ => ""
            };
        }

        string fullModel = !string.IsNullOrWhiteSpace(entry.SystemFamily) && !(entry.ModelHint ?? "").Contains(entry.SystemFamily, StringComparison.OrdinalIgnoreCase)
            ? $"{entry.SystemFamily} ({entry.ModelHint})"
            : (string.IsNullOrWhiteSpace(entry.ModelHint) ? _state.Snapshot.SystemModel : entry.ModelHint);
        string gpuTitleForVram = !string.IsNullOrWhiteSpace(entry.GpuAdapterName) ? entry.GpuAdapterName : _state.Snapshot.GpuSummary;
        string? dgpuVramType = entry.IsDiscreteGpu ? LaptopCheckupService.InferLaptopDgpuVramType(gpuTitleForVram) : null;
        string vramLabel = entry.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu
            ? (entry.IsDiscreteGpu
                ? (LaptopCheckupService.ConvertDedicatedVramMbToGb(entry.GpuTotalVramMb) is { } vgb
                    ? (dgpuVramType is not null ? $"{vgb} GB {dgpuVramType}" : $"{vgb} GB")
                    : "")
                : (LaptopCheckupService.ConvertDedicatedVramMbToGb(entry.GpuSharedVramMb) is { } shGb
                    ? L.T($"Общая с ОЗУ (до {shGb} ГБ)", $"Shared RAM (up to {shGb} GB)", $"共享内存（最高 {shGb} GB）")
                    : L.T("Общая с ОЗУ", "Shared RAM", "共享系统内存")))
            : "";

        AddHeading(L.T("Паспорт прогона", "Run Passport", "设备与测试信息"));
        AddRow(L.T("Дата и время", "Date & time", "日期时间"), entry.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        if (isBase)
            AddRow(L.T("Статус", "Status", "状态"), L.T("★ Текущий эталон модели", "★ Current model baseline", "★ 当前本机基准"), pal.IsDark ? Color.FromArgb(250, 204, 21) : Color.FromArgb(180, 83, 9));
        AddRow(L.T("Ноутбук", "Laptop", "笔记本"), fullModel);
        AddRow("CPU", !string.IsNullOrWhiteSpace(entry.CpuName) ? entry.CpuName : _state.Snapshot.CpuName);
        if (entry.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu)
        {
            string gpuTitle = !string.IsNullOrWhiteSpace(entry.GpuAdapterName) ? entry.GpuAdapterName : _state.Snapshot.GpuSummary;
            string gpuTypeStr = entry.IsDiscreteGpu ? "dGPU" : "iGPU";
            AddRow("GPU", $"{gpuTitle} ({gpuTypeStr}{(string.IsNullOrWhiteSpace(vramLabel) ? "" : $", {vramLabel}")})");
        }
        AddRow(L.T("ОЗУ", "RAM", "内存"), !string.IsNullOrWhiteSpace(entry.RamSummary) ? entry.RamSummary : _state.Snapshot.RamSummary);
        AddRow(L.T("Экран", "Display output", "显示输出"), LaptopCheckupService.FormatDisplayOutputLocalized(entry.DisplayOutput, compact: false));
        AddRow(L.T("Режим и версия", "Mode & version", "模式与版本"), $"{LaptopCheckupService.FormatHistoryModeShort(entry)} · {entry.PresetLabel} ({entry.DurationSeconds}s) · v{(entry.BenchVersion > 0 ? entry.BenchVersion : LaptopCheckupService.CurrentBenchVersion)}");

        AddHeading(L.T("Баллы и охлаждение", "Scores & Cooling", "评分与散热"));
        if (entry.ComboScore is > 0) AddRow("Combo Score", entry.ComboScore.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), pal.Accent);
        if (entry.CpuSingleScore is > 0) AddRow("CPU SC", entry.CpuSingleScore.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        if (entry.CpuMultiScore is > 0) AddRow("CPU MC", entry.CpuMultiScore.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        if (entry.GpuScore is > 0) AddRow("GPU Score", entry.GpuScore.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        string? detScope = entry.CoolingScope ?? entry.LoadProfile switch
        {
            ThermalLoadProfile.CpuAndGpu => entry.ComboScore is > 0 ? "split" : (entry.CoolingScore.HasValue ? "combined" : null),
            ThermalLoadProfile.GpuD3d11 => entry.CoolingScore.HasValue ? "gpu" : null,
            ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light => entry.CoolingScore.HasValue ? "cpu" : null,
            _ => null
        };
        string detScopeLbl = LaptopCheckupService.FormatCoolingScopeLabel(detScope);
        string unitWDet = L.T("Вт", "W", "W");
        double? detCombW = LaptopCheckupService.ComputeSustainedCombinedWatts(entry.IsDiscreteGpu, entry.ComboCpuAvgW, entry.ComboGpuAvgW);
        if (detScope == "combined" && (entry.CombinedCoolingScore ?? entry.CoolingScore) is { } combOnlyCs)
            AddRow(L.T("Охлаждение (CPU + GPU)", "Cooling (CPU + GPU)", "双烤散热 (CPU + GPU)"), $"{combOnlyCs}/100");
        else if (entry.CoolingScore is { } cs)
            AddRow(L.T("Охлаждение", "Cooling", "散热评分"), string.IsNullOrWhiteSpace(detScopeLbl) ? $"{cs}/100" : $"{cs}/100 ({detScopeLbl})");
        if (detCombW is >= 1.0)
        {
            string wBreakdown = entry.IsDiscreteGpu && entry.ComboCpuAvgW is >= 1.0 && entry.ComboGpuAvgW is >= 1.0
                ? $" (CPU {entry.ComboCpuAvgW.Value:0.0} + GPU {entry.ComboGpuAvgW.Value:0.0} {unitWDet})"
                : (!entry.IsDiscreteGpu ? L.T(" (общий пакет SoC/APU)", " (total SoC/APU package)", "（整片 SoC/APU 功耗）") : "");
            AddRow(L.T("Стабильный теплопакет (CPU + GPU)", "Sustained thermal budget (CPU + GPU)", "持续双烤功耗 (CPU + GPU)"), $"⚡ {detCombW.Value:0} {unitWDet}{wBreakdown}", pal.Accent);
        }
        if (entry.CpuStabilityPercent is { } cStab) AddRow(L.T("Стабильность CPU", "CPU stability", "CPU 稳定性"), $"{cStab:0.0}%");
        if (entry.GpuStabilityPercent is { } gStab) AddRow(L.T("Стабильность GPU", "GPU stability", "GPU 稳定性"), $"{gStab:0.0}%");
        if (entry.CoolDownCpuC is > 0 || entry.CoolDownGpuC is > 0)
        {
            string cdC = entry.CoolDownCpuC is > 0 ? $"−{entry.CoolDownCpuC.Value} °C" : "—";
            string cdG = entry.CoolDownGpuC is > 0 ? $"−{entry.CoolDownGpuC.Value} °C" : "—";
            AddRow(L.T("Остывание (CPU / GPU)", "Cool-down (CPU / GPU)", "降温 (CPU / GPU)"), $"{cdC} / {cdG}");
        }
        else if (entry.CoolDownDropC is > 0)
            AddRow(L.T("Остывание (20 с)", "Cool-down (20s)", "降温 (20秒)"), $"−{entry.CoolDownDropC.Value} °C");
        if (entry.Fan1MaxRpm is > 0 || entry.Fan2MaxRpm is > 0)
        {
            string rpmText = $"{entry.Fan1MaxRpm?.ToString() ?? "—"} / {entry.Fan2MaxRpm?.ToString() ?? "—"} RPM"
                + (entry.FanPwmMaxPct.HasValue ? $" ({entry.FanPwmMaxPct.Value}%)" : "");
            AddRow(L.T("Кулеры (макс.)", "Fans (max)", "风扇峰值"), rpmText);
        }
        else if (entry.FanMaxRpm is > 0)
            AddRow(L.T("Кулеры (макс.)", "Fans (max)", "风扇峰值"), $"{entry.FanMaxRpm.Value} RPM");
        if (entry.ComboCpuMedianC.HasValue || entry.ComboGpuMedianC.HasValue || detCombW.HasValue || entry.ComboStabilityPct.HasValue)
        {
            var cParts = new List<string>(4);
            if (entry.ComboCpuMedianC.HasValue || entry.ComboGpuMedianC.HasValue)
                cParts.Add($"CPU {entry.ComboCpuMedianC?.ToString() ?? "—"}°C / GPU {entry.ComboGpuMedianC?.ToString() ?? "—"}°C");
            if (detCombW is >= 1.0)
            {
                cParts.Add(entry.IsDiscreteGpu && entry.ComboCpuAvgW is >= 1.0 && entry.ComboGpuAvgW is >= 1.0
                    ? $"⚡ {detCombW.Value:0} {unitWDet} ({entry.ComboCpuAvgW.Value:0.0} + {entry.ComboGpuAvgW.Value:0.0})"
                    : $"⚡ {detCombW.Value:0} {unitWDet}");
            }
            if (entry.ComboStabilityPct.HasValue)
                cParts.Add($"{entry.ComboStabilityPct.Value:0.0}%");
            if (entry.ComboCoolDownC is > 0)
                cParts.Add($"−{entry.ComboCoolDownC.Value} °C");
            if (cParts.Count > 0)
                AddRow(L.T("Совместный этап CPU + GPU", "Simultaneous CPU + GPU", "双烤 CPU + GPU"), string.Join(" · ", cParts));
        }

        AddHeading(L.T("Показатели чипов (мед / макс)", "Chip Telemetry (med / max)", "芯片遥测（中位 / 峰值）"));
        if (entry.LoadProfile != ThermalLoadProfile.GpuD3d11)
        {
            AddRow(L.T("Температура CPU", "CPU Temp", "CPU 温度"), PairInt(entry.SustainedCpuTempC, entry.PeakCpuTempC, "°C") + (entry.InitialCpuTempC.HasValue ? L.T($" (старт {entry.InitialCpuTempC}°C)", $" (start {entry.InitialCpuTempC}°C)", $"（起始 {entry.InitialCpuTempC}°C）") : ""));
            AddRow(L.T("Мощность CPU", "CPU Power", "CPU 功耗"), PairDbl(entry.SustainedCpuWatts, entry.PeakCpuWatts, "0.0", "W"));
            AddRow(L.T("Частота CPU", "CPU Clock", "CPU 频率"), PairDbl(entry.SustainedCpuGhz, entry.PeakCpuGhz, "0.00", "GHz"));
            double? cpuEffDet = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(entry.CpuMultiScore, entry.SustainedCpuWatts);
            if (cpuEffDet.HasValue)
                AddRow(L.T("Эффективность CPU", "CPU Efficiency", "CPU 能效"), $"{LaptopCheckupService.FormatEfficiencyPtsPerWatt(cpuEffDet)} ({L.T("больше — лучше", "higher is better", "越高越好")})");
        }
        if (entry.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu)
        {
            AddRow(L.T("Температура GPU", "GPU Temp", "GPU 温度"), PairInt(entry.AvgGpuTempC, entry.PeakGpuTempC, "°C") + (entry.InitialGpuTempC.HasValue ? L.T($" (старт {entry.InitialGpuTempC}°C)", $" (start {entry.InitialGpuTempC}°C)", $"（起始 {entry.InitialGpuTempC}°C）") : ""));
            string gpuPowerVal = PairDbl(entry.AvgGpuWatts, entry.PeakGpuWatts, "0.0", "W")
                + (entry.GpuPowerLimitWatts is > 0 ? $" (TGP {entry.GpuPowerLimitWatts.Value:0} W)" : "")
                + (!entry.IsDiscreteGpu && entry.GpuPackageWatts is > 0 && (!entry.AvgGpuWatts.HasValue || Math.Abs(entry.GpuPackageWatts.Value - entry.AvgGpuWatts.Value) >= 1.0)
                    ? L.T($" · чип целиком {entry.GpuPackageWatts.Value:0.0} W", $" · package {entry.GpuPackageWatts.Value:0.0} W", $" · 整片 {entry.GpuPackageWatts.Value:0.0} W")
                    : "");
            AddRow(L.T("Мощность GPU", "GPU Power", "GPU 功耗"), gpuPowerVal);
            AddRow(L.T("Частота GPU", "GPU Clock", "GPU 频率"), PairInt(entry.MedianGpuClockMhz, entry.PeakGpuClockMhz, "MHz"));
            double? effGpuW = LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(entry.IsDiscreteGpu, entry.AvgGpuWatts, entry.GpuPackageWatts);
            double? gpuEffDet = LaptopCheckupService.ComputeEfficiencyPtsPerWatt(entry.GpuScore, effGpuW);
            if (gpuEffDet.HasValue)
                AddRow(L.T("Эффективность GPU", "GPU Efficiency", "GPU 能效"), $"{LaptopCheckupService.FormatEfficiencyPtsPerWatt(gpuEffDet)} ({L.T(entry.IsDiscreteGpu ? "больше — лучше, TGP" : "больше — лучше, мощность чипа", entry.IsDiscreteGpu ? "higher is better, TGP" : "higher is better, SoC package", entry.IsDiscreteGpu ? "越高越好，TGP" : "越高越好，整片功耗")})");
            if (entry.VramAllocatedMb > 0)
                AddRow(L.T("Проверка VRAM", "VRAM Stress Test", "显存校验"), entry.VramErrorCount == 0 ? $"{entry.VramAllocatedMb} MB (OK)" : $"{entry.VramAllocatedMb} MB ({entry.VramErrorCount} err)");
        }
        if (!string.IsNullOrWhiteSpace(entry.OnboardDgpu) && !entry.IsDiscreteGpu)
        {
            string dState = entry.OnboardDgpuState == "disabled"
                ? L.T("отключена в тесте", "disabled during test", "测试时已禁用")
                : L.T("не участвовала в тесте", "idle during test", "未参与测试");
            AddRow(L.T("Дискретная GPU на борту", "Onboard dGPU", "板载独立显卡"), $"{entry.OnboardDgpu} ({dState})");
        }

        AddHeading(L.T("Условия прогона", "Run Conditions", "测试条件"));
        AddRow(L.T("Питание", "Power source", "供电"), LaptopCheckupService.FormatPowerSourceForReport(entry.OnAcPower, entry.BatteryDropPct, entry.BatteryDropWh, entry.ChargerPowerNote));
        AddRow(L.T("Режим BIOS", "BIOS mode", "BIOS 模式"), LaptopCheckupService.FormatPowerModeLabel(entry.PowerModeLabel));
        AddRow(L.T("Схема Windows", "Windows power plan", "Windows 电源计划"), entry.PowerPlanName);
        if (LaptopCheckupService.FormatIgpuPowerModeLocalized(entry.IgpuPowerMode) is { } igpuDetMode)
            AddRow(L.T("Режим iGPU", "iGPU power mode", "核显电源模式"), igpuDetMode);
        if (entry.LoadProfile != ThermalLoadProfile.GpuD3d11)
        {
            string cpuLim = LaptopCheckupService.FormatCpuLimitsShort(entry.CpuTurboBoostMode, entry.CpuMaxFreqMhz, entry.CpuMaxThrottlePercent, entry.CpuEppPercent, includeTurboMode: true);
            AddRow(L.T("Настройки CPU", "CPU tuning", "CPU 设置"), string.IsNullOrWhiteSpace(cpuLim) ? L.T("Сток (без лимитов)", "Stock (uncapped)", "默认（无限制）") : cpuLim);
        }
        if (entry.LoadProfile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu)
        {
            AddRow(L.T("Тюнинг GPU", "GPU tuning", "GPU 调节"), LaptopCheckupService.FormatGpuTuningShort(entry.GpuOcEnabled, entry.GpuCoreOffsetMhz, entry.GpuMemOffsetMhz, entry.GpuClockLimitMhz));
            AddRow(L.T("Драйвер GPU", "GPU driver", "显卡驱动"), entry.GpuDriverVersion);
        }
        AddRow(L.T("Заметка", "Note", "备注"), entry.Note);

        var extPassport = entry.ExtendedPassport ?? _state.Snapshot.ExtendedPassport;
        var extRows = new List<(string Key, string Val)>();
        if (extPassport is not null)
        {
            void AddExt(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) extRows.Add((k, v)); }
            AddExt(L.T("Ядра / потоки CPU", "CPU Cores / Threads", "CPU 核心 / 线程"), extPassport.CpuTopology);
            AddExt(L.T("Слоты / форм-фактор ОЗУ", "RAM Form Factor", "内存形态 / 插槽"), extPassport.RamFormFactor);
            AddExt(L.T("Накопители (ПЗУ)", "Storage (SSD)", "存储 (SSD)"), extPassport.StorageSummary);
            AddExt(L.T("Матрица (EDID / HDR)", "Panel (EDID / HDR)", "面板 (EDID / HDR)"), extPassport.PanelInfo);
            AddExt(L.T("Поддерживаемые Гц", "Supported Refresh Rates", "支持刷新率"), extPassport.SupportedRefreshRates);
            AddExt(L.T("Версия BIOS", "BIOS Version", "BIOS 版本"), extPassport.BiosVersion);
            if (extPassport.BatteryDesignWh is > 0)
                AddExt(L.T("Ёмкость АКБ (паспорт)", "Battery Design Capacity", "电池设计容量"), $"{extPassport.BatteryDesignWh.Value} Wh");
            AddExt(L.T("Wi-Fi модуль", "Wi-Fi Adapter", "Wi-Fi 网卡"), extPassport.WifiAdapter);
            if (extPassport.VbsHvci is "On" or "Off")
                AddExt(L.T("Целостность памяти (VBS)", "Memory Integrity (VBS/HVCI)", "内存完整性 (VBS/HVCI)"),
                    extPassport.VbsHvci == "On" ? L.T("Вкл", "On", "开启") : L.T("Выкл", "Off", "关闭"));
        }

        int baseSummaryLength = rtb.TextLength;
        int basePlainLength = plainSummary.Length;
        bool extExpanded = false;

        rtb.SelectionStart = 0;
        rtb.SelectionLength = 0;

        Button? btnSpoilerExt = null;
        if (extRows.Count > 0)
        {
            btnSpoilerExt = new Button
            {
                Name = "btnHistoryDetailsSpoilerHardware",
                Text = L.T("▸ Полный паспорт железа и системы", "▸ Full hardware & system passport", "▸ 完整硬件与系统规格"),
                Font = ThemePalette.SmallBoldFont,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            };
            btnSpoilerExt.Click += (_, _) =>
            {
                extExpanded = !extExpanded;
                if (extExpanded)
                {
                    btnSpoilerExt.Text = L.T("▾ Скрыть паспорт железа и системы", "▾ Hide hardware & system passport", "▾ 收起硬件与系统规格");
                    AddHeading(L.T("Полный паспорт железа и системы", "Full Hardware & System Passport", "完整硬件与系统规格"));
                    foreach (var (k, v) in extRows)
                        AddRow(k, v);
                    rtb.SelectionStart = baseSummaryLength;
                    rtb.ScrollToCaret();
                }
                else
                {
                    btnSpoilerExt.Text = L.T("▸ Полный паспорт железа и системы", "▸ Full hardware & system passport", "▸ 完整硬件与系统规格");
                    rtb.ReadOnly = false;
                    rtb.Select(baseSummaryLength, Math.Max(0, rtb.TextLength - baseSummaryLength));
                    rtb.SelectedText = "";
                    rtb.ReadOnly = true;
                    if (plainSummary.Length > basePlainLength)
                        plainSummary.Length = basePlainLength;
                    rtb.SelectionStart = 0;
                    rtb.ScrollToCaret();
                }
            };
        }

        var btnBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Margin = Padding.Empty
        };

        bool openLeaderboardAfter = false;
        var btnSubmit = new Button
        {
            Text = L.T("🏆 В онлайн-таблицу…", "🏆 Submit to Leaderboard…", "🏆 提交到榜单…"),
            Tag = "primary",
            Enabled = canSubmit,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 2)
        };
        btnSubmit.Click += (_, _) =>
        {
            openLeaderboardAfter = true;
            dlg.Close();
        };

        var btnCopy = new Button
        {
            Text = L.T("📋 Копировать", "📋 Copy", "📋 复制"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 2)
        };
        btnCopy.Click += (_, _) =>
        {
            if (ThemePalette.TrySetClipboardText(plainSummary.ToString()))
                _notify?.Invoke(L.T("Детали прогона скопированы в буфер.", "Run details copied to clipboard.", "测试详情已复制到剪贴板。"));
        };

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
            Margin = Padding.Empty
        };
        btnBar.Controls.AddRange([btnSubmit, btnCopy, btnClose]);

        root.Controls.Add(rtb);
        if (btnSpoilerExt is not null)
            root.Controls.Add(btnSpoilerExt);
        root.Controls.Add(btnBar);
        dlg.Controls.Add(root);
        dlg.CancelButton = btnClose;

        ThemePalette.Apply(dlg);
        dlg.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
        };
        dlg.DpiChanged += (_, _) =>
        {
            int w = ThemePalette.Scale(dlg, BaseInnerW);
            rtb.Width = w;
            rtb.Height = ThemePalette.Scale(dlg, BaseBoxH);
            btnBar.MaximumSize = new Size(w, 0);
            ThemePalette.Apply(dlg);
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
        };

        shouldOpenLeaderboard = () => openLeaderboardAfter && canSubmit;
        return dlg;
    }

    private void ShowLeaderboardSubmitDialog()
    {
        var elig = LaptopCheckupService.EvaluateLeaderboardEligibility(_state);
        if (!elig.CanSubmit)
            return;

        var payload = LaptopCheckupService.BuildLeaderboardPayload(_state);
        using var dlg = BuildLeaderboardPreviewDialog(payload, _isTestMode, _notify, checkupState: _state);
        dlg.ShowDialog(this);
    }

    internal static Form BuildLeaderboardPreviewDialogForTest(string? hmacKeyOverride = null, bool withCombinedAndUpdateWarn = false)
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var state = new LaptopCheckupState(snap);
        var cpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            CpuSingleScore = 1580,
            CpuMultiScore = 14200,
            CpuScore = 11045,
            PeakCpuTempC = 79,
            CoolingScore = 88
        };
        var gpuRun = cpuRun with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuTargetIsDiscrete = true,
            GpuScore = 1480,
            PeakGpuTempC = 76,
            GpuPowerLimitWatts = 115.0,
            AvgGpuWatts = 104.2,
            VramAllocatedMb = 4096,
            VramErrorCount = 0,
            GpuRenderWidth = 2560,
            GpuRenderHeight = 1440
        };
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        if (withCombinedAndUpdateWarn)
        {
            var combRun = gpuRun with
            {
                LoadProfile = ThermalLoadProfile.CpuAndGpu,
                CoolingScore = 79,
                SustainedCpuWatts = 40.0,
                AvgGpuWatts = 95.0,
                PeakCpuTempC = 93,
                PeakGpuTempC = 82
            };
            state.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = combRun;
            state.ThermalResult = combRun;
        }
        else
        {
            state.ThermalResult = gpuRun;
        }
        var payload = LaptopCheckupService.BuildLeaderboardPayload(state, hmacKeyOverride: hmacKeyOverride);
        return BuildLeaderboardPreviewDialog(payload, isTestMode: !withCombinedAndUpdateWarn, notify: null, hmacKeyOverride: hmacKeyOverride, checkupState: state);
    }

    private static Form BuildLeaderboardPreviewDialog(
        LeaderboardSubmissionPayload payload,
        bool isTestMode,
        Action<string>? notify,
        string? hmacKeyOverride = null,
        LaptopCheckupState? checkupState = null)
    {
        LeaderboardSubmissionPayload currentPayload = payload;
        string currentJson = LaptopCheckupService.SerializeLeaderboardJson(currentPayload);
        string compatDiagnostics = LaptopCheckupService.BuildLeaderboardCompatibilityDiagnostics(checkupState, currentPayload);

        var dlg = new Form
        {
            Name = "LeaderboardPreviewDialog",
            Text = L.T(
                "Отправка результата в таблицу ноутбуков (GitHub)",
                "Submit Result to Laptop Leaderboard (GitHub)",
                "提交结果至笔记本性能榜 (GitHub)"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoScroll = false,
            AutoSize = false
        };

        const int BaseInnerWidth = 588;
        const int BaseJsonHeight = 148;
        int innerW = ThemePalette.Scale(dlg, BaseInnerWidth);
        int cardPadH = ThemePalette.Scale(dlg, 10);
        int cardInnerW = Math.Max(ThemePalette.Scale(dlg, 280), innerW - cardPadH * 2 - ThemePalette.Scale(dlg, 4));

        var root = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardRoot",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(dlg, 12, 9, 12, 9),
            Margin = Padding.Empty
        };

        bool isDark = ThemePalette.Current.IsDark;
        Color cCombo = isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199);
        Color cCpu = isDark ? Color.FromArgb(34, 211, 238) : Color.FromArgb(14, 116, 144);
        Color cGpu = payload.GpuType == "dGPU"
            ? (isDark ? Color.FromArgb(192, 132, 252) : Color.FromArgb(126, 34, 206))
            : (isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9));
        Color cGood = isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(21, 128, 61);
        Color cWarn = isDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(180, 83, 9);
        Color cBad = isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(220, 38, 38);
        Color cMuted = ThemePalette.Current.MutedForeground;

        // Gentle warning if a newer MagicTray version is already known (leaderboard may require latest version).
        FlowLayoutPanel? updWarnCard = null;
        Label? lblUpdWarn = null;
        if (!isTestMode && ApplicationUpdateWatcher.Available is { } pendingUpd)
        {
            updWarnCard = new FlowLayoutPanel
            {
                Name = "pnlLeaderboardUpdateWarn",
                Tag = "keep-color",
                BackColor = isDark ? Color.FromArgb(46, 38, 18) : Color.FromArgb(254, 249, 195),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(innerW, 0),
                MaximumSize = new Size(innerW, 0),
                Padding = ThemePalette.ScalePadding(dlg, 10, 6, 10, 6),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
            };
            lblUpdWarn = new Label
            {
                Text = L.T(
                    $"⚠ Доступна MagicTray v{pendingUpd.Version.ToString(3)}: онлайн-таблица может отклонить результат со старой версии. Рекомендуем сначала обновиться в «Обновления и драйверы».",
                    $"⚠ MagicTray v{pendingUpd.Version.ToString(3)} is available: the Online Leaderboard may reject submissions from older versions. Update first via Updates & Drivers.",
                    $"⚠ MagicTray v{pendingUpd.Version.ToString(3)} 已发布：在线榜单可能会拒收旧版本成绩，建议先在“更新与驱动”中升级。"),
                Font = ThemePalette.SmallBoldFont,
                Tag = "keep-color",
                ForeColor = isDark ? Color.FromArgb(253, 224, 71) : Color.FromArgb(133, 77, 14),
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = Padding.Empty
            };
            updWarnCard.Controls.Add(lblUpdWarn);
            root.Controls.Add(updWarnCard);
        }

        // 1. Hero Run Preview Card (clean rounded summary of what is actually submitted)
        var previewCard = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardPreviewCard",
            Tag = "deck-card",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(innerW, 0),
            MaximumSize = new Size(innerW, 0),
            Padding = ThemePalette.ScalePadding(dlg, 10, 7, 10, 7),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        };

        var lblPreviewTitle = new Label
        {
            Name = "lblLeaderboardPreviewTitle",
            Text = string.IsNullOrWhiteSpace(payload.LaptopModel) ? "Windows Laptop" : payload.LaptopModel,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 2)
        };

        string hwLine = string.Join(" · ", new[]
        {
            payload.Cpu,
            !string.IsNullOrWhiteSpace(payload.Gpu) ? $"{payload.Gpu} ({payload.GpuType})" : null,
            payload.RamGb > 0 ? $"{payload.RamGb} GB" : null
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var lblPreviewHw = new Label
        {
            Name = "lblLeaderboardPreviewHw",
            Text = hwLine,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
        };

        var scoresStrip = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardPreviewScores",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 3)
        };

        void AddScorePill(string caption, string val, Color accentColor)
        {
            var pill = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Tag = "keep-color",
                BackColor = isDark ? Color.FromArgb(30, 36, 48) : Color.FromArgb(241, 245, 249),
                Padding = ThemePalette.ScalePadding(dlg, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 3)
            };
            pill.Controls.Add(new Label
            {
                Text = caption,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                Margin = Padding.Empty
            });
            pill.Controls.Add(new Label
            {
                Text = val,
                Font = ThemePalette.BoldFont,
                Tag = "keep-color",
                ForeColor = accentColor,
                AutoSize = true,
                Margin = Padding.Empty
            });
            scoresStrip.Controls.Add(pill);
        }

        var curCult = System.Globalization.CultureInfo.CurrentCulture;
        if (payload.ComboScore is > 0)
            AddScorePill("Combo", payload.ComboScore.Value.ToString("N0", curCult), cCombo);
        if (payload.CpuMultiScore is > 0)
            AddScorePill("CPU MC", payload.CpuMultiScore.Value.ToString("N0", curCult), cCpu);
        if (payload.CpuSingleScore is > 0)
            AddScorePill("CPU 1C", payload.CpuSingleScore.Value.ToString("N0", curCult), cCpu);
        if (payload.GpuScore is > 0)
            AddScorePill(payload.GpuType == "dGPU" ? "dGPU" : "iGPU", payload.GpuScore.Value.ToString("N0", curCult), cGpu);
        Color CoolingColor(int sc) => sc >= 80 ? cGood : sc >= 60 ? cWarn : cBad;
        double? prevSustainedW = LaptopCheckupService.ComputeSustainedCombinedWatts(
            payload.GpuType == "dGPU",
            payload.ComboCpuAvgW,
            payload.ComboGpuAvgW);
        string prevUnitW = L.T("Вт", "W", "W");
        if (payload.CoolingScope == "split" && payload.CoolingScore is { } csSplit)
        {
            AddScorePill(L.T("Охлаждение (CPU → GPU)", "Cooling (CPU → GPU)", "散热 (CPU → GPU)"), $"{csSplit}/100", CoolingColor(csSplit));
            if (prevSustainedW is >= 1.0)
                AddScorePill(L.T("Теплопакет", "Thermal", "双烤功耗"), $"⚡ {prevSustainedW.Value:0} {prevUnitW}", cCombo);
        }
        else if (payload.CoolingScope == "combined" && (payload.CombinedCoolingScore ?? payload.CoolingScore) is { } csCombOnly)
        {
            AddScorePill(L.T("Охлаждение (CPU + GPU)", "Cooling (CPU + GPU)", "散热 (CPU + GPU)"), $"{csCombOnly}/100", CoolingColor(csCombOnly));
            if (prevSustainedW is >= 1.0)
                AddScorePill(L.T("Теплопакет", "Thermal", "双烤功耗"), $"⚡ {prevSustainedW.Value:0} {prevUnitW}", cCombo);
        }
        else if (payload.CoolingScope is "cpu" or "gpu" && payload.CoolingScore is { } csPartial)
        {
            string scopeTxt = LaptopCheckupService.FormatCoolingScopeLabel(payload.CoolingScope);
            AddScorePill(L.T($"Охлаждение ({scopeTxt})", $"Cooling ({scopeTxt})", $"散热 ({scopeTxt})"), $"{csPartial}/100", cMuted);
        }
        else if (payload.CoolingScore is { } cs)
        {
            AddScorePill(L.T("Охлаждение", "Cooling", "散热"), $"{cs}/100", CoolingColor(cs));
        }

        string condPreview = string.Join(" · ", new[]
        {
            payload.PowerSource == "Battery" ? L.T("🔋 АКБ", "🔋 Battery", "🔋 电池") : L.T("⚡ Сеть AC", "⚡ AC Power", "⚡ 交流电"),
            payload.BiosMode,
            payload.Preset,
            $"v{payload.BenchVersion}",
            payload.OcEnabled ? "OC" : L.T("Сток", "Stock", "默认")
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var lblPreviewCond = new Label
        {
            Name = "lblLeaderboardPreviewCond",
            Text = condPreview,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
        };

        var lblIntro = new Label
        {
            Name = "lblLeaderboardIntro",
            Text = L.T(
                "✓ Обезличенно (без серийников и путей). Нужен бесплатный аккаунт GitHub (защита от подделок).\n1. Нажмите кнопку ниже → JSON скопируется и откроется GitHub.  2. Войдите, нажмите Ctrl+V в «Payload» → Create.",
                "✓ Anonymized (no serials or paths). Free GitHub account required (anti-cheat protection).\n1. Click below → JSON copies & GitHub opens.  2. Sign in, press Ctrl+V in \"Payload\" → Create.",
                "✓ 脱敏数据（无序列号或路径），需免费 GitHub 账号以防刷榜。\n1. 点击下方复制 JSON 并打开 GitHub。  2. 登录后在 “Payload” 框按 Ctrl+V → Create。"),
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Font = ThemePalette.SmallFont,
            Tag = "keep-color",
            ForeColor = cGood,
            Margin = Padding.Empty
        };

        previewCard.Controls.AddRange([lblPreviewTitle, lblPreviewHw, scoresStrip, lblPreviewCond, lblIntro]);

        // 2. Tags & Maintenance Card
        var tagsPanel = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardTags",
            Tag = "deck-card",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(innerW, 0),
            MaximumSize = new Size(innerW, 0),
            Padding = ThemePalette.ScalePadding(dlg, 10, 6, 10, 6),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        };

        var lblTagsHeader = new Label
        {
            Name = "lblLeaderboardTagsHeader",
            Text = L.T(
                "Состояние, обслуживание и модификации (необязательно)",
                "Laptop condition, maintenance & mods (optional)",
                "笔记本状态、维护与改装标签（可选）"),
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Font = ThemePalette.SmallBoldFont,
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 5)
        };

        int tagColW = Math.Max(ThemePalette.Scale(dlg, 150), (cardInnerW - ThemePalette.Scale(dlg, 12)) / 2);
        var tblTagsGrid = new TableLayoutPanel
        {
            Name = "tblLeaderboardTagsGrid",
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Width = cardInnerW,
            Margin = Padding.Empty
        };
        tblTagsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tblTagsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        CheckBox MakeTagCheck(string name, string tagCode, string text) => new()
        {
            Name = name,
            Text = text,
            Tag = tagCode,
            AutoSize = true,
            MaximumSize = new Size(tagColW, 0),
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(dlg, 2, 2, 4, 2)
        };

        var chkBrandNew = MakeTagCheck(
            "chkLeaderboardTagBrandNew",
            "brand_new",
            L.T("Новый ноутбук", "Brand new laptop", "全新笔记本"));
        var chkDustCleaned = MakeTagCheck(
            "chkLeaderboardTagDustCleaned",
            "dust_cleaned",
            L.T("После чистки от пыли", "Dust cleaned", "刚清灰"));
        var chkRepaste = MakeTagCheck(
            "chkLeaderboardTagRepasteCpu",
            "repaste_cpu",
            L.T("Замена термопасты / PTM7950", "Repasted / PTM7950", "已更换硅脂 / 相变片"));
        var chkUnserviced = MakeTagCheck(
            "chkLeaderboardTagUnserviced",
            "stock_unserviced",
            L.T("Давно не обслуживался", "Long unserviced (stock)", "长期未清灰换脂"));
        var chkUndervolt = MakeTagCheck(
            "chkLeaderboardTagUndervolt",
            "undervolt",
            L.T("Андервольт CPU / GPU", "CPU / GPU undervolt", "CPU / GPU 降压"));
        var chkPowerLimits = MakeTagCheck(
            "chkLeaderboardTagCustomPowerLimits",
            "custom_power_limits",
            L.T("Лимиты TDP / PL (BIOS / XTU)", "Custom TDP / PL limits", "自定义功耗墙 (TDP / PL)"));
        var chkCoolingPad = MakeTagCheck(
            "chkLeaderboardTagCoolingPad",
            "cooling_pad",
            L.T("Охлаждающая подставка", "Cooling pad", "散热底座"));
        var chkThermalMod = MakeTagCheck(
            "chkLeaderboardTagThermalMod",
            "thermal_mod",
            L.T("Жидкий металл / мод охлаждения", "Liquid metal / cooling mod", "液金 / 散热改装"));

        CheckBox[] tagChecks =
        [
            chkBrandNew, chkDustCleaned,
            chkRepaste, chkUnserviced,
            chkUndervolt, chkPowerLimits,
            chkCoolingPad, chkThermalMod
        ];
        for (int ti = 0; ti < tagChecks.Length; ti++)
            tblTagsGrid.Controls.Add(tagChecks[ti], ti % 2, ti / 2);

        var ageRow = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardAgeRow",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 6, 0, 1)
        };
        var lblAge = new Label
        {
            Name = "lblLeaderboardAge",
            Text = L.T("В пользовании:", "Time in use:", "使用年限："),
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(dlg, 2, 4, 6, 0)
        };
        (string Tag, string Label)[] ageChoices =
        [
            ("", L.T("Не указывать", "Not specified", "不填写")),
            ("age_lt_6m", L.T("До 6 мес.", "Under 6 months", "6 个月以内")),
            ("age_6_12m", L.T("6–12 мес.", "6–12 months", "6–12 个月")),
            ("age_1_2y", L.T("1–2 года", "1–2 years", "1–2 年")),
            ("age_2_3y", L.T("2–3 года", "2–3 years", "2–3 年")),
            ("age_3y_plus", L.T("3+ года", "3+ years", "3 年以上"))
        ];
        var cmbAge = new ComboBox
        {
            Name = "cmbLeaderboardAge",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = ThemePalette.SmallFont,
            Width = ThemePalette.Scale(dlg, 174),
            Margin = Padding.Empty
        };
        foreach (var (_, lbl) in ageChoices)
            cmbAge.Items.Add(lbl);
        cmbAge.SelectedIndex = 0;
        ageRow.Controls.AddRange([lblAge, cmbAge]);

        tagsPanel.Controls.Add(lblTagsHeader);
        tagsPanel.Controls.Add(tblTagsGrid);
        tagsPanel.Controls.Add(ageRow);

        // 3. Collapsible JSON + Compatibility Diagnostics row
        var jsonToolsRow = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardJsonTools",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 5)
        };
        var btnToggleJson = new Button
        {
            Name = "btnLeaderboardToggleJson",
            Text = L.T("▸ Просмотр JSON и сводки", "▸ Preview JSON & Diagnostics", "▸ 查看 JSON 与诊断"),
            Font = ThemePalette.SmallBoldFont,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 9, 3, 9, 3),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 10, 2)
        };
        var chkIncludeDiag = new CheckBox
        {
            Name = "chkLeaderboardIncludeDiagnostics",
            Text = L.T(
                "Приложить тех-сводку датчиков и ошибок (только в GitHub)",
                "Attach sensor & error diagnostics (GitHub issue only)",
                "附带传感器与错误摘要（仅保存在 GitHub 表单）"),
            Checked = true,
            AutoSize = true,
            MaximumSize = new Size(Math.Max(ThemePalette.Scale(dlg, 200), innerW - ThemePalette.Scale(dlg, 185)), 0),
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(dlg, 0, 4, 0, 2)
        };
        jsonToolsRow.Controls.AddRange([btnToggleJson, chkIncludeDiag]);

        var txtJson = new TextBox
        {
            Name = "txtLeaderboardJson",
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Visible = false,
            Font = ThemePalette.SmallFont,
            Text = currentJson,
            Width = innerW,
            Height = ThemePalette.Scale(dlg, BaseJsonHeight),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
        };

        var txtDiag = new TextBox
        {
            Name = "txtLeaderboardDiagnostics",
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Visible = false,
            Font = ThemePalette.SmallFont,
            Text = compatDiagnostics,
            Width = innerW,
            Height = ThemePalette.Scale(dlg, 96),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        };

        void SyncDiagnosticsPreviewVisibility()
        {
            txtDiag.Visible = txtJson.Visible && chkIncludeDiag.Checked;
        }

        btnToggleJson.Click += (_, _) =>
        {
            txtJson.Visible = !txtJson.Visible;
            SyncDiagnosticsPreviewVisibility();
            btnToggleJson.Text = txtJson.Visible
                ? L.T("▾ Скрыть JSON и сводку", "▾ Hide JSON & Diagnostics", "▾ 收起 JSON 与诊断")
                : L.T("▸ Просмотр JSON и сводки", "▸ Preview JSON & Diagnostics", "▸ 查看 JSON 与诊断");
            FitLeaderboardDialog();
        };
        chkIncludeDiag.CheckedChanged += (_, _) =>
        {
            SyncDiagnosticsPreviewVisibility();
            if (txtJson.Visible)
                FitLeaderboardDialog();
        };

        var lblSigStatus = new Label
        {
            Name = "lblLeaderboardSigStatus",
            Text = L.T(
                "Локальная тестовая сборка: отметка проверки ставится только в официальном релизе.",
                "Local unsigned build: verification signature is added only in official releases.",
                "本地未签名版本：仅官方正式版附加验证签名。"),
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            Visible = currentPayload.Sig is null,
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        };

        bool syncingExclusiveTags = false;
        void RefreshPreview()
        {
            var selectedTags = new List<string>(tagChecks.Length + 1);
            foreach (var c in tagChecks)
            {
                if (c.Checked && c.Tag is string s && !string.IsNullOrEmpty(s))
                    selectedTags.Add(s);
            }
            if (cmbAge.SelectedIndex > 0 && cmbAge.SelectedIndex < ageChoices.Length)
                selectedTags.Add(ageChoices[cmbAge.SelectedIndex].Tag);
            currentPayload = LaptopCheckupService.WithLeaderboardTags(payload, selectedTags, hmacKeyOverride);
            currentJson = LaptopCheckupService.SerializeLeaderboardJson(currentPayload);
            txtJson.Text = currentJson;
            lblSigStatus.Visible = currentPayload.Sig is null;
        }

        CheckBox[] freshOrServicedChecks = [chkBrandNew, chkDustCleaned, chkRepaste];
        foreach (var chk in tagChecks)
        {
            var localChk = chk;
            localChk.CheckedChanged += (_, _) =>
            {
                if (syncingExclusiveTags)
                    return;
                syncingExclusiveTags = true;
                try
                {
                    if (localChk == chkUnserviced && chkUnserviced.Checked)
                    {
                        foreach (var other in freshOrServicedChecks)
                            other.Checked = false;
                    }
                    else if (localChk.Checked && Array.IndexOf(freshOrServicedChecks, localChk) >= 0)
                    {
                        chkUnserviced.Checked = false;
                    }
                }
                finally
                {
                    syncingExclusiveTags = false;
                }
                RefreshPreview();
            };
        }
        cmbAge.SelectedIndexChanged += (_, _) => RefreshPreview();

        string starText = L.T(
            "★ Нравится MagicTray? Поддержите проект звездой (★ Star) на GitHub: github.com/Beskrov/MagicTray",
            "★ Like MagicTray? Support the project with a ★ Star on GitHub: github.com/Beskrov/MagicTray",
            "★ 喜欢 MagicTray？欢迎在 GitHub 点亮 ★ Star 支持项目：github.com/Beskrov/MagicTray");
        const string repoLinkToken = "github.com/Beskrov/MagicTray";
        int linkStart = starText.IndexOf(repoLinkToken, StringComparison.Ordinal);
        var lnkStar = new LinkLabel
        {
            Name = "lnkLeaderboardStar",
            Text = starText,
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 5)
        };
        if (linkStart >= 0)
            lnkStar.LinkArea = new LinkArea(linkStart, repoLinkToken.Length);
        lnkStar.LinkClicked += (_, _) =>
        {
            if (isTestMode)
                return;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(LaptopCheckupService.GitHubRepoUrl) { UseShellExecute = true });
            }
            catch { }
        };

        var btnBar = new FlowLayoutPanel
        {
            Name = "pnlLeaderboardButtons",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Margin = Padding.Empty
        };

        var btnConfirm = new Button
        {
            Name = "btnLeaderboardConfirm",
            Text = L.T("Скопировать JSON и открыть GitHub", "Copy JSON & Open GitHub", "复制 JSON 并打开 GitHub"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 4)
        };

        var btnOpenLeaderboardSite = new Button
        {
            Name = "btnLeaderboardOpenSite",
            Text = L.T("🌐 Открыть таблицу", "🌐 View Leaderboard", "🌐 查看榜单"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 4)
        };
        btnOpenLeaderboardSite.Click += (_, _) =>
        {
            if (isTestMode)
                return;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(LaptopCheckupService.LeaderboardSiteUrl) { UseShellExecute = true });
            }
            catch { }
        };

        var btnCancel = new Button
        {
            Name = "btnLeaderboardCancel",
            Text = L.T("Отмена", "Cancel", "取消"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
        };

        btnConfirm.Click += (_, _) =>
        {
            if (!isTestMode)
            {
                var urlResult = LaptopCheckupService.BuildLeaderboardIssueUrlResult(currentPayload);
                string clipboardText = chkIncludeDiag.Checked
                    ? LaptopCheckupService.BuildLeaderboardClipboardBundle(currentJson, compatDiagnostics)
                    : currentJson;
                _ = ThemePalette.TrySetClipboardText(clipboardText);
                try
                {
                    using var _ = Process.Start(new ProcessStartInfo(urlResult.Url) { UseShellExecute = true });
                }
                catch { }
                if (urlResult.PayloadPrefilledInUrl)
                {
                    notify?.Invoke(L.T(
                        "Форма GitHub Issue открыта с заполненным JSON (копия сохранена в буфере обмена).",
                        "GitHub Issue form opened with prefilled JSON (a copy is also in your clipboard).",
                        "已打开预填 JSON 的 GitHub Issue 页面（剪贴板已保留备份）。"));
                }
                else
                {
                    string pasteMsg = L.T(
                        "Данные результата скопированы в буфер обмена! В открывшейся форме GitHub нажмите Ctrl+V в поле «Payload» и кнопку «Create».",
                        "Benchmark data copied to your clipboard! In the opened GitHub form, press Ctrl+V in the \"Payload\" field and click \"Create\".",
                        "测试数据已复制到剪贴板！请在打开的 GitHub 表单 “Payload” 框中按 Ctrl+V 粘贴并点击 “Create”。");
                    notify?.Invoke(pasteMsg);
                    MessageBox.Show(dlg, pasteMsg, dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        };

        btnBar.Controls.AddRange([btnConfirm, btnOpenLeaderboardSite, btnCancel]);
        root.Controls.AddRange([previewCard, tagsPanel, jsonToolsRow, txtJson, txtDiag, lblSigStatus, lnkStar, btnBar]);
        dlg.Controls.Add(root);
        dlg.CancelButton = btnCancel;
        dlg.AcceptButton = btnConfirm;

        void FitLeaderboardDialog()
        {
            if (dlg.IsDisposed)
                return;
            dlg.AutoScroll = false;
            dlg.AutoScrollPosition = Point.Empty;
            ThemePalette.EnsureFormFitsContent(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
            if (root.Bottom > dlg.ClientSize.Height)
            {
                var wa = dlg.IsHandleCreated ? Screen.FromControl(dlg).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
                int maxW = Math.Max(320, (int)Math.Floor(wa.Width * 0.92));
                int chromeW = Math.Max(16, dlg.Width - dlg.ClientSize.Width);
                int wantClientW = Math.Min(maxW - chromeW, root.Right + SystemInformation.VerticalScrollBarWidth + ThemePalette.Scale(dlg, 4));
                if (wantClientW > dlg.ClientSize.Width)
                    dlg.ClientSize = new Size(wantClientW, dlg.ClientSize.Height);
                dlg.AutoScroll = true;
                ThemePalette.TrySetExplorerTheme(dlg, ThemePalette.Current.IsDark);
                dlg.AutoScrollPosition = Point.Empty;
            }
        }

        ThemePalette.Apply(dlg);
        dlg.Shown += (_, _) =>
        {
            FitLeaderboardDialog();
            if (!dlg.AutoScroll && !btnConfirm.IsDisposed && btnConfirm.CanFocus)
                btnConfirm.Focus();
            if (dlg.AutoScroll)
                dlg.AutoScrollPosition = Point.Empty;
        };
        dlg.DpiChanged += (_, _) =>
        {
            int w = ThemePalette.Scale(dlg, BaseInnerWidth);
            int padH = ThemePalette.Scale(dlg, 10);
            int cW = Math.Max(ThemePalette.Scale(dlg, 280), w - padH * 2 - ThemePalette.Scale(dlg, 4));
            int colW = Math.Max(ThemePalette.Scale(dlg, 150), (cW - ThemePalette.Scale(dlg, 12)) / 2);
            if (updWarnCard is not null)
            {
                updWarnCard.MinimumSize = new Size(w, 0);
                updWarnCard.MaximumSize = new Size(w, 0);
            }
            if (lblUpdWarn is not null)
                lblUpdWarn.MaximumSize = new Size(cW, 0);
            previewCard.MinimumSize = new Size(w, 0);
            previewCard.MaximumSize = new Size(w, 0);
            lblPreviewTitle.MaximumSize = new Size(cW, 0);
            lblPreviewHw.MaximumSize = new Size(cW, 0);
            scoresStrip.MaximumSize = new Size(cW, 0);
            lblPreviewCond.MaximumSize = new Size(cW, 0);
            lblIntro.MaximumSize = new Size(cW, 0);
            tagsPanel.MinimumSize = new Size(w, 0);
            tagsPanel.MaximumSize = new Size(w, 0);
            lblTagsHeader.MaximumSize = new Size(cW, 0);
            tblTagsGrid.Width = cW;
            foreach (var chk in tagChecks)
                chk.MaximumSize = new Size(colW, 0);
            ageRow.MaximumSize = new Size(cW, 0);
            cmbAge.Width = ThemePalette.Scale(dlg, 174);
            jsonToolsRow.MaximumSize = new Size(w, 0);
            chkIncludeDiag.MaximumSize = new Size(Math.Max(ThemePalette.Scale(dlg, 200), w - ThemePalette.Scale(dlg, 185)), 0);
            txtJson.Width = w;
            txtJson.Height = ThemePalette.Scale(dlg, BaseJsonHeight);
            txtDiag.Width = w;
            txtDiag.Height = ThemePalette.Scale(dlg, 96);
            lblSigStatus.MaximumSize = new Size(w, 0);
            lnkStar.MaximumSize = new Size(w, 0);
            btnBar.MaximumSize = new Size(w, 0);
            ThemePalette.Apply(dlg);
            FitLeaderboardDialog();
        };

        return dlg;
    }
}
