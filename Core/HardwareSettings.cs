using Microsoft.Win32;

namespace MagicTray;

internal enum PcManagerCompatMode
{
    Auto = 0,
    CompatAlways = 1,
    FullControl = 2
}

internal enum PopupTabPosition
{
    Bottom = 0,
    Left = 1,
    Top = 2
}

internal enum FnPBehaviorMode
{
    Default = 0,
    BiosOverlay = 1,
    CycleSystemProfiles = 2
}

internal enum TrayMiddleClickAction
{
    Off = 0,
    ProfilePicker = 10,
    ClipboardHistory = 11,
    CircleSearch = 12,
    AudioOutputCycle = 13,
    ToggleKeepAwake = 4,
    ScreenOff = 14,
    CleaningMode = 5,
    ToggleBatterySaver = 15
}

internal enum TrayWheelAction
{
    Off = 0,
    Brightness = 1,
    Volume = 2,
    ReminderTimer = 3
}

/// <summary>
/// Состояние приложения в AppSettingsStore (HKCU\Software\MagicTray в обычном режиме
/// либо Data\portable_settings.json в портативном).
/// </summary>
internal static class HardwareSettings
{
    private const string KeyboardBacklightValue = "KeyboardBacklightLevel";
    private const string KeyboardBacklightTimeoutValue = "KeyboardBacklightTimeout";
    private const ushort DefaultBacklightTimeout = 60;
    private const string PerformanceModeValue = "PerformanceModeActive";
    private const string HunterModeValue = "HunterModeActive";
    private const string PowerModeMaskValue = "PowerModeMask";
    private const string ActiveBiosPowerModeCodeValue = "ActiveBiosPowerModeCode";
    private const string LastBiosVersionValue = "LastBiosVersion";
    private const string LastHunterReassertBootStampValue = "LastHunterReassertBootStamp";
    private const string LastSeenWhatsNewVersionValue = "LastSeenWhatsNewVersion";
    private const string LastProfilesHardwareKeyValue = "LastProfilesHardwareKey";
    private const string BuiltInMinRefreshHzValue = "BuiltInMinRefreshHz";
    private const string BuiltInMaxRefreshHzValue = "BuiltInMaxRefreshHz";
    private const string BatteryProtectionValue = "BatteryProtectionMode";
    private const string PreferredBatteryProtectionValue = "PreferredBatteryProtectionMode";
    private const string ChargeOnceReturnModeValue = "ChargeOnceReturnMode";
    private const string ChargeOnceSeenAcValue = "ChargeOnceSeenAc";
    private const string ChargeOnceFullReachedUtcValue = "ChargeOnceFullReachedUtc";
    private const string FnLockEnabledValue = "FnLockEnabled";
    private const string FnLockSupportedValue = "FnLockSupported";
    private const string CameraHardPnpDisableValue = "CameraHardPnpDisable";
    private const string LidPowerOnEnabledValue = "LidPowerOnEnabled";
    private const string LidPowerOnSupportedValue = "LidPowerOnSupported";
    private const string ChargeTurboEnabledValue = "ChargeTurboEnabled";
    private const string ChargeTurboSupportedValue = "ChargeTurboSupported";
    private const string ChargeTurboProtocolValue = "ChargeTurboProtocol";
    private const string DustCleanSupportedValue = "DustCleanSupported";
    private const string DustCleanActiveValue = "DustCleanActive";
    private const string CustomFanCurveSupportedValue = "CustomFanCurveSupported";
    private const string SmartBacklightMouseWakeValue = "SmartBacklightMouseWake";
    private const string SmartBacklightIdleSecondsValue = "SmartBacklightIdleSeconds";
    private const string SmartBacklightOffOnLockValue = "SmartBacklightOffOnLock";
    private const string SmartBacklightOffLowBatteryValue = "SmartBacklightOffLowBattery";
    private const string SmartBacklightStartupLevelValue = "SmartBacklightStartupLevel";
    private const string SmartBacklightAlsEnabledValue = "SmartBacklightAlsEnabled";
    private const string SmartBacklightAlsLevelValue = "SmartBacklightAlsLevel";
    private const string SmartBacklightAlsThresholdLuxValue = "SmartBacklightAlsThresholdLux";
    private const string ClipboardHistoryEnabledValue = "ClipboardHistoryEnabled";
    private const string ClipboardHistoryOrphanHealedValue = "ClipboardHistoryOrphanHealed";
    private const string ClipboardHotkeyModifiersValue = "ClipboardHotkeyModifiers";
    private const string ClipboardHotkeyKeyValue = "ClipboardHotkeyKey";
    private const string ClipboardAutoPasteValue = "ClipboardAutoPaste";
    private const string CircleSearchHotkeyModifiersValue = "CircleSearchHotkeyModifiers";
    private const string CircleSearchHotkeyKeyValue = "CircleSearchHotkeyKey";
    private const string TextLayoutHotkeyModifiersValue = "TextLayoutHotkeyModifiers";
    private const string TextLayoutHotkeyKeyValue = "TextLayoutHotkeyKey";
    private const string TextCaseHotkeyModifiersValue = "TextCaseHotkeyModifiers";
    private const string TextCaseHotkeyKeyValue = "TextCaseHotkeyKey";
    private const string TextLayoutAutoSwitchKeyboardValue = "TextLayoutAutoSwitchKeyboard";
    private const string TextLayoutLastWordFallbackValue = "TextLayoutLastWordFallback";
    private const string CircleSearchEngineValue = "CircleSearchEngine";
    private const string CircleSearchOcrLangValue = "CircleSearchOcrLang";
    private const string CircleSearchTranslateTargetValue = "CircleSearchTranslateTarget";
    private const string PowerUnlockValue = "PowerUnlockEnabled";
    private const string BacklightScheduleEnabledValue = "BacklightScheduleEnabled";
    private const string BacklightOnHourValue = "BacklightOnHour";
    private const string BacklightOffHourValue = "BacklightOffHour";
    private const string BacklightScheduleLevelValue = "BacklightScheduleLevel";
    private const string TouchpadHapticsValue = "TouchpadHapticsLevel";
    private const string TouchpadPressSensitivityValue = "TouchpadPressSensitivity";
    private const string TouchpadEdgeGesturePrefix = "TouchpadEdgeGesture.";
    private const string PendingHardwareCommandValue = "PendingHardwareCommand";
    private const string HardwareCommandResultValue = "HardwareCommandResult";
    private const string SensorSnapshotValue = "SensorSnapshot";
    private const string PcManagerCompatModeValue = "PcManagerCompatMode";
    private const string PcManagerNoticeDismissedValue = "PcManagerNoticeDismissed";
    private const string FirstRunClickHintShownValue = "FirstRunClickHintShown";
    private const string PortableCheckupOfferDismissedValue = "PortableCheckupOfferDismissed";
    private const string PopupTabPositionValue = "PopupTabPosition";
    private const string TrayIconAutoPromotedPathValue = "TrayIconAutoPromotedPath";
    private const string QuietTriggersMigratedValue = "QuietTriggersMigrated";
    private const string WifiAutoOffOnSleepValue = "WifiAutoOffOnSleep";
    private const string WifiAutoRestorePendingValue = "WifiAutoRestorePending";
    private const string AutoBatteryRestoreValue = "AutoBatteryRestoreState";
    private const string AuxBestScoresValue = "AuxBestScores";
    private const string SessionInProgressValue = "SessionInProgress";
    private const string LastCrashDetectedValue = "LastCrashDetected";
    private const string LastCrashSummaryValue = "LastCrashSummary";
    private const string UiEcoQoSOptOutValue = "UiEcoQoSOptOut";
    private const string WmiWorkerEcoQoSOptOutValue = "WmiWorkerEcoQoSOptOut";
    private const string KvmStationEnabledValue = "KvmStationEnabled";
    private const string KvmPreventAcHibernateValue = "KvmPreventAcHibernate";
    private const string KvmPreviousAcHibernateSecValue = "KvmPreviousAcHibernateSec";
    private const string KvmWakeScheduleEnabledValue = "KvmWakeScheduleEnabled";
    private const string KvmWakeScheduleTimeValue = "KvmWakeScheduleTime";
    private const string FanCurveExperimentalEnabledValue = "FanCurveExperimentalEnabled";
    private const string FanCustomCurvePointsValue = "FanCustomCurvePoints";
    private const string FanFullSpeedEnabledValue = "FanFullSpeedEnabled";
    private const string AutoDisableTouchpadOnMouseValue = "AutoDisableTouchpadOnMouse";
    private const string TouchscreenDisabledValue = "TouchscreenDisabled";
    private const string ExperimentalLegacyBacklightWmiValue = "ExperimentalLegacyBacklightWmi";
    private const string ExperimentalExtendedGpuOcValue = "ExperimentalExtendedGpuOc";
    private const string ExperimentalFnTriggersEnabledValue = "ExperimentalFnTriggersEnabled";
    private const string ExperimentalFnMultimediaHookEnabledValue = "ExperimentalFnMultimediaHookEnabled";
    private const string ExperimentalFnSuppressMultimediaDefaultValue = "ExperimentalFnSuppressMultimediaDefault";
    private const string ExperimentalHideUnsupportedValue = "ExperimentalHideUnsupported";
    private const string ExperimentalBiosBrightnessFallbackValue = "ExperimentalBiosBrightnessFallback";
    private const string ExperimentalCameraBiosSpoofEnabledValue = "ExperimentalCameraBiosSpoofEnabled";
    private const string ExperimentalCameraBiosTargetModelValue = "ExperimentalCameraBiosTargetModel";
    private const string ExperimentalCameraBiosSavedModelValue = "ExperimentalCameraBiosSavedModel";
    private const string ExperimentalCameraMftChainFixEnabledValue = "ExperimentalCameraMftChainFixEnabled";
    private const string DeckHiddenSectionsValue = "DeckHiddenSections";
    private const string DeckPinnedActionsValue = "DeckPinnedActions";
    private const string DeckV170BenchmarkMigratedValue = "DeckV170BenchmarkMigrated";
    private const string PreferredBuildFlavorValue = "PreferredBuildFlavor";
    private const string ManualDgpuDisabledValue = "ManualDgpuDisabled";
    private const string ElevatedStartupTaskEnabledValue = "ElevatedStartupTaskEnabled";
    private const string ElevationDeclinedByUserValue = "ElevationDeclinedByUser";
    private const string ShowAdminBadgesValue = "ShowAdminBadges";
    private const string ExperimentalFnPBehaviorModeValue = "ExperimentalFnPBehaviorMode";
    private const string ExperimentalFnPCycleSlotCsvValue = "ExperimentalFnPCycleSlotCsv";
    private const string ExperimentalFnPOverlaySmartSlotValue = "ExperimentalFnPOverlaySmartSlot";
    private const string ExperimentalFnPOverlayPerfSlotValue = "ExperimentalFnPOverlayPerfSlot";
    private const string TrayMiddleClickActionValue = "TrayMiddleClickAction";
    private const string TrayWheelActionValue = "TrayWheelAction";
    private const string DisplayColorTempKelvinValue = "DisplayColorTempKelvin";
    private const string DisplayAutoToneEnabledValue = "DisplayAutoToneEnabled";
    private const string MeetingPreferredOutputIdValue = "MeetingPreferredOutputId";
    private const string MeetingPreferredOutputNameValue = "MeetingPreferredOutputName";
    private const string MeetingPreferredInputIdValue = "MeetingPreferredInputId";
    private const string MeetingPreferredInputNameValue = "MeetingPreferredInputName";
    private const string MeetingUseQuietProfileValue = "MeetingUseQuietProfile";
    private const string MeetingEnableDndValue = "MeetingEnableDnd";
    private const string MeetingShowMicOverlayValue = "MeetingShowMicOverlay";
    private const string MeetingMicOverlayOpacityPercentValue = "MeetingMicOverlayOpacityPercent";
    private const string MeetingMicOverlayXValue = "MeetingMicOverlayX";
    private const string MeetingMicOverlayYValue = "MeetingMicOverlayY";
    private const string PrivacyAccessAlertsEnabledValue = "PrivacyAccessAlertsEnabled";
    private const string CopilotRemapModeValue = "CopilotRemapMode";
    private const string CopilotActionIdValue = "CopilotActionId";
    private const string CopilotExePathValue = "CopilotExePath";
    private const string FirstRunUtcValue = "FirstRunUtc";
    private const string SupportTickerDismissedValue = "SupportTickerDismissed";
    private const string CircleSearchSaveImageToScreenshotsValue = "CircleSearchSaveImageToScreenshots";
    private const string CircleSearchAllMonitorsValue = "CircleSearchAllMonitors";
    private const string ExperimentalGpuUnderclockEnabledValue = "ExperimentalGpuUnderclockEnabled";
    private const string ExperimentalRestoreProfileGpuTuningValue = "ExperimentalRestoreProfileGpuTuning";
    private const string LastProfileGpuTuningSlotValue = "LastProfileGpuTuningSlot";
    private const string RamTempSupportedValue = "RamTempSupported";
    private const string FanPwmSupportedValue = "FanPwmSupported";
    private const string AppProfileHoldSecondsValue = "AppProfileHoldSeconds";
    private const string GpuOcThermalResetEnabledValue = "GpuOcThermalResetEnabled";
    private const string GpuOcThermalResetTempCValue = "GpuOcThermalResetTempC";
    private const string AutoBatteryProfileSlotValue = "AutoBatteryProfileSlot";
    private const string ExperimentalClamshellAcEnabledValue = "ExperimentalClamshellAcEnabled";
    private const string ExperimentalClamshellDisableFingerprintValue = "ExperimentalClamshellDisableFingerprint";
    private const string ClamshellDisabledFingerprintDevicesValue = "ClamshellDisabledFingerprintDevices";
    private const string KeepAwakeKeepDisplayOnValue = "KeepAwakeKeepDisplayOn";
    private const string KeepAwakeAllowDisplayOffWhileLockedValue = "KeepAwakeAllowDisplayOffWhileLocked";
    private const string KeepAwakeAutoProcessesEnabledValue = "KeepAwakeAutoProcessesEnabled";
    private const string KeepAwakeAutoProcessListValue = "KeepAwakeAutoProcessList";
    private const string ScreenOnTimeStateValue = "ScreenOnTimeState";
    private const string ExperimentalMicApoSceneValue = "ExperimentalMicApoScene";
    private const string ExperimentalBatteryOverheatGuardEnabledValue = "ExperimentalBatteryOverheatGuardEnabled";
    private const string ExperimentalBatteryCalibrationReminderDaysValue = "ExperimentalBatteryCalibrationReminderDays";
    private const string LastBatteryFullCalibrationUtcValue = "LastBatteryFullCalibrationUtc";
    private const string ExperimentalHwinfoExportEnabledValue = "ExperimentalHwinfoExportEnabled";
    private const string MiniMonitorMetricsMaskValue = "MiniMonitorMetricsMask";
    private const string MiniMonitorTopMostValue = "MiniMonitorTopMost";
    private const string ReapplyDgpuDisableOnRebootValue = "ReapplyDgpuDisableOnReboot";
    private const string CircleSearchScreenshotsDirectoryValue = "CircleSearchScreenshotsDirectory";
    private const string MiniMonitorOverlayModeValue = "MiniMonitorOverlayMode";
    private const string MiniMonitorBgOpacityPercentValue = "MiniMonitorBgOpacityPercent";
    private const string MiniMonitorTextBackdropValue = "MiniMonitorTextBackdrop";
    private const string MiniMonitorFontColorPresetValue = "MiniMonitorFontColorPreset";
    private const string MiniMonitorShowFrameGraphValue = "MiniMonitorShowFrameGraph";
    private const string MiniMonitorHotkeyModifiersValue = "MiniMonitorHotkeyModifiers";
    private const string MiniMonitorHotkeyKeyValue = "MiniMonitorHotkeyKey";
    private const string ExperimentalWindowLayoutProtectionEnabledValue = "ExperimentalWindowLayoutProtectionEnabled";
    private const string ExperimentalAppStylePresetValue = "ExperimentalAppStylePreset";
    private const string ExperimentalTrayIconStyleValue = "ExperimentalTrayIconStyle";
    private const string ExperimentalStyledTrayTickerEnabledValue = "ExperimentalStyledTrayTickerEnabled";
    private const string TrayHeaderModeValue = "TrayHeaderMode";
    private const string DismissedTickerIdsValue = "DismissedTickerIds";
    private const string SnoozedTickerItemsValue = "SnoozedTickerItems";
    private const string PeripheralBatteryBackgroundPollEnabledValue = "PeripheralBatteryBackgroundPollEnabled";
    private const string TrayQuickHeaderIdsValue = "TrayQuickHeaderIds";
    private const string BackgroundFeaturesHiddenOnDeckValue = "BackgroundFeaturesHiddenOnDeck";
    private const string AppLanguageOverrideValue = "AppLanguageOverride";

    internal readonly record struct AutoBatteryRestoreSnapshot(
        bool DisabledDgpu,
        int PreviousRefreshHz,
        GpuController.IntegratedGpuPowerMode? PreviousIgpuMode,
        bool EnabledDrr,
        bool? PreviousAdaptiveBrightness,
        int PreviousBrightness,
        int? AppliedBatteryProfileSlot = null,
        int? PreviousProfileSlot = null,
        bool ManualOnAc = false,
        bool PausedRemoteWork = false,
        int? PreviousEnergySaverThreshold = null,
        int? PreviousRtcWake = null,
        int? PreviousHibernateIdleSec = null,
        int? PreviousPcieAspm = null,
        int? PreviousUsbSuspend = null,
        bool PausedKeepAwake = false,
        bool PausedHwinfoExport = false)
    {
        internal bool HasAnyPending =>
            DisabledDgpu
            || PreviousRefreshHz > 0
            || PreviousIgpuMode.HasValue
            || EnabledDrr
            || PreviousAdaptiveBrightness.HasValue
            || PreviousBrightness >= 0
            || AppliedBatteryProfileSlot.HasValue
            || ManualOnAc
            || PausedRemoteWork
            || PreviousEnergySaverThreshold.HasValue
            || PreviousRtcWake.HasValue
            || PreviousHibernateIdleSec.HasValue
            || PreviousPcieAspm.HasValue
            || PreviousUsbSuspend.HasValue
            || PausedKeepAwake
            || PausedHwinfoExport;

        internal static readonly AutoBatteryRestoreSnapshot Empty = new(false, 0, null, false, null, -1, null, null, false, false);
    }

    // Все обращения сериализуются в AppSettingsStore (HKCU\Software\MagicTray или portable_settings.json).

    internal readonly record struct TooltipState(
        string? SensorSnapshot,
        bool PerformanceModeActive,
        bool HunterModeActive,
        KeyboardBacklightLevel? KeyboardBacklight,
        BatteryProtectionMode? BatteryProtection);

    /// <summary>Читает всё, что нужно подсказке трея, за один заход.</summary>
    internal static TooltipState ReadTooltipState()
        => AppSettingsStore.ReadBatch(get => new TooltipState(
            get(SensorSnapshotValue) as string,
            get(PerformanceModeValue) as int? is { } performance && performance != 0,
            get(HunterModeValue) as int? is { } hunter && hunter != 0,
            ParseEnum<KeyboardBacklightLevel>(get(KeyboardBacklightValue) as string),
            ParseEnum<BatteryProtectionMode>(get(BatteryProtectionValue) as string)));

    internal static string? SensorSnapshot
    {
        get => ReadString(SensorSnapshotValue);
        set => WriteString(SensorSnapshotValue, value);
    }

    internal static string? PendingHardwareCommand
    {
        get => ReadString(PendingHardwareCommandValue);
        set => WriteString(PendingHardwareCommandValue, value);
    }

    /// <summary>Итог последней команды привилегированного экземпляра: номер запроса и код.</summary>
    internal static string? HardwareCommandResult
    {
        get => ReadString(HardwareCommandResultValue);
        set => WriteString(HardwareCommandResultValue, value);
    }

    internal static bool BacklightScheduleEnabled
    {
        get => ReadInt(BacklightScheduleEnabledValue) is { } value && value != 0;
        set => WriteInt(BacklightScheduleEnabledValue, value ? 1 : 0);
    }

    internal static int BacklightOnHour
    {
        get => ReadInt(BacklightOnHourValue) ?? 18;
        set => WriteInt(BacklightOnHourValue, Math.Clamp(value, 0, 23));
    }

    internal static int BacklightOffHour
    {
        get => ReadInt(BacklightOffHourValue) ?? 6;
        set => WriteInt(BacklightOffHourValue, Math.Clamp(value, 0, 23));
    }

    /// <summary>Уровень, который включает расписание. Off здесь бессмысленно, поэтому заменяется на Low.</summary>
    internal static KeyboardBacklightLevel BacklightScheduleLevel
    {
        get => ReadEnum<KeyboardBacklightLevel>(BacklightScheduleLevelValue) is { } level
            && level != KeyboardBacklightLevel.Off
            ? level
            : KeyboardBacklightLevel.Low;
        set => WriteEnum<KeyboardBacklightLevel>(BacklightScheduleLevelValue,
            value == KeyboardBacklightLevel.Off ? KeyboardBacklightLevel.Low : value);
    }

    /// <summary>
    /// Режим, который сейчас в EC. Значение перечитывается при каждом опросе
    /// датчиков, поэтому прошивка, забывшая пороги, его перепишет.
    /// </summary>
    internal static BatteryProtectionMode? BatteryProtection
    {
        get => ReadEnum<BatteryProtectionMode>(BatteryProtectionValue);
        set => WriteEnum(BatteryProtectionValue, value);
    }

    /// <summary>
    /// Режим, выбранный человеком в меню. Опрос датчиков его не трогает -
    /// именно к нему возвращаются пороги после пробуждения.
    /// </summary>
    internal static BatteryProtectionMode? PreferredBatteryProtection
    {
        get => ReadEnum<BatteryProtectionMode>(PreferredBatteryProtectionValue);
        set => WriteEnum(PreferredBatteryProtectionValue, value);
    }

    /// <summary>
    /// Прежний режим защиты батареи при активной опции «Зарядить до 100% один раз».
    /// null — разовая полная зарядка не активна.
    /// </summary>
    internal static BatteryProtectionMode? ChargeOnceReturnMode
    {
        get => ReadEnum<BatteryProtectionMode>(ChargeOnceReturnModeValue);
        set
        {
            WriteEnum(ChargeOnceReturnModeValue, value);
            if (value is null)
            {
                WriteInt(ChargeOnceSeenAcValue, null);
                WriteString(ChargeOnceFullReachedUtcValue, null);
            }
        }
    }

    internal static bool ChargeOnceSeenAc
    {
        get => ReadInt(ChargeOnceSeenAcValue) is { } v && v != 0;
        set => WriteInt(ChargeOnceSeenAcValue, value ? 1 : 0);
    }

    internal static DateTime? ChargeOnceFullReachedUtc
    {
        get
        {
            var raw = ReadString(ChargeOnceFullReachedUtcValue);
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            return DateTime.TryParse(
                raw,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var dt)
                ? dt.ToUniversalTime()
                : null;
        }
        set => WriteString(
            ChargeOnceFullReachedUtcValue,
            value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static bool? FnLockEnabled
    {
        get => ReadInt(FnLockEnabledValue) is { } value ? value != 0 : null;
        set => WriteInt(FnLockEnabledValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    /// <summary>
    /// null — умный автовыбор (мягкий чёрный кадр на SonixDeviceMFT без Studio Effects,
    /// жёсткое PnP-отключение на multipinmft / Windows Studio Effects);
    /// true/false — явный выбор пользователя во вкладке «Хоткеи».
    /// </summary>
    internal static bool? CameraHardPnpDisable
    {
        get => ReadInt(CameraHardPnpDisableValue) is { } value ? value != 0 : null;
        set => WriteInt(CameraHardPnpDisableValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? FnLockSupported
    {
        get => ReadInt(FnLockSupportedValue) is { } value ? value != 0 : null;
        set => WriteInt(FnLockSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? LidPowerOnEnabled
    {
        get => ReadInt(LidPowerOnEnabledValue) is { } value ? value != 0 : null;
        set => WriteInt(LidPowerOnEnabledValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? LidPowerOnSupported
    {
        get => ReadInt(LidPowerOnSupportedValue) is { } value ? value != 0 : null;
        set => WriteInt(LidPowerOnSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? ChargeTurboEnabled
    {
        get => ReadInt(ChargeTurboEnabledValue) is { } value ? value != 0 : null;
        set => WriteInt(ChargeTurboEnabledValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? ChargeTurboSupported
    {
        get => ReadInt(ChargeTurboSupportedValue) is { } value ? value != 0 : null;
        set => WriteInt(ChargeTurboSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    /// <summary>
    /// Кэш поддерживаемого WMI-протокола быстрой зарядки:
    /// 0 = не поддерживается, 1 = 0x3406/0x3306, null = ещё не определялся.
    /// </summary>
    internal static int? ChargeTurboProtocol
    {
        get => ReadInt(ChargeTurboProtocolValue);
        set => WriteInt(ChargeTurboProtocolValue, value);
    }

    internal static bool? DustCleanSupported
    {
        get => ReadInt(DustCleanSupportedValue) is { } value ? value != 0 : null;
        set => WriteInt(DustCleanSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool DustCleanActive
    {
        get => ReadInt(DustCleanActiveValue) is { } value && value != 0;
        set => WriteInt(DustCleanActiveValue, value ? 1 : 0);
    }

    internal static bool? CustomFanCurveSupported
    {
        get => ReadInt(CustomFanCurveSupportedValue) is { } value ? value != 0 : null;
        set => WriteInt(CustomFanCurveSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool SmartBacklightMouseWake
    {
        get => ReadInt(SmartBacklightMouseWakeValue) is { } value && value != 0;
        set => WriteInt(SmartBacklightMouseWakeValue, value ? 1 : 0);
    }

    internal static int SmartBacklightIdleSeconds
    {
        get => ReadInt(SmartBacklightIdleSecondsValue) is { } value and >= 0 and <= 3600
            ? value
            : KeyboardBacklightTimeout;
        set => WriteInt(SmartBacklightIdleSecondsValue, Math.Clamp(value, 0, 3600));
    }

    internal static bool SmartBacklightOffOnLock
    {
        get => ReadInt(SmartBacklightOffOnLockValue) is not 0;
        set => WriteInt(SmartBacklightOffOnLockValue, value ? 1 : 0);
    }

    internal static bool SmartBacklightOffLowBattery
    {
        get => ReadInt(SmartBacklightOffLowBatteryValue) is { } value && value != 0;
        set => WriteInt(SmartBacklightOffLowBatteryValue, value ? 1 : 0);
    }

    internal static KeyboardBacklightLevel? SmartBacklightStartupLevel
    {
        get => ReadEnum<KeyboardBacklightLevel>(SmartBacklightStartupLevelValue);
        set => WriteEnum(SmartBacklightStartupLevelValue, value);
    }

    internal static bool SmartBacklightAlsEnabled
    {
        get => ReadInt(SmartBacklightAlsEnabledValue) is { } value && value != 0;
        set => WriteInt(SmartBacklightAlsEnabledValue, value ? 1 : 0);
    }

    internal static KeyboardBacklightLevel SmartBacklightAlsLevel
    {
        get
        {
            if (ReadEnum<KeyboardBacklightLevel>(SmartBacklightAlsLevelValue) is { } saved
                and (KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High))
                return saved;
            if (KeyboardBacklight is { } cur and (KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High))
                return cur;
            if (SmartBacklightStartupLevel is { } start and (KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High))
                return start;
            return KeyboardBacklightLevel.Low;
        }
        set => WriteEnum<KeyboardBacklightLevel>(
            SmartBacklightAlsLevelValue,
            value == KeyboardBacklightLevel.High ? KeyboardBacklightLevel.High : KeyboardBacklightLevel.Low);
    }

    internal static int SmartBacklightAlsThresholdLux
    {
        get => ReadInt(SmartBacklightAlsThresholdLuxValue) is { } value and >= 5 and <= 200 ? value : 20;
        set => WriteInt(SmartBacklightAlsThresholdLuxValue, Math.Clamp(value, 5, 200));
    }

    internal static bool ClipboardHistoryEnabled
    {
        get => ReadInt(ClipboardHistoryEnabledValue) is not 0;
        set => WriteInt(ClipboardHistoryEnabledValue, value ? 1 : 0);
    }

    internal static bool ClipboardHistoryOrphanHealed
    {
        get => ReadInt(ClipboardHistoryOrphanHealedValue) == 1;
        set => WriteInt(ClipboardHistoryOrphanHealedValue, value ? 1 : 0);
    }

    internal static uint ClipboardHotkeyModifiers
    {
        get => ReadInt(ClipboardHotkeyModifiersValue) is { } v ? unchecked((uint)v) : 0x0003u; // Ctrl + Alt
        set => WriteInt(ClipboardHotkeyModifiersValue, unchecked((int)value));
    }

    internal static uint ClipboardHotkeyKey
    {
        get => ReadInt(ClipboardHotkeyKeyValue) is { } v ? unchecked((uint)v) : 0x56u; // V
        set => WriteInt(ClipboardHotkeyKeyValue, unchecked((int)value));
    }

    internal static bool HasCustomClipboardHotkey
        => ReadInt(ClipboardHotkeyModifiersValue).HasValue && ReadInt(ClipboardHotkeyKeyValue).HasValue;

    internal static bool ClipboardAutoPaste
    {
        get => ReadInt(ClipboardAutoPasteValue) is not 0;
        set => WriteInt(ClipboardAutoPasteValue, value ? 1 : 0);
    }

    internal static uint CircleSearchHotkeyModifiers
    {
        get => ReadInt(CircleSearchHotkeyModifiersValue) is { } v ? unchecked((uint)v) : 0x0003u; // Ctrl + Alt
        set => WriteInt(CircleSearchHotkeyModifiersValue, unchecked((int)value));
    }

    internal static uint CircleSearchHotkeyKey
    {
        get => ReadInt(CircleSearchHotkeyKeyValue) is { } v ? unchecked((uint)v) : 0x53u; // S
        set => WriteInt(CircleSearchHotkeyKeyValue, unchecked((int)value));
    }

    internal static bool HasCustomCircleSearchHotkey
        => ReadInt(CircleSearchHotkeyModifiersValue).HasValue && ReadInt(CircleSearchHotkeyKeyValue).HasValue;

    internal static string CircleSearchEngine
    {
        get => ReadString(CircleSearchEngineValue) is { Length: > 0 } s ? s : "auto";
        set => WriteString(CircleSearchEngineValue, value);
    }

    internal static string CircleSearchOcrLang
    {
        get => ReadString(CircleSearchOcrLangValue) is { Length: > 0 } s ? s : "auto";
        set => WriteString(CircleSearchOcrLangValue, value);
    }

    internal static string CircleSearchTranslateTarget
    {
        get => ReadString(CircleSearchTranslateTargetValue) is { Length: > 0 } s ? s : "ru";
        set
        {
            string normalized = value?.Trim().ToLowerInvariant() switch
            {
                "en" => "en",
                "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" => "zh-CN",
                _ => "ru"
            };
            WriteString(CircleSearchTranslateTargetValue, normalized);
        }
    }

    internal static string AppLanguageOverride
    {
        get => (ReadString(AppLanguageOverrideValue) ?? "auto").Trim().ToLowerInvariant() switch
        {
            "ru" => "ru",
            "en" => "en",
            "zh" => "zh",
            _ => "auto"
        };
        set
        {
            string normalized = (value ?? "auto").Trim().ToLowerInvariant() switch
            {
                "ru" => "ru",
                "en" => "en",
                "zh" => "zh",
                _ => "auto"
            };
            WriteString(AppLanguageOverrideValue, normalized);
        }
    }

    /// <summary>
    /// Переносит выбор, сделанный до появления отдельного значения: при первом
    /// запуске новой сборки в BatteryProtectionMode лежит последний режим,
    /// который пользователь видел в меню.
    /// </summary>
    internal static void SeedPreferredBatteryProtection()
    {
        if (AppSettingsStore.HasValue(PreferredBatteryProtectionValue))
            return;
        if (AppSettingsStore.GetString(BatteryProtectionValue) is string current)
            AppSettingsStore.SetString(PreferredBatteryProtectionValue, current);
    }

    internal static bool? PowerUnlock
    {
        get => ReadInt(PowerUnlockValue) is { } value ? value != 0 : null;
        set => WriteInt(PowerUnlockValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static KeyboardBacklightLevel? KeyboardBacklight
    {
        get => ReadEnum<KeyboardBacklightLevel>(KeyboardBacklightValue);
        set => WriteEnum(KeyboardBacklightValue, value);
    }

    /// <summary>
    /// Определяет таймаут автоотключения подсветки с миграцией со старого ключа SmartBacklightIdleSeconds.
    /// </summary>
    internal static ushort ResolveBacklightTimeoutSeconds(
        int? hardwareTimeout,
        int? legacySmartIdle,
        ushort defaultSeconds = DefaultBacklightTimeout)
    {
        if (hardwareTimeout is >= 0 and <= ushort.MaxValue)
            return (ushort)hardwareTimeout.Value;
        if (legacySmartIdle is >= 0 and <= ushort.MaxValue)
            return (ushort)legacySmartIdle.Value;
        return defaultSeconds;
    }

    /// <summary>
    /// Таймаут автоотключения подсветки в секундах; 0 - не выключать.
    /// Если пользователь ничего не выбирал, действует умолчание - 1 минута.
    /// </summary>
    internal static ushort KeyboardBacklightTimeout
    {
        get => ResolveBacklightTimeoutSeconds(
            ReadInt(KeyboardBacklightTimeoutValue),
            ReadInt(SmartBacklightIdleSecondsValue));
        set => WriteInt(KeyboardBacklightTimeoutValue, value);
    }

    internal static TouchpadHapticsLevel? TouchpadHaptics
    {
        get => ReadEnum<TouchpadHapticsLevel>(TouchpadHapticsValue);
        set => WriteEnum(TouchpadHapticsValue, value);
    }

    internal static TouchpadHapticsLevel? TouchpadPressSensitivity
    {
        get => ReadEnum<TouchpadHapticsLevel>(TouchpadPressSensitivityValue);
        set => WriteEnum(TouchpadPressSensitivityValue, value);
    }

    internal static bool PerformanceModeActive
    {
        get => ReadInt(PerformanceModeValue) is { } value && value != 0;
        set => WriteInt(PerformanceModeValue, value ? 1 : 0);
    }

    /// <summary>
    /// Режим HUNTER, третий режим игровых моделей. Его включает только
    /// HONOR PC Manager; приложение режим показывает, но не переключает.
    /// </summary>
    internal static bool HunterModeActive
    {
        get => ReadInt(HunterModeValue) is { } value && value != 0;
        set => WriteInt(HunterModeValue, value ? 1 : 0);
    }

    internal static int? PowerModeMask
    {
        get => ReadInt(PowerModeMaskValue);
        set => WriteInt(PowerModeMaskValue, value);
    }

    internal static int? ActiveBiosPowerModeCode
    {
        get => ReadInt(ActiveBiosPowerModeCodeValue);
        set => WriteInt(ActiveBiosPowerModeCodeValue, value);
    }

    internal static string? LastBiosVersion
    {
        get => ReadString(LastBiosVersionValue);
        set => WriteString(LastBiosVersionValue, value);
    }

    internal static string? LastHunterReassertBootStamp
    {
        get => ReadString(LastHunterReassertBootStampValue);
        set => WriteString(LastHunterReassertBootStampValue, value);
    }

    internal static string? LastSeenWhatsNewVersion
    {
        get => ReadString(LastSeenWhatsNewVersionValue);
        set => WriteString(LastSeenWhatsNewVersionValue, value);
    }

    internal static string? LastProfilesHardwareKey
    {
        get => ReadString(LastProfilesHardwareKeyValue);
        set => WriteString(LastProfilesHardwareKeyValue, value);
    }

    private static string? _processBiosVersion;

    internal static string? ReadCurrentBiosVersion()
    {
        if (!string.IsNullOrWhiteSpace(_processBiosVersion))
            return _processBiosVersion;

        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            using var results = searcher.Get();
            string? wmiBios = null;
            foreach (System.Management.ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (wmiBios is not null)
                        continue;
                    var candidate = Convert.ToString(item["SMBIOSBIOSVersion"])?.Trim();
                    if (!string.IsNullOrWhiteSpace(candidate))
                        wmiBios = candidate;
                }
            }
            if (!string.IsNullOrWhiteSpace(wmiBios))
            {
                _processBiosVersion = wmiBios;
                return wmiBios;
            }
        }
        catch { }

        try
        {
            var regBios = Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion", string.Empty))?.Trim();
            if (!string.IsNullOrWhiteSpace(regBios))
            {
                _processBiosVersion = regBios;
                return regBios;
            }
        }
        catch { }

        return null;
    }

    internal static bool ShouldResetBiosCapabilityCache(string? previousBiosVersion, string? currentBiosVersion)
    {
        if (string.IsNullOrWhiteSpace(currentBiosVersion))
            return false;
        if (string.IsNullOrWhiteSpace(previousBiosVersion))
            return true;
        return !string.Equals(previousBiosVersion.Trim(), currentBiosVersion.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static void ResetBiosCapabilityCache()
    {
        ChargeTurboSupported = null;
        ChargeTurboProtocol = null;
        DustCleanSupported = null;
        CustomFanCurveSupported = null;
        RamTempSupported = null;
        FanPwmSupported = null;
        LidPowerOnSupported = null;
        FnLockSupported = null;
        PowerModeMask = null;
        HardwareCapabilities.ResetCache();
    }

    internal static bool SyncBiosCapabilityCacheForCurrentBios()
    {
        string? current = ReadCurrentBiosVersion();
        string? previous = LastBiosVersion;
        if (!ShouldResetBiosCapabilityCache(previous, current))
            return false;

        AppLog.Info($"BIOS version changed ({previous ?? "none"} -> {current}); resetting cached BIOS capability flags for re-probing.");
        ResetBiosCapabilityCache();
        LastBiosVersion = current!.Trim();
        return true;
    }

    internal static int? BuiltInMinRefreshHz
    {
        get => ReadInt(BuiltInMinRefreshHzValue);
        set => WriteInt(BuiltInMinRefreshHzValue, value);
    }

    internal static int? BuiltInMaxRefreshHz
    {
        get => ReadInt(BuiltInMaxRefreshHzValue);
        set => WriteInt(BuiltInMaxRefreshHzValue, value);
    }

    /// <summary>
    /// Состояние жеста на краю экрана. null - пользователь его не менял,
    /// действует умолчание прошивки (жест включён).
    /// </summary>
    internal static bool? GetTouchpadEdgeGesture(TouchpadEdgeGesture gesture)
        => ReadInt(TouchpadEdgeGesturePrefix + gesture) is { } value ? value != 0 : null;

    internal static void SetTouchpadEdgeGesture(TouchpadEdgeGesture gesture, bool? enabled)
        => WriteInt(TouchpadEdgeGesturePrefix + gesture, enabled.HasValue ? enabled.Value ? 1 : 0 : null);

    internal static PcManagerCompatMode PcManagerCompatMode
    {
        get => ReadInt(PcManagerCompatModeValue) is { } value && Enum.IsDefined(typeof(PcManagerCompatMode), value)
            ? (PcManagerCompatMode)value
            : PcManagerCompatMode.Auto;
        set => WriteInt(PcManagerCompatModeValue, (int)value);
    }

    internal static bool PcManagerNoticeDismissed
    {
        get => ReadInt(PcManagerNoticeDismissedValue) is { } value && value != 0;
        set => WriteInt(PcManagerNoticeDismissedValue, value ? 1 : 0);
    }

    internal static bool FirstRunClickHintShown
    {
        get => ReadInt(FirstRunClickHintShownValue) is { } value && value != 0;
        set => WriteInt(FirstRunClickHintShownValue, value ? 1 : 0);
    }

    internal static bool PortableCheckupOfferDismissed
    {
        get => ReadInt(PortableCheckupOfferDismissedValue) is { } value && value != 0;
        set => WriteInt(PortableCheckupOfferDismissedValue, value ? 1 : 0);
    }

    internal const PopupTabPosition DefaultPopupTabPosition = PopupTabPosition.Bottom;

    internal static PopupTabPosition PopupTabPosition
    {
        get => ReadInt(PopupTabPositionValue) is { } value && Enum.IsDefined(typeof(PopupTabPosition), value)
            ? (PopupTabPosition)value
            : DefaultPopupTabPosition;
        set => WriteInt(PopupTabPositionValue, (int)value);
    }

    internal static string? TrayIconAutoPromotedPath
    {
        get => ReadString(TrayIconAutoPromotedPathValue);
        set => WriteString(TrayIconAutoPromotedPathValue, value);
    }

    internal static bool QuietTriggersMigrated
    {
        get => ReadInt(QuietTriggersMigratedValue) is { } value && value != 0;
        set => WriteInt(QuietTriggersMigratedValue, value ? 1 : 0);
    }

    internal static uint TextLayoutHotkeyModifiers
    {
        get => (uint)(ReadInt(TextLayoutHotkeyModifiersValue) ?? 0);
        set => WriteInt(TextLayoutHotkeyModifiersValue, unchecked((int)value));
    }

    internal static uint TextLayoutHotkeyKey
    {
        get => (uint)(ReadInt(TextLayoutHotkeyKeyValue) ?? 0);
        set => WriteInt(TextLayoutHotkeyKeyValue, unchecked((int)value));
    }

    internal static uint TextCaseHotkeyModifiers
    {
        get => (uint)(ReadInt(TextCaseHotkeyModifiersValue) ?? 0);
        set => WriteInt(TextCaseHotkeyModifiersValue, unchecked((int)value));
    }

    internal static uint TextCaseHotkeyKey
    {
        get => (uint)(ReadInt(TextCaseHotkeyKeyValue) ?? 0);
        set => WriteInt(TextCaseHotkeyKeyValue, unchecked((int)value));
    }

    internal static bool TextLayoutAutoSwitchKeyboard
    {
        get => ReadInt(TextLayoutAutoSwitchKeyboardValue) is not 0;
        set => WriteInt(TextLayoutAutoSwitchKeyboardValue, value ? 1 : 0);
    }

    internal static bool TextLayoutLastWordFallback
    {
        get => ReadInt(TextLayoutLastWordFallbackValue) is not 0;
        set => WriteInt(TextLayoutLastWordFallbackValue, value ? 1 : 0);
    }

    internal static string SerializeAutoBatteryRestore(AutoBatteryRestoreSnapshot s)
    {
        if (!s.HasAnyPending)
            return "";
        int igpu = s.PreviousIgpuMode.HasValue ? (int)s.PreviousIgpuMode.Value : -1;
        int als = s.PreviousAdaptiveBrightness switch { true => 1, false => 0, null => -1 };
        int bright = s.PreviousBrightness >= 0 ? Math.Clamp(s.PreviousBrightness, 0, 100) : -1;
        int hz = s.PreviousRefreshHz > 0 ? s.PreviousRefreshHz : 0;
        string baseStr = $"dgpu={(s.DisabledDgpu ? 1 : 0)};hz={hz};igpu={igpu};drr={(s.EnabledDrr ? 1 : 0)};als={als};bright={bright}";
        if (s.AppliedBatteryProfileSlot is >= 0 and < 5)
        {
            int prevProf = s.PreviousProfileSlot is >= 0 and < 5 ? s.PreviousProfileSlot.Value : -1;
            baseStr = $"{baseStr};prof={s.AppliedBatteryProfileSlot.Value};prevprof={prevProf}";
        }
        if (s.ManualOnAc)
            baseStr = $"{baseStr};manac=1";
        if (s.PausedRemoteWork)
            baseStr = $"{baseStr};remwork=1";
        if (s.PreviousEnergySaverThreshold.HasValue)
            baseStr = $"{baseStr};esbat={Math.Clamp(s.PreviousEnergySaverThreshold.Value, 0, 100)}";
        if (s.PreviousRtcWake.HasValue)
            baseStr = $"{baseStr};rtcwake={Math.Clamp(s.PreviousRtcWake.Value, 0, 2)}";
        if (s.PreviousHibernateIdleSec.HasValue)
            baseStr = $"{baseStr};hibsec={Math.Clamp(s.PreviousHibernateIdleSec.Value, 0, 86_400)}";
        if (s.PreviousPcieAspm.HasValue)
            baseStr = $"{baseStr};aspm={Math.Clamp(s.PreviousPcieAspm.Value, 0, 2)}";
        if (s.PreviousUsbSuspend.HasValue)
            baseStr = $"{baseStr};usbsusp={Math.Clamp(s.PreviousUsbSuspend.Value, 0, 1)}";
        if (s.PausedKeepAwake)
            baseStr = $"{baseStr};keepawake=1";
        if (s.PausedHwinfoExport)
            baseStr = $"{baseStr};hwinfo=1";
        return baseStr;
    }

    internal static AutoBatteryRestoreSnapshot ParseAutoBatteryRestore(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return AutoBatteryRestoreSnapshot.Empty;

        bool dgpu = false;
        int hz = 0;
        GpuController.IntegratedGpuPowerMode? igpu = null;
        bool drr = false;
        bool? als = null;
        int bright = -1;
        int? prof = null;
        int? prevProf = null;
        bool manualOnAc = false;
        bool pausedRemoteWork = false;
        int? esBat = null;
        int? rtcWake = null;
        int? hibSec = null;
        int? aspm = null;
        int? usbSusp = null;
        bool pausedKeepAwake = false;
        bool pausedHwinfo = false;

        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
                continue;
            string k = part[..eq].Trim();
            string v = part[(eq + 1)..].Trim();
            if (!int.TryParse(v, out int n))
                continue;

            switch (k)
            {
                case "dgpu":
                    dgpu = n != 0;
                    break;
                case "hz":
                    hz = n > 0 ? n : 0;
                    break;
                case "igpu":
                    igpu = Enum.IsDefined(typeof(GpuController.IntegratedGpuPowerMode), n)
                        ? (GpuController.IntegratedGpuPowerMode)n
                        : null;
                    break;
                case "drr":
                    drr = n != 0;
                    break;
                case "als":
                    als = n switch { 1 => true, 0 => false, _ => null };
                    break;
                case "bright":
                    bright = n >= 0 ? Math.Clamp(n, 0, 100) : -1;
                    break;
                case "prof":
                    prof = n is >= 0 and < 5 ? n : null;
                    break;
                case "prevprof":
                    prevProf = n is >= -1 and < 5 ? n : null;
                    break;
                case "manac":
                    manualOnAc = n != 0;
                    break;
                case "remwork":
                    pausedRemoteWork = n != 0;
                    break;
                case "esbat":
                    esBat = Math.Clamp(n, 0, 100);
                    break;
                case "rtcwake":
                    rtcWake = Math.Clamp(n, 0, 2);
                    break;
                case "hibsec":
                    hibSec = Math.Clamp(n, 0, 86_400);
                    break;
                case "aspm":
                    aspm = Math.Clamp(n, 0, 2);
                    break;
                case "usbsusp":
                    usbSusp = Math.Clamp(n, 0, 1);
                    break;
                case "keepawake":
                    pausedKeepAwake = n != 0;
                    break;
                case "hwinfo":
                    pausedHwinfo = n != 0;
                    break;
            }
        }

        if (!prof.HasValue)
            prevProf = null;

        return new AutoBatteryRestoreSnapshot(
            dgpu, hz, igpu, drr, als, bright, prof, prevProf, manualOnAc, pausedRemoteWork,
            esBat, rtcWake, hibSec, aspm, usbSusp, pausedKeepAwake, pausedHwinfo);
    }

    internal static AutoBatteryRestoreSnapshot AutoBatteryRestore
    {
        get => ParseAutoBatteryRestore(ReadString(AutoBatteryRestoreValue));
        set => WriteString(AutoBatteryRestoreValue, value.HasAnyPending ? SerializeAutoBatteryRestore(value) : null);
    }

    internal static Dictionary<EasterEggGame, int> ParseAuxBestScores(string? raw)
    {
        var map = new Dictionary<EasterEggGame, int>();
        if (string.IsNullOrWhiteSpace(raw))
            return map;

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
                continue;

            string key = part[..eq].Trim();
            string val = part[(eq + 1)..].Trim();
            if (Enum.TryParse<EasterEggGame>(key, out var game)
                && int.TryParse(val, out int score)
                && score > 0)
            {
                map[game] = score;
            }
        }
        return map;
    }

    internal static string? SerializeAuxBestScores(IReadOnlyDictionary<EasterEggGame, int>? scores)
    {
        if (scores is null || scores.Count == 0)
            return null;

        var parts = scores
            .Where(kv => kv.Value > 0)
            .OrderBy(kv => (int)kv.Key)
            .Select(kv => $"{kv.Key}={kv.Value}");
        string serialized = string.Join(';', parts);
        return serialized.Length == 0 ? null : serialized;
    }

    internal static Dictionary<EasterEggGame, int> AuxBestScores
    {
        get => ParseAuxBestScores(ReadString(AuxBestScoresValue));
        set => WriteString(AuxBestScoresValue, SerializeAuxBestScores(value));
    }

    internal static bool SessionInProgress
    {
        get => ReadInt(SessionInProgressValue) is { } v && v != 0;
        set => WriteInt(SessionInProgressValue, value ? 1 : 0);
    }

    internal static bool LastCrashDetected
    {
        get => ReadInt(LastCrashDetectedValue) is { } v && v != 0;
        set => WriteInt(LastCrashDetectedValue, value ? 1 : 0);
    }

    internal static string? LastCrashSummary
    {
        get => ReadString(LastCrashSummaryValue);
        set => WriteString(LastCrashSummaryValue, value);
    }

    internal static bool ResolveDefaultTrueFlag(int? rawValue) => rawValue is not 0;

    internal static bool UiEcoQoSOptOut
    {
        get => ResolveDefaultTrueFlag(ReadInt(UiEcoQoSOptOutValue));
        set => WriteInt(UiEcoQoSOptOutValue, value ? 1 : 0);
    }

    internal static bool WmiWorkerEcoQoSOptOut
    {
        get => ResolveDefaultTrueFlag(ReadInt(WmiWorkerEcoQoSOptOutValue));
        set => WriteInt(WmiWorkerEcoQoSOptOutValue, value ? 1 : 0);
    }

    internal static bool ExperimentalHideUnsupported
    {
        get => ResolveDefaultTrueFlag(ReadInt(ExperimentalHideUnsupportedValue));
        set => WriteInt(ExperimentalHideUnsupportedValue, value ? 1 : 0);
    }

    internal static bool KvmStationEnabled
    {
        get => ReadInt(KvmStationEnabledValue) is { } v && v != 0;
        set => WriteInt(KvmStationEnabledValue, value ? 1 : 0);
    }

    internal static bool KvmPreventAcHibernate
    {
        get => ReadInt(KvmPreventAcHibernateValue) is not 0;
        set => WriteInt(KvmPreventAcHibernateValue, value ? 1 : 0);
    }

    internal static int? KvmPreviousAcHibernateSeconds
    {
        get => ReadInt(KvmPreviousAcHibernateSecValue);
        set => WriteInt(KvmPreviousAcHibernateSecValue, value);
    }

    internal static bool KvmWakeScheduleEnabled
    {
        get => ReadInt(KvmWakeScheduleEnabledValue) is { } v && v != 0;
        set => WriteInt(KvmWakeScheduleEnabledValue, value ? 1 : 0);
    }

    internal static string KvmWakeScheduleTime
    {
        get => ReadString(KvmWakeScheduleTimeValue) is { Length: > 0 } s ? s : "08:55";
        set => WriteString(KvmWakeScheduleTimeValue, value);
    }

    internal static bool FanCurveExperimentalEnabled
    {
        get => ReadInt(FanCurveExperimentalEnabledValue) is { } v && v != 0;
        set => WriteInt(FanCurveExperimentalEnabledValue, value ? 1 : 0);
    }

    internal static string? FanCustomCurvePointsRaw
    {
        get => ReadString(FanCustomCurvePointsValue);
        set => WriteString(FanCustomCurvePointsValue, value);
    }

    internal static bool FanFullSpeedEnabled
    {
        get => ReadInt(FanFullSpeedEnabledValue) is { } v && v != 0;
        set => WriteInt(FanFullSpeedEnabledValue, value ? 1 : 0);
    }

    internal static bool AutoDisableTouchpadOnMouse
    {
        get => ReadInt(AutoDisableTouchpadOnMouseValue) is { } v && v != 0;
        set => WriteInt(AutoDisableTouchpadOnMouseValue, value ? 1 : 0);
    }

    internal static bool TouchscreenDisabled
    {
        get => ReadInt(TouchscreenDisabledValue) is { } v && v != 0;
        set => WriteInt(TouchscreenDisabledValue, value ? 1 : 0);
    }

    internal static bool ExperimentalLegacyBacklightWmi
    {
        get => ReadInt(ExperimentalLegacyBacklightWmiValue) is { } v && v != 0;
        set => WriteInt(ExperimentalLegacyBacklightWmiValue, value ? 1 : 0);
    }

    internal static bool ExperimentalExtendedGpuOc
    {
        get => ReadInt(ExperimentalExtendedGpuOcValue) is { } v && v != 0;
        set => WriteInt(ExperimentalExtendedGpuOcValue, value ? 1 : 0);
    }

    internal static bool ExperimentalFnTriggersEnabled
    {
        get => ReadInt(ExperimentalFnTriggersEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalFnTriggersEnabledValue, value ? 1 : 0);
    }

    internal static bool ExperimentalFnMultimediaHookEnabled
    {
        get => ReadInt(ExperimentalFnMultimediaHookEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalFnMultimediaHookEnabledValue, value ? 1 : 0);
    }

    internal static bool ExperimentalFnSuppressMultimediaDefault
    {
        get => ReadInt(ExperimentalFnSuppressMultimediaDefaultValue) is { } v && v != 0;
        set => WriteInt(ExperimentalFnSuppressMultimediaDefaultValue, value ? 1 : 0);
    }

    internal static bool ExperimentalBiosBrightnessFallback
    {
        get => ReadInt(ExperimentalBiosBrightnessFallbackValue) is { } v && v != 0;
        set => WriteInt(ExperimentalBiosBrightnessFallbackValue, value ? 1 : 0);
    }

    internal static bool ExperimentalCameraBiosSpoofEnabled
    {
        get => ReadInt(ExperimentalCameraBiosSpoofEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalCameraBiosSpoofEnabledValue, value ? 1 : 0);
    }

    internal static string? ExperimentalCameraBiosTargetModel
    {
        get => ReadString(ExperimentalCameraBiosTargetModelValue);
        set => WriteString(ExperimentalCameraBiosTargetModelValue, value);
    }

    internal static string? ExperimentalCameraBiosSavedModel
    {
        get => ReadString(ExperimentalCameraBiosSavedModelValue);
        set => WriteString(ExperimentalCameraBiosSavedModelValue, value);
    }

    internal static bool ExperimentalCameraMftChainFixEnabled
    {
        get => ReadInt(ExperimentalCameraMftChainFixEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalCameraMftChainFixEnabledValue, value ? 1 : 0);
    }

    internal static string? DeckHiddenSectionsRaw
    {
        get => ReadString(DeckHiddenSectionsValue);
        set => WriteString(DeckHiddenSectionsValue, value);
    }

    internal static string? DeckPinnedActionsRaw
    {
        get => ReadString(DeckPinnedActionsValue);
        set => WriteString(DeckPinnedActionsValue, value);
    }

    internal static bool DeckV170BenchmarkMigrated
    {
        get => ReadInt(DeckV170BenchmarkMigratedValue) is { } v && v != 0;
        set => WriteInt(DeckV170BenchmarkMigratedValue, value ? 1 : 0);
    }

    internal static string? PreferredBuildFlavor
    {
        get => ReadString(PreferredBuildFlavorValue);
        set => WriteString(PreferredBuildFlavorValue, value);
    }

    internal static bool ManualDgpuDisabled
    {
        get => ReadInt(ManualDgpuDisabledValue) is { } v && v != 0;
        set => WriteInt(ManualDgpuDisabledValue, value ? 1 : 0);
    }

    internal static bool ElevatedStartupTaskEnabled
    {
        get => ReadInt(ElevatedStartupTaskEnabledValue) is { } v && v != 0;
        set => WriteInt(ElevatedStartupTaskEnabledValue, value ? 1 : 0);
    }

    internal static bool CircleSearchSaveImageToScreenshots
    {
        get => ReadInt(CircleSearchSaveImageToScreenshotsValue) is { } v && v != 0;
        set => WriteInt(CircleSearchSaveImageToScreenshotsValue, value ? 1 : 0);
    }

    internal static bool CircleSearchAllMonitors
    {
        get => ReadInt(CircleSearchAllMonitorsValue) is { } v && v != 0;
        set => WriteInt(CircleSearchAllMonitorsValue, value ? 1 : 0);
    }

    internal static MiniMonitorMetrics MiniMonitorMetrics
    {
        get => LiveTelemetryMiniMonitorForm.SanitizeMetricsMask(ReadInt(MiniMonitorMetricsMaskValue));
        set => WriteInt(MiniMonitorMetricsMaskValue, (int)LiveTelemetryMiniMonitorForm.SanitizeMetricsMask((int)value));
    }

    internal static bool MiniMonitorTopMost
    {
        get => ResolveDefaultTrueFlag(ReadInt(MiniMonitorTopMostValue));
        set => WriteInt(MiniMonitorTopMostValue, value ? 1 : 0);
    }

    internal static bool? RamTempSupported
    {
        get => ReadInt(RamTempSupportedValue) is { } v ? v != 0 : null;
        set => WriteInt(RamTempSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool? FanPwmSupported
    {
        get => ReadInt(FanPwmSupportedValue) is { } v ? v != 0 : null;
        set => WriteInt(FanPwmSupportedValue, value.HasValue ? value.Value ? 1 : 0 : null);
    }

    internal static bool ExperimentalGpuUnderclockEnabled
    {
        get => ReadInt(ExperimentalGpuUnderclockEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalGpuUnderclockEnabledValue, value ? 1 : 0);
    }

    internal static bool ExperimentalRestoreProfileGpuTuning
    {
        get => ReadInt(ExperimentalRestoreProfileGpuTuningValue) is { } v && v != 0;
        set => WriteInt(ExperimentalRestoreProfileGpuTuningValue, value ? 1 : 0);
    }

    internal static int LastProfileGpuTuningSlot
    {
        get => ReadInt(LastProfileGpuTuningSlotValue) ?? -1;
        set => WriteInt(LastProfileGpuTuningSlotValue, value);
    }

    internal static int AppProfileHoldSeconds
    {
        get => Math.Clamp(ReadInt(AppProfileHoldSecondsValue) ?? 60, 30, 120);
        set => WriteInt(AppProfileHoldSecondsValue, Math.Clamp(value, 30, 120));
    }

    internal static bool GpuOcThermalResetEnabled
    {
        get => ReadInt(GpuOcThermalResetEnabledValue) is { } v && v != 0;
        set => WriteInt(GpuOcThermalResetEnabledValue, value ? 1 : 0);
    }

    internal static int GpuOcThermalResetTempC
    {
        get => Math.Clamp(ReadInt(GpuOcThermalResetTempCValue) ?? 88, 85, 92);
        set => WriteInt(GpuOcThermalResetTempCValue, Math.Clamp(value, 85, 92));
    }

    internal static int? AutoBatteryProfileSlot
    {
        get => ReadInt(AutoBatteryProfileSlotValue);
        set => WriteInt(AutoBatteryProfileSlotValue, value);
    }

    internal static bool ExperimentalClamshellAcEnabled
    {
        get => ReadInt(ExperimentalClamshellAcEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalClamshellAcEnabledValue, value ? 1 : 0);
    }

    internal static bool ExperimentalClamshellDisableFingerprint
    {
        get => ReadInt(ExperimentalClamshellDisableFingerprintValue) is { } v && v != 0;
        set => WriteInt(ExperimentalClamshellDisableFingerprintValue, value ? 1 : 0);
    }

    internal static string? ClamshellDisabledFingerprintDevices
    {
        get => ReadString(ClamshellDisabledFingerprintDevicesValue);
        set => WriteString(ClamshellDisabledFingerprintDevicesValue, value);
    }

    internal static bool KeepAwakeKeepDisplayOn
    {
        get => ReadInt(KeepAwakeKeepDisplayOnValue) is { } v && v != 0;
        set => WriteInt(KeepAwakeKeepDisplayOnValue, value ? 1 : 0);
    }

    internal static bool KeepAwakeAllowDisplayOffWhileLocked
    {
        get => ReadInt(KeepAwakeAllowDisplayOffWhileLockedValue) is not { } v || v != 0;
        set => WriteInt(KeepAwakeAllowDisplayOffWhileLockedValue, value ? 1 : 0);
    }

    internal static bool KeepAwakeAutoProcessesEnabled
    {
        get => ReadInt(KeepAwakeAutoProcessesEnabledValue) is { } v && v != 0;
        set => WriteInt(KeepAwakeAutoProcessesEnabledValue, value ? 1 : 0);
    }

    internal static string KeepAwakeAutoProcessList
    {
        get => ReadString(KeepAwakeAutoProcessListValue) ?? string.Empty;
        set => WriteString(KeepAwakeAutoProcessListValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? ScreenOnTimeState
    {
        get => ReadString(ScreenOnTimeStateValue);
        set => WriteString(ScreenOnTimeStateValue, value);
    }

    internal static int ExperimentalMicApoScene
    {
        get => Math.Clamp(ReadInt(ExperimentalMicApoSceneValue) ?? 0, 0, 3);
        set => WriteInt(ExperimentalMicApoSceneValue, Math.Clamp(value, 0, 3));
    }

    internal static bool ExperimentalBatteryOverheatGuardEnabled
    {
        get => ReadInt(ExperimentalBatteryOverheatGuardEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalBatteryOverheatGuardEnabledValue, value ? 1 : 0);
    }

    internal static int ExperimentalBatteryCalibrationReminderDays
    {
        get => ReadInt(ExperimentalBatteryCalibrationReminderDaysValue) ?? 0;
        set => WriteInt(ExperimentalBatteryCalibrationReminderDaysValue, value is 30 or 60 or 90 ? value : 0);
    }

    internal static DateTime? LastBatteryFullCalibrationUtc
    {
        get
        {
            var raw = ReadString(LastBatteryFullCalibrationUtcValue);
            return !string.IsNullOrWhiteSpace(raw) && DateTime.TryParse(
                raw,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var dt)
                ? dt.ToUniversalTime()
                : null;
        }
        set => WriteString(
            LastBatteryFullCalibrationUtcValue,
            value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static bool ExperimentalHwinfoExportEnabled
    {
        get => ReadInt(ExperimentalHwinfoExportEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalHwinfoExportEnabledValue, value ? 1 : 0);
    }

    internal static bool ReapplyDgpuDisableOnReboot
    {
        get => ResolveDefaultTrueFlag(ReadInt(ReapplyDgpuDisableOnRebootValue));
        set => WriteInt(ReapplyDgpuDisableOnRebootValue, value ? 1 : 0);
    }

    internal static string CircleSearchScreenshotsDirectory
    {
        get => ReadString(CircleSearchScreenshotsDirectoryValue)?.Trim() ?? "";
        set => WriteString(CircleSearchScreenshotsDirectoryValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static bool MiniMonitorOverlayMode
    {
        get => ReadInt(MiniMonitorOverlayModeValue) is { } v && v != 0;
        set => WriteInt(MiniMonitorOverlayModeValue, value ? 1 : 0);
    }

    internal static int MiniMonitorBgOpacityPercent
    {
        get => Math.Clamp(ReadInt(MiniMonitorBgOpacityPercentValue) ?? 92, 0, 100);
        set => WriteInt(MiniMonitorBgOpacityPercentValue, Math.Clamp(value, 0, 100));
    }

    internal static bool MiniMonitorTextBackdrop
    {
        get => ResolveDefaultTrueFlag(ReadInt(MiniMonitorTextBackdropValue));
        set => WriteInt(MiniMonitorTextBackdropValue, value ? 1 : 0);
    }

    internal static int MiniMonitorFontColorPreset
    {
        get => Math.Clamp(ReadInt(MiniMonitorFontColorPresetValue) ?? 0, 0, 5);
        set => WriteInt(MiniMonitorFontColorPresetValue, Math.Clamp(value, 0, 5));
    }

    internal static bool MiniMonitorShowFrameGraph
    {
        get => ResolveDefaultTrueFlag(ReadInt(MiniMonitorShowFrameGraphValue));
        set => WriteInt(MiniMonitorShowFrameGraphValue, value ? 1 : 0);
    }

    internal static uint MiniMonitorHotkeyModifiers
    {
        get => ReadInt(MiniMonitorHotkeyModifiersValue) is { } v && v >= 0 ? (uint)v : 0u;
        set => WriteInt(MiniMonitorHotkeyModifiersValue, checked((int)value));
    }

    internal static uint MiniMonitorHotkeyKey
    {
        get => ReadInt(MiniMonitorHotkeyKeyValue) is { } v && v >= 0 ? (uint)v : 0u;
        set => WriteInt(MiniMonitorHotkeyKeyValue, checked((int)value));
    }

    internal static bool ExperimentalWindowLayoutProtectionEnabled
    {
        get => ReadInt(ExperimentalWindowLayoutProtectionEnabledValue) is { } v && v != 0;
        set => WriteInt(ExperimentalWindowLayoutProtectionEnabledValue, value ? 1 : 0);
    }

    internal static AppStylePreset ExperimentalAppStylePreset
    {
        get => ReadEnum<AppStylePreset>(ExperimentalAppStylePresetValue) ?? AppStylePreset.Classic;
        set => WriteEnum<AppStylePreset>(ExperimentalAppStylePresetValue, value == AppStylePreset.Classic ? null : value);
    }

    internal static TrayIconStyle ExperimentalTrayIconStyle
    {
        get => ReadEnum<TrayIconStyle>(ExperimentalTrayIconStyleValue) ?? TrayIconStyle.ClassicM;
        set => WriteEnum<TrayIconStyle>(ExperimentalTrayIconStyleValue, value == TrayIconStyle.ClassicM ? null : value);
    }

    internal enum TrayHeaderMode
    {
        IconsAndPillsToggle = 0,
        IconsOnly = 1,
        PillsOnly = 2,
        Hidden = 3
    }

    internal static bool ExperimentalStyledTrayTickerEnabled
    {
        get => ResolveDefaultTrueFlag(ReadInt(ExperimentalStyledTrayTickerEnabledValue));
        set => WriteInt(ExperimentalStyledTrayTickerEnabledValue, value ? 1 : 0);
    }

    internal static TrayHeaderMode HeaderMode
    {
        get => ReadEnum<TrayHeaderMode>(TrayHeaderModeValue) ?? TrayHeaderMode.IconsAndPillsToggle;
        set => WriteEnum<TrayHeaderMode>(TrayHeaderModeValue, value == TrayHeaderMode.IconsAndPillsToggle ? null : value);
    }

    internal static string? DismissedTickerIdsRaw
    {
        get => ReadString(DismissedTickerIdsValue);
        set => WriteString(DismissedTickerIdsValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? SnoozedTickerItemsRaw
    {
        get => ReadString(SnoozedTickerItemsValue);
        set => WriteString(SnoozedTickerItemsValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static HashSet<string> ParseDismissedTickerIds(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;
        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    internal static bool IsTickerDismissed(string? id)
        => !string.IsNullOrWhiteSpace(id) && ParseDismissedTickerIds(DismissedTickerIdsRaw).Contains(id.Trim());

    internal static void DismissTickerId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;
        var set = ParseDismissedTickerIds(DismissedTickerIdsRaw);
        if (set.Add(id.Trim()))
            DismissedTickerIdsRaw = string.Join(';', set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
    }

    internal static Dictionary<string, DateTimeOffset> ParseSnoozedTickerMap(string? raw, DateTimeOffset? nowUtc = null)
    {
        var map = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return map;
        var cutoff = nowUtc ?? DateTimeOffset.UtcNow;
        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
                continue;
            string id = part[..eq].Trim();
            if (id.Length == 0)
                continue;
            if (long.TryParse(part[(eq + 1)..].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long unixSec))
            {
                var until = DateTimeOffset.FromUnixTimeSeconds(unixSec);
                if (until > cutoff)
                    map[id] = until;
            }
        }
        return map;
    }

    internal static bool IsTickerSnoozed(string? id, DateTimeOffset? nowUtc = null)
        => !string.IsNullOrWhiteSpace(id) && ParseSnoozedTickerMap(SnoozedTickerItemsRaw, nowUtc).ContainsKey(id.Trim());

    internal static void SnoozeTickerId(string? id, TimeSpan duration, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var map = ParseSnoozedTickerMap(SnoozedTickerItemsRaw, now);
        map[id.Trim()] = now + duration;
        SnoozedTickerItemsRaw = string.Join(
            ';',
            map.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
               .Select(kv => $"{kv.Key}={kv.Value.ToUnixTimeSeconds()}"));
    }

    internal static bool PeripheralBatteryBackgroundPollEnabled
    {
        get => ReadInt(PeripheralBatteryBackgroundPollEnabledValue) is { } v && v != 0;
        set => WriteInt(PeripheralBatteryBackgroundPollEnabledValue, value ? 1 : 0);
    }

    internal static string? TrayQuickHeaderIds
    {
        get => ReadString(TrayQuickHeaderIdsValue);
        set => WriteString(TrayQuickHeaderIdsValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static bool BackgroundFeaturesHiddenOnDeck
    {
        get => ReadInt(BackgroundFeaturesHiddenOnDeckValue) is { } v && v != 0;
        set => WriteInt(BackgroundFeaturesHiddenOnDeckValue, value ? 1 : 0);
    }

    internal static bool ElevationDeclinedByUser
    {
        get => ReadInt(ElevationDeclinedByUserValue) is { } v && v != 0;
        set => WriteInt(ElevationDeclinedByUserValue, value ? 1 : 0);
    }

    internal static bool ShowAdminBadges
    {
        get => ReadInt(ShowAdminBadgesValue) is { } v && v != 0;
        set => WriteInt(ShowAdminBadgesValue, value ? 1 : 0);
    }

    internal static FnPBehaviorMode ExperimentalFnPBehaviorMode
    {
        get => ReadEnum<FnPBehaviorMode>(ExperimentalFnPBehaviorModeValue) ?? FnPBehaviorMode.Default;
        set => WriteEnum<FnPBehaviorMode>(ExperimentalFnPBehaviorModeValue, value == FnPBehaviorMode.Default ? null : value);
    }

    internal static string ExperimentalFnPCycleSlotCsv
    {
        get => ReadString(ExperimentalFnPCycleSlotCsvValue) ?? "0,1,2";
        set => WriteString(ExperimentalFnPCycleSlotCsvValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static int? ExperimentalFnPOverlaySmartSlot
    {
        get => ReadInt(ExperimentalFnPOverlaySmartSlotValue) is { } v and >= 0 ? v : null;
        set => WriteInt(ExperimentalFnPOverlaySmartSlotValue, value is >= 0 ? value : null);
    }

    internal static int? ExperimentalFnPOverlayPerfSlot
    {
        get => ReadInt(ExperimentalFnPOverlayPerfSlotValue) is { } v and >= 0 ? v : null;
        set => WriteInt(ExperimentalFnPOverlayPerfSlotValue, value is >= 0 ? value : null);
    }

    internal static TrayMiddleClickAction ParseTrayMiddleClickAction(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return TrayMiddleClickAction.ProfilePicker;

        return raw.Trim().ToLowerInvariant() switch
        {
            "profilepicker" or "profile_picker" or "cycleprofiles" or "profile_cycle" or "1" or "10" => TrayMiddleClickAction.ProfilePicker,
            "clipboardhistory" or "clipboard_history" or "11" => TrayMiddleClickAction.ClipboardHistory,
            "circlesearch" or "circle_search" or "12" => TrayMiddleClickAction.CircleSearch,
            "audiooutputcycle" or "audio_output_cycle" or "13" => TrayMiddleClickAction.AudioOutputCycle,
            "togglekeepawake" or "keep_awake" or "keep_awake_toggle" or "4" => TrayMiddleClickAction.ToggleKeepAwake,
            "screenoff" or "screen_off" or "14" => TrayMiddleClickAction.ScreenOff,
            "cleaningmode" or "cleaning_mode" or "5" => TrayMiddleClickAction.CleaningMode,
            "togglebatterysaver" or "battery_saver_toggle" or "battery_saver" or "15" => TrayMiddleClickAction.ToggleBatterySaver,
            _ => TrayMiddleClickAction.Off
        };
    }

    internal static TrayMiddleClickAction TrayMiddleClickAction
    {
        get => ParseTrayMiddleClickAction(ReadString(TrayMiddleClickActionValue));
        set => WriteEnum<TrayMiddleClickAction>(TrayMiddleClickActionValue, value);
    }

    internal static TrayWheelAction ParseTrayWheelAction(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return TrayWheelAction.Off;

        return raw.Trim().ToLowerInvariant() switch
        {
            "brightness" or "1" => TrayWheelAction.Brightness,
            "volume" or "2" => TrayWheelAction.Volume,
            "remindertimer" or "reminder_timer" or "timer" or "3" => TrayWheelAction.ReminderTimer,
            _ => TrayWheelAction.Off
        };
    }

    internal static TrayWheelAction TrayWheelAction
    {
        get => ParseTrayWheelAction(ReadString(TrayWheelActionValue));
        set => WriteEnum<TrayWheelAction>(TrayWheelActionValue, value);
    }

    internal static int DisplayColorTempKelvin
    {
        get => Math.Clamp(ReadInt(DisplayColorTempKelvinValue) ?? 6500, 4500, 8500);
        set => WriteInt(DisplayColorTempKelvinValue, Math.Clamp(value, 4500, 8500));
    }

    internal static bool DisplayAutoToneEnabled
    {
        get => ReadInt(DisplayAutoToneEnabledValue) is { } v && v != 0;
        set => WriteInt(DisplayAutoToneEnabledValue, value ? 1 : 0);
    }

    internal static string? MeetingPreferredOutputId
    {
        get => ReadString(MeetingPreferredOutputIdValue);
        set => WriteString(MeetingPreferredOutputIdValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? MeetingPreferredOutputName
    {
        get => ReadString(MeetingPreferredOutputNameValue);
        set => WriteString(MeetingPreferredOutputNameValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? MeetingPreferredInputId
    {
        get => ReadString(MeetingPreferredInputIdValue);
        set => WriteString(MeetingPreferredInputIdValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? MeetingPreferredInputName
    {
        get => ReadString(MeetingPreferredInputNameValue);
        set => WriteString(MeetingPreferredInputNameValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static bool MeetingUseQuietProfile
    {
        get => ResolveDefaultTrueFlag(ReadInt(MeetingUseQuietProfileValue));
        set => WriteInt(MeetingUseQuietProfileValue, value ? 1 : 0);
    }

    internal static bool MeetingEnableDnd
    {
        get => ResolveDefaultTrueFlag(ReadInt(MeetingEnableDndValue));
        set => WriteInt(MeetingEnableDndValue, value ? 1 : 0);
    }

    internal static bool MeetingShowMicOverlay
    {
        get => ResolveDefaultTrueFlag(ReadInt(MeetingShowMicOverlayValue));
        set => WriteInt(MeetingShowMicOverlayValue, value ? 1 : 0);
    }

    internal static int MeetingMicOverlayOpacityPercent
    {
        get => Math.Clamp(ReadInt(MeetingMicOverlayOpacityPercentValue) ?? 85, 35, 100);
        set => WriteInt(MeetingMicOverlayOpacityPercentValue, Math.Clamp(value, 35, 100));
    }

    internal static int? MeetingMicOverlayX
    {
        get => ReadInt(MeetingMicOverlayXValue);
        set => WriteInt(MeetingMicOverlayXValue, value);
    }

    internal static int? MeetingMicOverlayY
    {
        get => ReadInt(MeetingMicOverlayYValue);
        set => WriteInt(MeetingMicOverlayYValue, value);
    }

    internal static bool PrivacyAccessAlertsEnabled
    {
        get => ReadInt(PrivacyAccessAlertsEnabledValue) is { } v && v != 0;
        set => WriteInt(PrivacyAccessAlertsEnabledValue, value ? 1 : 0);
    }

    internal static CopilotRemapMode CopilotRemapMode
    {
        get => ReadEnum<CopilotRemapMode>(CopilotRemapModeValue) ?? CopilotRemapMode.Disabled;
        set => WriteEnum<CopilotRemapMode>(CopilotRemapModeValue, value == CopilotRemapMode.Disabled ? null : value);
    }

    internal static string CopilotActionId
    {
        get => ReadString(CopilotActionIdValue) ?? "open_dashboard";
        set => WriteString(CopilotActionIdValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static string? CopilotExePath
    {
        get => ReadString(CopilotExePathValue);
        set => WriteString(CopilotExePathValue, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    internal static DateTime? FirstRunUtc
    {
        get
        {
            string? raw = ReadString(FirstRunUtcValue);
            return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var dt)
                ? dt
                : null;
        }
        set => WriteString(FirstRunUtcValue, value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static bool SupportTickerDismissed
    {
        get => ReadInt(SupportTickerDismissedValue) is { } v && v != 0;
        set => WriteInt(SupportTickerDismissedValue, value ? 1 : 0);
    }

    internal static bool WifiAutoOffOnSleep
    {
        get => ReadInt(WifiAutoOffOnSleepValue) is { } v && v != 0;
        set => WriteInt(WifiAutoOffOnSleepValue, value ? 1 : 0);
    }

    internal static bool WifiAutoRestorePending
    {
        get => ReadInt(WifiAutoRestorePendingValue) is { } v && v != 0;
        set => WriteInt(WifiAutoRestorePendingValue, value ? 1 : 0);
    }

    internal static bool HighBatteryDrainAlertEnabled
    {
        get => ReadInt("HighBatteryDrainAlertEnabled") is not 0;
        set => WriteInt("HighBatteryDrainAlertEnabled", value ? 1 : 0);
    }

    internal static bool WeakChargerAlertEnabled
    {
        get => ReadInt("WeakChargerAlertEnabled") is not 0;
        set => WriteInt("WeakChargerAlertEnabled", value ? 1 : 0);
    }

    internal static bool HasAnyExperimentalFeatureEnabled()
        => SafeModePolicy.HasAnyRiskyExperimentEnabled();

    private static string? ReadString(string name)
        => AppSettingsStore.GetString(name);

    private static void WriteString(string name, string? value)
        => AppSettingsStore.SetString(name, value);

    private static int? ReadInt(string name)
        => AppSettingsStore.GetInt(name);

    private static void WriteInt(string name, int? value)
        => AppSettingsStore.SetInt(name, value);

    private static T? ReadEnum<T>(string name) where T : struct, Enum
        => ParseEnum<T>(ReadString(name));

    private static void WriteEnum<T>(string name, T? value) where T : struct, Enum
        => WriteString(name, value?.ToString());

    private static T? ParseEnum<T>(string? value) where T : struct, Enum
        => Enum.TryParse<T>(value, out var parsed) ? parsed : null;
}
