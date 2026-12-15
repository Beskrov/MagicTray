using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Единое окно настройки оформления MagicTray:
/// светлая/тёмная/системная тема, 8 цветовых стилей, 12 значков в трее с превью,
/// выбор стиля меню трея (компактное в стиле Пульта по умолчанию или классическое Win32),
/// бегущая строка и выбор быстрых значков шапки.
/// </summary>
internal static class AppearanceSettingsDialog
{
    internal static Form BuildDialogForTest()
        => CreateDialogCore(onUpdateTrayIcon: null, notify: null, onThemeOrStyleChanged: null);

    internal static void ShowModal(
        IWin32Window? owner,
        Action? onUpdateTrayIcon = null,
        Action<string>? notify = null,
        Action? onThemeOrStyleChanged = null)
    {
        using var form = CreateDialogCore(onUpdateTrayIcon, notify, onThemeOrStyleChanged);
        _ = ThemePalette.ShowDialogSafe(form, owner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateDialogCore(
        Action? onUpdateTrayIcon,
        Action<string>? notify,
        Action? onThemeOrStyleChanged)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Оформление и трей", "MagicTray — Appearance & Tray", "MagicTray — 外观与托盘"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var tip = new ToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 250,
            ReshowDelay = 100,
            ShowAlways = true
        };
        form.Disposed += (_, _) => tip.Dispose();

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        int cardInnerMaxW = ThemePalette.Scale(form, 460);

        Panel MakeCard(string title, params Control[] controls)
        {
            var card = new Panel
            {
                Tag = "card",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 10),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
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
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(cardInnerMaxW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
            });
            foreach (var c in controls)
                flow.Controls.Add(c);
            card.Controls.Add(flow);
            return card;
        }

        // --- Карточка 1: Тема и цветовой стиль ---
        var themeRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var cmbTheme = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        cmbTheme.Items.AddRange(new object[]
        {
            L.T("Авто (как в Windows)", "Auto (follow Windows)", "自动（跟随 Windows）"),
            L.T("Светлая", "Light", "浅色"),
            L.T("Тёмная", "Dark", "深色")
        });
        cmbTheme.Width = ThemePalette.MeasureComboWidth(cmbTheme, form, 220);
        cmbTheme.SelectedIndex = Math.Clamp((int)ThemePalette.Mode, 0, 2);
        themeRow.Controls.AddRange([
            new Label { Text = L.T("Тема:", "Theme:", "主题："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbTheme
        ]);

        var styleRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = new Padding(0)
        };
        var cmbStyle = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        var stylePresets = Enum.GetValues<AppStylePreset>();
        foreach (var sp in stylePresets)
            cmbStyle.Items.Add(ThemePalette.GetStylePresetLabel(sp));
        cmbStyle.Width = ThemePalette.MeasureComboWidth(cmbStyle, form, 220);
        cmbStyle.SelectedIndex = Math.Max(0, Array.IndexOf(stylePresets, HardwareSettings.ExperimentalAppStylePreset));
        styleRow.Controls.AddRange([
            new Label { Text = L.T("Цветовой стиль:", "Color style:", "配色风格："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbStyle
        ]);

        // --- Карточка 2: Значок в трее ---
        var iconRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = new Padding(0)
        };
        var cmbIcon = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 8, 0)
        };
        bool secretIconUnlocked = EasterEggForm.IsUnlockedForCurrentPuzzle();
        var iconStyles = TrayIconFactory.GetAvailableIconStyles(secretIconUnlocked);
        var effectiveIcon = TrayIconFactory.ResolveEffectiveIconStyle(HardwareSettings.ExperimentalTrayIconStyle, secretIconUnlocked);
        foreach (var ist in iconStyles)
            cmbIcon.Items.Add(TrayIconFactory.GetIconStyleLabel(ist));
        cmbIcon.Width = ThemePalette.MeasureComboWidth(cmbIcon, form, 210);
        cmbIcon.SelectedIndex = Math.Max(0, Array.IndexOf(iconStyles, effectiveIcon));

        int prevPx = ThemePalette.Scale(form, 24);
        var picIconNormal = new PictureBox
        {
            Size = new Size(prevPx, prevPx),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = ThemePalette.ScalePadding(form, 2, 1, 2, 0)
        };
        var picIconPerf = new PictureBox
        {
            Size = new Size(prevPx, prevPx),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = ThemePalette.ScalePadding(form, 2, 1, 0, 0)
        };
        void RefreshIconPreviews(TrayIconStyle st)
        {
            if (form.IsDisposed || form.Disposing || picIconNormal.IsDisposed || picIconPerf.IsDisposed)
                return;
            var oldN = picIconNormal.Image;
            var oldP = picIconPerf.Image;
            picIconNormal.Image = TrayIconFactory.CreatePreviewBitmap(st, performanceMode: false, size: prevPx);
            picIconPerf.Image = TrayIconFactory.CreatePreviewBitmap(st, performanceMode: true, size: prevPx);
            oldN?.Dispose();
            oldP?.Dispose();
        }
        RefreshIconPreviews(effectiveIcon);
        picIconNormal.Disposed += (_, _) => { picIconNormal.Image?.Dispose(); picIconNormal.Image = null; };
        picIconPerf.Disposed += (_, _) => { picIconPerf.Image?.Dispose(); picIconPerf.Image = null; };
        tip.SetToolTip(picIconNormal, L.T("Обычный вид значка в трее", "Normal tray icon appearance", "普通模式托盘图标"));
        tip.SetToolTip(picIconPerf, L.T("Вид значка в производительном / HUNTER режиме", "Tray icon in Performance / HUNTER mode", "高性能 / HUNTER 模式托盘图标"));

        iconRow.Controls.AddRange([
            new Label { Text = L.T("Значок:", "Icon:", "图标："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbIcon,
            picIconNormal,
            new Label { Text = "→", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 2, 5, 2, 0) },
            picIconPerf
        ]);

        // --- Карточка 3: Меню трея (ПКМ) ---
        bool safeMode = SafeModeService.IsSafeMode;
        bool isCompactActive = HardwareSettings.ExperimentalStyledTrayMenuEnabled && !safeMode;

        var trayMenuRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var cmbTrayMenu = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Enabled = !safeMode,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        cmbTrayMenu.Items.AddRange(new object[]
        {
            L.T("Компактное (в стиле Пульта)", "Compact (Control Deck style)", "紧凑风格（控制台样式）"),
            L.T("Классическое системное (Win32)", "Classic system menu (Win32)", "经典系统菜单 (Win32)")
        });
        cmbTrayMenu.Width = ThemePalette.MeasureComboWidth(cmbTrayMenu, form, 230);
        cmbTrayMenu.SelectedIndex = isCompactActive ? 0 : 1;
        trayMenuRow.Controls.AddRange([
            new Label { Text = L.T("Стиль меню:", "Menu style:", "菜单风格："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbTrayMenu
        ]);

        var cbTrayTicker = new CheckBox
        {
            Text = L.T("Живая бегущая строка событий и подсказок в шапке", "Live scrolling status & tips ticker in header", "菜单顶部显示实时状态与建议滚动条"),
            Checked = HardwareSettings.ExperimentalStyledTrayTickerEnabled,
            Enabled = isCompactActive,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };

        string BuildHeaderBtnText() => L.T(
            $"📌 Значки шапки компактного меню ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...",
            $"📌 Compact header icons ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...",
            $"📌 顶部快捷图标 ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...");

        var btnQuickHeader = new Button
        {
            Text = BuildHeaderBtnText(),
            Font = ThemePalette.SmallFont,
            Enabled = isCompactActive,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = new Padding(0)
        };
        tip.SetToolTip(btnQuickHeader, L.T(
            "Настроить до 6 быстрых значков и их порядок в верхней шапке компактного меню трея.",
            "Configure up to 6 quick header icons and their order for the compact styled tray menu.",
            "配置紧凑托盘菜单顶部最多 6 个快捷图标及显示顺序。"));

        var trayMenuControls = new List<Control> { trayMenuRow, cbTrayTicker, btnQuickHeader };
        if (safeMode)
        {
            trayMenuControls.Add(new Label
            {
                Text = L.T(
                    "Запущен Безопасный режим: используется классическое системное меню Win32.",
                    "Safe Mode active: using Classic Win32 tray menu.",
                    "当前处于安全模式：强制使用经典 Win32 托盘菜单。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerMaxW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
            });
        }

        // --- Нижняя панель кнопок ---
        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0),
            DialogResult = DialogResult.OK
        };
        var btnResetDefaults = new Button
        {
            Text = L.T("↺ По умолчанию", "↺ Defaults", "↺ 恢复默认"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = new Padding(0)
        };
        tip.SetToolTip(btnResetDefaults, L.T(
            "Вернуть тему «Авто», стандартные цвета и значок «M», а также компактное меню трея в стиле Пульта.",
            "Reset theme to Auto, classic colors & \"M\" icon, and compact Control Deck tray menu.",
            "恢复主题为自动、经典配色与默认图标 M，并启用控制台风格紧凑托盘菜单。"));
        footer.Controls.AddRange([btnClose, btnResetDefaults]);

        bool syncingUi = false;
        cmbTheme.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || cmbTheme.SelectedIndex < 0)
                return;
            ThemePalette.Mode = (AppThemeMode)Math.Clamp(cmbTheme.SelectedIndex, 0, 2);
            ThemePalette.Apply(form);
            onThemeOrStyleChanged?.Invoke();
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
            onUpdateTrayIcon?.Invoke();
        };
        cmbStyle.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || cmbStyle.SelectedIndex < 0 || cmbStyle.SelectedIndex >= stylePresets.Length)
                return;
            HardwareSettings.ExperimentalAppStylePreset = stylePresets[cmbStyle.SelectedIndex];
            ThemePalette.Apply(form);
            onThemeOrStyleChanged?.Invoke();
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
            onUpdateTrayIcon?.Invoke();
        };
        cmbIcon.SelectedIndexChanged += (_, _) =>
        {
            if (form.IsDisposed || form.Disposing || cmbIcon.SelectedIndex < 0 || cmbIcon.SelectedIndex >= iconStyles.Length)
                return;
            var chosen = iconStyles[cmbIcon.SelectedIndex];
            RefreshIconPreviews(chosen);
            if (syncingUi)
                return;
            HardwareSettings.ExperimentalTrayIconStyle = chosen;
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
            onUpdateTrayIcon?.Invoke();
        };
        cmbTrayMenu.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || safeMode)
                return;
            bool compact = cmbTrayMenu.SelectedIndex == 0;
            HardwareSettings.ExperimentalStyledTrayMenuEnabled = compact;
            cbTrayTicker.Enabled = compact;
            btnQuickHeader.Enabled = compact;
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        cbTrayTicker.CheckedChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing)
                return;
            HardwareSettings.ExperimentalStyledTrayTickerEnabled = cbTrayTicker.Checked;
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        btnQuickHeader.Click += (_, _) =>
        {
            TrayMenuVisibility.ShowQuickHeaderDialog(form, () =>
            {
                if (!btnQuickHeader.IsDisposed)
                    btnQuickHeader.Text = BuildHeaderBtnText();
            });
        };
        btnResetDefaults.Click += (_, _) =>
        {
            if (form.IsDisposed || form.Disposing)
                return;
            syncingUi = true;
            try
            {
                ThemePalette.Mode = AppThemeMode.Auto;
                HardwareSettings.ExperimentalAppStylePreset = AppStylePreset.Classic;
                HardwareSettings.ExperimentalTrayIconStyle = TrayIconStyle.ClassicM;
                HardwareSettings.ExperimentalStyledTrayMenuEnabled = true;
                HardwareSettings.ExperimentalStyledTrayTickerEnabled = true;

                cmbTheme.SelectedIndex = 0;
                cmbStyle.SelectedIndex = 0;
                cmbIcon.SelectedIndex = 0;
                if (!safeMode)
                {
                    cmbTrayMenu.SelectedIndex = 0;
                    cbTrayTicker.Checked = true;
                    cbTrayTicker.Enabled = true;
                    btnQuickHeader.Enabled = true;
                }
                RefreshIconPreviews(TrayIconStyle.ClassicM);
            }
            finally
            {
                syncingUi = false;
            }
            ThemePalette.Apply(form);
            onThemeOrStyleChanged?.Invoke();
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
            onUpdateTrayIcon?.Invoke();
            notify?.Invoke(L.T(
                "Настройки оформления сброшены к параметрам по умолчанию.",
                "Appearance & tray settings reset to defaults.",
                "外观与托盘菜单设置已恢复默认值。"));
        };

        root.Controls.Add(MakeCard(L.T("Тема и цветовой стиль", "Theme & Color Style", "主题与配色风格"), themeRow, styleRow), 0, 0);
        root.Controls.Add(MakeCard(L.T("Значок в трее", "Tray Icon", "托盘图标"), iconRow), 0, 1);
        root.Controls.Add(MakeCard(L.T("Меню трея (ПКМ)", "Tray Menu (Right-Click)", "托盘右键菜单"), [.. trayMenuControls]), 0, 2);
        root.Controls.Add(footer, 0, 3);

        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        return form;
    }
}
