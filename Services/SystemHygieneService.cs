using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Безопасный мастер гигиены системы: отключение подтверждённой фоновой телеметрии Intel/AMD/Windows
/// и зацикленных задач планировщика по строгому белому списку с обязательным журналом отката.
/// </summary>
internal static class SystemHygieneService
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStopRight = 0x0020;
    private const uint ServiceStartRight = 0x0010;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceNoChange = 0xFFFFFFFF;
    private const uint ServiceDisabledStartType = 4;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static readonly string[] SafeHygieneServices =
    [
        "PresentMonSharedService",
        "ESRV_SVC_QUEENCREEK",
        "USER_ESRV_SVC_QUEENCREEK",
        "DSAService",
        "IntelGraphicsSoftwareService",
        "AMD Crash Defender Service",
        "AUEPLauncher",
        "DiagTrack"
    ];

    internal static readonly string[] ProtectedCriticalServices =
    [
        "ipfsvc",
        "dptf_cpu",
        "Winmgmt",
        "PlugPlay",
        "RpcSs",
        "EventLog",
        "NVDisplay.ContainerLocalSystem",
        "Audiosrv",
        "AudioEndpointBuilder",
        "FMAPOService",
        "HonorEffectService",
        "Schedule",
        "Dhcp",
        "Dnscache",
        "mpssvc"
    ];

    internal static readonly string[] SafeHygieneTasks =
    [
        @"\Microsoft\Windows\Flighting\FeatureConfig\GovernedFeatureUsageProcessing"
    ];

    private static readonly HashSet<string> SafeServiceSet = new(SafeHygieneServices, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CriticalServiceSet = new(ProtectedCriticalServices, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SafeTaskSet = new(SafeHygieneTasks, StringComparer.OrdinalIgnoreCase);

    internal sealed record HygieneItemStatus(
        string Kind, // "service" | "task"
        string Id,
        string DisplayName,
        string VendorGroup,
        string Description,
        bool Exists,
        bool IsDisabledOrStopped,
        uint? PreviousStartType);

    internal sealed class RollbackEntry
    {
        public string Kind { get; set; } = "";
        public string Id { get; set; } = "";
        public uint PreviousStartType { get; set; } = 3;
        public bool PreviousTaskEnabled { get; set; } = true;
    }

    internal sealed class RollbackState
    {
        public List<RollbackEntry> Entries { get; set; } = [];
    }

    private static string RollbackPath => AppPaths.GetDataFile("hygiene_rollback.json");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct QueryServiceConfigStruct
    {
        public uint dwServiceType;
        public uint dwStartType;
        public uint dwErrorControl;
        public IntPtr lpBinaryPathName;
        public IntPtr lpLoadOrderGroup;
        public uint dwTagId;
        public IntPtr lpDependencies;
        public IntPtr lpServiceStartName;
        public IntPtr lpDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusWin32
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryServiceConfigW(
        IntPtr hService,
        IntPtr lpServiceConfig,
        uint cbBufSize,
        out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChangeServiceConfigW(
        IntPtr hService,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string? lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword,
        string? lpDisplayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, ref ServiceStatusWin32 lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    internal static bool IsServiceSafeToManage(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return false;
        string trimmed = serviceName.Trim();
        return !CriticalServiceSet.Contains(trimmed) && SafeServiceSet.Contains(trimmed);
    }

    internal static bool IsTaskSafeToManage(string? taskPath)
        => !string.IsNullOrWhiteSpace(taskPath) && SafeTaskSet.Contains(taskPath.Trim());

    internal static RollbackState LoadRollbackState()
    {
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(RollbackPath, static s => !string.IsNullOrWhiteSpace(s));
            if (json is not null)
                return JsonSerializer.Deserialize<RollbackState>(json) ?? new RollbackState();
        }
        catch { }
        return new RollbackState();
    }

    internal static void SaveRollbackState(RollbackState state)
    {
        try
        {
            AtomicFileWriter.WriteAllTextAtomic(RollbackPath, JsonSerializer.Serialize(state, JsonOptions));
        }
        catch (Exception ex)
        {
            AppLog.Error("SystemHygieneService.SaveRollbackState failed", ex);
        }
    }

    internal static IReadOnlyList<HygieneItemStatus> ScanSafeItems()
    {
        var list = new List<HygieneItemStatus>();
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        try
        {
            foreach (string svc in SafeHygieneServices)
            {
                bool exists = false;
                uint? startType = null;
                if (scm != IntPtr.Zero)
                {
                    IntPtr hs = OpenServiceW(scm, svc, ServiceQueryConfig);
                    if (hs != IntPtr.Zero)
                    {
                        exists = true;
                        startType = QueryStartType(hs);
                        CloseServiceHandle(hs);
                    }
                }

                string group = svc switch
                {
                    "PresentMonSharedService" or "ESRV_SVC_QUEENCREEK" or "USER_ESRV_SVC_QUEENCREEK" or "DSAService" or "IntelGraphicsSoftwareService" => "Intel",
                    "AMD Crash Defender Service" or "AUEPLauncher" => "AMD",
                    _ => "Windows"
                };

                list.Add(new HygieneItemStatus(
                    Kind: "service",
                    Id: svc,
                    DisplayName: svc,
                    VendorGroup: group,
                    Description: DescribeItem(svc),
                    Exists: exists,
                    IsDisabledOrStopped: startType == ServiceDisabledStartType,
                    PreviousStartType: startType));
            }
        }
        finally
        {
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }

        foreach (string taskPath in SafeHygieneTasks)
        {
            bool exists = TryReadScheduledTaskEnabled(taskPath, out bool enabled);
            list.Add(new HygieneItemStatus(
                Kind: "task",
                Id: taskPath,
                DisplayName: Path.GetFileName(taskPath),
                VendorGroup: "Windows",
                Description: DescribeItem(taskPath),
                Exists: exists,
                IsDisabledOrStopped: exists && !enabled,
                PreviousStartType: null));
        }

        return list;
    }

    internal static int RunCli(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return 1;

        string trimmed = spec.Trim();
        if (string.Equals(trimmed, "rollback", StringComparison.OrdinalIgnoreCase))
            return RollbackAllDirect() ? 0 : 1;

        if (trimmed.StartsWith("enable:", StringComparison.OrdinalIgnoreCase))
        {
            var enableParts = trimmed["enable:".Length..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return ApplyEnableDirect(enableParts) ? 0 : 1;
        }

        var parts = trimmed.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ApplyDisableDirect(parts) ? 0 : 1;
    }

    internal static async Task<bool> ApplySelectedDisableAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return true;
        string spec = string.Join('|', ids);
        if (ExtendedTools.IsAdmin())
            return ApplyDisableDirect(ids);
        return await PrivilegedHardware.TryRunHygieneTaskAsync(spec, Elevation.Interactive);
    }

    internal static async Task<bool> ApplySelectedEnableAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
            return true;
        string spec = "enable:" + string.Join('|', ids);
        if (ExtendedTools.IsAdmin())
            return ApplyEnableDirect(ids);
        return await PrivilegedHardware.TryRunHygieneTaskAsync(spec, Elevation.Interactive);
    }

    internal static async Task<bool> RollbackAllAsync()
    {
        if (ExtendedTools.IsAdmin())
            return RollbackAllDirect();
        return await PrivilegedHardware.TryRunHygieneTaskAsync("rollback", Elevation.Interactive);
    }

    internal static bool ApplyDisableDirect(IEnumerable<string> ids)
    {
        const int ErrorServiceDoesNotExist = 1060;
        var state = LoadRollbackState();
        bool changed = false;
        bool allOk = true;
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        try
        {
            foreach (string rawId in ids)
            {
                if (IsServiceSafeToManage(rawId))
                {
                    if (scm == IntPtr.Zero)
                    {
                        allOk = false;
                        continue;
                    }
                    IntPtr hs = OpenServiceW(scm, rawId, ServiceQueryConfig | ServiceChangeConfig | ServiceQueryStatus | ServiceStopRight);
                    if (hs == IntPtr.Zero)
                    {
                        if (Marshal.GetLastWin32Error() != ErrorServiceDoesNotExist)
                            allOk = false;
                        continue;
                    }
                    try
                    {
                        uint? curStart = QueryStartType(hs);
                        if (curStart.HasValue && curStart.Value != ServiceDisabledStartType)
                        {
                            if (ChangeServiceConfigW(hs, ServiceNoChange, ServiceDisabledStartType, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null))
                            {
                                var st = new ServiceStatusWin32();
                                ControlService(hs, ServiceControlStop, ref st);
                                if (!state.Entries.Any(e => e.Kind == "service" && e.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase)))
                                {
                                    state.Entries.Add(new RollbackEntry
                                    {
                                        Kind = "service",
                                        Id = rawId,
                                        PreviousStartType = curStart.Value
                                    });
                                }
                                changed = true;
                            }
                            else
                            {
                                allOk = false;
                            }
                        }
                    }
                    finally { CloseServiceHandle(hs); }
                }
                else if (IsTaskSafeToManage(rawId))
                {
                    if (TryReadScheduledTaskEnabled(rawId, out bool prevEnabled) && prevEnabled)
                    {
                        if (TrySetScheduledTaskEnabled(rawId, enabled: false))
                        {
                            if (!state.Entries.Any(e => e.Kind == "task" && e.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase)))
                            {
                                state.Entries.Add(new RollbackEntry
                                {
                                    Kind = "task",
                                    Id = rawId,
                                    PreviousTaskEnabled = true
                                });
                            }
                            changed = true;
                        }
                        else
                        {
                            allOk = false;
                        }
                    }
                }
            }
        }
        finally
        {
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }

        if (changed)
            SaveRollbackState(state);
        return allOk;
    }

    internal static bool ApplyEnableDirect(IEnumerable<string> ids)
    {
        const int ErrorServiceDoesNotExist = 1060;
        var state = LoadRollbackState();
        bool stateModified = false;
        bool allOk = true;
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        try
        {
            foreach (string rawId in ids)
            {
                if (IsServiceSafeToManage(rawId))
                {
                    if (scm == IntPtr.Zero)
                    {
                        allOk = false;
                        continue;
                    }
                    IntPtr hs = OpenServiceW(scm, rawId, ServiceChangeConfig | ServiceStartRight);
                    if (hs == IntPtr.Zero)
                    {
                        if (Marshal.GetLastWin32Error() != ErrorServiceDoesNotExist)
                            allOk = false;
                        continue;
                    }
                    try
                    {
                        var entry = state.Entries.FirstOrDefault(e => e.Kind == "service" && e.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase));
                        uint target = entry is { PreviousStartType: 2 or 3 } ? entry.PreviousStartType : 3u;
                        if (ChangeServiceConfigW(hs, ServiceNoChange, target, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null))
                        {
                            if (target == 2)
                                StartServiceW(hs, 0, IntPtr.Zero);
                            if (entry is not null && state.Entries.Remove(entry))
                                stateModified = true;
                        }
                        else
                        {
                            allOk = false;
                        }
                    }
                    finally { CloseServiceHandle(hs); }
                }
                else if (IsTaskSafeToManage(rawId))
                {
                    var entry = state.Entries.FirstOrDefault(e => e.Kind == "task" && e.Id.Equals(rawId, StringComparison.OrdinalIgnoreCase));
                    bool target = entry?.PreviousTaskEnabled ?? true;
                    if (TrySetScheduledTaskEnabled(rawId, target))
                    {
                        if (entry is not null && state.Entries.Remove(entry))
                            stateModified = true;
                    }
                    else
                    {
                        allOk = false;
                    }
                }
            }
        }
        finally
        {
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }

        if (stateModified)
            SaveRollbackState(state);
        return allOk;
    }

    internal static bool RollbackAllDirect()
    {
        const int ErrorServiceDoesNotExist = 1060;
        var state = LoadRollbackState();
        if (state.Entries.Count == 0)
            return true;

        var remaining = new List<RollbackEntry>();
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        try
        {
            foreach (var entry in state.Entries)
            {
                bool ok = true;
                if (entry.Kind == "service" && IsServiceSafeToManage(entry.Id))
                {
                    if (scm == IntPtr.Zero)
                    {
                        ok = false;
                    }
                    else
                    {
                        IntPtr hs = OpenServiceW(scm, entry.Id, ServiceChangeConfig | ServiceStartRight);
                        if (hs != IntPtr.Zero)
                        {
                            try
                            {
                                uint target = entry.PreviousStartType is 2 or 3 ? entry.PreviousStartType : 3u;
                                ok = ChangeServiceConfigW(hs, ServiceNoChange, target, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null);
                                if (ok && target == 2)
                                    StartServiceW(hs, 0, IntPtr.Zero);
                            }
                            finally { CloseServiceHandle(hs); }
                        }
                        else if (Marshal.GetLastWin32Error() != ErrorServiceDoesNotExist)
                        {
                            ok = false;
                        }
                    }
                }
                else if (entry.Kind == "task" && IsTaskSafeToManage(entry.Id))
                {
                    ok = TrySetScheduledTaskEnabled(entry.Id, entry.PreviousTaskEnabled);
                }

                if (!ok)
                    remaining.Add(entry);
            }
        }
        finally
        {
            if (scm != IntPtr.Zero) CloseServiceHandle(scm);
        }

        state.Entries = remaining;
        SaveRollbackState(state);
        return remaining.Count == 0;
    }

    private static uint? QueryStartType(IntPtr hService)
    {
        try
        {
            QueryServiceConfigW(hService, IntPtr.Zero, 0, out uint needed);
            if (needed == 0) return null;
            IntPtr buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!QueryServiceConfigW(hService, buf, needed, out _))
                    return null;
                var cfg = Marshal.PtrToStructure<QueryServiceConfigStruct>(buf);
                return cfg.dwStartType;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    private static bool TryReadScheduledTaskEnabled(string fullPath, out bool enabled)
    {
        enabled = false;
        dynamic? svc = null;
        dynamic? folder = null;
        dynamic? task = null;
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t is null) return false;
            int slash = fullPath.LastIndexOf('\\');
            string folderPath = slash > 0 ? fullPath[..slash] : "\\";
            string name = slash >= 0 ? fullPath[(slash + 1)..] : fullPath;
            svc = Activator.CreateInstance(t)!;
            svc.Connect();
            folder = svc.GetFolder(folderPath);
            task = folder.GetTask(name);
            enabled = Convert.ToBoolean(task.Enabled);
            return true;
        }
        catch { return false; }
        finally
        {
            if (task is not null && Marshal.IsComObject(task)) Marshal.FinalReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (svc is not null && Marshal.IsComObject(svc)) Marshal.FinalReleaseComObject(svc);
        }
    }

    private static bool TrySetScheduledTaskEnabled(string fullPath, bool enabled)
    {
        dynamic? svc = null;
        dynamic? folder = null;
        dynamic? task = null;
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t is null) return false;
            int slash = fullPath.LastIndexOf('\\');
            string folderPath = slash > 0 ? fullPath[..slash] : "\\";
            string name = slash >= 0 ? fullPath[(slash + 1)..] : fullPath;
            svc = Activator.CreateInstance(t)!;
            svc.Connect();
            folder = svc.GetFolder(folderPath);
            task = folder.GetTask(name);
            task.Enabled = enabled;
            return true;
        }
        catch { return false; }
        finally
        {
            if (task is not null && Marshal.IsComObject(task)) Marshal.FinalReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (svc is not null && Marshal.IsComObject(svc)) Marshal.FinalReleaseComObject(svc);
        }
    }

    private static string DescribeItem(string id) => id switch
    {
        "PresentMonSharedService" => L.T("Сборщик телеметрии кадров Intel (не нужен вне бенчмарков).", "Intel frame-time telemetry collector (unnecessary outside benchmarks).", "Intel 帧耗时遥测收集服务（非跑分场景无需后台运行）。"),
        "ESRV_SVC_QUEENCREEK" or "USER_ESRV_SVC_QUEENCREEK" => L.T("Фоновая служба Intel Energy Server Telemetry (частые опросы в простое).", "Intel Energy Server Telemetry background polling daemon.", "Intel 能耗遥测后台轮询服务。"),
        "DSAService" => L.T("Служба фоновой проверки драйверов Intel DSA (можно отключать без потери драйверов).", "Intel Driver & Support Assistant background updater.", "Intel 驱动与支持助手后台服务。"),
        "IntelGraphicsSoftwareService" => L.T("Фоновый монитор интерфейса Intel Graphics Software (драйвер дисплея работает без него).", "Intel Graphics Software background tray daemon (driver works without it).", "Intel 显卡软件界面辅助后台服务。"),
        "AMD Crash Defender Service" or "AUEPLauncher" => L.T("Служба отчётов об ошибках и телеметрии пользовательского опыта AMD.", "AMD crash-report and User Experience telemetry service.", "AMD 崩溃上报与用户体验遥测服务。"),
        "DiagTrack" => L.T("Стандартная телеметрия и диагностика Windows (Connected User Experiences).", "Windows Connected User Experiences and Telemetry service.", "Windows 连接的用户体验与遥测服务。"),
        _ => L.T("Периодически зацикливающаяся задача планировщика Windows 11 (может вызывать фон 10–15% CPU).", "Recurring Windows 11 Task Scheduler task known to loop 10–15% CPU in idle.", "Windows 11 易发生异常高 CPU 占用的循环计划任务。")
    };

    internal static Form BuildDialogForTest() => BuildFormCore(null, _ => { });

    internal static void ShowDialog(IWin32Window? owner, Action<string> notify)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = BuildFormCore(notify, _ => { });
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed && !ownerForm.Disposing)
        {
            form.TopMost = ownerForm.TopMost;
            form.StartPosition = FormStartPosition.CenterParent;
        }
        form.Shown += (_, _) =>
        {
            form.Activate();
            form.BringToFront();
        };
        _ = ThemePalette.ShowDialogSafe(form, safeOwner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form BuildFormCore(Action<string>? notify, Action<bool> _)
    {
        var form = new Form
        {
            Text = L.T("Чистка телеметрии и гигиена системы", "System Hygiene & Telemetry Wizard", "系统遥测清理与维护"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.ClientSize = new Size(ThemePalette.Scale(form, 660), ThemePalette.Scale(form, 500));
        form.MinimumSize = new Size(ThemePalette.Scale(form, 520), ThemePalette.Scale(form, 380));
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var outer = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblHeader = new Label
        {
            Text = L.T(
                "Строгий белый список проверенной телеметрии Intel / AMD / Windows. Отключение ПОСТОЯННОЕ (переживает перезагрузку, с кнопкой отката): отметьте активные для отключения или отключённые — чтобы включить обратно. Критические драйверы, Intel DTT/IPF и звук APO не затрагиваются.",
                "Strict allowlist of verified Intel / AMD / Windows telemetry services & tasks. Disabling is PERMANENT (survives reboot, with full rollback): check active items to disable or disabled items to re-enable. Core drivers, Intel DTT/IPF, and APO audio are never touched.",
                "严格采用白名单管理已确认的 Intel / AMD / Windows 遥测服务与任务。禁用操作为永久生效（重启保持，支持一键还原）：可勾选运行项禁用或勾选已禁用项重新启用。绝不触碰关键驱动、Intel DTT/IPF 与音频 APO。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 620), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        outer.Controls.Add(lblHeader, 0, 0);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        scroll.Controls.Add(stack);
        outer.Controls.Add(scroll, 0, 1);

        var footer = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var btnFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnDisable = new Button { Text = L.T("Отключить выбранное", "Disable selected", "禁用所选项"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnDisableAllActive = new Button { Text = L.T("Отключить всё активное", "Disable all active", "禁用全部运行项"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnEnable = new Button { Text = L.T("Включить выбранные", "Enable selected", "启用所选项"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnRollback = new Button { Text = L.T("↺ Откатить всё", "↺ Rollback all", "↺ 全部还原"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        btnFlow.Controls.AddRange([btnDisable, btnDisableAllActive, btnEnable, btnRollback]);

        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        footer.Controls.Add(btnFlow, 0, 0);
        footer.Controls.Add(btnClose, 1, 0);
        outer.Controls.Add(footer, 0, 2);

        form.Controls.Add(outer);
        form.CancelButton = btnClose;

        var checks = new List<(HygieneItemStatus Item, CheckBox Box)>();
        void SyncActionButtons()
        {
            int totalActiveCount = checks.Count(x => !x.Item.IsDisabledOrStopped);
            int disableCount = checks.Count(x => !x.Item.IsDisabledOrStopped && x.Box.Checked);
            int enableCount = checks.Count(x => x.Item.IsDisabledOrStopped && x.Box.Checked);
            btnDisable.Enabled = disableCount > 0;
            btnDisable.Text = disableCount > 0
                ? L.T($"Отключить выбранное ({disableCount})", $"Disable selected ({disableCount})", $"禁用所选项 ({disableCount})")
                : L.T("Отключить выбранное", "Disable selected", "禁用所选项");
            btnDisableAllActive.Enabled = totalActiveCount > 0;
            btnDisableAllActive.Text = totalActiveCount > 0
                ? L.T($"Отключить всё активное ({totalActiveCount})", $"Disable all active ({totalActiveCount})", $"禁用全部运行项 ({totalActiveCount})")
                : L.T("Всё активное отключено", "No active items", "已全部禁用");
            btnEnable.Enabled = enableCount > 0;
            btnEnable.Text = enableCount > 0
                ? L.T($"Включить выбранные ({enableCount})", $"Enable selected ({enableCount})", $"启用所选项 ({enableCount})")
                : L.T("Включить выбранные", "Enable selected", "启用所选项");
        }

        void RenderList()
        {
            stack.SuspendLayout();
            foreach (Control c in stack.Controls.Cast<Control>().ToArray()) c.Dispose();
            checks.Clear();

            var items = ScanSafeItems();
            var rollback = LoadRollbackState();
            btnRollback.Enabled = rollback.Entries.Count > 0;
            btnRollback.Text = rollback.Entries.Count > 0
                ? L.T($"↺ Откатить всё ({rollback.Entries.Count})", $"↺ Rollback all ({rollback.Entries.Count})", $"↺ 全部还原 ({rollback.Entries.Count})")
                : L.T("↺ Откатить всё", "↺ Rollback all", "↺ 全部还原");

            int cardW = Math.Max(ThemePalette.Scale(form, 400), scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - ThemePalette.Scale(form, 8));
            // Not-yet-disabled (active) services always listed first, already disabled below.
            var sortedItems = items
                .Where(i => i.Exists)
                .OrderBy(i => i.IsDisabledOrStopped ? 1 : 0)
                .ThenBy(i => i.VendorGroup, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase);

            foreach (var item in sortedItems)
            {
                var card = new Panel
                {
                    Tag = "card",
                    Width = cardW,
                    MinimumSize = new Size(cardW, 0),
                    MaximumSize = new Size(cardW, 0),
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 10, 8, 10, 8),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
                };
                var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
                var titleRow = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = true,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MaximumSize = new Size(cardW - ThemePalette.Scale(form, 24), 0),
                    Tag = "card",
                    Margin = Padding.Empty
                };
                var cb = new CheckBox
                {
                    Text = $"[{item.VendorGroup}] {item.DisplayName}",
                    Checked = !item.IsDisabledOrStopped,
                    Enabled = true,
                    AutoSize = true,
                    MaximumSize = new Size(cardW - ThemePalette.Scale(form, 120), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0)
                };
                cb.CheckedChanged += (_, _) => SyncActionButtons();
                var lblStatus = new Label
                {
                    Text = item.IsDisabledOrStopped
                        ? L.T("✓ уже отключено", "✓ disabled", "✓ 已禁用")
                        : L.T("● активно", "● active", "● 运行中"),
                    Font = ThemePalette.SmallFont,
                    Tag = item.IsDisabledOrStopped ? "success" : "warning",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(form, 0, 3, 0, 0)
                };
                titleRow.Controls.AddRange([cb, lblStatus]);
                box.Controls.Add(titleRow);
                box.Controls.Add(new Label
                {
                    Text = item.Description,
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    MaximumSize = new Size(cardW - ThemePalette.Scale(form, 36), 0),
                    Margin = ThemePalette.ScalePadding(form, 18, 2, 0, 0)
                });
                card.Controls.Add(box);
                stack.Controls.Add(card);
                checks.Add((item, cb));
            }

            if (stack.Controls.Count == 0)
            {
                stack.Controls.Add(new Label
                {
                    Text = L.T("Лишних служб из белого списка на этом ПК не обнаружено.", "No redundant allowlisted telemetry services found on this PC.", "本机未发现白名单内的冗余遥测服务。"),
                    Tag = "accent",
                    Font = ThemePalette.BoldFont,
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(form, 4, 8, 4, 8)
                });
            }
            SyncActionButtons();
            ThemePalette.Apply(stack);
            stack.ResumeLayout(true);
        }

        async Task RunDisableBatchAsync(List<string> ids)
        {
            if (ids.Count == 0) return;
            btnDisable.Enabled = false;
            btnDisableAllActive.Enabled = false;
            btnEnable.Enabled = false;
            btnRollback.Enabled = false;
            try
            {
                bool ok = await ApplySelectedDisableAsync(ids);
                if (form.IsDisposed) return;
                RenderList();
                notify?.Invoke(ok
                    ? L.T("Выбранная телеметрия отключена навсегда (доступен откат).", "Selected telemetry permanently disabled (rollback saved).", "所选遥测已永久禁用（支持一键还原）。")
                    : L.T("Не удалось применить изменения (нужны права администратора).", "Could not apply changes (admin rights required).", "未能应用更改（需要管理员权限）。"));
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                notify?.Invoke(L.T("Запрос прав администратора отменён.", "Administrator prompt cancelled.", "已取消管理员授权。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("SystemHygiene disable failed", ex);
                notify?.Invoke(ex.Message);
            }
            finally
            {
                if (!form.IsDisposed)
                    SyncActionButtons();
            }
        }

        btnDisable.Click += async (_, _) =>
        {
            var ids = checks.Where(x => !x.Item.IsDisabledOrStopped && x.Box.Checked).Select(x => x.Item.Id).ToList();
            await RunDisableBatchAsync(ids);
        };

        btnDisableAllActive.Click += async (_, _) =>
        {
            var ids = checks.Where(x => !x.Item.IsDisabledOrStopped).Select(x => x.Item.Id).ToList();
            await RunDisableBatchAsync(ids);
        };

        btnEnable.Click += async (_, _) =>
        {
            var ids = checks.Where(x => x.Item.IsDisabledOrStopped && x.Box.Checked).Select(x => x.Item.Id).ToList();
            if (ids.Count == 0) return;
            btnDisable.Enabled = false;
            btnDisableAllActive.Enabled = false;
            btnEnable.Enabled = false;
            btnRollback.Enabled = false;
            try
            {
                bool ok = await ApplySelectedEnableAsync(ids);
                if (form.IsDisposed) return;
                RenderList();
                notify?.Invoke(ok
                    ? L.T("Выбранные службы/задачи включены.", "Selected services/tasks re-enabled.", "所选服务与计划任务已重新启用。")
                    : L.T("Не удалось включить выбранное (нужны права администратора).", "Could not enable selected items (admin rights required).", "未能启用所选项（需要管理员权限）。"));
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                notify?.Invoke(L.T("Запрос прав администратора отменён.", "Administrator prompt cancelled.", "已取消管理员授权。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("SystemHygiene enable failed", ex);
                notify?.Invoke(ex.Message);
            }
            finally
            {
                if (!form.IsDisposed)
                    SyncActionButtons();
            }
        };

        btnRollback.Click += async (_, _) =>
        {
            btnRollback.Enabled = false;
            btnDisable.Enabled = false;
            btnDisableAllActive.Enabled = false;
            btnEnable.Enabled = false;
            try
            {
                bool ok = await RollbackAllAsync();
                if (form.IsDisposed) return;
                RenderList();
                notify?.Invoke(ok
                    ? L.T("Настройки служб и задач восстановлены.", "Service & task settings restored.", "服务与计划任务设置已还原。")
                    : L.T("Не удалось выполнить полный откат (нужны права администратора).", "Could not rollback all entries (admin rights required).", "未能完全还原（需要管理员权限）。"));
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                notify?.Invoke(L.T("Запрос прав администратора отменён.", "Administrator prompt cancelled.", "已取消管理员授权。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("SystemHygiene rollback failed", ex);
                notify?.Invoke(ex.Message);
            }
            finally
            {
                if (!form.IsDisposed)
                    SyncActionButtons();
            }
        };

        RenderList();
        int lastHygieneScrollW = -1;
        void SyncHygieneResponsiveWidths()
        {
            if (form.IsDisposed || scroll.IsDisposed || stack.IsDisposed) return;
            int w = scroll.ClientSize.Width;
            if (w <= 40 || w == lastHygieneScrollW) return;
            lastHygieneScrollW = w;
            int cardW = Math.Max(ThemePalette.Scale(form, 400), w - SystemInformation.VerticalScrollBarWidth - ThemePalette.Scale(form, 8));
            stack.SuspendLayout();
            try
            {
                foreach (Control c in stack.Controls)
                {
                    if (c is Panel p && Equals(p.Tag, "card"))
                    {
                        p.MinimumSize = new Size(cardW, 0);
                        p.MaximumSize = new Size(cardW, 0);
                        p.Width = cardW;
                        foreach (Control sub in p.Controls)
                        {
                            if (sub is FlowLayoutPanel flp)
                            {
                                foreach (Control itemCtrl in flp.Controls)
                                {
                                    if (itemCtrl is Label desc)
                                        desc.MaximumSize = new Size(Math.Max(200, cardW - ThemePalette.Scale(form, 36)), 0);
                                    else if (itemCtrl is FlowLayoutPanel titleRow)
                                        titleRow.MaximumSize = new Size(Math.Max(200, cardW - ThemePalette.Scale(form, 24)), 0);
                                }
                            }
                        }
                    }
                }
            }
            finally
            {
                stack.ResumeLayout(true);
            }
        }
        scroll.Resize += (_, _) => SyncHygieneResponsiveWidths();
        form.SizeChanged += (_, _) =>
        {
            if (form.IsDisposed || outer.IsDisposed || form.WindowState == FormWindowState.Minimized) return;
            int hdrW = Math.Max(ThemePalette.Scale(form, 320), outer.ClientSize.Width - ThemePalette.Scale(form, 12));
            if (lblHeader.MaximumSize.Width != hdrW)
                lblHeader.MaximumSize = new Size(hdrW, 0);
        };

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            lblHeader.MaximumSize = new Size(Math.Max(ThemePalette.Scale(form, 320), outer.ClientSize.Width - ThemePalette.Scale(form, 12)), 0);
            RenderList();
            SyncHygieneResponsiveWidths();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            lastHygieneScrollW = -1;
            SyncHygieneResponsiveWidths();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }
}
