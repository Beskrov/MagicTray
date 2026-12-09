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

    private static Form CreateConstructorDialogCore(Action? onSaved)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Конструктор пульта", "MagicTray — Control Deck Constructor", "MagicTray — 控制台布局设置"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        var lblDesc = new Label
        {
            Text = L.T(
                "Выберите, какие блоки отображать на первой вкладке «Пульт».\nИзменения сохраняются автоматически — скрытые функции остаются доступны в остальных вкладках и в трее.",
                "Choose which cards appear on the first \"Deck\" tab.\nHidden items stay available in the other tabs and tray menu.",
                "选择要在“控制台”首页显示的板块，隐藏后仍可在其他分页或托盘菜单中使用。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 440), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var listFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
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
                Margin = ThemePalette.ScalePadding(form, 2, 3, 2, 3)
            };
            checks.Add((sec.Id, cb));
            listFlow.Controls.Add(cb);
        }

        var btnFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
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
            Text = L.T("Показать все", "Show all", "全部显示"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0)
        };
        btnReset.Click += (_, _) =>
        {
            foreach (var (_, cb) in checks)
                cb.Checked = true;
            HardwareSettings.DeckHiddenSectionsRaw = null;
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
        root.Controls.Add(listFlow, 0, 1);
        root.Controls.Add(btnFlow, 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.EnsureFormFitsContent(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }
}
