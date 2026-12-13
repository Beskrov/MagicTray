using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Безопасное управление фоновыми триггерами простоя dGPU и встроенной графики (iGPU):
/// остановка/восстановление строго из белого списка через нативный Win32 SCM (advapi32.dll)
/// и настройки энергосбережения iGPU в HKCU без сторонних CLI-утилит.
/// </summary>
internal static class IdleTriggerService
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStartRight = 0x0010;
    private const uint ServiceStopRight = 0x0020;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStopped = 1;
    private const uint ServiceRunning = 4;

    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    private const string PersonalizeRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string EnableTransparencyValue = "EnableTransparency";
    private const string GameConfigStorePath = @"System\GameConfigStore";
    private const string GameDvrEnabledValue = "GameDVR_Enabled";
    private const string GameDvrPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string AppCaptureEnabledValue = "AppCaptureEnabled";

    internal static readonly string[] QuietAutoSuppressServices =
    [
        "PresentMonSharedService",
        "IntelGraphicsSoftwareService",
        "LiveWallpaperService",
        "ESRV_SVC_QUEENCREEK",
        "USER_ESRV_SVC_QUEENCREEK",
        "FvSvc"
    ];

    internal static readonly string[] AllowedServices =
    [
        "PresentMonSharedService",
        "IntelGraphicsSoftwareService",
        "LiveWallpaperService",
        "ESRV_SVC_QUEENCREEK",
        "USER_ESRV_SVC_QUEENCREEK",
        "FvSvc",
        "NvContainerLocalSystem"
    ];

    private static readonly HashSet<string> AllowedSet = new(AllowedServices, StringComparer.OrdinalIgnoreCase);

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

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, ref ServiceStatusWin32 lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, ref ServiceStatusWin32 lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    internal static bool IsServiceAllowed(string? serviceName)
        => !string.IsNullOrWhiteSpace(serviceName) && AllowedSet.Contains(serviceName.Trim());

    internal static bool TryParseCliSpec(string? spec, out bool start, out IReadOnlyList<string> services)
    {
        start = false;
        services = [];
        if (string.IsNullOrWhiteSpace(spec))
            return false;

        int colon = spec.IndexOf(':');
        if (colon <= 0 || colon >= spec.Length - 1)
            return false;

        string action = spec[..colon].Trim();
        if (action.Equals("start", StringComparison.OrdinalIgnoreCase))
            start = true;
        else if (action.Equals("stop", StringComparison.OrdinalIgnoreCase))
            start = false;
        else
            return false;

        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in spec[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IsServiceAllowed(raw))
                return false;

            string canonical = AllowedServices.First(s => s.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (seen.Add(canonical))
                list.Add(canonical);
        }

        if (list.Count == 0)
            return false;

        services = list;
        return true;
    }

    internal static bool IsServiceRunning(string serviceName)
    {
        if (!IsServiceAllowed(serviceName))
            return false;

        try
        {
            IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero) return false;
            try
            {
                IntPtr svc = OpenServiceW(scm, serviceName, ServiceQueryStatus);
                if (svc == IntPtr.Zero) return false;
                try
                {
                    var st = new ServiceStatusWin32();
                    return QueryServiceStatus(svc, ref st) && st.dwCurrentState == ServiceRunning;
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }
        catch
        {
            return false;
        }
    }

    internal static IReadOnlyList<string> GetRunningAllowedServices()
        => AllowedServices.Where(IsServiceRunning).ToArray();

    internal static IReadOnlyList<string> GetRunningQuietSuppressibleServices()
        => QuietAutoSuppressServices.Where(IsServiceRunning).ToArray();

    internal static string DescribeService(string serviceName) => serviceName switch
    {
        "PresentMonSharedService" => L.T(
            "Intel PresentMon — опрашивает GPU/dGPU каждые ~3 с (главный «будильник» RTX и лишняя нагрузка в простое)",
            "Intel PresentMon — polls GPU/dGPU every ~3s (main RTX wake trigger & idle telemetry load)",
            "Intel PresentMon — 每约 3 秒轮询 GPU/dGPU（空闲唤醒独显与负载的主要原因）"),
        "IntelGraphicsSoftwareService" => L.T(
            "Intel Graphics Software — фоновый мониторинг и профили графики Intel",
            "Intel Graphics Software — background GPU telemetry & monitoring",
            "Intel 显卡软件服务 — 后台显卡监控与遥测"),
        "LiveWallpaperService" => L.T(
            "Live Wallpaper — постоянная 3D-отрисовка анимированных обоев на GPU/iGPU",
            "Live Wallpaper — continuous 3D wallpaper rendering on iGPU/GPU",
            "动态壁纸服务 — 持续占用核显/显卡进行 3D 渲染"),
        "ESRV_SVC_QUEENCREEK" or "USER_ESRV_SVC_QUEENCREEK" => L.T(
            "Intel Energy Server (SUR) — фоновый сбор энергостатистики",
            "Intel Energy Server (SUR) — background power telemetry sampling",
            "Intel 功耗统计服务 (SUR) — 后台采集能耗数据"),
        "FvSvc" => L.T(
            "NVIDIA FrameView SDK — фоновая служба замера FPS и телеметрии GPU",
            "NVIDIA FrameView SDK — background GPU FPS telemetry service",
            "NVIDIA FrameView SDK — 后台 GPU 帧率与遥测服务"),
        "NvContainerLocalSystem" => L.T(
            "NVIDIA App Container — оверлей и фоновые плагины NVIDIA (временно отключает оверлей до перезагрузки)",
            "NVIDIA App Container — overlay & background NVIDIA plugins (pauses overlay until reboot/restart)",
            "NVIDIA App 后台容器 — 悬浮窗与后台插件（重启前暂停）"),
        _ => serviceName
    };

    internal static bool TryControlServiceDirect(string serviceName, bool start)
    {
        if (!IsServiceAllowed(serviceName))
            return false;

        try
        {
            IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero) return false;
            try
            {
                uint rights = ServiceQueryStatus | (start ? ServiceStartRight : ServiceStopRight);
                IntPtr svc = OpenServiceW(scm, serviceName, rights);
                if (svc == IntPtr.Zero)
                    return true; // Служба не установлена на этом ноутбуке.

                try
                {
                    var st = new ServiceStatusWin32();
                    if (!QueryServiceStatus(svc, ref st))
                        return false;

                    if (start)
                    {
                        if (st.dwCurrentState == ServiceRunning)
                            return true;

                        bool ok = StartServiceW(svc, 0, IntPtr.Zero);
                        long deadline = Environment.TickCount64 + 5000;
                        while (Environment.TickCount64 < deadline && QueryServiceStatus(svc, ref st) && st.dwCurrentState != ServiceRunning)
                            Thread.Sleep(150);
                        AppLog.Info($"IdleTriggerService SCM start({serviceName}): ok={ok}, state={st.dwCurrentState}");
                        return st.dwCurrentState == ServiceRunning;
                    }
                    else
                    {
                        if (st.dwCurrentState == ServiceStopped)
                            return true;

                        bool ok = ControlService(svc, ServiceControlStop, ref st);
                        long deadline = Environment.TickCount64 + 5000;
                        while (Environment.TickCount64 < deadline && QueryServiceStatus(svc, ref st) && st.dwCurrentState != ServiceStopped)
                            Thread.Sleep(150);
                        AppLog.Info($"IdleTriggerService SCM stop({serviceName}): ok={ok}, state={st.dwCurrentState}");
                        return st.dwCurrentState == ServiceStopped;
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }
        catch (Exception ex)
        {
            AppLog.Error($"IdleTriggerService SCM failed ({serviceName}, start={start})", ex);
            return false;
        }
    }

    internal static int RunCli(string? spec)
    {
        if (!TryParseCliSpec(spec, out bool start, out var services))
            return 2;

        bool allOk = true;
        foreach (var svc in services)
        {
            if (!TryControlServiceDirect(svc, start))
                allOk = false;
        }
        return allOk ? 0 : 1;
    }

    internal static async Task<bool> TryControlServicesAsync(
        IReadOnlyList<string> services,
        bool start,
        Elevation elevation = Elevation.Interactive)
    {
        var valid = services
            .Where(IsServiceAllowed)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (valid.Length == 0)
            return true;

        if (ExtendedTools.IsAdmin())
        {
            return await Task.Run(() =>
            {
                bool ok = true;
                foreach (var svc in valid)
                {
                    if (!TryControlServiceDirect(svc, start))
                        ok = false;
                }
                return ok;
            });
        }

        string spec = $"{(start ? "start" : "stop")}:{string.Join(',', valid)}";
        return await PrivilegedHardware.TryRunIdleServicesTaskAsync(spec, elevation);
    }

    // --- Не-админские оптимизации фоновой нагрузки iGPU (актуально для ноутбуков без dGPU) ---

    internal static bool IsWindowsTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegPath);
            if (key?.GetValue(EnableTransparencyValue) is { } val)
                return Convert.ToInt32(val) != 0;
            return true;
        }
        catch
        {
            return true;
        }
    }

    internal static bool SetWindowsTransparency(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeRegPath);
            key?.SetValue(EnableTransparencyValue, enabled ? 1 : 0, RegistryValueKind.DWord);
            _ = SendMessageTimeoutW(new IntPtr(0xFFFF), WmSettingChange, IntPtr.Zero, "ImmersiveColorSet", SmtoAbortIfHung, 500, out _);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to toggle Windows transparency", ex);
            return false;
        }
    }

    internal static bool IsGameDvrBackgroundCaptureEnabled()
    {
        try
        {
            using var k1 = Registry.CurrentUser.OpenSubKey(GameConfigStorePath);
            if (k1?.GetValue(GameDvrEnabledValue) is { } v1 && Convert.ToInt32(v1) != 0)
                return true;

            using var k2 = Registry.CurrentUser.OpenSubKey(GameDvrPath);
            if (k2?.GetValue(AppCaptureEnabledValue) is { } v2 && Convert.ToInt32(v2) != 0)
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool DisableGameDvrBackgroundCapture()
    {
        try
        {
            using (var k1 = Registry.CurrentUser.CreateSubKey(GameConfigStorePath))
                k1?.SetValue(GameDvrEnabledValue, 0, RegistryValueKind.DWord);
            using (var k2 = Registry.CurrentUser.CreateSubKey(GameDvrPath))
                k2?.SetValue(AppCaptureEnabledValue, 0, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to disable Xbox GameDVR background capture", ex);
            return false;
        }
    }
}
