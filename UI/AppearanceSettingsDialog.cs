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
    private static Form? _activePopup;

    internal static bool ShouldCloseOnDeactivate(
        bool childDialogOpen,
        bool anyDropdownOpen,
        long openedTickMs,
        long nowTickMs)
    {
        if (childDialogOpen || anyDropdownOpen)
            return false;
        return (nowTickMs - openedTickMs) >= 150;
    }

    internal static Form BuildDialogForTest(bool? includeAllStylesForTest = null)
        => CreateDialogCore(onUpdateTrayIcon: null, notify: null, onThemeOrStyleChanged: null, includeAllStylesForTest: includeAllStylesForTest, out _);

    internal static void ShowPopup(
        Form? ownerDeck,
        Action? onUpdateTrayIcon = null,
        Action<string>? notify = null,
        Action? onThemeOrStyleChanged = null,
        Action? onClosed = null)
    {
        if (_activePopup is { IsDisposed: false, Disposing: false } existing)
        {
            existing.Activate();
            return;
        }

        var form = CreateDialogCore(onUpdateTrayIcon, notify, onThemeOrStyleChanged, includeAllStylesForTest: null, out var isChildOrDropdownOpen);
        _activePopup = form;

        if (ownerDeck is { IsDisposed: false, Visible: true })
        {
            form.StartPosition = FormStartPosition.Manual;
            var ownerBounds = ownerDeck.Bounds;
            int x = ownerBounds.Left + (ownerBounds.Width - form.Width) / 2;
            int y = ownerBounds.Top + (ownerBounds.Height - form.Height) / 2;
            form.Location = new Point(x, y);
        }
        else
        {
            form.StartPosition = FormStartPosition.CenterScreen;
        }

        long openedTickMs = 0;
        form.Shown += (_, _) =>
        {
            openedTickMs = Environment.TickCount64;
            ThemePalette.ClampFormToWorkingArea(form);
            form.Activate();
        };
        form.Deactivate += (_, _) =>
        {
            if (form.IsDisposed || form.Disposing)
                return;
            if (!ShouldCloseOnDeactivate(isChildOrDropdownOpen().ChildOpen, isChildOrDropdownOpen().DropdownOpen, openedTickMs, Environment.TickCount64))
                return;
            try
            {
                form.BeginInvoke(() =>
                {
                    if (!form.IsDisposed && !form.Disposing && !form.Focused && !isChildOrDropdownOpen().ChildOpen && !isChildOrDropdownOpen().DropdownOpen)
                        form.Close();
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        };
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_activePopup, form))
                _activePopup = null;
            form.Dispose();
            onClosed?.Invoke();
            ProcessEfficiency.TrimWorkingSet();
        };

        form.Show();
        form.Activate();
    }

    internal static void ShowModal(
        IWin32Window? owner,
        Action? onUpdateTrayIcon = null,
        Action<string>? notify = null,
        Action? onThemeOrStyleChanged = null)
    {
        using var form = CreateDialogCore(onUpdateTrayIcon, notify, onThemeOrStyleChanged, includeAllStylesForTest: null, out _);
        _ = ThemePalette.ShowDialogSafe(form, owner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateDialogCore(
        Action? onUpdateTrayIcon,
        Action<string>? notify,
        Action? onThemeOrStyleChanged,
        bool? includeAllStylesForTest,
        out Func<(bool ChildOpen, bool DropdownOpen)> getGuardState)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Оформление и трей", "MagicTray — Appearance & Tray", "MagicTray — 外观与托盘"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        bool childDialogOpen = false;
        form.SuspendLayout();
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var tip = new ThemePalette.WrappedToolTip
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

        var cardMaxWidthLabels = new List<Label>();
        var cardPanels = new List<Panel>();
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
            cardPanels.Add(card);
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
                var lblTitle = new Label
                {
                    Text = title,
                    Font = ThemePalette.BoldFont,
                    Tag = "accent",
                    AutoSize = true,
                    MaximumSize = new Size(cardInnerMaxW, 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
                };
                cardMaxWidthLabels.Add(lblTitle);
                flow.Controls.Add(lblTitle);
                foreach (var c in controls)
                    flow.Controls.Add(c);
                card.Controls.Add(flow);
            }
            finally
            {
                flow.ResumeLayout(false);
                card.ResumeLayout(false);
            }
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
        bool secretIconUnlocked = includeAllStylesForTest ?? EasterEggForm.IsUnlockedForCurrentPuzzle();
        var iconStyles = TrayIconFactory.GetAvailableIconStyles(secretIconUnlocked);
        var effectiveIcon = TrayIconFactory.ResolveEffectiveIconStyle(HardwareSettings.ExperimentalTrayIconStyle, secretIconUnlocked);
        foreach (var ist in iconStyles)
            cmbIcon.Items.Add(TrayIconFactory.GetIconStyleLabel(ist));
        cmbIcon.Width = ThemePalette.MeasureComboWidth(cmbIcon, form, 210);
        cmbIcon.SelectedIndex = Math.Max(0, Array.IndexOf(iconStyles, effectiveIcon));

        int prevPx = ThemePalette.Scale(form, 24);
        int arrowSlotW = Math.Max(
            ThemePalette.Scale(form, 12),
            new[] { "·", "⇄", "→" }
                .Max(sym => TextRenderer.MeasureText(sym, ThemePalette.BaseFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width)
            + ThemePalette.Scale(form, 4));
        var swatchMargin = ThemePalette.ScalePadding(form, 1, 1, 1, 0);
        var picIconQuiet = new PictureBox
        {
            Size = new Size(prevPx, prevPx),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = swatchMargin,
            Visible = false
        };
        var lblArrowQuiet = new Label
        {
            Text = "·",
            AutoSize = false,
            Size = new Size(arrowSlotW, prevPx),
            TextAlign = ContentAlignment.MiddleCenter,
            Tag = "muted",
            Margin = new Padding(0),
            Visible = false
        };
        var picIconNormal = new PictureBox
        {
            Size = new Size(prevPx, prevPx),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = swatchMargin
        };
        var lblArrowMain = new Label
        {
            Text = "→",
            AutoSize = false,
            Size = new Size(arrowSlotW, prevPx),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0)
        };
        var picIconPerf = new PictureBox
        {
            Size = new Size(prevPx, prevPx),
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = swatchMargin
        };
        string legendText = L.T("Эко · Умный · Произв.", "Eco · Smart · Perf.", "省电 · 智能 · 性能");
        var legendMeasured = TextRenderer.MeasureText(
            legendText,
            ThemePalette.SmallFont,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine);
        var legendMargin = ThemePalette.ScalePadding(form, 0, 2, 0, 0);
        int swatchRowW = (prevPx + swatchMargin.Horizontal) * 3 + arrowSlotW * 2 + ThemePalette.Scale(form, 4);
        int swatchRowH = prevPx + swatchMargin.Vertical + ThemePalette.Scale(form, 1);
        int legendW = legendMeasured.Width + ThemePalette.Scale(form, 8);
        int legendH = Math.Max(ThemePalette.Scale(form, 14), legendMeasured.Height + ThemePalette.Scale(form, 2));
        int previewBoxW = Math.Max(swatchRowW, legendW);
        var lblIconLegend = new Label
        {
            AutoSize = false,
            Size = new Size(previewBoxW, legendH),
            TextAlign = ContentAlignment.TopLeft,
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            Text = legendText,
            Margin = legendMargin,
            Visible = false
        };
        var iconSwatchRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = false,
            Size = new Size(previewBoxW, swatchRowH),
            Margin = new Padding(0)
        };
        iconSwatchRow.Controls.AddRange([picIconQuiet, lblArrowQuiet, picIconNormal, lblArrowMain, picIconPerf]);
        var iconPreviewGroup = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            Size = new Size(previewBoxW, swatchRowH + legendMargin.Vertical + legendH),
            Margin = ThemePalette.ScalePadding(form, 4, 0, 0, 0)
        };
        iconPreviewGroup.Controls.AddRange([iconSwatchRow, lblIconLegend]);
        static void ReplacePictureImage(PictureBox pb, Image? next)
        {
            var old = pb.Image;
            pb.Image = next;
            if (!ReferenceEquals(old, next))
                old?.Dispose();
        }

        void RefreshIconPreviews(TrayIconStyle st)
        {
            if (form.IsDisposed || form.Disposing || picIconQuiet.IsDisposed || picIconNormal.IsDisposed || picIconPerf.IsDisposed)
                return;

            bool showThree = st == TrayIconStyle.ClassicM;
            Bitmap? newQ = null;
            Bitmap newN;
            Bitmap newP;

            if (st == TrayIconStyle.MonochromeM)
            {
                newN = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Smart, size: prevPx, darkOverride: true);
                newP = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Smart, size: prevPx, darkOverride: false);
                lblArrowMain.Text = "⇄";
                tip.SetToolTip(picIconNormal, L.T("Вид значка на тёмной панели задач Windows 11", "Icon appearance on dark Windows 11 taskbar", "深色任务栏图标样式"));
                tip.SetToolTip(picIconPerf, L.T("Вид значка на светлой панели задач (автоинверсия)", "Icon appearance on light taskbar (auto-inverted)", "浅色任务栏图标样式（自动反色）"));
            }
            else if (showThree)
            {
                newQ = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Quiet, size: prevPx);
                newN = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Smart, size: prevPx);
                newP = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Performance, size: prevPx);
                lblArrowMain.Text = "·";
                tip.SetToolTip(picIconQuiet, L.T("Эко / Тихий — активна автоэкономия батареи", "Eco / Quiet — auto battery saver active", "省电 / 安静 — 自动省电启用"));
                tip.SetToolTip(picIconNormal, L.T("Умный / Сбалансированный режим", "Smart / Balanced mode", "智能 / 平衡模式"));
                tip.SetToolTip(picIconPerf, L.T("Производительный / HUNTER режим", "Performance / HUNTER mode", "高性能 / HUNTER 模式"));
            }
            else
            {
                newN = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Smart, size: prevPx);
                newP = TrayIconFactory.CreatePreviewBitmap(st, TrayIconPowerVisualState.Performance, size: prevPx);
                lblArrowMain.Text = "→";
                tip.SetToolTip(picIconNormal, L.T("Обычный вид значка в трее", "Normal tray icon appearance", "普通模式托盘图标"));
                tip.SetToolTip(picIconPerf, L.T("Вид значка в производительном / HUNTER режиме", "Tray icon in Performance / HUNTER mode", "高性能 / HUNTER 模式托盘图标"));
            }

            // Assign fresh bitmaps (or null) BEFORE toggling Visible and BEFORE disposing old images.
            // Fixed-size preview containers prevent dialog resize/jitter when toggling 2- vs 3-icon styles.
            iconSwatchRow.SuspendLayout();
            try
            {
                ReplacePictureImage(picIconQuiet, newQ);
                ReplacePictureImage(picIconNormal, newN);
                ReplacePictureImage(picIconPerf, newP);
                picIconQuiet.Visible = showThree;
                lblArrowQuiet.Visible = showThree;
                lblIconLegend.Visible = showThree;
            }
            finally
            {
                iconSwatchRow.ResumeLayout(true);
            }
        }
        RefreshIconPreviews(effectiveIcon);
        picIconQuiet.Disposed += (_, _) => ReplacePictureImage(picIconQuiet, null);
        picIconNormal.Disposed += (_, _) => ReplacePictureImage(picIconNormal, null);
        picIconPerf.Disposed += (_, _) => ReplacePictureImage(picIconPerf, null);
        form.FormClosed += (_, _) =>
        {
            ReplacePictureImage(picIconQuiet, null);
            ReplacePictureImage(picIconNormal, null);
            ReplacePictureImage(picIconPerf, null);
        };

        iconRow.Controls.AddRange([
            new Label { Text = L.T("Значок:", "Icon:", "图标："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbIcon,
            iconPreviewGroup
        ]);

        // --- Карточка 3: Меню трея (ПКМ) и индикаторы ---
        HardwareSettings.TrayHeaderMode[] headerModes =
        [
            HardwareSettings.TrayHeaderMode.IconsAndPillsToggle,
            HardwareSettings.TrayHeaderMode.IconsOnly,
            HardwareSettings.TrayHeaderMode.PillsOnly,
            HardwareSettings.TrayHeaderMode.Hidden
        ];
        var headerModeRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var cmbHeaderMode = new ComboBox
        {
            Name = "cmbTrayHeaderMode",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        cmbHeaderMode.Items.AddRange(new object[]
        {
            L.T("Значки + пилюли (● N)", "Icons + pills (● N)", "图标 + 状态胶囊 (● N)"),
            L.T("Только значки", "Icons only", "仅快捷图标"),
            L.T("Только пилюли режимов", "Active pills only", "仅活跃状态胶囊"),
            L.T("Скрыть шапку", "Hide header", "隐藏顶部栏")
        });
        cmbHeaderMode.Width = ThemePalette.MeasureComboWidth(cmbHeaderMode, form, 200);
        int curHeaderModeIdx = Array.IndexOf(headerModes, HardwareSettings.HeaderMode);
        cmbHeaderMode.SelectedIndex = curHeaderModeIdx >= 0 ? curHeaderModeIdx : 0;
        tip.SetToolTip(cmbHeaderMode, L.T(
            "«Значки + пилюли (● N)» сохраняет 5 быстрых значков и при активных режимах показывает справа счётчик ● N (клик переключает ряд на пилюли). «Только пилюли» схлопывается, когда всё спокойно.",
            "\"Icons + pills (● N)\" keeps quick icons and shows a ● N counter when modes are active (click swaps the row to pills). \"Active pills only\" collapses when idle.",
            "“图标 + 状态胶囊 (● N)”保留快捷图标并在有活跃模式时显示 ● N 计数（点击可在同一行切换）。“仅活跃状态胶囊”在空闲时自动收起。"));
        headerModeRow.Controls.AddRange([
            new Label { Text = L.T("Шапка компактного меню:", "Compact menu header:", "托盘菜单顶部栏："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbHeaderMode
        ]);

        var cbTrayTicker = new CheckBox
        {
            Text = L.T("Умная строка событий и подсказок под шапкой", "Smart event & tips bar under header", "顶部栏下方显示智能事件与提示条"),
            Checked = HardwareSettings.ExperimentalStyledTrayTickerEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 6)
        };
        tip.SetToolTip(cbTrayTicker, L.T(
            "Компактная строка без бегущей прокрутки: важное закрепляется первым, переключение кнопками ‹ › или колесом мыши, кнопка × скрывает совет.",
            "Compact non-scrolling bar: critical notices pin first, switch with ‹ › or mouse wheel, × hides or snoozes tips.",
            "紧凑静态提示条（无滚动）：关键提醒置顶，可用 ‹ › 或滚轮切换，点 × 可隐藏或延后。"));

        string BuildHeaderBtnText() => L.T(
            $"📌 Значки шапки компактного меню ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...",
            $"📌 Compact header icons ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...",
            $"📌 顶部快捷图标 ({TrayMenuVisibility.GetQuickHeaderIds().Count}/{TrayMenuVisibility.MaxQuickHeaderIcons})...");

        var btnQuickHeader = new Button
        {
            Text = BuildHeaderBtnText(),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = new Padding(0)
        };
        tip.SetToolTip(btnQuickHeader, L.T(
            "Настроить до 6 быстрых значков и их порядок в верхней шапке компактного меню трея.",
            "Configure up to 6 quick header icons and their order for the compact styled tray menu.",
            "配置紧凑托盘菜单顶部最多 6 个快捷图标及显示顺序。"));
        var lblQuickHeaderDisabledNote = new Label
        {
            Text = L.T(
                "Значки не показываются в выбранном режиме шапки.",
                "Icons are hidden in the selected header mode.",
                "当前顶部栏模式下不显示快捷图标。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerMaxW, 0),
            Margin = ThemePalette.ScalePadding(form, 2, 2, 0, 2)
        };
        void SyncQuickHeaderAvailability()
        {
            var mode = HardwareSettings.HeaderMode;
            bool usesIcons = mode is HardwareSettings.TrayHeaderMode.IconsAndPillsToggle or HardwareSettings.TrayHeaderMode.IconsOnly;
            btnQuickHeader.Enabled = usesIcons;
            lblQuickHeaderDisabledNote.Visible = !usesIcons;
        }
        SyncQuickHeaderAvailability();

        var cbAdminBadges = new CheckBox
        {
            Text = L.T(
                "Показывать значки прав администратора (щит)",
                "Show administrator privilege badges (shield)",
                "显示管理员权限盾牌标记"),
            Checked = HardwareSettings.ShowAdminBadges,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
        };
        tip.SetToolTip(cbAdminBadges, L.T(
            "Если MagicTray запущен без прав администратора и без фоновой задачи, показывает крошечный щит на кнопках Пульта и значок «A» в редакторах профилей и сценариев.",
            "When running unelevated without a helper task, displays a tiny shield on Control Deck buttons and an 'A' badge in profile and scenario editors.",
            "在未以管理员权限运行且无后台任务时，于控制台按钮右上角显示小盾牌，并在配置/场景编辑器中显示“A”标记。"));

        bool isElevatedOrTaskReady = ExtendedTools.IsAdmin() || PrivilegedHardware.AreTasksAvailable();
        var lblAdminBadgesNote = new Label
        {
            Text = L.T(
                "Сейчас щиты скрыты, так как права администратора или фоновая задача уже активны.",
                "Shields are currently hidden because administrator rights or the helper task are already active.",
                "当前已具备管理员权限或后台任务，因此盾牌标记暂不显示。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerMaxW, 0),
            Margin = ThemePalette.ScalePadding(form, 18, 2, 0, 2),
            Visible = cbAdminBadges.Checked && isElevatedOrTaskReady
        };

        var middleClickRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 2)
        };
        var cmbMiddleClick = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        TrayMiddleClickAction[] middleActions =
        [
            TrayMiddleClickAction.Off,
            TrayMiddleClickAction.ProfilePicker,
            TrayMiddleClickAction.ClipboardHistory,
            TrayMiddleClickAction.CircleSearch,
            TrayMiddleClickAction.AudioOutputCycle,
            TrayMiddleClickAction.ToggleKeepAwake,
            TrayMiddleClickAction.ScreenOff,
            TrayMiddleClickAction.CleaningMode,
            TrayMiddleClickAction.ToggleBatterySaver
        ];
        cmbMiddleClick.Items.AddRange(new object[]
        {
            L.T("Выкл", "Off", "关闭"),
            L.T("Быстрая панель профилей", "Quick profile strip", "快捷配置条"),
            L.T("История буфера обмена", "Clipboard history", "剪贴板历史"),
            L.T("«Обведи и найди»", "Circle to Search", "画圈搜索"),
            L.T("Цикл аудиовыходов", "Cycle audio outputs", "切换音频输出"),
            L.T("Не спать (1 ч)", "Keep awake (1 h)", "防休眠 (1 小时)"),
            L.T("Отключение экрана", "Turn off display", "关闭屏幕"),
            L.T("Режим протирки", "Cleaning mode", "清洁模式"),
            L.T("Экономия батареи (вкл/выкл)", "Battery saver (toggle)", "省电模式（开关）")
        });
        cmbMiddleClick.Width = ThemePalette.MeasureComboWidth(cmbMiddleClick, form, 200);
        int curMiddleIdx = Array.IndexOf(middleActions, HardwareSettings.TrayMiddleClickAction);
        cmbMiddleClick.SelectedIndex = curMiddleIdx >= 0 ? curMiddleIdx : 0;
        middleClickRow.Controls.AddRange([
            new Label { Text = L.T("Средний клик:", "Middle-click:", "中键点击："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbMiddleClick
        ]);

        var wheelRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 2)
        };
        var cmbWheel = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 0, 0)
        };
        TrayWheelAction[] wheelActions =
        [
            TrayWheelAction.Off,
            TrayWheelAction.Brightness,
            TrayWheelAction.Volume,
            TrayWheelAction.ReminderTimer
        ];
        cmbWheel.Items.AddRange(new object[]
        {
            L.T("Выкл", "Off", "关闭"),
            L.T("Яркость экрана", "Display brightness", "屏幕亮度"),
            L.T("Громкость звука", "System volume", "系统音量"),
            L.T("Таймер-напоминалка", "Reminder timer", "倒计时提醒")
        });
        cmbWheel.Width = ThemePalette.MeasureComboWidth(cmbWheel, form, 200);
        int curWheelIdx = Array.IndexOf(wheelActions, HardwareSettings.TrayWheelAction);
        cmbWheel.SelectedIndex = curWheelIdx >= 0 ? curWheelIdx : 0;
        tip.SetToolTip(cmbWheel, L.T(
            "Действие при прокрутке колеса мыши прямо над значком MagicTray в трее (по умолчанию выключено).",
            "Action when scrolling the mouse wheel directly over the MagicTray tray icon (disabled by default).",
            "将鼠标悬停在托盘图标上滚动滚轮时的操作（默认关闭）。"));
        wheelRow.Controls.AddRange([
            new Label { Text = L.T("Колесо на иконке:", "Icon mouse wheel:", "托盘图标滚轮："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) },
            cmbWheel
        ]);

        var trayMenuControls = new List<Control> { headerModeRow, cbTrayTicker, btnQuickHeader, lblQuickHeaderDisabledNote, cbAdminBadges, lblAdminBadgesNote, middleClickRow, wheelRow };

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
            "Вернуть тему «Авто», стандартные цвета, значок «M», шапку «Значки + пилюли», умную строку событий, 5 значков шапки, быструю панель профилей на средний клик и выключить колесо на иконке.",
            "Reset theme to Auto, classic colors, \"M\" icon, \"Icons + pills\" header, smart event bar, 5 default header icons, quick profile strip on middle-click, and icon mouse wheel Off.",
            "恢复主题为自动、经典配色、默认图标 M、“图标 + 状态胶囊”顶部栏、智能事件条、5 个默认快捷图标、中键快捷配置条并关闭滚轮操作。"));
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
        cmbHeaderMode.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || cmbHeaderMode.SelectedIndex < 0 || cmbHeaderMode.SelectedIndex >= headerModes.Length)
                return;
            HardwareSettings.HeaderMode = headerModes[cmbHeaderMode.SelectedIndex];
            SyncQuickHeaderAvailability();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        cbTrayTicker.CheckedChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing)
                return;
            HardwareSettings.ExperimentalStyledTrayTickerEnabled = cbTrayTicker.Checked;
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        cbAdminBadges.CheckedChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing)
                return;
            HardwareSettings.ShowAdminBadges = cbAdminBadges.Checked;
            lblAdminBadgesNote.Visible = cbAdminBadges.Checked && isElevatedOrTaskReady;
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
            AdminBadgePainter.RefreshAttachedShields();
            onThemeOrStyleChanged?.Invoke();
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        cmbMiddleClick.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || cmbMiddleClick.SelectedIndex < 0 || cmbMiddleClick.SelectedIndex >= middleActions.Length)
                return;
            HardwareSettings.TrayMiddleClickAction = middleActions[cmbMiddleClick.SelectedIndex];
        };
        cmbWheel.SelectedIndexChanged += (_, _) =>
        {
            if (syncingUi || form.IsDisposed || form.Disposing || cmbWheel.SelectedIndex < 0 || cmbWheel.SelectedIndex >= wheelActions.Length)
                return;
            HardwareSettings.TrayWheelAction = wheelActions[cmbWheel.SelectedIndex];
            ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
        };
        btnQuickHeader.Click += (_, _) =>
        {
            childDialogOpen = true;
            try
            {
                TrayMenuVisibility.ShowQuickHeaderDialog(form, () =>
                {
                    if (!btnQuickHeader.IsDisposed)
                        btnQuickHeader.Text = BuildHeaderBtnText();
                });
            }
            finally
            {
                childDialogOpen = false;
            }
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
                HardwareSettings.ExperimentalStyledTrayTickerEnabled = true;
                HardwareSettings.HeaderMode = HardwareSettings.TrayHeaderMode.IconsAndPillsToggle;
                HardwareSettings.ShowAdminBadges = false;
                HardwareSettings.TrayMiddleClickAction = TrayMiddleClickAction.ProfilePicker;
                HardwareSettings.TrayWheelAction = TrayWheelAction.Off;
                HardwareSettings.TrayQuickHeaderIds = null;
                btnQuickHeader.Text = BuildHeaderBtnText();

                cmbTheme.SelectedIndex = 0;
                cmbStyle.SelectedIndex = 0;
                cmbIcon.SelectedIndex = 0;
                cmbHeaderMode.SelectedIndex = 0;
                SyncQuickHeaderAvailability();
                cbAdminBadges.Checked = false;
                lblAdminBadgesNote.Visible = false;
                cmbMiddleClick.SelectedIndex = Array.IndexOf(middleActions, TrayMiddleClickAction.ProfilePicker);
                cmbWheel.SelectedIndex = Array.IndexOf(wheelActions, TrayWheelAction.Off);
                cbTrayTicker.Checked = true;
                RefreshIconPreviews(TrayIconStyle.ClassicM);
            }
            finally
            {
                syncingUi = false;
            }
            ThemePalette.Apply(form);
            AdminBadgePainter.RefreshAttachedShields();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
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
        btnClose.Click += (_, _) =>
        {
            if (!form.Modal && !form.IsDisposed && !form.Disposing)
                form.Close();
        };
        form.ResumeLayout(false);
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);

        form.DpiChanged += (_, _) =>
        {
            if (form.IsDisposed || form.Disposing)
                return;
            int scaledMaxW = ThemePalette.Scale(form, 460);
            form.Padding = ThemePalette.ScalePadding(form, 12);
            foreach (var cp in cardPanels)
            {
                if (!cp.IsDisposed)
                {
                    cp.Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 10);
                    cp.Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8);
                }
            }
            foreach (var lbl in cardMaxWidthLabels)
            {
                if (!lbl.IsDisposed)
                    lbl.MaximumSize = new Size(scaledMaxW, 0);
            }
            if (!lblQuickHeaderDisabledNote.IsDisposed)
                lblQuickHeaderDisabledNote.MaximumSize = new Size(scaledMaxW, 0);
            if (!lblAdminBadgesNote.IsDisposed)
                lblAdminBadgesNote.MaximumSize = new Size(scaledMaxW, 0);
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
        };

        getGuardState = () => (
            childDialogOpen,
            cmbTheme.DroppedDown || cmbStyle.DroppedDown || cmbIcon.DroppedDown || cmbHeaderMode.DroppedDown || cmbMiddleClick.DroppedDown || cmbWheel.DroppedDown);
        return form;
    }
}
