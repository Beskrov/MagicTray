using System.Diagnostics;
using System.Text;

namespace MagicTray;

/// <summary>
/// Локализованная история версий и изменений MagicTray для окна «Справка и батарея».
/// </summary>
internal static class AppChangelog
{
    internal sealed record Entry(string Version, string Date, Func<string> HighlightsProvider);

    internal static readonly IReadOnlyList<Entry> Entries =
    [
        new(
            "1.0.1",
            "2026-12-06",
            () => L.T(
                "• Исправлена быстрая зарядка (Charge Turbo) через актуальные WMI-команды BIOS (0x3406 / 0x3306).\r\n" +
                "• Автоподсветка (ALS) автоматически скрывается в меню, на Пульте и в окне подсветки, если на модели нет датчика света.\r\n" +
                "• Исправлено открытие окна «Совместимость и действия» и других диалогов поверх закреплённого Пульта.\r\n" +
                "• Убрана привязка Fn+F9 к Wi-Fi (на многих моделях F9 переключает режимы экрана; Wi-Fi остался в настраиваемых хоткеях).\r\n" +
                "• Упрощена компоновка вкладок: звук и Bluetooth перенесены в «Сервис», убран дубль Fn-Lock из настроек подсветки.\r\n" +
                "• Вкладка «Графика» синхронизируется с активным профилем сессии и показывает текущие временные режимы CPU/iGPU; потолок МГц в редакторе расширен до 6500.\r\n" +
                "• Улучшена синхронизация лимитов заряда между вкладками и распознавание порогов EC/PC Manager.\r\n" +
                "• Клавиша камеры (Fn+F8) теперь поддерживает универсальный fallback через приватность камеры Windows.\r\n" +
                "• Улучшена работа ICC-профилей экрана через Per-User WCS и понятный статус ACM/ICC для AMD/Intel.\r\n" +
                "• Удалён вызов PowerShell из самообновления (чистая нативная замена `.exe`), добавлена эта история версий.",
                "• Fixed Fast Charging (Charge Turbo) via BIOS WMI commands 0x3406 / 0x3306.\r\n" +
                "• Auto ALS backlight toggle is hidden across menus, Deck, and Backlight hub when no ambient light sensor is present.\r\n" +
                "• Fixed child dialogs (such as Official PC Manager Compatibility) opening behind the always-on-top Control Deck.\r\n" +
                "• Removed hardcoded Fn+F9 → Wi-Fi hijacking (F9 stays model-native; Wi-Fi remains available as a custom hotkey).\r\n" +
                "• Cleaner tab layout: Audio & Bluetooth moved from Display to Tools, duplicate Fn-Lock removed from Backlight Hub.\r\n" +
                "• Graphics tab now syncs with active session profiles (CPU/iGPU) and shows live override notice; CPU cap range raised to 6500 MHz.\r\n" +
                "• Synced battery charge limits across Deck and Power tabs with EC/PC Manager threshold range matching.\r\n" +
                "• Camera privacy toggle (Fn+F8) now falls back cleanly to Windows Camera Privacy settings on models without Honor ASvidDMFT.\r\n" +
                "• Improved ICC color profile activation via Per-User WCS and clearer ACM/ICC guidance on AMD/Intel displays.\r\n" +
                "• Replaced PowerShell self-updater elevation with native C# file replacement and added this changelog.",
                "• 修复了极速充电 (Charge Turbo)，改用 BIOS WMI 命令 0x3406 / 0x3306。\r\n" +
                "• 当机型未配备环境光传感器 (ALS) 时，自动在托盘、面板与背光中心隐藏“自动 ALS”选项。\r\n" +
                "• 修复了“兼容模式与操作”等子窗口被置顶控制台遮挡导致无法点击的问题。\r\n" +
                "• 移除了 Fn+F9 强行绑定 Wi-Fi 开关的行为（保留机型原生功能，Wi-Fi 开关仍可通过自定义快捷键绑定）。\r\n" +
                "• 优化界面分组：将音频与蓝牙设置移至“工具”页，并移除键盘背光中心重复的 Fn-Lock。\r\n" +
                "• “显卡”页现可实时同步当前会话配置中的 CPU/iGPU 模式并显示状态提示，处理器频率上限调整至 6500 MHz。\r\n" +
                "• 同步“面板”与“电源”页的电池充电限制状态，并兼容 EC / 电脑管家常见阈值区间。\r\n" +
                "• 摄像头开关 (Fn+F8) 新增 Windows 隐私开关兜底支持，适配无 Honor ASvidDMFT 驱动的机型。\r\n" +
                "• 优化 Windows ICC 色彩配置启用方式（WcsSetUsePerUserProfiles），并明确 AMD/Intel ACM 状态提示。\r\n" +
                "• 移除自动更新中的 PowerShell 调用，改为原生 C# 文件替换，并新增更新日志窗口。")),
        new(
            "1.0.0",
            "2026-12-06",
            () => L.T(
                "• Первый публичный релиз MagicTray на GitHub (GNU GPL-3.0).\r\n" +
                "• Пульт управления (6 вкладок), 5 профилей сессии со сценариями, автопрофили под игры (.exe).\r\n" +
                "• Контроль NVIDIA dGPU без пробуждения из D3cold, NVAPI-разгон и лимит FPS, гид Optimus/MUX.\r\n" +
                "• 4 режима CPU Turbo Boost, управление iGPU Intel/AMD, Анализатор шума вентиляторов и датчики EC.\r\n" +
                "• Лимиты заряда (40–70% / 70–90% / 95–100% / До 100% один раз), таймер сна, удалённая работа.\r\n" +
                "• Цветовые профили (Native / sRGB / DCI-P3 / ICC / 3D LUT), подсветка клавиатуры, Goodix-тачпад, история буфера обмена, Обведи и найди (OCR), 58 хоткеев и загрузчик драйверов HONOR.",
                "• First public release of MagicTray on GitHub (GNU GPL-3.0).\r\n" +
                "• 6-tab Control Deck, 5 customizable session profiles with triggers, and per-app .exe auto-profiles.\r\n" +
                "• Zero-wake NVIDIA dGPU control (D3cold), NVAPI overclock & FPS cap, and Optimus/MUX display mode guide.\r\n" +
                "• 4-mode CPU Turbo Boost, Intel/AMD iGPU power plans, Fan Noise Analyzer, and EC sensor telemetry.\r\n" +
                "• Hardware battery charge limits (+ 100% once), Sleep in... timer, and Remote Work mode.\r\n" +
                "• Display color profiles (Native / sRGB / DCI-P3 / ICC / 3D LUT), smart keyboard backlight, Goodix touchpad, Clipboard History, Circle to Search (OCR), 58 global hotkeys, and HONOR Drivers & BIOS updater.",
                "• MagicTray 首个 GitHub 公开发布版本 (GNU GPL-3.0)。\r\n" +
                "• 6 页控制台面板、5 组带触发场景的会话配置以及应用自动配置 (.exe)。\r\n" +
                "• NVIDIA 独显 D3cold 零唤醒控制、NVAPI 超频与帧率上限、Optimus/MUX 模式指南。\r\n" +
                "• 4 档 CPU 睿频、Intel/AMD 核显策略、风扇噪音分析器与 EC 传感器读取。\r\n" +
                "• 硬件充电限制（含单次 100%）、定时休眠与远程工作模式。\r\n" +
                "• 屏幕色彩配置、智能键盘背光、Goodix 触控板、剪贴板历史、画圈搜索 (OCR)、58 项全局快捷键及 HONOR 官方驱动/BIOS 更新器。"))
    ];

    internal static void ShowDialog(IWin32Window? owner = null)
    {
        using var form = new Form
        {
            Text = L.T("MagicTray — История версий", "MagicTray — Version History & Changelog", "MagicTray — 版本更新日志"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = true,
            TopMost = true,
            ClientSize = new Size(640, 480)
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 640, 480);
        form.MinimumSize = ThemePalette.ScaleSize(form, 480, 340);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var sb = new StringBuilder();
        foreach (var entry in Entries)
        {
            sb.AppendLine($"═══ MagicTray v{entry.Version}  ({entry.Date}) ═══");
            sb.AppendLine();
            sb.AppendLine(entry.HighlightsProvider());
            sb.AppendLine();
            sb.AppendLine();
        }

        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Dock = DockStyle.Fill,
            Text = sb.ToString().TrimEnd(),
            BorderStyle = BorderStyle.FixedSingle
        };

        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lnkReleases = new LinkLabel
        {
            Text = L.T("Все релизы на GitHub (Beskrov/MagicTray)", "All releases on GitHub (Beskrov/MagicTray)", "在 GitHub 查看所有版本 (Beskrov/MagicTray)"),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 0)
        };
        lnkReleases.LinkClicked += (_, _) =>
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("https://github.com/Beskrov/MagicTray/releases") { UseShellExecute = true });
            }
            catch { }
        };

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            DialogResult = DialogResult.OK
        };

        footer.Controls.Add(lnkReleases, 0, 0);
        footer.Controls.Add(btnClose, 1, 0);

        layout.Controls.Add(box, 0, 0);
        layout.Controls.Add(footer, 0, 1);
        form.Controls.Add(layout);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        if (owner is not null)
            form.ShowDialog(owner);
        else
            form.ShowDialog();
    }
}
