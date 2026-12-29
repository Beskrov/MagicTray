using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

internal sealed record SelfCheckSnapshot(
    string Version,
    string ProcessPath,
    string Framework,
    string OsVersion,
    bool IsAdmin,
    bool StartupRegistered,
    bool StartupPathTransient,
    string StartupTargetPath,
    bool StartupMatchesCurrentExe,
    string LogPath,
    bool LogExists,
    long LogSizeBytes,
    int OtherMagicTrayProcesses,
    string ModelName,
    string BoardName,
    string CpuName,
    CpuVendor CpuVendor,
    IntegratedGpuVendor IgpuVendor,
    HonorArchetype Archetype,
    bool IsHonorDevice,
    bool HasHonorWmi,
    bool SupportsHonorWinModes,
    bool HasGoodixTouchpad,
    bool HasSpatialAudioApo,
    bool HasMagneticCamera,
    int MinRefreshHz,
    int MaxRefreshHz,
    int CurrentRefreshHz,
    string SupportedRefreshRatesText,
    bool HasDiscreteNvidiaGpu,
    string DiscreteGpuName,
    GpuController.DgpuPowerState DgpuPowerState,
    bool HasMonitorOnNvidia,
    int DisplayCount,
    bool BuiltInDisplayActive,
    ExtendedTools.DisplayColorPipelineState? BuiltInColorPipeline,
    string ColorMenuLabel,
    ExtendedTools.BatteryLiveStatus? BatteryLiveStatus,
    ExtendedTools.BatteryHealthInfo? BatteryHealth,
    bool WebView2Available,
    string WebView2RuntimePath,
    int WebView2RuntimeType,
    bool HasCachedSensors,
    bool CachedSensorsFresh,
    int? CachedCpuTempC,
    int? CachedBatteryTempC,
    int? CachedFan1Rpm,
    int? CachedFan2Rpm,
    bool CompetingSoftwareDetected,
    string CompetingSoftwareName,
    string CompetingSoftwareProcesses,
    PcManagerCompatMode PcManagerCompatMode,
    bool YieldingFirmwareHotkeys,
    long ElapsedMs,
    double WorkingSetMb,
    IReadOnlyList<string> Errors,
    LaptopVendor Vendor = LaptopVendor.Generic,
    string DisplayDetails = "",
    string CameraSummary = "",
    string PrivilegedTaskStatus = "",
    uint? DgpuProblemCode = null,
    string UsbWirelessBatterySources = "",
    string BiosVersion = "",
    int? RamGb = null);

/// <summary>
/// Пассивная CLI-самодиагностика без создания окна/иконки трея, захвата SingleInstance,
/// запросов UAC и пробуждения спящей дискретной видеокарты (D3cold).
/// </summary>
internal static class SelfCheckService
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    internal static int RunCli(string[] args)
    {
        string? outputPath = ParseOutputPathArg(args);
        var snapshot = Collect();
        string report = FormatReport(snapshot);

        if (!Console.IsOutputRedirected)
            _ = AttachConsole(AttachParentProcess);

        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
        }

        try
        {
            Console.Out.Write(report);
            Console.Out.Flush();
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(outputPath, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
            {
                try
                {
                    Console.Error.WriteLine($"Failed to write report to '{outputPath}': {ex.Message}");
                }
                catch
                {
                }
                return 1;
            }
        }

        return snapshot.Errors.Count == 0 ? 0 : 1;
    }

    internal static string? ParseOutputPathArg(string[] args)
    {
        if (args is null || args.Length == 0)
            return null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (arg.Equals("--out", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return args[i + 1];
                return null;
            }

            if (arg.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--out=".Length..];
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }

            if (!arg.StartsWith("-", StringComparison.Ordinal))
                return arg;
        }

        return null;
    }

    internal static SelfCheckSnapshot Collect()
    {
        var sw = Stopwatch.StartNew();
        var errors = new List<string>();

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
        string processPath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        string framework = RuntimeInformation.FrameworkDescription;
        string osVersion = Environment.OSVersion.VersionString;

        bool isAdmin = Probe("App.IsAdmin", errors, false, ExtendedTools.IsAdmin);
        bool startupRegistered = Probe("App.StartupRegistered", errors, false, () => StartupManager.IsEnabled);
        bool startupTransient = Probe("App.StartupPathTransient", errors, false, () => StartupManager.IsTemporaryOrDownloadsPath(processPath));
        string startupTarget = Probe("App.StartupTargetPath", errors, "", () => StartupManager.GetRegisteredPath() ?? "");
        bool startupMatches = Probe("App.StartupMatchesCurrentExe", errors, false, StartupManager.IsRegisteredForCurrentPath);

        string logPath = AppLog.FilePath;
        bool logExists = false;
        long logSizeBytes = 0;
        Probe("App.LogFile", errors, true, () =>
        {
            var fi = new FileInfo(logPath);
            logExists = fi.Exists;
            logSizeBytes = fi.Exists ? fi.Length : 0;
            return true;
        });

        int otherProcesses = Probe("App.OtherProcesses", errors, 0, CountOtherMagicTrayProcesses);

        HardwareProfile? profile = Probe<HardwareProfile?>("Hardware.Profile", errors, null, () => HardwareCapabilities.Current);
        int currentHz = Probe("Hardware.CurrentRefreshHz", errors, 0, GpuController.GetCurrentRefreshRate);
        string supportedRatesText = Probe("Hardware.SupportedRefreshRates", errors, "", () =>
        {
            var rates = GpuController.GetSupportedRefreshRates();
            return rates.Count > 0 ? string.Join(",", rates) : "";
        });

        bool hasDiscreteGpu = Probe("GPU.HasDiscreteGpu", errors, false, GpuController.HasDiscreteGpu);
        var dgpuPowerState = Probe("GPU.DgpuPowerState", errors, GpuController.DgpuPowerState.Unknown, () => GpuController.GetDgpuPowerState(bypassCache: true));
        uint? dgpuProblemCode = hasDiscreteGpu
            ? Probe<uint?>("GPU.ProblemCode", errors, null, () => GpuController.TryGetDiscreteGpuProblemCode(out uint code) ? code : null)
            : null;
        bool hasMonitorOnNvidia = Probe("GPU.HasMonitorOnNvidia", errors, false, GpuController.HasMonitorOnNvidia);

        IReadOnlyList<SettingsBackupService.DisplayMetricInfo> displayMetrics = [];
        try { displayMetrics = SettingsBackupService.CaptureDisplayMetrics(); } catch { }
        int displayCount = displayMetrics.Count > 0
            ? displayMetrics.Count
            : Probe("Display.Count", errors, -1, () => Screen.AllScreens.Length);
        string displayDetails = displayMetrics.Count > 0
            ? SettingsBackupService.FormatDisplayMetricsSummary(displayMetrics)
            : "";
        var colorInfo = Probe("Display.ColorPipeline", errors,
            new ExtendedTools.DisplayColorManager.SelfCheckColorInfo(false, null, "Unavailable"),
            ExtendedTools.DisplayColorManager.GetSelfCheckInfo);

        var batteryLive = Probe<ExtendedTools.BatteryLiveStatus?>("Battery.LiveStatus", errors, null,
            () => ExtendedTools.BatteryHealthReader.ReadLiveStatus());
        var batteryHealth = Probe<ExtendedTools.BatteryHealthInfo?>("Battery.Health", errors, null,
            () => ExtendedTools.BatteryHealthReader.Read());

        int webViewType = 0;
        string webViewPath = Probe("Dependencies.WebView2", errors, "", () =>
            NativeWebView2Host.FindRuntimeDllPath(out webViewType) ?? "");
        bool webViewAvailable = !string.IsNullOrWhiteSpace(webViewPath);

        bool hasCachedSensors = false;
        bool cachedFresh = false;
        int? cachedCpu = null;
        int? cachedBat = null;
        int? cachedFan1 = null;
        int? cachedFan2 = null;
        Probe("CachedSensors", errors, true, () =>
        {
            if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snap))
            {
                hasCachedSensors = true;
                cachedFresh = snap.IsFresh;
                cachedCpu = snap.CpuTemperature;
                cachedBat = snap.BatteryTemperature;
                cachedFan1 = snap.Fan1Rpm;
                cachedFan2 = snap.Fan2Rpm;
            }
            return true;
        });

        double workingSetMb = 0;
        Probe("Process.WorkingSet", errors, true, () =>
        {
            using var current = Process.GetCurrentProcess();
            workingSetMb = current.WorkingSet64 / (1024.0 * 1024.0);
            return true;
        });

        var competing = Probe("Compatibility.CompetingSoftware", errors,
            new CompetingSoftwareInfo(false, "", []),
            () => PcManagerCompatService.DetectLive(bypassCache: true));
        var compatMode = Probe("Compatibility.Mode", errors, PcManagerCompatMode.Auto,
            () => HardwareSettings.PcManagerCompatMode);
        bool yieldFn = PcManagerCompatService.ShouldYieldForMode(compatMode, competing.Detected);
        string cameraSummary = Probe("Camera.Status", errors, "", CameraMuteController.GetCameraDiagnosticSummary);
        string privTaskStatus = Probe("App.PrivilegedTask", errors, "Unknown", PrivilegedHardware.GetTaskDiagnosticStatus);
        string usbBatterySources = Probe("Peripherals.UsbBatterySources", errors, "unavailable", UsbWirelessBatteryService.BuildDiagnosticSummary);
        string biosVersion = Probe("Hardware.BiosVersion", errors, "", () => HardwarePassportCollector.FormatShortBiosVersion(HardwareSettings.ReadCurrentBiosVersion(), null) ?? "");
        int? ramGb = Probe<int?>("Hardware.RamGb", errors, null, () =>
        {
            double availGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0);
            return availGb > 0.5 ? LaptopCheckupService.NormalizeNominalRamGb(availGb) : null;
        });

        sw.Stop();

        return new SelfCheckSnapshot(
            Version: version,
            ProcessPath: processPath,
            Framework: framework,
            OsVersion: osVersion,
            IsAdmin: isAdmin,
            StartupRegistered: startupRegistered,
            StartupPathTransient: startupTransient,
            StartupTargetPath: startupTarget,
            StartupMatchesCurrentExe: startupMatches,
            LogPath: logPath,
            LogExists: logExists,
            LogSizeBytes: logSizeBytes,
            OtherMagicTrayProcesses: otherProcesses,
            ModelName: profile?.ModelName ?? "",
            BoardName: profile?.BoardName ?? "",
            CpuName: profile?.CpuName ?? "",
            CpuVendor: profile?.CpuVendor ?? CpuVendor.Unknown,
            IgpuVendor: profile?.IgpuVendor ?? IntegratedGpuVendor.Unknown,
            Archetype: profile?.Archetype ?? HonorArchetype.GenericWindowsLaptop,
            IsHonorDevice: profile?.IsHonorDevice ?? false,
            HasHonorWmi: profile?.HasHonorWmi ?? false,
            SupportsHonorWinModes: profile?.SupportsHonorWinModes ?? false,
            HasGoodixTouchpad: profile?.HasGoodixTouchpad ?? false,
            HasSpatialAudioApo: profile?.HasSpatialAudioApo ?? false,
            HasMagneticCamera: profile?.HasMagneticCamera ?? false,
            MinRefreshHz: profile?.MinRefreshHz ?? 0,
            MaxRefreshHz: profile?.MaxRefreshHz ?? 0,
            CurrentRefreshHz: currentHz,
            SupportedRefreshRatesText: supportedRatesText,
            HasDiscreteNvidiaGpu: hasDiscreteGpu,
            DiscreteGpuName: profile?.DiscreteGpuName ?? "",
            DgpuPowerState: dgpuPowerState,
            HasMonitorOnNvidia: hasMonitorOnNvidia,
            DisplayCount: displayCount,
            BuiltInDisplayActive: colorInfo.PanelActive,
            BuiltInColorPipeline: colorInfo.Pipeline,
            ColorMenuLabel: colorInfo.MenuLabel,
            BatteryLiveStatus: batteryLive,
            BatteryHealth: batteryHealth,
            WebView2Available: webViewAvailable,
            WebView2RuntimePath: webViewPath,
            WebView2RuntimeType: webViewType,
            HasCachedSensors: hasCachedSensors,
            CachedSensorsFresh: cachedFresh,
            CachedCpuTempC: cachedCpu,
            CachedBatteryTempC: cachedBat,
            CachedFan1Rpm: cachedFan1,
            CachedFan2Rpm: cachedFan2,
            CompetingSoftwareDetected: competing.Detected,
            CompetingSoftwareName: competing.PrimaryAppName,
            CompetingSoftwareProcesses: competing.Detected ? string.Join(", ", competing.MatchedProcesses) : "",
            PcManagerCompatMode: compatMode,
            YieldingFirmwareHotkeys: yieldFn,
            ElapsedMs: sw.ElapsedMilliseconds,
            WorkingSetMb: workingSetMb,
            Errors: errors,
            Vendor: profile?.Vendor ?? LaptopVendor.Generic,
            DisplayDetails: displayDetails,
            CameraSummary: cameraSummary,
            PrivilegedTaskStatus: privTaskStatus,
            DgpuProblemCode: dgpuProblemCode,
            UsbWirelessBatterySources: usbBatterySources,
            BiosVersion: biosVersion,
            RamGb: ramGb);
    }

    internal static string FormatReport(SelfCheckSnapshot s)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(1536);

        sb.AppendLine("=== MagicTray Self-Check ===");
        sb.AppendLine("[App]");
        sb.AppendLine($"Version={s.Version}");
        sb.AppendLine($"ProcessPath={s.ProcessPath}");
        sb.AppendLine($"Framework={s.Framework}");
        sb.AppendLine($"OsVersion={s.OsVersion}");
        sb.AppendLine($"IsAdmin={s.IsAdmin}");
        sb.AppendLine($"StartupRegistered={s.StartupRegistered}");
        sb.AppendLine($"StartupPathTransient={s.StartupPathTransient}");
        sb.AppendLine($"StartupTargetPath={(string.IsNullOrWhiteSpace(s.StartupTargetPath) ? "None" : s.StartupTargetPath)}");
        sb.AppendLine($"StartupMatchesCurrentExe={s.StartupMatchesCurrentExe}");
        if (!string.IsNullOrWhiteSpace(s.PrivilegedTaskStatus))
            sb.AppendLine($"PrivilegedTask={s.PrivilegedTaskStatus}");
        sb.AppendLine($"OtherMagicTrayProcesses={s.OtherMagicTrayProcesses}");
        sb.AppendLine($"LogFile={s.LogPath} (Exists={s.LogExists}, SizeBytes={s.LogSizeBytes})");

        sb.AppendLine();
        sb.AppendLine("[Hardware]");
        sb.AppendLine($"Model={s.ModelName}");
        sb.AppendLine($"Board={s.BoardName}");
        if (!string.IsNullOrWhiteSpace(s.BiosVersion))
            sb.AppendLine($"BiosVersion={s.BiosVersion}");
        sb.AppendLine($"Cpu={s.CpuName}");
        if (s.RamGb is > 0)
            sb.AppendLine($"RamGb={s.RamGb.Value}");
        sb.AppendLine($"CpuVendor={s.CpuVendor}");
        sb.AppendLine($"IgpuVendor={s.IgpuVendor}");
        sb.AppendLine($"Archetype={s.Archetype}");
        sb.AppendLine($"Vendor={s.Vendor}");
        sb.AppendLine($"IsHonorDevice={s.IsHonorDevice}");
        sb.AppendLine($"HasHonorWmi={s.HasHonorWmi}");
        sb.AppendLine($"SupportsHonorWinModes={s.SupportsHonorWinModes}");
        sb.AppendLine($"HasGoodixTouchpad={s.HasGoodixTouchpad}");
        sb.AppendLine($"HasSpatialAudioApo={s.HasSpatialAudioApo}");
        sb.AppendLine($"HasMagneticCamera={s.HasMagneticCamera}");
        if (!string.IsNullOrWhiteSpace(s.CameraSummary))
            sb.AppendLine($"Camera={s.CameraSummary}");
        sb.AppendLine($"UsbBatterySources={(string.IsNullOrWhiteSpace(s.UsbWirelessBatterySources) ? "none" : s.UsbWirelessBatterySources)}");
        sb.AppendLine($"RefreshHz=Current:{s.CurrentRefreshHz}, Range:{s.MinRefreshHz}-{s.MaxRefreshHz}, Supported:[{s.SupportedRefreshRatesText}]");

        sb.AppendLine();
        sb.AppendLine("[GPU & Display]");
        sb.AppendLine($"HasDiscreteNvidiaGpu={s.HasDiscreteNvidiaGpu}");
        sb.AppendLine($"DiscreteGpuName={s.DiscreteGpuName}");
        string dgpuStateLabel = s.DgpuPowerState == GpuController.DgpuPowerState.Sleeping
            ? "Sleeping (D3 passive)"
            : s.DgpuPowerState.ToString();
        sb.AppendLine($"DgpuPowerState={dgpuStateLabel}");
        if (s.DgpuProblemCode.HasValue)
            sb.AppendLine($"DgpuProblemCode={s.DgpuProblemCode.Value}");
        sb.AppendLine($"HasMonitorOnNvidia={s.HasMonitorOnNvidia}");
        sb.AppendLine($"DisplayCount={s.DisplayCount}");
        if (!string.IsNullOrWhiteSpace(s.DisplayDetails))
            sb.AppendLine($"Displays={s.DisplayDetails}");
        sb.AppendLine($"BuiltInDisplayActive={s.BuiltInDisplayActive}");
        sb.AppendLine($"BuiltInColorPipeline={(s.BuiltInColorPipeline.HasValue ? s.BuiltInColorPipeline.Value.ToString() : "N/A")}");
        sb.AppendLine($"ColorMenuLabel={s.ColorMenuLabel}");

        sb.AppendLine();
        sb.AppendLine("[Battery]");
        if (s.BatteryLiveStatus is null && s.BatteryHealth is null)
        {
            sb.AppendLine("Available=False");
        }
        else
        {
            var live = s.BatteryLiveStatus;
            var health = s.BatteryHealth;
            string watts = live?.Watts is { } w
                ? w.ToString("0.0", inv) + " W"
                : "N/A";
            sb.AppendLine($"Available=True");
            sb.AppendLine($"OnAc={(live.HasValue ? live.Value.OnAc.ToString() : "N/A")}");
            sb.AppendLine($"Charging={(live.HasValue ? live.Value.IsCharging.ToString() : "N/A")}");
            sb.AppendLine($"Discharging={(live.HasValue ? live.Value.IsDischarging.ToString() : "N/A")}");
            sb.AppendLine($"Watts={watts}");
            sb.AppendLine($"CapacityMwh={(live?.CapacityMwh?.ToString(inv) ?? "N/A")}");
            sb.AppendLine($"FullMwh={(health?.FullMwh.ToString(inv) ?? live?.FullMwh?.ToString(inv) ?? "N/A")}");
            sb.AppendLine($"HealthPercent={(health.HasValue ? health.Value.HealthPercent.ToString(inv) + "%" : "N/A")}");
            sb.AppendLine($"WearPercent={(health.HasValue ? health.Value.WearPercent.ToString(inv) + "%" : "N/A")}");
            sb.AppendLine($"Cycles={(health?.Cycles?.ToString(inv) ?? "N/A")}");
        }

        sb.AppendLine();
        sb.AppendLine("[Dependencies]");
        sb.AppendLine($"WebView2Available={s.WebView2Available}");
        sb.AppendLine($"WebView2RuntimeType={s.WebView2RuntimeType}");
        sb.AppendLine($"WebView2RuntimePath={(string.IsNullOrWhiteSpace(s.WebView2RuntimePath) ? "N/A" : s.WebView2RuntimePath)}");

        sb.AppendLine();
        sb.AppendLine("[CachedSensors]");
        sb.AppendLine($"Available={s.HasCachedSensors}");
        sb.AppendLine($"Fresh={s.CachedSensorsFresh}");
        sb.AppendLine($"CpuTempC={(s.CachedCpuTempC?.ToString(inv) ?? "N/A")}");
        sb.AppendLine($"BatteryTempC={(s.CachedBatteryTempC?.ToString(inv) ?? "N/A")}");
        sb.AppendLine($"Fan1Rpm={(s.CachedFan1Rpm?.ToString(inv) ?? "N/A")}");
        sb.AppendLine($"Fan2Rpm={(s.CachedFan2Rpm?.ToString(inv) ?? "N/A")}");

        sb.AppendLine();
        sb.AppendLine("[Compatibility]");
        sb.AppendLine($"CompetingSoftwareDetected={s.CompetingSoftwareDetected}");
        sb.AppendLine($"CompetingSoftwareName={(string.IsNullOrWhiteSpace(s.CompetingSoftwareName) ? "None" : s.CompetingSoftwareName)}");
        sb.AppendLine($"CompetingSoftwareProcesses={(string.IsNullOrWhiteSpace(s.CompetingSoftwareProcesses) ? "None" : s.CompetingSoftwareProcesses)}");
        sb.AppendLine($"PcManagerCompatMode={s.PcManagerCompatMode}");
        sb.AppendLine($"YieldingFirmwareHotkeys={s.YieldingFirmwareHotkeys}");

        sb.AppendLine();
        sb.AppendLine("[Result]");
        sb.AppendLine($"ElapsedMs={s.ElapsedMs}");
        sb.AppendLine($"WorkingSetMb={s.WorkingSetMb.ToString("0.0", inv)}");
        sb.AppendLine($"ErrorsCount={s.Errors.Count}");
        sb.AppendLine($"Result={(s.Errors.Count == 0 ? "PASS" : "FAIL")}");
        foreach (string err in s.Errors)
            sb.AppendLine($"Error={err}");

        return sb.ToString();
    }

    private static T Probe<T>(string section, List<string> errors, T fallback, Func<T> func)
    {
        try
        {
            return func();
        }
        catch (Exception ex)
        {
            errors.Add($"{section}: {ex.GetType().Name}: {ex.Message}");
            return fallback;
        }
    }

    private static int CountOtherMagicTrayProcesses()
    {
        int selfPid = Environment.ProcessId;
        int count = 0;
        var processes = Process.GetProcessesByName("MagicTray");
        try
        {
            foreach (var p in processes)
            {
                if (p.Id != selfPid)
                    count++;
            }
        }
        finally
        {
            foreach (var p in processes)
            {
                try { p.Dispose(); } catch { }
            }
        }
        return count;
    }
}
