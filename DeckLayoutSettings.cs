using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Конструктор первой вкладки «Пульт»: позволяет пользователю включать и отключать
/// отдельные карточки и блоки на главной вкладке пульта, сохраняя выбор в HKCU\Software\MagicTray.
/// </summary>
internal static class DeckLayoutSettings
{
    internal readonly record struct DeckSectionDef(
        string Id,
        string Ru,
        string En,
        string Zh);

    internal static readonly DeckSectionDef[] Sections =
    [
        new("deck_profiles", "Профили настроек (5 слотов)", "Session profiles (5 slots)", "会话配置方案（5 个槽位）"),
        new("deck_bios_power", "Режимы питания BIOS (Умный / Произв. / HUNTER)", "BIOS power modes (Smart / Perf / HUNTER)", "BIOS 性能模式（智能 / 高性能 / 狂暴）"),
        new("deck_dgpu", "Дискретная видеокарта NVIDIA (dGPU)", "NVIDIA discrete GPU (dGPU)", "NVIDIA 独立显卡 (dGPU)"),
        new("deck_refresh_rate", "Частота обновления экрана (Гц)", "Display refresh rate (Hz)", "屏幕刷新率 (Hz)"),
        new("deck_battery", "Ограничение заряда батареи (70 / 90 / 95 / 100%)", "Battery charge limit (70 / 90 / 95 / 100%)", "电池充电上限 (70 / 90 / 95 / 100%)"),
        new("deck_keyboard", "Подсветка клавиатуры и авто ALS", "Keyboard backlight & Auto ALS", "键盘背光与光感控制")
    ];

    internal static HashSet<string> ParseHiddenSet(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    internal static string? SerializeHiddenSet(IEnumerable<string> hiddenIds)
    {
        var clean = hiddenIds
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return clean.Length == 0 ? null : string.Join(';', clean);
    }

    internal static bool IsVisible(string sectionId)
        => !ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw).Contains(sectionId);

    internal static void SetVisible(string sectionId, bool visible)
    {
        var hidden = ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw);
        if (visible)
            hidden.Remove(sectionId);
        else
            hidden.Add(sectionId);
        HardwareSettings.DeckHiddenSectionsRaw = SerializeHiddenSet(hidden);
    }

    internal static IReadOnlyList<string> ParseActionList(string? raw)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return list;

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (seen.Add(part))
                list.Add(part);
        }
        return list;
    }

    internal static string? SerializeActionList(IEnumerable<string> actionIds)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in actionIds)
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            string trimmed = id.Trim();
            if (seen.Add(trimmed))
                list.Add(trimmed);
        }
        return list.Count == 0 ? null : string.Join(';', list);
    }

    internal static bool IsExperimentalAction(string? actionId)
        => !string.IsNullOrWhiteSpace(actionId)
           && (actionId.StartsWith("exp_", StringComparison.OrdinalIgnoreCase)
               || string.Equals(actionId, "fan_dust_clean", StringComparison.OrdinalIgnoreCase)
               || string.Equals(actionId, "office_license_fix", StringComparison.OrdinalIgnoreCase));

    internal static string FormatDeckActionLabel(CustomHotkeyManager.ActionDef action)
    {
        if (!IsExperimentalAction(action.Id) || action.Label.Contains("⚠", StringComparison.Ordinal))
            return action.Label;

        return L.T($"[⚠ Эксперим.] {action.Label}", $"[⚠ Exp.] {action.Label}", $"[⚠ 实验性] {action.Label}");
    }

    internal static IReadOnlyList<CustomHotkeyManager.ActionDef> GetAvailableDeckActions()
        => CustomHotkeyManager.BuildLocalizedActions()
            .Where(a => !string.Equals(a.Id, "open_dashboard", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(a.Id, "open_url", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(a.Id, "run_exe", StringComparison.OrdinalIgnoreCase))
            .Select(a => a with { Label = FormatDeckActionLabel(a) })
            .ToArray();

    internal static IReadOnlyList<string> GetPinnedActionIds()
        => ParseActionList(HardwareSettings.DeckPinnedActionsRaw);

    internal static void SetPinnedActions(IEnumerable<string> actionIds)
        => HardwareSettings.DeckPinnedActionsRaw = SerializeActionList(actionIds);

    internal static IReadOnlyList<CustomHotkeyManager.ActionDef> GetPinnedActions()
    {
        var ids = GetPinnedActionIds();
        if (ids.Count == 0)
            return [];

        var byId = GetAvailableDeckActions().ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<CustomHotkeyManager.ActionDef>();
        foreach (string id in ids)
        {
            if (byId.TryGetValue(id, out var def))
                result.Add(def);
        }
        return result;
    }

    internal static Form BuildConstructorFormForTest()
        => CreateConstructorDialogCore(onSaved: null);

    internal static void ShowConstructorDialog(IWin32Window? owner, Action? onSaved = null)
    {
        using var form = CreateConstructorDialogCore(onSaved);
        if (owner is not null)
            form.ShowDialog(owner);
        else
            form.ShowDialog();
    }

    private sealed class ActionListEntry(string id, string label)
    {
        public string Id { get; } = id;
        public override string ToString() => label;
    }

    private static Form CreateConstructorDialogCore(Action? onSaved)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Конструктор пульта", "MagicTray — Control Deck Constructor", "MagicTray — 控制台布局设置"),
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);
        form.ClientSize = ThemePalette.ScaleSize(form, 520, 560);
        form.MinimumSize = ThemePalette.ScaleSize(form, 440, 420);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblDesc = new Label
        {
            Text = L.T(
                "Настройте главные карточки и добавьте любые быстрые функции программы на первую вкладку «Пульт».\nИзменения сохраняются автоматически.",
                "Choose main cards and pin any extra app functions directly onto the first \"Deck\" tab.\nChanges are saved automatically.",
                "自定义首页“控制台”显示的主板块，并可把程序内的任意功能添加为快捷按钮。\n所有更改会自动保存。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var scrollBody = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0)
        };

        var bodyFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        var lblCore = new Label
        {
            Text = L.T("Основные карточки пульта:", "Main Deck cards:", "首页控制台主卡片："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 4)
        };
        bodyFlow.Controls.Add(lblCore);

        var listFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var hiddenNow = ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw);
        var checks = new List<(string Id, CheckBox Box)>();
        foreach (var sec in Sections)
        {
            var cb = new CheckBox
            {
                Text = L.T(sec.Ru, sec.En, sec.Zh),
                Checked = !hiddenNow.Contains(sec.Id),
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 2, 2, 2, 2)
            };
            checks.Add((sec.Id, cb));
            listFlow.Controls.Add(cb);
        }
        bodyFlow.Controls.Add(listFlow);

        var lblExtraHeader = new Label
        {
            Text = L.T(
                "Дополнительные функции в блок «Быстрые функции» на пульте:",
                "Extra functions to pin into \"Pinned Actions\" on the Deck:",
                "添加到控制台“快捷功能”板块的额外功能："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 460), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 4)
        };
        bodyFlow.Controls.Add(lblExtraHeader);

        int listWidth = ThemePalette.Scale(form, 455);
        var txtSearch = new TextBox
        {
            PlaceholderText = L.T("Поиск функции (камера, сон, звук, диспетчер…)", "Filter functions (camera, sleep, sound, device…)", "搜索功能（摄像头、睡眠、声音、设备…）"),
            Width = listWidth,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        bodyFlow.Controls.Add(txtSearch);

        var lblSelectedCount = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        bodyFlow.Controls.Add(lblSelectedCount);

        var clbActions = new CheckedListBox
        {
            CheckOnClick = true,
            IntegralHeight = false,
            Width = listWidth,
            Height = ThemePalette.Scale(form, 180),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        bodyFlow.Controls.Add(clbActions);

        var lblExpWarning = new Label
        {
            Text = L.T(
                "⚠ Пункты с пометкой [⚠ Эксперим.] изменяют экспериментальные настройки с повышенным риском — используйте с осторожностью.",
                "⚠ Items marked [⚠ Exp.] trigger experimental settings with hardware/OS caveats — pin and use with caution.",
                "⚠ 带有 [⚠ 实验性] 标记的选项涉及实验性功能与软硬件风险，添加至控制台后请谨慎使用。"),
            Font = ThemePalette.SmallFont,
            Tag = "warning",
            AutoSize = true,
            MaximumSize = new Size(listWidth, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        bodyFlow.Controls.Add(lblExpWarning);

        var availableActions = GetAvailableDeckActions();
        var pinnedOrder = GetPinnedActionIds().ToList();
        bool syncingChecklist = false;

        void UpdateCountLabel()
        {
            int count = pinnedOrder.Count(id => availableActions.Any(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)));
            lblSelectedCount.Text = L.T(
                $"Добавлено на пульт: {count} из {availableActions.Count}",
                $"Pinned to Deck: {count} of {availableActions.Count}",
                $"已添加到控制台：{count}/{availableActions.Count}");
        }

        void PopulateChecklist(string filterText)
        {
            syncingChecklist = true;
            clbActions.BeginUpdate();
            try
            {
                clbActions.Items.Clear();
                string needle = filterText.Trim();
                foreach (var act in availableActions)
                {
                    if (!string.IsNullOrEmpty(needle)
                        && !act.Label.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !act.Id.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    bool isChecked = pinnedOrder.Any(id => string.Equals(id, act.Id, StringComparison.OrdinalIgnoreCase));
                    clbActions.Items.Add(new ActionListEntry(act.Id, act.Label), isChecked);
                }
            }
            finally
            {
                clbActions.EndUpdate();
                syncingChecklist = false;
            }
            UpdateCountLabel();
        }

        clbActions.ItemCheck += (_, e) =>
        {
            if (syncingChecklist)
                return;
            if (e.Index < 0 || e.Index >= clbActions.Items.Count)
                return;
            if (clbActions.Items[e.Index] is not ActionListEntry item)
                return;

            bool willBeChecked = e.NewValue == CheckState.Checked;
            pinnedOrder.RemoveAll(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (willBeChecked)
                pinnedOrder.Add(item.Id);

            SetPinnedActions(pinnedOrder);
            UpdateCountLabel();
            onSaved?.Invoke();
        };

        txtSearch.TextChanged += (_, _) => PopulateChecklist(txtSearch.Text);
        PopulateChecklist(string.Empty);

        scrollBody.Controls.Add(bodyFlow);

        var btnFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };

        var btnClose = new Button
        {
            Text = L.T("Готово", "Done", "完成"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            DialogResult = DialogResult.OK
        };

        var btnReset = new Button
        {
            Text = L.T("Сбросить по умолчанию", "Reset defaults", "恢复默认"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0)
        };
        btnReset.Click += (_, _) =>
        {
            foreach (var (_, cb) in checks)
                cb.Checked = true;
            HardwareSettings.DeckHiddenSectionsRaw = null;
            pinnedOrder.Clear();
            SetPinnedActions(pinnedOrder);
            PopulateChecklist(txtSearch.Text);
            onSaved?.Invoke();
        };

        foreach (var (id, cb) in checks)
        {
            string capturedId = id;
            cb.CheckedChanged += (_, _) =>
            {
                SetVisible(capturedId, cb.Checked);
                onSaved?.Invoke();
            };
        }

        btnFlow.Controls.Add(btnClose);
        btnFlow.Controls.Add(btnReset);

        root.Controls.Add(lblDesc, 0, 0);
        root.Controls.Add(scrollBody, 0, 1);
        root.Controls.Add(btnFlow, 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        return form;
    }
}
