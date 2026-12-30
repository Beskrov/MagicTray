using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Подробные окна-хабы для сложных групп настроек (Производительность, Подсветка клавиатуры,
/// Экран и цвет, Питание и крышка) с переключателем компактного/развёрнутого режима описаний.
/// </summary>
internal static class HubDialogs
{
    private const string CompactModeValue = "HubCompactMode";

    internal static bool IsCompactMode
    {
        get => AppSettingsStore.GetBool(CompactModeValue, false);
        set => AppSettingsStore.SetBool(CompactModeValue, value);
    }

    private sealed class HubBuilder
    {
        internal Form Form { get; }
        internal TableLayoutPanel Root { get; }
        private readonly List<Control> _hintControls = [];
        private readonly Button _btnCompact;
        private bool _compact;
        private Panel? _scroller;
        private bool _isPrepared;

        internal HubBuilder(string windowTitle, string headerTitle)
        {
            _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
            _compact = IsCompactMode;
            Form = new Form
            {
                Text = windowTitle,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            Form.SuspendLayout();
            Form.Padding = ThemePalette.ScalePadding(Form, 12);

            Root = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill
            };
            Root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // Шапка с названием и кнопкой переключения компактности
            var header = new TableLayoutPanel
            {
                ColumnCount = 2,
                Dock = DockStyle.Fill,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(Form, 0, 0, 0, 8)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var lblTitle = new Label
            {
                Text = headerTitle,
                Font = ThemePalette.TitleFont,
                Tag = "accent",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = ThemePalette.ScalePadding(Form, 0, 3, 12, 0)
            };
            _btnCompact = new Button
            {
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(Form, 8, 2, 8, 2),
                Margin = new Padding(0)
            };
            _btnCompact.Click += (_, _) =>
            {
                _compact = !_compact;
                IsCompactMode = _compact;
                ApplyCompactState();
            };

            header.Controls.Add(lblTitle, 0, 0);
            header.Controls.Add(_btnCompact, 1, 0);
            Root.Controls.Add(header);
        }

        internal Label MakeHint(string text, string tag = "muted")
        {
            var lbl = new Label
            {
                Text = text,
                Tag = tag,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(Form, 560), 0),
                Margin = ThemePalette.ScalePadding(Form, 2, 2, 2, 4)
            };
            _hintControls.Add(lbl);
            return lbl;
        }

        internal static void RefreshGroupHighlight(IEnumerable<Button> buttons, Button? active, string activeTag = "primary")
        {
            foreach (var b in buttons)
            {
                b.Tag = ReferenceEquals(b, active) ? activeTag : null;
                ThemePalette.Apply(b);
            }
        }

        internal Panel AddSection(string title, params Control[] controls)
        {
            var card = new Panel
            {
                Tag = "card",
                BorderStyle = BorderStyle.None,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = ThemePalette.ScalePadding(Form, 12, 9, 12, 10),
                Margin = ThemePalette.ScalePadding(Form, 0, 0, 0, 8)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Tag = "card"
            };
            card.SuspendLayout();
            flow.SuspendLayout();
            try
            {
                flow.Controls.Add(new Label
                {
                    Text = title,
                    Font = ThemePalette.BoldFont,
                    Tag = "accent",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(Form, 0, 0, 0, 6)
                });
                foreach (var c in controls)
                    flow.Controls.Add(c);
                card.Controls.Add(flow);
            }
            finally
            {
                flow.ResumeLayout(false);
                card.ResumeLayout(false);
            }
            Root.Controls.Add(card);
            return card;
        }

        internal Form PrepareFormForDisplay()
        {
            var footer = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(Form, 0, 4, 0, 0)
            };
            var btnClose = new Button
            {
                Text = L.T("Закрыть", "Close", "关闭"),
                Tag = "primary",
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(Form, 14, 3, 14, 3),
                DialogResult = DialogResult.OK
            };
            footer.Controls.Add(btnClose);
            Root.Controls.Add(footer);

            Form.Controls.Add(Root);
            Form.AcceptButton = btnClose;
            Form.CancelButton = btnClose;
            Form.ResumeLayout(false);
            ThemePalette.Apply(Form);
            _isPrepared = true;
            Form.DpiChanged += (_, _) => ReflowWindowHeight();
            ApplyCompactState();
            ReflowWindowHeight();
            return Form;
        }

        internal void ReflowWindowHeight(Rectangle? workingAreaOverride = null)
        {
            if (!_isPrepared)
                return;

            Form.PerformLayout();
            var wa = workingAreaOverride
                ?? (Form.IsHandleCreated ? Screen.FromControl(Form).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea);
            int maxW = (int)Math.Floor(wa.Width * 0.92);
            int maxH = (int)Math.Floor(wa.Height * 0.88);
            var pref = Root.PreferredSize;
            int chromeW = Math.Max(0, Form.Width - Form.ClientSize.Width);
            int chromeH = Math.Max(0, Form.Height - Form.ClientSize.Height);
            int targetW = pref.Width + Form.Padding.Horizontal + chromeW;
            int targetH = pref.Height + Form.Padding.Vertical + chromeH;
            if (targetW > maxW || targetH > maxH)
            {
                if (_scroller is null)
                {
                    Form.Controls.Remove(Root);
                    Root.Dock = DockStyle.Top;
                    _scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                    _scroller.Controls.Add(Root);
                    Form.Controls.Add(_scroller);
                    ThemePalette.Apply(_scroller);
                    Form.AutoSize = false;
                    Form.FormBorderStyle = FormBorderStyle.Sizable;
                }
                Form.Size = new Size(
                    Math.Min(maxW, targetW + SystemInformation.VerticalScrollBarWidth),
                    Math.Min(maxH, targetH));
            }
            else if (_scroller is not null)
            {
                Form.Size = new Size(
                    Math.Min(maxW, targetW),
                    Math.Min(maxH, targetH));
            }
            ThemePalette.ClampFormToWorkingArea(Form);
        }

        internal void ShowAndCleanup()
        {
            PrepareFormForDisplay();
            Form.ShowDialog();
            Form.Dispose();
        }

        private void ApplyCompactState()
        {
            Form.SuspendLayout();
            foreach (var c in _hintControls)
                c.Visible = !_compact;
            _btnCompact.Text = _compact
                ? L.T("▾ Показать описания", "▾ Show details", "▾ 展开说明")
                : L.T("▴ Компактный вид", "▴ Compact view", "▴ 紧凑视图");
            var compactSize = TextRenderer.MeasureText(
                _btnCompact.Text,
                _btnCompact.Font ?? ThemePalette.SmallFont,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine);
            _btnCompact.MinimumSize = new Size(compactSize.Width + _btnCompact.Padding.Horizontal + ThemePalette.Scale(Form, 8), 0);
            Form.ResumeLayout(true);
            ReflowWindowHeight();
        }
    }

    // =========================================================================
    // 1. Хаб «Производительность и графика»
    // =========================================================================

    internal static void ShowPerformanceHub(
        SystemProfileService profiles,
        Action updateTrayIcon,
        Action<string> notify)
    {
        var hub = CreatePerformanceHubCore(profiles, updateTrayIcon, notify, hwOverride: null);
        hub.ShowAndCleanup();
    }

    internal static Form BuildPerformanceHubForTest(
        SystemProfileService profiles,
        HardwareProfile? hwOverride = null)
        => CreatePerformanceHubCore(profiles, () => { }, _ => { }, hwOverride).PrepareFormForDisplay();

    private static HubBuilder CreatePerformanceHubCore(
        SystemProfileService profiles,
        Action updateTrayIcon,
        Action<string> notify,
        HardwareProfile? hwOverride)
    {
        var hw = hwOverride ?? HardwareCapabilities.Current;
        var hub = new HubBuilder(
            L.T("MagicTray — Центр производительности и графики", "MagicTray — Performance & Graphics Hub", "MagicTray — 性能与图形中心"),
            L.T("Производительность, CPU, GPU и профили", "Performance, CPU, GPU & Profiles", "性能、CPU、GPU 与配置"));

        Action? syncCpuIgpuUi = null;

        // --- Быстрые профили (компактный выбор + подсказка при наведении) ---
        var snap = profiles.GetProfilesSnapshot();
        var profTip = new ThemePalette.WrappedToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 200,
            ReshowDelay = 100,
            ShowAlways = true
        };
        hub.Form.Disposed += (_, _) => profTip.Dispose();

        var profFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            MaximumSize = new Size(ThemePalette.Scale(hub.Form, 560), 0),
            AutoSize = true
        };

        var cmbProfiles = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 1, 6, 4)
        };

        var btnApplyProf = new Button
        {
            Text = L.T("Применить", "Apply", "应用"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 4)
        };

        void UpdateProfileTooltip()
        {
            int idx = cmbProfiles.SelectedIndex;
            if (idx >= 0 && idx < snap.Count)
            {
                string tipText = $"{snap[idx].Name}:\n{SystemProfileService.DescribeProfileShort(snap[idx], hw)}";
                profTip.SetToolTip(cmbProfiles, tipText);
                profTip.SetToolTip(btnApplyProf, tipText);
            }
        }

        void PopulateProfileCombo(int keepIndex)
        {
            cmbProfiles.Items.Clear();
            int active = profiles.ActiveSlot;
            for (int i = 0; i < snap.Count; i++)
            {
                string prefix = i == active ? "● " : "";
                cmbProfiles.Items.Add($"{prefix}{i + 1}. {snap[i].Name}");
            }
            if (cmbProfiles.Items.Count > 0)
                cmbProfiles.SelectedIndex = Math.Clamp(keepIndex, 0, cmbProfiles.Items.Count - 1);
            cmbProfiles.Width = ThemePalette.MeasureComboWidth(cmbProfiles, hub.Form, 200);
            UpdateProfileTooltip();
        }

        PopulateProfileCombo(profiles.ActiveSlot >= 0 ? profiles.ActiveSlot : 0);
        cmbProfiles.SelectedIndexChanged += (_, _) => UpdateProfileTooltip();

        btnApplyProf.Click += (_, _) =>
        {
            int idx = cmbProfiles.SelectedIndex;
            if (idx >= 0 && idx < snap.Count)
            {
                profiles.ApplyProfileSlot(idx);
                PopulateProfileCombo(idx);
                syncCpuIgpuUi?.Invoke();
            }
        };

        var btnResetProf = new Button
        {
            Text = L.T("Сброс", "Reset", "重置"),
            Tag = "danger",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 4)
        };
        btnResetProf.Click += (_, _) =>
        {
            int curIdx = cmbProfiles.SelectedIndex;
            profiles.ResetActiveProfile();
            PopulateProfileCombo(curIdx);
            syncCpuIgpuUi?.Invoke();
        };

        var btnEditProf = new Button
        {
            Text = L.T("Настроить...", "Edit...", "编辑..."),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4)
        };
        btnEditProf.Click += (_, _) =>
        {
            int curIdx = cmbProfiles.SelectedIndex;
            profiles.ShowManagerDialog();
            snap = profiles.GetProfilesSnapshot();
            PopulateProfileCombo(profiles.ActiveSlot >= 0 ? profiles.ActiveSlot : curIdx);
            syncCpuIgpuUi?.Invoke();
        };
        profFlow.Controls.AddRange([cmbProfiles, btnApplyProf, btnResetProf, btnEditProf]);

        hub.AddSection(
            L.T("Профили настроек (действуют до перезагрузки)", "Session Profiles (reset on reboot)", "会话配置（重启后自动恢复）"),
            profFlow,
            hub.MakeHint(L.T(
                "Наведите курсор на выпадающий список, чтобы увидеть краткую сводку параметров выбранного профиля. Действуют только до перезагрузки.",
                "Hover over the selector to preview what the profile changes. Applies for the current session only.",
                "将鼠标悬停在下拉框上可查看配置摘要，仅在当前会话生效。")));

        // --- Режим мощности BIOS (если Honor WMI) ---
        if (hw.HasHonorWmi)
        {
            var biosFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            if (hw.SupportsHonorWinModes)
            {
                var winButtons = new List<(HonorBiosPowerMode Mode, Button Btn)>();
                void SyncWinHighlights()
                {
                    var cur = BiosPowerModeController.GetCurrentMode(true);
                    foreach (var (m, b) in winButtons)
                    {
                        b.Tag = cur == m
                            ? (BiosPowerModeController.IsHighPowerMode(m) ? "danger" : "primary")
                            : null;
                        ThemePalette.Apply(b);
                    }
                }
                foreach (var mode in BiosPowerModeController.FiveModeOrder)
                {
                    var captured = mode;
                    var btn = new Button
                    {
                        Text = BiosPowerModeController.GetDisplayName(captured),
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(hub.Form, 9, 3, 9, 3),
                        Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 4)
                    };
                    btn.Click += async (_, _) =>
                    {
                        byte raw = BiosPowerModeController.ToRawCode(captured, true);
                        if (raw != 0 && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunBiosPowerModeTaskAsync(raw),
                            "--set-bios-power-mode",
                            raw.ToString(),
                            L.T("Не удалось переключить режим BIOS.", "Could not switch BIOS mode.", "无法切换 BIOS 模式。"),
                            () =>
                            {
                                BiosPowerModeController.SyncStateFromRawCode(raw, true);
                                updateTrayIcon();
                                notify(L.T(
                                    $"Режим BIOS: {BiosPowerModeController.GetDisplayName(captured)}.",
                                    $"BIOS mode: {BiosPowerModeController.GetDisplayName(captured)}.",
                                    $"BIOS 模式：{BiosPowerModeController.GetDisplayName(captured)}。"));
                            });
                        SyncWinHighlights();
                    };
                    winButtons.Add((captured, btn));
                    biosFlow.Controls.Add(btn);
                }
                SyncWinHighlights();
            }
            else
            {
                var biosButtons = new List<Button>();
                Button? btnHunter = null;

                void SyncBiosHighlights()
                {
                    bool isHunter = HardwareSettings.HunterModeActive;
                    bool isPerf = HardwareSettings.PerformanceModeActive && !isHunter;
                    bool isSmart = !isHunter && !isPerf;
                    biosButtons[0].Tag = isSmart ? "primary" : null;
                    biosButtons[1].Tag = isPerf ? "primary" : null;
                    ThemePalette.Apply(biosButtons[0]);
                    ThemePalette.Apply(biosButtons[1]);
                    if (btnHunter is not null)
                    {
                        btnHunter.Tag = isHunter ? "danger" : null;
                        ThemePalette.Apply(btnHunter);
                    }
                }

                var btnSmart = new Button
                {
                    Text = BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice),
                    Tag = !HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive ? "primary" : null,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
                    Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 4)
                };
                btnSmart.Click += async (_, _) =>
                {
                    if (HardwareSettings.HunterModeActive)
                    {
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunHunterTaskAsync(false),
                            "--set-hunter", "False",
                            L.T("Не удалось выключить режим HUNTER.", "Could not disable HUNTER mode.", "无法关闭 HUNTER 模式。"),
                            () => HardwareSettings.HunterModeActive = false);
                    }
                    if (HardwareSettings.PerformanceModeActive)
                        await PowerUnlockMenu.ApplyModeAsync(updateTrayIcon);
                    SyncBiosHighlights();
                    updateTrayIcon();
                    if (!HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive)
                        notify(L.T(
                            $"Режим BIOS: {BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}.",
                            $"BIOS mode: {BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}.",
                            $"BIOS 模式：{BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}。"));
                };
                var btnPerf = new Button
                {
                    Text = L.T("Производительный (Fn+P)", "Performance (Fn+P)", "高性能模式 (Fn+P)"),
                    Tag = HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive ? "primary" : null,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
                    Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 4)
                };
                btnPerf.Click += async (_, _) =>
                {
                    if (HardwareSettings.HunterModeActive)
                    {
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunHunterTaskAsync(false),
                            "--set-hunter", "False",
                            L.T("Не удалось выключить режим HUNTER.", "Could not disable HUNTER mode.", "无法关闭 HUNTER 模式。"),
                            () => HardwareSettings.HunterModeActive = false);
                    }
                    if (!HardwareSettings.PerformanceModeActive)
                        await PowerUnlockMenu.ApplyModeAsync(updateTrayIcon);
                    SyncBiosHighlights();
                    updateTrayIcon();
                };
                biosButtons.AddRange([btnSmart, btnPerf]);
                biosFlow.Controls.AddRange([btnSmart, btnPerf]);

                if (hw.SupportsHunterMode)
                {
                    btnHunter = new Button
                    {
                        Text = "HUNTER",
                        Tag = HardwareSettings.HunterModeActive ? "danger" : null,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
                        Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4)
                    };
                    btnHunter.Click += async (_, _) =>
                    {
                        bool target = !HardwareSettings.HunterModeActive;
                        if (target && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunHunterTaskAsync(target),
                            "--set-hunter",
                            target.ToString(),
                            L.T("Не удалось переключить режим HUNTER.", "Could not switch HUNTER mode.", "无法切换 HUNTER 模式。"),
                            () =>
                            {
                                HardwareSettings.HunterModeActive = target;
                                if (target) HardwareSettings.PerformanceModeActive = false;
                                updateTrayIcon();
                                notify(target
                                    ? L.T("Режим HUNTER включён.", "HUNTER mode enabled.", "HUNTER 模式已开启。")
                                    : L.T("Режим HUNTER выключен.", "HUNTER mode disabled.", "HUNTER 模式已关闭。"));
                            });
                        SyncBiosHighlights();
                    };
                    biosFlow.Controls.Add(btnHunter);
                }
            }

            hub.AddSection(
                L.T("Режим мощности BIOS", "BIOS Power Mode", "BIOS 性能模式"),
                biosFlow);
        }

        // --- Процессор (Turbo Boost) + Встроенная графика (iGPU) ---
        int cpuSectionMaxW = ThemePalette.Scale(hub.Form, 540);
        bool syncingCpuIgpu = false;
        var lblPerfProfileNote = new Label
        {
            Name = "lblPerfHubProfileOverrideNote",
            AutoSize = true,
            UseMnemonic = false,
            Font = ThemePalette.SmallFont,
            Tag = "accent",
            MaximumSize = new Size(cpuSectionMaxW, 0),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 6),
            Visible = false
        };

        var cpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(cpuSectionMaxW, 0), Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4) };
        cpuRow.Controls.Add(new Label { Text = L.T("CPU Turbo Boost:", "CPU Turbo Boost:", "CPU 睿频："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0) });
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbTurbo.Items.AddRange(new object[]
        {
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T($"Игровой (до {GpuController.CurrentGamingCapGhzLabel} ГГц — отдаёт TDP графике)", $"Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz — frees TDP for GPU)", $"游戏限频（≤{GpuController.CurrentGamingCapGhzLabel} GHz — 为显卡释放功耗）"),
            L.T("Мягкий (Efficient Enabled)", "Efficient Enabled", "高效节能模式"),
            L.T("Отключён (макс. тишина / батарея)", "Disabled (max quiet / battery)", "完全关闭（最静音/续航）")
        });
        cmbTurbo.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbTurbo, hub.Form, 260), cpuSectionMaxW);
        cmbTurbo.SelectedIndex = (int)GpuController.CurrentEffectiveTurboBoostMode;
        cmbTurbo.SelectedIndexChanged += (_, _) =>
        {
            if (syncingCpuIgpu) return;
            if (cmbTurbo.SelectedIndex is >= 0 and <= 3)
            {
                var mode = (GpuController.CpuTurboMode)cmbTurbo.SelectedIndex;
                GpuController.TurboBoostMode = mode;
                GpuController.ApplyTurboBoostPolicy();
                notify(GpuController.GetTurboBoostModeToast(mode, GpuController.AutoPowerModeEnabled));
                syncCpuIgpuUi?.Invoke();
            }
        };
        cpuRow.Controls.Add(cmbTurbo);

        var igpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(cpuSectionMaxW, 0) };
        igpuRow.Controls.Add(new Label
        {
            Text = hw.IgpuVendor == IntegratedGpuVendor.Amd
                ? L.T("Встроенная AMD Radeon:", "Integrated AMD Radeon:", "AMD 核显功耗：")
                : L.T("Встроенная графика (iGPU):", "Integrated GPU (iGPU):", "核显功耗模式："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0)
        });
        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbIgpu.Items.AddRange(new object[]
        {
            L.T("Макс. производительность", "Max performance", "最高性能"),
            L.T("Сбалансированный", "Balanced", "平衡"),
            L.T("Экономия батареи", "Max battery", "最长续航")
        });
        cmbIgpu.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbIgpu, hub.Form, 200), cpuSectionMaxW);
        cmbIgpu.SelectedIndex = (int)GpuController.CurrentEffectiveIgpuPowerMode;
        cmbIgpu.SelectedIndexChanged += (_, _) =>
        {
            if (syncingCpuIgpu) return;
            if (cmbIgpu.SelectedIndex is >= 0 and <= 2)
            {
                var mode = (GpuController.IntegratedGpuPowerMode)cmbIgpu.SelectedIndex;
                GpuController.ApplyIntegratedGpuPowerMode(mode, persist: true);
                notify(L.T(
                    $"Встроенная графика: {GpuController.GetIgpuModeLabel(mode)}.",
                    $"Integrated GPU: {GpuController.GetIgpuModeLabel(mode)}.",
                    $"核显模式：{GpuController.GetIgpuModeLabel(mode)}。"));
                syncCpuIgpuUi?.Invoke();
            }
        };
        igpuRow.Controls.Add(cmbIgpu);

        syncCpuIgpuUi = () =>
        {
            if (hub.Form.IsDisposed) return;
            syncingCpuIgpu = true;
            try
            {
                int turboIdx = (int)GpuController.CurrentEffectiveTurboBoostMode;
                if (cmbTurbo.SelectedIndex != turboIdx)
                    cmbTurbo.SelectedIndex = turboIdx;

                int igpuIdx = (int)GpuController.CurrentEffectiveIgpuPowerMode;
                if (cmbIgpu.SelectedIndex != igpuIdx)
                    cmbIgpu.SelectedIndex = igpuIdx;

                int slot = profiles.ActiveSlot;
                if (slot >= 0)
                {
                    var latest = profiles.GetProfilesSnapshot();
                    string profName = slot < latest.Count ? latest[slot].Name : $"#{slot + 1}";
                    lblPerfProfileNote.Text = TrayCommandPopup.FormatActiveProfileOverrideNote(profName, GpuController.CurrentEffectiveCpuMaxFreqMhz);
                    lblPerfProfileNote.Visible = true;
                    TrayCommandPopup.ApplyWrappedNoteLayout(lblPerfProfileNote, cpuSectionMaxW, ThemePalette.Scale(hub.Form, 2));
                }
                else
                {
                    lblPerfProfileNote.Visible = false;
                    TrayCommandPopup.ApplyWrappedNoteLayout(lblPerfProfileNote, cpuSectionMaxW, 0);
                }
            }
            finally
            {
                syncingCpuIgpu = false;
            }
        };
        syncCpuIgpuUi();

        var igpuExtraControls = new List<Control> { lblPerfProfileNote, cpuRow, igpuRow };
        string hubIgpuMem = GpuController.FormatIntegratedGpuMemorySummary(GpuController.GetIntegratedGpuMemoryInfo());
        if (!string.IsNullOrEmpty(hubIgpuMem))
            igpuExtraControls.Add(hub.MakeHint(hubIgpuMem));
        if (GpuController.DetectIntegratedGpuControlApp(hw.IgpuVendor) is { } hubIgpuApp)
        {
            var btnHubIgpuApp = new Button
            {
                Text = L.T($"Открыть {hubIgpuApp.DisplayName}", $"Open {hubIgpuApp.DisplayName}", $"打开 {hubIgpuApp.DisplayName}"),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 4)
            };
            btnHubIgpuApp.Click += (_, _) => GpuController.TryLaunchIntegratedGpuControlApp(hubIgpuApp);
            igpuExtraControls.Add(btnHubIgpuApp);
        }
        var btnHubBench = new Button
        {
            Name = "btnPerfHubCpuGpuBenchmark",
            Text = L.T("🚀 Бенчмарк CPU / GPU…", "🚀 CPU / GPU Benchmark…", "🚀 CPU / GPU 基准测试…"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 4)
        };
        btnHubBench.Click += (_, _) => LaptopCheckupWizardForm.ShowDialog(hub.Form, notify, initialStep: 4);
        igpuExtraControls.Add(btnHubBench);
        igpuExtraControls.Add(hub.MakeHint(L.T(
            $"Совет для игр: режим «Игровой (≤{GpuController.CurrentGamingCapGhzLabel} ГГц)» снижает нагрев процессора и отдаёт общий теплопакет видеокарте (как RTX, так и встроенной Intel Arc / AMD Radeon).",
            $"Gaming tip: \"Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz)\" reduces CPU heat and frees shared TDP for the GPU (both RTX and integrated Intel Arc / AMD Radeon).",
            $"游戏建议：「游戏限频 (≤{GpuController.CurrentGamingCapGhzLabel} GHz)」可降低 CPU 发热并将功耗让给显卡（RTX 或 Intel Arc / AMD 核显）。")));

        hub.AddSection(
            L.T("Процессор (CPU) и встроенная графика (iGPU)", "CPU & Integrated GPU (iGPU)", "处理器 (CPU) 与核显 (iGPU)"),
            igpuExtraControls.ToArray());

        // --- Дискретная NVIDIA GPU + быстрый встроенный разгон (если есть на ноутбуке) ---
        if (hw.HasDiscreteNvidiaGpu)
        {
            bool dgpuOn = GpuController.IsDgpuEnabled();
            string gpuName = GpuOverclockController.GetEffectiveGpuName();
            int maxCore = GpuOverclockController.GetEffectiveMaxCoreMhz(gpuName);
            int maxMem = GpuOverclockController.GetEffectiveMaxMemMhz(gpuName);
            int greenMax = maxCore >= 200 ? 165 : 120;

            var gpuFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 6) };
            var cbDgpu = new CheckBox
            {
                Text = L.T("Дискретная видеокарта NVIDIA включена", "NVIDIA discrete GPU enabled", "开启 NVIDIA 独立显卡"),
                Checked = dgpuOn,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 12, 0)
            };

            var btnOcDetails = new Button
            {
                Text = L.T("Подробнее и риски...", "Full OC window...", "详细超频窗口..."),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3)
            };
            btnOcDetails.Click += (_, _) => GpuOverclockController.ShowDialog();
            gpuFlow.Controls.AddRange([cbDgpu, btnOcDetails]);

            // Встроенные поля быстрого разгона (не будят спящую dGPU при открытии окна!)
            var ocInputsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 6) };
            var numCore = new NumericUpDown
            {
                Minimum = 0,
                Maximum = maxCore,
                Increment = 15,
                Value = Math.Clamp(GpuOverclockController.LastKnownCoreMhz, 0, maxCore),
                Width = ThemePalette.Scale(hub.Form, 72),
                Enabled = dgpuOn,
                Margin = ThemePalette.ScalePadding(hub.Form, 4, 1, 10, 0)
            };
            var numMem = new NumericUpDown
            {
                Minimum = 0,
                Maximum = maxMem,
                Increment = 25,
                Value = Math.Clamp(GpuOverclockController.LastKnownMemMhz, 0, maxMem),
                Width = ThemePalette.Scale(hub.Form, 76),
                Enabled = dgpuOn,
                Margin = ThemePalette.ScalePadding(hub.Form, 4, 1, 10, 0)
            };

            uint[] fpsPresets = [0, 60, 90, 120, 144, 165];
            var cmbFps = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = dgpuOn,
                Margin = ThemePalette.ScalePadding(hub.Form, 4, 0, 0, 0)
            };
            int fpsIdx = 0;
            uint initialFps = GpuOverclockController.LastKnownFpsCap;
            for (int i = 0; i < fpsPresets.Length; i++)
            {
                cmbFps.Items.Add(fpsPresets[i] == 0 ? L.T("Без лимита", "No cap", "无上限") : $"{fpsPresets[i]} FPS");
                if (fpsPresets[i] == initialFps) fpsIdx = i;
            }
            cmbFps.Width = ThemePalette.MeasureComboWidth(cmbFps, hub.Form, 105);
            cmbFps.SelectedIndex = fpsIdx;

            ocInputsFlow.Controls.AddRange([
                new Label { Text = L.T("Ядро (+МГц):", "Core (+MHz):", "核心 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 0) },
                numCore,
                new Label { Text = L.T("Память (+МГц):", "Mem (+MHz):", "显存 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 0) },
                numMem,
                new Label { Text = L.T("Лимит FPS:", "FPS cap:", "帧率上限："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 0) },
                cmbFps
            ]);

            var ocBtnsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var btnOcApply = new Button
            {
                Text = L.T("Применить разгон", "Apply OC", "应用超频"),
                Tag = "primary",
                AutoSize = true,
                Enabled = dgpuOn,
                Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 2)
            };
            var btnOcReset = new Button
            {
                Text = L.T("Сброс (0 / 0)", "Reset (0 / 0)", "重置 (0 / 0)"),
                Tag = "danger",
                AutoSize = true,
                Enabled = dgpuOn,
                Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 10, 2)
            };
            var lblOcZone = new Label
            {
                Tag = "keep-color",
                AutoSize = true,
                Font = ThemePalette.SmallFont,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 0, 2)
            };

            void UpdateOcZoneLabel()
            {
                int c = (int)numCore.Value;
                if (c <= 0 && (int)numMem.Value <= 0)
                {
                    lblOcZone.Text = L.T("Штатные частоты (0 / 0)", "Stock clocks (0 / 0)", "默认频率 (0 / 0)");
                    lblOcZone.ForeColor = ThemePalette.Current.MutedForeground;
                }
                else if (c <= greenMax)
                {
                    lblOcZone.Text = L.T("● Безопасная зона", "● Safe zone", "● 安全区间");
                    lblOcZone.ForeColor = ThemePalette.SuccessColor;
                }
                else if (c < maxCore)
                {
                    lblOcZone.Text = L.T("● Повышенный сдвиг", "● High offset", "● 较高偏移");
                    lblOcZone.ForeColor = ThemePalette.WarningColor;
                }
                else
                {
                    lblOcZone.Text = L.T("● Риск нестабильности", "● Unstable risk", "● 不稳定风险");
                    lblOcZone.ForeColor = ThemePalette.DangerColor;
                }
            }
            UpdateOcZoneLabel();
            numCore.ValueChanged += (_, _) => UpdateOcZoneLabel();
            numMem.ValueChanged += (_, _) => UpdateOcZoneLabel();

            void SetInlineOcEnabled(bool enabled)
            {
                numCore.Enabled = enabled;
                numMem.Enabled = enabled;
                cmbFps.Enabled = enabled;
                btnOcApply.Enabled = enabled;
                btnOcReset.Enabled = enabled;
            }

            cbDgpu.Click += async (_, _) =>
            {
                bool target = cbDgpu.Checked;
                if (!target && !GpuController.HasActiveIntegratedGpu())
                {
                    cbDgpu.Checked = true;
                    MessageBox.Show(
                        GpuController.GetNoActiveIntegratedGpuReason(),
                        "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!target && GpuController.HasMonitorOnNvidia())
                {
                    cbDgpu.Checked = true;
                    MessageBox.Show(
                        L.T("Нельзя отключить NVIDIA: к видеокарте подключён активный монитор.",
                            "Cannot disable NVIDIA: an active monitor is connected to it.",
                            "无法关闭 NVIDIA：有外接显示器正连接到独显。"),
                        "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                cbDgpu.Enabled = false;
                bool applied = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunDgpuTaskAsync(target),
                    "--set-dgpu",
                    target.ToString(),
                    L.T("Не удалось переключить dGPU.", "Failed to switch dGPU.", "无法切换独立显卡。"),
                    () =>
                    {
                        applied = true;
                        GpuController.InvalidateDgpuStateCache();
                        notify(target
                            ? L.T("dGPU включена", "dGPU enabled", "独立显卡已开启")
                            : L.T("dGPU отключена", "dGPU disabled", "独立显卡已关闭"));
                    });
                if (!applied)
                    cbDgpu.Checked = !target;
                SetInlineOcEnabled(cbDgpu.Checked);
                cbDgpu.Enabled = true;
            };

            bool fpsChangedByUser = false;
            cmbFps.SelectedIndexChanged += (_, _) => fpsChangedByUser = true;

            btnOcApply.Click += (_, _) =>
            {
                int c = (int)numCore.Value;
                int m = (int)numMem.Value;
                if (c >= maxCore)
                {
                    var confirm = MessageBox.Show(hub.Form,
                        L.T($"Вы выбрали разгон ядра +{c} МГц — это граничное значение.\n\nВсё равно применить?",
                            $"You selected +{c} MHz Core offset — near limit.\n\nApply anyway?",
                            $"您选择了核心超频 +{c} MHz（接近上限）。\n\n仍要应用吗？"),
                        "MagicTray", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (confirm != DialogResult.Yes)
                        return;
                }

                if (GpuOverclockController.TrySetOffsetsWithElevation(c, m, out int st))
                {
                    string fpsNote = "";
                    if (fpsChangedByUser && cmbFps.SelectedIndex >= 0 && cmbFps.SelectedIndex < fpsPresets.Length)
                    {
                        uint fps = fpsPresets[cmbFps.SelectedIndex];
                        if (GpuOverclockController.TrySetGlobalFpsCap(fps, out _))
                            fpsNote = fps == 0
                                ? L.T(", FPS: без лимита", ", FPS: uncapped", "，FPS：无上限")
                                : $", FPS ≤ {fps}";
                    }
                    notify(L.T(
                        $"Разгон GPU применён: Core +{c} / Mem +{m} МГц{fpsNote}.",
                        $"GPU OC applied: Core +{c} / Mem +{m} MHz{fpsNote}.",
                        $"显卡超频已应用：核心 +{c} / 显存 +{m} MHz{fpsNote}。"));
                }
                else if (st == 1223)
                {
                    MessageBox.Show(hub.Form,
                        L.T("Отменено: для разгона GPU нужны права администратора.",
                            "Cancelled: administrator rights are required for GPU overclocking.",
                            "已取消：显卡超频需要管理员权限。"),
                        "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(hub.Form,
                        L.T($"Не удалось применить разгон (код NVAPI: {st}).",
                            $"Failed to apply overclock (NVAPI status: {st}).",
                            $"无法应用超频（NVAPI 状态码：{st}）。"),
                        "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            btnOcReset.Click += (_, _) =>
            {
                numCore.Value = 0;
                numMem.Value = 0;
                if (GpuOverclockController.TrySetOffsetsWithElevation(0, 0, out int st))
                {
                    UpdateOcZoneLabel();
                    notify(L.T("Разгон GPU сброшен (0 / 0 МГц).", "GPU OC reset (0 / 0 MHz).", "显卡超频已重置 (0 / 0 MHz)。"));
                }
                else if (st != 1223)
                {
                    MessageBox.Show(hub.Form,
                        L.T($"Не удалось сбросить разгон (код NVAPI: {st}).",
                            $"Failed to reset overclock (NVAPI status: {st}).",
                            $"无法重置超频（NVAPI 状态码：{st}）。"),
                        "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            ocBtnsFlow.Controls.AddRange([btnOcApply, btnOcReset, lblOcZone]);

            hub.AddSection(
                L.T("Дискретная видеокарта NVIDIA (dGPU) и разгон", "NVIDIA Discrete GPU (dGPU) & Overclock", "NVIDIA 独立显卡 (dGPU) 与超频"),
                gpuFlow,
                ocInputsFlow,
                ocBtnsFlow,
                hub.MakeHint(L.T(
                    "Разгон сдвигается безопасно без поднятия напряжения и сбрасывается после перезагрузки Windows. Отключение dGPU заблокировано, если к NVIDIA подключён монитор. Не используйте лимит FPS при включённой генерации кадров (DLSS / FSR FG).",
                    "Overclocking never raises voltage and resets automatically on reboot. Disabling dGPU is blocked while a monitor is attached to NVIDIA. Do not use FPS cap with Frame Generation (DLSS / FSR FG).",
                    "超频不增加电压且重启后自动恢复。若独显已连接外接显示器，将禁止关闭。开启帧生成 (DLSS / FSR FG) 时请勿启用 FPS 上限。")));
        }

        return hub;
    }

    internal static void ShowCpuTurboBoostDialog(IWin32Window? owner, Action<string>? notify = null)
    {
        var hw = HardwareCapabilities.Current;
        var hub = new HubBuilder(
            L.T("MagicTray — Настройки CPU / Turbo Boost", "MagicTray — CPU / Turbo Boost Settings", "MagicTray — CPU / 睿频设置"),
            L.T("Процессор, режим BIOS и встроенная графика", "Processor, BIOS mode & integrated GPU", "处理器、BIOS 模式与核显"));

        if (hw.SupportsHonorWinModes)
        {
            var biosFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var active = HardwareSettings.ActiveBiosPowerModeCode;
            foreach (var (code, label) in new (byte Code, string Label)[]
            {
                (0, L.T("Умный", "Smart", "智能")),
                (1, L.T("Производительный", "Performance", "性能")),
                (4, "HUNTER")
            })
            {
                byte capCode = code;
                var b = new Button
                {
                    Text = label,
                    Tag = active == capCode ? "primary" : null,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(hub.Form, 10, 3, 10, 3),
                    Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 3)
                };
                b.Click += (_, _) =>
                {
                    if (BiosPowerModeController.TrySetRawMode(capCode))
                        notify?.Invoke(L.T($"Режим BIOS: {label}", $"BIOS mode: {label}", $"BIOS 模式：{label}"));
                };
                biosFlow.Controls.Add(b);
            }
            hub.AddSection(L.T("Режим мощности BIOS", "BIOS Power Mode", "BIOS 性能模式"), biosFlow);
        }

        int cpuDlgMaxW = ThemePalette.Scale(hub.Form, 520);
        var cpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(cpuDlgMaxW, 0), Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4) };
        cpuRow.Controls.Add(new Label { Text = "CPU Turbo Boost:", AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0) });
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbTurbo.Items.AddRange(new object[]
        {
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T($"Игровой (до {GpuController.CurrentGamingCapGhzLabel} ГГц)", $"Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz)", $"游戏限频（≤{GpuController.CurrentGamingCapGhzLabel} GHz）"),
            L.T("Мягкий (Efficient Enabled)", "Efficient Enabled", "高效节能"),
            L.T("Отключён (тишина / батарея)", "Disabled (quiet / battery)", "完全关闭")
        });
        cmbTurbo.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbTurbo, hub.Form, 240), cpuDlgMaxW);
        cmbTurbo.SelectedIndex = (int)GpuController.CurrentEffectiveTurboBoostMode;
        cmbTurbo.SelectedIndexChanged += (_, _) =>
        {
            if (cmbTurbo.SelectedIndex is >= 0 and <= 3)
            {
                var mode = (GpuController.CpuTurboMode)cmbTurbo.SelectedIndex;
                GpuController.TurboBoostMode = mode;
                GpuController.ApplyTurboBoostPolicy();
                notify?.Invoke(GpuController.GetTurboBoostModeToast(mode, GpuController.AutoPowerModeEnabled));
            }
        };
        cpuRow.Controls.Add(cmbTurbo);

        var igpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(cpuDlgMaxW, 0) };
        igpuRow.Controls.Add(new Label
        {
            Text = L.T("Встроенная графика (iGPU):", "Integrated GPU (iGPU):", "核显功耗模式："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0)
        });
        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbIgpu.Items.AddRange(new object[]
        {
            L.T("Макс. производительность", "Max performance", "最高性能"),
            L.T("Сбалансированный", "Balanced", "平衡"),
            L.T("Экономия батареи", "Max battery", "最长续航")
        });
        cmbIgpu.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbIgpu, hub.Form, 200), cpuDlgMaxW);
        cmbIgpu.SelectedIndex = (int)GpuController.CurrentEffectiveIgpuPowerMode;
        cmbIgpu.SelectedIndexChanged += (_, _) =>
        {
            if (cmbIgpu.SelectedIndex is >= 0 and <= 2)
            {
                var mode = (GpuController.IntegratedGpuPowerMode)cmbIgpu.SelectedIndex;
                GpuController.ApplyIntegratedGpuPowerMode(mode, persist: true);
                notify?.Invoke(L.T(
                    $"Встроенная графика: {GpuController.GetIgpuModeLabel(mode)}.",
                    $"Integrated GPU: {GpuController.GetIgpuModeLabel(mode)}.",
                    $"核显模式：{GpuController.GetIgpuModeLabel(mode)}。"));
            }
        };
        igpuRow.Controls.Add(cmbIgpu);

        hub.AddSection(L.T("Процессор и графика", "CPU & Integrated GPU", "处理器与核显"), cpuRow, igpuRow);
        ThemePalette.Apply(hub.Form);
        ThemePalette.ClampFormToWorkingArea(hub.Form);
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        _ = ThemePalette.ShowDialogSafe(hub.Form, safeOwner);
    }

    // =========================================================================
    // 2. Хаб «Подсветка клавиатуры»
    // =========================================================================

    internal static void ShowKeyboardHub(
        SmartBacklightService smartBacklight,
        BacklightScheduleService schedule,
        Action<string> notify)
    {
        var hub = CreateKeyboardHubCore(smartBacklight, schedule, notify, forLayoutTest: false);
        hub.ShowAndCleanup();
    }

    internal static Form BuildKeyboardHubFormForTest()
    {
        using var smart = new SmartBacklightService();
        using var sched = new BacklightScheduleService();
        return CreateKeyboardHubCore(smart, sched, _ => { }, forLayoutTest: true).PrepareFormForDisplay();
    }

    private static HubBuilder CreateKeyboardHubCore(
        SmartBacklightService smartBacklight,
        BacklightScheduleService schedule,
        Action<string> notify,
        bool forLayoutTest)
    {
        var hub = new HubBuilder(
            L.T("MagicTray — Центр подсветки клавиатуры", "MagicTray — Keyboard Backlight Hub", "MagicTray — 键盘背光中心"),
            L.T("Подсветка клавиатуры и умный таймер", "Keyboard Backlight & Smart Timer", "键盘背光与智能定时"));

        var lvlFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
        var lvlButtons = new List<(KeyboardBacklightLevel Level, Button Btn)>();
        var cur = HardwareSettings.KeyboardBacklight;
        CheckBox? cbAlsRef = null;
        Label? lblAlsTargetNote = null;
        bool syncingAlsUi = false;
        void SyncAlsTargetNote()
        {
            var curLevelNow = HardwareSettings.KeyboardBacklight;
            Button? match = null;
            foreach (var (lvl, btn) in lvlButtons)
            {
                if (lvl == curLevelNow)
                {
                    match = btn;
                    break;
                }
            }
            HubBuilder.RefreshGroupHighlight(lvlButtons.Select(x => x.Btn), match);
            if (cbAlsRef is not null)
            {
                syncingAlsUi = true;
                cbAlsRef.Checked = HardwareSettings.SmartBacklightAlsEnabled;
                syncingAlsUi = false;
            }
            if (lblAlsTargetNote is not null)
            {
                string levelName = HardwareSettings.SmartBacklightAlsLevel == KeyboardBacklightLevel.High
                    ? L.T("Сильная", "Strong", "强光")
                    : L.T("Слабая", "Weak", "弱光");
                lblAlsTargetNote.Text = L.T(
                    $"Уровень при автоподсветке (ALS): {levelName} (задаётся кнопками «Слабая»/«Сильная» выше или Fn+Пробел; выключение снимает галочку Авто ALS).",
                    $"Auto ALS brightness level: {levelName} (pick Weak/Strong above or Fn+Space; turning off unchecks Auto ALS).",
                    $"自动 ALS 亮起亮度：{levelName}（可通过上方按钮或 Fn+空格设定；关闭时会立即取消勾选自动 ALS）。");
            }
        }
        void AddLvlBtn(string text, KeyboardBacklightLevel level)
        {
            var b = new Button
            {
                Text = text,
                Tag = cur == level ? "primary" : null,
                AutoSize = true,
                Padding = new Padding(10, 3, 10, 3),
                Margin = new Padding(0, 0, 6, 0)
            };
            b.Click += async (_, _) =>
            {
                await KeyboardBacklightMenu.ApplyLevelAsync(level, schedule, smartBacklight);
                SyncAlsTargetNote();
            };
            lvlButtons.Add((level, b));
            lvlFlow.Controls.Add(b);
        }
        AddLvlBtn(L.T("Выключена", "Off", "关闭"), KeyboardBacklightLevel.Off);
        AddLvlBtn(L.T("Слабая", "Weak", "弱光"), KeyboardBacklightLevel.Low);
        AddLvlBtn(L.T("Сильная", "Strong", "强光"), KeyboardBacklightLevel.High);

        hub.AddSection(
            L.T("Ручное управление подсветкой", "Manual Brightness Control", "手动亮度控制"),
            lvlFlow,
            hub.MakeHint(L.T(
                "Ручной уровень записывается напрямую в BIOS и сохраняется даже после закрытия MagicTray (настройку Fn-Lock см. во вкладке «Хоткеи»).",
                "Manual brightness is written directly to BIOS and persists after closing MagicTray (configure Fn-Lock under the Hotkeys tab).",
                "手动亮度直接写入 BIOS，关闭程序后依然有效（Fn 锁定可在“快捷键”页设置）。")));

        var cbMouse = new CheckBox
        {
            Text = L.T("Пробуждать подсветку при движении мыши / тачпада", "Wake backlight on mouse / touchpad movement", "移动鼠标或触控板时唤醒背光"),
            Checked = HardwareSettings.SmartBacklightMouseWake,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        cbMouse.CheckedChanged += (_, _) =>
        {
            HardwareSettings.SmartBacklightMouseWake = cbMouse.Checked;
            smartBacklight.SyncTimerState();
            _ = KeyboardBacklightMenu.SyncHardwareTimeoutSilentlyAsync();
        };

        var cbLock = new CheckBox
        {
            Text = L.T("Гасить подсветку при блокировке экрана (Win + L)", "Turn off backlight on lock screen (Win + L)", "锁屏时自动关闭背光 (Win + L)"),
            Checked = HardwareSettings.SmartBacklightOffOnLock,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        cbLock.CheckedChanged += (_, _) => HardwareSettings.SmartBacklightOffOnLock = cbLock.Checked;

        var cbLowBat = new CheckBox
        {
            Text = L.T("Гасить подсветку на батарее при заряде < 20%", "Turn off backlight on battery below 20%", "电池电量低于 20% 时关闭背光"),
            Checked = HardwareSettings.SmartBacklightOffLowBattery,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6)
        };
        cbLowBat.CheckedChanged += (_, _) =>
        {
            HardwareSettings.SmartBacklightOffLowBattery = cbLowBat.Checked;
            smartBacklight.SyncTimerState();
        };

        var idleRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4) };
        idleRow.Controls.Add(new Label { Text = L.T("Гасить при простое:", "Idle timeout:", "无操作关闭："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0) });
        int[] idleSecValues = [0, 15, 30, 60, 300];
        var cmbIdle = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbIdle.Items.AddRange(new object[]
        {
            L.T("Не выключать", "Never", "不关闭"),
            L.T("15 секунд", "15 seconds", "15 秒"),
            L.T("30 секунд", "30 seconds", "30 秒"),
            L.T("1 минута", "1 minute", "1 分钟"),
            L.T("5 минут", "5 minutes", "5 分钟")
        });
        cmbIdle.Width = ThemePalette.MeasureComboWidth(cmbIdle, hub.Form, 160);
        int curIdleIdx = Array.IndexOf(idleSecValues, (int)HardwareSettings.KeyboardBacklightTimeout);
        int lastAppliedIdx = curIdleIdx >= 0 ? curIdleIdx : 3;
        bool syncingIdle = false;
        cmbIdle.SelectedIndex = lastAppliedIdx;
        cmbIdle.SelectedIndexChanged += async (_, _) =>
        {
            if (syncingIdle)
                return;
            int targetIdx = cmbIdle.SelectedIndex;
            if (targetIdx < 0 || targetIdx >= idleSecValues.Length)
                return;

            bool ok = await KeyboardBacklightMenu.ApplyTimeoutAsync((ushort)idleSecValues[targetIdx]);
            if (cmbIdle.IsDisposed)
                return;

            if (ok)
            {
                lastAppliedIdx = targetIdx;
            }
            else
            {
                syncingIdle = true;
                try { cmbIdle.SelectedIndex = lastAppliedIdx; }
                finally { syncingIdle = false; }
            }
        };
        idleRow.Controls.Add(cmbIdle);

        var startupRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4) };
        startupRow.Controls.Add(new Label { Text = L.T("При запуске Windows:", "At Windows startup:", "开机启动时亮度："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 8, 0) });
        KeyboardBacklightLevel?[] startupChoices =
        [
            null,
            KeyboardBacklightLevel.Off,
            KeyboardBacklightLevel.Low,
            KeyboardBacklightLevel.High
        ];
        var cmbStartup = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbStartup.Items.AddRange(new object[]
        {
            L.T("Не менять (как оставил BIOS)", "Do not change (BIOS default)", "不更改（保持 BIOS 默认）"),
            L.T("Выключена", "Off", "关闭"),
            L.T("Слабая", "Weak", "弱光"),
            L.T("Сильная", "Strong", "强光")
        });
        cmbStartup.Width = ThemePalette.MeasureComboWidth(cmbStartup, hub.Form, 215);
        int curStartIdx = Array.IndexOf(startupChoices, HardwareSettings.SmartBacklightStartupLevel);
        cmbStartup.SelectedIndex = curStartIdx >= 0 ? curStartIdx : 0;
        cmbStartup.SelectedIndexChanged += (_, _) =>
        {
            if (cmbStartup.SelectedIndex >= 0 && cmbStartup.SelectedIndex < startupChoices.Length)
                HardwareSettings.SmartBacklightStartupLevel = startupChoices[cmbStartup.SelectedIndex];
        };
        startupRow.Controls.Add(cmbStartup);

        // --- Датчик освещённости (ALS) ---
        var initialAls = forLayoutTest
            ? new AmbientLightReading(true, true, 12f, null)
            : AmbientLightSensor.TryReadLux();
        if (!forLayoutTest && !initialAls.SensorFound && HardwareSettings.SmartBacklightAlsEnabled)
        {
            HardwareSettings.SmartBacklightAlsEnabled = false;
            smartBacklight.SyncTimerState();
        }

        var lblAlsStatus = new Label
        {
            Tag = "muted",
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 2)
        };

        void RefreshAlsStatus()
        {
            var r = AmbientLightSensor.TryReadLux();
            if (!r.SensorFound)
            {
                lblAlsStatus.Text = L.T(
                    "Датчик освещённости (ALS) не обнаружен на этой модели.",
                    "No ambient light sensor (ALS) detected on this model.",
                    "当前机型未检测到环境光传感器 (ALS)。");
            }
            else if (!r.HasReading)
            {
                lblAlsStatus.Text = L.T("Датчик найден, нет данных яркости", "Sensor found, no reading", "已找到传感器，暂无数据");
            }
            else
            {
                var (onBelow, offAbove) = SmartBacklightService.GetAlsHysteresisThresholds(HardwareSettings.SmartBacklightAlsThresholdLux);
                string cond = r.Lux <= onBelow
                    ? L.T("темно → вкл", "dark → on", "较暗 → 开")
                    : r.Lux > offAbove
                        ? L.T("светло → выкл", "bright → off", "明亮 → 关")
                        : L.T("пограничная зона", "neutral band", "过渡区间");
                lblAlsStatus.Text = L.T(
                    $"Сейчас: {r.Lux:F1} лк ({cond})",
                    $"Now: {r.Lux:F1} lux ({cond})",
                    $"当前：{r.Lux:F1} lx（{cond}）");
            }
        }
        RefreshAlsStatus();

        var cbSched = new CheckBox
        {
            Text = L.T(
                $"Расписание подсветки ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)",
                $"Backlight schedule ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)",
                $"定时背光 ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)"),
            Checked = HardwareSettings.BacklightScheduleEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 6, 0, 2)
        };

        var schedRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 18, 0, 0, 4)
        };
        var cmbOnHour = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        var cmbOffHour = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        for (int h = 0; h < 24; h++)
        {
            string label = $"{h:00}:00";
            cmbOnHour.Items.Add(label);
            cmbOffHour.Items.Add(label);
        }
        cmbOnHour.Width = ThemePalette.MeasureComboWidth(cmbOnHour, hub.Form, 76);
        cmbOffHour.Width = ThemePalette.MeasureComboWidth(cmbOffHour, hub.Form, 76);
        cmbOnHour.SelectedIndex = Math.Clamp(HardwareSettings.BacklightOnHour, 0, 23);
        cmbOffHour.SelectedIndex = Math.Clamp(HardwareSettings.BacklightOffHour, 0, 23);

        var cmbSchedLevel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbSchedLevel.Items.AddRange(new object[]
        {
            L.T("Слабая", "Weak", "弱光"),
            L.T("Сильная", "Strong", "强光")
        });
        cmbSchedLevel.Width = ThemePalette.MeasureComboWidth(cmbSchedLevel, hub.Form, 96);
        cmbSchedLevel.SelectedIndex = HardwareSettings.BacklightScheduleLevel == KeyboardBacklightLevel.High ? 1 : 0;

        cmbOnHour.Enabled = cbSched.Checked;
        cmbOffHour.Enabled = cbSched.Checked;
        cmbSchedLevel.Enabled = cbSched.Checked;

        void UpdateScheduleTitleAndApply()
        {
            cbSched.Text = L.T(
                $"Расписание подсветки ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)",
                $"Backlight schedule ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)",
                $"定时背光 ({HardwareSettings.BacklightOnHour:00}:00 — {HardwareSettings.BacklightOffHour:00}:00)");
            if (cbSched.Checked)
                _ = schedule.SettingsChangedAsync();
        }

        cmbOnHour.SelectedIndexChanged += (_, _) =>
        {
            if (cmbOnHour.SelectedIndex is >= 0 and < 24)
            {
                HardwareSettings.BacklightOnHour = cmbOnHour.SelectedIndex;
                UpdateScheduleTitleAndApply();
            }
        };
        cmbOffHour.SelectedIndexChanged += (_, _) =>
        {
            if (cmbOffHour.SelectedIndex is >= 0 and < 24)
            {
                HardwareSettings.BacklightOffHour = cmbOffHour.SelectedIndex;
                UpdateScheduleTitleAndApply();
            }
        };
        cmbSchedLevel.SelectedIndexChanged += (_, _) =>
        {
            HardwareSettings.BacklightScheduleLevel = cmbSchedLevel.SelectedIndex == 1
                ? KeyboardBacklightLevel.High
                : KeyboardBacklightLevel.Low;
            UpdateScheduleTitleAndApply();
        };

        schedRow.Controls.AddRange([
            new Label { Text = L.T("Вкл:", "On:", "开："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 4, 0) },
            cmbOnHour,
            new Label { Text = L.T("Выкл:", "Off:", "关："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 8, 5, 4, 0) },
            cmbOffHour,
            new Label { Text = L.T("Яркость:", "Level:", "亮度："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 8, 5, 4, 0) },
            cmbSchedLevel
        ]);

        cbSched.CheckedChanged += (_, _) =>
        {
            HardwareSettings.BacklightScheduleEnabled = cbSched.Checked;
            cmbOnHour.Enabled = cbSched.Checked;
            cmbOffHour.Enabled = cbSched.Checked;
            cmbSchedLevel.Enabled = cbSched.Checked;
            _ = schedule.SettingsChangedAsync();
            notify(cbSched.Checked
                ? L.T("Расписание подсветки включено.", "Backlight schedule enabled.", "已开启定时背光。")
                : L.T("Расписание подсветки выключено.", "Backlight schedule disabled.", "已关闭定时背光。"));
        };

        if (initialAls.SensorFound)
        {
            var cbAls = new CheckBox
            {
                Text = L.T("Автоподсветка по датчику освещённости (включать в темноте)", "Auto backlight via ambient light sensor (turn on in dark)", "根据环境光传感器自动背光（暗处自动开启）"),
                Checked = HardwareSettings.SmartBacklightAlsEnabled,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 2)
            };
            cbAlsRef = cbAls;
            cbAls.CheckedChanged += (_, _) =>
            {
                if (syncingAlsUi)
                    return;
                HardwareSettings.SmartBacklightAlsEnabled = cbAls.Checked;
                smartBacklight.NotifyAlsSettingsChanged();
                SyncAlsTargetNote();
            };

            lblAlsTargetNote = new Label
            {
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(hub.Form, 440), 0),
                Margin = ThemePalette.ScalePadding(hub.Form, 18, 0, 0, 4)
            };
            SyncAlsTargetNote();

            var alsRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 4) };
            int[] luxPresets = [5, 10, 20, 40];
            var cmbAlsThreshold = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            cmbAlsThreshold.Items.AddRange(new object[]
            {
                L.T("Очень темно (≤ 5 лк)", "Very dark (≤ 5 lux)", "极暗 (≤ 5 lx)"),
                L.T("Темно (≤ 10 лк)", "Dark (≤ 10 lux)", "较暗 (≤ 10 lx)"),
                L.T("Сумерки (≤ 20 лк)", "Dim (≤ 20 lux)", "微暗 (≤ 20 lx)"),
                L.T("Комната (≤ 40 лк)", "Indoor (≤ 40 lux)", "室内 (≤ 40 lx)")
            });
            cmbAlsThreshold.Width = ThemePalette.MeasureComboWidth(cmbAlsThreshold, hub.Form, 185);
            int curLuxIdx = Array.IndexOf(luxPresets, HardwareSettings.SmartBacklightAlsThresholdLux);
            cmbAlsThreshold.SelectedIndex = curLuxIdx >= 0 ? curLuxIdx : 2;
            cmbAlsThreshold.SelectedIndexChanged += (_, _) =>
            {
                if (cmbAlsThreshold.SelectedIndex >= 0 && cmbAlsThreshold.SelectedIndex < luxPresets.Length)
                {
                    HardwareSettings.SmartBacklightAlsThresholdLux = luxPresets[cmbAlsThreshold.SelectedIndex];
                    smartBacklight.NotifyAlsSettingsChanged();
                    RefreshAlsStatus();
                }
            };

            lblAlsStatus.Margin = ThemePalette.ScalePadding(hub.Form, 10, 5, 0, 0);
            if (!forLayoutTest)
            {
                var alsPreviewTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                alsPreviewTimer.Tick += (_, _) => RefreshAlsStatus();
                alsPreviewTimer.Start();
                void OnHubBacklightChanged()
                {
                    if (hub.Form.IsDisposed)
                        return;
                    try
                    {
                        if (hub.Form.InvokeRequired)
                            hub.Form.BeginInvoke(SyncAlsTargetNote);
                        else
                            SyncAlsTargetNote();
                    }
                    catch { }
                }
                KeyboardBacklightMenu.BacklightStateChanged += OnHubBacklightChanged;
                hub.Form.Disposed += (_, _) =>
                {
                    KeyboardBacklightMenu.BacklightStateChanged -= OnHubBacklightChanged;
                    alsPreviewTimer.Stop();
                    alsPreviewTimer.Dispose();
                    if (!HardwareSettings.SmartBacklightAlsEnabled)
                        AmbientLightSensor.ReleaseSubscription();
                };
            }

            alsRow.Controls.AddRange([
                new Label { Text = L.T("Порог датчика:", "Sensor threshold:", "光感阈值："), AutoSize = true, Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 6, 0) },
                cmbAlsThreshold,
                lblAlsStatus
            ]);

            hub.AddSection(
                L.T("Умная подсветка (требует работы в фоне)", "Smart Backlight (requires background app)", "智能背光（需后台运行）"),
                cbMouse, cbLock, cbLowBat, idleRow, startupRow, cbAls, lblAlsTargetNote, alsRow, cbSched, schedRow,
                hub.MakeHint(L.T(
                    "Если «Пробуждение от мыши» и датчик освещённости выключены, фоновый таймер не тикает. Стартовая яркость применяется автоматически при входе в Windows (если включён автозапуск и расписание не перехватывает управление).",
                    "When \"Wake on mouse\" and ALS auto-backlight are disabled, the background timer stops. Startup brightness applies automatically at Windows logon when Startup is enabled (unless Schedule overrides it).",
                    "关闭“鼠标唤醒”与光感背光后后台定时器会停止。开启开机自启且未启用定时背光时，开机预设亮度会在登录 Windows 时自动应用。")));
        }
        else
        {
            hub.AddSection(
                L.T("Умная подсветка (требует работы в фоне)", "Smart Backlight (requires background app)", "智能背光（需后台运行）"),
                cbMouse, cbLock, cbLowBat, idleRow, startupRow, lblAlsStatus, cbSched, schedRow,
                hub.MakeHint(L.T(
                    "Если «Пробуждение от мыши» выключено, фоновый таймер не тикает. Стартовая яркость применяется автоматически при входе в Windows (если включён автозапуск и расписание не перехватывает управление).",
                    "When \"Wake on mouse\" is disabled, the background timer stops. Startup brightness applies automatically at Windows logon when Startup is enabled (unless Schedule overrides it).",
                    "关闭“鼠标唤醒”后后台定时器会停止。开启开机自启且未启用定时背光时，开机预设亮度会在登录 Windows 时自动应用。")));
        }

        return hub;
    }

    // =========================================================================
    // 3. Хаб «Экран и цвет»
    // =========================================================================

    internal static Form BuildDisplayHubForTest() => CreateDisplayHubForm(_ => { });

    internal static void ShowDisplayHub(Action<string> notify)
    {
        var hub = CreateDisplayHubBuilder(notify);
        hub.ShowAndCleanup();
    }

    private static Form CreateDisplayHubForm(Action<string> notify)
        => CreateDisplayHubBuilder(notify).PrepareFormForDisplay();

    private static HubBuilder CreateDisplayHubBuilder(Action<string> notify)
    {
        var hub = new HubBuilder(
            L.T("MagicTray — Центр экрана и цвета", "MagicTray — Display & Color Hub", "MagicTray — 屏幕与色彩中心"),
            L.T("Частота экрана, цветовые профили и комфорт глаз", "Refresh Rate, Color Profiles & Eye Comfort", "刷新率、色彩配置与护眼模式"));

        // --- Частота экрана ---
        var rates = GpuController.GetSupportedRefreshRates();
        int curHz = GpuController.GetCurrentRefreshRate();
        var hzFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var hzButtons = new List<Button>();
        foreach (int hz in rates)
        {
            int target = hz;
            var btn = new Button
            {
                Text = $"{hz} " + L.T("Гц", "Hz", "Hz"),
                Tag = hz == curHz ? "primary" : null,
                AutoSize = true,
                Padding = new Padding(10, 3, 10, 3),
                Margin = new Padding(0, 0, 6, 4)
            };
            btn.Click += (_, _) =>
            {
                int applied = GpuController.SetDisplayRefreshRateExact(target);
                if (applied > 0)
                    AppProfileService.NotifyManualRefreshRateSelected(applied);
                HubBuilder.RefreshGroupHighlight(hzButtons, btn);
                notify(L.T($"Частота экрана: {applied} Гц.", $"Display refresh rate: {applied} Hz.", $"屏幕刷新率：{applied} Hz。"));
            };
            hzButtons.Add(btn);
            hzFlow.Controls.Add(btn);
        }
        if (rates.Count == 0)
            hzFlow.Controls.Add(new Label { Text = L.T("Доступна одна частота экрана.", "Single refresh rate available.", "当前屏幕仅支持单一刷新率。"), AutoSize = true });

        hub.AddSection(
            L.T("Частота обновления экрана", "Display Refresh Rate", "屏幕刷新率"),
            hzFlow,
            hub.MakeHint(L.T(
                "Переключение на 60 Гц в дороге экономит до 1–2 Вт на матрице. Быстрая клавиша ноутбука Honor: Fn + R.",
                "Switching to 60 Hz on battery saves 1–2 W of display power. Native Honor hotkey: Fn + R.",
                "外出使用电池时切换至 60 Hz 可节省约 1–2 W 功耗。荣耀快捷键：Fn + R。")));

        // --- Цветовые профили ---
        var colorFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var colorButtons = new List<Button>();
        var (panelActive, panelLabel) = ExtendedTools.DisplayColorManager.GetMenuState();
        bool hasBuiltInPresets = ExtendedTools.DisplayColorManager.SupportsBuiltInPresets();
        var curPreset = ExtendedTools.DisplayColorManager.CurrentPreset;
        string? curCustom = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
        bool noCustom = string.IsNullOrEmpty(curCustom);
        void AddColorBtn(string text, ExtendedTools.DisplayColorPreset preset)
        {
            var b = new Button
            {
                Text = text,
                Enabled = panelActive,
                Tag = noCustom && curPreset == preset ? "primary" : null,
                AutoSize = true,
                Padding = new Padding(9, 3, 9, 3),
                Margin = new Padding(0, 0, 6, 4)
            };
            b.Click += (_, _) =>
            {
                ExtendedTools.DisplayColorManager.Apply(preset);
                HubBuilder.RefreshGroupHighlight(colorButtons, b);
            };
            colorButtons.Add(b);
            colorFlow.Controls.Add(b);
        }
        if (hasBuiltInPresets)
        {
            AddColorBtn("Native", ExtendedTools.DisplayColorPreset.Native);
            AddColorBtn("sRGB", ExtendedTools.DisplayColorPreset.Srgb);
            AddColorBtn("DCI-P3", ExtendedTools.DisplayColorPreset.DciP3);
            if (ExtendedTools.DisplayColorManager.IsBuiltInPanelDetected())
            {
                var btnNb = new Button
                {
                    Text = "Notebookcheck",
                    Enabled = panelActive,
                    Tag = string.Equals(curCustom, "notebookcheck.icm", StringComparison.OrdinalIgnoreCase) ? "primary" : null,
                    AutoSize = true,
                    Padding = new Padding(9, 3, 9, 3),
                    Margin = new Padding(0, 0, 6, 4)
                };
                btnNb.Click += (_, _) =>
                {
                    ExtendedTools.DisplayColorManager.ApplyCustomProfile("notebookcheck.icm", isEmbedded: true);
                    HubBuilder.RefreshGroupHighlight(colorButtons, btnNb);
                };
                colorButtons.Add(btnNb);
                colorFlow.Controls.Add(btnNb);
            }
        }
        var userColorFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        void RebuildUserColorList()
        {
            userColorFlow.SuspendLayout();
            try
            {
                var old = userColorFlow.Controls.Cast<Control>().ToArray();
                userColorFlow.Controls.Clear();
                foreach (var c in old) c.Dispose();

                bool canCustom = ExtendedTools.DisplayColorManager.CanApplyCustomProfiles();
                string? activeCustom = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
                var userList = ExtendedTools.DisplayColorManager.GetUserProfiles();

                if (!canCustom)
                {
                    userColorFlow.Controls.Add(hub.MakeHint(L.T(
                        "Встроенный экран отключён или активен HDR — применение профилей временно недоступно.",
                        "Built-in display is disabled or HDR is active — custom profiles are temporarily unavailable.",
                        "内置屏幕已关闭或 HDR 已开启 — 自定义配置暂不可用。")));
                    return;
                }

                foreach (var up in userList)
                {
                    string profName = up;
                    string shortTitle = Path.GetFileNameWithoutExtension(profName);
                    if (string.IsNullOrWhiteSpace(shortTitle)) shortTitle = profName;

                    var pair = new FlowLayoutPanel
                    {
                        FlowDirection = FlowDirection.LeftToRight,
                        WrapContents = false,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Margin = new Padding(0, 0, 6, 4)
                    };
                    var bApply = new Button
                    {
                        Text = shortTitle,
                        Tag = string.Equals(activeCustom, profName, StringComparison.OrdinalIgnoreCase) ? "primary" : null,
                        AutoSize = true,
                        Padding = new Padding(9, 3, 9, 3),
                        Margin = new Padding(0)
                    };
                    bApply.Click += (_, _) =>
                    {
                        ExtendedTools.DisplayColorManager.ApplyCustomProfile(profName, isEmbedded: false);
                        HubBuilder.RefreshGroupHighlight(colorButtons, null);
                        RebuildUserColorList();
                    };
                    var bDel = new Button
                    {
                        Text = "×",
                        AutoSize = true,
                        Padding = new Padding(4, 3, 4, 3),
                        Margin = new Padding(1, 0, 0, 0)
                    };
                    bDel.Click += (_, _) =>
                    {
                        var confirm = MessageBox.Show(
                            L.T($"Удалить пользовательский профиль «{profName}» из списка?",
                                $"Remove custom profile \"{profName}\" from the list?",
                                $"确定从列表中移除自定义配置文件“{profName}”吗？"),
                            "MagicTray",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);
                        if (confirm == DialogResult.Yes)
                        {
                            ExtendedTools.DisplayColorManager.RemoveUserProfile(profName);
                            RebuildUserColorList();
                        }
                    };
                    pair.Controls.AddRange([bApply, bDel]);
                    userColorFlow.Controls.Add(pair);
                }

                var btnAddCustom = new Button
                {
                    Text = L.T("+ Добавить свой профиль (.icc / .icm)…", "+ Add custom profile (.icc / .icm)...", "+ 添加自定义配置文件 (.icc / .icm)..."),
                    AutoSize = true,
                    Padding = new Padding(9, 3, 9, 3),
                    Margin = new Padding(0, 0, 6, 4)
                };
                btnAddCustom.Click += (_, _) =>
                {
                    ExtendedTools.DisplayColorManager.AddCustomProfileInteractive(hub.Form);
                    RebuildUserColorList();
                };
                userColorFlow.Controls.Add(btnAddCustom);
                ThemePalette.Apply(userColorFlow);
            }
            finally
            {
                userColorFlow.ResumeLayout(true);
            }
        }
        RebuildUserColorList();

        hub.AddSection(
            L.T("Цветовые профили экрана", "Display Color Profiles", "屏幕色彩配置"),
            colorFlow,
            userColorFlow,
            hub.MakeHint(hasBuiltInPresets
                ? L.T(
                    "sRGB убирает перенасыщенность на широких экранах; DCI-P3 — для кино и HDR; Notebookcheck — калибровка под 16\" Honor (LHC90E2). Ниже отображаются все добавленные вами .icc/.icm профили.",
                    "sRGB removes oversaturation on wide-gamut panels; DCI-P3 is for movies; Notebookcheck is calibrated for 16\" Honor (LHC90E2). All your custom .icc/.icm profiles are listed below.",
                    "sRGB 适合广色域屏幕防过饱和；DCI-P3 适合影音；Notebookcheck 针对 16 英寸荣耀屏校色。下方列出所有自定义 .icc/.icm 配置。")
                : panelLabel));

        // --- Тон экрана (цветовая температура) и Автотон ---
        bool hdrActive = ExtendedTools.DisplayColorManager.IsBuiltInHdrActive();
        bool alsAvailable = AmbientLightSensor.IsSensorAvailable();
        int currentKelvin = DisplayColorToneController.EffectiveKelvin;
        bool autoToneOn = HardwareSettings.DisplayAutoToneEnabled;

        var tonePresetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var toneButtons = new List<Button>();
        var trkKelvin = new TrackBar
        {
            Minimum = DisplayColorToneController.MinKelvin,
            Maximum = DisplayColorToneController.MaxKelvin,
            TickFrequency = 500,
            SmallChange = 100,
            LargeChange = 250,
            Value = Math.Clamp(currentKelvin, DisplayColorToneController.MinKelvin, DisplayColorToneController.MaxKelvin),
            Enabled = !hdrActive,
            AutoSize = false,
            Size = new Size(ThemePalette.Scale(hub.Form, 260), ThemePalette.Scale(hub.Form, 32)),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 8, 0)
        };
        var lblKelvin = new Label
        {
            Text = $"{trkKelvin.Value} K",
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(hub.Form, 2, 8, 0, 0)
        };
        bool syncingTone = false;

        Button AddTonePresetBtn(string label, int kelvin)
        {
            var b = new Button
            {
                Text = label,
                Enabled = !hdrActive,
                Tag = !autoToneOn && Math.Abs(currentKelvin - kelvin) < 100 ? "primary" : null,
                AutoSize = true,
                Padding = new Padding(9, 3, 9, 3),
                Margin = new Padding(0, 0, 6, 4)
            };
            b.Click += (_, _) =>
            {
                syncingTone = true;
                try
                {
                    trkKelvin.Value = kelvin;
                    lblKelvin.Text = $"{kelvin} K";
                }
                finally { syncingTone = false; }
                DisplayColorToneController.SetManualKelvin(kelvin, notify);
                HubBuilder.RefreshGroupHighlight(toneButtons, b);
            };
            toneButtons.Add(b);
            tonePresetFlow.Controls.Add(b);
            return b;
        }

        var btnCool = AddTonePresetBtn(L.T("Холодный (~7500K)", "Cool (~7500K)", "冷色调 (~7500K)"), DisplayColorToneController.CoolKelvin);
        var btnStd = AddTonePresetBtn(L.T("Стандарт (6500K)", "Standard (6500K)", "标准 (6500K)"), DisplayColorToneController.StandardKelvin);
        var btnWarm = AddTonePresetBtn(L.T("Тёплый (~5500K)", "Warm (~5500K)", "暖色调 (~5500K)"), DisplayColorToneController.WarmKelvin);

        var cbAutoTone = new CheckBox
        {
            Text = L.T("Автотон (по датчику освещённости)", "Auto-Tone (follow ambient light sensor)", "自动色温（跟随环境光传感器）"),
            Checked = autoToneOn,
            Enabled = !hdrActive && alsAvailable,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 2)
        };
        cbAutoTone.Click += (_, _) =>
        {
            bool applied = DisplayColorToneController.Instance.SetAutoToneEnabled(cbAutoTone.Checked, notify);
            if (!applied)
                cbAutoTone.Checked = HardwareSettings.DisplayAutoToneEnabled;
            int eff = DisplayColorToneController.EffectiveKelvin;
            syncingTone = true;
            try
            {
                trkKelvin.Value = Math.Clamp(eff, trkKelvin.Minimum, trkKelvin.Maximum);
                lblKelvin.Text = $"{trkKelvin.Value} K";
            }
            finally { syncingTone = false; }
            Button? match = cbAutoTone.Checked ? null : (Math.Abs(eff - DisplayColorToneController.CoolKelvin) < 100 ? btnCool : (Math.Abs(eff - DisplayColorToneController.WarmKelvin) < 100 ? btnWarm : (Math.Abs(eff - DisplayColorToneController.StandardKelvin) < 100 ? btnStd : null)));
            HubBuilder.RefreshGroupHighlight(toneButtons, match);
        };

        trkKelvin.Scroll += (_, _) =>
        {
            if (syncingTone)
                return;
            int k = ((int)Math.Round(trkKelvin.Value / 50.0)) * 50;
            lblKelvin.Text = $"{k} K";
            if (cbAutoTone.Checked)
                cbAutoTone.Checked = false;
            DisplayColorToneController.SetManualKelvin(k, notify: null, silent: true);
            Button? match = Math.Abs(k - DisplayColorToneController.CoolKelvin) < 50 ? btnCool
                : Math.Abs(k - DisplayColorToneController.StandardKelvin) < 50 ? btnStd
                : Math.Abs(k - DisplayColorToneController.WarmKelvin) < 50 ? btnWarm
                : null;
            HubBuilder.RefreshGroupHighlight(toneButtons, match);
        };

        var toneSliderRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 2)
        };
        toneSliderRow.Controls.AddRange([trkKelvin, lblKelvin]);

        string toneHint = hdrActive
            ? L.T(
                "На встроенном экране включён HDR — настройка тона работает только в режиме SDR.",
                "HDR is active on the built-in display — color temperature works in SDR mode only.",
                "内置屏幕已开启 HDR，色温调节仅支持 SDR 模式。")
            : alsAvailable
                ? L.T(
                    "Регулирует баланс белого встроенного экрана отдельно от цветовых профилей sRGB/DCI-P3. Автотон использует цветной датчик (если поддерживается) или адаптивную кривую по освещённости (lux).",
                    "Adjusts the built-in panel white balance separately from sRGB/DCI-P3 profiles. Auto-Tone uses a true color sensor when supported, or an adaptive lux curve otherwise.",
                    "独立于 sRGB/DCI-P3 配置调节内置屏幕白平衡。自动色温支持色温传感器或按环境光（lux）自适应调节。")
                : L.T(
                    "Регулирует баланс белого встроенного экрана отдельно от цветовых профилей sRGB/DCI-P3. Датчик освещённости не обнаружен — доступен ручной режим.",
                    "Adjusts the built-in panel white balance separately from sRGB/DCI-P3 profiles. No ambient light sensor detected — manual mode only.",
                    "独立于 sRGB/DCI-P3 配置调节内置屏幕白平衡。未检测到环境光传感器，仅支持手动调节。");

        hub.AddSection(
            L.T("Тон экрана и Автотон", "Color Temperature & Auto-Tone", "屏幕色温与自动色温"),
            tonePresetFlow,
            toneSliderRow,
            cbAutoTone,
            hub.MakeHint(toneHint));

        // --- Комфорт и встроенный экран ---
        var extraFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnComfort = new Button
        {
            Text = L.T("Защита глаз / Эл. книга (цикл)", "Eye care / E-book (cycle)", "护眼 / 电子书（循环）"),
            AutoSize = true,
            Padding = new Padding(9, 3, 9, 3),
            Margin = new Padding(0, 0, 6, 4)
        };
        btnComfort.Click += (_, _) => GpuController.CycleDisplayComfortMode();

        var btnShadowBoost = new Button
        {
            Text = L.T(
                $"Тени (шутеры): {DisplayShadowBoostController.GetLevelLabel(DisplayShadowBoostController.CurrentLevel)}",
                $"Shadow boost: {DisplayShadowBoostController.GetLevelLabel(DisplayShadowBoostController.CurrentLevel)}",
                $"暗部提亮：{DisplayShadowBoostController.GetLevelLabel(DisplayShadowBoostController.CurrentLevel)}"),
            AutoSize = true,
            Padding = new Padding(9, 3, 9, 3),
            Margin = new Padding(0, 0, 6, 4)
        };
        btnShadowBoost.Click += (_, _) =>
        {
            var lvl = DisplayShadowBoostController.Cycle(notify);
            btnShadowBoost.Text = L.T(
                $"Тени (шутеры): {DisplayShadowBoostController.GetLevelLabel(lvl)}",
                $"Shadow boost: {DisplayShadowBoostController.GetLevelLabel(lvl)}",
                $"暗部提亮：{DisplayShadowBoostController.GetLevelLabel(lvl)}");
        };

        var btnBuiltin = new Button
        {
            Text = L.T("Вкл / Выкл встроенный экран", "Toggle built-in display", "开关内置屏幕"),
            AutoSize = true,
            Padding = new Padding(9, 3, 9, 3),
            Margin = new Padding(0, 0, 6, 4)
        };
        btnBuiltin.Click += (_, _) => InternalDisplayController.ToggleBuiltInDisplay(notify);

        var btnBlack = new Button
        {
            Text = L.T("Чёрная шторка (погасить экран)", "Black curtain (screen off)", "黑屏遮罩（熄屏）"),
            AutoSize = true,
            Padding = new Padding(9, 3, 9, 3),
            Margin = new Padding(0, 0, 0, 4)
        };
        btnBlack.Click += (_, _) => CustomHotkeyManager.TriggerBuiltInScreenOff();
        extraFlow.Controls.AddRange([btnComfort, btnShadowBoost, btnBuiltin, btnBlack]);

        hub.AddSection(
            L.T("Режимы отображения", "Display Modes", "显示模式"),
            extraFlow,
            hub.MakeHint(L.T(
                "• «Тени (шутеры)»: высветляет тёмные участки только встроенного экрана (Intel и AMD, любая матрица) для лучшей видимости в шутерах; сбрасывается при выходе.\n" +
                "• «Вкл / Выкл встроенный экран» (монитор / удалёнка): при ≥2 экранах отключает матрицу ноутбука через Windows (SetDisplayConfig); если экран один — безопасно включает шторку.\n" +
                "• «Чёрная шторка»: перекрывает экран чёрным и снижает яркость до 0% без сна (загрузки/музыка/удалёнка работают). Выход: любая клавиша или клик мыши (яркость вернётся).",
                "• \"Shadow boost\": lifts dark shadows on the built-in laptop panel only (Intel & AMD, any panel) for dark online shooters; resets on exit.\n" +
                "• \"Toggle built-in display\" (monitor / remote): when ≥2 screens exist, turns off the laptop panel via Windows (SetDisplayConfig); on 1 display, safely falls back to blackout.\n" +
                "• \"Black curtain\": overlays black and dims brightness to 0% without sleeping (audio/downloads/remote keep running). Press any key or click to exit (brightness restores).",
                "• “暗部提亮”：仅针对笔记本内置屏幕提亮暗处细节（兼容 Intel 与 AMD 及各类面板），适合暗黑环境射击游戏，退出自动恢复。\n" +
                "• “开关内置屏幕”（外接/远程）：连接外接/虚拟屏幕时通过 Windows 关闭笔记本内屏；单屏时自动降级为黑屏遮罩。\n" +
                "• “黑屏遮罩”：黑色覆盖并将亮度降至 0% 但不休眠（音乐/下载/远程继续）。按任意键或点击鼠标退出（亮度自动恢复）。")));

        return hub;
    }

    // =========================================================================
    // 4. Хаб «Питание, батарея и крышка»
    // =========================================================================

    internal static Form BuildPowerHubForTest(
        string? autoProcessListOverride = null,
        bool? expandAutoProcessesOverride = null)
    {
        var tempKeepAwake = new KeepAwakeService(
            notify: null,
            setExecutionState: _ => { },
            suspendAction: () => { },
            getAutoProcessEnabled: () => false,
            getAutoProcessList: () => autoProcessListOverride ?? "qbittorrent.exe, 7z.exe, ffmpeg.exe",
            getRunningProcessNames: () => [],
            isActiveConsoleSession: () => true);
        var form = CreatePowerAndBatteryHubForm(
            batteryProtection: null,
            tempKeepAwake,
            _ => { },
            isTestMode: true,
            autoProcessListOverride: autoProcessListOverride,
            expandAutoProcessesOverride: expandAutoProcessesOverride);
        form.Disposed += (_, _) => tempKeepAwake.Dispose();
        return form;
    }

    internal static void ShowPowerAndBatteryHub(
        BatteryProtectionService batteryProtection,
        KeepAwakeService keepAwake,
        Action<string> notify,
        bool? expandAutoProcessesOverride = null)
    {
        using var form = CreatePowerAndBatteryHubForm(
            batteryProtection,
            keepAwake,
            notify,
            isTestMode: false,
            expandAutoProcessesOverride: expandAutoProcessesOverride);
        form.ShowDialog();
    }

    private static Form CreatePowerAndBatteryHubForm(
        BatteryProtectionService? batteryProtection,
        KeepAwakeService keepAwake,
        Action<string> notify,
        bool isTestMode,
        string? autoProcessListOverride = null,
        bool? expandAutoProcessesOverride = null)
    {
        var hw = HardwareCapabilities.Current;
        var hub = new HubBuilder(
            L.T("MagicTray — Центр питания, батареи и крышки", "MagicTray — Power, Battery & Lid Hub", "MagicTray — 电源、电池与开盖中心"),
            L.T("Защита батареи, зарядка и поведение крышки", "Battery Protection, Charging & Lid Behavior", "电池保护、充电与开盖设置"));

        // --- Защита батареи (если Honor BIOS) ---
        if (hw.HasHonorWmi)
        {
            var curMode = HardwareSettings.BatteryProtection;
            var batFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var batButtons = new List<Button>();
            void AddBatBtn(string text, BatteryProtectionMode mode)
            {
                var b = new Button
                {
                    Text = text,
                    Tag = curMode == mode ? "primary" : null,
                    AutoSize = true,
                    Padding = new Padding(8, 3, 8, 3),
                    Margin = new Padding(0, 0, 6, 4)
                };
                b.Click += async (_, _) =>
                {
                    await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunBatteryTaskAsync(mode),
                        "--set-battery-mode",
                        mode.ToString(),
                        L.T("Не удалось изменить режим батареи.", "Could not change battery mode.", "无法更改电池保护模式。"),
                        () =>
                        {
                            HardwareSettings.BatteryProtection = mode;
                            HardwareSettings.PreferredBatteryProtection = mode;
                            HardwareSettings.ChargeOnceReturnMode = null;
                            HubBuilder.RefreshGroupHighlight(batButtons, b);
                            notify(L.T($"Режим батареи: {text}.", $"Battery mode: {text}.", $"电池模式：{text}。"));
                        });
                };
                batButtons.Add(b);
                batFlow.Controls.Add(b);
            }
            AddBatBtn(L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"), BatteryProtectionMode.Home);
            AddBatBtn(L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"), BatteryProtectionMode.Office);
            AddBatBtn(L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"), BatteryProtectionMode.Travel);
            AddBatBtn(L.T("Выкл (до 100%)", "Off (100%)", "关闭 (100%)"), BatteryProtectionMode.Disabled);

            var btnOnce = new Button
            {
                Text = L.T("Зарядить до 100% один раз", "Charge to 100% once", "单次充至 100%"),
                Tag = HardwareSettings.ChargeOnceReturnMode.HasValue ? "warning" : null,
                AutoSize = true,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(0, 0, 0, 4)
            };
            btnOnce.Click += async (_, _) =>
            {
                if (!btnOnce.Enabled)
                    return;
                btnOnce.Enabled = false;
                batFlow.UseWaitCursor = true;
                try
                {
                    await BatteryProtectionMenu.ToggleChargeOnceAsync(
                        HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home,
                        HardwareSettings.ChargeOnceReturnMode,
                        notify);
                    if (!btnOnce.IsDisposed)
                    {
                        btnOnce.Tag = HardwareSettings.ChargeOnceReturnMode.HasValue ? "warning" : null;
                        ThemePalette.Apply(btnOnce);
                    }
                }
                finally
                {
                    if (!batFlow.IsDisposed)
                        batFlow.UseWaitCursor = false;
                    if (!btnOnce.IsDisposed)
                        btnOnce.Enabled = true;
                }
            };
            batFlow.Controls.Add(btnOnce);

            var btnBatCard = new Button
            {
                Text = L.T("Карточка батареи…", "Battery card…", "电池详情…"),
                AutoSize = true,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(6, 0, 0, 4)
            };
            btnBatCard.Click += (_, _) => BatteryCardDialog.Show(hub.Form, notify);
            batFlow.Controls.Add(btnBatCard);

            hub.AddSection(
                L.T("Ограничение заряда аккумулятора (BIOS)", "Battery Charge Limit (BIOS)", "电池充电限制 (BIOS)"),
                batFlow,
                hub.MakeHint(L.T(
                    "Хранение заряда на 70–80% при постоянной работе от розетки продлевает срок службы литиевой батареи в 2–3 раза. Настройка хранится в BIOS и работает даже при выключенном ноутбуке.",
                    "Keeping charge around 70–80% when plugged in extends battery lifespan 2–3x. Stored in BIOS and works even when powered off.",
                    "长期插电时将电量限制在 70–80% 可大幅延长电池寿命。此设置写入 BIOS，关机时同样生效。")));
        }

        // --- Поведение крышки и быстрая зарядка ---
        var lidFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        if (hw.HasHonorWmi && HardwareSettings.LidPowerOnSupported != false)
        {
            var cbLidBoot = new CheckBox
            {
                Text = L.T("Включать выключенный ноутбук при открытии крышки (BIOS)", "Power on shutdown laptop when lid opens (BIOS)", "关机状态下开盖自动开机 (BIOS)"),
                Checked = HardwareSettings.LidPowerOnEnabled == true,
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 4)
            };
            cbLidBoot.Click += async (_, _) =>
            {
                bool target = cbLidBoot.Checked;
                bool applied = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunLidPowerOnTaskAsync(target),
                    "--set-lid-power-on",
                    target.ToString(),
                    L.T("Не удалось изменить настройку BIOS крышки.", "Could not change BIOS lid power-on.", "无法更改 BIOS 开盖开机设置。"),
                    () =>
                    {
                        applied = true;
                        HardwareSettings.LidPowerOnEnabled = target;
                    });
                if (!applied)
                    cbLidBoot.Checked = !target;
            };
            lidFlow.Controls.Add(cbLidBoot);
        }

        var cbLidWake = new CheckBox
        {
            Text = L.T("Пробуждать из сна Windows при открытии крышки", "Wake from Windows sleep when opening lid", "开盖唤醒 Windows 睡眠"),
            Checked = ExtendedTools.LidAndBiosTools.IsLidOpenWakeEnabled(),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        cbLidWake.CheckedChanged += (_, _) =>
        {
            ExtendedTools.LidAndBiosTools.SetLidOpenWakeEnabled(cbLidWake.Checked);
            notify(cbLidWake.Checked
                ? L.T("Пробуждение из сна при открытии крышки ВКЛ.", "Wake on lid open enabled.", "开盖唤醒已开启。")
                : L.T("Пробуждение из сна при открытии крышки ВЫКЛ.", "Wake on lid open disabled.", "开盖唤醒已关闭。"));
        };

        var cbRemote = new CheckBox
        {
            Text = ExtendedTools.RemoteWorkMode.IsPausedByBatterySaver
                ? L.T("Режим удалённой работы (на паузе — автоэкономия от батареи)", "Remote work mode (paused by Auto Battery Saver)", "远程工作模式（自动省电暂停中）")
                : L.T("Режим удалённой работы (не засыпать при закрытии крышки от сети)", "Remote work mode (stay awake when lid closed on AC)", "远程工作模式（插电合盖不休眠）"),
            Checked = ExtendedTools.RemoteWorkMode.IsEnabled,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2)
        };
        cbRemote.CheckedChanged += (_, _) =>
        {
            if (cbRemote.Checked != ExtendedTools.RemoteWorkMode.IsEnabled)
                ExtendedTools.RemoteWorkMode.Toggle();
        };

        var cbPauseRemoteOnSaver = new CheckBox
        {
            Text = L.T("Приостанавливать при автоэкономии от батареи", "Pause during Auto Battery Saver on battery", "电池自动省电期间自动暂停"),
            Checked = GpuController.AutoPowerPauseRemoteWork,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 20, 0, 0, 4)
        };
        cbPauseRemoteOnSaver.CheckedChanged += (_, _) =>
        {
            GpuController.AutoPowerPauseRemoteWork = cbPauseRemoteOnSaver.Checked;
        };

        lidFlow.Controls.AddRange([cbLidWake, cbRemote, cbPauseRemoteOnSaver]);

        if (hw.HasHonorWmi && HardwareSettings.ChargeTurboSupported != false)
        {
            var cbChargeTurbo = new CheckBox
            {
                Text = L.T("Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)"),
                Checked = HardwareSettings.ChargeTurboEnabled == true,
                AutoSize = true,
                Margin = new Padding(0, 2, 0, 0)
            };
            cbChargeTurbo.Click += async (_, _) =>
            {
                bool target = cbChargeTurbo.Checked;
                bool applied = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunChargeTurboTaskAsync(target),
                    "--set-charge-turbo",
                    target.ToString(),
                    L.T("Не удалось переключить быструю зарядку.", "Could not toggle Charge Turbo.", "无法切换极速充电。"),
                    () =>
                    {
                        applied = true;
                        HardwareSettings.ChargeTurboEnabled = target;
                        notify(target
                            ? L.T("Быстрая зарядка (Charge Turbo) включена.", "Fast charge (Charge Turbo) enabled.", "超级快充已开启。")
                            : L.T("Быстрая зарядка выключена.", "Fast charge disabled.", "超级快充已关闭。"));
                    });
                if (!applied)
                    cbChargeTurbo.Checked = !target;
            };
            lidFlow.Controls.Add(cbChargeTurbo);
        }

        hub.AddSection(
            L.T("Крышка ноутбука и зарядка", "Laptop Lid & Charging", "开盖行为与充电"),
            lidFlow,
            hub.MakeHint(L.T(
                "Переключатели крышки и быстрой зарядки сохраняются в BIOS/Windows и работают без фоновой программы. Режим удалённой работы действует только от сети (при отключении зарядки крышка снова усыпит ноутбук).",
                "Lid and fast-charge settings persist in BIOS/Windows without needing the background app. Remote Work mode applies on AC power only (unplugging restores sleep on lid close).",
                "开盖与快充选项写入 BIOS/Windows，无需后台程序。「远程工作模式」仅在插电时生效（拔掉电源合盖仍会正常休眠）。")));

        // --- Уснуть через... ---
        var sleepFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var sleepButtons = new List<(Button Btn, TimeSpan? Duration, bool IsOff, bool IsCustom)>();

        void RefreshSleepButtons()
        {
            bool customActive = keepAwake.IsActive
                && keepAwake.SelectedDuration is { } sel
                && !KeepAwakeService.PresetDurations.Contains(sel);
            foreach (var (btn, duration, isOff, isCustom) in sleepButtons)
            {
                bool active = isOff
                    ? !keepAwake.IsActive
                    : isCustom
                        ? customActive
                        : keepAwake.IsActive && keepAwake.SelectedDuration == duration;
                btn.Tag = active ? "primary" : null;
                ThemePalette.Apply(btn);
            }
        }

        void AddSleepBtn(string text, TimeSpan? duration, bool isOff = false, bool isCustom = false)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                Padding = new Padding(9, 3, 9, 3),
                Margin = new Padding(0, 0, 6, 4)
            };
            b.Click += (_, _) =>
            {
                if (isOff)
                {
                    keepAwake.Stop();
                }
                else if (isCustom)
                {
                    var custom = KeepAwakeService.ShowCustomDurationDialog(hub.Form, keepAwake.SelectedDuration);
                    if (custom.HasValue)
                        keepAwake.Start(custom.Value);
                }
                else if (duration.HasValue)
                {
                    keepAwake.Start(duration.Value);
                }
                RefreshSleepButtons();
            };
            sleepButtons.Add((b, duration, isOff, isCustom));
            sleepFlow.Controls.Add(b);
        }

        AddSleepBtn(L.T("Выкл", "Off", "关闭"), null, isOff: true);
        foreach (var dur in KeepAwakeService.PresetDurations)
            AddSleepBtn(KeepAwakeService.FormatDuration(dur), dur);
        AddSleepBtn(L.T("Своё время...", "Custom time...", "自定义时间..."), null, isCustom: true);
        RefreshSleepButtons();

        var sleepOpts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 6, 0, 0) };
        var cbKeepDisplay = new CheckBox
        {
            Text = L.T("Не гасить экран во время таймера", "Keep display on while timer is active", "倒计时期间保持屏幕常亮"),
            Checked = HardwareSettings.KeepAwakeKeepDisplayOn,
            AutoSize = true
        };
        var cbAllowOffLocked = new CheckBox
        {
            Text = L.T("Позволять гасить экран при блокировке Win+L (не усыпляя загрузки)", "Allow display off while locked (Win+L) without sleeping downloads", "Win+L 锁屏时允许熄屏（保持下载与后台运行）"),
            Checked = HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked,
            AutoSize = true
        };
        cbKeepDisplay.Click += (_, _) =>
        {
            HardwareSettings.KeepAwakeKeepDisplayOn = cbKeepDisplay.Checked;
            keepAwake.RefreshExecutionState();
        };
        cbAllowOffLocked.Click += (_, _) =>
        {
            HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked = cbAllowOffLocked.Checked;
            keepAwake.RefreshExecutionState();
        };
        var cbWifiSleep = new CheckBox
        {
            Text = L.T("Отключать Wi-Fi во сне и включать после пробуждения (не трогать во время игр)", "Auto-disable Wi-Fi during sleep & restore on wake (blocked during active games)", "睡眠时自动关闭 Wi-Fi 并在唤醒后恢复（游戏期间禁止自动切换）"),
            Checked = isTestMode ? false : HardwareSettings.WifiAutoOffOnSleep,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 4, 0, 0)
        };
        cbWifiSleep.CheckedChanged += (_, _) =>
        {
            if (isTestMode) return;
            HardwareSettings.WifiAutoOffOnSleep = cbWifiSleep.Checked;
            if (!cbWifiSleep.Checked)
                HardwareSettings.WifiAutoRestorePending = false;
        };

        string initialAutoProcText = isTestMode
            ? (autoProcessListOverride ?? "qbittorrent.exe, 7z.exe, ffmpeg.exe")
            : HardwareSettings.KeepAwakeAutoProcessList;
        bool autoProcExpanded = expandAutoProcessesOverride
            ?? (KeepAwakeService.ParseAutoProcessList(initialAutoProcText).Count > 0);

        var btnAutoProcSpoiler = new Button
        {
            Name = "btnKeepAwakeAutoProcSpoiler",
            FlatStyle = FlatStyle.Flat,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 6, 0, 2)
        };
        var autoProcPanel = new FlowLayoutPanel
        {
            Name = "pnlKeepAwakeAutoProcContent",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = autoProcExpanded,
            Padding = ThemePalette.ScalePadding(hub.Form, 10, 4, 0, 2),
            Margin = new Padding(0)
        };

        var cbAutoProcKeepAwake = new CheckBox
        {
            Text = L.T("Автоудержание «Кофеина», пока запущены процессы (.exe):", "Auto keep-awake while these processes are running (.exe):", "以下进程运行时自动保持唤醒 (.exe)："),
            Checked = isTestMode ? false : HardwareSettings.KeepAwakeAutoProcessesEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 2)
        };
        var autoProcRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 2)
        };
        var txtAutoProcs = new TextBox
        {
            Width = ThemePalette.Scale(hub.Form, 290),
            PlaceholderText = "qbittorrent.exe, 7z.exe, ffmpeg.exe",
            Text = initialAutoProcText,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 1, 6, 2)
        };
        var btnSaveAutoProcs = new Button
        {
            Text = L.T("Применить", "Apply", "应用"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 9, 2, 9, 2),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 2)
        };
        autoProcRow.Controls.AddRange([txtAutoProcs, btnSaveAutoProcs]);

        var lblAutoProcStatus = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 2)
        };

        void UpdateAutoProcSpoilerHeader()
        {
            int count = KeepAwakeService.ParseAutoProcessList(txtAutoProcs.Text).Count;
            string baseTitle = L.T(
                "Автоудержание по программам (.exe)",
                "Auto hold by apps (.exe)",
                "按程序列表自动防休眠 (.exe)");
            string badge = count > 0
                ? (cbAutoProcKeepAwake.Checked
                    ? L.T($" ({count} актив.)", $" ({count} active)", $"（{count} 已启用）")
                    : L.T($" ({count})", $" ({count})", $"（{count}）"))
                : "";
            btnAutoProcSpoiler.Text = $"{baseTitle}{badge} {(autoProcExpanded ? "▾" : "▸")}";
        }

        void UpdateAutoProcStatus()
        {
            var list = KeepAwakeService.ParseAutoProcessList(txtAutoProcs.Text);
            if (!cbAutoProcKeepAwake.Checked || list.Count == 0)
            {
                lblAutoProcStatus.Text = L.T(
                    "Опрос выключен (0 таймеров, 0% CPU).",
                    "Watcher disabled (0 timers, 0% CPU).",
                    "监听已关闭（零定时器，0% CPU）。");
            }
            else if (keepAwake.IsAutoProcessHoldActive && !string.IsNullOrWhiteSpace(keepAwake.MatchedAutoProcessName))
            {
                lblAutoProcStatus.Text = L.T(
                    $"Активно автоудержание: {keepAwake.MatchedAutoProcessName}",
                    $"Auto hold active: {keepAwake.MatchedAutoProcessName}",
                    $"自动防休眠生效中：{keepAwake.MatchedAutoProcessName}");
            }
            else
            {
                lblAutoProcStatus.Text = L.T(
                    $"Отслеживается процессов: {list.Count} (лёгкая проверка раз в 12 с).",
                    $"Watching {list.Count} process(es) (light check every 12s).",
                    $"已监控 {list.Count} 个进程（每 12 秒轻量检测）。");
            }
        }

        void ApplyAutoProcSettings()
        {
            if (isTestMode)
            {
                UpdateAutoProcStatus();
                UpdateAutoProcSpoilerHeader();
                return;
            }
            string normalized = KeepAwakeService.NormalizeAutoProcessListForStorage(txtAutoProcs.Text);
            txtAutoProcs.Text = normalized;
            HardwareSettings.KeepAwakeAutoProcessList = normalized;
            HardwareSettings.KeepAwakeAutoProcessesEnabled = cbAutoProcKeepAwake.Checked;
            keepAwake.SyncAutoProcessWatcher();
            UpdateAutoProcStatus();
            UpdateAutoProcSpoilerHeader();
            RefreshSleepButtons();
        }

        cbAutoProcKeepAwake.CheckedChanged += (_, _) => ApplyAutoProcSettings();
        btnSaveAutoProcs.Click += (_, _) =>
        {
            ApplyAutoProcSettings();
            if (!isTestMode)
                notify(L.T("Список автоудержания «Кофеина» обновлён.", "Keep-awake process list updated.", "防休眠进程列表已更新。"));
        };
        btnAutoProcSpoiler.Click += (_, _) =>
        {
            autoProcExpanded = !autoProcExpanded;
            hub.Form.SuspendLayout();
            autoProcPanel.Visible = autoProcExpanded;
            UpdateAutoProcSpoilerHeader();
            hub.Form.ResumeLayout(true);
            hub.ReflowWindowHeight();
        };
        UpdateAutoProcStatus();
        UpdateAutoProcSpoilerHeader();

        autoProcPanel.Controls.AddRange([cbAutoProcKeepAwake, autoProcRow, lblAutoProcStatus]);
        sleepOpts.Controls.AddRange([cbKeepDisplay, cbAllowOffLocked, cbWifiSleep, btnAutoProcSpoiler, autoProcPanel]);

        var btnWakeAudit = new Button
        {
            Text = L.T("Аудит пробуждений (Modern Standby)…", "Wake audit (Modern Standby)…", "唤醒审计（现代待机）…"),
            AutoSize = true,
            Padding = new Padding(9, 3, 9, 3),
            Margin = new Padding(0, 6, 0, 0)
        };
        btnWakeAudit.Click += (_, _) => WakeAuditDialog.Show(hub.Form, notify);

        hub.AddSection(
            L.T("Таймер «Уснуть через...»", "Sleep Timer (Sleep in...)", "定时休眠"),
            sleepFlow,
            sleepOpts,
            btnWakeAudit,
            hub.MakeHint(L.T(
                "До истечения таймера Windows не сможет автоматически уснуть, а по окончании отсчёта ноутбук перейдёт в спящий режим.",
                "Windows idle sleep is blocked until the countdown ends, then the laptop automatically enters sleep.",
                "倒计时结束前阻止 Windows 自动休眠，到时将自动进入睡眠模式。")));

        return hub.PrepareFormForDisplay();
    }

    internal static Form BuildAutoBatterySaverDialogForTest(
        int? selectedSlotOverride = null,
        SystemProfileService.SystemProfile? profileOverride = null,
        bool? expandAdvancedOverride = null)
        => BuildAutoBatterySaverHubCore(_ => { }, onAutoPowerDisabled: null, selectedSlotOverride, profileOverride, expandAdvancedOverride).PrepareFormForDisplay();

    internal static void ShowAutoBatterySaverDialog(Action<string> notify, Action? onAutoPowerDisabled = null)
    {
        var hub = BuildAutoBatterySaverHubCore(notify, onAutoPowerDisabled, selectedSlotOverride: null, profileOverride: null, expandAdvancedOverride: null);
        hub.ShowAndCleanup();
    }

    private static HubBuilder BuildAutoBatterySaverHubCore(
        Action<string> notify,
        Action? onAutoPowerDisabled,
        int? selectedSlotOverride,
        SystemProfileService.SystemProfile? profileOverride,
        bool? expandAdvancedOverride)
    {
        var hw = HardwareCapabilities.Current;
        bool hasDgpu = hw.HasDiscreteNvidiaGpu;
        bool hasMultiHz = GpuController.GetSupportedRefreshRates().Count > 1;
        bool supportsDrr = hasMultiHz && GpuController.IsDynamicRefreshRateSupported();
        bool supportsAls = GpuController.IsAdaptiveBrightnessSupported();
        bool hasBrightness = BrightnessController.IsBrightnessControlAvailable();
        var hub = new HubBuilder(
            L.T("MagicTray — Автоэкономия от батареи", "MagicTray — Auto Battery Saver", "MagicTray — 电池自动省电"),
            L.T("Автоэкономия от батареи", "Auto Battery Saver", "电池自动省电"));

        var tip = new ThemePalette.WrappedToolTip();
        hub.Form.FormClosed += (_, _) => tip.Dispose();
        int maxOptW = ThemePalette.Scale(hub.Form, 540);

        var masterFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        var cbEnabled = new CheckBox
        {
            Text = L.T("Включить автоэкономию от батареи", "Enable Auto battery saver", "开启电池自动省电"),
            Checked = GpuController.AutoPowerModeEnabled,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 2)
        };
        cbEnabled.CheckedChanged += (_, _) =>
        {
            bool next = cbEnabled.Checked;
            GpuController.AutoPowerModeEnabled = next;
            if (!next)
                onAutoPowerDisabled?.Invoke();
            GpuController.ApplyTurboBoostPolicy();
            notify(next
                ? L.T("Автоэкономия от батареи включена.", "Auto battery saver enabled.", "电池自动省电已开启。")
                : L.T("Автоэкономия от батареи выключена.", "Auto battery saver disabled.", "电池自动省电已关闭。"));
        };
        masterFlow.Controls.Add(cbEnabled);

        hub.AddSection(
            L.T("Общий переключатель", "Master Switch", "总开关"),
            masterFlow,
            hub.MakeHint(L.T(
                "Срабатывает автоматически через 10 секунд после отключения блока питания (работает по событиям Windows без опросов в фоне).",
                "Triggers automatically 10 seconds after unplugging AC power (event-driven with zero background polling).",
                "拔掉电源 10 秒后自动触发（基于系统事件，零后台轮询）。")));

        var actFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

        CheckBox AddOption(string text, bool initialValue, Action<bool> setter, int leftIndent = 0)
        {
            var cb = new CheckBox
            {
                Text = text,
                Checked = initialValue,
                AutoSize = true,
                MaximumSize = new Size(maxOptW - ThemePalette.Scale(hub.Form, leftIndent), 0),
                Margin = ThemePalette.ScalePadding(hub.Form, leftIndent, 2, 0, 4)
            };
            cb.CheckedChanged += (_, _) => setter(cb.Checked);
            actFlow.Controls.Add(cb);
            return cb;
        }

        CheckBox? cbDisableDgpu = null;
        string txtDisableDgpu = L.T("Отключать дискретную видеокарту NVIDIA (dGPU, если нет игр)", "Disable discrete NVIDIA GPU (when no games run)", "空闲时关闭 NVIDIA 独立显卡 (dGPU)");
        if (hasDgpu)
        {
            cbDisableDgpu = AddOption(
                txtDisableDgpu,
                GpuController.AutoPowerDisableDgpu,
                val => GpuController.AutoPowerDisableDgpu = val);
        }

        CheckBox? cbLowerHz = null;
        CheckBox? cbPreferDrr = null;
        string txtLowerHz = L.T($"Снижать частоту экрана до минимума ({hw.MinRefreshHz} Гц)", $"Lower display refresh rate to minimum ({hw.MinRefreshHz} Hz)", $"将屏幕刷新率降至最低 ({hw.MinRefreshHz} Hz)");
        string txtPreferDrr = L.T("Вместо 60 Гц включать автогерцовку Windows (DRR)", "Enable Windows Dynamic Refresh Rate (DRR) instead of fixed minimum", "改用 Windows 动态刷新率 (DRR) 而非固定最低帧率");
        if (hasMultiHz)
        {
            cbLowerHz = AddOption(
                txtLowerHz,
                GpuController.AutoPowerLowerRefreshRate,
                val => GpuController.AutoPowerLowerRefreshRate = val);

            if (supportsDrr)
            {
                cbPreferDrr = AddOption(
                    txtPreferDrr,
                    GpuController.AutoPowerPreferDrr,
                    val => GpuController.AutoPowerPreferDrr = val,
                    leftIndent: 20);
                cbPreferDrr.Enabled = cbLowerHz.Checked;
                cbLowerHz.CheckedChanged += (_, _) =>
                {
                    if (cbPreferDrr.Tag is not string)
                        cbPreferDrr.Enabled = cbLowerHz.Checked;
                };
            }
        }

        string txtLimitTurbo = L.T("Ограничивать CPU Turbo Boost от батареи (Windows)", "Limit CPU Turbo Boost on battery (Windows)", "使用电池时限制 CPU 睿频 (Windows)");
        var cbLimitTurbo = AddOption(
            txtLimitTurbo,
            GpuController.AutoPowerLimitTurboBoost,
            val =>
            {
                GpuController.AutoPowerLimitTurboBoost = val;
                GpuController.ApplyTurboBoostPolicy();
            });

        string txtLimitIgpu = L.T("Переводить встроенную графику iGPU в «Экономию» от батареи", "Switch integrated iGPU to Max Battery while unplugged", "使用电池时将核显切换为省电模式");
        var cbLimitIgpu = AddOption(
            txtLimitIgpu,
            GpuController.AutoPowerLimitIgpu,
            val => GpuController.AutoPowerLimitIgpu = val);

        CheckBox? cbAls = null;
        string txtAls = L.T("Включать автояркость экрана по датчику света (ALS)", "Enable Adaptive Brightness via ambient light sensor (ALS)", "开启环境光传感器自动亮度 (ALS)");
        if (supportsAls)
        {
            cbAls = AddOption(
                txtAls,
                GpuController.AutoPowerEnableAdaptiveBrightness,
                val => GpuController.AutoPowerEnableAdaptiveBrightness = val);
        }

        CheckBox? cbDimBright = null;
        ComboBox? cmbDrop = null;
        string txtDimBright = L.T("Снижать яркость экрана от батареи на:", "Lower display brightness on battery by:", "使用电池时将屏幕亮度降低：");
        if (hasBrightness)
        {
            var brightRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                MaximumSize = new Size(maxOptW, 0),
                Margin = new Padding(0, 2, 0, 4)
            };
            cbDimBright = new CheckBox
            {
                Text = txtDimBright,
                Checked = GpuController.AutoPowerDimBrightness,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 3, 6, 0)
            };
            cmbDrop = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = cbDimBright.Checked,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 6, 0)
            };
            int[] dropPresets = [10, 20, 30, 40];
            foreach (int pct in dropPresets)
                cmbDrop.Items.Add($"−{pct}%");
            cmbDrop.Width = ThemePalette.MeasureComboWidth(cmbDrop, hub.Form, 76);
            int curDrop = GpuController.AutoPowerBrightnessDropPercent;
            int selIdx = Array.FindIndex(dropPresets, p => p == curDrop);
            cmbDrop.SelectedIndex = selIdx >= 0 ? selIdx : 1;

            cbDimBright.CheckedChanged += (_, _) =>
            {
                GpuController.AutoPowerDimBrightness = cbDimBright.Checked;
                if (cbDimBright.Enabled)
                    cmbDrop.Enabled = cbDimBright.Checked;
            };
            cmbDrop.SelectedIndexChanged += (_, _) =>
            {
                if (cmbDrop.SelectedIndex >= 0 && cmbDrop.SelectedIndex < dropPresets.Length)
                    GpuController.AutoPowerBrightnessDropPercent = dropPresets[cmbDrop.SelectedIndex];
            };

            var lblBrightFloor = new Label
            {
                Text = L.T("(не ниже минимума)", "(above minimum)", "（不低于下限）"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 0, 0)
            };
            brightRow.Controls.AddRange([cbDimBright, cmbDrop, lblBrightFloor]);
            actFlow.Controls.Add(brightRow);
        }

        string txtPauseRemote = L.T("Приостанавливать режим удалённой работы при автоэкономии от батареи", "Pause Remote Work mode during Auto Battery Saver on battery", "电池自动省电期间暂停远程工作模式");
        var cbPauseRemote = AddOption(
            txtPauseRemote,
            GpuController.AutoPowerPauseRemoteWork,
            val => GpuController.AutoPowerPauseRemoteWork = val);

        var profRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(maxOptW, 0),
            Margin = new Padding(0, 4, 0, 2)
        };
        profRow.Controls.Add(new Label
        {
            Text = L.T("Профиль сессии при переходе на батарею:", "Also apply session profile on battery:", "使用电池时联动会话方案："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 6, 0)
        });
        var cmbBatteryProfile = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 0, 0, 2)
        };
        cmbBatteryProfile.Items.Add(L.T("Не менять профиль", "Do not switch profile", "不切换方案"));
        foreach (var (slotIdx, slotName) in SystemProfileService.GetProfileSlotNamesForUi())
            cmbBatteryProfile.Items.Add($"{slotIdx + 1}. {slotName}");
        cmbBatteryProfile.Width = ThemePalette.MeasureComboWidth(cmbBatteryProfile, hub.Form, 190);
        int curProfSlot = selectedSlotOverride.HasValue
            ? (selectedSlotOverride.Value is >= 0 and < 5 ? selectedSlotOverride.Value + 1 : 0)
            : (HardwareSettings.AutoBatteryProfileSlot is >= 0 and < 5 ? HardwareSettings.AutoBatteryProfileSlot.Value + 1 : 0);
        cmbBatteryProfile.SelectedIndex = Math.Clamp(curProfSlot, 0, Math.Max(0, cmbBatteryProfile.Items.Count - 1));
        profRow.Controls.Add(cmbBatteryProfile);
        actFlow.Controls.Add(profRow);

        var lblProfileOverlapNote = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Visible = false,
            MaximumSize = new Size(maxOptW, 0),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 2)
        };
        actFlow.Controls.Add(lblProfileOverlapNote);

        void ApplyControlLock(CheckBox? cb, string baseText, bool locked, bool unlockedEnabled, string? profileName)
        {
            if (cb is null)
                return;

            var palette = ThemePalette.Current;
            if (locked && !string.IsNullOrWhiteSpace(profileName))
            {
                string managedText = L.T($"Управляется профилем «{profileName}»", $"Managed by profile \"{profileName}\"", $"由方案“{profileName}”管理");
                string shortTag = L.T("из профиля", "from profile", "由方案管理");
                cb.Enabled = false;
                cb.Tag = "muted";
                cb.ForeColor = palette.MutedForeground;
                cb.Text = $"{baseText} ({shortTag})";
                tip.SetToolTip(cb, managedText);
            }
            else
            {
                cb.Enabled = unlockedEnabled;
                cb.Tag = null;
                cb.ForeColor = palette.Foreground;
                cb.Text = baseText;
                tip.SetToolTip(cb, string.Empty);
            }
        }

        void SyncProfileOverrides()
        {
            int selectedSlot = cmbBatteryProfile.SelectedIndex > 0 ? cmbBatteryProfile.SelectedIndex - 1 : -1;
            SystemProfileService.SystemProfile? prof = selectedSlot < 0
                ? null
                : (profileOverride is not null && (!selectedSlotOverride.HasValue || selectedSlot == selectedSlotOverride.Value))
                    ? profileOverride
                    : SystemProfileService.GetProfileSnapshotForUi(selectedSlot);
            var ov = SystemProfileService.ComputeAutoPowerOverrides(prof);

            ApplyControlLock(cbDisableDgpu, txtDisableDgpu, ov.ControlsDgpu, unlockedEnabled: true, ov.ProfileName);
            ApplyControlLock(cbLowerHz, txtLowerHz, ov.ControlsRefreshRate, unlockedEnabled: true, ov.ProfileName);
            ApplyControlLock(cbPreferDrr, txtPreferDrr, ov.ControlsDrr, unlockedEnabled: cbLowerHz?.Checked == true, ov.ProfileName);
            ApplyControlLock(cbLimitTurbo, txtLimitTurbo, ov.ControlsTurboBoost, unlockedEnabled: true, ov.ProfileName);
            ApplyControlLock(cbLimitIgpu, txtLimitIgpu, ov.ControlsIgpu, unlockedEnabled: true, ov.ProfileName);
            ApplyControlLock(cbAls, txtAls, ov.ControlsAdaptiveBrightness, unlockedEnabled: true, ov.ProfileName);
            ApplyControlLock(cbDimBright, txtDimBright, ov.ControlsBrightness, unlockedEnabled: true, ov.ProfileName);
            if (cmbDrop is not null)
                cmbDrop.Enabled = !ov.ControlsBrightness && cbDimBright?.Checked == true;
            ApplyControlLock(cbPauseRemote, txtPauseRemote, ov.ControlsRemoteWork, unlockedEnabled: true, ov.ProfileName);

            if (ov.HasAny && !string.IsNullOrWhiteSpace(ov.ProfileName))
            {
                lblProfileOverlapNote.Text = L.T(
                    $"ℹ Пересекающиеся параметры заблокированы: ими управляет профиль «{ov.ProfileName}». Чтобы настроить их здесь, выберите «Не менять профиль».",
                    $"ℹ Overlapping settings are locked and managed by profile \"{ov.ProfileName}\". Select \"Do not switch profile\" to edit them here.",
                    $"ℹ 冲突选项已锁定并由方案“{ov.ProfileName}”管理；如需在此调整，请选择“不切换方案”。");
                lblProfileOverlapNote.Visible = true;
            }
            else
            {
                lblProfileOverlapNote.Visible = false;
            }
        }

        cmbBatteryProfile.SelectedIndexChanged += (_, _) =>
        {
            if (!selectedSlotOverride.HasValue)
                HardwareSettings.AutoBatteryProfileSlot = cmbBatteryProfile.SelectedIndex > 0 ? cmbBatteryProfile.SelectedIndex - 1 : null;
            SyncProfileOverrides();
            hub.ReflowWindowHeight();
        };

        hub.AddSection(
            L.T("Что делать через 10 сек после отключения зарядки", "Actions 10s after unplugging charger", "拔掉电源 10 秒后执行"),
            actFlow,
            hub.MakeHint(L.T(
                "Где настраивается: Turbo Boost, режим iGPU, яркость и частота экрана переключаются средствами Windows (не в BIOS); через BIOS WMI отключается только dGPU NVIDIA.\n" +
                "Умный возврат: программа запоминает состояние до отключения БП — если dGPU уже была выключена вручную, при подключении зарядки она не включится сама, а частота, яркость, автояркость и iGPU вернутся к прежним значениям.",
                "How it works: Turbo Boost, iGPU policy, brightness/ALS, and refresh rate use Windows settings (not BIOS); only NVIDIA dGPU uses BIOS WMI.\n" +
                "Smart restore: remembers your pre-unplug state — if dGPU was manually turned off, reconnecting AC keeps it off while restoring your exact prior Hz, brightness, ALS, and iGPU mode.",
                "工作原理：CPU 睿频、核显策略、亮度/自动亮度与刷新率通过 Windows 接口调节（非 BIOS）；仅 NVIDIA 独显使用 BIOS WMI。\n" +
                "智能恢复：会记住拔电前状态——若独显此前已手动关闭，插电后不会强行开启，并恢复原刷新率、亮度、自适应亮度与核显模式。")));

        var sysFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        CheckBox AddSysOptionTo(FlowLayoutPanel target, string text, bool initialValue, Action<bool> setter, string tooltip, int widthLimit)
        {
            var cb = new CheckBox
            {
                Text = text,
                Checked = initialValue,
                AutoSize = true,
                MaximumSize = new Size(widthLimit, 0),
                Margin = ThemePalette.ScalePadding(hub.Form, 0, 2, 0, 3)
            };
            cb.CheckedChanged += (_, _) => setter(cb.Checked);
            tip.SetToolTip(cb, tooltip);
            target.Controls.Add(cb);
            return cb;
        }

        AddSysOptionTo(
            sysFlow,
            L.T("Включать системную «Экономию заряда» Windows (порог 100%)", "Enable Windows Energy Saver on battery (100% threshold)", "开启 Windows 节电模式（电池阈值 100%）"),
            GpuController.AutoPowerEnableEnergySaver,
            val => GpuController.AutoPowerEnableEnergySaver = val,
            L.T("Тормозит Windows Update, OneDrive и фоновую активность UWP-приложений от батареи; при возврате на сеть возвращает прежний порог.", "Throttles Windows Update, OneDrive, and background UWP apps while unplugged; restores previous threshold on AC.", "拔电时抑制 Windows 更新、OneDrive 与 UWP 后台活动；插电后恢复原阈值。"),
            maxOptW);

        AddSysOptionTo(
            sysFlow,
            L.T("Ставить на паузу «Кофеин» (удержание сна) на батарее", "Pause Keep Awake while on battery", "电池模式下暂停防休眠（咖啡因）"),
            GpuController.AutoPowerPauseKeepAwake,
            val => GpuController.AutoPowerPauseKeepAwake = val,
            L.T("Не срабатывает при ручной экономии от сети; при возврате на сеть возобновляет удержание, если таймер или процесс ещё активны.", "Ignored during manual battery saver on AC; resumes on AC if the timer or watched app is still active.", "插电手动省电时不暂停；恢复供电后若计时或监控程序仍在运行则自动恢复。"),
            maxOptW);

        bool advancedExpanded = expandAdvancedOverride ?? false;
        int advMaxW = maxOptW - ThemePalette.Scale(hub.Form, 12);

        var btnAdvancedSys = new Button
        {
            Name = "btnAutoBatteryAdvancedSpoiler",
            FlatStyle = FlatStyle.Flat,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(hub.Form, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(hub.Form, 0, 5, 0, 2)
        };
        var advSysPanel = new FlowLayoutPanel
        {
            Name = "pnlAutoBatteryAdvancedContent",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = advancedExpanded,
            Padding = ThemePalette.ScalePadding(hub.Form, 10, 4, 0, 2),
            Margin = new Padding(0)
        };

        var cbSleepBackpack = AddSysOptionTo(
            advSysPanel,
            L.T("Защита сна от «горячего рюкзака» (без таймеров, гибернация через 45 мин)", "Sleep backpack guard (no wake timers, hibernate after 45m)", "防包内误唤醒（禁用唤醒计时器，45 分钟后休眠）"),
            GpuController.AutoPowerSleepBackpackGuard,
            val => GpuController.AutoPowerSleepBackpackGuard = val,
            L.T("На DC отключает таймеры пробуждения и задаёт авто-гибернацию через 45 мин (если выключена или больше 45 мин), с откатом на сети.", "On battery, disables wake timers and sets sleep-to-hibernate at 45 min (if off or longer), restoring previous values on AC.", "拔电时禁用唤醒计时器并将自动休眠设为 45 分钟（若原为关闭或更久），插电后恢复原值。"),
            advMaxW);

        var cbDeepBusSleep = AddSysOptionTo(
            advSysPanel,
            L.T("Глубокий сон шины и USB (экономия в простое)", "Deep bus & USB sleep (idle power saving)", "总线与 USB 深度省电（待机节能）"),
            GpuController.AutoPowerDeepBusSleep,
            val => GpuController.AutoPowerDeepBusSleep = val,
            L.T("Осторожно: может вызывать краткую задержку USB-мыши или щелчки USB-аудио. По умолчанию выключено.", "Caution: may cause brief USB mouse lag or USB audio clicks. Off by default.", "注意：可能导致 USB 鼠标短暂延迟或 USB 音频爆音。默认关闭。"),
            advMaxW);

        advSysPanel.Controls.Add(new Label
        {
            Text = L.T("⚠ Может вызывать краткую задержку USB-мыши или щелчки USB-аудио.", "⚠ May cause brief USB mouse lag or USB audio clicks.", "⚠ 可能导致 USB 鼠标短暂延迟或 USB 音频爆音。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(advMaxW - ThemePalette.Scale(hub.Form, 18), 0),
            Margin = ThemePalette.ScalePadding(hub.Form, 18, 0, 0, 4)
        });

        var cbPauseHwinfo = AddSysOptionTo(
            advSysPanel,
            L.T("Ставить на паузу экспорт датчиков в HWiNFO64", "Pause HWiNFO64 sensor export on battery", "电池模式下暂停 HWiNFO64 传感器导出"),
            GpuController.AutoPowerPauseHwinfoExport,
            val => GpuController.AutoPowerPauseHwinfoExport = val,
            L.T("Срабатывает только если экспорт HWiNFO64 включён; убирает лишние фоновые пробуждения ЦП.", "Applies only when HWiNFO64 export is enabled; removes background CPU wakeups.", "仅在已开启 HWiNFO64 导出时生效，减少后台 CPU 唤醒。"),
            advMaxW);

        var cbHighDrainAlert = AddSysOptionTo(
            advSysPanel,
            L.T("Уведомлять об аномальном разряде от батареи (> 22 Вт)", "Alert on high battery drain (> 22 W)", "电池异常高耗电提醒（> 22 W）"),
            HardwareSettings.HighBatteryDrainAlertEnabled,
            val => HardwareSettings.HighBatteryDrainAlertEnabled = val,
            L.T("Если без 3D-игры разряд держится > 22 Вт около 2,5 мин — покажет тихое кликабельное уведомление (не чаще раза в 50 мин).", "If battery draw stays above 22 W for ~2.5 min with no 3D game running, shows a quiet clickable notice (50 min cooldown).", "非 3D 游戏下若连续约 2.5 分钟功耗超过 22 W，将弹出可点击的提醒（50 分钟冷却）。"),
            advMaxW);

        var cbWeakChargerAlert = AddSysOptionTo(
            advSysPanel,
            L.T("Предупреждать о слабом блоке питания (разряд от сети / USB-C)", "Warn about a weak charger (draining on AC / USB-C)", "弱电源适配器提醒（插电掉电 / USB-C）"),
            HardwareSettings.WeakChargerAlertEnabled,
            val => HardwareSettings.WeakChargerAlertEnabled = val,
            L.T("Показывает уведомление не чаще 1 раза на подключение зарядки, если прошивка сообщает о слабом БП / ошибке USB-C PD или батарея продолжает разряжаться от сети > 1 мин.", "Shows at most one notice per AC connection if firmware reports a weak charger / USB-C PD warning or the battery keeps draining while plugged in for > 1 min.", "每次接入电源最多提醒一次：固件报告低功率电源 / USB-C 供电异常，或插电持续掉电超过 1 分钟时发出通知。"),
            advMaxW);

        void UpdateAdvancedSpoilerHeader()
        {
            int activeCount = (cbSleepBackpack.Checked ? 1 : 0)
                + (cbDeepBusSleep.Checked ? 1 : 0)
                + (cbPauseHwinfo.Checked ? 1 : 0)
                + (cbHighDrainAlert.Checked ? 1 : 0)
                + (cbWeakChargerAlert.Checked ? 1 : 0);
            string baseTitle = L.T(
                "Тонкие настройки системы и сна",
                "Advanced system & sleep settings",
                "高级系统与睡眠设置");
            string badge = cbDeepBusSleep.Checked
                ? L.T($" ({activeCount}/5 актив., вкл. PCIe/USB)", $" ({activeCount}/5 on, incl. PCIe/USB)", $"（{activeCount}/5 已启，含 PCIe/USB）")
                : activeCount > 0
                    ? L.T($" ({activeCount}/5 актив.)", $" ({activeCount}/5 on)", $"（{activeCount}/5 已启）")
                    : "";
            btnAdvancedSys.Text = $"{baseTitle}{badge} {(advancedExpanded ? "▾" : "▸")}";
        }

        cbSleepBackpack.CheckedChanged += (_, _) => UpdateAdvancedSpoilerHeader();
        cbDeepBusSleep.CheckedChanged += (_, _) => UpdateAdvancedSpoilerHeader();
        cbPauseHwinfo.CheckedChanged += (_, _) => UpdateAdvancedSpoilerHeader();
        cbHighDrainAlert.CheckedChanged += (_, _) => UpdateAdvancedSpoilerHeader();
        cbWeakChargerAlert.CheckedChanged += (_, _) => UpdateAdvancedSpoilerHeader();

        btnAdvancedSys.Click += (_, _) =>
        {
            advancedExpanded = !advancedExpanded;
            hub.Form.SuspendLayout();
            advSysPanel.Visible = advancedExpanded;
            UpdateAdvancedSpoilerHeader();
            hub.Form.ResumeLayout(true);
            hub.ReflowWindowHeight();
        };

        UpdateAdvancedSpoilerHeader();
        sysFlow.Controls.AddRange([btnAdvancedSys, advSysPanel]);

        hub.AddSection(
            L.T("Система и сон от батареи (независимо от профиля)", "System & Sleep on Battery (independent of profile)", "电池系统与睡眠优化（不受方案锁定）"),
            sysFlow,
            hub.MakeHint(L.T(
                "Эти 5 системных параметров не задаются в обычных профилях, поэтому всегда доступны и автоматически откатываются на сети через нативный powrprof.dll.",
                "These 5 system settings are not part of regular profiles, so they stay editable and roll back cleanly on AC via native powrprof.dll.",
                "这 5 项系统参数不包含在常规方案中，因此始终可调，并在恢复供电后通过原生 powrprof.dll 完整回滚。")));

        hub.Form.Shown += (_, _) => SyncProfileOverrides();
        SyncProfileOverrides();

        return hub;
    }
}
