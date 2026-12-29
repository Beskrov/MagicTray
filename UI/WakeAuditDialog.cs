// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Visual Modern Standby (S0) wake audit dialog showing /lastwake, /requests,
/// wake-armed devices, and GUID_CONNECTIVITY_IN_STANDBY controls.
/// </summary>
internal static class WakeAuditDialog
{
    internal static void Show(IWin32Window? owner, Action<string>? notify = null)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = BuildFormCore(sampleOverride: null, notify);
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

    internal static Form BuildDialogForTest(WakeAuditReport? sample = null)
    {
        var report = sample ?? new WakeAuditReport(
            LastWakeSummary: L.T("Последнее пробуждение: открытие крышки", "Last wake source: lid open", "上次唤醒来源：开盖"),
            LastWakeDetails:
            [
                L.T("Тип: устройство", "Type: Device", "类型：设备"),
                L.T("Описание: ACPI Lid", "Description: ACPI Lid", "描述：ACPI Lid")
            ],
            ActiveRequests:
            [
                new PowerRequestItem("SYSTEM", "[PROCESS] chrome.exe", "Playing audio"),
                new PowerRequestItem("EXECUTION", "[SERVICE] BITS", "Background download")
            ],
            WakeArmedDevices: ["HID Keyboard Device", "Goodix Fingerprint Sensor"],
            RequestsRequiresAdmin: false,
            DcStandbyNetwork: StandbyConnectivityMode.Disabled,
            CapturedAt: new DateTime(2026, 12, 20, 12, 0, 0));

        return BuildFormCore(report, notify: null);
    }

    private static string FormatLastWakeBody(WakeAuditReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(r.LastWakeSummary);
        foreach (string line in r.LastWakeDetails.Take(6))
            sb.AppendLine($"• {line}");
        return sb.ToString().TrimEnd();
    }

    private static string FormatRequestsBody(WakeAuditReport r)
    {
        if (r.RequestsRequiresAdmin)
        {
            return L.T(
                "Для просмотра активных блокировок сна (powercfg /requests) требуются права администратора.\nОстальные разделы работают без повышения прав.",
                "Administrator privileges are required to list active sleep blockers (powercfg /requests).\nOther sections work without elevation.",
                "查看活跃休眠阻止项 (powercfg /requests) 需要管理员权限。\n其余诊断项目无需提权。");
        }

        if (r.ActiveRequests.Count == 0)
        {
            return L.T(
                "✓ Активных блокировок нет — ничто не мешает ноутбуку засыпать.",
                "✓ No active sleep blockers detected.",
                "✓ 未检测到阻止系统休眠的项目。");
        }

        var sb = new StringBuilder();
        foreach (var item in r.ActiveRequests.Take(10))
        {
            string reason = string.IsNullOrWhiteSpace(item.Reason) ? "" : $" — {item.Reason}";
            sb.AppendLine($"• [{item.Category}] {item.Caller}{reason}");
        }
        return sb.ToString().TrimEnd();
    }

    private static string FormatDevicesBody(WakeAuditReport r)
    {
        if (r.WakeArmedDevices.Count == 0)
        {
            return L.T(
                "Нет устройств, которым разрешено будить ноутбук.",
                "No devices are currently armed to wake this laptop.",
                "当前没有允许唤醒电脑的设备。");
        }

        var sb = new StringBuilder();
        foreach (string dev in r.WakeArmedDevices.Take(10))
            sb.AppendLine($"• {dev}");
        return sb.ToString().TrimEnd();
    }

    private static Form BuildFormCore(WakeAuditReport? sampleOverride, Action<string>? notify)
    {
        var report = sampleOverride ?? ModernStandbyService.CaptureAuditReport();

        var form = new Form
        {
            Text = L.T("Аудит пробуждений (Modern Standby)", "Wake Audit (Modern Standby)", "唤醒审计（现代待机）"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        int innerWidth = ThemePalette.Scale(form, 520);
        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };

        Panel CreateCard(string title, params Control[] controls)
        {
            var card = new Panel
            {
                Tag = "card",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = ThemePalette.ScalePadding(form, 12, 9, 12, 10),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Tag = "card"
            };
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(innerWidth, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 5)
            });
            foreach (var c in controls)
            {
                if (c is Label lbl)
                {
                    lbl.AutoSize = true;
                    lbl.MaximumSize = new Size(innerWidth, 0);
                }
                flow.Controls.Add(c);
            }
            card.Controls.Add(flow);
            return card;
        }

        var lblLastWake = new Label { Text = FormatLastWakeBody(report) };
        var lblRequests = new Label { Text = FormatRequestsBody(report) };
        var lblDevices = new Label { Text = FormatDevicesBody(report), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6) };

        var netRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
        };
        netRow.Controls.Add(new Label
        {
            Text = L.T("Сеть во сне (от батареи):", "Standby network (battery):", "电池待机联网："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 6, 0)
        });

        var netButtons = new List<(StandbyConnectivityMode Mode, Button Btn)>();
        void SyncNetButtons(StandbyConnectivityMode activeMode)
        {
            foreach (var (mode, btn) in netButtons)
            {
                btn.Tag = mode == activeMode ? "primary" : null;
                ThemePalette.Apply(btn);
            }
        }

        foreach (var mode in new[]
        {
            StandbyConnectivityMode.Disabled,
            StandbyConnectivityMode.WindowsManaged,
            StandbyConnectivityMode.Enabled
        })
        {
            var captured = mode;
            var b = new Button
            {
                Text = ModernStandbyService.FormatConnectivityMode(captured),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 2)
            };
            b.Click += (_, _) =>
            {
                if (ModernStandbyService.SetConnectivityInStandby(captured, onAc: false))
                {
                    report = report with { DcStandbyNetwork = captured };
                    SyncNetButtons(captured);
                    notify?.Invoke(L.T(
                        $"Сеть во сне от батареи: {ModernStandbyService.FormatConnectivityMode(captured)}.",
                        $"Standby network on battery: {ModernStandbyService.FormatConnectivityMode(captured)}.",
                        $"电池待机联网：{ModernStandbyService.FormatConnectivityMode(captured)}。"));
                }
            };
            netButtons.Add((captured, b));
            netRow.Controls.Add(b);
        }
        SyncNetButtons(report.DcStandbyNetwork);

        root.Controls.Add(CreateCard(L.T("Последнее пробуждение", "Last Wake Source", "上次唤醒来源"), lblLastWake), 0, 0);
        root.Controls.Add(CreateCard(L.T("Активные блокировки сна", "Active Sleep Blockers", "活跃休眠阻止项"), lblRequests), 0, 1);
        var cbWifiSleep = new CheckBox
        {
            Text = L.T(
                "Отключать Wi-Fi во сне и включать после пробуждения (не трогать во время игр)",
                "Auto-disable Wi-Fi during sleep & restore on wake (blocked during active games)",
                "睡眠时自动关闭 Wi-Fi 并在唤醒后恢复（游戏期间禁止自动切换）"),
            Checked = HardwareSettings.WifiAutoOffOnSleep,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new Size(innerWidth - ThemePalette.Scale(form, 18), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
        };
        cbWifiSleep.CheckedChanged += (_, _) =>
        {
            HardwareSettings.WifiAutoOffOnSleep = cbWifiSleep.Checked;
            if (!cbWifiSleep.Checked)
                HardwareSettings.WifiAutoRestorePending = false;
        };
        root.Controls.Add(CreateCard(L.T("Устройства пробуждения и сеть во сне", "Wake-Armed Devices & Standby Network", "唤醒设备与待机联网"), lblDevices, netRow, cbWifiSleep), 0, 2);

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
        var btnCopy = new Button
        {
            Text = L.T("Скопировать отчёт", "Copy report", "复制报告"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        var btnRefresh = new Button
        {
            Text = L.T("Обновить", "Refresh", "刷新"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };

        btnCopy.Click += (_, _) =>
        {
            Clipboard.SetText(ModernStandbyService.FormatAuditReportText(report));
            notify?.Invoke(L.T("Аудит пробуждений скопирован в буфер.", "Wake audit report copied.", "唤醒审计报告已复制。"));
        };
        btnRefresh.Click += async (_, _) =>
        {
            if (form.IsDisposed || form.Disposing)
                return;
            btnRefresh.Enabled = false;
            try
            {
                var updated = await Task.Run(() => sampleOverride ?? ModernStandbyService.CaptureAuditReport());
                if (form.IsDisposed || form.Disposing)
                    return;
                report = updated;
                lblLastWake.Text = FormatLastWakeBody(report);
                lblRequests.Text = FormatRequestsBody(report);
                lblDevices.Text = FormatDevicesBody(report);
                SyncNetButtons(report.DcStandbyNetwork);
                ThemePalette.EnsureFormFitsContent(form);
                ThemePalette.ClampFormToWorkingArea(form);
            }
            finally
            {
                if (!btnRefresh.IsDisposed)
                    btnRefresh.Enabled = true;
            }
        };

        footer.Controls.AddRange([btnClose, btnCopy, btnRefresh]);
        root.Controls.Add(footer, 0, 3);

        form.Controls.Add(root);
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }
}
