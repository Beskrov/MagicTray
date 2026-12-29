using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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
    private const string ElevatedStartupTaskName = "MagicTray Elevated Startup";
    private const string BuiltinUsersGroupSid = "S-1-5-32-545";
    internal const int TaskLogonInteractiveToken = 3;
    internal const int TaskLogonGroup = 4;

    internal static (string? GroupId, string? UserId, int? PrincipalLogonType, int RegisterLogonType) ResolveElevatedTaskPrincipal(
        bool useSharedUsersGroup,
        string currentUserName)
        => useSharedUsersGroup
            ? (BuiltinUsersGroupSid, null, null, TaskLogonGroup)
            : (null, currentUserName, TaskLogonInteractiveToken, TaskLogonInteractiveToken);
    // Strict SEC-30 ACL blocking is deferred to v1.9.0 (Inno Setup installer in Program Files).
    internal const bool EnforceElevatedTaskAcl = false;

    private const string AuthenticatedUsersSid = "S-1-5-11";
    private const string EveryoneSid = "S-1-1-0";
    private const string NotifyIconSettingsPath = @"Control Panel\NotifyIconSettings";
    private const string ProgramFilesX64Guid = "{6D809377-6AF0-444B-8957-A3773F02200E}";
    private const string ProgramFilesX86Guid = "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

    private static string LegacyShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MagicTray.lnk");

    internal static bool IsInteractiveDesktopPresent() => FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero;

    internal static bool IsBlockedByPortableMode(bool? isPortableOverride = null)
        => isPortableOverride ?? AppPaths.IsPortable;

    internal static string PortableStartupBlockedMessage => L.T(
        "В портативном режиме с флешки автозапуск и фоновая задача отключены, чтобы не оставлять следов в системе.",
        "In portable USB mode, autostart and the background task are disabled to leave no traces on the PC.",
        "在 U 盘便携模式下，开机自启与后台任务已禁用，以免在系统留下痕迹。");

    internal static bool IsEnabledForMode(bool? isPortableOverride = null)
    {
        if (IsBlockedByPortableMode(isPortableOverride))
            return false;

        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return key?.GetValue(ValueName) is string
            || File.Exists(LegacyShortcutPath)
            || IsElevatedStartupTaskInstalled();
    }

    internal static bool IsEnabled => IsEnabledForMode();

    private static int _elevatedTaskRefreshInFlight;

    /// <summary>Неблокирующая проверка автозапуска для UI: COM Task Scheduler обновляется только в фоне.</summary>
    internal static bool IsEnabledCached
    {
        get
        {
            if (IsBlockedByPortableMode())
                return false;

            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key?.GetValue(ValueName) is string || File.Exists(LegacyShortcutPath))
                return true;

            long now = Environment.TickCount64;
            long cachedAt = Interlocked.Read(ref _elevatedTaskCacheTick);
            if ((cachedAt == 0 || (now - cachedAt) >= ElevatedTaskCacheTtlMs)
                && Interlocked.CompareExchange(ref _elevatedTaskRefreshInFlight, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    try { _ = IsElevatedStartupTaskInstalled(); }
                    catch { }
                    finally { Interlocked.Exchange(ref _elevatedTaskRefreshInFlight, 0); }
                });
            }
            return _elevatedTaskCached;
        }
    }

    private static long _elevatedTaskCacheTick;
    private static bool _elevatedTaskCached;
    private const long ElevatedTaskCacheTtlMs = 60_000;

    internal static void InvalidateElevatedTaskCache()
    {
        Interlocked.Exchange(ref _elevatedTaskCacheTick, 0);
    }

    internal static bool IsElevatedStartupTaskInstalled()
    {
        if (IsBlockedByPortableMode())
            return false;

        long now = Environment.TickCount64;
        long cachedAt = Interlocked.Read(ref _elevatedTaskCacheTick);
        if (cachedAt != 0 && (now - cachedAt) < ElevatedTaskCacheTtlMs)
            return _elevatedTaskCached;

        dynamic? service = null;
        dynamic? folder = null;
        dynamic? task = null;
        bool installed = false;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null)
                return false;
            service = Activator.CreateInstance(serviceType)!;
            service.Connect();
            folder = service.GetFolder("\\");
            task = folder.GetTask(ElevatedStartupTaskName);
            installed = Convert.ToBoolean(task.Enabled);
        }
        catch
        {
            installed = false;
        }
        finally
        {
            if (task is not null && Marshal.IsComObject(task)) Marshal.FinalReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (service is not null && Marshal.IsComObject(service)) Marshal.FinalReleaseComObject(service);
        }
        _elevatedTaskCached = installed;
        Interlocked.Exchange(ref _elevatedTaskCacheTick, now == 0 ? 1 : now);
        return installed;
    }

    internal static bool SetElevatedStartupTask(bool enabled)
        => SetElevatedStartupTask(enabled, restoreNormalRun: true);

    internal static bool SetElevatedStartupTask(bool enabled, bool restoreNormalRun)
    {
        if (IsBlockedByPortableMode())
        {
            AppLog.Info("StartupManager.SetElevatedStartupTask blocked in portable mode.");
            return false;
        }

        dynamic? service = null;
        dynamic? folder = null;
        dynamic? definition = null;
        dynamic? trigger = null;
        dynamic? action = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service")
                ?? throw new InvalidOperationException("Windows Task Scheduler is unavailable.");
            service = Activator.CreateInstance(serviceType)!;
            service.Connect();
            folder = service.GetFolder("\\");

            if (!enabled)
            {
                bool wasInstalled = false;
                try
                {
                    var existing = folder.GetTask(ElevatedStartupTaskName);
                    if (existing is not null && Marshal.IsComObject(existing))
                        Marshal.FinalReleaseComObject(existing);
                    wasInstalled = true;
                }
                catch { }
                try { folder.DeleteTask(ElevatedStartupTaskName, 0); } catch { }
                HardwareSettings.ElevatedStartupTaskEnabled = false;
                InvalidateElevatedTaskCache();
                if (wasInstalled && restoreNormalRun)
                {
                    string? exe = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exe) && !IsTemporaryOrDownloadsPath(exe))
                    {
                        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, true);
                        key?.SetValue(ValueName, $"\"{exe}\"");
                    }
                }
                return true;
            }

            string executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("Could not determine MagicTray.exe path.");
            // Strict SEC-30 ACL blocking is deferred to v1.9.0 (Inno Setup installer in Program Files).

            bool useSharedUsersGroup = IsSharedNonUserProfilePath(executable);
            definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "MagicTray elevated autostart without UAC";
            var principal = ResolveElevatedTaskPrincipal(useSharedUsersGroup, WindowsIdentity.GetCurrent().Name);
            if (principal.GroupId is not null)
            {
                definition.Principal.GroupId = principal.GroupId;
            }
            else
            {
                definition.Principal.UserId = principal.UserId;
                if (principal.PrincipalLogonType is { } lt)
                    definition.Principal.LogonType = lt;
            }
            definition.Principal.RunLevel = 1;  // Highest
            definition.Settings.Enabled = true;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Settings.Priority = 5; // Normal (Task Scheduler default is 7 = Below Normal)
            definition.Settings.MultipleInstances = 2; // IgnoreNew
            definition.Settings.RestartCount = 3;
            definition.Settings.RestartInterval = "PT1M";

            trigger = definition.Triggers.Create(9); // TASK_TRIGGER_LOGON
            if (!useSharedUsersGroup)
                trigger.UserId = WindowsIdentity.GetCurrent().Name;

            action = definition.Actions.Create(0);
            action.Path = executable;
            action.Arguments = string.Empty;

            folder.RegisterTaskDefinition(ElevatedStartupTaskName, definition, 6, null, null, principal.RegisterLogonType, null);
            HardwareSettings.ElevatedStartupTaskEnabled = true;
            InvalidateElevatedTaskCache();

            // Удаляем обычный Run и ярлык, чтобы при входе не запускались две копии.
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, true);
                key?.DeleteValue(ValueName, false);
                if (File.Exists(LegacyShortcutPath))
                    File.Delete(LegacyShortcutPath);
            }
            catch { }

            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"StartupManager.SetElevatedStartupTask({enabled}) failed", ex);
            return false;
        }
        finally
        {
            if (action is not null && Marshal.IsComObject(action)) Marshal.FinalReleaseComObject(action);
            if (trigger is not null && Marshal.IsComObject(trigger)) Marshal.FinalReleaseComObject(trigger);
            if (definition is not null && Marshal.IsComObject(definition)) Marshal.FinalReleaseComObject(definition);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (service is not null && Marshal.IsComObject(service)) Marshal.FinalReleaseComObject(service);
        }
    }

    internal static void LaunchNonElevated(string target, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(target))
            return;

        if (ExtendedTools.IsAdmin())
        {
            try
            {
                var shellWindowsType = Type.GetTypeFromProgID("Shell.Application");
                if (shellWindowsType is not null)
                {
                    // Через explorer/ShellWindows: ShellExecute выполняется в контексте оболочки рабочего стола.
                    var windowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
                    if (windowsType is not null)
                    {
                        dynamic? shellWindows = null;
                        dynamic? desktopWindow = null;
                        dynamic? doc = null;
                        dynamic? app = null;
                        try
                        {
                            shellWindows = Activator.CreateInstance(windowsType);
                            desktopWindow = shellWindows?.FindWindowSW(0, Type.Missing, 8 /* SWC_DESKTOP */, out int _, 1 /* SWFO_NEEDDISPATCH */);
                            if (desktopWindow is not null)
                            {
                                doc = desktopWindow.Document;
                                app = doc?.Application;
                                if (app is not null)
                                {
                                    app.ShellExecute(target, arguments ?? string.Empty, string.Empty, "open", 1);
                                    return;
                                }
                            }
                        }
                        finally
                        {
                            if (app is not null && Marshal.IsComObject(app)) Marshal.FinalReleaseComObject(app);
                            if (doc is not null && Marshal.IsComObject(doc)) Marshal.FinalReleaseComObject(doc);
                            if (desktopWindow is not null && Marshal.IsComObject(desktopWindow)) Marshal.FinalReleaseComObject(desktopWindow);
                            if (shellWindows is not null && Marshal.IsComObject(shellWindows)) Marshal.FinalReleaseComObject(shellWindows);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Info($"LaunchNonElevated COM fallback for '{target}': {ex.Message}");
            }
        }

        try
        {
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (!string.IsNullOrWhiteSpace(arguments))
                psi.Arguments = arguments;
            Process.Start(psi);
        }
        catch { }
    }

    internal static bool IsSharedNonUserProfilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            string full = Path.GetFullPath(path);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                string normProfile = Path.GetFullPath(userProfile).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(normProfile, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return !IsTemporaryOrDownloadsPath(full);
        }
        catch
        {
            return false;
        }
    }

    internal static bool HasUnsafeWriteAce(IEnumerable<(string Sid, FileSystemRights Rights, AccessControlType Type)> rules, out string? offendingSid)
    {
        const FileSystemRights dangerousRights =
            FileSystemRights.WriteData
            | FileSystemRights.AppendData
            | FileSystemRights.WriteExtendedAttributes
            | FileSystemRights.WriteAttributes
            | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership;

        foreach (var (sid, rights, type) in rules)
        {
            if (type != AccessControlType.Allow)
                continue;
            if (!string.Equals(sid, EveryoneSid, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(sid, BuiltinUsersGroupSid, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(sid, AuthenticatedUsersSid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if ((rights & dangerousRights) != 0)
            {
                offendingSid = sid;
                return true;
            }
        }

        offendingSid = null;
        return false;
    }

    internal static bool IsPathSafeForElevatedTask(string? executablePath, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
        {
            reason = "Executable path is not fully qualified.";
            return false;
        }

        string fullExe;
        try
        {
            fullExe = Path.GetFullPath(executablePath);
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }

        if (IsTemporaryOrDownloadsPath(fullExe))
        {
            reason = "Executable is located in Temp or Downloads.";
            return false;
        }

        if (!IsSharedNonUserProfilePath(fullExe))
        {
            reason = "Executable is located inside a user-writable profile directory.";
            return false;
        }

        string? dir = Path.GetDirectoryName(fullExe);
        if (string.IsNullOrWhiteSpace(dir))
        {
            reason = "Executable directory is empty.";
            return false;
        }

        if (!CheckObjectAclSafe(dir, isDirectory: true, out reason))
            return false;

        if (File.Exists(fullExe) && !CheckObjectAclSafe(fullExe, isDirectory: false, out reason))
            return false;

        return true;
    }

    private static bool CheckObjectAclSafe(string path, bool isDirectory, out string reason)
    {
        reason = string.Empty;
        try
        {
            FileSystemSecurity security = isDirectory
                ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Access);

            var rules = new List<(string Sid, FileSystemRights Rights, AccessControlType Type)>();
            foreach (AuthorizationRule rawRule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
            {
                if (rawRule is FileSystemAccessRule fsRule && fsRule.IdentityReference is SecurityIdentifier sid)
                    rules.Add((sid.Value, fsRule.FileSystemRights, fsRule.AccessControlType));
            }

            if (HasUnsafeWriteAce(rules, out string? offendingSid))
            {
                reason = $"Path '{path}' grants write/modify access to non-admin SID {offendingSid}.";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = $"Could not verify ACL on '{path}': {ex.Message}";
            return false;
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
        if (IsBlockedByPortableMode())
            return null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            string? runPath = ExtractExecutablePath(key?.GetValue(ValueName) as string);
            if (!string.IsNullOrWhiteSpace(runPath))
                return runPath;

            if (IsElevatedStartupTaskInstalled())
                return GetElevatedStartupTaskExecutablePath();
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? GetElevatedStartupTaskExecutablePath()
    {
        dynamic? service = null;
        dynamic? folder = null;
        dynamic? task = null;
        dynamic? definition = null;
        dynamic? action = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null)
                return null;
            service = Activator.CreateInstance(serviceType)!;
            service.Connect();
            folder = service.GetFolder("\\");
            task = folder.GetTask(ElevatedStartupTaskName);
            definition = task.Definition;
            if (definition.Actions.Count < 1)
                return null;
            action = definition.Actions.Item(1);
            return ExtractExecutablePath(Convert.ToString(action.Path));
        }
        catch
        {
            return null;
        }
        finally
        {
            if (action is not null && Marshal.IsComObject(action)) Marshal.FinalReleaseComObject(action);
            if (definition is not null && Marshal.IsComObject(definition)) Marshal.FinalReleaseComObject(definition);
            if (task is not null && Marshal.IsComObject(task)) Marshal.FinalReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (service is not null && Marshal.IsComObject(service)) Marshal.FinalReleaseComObject(service);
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

    internal static bool TrySetEnabled(bool enabled, bool? isPortableOverride = null)
    {
        if (IsBlockedByPortableMode(isPortableOverride))
        {
            AppLog.Info("StartupManager.TrySetEnabled blocked in portable mode.");
            return false;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, true);
        if (enabled)
        {
            var executable = Environment.ProcessPath
                ?? throw new InvalidOperationException(L.T("Не удалось определить путь приложения.", "Could not determine application path.", "无法获取应用程序路径。"));
            if (IsTemporaryOrDownloadsPath(executable))
                AppLog.Info($"StartupManager WARNING: registering transient path in HKCU Run: {executable}");
            if (IsElevatedStartupTaskInstalled())
            {
                if (SetElevatedStartupTask(true, restoreNormalRun: false))
                {
                    key.DeleteValue(ValueName, false);
                    return true;
                }
            }
            string runCmd = $"\"{executable}\"";
            key.SetValue(ValueName, runCmd);
        }
        else
        {
            key.DeleteValue(ValueName, false);
            File.Delete(LegacyShortcutPath);
            if (IsElevatedStartupTaskInstalled())
                SetElevatedStartupTask(false, restoreNormalRun: false);
            InvalidateElevatedTaskCache();
        }
        return true;
    }

    internal static void SetEnabled(bool enabled)
        => _ = TrySetEnabled(enabled);

    internal static void ReconcileOnStartup(Action<string>? notify, Action? requestExit)
    {
        if (IsBlockedByPortableMode())
            return;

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
                using var _ = Process.Start(new ProcessStartInfo(registeredPath, AppPaths.AppendPortableArg($"{ApplicationUpdateService.RestartArgument} {Environment.ProcessId}"))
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
        => TryPromoteCurrentTrayIcon(isPortableOverride: null);

    internal static bool TryPromoteCurrentTrayIcon(bool? isPortableOverride)
    {
        if (IsBlockedByPortableMode(isPortableOverride))
            return false;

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
