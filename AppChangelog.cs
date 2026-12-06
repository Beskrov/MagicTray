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
            "1.0.6",
            "2026-12-06",
            () => L.T(
                "• Улучшен подбор драйверов и прошивок HONOR: жёсткая привязка по аппаратному коду платы исключает перекрёстное совпадение моделей по строке «HONOR MagicBook», отфильтрованы витринные BIOS (включая «BIOS 9.00» / демо-сборки) в пользу релизов (Service), добавлена сверка производителя (Intel/Qualcomm/Realtek/MediaTek/AMD), разделены поддрайверы AMD (cat=631), исправлены Windows Studio Effects (MEP), Audio, CSME и подсказки каталога.\r\n" +
                "• Улучшена совместимость с HONOR PC Manager: если программа установлена, её фоновые службы OSD (OSD_Daemon / osdservice) и сервисы учитываются даже при закрытом окне, чтобы Fn+F10 не срабатывала дважды; уточнены подсказки в диалоге совместимости и на вкладке «Хоткеи».\r\n" +
                "• Возвращены подписи вкладок Пульта при расположении сверху или снизу — высота панели теперь рассчитывается по реальному размеру двухстрочных кнопок.\r\n" +
                "• Добавлен яркий оранжевый значок со стрелкой перед пунктом «Обновить MagicTray» в меню трея и оранжевое выделение кнопки обновления в шапке Пульта.",
                "• Hardened HONOR driver & BIOS matching: strict hardware board-code gating prevents cross-model matches via \"HONOR MagicBook\", filters out retail store-demo BIOS packages (including BIOS 9.00 / demo builds) in favor of (Service) releases, validates package vendor against installed hardware (Intel/Qualcomm/Realtek/MediaTek/AMD), separates AMD chipset sub-drivers (cat=631), fixes Windows Studio Effects (MEP), Audio, CSME, truncated versions, and shows matched catalog details in tooltips.\r\n" +
                "• Improved HONOR PC Manager compatibility: background OSD daemons (OSD_Daemon / osdservice) and service processes are now detected even when the PC Manager window is closed, preventing Fn+F10 double-triggers in Auto mode without affecting standalone OSD setups; clarified compatibility prompts and Hotkeys tab status.\r\n" +
                "• Restored Control Deck tab labels when tabs are positioned at Top or Bottom by sizing the row dynamically to fit both emoji icon and text.\r\n" +
                "• Added a bright orange circular up-arrow badge in front of the tray menu's \"Update MagicTray\" item and matching bright orange button styling in the Control Deck header.",
                "• 强化 HONOR 驱动与 BIOS 匹配：按主板硬件型号严格匹配，避免通过“HONOR MagicBook”跨机型误判，过滤门店演示版 BIOS（如 9.00 演示固件）并优先正式 (Service) 版本，按网卡/声卡/芯片组厂商（Intel/Qualcomm/Realtek/MediaTek/AMD）校验更新包，分离 AMD 芯片组子驱动（cat=631），修复 Windows 工作室效果（MEP）、声卡与 CSME 版本识别，并在悬停提示中展示匹配目录与包名。\r\n" +
                "• 优化 HONOR 电脑管家兼容逻辑：即使关闭管家窗口，只要检测到已安装管家且其后台 OSD 服务（OSD_Daemon / osdservice）仍在运行，自动模式也会让出 Fn+F10–F12 避免双重触发（不影响仅安装独立 OSD 的机型），并完善兼容说明与快捷键页提示。\r\n" +
                "• 修复控制台标签栏置于顶部或底部时文字被裁切的问题，按双行图标与标题自适应行高。\r\n" +
                "• 在托盘菜单“更新 MagicTray”前添加醒目的橙色圆形上箭头图标，并将控制台顶部更新按钮改为橙色高亮。")),
        new(
            "1.0.5",
            "2026-12-06",
            () => L.T(
                "• Критическое исправление безопасности зарядки (Charge Turbo): удалён небезопасный запасной путь WMI 0x1203 / 0x1303 (относившийся к группе порогов батареи 0x03 и способный останавливать зарядку на моделях без быстрой зарядки 0x3406/0x3306).\r\n" +
                "• Теперь используется только проверенный протокол 0x3406 / 0x3306; если BIOS модели его отклоняет, пункт «Быстрая зарядка» автоматически скрывается (включая миграцию кэша после старых версий).",
                "• Critical Charge Turbo safety fix: removed the unsafe 0x1203 / 0x1303 WMI fallback (which belonged to battery threshold group 0x03 and could pause battery charging on models without 0x3406/0x3306).\r\n" +
                "• Now uses only the verified 0x3406 / 0x3306 protocol; models whose BIOS rejects 0x3406 automatically hide Fast Charging (including automatic cache migration from older versions).",
                "• 极速充电 (Charge Turbo) 重要安全修复：移除存在风险的 0x1203 / 0x1303 WMI 回退命令（该命令属于电池阈值组 0x03，可能导致不支持 0x3406/0x3306 的机型停止充电）。\r\n" +
                "• 现仅使用已验证的 0x3406 / 0x3306 协议；若机型 BIOS 拒绝 0x3406，将自动隐藏极速充电开关并自动迁移旧版缓存状态。")),
        new(
            "1.0.4",
            "2026-12-06",
            () => L.T(
                "• Очищен список драйверов: на ноутбуках AMD убраны сугубо Intel-компоненты (ME, DPTF, PPM, TXT, ISST, iPMT, Serial IO), скрыты пустые заглушки без пакетов от HONOR и исключён HONOR PC Manager.\r\n" +
                "• Настройка пользовательских хоткеев, клавиш Fn+F10–F12 и быстрый переход на вкладку «Хоткеи» перенесены в группу «Клавиатура и подсветка» основного меню трея.\r\n" +
                "• Действие «Обведи и найди (OCR)» добавлено в список выбора для кнопок Fn+F10 / F11 / F12.",
                "• Cleaned up the Driver Manager list: Intel-only components (ME, DPTF, PPM, TXT, ISST, iPMT, Serial IO) are omitted on AMD laptops, empty \"0\" catalog placeholders without HONOR server packages are hidden, and HONOR PC Manager is filtered out.\r\n" +
                "• Moved Custom Hotkeys, Fn+F10–F12 key remapping, and a quick link to the Hotkeys Deck tab into the \"Keyboard & Backlight\" tray menu group.\r\n" +
                "• Added \"Circle to Search (OCR)\" as an assignable action for Fn+F10 / F11 / F12.",
                "• 精简驱动检测列表：AMD 笔记本不再显示 Intel 专属组件（ME、DPTF、PPM、TXT、ISST、iPMT、Serial IO），隐藏无官方匹配包的空占位项，并过滤掉 HONOR 电脑管家安装包。\r\n" +
                "• 将自定义快捷键、Fn+F10–F12 按键设置及控制台快捷键页入口统一放入托盘“键盘与背光”分组。\r\n" +
                "• 在 Fn+F10 / F11 / F12 动作列表中新增“画圈搜索 (OCR)”。")),
        new(
            "1.0.3",
            "2026-12-06",
            () => L.T(
                "• Укреплено окно совместимости с HONOR PC Manager: больше не закрывается при потере фокуса, нажатии Esc на старте или случайном Space/Enter в первые 2 секунды.\r\n" +
                "• Добавлена настройка «Высветление теней (шутеры)» для встроенного экрана (Выкл / Мягко / Сильно, через 1D-гамму с запасом на программный фильтр; работает на любых матрицах и Intel/AMD, доступна в Пульте, трее, хоткеях и на Fn+F10–F12).\r\n" +
                "• Во все настройки лимита FPS добавлено предупреждение не использовать их одновременно с генерацией кадров (DLSS / FSR FG / Lossless Scaling).",
                "• Hardened Official PC Manager Compatibility dialog: stays open on focus loss, blocks accidental Esc/Space/Enter right after startup, and detaches from transient popups.\r\n" +
                "• Added Shooter Shadow Boost for built-in displays (Off / Soft / Strong via GDI gamma LUT with Magnification fallback; works on any panel and Intel/AMD CPUs; available in Deck, tray, custom hotkeys, and Fn+F10–F12).\r\n" +
                "• Added Frame Generation (DLSS / FSR FG / Lossless Scaling) warnings across all NVIDIA FPS cap controls.",
                "• 加固 HONOR 电脑管家兼容窗口：失去焦点不自动关闭，启动提示前 2 秒拦截误触 Space/Enter 及 Esc，脱离临时弹窗生命周期。\r\n" +
                "• 新增“射击游戏暗部提亮”（关 / 柔和 / 强力）：仅作用于内置屏幕（兼容 Intel 与 AMD 及各类面板，GDI 伽马表优先并带软件滤镜兜底），可在控制台、托盘、自定义快捷键和 Fn+F10–F12 中使用。\r\n" +
                "• 在所有 NVIDIA FPS 上限设置处新增帧生成（DLSS / FSR FG / Lossless Scaling）冲突提示。")),
        new(
            "1.0.2",
            "2026-12-06",
            () => L.T(
                "• Включена мягкая фоновая проверка обновлений на GitHub: через 5 сек после старта и далее раз в 24 часа, с точкой на иконке, пунктом меню в трее и кнопкой ⬆ v… в шапке Пульта.\r\n" +
                "• Скрыты встроенные цветовые профили чужой матрицы LHC90E2 на ноутбуках с другими экранами (в том числе на AMD без Intel 3D LUT); остались свои .icc/.icm и генератор по EDID.\r\n" +
                "• Исправлена работа планов питания CPU на однородных процессорах AMD Ryzen (PROCFREQMAX1 больше не блокирует активацию временных профилей), а при строгом доступе к WMI HONOR больше не теряются разделы Fn.\r\n" +
                "• Доработана геометрия Пульта для 14\" экранов 1920×1200 (125%–175% DPI): двухстрочная шапка, отсутствие горизонтальной прокрутки и подрезания кнопок; блок Fn+F10–F12 поднят выше во вкладке «Хоткеи».",
                "• Enabled gentle background GitHub update checks (5s after launch and every 24h) with tray icon dot, tray menu item, and ⬆ v… badge in the Control Deck header.\r\n" +
                "• Hid built-in LHC90E2 color presets on laptops with different display panels (including AMD laptops without Intel 3D LUT); custom .icc/.icm and EDID base profile generation remain available.\r\n" +
                "• Fixed CPU power-plan commits on homogeneous AMD Ryzen CPUs (PROCFREQMAX1 no longer blocks PowerSetActiveScheme) and handled strict non-admin WMI ACL checks cleanly.\r\n" +
                "• Tuned Control Deck dimensions and card widths for 14\" 1920×1200 displays (125%–175% DPI) with two-line header, no horizontal scrollbars, and Fn+F10–F12 moved above custom hotkeys.",
                "• 启用温和后台更新检查（启动 5 秒后及每 24 小时一次），在托盘图标、托盘菜单及控制台顶部显示 ⬆ v… 更新提示。\r\n" +
                "• 在非 LHC90E2 屏幕（含无 Intel 3D LUT 的 AMD 机型）自动隐藏内置色彩预设，仅保留自定义 .icc/.icm 与 EDID 基础配置生成。\r\n" +
                "• 修复 AMD Ryzen 均质核心处理器上因 PROCFREQMAX1 缺失导致电源方案未提交的问题，并兼容无管理员权限时的 WMI 访问探测。\r\n" +
                "• 优化 14 英寸 1920×1200 高分屏（125%–175% 缩放）的控制台布局、顶部栏与双列按钮宽度，并将 Fn+F10–F12 上移至自定义快捷键上方。")),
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
