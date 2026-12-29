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
        Fan,
        Timer,
        Coffee,
        Bluetooth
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
    private readonly HoverMetricIconControl _icoReminder;
    private readonly Label _lblReminderKey;
    private readonly Label _lblReminderVal;
    private readonly HoverMetricIconControl _icoKeepAwake;
    private readonly Label _lblKeepAwakeKey;
    private readonly Label _lblKeepAwakeVal;
    private readonly HoverMetricIconControl _icoBluetooth;
    private readonly Label _lblBluetoothKey;
    private readonly BluetoothDevicesStripControl _btStrip;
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
            RowCount = 8,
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

        _icoReminder = MakeIcon(HoverIconKind.Timer);
        _lblReminderKey = MakeKey(L.T("Напоминание:", "Reminder:", "提醒:"));
        _lblReminderVal = MakeVal();
        _icoReminder.Visible = false;
        _lblReminderKey.Visible = false;
        _lblReminderVal.Visible = false;

        _icoKeepAwake = MakeIcon(HoverIconKind.Coffee);
        _lblKeepAwakeKey = MakeKey(L.T("Не засыпать:", "Keep awake:", "防休眠:"));
        _lblKeepAwakeVal = MakeVal();
        _icoKeepAwake.Visible = false;
        _lblKeepAwakeKey.Visible = false;
        _lblKeepAwakeVal.Visible = false;

        _icoBluetooth = MakeIcon(HoverIconKind.Bluetooth);
        _lblBluetoothKey = MakeKey("Bluetooth:");
        _btStrip = new BluetoothDevicesStripControl
        {
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 2)
        };
        _icoBluetooth.Visible = false;
        _lblBluetoothKey.Visible = false;
        _btStrip.Visible = false;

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

        _card.Controls.Add(_icoReminder, 0, 5);
        _card.Controls.Add(_lblReminderKey, 1, 5);
        _card.Controls.Add(_lblReminderVal, 2, 5);

        _card.Controls.Add(_icoKeepAwake, 0, 6);
        _card.Controls.Add(_lblKeepAwakeKey, 1, 6);
        _card.Controls.Add(_lblKeepAwakeVal, 2, 6);

        _card.Controls.Add(_icoBluetooth, 0, 7);
        _card.Controls.Add(_lblBluetoothKey, 1, 7);
        _card.Controls.Add(_btStrip, 2, 7);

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
            _lblReminderVal.Font = monoFont;
            _lblKeepAwakeVal.Font = monoFont;
            oldMono.Dispose();
            _btStrip.RefreshDpiMetrics();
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

    internal int LastRenderedPeripheralCountForTest => _btStrip.LastRenderedDeviceCount;
    internal int LastHiddenPeripheralCountForTest => _btStrip.LastHiddenDeviceCount;
    internal bool LastOverflowWarningForTest => _btStrip.LastOverflowWarning;

    internal static TrayHoverCardPopup CreateForLayoutTest(
        bool withActiveTimers = false,
        IReadOnlyList<BluetoothBatteryDevice>? bluetoothDevicesOverride = null)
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
            CpuLoadPercent: 18,
            ReminderRemainingText: withActiveTimers ? "14:32" : null,
            KeepAwakeRemainingText: withActiveTimers ? KeepAwakeService.FormatDuration(TimeSpan.FromMinutes(45)) : null,
            BluetoothDevices: bluetoothDevicesOverride ?? (withActiveTimers
                ? [
                    new BluetoothBatteryDevice("MOCK_HP", "Buds Pro", 76, BluetoothDeviceKind.Headphones),
                    new BluetoothBatteryDevice("MOCK_MS", "MX Master", 15, BluetoothDeviceKind.Mouse),
                    new BluetoothBatteryDevice("MOCK_KB", "Keychron K3", 92, BluetoothDeviceKind.Keyboard, IsCharging: true, Transport: WirelessDeviceTransport.UsbHidPlusPlus)
                ]
                : null)));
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
            string? compactChargeStatus = BatteryProtectionService.FormatCompactHoverBatteryStatus(snap.BatteryChargeState);
            if (compactChargeStatus is not null && (!snap.BatteryWatts.HasValue || Math.Abs(snap.BatteryWatts.Value) < 0.35))
            {
                batParts.Add(compactChargeStatus);
            }
            else if (snap.BatteryWatts.HasValue)
            {
                string wStr = Math.Abs(snap.BatteryWatts.Value) < 0.05
                    ? L.T("0 Вт (покой)", "0 W (idle)", "0 W（未充放电）")
                    : $"{(snap.BatteryWatts.Value > 0 ? "+" : "")}{snap.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")}";
                batParts.Add(wStr);
            }
            batParts.Add(snap.BatteryProtectionText);
            _lblBatVal.Text = string.Join(" · ", batParts);

            bool hasFans = snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue || snap.FanPwmDutyPercent.HasValue;
            if (hasFans || _lblFanKey.Visible)
            {
                _icoFan.Visible = true;
                _lblFanKey.Visible = true;
                _lblFanVal.Visible = true;
                if (snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue)
                {
                    string rpmPart = $"{snap.Fan1Rpm?.ToString() ?? "?"} / {snap.Fan2Rpm?.ToString() ?? "?"} {L.T("об/мин", "RPM", "转/分")}";
                    _lblFanVal.Text = snap.FanPwmDutyPercent.HasValue
                        ? $"{rpmPart} · PWM {snap.FanPwmDutyPercent.Value}%"
                        : rpmPart;
                }
                else
                {
                    _lblFanVal.Text = snap.FanPwmDutyPercent.HasValue
                        ? $"PWM {snap.FanPwmDutyPercent.Value}%"
                        : "—";
                }
            }

            bool hasReminder = !string.IsNullOrWhiteSpace(snap.ReminderRemainingText);
            _icoReminder.Visible = hasReminder;
            _lblReminderKey.Visible = hasReminder;
            _lblReminderVal.Visible = hasReminder;
            if (hasReminder)
                _lblReminderVal.Text = snap.ReminderRemainingText!;

            bool hasKeepAwake = !string.IsNullOrWhiteSpace(snap.KeepAwakeRemainingText);
            _icoKeepAwake.Visible = hasKeepAwake;
            _lblKeepAwakeKey.Visible = hasKeepAwake;
            _lblKeepAwakeVal.Visible = hasKeepAwake;
            if (hasKeepAwake)
                _lblKeepAwakeVal.Text = snap.KeepAwakeRemainingText!;

            var btDevices = snap.BluetoothDevices;
            bool hasBt = btDevices is { Count: > 0 };
            _icoBluetooth.Visible = hasBt;
            _lblBluetoothKey.Visible = hasBt;
            _btStrip.Visible = hasBt;
            if (hasBt)
            {
                _lblBluetoothKey.Text = btDevices!.Any(d => d.Transport != WirelessDeviceTransport.Bluetooth)
                    ? L.T("Периферия:", "Peripherals:", "外设:")
                    : "Bluetooth:";
                int baseCap = ThemePalette.Scale(this, 260);
                int otherValW = Math.Max(
                    Math.Max(_lblCpuVal.PreferredSize.Width, _lblGpuVal.PreferredSize.Width),
                    Math.Max(_lblBatVal.PreferredSize.Width, _lblFanVal.PreferredSize.Width));
                int maxStripW = Math.Clamp(
                    Math.Max(baseCap, otherValW),
                    ThemePalette.Scale(this, 220),
                    ThemePalette.Scale(this, 310));
                _btStrip.SetDevices(btDevices!, maxStripW);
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

    internal static Point ComputePopupLocation(Rectangle workArea, Size popupSize, Point cursorPos, float dpiScale)
    {
        float scale = Math.Max(1f, dpiScale);
        int w = Math.Max(1, popupSize.Width);
        int h = Math.Max(1, popupSize.Height);
        int sideMargin = Math.Max(1, (int)Math.Round(8f * scale));
        int bottomClearance = Math.Max(1, (int)Math.Round(42f * scale));
        int cursorClearance = Math.Max(1, (int)Math.Round(48f * scale));

        int x = Math.Clamp(cursorPos.X - (w / 2), workArea.Left + sideMargin, Math.Max(workArea.Left + sideMargin, workArea.Right - w - sideMargin));
        int aboveY = Math.Min(workArea.Bottom - h - bottomClearance, cursorPos.Y - h - cursorClearance);
        int y = aboveY >= workArea.Top + sideMargin
            ? aboveY
            : Math.Min(cursorPos.Y + Math.Max(1, (int)Math.Round(22f * scale)), Math.Max(workArea.Top + sideMargin, workArea.Bottom - h - sideMargin));
        return new Point(x, y);
    }

    internal void UpdateAndShow(TrayTelemetrySnapshot snap, Point cursorPos)
    {
        ApplySnapshot(snap);
        PerformLayout();

        var work = Screen.FromPoint(cursorPos).WorkingArea;
        Size pref = GetPreferredSize(Size.Empty);
        int w = Math.Max(pref.Width, MinimumSize.Width);
        int h = Math.Max(pref.Height, 1);
        float dpiScale = ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);
        int sideMargin = Math.Max(1, (int)Math.Round(8f * dpiScale));
        int bottomClearance = Math.Max(1, (int)Math.Round(42f * dpiScale));

        if (!Visible)
        {
            Location = ComputePopupLocation(work, new Size(w, h), cursorPos, dpiScale);
            Show();
            return;
        }

        // Пока карточка открыта, не двигаем её при каждом тике — только удерживаем выше подписи Windows 11.
        int clampedX = Math.Clamp(Left, work.Left + sideMargin, Math.Max(work.Left + sideMargin, work.Right - w - sideMargin));
        int clampedY = Math.Clamp(Top, work.Top + sideMargin, Math.Max(work.Top + sideMargin, work.Bottom - h - bottomClearance));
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
            float scale = ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);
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

            float scale = ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);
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

                case HoverIconKind.Timer:
                {
                    float r = Math.Max(3.2f, Math.Min(Width, Height) * 0.34f);
                    float cx = Width * 0.5f;
                    float cy = Height * 0.56f;
                    var face = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
                    g.FillEllipse(accentFill, face);
                    g.DrawEllipse(accentPen, face);
                    g.DrawLine(mutedPen, cx - (r * 0.38f), cy - r - (1.8f * scale), cx + (r * 0.38f), cy - r - (1.8f * scale));
                    g.DrawLine(mutedPen, cx, cy - r - (1.8f * scale), cx, cy - r);
                    g.DrawLine(accentPen, cx, cy, cx, cy - (r * 0.58f));
                    g.DrawLine(accentPen, cx, cy, cx + (r * 0.48f), cy + (r * 0.18f));
                    break;
                }

                case HoverIconKind.Coffee:
                {
                    float padX = 1.6f * scale;
                    float cupW = Width - (padX * 2f) - (2.6f * scale);
                    float cupH = Height * 0.52f;
                    float cupY = Height * 0.36f;
                    var cup = new RectangleF(padX, cupY, cupW, cupH);
                    g.FillRectangle(accentFill, cup);
                    g.DrawRectangle(accentPen, cup.X, cup.Y, cup.Width, cup.Height);
                    // Handle on right.
                    float hr = cupH * 0.28f;
                    g.DrawArc(mutedPen, cup.Right - (hr * 0.6f), cupY + (cupH * 0.18f), hr * 1.8f, hr * 2f, -90, 180);
                    // Subtle steam lines above cup.
                    g.DrawLine(mutedPen, cup.Left + (cup.Width * 0.32f), cupY - (1.2f * scale), cup.Left + (cup.Width * 0.32f), cupY - (3.2f * scale));
                    g.DrawLine(mutedPen, cup.Left + (cup.Width * 0.68f), cupY - (1.2f * scale), cup.Left + (cup.Width * 0.68f), cupY - (3.2f * scale));
                    break;
                }

                case HoverIconKind.Bluetooth:
                {
                    float cx = Width * 0.5f;
                    float cy = Height * 0.5f;
                    float h = Height * 0.78f;
                    float halfH = h * 0.5f;
                    float topY = cy - halfH;
                    float botY = cy + halfH;
                    float wingX = 3.1f * scale;
                    float upperY = cy - (halfH * 0.5f);
                    float lowerY = cy + (halfH * 0.5f);

                    using var pillPath = CreateRoundedRectPath(
                        new RectangleF(cx - (wingX + (1.4f * scale)), topY - (0.5f * scale), (wingX + (1.4f * scale)) * 2f, h + (1.0f * scale)),
                        Math.Max(2f, 3.2f * scale));
                    g.FillPath(accentFill, pillPath);

                    using var runePath = new GraphicsPath();
                    runePath.AddLines([
                        new PointF(cx - wingX, upperY),
                        new PointF(cx + wingX, lowerY),
                        new PointF(cx, botY),
                        new PointF(cx, topY),
                        new PointF(cx + wingX, upperY),
                        new PointF(cx - wingX, lowerY)
                    ]);
                    g.DrawPath(accentPen, runePath);
                    break;
                }
            }
        }
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        float r = Math.Min(Math.Max(0.5f, radius), Math.Min(rect.Width, rect.Height) * 0.5f);
        float d = r * 2f;
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Компактная строка заряда подключённых Bluetooth-устройств в стиле MagicTray:
    /// векторные значки типов (наушники, мышь, клавиатура, геймпад, прочее) + моноширинные %.
    /// </summary>
    internal static int MeasureSingleHoverItemWidthForTest(BluetoothBatteryDevice dev, float dpiScale)
    {
        float scale = Math.Max(1f, dpiScale);
        using var font = new Font("Consolas", Math.Max(10f, 11.5f * scale), FontStyle.Regular, GraphicsUnit.Pixel);
        return BluetoothDevicesStripControl.MeasureItemWidth(dev, font, scale);
    }

    private sealed class BluetoothDevicesStripControl : Control
    {
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        private IReadOnlyList<BluetoothBatteryDevice> _devices = [];
        private int _maxWidthPx;
        private Font _monoFont;

        internal int LastRenderedDeviceCount { get; private set; }
        internal int LastHiddenDeviceCount { get; private set; }
        internal bool LastOverflowWarning { get; private set; }

        internal BluetoothDevicesStripControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.UserPaint,
                true);
            Tag = "keep-color";
            _monoFont = CreateMonoFont();
        }

        private float GetScale()
            => ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

        private Font CreateMonoFont() => new(
            "Consolas",
            Math.Max(10f, 11.5f * GetScale()),
            FontStyle.Regular,
            GraphicsUnit.Pixel);

        internal void RefreshDpiMetrics()
        {
            var old = _monoFont;
            _monoFont = CreateMonoFont();
            old.Dispose();
            Size = GetPreferredSize(Size.Empty);
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            RefreshDpiMetrics();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _monoFont.Dispose();
            base.Dispose(disposing);
        }

        internal void SetDevices(IReadOnlyList<BluetoothBatteryDevice> devices, int maxWidthPx)
        {
            _devices = devices;
            _maxWidthPx = Math.Max(1, maxWidthPx);
            var plan = BuildPlan(_maxWidthPx, GetScale());
            LastRenderedDeviceCount = plan.VisibleDevices.Count;
            LastHiddenDeviceCount = plan.HiddenCount;
            LastOverflowWarning = plan.HasLowBatteryHidden;
            Size = GetPreferredSize(Size.Empty);
            Invalidate();
        }

        internal static int MeasureItemWidth(BluetoothBatteryDevice dev, Font font, float scale)
        {
            int iconSize = (int)Math.Ceiling(16f * scale);
            int iconTextGap = (int)Math.Ceiling(3.5f * scale);
            string pct = $"{dev.BatteryPercent}%";
            Size sz = TextRenderer.MeasureText(pct, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int boltExtra = dev.IsCharging
                ? (int)Math.Ceiling(6f * scale) + Math.Max(1, (int)Math.Ceiling(1.5f * scale))
                : 0;
            return iconSize + iconTextGap + boltExtra + sz.Width;
        }

        private PeripheralBrandBadgePainter.PeripheralStripPlan BuildPlan(int availableWidthPx, float scale)
        {
            int sepPad = (int)Math.Ceiling(5f * scale);
            Size sepSize = TextRenderer.MeasureText("·", _monoFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int sepTotal = sepPad + sepSize.Width + sepPad;
            int overflowGap = (int)Math.Ceiling(6f * scale);

            return PeripheralBrandBadgePainter.ComputeHoverStripPlan(
                _devices,
                availableWidthPx,
                dev => MeasureItemWidth(dev, _monoFont, scale),
                sepTotal,
                overflowGap,
                hidden => PeripheralBrandBadgePainter.MeasureOverflowBadgeSize(hidden, _monoFont, scale).Width);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (_devices.Count == 0)
                return Size.Empty;

            float scale = GetScale();
            int iconSize = (int)Math.Ceiling(16f * scale);
            int textH = TextRenderer.MeasureText("100%", _monoFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height;
            int cap = _maxWidthPx > 0 ? _maxWidthPx : (int)Math.Ceiling(260f * scale);
            int avail = proposedSize.Width > 0 ? Math.Min(cap, proposedSize.Width) : cap;
            var plan = BuildPlan(avail, scale);
            int badgeH = plan.HiddenCount > 0
                ? PeripheralBrandBadgePainter.MeasureOverflowBadgeSize(plan.HiddenCount, _monoFont, scale).Height
                : 0;
            int maxH = Math.Max(iconSize, Math.Max(textH, badgeH));
            return new Size(Math.Max(1, plan.RequiredWidth + 2), Math.Max(1, maxH + 2));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? ThemePalette.Current.Surface);

            if (_devices.Count == 0)
                return;

            float scale = GetScale();
            var colors = ThemePalette.Current;
            int iconSize = (int)Math.Ceiling(16f * scale);
            int iconTextGap = (int)Math.Ceiling(3.5f * scale);
            int sepPad = (int)Math.Ceiling(5f * scale);
            int overflowGap = (int)Math.Ceiling(6f * scale);
            Size sepSize = TextRenderer.MeasureText("·", _monoFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            int availW = Math.Max(1, Width - 2);
            var plan = BuildPlan(availW, scale);
            LastRenderedDeviceCount = plan.VisibleDevices.Count;
            LastHiddenDeviceCount = plan.HiddenCount;
            LastOverflowWarning = plan.HasLowBatteryHidden;

            int x = 0;
            int h = Math.Max(Height, 1);
            int iconY = (h - iconSize) / 2;

            for (int i = 0; i < plan.VisibleDevices.Count; i++)
            {
                if (i > 0)
                {
                    x += sepPad;
                    TextRenderer.DrawText(g, "·", _monoFont, new Rectangle(x, 0, sepSize.Width + 1, h), colors.MutedForeground, TextFlags);
                    x += sepSize.Width + sepPad;
                }

                var dev = plan.VisibleDevices[i];
                var brand = PeripheralBrandBadgePainter.ResolveBrand(dev);
                Color statusTone = dev.IsCharging
                    ? ThemePalette.SuccessColor
                    : dev.BatteryPercent <= PeripheralBrandBadgePainter.CriticalBatteryThresholdPercent
                        ? ThemePalette.DangerColor
                        : dev.BatteryPercent <= PeripheralBrandBadgePainter.LowBatteryThresholdPercent
                            ? ThemePalette.WarningColor
                            : colors.Accent;
                Color textColor = !dev.IsCharging && dev.BatteryPercent <= PeripheralBrandBadgePainter.LowBatteryThresholdPercent
                    ? statusTone
                    : colors.Foreground;

                PeripheralBrandBadgePainter.PaintDeviceIcon(
                    g,
                    new RectangleF(x, iconY, iconSize, iconSize),
                    dev.Kind,
                    brand,
                    dev.BatteryPercent,
                    dev.IsCharging,
                    scale,
                    colors);
                x += iconSize + iconTextGap;

                if (dev.IsCharging)
                {
                    int boltW = (int)Math.Ceiling(6f * scale);
                    PeripheralBrandBadgePainter.PaintChargingBolt(g, new RectangleF(x, iconY, boltW, iconSize), scale, ThemePalette.SuccessColor);
                    x += boltW + Math.Max(1, (int)Math.Ceiling(1.5f * scale));
                }

                string pct = $"{dev.BatteryPercent}%";
                Size sz = TextRenderer.MeasureText(pct, _monoFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(g, pct, _monoFont, new Rectangle(x, 0, sz.Width + 2, h), textColor, TextFlags);
                x += sz.Width;
            }

            if (plan.HiddenCount > 0)
            {
                x += overflowGap;
                var badgeSz = PeripheralBrandBadgePainter.MeasureOverflowBadgeSize(plan.HiddenCount, _monoFont, scale);
                float badgeY = (h - badgeSz.Height) * 0.5f;
                PeripheralBrandBadgePainter.PaintOverflowBadge(
                    g,
                    new RectangleF(x, badgeY, badgeSz.Width, badgeSz.Height),
                    plan.HiddenCount,
                    plan.HasLowBatteryHidden,
                    plan.HasCriticalBatteryHidden,
                    _monoFont,
                    scale,
                    colors);
            }
        }
    }
}
