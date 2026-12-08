using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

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
        "PCManager.Client",
        "HonorPCManager",
        "HonorPCManagerService",
        "HonorDeviceManager",
        "HwDeviceManager",
        "HiConnectivityService",
        "MBAMessageCenter",
        "MBAOSD",
        "HnFrontNavigator",
        "HwOSD",
        "OSDMainService",
        "OSDListener",
        "MateBookService",
        "HwSettings",
        "FreeTouchUI",
        "HwMdcCenter",
        "HwDistributedMainService",
        "HwSmartAudio",
        "MBAMessageCenter_honor"
    };

    private static readonly HashSet<string> HuaweiSpecificProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MateBookService",
        "HwSettings",
        "FreeTouchUI",
        "HwMdcCenter",
        "HwDistributedMainService",
        "HwSmartAudio",
        "HwDeviceManager",
        "HwOSD"
    };

    // Standalone OSD daemons (installed on machines without PC Manager too) can still
    // launch HONOR PC Manager on Fn+F10 when PC Manager itself is installed and its GUI is closed.
    private static readonly HashSet<string> BackgroundOsdProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "OSD_Daemon",
        "osdservice"
    };

    private static readonly Lock Gate = new();
    private static CompetingSoftwareInfo _cached;
    private static bool _cachedBackgroundOsdRunning;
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

    internal static bool IsPcManagerDisplayName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return false;

        string trimmed = displayName.Trim();
        return trimmed.Equals("PC Manager", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("HONOR PC Manager", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Honor PCManager", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("HUAWEI PC Manager", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("荣耀电脑管家", StringComparison.Ordinal)
            || trimmed.Contains("电脑管家", StringComparison.Ordinal);
    }

    internal static bool IsOfficialManagerInstalled()
    {
        try
        {
            string[] roots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            ];
            string[] relativeExes =
            [
                @"HONOR\PCManager\PCManager.exe",
                @"HONOR\PCManager\HonorPCManager.exe",
                @"HONOR\PCManager\PCManager.Client.exe",
                @"Huawei\PCManager\PCManager.exe",
                @"Huawei\PCManager\MateBookService.exe"
            ];

            foreach (var root in roots)
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;
                foreach (var rel in relativeExes)
                {
                    if (File.Exists(Path.Combine(root, rel)))
                        return true;
                }
            }

            string[] uninstallKeys =
            [
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            ];
            foreach (var keyPath in uninstallKeys)
            {
                using var uninstall = Registry.LocalMachine.OpenSubKey(keyPath);
                if (uninstall is null)
                    continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    using var sub = uninstall.OpenSubKey(subName);
                    if (sub?.GetValue("DisplayName") is string dn && IsPcManagerDisplayName(dn))
                        return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    internal static CompetingSoftwareInfo DetectFromProcessNames(
        IEnumerable<string> processNames,
        bool officialManagerInstalled = false)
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

            if (OfficialManagerProcesses.Contains(normalized)
                || (officialManagerInstalled && BackgroundOsdProcesses.Contains(normalized)))
                matched.Add(normalized);
        }

        if (matched.Count == 0)
            return new CompetingSoftwareInfo(false, "", []);

        var sortedProcesses = new List<string>(matched);
        sortedProcesses.Sort(StringComparer.OrdinalIgnoreCase);
        bool hasHuaweiProc = sortedProcesses.Any(HuaweiSpecificProcesses.Contains);
        bool hasExplicitHonorProc = sortedProcesses.Any(p =>
            p.Equals("HonorPCManager", StringComparison.OrdinalIgnoreCase)
            || p.Equals("HonorPCManagerService", StringComparison.OrdinalIgnoreCase)
            || p.Equals("HonorDeviceManager", StringComparison.OrdinalIgnoreCase));
        string primaryName = hasHuaweiProc && !hasExplicitHonorProc
            ? "HUAWEI PC Manager"
            : "HONOR PC Manager";
        return new CompetingSoftwareInfo(true, primaryName, sortedProcesses);
    }

    internal static bool ShouldYieldForMode(PcManagerCompatMode mode, bool competingRunning) => mode switch
    {
        PcManagerCompatMode.CompatAlways => true,
        PcManagerCompatMode.FullControl => false,
        _ => competingRunning
    };

    internal static bool ShouldShowStartupPrompt(PcManagerCompatMode mode, bool noticeDismissed, bool competingRunning)
        => competingRunning && !noticeDismissed && mode == PcManagerCompatMode.Auto;

    internal static bool DetectBackgroundOsdFromProcessNames(IEnumerable<string>? processNames)
    {
        if (processNames is null)
            return false;

        foreach (var raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string normalized = raw.Trim();
            if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                normalized = normalized[..^4];

            if (BackgroundOsdProcesses.Contains(normalized))
                return true;
        }

        return false;
    }

    internal static bool IsBackgroundOsdRunning(bool bypassCache = false)
    {
        _ = DetectLive(bypassCache);
        lock (Gate)
            return _cachedBackgroundOsdRunning;
    }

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

        bool backgroundOsdRunning = DetectBackgroundOsdFromProcessNames(names);
        var result = DetectFromProcessNames(names, IsOfficialManagerInstalled());
        lock (Gate)
        {
            _cached = result;
            _cachedBackgroundOsdRunning = backgroundOsdRunning;
            _cachedTick = Environment.TickCount64;
        }
        return result;
    }

    internal static void InvalidateCache()
    {
        lock (Gate)
        {
            _cachedTick = -CacheTtlMilliseconds;
        }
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
            "Авто (уступать при наличии PC Manager)",
            "Auto (yield when PC Manager is installed/active)",
            "自动（存在 PC Manager 时让出）"),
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
                ClientSize = new Size(540, 465)
            };
            dlg.ClientSize = ThemePalette.ScaleSize(dlg, 540, 465);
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
                    $"Активные процессы/службы: {procList}.\n" +
                    "Прошивка отправляет нажатия Fn+F7…F12 сразу всем программам. MagicTray НЕ отключает штатные команды PC Manager: даже когда его окно закрыто, фоновая служба OSD (OSD_Daemon / osdservice) всё равно открывает PC Manager по Fn+F10.\n" +
                    "Чтобы избежать двойных срабатываний (например, одновременного открытия PC Manager и выключения экрана), в режиме совместимости Fn+F7…F12 уступаются фирменному ПО — для управления только через MagicTray удалите PC Manager или используйте свои хоткеи (Ctrl+Alt+…).",
                    $"Active processes/services: {procList}.\n" +
                    "Firmware broadcasts Fn+F7…F12 to both apps at once. MagicTray does NOT block PC Manager's own commands: even when its window is closed, its background OSD service (OSD_Daemon / osdservice) still opens PC Manager on Fn+F10.\n" +
                    "To prevent double triggers (e.g. opening PC Manager and turning off the display together), Compatibility Mode disables MagicTray's Fn+F7…F12 handling — uninstall PC Manager to use Fn+F10–F12 exclusively in MagicTray, or use Custom Hotkeys (Ctrl+Alt+…).",
                    $"活动进程/服务：{procList}。\n" +
                    "固件会同时向所有程序广播 Fn+F7…F12 按键。MagicTray 不会拦截 PC Manager 自身命令：即使关闭其窗口，后台 OSD 服务（OSD_Daemon / osdservice）仍会响应 Fn+F10 启动管家。\n" +
                    "为避免同时打开管家与熄屏等双重触发，兼容模式会关闭 MagicTray 对 Fn+F7…F12 的响应；若需仅由 MagicTray 接管 Fn+F10–F12，请卸载 PC Manager 或改用自定义快捷键（Ctrl+Alt+…）。")
                : L.T(
                    $"Сейчас фирменная программа менеджера не обнаружена.\nТекущий режим: {FormatModeLabel(mode)}.\n" +
                    "Примечание: режим совместимости отключает обработку Fn+F7…F12 внутри MagicTray, но не блокирует сам PC Manager, если он установлен.\n" +
                    "Вы можете заранее задать правило поведения на случай запуска HONOR PC Manager:",
                    $"Official PC Manager is not currently detected.\nCurrent mode: {FormatModeLabel(mode)}.\n" +
                    "Note: Compatibility mode yields Fn+F7…F12 inside MagicTray, but cannot block PC Manager itself while it is installed.\n" +
                    "You can pre-configure how MagicTray behaves if HONOR PC Manager is launched later:",
                    $"当前未检测到官方电脑管家。\n当前模式：{FormatModeLabel(mode)}。\n" +
                    "注意：兼容模式会让出 MagicTray 对 Fn+F7…F12 的处理，但无法屏蔽已安装的 PC Manager 本身。\n" +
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
                L.T("Полный контроль MagicTray (не уступать — риск двойного срабатывания с PC Manager)",
                    "Full MagicTray control (never yield — may double-trigger alongside PC Manager)",
                    "MagicTray 完全控制（不让出 — 若装有 PC Manager 可能双重触发）"),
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
