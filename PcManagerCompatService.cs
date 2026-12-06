using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

internal readonly record struct CompetingSoftwareInfo(
    bool Detected,
    string PrimaryAppName,
    IReadOnlyList<string> MatchedProcesses);

/// <summary>
/// Пассивное обнаружение параллельно запущенной фирменной программы управления ноутбуком
/// (HONOR PC Manager) и безопасный режим совместимости без остановки чужих процессов или служб.
/// </summary>
internal static class PcManagerCompatService
{
    private const long CacheTtlMilliseconds = 15_000;

    private static readonly HashSet<string> OfficialManagerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "PCManager",
        "HonorPCManager",
        "MBAMessageCenter",
        "MBAOSD",
        "HnFrontNavigator",
        "HwOSD"
    };

    private static readonly Lock Gate = new();
    private static CompetingSoftwareInfo _cached;
    private static long _cachedTick = -CacheTtlMilliseconds;
    private static bool _dialogOpen;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    internal static bool IsStartupInputGuardActive(
        bool triggeredByStartup,
        long shownTickMs,
        long nowTickMs,
        long guardDurationMs = 2000)
        => triggeredByStartup && shownTickMs > 0 && (nowTickMs - shownTickMs) < guardDurationMs;

    internal static CompetingSoftwareInfo DetectFromProcessNames(IEnumerable<string> processNames)
    {
        if (processNames is null)
            return new CompetingSoftwareInfo(false, "", []);

        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string normalized = raw.Trim();
            if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                normalized = normalized[..^4];

            if (OfficialManagerProcesses.Contains(normalized))
                matched.Add(normalized);
        }

        if (matched.Count == 0)
            return new CompetingSoftwareInfo(false, "", []);

        var sortedProcesses = new List<string>(matched);
        sortedProcesses.Sort(StringComparer.OrdinalIgnoreCase);
        return new CompetingSoftwareInfo(true, "HONOR PC Manager", sortedProcesses);
    }

    internal static bool ShouldYieldForMode(PcManagerCompatMode mode, bool competingRunning) => mode switch
    {
        PcManagerCompatMode.CompatAlways => true,
        PcManagerCompatMode.FullControl => false,
        _ => competingRunning
    };

    internal static bool ShouldShowStartupPrompt(PcManagerCompatMode mode, bool noticeDismissed, bool competingRunning)
        => competingRunning && !noticeDismissed && mode == PcManagerCompatMode.Auto;

    internal static CompetingSoftwareInfo DetectLive(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        lock (Gate)
        {
            if (!bypassCache && now - _cachedTick < CacheTtlMilliseconds)
                return _cached;
        }

        var names = new List<string>();
        Process[]? processes = null;
        try
        {
            processes = Process.GetProcesses();
            foreach (var p in processes)
            {
                try
                {
                    names.Add(p.ProcessName);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        finally
        {
            if (processes is not null)
            {
                foreach (var p in processes)
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        var result = DetectFromProcessNames(names);
        lock (Gate)
        {
            _cached = result;
            _cachedTick = Environment.TickCount64;
        }
        return result;
    }

    internal static bool ShouldYieldFirmwareHotkeys()
    {
        var mode = HardwareSettings.PcManagerCompatMode;
        return mode switch
        {
            PcManagerCompatMode.CompatAlways => true,
            PcManagerCompatMode.FullControl => false,
            _ => DetectLive().Detected
        };
    }

    internal static string FormatModeLabel(PcManagerCompatMode mode) => mode switch
    {
        PcManagerCompatMode.Auto => L.T(
            "Авто (уступать при запуске PC Manager)",
            "Auto (yield while PC Manager runs)",
            "自动（PC Manager 运行时让出）"),
        PcManagerCompatMode.CompatAlways => L.T(
            "Режим совместимости (всегда уступать Fn)",
            "Compatibility mode (always yield Fn)",
            "兼容模式（始终让出 Fn 键）"),
        PcManagerCompatMode.FullControl => L.T(
            "Полный контроль MagicTray",
            "Full MagicTray control",
            "MagicTray 完全控制"),
        _ => mode.ToString()
    };

    internal static void ShowConflictDialog(IWin32Window? owner, Action<string>? notify, bool triggeredByStartup = false)
    {
        if (_dialogOpen)
            return;

        _dialogOpen = true;
        try
        {
            var info = DetectLive(bypassCache: true);
            var mode = HardwareSettings.PcManagerCompatMode;

            // Показываем диалог как самостоятельное модальное окно поверх всех без привязки
            // к transient-владельцу (например, всплывающему Пульту), чтобы случайный клик мимо
            // или автозакрытие владельца не закрыли окно настройки совместимости.
            using var dlg = new Form
            {
                Text = L.T(
                    "MagicTray — Совместимость с фирменной программой менеджера",
                    "MagicTray — Official PC Manager Compatibility",
                    "MagicTray — 与官方电脑管家兼容"),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = true,
                TopMost = true,
                KeyPreview = true,
                AcceptButton = null,
                CancelButton = null,
                ClientSize = new Size(520, 415)
            };
            dlg.ClientSize = ThemePalette.ScaleSize(dlg, 520, 415);
            long shownTick = 0;

            int pad = ThemePalette.Scale(dlg, 14);
            var root = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(pad)
            };

            int contentW = dlg.ClientSize.Width - pad * 2 - ThemePalette.Scale(dlg, 8);

            var lblTitle = new Label
            {
                Text = info.Detected
                    ? L.T(
                        $"Обнаружена фирменная программа менеджера: {info.PrimaryAppName}",
                        $"Official manager software detected: {info.PrimaryAppName}",
                        $"检测到官方电脑管家：{info.PrimaryAppName}")
                    : L.T(
                        "Совместимость с фирменной программой менеджера",
                        "Official PC Manager Compatibility",
                        "与官方电脑管家兼容"),
                Font = ThemePalette.TitleFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            };

            string procList = info.Detected ? string.Join(", ", info.MatchedProcesses) : "—";
            string descriptionText = info.Detected
                ? L.T(
                    $"Активные процессы: {procList}.\n" +
                    "Клавиши Fn+F7…F12 передаются прошивкой через WMI сразу всем программам, а настройки BIOS и тачпада перезаписываются по принципу «кто последний».\n" +
                    "Чтобы избежать двойных срабатываний и конфликтов (или если вы хотите оставить HONOR Connect), выберите удобный режим:",
                    $"Active processes: {procList}.\n" +
                    "Firmware Fn+F7…F12 WMI events broadcast to both utilities at once, and BIOS/touchpad settings follow the last write.\n" +
                    "To avoid double triggers and conflicts (or while keeping HONOR Connect), choose how MagicTray should behave:",
                    $"活动进程：{procList}。\n" +
                    "固件 Fn+F7…F12 的 WMI 按键事件会同时广播给两个程序，BIOS 与触控板设置按“最后写入”生效。\n" +
                    "为避免重复触发与冲突（或继续保留荣耀互联），请选择 MagicTray 的工作方式：")
                : L.T(
                    $"Сейчас фирменная программа менеджера не обнаружена.\nТекущий режим: {FormatModeLabel(mode)}.\n" +
                    "Вы можете заранее задать правило поведения на случай запуска HONOR PC Manager:",
                    $"Official PC Manager is not currently running.\nCurrent mode: {FormatModeLabel(mode)}.\n" +
                    "You can pre-configure how MagicTray behaves if HONOR PC Manager is launched later:",
                    $"当前未检测到官方电脑管家。\n当前模式：{FormatModeLabel(mode)}。\n" +
                    "您可以预先设置当 HONOR 电脑管家运行时的处理方式：");

            var lblDesc = new Label
            {
                Text = descriptionText,
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 12)
            };

            Button MakeChoiceButton(string text, PcManagerCompatMode targetMode, string notifyText, string? tag = null)
            {
                var btn = new Button
                {
                    Text = (mode == targetMode ? "✓ " : "") + text,
                    Tag = tag ?? (mode == targetMode ? "primary" : null),
                    Width = contentW,
                    Height = ThemePalette.Scale(dlg, 34),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = ThemePalette.ScalePadding(dlg, 10, 0, 10, 0),
                    Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 7)
                };
                btn.Click += (_, _) =>
                {
                    if (IsStartupInputGuardActive(triggeredByStartup, shownTick, Environment.TickCount64)
                        && Control.MouseButtons == MouseButtons.None)
                        return;

                    HardwareSettings.PcManagerCompatMode = targetMode;
                    HardwareSettings.PcManagerNoticeDismissed = true;
                    notify?.Invoke(notifyText);
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                };
                return btn;
            }

            var btnCompat = MakeChoiceButton(
                L.T("Включить режим совместимости (всегда уступать Fn — рекомендуется при PC Manager)",
                    "Enable compatibility mode (always yield Fn — recommended with PC Manager)",
                    "启用兼容模式（始终让出 Fn 键 — 搭配 PC Manager 推荐）"),
                PcManagerCompatMode.CompatAlways,
                L.T("Режим совместимости включён: Fn+F7…F12 и тачпад уступаются фирменному ПО.",
                    "Compatibility mode enabled: Fn+F7…F12 and touchpad reapply yielded to vendor software.",
                    "已启用兼容模式：Fn+F7…F12 与触控板恢复已让出给官方软件。"),
                tag: "primary");

            var btnAuto = MakeChoiceButton(
                L.T("Авто-режим (уступать Fn только пока запущен HONOR PC Manager)",
                    "Auto mode (yield Fn only while HONOR PC Manager is running)",
                    "自动模式（仅在 HONOR 电脑管家运行时让出 Fn 键）"),
                PcManagerCompatMode.Auto,
                L.T("Авто-режим совместимости включён.",
                    "Auto compatibility mode enabled.",
                    "已启用自动兼容模式。"));

            var btnFull = MakeChoiceButton(
                L.T("Полный контроль MagicTray (не уступать клавиши)",
                    "Full MagicTray control (never yield Fn keys)",
                    "MagicTray 完全控制（不让出快捷键）"),
                PcManagerCompatMode.FullControl,
                L.T("Включён полный контроль MagicTray над клавишами и профилями.",
                    "Full MagicTray control enabled for hotkeys and profiles.",
                    "已启用 MagicTray 完全控制。"));

            var settingsRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Width = contentW,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(dlg, 0, 4, 0, 10)
            };

            var btnStartupApps = new Button
            {
                Text = L.T("Автозапуск Windows…", "Windows Startup Apps…", "Windows 启动项…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 8, 2)
            };
            btnStartupApps.Click += (_, _) => OpenWindowsSettings("ms-settings:startupapps", notify);

            var btnInstalledApps = new Button
            {
                Text = L.T("Приложения Windows…", "Windows Installed Apps…", "Windows 已安装应用…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 2)
            };
            btnInstalledApps.Click += (_, _) => OpenWindowsSettings("ms-settings:appsfeatures", notify);

            settingsRow.Controls.AddRange([btnStartupApps, btnInstalledApps]);

            var bottomRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                Width = contentW,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(dlg, 0, 2, 0, 0)
            };
            bottomRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottomRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var cbDontAsk = new CheckBox
            {
                Text = L.T(
                    "Больше не показывать автоматически при запуске",
                    "Do not show automatically on startup again",
                    "启动时不再自动提示"),
                Checked = HardwareSettings.PcManagerNoticeDismissed,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Anchor = AnchorStyles.Left
            };

            var btnClose = new Button
            {
                Text = L.T("Закрыть", "Close", "关闭"),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 14, 4, 14, 4),
                Anchor = AnchorStyles.Right
            };
            btnClose.Click += (_, _) =>
            {
                if (IsStartupInputGuardActive(triggeredByStartup, shownTick, Environment.TickCount64)
                    && Control.MouseButtons == MouseButtons.None)
                    return;

                HardwareSettings.PcManagerNoticeDismissed = cbDontAsk.Checked;
                dlg.Close();
            };

            bottomRow.Controls.Add(cbDontAsk, 0, 0);
            bottomRow.Controls.Add(btnClose, 1, 0);

            root.Controls.AddRange([lblTitle, lblDesc, btnCompat, btnAuto, btnFull, settingsRow, bottomRow]);
            dlg.Controls.Add(root);

            dlg.Shown += (_, _) =>
            {
                shownTick = Environment.TickCount64;
                // Фокус на заголовок, чтобы случайное нажатие пробела или Enter не выбрало первую кнопку.
                dlg.ActiveControl = lblTitle;
                dlg.BringToFront();
                dlg.Activate();
                _ = SetForegroundWindow(dlg.Handle);
            };
            dlg.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape && triggeredByStartup && info.Detected)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }

                if (e.KeyCode is Keys.Space or Keys.Enter
                    && IsStartupInputGuardActive(triggeredByStartup, shownTick, Environment.TickCount64))
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };

            ThemePalette.Apply(dlg);
            ThemePalette.ClampFormToWorkingArea(dlg);
            dlg.ShowDialog();
        }
        catch (Exception ex)
        {
            AppLog.Error("ShowConflictDialog failed", ex);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static void OpenWindowsSettings(string uri, Action<string>? notify)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to open Windows settings '{uri}'", ex);
            notify?.Invoke(L.T(
                "Не удалось открыть параметры Windows.",
                "Could not open Windows Settings.",
                "无法打开 Windows 设置。"));
        }
    }
}
