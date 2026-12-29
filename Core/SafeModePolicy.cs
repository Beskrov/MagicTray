// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

namespace MagicTray;

internal enum SafeModeTier
{
    SafetyCore = 0,
    StableUi = 1,
    RiskyExperiments = 2
}

internal enum SafeModeFeature
{
    // SafetyCore: always active, even in Safe Mode and Shift safe startup.
    BatteryOverheatGuard,
    DgpuMonitorGuard,
    TrayTooltip,
    ClamshellRollback,

    // StableUi: always active in Safe Mode and Shift safe startup.
    AppStylePreset,
    TrayIconStyle,

    // RiskyExperiments: suspended in Safe Mode and Shift safe startup.
    GpuOverclock,
    GpuUnderclock,
    RestoreProfileGpuTuning,
    FnTriggers,
    FnMultimediaHook,
    HwinfoExport,
    WindowLayoutProtection,
    LegacyBacklightWmi,
    CameraBiosSpoof,
    ClamshellActivate,
    AutoDisableTouchpadOnMouse,
    KvmStation,
    ReapplyDgpuDisableOnReboot,
    FanCurveExperimental,
    FanFullSpeed,
    TouchscreenDisabled,
    BiosBrightnessFallback,
    CameraMftChainFix,
    EcoQoSOptOut,
    FnPOverride,
    AudioDeviceWatcher,
    BluetoothBatteryMonitor,
    PrivacyAccessWatcher,
    DisplayColorTone,
    KeepAwakeAutoProcesses,
    BatteryPassportSnapshot
}

/// <summary>
/// Central 3-tier feature gate for Safe Mode and Shift safe startup.
/// Prevents Safe Mode from disabling hardware safety guards or the default UI.
/// </summary>
internal static class SafeModePolicy
{
    internal static SafeModeTier GetTier(SafeModeFeature feature) => feature switch
    {
        SafeModeFeature.BatteryOverheatGuard
            or SafeModeFeature.DgpuMonitorGuard
            or SafeModeFeature.TrayTooltip
            or SafeModeFeature.ClamshellRollback => SafeModeTier.SafetyCore,

        SafeModeFeature.AppStylePreset
            or SafeModeFeature.TrayIconStyle => SafeModeTier.StableUi,

        _ => SafeModeTier.RiskyExperiments
    };

    internal static bool IsFeatureAllowed(SafeModeFeature feature)
        => IsFeatureAllowed(
            feature,
            SafeModeService.IsSafeMode,
            SafeModeService.IsShiftSafeStartup);

    internal static bool IsFeatureAllowed(
        SafeModeFeature feature,
        bool isSafeMode,
        bool isShiftSafeStartup)
    {
        return GetTier(feature) switch
        {
            SafeModeTier.SafetyCore => true,
            SafeModeTier.StableUi => true,
            SafeModeTier.RiskyExperiments => !isSafeMode && !isShiftSafeStartup,
            _ => false
        };
    }

    /// <summary>
    /// Returns true only when an actual risky/experimental feature is enabled.
    /// Safety guards and classic tooltip fallbacks intentionally do not count.
    /// </summary>
    internal static bool HasAnyRiskyExperimentEnabled()
        => HardwareSettings.KvmStationEnabled
           || HardwareSettings.KvmWakeScheduleEnabled
           || HardwareSettings.FanCurveExperimentalEnabled
           || HardwareSettings.FanFullSpeedEnabled
           || HardwareSettings.AutoDisableTouchpadOnMouse
           || HardwareSettings.TouchscreenDisabled
           || HardwareSettings.ExperimentalLegacyBacklightWmi
           || HardwareSettings.ExperimentalBiosBrightnessFallback
           || HardwareSettings.ExperimentalCameraBiosSpoofEnabled
           || HardwareSettings.ExperimentalCameraMftChainFixEnabled
           || HardwareSettings.ExperimentalExtendedGpuOc
           || HardwareSettings.ExperimentalGpuUnderclockEnabled
           || HardwareSettings.ExperimentalRestoreProfileGpuTuning
           || HardwareSettings.ExperimentalFnTriggersEnabled
           || HardwareSettings.ExperimentalFnMultimediaHookEnabled
           || HardwareSettings.ExperimentalClamshellAcEnabled
           || HardwareSettings.ExperimentalHwinfoExportEnabled
           || HardwareSettings.ExperimentalWindowLayoutProtectionEnabled
           || HardwareSettings.ExperimentalFnPBehaviorMode != FnPBehaviorMode.Default;
}
