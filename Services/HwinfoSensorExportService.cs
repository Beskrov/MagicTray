using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Экспорт пассивных EC-датчиков и телеметрии в пользовательскую ветку реестра HWiNFO64:
/// HKCU\Software\HWiNFO64\Sensors\Custom\MagicTray. Никогда не будит спящую dGPU.
/// </summary>
internal static class HwinfoSensorExportService
{
    private const string HwinfoCustomRoot = @"Software\HWiNFO64\Sensors\Custom\MagicTray";
    private static volatile bool _pausedByBatterySaver;

    internal static bool IsPausedByBatterySaver => _pausedByBatterySaver;

    internal static bool ShouldExport(bool featureEnabled, bool safeModeAllowed, bool pausedByBatterySaver, bool isPortable = false)
        => featureEnabled && safeModeAllowed && !pausedByBatterySaver && !isPortable;

    internal static bool PauseForBatterySaver(bool? featureEnabledOverride = null)
    {
        bool enabled = featureEnabledOverride ?? HardwareSettings.ExperimentalHwinfoExportEnabled;
        if (!enabled || _pausedByBatterySaver)
            return false;
        _pausedByBatterySaver = true;
        return true;
    }

    internal static bool ResumeFromBatterySaver()
    {
        if (!_pausedByBatterySaver)
            return false;
        _pausedByBatterySaver = false;
        return true;
    }

    internal static void ExportIfEnabled(string subKeyOverride = HwinfoCustomRoot)
    {
        if (!ShouldExport(
            HardwareSettings.ExperimentalHwinfoExportEnabled,
            SafeModePolicy.IsFeatureAllowed(SafeModeFeature.HwinfoExport),
            _pausedByBatterySaver,
            AppPaths.IsPortable))
        {
            return;
        }

        var snap = DiagnosticsService.CaptureHoverTelemetrySnapshot();
        var hasRaw = HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var rawSnap);
        ExportSnapshot(snap, hasRaw ? rawSnap.RamTemperature : null, subKeyOverride);
    }

    internal static void ExportSnapshot(TrayTelemetrySnapshot snap, int? ramTempC, string subKeyPath = HwinfoCustomRoot)
    {
        try
        {
            WriteSensor(subKeyPath, "Temp0", "CPU (MagicTray EC)", snap.CpuTempC);
            WriteSensor(subKeyPath, "Temp1", "Battery (MagicTray EC)", snap.BatteryTempC);
            WriteSensor(subKeyPath, "Temp2", "RAM DDRS (MagicTray EC)", ramTempC);
            WriteSensor(subKeyPath, "Fan0", "Fan 1 (MagicTray EC)", snap.Fan1Rpm);
            WriteSensor(subKeyPath, "Fan1", "Fan 2 (MagicTray EC)", snap.Fan2Rpm);
            WriteSensor(subKeyPath, "Power0", "Battery Watts (MagicTray)", snap.BatteryWatts);
        }
        catch (Exception ex)
        {
            AppLog.Error("HwinfoSensorExportService.ExportSnapshot failed", ex);
        }
    }

    internal static void Cleanup(string subKeyPath = HwinfoCustomRoot)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static void WriteSensor(string rootPath, string leafName, string label, double? value)
    {
        if (!value.HasValue)
            return;
        using var k = Registry.CurrentUser.CreateSubKey($@"{rootPath}\{leafName}", true);
        if (k is null) return;
        k.SetValue("Name", label, RegistryValueKind.String);
        k.SetValue("Value", value.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture), RegistryValueKind.String);
    }
}
