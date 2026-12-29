// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MagicTray;

internal enum StandbyConnectivityMode
{
    Disabled = 0,
    Enabled = 1,
    WindowsManaged = 2
}

internal readonly record struct PowerRequestItem(
    string Category,
    string Caller,
    string Reason);

internal readonly record struct WakeAuditReport(
    string LastWakeSummary,
    IReadOnlyList<string> LastWakeDetails,
    IReadOnlyList<PowerRequestItem> ActiveRequests,
    IReadOnlyList<string> WakeArmedDevices,
    bool RequestsRequiresAdmin,
    StandbyConnectivityMode DcStandbyNetwork,
    DateTime CapturedAt);

/// <summary>
/// Modern Standby (S0) helper: manages GUID_CONNECTIVITY_IN_STANDBY natively via powrprof.dll
/// and parses powercfg /requests, /lastwake, and /devicequery wake_armed into user-readable items.
/// </summary>
internal static class ModernStandbyService
{
    internal static readonly Guid SubNone = new("fea3413e-7e05-4911-9a71-700331f1c294");
    internal static readonly Guid GuidConnectivityInStandby = new("f15576e8-98b7-4186-b944-eafa664402d9");


    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRoot, out IntPtr activeGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);

    internal static StandbyConnectivityMode NormalizeConnectivityMode(uint raw) => raw switch
    {
        0 => StandbyConnectivityMode.Disabled,
        1 => StandbyConnectivityMode.Enabled,
        _ => StandbyConnectivityMode.WindowsManaged
    };

    internal static string FormatConnectivityMode(StandbyConnectivityMode mode) => mode switch
    {
        StandbyConnectivityMode.Disabled => L.T("Отключить", "Disabled", "断开"),
        StandbyConnectivityMode.Enabled => L.T("Включить", "Enabled", "开启"),
        _ => L.T("Авто (Windows)", "Auto (Windows)", "自动（Windows）")
    };

    internal static StandbyConnectivityMode GetConnectivityInStandby(bool onAc = false)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
            return StandbyConnectivityMode.WindowsManaged;
        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
            Guid sub = SubNone;
            Guid setting = GuidConnectivityInStandby;
            uint res = onAc
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out val);
            return res == 0 ? NormalizeConnectivityMode(val) : StandbyConnectivityMode.WindowsManaged;
        }
        catch
        {
            return StandbyConnectivityMode.WindowsManaged;
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    internal static bool SetConnectivityInStandby(StandbyConnectivityMode mode, bool onAc = false)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
            return false;
        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
            Guid sub = SubNone;
            Guid setting = GuidConnectivityInStandby;
            uint value = (uint)mode;
            uint writeRes = onAc
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
            if (writeRes != 0)
                return false;
            return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("SetConnectivityInStandby failed", ex);
            return false;
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    internal static WakeAuditReport CaptureAuditReport(Func<string, string>? runPowerCfgOverride = null)
    {
        Func<string, string> run = runPowerCfgOverride ?? RunPowerCfg;
        string requestsRaw = run("/requests");
        string lastWakeRaw = run("/lastwake");
        string wakeArmedRaw = run("/devicequery wake_armed");

        var (items, requiresAdmin) = ParsePowerRequests(requestsRaw);
        var (summary, details) = ParseLastWake(lastWakeRaw);
        var armed = ParseWakeArmedDevices(wakeArmedRaw);

        return new WakeAuditReport(
            LastWakeSummary: summary,
            LastWakeDetails: details,
            ActiveRequests: items,
            WakeArmedDevices: armed,
            RequestsRequiresAdmin: requiresAdmin,
            DcStandbyNetwork: GetConnectivityInStandby(onAc: false),
            CapturedAt: DateTime.Now);
    }

    internal static (IReadOnlyList<PowerRequestItem> Items, bool RequiresAdmin) ParsePowerRequests(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return ([], false);

        if (rawOutput.Contains("administrator privileges", StringComparison.OrdinalIgnoreCase)
            || rawOutput.Contains("elevated command prompt", StringComparison.OrdinalIgnoreCase)
            || rawOutput.Contains("требуются права администратора", StringComparison.OrdinalIgnoreCase)
            || rawOutput.Contains("повышенными правами", StringComparison.OrdinalIgnoreCase)
            || rawOutput.Contains("管理员权限", StringComparison.OrdinalIgnoreCase))
        {
            return ([], true);
        }

        var items = new List<PowerRequestItem>();
        string currentCategory = string.Empty;
        string? pendingCaller = null;

        void FlushPending(string reason)
        {
            if (pendingCaller is not null)
            {
                items.Add(new PowerRequestItem(currentCategory, pendingCaller, reason));
                pendingCaller = null;
            }
        }

        foreach (string rawLine in rawOutput.Split(['\r', '\n']))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (line.EndsWith(':') && line.Length <= 24 && !line.Contains('[') && !line.Contains('\\'))
            {
                FlushPending(string.Empty);
                currentCategory = line[..^1].Trim().ToUpperInvariant();
                continue;
            }

            if (IsNoneLine(line))
            {
                FlushPending(string.Empty);
                continue;
            }

            if (line.StartsWith('[') && line.Contains(']'))
            {
                FlushPending(string.Empty);
                pendingCaller = line;
            }
            else if (pendingCaller is not null)
            {
                FlushPending(line);
            }
        }

        FlushPending(string.Empty);
        return (items, false);
    }

    internal static (string Summary, IReadOnlyList<string> Details) ParseLastWake(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return (
                L.T("Данные о последнем пробуждении недоступны.", "No last-wake information available.", "暂无上次唤醒记录。"),
                []);
        }

        var details = new List<string>();
        string? friendlyName = null;
        string? description = null;
        string? wakeType = null;
        bool hasZeroCount = false;

        foreach (string rawLine in rawOutput.Split(['\r', '\n']))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (line.Contains("Wake History Count - 0", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Счетчик журнала пробуждений - 0", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Счётчик журнала пробуждений - 0", StringComparison.OrdinalIgnoreCase)
                || line.Contains("计数 - 0", StringComparison.OrdinalIgnoreCase))
            {
                hasZeroCount = true;
            }

            int colon = line.IndexOf(':');
            if (colon > 0 && colon < line.Length - 1)
            {
                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();
                if (val.Length == 0)
                    continue;

                if (key.Contains("Friendly Name", StringComparison.OrdinalIgnoreCase)
                    || key.Contains("Понятное имя", StringComparison.OrdinalIgnoreCase))
                    friendlyName = val;
                else if (key.Contains("Description", StringComparison.OrdinalIgnoreCase)
                         || key.Contains("Описание", StringComparison.OrdinalIgnoreCase))
                    description = val;
                else if (key.Equals("Type", StringComparison.OrdinalIgnoreCase)
                         || key.Equals("Тип", StringComparison.OrdinalIgnoreCase))
                    wakeType = val;

                if (!key.Contains("Instance Path", StringComparison.OrdinalIgnoreCase)
                    && !key.Contains("Путь экземпляра", StringComparison.OrdinalIgnoreCase))
                {
                    details.Add($"{key}: {val}");
                }
            }
            else if (!hasZeroCount)
            {
                details.Add(line);
            }
        }

        if (hasZeroCount)
        {
            return (
                L.T("Пробуждений из сна в текущей сессии не зафиксировано.", "No wake events recorded in the current session.", "当前会话未记录到唤醒事件。"),
                []);
        }

        string source = !string.IsNullOrWhiteSpace(friendlyName)
            ? friendlyName!
            : !string.IsNullOrWhiteSpace(description)
                ? TranslateWakeDescription(description!)
                : !string.IsNullOrWhiteSpace(wakeType)
                    ? TranslateWakeDescription(wakeType!)
                    : L.T("Источник не определён", "Source unspecified", "来源未明");

        string summary = L.T(
            $"Последнее пробуждение: {source}",
            $"Last wake source: {source}",
            $"上次唤醒来源：{source}");
        return (summary, details.Take(8).ToList());
    }

    internal static IReadOnlyList<string> ParseWakeArmedDevices(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return [];

        return rawOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !IsNoneLine(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static string FormatAuditReportText(WakeAuditReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(report.LastWakeSummary);
        foreach (string detail in report.LastWakeDetails.Take(6))
            sb.AppendLine($"  • {detail}");

        sb.AppendLine();
        if (report.RequestsRequiresAdmin)
        {
            sb.AppendLine(L.T(
                "Активные блокировки сна (/requests): требуются права администратора.",
                "Active sleep blockers (/requests): administrator privileges required.",
                "活跃休眠阻止项 (/requests)：需要管理员权限。"));
        }
        else if (report.ActiveRequests.Count == 0)
        {
            sb.AppendLine(L.T(
                "Активные блокировки сна (/requests): нет.",
                "Active sleep blockers (/requests): none.",
                "活跃休眠阻止项 (/requests)：无。"));
        }
        else
        {
            sb.AppendLine(L.T(
                $"Активные блокировки сна ({report.ActiveRequests.Count}):",
                $"Active sleep blockers ({report.ActiveRequests.Count}):",
                $"活跃休眠阻止项 ({report.ActiveRequests.Count})："));
            foreach (var item in report.ActiveRequests.Take(10))
            {
                string reason = string.IsNullOrWhiteSpace(item.Reason) ? "" : $" — {item.Reason}";
                sb.AppendLine($"  • [{item.Category}] {item.Caller}{reason}");
            }
        }

        sb.AppendLine();
        sb.AppendLine(L.T(
            $"Сеть во сне от батареи (S0): {FormatConnectivityMode(report.DcStandbyNetwork)}",
            $"Network in standby on battery (S0): {FormatConnectivityMode(report.DcStandbyNetwork)}",
            $"电池待机联网 (S0)：{FormatConnectivityMode(report.DcStandbyNetwork)}"));

        if (report.WakeArmedDevices.Count == 0)
        {
            sb.AppendLine(L.T(
                "Устройства, разрешённые будить систему: нет.",
                "Wake-armed devices: none.",
                "允许唤醒系统的设备：无。"));
        }
        else
        {
            sb.AppendLine(L.T(
                $"Устройства, разрешённые будить систему ({report.WakeArmedDevices.Count}):",
                $"Wake-armed devices ({report.WakeArmedDevices.Count}):",
                $"允许唤醒系统的设备 ({report.WakeArmedDevices.Count})："));
            foreach (string dev in report.WakeArmedDevices.Take(12))
                sb.AppendLine($"  • {dev}");
        }

        return sb.ToString().TrimEnd();
    }

    private static bool IsNoneLine(string line)
        => line.Equals("None.", StringComparison.OrdinalIgnoreCase)
           || line.Equals("None", StringComparison.OrdinalIgnoreCase)
           || line.Equals("Нет.", StringComparison.OrdinalIgnoreCase)
           || line.Equals("Нет", StringComparison.OrdinalIgnoreCase)
           || line.Equals("无。", StringComparison.OrdinalIgnoreCase)
           || line.Equals("无", StringComparison.OrdinalIgnoreCase);

    private static string TranslateWakeDescription(string value)
    {
        if (value.Contains("Power Button", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Кнопка питания", StringComparison.OrdinalIgnoreCase))
            return L.T("кнопка питания", "power button", "电源键");
        if (value.Contains("Lid", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Крышк", StringComparison.OrdinalIgnoreCase))
            return L.T("открытие крышки", "lid open", "开盖");
        if (value.Contains("Timer", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Таймер", StringComparison.OrdinalIgnoreCase))
            return L.T("системный таймер", "scheduled timer", "定时任务");
        return value;
    }

    internal static string RunPowerCfg(string arguments)
    {
        try
        {
            Encoding oemEncoding = AppPaths.GetConsoleOemEncoding();

            using var p = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = oemEncoding,
                StandardErrorEncoding = oemEncoding
            });
            if (p is null)
                return string.Empty;

            using var cts = new CancellationTokenSource(3500);
            var stdoutTask = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = p.StandardError.ReadToEndAsync(cts.Token);
            if (!p.WaitForExit(3500))
            {
                cts.Cancel();
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(500); } catch { }
                return string.Empty;
            }
            try { Task.WaitAll([stdoutTask, stderrTask], 500); } catch { }
            string stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            string stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        }
        catch
        {
            return string.Empty;
        }
    }
}
