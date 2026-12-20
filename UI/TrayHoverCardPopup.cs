using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Основная карточка телеметрии при наведении на значок в трее:
/// - прозрачна для кликов (WS_EX_TRANSPARENT + HTTRANSPARENT), не перехватывает ПКМ/ЛКМ;
/// - показывает режим, активный профиль, температуры и мощности (CPU, dGPU/iGPU, Батарея) и кулеры;
/// - использует единый векторный стиль иконок на базе акцентного цвета MagicTray.
/// </summary>
internal sealed class TrayHoverCardPopup : Form
{
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmNcHitTest = 0x0084;
    private static readonly IntPtr HtTransparent = new(-1);

    private enum HoverIconKind
    {
        Cpu,
        Gpu,
        Battery,
        Fan
    }

    private readonly TableLayoutPanel _card;
    private readonly Label _lblHeader;
    private readonly Label _lblCpuVal;
    private readonly Label _lblGpuKey;
    private readonly Label _lblGpuVal;
    private readonly Label _lblBatVal;
    private readonly HoverMetricIconControl _icoFan;
    private readonly Label _lblFanKey;
    private readonly Label _lblFanVal;
    private bool _lastDarkTheme;

    internal TrayHoverCardPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(1);

        _card = new TableLayoutPanel
        {
            Tag = "card",
            ColumnCount = 3,
            RowCount = 5,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(ThemePalette.Scale(this, 236), 0),
            Padding = ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            Margin = new Padding(0)
        };
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblHeader = new Label
        {
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };
        _card.Controls.Add(_lblHeader, 0, 0);
        _card.SetColumnSpan(_lblHeader, 3);

        HoverMetricIconControl MakeIcon(HoverIconKind kind) => new(kind)
        {
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 5, 2)
        };

        Label MakeKey(string text) => new()
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 10, 2)
        };

        Font CreateMonoFont() => new(
            "Consolas",
            Math.Max(10f, 11.5f * (ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f))),
            FontStyle.Regular,
            GraphicsUnit.Pixel);

        var monoFont = CreateMonoFont();
        Disposed += (_, _) => monoFont.Dispose();

        Label MakeVal() => new()
        {
            Font = monoFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 2)
        };

        var icoCpu = MakeIcon(HoverIconKind.Cpu);
        var lblCpuKey = MakeKey("CPU:");
        _lblCpuVal = MakeVal();

        var icoGpu = MakeIcon(HoverIconKind.Gpu);
        _lblGpuKey = MakeKey("dGPU:");
        _lblGpuVal = MakeVal();

        var icoBat = MakeIcon(HoverIconKind.Battery);
        var lblBatKey = MakeKey(L.T("Батарея:", "Battery:", "电池:"));
        _lblBatVal = MakeVal();

        _icoFan = MakeIcon(HoverIconKind.Fan);
        _lblFanKey = MakeKey(L.T("Кулеры:", "Fans:", "风扇:"));
        _lblFanVal = MakeVal();

        bool showFanRow = HardwareCapabilities.Current.HasHonorWmi;
        _icoFan.Visible = showFanRow;
        _lblFanKey.Visible = showFanRow;
        _lblFanVal.Visible = showFanRow;
        _lblFanVal.Text = "—";

        _card.Controls.Add(icoCpu, 0, 1);
        _card.Controls.Add(lblCpuKey, 1, 1);
        _card.Controls.Add(_lblCpuVal, 2, 1);

        _card.Controls.Add(icoGpu, 0, 2);
        _card.Controls.Add(_lblGpuKey, 1, 2);
        _card.Controls.Add(_lblGpuVal, 2, 2);

        _card.Controls.Add(icoBat, 0, 3);
        _card.Controls.Add(lblBatKey, 1, 3);
        _card.Controls.Add(_lblBatVal, 2, 3);

        _card.Controls.Add(_icoFan, 0, 4);
        _card.Controls.Add(_lblFanKey, 1, 4);
        _card.Controls.Add(_lblFanVal, 2, 4);

        Controls.Add(_card);
        ThemePalette.Apply(this);
        _lastDarkTheme = ThemePalette.IsDarkActive;

        Shown += (_, _) => ThemePalette.ClampFormToWorkingArea(this);
        DpiChanged += (_, _) =>
        {
            var oldMono = monoFont;
            monoFont = CreateMonoFont();
            _lblCpuVal.Font = monoFont;
            _lblGpuVal.Font = monoFont;
            _lblBatVal.Font = monoFont;
            _lblFanVal.Font = monoFont;
            oldMono.Dispose();
            _card.MinimumSize = new Size(ThemePalette.Scale(this, 236), 0);
            ThemePalette.Apply(this);
            ThemePalette.EnsureFormFitsContent(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExTransparent;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            m.Result = HtTransparent;
            return;
        }
        base.WndProc(ref m);
    }

    internal static TrayHoverCardPopup CreateForLayoutTest()
    {
        var popup = new TrayHoverCardPopup();
        popup.ApplySnapshot(new TrayTelemetrySnapshot(
            BiosModeShort: L.T("Умный", "Smart", "智能"),
            BiosModeFull: L.T("Умный", "Smart", "智能"),
            ActiveProfileShort: L.T("Станд.", "Std.", "标准"),
            ActiveProfileFull: L.T("Стандартный", "Standard", "标准"),
            CpuTempC: 52,
            CpuWatts: 18.4,
            HasDiscreteGpu: true,
            DgpuState: GpuController.DgpuPowerState.Active,
            DgpuTempC: 58,
            DgpuWatts: 22.0,
            IgpuLabel: "Intel Arc/UHD",
            IgpuWatts: 0.4,
            BatteryProtectionText: "70–90%",
            BatteryWatts: -11.4,
            BatteryTempC: 29,
            SystemWatts: 11.4,
            SystemPowerKind: SystemPowerKind.BatteryTotal,
            Fan1Rpm: 1620,
            Fan2Rpm: 1380,
            Fan1TargetRpm: 1600,
            Fan2TargetRpm: 1400,
            DgpuClockMhz: 1650,
            DgpuLoadPercent: 42,
            CpuLoadPercent: 18));
        return popup;
    }

    internal void ApplySnapshot(TrayTelemetrySnapshot snap)
    {
        if (_lastDarkTheme != ThemePalette.IsDarkActive)
        {
            ThemePalette.Apply(this);
            _lastDarkTheme = ThemePalette.IsDarkActive;
        }

        SuspendLayout();
        try
        {
            string profileLabel = string.IsNullOrWhiteSpace(snap.ActiveProfileFull)
                ? L.T("Без профиля", "Default", "默认无配置")
                : snap.ActiveProfileFull;
            _lblHeader.Text = $"{snap.BiosModeFull}  ·  {profileLabel}";

            // Единый порядок для всех датчиков: Температура → % нагрузки → Мощность → доп.
            var cpuParts = new List<string>(3);
            if (snap.CpuTempC.HasValue) cpuParts.Add($"{snap.CpuTempC.Value}°C");
            if (snap.CpuLoadPercent.HasValue) cpuParts.Add($"{snap.CpuLoadPercent.Value}%");
            if (snap.CpuWatts.HasValue) cpuParts.Add($"{snap.CpuWatts.Value:0.0} {L.T("Вт", "W", "W")}");
            _lblCpuVal.Text = cpuParts.Count > 0 ? string.Join(" · ", cpuParts) : "—";

            if (!snap.HasDiscreteGpu)
            {
                _lblGpuKey.Text = "iGPU:";
                var igpuParts = new List<string>(3);
                if (snap.IgpuTempC.HasValue) igpuParts.Add($"{snap.IgpuTempC.Value}°C");
                if (snap.IgpuLoadPercent.HasValue) igpuParts.Add($"{snap.IgpuLoadPercent.Value}%");
                if (snap.IgpuWatts is >= 0.05) igpuParts.Add($"{snap.IgpuWatts.Value:0.0} {L.T("Вт", "W", "W")}");
                _lblGpuVal.Text = igpuParts.Count > 0
                    ? string.Join(" · ", igpuParts)
                    : snap.IgpuLabel;
            }
            else
            {
                _lblGpuKey.Text = "dGPU:";
                if (snap.DgpuState == GpuController.DgpuPowerState.Active)
                {
                    var gpuParts = new List<string>(3);
                    if (snap.DgpuTempC.HasValue) gpuParts.Add($"{snap.DgpuTempC.Value}°C");
                    if (snap.DgpuLoadPercent.HasValue) gpuParts.Add($"{snap.DgpuLoadPercent.Value}%");
                    if (snap.DgpuWatts.HasValue) gpuParts.Add($"{snap.DgpuWatts.Value:0.0} {L.T("Вт", "W", "W")}");
                    _lblGpuVal.Text = gpuParts.Count > 0
                        ? string.Join(" · ", gpuParts)
                        : L.T("активна", "active", "已开启");
                }
                else
                {
                    _lblGpuVal.Text = snap.DgpuState switch
                    {
                        GpuController.DgpuPowerState.Disabled => L.T("отключена", "disabled", "已关闭"),
                        GpuController.DgpuPowerState.Sleeping => L.T("спит (D3)", "sleeping (D3)", "休眠 (D3)"),
                        GpuController.DgpuPowerState.NotPresent => L.T("нет", "none", "无"),
                        _ => "?"
                    };
                }
            }

            var batParts = new List<string>(3);
            if (snap.BatteryTempC.HasValue)
                batParts.Add($"{snap.BatteryTempC.Value}°C");
            if (snap.BatteryWatts.HasValue)
            {
                string wStr = Math.Abs(snap.BatteryWatts.Value) < 0.05
                    ? L.T("0 Вт (покой)", "0 W (idle)", "0 W（未充放电）")
                    : $"{(snap.BatteryWatts.Value > 0 ? "+" : "")}{snap.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")}";
                batParts.Add(wStr);
            }
            batParts.Add(snap.BatteryProtectionText);
            _lblBatVal.Text = string.Join(" · ", batParts);

            bool hasFans = snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue;
            if (hasFans || _lblFanKey.Visible)
            {
                _icoFan.Visible = true;
                _lblFanKey.Visible = true;
                _lblFanVal.Visible = true;
                _lblFanVal.Text = hasFans
                    ? $"{snap.Fan1Rpm?.ToString() ?? "?"} / {snap.Fan2Rpm?.ToString() ?? "?"} {L.T("об/мин", "RPM", "转/分")}"
                    : "—";
            }

            // Anti-jitter sticky width: grow smoothly, never bounce smaller while metrics fluctuate.
            int prefW = _card.PreferredSize.Width;
            if (prefW > _card.MinimumSize.Width)
                _card.MinimumSize = new Size(prefW, 0);
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    internal void UpdateAndShow(TrayTelemetrySnapshot snap, Point cursorPos)
    {
        ApplySnapshot(snap);
        PerformLayout();

        var work = Screen.FromPoint(cursorPos).WorkingArea;
        Size pref = GetPreferredSize(Size.Empty);
        int w = Math.Max(pref.Width, MinimumSize.Width);
        int h = Math.Max(pref.Height, 1);
        int margin = ThemePalette.Scale(this, 8);

        if (!Visible)
        {
            int x = Math.Clamp(cursorPos.X - (w / 2), work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
            int aboveY = Math.Min(work.Bottom - h - margin, cursorPos.Y - h - ThemePalette.Scale(this, 18));
            int y = aboveY >= work.Top + margin
                ? aboveY
                : Math.Min(cursorPos.Y + ThemePalette.Scale(this, 22), Math.Max(work.Top + margin, work.Bottom - h - margin));
            Location = new Point(x, y);
            Show();
            return;
        }

        // Пока карточка открыта, не двигаем её при каждом тике — только удерживаем в рабочей области.
        int clampedX = Math.Clamp(Left, work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
        int clampedY = Math.Clamp(Top, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - h - margin));
        if (clampedX != Left || clampedY != Top)
            Location = new Point(clampedX, clampedY);
    }

    /// <summary>
    /// Единый рендерер векторных иконок (CPU / GPU / Батарея / Кулеры) в стиле MagicTray:
    /// строгий GraphicsUnit.Pixel с явным масштабом DeviceDpi / 96f для идеального выравнивания и чёткости.
    /// </summary>
    private sealed class HoverMetricIconControl : Control
    {
        private readonly HoverIconKind _kind;

        internal HoverMetricIconControl(HoverIconKind kind)
        {
            _kind = kind;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.UserPaint,
                true);
            Tag = "keep-color";
            Size = GetScaledSize();
        }

        private Size GetScaledSize()
        {
            float scale = Math.Max(1f, DeviceDpi / 96f);
            int s = (int)Math.Ceiling(14f * scale);
            return new Size(s, s);
        }

        public override Size GetPreferredSize(Size proposedSize) => GetScaledSize();

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Size = GetScaledSize();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? ThemePalette.Current.Surface);

            float scale = Math.Max(1f, DeviceDpi / 96f);
            var colors = ThemePalette.Current;
            using var accentFill = new SolidBrush(Color.FromArgb(colors.IsDark ? 40 : 26, colors.Accent));
            using var accentSolid = new SolidBrush(colors.Accent);
            using var accentPen = new Pen(colors.Accent, Math.Max(1.05f, 1.15f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            using var mutedPen = new Pen(colors.MutedForeground, Math.Max(1f, 1.05f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            switch (_kind)
            {
                case HoverIconKind.Cpu:
                {
                    float pinLen = Math.Max(1.5f, 2.0f * scale);
                    float pad = pinLen + (0.6f * scale);
                    float bodySize = Math.Max(6f, Math.Min(Width, Height) - (pad * 2f) - 1f);
                    var body = new RectangleF(pad, pad, bodySize, bodySize);
                    for (int i = 0; i < 3; i++)
                    {
                        float frac = (i + 1) / 4f;
                        float px = body.Left + (body.Width * frac);
                        float py = body.Top + (body.Height * frac);
                        g.DrawLine(mutedPen, px, body.Top - pinLen, px, body.Top);
                        g.DrawLine(mutedPen, px, body.Bottom, px, body.Bottom + pinLen);
                        g.DrawLine(mutedPen, body.Left - pinLen, py, body.Left, py);
                        g.DrawLine(mutedPen, body.Right, py, body.Right + pinLen, py);
                    }
                    g.FillRectangle(accentFill, body);
                    g.DrawRectangle(accentPen, body.X, body.Y, body.Width, body.Height);
                    float dieMargin = Math.Max(2f, body.Width * 0.28f);
                    var die = RectangleF.Inflate(body, -dieMargin, -dieMargin);
                    if (die.Width >= 2f && die.Height >= 2f)
                        g.FillRectangle(accentSolid, die);
                    break;
                }

                case HoverIconKind.Gpu:
                {
                    float padX = 1.2f * scale;
                    float cardH = Height * 0.62f;
                    float cardY = (Height - cardH) * 0.44f;
                    float cardW = Width - (padX * 2f);
                    var shroud = new RectangleF(padX, cardY, cardW, cardH);
                    g.FillRectangle(accentFill, shroud);
                    g.DrawRectangle(accentPen, shroud.X, shroud.Y, shroud.Width, shroud.Height);
                    // Круг вентилятора на кожухе + контакты PCIe снизу
                    float r = cardH * 0.30f;
                    float cx = shroud.Left + (shroud.Width * 0.42f);
                    float cy = shroud.Top + (shroud.Height * 0.5f);
                    g.DrawEllipse(accentPen, cx - r, cy - r, r * 2f, r * 2f);
                    float pcieY = shroud.Bottom + (1.6f * scale);
                    g.DrawLine(mutedPen, shroud.Left + (2f * scale), pcieY, shroud.Right - (3.5f * scale), pcieY);
                    break;
                }

                case HoverIconKind.Battery:
                {
                    float padX = 1.2f * scale;
                    float tipW = Math.Max(1.6f, 2.0f * scale);
                    float bw = Width - (padX * 2f) - tipW - (0.8f * scale);
                    float bh = Height * 0.54f;
                    float by = (Height - bh) * 0.5f;
                    var shell = new RectangleF(padX, by, bw, bh);
                    g.FillRectangle(accentFill, shell);
                    g.DrawRectangle(accentPen, shell.X, shell.Y, shell.Width, shell.Height);
                    float innerPad = Math.Max(1.5f, 1.8f * scale);
                    var level = new RectangleF(shell.Left + innerPad, shell.Top + innerPad, Math.Max(2f, (shell.Width - (innerPad * 2f)) * 0.72f), Math.Max(2f, shell.Height - (innerPad * 2f)));
                    g.FillRectangle(accentSolid, level);
                    float capH = bh * 0.48f;
                    g.FillRectangle(accentSolid, shell.Right + (0.6f * scale), by + ((bh - capH) * 0.5f), tipW, capH);
                    break;
                }

                case HoverIconKind.Fan:
                {
                    float margin = 1.6f * scale;
                    float d = Math.Min(Width, Height) - (margin * 2f);
                    float cx = Width * 0.5f;
                    float cy = Height * 0.5f;
                    var ring = new RectangleF(cx - (d * 0.5f), cy - (d * 0.5f), d, d);
                    g.FillEllipse(accentFill, ring);
                    g.DrawEllipse(mutedPen, ring);
                    float bladeR = (d * 0.5f) - (1.0f * scale);
                    foreach (double deg in new[] { 15.0, 105.0, 195.0, 285.0 })
                    {
                        double rad = deg * Math.PI / 180.0;
                        float bx = cx + (float)(Math.Cos(rad) * bladeR);
                        float by = cy + (float)(Math.Sin(rad) * bladeR);
                        g.DrawLine(accentPen, cx, cy, bx, by);
                    }
                    float hub = Math.Max(2.2f, 2.8f * scale);
                    g.FillEllipse(accentSolid, cx - (hub * 0.5f), cy - (hub * 0.5f), hub, hub);
                    break;
                }
            }
        }
    }
}
