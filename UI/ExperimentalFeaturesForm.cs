using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Окно «Экспериментальное»:
/// слева — сгруппированные категории функций без рамки (стиль вкладок),
/// справа — прокручиваемый список функций выбранной группы в карточках с подсказками, статусами и рисками.
/// </summary>
internal sealed class ExperimentalFeaturesForm : Form
{
    private sealed class SmoothPanel : Panel
    {
        internal SmoothPanel() { DoubleBuffered = true; }
    }

    private sealed class SmoothFlowLayoutPanel : FlowLayoutPanel
    {
        internal SmoothFlowLayoutPanel() { DoubleBuffered = true; }
    }

    internal sealed record FeatureGroupDef(
        string Id,
        string RuTitle,
        string EnTitle,
        string ZhTitle);

    internal static readonly FeatureGroupDef[] GroupTabs =
    [
        new("power_battery", "🔋 Питание и батарея", "🔋 Power & Battery", "🔋 电源与电池"),
        new("dock_clamshell", "🖥 Док и закрытая крышка", "🖥 Dock & Clamshell", "🖥 扩展坞与合盖"),
        new("gpu_performance", "🎮 Графика (GPU)", "🎮 Graphics (GPU)", "🎮 显卡性能"),
        new("cooling_sensors", "❄ Охлаждение и датчики", "❄ Cooling & Sensors", "❄ 散热与传感器"),
        new("display_backlight", "☀ Экран и подсветка", "☀ Display & Backlight", "☀ 屏幕与背光"),
        new("input_gestures", "⌨ Ввод и жесты", "⌨ Input & Gestures", "⌨ 输入与手势"),
        new("camera_audio", "🎙 Камера и звук", "🎙 Camera & Audio", "🎙 相机与音频"),
        new("interface_system", "⚙ Интерфейс и система", "⚙ Interface & System", "⚙ 界面与系统")
    ];

    internal static FeatureGroupDef[] FeatureTabs => GroupTabs;

    private readonly Action<string> _notify;
    private readonly Action? _onChanged;
    private readonly Action? _restartNormalAction;
    internal static event Action? AppearanceOrBehaviorChanged;

    internal static void NotifyAppearanceOrBehaviorChanged() => AppearanceOrBehaviorChanged?.Invoke();
    private readonly List<Button> _navButtons = [];
    private readonly Panel _rightHost;
    private readonly FlowLayoutPanel _rightContent;
    private readonly bool? _hideUnsupportedOverride;
    private int _selectedIndex;

    private void ScheduleGroupRefresh()
    {
        if (IsDisposed || Disposing)
            return;
        void Apply()
        {
            if (IsDisposed || Disposing)
                return;
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        }
        if (IsHandleCreated)
        {
            try { BeginInvoke(Apply); }
            catch { }
        }
        else
        {
            Apply();
        }
    }

    internal static void ShowModal(
        IWin32Window? owner,
        Action<string> notify,
        Action? onChanged = null,
        Action? restartNormalAction = null)
    {
        using var form = new ExperimentalFeaturesForm(notify, onChanged, restartNormalAction, initialIndex: 0);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    internal static ExperimentalFeaturesForm CreateForLayoutTest(int groupIndex = 0, bool? hideUnsupportedOverride = null)
        => new(_ => { }, null, null, Math.Clamp(groupIndex, 0, GroupTabs.Length - 1), hideUnsupportedOverride);

    private ExperimentalFeaturesForm(
        Action<string> notify,
        Action? onChanged,
        Action? restartNormalAction,
        int initialIndex,
        bool? hideUnsupportedOverride = null)
    {
        _notify = notify;
        _onChanged = onChanged;
        _restartNormalAction = restartNormalAction;
        _hideUnsupportedOverride = hideUnsupportedOverride;
        _selectedIndex = Math.Clamp(initialIndex, 0, GroupTabs.Length - 1);

        Text = L.T(
            "MagicTray — Экспериментальное",
            "MagicTray — Experimental",
            "MagicTray — 实验性功能");
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;

        int initW = ThemePalette.Scale(this, 800);
        int initH = ThemePalette.Scale(this, 580);
        ClientSize = new Size(initW, initH);
        MinimumSize = new Size(ThemePalette.Scale(this, 640), ThemePalette.Scale(this, 450));
        Padding = ThemePalette.ScalePadding(this, 12, 10, 12, 10);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = SafeModeService.IsSafeMode ? 3 : 2
        };

        int rowIdx = 0;
        if (SafeModeService.IsSafeMode)
        {
            var safeBanner = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8),
                Tag = "card"
            };
            var lblSafe = new Label
            {
                Text = L.T(
                    "⚠ Безопасный режим активен: экспериментальные модули сейчас не запускаются.",
                    "⚠ Safe Mode active: experimental modules are currently suspended.",
                    "⚠ 安全模式已启用：当前已暂停所有实验性功能。"),
                Font = ThemePalette.SmallBoldFont,
                Tag = "danger",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 6, 6, 10, 4)
            };
            safeBanner.Controls.Add(lblSafe);
            if (_restartNormalAction is not null)
            {
                var btnNormal = new Button
                {
                    Text = L.T("Обычный запуск", "Restart normal", "正常模式重启"),
                    Tag = "primary",
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                    Margin = ThemePalette.ScalePadding(this, 0, 3, 6, 3)
                };
                btnNormal.Click += (_, _) =>
                {
                    Close();
                    _restartNormalAction();
                };
                safeBanner.Controls.Add(btnNormal);
            }
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(safeBanner, 0, rowIdx++);
        }

        // Слева — группы (вкладки без рамки), справа — сгруппированные карточки функций
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        int navColW = ThemePalette.Scale(this, 224);
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, navColW));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var navPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Tag = "card",
            Padding = ThemePalette.ScalePadding(this, 4, 6, 4, 6),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 10, 0)
        };

        int navBtnW = navColW - ThemePalette.Scale(this, 18);
        for (int i = 0; i < GroupTabs.Length; i++)
        {
            int captured = i;
            var grp = GroupTabs[i];
            var btn = new Button
            {
                Text = L.T(grp.RuTitle, grp.EnTitle, grp.ZhTitle),
                TextAlign = ContentAlignment.MiddleLeft,
                FlatStyle = FlatStyle.Flat,
                Font = ThemePalette.SmallFont,
                Width = navBtnW,
                AutoSize = false,
                Height = ThemePalette.Scale(this, 36),
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (_, _) => SelectGroup(captured);
            _navButtons.Add(btn);
            navPanel.Controls.Add(btn);
        }

        _rightHost = new SmoothPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = ThemePalette.ScalePadding(this, 6, 4, 8, 6)
        };
        _rightContent = new SmoothFlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };
        _rightHost.Controls.Add(_rightContent);

        body.Controls.Add(navPanel, 0, 0);
        body.Controls.Add(_rightHost, 1, 0);

        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(body, 0, rowIdx++);

        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(this, 0, 8, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var cbHideUnsupported = new CheckBox
        {
            Text = L.T("Скрывать неподдерживаемые на этом ноутбуке", "Hide unsupported on this laptop", "隐藏本机不支持的功能"),
            Checked = _hideUnsupportedOverride ?? HardwareSettings.ExperimentalHideUnsupported,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(this, 2, 5, 10, 0)
        };
        cbHideUnsupported.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalHideUnsupported = cbHideUnsupported.Checked;
            ScheduleGroupRefresh();
        };

        var rightBtns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 14, 4, 14, 4),
            DialogResult = DialogResult.OK
        };
        var btnResetAll = new Button
        {
            Text = L.T("Сбросить экспериментальное", "Reset experimental", "重置实验性设置"),
            Tag = "danger",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0)
        };
        btnResetAll.Click += (_, _) => ResetAllExperimental();
        rightBtns.Controls.Add(btnClose);
        rightBtns.Controls.Add(btnResetAll);

        footer.Controls.Add(cbHideUnsupported, 0, 0);
        footer.Controls.Add(rightBtns, 1, 0);

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footer, 0, rowIdx);

        Controls.Add(root);
        AcceptButton = btnClose;
        CancelButton = btnClose;

        RenderCurrentGroup();
        ThemePalette.Apply(this);
        ThemePalette.ClampFormToWorkingArea(this);
        Shown += (_, _) => ThemePalette.ClampFormToWorkingArea(this);
        DpiChanged += (_, _) =>
        {
            RenderCurrentGroup();
            ThemePalette.Apply(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
        SizeChanged += (_, _) =>
        {
            if (IsHandleCreated && !_rightContent.IsDisposed)
                UpdateCardWidths();
        };
    }

    private int GetCardOuterWidth()
    {
        int raw = _rightHost.ClientSize.Width > 120
            ? _rightHost.ClientSize.Width - ThemePalette.Scale(this, 26)
            : ThemePalette.Scale(this, 505);
        return Math.Max(ThemePalette.Scale(this, 290), raw);
    }

    private int GetCardInnerWidth()
        => Math.Max(ThemePalette.Scale(this, 250), GetCardOuterWidth() - ThemePalette.Scale(this, 24));

    private void UpdateCardWidths()
    {
        int outerW = GetCardOuterWidth();
        int innerW = GetCardInnerWidth();
        foreach (Control card in _rightContent.Controls)
        {
            if (card is Panel p && p.Tag as string == "card")
            {
                p.Width = outerW;
                p.MaximumSize = new Size(outerW, 0);
                foreach (Control inner in p.Controls)
                {
                    if (inner is FlowLayoutPanel flp)
                    {
                        flp.MaximumSize = new Size(innerW, 0);
                        foreach (Control child in flp.Controls)
                        {
                            if (child is Label lbl)
                                lbl.MaximumSize = new Size(innerW, 0);
                        }
                    }
                }
            }
        }
    }

    private void SelectGroup(int index)
    {
        _selectedIndex = Math.Clamp(index, 0, GroupTabs.Length - 1);
        RenderCurrentGroup();
        ThemePalette.Apply(_rightHost);
        foreach (var b in _navButtons)
            ThemePalette.Apply(b);
    }

    private void ResetAllExperimental()
    {
        HardwareSettings.KvmStationEnabled = false;
        HardwareSettings.KvmPreventAcHibernate = true;
        HardwareSettings.KvmWakeScheduleEnabled = false;
        _ = ExperimentalController.ApplyKvmAcHibernatePolicy(false);
        _ = ExperimentalController.ConfigureKvmWakeScheduleTask(false, HardwareSettings.KvmWakeScheduleTime);
        HardwareSettings.FanCurveExperimentalEnabled = false;
        HardwareSettings.FanFullSpeedEnabled = false;
        bool hadTouchpadAutoDisable = HardwareSettings.AutoDisableTouchpadOnMouse;
        HardwareSettings.AutoDisableTouchpadOnMouse = false;
        if (hadTouchpadAutoDisable)
            _ = PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(true, Elevation.Never);
        HardwareSettings.ExperimentalWindowLayoutProtectionEnabled = false;
        HardwareSettings.UiEcoQoSOptOut = true;
        HardwareSettings.WmiWorkerEcoQoSOptOut = true;
        HardwareSettings.ExperimentalLegacyBacklightWmi = false;
        HardwareSettings.ExperimentalBiosBrightnessFallback = false;
        HardwareSettings.ExperimentalCameraBiosSpoofEnabled = false;
        HardwareSettings.ExperimentalCameraBiosTargetModel = null;
        HardwareSettings.ExperimentalCameraMftChainFixEnabled = false;
        if (CameraMuteController.ProbeMultipinChainDiagnostics().HasBackupChain
            && !CameraMuteController.TryApplyMultipinMftChainFix(false))
        {
            _ = PrivilegedHardware.TryRunCameraMftChainTaskAsync("restore", Elevation.UnlessDeclined);
        }
        HardwareSettings.ExperimentalExtendedGpuOc = false;
        HardwareSettings.ExperimentalGpuUnderclockEnabled = false;
        HardwareSettings.ExperimentalRestoreProfileGpuTuning = false;
        HardwareSettings.LastProfileGpuTuningSlot = -1;
        HardwareSettings.ExperimentalClamshellAcEnabled = false;
        HardwareSettings.ExperimentalClamshellDisableFingerprint = false;
        ClamshellService.Sync();
        HardwareSettings.ExperimentalMicApoScene = 0;
        HardwareSettings.ExperimentalBatteryOverheatGuardEnabled = false;
        HardwareSettings.ExperimentalBatteryCalibrationReminderDays = 0;
        HardwareSettings.ExperimentalHwinfoExportEnabled = false;
        HwinfoSensorExportService.Cleanup();
        GpuOverclockController.ClampBackToSafeIfActive();
        HardwareSettings.ExperimentalFnTriggersEnabled = false;
        HardwareSettings.ExperimentalFnMultimediaHookEnabled = false;
        HardwareSettings.ExperimentalFnSuppressMultimediaDefault = false;
        ExperimentalFnTriggers.SyncHookState();
        if (!string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosSavedModel)
            && !CameraMuteController.TryRestoreSavedCameraBiosModel())
        {
            _ = PrivilegedHardware.TryRunRestoreCameraBiosModelTaskAsync(Elevation.UnlessDeclined);
        }
        RenderCurrentGroup();
        ThemePalette.Apply(_rightHost);
        _onChanged?.Invoke();
        AppearanceOrBehaviorChanged?.Invoke();
        _notify(L.T(
            "Все экспериментальные настройки сброшены к безопасным значениям.",
            "All experimental settings reset to safe defaults.",
            "已将所有实验性设置恢复为安全默认值。"));
    }

    private void RenderCurrentGroup()
    {
        for (int i = 0; i < _navButtons.Count; i++)
        {
            bool active = i == _selectedIndex;
            _navButtons[i].Tag = active ? "primary" : null;
            _navButtons[i].Font = active ? ThemePalette.SmallBoldFont : ThemePalette.SmallFont;
            _navButtons[i].FlatAppearance.BorderSize = 0;
        }

        _rightContent.SuspendLayout();
        try
        {
            for (int i = _rightContent.Controls.Count - 1; i >= 0; i--)
            {
                var old = _rightContent.Controls[i];
                _rightContent.Controls.RemoveAt(i);
                old.Dispose();
            }

            bool hideUnsupported = _hideUnsupportedOverride ?? HardwareSettings.ExperimentalHideUnsupported;
            bool hasWmi = HardwareCapabilities.Current.HasHonorWmi;
            string groupId = GroupTabs[_selectedIndex].Id;
            switch (groupId)
            {
                case "power_battery":
                    BuildBatteryOverheatCalibrationCard();
                    BuildEcoQoSCard();
                    break;
                case "dock_clamshell":
                    BuildKvmCard();
                    BuildClamshellCard();
                    break;
                case "gpu_performance":
                    if (!hideUnsupported || HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
                    {
                        BuildExtendedGpuOcCard();
                        BuildGpuUnderclockCard();
                        BuildRestoreProfileGpuTuningCard();
                    }
                    break;
                case "cooling_sensors":
                    if (!hideUnsupported || (hasWmi && HardwareSettings.DustCleanSupported == true))
                        BuildDustCleanCard();
                    if (!hideUnsupported || (hasWmi && FanCoolingController.IsCustomCurveFeatureAvailable()))
                        BuildFanCurveCard();
                    BuildHwinfoExportCard();
                    break;
                case "display_backlight":
                    BuildDdcBrightnessCard();
                    if (!hideUnsupported || hasWmi)
                    {
                        BuildBiosBrightnessCard();
                        BuildLegacyBacklightCard();
                    }
                    break;
                case "input_gestures":
                    BuildExperimentalFnTriggersCard();
                    BuildCopilotRemapCard();
                    BuildFnPBehaviorCard();
                    BuildTouchpadAutoCard();
                    if (!hideUnsupported || ExperimentalController.IsTouchscreenSupported())
                        BuildTouchscreenCard();
                    break;
                case "camera_audio":
                {
                    var camDiag = CameraMuteController.ProbeCameraBiosSpoofDiagnostics(forceRefresh: true);
                    var mftChainDiag = CameraMuteController.ProbeMultipinChainDiagnostics(forceRefresh: true);
                    if (!hideUnsupported || camDiag.HasMultipinMft)
                        BuildCameraBiosSpoofCard();
                    if (!hideUnsupported
                        || (camDiag.HasMultipinMft && (mftChainDiag.IsShadowedByChain || mftChainDiag.HasBackupChain || HardwareSettings.ExperimentalCameraMftChainFixEnabled)))
                    {
                        BuildCameraMftChainCard();
                    }
                    BuildMicApoCard();
                    break;
                }
                case "interface_system":
                    BuildWindowLayoutProtectionCard();
                    BuildPortableUsbCard();
                    BuildDeckConstructorCard();
                    BuildVbsHvciCard();
                    BuildOfficeCard();
                    break;
            }

            if (_rightContent.Controls.Count == 0 && hideUnsupported)
            {
                CreateFeatureCard(
                    L.T("Нет поддерживаемых опций в этой группе", "No supported options in this category", "当前类别无可在本机使用的选项"),
                    L.T("Все функции данной вкладки не поддерживаются оборудованием или прошивкой этого ноутбука.",
                        "All options in this group are unsupported by this laptop's hardware or BIOS.",
                        "本页面内所有选项均不被当前笔记本的硬件或 BIOS 支持。"),
                    "muted",
                    L.T("снимите галочку «Скрывать неподдерживаемые» внизу окна, чтобы увидеть скрытые карточки и их статус.",
                        "uncheck \"Hide unsupported on this laptop\" at the bottom to view hidden cards and diagnostics.",
                        "取消勾选底部的“隐藏本机不支持的功能”即可查看所有条目与诊断状态。"),
                    L.T("скрытые пункты здесь недоступны аппаратно или не требуются вашей модели.",
                        "hidden items are hardware-unsupported or unnecessary on your model.",
                        "隐藏项在当前机型上不受支持或无需使用。"));
            }
        }
        finally
        {
            _rightContent.ResumeLayout(true);
        }
    }

    private FlowLayoutPanel CreateFeatureCard(
        string title,
        string statusText,
        string statusTag,
        string hintText,
        string riskText)
    {
        int outerW = GetCardOuterWidth();
        int innerW = GetCardInnerWidth();
        var card = new SmoothPanel
        {
            Tag = "card",
            BorderStyle = BorderStyle.FixedSingle,
            Width = outerW,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 10, 8, 10, 8),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 10)
        };
        var flow = new SmoothFlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        card.SuspendLayout();
        flow.SuspendLayout();
        try
        {
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            });
            flow.Controls.Add(new Label
            {
                Text = statusText,
                Font = ThemePalette.SmallBoldFont,
                Tag = statusTag,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            });
            flow.Controls.Add(new Label
            {
                Text = L.T("Как это работает: ", "How it works: ", "工作原理：") + hintText,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
            });
            flow.Controls.Add(new Label
            {
                Text = L.T("Риски: ", "Risks: ", "风险：") + riskText,
                Font = ThemePalette.SmallFont,
                Tag = "danger",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
            });

            card.Controls.Add(flow);
        }
        finally
        {
            flow.ResumeLayout(false);
            card.ResumeLayout(false);
        }
        _rightContent.Controls.Add(card);
        return flow;
    }

    private Button MakeButton(string text, Action onClick, string? tag = null)
    {
        var b = new Button
        {
            Text = text,
            Tag = tag,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 4)
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    // -------------------------------------------------------------------------
    // Группа 1: Системник и ввод
    // -------------------------------------------------------------------------
    private void BuildKvmCard()
    {
        var diag = ExperimentalController.ProbeKvmCapabilities();
        string acStr = diag.CurrentAcHibernateSeconds switch
        {
            0 => L.T("выкл (остаётся в S0)", "disabled (stays in S0)", "已禁用（保持 S0）"),
            { } s => $"{s / 60} " + L.T("мин", "min", "分钟"),
            _ => "?"
        };
        var flow = CreateFeatureCard(
            L.T("Системник / KVM-станция", "Desktop / KVM Station", "桌面 / KVM 工作站"),
            L.T($"Сон: S0={(diag.SupportsS0 ? "да" : "нет")}, S4={(diag.SupportsS4 ? "да" : "нет")}, S5 Wake-on-USB=нет (BIOS) • Гибернация AC: {acStr}",
                $"Sleep: S0={(diag.SupportsS0 ? "yes" : "no")}, S4={(diag.SupportsS4 ? "yes" : "no")}, S5 Wake-on-USB=no • AC Hibernate: {acStr}",
                $"睡眠：S0={(diag.SupportsS0 ? "支持" : "无")}，S4={(diag.SupportsS4 ? "支持" : "无")}，S5 USB唤醒=无 • 插电休眠：{acStr}"),
            "accent",
            L.T("запрещает автоуход в гибернацию S4 от сети (оставляет S0 для мгновенного пробуждения от KVM), включает USB HID-пробуждение и будит ноутбук из S0/S4 по расписанию RTC.",
                "prevents AC S4 hibernate (keeping instant S0 KVM wake), enables USB HID wake, and supports scheduled RTC wake from S0/S4.",
                "插电时阻止进入 S4 休眠以维持 S0 快速唤醒，开启 USB 键鼠唤醒及 S0/S4 定时唤醒。"),
            L.T("включить из полностью выключенного S5 по USB нельзя (ограничение ACPI/BIOS); в S0 без розетки расходует батарею.",
                "cannot power on from full S5 shutdown over USB (BIOS limit); S0 uses minor battery if unplugged.",
                "彻底关机 S5 时无法通过 USB 唤醒（BIOS 限制）；S0 断电后会消耗电池。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Включить режим «Системник / KVM-станция» (без S4 от сети)", "Enable KVM Station (keep S0 on AC)", "开启 KVM 工作站（插电保持 S0）"),
            Checked = HardwareSettings.KvmStationEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 5)
        };
        cbEnable.Click += async (_, _) =>
        {
            bool target = cbEnable.Checked;
            bool ok = false;
            await HardwareCommand.ApplyAsync(
                () => PrivilegedHardware.TryRunKvmHibernateTaskAsync(target),
                "--set-kvm-hibernate",
                target.ToString(),
                L.T("Не удалось изменить политику гибернации S4 от сети.", "Failed to update AC hibernate policy.", "无法修改插电休眠策略。"),
                () =>
                {
                    ok = true;
                    HardwareSettings.KvmStationEnabled = target;
                    HardwareSettings.KvmPreventAcHibernate = target;
                });
            if (!ok) cbEnable.Checked = !target;
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
            _onChanged?.Invoke();
        };
        flow.Controls.Add(cbEnable);

        var schedFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 5) };
        var cbWakeSched = new CheckBox
        {
            Text = L.T("Будить из S0/S4 ежедневно в:", "Wake S0/S4 daily at:", "每天 S0/S4 定时唤醒："),
            Checked = HardwareSettings.KvmWakeScheduleEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0)
        };
        var txtTime = new TextBox
        {
            Text = HardwareSettings.KvmWakeScheduleTime,
            Width = ThemePalette.Scale(this, 68),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 6, 0)
        };
        var btnApplyWake = MakeButton(L.T("Сохранить", "Save", "保存"), () =>
        {
            if (cbWakeSched.Checked && !ExperimentalController.TryParseWakeTime(txtTime.Text, out _, out _))
            {
                MessageBox.Show(this, L.T("Введите время в формате ЧЧ:ММ, например 08:55.", "Enter time as HH:MM, e.g. 08:55.", "请输入 HH:MM 格式时间，例如 08:55。"), "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (ExperimentalController.ConfigureKvmWakeScheduleTask(cbWakeSched.Checked, txtTime.Text))
            {
                _onChanged?.Invoke();
                _notify(cbWakeSched.Checked
                    ? L.T($"Утреннее пробуждение запланировано на {HardwareSettings.KvmWakeScheduleTime}.", $"Scheduled wake set for {HardwareSettings.KvmWakeScheduleTime}.", $"已设置定时唤醒：{HardwareSettings.KvmWakeScheduleTime}。")
                    : L.T("Пробуждение по расписанию отключено.", "Scheduled wake disabled.", "已关闭定时唤醒。"));
            }
            else
            {
                _notify(L.T("Не удалось обновить задачу пробуждения.", "Failed to update wake task.", "无法更新唤醒计划任务。"));
            }
        });
        schedFlow.Controls.AddRange([cbWakeSched, txtTime, btnApplyWake]);
        flow.Controls.Add(schedFlow);

        flow.Controls.Add(new Label
        {
            Text = L.T("Пробуждающие устройства: ", "Wake-armed: ", "已启用唤醒的设备：") + diag.WakeArmedSummary,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(GetCardInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        });
        flow.Controls.Add(MakeButton(L.T("Разрешить пробуждение USB HID", "Arm USB HID wake", "允许 USB 键鼠唤醒"), () =>
        {
            var (cnt, names) = ExperimentalController.TryArmUsbInputWakeDevices();
            _notify(cnt > 0
                ? L.T($"Включено пробуждение для {cnt} устройств ({names}).", $"Armed wake for {cnt} device(s): {names}.", $"已为 {cnt} 个设备开启唤醒。")
                : L.T("Новых доступных USB HID-устройств пробуждения не найдено.", "No additional wake-programmable USB HID devices found.", "未找到新的可唤醒 USB HID 设备。"));
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        }));
    }

    private void BuildCameraBiosSpoofCard()
    {
        var diag = CameraMuteController.ProbeCameraBiosSpoofDiagnostics();
        string curBios = string.IsNullOrWhiteSpace(diag.CurrentBiosProductName) ? "?" : diag.CurrentBiosProductName;
        string realSmbios = string.IsNullOrWhiteSpace(diag.RealSmbiosProductName) ? "?" : diag.RealSmbiosProductName;
        string recText = string.IsNullOrWhiteSpace(diag.RecommendedModel) ? "—" : diag.RecommendedModel;

        string statusText;
        string statusTag;
        if (!diag.HasMultipinMft)
        {
            statusText = L.T(
                $"Автопроверка: драйвер multipinmft.dll не обнаружен (BIOS: {curBios}). Функция не требуется.",
                $"Auto-check: multipinmft.dll driver not detected (BIOS: {curBios}). Not needed.",
                $"自动检测：未检测到 multipinmft.dll 驱动（BIOS：{curBios}），无需开启。");
            statusTag = "muted";
        }
        else if (diag.CurrentBiosSupportedByMultipin)
        {
            string? savedBios = HardwareSettings.ExperimentalCameraBiosSavedModel;
            if (!string.IsNullOrWhiteSpace(savedBios))
            {
                statusText = L.T(
                    $"Временно активно: {curBios} (камера выключена; исходное имя: {savedBios}).",
                    $"Temporarily active: {curBios} (camera muted; original: {savedBios}).",
                    $"临时替换已激活：{curBios}（摄像头已关闭；原名称：{savedBios}）。");
                statusTag = "accent";
            }
            else
            {
                statusText = L.T(
                    $"Автопроверка: замена не нужна — «{curBios}» уже поддерживается драйвером камеры.",
                    $"Auto-check: not needed — \"{curBios}\" is already accepted by the camera driver.",
                    $"自动检测：无需替换 — 摄像头驱动已原生识别“{curBios}”。");
                statusTag = "accent";
            }
        }
        else
        {
            statusText = L.T(
                $"Автопроверка: в BIOS указано «{curBios}» (мягкий режим работает через приватность Windows) • Для чёрного кадра драйвера: {recText} (реальное: {realSmbios}).",
                $"Auto-check: BIOS reports \"{curBios}\" (soft mute uses Windows Privacy) • For driver black frame: {recText} (hardware: {realSmbios}).",
                $"自动检测：BIOS 为“{curBios}”（柔和模式已自动使用 Windows 隐私拦截）• 如需驱动黑屏：{recText}（实际机型：{realSmbios}）。");
            statusTag = "warning";
        }

        var flow = CreateFeatureCard(
            L.T("Временное имя модели BIOS для мягкого отключения камеры", "Temporary BIOS Model Name for Soft Camera Mute", "用于柔和关闭摄像头的临时 BIOS 机型名"),
            statusText,
            statusTag,
            L.T("при выключении камеры (Fn+F8) временно записывает выбранное имя в HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS → SystemProductName, чтобы драйвер HONOR корректно гасил кадр, а при включении камеры сразу возвращает прежнее имя (например, при маскировке под Samsung).",
                "when muting the camera (Fn+F8), temporarily writes the selected model name to HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS → SystemProductName so HONOR's camera MFT blanks frames, and restores your previous value (e.g. Samsung spoof) on unmute.",
                "在通过 Fn+F8 关闭摄像头时，临时将所选机型名写入 HKLM\\HARDWARE\\DESCRIPTION\\System\\BIOS → SystemProductName，使驱动正常黑屏；重新开启时自动恢复原机型名。"),
            L.T("нужно, если модель в BIOS подменена (например, под Samsung) или ваша модель HONOR (например, FRI-HXX) не входит в список multipinmft.dll, а вам нужен именно чёрный кадр драйвера вместо приватности Windows. Пока камера выключена, сторонние утилиты увидят временное имя вместо прежнего; остальные поля (производитель, плата, SystemInformation) не меняются.",
                "useful if your BIOS model name is spoofed or your HONOR model (e.g. FRI-HXX) is not in multipinmft.dll's allowlist and you prefer driver black-frame mute over automatic Windows Privacy. While muted, apps reading HARDWARE\\DESCRIPTION\\System\\BIOS see the temporary model; other fields stay untouched.",
                "适用于修改过 BIOS 机型名或未列入 multipinmft.dll 白名单的 HONOR 机型（如 FRI-HXX），且您更希望使用驱动黑屏替代自动的 Windows 隐私拦截。关闭期间仅该项显示临时机型名，其余字段不变。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Временно подставлять имя модели на время выключенной камеры", "Temporarily apply model name while camera is muted", "关闭摄像头期间临时切换 BIOS 机型名"),
            Checked = HardwareSettings.ExperimentalCameraBiosSpoofEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };

        var modelFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        var lblModel = new Label
        {
            Text = L.T("Имя для multipinmft.dll:", "Model for multipinmft.dll:", "multipinmft.dll 目标名称："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 0)
        };
        var cmbModel = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 0)
        };

        string autoLabel = string.IsNullOrWhiteSpace(diag.RecommendedModel)
            ? L.T("Авто (не определено)", "Auto (not detected)", "自动（未识别）")
            : L.T($"Авто ({diag.RecommendedModel})", $"Auto ({diag.RecommendedModel})", $"自动（{diag.RecommendedModel}）");
        var modelValues = new List<string?> { null };
        cmbModel.Items.Add(autoLabel);
        foreach (string m in diag.AvailableModels)
        {
            modelValues.Add(m);
            cmbModel.Items.Add(m);
        }

        string? savedTarget = HardwareSettings.ExperimentalCameraBiosTargetModel?.Trim();
        int selectedIdx = 0;
        if (!string.IsNullOrWhiteSpace(savedTarget) && !string.Equals(savedTarget, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            int idx = modelValues.FindIndex(v => string.Equals(v, savedTarget, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                modelValues.Add(savedTarget);
                cmbModel.Items.Add(savedTarget);
                idx = modelValues.Count - 1;
            }
            selectedIdx = idx;
        }
        cmbModel.SelectedIndex = selectedIdx;
        cmbModel.Width = ThemePalette.MeasureComboWidth(cmbModel, this, 190);

        cmbModel.SelectedIndexChanged += async (_, _) =>
        {
            int idx = cmbModel.SelectedIndex;
            string? val = idx >= 0 && idx < modelValues.Count ? modelValues[idx] : null;
            HardwareSettings.ExperimentalCameraBiosTargetModel = val;
            if (CameraMuteController.ShouldUseCameraBiosSpoof()
                && CameraMuteController.ReadHonorCameraStatusRaw() == 0
                && CameraMuteController.DoesBiosSpoofNeedSync(true))
            {
                if (!CameraMuteController.TrySyncBiosSpoofForOsdState(true))
                    _ = await PrivilegedHardware.TryRunSyncCameraBiosSpoofTaskAsync(true, Elevation.Interactive);
                RenderCurrentGroup();
                ThemePalette.Apply(_rightHost);
            }
            _onChanged?.Invoke();
        };

        cbEnable.Click += async (_, _) =>
        {
            bool target = cbEnable.Checked;
            if (target && string.IsNullOrWhiteSpace(CameraMuteController.ResolveTargetBiosSpoofModel())
                && string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosTargetModel))
            {
                MessageBox.Show(
                    this,
                    L.T("Автопроверка не смогла автоматически определить модель для вашей платы. Выберите нужное имя в списке ниже.",
                        "Auto-check could not match your motherboard automatically. Please pick the target model from the list below.",
                        "自动检测未能匹配您的主板，请在下方列表中手动选择机型名。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            HardwareSettings.ExperimentalCameraBiosSpoofEnabled = target;
            if (target)
            {
                _ = await Task.Run(() => PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive));
                if (CameraMuteController.ReadHonorCameraStatusRaw() == 0
                    && CameraMuteController.ShouldUseCameraBiosSpoof()
                    && CameraMuteController.DoesBiosSpoofNeedSync(true))
                {
                    if (!CameraMuteController.TrySyncBiosSpoofForOsdState(true))
                        _ = await PrivilegedHardware.TryRunSyncCameraBiosSpoofTaskAsync(true, Elevation.Interactive);
                }
            }
            else if (!string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosSavedModel)
                     && !CameraMuteController.TryRestoreSavedCameraBiosModel())
            {
                _ = await PrivilegedHardware.TryRunRestoreCameraBiosModelTaskAsync(Elevation.Interactive);
            }

            CameraMuteController.InvalidateMultipinProbeCache();
            ScheduleGroupRefresh();
            _onChanged?.Invoke();
        };

        var btnTestSoftMute = new Button
        {
            Text = L.T("Проверить (3 сек)…", "Test (3s)...", "检测 (3秒)..."),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 0)
        };
        btnTestSoftMute.Click += (_, _) => CameraSoftMuteSelfTest.ShowInteractiveDialog(
            this,
            () =>
            {
                RenderCurrentGroup();
                ThemePalette.Apply(_rightHost);
                _onChanged?.Invoke();
            });

        modelFlow.Controls.Add(lblModel);
        modelFlow.Controls.Add(cmbModel);
        modelFlow.Controls.Add(btnTestSoftMute);
        flow.Controls.Add(cbEnable);
        flow.Controls.Add(modelFlow);
    }

    private void BuildCameraMftChainCard()
    {
        bool hasMultipin = CameraMuteController.HasMultipinCameraMftDriver();
        var diag = CameraMuteController.ProbeMultipinChainDiagnostics(forceRefresh: true);
        bool fixActive = diag.HasBackupChain || HardwareSettings.ExperimentalCameraMftChainFixEnabled;

        string statusText;
        string statusTag;
        if (!hasMultipin)
        {
            statusText = L.T(
                "Автопроверка: драйвер multipinmft.dll не обнаружен в системе.",
                "Auto-check: multipinmft.dll driver not detected on this system.",
                "自动检测：系统未检测到 multipinmft.dll 驱动。");
            statusTag = "muted";
        }
        else if (fixActive)
        {
            statusText = diag.HasBackupChain
                ? L.T(
                    "Подключено: multipinmft добавлен в цепочку CameraDeviceMftCLSIDChain (резервная копия исходной цепочки сохранена).",
                    "Bound: multipinmft is active in CameraDeviceMftCLSIDChain (original chain backup saved).",
                    "已接入：multipinmft 已接入 CameraDeviceMftCLSIDChain（已备份原滤镜链）。")
                : L.T(
                    "Опция включена (фильтр multipinmft уже активен в цепочке камеры).",
                    "Enabled (multipinmft is already active in the camera MFT chain).",
                    "已启用（multipinmft 已在摄像头滤镜链中生效）。");
            statusTag = "accent";
        }
        else if (diag.IsShadowedByChain)
        {
            string chainPreview = diag.ActiveChainClsids.Count > 0 ? string.Join(", ", diag.ActiveChainClsids) : "—";
            statusText = L.T(
                $"Автопроверка: multipinmft.dll установлен, но вытеснен другой цепочкой фильтров ({chainPreview}) — поэтому мягкое отключение F8 не даёт чёрный кадр.",
                $"Auto-check: multipinmft.dll is installed, but shadowed by another MFT chain ({chainPreview}) — soft F8 mute cannot blank frames.",
                $"自动检测：已安装 multipinmft.dll，但被其他滤镜链屏蔽（{chainPreview}），导致 F8 柔和关闭无法黑屏。");
            statusTag = "warning";
        }
        else
        {
            statusText = L.T(
                "Автопроверка: фильтр multipinmft уже привязан к камере, дополнительная правка цепочки не требуется.",
                "Auto-check: multipinmft is already bound to the camera interface; no chain fix needed.",
                "自动检测：multipinmft 已原生绑定到摄像头接口，无需修复。");
            statusTag = "accent";
        }

        var flow = CreateFeatureCard(
            L.T("Подключение multipinmft в цепочку фильтров камеры", "Bind multipinmft in Camera MFT Chain", "将 multipinmft 接入摄像头滤镜链"),
            statusText,
            statusTag,
            L.T("сохраняет исходный список CameraDeviceMftCLSIDChain в резервный ключ и подключает multipinmft.dll вместо стороннего IHV-фильтра (например, старого модуля видеоэффектов ArcSoft), чтобы Windows FrameServer загружал чёрный кадр по клавише F8.",
                "backs up the existing CameraDeviceMftCLSIDChain and binds multipinmft.dll in place of a third-party IHV filter (e.g., legacy ArcSoft video enhancement MFT) so Windows FrameServer applies F8 black-frame mute.",
                "自动备份原有的 CameraDeviceMftCLSIDChain 并将 multipinmft.dll 接入摄像头滤镜链（替代第三方增强滤镜），使 Windows FrameServer 能响应 F8 黑屏拦截。"),
            L.T("исправляет мягкое отключение камеры на моделях, где установленный драйвер ArcSoft/IHV перекрыл привязку multipinmft.dll. При включении эффекты видеоулучшения перекрытого модуля (например, размытие фона ArcSoft) перестанут применяться; снятие галочки или сброс сразу возвращает исходную цепочку.",
                "fixes soft camera mute on laptops where an ArcSoft/IHV filter shadows multipinmft.dll. While enabled, video enhancement effects from the replaced filter (such as ArcSoft background blur) are disabled; unchecking or resetting immediately restores the original chain.",
                "适用于 ArcSoft/厂商增强滤镜屏蔽 multipinmft.dll 的机型。启用后被替代滤镜的视频增强效果（如 ArcSoft 背景虚化）将停用；取消勾选或点击重置即可立即恢复原滤镜链。"));

        var cbBindChain = new CheckBox
        {
            Text = L.T(
                "Подключить multipinmft в цепочку фильтров камеры (с авто-бэкапом и откатом)",
                "Bind multipinmft in camera MFT chain (with automatic backup & restore)",
                "接入 multipinmft 到摄像头滤镜链（自动备份并支持一键还原）"),
            Checked = fixActive,
            Enabled = hasMultipin && (diag.IsShadowedByChain || fixActive),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };

        cbBindChain.Click += async (_, _) =>
        {
            bool target = cbBindChain.Checked;
            string mode = target ? "bind" : "restore";
            cbBindChain.Enabled = false;
            bool ok = CameraMuteController.TryApplyMultipinMftChainFix(target)
                || await PrivilegedHardware.TryRunCameraMftChainTaskAsync(mode, Elevation.Interactive);
            CameraMuteController.InvalidateMultipinProbeCache();

            if (!ok)
            {
                cbBindChain.Checked = !target;
                cbBindChain.Enabled = true;
                _notify(L.T(
                    "Не удалось изменить цепочку фильтров камеры (требуются права администратора).",
                    "Could not modify the camera MFT chain (administrator rights required).",
                    "无法修改摄像头滤镜链（需要管理员权限）。"));
                return;
            }

            HardwareSettings.ExperimentalCameraMftChainFixEnabled = target;
            if (target)
                _ = await Task.Run(() => PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive));

            ScheduleGroupRefresh();
            _onChanged?.Invoke();
            _notify(target
                ? L.T(
                    "Фильтр multipinmft подключён к камере. Предыдущая цепочка сохранена для отката.",
                    "multipinmft bound to camera MFT chain. Previous chain backed up for restore.",
                    "已将 multipinmft 接入摄像头滤镜链，原滤镜链已备份。")
                : L.T(
                    "Исходная цепочка фильтров камеры восстановлена.",
                    "Original camera MFT chain restored.",
                    "已恢复原始摄像头滤镜链。"));
        };

        flow.Controls.Add(cbBindChain);
    }

    private void BuildFnPBehaviorCard()
    {
        var curMode = HardwareSettings.ExperimentalFnPBehaviorMode;
        bool active = curMode != FnPBehaviorMode.Default && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnPOverride);
        string status = curMode switch
        {
            FnPBehaviorMode.BiosOverlay => L.T("Режим: Слой поверх BIOS", "Mode: BIOS Overlay", "模式：BIOS 叠加层"),
            FnPBehaviorMode.CycleSystemProfiles => L.T($"Режим: Цикл профилей ({HardwareSettings.ExperimentalFnPCycleSlotCsv})", $"Mode: Cycle profiles ({HardwareSettings.ExperimentalFnPCycleSlotCsv})", $"模式：循环配置方案 ({HardwareSettings.ExperimentalFnPCycleSlotCsv})"),
            _ => L.T("Выключено (штатная реакция BIOS + сверка 0x0E04)", "Disabled (native BIOS behavior + 0x0E04 verification)", "已关闭（原生 BIOS 行为 + 0x0E04 校验）")
        };

        var flow = CreateFeatureCard(
            L.T("Экспериментальное поведение Fn+P (0x2A6)", "Experimental Fn+P Behavior (0x2A6)", "Fn+P 实验性行为 (0x2A6)"),
            status,
            active ? "accent" : "muted",
            L.T("позволяет использовать кнопку Fn+P либо как слой поверх переключения BIOS (применяет выбранный профиль к Умному/Производительному режиму), либо для циклического переключения профилей MagicTray с окном подавления петли 800 мс. При активном игровом автопрофиле в режиме цикла он ставится на паузу до закрытия игры.",
                "lets Fn+P either apply a MagicTray profile overlay on top of BIOS switching, or cycle chosen MagicTray system profiles with an 800 ms feedback suppression window. Active game auto-profiles pause until the game exits in cycle mode.",
                "允许将 Fn+P 用作 BIOS 切换上的方案叠加层，或带 800 毫秒防循环窗口循环切换 MagicTray 配置方案；循环模式下正在运行的游戏自动配置将暂停至游戏关闭。"),
            L.T("в режиме «Цикл профилей» прошивка физически переключает BIOS до доставки WMI-события, поэтому при смене режима возможен краткий рывок оборотов вентиляторов.",
                "in Cycle Profiles mode the firmware switches BIOS before emitting the WMI event, so a brief fan/power flicker can occur before MagicTray applies the target profile.",
                "在循环配置模式下，固件会先切换 BIOS 再发送 WMI 事件，因此可能出现短暂风扇转速波动。"));

        var modeRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4) };
        var cmbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 2) };
        cmbMode.Items.AddRange([
            L.T("Штатно (BIOS)", "Default (BIOS)", "默认 (BIOS)"),
            L.T("Слой поверх BIOS", "BIOS Overlay", "BIOS 叠加层"),
            L.T("Цикл профилей MagicTray", "Cycle MagicTray Profiles", "循环 MagicTray 方案")
        ]);
        cmbMode.Width = ThemePalette.MeasureComboWidth(cmbMode, this, 220);
        cmbMode.SelectedIndex = Math.Clamp((int)curMode, 0, 2);

        var txtSlots = new TextBox
        {
            Text = HardwareSettings.ExperimentalFnPCycleSlotCsv,
            Width = ThemePalette.Scale(this, 88),
            Enabled = curMode == FnPBehaviorMode.CycleSystemProfiles,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };
        var lblSlots = new Label
        {
            Text = L.T("Слоты (0–4):", "Slots (0–4):", "槽位 (0–4)："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 4, 2)
        };
        modeRow.Controls.AddRange([cmbMode, lblSlots, txtSlots]);

        cmbMode.SelectedIndexChanged += (_, _) =>
        {
            var next = (FnPBehaviorMode)Math.Clamp(cmbMode.SelectedIndex, 0, 2);
            HardwareSettings.ExperimentalFnPBehaviorMode = next;
            txtSlots.Enabled = next == FnPBehaviorMode.CycleSystemProfiles;
            _onChanged?.Invoke();
            ScheduleGroupRefresh();
        };
        txtSlots.TextChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalFnPCycleSlotCsv = txtSlots.Text;
        };

        flow.Controls.Add(modeRow);
    }

    private void BuildCopilotRemapCard()
    {
        var cur = HardwareSettings.CopilotRemapMode;
        bool active = cur != CopilotRemapMode.Disabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnMultimediaHook);
        string status = cur switch
        {
            CopilotRemapMode.RightCtrl => L.T("Активно: клавиша Copilot → правый Ctrl", "Active: Copilot key → Right Ctrl", "已启用：Copilot 键 → 右 Ctrl"),
            CopilotRemapMode.MagicTrayAction => L.T($"Активно: действие ({HardwareSettings.CopilotActionId})", $"Active: action ({HardwareSettings.CopilotActionId})", $"已启用：动作 ({HardwareSettings.CopilotActionId})"),
            CopilotRemapMode.RunApp => L.T("Активно: запуск программы", "Active: launch app", "已启用：启动程序"),
            _ => L.T("Выключено (единый хук WH_KEYBOARD_LL не активен)", "Disabled (central WH_KEYBOARD_LL hook inactive)", "已关闭（统一 WH_KEYBOARD_LL 钩子未运行）")
        };

        var flow = CreateFeatureCard(
            L.T("Переназначение клавиши Copilot (Win+Shift+F23)", "Copilot Key Remap (Win+Shift+F23)", "Copilot 键重映射 (Win+Shift+F23)"),
            status,
            active ? "accent" : "muted",
            L.T("работает через единый централизованный хук WH_KEYBOARD_LL с защитной меткой dwExtraInfo и подавлением оригинала при частичном SendInput (исключает залипание Win/Shift). Позволяет вернуть правый Ctrl, вызвать действие MagicTray или запустить программу.",
                "runs on the centralized WH_KEYBOARD_LL hook tagged with dwExtraInfo and partial-SendInput suppression (prevents stuck Win/Shift). Remaps the Copilot key to Right Ctrl, a MagicTray action, or a custom app.",
                "通过带 dwExtraInfo 标记的统一 WH_KEYBOARD_LL 钩子实现，并在 SendInput 部分发送时拦截原键以防 Win/Shift 卡住，可映射为右 Ctrl、MagicTray 动作或程序。"),
            L.T("при выключенной опции хук не устанавливается и не расходует ресурсы. Не рекомендуется в играх со строгими античитами.",
                "when disabled, the hook is uninstalled with zero overhead. Avoid enabling alongside strict kernel anti-cheats.",
                "关闭时不会安装钩子（零占用）。带严格内核反作弊的网游中请谨慎启用。"));

        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4) };
        var cmbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 2) };
        cmbMode.Items.AddRange([
            L.T("Выключено", "Disabled", "关闭"),
            L.T("Правый Ctrl", "Right Ctrl", "右 Ctrl"),
            L.T("Действие MagicTray", "MagicTray action", "MagicTray 动作"),
            L.T("Запустить программу (.exe)", "Launch app (.exe)", "启动程序 (.exe)")
        ]);
        cmbMode.Width = ThemePalette.MeasureComboWidth(cmbMode, this, 210);
        cmbMode.SelectedIndex = Math.Clamp((int)cur, 0, 3);

        var cmbAct = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2), Visible = cur == CopilotRemapMode.MagicTrayAction };
        var actIds = new[] { "open_dashboard", "circle_search", "clipboard_history", "audio_output_cycle", "audio_input_cycle", "cleaning_mode", "win_screen_record" };
        var actLabels = new[]
        {
            L.T("Пульт MagicTray", "Control Deck", "控制台"),
            L.T("Обведи и найди", "Circle to Search", "画圈搜索"),
            L.T("Буфер обмена", "Clipboard History", "剪贴板历史"),
            L.T("Цикл аудиовыхода", "Audio output cycle", "切换音频输出"),
            L.T("Цикл микрофонов", "Microphone cycle", "切换麦克风"),
            L.T("Режим протирки", "Cleaning mode", "清洁模式"),
            L.T("Запись области (Win+Shift+R)", "Screen record (Win+Shift+R)", "区域录屏 (Win+Shift+R)")
        };
        cmbAct.Items.AddRange(actLabels);
        cmbAct.Width = ThemePalette.MeasureComboWidth(cmbAct, this, 200);
        cmbAct.SelectedIndex = Math.Max(0, Array.IndexOf(actIds, HardwareSettings.CopilotActionId));

        var txtExe = new TextBox
        {
            Text = HardwareSettings.CopilotExePath ?? string.Empty,
            Width = ThemePalette.Scale(this, 200),
            PlaceholderText = @"C:\Tools\app.exe",
            Visible = cur == CopilotRemapMode.RunApp,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2)
        };

        cmbMode.SelectedIndexChanged += (_, _) =>
        {
            var next = (CopilotRemapMode)Math.Clamp(cmbMode.SelectedIndex, 0, 3);
            HardwareSettings.CopilotRemapMode = next;
            cmbAct.Visible = next == CopilotRemapMode.MagicTrayAction;
            txtExe.Visible = next == CopilotRemapMode.RunApp;
            CentralKeyboardHook.SyncHookState();
            _onChanged?.Invoke();
            ScheduleGroupRefresh();
        };
        cmbAct.SelectedIndexChanged += (_, _) =>
        {
            if (cmbAct.SelectedIndex >= 0 && cmbAct.SelectedIndex < actIds.Length)
                HardwareSettings.CopilotActionId = actIds[cmbAct.SelectedIndex];
        };
        txtExe.TextChanged += (_, _) => HardwareSettings.CopilotExePath = txtExe.Text;

        row.Controls.AddRange([cmbMode, cmbAct, txtExe]);
        flow.Controls.Add(row);
    }

    private void BuildExperimentalFnTriggersCard()
    {
        int activeCount = ExperimentalFnTriggers.GetEnabledRuleCount();
        bool hasWmi = HardwareCapabilities.Current.HasHonorWmi;
        bool masterOn = HardwareSettings.ExperimentalFnTriggersEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.FnTriggers);
        bool hookOn = masterOn && HardwareSettings.ExperimentalFnMultimediaHookEnabled;

        string statusText = masterOn
            ? L.T(
                $"Статус: ВКЛ • Правил с действиями: {activeCount} • HID-хук F3–F6: {(hookOn ? "АКТИВЕН" : "выкл")}",
                $"Status: ON • Active rules: {activeCount} • F3–F6 HID hook: {(hookOn ? "ACTIVE" : "off")}",
                $"状态：已开启 • 有效规则：{activeCount} • F3–F6 HID 钩子：{(hookOn ? "已激活" : "关闭")}")
            : L.T(
                $"Статус: выключено • Сохранённых активных правил: {activeCount} • OemWMI={(hasWmi ? "есть" : "нет")}",
                $"Status: disabled • Active saved rules: {activeCount} • OemWMI={(hasWmi ? "yes" : "no")}",
                $"状态：已禁用 • 已保存有效规则：{activeCount} • OemWMI={(hasWmi ? "可用" : "无")}");

        var flow = CreateFeatureCard(
            L.T("Расширенные сочетания Fn+ и мульти-действия", "Extended Fn+ Triggers & Multi-Actions", "扩展 Fn+ 触发器与多动作链"),
            statusText,
            masterOn ? "accent" : "muted",
            L.T("позволяет вешать от 1 до нескольких действий сразу на нажатие штатных Fn+ клавиш (кроме Fn+F10–F12 из «Хоткеев»): (1) через события прошивки HONOR OemWMIEvent (Fn+P, Fn+Пробел, Fn+F7–F9, Fn+R, Fn+Win, тачпад + любой захваченный код 0x02XX вашей модели), (2) опционально через HID-перехват мультимедиа F3–F6 (WH_KEYBOARD_LL). Яркость Fn+F1/F2 контроллер нередко шлёт в обход Windows прямо в видеодрайвер.",
                "lets you chain 1 or multiple actions on laptop Fn+ keys (excluding Fn+F10–F12 already in Hotkeys): (1) zero-overhead HONOR BIOS OemWMIEvent codes (Fn+P, Fn+Space, Fn+F7–F9, Fn+R, Fn+Win, touchpad, plus live capture of model-specific 0x02XX codes), (2) optional WH_KEYBOARD_LL hook for HID media keys F3–F6. Note: Fn+F1/F2 brightness often goes directly from EC to the display driver.",
                "允许为笔记本 Fn+ 快捷键（除“快捷键”中的 Fn+F10–F12 外）绑定单个或多个连续动作：(1) 零负载监听 HONOR BIOS OemWMIEvent（Fn+P、Fn+空格、Fn+F7–F9、Fn+R、Fn+Win、触控板及本机捕获的 0x02XX 编码）；(2) 可选通过 WH_KEYBOARD_LL 捕获 F3–F6 媒体键。注意 Fn+F1/F2 亮度常由固件直达显卡驱动。"),
            L.T("штатная реакция BIOS/Windows (переключение режима мощности, подсветки, звука и т. п.) продолжает срабатывать одновременно с вашим списком действий — возможны двойные срабатывания и конфликты. Включение HID-перехвата (WH_KEYBOARD_LL) не рекомендуется во время игр с жёсткими античитами.",
                "built-in BIOS/Windows behavior keeps firing alongside your action chain — double-triggers and side effects can happen. Enabling the optional WH_KEYBOARD_LL hook is not recommended alongside strict kernel anti-cheats.",
                "固件/系统原生行为仍会与您的动作链同时执行，可能造成双重触发或冲突；启用可选 WH_KEYBOARD_LL 键盘钩子时建议在带严格反作弊的网游中谨慎使用。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Включить расширенные Fn+ триггеры (WMI + цепочки действий)", "Enable extended Fn+ triggers (WMI + action chains)", "启用扩展 Fn+ 触发器（WMI + 动作链）"),
            Checked = HardwareSettings.ExperimentalFnTriggersEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        cbEnable.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalFnTriggersEnabled = cbEnable.Checked;
            ExperimentalFnTriggers.SyncHookState();
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };

        var cbHidHook = new CheckBox
        {
            Text = L.T("Перехватывать системные/мультимедиа HID-кнопки F3–F6 (WH_KEYBOARD_LL)", "Hook system HID media keys F3–F6 (WH_KEYBOARD_LL)", "拦截系统 HID 媒体按键 F3–F6 (WH_KEYBOARD_LL)"),
            Checked = HardwareSettings.ExperimentalFnMultimediaHookEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        cbHidHook.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalFnMultimediaHookEnabled = cbHidHook.Checked;
            ExperimentalFnTriggers.SyncHookState();
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };

        var cbAllowDoubles = new CheckBox
        {
            Text = L.T("Не подавлять штатную громкость/медиа на F3–F6 (разрешить дубли)", "Keep Windows default volume/media on F3–F6 (allow doubles)", "保留 F3–F6 系统默认音量/媒体操作（允许双重生效）"),
            Checked = !HardwareSettings.ExperimentalFnSuppressMultimediaDefault,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        cbAllowDoubles.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalFnSuppressMultimediaDefault = !cbAllowDoubles.Checked;
            _onChanged?.Invoke();
        };

        flow.Controls.Add(cbEnable);
        flow.Controls.Add(cbHidHook);
        flow.Controls.Add(cbAllowDoubles);
        flow.Controls.Add(MakeButton(
            L.T("⚙ Настроить сочетания Fn+ и мульти-действия…", "⚙ Configure Fn+ rules & multi-actions...", "⚙ 配置 Fn+ 规则与多动作链..."),
            () =>
            {
                ExperimentalFnTriggers.ShowEditorDialog(this, _notify);
                RenderCurrentGroup();
                ThemePalette.Apply(_rightHost);
                _onChanged?.Invoke();
            },
            tag: "primary"));
    }

    private void BuildTouchpadAutoCard()
    {
        int extMice = ExperimentalController.CountExternalPhysicalMice();
        var flow = CreateFeatureCard(
            L.T("Автоотключение тачпада при внешней мыши", "Auto-Disable Touchpad on External Mouse", "连接外接鼠标时自动禁用触控板"),
            L.T($"Внешних физических мышей (USB/BT): {extMice}", $"External mice detected (USB/BT): {extMice}", $"检测到外接鼠标：{extMice}"),
            "accent",
            L.T("отслеживает внешние мыши через Raw Input (исключая встроенный I2C/ACPI тачпад) и отключает тачпад через WMI 0x02 0x10 или HID (000D:0005).",
                "detects external mice via Raw Input (ignoring built-in I2C/ACPI touchpads) and disables touchpad via WMI 0x02 0x10 or HID.",
                "检测外接鼠标并通过 WMI 或 HID 自动关闭内置触控板。"),
            L.T("при сбое команды BIOS используется HID-отключение (требует прав администратора/задачи); всегда можно вернуть кнопками ниже. Уведомления видны на рабочем столе и в Borderless, но перекрываются играми в Exclusive Fullscreen.",
                "uses HID fallback if WMI ignores command (requires admin task); reversible below. Toast notifications appear on desktop and in Borderless windows, but Windows hides TopMost toasts over Exclusive Fullscreen games.",
                "若固件不支持 WMI 将使用 HID 禁用（需要管理员任务）。触控板提示弹窗可在桌面和无边框窗口显示，但会被独占全屏（Exclusive Fullscreen）游戏遮挡。"));

        var cbAutoTp = new CheckBox
        {
            Text = L.T("Автоматически отключать тачпад при подключении внешней мыши", "Disable touchpad when an external mouse is connected", "外接鼠标连接时自动关闭触控板"),
            Checked = HardwareSettings.AutoDisableTouchpadOnMouse,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 5)
        };
        cbAutoTp.Click += async (_, _) =>
        {
            bool target = cbAutoTp.Checked;
            HardwareSettings.AutoDisableTouchpadOnMouse = target;
            _onChanged?.Invoke();
            bool shouldBeEnabled = !target || ExperimentalController.CountExternalPhysicalMice() == 0;
            await HardwareCommand.ApplyAsync(
                () => PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(shouldBeEnabled),
                "--set-touchpad-enabled",
                shouldBeEnabled.ToString(),
                L.T("Не удалось переключить тачпад.", "Failed to toggle touchpad.", "无法切换触控板。"),
                () => _notify(target
                    ? (shouldBeEnabled
                        ? L.T("Автоотключение тачпада от мыши: ВКЛ (внешняя мышь не подключена).", "Touchpad auto-disable on mouse: ON (no external mouse connected).", "外接鼠标自动禁用触控板：已开启（当前未连接外接鼠标）。")
                        : L.T("Автоотключение тачпада от мыши: ВКЛ (тачпад отключён).", "Touchpad auto-disable on mouse: ON (touchpad disabled).", "外接鼠标自动禁用触控板：已开启（触控板已禁用）。"))
                    : L.T("Автоотключение тачпада от мыши: ВЫКЛ (тачпад включён).", "Touchpad auto-disable on mouse: OFF (touchpad enabled).", "外接鼠标自动禁用触控板：已关闭（触控板已启用）。")));
        };
        flow.Controls.Add(cbAutoTp);

        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        row.Controls.Add(MakeButton(L.T("Включить тачпад", "Enable touchpad", "开启触控板"), async () =>
        {
            await HardwareCommand.ApplyAsync(
                () => PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(true),
                "--set-touchpad-enabled",
                "True",
                L.T("Не удалось включить тачпад.", "Failed to enable touchpad.", "无法开启触控板。"),
                () => _notify(L.T("Тачпад включён.", "Touchpad enabled.", "触控板已开启。")));
        }));
        row.Controls.Add(MakeButton(L.T("Отключить тачпад (тест)", "Disable touchpad (test)", "禁用触控板（测试）"), async () =>
        {
            await HardwareCommand.ApplyAsync(
                () => PrivilegedHardware.TryRunTouchpadEnabledTaskAsync(false),
                "--set-touchpad-enabled",
                "False",
                L.T("Не удалось отключить тачпад.", "Failed to disable touchpad.", "无法禁用触控板。"),
                () => _notify(L.T("Тачпад отключён.", "Touchpad disabled.", "触控板已禁用。")));
        }));
        flow.Controls.Add(row);
    }

    private void BuildTouchscreenCard()
    {
        bool supported = ExperimentalController.IsTouchscreenSupported();
        bool? disabledNow = supported ? ExperimentalController.TryGetTouchscreenDisabledState() : null;

        var flow = CreateFeatureCard(
            L.T("Сенсорный экран (HID)", "Touchscreen Toggle (HID)", "触摸屏开关 (HID)"),
            supported
                ? (disabledNow == true
                    ? L.T("Статус: сенсорный экран обнаружен (ОТКЛЮЧЁН).", "Status: touchscreen detected (DISABLED).", "状态：已检测到触摸屏（已禁用）。")
                    : L.T("Статус: сенсорный экран обнаружен (ВКЛЮЧЁН).", "Status: touchscreen detected (ENABLED).", "状态：已检测到触摸屏（已启用）。"))
                : L.T("Статус: сенсорный экран НЕ обнаружен на этой модели.", "Status: no HID touchscreen detected on this laptop.", "状态：当前机型无触摸屏硬件。"),
            supported ? "accent" : "warning",
            L.T("точечно отключает в Windows только HID-слой сенсорного экрана (000D:0004), не затрагивая тачпад и мышь.",
                "disables only the HID touchscreen layer (000D:0004) without touching trackpad or mouse.",
                "仅禁用触摸屏 HID 设备 (000D:0004)，不影响触控板。"),
            L.T("требует прав администратора; на ноутбуках без сенсорного экрана управление скрыто.",
                "requires admin privileges; hidden when no touchscreen is present.",
                "需要管理员权限；无触摸屏机型隐藏控件。"));

        if (supported)
        {
            var cbTs = new CheckBox
            {
                Text = L.T("Отключить сенсорный экран (HID)", "Disable touchscreen (HID)", "禁用触摸屏 (HID)"),
                Checked = disabledNow == true,
                AutoSize = true
            };
            cbTs.Click += async (_, _) =>
            {
                bool target = cbTs.Checked;
                bool ok = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunTouchscreenDisabledTaskAsync(target),
                    "--set-touchscreen-disabled",
                    target.ToString(),
                    L.T("Не удалось переключить сенсорный экран.", "Failed to toggle touchscreen.", "无法切换触摸屏状态。"),
                    () => { ok = true; HardwareSettings.TouchscreenDisabled = target; });
                if (!ok) cbTs.Checked = !target;
            };
            flow.Controls.Add(cbTs);
        }
    }

    // -------------------------------------------------------------------------
    // Группа 2: Охлаждение и экран
    // -------------------------------------------------------------------------
    private void BuildDustCleanCard()
    {
        bool hasWmi = HardwareCapabilities.Current.HasHonorWmi;
        bool supported = hasWmi && HardwareSettings.DustCleanSupported == true;
        string status = !hasWmi
            ? L.T("Недоступно (нет HONOR WMI).", "Unavailable (no HONOR WMI).", "不可用（无 HONOR WMI）。")
            : HardwareSettings.DustCleanSupported == false
                ? L.T("Не поддерживается BIOS данной модели (0x02 0x08 0x05 вернул 0).", "Not supported by this laptop's BIOS (0x02 0x08 0x05 returned 0).", "当前机型 BIOS 不支持风扇除尘。")
                : (HardwareSettings.DustCleanActive
                    ? L.T("Активна: продувка вентиляторов работает.", "Active: fan dust cleaning running.", "运行中：正在全速除尘。")
                    : L.T("Готово: поддерживается прошивкой (перенесено из Сервиса).", "Ready: supported by BIOS (moved from Tools).", "就绪：机型支持（已从工具页移入）。"));

        var flow = CreateFeatureCard(
            L.T("Продувка вентиляторов от пыли (0x02 0x02 0x2D)", "Fan Dust Cleaning (0x02 0x02 0x2D)", "风扇除尘模式 (0x02 0x02 0x2D)"),
            status,
            supported ? "accent" : "warning",
            L.T("кратковременно раскручивает кулеры на максимум штатной командой BIOS для выдувания пыли из радиатора.",
                "briefly runs fans at maximum speed via BIOS firmware to blow dust out of vents.",
                "通过 BIOS 命令短时间全速运行风扇辅助排灰。"),
            L.T("сильный шум на время работы; на новых моделях часто отключено прошивкой.",
                "loud fan noise while active; unsupported on some newer BIOS revisions.",
                "运行时噪音较大；部分新机型固件未开放此指令。"));

        if (supported)
        {
            flow.Controls.Add(MakeButton(
                HardwareSettings.DustCleanActive
                    ? L.T("⏹ Остановить продувку пыли", "⏹ Stop dust clean", "⏹ 停止除尘")
                    : L.T("💨 Запустить продувку пыли", "💨 Start dust clean", "💨 开启风扇除尘"),
                async () =>
                {
                    bool target = !HardwareSettings.DustCleanActive;
                    await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunDustCleanTaskAsync(target),
                        "--set-dust-clean",
                        target.ToString(),
                        L.T("Продувка не поддерживается.", "Dust clean unsupported.", "不支持风扇除尘。"),
                        () => HardwareSettings.DustCleanActive = target);
                    RenderCurrentGroup();
                    ThemePalette.Apply(_rightHost);
                },
                tag: HardwareSettings.DustCleanActive ? "danger" : "primary"));
        }
    }

    private void BuildFanCurveCard()
    {
        bool curveSupported = HardwareCapabilities.Current.HasHonorWmi && FanCoolingController.IsCustomCurveFeatureAvailable();

        var flow = CreateFeatureCard(
            L.T("Кривая вентиляторов и турбо-обдув (BIOS)", "Fan Curve & Full-Speed Turbo (BIOS)", "风扇曲线与强冷 (BIOS)"),
            curveSupported
                ? L.T("Статус BIOS: ручная кривая (0x02 0x19) ПОДДЕРЖИВАЕТСЯ.", "BIOS status: custom fan curve (0x02 0x19) SUPPORTED.", "BIOS 状态：支持自定义曲线 (0x02 0x19)。")
                : L.T("Статус BIOS: ручная кривая (0x02 0x19) НЕ поддерживается — опасные кнопки скрыты.", "BIOS status: custom fan curve (0x02 0x19) NOT supported — writes hidden.", "BIOS 状态：不支持自定义曲线 (0x02 0x19) — 已隐藏写入。"),
            curveSupported ? "accent" : "warning",
            L.T("заранее проверяет поддержку BIOS и применяет монотонные профили оборотов с обязательным защитным порогом температуры.",
                "probes BIOS support first and applies monotonic fan curves with hard minimum temperature floors.",
                "检测 BIOS 支持后应用带高温安全下限的递增风扇曲线。"),
            L.T("жёсткий предохранитель запрещает <30% от 65°C, <50% от 75°C, <75% от 85°C и 100% от 90°C; несовместимый EC может игнорировать таблицу.",
                "safety floor prevents <30% @ 65°C, <50% @ 75°C, <75% @ 85°C, forces 100% @ 90°C; monitor temps after applying.",
                "强制高温保护下限防止过热；应用后仍需关注实际温度。"));

        if (curveSupported)
        {
            var presetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
            void ApplyPreset(string name, FanCoolingController.FanCurvePoint[] pts)
            {
                try
                {
                    FanCoolingController.SetCustomCurve(pts);
                    _onChanged?.Invoke();
                    _notify(L.T($"Применена безопасная кривая: {name}.", $"Applied safe fan curve: {name}.", $"已应用风扇曲线：{name}。"));
                }
                catch (Exception ex) { _notify(ex.Message); }
            }
            presetFlow.Controls.Add(MakeButton(L.T("Тихий", "Quiet", "静音"), () => ApplyPreset(L.T("Тихий", "Quiet", "静音"), FanCoolingController.QuietPreset)));
            presetFlow.Controls.Add(MakeButton(L.T("Баланс", "Balanced", "均衡"), () => ApplyPreset(L.T("Баланс", "Balanced", "均衡"), FanCoolingController.BalancedPreset)));
            presetFlow.Controls.Add(MakeButton(L.T("Игровой", "Gaming", "游戏"), () => ApplyPreset(L.T("Игровой", "Gaming", "游戏"), FanCoolingController.GamingPreset)));
            flow.Controls.Add(presetFlow);

            var cbTurbo = new CheckBox
            {
                Text = L.T("Принудительный турбо-обдув 100% (0x02 0x1A)", "Full-speed fan override 100% (0x02 0x1A)", "强制全速强冷 100% (0x02 0x1A)"),
                Checked = HardwareSettings.FanFullSpeedEnabled,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
            };
            cbTurbo.Click += async (_, _) =>
            {
                bool target = cbTurbo.Checked;
                bool ok = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunFanFullSpeedTaskAsync(target),
                    "--set-fan-full-speed",
                    target.ToString(),
                    L.T("Не удалось переключить турбо-обдув.", "Failed to toggle full-speed fan.", "无法切换全速风扇。"),
                    () => { ok = true; HardwareSettings.FanFullSpeedEnabled = target; });
                if (!ok) cbTurbo.Checked = !target;
            };
            flow.Controls.Add(cbTurbo);
        }

        if (HardwareCapabilities.Current.HasHonorWmi)
        {
            flow.Controls.Add(MakeButton(L.T("Перепроверить поддержку BIOS", "Re-probe BIOS support", "重新检测 BIOS 支持"), () =>
            {
                HardwareSettings.CustomFanCurveSupported = null;
                _ = FanCoolingController.IsCustomCurveFeatureAvailable();
                RenderCurrentGroup();
                ThemePalette.Apply(_rightHost);
            }));
        }
    }

    private void BuildBiosBrightnessCard()
    {
        var flow = CreateFeatureCard(
            L.T("Яркость экрана через BIOS WMI (0x06 0x35)", "BIOS WMI Brightness Fallback (0x06 0x35)", "BIOS WMI 亮度备用控制 (0x06 0x35)"),
            HardwareCapabilities.Current.HasHonorWmi
                ? L.T("HONOR WMI доступен (встроенная матрица).", "HONOR WMI available (built-in panel).", "HONOR WMI 接口可用。")
                : L.T("HONOR WMI не обнаружен.", "HONOR WMI not detected.", "未检测到 HONOR WMI。"),
            HardwareCapabilities.Current.HasHonorWmi ? "accent" : "warning",
            L.T("посылает прямой пошаговый сигнал яркости в BIOS 0x06 0x35 <0|1> как резерв при сбоях видеодрайвера.",
                "sends direct BIOS brightness step commands (0x06 0x35 0/1) when OS brightness fails.",
                "系统亮度控制失灵时尝试通过 BIOS 步进命令 0x06 0x35 调节内置屏幕亮度。"),
            L.T("на внешних мониторах по HDMI / USB-C / KVM не работает; часть ревизий BIOS команду игнорирует.",
                "does not control external HDMI/USB-C/KVM monitors; ignored on some BIOS versions.",
                "对外接显示器无效，部分新版 BIOS 可能忽略此命令。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Разрешить запасной шаг яркости BIOS (0x06 0x35)", "Enable BIOS brightness step fallback (0x06 0x35)", "启用 BIOS 亮度备用步进"),
            Checked = HardwareSettings.ExperimentalBiosBrightnessFallback,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        cbEnable.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalBiosBrightnessFallback = cbEnable.Checked;
            _onChanged?.Invoke();
        };
        flow.Controls.Add(cbEnable);

        if (HardwareCapabilities.Current.HasHonorWmi)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            row.Controls.Add(MakeButton(L.T("Тест: − Яркость", "Test: Brightness −", "测试：亮度 −"), () =>
            {
                bool ok = ExperimentalController.TryStepBiosDisplayBrightness(false);
                _notify(ok ? L.T("Команда 0x06 0x35 0 отправлена.", "Sent 0x06 0x35 0.", "已发送 0x06 0x35 0。") : L.T("BIOS отклонил команду.", "BIOS rejected command.", "BIOS 拒绝了命令。"));
            }));
            row.Controls.Add(MakeButton(L.T("Тест: + Яркость", "Test: Brightness +", "测试：亮度 +"), () =>
            {
                bool ok = ExperimentalController.TryStepBiosDisplayBrightness(true);
                _notify(ok ? L.T("Команда 0x06 0x35 1 отправлена.", "Sent 0x06 0x35 1.", "已发送 0x06 0x35 1。") : L.T("BIOS отклонил команду.", "BIOS rejected command.", "BIOS 拒绝了命令。"));
            }));
            flow.Controls.Add(row);
        }
    }

    // -------------------------------------------------------------------------
    // Группа 3: Скорость и WMI
    // -------------------------------------------------------------------------
    internal static Form BuildExtendedOcConfirmFormForTest()
        => CreateExtendedOcConfirmDialog(
            "NVIDIA GeForce RTX 4060 Laptop GPU",
            150, 300,
            255, 800,
            requireDelay: true,
            out _, out _);

    private static Form CreateExtendedOcConfirmDialog(
        string gpuName,
        int safeCore,
        int safeMem,
        int extCore,
        int extMem,
        bool requireDelay,
        out Button btnConfirm,
        out System.Windows.Forms.Timer? countdownTimer)
    {
        var dlg = new Form
        {
            Text = L.T(
                "⚠ Подтверждение: повышенные пределы разгона dGPU",
                "⚠ Confirmation: Extended dGPU Overclock Limits",
                "⚠ 风险确认：扩展独立显卡超频上限"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        dlg.Padding = ThemePalette.ScalePadding(dlg, 14);
        int textMaxW = ThemePalette.Scale(dlg, 470);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        root.Controls.Add(new Label
        {
            Text = L.T(
                $"Видеокарта: {gpuName}",
                $"GPU: {gpuName}",
                $"显卡：{gpuName}"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(textMaxW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        });

        root.Controls.Add(new Label
        {
            Text = L.T(
                $"• Стандартный безопасный предел: Ядро +{safeCore} МГц / Память +{safeMem} МГц\n" +
                $"• Новый разумный предел для вашей серии: Ядро +{extCore} МГц / Память +{extMem} МГц (дополнительно ограничивается реальным потолком VBIOS / драйвера NVIDIA).",
                $"• Standard safe cap: Core +{safeCore} MHz / Memory +{safeMem} MHz\n" +
                $"• Extended laptop-safe cap for your series: Core +{extCore} MHz / Memory +{extMem} MHz (still clamped by real VBIOS / NVIDIA driver limits).",
                $"• 标准安全上限：核心 +{safeCore} MHz / 显存 +{safeMem} MHz\n" +
                $"• 扩展安全上限：核心 +{extCore} MHz / 显存 +{extMem} MHz（仍受限于 VBIOS 与驱动允许的最大值）。"),
            Font = ThemePalette.SmallFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(textMaxW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        });

        root.Controls.Add(new Label
        {
            Text = L.T(
                "⚠ ЖЁСТКОЕ ПРЕДУПРЕЖДЕНИЕ О РИСКАХ:\n" +
                "1. Завышенные частоты ядра могут вызвать зависание игры, артефакты, аварийный сброс видеодрайвера (TDR) или зависание системы до перезагрузки (с потерей несохранённых данных).\n" +
                "2. Сильный разгон GDDR6-памяти (особенно > +500…+800 МГц) нередко СНИЖАЕТ FPS из-за скрытой коррекции ошибок (ECC) и повышает нагрев чипов памяти.\n" +
                "3. Программный сдвиг через NVAPI не повышает напряжение и не отключает тепловую защиту VBIOS, но вы используете повышенные пределы полностью на свой страх и риск.\n" +
                "4. При сбое просто перезагрузите ноутбук или нажмите «Сброс 0/0» — частоты вернутся в сток.",
                "⚠ STRICT RISK WARNING:\n" +
                "1. Excessive core offsets may cause game crashes, artifacts, Windows GPU driver resets (TDR), or system hangs requiring a reboot.\n" +
                "2. High GDDR6 memory offsets often REDUCE real FPS due to silent ECC error correction and add VRAM heat.\n" +
                "3. NVAPI clock offsets do not increase core voltage or bypass VBIOS thermal limits, yet stability is entirely at your own risk.\n" +
                "4. Rebooting Windows or clicking Reset 0/0 restores stock clocks cleanly.",
                "⚠ 严正风险警告：\n" +
                "1. 过高的核心频率偏移可能导致游戏崩溃、花屏、显卡驱动重置 (TDR) 或系统死机。\n" +
                "2. 过高的显存频率可能触发 ECC 纠错反而降低真实帧率，并增加显存发热量。\n" +
                "3. NVAPI 偏移不会提高电压或解锁 VBIOS 温控限制，但稳定性风险完全由您自行承担。\n" +
                "4. 如遇异常，重启电脑或点击“重置 0/0”即可恢复默认频率。"),
            Font = ThemePalette.SmallFont,
            Tag = "danger",
            AutoSize = true,
            MaximumSize = new Size(textMaxW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 10)
        });

        var btns = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            DialogResult = DialogResult.Cancel
        };

        int remaining = requireDelay ? 3 : 0;
        var localConfirm = new Button
        {
            Text = remaining > 0
                ? L.T($"Подождите ({remaining} с)…", $"Please wait ({remaining}s)...", $"请等待 ({remaining} 秒)...")
                : L.T("Я понимаю риски — включить", "I accept the risks — enable", "我已知晓风险并启用"),
            Tag = remaining > 0 ? null : "danger",
            Enabled = remaining == 0,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 0),
            DialogResult = DialogResult.OK
        };
        btnConfirm = localConfirm;

        btns.Controls.Add(btnCancel);
        btns.Controls.Add(localConfirm);
        root.Controls.Add(btns);
        dlg.Controls.Add(root);
        dlg.CancelButton = btnCancel;
        dlg.AcceptButton = remaining == 0 ? localConfirm : null;

        System.Windows.Forms.Timer? timer = null;
        if (remaining > 0)
        {
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, _) =>
            {
                remaining--;
                if (dlg.IsDisposed)
                {
                    timer.Stop();
                    return;
                }
                if (remaining > 0)
                {
                    localConfirm.Text = L.T($"Подождите ({remaining} с)…", $"Please wait ({remaining}s)...", $"请等待 ({remaining} 秒)...");
                }
                else
                {
                    timer.Stop();
                    localConfirm.Enabled = true;
                    localConfirm.Tag = "danger";
                    localConfirm.Text = L.T("Я понимаю риски — включить", "I accept the risks — enable", "我已知晓风险并启用");
                    dlg.AcceptButton = localConfirm;
                    ThemePalette.Apply(localConfirm);
                }
            };
            dlg.Shown += (_, _) => timer.Start();
            dlg.FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); };
        }
        countdownTimer = timer;

        ThemePalette.Apply(dlg);
        ThemePalette.ClampFormToWorkingArea(dlg);
        dlg.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(dlg);
        dlg.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(dlg);
        return dlg;
    }

    private void BuildExtendedGpuOcCard()
    {
        bool hasNvidia = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        string gpuName = GpuOverclockController.GetEffectiveGpuName();
        if (string.IsNullOrWhiteSpace(gpuName))
            gpuName = "NVIDIA dGPU";

        int safeCore = GpuOverclockController.GetSafeMaxCoreMhz(gpuName);
        int safeMem = GpuOverclockController.GetSafeMaxMemMhz(gpuName);
        int extCore = GpuOverclockController.GetExtendedMaxCoreMhz(gpuName);
        int extMem = GpuOverclockController.GetExtendedMaxMemMhz(gpuName);
        bool enabled = HardwareSettings.ExperimentalExtendedGpuOc && !SafeModeService.IsSafeMode;

        string status = !hasNvidia
            ? L.T("Дискретная видеокарта NVIDIA не обнаружена на этом ноутбуке.", "No discrete NVIDIA GPU detected on this laptop.", "此机型未检测到 NVIDIA 独立显卡。")
            : enabled
                ? L.T($"ВКЛЮЧЕНО ({gpuName}): предел +{extCore} / +{extMem} МГц (в пределах VBIOS).",
                    $"ENABLED ({gpuName}): cap +{extCore} / +{extMem} MHz (clamped by VBIOS).",
                    $"已开启 ({gpuName})：上限 +{extCore} / +{extMem} MHz（受 VBIOS 限制）。")
                : L.T($"Стандарт ({gpuName}): безопасный предел +{safeCore} / +{safeMem} МГц.",
                    $"Standard ({gpuName}): safe cap +{safeCore} / +{safeMem} MHz.",
                    $"标准模式 ({gpuName})：安全上限 +{safeCore} / +{safeMem} MHz。");

        var flow = CreateFeatureCard(
            L.T("Расширенные пределы разгона dGPU (NVIDIA NVAPI)", "Extended dGPU Overclock Limits (NVIDIA NVAPI)", "扩展独立显卡超频上限 (NVIDIA NVAPI)"),
            status,
            !hasNvidia ? "muted" : (enabled ? "danger" : "accent"),
            L.T($"поднимает программное ограничение ползунков MagicTray с +{safeCore}/+{safeMem} МГц до разумного предела вашей серии видеокарт (+{extCore}/+{extMem} МГц) без превышения аппаратного потолка driverMaxMhz из VBIOS. Всегда сбрасывается при перезагрузке Windows.",
                $"lifts MagicTray's slider cap from +{safeCore}/+{safeMem} MHz to a laptop-reasonable ceiling for your GPU series (+{extCore}/+{extMem} MHz), never exceeding VBIOS driverMaxMhz. Always resets on Windows reboot.",
                $"将 MagicTray 超频滑块上限从 +{safeCore}/+{safeMem} MHz 提升至同系笔记本合理上限 (+{extCore}/+{extMem} MHz)，始终受 VBIOS 硬件天花板约束并在重启后自动归零。"),
            L.T("вылеты игр, артефакты, сброс видеодрайвера TDR или снижение FPS при переразгоне памяти GDDR6 (ECC). Включение требует явного подтверждения с 3-секундной задержкой.",
                "game crashes, artifacts, TDR GPU driver resets, or lower FPS from GDDR6 ECC error correction. Requires explicit confirmation with a 3-second safety delay.",
                "可能导致游戏崩溃、花屏、驱动重置 (TDR) 或显存 ECC 纠错降帧，启用前需经过 3 秒风险确认。"));

        if (!hasNvidia)
            return;

        var cbExtended = new CheckBox
        {
            Text = L.T($"Разрешить расширенный предел разгона (+{extCore} / +{extMem} МГц)", $"Allow extended OC cap (+{extCore} / +{extMem} MHz)", $"启用扩展超频上限 (+{extCore} / +{extMem} MHz)"),
            Checked = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        cbExtended.Click += (_, _) =>
        {
            if (cbExtended.Checked)
            {
                using var confirm = CreateExtendedOcConfirmDialog(gpuName, safeCore, safeMem, extCore, extMem, requireDelay: true, out _, out _);
                if (confirm.ShowDialog(this) != DialogResult.OK)
                {
                    cbExtended.Checked = false;
                    return;
                }
                HardwareSettings.ExperimentalExtendedGpuOc = true;
            }
            else
            {
                HardwareSettings.ExperimentalExtendedGpuOc = false;
                GpuOverclockController.ClampBackToSafeIfActive();
            }

            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cbExtended);
    }

    private void BuildEcoQoSCard()
    {
        bool throttleUi = !HardwareSettings.UiEcoQoSOptOut;
        bool throttleWmi = !HardwareSettings.WmiWorkerEcoQoSOptOut;
        string status = (!throttleUi && !throttleWmi)
            ? L.T("По умолчанию: оба вывода из EcoQoS ВКЛЮЧЕНЫ (быстрые окна и потоки WMI/Fn; ~0,5–2 МБ ОЗУ).",
                "Default: both EcoQoS opt-outs ENABLED (fast UI & WMI/Fn threads; ~0.5–2 MB RAM).",
                "默认：已同时取消界面与 WMI 线程的 EcoQoS 限制（响应更快，约多 0.5–2 MB 内存）。")
            : L.T($"Ограничение EcoQoS активно: UI={(throttleUi ? "да" : "нет")}, WMI/Fn={(throttleWmi ? "да" : "нет")}.",
                $"Strict EcoQoS active: UI={(throttleUi ? "yes" : "no")}, WMI/Fn={(throttleWmi ? "yes" : "no")}.",
                $"强制 EcoQoS 已开启：界面={(throttleUi ? "是" : "否")}，WMI/Fn={(throttleWmi ? "是" : "否")}。");

        var flow = CreateFeatureCard(
            L.T("Ресурсы, потоки и принудительный EcoQoS", "Resources, Threads & Forced EcoQoS", "资源占用与强制 EcoQoS 节流"),
            status,
            (throttleUi || throttleWmi) ? "warning" : "accent",
            L.T("по умолчанию MagicTray выводит поток интерфейса (UI) и обработчик WMI-клавиш Fn из энергоограничения Windows 11 EcoQoS и ставит приоритет задачи Normal (5). Здесь можно принудительно включить троттлинг EcoQoS обратно ради максимальной экономии заряда.",
                "by default MagicTray opts both the UI thread and WMI/Fn worker threads out of Windows 11 EcoQoS throttling with Normal (5) task priority. Enable these checkboxes to force EcoQoS throttling back on for maximum battery saving.",
                "默认已将界面与 WMI/Fn 线程移出 Windows 11 EcoQoS 节流并将任务优先级设为 Normal (5)。如需极限省电，可在此重新强制启用节流。"),
            L.T("включение EcoQoS экономит ~0,5–2 МБ ОЗУ и крохи CPU, но окна и горячие клавиши Fn могут открываться чуть медленнее и с небольшими рывками.",
                "forcing EcoQoS saves ~0.5–2 MB RAM and tiny CPU ticks, but windows and Fn hotkeys may feel noticeably more sluggish.",
                "开启节流仅节省约 0.5–2 MB 内存与微量 CPU，但窗口与 Fn 热键响应可能变慢或出现卡顿。"));

        var cbThrottleUi = new CheckBox
        {
            Text = L.T("Включить EcoQoS для окон UI (отключить ускорение)", "Force EcoQoS on UI windows (disable fast UI)", "对 UI 窗口强制开启 EcoQoS（关闭界面加速）"),
            Checked = throttleUi,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        cbThrottleUi.CheckedChanged += (_, _) =>
        {
            HardwareSettings.UiEcoQoSOptOut = !cbThrottleUi.Checked;
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
            _notify(L.T("Настройка EcoQoS для UI сохранена (вступит полностью после перезапуска).", "UI EcoQoS saved (takes full effect on restart).", "界面 EcoQoS 已保存（重启后完全生效）。"));
        };

        var cbThrottleWmi = new CheckBox
        {
            Text = L.T("Включить EcoQoS для WMI / Fn и снизить приоритет", "Force EcoQoS on WMI / Fn & lower task priority", "对 WMI / Fn 强制开启 EcoQoS 并降低优先级"),
            Checked = throttleWmi,
            AutoSize = true
        };
        cbThrottleWmi.CheckedChanged += (_, _) =>
        {
            HardwareSettings.WmiWorkerEcoQoSOptOut = !cbThrottleWmi.Checked;
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };

        flow.Controls.Add(cbThrottleUi);
        flow.Controls.Add(cbThrottleWmi);
    }

    private void BuildLegacyBacklightCard()
    {
        var flow = CreateFeatureCard(
            L.T("Расширенная подсветка и старые WMI-коды", "Legacy Backlight & Extra WMI Codes", "旧款键盘背光与扩展 WMI"),
            HardwareSettings.ExperimentalLegacyBacklightWmi
                ? L.T("Статус: ВКЛЮЧЕНО.", "Status: ENABLED.", "状态：已启用。")
                : L.T("Статус: выключено (режим по умолчанию).", "Status: disabled (default).", "状态：已禁用（默认）。"),
            HardwareSettings.ExperimentalLegacyBacklightWmi ? "accent" : "muted",
            L.T("после записи подсветки (0x06 0x14) перепроверяет ответ BIOS (0x06 0x13), добавляет старую команду 0x02 0x06/07 и события 0x2B4, 0x283/0x2A3, 0x2C0.",
                "verifies backlight write via 0x06 0x13 readback, tries legacy 0x02 0x06/07 fallback, and listens for 0x2B4/0x283/0x2C0 events.",
                "写入后通过 0x06 0x13 校验、支持旧命令 0x02 0x06/07 并处理扩展 WMI 事件。"),
            L.T("на современных прошивках лишние коды/опросы могут вызывать дубли уведомлений; включайте только при сбоях подсветки на старых BIOS.",
                "may emit extra toasts on newer BIOS models; enable only for older laptop compatibility.",
                "在新款机上可能引发多余通知，仅建议老旧机型异常时启用。"));

        var cbLegacy = new CheckBox
        {
            Text = L.T("Включить перепроверку подсветки и старые WMI-коды", "Enable legacy backlight readback & extra WMI", "启用旧版背光校验与扩展 WMI"),
            Checked = HardwareSettings.ExperimentalLegacyBacklightWmi,
            AutoSize = true
        };
        cbLegacy.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalLegacyBacklightWmi = cbLegacy.Checked;
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cbLegacy);
    }

    // -------------------------------------------------------------------------
    // Группа 4: Система и Office
    // -------------------------------------------------------------------------
    private void BuildVbsHvciCard()
    {
        var st = ExperimentalController.ReadVbsHvciStatus();
        bool currentlyActive = st.VbsEnabled || st.HvciEnabled;

        var flow = CreateFeatureCard(
            L.T("Изоляция ядра Windows (VBS / HVCI)", "Windows Core Isolation (VBS / HVCI)", "Windows 内核隔离 (VBS / HVCI)"),
            L.T($"Состояние: VBS={(st.VbsEnabled ? "ВКЛ" : "выкл")}, Целостность памяти HVCI={(st.HvciEnabled ? "ВКЛ" : "выкл")}",
                $"State: VBS={(st.VbsEnabled ? "ON" : "off")}, HVCI Memory Integrity={(st.HvciEnabled ? "ON" : "off")}",
                $"状态：VBS={(st.VbsEnabled ? "开启" : "关闭")}，内存完整性 HVCI={(st.HvciEnabled ? "开启" : "关闭")}"),
            currentlyActive ? "accent" : "warning",
            L.T("переключает защиту ядра DeviceGuard / HVCI. Отключение иногда ускоряет игры, но ослабляет защиту.",
                "toggles Windows virtualization-based kernel protection (VBS/HVCI).",
                "切换 Windows 虚拟化安全与内存完整性设置。"),
            L.T("⚠ Отключение VBS/HVCI снижает защиту ядра Windows от вредоносного ПО и может конфликтовать с античитами; требует перезагрузки.",
                "⚠ Disabling VBS/HVCI lowers kernel security and may break anti-cheats; requires reboot.",
                "⚠ 关闭会降低内核防护并可能影响反作弊系统，需重启生效。"));

        flow.Controls.Add(MakeButton(
            currentlyActive
                ? L.T("Отключить VBS / HVCI...", "Disable VBS / HVCI...", "关闭 VBS / HVCI...")
                : L.T("Включить VBS / HVCI...", "Enable VBS / HVCI...", "开启 VBS / HVCI..."),
            async () =>
            {
                bool target = !currentlyActive;
                string confirmMsg = target
                    ? L.T("Включить VBS и целостность памяти HVCI? Потребуется перезагрузка Windows.", "Enable VBS & HVCI Memory Integrity? Requires a Windows reboot.", "确定开启 VBS 与 HVCI 内存完整性吗？需要重启生效。")
                    : L.T("⚠ Вы уверены, что хотите ОТКЛЮЧИТЬ изоляцию ядра VBS / HVCI?\n\nЭто снижает уровень защиты Windows и требует перезагрузки.", "⚠ Are you sure you want to DISABLE Core Isolation (VBS / HVCI)?\n\nThis reduces Windows kernel security and requires a reboot.", "⚠ 确定要关闭核心隔离 (VBS / HVCI) 吗？这会降低内核安全且需重启。");
                if (MessageBox.Show(this, confirmMsg, "MagicTray", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;

                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunVbsHvciTaskAsync(target),
                    "--set-vbs-hvci",
                    target.ToString(),
                    L.T("Не удалось изменить параметры VBS/HVCI.", "Failed to update VBS/HVCI settings.", "无法更改 VBS/HVCI 设置。"),
                    () =>
                    {
                        _notify(L.T("Настройки VBS/HVCI сохранены. Перезагрузите Windows.", "VBS/HVCI saved. Reboot Windows to apply.", "VBS/HVCI 已保存，请重启生效。"));
                        RenderCurrentGroup();
                        ThemePalette.Apply(_rightHost);
                    });
            },
            tag: currentlyActive ? "danger" : "primary"));
    }

    private void BuildOfficeCard()
    {
        var flow = CreateFeatureCard(
            L.T("Лицензия Microsoft Office (OEM)", "Microsoft Office OEM License", "Microsoft Office OEM 许可证修复"),
            L.T("Перенесено из «Сервиса» как редкая сервисная операция.", "Moved from Tools as a specialized recovery action.", "已从工具页移入此分组。"),
            "muted",
            L.T("очищает кэш токенов Office и перезапускает службы sppsvc и ClipSVC для повторного считывания заводской OEM-лицензии.",
                "clears Office license caches and restarts sppsvc/ClipSVC to re-read built-in OEM licensing.",
                "清理 Office 授权缓存并重启系统许可服务以重新激活预装 OEM 版。"),
            L.T("принудительно закроет все открытые окна Word / Excel / PowerPoint и требует прав администратора.",
                "force-closes all open Word / Excel / PowerPoint windows and requires admin privileges.",
                "会强制关闭所有已打开的 Word / Excel / PowerPoint 窗口。"));

        flow.Controls.Add(MakeButton(
            L.T("Восстановить OEM-лицензию Office...", "Repair Office OEM license...", "修复 Office OEM 许可证..."),
            () => ExtendedTools.OfficeLicenseFixer.RunInteractive(),
            tag: "danger"));

        const string officeIsoUrl = "https://www.heidoc.net/joomla/technology-science/microsoft/16-office-2021-direct-download-links";
        var lnkOfficeIso = new LinkLabel
        {
            Text = L.T(
                "Скачать официальный образ Microsoft Office 2021 (heidoc.net)",
                "Download official Microsoft Office 2021 image (heidoc.net)",
                "下载官方 Microsoft Office 2021 镜像 (heidoc.net)"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(this, 480), 0),
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 0),
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        var officeCtx = new ContextMenuStrip();
        officeCtx.Items.Add(L.T("Копировать ссылку", "Copy link", "复制链接"), null, (_, _) =>
        {
            if (ThemePalette.TrySetClipboardText(officeIsoUrl))
                _notify(L.T("Ссылка скопирована в буфер обмена.", "Link copied to clipboard.", "链接已复制到剪贴板。"));
            else
                _notify(L.T("Не удалось скопировать: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
        });
        lnkOfficeIso.ContextMenuStrip = officeCtx;
        var officeTip = new ToolTip();
        officeTip.SetToolTip(lnkOfficeIso, $"{officeIsoUrl}\n({L.T("ПКМ — скопировать ссылку", "Right-click to copy", "右键复制链接")})");
        lnkOfficeIso.LinkClicked += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                StartupManager.LaunchNonElevated(officeIsoUrl);
        };
        lnkOfficeIso.Disposed += (_, _) =>
        {
            officeCtx.Dispose();
            officeTip.Dispose();
        };
        flow.Controls.Add(lnkOfficeIso);
    }

    private void BuildPortableUsbCard()
    {
        var card = CreateFeatureCard(
            L.T("Портативная версия (на флешку)", "Portable USB Copy", "便携版（写入 U 盘）"),
            L.T("Готово: создаёт переносимую копию с очищенным конфигом (без следов и привязки к текущему ПК).", "Ready: creates a portable copy with a sanitized config (no personal data or hardware bindings).", "就绪：创建含脱敏配置的便携版（不含隐私数据与本机硬件绑定）。"),
            "accent",
            L.T("переносит язык, тему, стандартный стиль трея и безопасные общие настройки; вырезает BIOS/PowerModeMask, кэш Гц/.icc, разгон/ID dGPU, камеру/MFT, пути .exe, историю буфера, автозапуск и задачи Планировщика.", "copies language, theme, standard tray style, and safe options; strips BIOS/PowerModeMask, Hz/.icc caches, dGPU OC/ID, camera/MFT caches, .exe paths, clipboard history, startup, and scheduled tasks.", "仅迁移语言、主题、标准托盘样式与安全选项；自动剔除 BIOS/掩码、刷新率/.icc 缓存、显卡超频/ID、摄像头缓存、.exe 路径、剪贴板历史、自启与计划任务。"),
            L.T("минимальный — существующие файлы на флешке не удаляются, перезаписывается только MagicTray.exe.", "minimal — existing drive files are untouched; only MagicTray.exe is updated.", "极低 — 不会删除目标文件夹中的其他文件，仅覆盖 MagicTray.exe。"));

        var btn = new Button
        {
            Text = L.T("Создать портативную версию (на флешку)...", "Create portable version (USB)...", "创建便携版（写入 U 盘）..."),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 0)
        };
        btn.Click += (_, _) => PortableExportService.ShowCreatePortableInteractive(this, _notify);
        card.Controls.Add(btn);
    }

    private void BuildDeckConstructorCard()
    {
        var flow = CreateFeatureCard(
            L.T("Конструктор пульта", "Control Deck Constructor", "控制台布局设置"),
            L.T("Перенесено из «Сервиса» на доработку раскладки и закрепляемых действий.",
                "Moved from Tools while layout and pinned actions are being refined.",
                "已从工具页移入此分组，布局与快捷功能正在完善中。"),
            "muted",
            L.T("позволяет скрывать стандартные карточки первой вкладки «Пульт» и закреплять быстрые действия из каталога.",
                "lets you hide default cards on the first Deck tab and pin quick actions from the catalog.",
                "可隐藏首页控制台默认卡片，并从目录固定常用快捷操作。"),
            L.T("часть закрепляемых действий и раскладка при нестандартном DPI пока работают нестабильно.",
                "some pinned actions and layouts at certain DPI scales may behave inconsistently.",
                "部分快捷操作与特定 DPI 缩放下的排版可能尚不稳定。"));

        flow.Controls.Add(MakeButton(
            L.T("🎛 Открыть «Конструктор пульта»...", "🎛 Open Deck constructor...", "🎛 打开控制台布局..."),
            () => DeckLayoutSettings.ShowConstructorDialog(this, () => _onChanged?.Invoke())));
    }

    private void BuildGpuUnderclockCard()
    {
        bool hasNvidia = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        string gpuName = GpuOverclockController.GetEffectiveGpuName();
        if (string.IsNullOrWhiteSpace(gpuName))
            gpuName = "NVIDIA dGPU";

        bool enabled = HardwareSettings.ExperimentalGpuUnderclockEnabled && !SafeModeService.IsSafeMode;
        string status = !hasNvidia
            ? L.T("Дискретная видеокарта NVIDIA не обнаружена на этом ноутбуке.", "No discrete NVIDIA GPU detected on this laptop.", "此机型未检测到 NVIDIA 独立显卡。")
            : enabled
                ? L.T($"ВКЛЮЧЕНО ({gpuName}): разрешён андерклок до -300 МГц по ядру / -500 МГц по памяти (проверяется через NVAPI freqDelta.min).",
                    $"ENABLED ({gpuName}): negative clock offsets enabled down to -300 MHz core / -500 MHz mem (clamped by NVAPI freqDelta.min).",
                    $"已启用 ({gpuName})：允许核心低至 -300 MHz / 显存低至 -500 MHz 降频偏移（受 NVAPI 最小阈值约束）。")
                : L.T($"Выключено ({gpuName}): ползунки сдвига частот начинаются от 0 МГц.",
                    $"Disabled ({gpuName}): clock sliders start at 0 MHz.",
                    $"已关闭 ({gpuName})：频率滑块默认从 0 MHz 起步。");

        var flow = CreateFeatureCard(
            L.T("Андерклок dGPU (отрицательный сдвиг частот)", "dGPU Underclock (Negative Clock Offset)", "独立显卡降频（负频率偏移）"),
            status,
            !hasNvidia ? "muted" : (enabled ? "accent" : "muted"),
            L.T("открывает отрицательный диапазон ползунков Core/Memory во вкладке «Мощность» и окне разгона (до -300/-500 МГц в рамках NVAPI freqDelta.min) для снижения нагрева и шума в нетребовательных играх.",
                "unlocks negative Core/Memory offsets down to -300/-500 MHz (clamped by NVAPI freqDelta.min) in the Power tab & OC dialog to lower thermals and fan noise in lighter games.",
                "在“性能”页与超频窗口中解锁负频率偏移范围（最高可降至 -300/-500 MHz，受 VBIOS 下限限制），有助于降低轻载游戏发热与风扇噪音。"),
            L.T("слишком агрессивное занижение частот может снизить FPS или вызвать нестабильность драйвера на некоторых VBIOS.",
                "excessively negative offsets may reduce FPS or cause driver instability on some VBIOS versions.",
                "过度降频可能导致帧率下降或在部分 VBIOS 上引起驱动不稳定。"));

        if (!hasNvidia)
            return;

        var cbUnderclock = new CheckBox
        {
            Text = L.T("Разрешить отрицательный сдвиг частот dGPU (андерклок)", "Allow negative dGPU clock offsets (underclock)", "允许独立显卡负频率偏移（降频）"),
            Checked = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        cbUnderclock.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalGpuUnderclockEnabled = cbUnderclock.Checked;
            if (!cbUnderclock.Checked)
                GpuOverclockController.ClampBackToSafeIfActive();
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cbUnderclock);
    }

    private void BuildRestoreProfileGpuTuningCard()
    {
        bool hasNvidia = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        string gpuName = GpuOverclockController.GetEffectiveGpuName();
        if (string.IsNullOrWhiteSpace(gpuName))
            gpuName = "NVIDIA dGPU";

        bool enabled = HardwareSettings.ExperimentalRestoreProfileGpuTuning && !SafeModeService.IsSafeMode;
        string status = !hasNvidia
            ? L.T("Дискретная видеокарта NVIDIA не обнаружена на этом ноутбуке.", "No discrete NVIDIA GPU detected on this laptop.", "此机型未检测到 NVIDIA 独立显卡。")
            : enabled
                ? L.T($"ВКЛЮЧЕНО ({gpuName}): после запуска, выхода из сна (+10 с) или пробуждения dGPU автоматически восстановит разгон / потолок МГц активного профиля (без пробуждения спящей dGPU).",
                    $"ENABLED ({gpuName}): automatically restores the active profile's dGPU OC / clock cap after boot, wake (+10s), or when dGPU wakes (never wakes a sleeping dGPU).",
                    $"已启用 ({gpuName})：开机、唤醒（+10 秒）或独显唤醒时自动恢复活动方案的独显超频/锁频（绝不主动唤醒休眠独显）。")
                : L.T($"Выключено ({gpuName}): после сна, перезагрузки или выключения dGPU драйвер NVIDIA сбрасывает частоты к заводским до повторного выбора профиля.",
                    $"Disabled ({gpuName}): after sleep, reboot, or dGPU off/on, the NVIDIA driver resets clocks to stock until you re-apply a profile.",
                    $"已关闭 ({gpuName})：休眠、重启或开关独显后，NVIDIA 驱动会恢复默认频率，需手动重新应用方案。");

        var flow = CreateFeatureCard(
            L.T("Восстанавливать разгон / лимит dGPU профиля", "Restore profile dGPU OC / clock limit", "自动恢复方案的独显超频/锁频"),
            status,
            !hasNvidia ? "muted" : (enabled ? "accent" : "muted"),
            L.T("если в профиле заданы сдвиги частот (+Core/+Mem или андерклок) либо потолок МГц ядра, MagicTray тихо переприменит их после перезагрузки, сна или включения dGPU (если карта спит — дождётся, пока она проснётся сама).",
                "when a profile sets clock offsets (OC/underclock) or a core MHz cap, MagicTray quietly re-applies them after reboot, sleep, or dGPU re-enable (if dGPU is asleep, waits until it wakes naturally).",
                "当方案设置了频率偏移（超频/降频）或核心频率上限时，MagicTray 会在重启、睡眠唤醒或重新启用独显后静默重新应用（若独显休眠则等待其自然唤醒）。"),
            L.T("при нестабильном разгоне возможно зависание драйвера при пробуждении dGPU; для обхода при запуске удерживайте Shift (Безопасный старт).",
                "an unstable overclock may cause a driver reset when dGPU wakes; hold Shift on startup (Safe Startup) to skip automatic re-application.",
                "若超频参数不稳定，独显唤醒时可能触发驱动重置；启动时按住 Shift（安全启动）可跳过自动恢复。"));

        if (!hasNvidia)
            return;

        var cbRestore = new CheckBox
        {
            Name = "cbExperimentalRestoreProfileGpuTuning",
            Text = L.T("Автоматически восстанавливать разгон или ограничение частоты dGPU профиля", "Automatically restore profile dGPU OC or clock limit", "自动恢复方案中的独显超频或频率上限"),
            Checked = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        cbRestore.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalRestoreProfileGpuTuning = cbRestore.Checked;
            if (!cbRestore.Checked)
                HardwareSettings.LastProfileGpuTuningSlot = -1;
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cbRestore);
    }

    private void BuildWindowLayoutProtectionCard()
    {
        bool enabled = HardwareSettings.ExperimentalWindowLayoutProtectionEnabled && !SafeModeService.IsSafeMode;
        string status = enabled
            ? L.T("ВКЛЮЧЕНО: позиции окон запоминаются по конфигурации экранов и восстанавливаются после сна/переключения мониторов (0% CPU в фоне).",
                "ENABLED: window positions are saved per monitor topology and restored on wake or display switch (0% background CPU).",
                "已启用：按显示器拓扑自动记忆窗口位置，并在唤醒或切换屏幕后恢复（后台 0% CPU）。")
            : L.T("Выключено: Windows сама перемещает окна при переподключении внешнего монитора.",
                "Disabled: Windows manages window repositioning on display changes.",
                "已关闭：显示器变更时由 Windows 自行重排窗口。");

        var flow = CreateFeatureCard(
            L.T("Защита раскладки окон (после сна и смены мониторов)", "Window Layout Protection (Wake & Display Switch)", "窗口布局保护（唤醒与多屏切换）"),
            status,
            enabled ? "accent" : "muted",
            L.T("сохраняет координаты открытых окон в window_layouts.json под текущий набор мониторов (DisplaySettingsChanged / Resume) и возвращает окна обратно на свои экраны.",
                "stores open top-level window bounds in window_layouts.json per monitor setup and restores them after sleep or external display reconnect.",
                "在系统睡眠或屏幕拓扑变化后，按当前屏幕组合从 window_layouts.json 恢复窗口位置。"),
            L.T("срабатывает строго по системным событиям (одна задержка 1.2 с после пробуждения), без фоновых опросов.",
                "runs strictly on OS display/power events with a 1.2 s settle delay — zero background polling.",
                "仅响应系统电源与显示事件（唤醒延迟 1.2 秒），无后台轮询。"));

        var cb = new CheckBox
        {
            Text = L.T("Запоминать и восстанавливать позиции окон при сне / смене экранов", "Remember & restore window positions across wake/display changes", "在休眠及显示器切换时自动恢复窗口位置"),
            Checked = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        cb.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalWindowLayoutProtectionEnabled = cb.Checked;
            AppearanceOrBehaviorChanged?.Invoke();
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cb);
    }

    private void BuildClamshellCard()
    {
        bool enabled = HardwareSettings.ExperimentalClamshellAcEnabled;
        bool activeNow = ClamshellService.ShouldActivateClamshell(
            enabled,
            SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
            Screen.AllScreens.Length);
        string status = activeNow
            ? L.T("АКТИВЕН СЕЙЧАС: питание от сети + внешний монитор, закрытие крышки не отправляет ПК в сон.", "ACTIVE NOW: AC power + external display detected, lid close keeps laptop awake.", "当前生效中：插电且连接外接屏，合盖保持工作。")
            : enabled
                ? L.T("Включено в режиме ожидания (сработает от сети AC при подключении >= 2 экранов).", "Armed (activates on AC power when >= 2 screens are connected).", "已就绪（接入电源且连接外接显示器时自动生效）。")
                : L.T("Выключено: Windows использует обычное действие при закрытии крышки.", "Disabled: Windows uses its normal lid close behavior.", "已关闭：遵循 Windows 默认合盖动作。");

        var flow = CreateFeatureCard(
            L.T("Режим закрытой крышки Clamshell (AC + внешний монитор)", "AC Clamshell Mode (External Display)", "外接屏合盖不休眠模式 (Clamshell)"),
            status,
            enabled ? "accent" : "muted",
            L.T("через powrprof.dll временно ставит LIDACTION=0 (Действие не требуется) от сети только при наличии второго экрана и возвращает исходную настройку при отключении.",
                "uses powrprof.dll to set AC LIDACTION=0 while external monitors are attached and restores your previous setting when unplugged.",
                "通过 powrprof.dll 在外接显示器并插电时临时将合盖动作设为“不采取任何操作”，断开后自动还原。"),
            L.T("следите за температурой и вентиляцией клавиатуры при длительной высокой нагрузке с закрытой крышкой.",
                "ensure adequate airflow around the keyboard area during sustained heavy loads with lid closed.",
                "合盖高负载运行时请注意机身散热与通风。"));

        var cbClamshell = new CheckBox
        {
            Text = L.T("Включить режим Clamshell от сети с внешним монитором", "Enable AC Clamshell mode with external monitor", "启用插电外接屏合盖不休眠"),
            Checked = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        };
        var cbDisableFp = new CheckBox
        {
            Text = L.T("Подавлять пробуждение от сканера отпечатка при закрытой крышке", "Suppress fingerprint wake flag when lid is closed", "合盖时抑制指纹传感器误唤醒"),
            Checked = HardwareSettings.ExperimentalClamshellDisableFingerprint,
            Enabled = enabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 16, 0, 0, 2)
        };
        cbClamshell.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalClamshellAcEnabled = cbClamshell.Checked;
            ClamshellService.Sync();
            ClamshellService.SyncFingerprintWake(ClamshellService.IsLastLidClosed);
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        cbDisableFp.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalClamshellDisableFingerprint = cbDisableFp.Checked;
            ClamshellService.SyncFingerprintWake(ClamshellService.IsLastLidClosed);
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        if (enabled && HardwareSettings.ExperimentalClamshellDisableFingerprint && !ExtendedTools.IsAdmin())
        {
            flow.Controls.Add(new Label
            {
                Text = L.T(
                    "Подавление пробуждения от сканера отпечатка требует запуска от имени администратора.",
                    "Suppressing fingerprint wake requires running as Administrator.",
                    "抑制指纹传感器误唤醒需要以管理员身份运行。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(this, 480), 0),
                Margin = ThemePalette.ScalePadding(this, 16, 2, 0, 2)
            });
        }
        flow.Controls.AddRange([cbClamshell, cbDisableFp]);
    }

    private void BuildMicApoCard()
    {
        bool supported = MicApoController.IsSupported();
        int cur = MicApoController.GetCurrentScene();
        string status = supported
            ? L.T($"Ключи APO найдены (текущая сцена #{cur}).", $"APO keys detected (scene #{cur}).", $"已检测到 APO 注册表项（场景 #{cur}）。")
            : L.T("Ключи сцен микрофона HonorAPO / AwinicAPO на этой системе не обнаружены (задаётся предпочтение в реестре).", "HonorAPO / AwinicAPO mic scene registry keys not detected on this system.", "当前系统未检测到 HonorAPO / AwinicAPO 麦克风场景键。");

        var flow = CreateFeatureCard(
            L.T("Микрофонные сцены APO (Шумоподавление / Голос / Студия)", "APO Microphone Scenes (ENC / Conference / Studio)", "麦克风 APO 场景切换"),
            status,
            supported ? "accent" : "muted",
            L.T("переключает предустановку алгоритмов обработки микрофона в драйвере Honor/Awinic APO без запуска сторонней панели.",
                "switches Honor/Awinic APO microphone processing presets directly via registry.",
                "直接切换 Honor/Awinic APO 驱动的麦克风拾音与降噪场景。"),
            L.T("на моделях без драйвера HONOR/Awinic APO эффект не применяется.",
                "no effect on models without HONOR/Awinic APO drivers.",
                "在未安装对应 APO 驱动的机型上不产生效果。"));

        var cmb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2) };
        foreach (var sc in MicApoController.Scenes)
            cmb.Items.Add(L.T(sc.Ru, sc.En, sc.Zh));
        cmb.Width = ThemePalette.MeasureComboWidth(cmb, this, 240);
        cmb.SelectedIndex = Math.Clamp(cur, 0, MicApoController.Scenes.Length - 1);
        cmb.SelectedIndexChanged += (_, _) =>
        {
            if (cmb.SelectedIndex >= 0)
                MicApoController.SetScene(cmb.SelectedIndex);
        };
        flow.Controls.Add(cmb);
    }

    private void BuildDdcBrightnessCard()
    {
        var flow = CreateFeatureCard(
            L.T("Яркость внешних мониторов (DDC/CI)", "External Monitor Brightness (DDC/CI)", "外接显示器亮度调节 (DDC/CI)"),
            L.T("Нативный интерфейс dxva2.dll для регулировки яркости настольных мониторов.", "Native dxva2.dll bridge to adjust desktop monitor OSD brightness.", "通过系统原生 dxva2.dll 控制外接台式显示器亮度。"),
            "accent",
            L.T("считывает и меняет аппаратную яркость подключённых по HDMI/DisplayPort/USB-C мониторов с поддержкой DDC/CI.",
                "reads and updates hardware backlight brightness on external HDMI/DP/USB-C monitors supporting DDC/CI.",
                "读取并调节支持 DDC/CI 的 HDMI/DP/USB-C 外接显示器背光亮度。"),
            L.T("некоторые старые мониторы или адаптеры не передают команды DDC/CI; проверьте настройку DDC/CI в меню самого монитора.",
                "some displays or USB-C hubs block DDC/CI unless enabled in monitor OSD settings.",
                "部分显示器或扩展坞需要在显示器菜单中开启 DDC/CI 方可使用。"));

        flow.Controls.Add(MakeButton(
            L.T("🖥 Открыть регулятор DDC/CI...", "🖥 Open DDC/CI brightness...", "🖥 打开外接屏亮度控制..."),
            () => DdcBrightnessController.ShowDialog(this, _notify)));
    }

    private void BuildBatteryOverheatCalibrationCard()
    {
        bool guardOn = HardwareSettings.ExperimentalBatteryOverheatGuardEnabled;
        int days = HardwareSettings.ExperimentalBatteryCalibrationReminderDays;
        string calText = HardwareSettings.LastBatteryFullCalibrationUtc is { } lastCal
            ? lastCal.ToLocalTime().ToString("yyyy-MM-dd")
            : L.T("ещё не выполнялась", "never recorded", "尚未记录");

        var flow = CreateFeatureCard(
            L.T("Термозащита батареи при зарядке и напоминание калибровки", "Battery Overheat Guard & Calibration Reminder", "电池充电过热保护与校准提醒"),
            L.T($"Последняя калибровка до 100%: {calText}.", $"Last 100% calibration: {calText}.", $"上次 100% 校准时间：{calText}。"),
            guardOn || days > 0 ? "accent" : "muted",
            L.T("защита от перегрева приостанавливает быстрый заряд или рекомендует режим Дом при температуре АКБ >= 42°C (сброс при <= 38°C), а напоминание отслеживает срок с прошлой калибровки «до 100% 1 раз».",
                "overheat guard triggers thermal protection when battery reaches >= 42°C on AC (releasing <= 38°C); reminder tracks days since last Charge-100%-Once.",
                "高温保护在电池充至 ≥42°C 时触发降温策略（≤38°C 自动解除）；校准提醒可周期提示执行“单次充至 100%”。"),
            L.T("на моделях без датчика температуры АКБ (зона 0x0E) работает только счётчик дней калибровки.",
                "on laptops without EC battery thermistors (zone 0x0E), only the calendar reminder applies.",
                "若机型缺乏电池温度传感器 (0x0E)，则仅日历校准提醒生效。"));

        var cbOverheat = new CheckBox
        {
            Text = L.T("Термозащита батареи (порог ≥ 42 °C при зарядке)", "Battery overheat guard (≥ 42 °C on AC)", "启用电池高温保护 (≥ 42 °C)"),
            Checked = guardOn,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 4)
        };
        cbOverheat.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalBatteryOverheatGuardEnabled = cbOverheat.Checked;
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };

        var calRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        calRow.Controls.Add(new Label { Text = L.T("Напоминать о калибровке раз в:", "Calibration reminder:", "校准提醒周期："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0) });
        var cmbDays = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        int[] dayVals = [0, 30, 60, 90];
        cmbDays.Items.AddRange([
            L.T("Выключено", "Disabled", "关闭"),
            L.T("30 дней", "30 days", "30 天"),
            L.T("60 дней", "60 days", "60 天"),
            L.T("90 дней", "90 days", "90 天")
        ]);
        cmbDays.Width = ThemePalette.MeasureComboWidth(cmbDays, this, 120);
        int idx = Array.IndexOf(dayVals, days);
        cmbDays.SelectedIndex = idx >= 0 ? idx : 0;
        cmbDays.SelectedIndexChanged += (_, _) =>
        {
            if (cmbDays.SelectedIndex >= 0 && cmbDays.SelectedIndex < dayVals.Length)
                HardwareSettings.ExperimentalBatteryCalibrationReminderDays = dayVals[cmbDays.SelectedIndex];
        };
        calRow.Controls.Add(cmbDays);
        flow.Controls.AddRange([cbOverheat, calRow]);
    }

    private void BuildHwinfoExportCard()
    {
        bool enabled = HardwareSettings.ExperimentalHwinfoExportEnabled;
        var flow = CreateFeatureCard(
            L.T("Экспорт датчиков в HWiNFO64 (Custom Sensors)", "Export EC Sensors to HWiNFO64", "导出 EC 传感器至 HWiNFO64"),
            enabled
                ? L.T("ВКЛЮЧЕНО: запись CPU, АКБ, RAM и RPM вентиляторов в HKCU\\Software\\HWiNFO64\\Sensors\\Custom\\MagicTray.",
                    "ENABLED: publishing CPU, Battery, RAM, and Fan RPM to HKCU\\Software\\HWiNFO64\\Sensors\\Custom\\MagicTray.",
                    "已启用：向 HKCU\\Software\\HWiNFO64\\Sensors\\Custom\\MagicTray 写入传感器数据。")
                : L.T("Выключено: ветка HWiNFO64 не создаётся.", "Disabled: HWiNFO64 custom keys are cleared.", "已关闭：不会创建或保留自定义传感器键值。"),
            enabled ? "accent" : "muted",
            L.T("позволяет HWiNFO64 / RivaTuner отображать фирменные датчики HONOR EC (температура, кулеры, мощность батареи) без конфликта WMI и без пробуждения dGPU.",
                "lets HWiNFO64 / RTSS show HONOR EC thermals, fans, and battery watts passively without WMI collisions or dGPU wakes.",
                "使 HWiNFO64 / RTSS 可直接读取荣耀 EC 温度、风扇转速与电池功耗，避免冲突且不唤醒独显。"),
            L.T("использует существующие обновления датчиков — при выключенном HWiNFO64 нагрузка близка к нулю.",
                "reuses existing sensor refreshes; disabling removes all keys immediately.",
                "复用现有传感器采样，禁用后立即清理注册表项。"));

        var cb = new CheckBox
        {
            Text = L.T("Публиковать датчики в реестр для HWiNFO64", "Publish sensors to registry for HWiNFO64", "开启 HWiNFO64 传感器注册表导出"),
            Checked = enabled,
            AutoSize = true
        };
        cb.Click += (_, _) =>
        {
            HardwareSettings.ExperimentalHwinfoExportEnabled = cb.Checked;
            if (cb.Checked)
                HwinfoSensorExportService.ExportIfEnabled();
            else
                HwinfoSensorExportService.Cleanup();
            _onChanged?.Invoke();
            RenderCurrentGroup();
            ThemePalette.Apply(_rightHost);
        };
        flow.Controls.Add(cb);
    }
}
