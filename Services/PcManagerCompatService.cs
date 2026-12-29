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

internal sealed record ConflictingSoftwareItem(
    string Id,
    string Name,
    string? Version,
    string ConflictImpact,
    bool IsRunning,
    string StatusText,
    string? UninstallCommand,
    string? ServiceName);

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
        "osdservice",
        "HwOSD",
        "OSDMainService",
        "OSDListener",
        "MBAOSD"
    };

    private static readonly Lock Gate = new();
    private static CompetingSoftwareInfo _cached;
    private static bool _cachedBackgroundOsdRunning;
    private static bool _hasEverCachedLive;
    private static long _cachedTick = -CacheTtlMilliseconds;
    private static int _liveProbeInFlight;
    private static int _officialInstalledProbeInFlight;
    private static int _osdInstalledProbeInFlight;
    private static bool _dialogOpen;

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunningState = 0x00000004;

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
    private static extern bool QueryServiceStatus(IntPtr hService, out ServiceStatusWin32 lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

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
            || trimmed.Contains("华为电脑管家", StringComparison.Ordinal)
            || trimmed.Contains("电脑管家", StringComparison.Ordinal);
    }

    internal static bool IsOsdDisplayName(string? displayName, string? publisher, bool hasOsdFolderOrService = false)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return false;

        string trimmed = displayName.Trim();
        string pub = publisher?.Trim() ?? string.Empty;
        if (trimmed.StartsWith("HONOR OSD", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Huawei OSD", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return trimmed.Equals("OSD", StringComparison.OrdinalIgnoreCase)
            && (pub.Contains("Honor", StringComparison.OrdinalIgnoreCase)
                || pub.Contains("Huawei", StringComparison.OrdinalIgnoreCase)
                || hasOsdFolderOrService);
    }

    internal static (string FileName, string Arguments)? ParseUninstallCommand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string s = raw.Trim();
        string file;
        string args = string.Empty;

        if (s.StartsWith('"'))
        {
            int endQuote = s.IndexOf('"', 1);
            if (endQuote <= 1)
                return null;
            file = s[1..endQuote].Trim();
            args = s[(endQuote + 1)..].Trim();
        }
        else
        {
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx >= 0)
            {
                int splitAt = exeIdx + 4;
                if (splitAt == s.Length || char.IsWhiteSpace(s[splitAt]))
                {
                    file = s[..splitAt].Trim();
                    args = splitAt < s.Length ? s[splitAt..].Trim() : string.Empty;
                }
                else
                {
                    int space = s.IndexOf(' ');
                    file = space > 0 ? s[..space] : s;
                    args = space > 0 ? s[(space + 1)..].Trim() : string.Empty;
                }
            }
            else
            {
                int space = s.IndexOf(' ');
                file = space > 0 ? s[..space] : s;
                args = space > 0 ? s[(space + 1)..].Trim() : string.Empty;
            }
        }

        if (string.IsNullOrWhiteSpace(file))
            return null;

        // Для MSI-установок UninstallString нередко содержит /I{GUID} вместо /X{GUID}.
        if (Path.GetFileName(file).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(file).Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            args = System.Text.RegularExpressions.Regex.Replace(
                args, @"(^|\s)/I(\{[0-9A-Fa-f\-]+\})", "$1/X$2",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        return (file, args);
    }

    private static bool? TryIsServiceRunning(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
            return null;
        try
        {
            IntPtr svc = OpenServiceW(scm, serviceName, ServiceQueryStatus);
            if (svc == IntPtr.Zero)
                return null;
            try
            {
                if (QueryServiceStatus(svc, out var st))
                    return st.dwCurrentState == ServiceRunningState;
                return null;
            }
            finally
            {
                _ = CloseServiceHandle(svc);
            }
        }
        finally
        {
            _ = CloseServiceHandle(scm);
        }
    }

    internal static bool IsOptionalVendorUtilityDisplayName(string? displayName, string? publisher)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return false;

        string name = displayName.Trim();
        string pub = publisher?.Trim() ?? string.Empty;
        bool isVendorPub = pub.Contains("Honor", StringComparison.OrdinalIgnoreCase)
            || pub.Contains("Huawei", StringComparison.OrdinalIgnoreCase)
            || pub.Contains("荣耀", StringComparison.Ordinal)
            || pub.Contains("华为", StringComparison.Ordinal);

        if (name.Contains("HUNTERCAMP", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MagicAnimation", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PCMagicAI", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (isVendorPub && (name.Contains("YOYO", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Magic Animation", StringComparison.OrdinalIgnoreCase)
            || name.Contains("QAXDefender", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    internal static IReadOnlyList<ConflictingSoftwareItem> DetectConflictingSoftwareItems()
    {
        var items = new List<ConflictingSoftwareItem>();
        var live = DetectLive(bypassCache: true);
        bool osdRunning = IsBackgroundOsdRunning(bypassCache: false);
        bool? osdServiceRunning = TryIsServiceRunning("OSDServer")
            ?? TryIsServiceRunning("HuaweiOSDService")
            ?? TryIsServiceRunning("HwOSD");
        HasAnyInstalledOsdDirectory(out bool hasHonorOsdDir, out bool hasHuaweiOsdDir);
        bool hasOsdServiceOrDir = osdServiceRunning.HasValue || hasHonorOsdDir || hasHuaweiOsdDir;

        (string Name, string? Version, string? Uninstall)? pcManagerEntry = null;
        (string Name, string? Version, string? Uninstall)? osdEntry = null;
        var extraOptionalEntries = new List<(string Name, string? Version, string? Uninstall)>();

        string[] uninstallRoots =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];

        void ScanRegistryHive(RegistryKey baseKey)
        {
            foreach (string path in uninstallRoots)
            {
                try
                {
                    using var root = baseKey.OpenSubKey(path);
                    if (root is null) continue;
                    foreach (string subName in root.GetSubKeyNames())
                    {
                        using var sub = root.OpenSubKey(subName);
                        if (sub is null) continue;
                        string? dn = sub.GetValue("DisplayName") as string;
                        string? ver = sub.GetValue("DisplayVersion") as string;
                        string? pub = sub.GetValue("Publisher") as string;
                        string? uninst = sub.GetValue("UninstallString") as string;

                        if (pcManagerEntry is null && IsPcManagerDisplayName(dn))
                            pcManagerEntry = (dn!.Trim(), ver?.Trim(), uninst?.Trim());
                        else if (osdEntry is null && IsOsdDisplayName(dn, pub, hasOsdServiceOrDir))
                            osdEntry = (dn!.Trim(), ver?.Trim(), uninst?.Trim());
                        else if (IsOptionalVendorUtilityDisplayName(dn, pub))
                        {
                            string cleanDn = dn!.Trim();
                            if (!extraOptionalEntries.Any(e => e.Name.Equals(cleanDn, StringComparison.OrdinalIgnoreCase)))
                                extraOptionalEntries.Add((cleanDn, ver?.Trim(), uninst?.Trim()));
                        }
                    }
                }
                catch
                {
                }
            }
        }

        ScanRegistryHive(Registry.LocalMachine);
        ScanRegistryHive(Registry.CurrentUser);

        bool pcMgrProcActive = live.MatchedProcesses.Any(p =>
            !BackgroundOsdProcesses.Contains(p));
        if (pcManagerEntry is not null || pcMgrProcActive || IsOfficialManagerInstalled())
        {
            string name = pcManagerEntry?.Name ?? (string.IsNullOrWhiteSpace(live.PrimaryAppName) ? "HONOR / HUAWEI PC Manager" : live.PrimaryAppName);
            string status = pcMgrProcActive
                ? L.T("Активен в фоне", "Running in background", "正在后台运行")
                : L.T("Установлен в системе", "Installed", "已安装");
            items.Add(new ConflictingSoftwareItem(
                "pc_manager",
                name,
                pcManagerEntry?.Version,
                L.T("Перехватывает Fn+F10–F12, перезаписывает лимиты батареи, режимы питания, подсветку и тачпад.",
                    "Intercepts Fn+F10–F12, overwrites battery charge limits, power modes, backlight, and touchpad.",
                    "拦截 Fn+F10–F12，并可能覆盖电池上限、性能模式、背光与触控板设置。"),
                pcMgrProcActive,
                status,
                pcManagerEntry?.Uninstall,
                null));
        }

        bool anyOsdRunning = osdRunning || osdServiceRunning == true;
        if (osdEntry is not null || anyOsdRunning || osdServiceRunning.HasValue || hasHonorOsdDir || hasHuaweiOsdDir)
        {
            bool huaweiOsdBrand = hasHuaweiOsdDir && !hasHonorOsdDir;
            string fallbackOsdName = huaweiOsdBrand ? "HUAWEI OSD (OSD Service)" : "HONOR OSD (OSDServer)";
            string name = osdEntry?.Name is { Length: > 0 } rawOsd
                ? (rawOsd.Equals("OSD", StringComparison.OrdinalIgnoreCase)
                    ? (huaweiOsdBrand ? "HUAWEI OSD (OSD Service)" : "HONOR OSD (OSD Service)")
                    : rawOsd)
                : fallbackOsdName;
            string status = anyOsdRunning
                ? L.T("Служба и демон запущены (OSDServer / OSD_Daemon)", "Service & daemon running (OSDServer / OSD_Daemon)", "服务与驻留进程正在运行")
                : L.T("Установлен (служба сейчас остановлена)", "Installed (service stopped)", "已安装（服务已停止）");
            items.Add(new ConflictingSoftwareItem(
                "honor_osd",
                name,
                osdEntry?.Version,
                L.T("Перехватывает Fn+F7 (мик.), F8 (камера), F9 (Wi-Fi), Fn+R и рисует свои значки; без него MagicTray заменяет всё сам.",
                    "Handles Fn+F7 (mic), F8 (camera), F9 (Wi-Fi), Fn+R and draws vendor OSD icons; MagicTray replaces all of it natively.",
                    "接管 Fn+F7/F8/F9/Fn+R 并显示官方图标；卸载后可由 MagicTray 完全替代。"),
                anyOsdRunning,
                status,
                osdEntry?.Uninstall,
                "OSDServer"));
        }

        foreach (var extra in extraOptionalEntries)
        {
            items.Add(new ConflictingSoftwareItem(
                "optional_" + extra.Name,
                extra.Name,
                extra.Version,
                L.T("Дополнительный фирменный модуль HONOR (можно безопасно удалить, драйверы и звук не затронутся).",
                    "Optional HONOR software module (safe to uninstall; hardware drivers and audio remain intact).",
                    "可选 HONOR 官方附加组件（可安全卸载，不影响硬件驱动与音效）。"),
                false,
                L.T("Установлен в системе (необязательный модуль)", "Installed (optional module)", "已安装（可选模块）"),
                extra.Uninstall,
                null));
        }

        return items;
    }

    private static readonly string[] OsdExecutableNames =
    [
        "OSDService.exe",
        "osdservice.exe",
        "OSD_Daemon.exe",
        "HwOSD.exe",
        "OSD.exe",
        "uninst.exe"
    ];

    internal static bool HasInstalledOsdBinaries(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
            return false;

        foreach (string exeName in OsdExecutableNames)
        {
            if (File.Exists(Path.Combine(dirPath, exeName)))
                return true;
        }

        return false;
    }

    private static bool HasAnyInstalledOsdDirectory(out bool hasHonorOsd, out bool hasHuaweiOsd)
    {
        hasHonorOsd = false;
        hasHuaweiOsd = false;
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        ];
        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            if (!hasHonorOsd && HasInstalledOsdBinaries(Path.Combine(root, "HONOR", "OSD")))
                hasHonorOsd = true;
            if (!hasHuaweiOsd && HasInstalledOsdBinaries(Path.Combine(root, "Huawei", "OSD")))
                hasHuaweiOsd = true;
        }
        return hasHonorOsd || hasHuaweiOsd;
    }

    private static bool? _cachedOsdInstalledOrRunning;
    private static long _cachedOsdInstalledOrRunningTick;

    internal static bool IsConflictingOsdInstalledOrRunning(bool bypassCache = false)
    {
        if (IsBackgroundOsdRunning(bypassCache))
            return true;

        long now = Environment.TickCount64;
        if (!bypassCache && _cachedOsdInstalledOrRunning is { } cached)
        {
            if (now - _cachedOsdInstalledOrRunningTick >= 30_000)
                TriggerAsyncOsdInstalledProbe();
            return cached;
        }

        bool result = ProbeConflictingOsdInstalled();
        _cachedOsdInstalledOrRunning = result;
        _cachedOsdInstalledOrRunningTick = now;
        return result;
    }

    private static void TriggerAsyncOsdInstalledProbe()
    {
        if (Interlocked.CompareExchange(ref _osdInstalledProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                bool result = ProbeConflictingOsdInstalled();
                _cachedOsdInstalledOrRunning = result;
                _cachedOsdInstalledOrRunningTick = Environment.TickCount64;
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _osdInstalledProbeInFlight, 0);
            }
        });
    }

    private static bool ProbeConflictingOsdInstalled()
    {

        if (TryIsServiceRunning("OSDServer").HasValue
            || TryIsServiceRunning("HuaweiOSDService").HasValue
            || TryIsServiceRunning("HwOSD").HasValue)
            return true;

        if (HasAnyInstalledOsdDirectory(out _, out _))
            return true;

        string[] uninstallRoots =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];
        foreach (var baseKey in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (string path in uninstallRoots)
            {
                try
                {
                    using var root = baseKey.OpenSubKey(path);
                    if (root is null) continue;
                    foreach (string subName in root.GetSubKeyNames())
                    {
                        using var sub = root.OpenSubKey(subName);
                        if (sub is null) continue;
                        string? dn = sub.GetValue("DisplayName") as string;
                        string? pub = sub.GetValue("Publisher") as string;
                        if (IsOsdDisplayName(dn, pub, hasOsdFolderOrService: false))
                            return true;
                    }
                }
                catch { }
            }
        }

        return false;
    }

    internal static bool HasConflictingSoftwareOrOsd(bool bypassCache = false)
        => DetectLive(bypassCache).Detected || IsOfficialManagerInstalled(bypassCache) || IsConflictingOsdInstalledOrRunning(bypassCache);

    private static bool? _cachedOfficialManagerInstalled;
    private static long _cachedOfficialManagerInstalledTick;

    internal static bool IsOfficialManagerInstalled(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        if (!bypassCache && _cachedOfficialManagerInstalled is { } cached)
        {
            if (now - _cachedOfficialManagerInstalledTick >= 30_000)
                TriggerAsyncOfficialManagerProbe();
            return cached;
        }

        bool result = ProbeOfficialManagerInstalled();
        _cachedOfficialManagerInstalled = result;
        _cachedOfficialManagerInstalledTick = now;
        return result;
    }

    private static void TriggerAsyncOfficialManagerProbe()
    {
        if (Interlocked.CompareExchange(ref _officialInstalledProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                bool result = ProbeOfficialManagerInstalled();
                _cachedOfficialManagerInstalled = result;
                _cachedOfficialManagerInstalledTick = Environment.TickCount64;
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _officialInstalledProbeInFlight, 0);
            }
        });
    }

    private static bool ProbeOfficialManagerInstalled()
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
            if (!bypassCache && _hasEverCachedLive)
            {
                if (now - _cachedTick >= CacheTtlMilliseconds)
                    TriggerAsyncDetectLive();
                return _cached;
            }
        }

        return ProbeLiveAndCache();
    }

    internal static void WarmupCaches()
    {
        try
        {
            _ = ProbeLiveAndCache();
            _ = IsOfficialManagerInstalled(bypassCache: true);
            _ = IsConflictingOsdInstalledOrRunning(bypassCache: true);
        }
        catch { }
    }

    private static void TriggerAsyncDetectLive()
    {
        if (Interlocked.CompareExchange(ref _liveProbeInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                _ = ProbeLiveAndCache();
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _liveProbeInFlight, 0);
            }
        });
    }

    private static CompetingSoftwareInfo ProbeLiveAndCache()
    {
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
            _hasEverCachedLive = true;
            _cachedTick = Environment.TickCount64;
        }
        return result;
    }

    internal static void InvalidateCache()
    {
        lock (Gate)
        {
            _hasEverCachedLive = false;
            _cachedTick = -CacheTtlMilliseconds;
        }
        _cachedOfficialManagerInstalled = null;
        _cachedOfficialManagerInstalledTick = 0;
        _cachedOsdInstalledOrRunning = null;
        _cachedOsdInstalledOrRunningTick = 0;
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

    internal static Form BuildConflictDialogForTest(IReadOnlyList<ConflictingSoftwareItem>? mockItems = null)
        => CreateConflictDialogCore(notify: null, triggeredByStartup: false, mockItems: mockItems);

    internal static void ShowConflictDialog(IWin32Window? owner, Action<string>? notify, bool triggeredByStartup = false)
    {
        if (_dialogOpen)
            return;

        _dialogOpen = true;
        try
        {
            using var dlg = CreateConflictDialogCore(notify, triggeredByStartup, mockItems: null);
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

    private static Form CreateConflictDialogCore(
        Action<string>? notify,
        bool triggeredByStartup,
        IReadOnlyList<ConflictingSoftwareItem>? mockItems)
    {
        var info = mockItems is null ? DetectLive(bypassCache: true) : new CompetingSoftwareInfo(mockItems.Any(i => i.IsRunning), mockItems.FirstOrDefault()?.Name ?? string.Empty, []);
        var conflicts = (mockItems ?? DetectConflictingSoftwareItems()).ToList();
        var mode = HardwareSettings.PcManagerCompatMode;

        // Показываем диалог как самостоятельное модальное окно поверх всех без привязки
        // к transient-владельцу (например, всплывающему Пульту), чтобы случайный клик мимо
        // или автозакрытие владельца не закрыли окно настройки совместимости.
        var dlg = new Form
        {
            Text = L.T(
                "MagicTray — Совместимость с фирменным ПО",
                "MagicTray — Vendor Software Compatibility",
                "MagicTray — 与官方软件兼容"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true,
            TopMost = mockItems is null,
            KeyPreview = true,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        dlg.ClientSize = ThemePalette.ScaleSize(dlg, 590, 560);
        dlg.MinimumSize = ThemePalette.ScaleSize(dlg, 460, 420);
        dlg.Padding = ThemePalette.ScalePadding(dlg, 14, 12, 14, 12);
        long shownTick = 0;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        int contentW = ThemePalette.Scale(dlg, 534);

        var headerFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        var lblTitle = new Label
        {
            Text = info.Detected
                ? L.T(
                    $"Обнаружена фирменная программа: {info.PrimaryAppName}",
                    $"Official manager software detected: {info.PrimaryAppName}",
                    $"检测到官方电脑管家：{info.PrimaryAppName}")
                : L.T(
                    "Совместимость с фирменными утилитами и службами",
                    "Vendor Software & Services Compatibility",
                    "官方工具与服务兼容设置"),
            Font = ThemePalette.TitleFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
        };

        string procList = info.Detected ? string.Join(", ", info.MatchedProcesses) : "—";
        var lblDesc = new Label
        {
            Text = info.Detected
                ? L.T(
                    $"Активные процессы: {procList}.\n" +
                    "Прошивка отправляет нажатия Fn+F7…F12 сразу всем программам. Чтобы избежать двойных срабатываний, уступайте Fn в режиме совместимости либо штатно удалите мешающие компоненты из списка ниже.",
                    $"Active processes: {procList}.\n" +
                    "Firmware broadcasts Fn+F7…F12 to all listeners. Either yield Fn keys in Compatibility Mode or cleanly uninstall conflicting packages from the list below.",
                    $"活动进程：{procList}。\n" +
                    "固件会同时向所有监听程序发送 Fn+F7…F12。为避免双重触发，请在兼容模式让出 Fn 键，或在下方列表中卸载冲突组件。")
                : L.T(
                    $"Текущий режим: {FormatModeLabel(mode)}.\n" +
                    "Ниже показаны обнаруженные фирменные компоненты и службы HONOR / HUAWEI, которые могут перехватывать клавиши Fn или перезаписывать настройки, а также их штатное удаление.",
                    $"Current mode: {FormatModeLabel(mode)}.\n" +
                    "Detected HONOR / HUAWEI utilities and services that may intercept Fn keys or settings are listed below with clean uninstall options.",
                    $"当前模式：{FormatModeLabel(mode)}。\n" +
                    "下方列出已检测到的可能拦截快捷键或覆盖设置的 HONOR / HUAWEI 官方组件，支持一键调用官方卸载程序。"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };
        headerFlow.Controls.AddRange([lblTitle, lblDesc]);

        var scrollBody = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0)
        };
        var bodyFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        var conflictsHost = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };

        void RebuildConflictsList(bool rescan)
        {
            if (rescan)
                conflicts = DetectConflictingSoftwareItems().ToList();

            var old = conflictsHost.Controls.Cast<Control>().ToArray();
            conflictsHost.Controls.Clear();
            foreach (var c in old) c.Dispose();

            conflictsHost.Controls.Add(new Label
            {
                Text = L.T("Что может мешать (найдено в системе):", "Potentially conflicting components (found on system):", "可能冲突的组件（系统检测结果）："),
                Font = ThemePalette.SmallBoldFont,
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4)
            });

            if (conflicts.Count == 0)
            {
                conflictsHost.Controls.Add(new Label
                {
                    Text = L.T(
                        "✓ Конфликтующих фирменных утилит (PC Manager / HONOR OSD) не обнаружено — MagicTray работает единолично без помех.",
                        "✓ No conflicting vendor utilities (PC Manager / HONOR OSD) detected — MagicTray has clean exclusive control.",
                        "✓ 未检测到冲突的官方组件（PC Manager / HONOR OSD）— MagicTray 可独立稳定接管全部控制。"),
                    Font = ThemePalette.SmallFont,
                    Tag = "accent",
                    AutoSize = true,
                    MaximumSize = new Size(contentW, 0),
                    Margin = ThemePalette.ScalePadding(dlg, 2, 2, 2, 6)
                });
                return;
            }

            foreach (var item in conflicts)
            {
                var card = new Panel
                {
                    Tag = "card",
                    BorderStyle = BorderStyle.FixedSingle,
                    Width = contentW - ThemePalette.Scale(dlg, 10),
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(dlg, 8, 6, 8, 6),
                    Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
                };
                int cardInnerW = card.Width - ThemePalette.Scale(dlg, 20);
                var rowGrid = new TableLayoutPanel
                {
                    ColumnCount = 2,
                    RowCount = 3,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Dock = DockStyle.Fill
                };
                rowGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
                rowGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                rowGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                rowGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                rowGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                string titleLine = string.IsNullOrWhiteSpace(item.Version) ? item.Name : $"{item.Name}  •  v{item.Version}";
                rowGrid.Controls.Add(new Label
                {
                    Text = titleLine,
                    Font = ThemePalette.SmallBoldFont,
                    AutoSize = true,
                    MaximumSize = new Size(cardInnerW - ThemePalette.Scale(dlg, 110), 0),
                    Margin = new Padding(0, 0, 6, 2)
                }, 0, 0);

                rowGrid.Controls.Add(new Label
                {
                    Text = item.StatusText,
                    Font = ThemePalette.SmallFont,
                    Tag = item.IsRunning ? "danger" : "muted",
                    AutoSize = true,
                    MaximumSize = new Size(cardInnerW - ThemePalette.Scale(dlg, 110), 0),
                    Margin = new Padding(0, 0, 6, 2)
                }, 0, 1);

                rowGrid.Controls.Add(new Label
                {
                    Text = item.ConflictImpact,
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    MaximumSize = new Size(cardInnerW - ThemePalette.Scale(dlg, 110), 0),
                    Margin = new Padding(0)
                }, 0, 2);

                var btnRemove = new Button
                {
                    Text = string.IsNullOrWhiteSpace(item.UninstallCommand)
                        ? L.T("Приложения…", "Apps…", "应用设置…")
                        : L.T("Удалить…", "Uninstall…", "卸载…"),
                    Tag = "danger",
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(dlg, 10, 4, 10, 4),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Margin = ThemePalette.ScalePadding(dlg, 6, 2, 0, 0)
                };
                var captured = item;
                btnRemove.Click += async (_, _) =>
                {
                    if (string.IsNullOrWhiteSpace(captured.UninstallCommand))
                    {
                        OpenWindowsSettings("ms-settings:appsfeatures", notify);
                        return;
                    }

                    var parsed = ParseUninstallCommand(captured.UninstallCommand);
                    if (parsed is null)
                    {
                        OpenWindowsSettings("ms-settings:appsfeatures", notify);
                        return;
                    }

                    var confirm = MessageBox.Show(
                        dlg,
                        L.T($"Запустить официальный деинсталлятор «{captured.Name}»?\n\nКомпонент будет удалён штатным средством Windows, после чего список обновится. При необходимости его всегда можно установить снова.",
                            $"Launch the official uninstaller for \"{captured.Name}\"?\n\nIt will be removed through its standard Windows uninstaller, and the list will refresh afterwards.",
                            $"确认启动“{captured.Name}”官方卸载程序吗？\n\n将通过 Windows 标准卸载方式移除该组件并在完成后刷新列表。"),
                        "MagicTray",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (confirm != DialogResult.Yes)
                        return;

                    try
                    {
                        btnRemove.Enabled = false;
                        using var proc = Process.Start(new ProcessStartInfo(parsed.Value.FileName, parsed.Value.Arguments)
                        {
                            UseShellExecute = true
                        });
                        if (proc is not null)
                            await proc.WaitForExitAsync();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"Failed to launch uninstaller for '{captured.Name}'", ex);
                        notify?.Invoke(L.T("Не удалось запустить деинсталлятор — откройте «Приложения Windows».", "Could not launch uninstaller — use Windows Installed Apps.", "无法启动卸载程序，请改用 Windows 已安装应用。"));
                    }
                    finally
                    {
                        if (!dlg.IsDisposed)
                        {
                            InvalidateCache();
                            RebuildConflictsList(rescan: true);
                            ThemePalette.Apply(conflictsHost);
                        }
                    }
                };
                rowGrid.Controls.Add(btnRemove, 1, 0);
                rowGrid.SetRowSpan(btnRemove, 3);

                card.Controls.Add(rowGrid);
                conflictsHost.Controls.Add(card);
            }
        }

        RebuildConflictsList(rescan: false);
        bodyFlow.Controls.Add(conflictsHost);

        var keepCard = new Panel
        {
            Tag = "card",
            BorderStyle = BorderStyle.FixedSingle,
            Width = contentW - ThemePalette.Scale(dlg, 10),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(dlg, 8, 6, 8, 6),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };
        var keepStack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        int keepInnerW = keepCard.Width - ThemePalette.Scale(dlg, 20);
        keepStack.Controls.Add(new Label
        {
            Text = L.T("Что НЕ нужно удалять (важно оставить в системе):", "What to KEEP (do not uninstall):", "建议保留的重要组件（请勿卸载）："),
            Font = ThemePalette.SmallBoldFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(keepInnerW, 0),
            Margin = new Padding(0, 0, 0, 3)
        });
        keepStack.Controls.Add(new Label
        {
            Text = L.T(
                "• Драйверы чипсета, Intel DTT, NVIDIA/AMD/Intel графики, камеры, тачпада и Wi-Fi;\n" +
                "• Аудио-компоненты и службы: Honor/Histen/Nahimic APO, Fortemedia (FMAPOService) и папку C:\\ProgramData\\HonorEffect;\n" +
                "• Установленные цветовые профили (.icc/.icm) в Windows\\System32\\spool\\drivers\\color.",
                "• Chipset, Intel DTT, NVIDIA/AMD/Intel graphics, camera, touchpad, and Wi-Fi drivers;\n" +
                "• Audio effects & services: Honor/Histen/Nahimic APO, Fortemedia (FMAPOService), and C:\\ProgramData\\HonorEffect;\n" +
                "• Display color profiles (.icc/.icm) in Windows\\System32\\spool\\drivers\\color.",
                "• 芯片组、Intel DTT、NVIDIA/AMD/Intel 显卡、摄像头、触控板与无线网卡驱动；\n" +
                "• 音频组件与服务：Honor/Histen/Nahimic APO、Fortemedia (FMAPOService) 及 C:\\ProgramData\\HonorEffect；\n" +
                "• Windows\\System32\\spool\\drivers\\color 中的屏幕校色配置文件 (.icc/.icm)。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(keepInnerW, 0),
            Margin = new Padding(0)
        });
        keepCard.Controls.Add(keepStack);
        bodyFlow.Controls.Add(keepCard);

        int btnW = contentW - ThemePalette.Scale(dlg, 10);
        Button MakeChoiceButton(string text, PcManagerCompatMode targetMode, string notifyText, string? tag = null)
        {
            var btn = new Button
            {
                Text = (mode == targetMode ? "✓ " : "") + text,
                Tag = tag ?? (mode == targetMode ? "primary" : null),
                Width = btnW,
                AutoSize = true,
                MinimumSize = new Size(btnW, ThemePalette.Scale(dlg, 32)),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = ThemePalette.ScalePadding(dlg, 10, 5, 10, 5),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 6)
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

        bodyFlow.Controls.Add(new Label
        {
            Text = L.T("Режим работы клавиш Fn и профилей:", "Fn key & profile priority mode:", "快捷键与配置控制模式："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(dlg, 0, 2, 0, 4)
        });

        var btnCompat = MakeChoiceButton(
            L.T("Режим совместимости (всегда уступать Fn фирменному ПО)",
                "Compatibility mode (always yield Fn to vendor software)",
                "兼容模式（始终将 Fn 让给官方软件）"),
            PcManagerCompatMode.CompatAlways,
            L.T("Режим совместимости включён: Fn+F7…F12 и тачпад уступаются фирменному ПО.",
                "Compatibility mode enabled: Fn+F7…F12 and touchpad reapply yielded to vendor software.",
                "已启用兼容模式：Fn+F7…F12 与触控板恢复已让出给官方软件。"),
            tag: "primary");

        var btnAuto = MakeChoiceButton(
            L.T("Авто-режим (уступать Fn только пока запущен PC Manager)",
                "Auto mode (yield Fn only while PC Manager is running)",
                "自动模式（仅在 PC Manager 运行时让出 Fn 键）"),
            PcManagerCompatMode.Auto,
            L.T("Авто-режим совместимости включён.",
                "Auto compatibility mode enabled.",
                "已启用自动兼容模式。"));

        var btnFull = MakeChoiceButton(
            L.T("Полный контроль MagicTray (не уступать — лучше удалить/отключить лишнее выше)",
                "Full MagicTray control (never yield — uninstall/disable conflicting tools above)",
                "MagicTray 完全控制（不让出 — 建议卸载上方冲突组件）"),
            PcManagerCompatMode.FullControl,
            L.T("Включён полный контроль MagicTray над клавишами и профилями.",
                "Full MagicTray control enabled for hotkeys and profiles.",
                "已启用 MagicTray 完全控制。"));

        bodyFlow.Controls.AddRange([btnCompat, btnAuto, btnFull]);
        scrollBody.Controls.Add(bodyFlow);

        var footerFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(dlg, 0, 8, 0, 0)
        };

        var settingsRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Width = contentW,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
        };

        var btnStartupApps = new Button
        {
            Text = L.T("Автозапуск Windows…", "Windows Startup Apps…", "Windows 启动项…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 8, 4, 8, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 2)
        };
        btnStartupApps.Click += (_, _) => OpenWindowsSettings("ms-settings:startupapps", notify);

        var btnInstalledApps = new Button
        {
            Text = L.T("Приложения Windows…", "Windows Installed Apps…", "Windows 已安装应用…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 8, 4, 8, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 2)
        };
        btnInstalledApps.Click += (_, _) => OpenWindowsSettings("ms-settings:appsfeatures", notify);

        var btnServices = new Button
        {
            Text = L.T("Службы Windows…", "Windows Services…", "Windows 服务…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(dlg, 8, 4, 8, 4),
            Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 2)
        };
        btnServices.Click += (_, _) => OpenWindowsSettings("services.msc", notify);

        settingsRow.Controls.AddRange([btnStartupApps, btnInstalledApps, btnServices]);

        var bottomRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            Width = contentW,
            AutoSize = true,
            Margin = new Padding(0)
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

        footerFlow.Controls.AddRange([settingsRow, bottomRow]);

        layout.Controls.Add(headerFlow, 0, 0);
        layout.Controls.Add(scrollBody, 0, 1);
        layout.Controls.Add(footerFlow, 0, 2);
        dlg.Controls.Add(layout);

        dlg.Shown += (_, _) =>
        {
            shownTick = Environment.TickCount64;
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
        return dlg;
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
