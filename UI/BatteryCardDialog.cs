// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Battery Card dialog displaying live charge status (including Sailing Mode pause),
/// event-driven Screen-On Time, Battery Passport wear history chart/forecast,
/// and an on-demand top process power consumer list.
/// </summary>
internal static class BatteryCardDialog
{
    private sealed class BatteryPassportChartControl : Control
    {
        private IReadOnlyList<BatteryPassportEntry> _entries = [];

        internal BatteryPassportChartControl()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }

        internal void SetEntries(IReadOnlyList<BatteryPassportEntry> entries)
        {
            _entries = entries ?? [];
            Invalidate();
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
            var pal = ThemePalette.Current;
            float scale = ThemePalette.DpiScaleOverrideForTest ?? (DeviceDpi / 96f);
            if (scale <= 0.1f) scale = 1f;

            using var bgBrush = new SolidBrush(pal.InputBackground);
            using var borderPen = new Pen(pal.Border, Math.Max(1f, scale));
            var bounds = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1f), Math.Max(1f, Height - 1f));
            g.FillRectangle(bgBrush, bounds);
            g.DrawRectangle(borderPen, bounds.X, bounds.Y, bounds.Width, bounds.Height);

            using var font = new Font("Segoe UI", Math.Max(9f, 10f * scale), FontStyle.Regular, GraphicsUnit.Pixel);
            using var mutedBrush = new SolidBrush(pal.MutedForeground);
            using var fgBrush = new SolidBrush(pal.Foreground);
            using var warnPen = new Pen(ThemePalette.WarningColor, Math.Max(1f, scale)) { DashStyle = DashStyle.Dash };

            float padL = 34f * scale;
            float padR = 10f * scale;
            float padT = 8f * scale;
            float padB = 18f * scale;
            var plot = new RectangleF(padL, padT, Math.Max(20f, Width - padL - padR), Math.Max(20f, Height - padT - padB));

            var ordered = _entries.OrderBy(x => x.RecordedUtc).ToList();
            if (ordered.Count < 2)
            {
                float y80 = plot.Y + plot.Height * 0.65f;
                g.DrawLine(warnPen, plot.Left, y80, plot.Right, y80);
                g.DrawString("80%", font, mutedBrush, 3f * scale, y80 - 6f * scale);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(
                    L.T("Копим историю замеров", "Collecting measurement history", "正在积累测量历史"),
                    font, mutedBrush, plot, sf);
                return;
            }

            double minVal = ordered.Min(x => Math.Clamp(100.0 * x.FullMwh / Math.Max(1, x.DesignedMwh), 0.0, 105.0));
            double minAxis = Math.Min(70.0, Math.Floor((minVal - 5.0) / 5.0) * 5.0);
            double maxAxis = Math.Max(100.0, ordered.Max(x => Math.Clamp(100.0 * x.FullMwh / Math.Max(1, x.DesignedMwh), 0.0, 105.0)));
            double span = Math.Max(5.0, maxAxis - minAxis);

            float MapY(double pct) => plot.Y + (float)((1.0 - Math.Clamp((pct - minAxis) / span, 0.0, 1.0)) * plot.Height);

            float yLine80 = MapY(80.0);
            g.DrawLine(warnPen, plot.Left, yLine80, plot.Right, yLine80);
            g.DrawString("80%", font, mutedBrush, 3f * scale, Math.Clamp(yLine80 - 6f * scale, 1f, Height - 14f * scale));
            g.DrawString($"{maxAxis:0}%", font, mutedBrush, 3f * scale, Math.Max(1f, plot.Top - 3f * scale));

            double t0 = ordered[0].RecordedUtc.Ticks;
            double tSpan = Math.Max(1.0, ordered[^1].RecordedUtc.Ticks - t0);
            var pts = ordered.Select(e0 =>
            {
                double pct = Math.Clamp(100.0 * e0.FullMwh / Math.Max(1, e0.DesignedMwh), 0.0, 105.0);
                float x = plot.X + (float)((e0.RecordedUtc.Ticks - t0) / tSpan * plot.Width);
                return new PointF(x, MapY(pct));
            }).ToArray();

            using var linePen = new Pen(pal.Accent, Math.Max(1.6f, 2f * scale));
            using var dotBrush = new SolidBrush(pal.Accent);
            g.DrawLines(linePen, pts);
            float r = 2.6f * scale;
            foreach (var p in pts)
                g.FillEllipse(dotBrush, p.X - r, p.Y - r, r * 2f, r * 2f);

            string startLbl = ordered[0].RecordedUtc.ToLocalTime().ToString("dd.MM");
            string endLbl = ordered[^1].RecordedUtc.ToLocalTime().ToString("dd.MM");
            g.DrawString(startLbl, font, mutedBrush, plot.Left, plot.Bottom + 2f * scale);
            var endSz = g.MeasureString(endLbl, font);
            g.DrawString(endLbl, font, fgBrush, plot.Right - endSz.Width, plot.Bottom + 2f * scale);
        }
    }

    internal sealed record BatteryCardStaticSnapshot(
        int? ChargePercent,
        bool OnAc,
        BatteryChargePresentationState PresentationState,
        int? LimitStart,
        int? LimitEnd,
        double? Watts,
        int? EtaMinutes,
        int? TargetPercent,
        int? HealthPercent,
        int? WearPercent,
        int? Cycles,
        int? BatteryTempC,
        ScreenOnSnapshot ScreenOn,
        BatteryProtectionMode? ActiveMode = null);

    internal static Func<ScreenOnSnapshot>? ScreenOnSnapshotProvider { get; set; }

    internal static void Show(IWin32Window? owner, Action<string>? notify = null)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = BuildFormCore(staticSnapshotOverride: null, sampleConsumersOnShown: true, presetConsumers: null, presetHistory: null, notify);
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed && !ownerForm.Disposing)
        {
            form.TopMost = ownerForm.TopMost;
            form.StartPosition = FormStartPosition.CenterParent;
        }
        form.Shown += (_, _) =>
        {
            form.Activate();
            form.BringToFront();
        };
        _ = ThemePalette.ShowDialogSafe(form, safeOwner);
        ProcessEfficiency.TrimWorkingSet();
    }

    internal static Form BuildDialogForTest(
        BatteryCardStaticSnapshot? snapshot = null,
        IReadOnlyList<PowerConsumerEntry>? presetConsumers = null,
        IReadOnlyList<BatteryPassportEntry>? presetHistory = null)
    {
        var sampleSnap = snapshot ?? new BatteryCardStaticSnapshot(
            ChargePercent: 80,
            OnAc: true,
            PresentationState: BatteryChargePresentationState.PausedByLimit,
            LimitStart: 70,
            LimitEnd: 90,
            Watts: 0.0,
            EtaMinutes: null,
            TargetPercent: 90,
            HealthPercent: 88,
            WearPercent: 12,
            Cycles: 142,
            BatteryTempC: 30,
            ScreenOn: new ScreenOnSnapshot(
                TodayTotal: new TimeSpan(4, 35, 0),
                TodayOnBattery: new TimeSpan(2, 10, 0),
                CurrentBatteryCycle: new TimeSpan(1, 25, 0),
                TodayOnAc: new TimeSpan(2, 25, 0),
                IsDisplayOn: true,
                IsOnBattery: false,
                UnplugBatteryPercent: 85),
            ActiveMode: BatteryProtectionMode.Office);

        var sampleConsumers = presetConsumers ??
        [
            new PowerConsumerEntry("chrome", 14, 12.4, L.T("Браузер", "Browser", "浏览器")),
            new PowerConsumerEntry("Code", 8, 6.2, L.T("Редактор кода", "Code editor", "代码编辑器")),
            new PowerConsumerEntry("Teams", 3, 2.8, L.T("Видеосвязь", "Calls", "视频会议"))
        ];

        var sampleHistory = presetHistory ??
        [
            new BatteryPassportEntry(DateTime.UtcNow.AddDays(-120), 70500, 75000, 94, 82),
            new BatteryPassportEntry(DateTime.UtcNow.AddDays(-80), 69000, 75000, 92, 102),
            new BatteryPassportEntry(DateTime.UtcNow.AddDays(-40), 67500, 75000, 90, 122),
            new BatteryPassportEntry(DateTime.UtcNow, 66000, 75000, 88, 142)
        ];

        return BuildFormCore(sampleSnap, sampleConsumersOnShown: false, presetConsumers: sampleConsumers, presetHistory: sampleHistory, notify: null);
    }

    private static BatteryCardStaticSnapshot CaptureLiveStaticSnapshot()
    {
        var ps = SystemInformation.PowerStatus;
        bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
        int? chargePct = ps.BatteryLifePercent is >= 0f and <= 1f
            ? Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100f), 0, 100)
            : null;
        var health = ExtendedTools.BatteryHealthReader.Read();
        if (health.HasValue)
            BatteryInsightsService.TryRecordPassportSnapshot(health);
        var live = ExtendedTools.BatteryHealthReader.ReadLiveStatus();
        var activeMode = HardwareSettings.BatteryProtection;
        bool chargeOnceActive = HardwareSettings.ChargeOnceReturnMode.HasValue;
        bool inCalibrationHold = chargeOnceActive && HardwareSettings.ChargeOnceFullReachedUtc.HasValue;

        var parsed = HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var hwSnap);
        int? ecStart = parsed ? hwSnap.ChargeStart : null;
        int? ecEnd = parsed ? hwSnap.ChargeEnd : null;
        int? batTempC = parsed && !DiagnosticsService.IsThermalSampleStaleAfterResume(hwSnap.SampledAt) && hwSnap.IsFresh
            ? hwSnap.BatteryTemperature
            : null;

        int? limitStart = ecStart;
        int? limitEnd = ecEnd;
        if ((!limitStart.HasValue || !limitEnd.HasValue || (limitStart == 0 && limitEnd == 0)) && activeMode.HasValue)
            (limitStart, limitEnd) = BatteryProtectionController.Thresholds(activeMode.Value);

        int targetPct = chargeOnceActive ? 100 : (limitEnd is > 0 ? limitEnd.Value : 100);
        int? etaMin = live is { IsCharging: true }
            ? ExtendedTools.BatteryHealthReader.CalculateChargeEtaMinutes(
                live.Value.CapacityMwh, live.Value.FullMwh ?? health?.FullMwh, live.Value.RateMw, targetPct)
            : null;

        var state = BatteryProtectionService.EvaluateChargePresentationState(
            onAc: live?.OnAc ?? onAc,
            isCharging: live?.IsCharging ?? ((ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0),
            isDischarging: live?.IsDischarging ?? false,
            batteryPercent: chargePct,
            batteryWatts: live?.Watts,
            activeMode: activeMode,
            ecChargeStart: ecStart,
            ecChargeEnd: ecEnd,
            chargeOnceActive: chargeOnceActive,
            inCalibrationHold: inCalibrationHold);

        var screenOn = ScreenOnSnapshotProvider?.Invoke() ?? new ScreenOnSnapshot(
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, true, !onAc, null);

        return new BatteryCardStaticSnapshot(
            ChargePercent: chargePct,
            OnAc: live?.OnAc ?? onAc,
            PresentationState: state,
            LimitStart: limitStart,
            LimitEnd: limitEnd,
            Watts: live?.Watts,
            EtaMinutes: etaMin,
            TargetPercent: targetPct,
            HealthPercent: health?.HealthPercent,
            WearPercent: health?.WearPercent,
            Cycles: health?.Cycles,
            BatteryTempC: batTempC,
            ScreenOn: screenOn,
            ActiveMode: activeMode);
    }

    private static string FormatBatteryCardBody(BatteryCardStaticSnapshot s)
    {
        var sb = new StringBuilder();
        string pct = s.ChargePercent.HasValue ? $"{s.ChargePercent.Value}%" : "?";
        string banner = BatteryProtectionService.FormatChargePresentationBanner(s.PresentationState, s.LimitStart, s.LimitEnd);
        sb.AppendLine(L.T($"Заряд: {pct} — {banner}", $"Charge: {pct} — {banner}", $"电量：{pct} — {banner}"));

        if (s.Watts.HasValue)
        {
            string wText = Math.Abs(s.Watts.Value) < 0.05
                ? L.T("0.0 Вт (покой)", "0.0 W (idle)", "0.0 W（待机）")
                : $"{(s.Watts.Value > 0 ? "+" : "")}{s.Watts.Value:0.0} {L.T("Вт", "W", "W")}";
            string etaText = s.EtaMinutes.HasValue && s.TargetPercent.HasValue
                ? L.T($" • до {s.TargetPercent.Value}%: {ExtendedTools.BatteryHealthReader.FormatEta(s.EtaMinutes.Value)}",
                      $" • to {s.TargetPercent.Value}%: {ExtendedTools.BatteryHealthReader.FormatEta(s.EtaMinutes.Value)}",
                      $" • 充至 {s.TargetPercent.Value}%：{ExtendedTools.BatteryHealthReader.FormatEta(s.EtaMinutes.Value)}")
                : "";
            sb.AppendLine(L.T("Мощность: ", "Power: ", "功率：") + wText + etaText);
        }

        if (s.HealthPercent.HasValue)
        {
            string cyc = s.Cycles.HasValue
                ? L.T($", циклов: {s.Cycles.Value}", $", cycles: {s.Cycles.Value}", $"，循环：{s.Cycles.Value}")
                : "";
            sb.AppendLine(L.T(
                $"Здоровье: {s.HealthPercent.Value}% (износ {s.WearPercent ?? Math.Max(0, 100 - s.HealthPercent.Value)}%{cyc})",
                $"Health: {s.HealthPercent.Value}% (wear {s.WearPercent ?? Math.Max(0, 100 - s.HealthPercent.Value)}%{cyc})",
                $"健康度：{s.HealthPercent.Value}%（损耗 {s.WearPercent ?? Math.Max(0, 100 - s.HealthPercent.Value)}%{cyc}）"));
        }

        if (s.BatteryTempC.HasValue)
            sb.AppendLine(L.T($"Температура батареи: {s.BatteryTempC.Value}°C", $"Battery temperature: {s.BatteryTempC.Value}°C", $"电池温度：{s.BatteryTempC.Value}°C"));

        return sb.ToString().TrimEnd();
    }

    private static string FormatScreenOnBody(ScreenOnSnapshot so)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T(
            $"Сегодня всего: {ScreenOnTimeService.FormatDuration(so.TodayTotal)}",
            $"Today total: {ScreenOnTimeService.FormatDuration(so.TodayTotal)}",
            $"今日总计：{ScreenOnTimeService.FormatDuration(so.TodayTotal)}"));
        sb.AppendLine(L.T(
            $"От батареи сегодня: {ScreenOnTimeService.FormatDuration(so.TodayOnBattery)}",
            $"On battery today: {ScreenOnTimeService.FormatDuration(so.TodayOnBattery)}",
            $"今日电池亮屏：{ScreenOnTimeService.FormatDuration(so.TodayOnBattery)}"));
        string unplug = so.UnplugBatteryPercent.HasValue
            ? L.T($" (с {so.UnplugBatteryPercent.Value}%)", $" (since {so.UnplugBatteryPercent.Value}%)", $"（自 {so.UnplugBatteryPercent.Value}%）")
            : "";
        sb.AppendLine(L.T(
            $"Текущий цикл от батареи: {ScreenOnTimeService.FormatDuration(so.CurrentBatteryCycle)}{unplug}",
            $"Current battery cycle: {ScreenOnTimeService.FormatDuration(so.CurrentBatteryCycle)}{unplug}",
            $"本次电池亮屏：{ScreenOnTimeService.FormatDuration(so.CurrentBatteryCycle)}{unplug}"));
        sb.Append(L.T(
            $"От сети сегодня: {ScreenOnTimeService.FormatDuration(so.TodayOnAc)}",
            $"On AC today: {ScreenOnTimeService.FormatDuration(so.TodayOnAc)}",
            $"今日插电亮屏：{ScreenOnTimeService.FormatDuration(so.TodayOnAc)}"));
        return sb.ToString();
    }

    private static string FormatConsumersBody(IReadOnlyList<PowerConsumerEntry> list)
    {
        if (list.Count == 0)
        {
            return L.T(
                "Высокой фоновой активности сейчас не обнаружено.",
                "No notable background CPU activity detected right now.",
                "当前未检测到明显的后台耗电进程。");
        }

        var sb = new StringBuilder();
        foreach (var item in list)
        {
            string count = item.InstanceCount > 1 ? $" ×{item.InstanceCount}" : "";
            string role = string.IsNullOrWhiteSpace(item.KnownRole) ? "" : $" — {item.KnownRole}";
            sb.AppendLine($"• {item.ProcessName}{count}: {item.CpuPercent:0.0}% CPU{role}");
        }
        return sb.ToString().TrimEnd();
    }

    private static Form BuildFormCore(
        BatteryCardStaticSnapshot? staticSnapshotOverride,
        bool sampleConsumersOnShown,
        IReadOnlyList<PowerConsumerEntry>? presetConsumers,
        IReadOnlyList<BatteryPassportEntry>? presetHistory,
        Action<string>? notify)
    {
        var form = new Form
        {
            Text = L.T("Карточка батареи", "Battery Card", "电池详情卡"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 12, 10, 12, 10);

        int colInnerWidth = ThemePalette.Scale(form, 316);
        var scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true
        };
        var root = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

        Panel CreateCard(string title, Control bodyControl, Label? hintLabel = null, Padding? margin = null, Label? extraLabel = null)
        {
            var card = new Panel
            {
                Tag = "card",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = ThemePalette.ScalePadding(form, 10, 8, 10, 9),
                Margin = margin ?? ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(colInnerWidth, 0),
                Tag = "card"
            };
            var lblTitle = new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(colInnerWidth, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
            };
            flow.Controls.Add(lblTitle);
            if (bodyControl is Label lbl)
            {
                lbl.AutoSize = true;
                lbl.MaximumSize = new Size(colInnerWidth, 0);
            }
            flow.Controls.Add(bodyControl);
            if (extraLabel is not null)
            {
                extraLabel.AutoSize = true;
                extraLabel.MaximumSize = new Size(colInnerWidth, 0);
                extraLabel.Margin = ThemePalette.ScalePadding(form, 0, 5, 0, 0);
                flow.Controls.Add(extraLabel);
            }
            if (hintLabel is not null)
            {
                hintLabel.Font = ThemePalette.SmallFont;
                hintLabel.Tag = "muted";
                hintLabel.AutoSize = true;
                hintLabel.MaximumSize = new Size(colInnerWidth, 0);
                hintLabel.Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0);
                flow.Controls.Add(hintLabel);
            }
            card.SizeChanged += (_, _) =>
            {
                if (!form.IsHandleCreated || card.ClientSize.Width <= ThemePalette.Scale(form, 180))
                    return;
                int avail = Math.Max(ThemePalette.Scale(form, 140), card.ClientSize.Width - card.Padding.Horizontal - 4);
                int maxW = Math.Min(colInnerWidth, avail);
                flow.MaximumSize = new Size(maxW, 0);
                lblTitle.MaximumSize = new Size(maxW, 0);
                if (bodyControl is Label bLbl) bLbl.MaximumSize = new Size(maxW, 0);
                else if (bodyControl.Width > maxW) bodyControl.Width = maxW;
                if (extraLabel is not null) extraLabel.MaximumSize = new Size(maxW, 0);
                if (hintLabel is not null) hintLabel.MaximumSize = new Size(maxW, 0);
            };
            card.Controls.Add(flow);
            return card;
        }

        var initialSnap = staticSnapshotOverride ?? CaptureLiveStaticSnapshot();
        var initialHistory = presetHistory ?? BatteryInsightsService.LoadPassportHistory();
        var initialForecast = BatteryInsightsService.ComputeWearForecast(initialHistory);

        var lblStatusBody = new Label { Text = FormatBatteryCardBody(initialSnap) };
        var lblScreenBody = new Label { Text = FormatScreenOnBody(initialSnap.ScreenOn) };
        var lblScreenHint = new Label
        {
            Text = L.T(
                "Учёт по системным событиям питания и экрана (0% нагрузки).",
                "Tracked via Windows display & power events (0% idle load).",
                "通过系统屏幕与电源事件统计（零后台开销）。")
        };

        var passportChart = new BatteryPassportChartControl
        {
            Width = colInnerWidth,
            Height = ThemePalette.Scale(form, 82),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2)
        };
        passportChart.SetEntries(initialHistory);
        var lblForecast = new Label
        {
            Text = BatteryInsightsService.FormatForecastText(initialForecast),
            Font = ThemePalette.SmallBoldFont
        };
        var lblHabitTip = new Label
        {
            Text = BatteryInsightsService.BuildChargingHabitTip(
                initialSnap.ActiveMode, initialSnap.HealthPercent, initialSnap.BatteryTempC, initialSnap.OnAc)
        };

        var lblConsumersBody = new Label
        {
            Text = presetConsumers is not null
                ? FormatConsumersBody(presetConsumers)
                : L.T("Замер активности процессов…", "Sampling active processes…", "正在采样活跃进程…")
        };

        var mLeft = ThemePalette.ScalePadding(form, 0, 0, 5, 8);
        var mRight = ThemePalette.ScalePadding(form, 5, 0, 0, 8);
        root.Controls.Add(CreateCard(L.T("Состояние батареи", "Battery Status", "电池状态"), lblStatusBody, margin: mLeft), 0, 0);
        root.Controls.Add(CreateCard(L.T("Время работы экрана (Screen-On)", "Screen-On Time", "亮屏时间 (Screen-On)"), lblScreenBody, lblScreenHint, margin: mRight), 1, 0);
        root.Controls.Add(CreateCard(L.T("Паспорт батареи (история износа)", "Battery Passport (wear history)", "电池档案（损耗历史）"), passportChart, lblHabitTip, margin: mLeft, extraLabel: lblForecast), 0, 1);
        root.Controls.Add(CreateCard(L.T("Топ энергоёмких процессов", "Top Power Consumers", "高耗电进程排行"), lblConsumersBody, margin: mRight), 1, 1);

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            DialogResult = DialogResult.Cancel
        };
        var btnRefresh = new Button
        {
            Text = L.T("Обновить", "Refresh", "刷新"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        var btnReport = new Button
        {
            Text = L.T("Отчёт Windows (batteryreport)", "Windows batteryreport", "Windows 电池报告"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };

        using var cts = new CancellationTokenSource();
        form.FormClosed += (_, _) =>
        {
            try { cts.Cancel(); } catch { }
        };

        async Task RefreshAsync()
        {
            if (form.IsDisposed || form.Disposing)
                return;

            btnRefresh.Enabled = false;
            try
            {
                var snap = staticSnapshotOverride ?? CaptureLiveStaticSnapshot();
                var history = presetHistory ?? BatteryInsightsService.LoadPassportHistory();
                var forecast = BatteryInsightsService.ComputeWearForecast(history);
                lblStatusBody.Text = FormatBatteryCardBody(snap);
                lblScreenBody.Text = FormatScreenOnBody(snap.ScreenOn);
                passportChart.SetEntries(history);
                lblForecast.Text = BatteryInsightsService.FormatForecastText(forecast);
                lblHabitTip.Text = BatteryInsightsService.BuildChargingHabitTip(
                    snap.ActiveMode, snap.HealthPercent, snap.BatteryTempC, snap.OnAc);
                lblConsumersBody.Text = L.T("Замер активности процессов…", "Sampling active processes…", "正在采样活跃进程…");
                ThemePalette.EnsureFormFitsContent(form);
                ThemePalette.ClampFormToWorkingArea(form);

                var top = await BatteryInsightsService.SampleTopConsumersAsync(ct: cts.Token);
                if (form.IsDisposed || form.Disposing || cts.IsCancellationRequested)
                    return;

                lblConsumersBody.Text = FormatConsumersBody(top);
                ThemePalette.EnsureFormFitsContent(form);
                ThemePalette.ClampFormToWorkingArea(form);
            }
            catch (Exception ex)
            {
                AppLog.Error("BatteryCardDialog refresh failed", ex);
                notify?.Invoke(L.T("Не удалось обновить данные батареи.", "Failed to refresh battery card.", "无法刷新电池详情。"));
            }
            finally
            {
                if (!btnRefresh.IsDisposed)
                    btnRefresh.Enabled = true;
            }
        }

        btnRefresh.Click += async (_, _) => await RefreshAsync();
        btnReport.Click += (_, _) => ExtendedTools.OpenWindowsBatteryReport();

        footer.Controls.AddRange([btnClose, btnRefresh, btnReport]);
        root.Controls.Add(footer, 0, 2);
        root.SetColumnSpan(footer, 2);

        scrollHost.Controls.Add(root);
        form.Controls.Add(scrollHost);
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += async (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
            if (sampleConsumersOnShown)
                await RefreshAsync();
        };
        form.DpiChanged += (_, _) =>
        {
            int nextColW = ThemePalette.Scale(form, 316);
            passportChart.Size = new Size(nextColW, ThemePalette.Scale(form, 82));
            passportChart.Invalidate();
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }
}
