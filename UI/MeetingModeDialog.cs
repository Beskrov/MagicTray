// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Configuration dialog for reversible Meeting Mode (preferred headset, quiet profile,
/// Do Not Disturb, persistent mic status indicator & opacity).
/// </summary>
internal static class MeetingModeDialog
{
    internal static Form BuildDialogForTest()
        => CreateDialogCore(service: null, forLayoutTest: true);

    internal static void ShowModal(IWin32Window? owner, MeetingModeService service)
    {
        using var form = CreateDialogCore(service, forLayoutTest: false);
        _ = ThemePalette.ShowDialogSafe(form, owner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateDialogCore(MeetingModeService? service, bool forLayoutTest)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Режим созвона", "MagicTray — Meeting Mode", "MagicTray — 会议模式"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0)
        };

        int maxW = ThemePalette.Scale(form, 400);
        root.Controls.Add(new Label
        {
            Text = L.T(
                "Одним нажатием переключает звук на выбранную гарнитуру, включает тихий профиль, отключает всплывающие уведомления Windows и показывает индикатор микрофона. При выключении всё возвращается обратно.",
                "One click switches to your headset, applies the Quiet profile, pauses Windows toast alerts, and shows a mic status pill. Everything restores cleanly when turned off.",
                "一键切换耳机、应用安静方案、暂停 Windows 弹窗通知并显示麦克风状态浮标，关闭后自动恢复原状。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        });

        IReadOnlyList<AudioOutputEndpoint> outputs = forLayoutTest
            ? [new("mock-out", "Headphones (Mock Headset)", AudioEndpointKind.Headphones)]
            : AudioOutputSwitchService.ListActiveRenderEndpoints(out _);
        IReadOnlyList<AudioInputEndpoint> inputs = forLayoutTest
            ? [new("mock-in", "Microphone (Mock Headset)", false)]
            : AudioInputSwitchService.ListActiveCaptureEndpoints(out _);

        var cmbOut = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = ThemePalette.Scale(form, 260) };
        cmbOut.Items.Add(L.T("Не менять выход", "Do not switch output", "不切换输出设备"));
        int selOut = 0;
        for (int i = 0; i < outputs.Count; i++)
        {
            cmbOut.Items.Add(outputs[i].FriendlyName);
            if (string.Equals(outputs[i].Id, HardwareSettings.MeetingPreferredOutputId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(AudioDeviceWatcherService.NormalizeEndpointName(outputs[i].FriendlyName),
                                 AudioDeviceWatcherService.NormalizeEndpointName(HardwareSettings.MeetingPreferredOutputName),
                                 StringComparison.Ordinal))
            {
                selOut = i + 1;
            }
        }
        cmbOut.SelectedIndex = selOut;

        var cmbIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = ThemePalette.Scale(form, 260) };
        cmbIn.Items.Add(L.T("Не менять микрофон", "Do not switch mic", "不切换麦克风"));
        int selIn = 0;
        for (int i = 0; i < inputs.Count; i++)
        {
            cmbIn.Items.Add(inputs[i].FriendlyName);
            if (string.Equals(inputs[i].Id, HardwareSettings.MeetingPreferredInputId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(AudioDeviceWatcherService.NormalizeEndpointName(inputs[i].FriendlyName),
                                 AudioDeviceWatcherService.NormalizeEndpointName(HardwareSettings.MeetingPreferredInputName),
                                 StringComparison.Ordinal))
            {
                selIn = i + 1;
            }
        }
        cmbIn.SelectedIndex = selIn;

        var devTable = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        devTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        devTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        devTable.Controls.Add(new Label { Text = L.T("Гарнитура (выход):", "Headset (output):", "耳机（输出）："), AutoSize = true, Anchor = AnchorStyles.Left, Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 6) }, 0, 0);
        devTable.Controls.Add(cmbOut, 1, 0);
        devTable.Controls.Add(new Label { Text = L.T("Микрофон:", "Microphone:", "麦克风："), AutoSize = true, Anchor = AnchorStyles.Left, Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 4) }, 0, 1);
        devTable.Controls.Add(cmbIn, 1, 1);
        root.Controls.Add(devTable);

        var cbQuiet = new CheckBox
        {
            Text = L.T("Включать тихий системный профиль (слот 2)", "Apply Quiet system profile (slot 2)", "启用安静系统方案（槽位 2）"),
            Checked = HardwareSettings.MeetingUseQuietProfile,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var cbDnd = new CheckBox
        {
            Text = L.T("Включать «Не беспокоить» (пауза уведомлений Windows)", "Enable Do Not Disturb (pause Windows toast alerts)", "启用勿扰模式（暂停 Windows 弹窗通知）"),
            Checked = HardwareSettings.MeetingEnableDnd,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var cbOverlay = new CheckBox
        {
            Text = L.T("Показывать мини-индикатор состояния микрофона", "Show persistent mic status indicator pill", "显示麦克风状态迷你浮标"),
            Checked = HardwareSettings.MeetingShowMicOverlay,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };

        var opRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 18, 0, 0, 10) };
        var lblOp = new Label { Text = L.T("Прозрачность:", "Opacity:", "不透明度："), AutoSize = true, Anchor = AnchorStyles.Left, Margin = ThemePalette.ScalePadding(form, 0, 6, 6, 0) };
        var trkOp = new TrackBar
        {
            Minimum = 35,
            Maximum = 100,
            TickFrequency = 15,
            Value = HardwareSettings.MeetingMicOverlayOpacityPercent,
            Enabled = cbOverlay.Checked,
            AutoSize = false,
            Size = new Size(ThemePalette.Scale(form, 160), ThemePalette.Scale(form, 28))
        };
        var lblOpVal = new Label { Text = $"{trkOp.Value}%", AutoSize = true, Anchor = AnchorStyles.Left, Margin = ThemePalette.ScalePadding(form, 6, 6, 0, 0) };
        cbOverlay.CheckedChanged += (_, _) =>
        {
            trkOp.Enabled = cbOverlay.Checked;
            HardwareSettings.MeetingShowMicOverlay = cbOverlay.Checked;
            service?.SyncOverlay();
        };
        trkOp.Scroll += (_, _) =>
        {
            lblOpVal.Text = $"{trkOp.Value}%";
            HardwareSettings.MeetingMicOverlayOpacityPercent = trkOp.Value;
            service?.SyncOverlay();
        };
        opRow.Controls.AddRange([lblOp, trkOp, lblOpVal]);

        root.Controls.AddRange([cbQuiet, cbDnd, cbOverlay, opRow]);

        void SaveChoices()
        {
            if (cmbOut.SelectedIndex <= 0)
            {
                HardwareSettings.MeetingPreferredOutputId = null;
                HardwareSettings.MeetingPreferredOutputName = null;
            }
            else
            {
                var o = outputs[cmbOut.SelectedIndex - 1];
                HardwareSettings.MeetingPreferredOutputId = o.Id;
                HardwareSettings.MeetingPreferredOutputName = o.FriendlyName;
            }
            if (cmbIn.SelectedIndex <= 0)
            {
                HardwareSettings.MeetingPreferredInputId = null;
                HardwareSettings.MeetingPreferredInputName = null;
            }
            else
            {
                var inp = inputs[cmbIn.SelectedIndex - 1];
                HardwareSettings.MeetingPreferredInputId = inp.Id;
                HardwareSettings.MeetingPreferredInputName = inp.FriendlyName;
            }
            HardwareSettings.MeetingUseQuietProfile = cbQuiet.Checked;
            HardwareSettings.MeetingEnableDnd = cbDnd.Checked;
            HardwareSettings.MeetingShowMicOverlay = cbOverlay.Checked;
            HardwareSettings.MeetingMicOverlayOpacityPercent = trkOp.Value;
        }

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.OK
        };
        bool isActive = service?.IsActive == true;
        var btnToggle = new Button
        {
            Text = isActive
                ? L.T("Выключить режим", "Disable Meeting Mode", "关闭会议模式")
                : L.T("Включить режим", "Enable Meeting Mode", "开启会议模式"),
            Tag = isActive ? "danger" : "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0)
        };
        btnToggle.Click += (_, _) =>
        {
            SaveChoices();
            if (service is not null)
            {
                bool nowActive = service.Toggle();
                btnToggle.Text = nowActive
                    ? L.T("Выключить режим", "Disable Meeting Mode", "关闭会议模式")
                    : L.T("Включить режим", "Enable Meeting Mode", "开启会议模式");
                btnToggle.Tag = nowActive ? "danger" : "primary";
                ThemePalette.Apply(btnToggle);
            }
        };
        btnClose.Click += (_, _) => SaveChoices();
        footer.Controls.AddRange([btnClose, btnToggle]);
        root.Controls.Add(footer);

        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.EnsureFormFitsContent(form);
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
