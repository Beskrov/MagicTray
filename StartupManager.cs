using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal enum StartupSyncAction
{
    None = 0,
    AutoRepairMovedPath = 1,
    PromptDuplicateNewer = 2,
    PromptDuplicateOlder = 3,
    PromptDuplicateSameVersion = 4
}

internal static class StartupManager
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MagicTray";
    private const string NotifyIconSettingsPath = @"Control Panel\NotifyIconSettings";
    private const string ProgramFilesX64Guid = "{6D809377-6AF0-444B-8957-A3773F02200E}";
    private const string ProgramFilesX86Guid = "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

    private static string LegacyShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MagicTray.lnk");

    internal static bool IsInteractiveDesktopPresent() => FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero;

    internal static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return key?.GetValue(ValueName) is string || File.Exists(LegacyShortcutPath);
        }
    }

    internal static bool IsTemporaryOrDownloadsPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            string normalized = Path.GetFullPath(path);
            string temp = Path.GetFullPath(Path.GetTempPath());
            return normalized.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                || normalized.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static string? ExtractExecutablePath(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
            return null;

        string trimmed = rawValue.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
                return trimmed[1..endQuote].Trim();
            string unquoted = trimmed[1..].Trim();
            return string.IsNullOrWhiteSpace(unquoted) ? null : unquoted;
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx >= 0)
        {
            int end = exeIdx + 4;
            if (end == trimmed.Length || char.IsWhiteSpace(trimmed[end]))
                return trimmed[..end];
        }

        return trimmed;
    }

    internal static string? GetRegisteredPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return ExtractExecutablePath(key?.GetValue(ValueName) as string);
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsRegisteredForCurrentPath()
    {
        string? registered = GetRegisteredPath();
        string? current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(registered) || string.IsNullOrWhiteSpace(current))
            return false;

        return string.Equals(NormalizePath(registered), NormalizePath(current), StringComparison.OrdinalIgnoreCase);
    }

    internal static Version? TryReadFileVersion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }
        catch
        {
            return null;
        }
    }

    internal static StartupSyncAction EvaluateStartupSync(
        string? registeredPath,
        string? currentPath,
        bool registeredFileExists,
        Version? registeredVersion,
        Version? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(registeredPath) || string.IsNullOrWhiteSpace(currentPath))
            return StartupSyncAction.None;

        if (string.Equals(NormalizePath(registeredPath), NormalizePath(currentPath), StringComparison.OrdinalIgnoreCase))
            return StartupSyncAction.None;

        if (!registeredFileExists)
            return !IsTemporaryOrDownloadsPath(currentPath) ? StartupSyncAction.AutoRepairMovedPath : StartupSyncAction.None;

        if (registeredVersion is not null && currentVersion is not null)
        {
            var regNorm = NormalizeThreePart(registeredVersion);
            var curNorm = NormalizeThreePart(currentVersion);
            if (curNorm > regNorm)
                return StartupSyncAction.PromptDuplicateNewer;
            if (curNorm < regNorm)
                return StartupSyncAction.PromptDuplicateOlder;
        }

        return StartupSyncAction.PromptDuplicateSameVersion;
    }

    internal static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, true);
        if (enabled)
        {
            var executable = Environment.ProcessPath
                ?? throw new InvalidOperationException(L.T("Не удалось определить путь приложения.", "Could not determine application path.", "无法获取应用程序路径。"));
            if (IsTemporaryOrDownloadsPath(executable))
                AppLog.Info($"StartupManager WARNING: registering transient path in HKCU Run: {executable}");
            key.SetValue(ValueName, $"\"{executable}\"");
        }
        else
        {
            key.DeleteValue(ValueName, false);
            File.Delete(LegacyShortcutPath);
        }
    }

    internal static void ReconcileOnStartup(Action<string>? notify, Action? requestExit)
    {
        try
        {
            if (!IsEnabled)
                return;

            string? registeredPath = GetRegisteredPath();
            string? currentPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(registeredPath) || string.IsNullOrWhiteSpace(currentPath))
                return;

            bool regExists = File.Exists(registeredPath);
            Version? regVer = regExists ? TryReadFileVersion(registeredPath) : null;
            Version? curVer = TryReadFileVersion(currentPath);

            var action = EvaluateStartupSync(registeredPath, currentPath, regExists, regVer, curVer);
            if (action == StartupSyncAction.None)
                return;

            if (action == StartupSyncAction.AutoRepairMovedPath)
            {
                SetEnabled(true);
                AppLog.Info($"StartupManager: repaired moved executable path '{registeredPath}' -> '{currentPath}'");
                notify?.Invoke(L.T(
                    "Автозапуск обновлён на новое расположение MagicTray.exe.",
                    "Startup updated to the new MagicTray.exe location.",
                    "开机自启动路径已更新为当前 MagicTray.exe 位置。"));
                return;
            }

            AppLog.Info(
                $"StartupManager: duplicate copy detected ({action}): current='{currentPath}' ({FormatVer(curVer)}), " +
                $"registered='{registeredPath}' ({FormatVer(regVer)})");

            if (!IsInteractiveDesktopPresent())
                return;

            ShowDuplicateCopyDialog(action, registeredPath, currentPath, regVer, curVer, notify, requestExit);
        }
        catch (Exception ex)
        {
            AppLog.Error("StartupManager reconciliation failed", ex);
        }
    }

    private static void ShowDuplicateCopyDialog(
        StartupSyncAction action,
        string registeredPath,
        string currentPath,
        Version? regVer,
        Version? curVer,
        Action<string>? notify,
        Action? requestExit)
    {
        using var dlg = new Form
        {
            Text = L.T(
                "MagicTray — Обнаружено две копии программы",
                "MagicTray — Two Copies Detected",
                "MagicTray — 检测到两个程序副本"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true,
            TopMost = true,
            ClientSize = new Size(540, 360)
        };
        dlg.ClientSize = ThemePalette.ScaleSize(dlg, 540, 360);
        ThemePalette.Apply(dlg);

        int pad = ThemePalette.Scale(dlg, 14);
        int contentW = dlg.ClientSize.Width - pad * 2 - ThemePalette.Scale(dlg, 8);
        var root = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(pad)
        };

        string titleText = action switch
        {
            StartupSyncAction.PromptDuplicateNewer => L.T(
                "Запущена более новая версия MagicTray.exe",
                "A newer version of MagicTray.exe is running",
                "正在运行较新版本的 MagicTray.exe"),
            StartupSyncAction.PromptDuplicateOlder => L.T(
                "Запущена более старая копия MagicTray.exe",
                "An older copy of MagicTray.exe is running",
                "正在运行较旧版本的 MagicTray.exe"),
            _ => L.T(
                "Автозапуск настроен на другую папку MagicTray.exe",
                "Startup points to a different MagicTray.exe folder",
                "开机自启动指向另一个 MagicTray.exe 目录")
        };

        var lblTitle = new Label
        {
            Text = titleText,
            Font = ThemePalette.TitleFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };

        var lblPaths = new Label
        {
            Text = L.T(
                $"Сейчас запущен ({FormatVer(curVer)}):\n{currentPath}\n\n" +
                $"В автозапуске прописан ({FormatVer(regVer)}):\n{registeredPath}",
                $"Currently running ({FormatVer(curVer)}):\n{currentPath}\n\n" +
                $"Registered in Startup ({FormatVer(regVer)}):\n{registeredPath}",
                $"当前运行 ({FormatVer(curVer)})：\n{currentPath}\n\n" +
                $"已注册到开机自启 ({FormatVer(regVer)})：\n{registeredPath}"),
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 12)
        };

        Button AddActionBtn(string text, Action onClick, string? tag = null)
        {
            var btn = new Button
            {
                Text = text,
                Tag = tag,
                Width = contentW,
                Height = ThemePalette.Scale(dlg, 34),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = ThemePalette.ScalePadding(dlg, 10, 0, 10, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 7)
            };
            btn.Click += (_, _) => onClick();
            root.Controls.Add(btn);
            return btn;
        }

        root.Controls.Add(lblTitle);
        root.Controls.Add(lblPaths);

        void SwitchStartupToCurrent()
        {
            if (IsTemporaryOrDownloadsPath(currentPath))
            {
                var confirm = MessageBox.Show(
                    dlg,
                    L.T(
                        "Текущий файл находится во временной папке или в «Загрузках». Если перенести его в постоянную папку (например, C:\\Tools\\MagicTray\\), автозапуск не сломается. Всё равно привязать автозапуск сюда?",
                        "This executable is in a temporary or Downloads folder. Moving it later could break Startup. Register this location anyway?",
                        "当前文件位于临时目录或“下载”文件夹中。仍要将开机自启动绑定到此路径吗？"),
                    "MagicTray",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (confirm != DialogResult.Yes)
                    return;
            }

            SetEnabled(true);
            notify?.Invoke(L.T(
                "Автозапуск переключён на текущее расположение файла.",
                "Startup switched to the current file location.",
                "开机自启动已切换为当前文件位置。"));
            dlg.Close();
        }

        void LaunchRegisteredAndExit()
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(registeredPath, $"{ApplicationUpdateService.RestartArgument} {Environment.ProcessId}")
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(registeredPath) ?? ""
                });
                dlg.Close();
                requestExit?.Invoke();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    dlg,
                    L.T($"Не удалось запустить копию из автозапуска: {ex.Message}", $"Could not launch startup copy: {ex.Message}", $"无法启动自启目录中的副本：{ex.Message}"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        if (action == StartupSyncAction.PromptDuplicateNewer)
        {
            AddActionBtn(
                L.T(
                    "Обновить копию в автозапуске этим файлом и перезапустить оттуда",
                    "Update the installed Startup copy with this file and relaunch from there",
                    "使用当前文件更新自启目录中的版本并从该目录重启"),
                () =>
                {
                    if (TryReplaceRegisteredCopy(registeredPath, currentPath, out string? error))
                    {
                        dlg.Close();
                        try
                        {
                            using var _ = Process.Start(new ProcessStartInfo(registeredPath, $"{ApplicationUpdateService.RestartArgument} {Environment.ProcessId}")
                            {
                                UseShellExecute = true,
                                WorkingDirectory = Path.GetDirectoryName(registeredPath) ?? ""
                            });
                            requestExit?.Invoke();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(
                                L.T($"Файл обновлён, но не удалось перезапустить: {ex.Message}", $"Updated, but failed to relaunch: {ex.Message}", $"文件已更新，但重启失败：{ex.Message}"),
                                "MagicTray",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                        }
                    }
                    else
                    {
                        MessageBox.Show(
                            dlg,
                            L.T($"Не удалось обновить файл по пути автозапуска: {error}", $"Failed to update startup executable: {error}", $"无法更新自启目录文件：{error}"),
                            "MagicTray",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                    }
                },
                tag: "primary");

            AddActionBtn(
                L.T("Переключить автозапуск на текущую папку", "Switch Startup to this folder", "将开机自启切换到当前目录"),
                SwitchStartupToCurrent);
        }
        else if (action == StartupSyncAction.PromptDuplicateOlder)
        {
            AddActionBtn(
                L.T("Запустить более новую версию из папки автозапуска", "Launch the newer version from Startup folder", "运行自启目录中的较新版本"),
                LaunchRegisteredAndExit,
                tag: "primary");

            AddActionBtn(
                L.T("Переключить автозапуск на текущую копию", "Switch Startup to the current copy", "将开机自启切换到当前副本"),
                SwitchStartupToCurrent);
        }
        else
        {
            AddActionBtn(
                L.T("Переключить автозапуск на текущую папку", "Switch Startup to this folder", "将开机自启切换到当前目录"),
                SwitchStartupToCurrent,
                tag: "primary");

            AddActionBtn(
                L.T("Запустить копию из папки автозапуска", "Launch copy from Startup folder", "运行自启目录中的副本"),
                LaunchRegisteredAndExit);
        }

        AddActionBtn(
            L.T("Оставить как есть", "Keep as is", "保持不变"),
            () => dlg.Close());

        dlg.Controls.Add(root);
        ThemePalette.Apply(dlg);
        ThemePalette.ClampFormToWorkingArea(dlg);
        dlg.ShowDialog();
    }

    private static bool TryReplaceRegisteredCopy(string registeredPath, string currentPath, out string? error)
    {
        error = null;
        string? backupPath = null;
        try
        {
            string? targetDir = Path.GetDirectoryName(registeredPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            backupPath = Path.Combine(
                targetDir ?? ".",
                Path.GetFileNameWithoutExtension(registeredPath) + ".prev.exe");

            if (File.Exists(registeredPath))
                File.Copy(registeredPath, backupPath, overwrite: true);

            File.Copy(currentPath, registeredPath, overwrite: true);
            AppLog.Info($"StartupManager: updated registered binary at '{registeredPath}' from '{currentPath}'");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try
            {
                if (!string.IsNullOrWhiteSpace(backupPath) && File.Exists(backupPath) && !File.Exists(registeredPath))
                    File.Copy(backupPath, registeredPath, overwrite: true);
            }
            catch
            {
            }
            return false;
        }
    }

    internal static string ExpandNotifyIconPath(string? notifyIconPath, string? programFiles = null, string? programFilesX86 = null)
    {
        if (string.IsNullOrWhiteSpace(notifyIconPath))
            return string.Empty;

        string trimmed = notifyIconPath.Trim();
        if (trimmed.StartsWith(ProgramFilesX64Guid, StringComparison.OrdinalIgnoreCase))
        {
            string pf = programFiles ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return pf.TrimEnd('\\') + trimmed[ProgramFilesX64Guid.Length..];
        }
        if (trimmed.StartsWith(ProgramFilesX86Guid, StringComparison.OrdinalIgnoreCase))
        {
            string pf86 = programFilesX86 ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            return pf86.TrimEnd('\\') + trimmed[ProgramFilesX86Guid.Length..];
        }
        return trimmed;
    }

    internal static bool MatchesNotifyIconPath(string? notifyIconPath, string? currentExePath, string? programFiles = null, string? programFilesX86 = null)
    {
        if (string.IsNullOrWhiteSpace(notifyIconPath) || string.IsNullOrWhiteSpace(currentExePath))
            return false;

        string expanded = ExpandNotifyIconPath(notifyIconPath, programFiles, programFilesX86);
        return string.Equals(NormalizePath(expanded), NormalizePath(currentExePath), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryPromoteCurrentTrayIcon()
    {
        string? currentPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentPath))
            return false;

        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsPath, writable: false);
            if (root is null)
                return false;

            bool found = false;
            foreach (var subName in root.GetSubKeyNames())
            {
                string? execPath;
                object? promotedRaw;
                using (var subRo = root.OpenSubKey(subName, writable: false))
                {
                    execPath = subRo?.GetValue("ExecutablePath") as string;
                    promotedRaw = subRo?.GetValue("IsPromoted");
                }

                if (!MatchesNotifyIconPath(execPath, currentPath))
                    continue;

                if (promotedRaw is int already && already == 1)
                {
                    found = true;
                    continue;
                }

                using var subRw = root.OpenSubKey(subName, writable: true);
                if (subRw is not null)
                {
                    subRw.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    found = true;
                    AppLog.Info($"StartupManager: promoted tray icon in NotifyIconSettings ({subName})");
                }
            }
            return found;
        }
        catch (Exception ex)
        {
            AppLog.Error("StartupManager: tray icon auto-promotion failed", ex);
            return false;
        }
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch
        {
            return path.Trim().Trim('"');
        }
    }

    private static Version NormalizeThreePart(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private static string FormatVer(Version? v) => v is null ? "?" : $"v{v}";
}
