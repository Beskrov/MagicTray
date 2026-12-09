using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Окно «Экспериментальные функции»:
/// слева — список названий функций без рамки (стиль вкладок),
/// справа — прокручиваемая панель настройки, статуса совместимости, подсказок и рисков.
/// </summary>
internal sealed class ExperimentalFeaturesForm : Form
{
    private const int WsExComposited = 0x02000000;

    internal sealed record FeatureTabDef(
        string Id,
        string RuTitle,
        string EnTitle,
        string ZhTitle);

    internal static readonly FeatureTabDef[] FeatureTabs =
    [
        new("kvm", "🖥 Системник / KVM-станция", "🖥 Desktop / KVM Station", "🖥 桌面 / KVM 工作站"),
        new("fan_curve", "🌀 Кривая вентиляторов", "🌀 Fan Curve & Turbo", "🌀 风扇曲线与强冷"),
        new("touchpad_auto", "🖱 Автоотключение тачпада", "🖱 Touchpad Auto-Disable", "🖱 触控板自动禁用"),
        new("touchscreen", "👆 Сенсорный экран (HID)", "👆 Touchscreen (HID)", "👆 触摸屏开关 (HID)"),
        new("ecoqos", "⚡ Ресурсы и EcoQoS", "⚡ Performance & EcoQoS", "⚡ 资源与 EcoQoS"),
        new("legacy_backlight", "⌨ Подсветка и старые WMI", "⌨ Legacy Backlight & WMI", "⌨ 旧版背光与 WMI"),
        new("bios_brightness", "☀ Яркость через BIOS", "☀ BIOS Brightness (0x35)", "☀ BIOS 亮度步进"),
        new("office_oem", "🔑 Лицензия Office (OEM)", "🔑 Office License (OEM)", "🔑 Office 许可证 (OEM)"),
        new("vbs_hvci", "🛡 Изоляция ядра (VBS)", "🛡 Core Isolation (VBS)", "🛡 内核隔离 (VBS)")
    ];

    private readonly Action<string> _notify;
    private readonly Action? _onChanged;
    private readonly Action? _restartNormalAction;
    private readonly List<Button> _navButtons = [];
    private readonly Panel _rightHost;
    private readonly FlowLayoutPanel _rightContent;
    private int _selectedIndex;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExComposited;
            return cp;
        }
    }

    internal static void ShowModal(
        IWin32Window? owner,
        Action<string> notify,
        Action? onChanged = null,
        Action? restartNormalAction = null)
    {
        using var form = new ExperimentalFeaturesForm(notify, onChanged, restartNormalAction, initialIndex: 0);
        if (owner is not null)
            form.ShowDialog(owner);
        else
            form.ShowDialog();
    }

    internal static ExperimentalFeaturesForm CreateForLayoutTest(int pageIndex = 0)
        => new(_ => { }, null, null, Math.Clamp(pageIndex, 0, FeatureTabs.Length - 1));

    private ExperimentalFeaturesForm(
        Action<string> notify,
        Action? onChanged,
        Action? restartNormalAction,
        int initialIndex)
    {
        _notify = notify;
        _onChanged = onChanged;
        _restartNormalAction = restartNormalAction;
        _selectedIndex = Math.Clamp(initialIndex, 0, FeatureTabs.Length - 1);

        Text = L.T(
            "MagicTray — Экспериментальные функции",
            "MagicTray — Experimental Features",
            "MagicTray — 实验性功能");
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;

        int initW = ThemePalette.Scale(this, 780);
        int initH = ThemePalette.Scale(this, 560);
        ClientSize = new Size(initW, initH);
        MinimumSize = new Size(ThemePalette.Scale(this, 620), ThemePalette.Scale(this, 440));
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

        // Основной сплит: слева вкладки без рамки, справа настройки
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        int navColW = ThemePalette.Scale(this, 228);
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
        for (int i = 0; i < FeatureTabs.Length; i++)
        {
            int captured = i;
            var tab = FeatureTabs[i];
            var btn = new Button
            {
                Text = L.T(tab.RuTitle, tab.EnTitle, tab.ZhTitle),
                TextAlign = ContentAlignment.MiddleLeft,
                FlatStyle = FlatStyle.Flat,
                Font = ThemePalette.SmallFont,
                Width = navBtnW,
                AutoSize = false,
                Height = ThemePalette.Scale(this, 34),
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (_, _) => SelectTab(captured);
            _navButtons.Add(btn);
            navPanel.Controls.Add(btn);
        }

        _rightHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = ThemePalette.ScalePadding(this, 10, 8, 12, 8),
            Tag = "card"
        };
        _rightContent = new FlowLayoutPanel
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

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(this, 0, 8, 0, 0)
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
            Text = L.T("Сбросить все экспериментальные", "Reset all experimental", "重置所有实验性设置"),
            Tag = "danger",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0)
        };
        btnResetAll.Click += (_, _) => ResetAllExperimental();
        footer.Controls.Add(btnClose);
        footer.Controls.Add(btnResetAll);

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(footer, 0, rowIdx);

        Controls.Add(root);
        AcceptButton = btnClose;
        CancelButton = btnClose;

        RenderCurrentTab();
        ThemePalette.Apply(this);
        ThemePalette.ClampFormToWorkingArea(this);
        Shown += (_, _) => ThemePalette.ClampFormToWorkingArea(this);
        DpiChanged += (_, _) =>
        {
            RenderCurrentTab();
            ThemePalette.Apply(this);
            ThemePalette.ClampFormToWorkingArea(this);
        };
        SizeChanged += (_, _) =>
        {
            if (IsHandleCreated && !_rightContent.IsDisposed)
                UpdateContentWrapWidth();
        };
    }

    private int GetRightWrapWidth()
    {
        int raw = _rightHost.ClientSize.Width > 80
            ? _rightHost.ClientSize.Width - ThemePalette.Scale(this, 40)
            : ThemePalette.Scale(this, 470);
        return Math.Max(ThemePalette.Scale(this, 260), raw);
    }

    private void UpdateContentWrapWidth()
    {
        int w = GetRightWrapWidth();
        foreach (Control c in _rightContent.Controls)
        {
            if (c is Label lbl)
                lbl.MaximumSize = new Size(w, 0);
            else if (c is Panel p && p.Tag as string == "box")
                p.MaximumSize = new Size(w, 0);
        }
    }

    private void SelectTab(int index)
    {
        _selectedIndex = Math.Clamp(index, 0, FeatureTabs.Length - 1);
        RenderCurrentTab();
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
        HardwareSettings.AutoDisableTouchpadOnMouse = false;
        HardwareSettings.UiEcoQoSOptOut = true;
        HardwareSettings.WmiWorkerEcoQoSOptOut = false;
        HardwareSettings.ExperimentalLegacyBacklightWmi = false;
        HardwareSettings.ExperimentalBiosBrightnessFallback = false;
        RenderCurrentTab();
        ThemePalette.Apply(_rightHost);
        _onChanged?.Invoke();
        _notify(L.T(
            "Все экспериментальные настройки сброшены к безопасным значениям.",
            "All experimental settings reset to safe defaults.",
            "已将所有实验性设置恢复为安全默认值。"));
    }

    private void RenderCurrentTab()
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

            string id = FeatureTabs[_selectedIndex].Id;
            switch (id)
            {
                case "kvm": BuildKvmPage(); break;
                case "fan_curve": BuildFanCurvePage(); break;
                case "touchpad_auto": BuildTouchpadAutoPage(); break;
                case "touchscreen": BuildTouchscreenPage(); break;
                case "ecoqos": BuildEcoQoSPage(); break;
                case "legacy_backlight": BuildLegacyBacklightPage(); break;
                case "bios_brightness": BuildBiosBrightnessPage(); break;
                case "office_oem": BuildOfficePage(); break;
                case "vbs_hvci": BuildVbsHvciPage(); break;
            }
        }
        finally
        {
            _rightContent.ResumeLayout(true);
        }
    }

    private void AddPageHeader(string title, string statusText, string statusTag = "accent")
    {
        int wrapW = GetRightWrapWidth();
        _rightContent.Controls.Add(new Label
        {
            Text = title,
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(wrapW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        });
        _rightContent.Controls.Add(new Label
        {
            Text = statusText,
            Font = ThemePalette.SmallBoldFont,
            Tag = statusTag,
            AutoSize = true,
            MaximumSize = new Size(wrapW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        });
    }

    private void AddHintAndRisks(string hintText, string riskText)
    {
        int wrapW = GetRightWrapWidth();
        _rightContent.Controls.Add(new Label
        {
            Text = L.T("Как это работает:", "How it works:", "工作原理："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        });
        _rightContent.Controls.Add(new Label
        {
            Text = hintText,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(wrapW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        });
        _rightContent.Controls.Add(new Label
        {
            Text = L.T("Риски и ограничения:", "Risks & caveats:", "风险与限制："),
            Font = ThemePalette.SmallBoldFont,
            Tag = "warning",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
        });
        _rightContent.Controls.Add(new Label
        {
            Text = riskText,
            Font = ThemePalette.SmallFont,
            Tag = "danger",
            AutoSize = true,
            MaximumSize = new Size(wrapW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 10)
        });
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
    // 1. Системник / KVM-станция
    // -------------------------------------------------------------------------
    private void BuildKvmPage()
    {
        var diag = ExperimentalController.ProbeKvmCapabilities();
        string acStr = diag.CurrentAcHibernateSeconds switch
        {
            0 => L.T("выкл (остаётся в S0)", "disabled (stays in S0)", "已禁用（保持 S0）"),
            { } s => $"{s / 60} " + L.T("мин", "min", "分钟"),
            _ => "?"
        };
        AddPageHeader(
            L.T("Системник / KVM-станция", "Desktop / KVM Station Mode", "桌面 / KVM 工作站模式"),
            L.T($"Режимы сна: S0={(diag.SupportsS0 ? "да" : "нет")}, S4={(diag.SupportsS4 ? "да" : "нет")}, S5 Wake-on-USB=нет (ограничение BIOS) • Гибернация от сети: {acStr}",
                $"Sleep states: S0={(diag.SupportsS0 ? "yes" : "no")}, S4={(diag.SupportsS4 ? "yes" : "no")}, S5 Wake-on-USB=no (BIOS limit) • AC Hibernate: {acStr}",
                $"睡眠模式：S0={(diag.SupportsS0 ? "支持" : "无")}，S4={(diag.SupportsS4 ? "支持" : "无")}，S5 USB唤醒=不支持 • 插电休眠：{acStr}"));

        AddHintAndRisks(
            L.T("Отдельный профиль для работы ноутбука с закрытой крышкой через KVM-переключатель: запрещает автоуход в гибернацию S4 от сети (оставляя быстрый сон S0), разрешает пробуждение по USB-мыши/клавиатуре и может будить ноутбук по утреннему расписанию RTC Wake из S0/S4.",
                "Dedicated profile for closed-lid desktop KVM usage: prevents AC auto-hibernate into S4 (keeping instant S0 wake), enables USB HID wake, and supports optional scheduled RTC Wake from S0/S4.",
                "专为合盖外接 KVM 设计的独立模式：插电时禁止自动进入 S4 休眠（保持 S0 秒唤醒），开启 USB 键鼠唤醒，并支持定时从 S0/S4 唤醒。"),
            L.T("• Из полностью выключенного состояния (S5) включить ноутбук по USB нельзя — ACPI прошивка BIOS не поддерживает S5 Wake-on-USB.\n• В S0 при пропадании розетки аккумулятор медленно расходуется.",
                "• Powering on from full S5 shutdown via USB is impossible — the laptop BIOS ACPI does not wire S5 Wake-on-USB.\n• Staying in S0 uses minor battery charge if AC power is cut.",
                "• 彻底关机 (S5) 状态下无法通过 USB 唤醒（BIOS ACPI 硬件限制）。\n• 处于 S0 待机时若断电，电池会缓慢消耗。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Включить режим «Системник / KVM-станция» (не уходить в S4 от сети)", "Enable KVM Station mode (keep S0 on AC, disable S4 timeout)", "启用 KVM 工作站模式（插电保持 S0）"),
            Checked = HardwareSettings.KvmStationEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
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
            if (!ok)
                cbEnable.Checked = !target;
            RenderCurrentTab();
            ThemePalette.Apply(_rightHost);
            _onChanged?.Invoke();
        };
        _rightContent.Controls.Add(cbEnable);

        var schedFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 6) };
        var cbWakeSched = new CheckBox
        {
            Text = L.T("Пробуждать из сна (S0/S4) ежедневно в:", "Wake from S0/S4 daily at:", "每天从 S0/S4 唤醒时间："),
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
        var btnApplyWake = MakeButton(L.T("Сохранить таймер", "Save schedule", "保存定时"), () =>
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
        _rightContent.Controls.Add(schedFlow);

        var armedLbl = new Label
        {
            Text = L.T("Пробуждающие устройства: ", "Wake-armed devices: ", "已启用唤醒的设备：") + diag.WakeArmedSummary,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(GetRightWrapWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        _rightContent.Controls.Add(armedLbl);
        _rightContent.Controls.Add(MakeButton(L.T("Разрешить пробуждение USB HID", "Arm USB HID wake", "允许 USB 键鼠唤醒"), () =>
        {
            var (cnt, names) = ExperimentalController.TryArmUsbInputWakeDevices();
            _notify(cnt > 0
                ? L.T($"Включено пробуждение для {cnt} устройств ({names}).", $"Armed wake for {cnt} device(s): {names}.", $"已为 {cnt} 个设备开启唤醒。")
                : L.T("Новых доступных USB HID-устройств пробуждения не найдено (либо требуются права администратора).", "No additional wake-programmable USB HID devices found (or admin rights needed).", "未找到新的可唤醒 USB HID 设备（或需要管理员权限）。"));
            RenderCurrentTab();
            ThemePalette.Apply(_rightHost);
        }));
    }

    // -------------------------------------------------------------------------
    // 2. Кривая вентиляторов и турбо-обдув (с предохранителями и скрытием неподдерживаемого)
    // -------------------------------------------------------------------------
    private void BuildFanCurvePage()
    {
        bool dustSupported = HardwareSettings.DustCleanSupported == true;
        bool curveSupported = HardwareCapabilities.Current.HasHonorWmi && FanCoolingController.IsCustomCurveFeatureAvailable();

        AddPageHeader(
            L.T("Кривая вентиляторов и турбо-обдув (BIOS)", "Fan Curve & Full-Speed Turbo (BIOS)", "风扇曲线与强冷 (BIOS)"),
            curveSupported
                ? L.T("Статус BIOS: ручная кривая (0x02 0x19) ПОДДЕРЖИВАЕТСЯ.", "BIOS status: custom fan curve (0x02 0x19) SUPPORTED.", "BIOS 状态：支持手动风扇曲线 (0x02 0x19)。")
                : L.T("Статус BIOS: ручная кривая (0x02 0x19) НЕ ПОДДЕРЖИВАЕТСЯ на этой модели — опасные команды скрыты.", "BIOS status: custom fan curve (0x02 0x19) NOT SUPPORTED on this laptop — unsupported writes hidden.", "BIOS 状态：此机型不支持手动风扇曲线 (0x02 0x19) — 已自动隐藏不支持的写入控制。"),
            curveSupported ? "accent" : "warning");

        AddHintAndRisks(
            L.T("Позволяет применять проверенные профили кривой вентиляторов с жёстким температурным предохранителем и турбо-обдувом. Программа заранее проверяет поддержку BIOS и скрывает команды, не поддерживаемые вашим ноутбуком.",
                "Applies monotonic fan curves with hard minimum duty floors at high temperatures and optional full-speed cooling. Probes BIOS support first and hides unsupported controls.",
                "通过 BIOS 应用带高温安全下限的风扇曲线与强冷模式；若机型不支持则自动隐藏写入项。"),
            L.T("• Жесткий предохранитель запрещает обороты ниже 30% от 65°C, ниже 50% от 75°C, ниже 75% от 85°C и требует 100% от 90°C.\n• Несовместимые BIOS могут игнорировать таблицу — всегда следите за температурами.",
                "• Hard thermal safety floor blocks speeds below 30% @ 65°C, 50% @ 75°C, 75% @ 85°C, and forces 100% @ 90°C.\n• Unsupported EC revisions may ignore custom tables; always verify temps.",
                "• 强制安全保护禁止在 65°C 以上低于 30%、75°C 低于 50%、85°C 低于 75%，90°C 强制 100%。"));

        if (curveSupported)
        {
            var presetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6) };
            void ApplyPreset(string name, FanCoolingController.FanCurvePoint[] pts)
            {
                try
                {
                    FanCoolingController.SetCustomCurve(pts);
                    _onChanged?.Invoke();
                    _notify(L.T($"Применена безопасная кривая вентиляторов: {name}.", $"Applied safe fan curve: {name}.", $"已应用安全风扇曲线：{name}。"));
                }
                catch (Exception ex)
                {
                    _notify(ex.Message);
                }
            }
            presetFlow.Controls.Add(MakeButton(L.T("Тихий пресет", "Quiet preset", "静音曲线"), () => ApplyPreset(L.T("Тихий", "Quiet", "静音"), FanCoolingController.QuietPreset)));
            presetFlow.Controls.Add(MakeButton(L.T("Баланс пресет", "Balanced preset", "均衡曲线"), () => ApplyPreset(L.T("Баланс", "Balanced", "均衡"), FanCoolingController.BalancedPreset)));
            presetFlow.Controls.Add(MakeButton(L.T("Игровой пресет", "Gaming preset", "游戏曲线"), () => ApplyPreset(L.T("Игровой", "Gaming", "游戏"), FanCoolingController.GamingPreset)));
            _rightContent.Controls.Add(presetFlow);

            var cbTurbo = new CheckBox
            {
                Text = L.T("Принудительный турбо-обдув 100% (0x02 0x1A)", "Full-speed fan override 100% (0x02 0x1A)", "强制全速强冷 100% (0x02 0x1A)"),
                Checked = HardwareSettings.FanFullSpeedEnabled,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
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
            _rightContent.Controls.Add(cbTurbo);
        }

        if (HardwareCapabilities.Current.HasHonorWmi)
        {
            var actFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            actFlow.Controls.Add(MakeButton(L.T("Перепроверить поддержку BIOS", "Re-probe BIOS support", "重新检测 BIOS 支持"), () =>
            {
                HardwareSettings.CustomFanCurveSupported = null;
                _ = FanCoolingController.IsCustomCurveFeatureAvailable();
                RenderCurrentTab();
                ThemePalette.Apply(_rightHost);
            }));
            if (dustSupported)
            {
                actFlow.Controls.Add(MakeButton(
                    HardwareSettings.DustCleanActive
                        ? L.T("Остановить продувку пыли", "Stop dust clean", "停止除尘")
                        : L.T("Запустить продувку от пыли", "Start dust clean", "开启风扇除尘"),
                    async () =>
                    {
                        bool target = !HardwareSettings.DustCleanActive;
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunDustCleanTaskAsync(target),
                            "--set-dust-clean",
                            target.ToString(),
                            L.T("Продувка не поддерживается.", "Dust clean unsupported.", "不支持风扇除尘。"),
                            () => HardwareSettings.DustCleanActive = target);
                        RenderCurrentTab();
                        ThemePalette.Apply(_rightHost);
                    }));
            }
            _rightContent.Controls.Add(actFlow);
        }
    }

    // -------------------------------------------------------------------------
    // 3. Автоотключение тачпада при внешней мыши
    // -------------------------------------------------------------------------
    private void BuildTouchpadAutoPage()
    {
        int extMice = ExperimentalController.CountExternalPhysicalMice();
        AddPageHeader(
            L.T("Автоотключение тачпада при внешней мыши", "Auto-Disable Touchpad on External Mouse", "连接外接鼠标时自动禁用触控板"),
            L.T($"Обнаружено внешних физических мышей (USB/BT): {extMice}",
                $"External physical mice detected (USB/BT): {extMice}",
                $"当前检测到外接物理鼠标 (USB/BT)：{extMice}"));

        AddHintAndRisks(
            L.T("Отслеживает подключение внешних физических мышей через Raw Input (исключая встроенные тачпады I2C/ACPI) и отключает тачпад через BIOS WMI (0x02 0x10) либо HID-драйвер Precision Touchpad (000D:0005).",
                "Watches external physical mice via Raw Input (excluding built-in I2C/ACPI touchpads) and disables the touchpad via BIOS WMI or Precision Touchpad HID.",
                "通过 Raw Input 检测外接鼠标（排除内置 I2C 触控板），并通过 BIOS WMI 或 HID 自动开关触控板。"),
            L.T("• На некоторых моделях BIOS-команда тачпада может не срабатывать, тогда используется HID-отключение (требует прав администратора/задачи).\n• Резервное ручное включение всегда доступно кнопками ниже или штатной клавишей ноутбука.",
                "• If firmware ignores the WMI command, HID-level disable is used (requires admin task).\n• You can always restore the touchpad below or via the laptop hotkey.",
                "• 若固件忽略 WMI 命令则会调用 HID 禁用（需要管理员任务）。"));

        var cbAutoTp = new CheckBox
        {
            Text = L.T("Автоматически отключать тачпад при подключении внешней мыши", "Automatically disable touchpad when an external mouse is connected", "外接鼠标连接时自动关闭触控板"),
            Checked = HardwareSettings.AutoDisableTouchpadOnMouse,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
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
                () => { });
        };
        _rightContent.Controls.Add(cbAutoTp);

        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        row.Controls.Add(MakeButton(L.T("Включить тачпад принудительно", "Force enable touchpad", "强制开启触控板"), async () =>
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
        _rightContent.Controls.Add(row);
    }

    // -------------------------------------------------------------------------
    // 4. Сенсорный экран (HID)
    // -------------------------------------------------------------------------
    private void BuildTouchscreenPage()
    {
        bool supported = ExperimentalController.IsTouchscreenSupported();
        bool? disabledNow = supported ? ExperimentalController.TryGetTouchscreenDisabledState() : null;

        AddPageHeader(
            L.T("Быстрое отключение сенсорного экрана", "Touchscreen Quick Toggle (HID)", "触摸屏快速开关 (HID)"),
            supported
                ? (disabledNow == true
                    ? L.T("Статус: сенсорный экран обнаружен (сейчас ОТКЛЮЧЁН).", "Status: touchscreen detected (currently DISABLED).", "状态：已检测到触摸屏（当前已禁用）。")
                    : L.T("Статус: сенсорный экран обнаружен (сейчас ВКЛЮЧЁН).", "Status: touchscreen detected (currently ENABLED).", "状态：已检测到触摸屏（当前已启用）。"))
                : L.T("Статус: сенсорный экран НЕ обнаружен на этом ноутбуке.", "Status: no HID touchscreen detected on this laptop.", "状态：当前机型未检测到触摸屏硬件。"),
            supported ? "accent" : "warning");

        AddHintAndRisks(
            L.T("Точечно отключает в Windows только HID-устройство сенсорного экрана (HID_DEVICE_UP:000D_U:0004), не затрагивая тачпад (U:0005) и мышь. Удобно при протирке экрана или работе пером.",
                "Disables only the HID touchscreen digitizer (000D:0004) via SetupAPI without affecting touchpads (000D:0005) or mice.",
                "仅禁用触摸屏 HID 设备 (000D:0004)，不影响触控板或鼠标。"),
            L.T("• Требует прав администратора / фоновой задачи MagicTray.\n• На моделях без сенсорного экрана управление скрыто.",
                "• Requires administrator privileges / MagicTray background task.\n• Controls stay hidden on non-touch laptops.",
                "• 需要管理员权限；无触摸屏机型将隐藏切换控件。"));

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
            _rightContent.Controls.Add(cbTs);
        }
    }

    // -------------------------------------------------------------------------
    // 5. Ресурсы и EcoQoS
    // -------------------------------------------------------------------------
    private void BuildEcoQoSPage()
    {
        AddPageHeader(
            L.T("Производительность и режим EcoQoS", "UI & Background Thread EcoQoS Policy", "界面与后台线程 EcoQoS 策略"),
            L.T("Замер v1.4.7 -> dev/1.4.9: +0.43 МБ приватной памяти (22.95 -> 23.38 МБ), -0.92 с CPU.",
                "Measured v1.4.7 -> dev/1.4.9: +0.43 MB private RAM (22.95 -> 23.38 MB), -0.92 s CPU.",
                "实测 v1.4.7 -> dev/1.4.9：私有内存 +0.43 MB（22.95 -> 23.38 MB），CPU 耗时 -0.92 秒。"));

        AddHintAndRisks(
            L.T("Позволяет выводить поток пользовательского интерфейса и потоки обработчика WMI-клавиш Fn из энергосберегающего ограничения EcoQoS, чтобы окна и клавиши откликались быстрее, а сам фоновый процесс оставался в EcoQoS. Также включает приоритет Планировщика задач = Normal (5 вместо 7).",
                "Opts the UI thread and/or WMI hotkey listener threads out of Windows 11 EcoQoS throttling for snappier response while keeping idle threads throttled, and sets Task Scheduler priority to Normal (5).",
                "将界面或 WMI 热键线程移出 Windows 11 EcoQoS 节流（其余后台线程维持节能），并将计划任务优先级设为标准 (5)。"),
            L.T("• Вывод UI даёт минимальную разницу (+0.43 МБ ОЗУ в простое), так как поток спит в ожидании событий.\n• Вывод WMI-потоков стоит включать только если замечаете задержку на нажатия Fn+F8 / Fn+P.",
                "• UI opt-out adds negligible overhead (+0.43 MB private RAM at idle).\n• WMI opt-out is only needed if you notice hotkey latency under load.",
                "• 界面移出节流几乎不增负；仅在高负载感觉热键有延迟时建议开启 WMI 线程加速。"));

        var cbUiFast = new CheckBox
        {
            Text = L.T("Ускоренный интерфейс (выводить поток окон UI из EcoQoS)", "Fast UI responsiveness (opt UI thread out of EcoQoS)", "界面加速（UI 线程不进入 EcoQoS 节流）"),
            Checked = HardwareSettings.UiEcoQoSOptOut,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        cbUiFast.CheckedChanged += (_, _) =>
        {
            HardwareSettings.UiEcoQoSOptOut = cbUiFast.Checked;
            _onChanged?.Invoke();
            _notify(L.T("Изменение режима EcoQoS для UI вступит полностью после перезапуска.", "UI EcoQoS setting saved (full effect on restart).", "界面 EcoQoS 设置已保存（重启完全生效）。"));
        };

        var cbWmiFast = new CheckBox
        {
            Text = L.T("Вывести потоки WMI / горячих клавиш Fn из EcoQoS + приоритет задачи Normal", "Opt WMI hotkey threads out of EcoQoS + Normal task priority", "将 WMI 热键线程移出 EcoQoS 并提高任务优先级"),
            Checked = HardwareSettings.WmiWorkerEcoQoSOptOut,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        cbWmiFast.CheckedChanged += (_, _) =>
        {
            HardwareSettings.WmiWorkerEcoQoSOptOut = cbWmiFast.Checked;
            _onChanged?.Invoke();
        };

        _rightContent.Controls.Add(cbUiFast);
        _rightContent.Controls.Add(cbWmiFast);
    }

    // -------------------------------------------------------------------------
    // 6. Расширенная подсветка и старые WMI-коды
    // -------------------------------------------------------------------------
    private void BuildLegacyBacklightPage()
    {
        AddPageHeader(
            L.T("Расширенная подсветка и старые WMI-коды", "Extended Legacy Backlight & WMI Codes", "扩展旧款键盘背光与 WMI 事件"),
            HardwareSettings.ExperimentalLegacyBacklightWmi
                ? L.T("Статус: ВКЛЮЧЕНО.", "Status: ENABLED.", "状态：已启用。")
                : L.T("Статус: выключено (режим по умолчанию).", "Status: disabled (default).", "状态：已禁用（默认）。"),
            HardwareSettings.ExperimentalLegacyBacklightWmi ? "accent" : "muted");

        AddHintAndRisks(
            L.T("1) После записи уровня подсветки (0x06 0x14) перепроверяет реальный ответ BIOS (0x06 0x13).\n2) Если современный протокол отклонён (ErrorCode=1), пробует старую команду 0x02 0x06/0x07.\n3) Добавляет обработку дополнительных событий прошивки: 0x2B4 (автоподсветка BIOS), 0x283/0x2A3 (тачпад), 0x2C0 (Fn+R на части ревизий).",
                "1) Reads back actual state (0x06 0x13) after writing backlight (0x06 0x14).\n2) Falls back to legacy 0x02 0x06/0x07 on older firmware.\n3) Processes extra WMI event notifications (0x2B4, 0x283/0x2A3, 0x2C0).",
                "1) 写入背光后通过 0x06 0x13 回读校准；\n2) 旧款 BIOS 回退 0x02 0x06/0x07；\n3) 额外响应 0x2B4/0x283/0x2C0 等固件事件。"),
            L.T("• На новых моделях MagicBook дополнительные коды и опрос 0x06 0x13 могут вызывать лишние уведомления или ошибки BIOS.\n• Включайте только при проблемах подсветки на старых или нестандартных прошивках.",
                "• On newer MagicBook laptops extra polling or unknown codes may emit stray toasts.\n• Enable only if stock backlight control misbehaves on an older BIOS.",
                "• 在新款机型上可能产生多余提示或兼容性异常，仅建议老旧固件出现背光异常时开启。"));

        var cbLegacy = new CheckBox
        {
            Text = L.T("Включить обратную проверку подсветки и старые WMI-коды", "Enable legacy backlight readback & extra WMI events", "开启背光状态回读与扩展 WMI 事件"),
            Checked = HardwareSettings.ExperimentalLegacyBacklightWmi,
            AutoSize = true
        };
        cbLegacy.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalLegacyBacklightWmi = cbLegacy.Checked;
            _onChanged?.Invoke();
            RenderCurrentTab();
            ThemePalette.Apply(_rightHost);
        };
        _rightContent.Controls.Add(cbLegacy);
    }

    // -------------------------------------------------------------------------
    // 7. Запасное управление яркостью через BIOS (0x06 0x35)
    // -------------------------------------------------------------------------
    private void BuildBiosBrightnessPage()
    {
        AddPageHeader(
            L.T("Запасная яркость экрана через BIOS WMI (0x06 0x35)", "BIOS WMI Display Brightness Fallback (0x06 0x35)", "BIOS WMI 屏幕亮度备用控制 (0x06 0x35)"),
            HardwareCapabilities.Current.HasHonorWmi
                ? L.T("Интерфейс HONOR WMI доступен.", "HONOR WMI interface present.", "HONOR WMI 接口可用。")
                : L.T("HONOR WMI не обнаружен на этой модели.", "HONOR WMI not detected on this laptop.", "当前机型未检测到 HONOR WMI。"),
            HardwareCapabilities.Current.HasHonorWmi ? "accent" : "warning");

        AddHintAndRisks(
            L.T("Отправляет в BIOS WMI прямую пошаговую команду яркости 0x06 0x35 <0|1> как запасной вариант, если драйвер видеокарты не даёт менять яркость штатно.",
                "Sends direct BIOS WMI step brightness commands (0x06 0x35 0/1) as a fallback when standard Windows display brightness fails.",
                "当标准系统亮度调节失效时，通过 BIOS WMI 步进命令 0x06 0x35 <0|1> 调节亮度。"),
            L.T("• На внешних мониторах по HDMI / USB-C / KVM не действует (управляет только встроенной матрицей через EC, если прошивка это разрешает).",
                "• Has no effect on external KVM/HDMI monitors (only targets built-in laptop panel when allowed by firmware).",
                "• 对外接 KVM/HDMI 显示器无效，部分新版 BIOS 可能直接忽略此命令。"));

        var cbEnable = new CheckBox
        {
            Text = L.T("Разрешить запасной шаг яркости BIOS (0x06 0x35)", "Enable BIOS brightness step fallback (0x06 0x35)", "启用 BIOS 亮度备用步进"),
            Checked = HardwareSettings.ExperimentalBiosBrightnessFallback,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
        };
        cbEnable.CheckedChanged += (_, _) =>
        {
            HardwareSettings.ExperimentalBiosBrightnessFallback = cbEnable.Checked;
            _onChanged?.Invoke();
        };
        _rightContent.Controls.Add(cbEnable);

        if (HardwareCapabilities.Current.HasHonorWmi)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            row.Controls.Add(MakeButton(L.T("Тест: − Яркость (0x35 0)", "Test: Brightness − (0x35 0)", "测试：亮度 −"), () =>
            {
                bool ok = ExperimentalController.TryStepBiosDisplayBrightness(false);
                _notify(ok ? L.T("Команда 0x06 0x35 0 отправлена.", "Sent 0x06 0x35 0.", "已发送 0x06 0x35 0。") : L.T("BIOS отклонил команду.", "BIOS rejected command.", "BIOS 拒绝了命令。"));
            }));
            row.Controls.Add(MakeButton(L.T("Тест: + Яркость (0x35 1)", "Test: Brightness + (0x35 1)", "测试：亮度 +"), () =>
            {
                bool ok = ExperimentalController.TryStepBiosDisplayBrightness(true);
                _notify(ok ? L.T("Команда 0x06 0x35 1 отправлена.", "Sent 0x06 0x35 1.", "已发送 0x06 0x35 1。") : L.T("BIOS отклонил команду.", "BIOS rejected command.", "BIOS 拒绝了命令。"));
            }));
            _rightContent.Controls.Add(row);
        }
    }

    // -------------------------------------------------------------------------
    // 8. Лицензия Office (OEM) — перенесено из вкладки «Сервис»
    // -------------------------------------------------------------------------
    private void BuildOfficePage()
    {
        AddPageHeader(
            L.T("Исправление лицензии Microsoft Office (OEM)", "Repair Microsoft Office OEM License", "修复预装 Microsoft Office OEM 许可证"),
            L.T("Утилита обслуживания (перенесена из основного меню сервиса).", "Maintenance utility (moved out of main Service tab).", "维护工具（已从主服务页移至此处）。"),
            "muted");

        AddHintAndRisks(
            L.T("Очищает кэш токенов Office и перезапускает системные службы лицензирования (sppsvc, ClipSVC), чтобы Word/Excel повторно считали заводскую OEM-лицензию из BIOS/Windows.",
                "Clears cached Office licensing tokens and restarts Windows licensing services (sppsvc, ClipSVC) so Word/Excel re-read the built-in OEM license.",
                "清理 Office 许可证缓存并重启系统许可服务 (sppsvc, ClipSVC)，促使 Office 重新读取出厂 OEM 授权。"),
            L.T("• Все открытые окна Word / Excel / PowerPoint будут принудительно закрыты!\n• Требует прав администратора; сохраните документы перед запуском.",
                "• Force-closes all open Word / Excel / PowerPoint windows!\n• Requires administrator rights; save documents before running.",
                "• 将强制关闭所有已打开的 Word / Excel / PowerPoint 窗口，请提前保存文档！"));

        _rightContent.Controls.Add(MakeButton(
            L.T("Запустить восстановление лицензии Office...", "Run Office OEM repair...", "运行 Office OEM 修复..."),
            () => ExtendedTools.OfficeLicenseFixer.RunInteractive(),
            tag: "danger"));
    }

    // -------------------------------------------------------------------------
    // 9. Изоляция ядра VBS / HVCI
    // -------------------------------------------------------------------------
    private void BuildVbsHvciPage()
    {
        var st = ExperimentalController.ReadVbsHvciStatus();
        AddPageHeader(
            L.T("Изоляция ядра Windows (VBS / HVCI)", "Windows Core Isolation (VBS / HVCI)", "Windows 内核隔离 (VBS / HVCI)"),
            L.T($"Текущее состояние: VBS={(st.VbsEnabled ? "ВКЛ" : "выкл")}, Целостность памяти HVCI={(st.HvciEnabled ? "ВКЛ" : "выкл")}",
                $"Current state: VBS={(st.VbsEnabled ? "ON" : "off")}, HVCI Memory Integrity={(st.HvciEnabled ? "ON" : "off")}",
                $"当前状态：VBS={(st.VbsEnabled ? "开启" : "关闭")}，内存完整性 HVCI={(st.HvciEnabled ? "开启" : "关闭")}"),
            (st.VbsEnabled || st.HvciEnabled) ? "accent" : "warning");

        AddHintAndRisks(
            L.T("Переключает защиту ядра Windows на базе виртуализации (DeviceGuard / HVCI). Отключение может снизить накладные расходы гипервизора в играх и тестах производительности.",
                "Toggles Windows Virtualization-Based Security (VBS) and Memory Integrity (HVCI). Disabling may slightly boost gaming/CPU benchmarks.",
                "切换 Windows 基于虚拟化的安全性 (VBS) 与内存完整性 (HVCI)。"),
            L.T("⚠ ВНИМАНИЕ: Отключение VBS / HVCI снижает аппаратную защиту ядра Windows от уязвимостей и вредоносного ПО! Не выключайте, если не понимаете последствий или используете античиты / корпоративные политики, требующие включённую изоляцию ядра.\n• Изменения вступают в силу только ПОСЛЕ перезагрузки Windows.",
                "⚠ WARNING: Disabling VBS / HVCI lowers Windows kernel security protection! Do not disable unless you understand the risks (some games/anti-cheats or policies require it on).\n• Takes effect only AFTER rebooting Windows.",
                "⚠ 警告：关闭 VBS/HVCI 会降低 Windows 内核安全防护，部分游戏反作弊可能要求其开启；更改需重启 Windows 后生效。"));

        bool currentlyActive = st.VbsEnabled || st.HvciEnabled;
        _rightContent.Controls.Add(MakeButton(
            currentlyActive
                ? L.T("Отключить VBS / HVCI (снизить защиту ядра)...", "Disable VBS / HVCI (lower kernel security)...", "关闭 VBS / HVCI...")
                : L.T("Включить защиту ядра VBS / HVCI...", "Enable VBS / HVCI protection...", "开启 VBS / HVCI 防护..."),
            async () =>
            {
                bool target = !currentlyActive;
                string confirmMsg = target
                    ? L.T("Включить VBS и целостность памяти HVCI? Потребуется перезагрузка Windows.", "Enable VBS & HVCI Memory Integrity? Requires a Windows reboot.", "确定开启 VBS 与 HVCI 内存完整性吗？需要重启生效。")
                    : L.T("⚠ Вы уверены, что хотите ОТКЛЮЧИТЬ изоляцию ядра VBS / HVCI?\n\nЭто снижает уровень защиты Windows от вредоносного кода и требует перезагрузки.", "⚠ Are you sure you want to DISABLE Core Isolation (VBS / HVCI)?\n\nThis reduces Windows kernel security and requires a reboot.", "⚠ 确定要关闭核心隔离 (VBS / HVCI) 吗？这会降低系统内核安全防护且需重启。");
                if (MessageBox.Show(this, confirmMsg, "MagicTray", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;

                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunVbsHvciTaskAsync(target),
                    "--set-vbs-hvci",
                    target.ToString(),
                    L.T("Не удалось изменить параметры VBS/HVCI.", "Failed to update VBS/HVCI settings.", "无法更改 VBS/HVCI 设置。"),
                    () =>
                    {
                        _notify(L.T("Настройки VBS/HVCI сохранены. Перезагрузите Windows для применения.", "VBS/HVCI updated. Reboot Windows to apply.", "VBS/HVCI 已修改，请重启 Windows 生效。"));
                        RenderCurrentTab();
                        ThemePalette.Apply(_rightHost);
                    });
            },
            tag: currentlyActive ? "danger" : "primary"));
    }
}
