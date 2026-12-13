using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Экспериментальная кастомная карточка при наведении на значок трея (альтернатива 127-символьной системной подсказке):
/// отображает режим, профиль, CPU (°C, ГГц, %), dGPU/iGPU, батарею и вентиляторы без перехвата фокуса.
/// </summary>
internal sealed class TrayHoverCardPopup : Form
{
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private readonly TableLayoutPanel _card;
    private readonly Label _lblHeader;
    private readonly Label _lblCpuVal;
    private readonly Label _lblGpuKey;
    private readonly Label _lblGpuVal;
    private readonly Label _lblBatVal;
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
            ColumnCount = 2,
            RowCount = 5,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            Margin = new Padding(0)
        };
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
        _card.SetColumnSpan(_lblHeader, 2);

        Label MakeKey(string text) => new()
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            Text = text,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 10, 2)
        };

        Label MakeVal() => new()
        {
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 2)
        };

        var lblCpuKey = MakeKey("CPU");
        _lblCpuVal = MakeVal();
        _lblGpuKey = MakeKey("dGPU");
        _lblGpuVal = MakeVal();
        var lblBatKey = MakeKey(L.T("Питание", "Battery", "电池"));
        _lblBatVal = MakeVal();
        _lblFanKey = MakeKey(L.T("Вент.", "Fans", "风扇"));
        _lblFanVal = MakeVal();

        _card.Controls.Add(lblCpuKey, 0, 1);
        _card.Controls.Add(_lblCpuVal, 1, 1);
        _card.Controls.Add(_lblGpuKey, 0, 2);
        _card.Controls.Add(_lblGpuVal, 1, 2);
        _card.Controls.Add(lblBatKey, 0, 3);
        _card.Controls.Add(_lblBatVal, 1, 3);
        _card.Controls.Add(_lblFanKey, 0, 4);
        _card.Controls.Add(_lblFanVal, 1, 4);

        Controls.Add(_card);
        ThemePalette.Apply(this);
        _lastDarkTheme = ThemePalette.IsDarkActive;

        Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
        DpiChanged += (_, _) =>
        {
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
            cp.ExStyle |= WsExToolWindow | WsExNoActivate;
            return cp;
        }
    }

    internal static TrayHoverCardPopup CreateForLayoutTest()
    {
        var popup = new TrayHoverCardPopup();
        popup.ApplySnapshot(new TrayTelemetrySnapshot(
            BiosModeShort: L.T("Умный", "Smart", "智能"),
            BiosModeFull: L.T("Умный", "Smart", "智能"),
            ActiveProfileShort: L.T("Станд.", "Std.", "标准"),
            CpuTempC: 52,
            CpuFreqGhz: 2.8,
            CpuLoadPercent: 18,
            HasDiscreteGpu: true,
            DgpuState: GpuController.DgpuPowerState.Active,
            DgpuTempC: 58,
            DgpuWatts: 18.5,
            DgpuClockMhz: 1860,
            DgpuLoadPercent: 34,
            IgpuLabel: "Intel Arc/UHD",
            BatteryProtectionText: "70–90%",
            BatteryWatts: -11.4,
            BatteryTempC: 29,
            Fan1Rpm: 1620,
            Fan2Rpm: 1380,
            Fan1TargetRpm: 1600,
            Fan2TargetRpm: 1400));
        return popup;
    }

    internal void ApplySnapshot(TrayTelemetrySnapshot snap)
    {
        if (_lastDarkTheme != ThemePalette.IsDarkActive)
        {
            ThemePalette.Apply(this);
            _lastDarkTheme = ThemePalette.IsDarkActive;
        }

        _lblHeader.Text = string.IsNullOrWhiteSpace(snap.ActiveProfileShort)
            ? $"MagicTray · {snap.BiosModeFull}"
            : $"MagicTray · {snap.BiosModeFull} · {snap.ActiveProfileShort}";

        var cpuParts = new List<string>(3);
        if (snap.CpuTempC.HasValue) cpuParts.Add($"{snap.CpuTempC.Value}°C");
        if (snap.CpuFreqGhz.HasValue) cpuParts.Add($"{snap.CpuFreqGhz.Value:0.0} GHz");
        if (snap.CpuLoadPercent.HasValue) cpuParts.Add($"{snap.CpuLoadPercent.Value}%");
        _lblCpuVal.Text = cpuParts.Count > 0 ? string.Join(" · ", cpuParts) : "—";

        if (!snap.HasDiscreteGpu)
        {
            _lblGpuKey.Text = "iGPU";
            _lblGpuVal.Text = snap.IgpuLabel;
        }
        else
        {
            _lblGpuKey.Text = "dGPU";
            if (snap.DgpuState == GpuController.DgpuPowerState.Active)
            {
                var gpuParts = new List<string>(4);
                if (snap.DgpuTempC.HasValue) gpuParts.Add($"{snap.DgpuTempC.Value}°C");
                if (snap.DgpuWatts.HasValue) gpuParts.Add($"{snap.DgpuWatts.Value:0.0} {L.T("Вт", "W", "W")}");
                if (snap.DgpuClockMhz.HasValue) gpuParts.Add($"{snap.DgpuClockMhz.Value} MHz");
                if (snap.DgpuLoadPercent.HasValue) gpuParts.Add($"{snap.DgpuLoadPercent.Value}%");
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

        var batParts = new List<string>(3) { snap.BatteryProtectionText };
        if (snap.BatteryWatts.HasValue)
        {
            string wStr = Math.Abs(snap.BatteryWatts.Value) < 0.05
                ? L.T("0 Вт (покой)", "0 W (idle)", "0 W（未充放电）")
                : $"{(snap.BatteryWatts.Value > 0 ? "+" : "")}{snap.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")}";
            batParts.Add(wStr);
        }
        if (snap.BatteryTempC.HasValue)
            batParts.Add($"{snap.BatteryTempC.Value}°C");
        _lblBatVal.Text = string.Join(" · ", batParts);

        bool hasFans = snap.Fan1Rpm.HasValue || snap.Fan2Rpm.HasValue;
        _lblFanKey.Visible = hasFans;
        _lblFanVal.Visible = hasFans;
        if (hasFans)
        {
            string f1 = snap.Fan1Rpm?.ToString() ?? "?";
            string f2 = snap.Fan2Rpm?.ToString() ?? "?";
            _lblFanVal.Text = $"{f1} / {f2} RPM";
        }
    }

    internal void UpdateAndShow(TrayTelemetrySnapshot snap, Point cursorPos)
    {
        ApplySnapshot(snap);
        PerformLayout();

        var work = Screen.FromPoint(cursorPos).WorkingArea;
        int w = Math.Max(Width, PreferredSize.Width);
        int h = Math.Max(Height, PreferredSize.Height);
        int margin = ThemePalette.Scale(this, 8);
        int x = Math.Clamp(cursorPos.X - (w / 2), work.Left + margin, Math.Max(work.Left + margin, work.Right - w - margin));
        int y = cursorPos.Y - h - ThemePalette.Scale(this, 14);
        if (y < work.Top + margin)
            y = Math.Min(cursorPos.Y + ThemePalette.Scale(this, 18), Math.Max(work.Top + margin, work.Bottom - h - margin));

        Location = new Point(x, y);
        if (!Visible)
            Show();
        ThemePalette.ClampFormToWorkingArea(this);
    }
}
