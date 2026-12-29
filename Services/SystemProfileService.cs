using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal enum ProfilePowerMode
{
    Unchanged = 0,
    Smart = 1,
    Performance = 2,
    Hunter = 3,
    SilentPerformance = 4,
    UltimateHunter = 5,
    Custom = 6
}

internal enum ProfileDgpuAction
{
    Unchanged = 0,
    Enable = 1,
    Disable = 2
}

[Flags]
internal enum ProfileTrigger
{
    None = 0,
    OnBattery = 1,
    OnAcConnected = 2,
    OnLowBattery = 4,
    OnExternalMonitorConnected = 8,
    OnExternalMonitorDisconnected = 16,
    OnSessionLock = 32,
    OnSessionUnlock = 64,
    OnSchedule = 128
}

[Flags]
internal enum ProfileCondition
{
    None = 0,
    RequireAc = 1,
    RequireBattery = 2,
    RequireExternalMonitor = 4
}

/// <summary>
/// 5 настраиваемых профилей производительности и событийных сценариев:
/// - адаптированные под текущее железо готовые пресеты (с dGPU и без dGPU);
/// - временное применение на текущую сессию (после перезагрузки возвращается базовое состояние);
/// - сценарии работают только по нативным событиям Windows (0% нагрузки и 0 фоновых таймеров);
/// - запуск и мягкое закрытие выбранных программ при активации профиля.
/// </summary>
internal sealed class SystemProfileService : IDisposable
{
    internal const int MaxSlots = 5;

    internal sealed class SystemProfile
    {
        public int SlotIndex { get; set; }
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;

        public ProfilePowerMode PowerMode { get; set; } = ProfilePowerMode.Unchanged;
        public GpuController.CpuTurboMode? CpuTurboMode { get; set; }
        public int CpuMaxFreqMhz { get; set; } // 0 = без доп. потолка
        public int CpuEppPercent { get; set; } = -1; // -1 = не менять, 0..100
        public int CpuMaxThrottlePercent { get; set; } = 0; // 0 = не менять, 40..100
        public GpuController.IntegratedGpuPowerMode? IgpuMode { get; set; }
        public ProfileDgpuAction DgpuAction { get; set; } = ProfileDgpuAction.Unchanged;
        public bool SuppressIdleGpuTriggers { get; set; }

        public bool ApplyGpuOc { get; set; }
        public int GpuCoreOffsetMhz { get; set; }
        public int GpuMemOffsetMhz { get; set; }
        public int GpuFpsCap { get; set; }
        public int GpuClockLimitMhz { get; set; }

        /// <summary>0 = не менять, -1 = минимальная (60 Гц), -2 = максимальная, &gt;0 = точная частота.</summary>
        public int RefreshRateHz { get; set; }
        public ExtendedTools.DisplayColorPreset? ColorPreset { get; set; }

        public ProfileTrigger Triggers { get; set; } = ProfileTrigger.None;
        public ProfileCondition Conditions { get; set; } = ProfileCondition.None;
        public int ScheduleStartHour { get; set; } = 22;
        public int ScheduleEndHour { get; set; } = 7;
        public int LowBatteryThresholdPercent { get; set; } = 25;

        public List<string> LaunchApps { get; set; } = [];
        public List<string> CloseProcesses { get; set; } = [];
    }

    internal sealed class SessionBaseline
    {
        public long BootMinuteUtc { get; set; }
        public int RefreshRateHz { get; set; }
        public GpuController.CpuTurboMode TurboMode { get; set; }
        public GpuController.IntegratedGpuPowerMode IgpuMode { get; set; }
        public bool AppliedGpuOc { get; set; }
        public bool AppliedFpsCap { get; set; }
        public uint? PreviousGlobalFpsCap { get; set; }
        public int ActiveSlot { get; set; } = -1;
    }

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "csrss", "dwm", "lsass", "winlogon", "services", "smss", "svchost",
        "system", "wininit", "taskmgr", "MagicTray"
    };

    internal static string? DataDirOverrideForTest { get; set; }
    internal static Func<long>? CurrentBootMinuteUtcOverrideForTest { get; set; }

    private static string AppDataDir => DataDirOverrideForTest ?? AppPaths.DataDir;

    internal static string ConfigPath => Path.Combine(AppDataDir, "system_profiles.json");
    private static string BaselinePath => Path.Combine(AppDataDir, "session_profile_baseline.json");

    private const string SettingsRegPath = @"Software\MagicTray";
    private const string ScenariosEnabledRegValue = "ProfileScenariosEnabled";

    private readonly Action<string> _notify;
    private readonly Action _updateTrayIcon;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private Action? _openAppProfiles;
    private List<SystemProfile> _profiles = [];
    private List<string> _suppressedServicesForSession = [];
    private int _activeSlot = -1;
    private int _appliedOnAc;
    private int _lastLowBatteryFired;
    private int _lastScreenCount;
    private CancellationTokenSource? _powerDebounceCts;
    private readonly Lock _powerDebounceLock = new();
    private System.Windows.Forms.Timer? _scheduleTimer;
    private int _deferredAutoTriggerSlot = -1;
    private int _pendingGpuTuningRestore;
    private int _gpuTuningRestoreInFlight;
    private int _cpuReassertGeneration;
    private bool _disposed;
    private bool _isManagerDialogOpen;

    internal void SetAppProfileOpener(Action openAppProfiles) => _openAppProfiles = openAppProfiles;

    private static volatile string? _activeProfileShortName;
    private static volatile string? _activeProfileFullName;
    internal static string? ActiveProfileShortName => _activeProfileShortName;
    internal static string? ActiveProfileFullName => _activeProfileFullName;

    internal int ActiveSlot => _activeSlot;
    internal Func<bool>? IsAppProfileOverrideActive { get; set; }
    internal int DeferredAutoTriggerSlotForTest => Volatile.Read(ref _deferredAutoTriggerSlot);

    internal int ConsumeDeferredAutoTriggerSlot()
        => Interlocked.Exchange(ref _deferredAutoTriggerSlot, -1);

    internal SystemProfile? GetProfileSlotSnapshot(int slotIndex)
    {
        lock (_gate)
            return slotIndex >= 0 && slotIndex < _profiles.Count ? CloneProfile(_profiles[slotIndex]) : null;
    }

    private static bool ProfileControlsCpu(SystemProfile p)
        => p.CpuTurboMode.HasValue || p.CpuMaxFreqMhz > 0 || p.CpuEppPercent >= 0 || p.CpuMaxThrottlePercent > 0;

    private static void ApplyProfileCpuSettings(SystemProfile p)
    {
        var turbo = p.CpuTurboMode ?? GpuController.TurboBoostMode;
        uint freq = p.CpuMaxFreqMhz > 0 ? (uint)p.CpuMaxFreqMhz : 0u;
        uint epp = p.CpuEppPercent >= 0 ? (uint)p.CpuEppPercent : 50u;
        uint throttle = p.CpuMaxThrottlePercent > 0 ? (uint)p.CpuMaxThrottlePercent : 100u;
        bool passiveCooling = p.CpuEppPercent >= 70
            || p.CpuTurboMode == GpuController.CpuTurboMode.Disabled
            || (turbo == GpuController.CpuTurboMode.Efficient && p.CpuMaxFreqMhz is > 0 and <= 2800);
        GpuController.ApplyTemporaryCpuProfile(turbo, freq, epp, throttle, passiveCooling);
    }

    internal static bool ShouldReassertProfileCpuSettings(SystemProfile profile, GpuController.CpuPowerAuditState audit)
    {
        if (!ProfileControlsCpu(profile))
            return false;
        if (profile.CpuMaxFreqMhz > 0)
        {
            int actualFreq = audit.MaxFreqMhz.GetValueOrDefault();
            if (actualFreq != profile.CpuMaxFreqMhz)
                return true;
        }
        if (profile.CpuEppPercent >= 0 && audit.PerfEppPercent.HasValue)
        {
            int expectedEpp = Math.Clamp(profile.CpuEppPercent, 0, 100);
            if (audit.PerfEppPercent.Value != expectedEpp)
                return true;
        }
        return false;
    }

    private void ScheduleCpuPowerReassert(int slotIndex, SystemProfile profile)
    {
        if (!ProfileControlsCpu(profile) || (profile.CpuMaxFreqMhz <= 0 && profile.CpuEppPercent < 0))
            return;

        int gen = Interlocked.Increment(ref _cpuReassertGeneration);
        var snapshot = CloneProfile(profile);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(600).ConfigureAwait(false);
                if (_disposed || Volatile.Read(ref _cpuReassertGeneration) != gen)
                    return;
                if (_activeSlot != slotIndex || BenchmarkGuard.IsActive)
                    return;
                bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                var audit = GpuController.ReadCpuPowerAuditState(onAc);
                if (!ShouldReassertProfileCpuSettings(snapshot, audit))
                    return;

                ApplyProfileCpuSettings(snapshot);
                AppLog.Info($"Reasserted profile '{snapshot.Name}' CPU limits after OEM overlay reset (freq={snapshot.CpuMaxFreqMhz} MHz, epp={snapshot.CpuEppPercent}%).");
            }
            catch { }
        });
    }

    private static void PrimeSessionOverridesFromProfile(SystemProfile p)
    {
        GpuController.CpuTurboMode? turbo = ProfileControlsCpu(p) ? (p.CpuTurboMode ?? GpuController.TurboBoostMode) : null;
        int? maxFreq = ProfileControlsCpu(p) && p.CpuMaxFreqMhz > 0 ? p.CpuMaxFreqMhz : null;
        GpuController.SetSessionOverrides(turbo, maxFreq, p.IgpuMode);
    }

    private void ClearActiveSlotState()
    {
        _activeSlot = -1;
        _activeProfileFullName = null;
        _activeProfileShortName = null;
        GpuController.ClearSessionOverrides();
    }

    /// <summary>
    /// Синхронизирует аппаратные параметры питания/CPU/iGPU на старте:
    /// если в этой же сессии Windows восстановлен ActiveSlot — повторно применяет его CPU/iGPU
    /// без пробуждения спящей dGPU, без UAC и без уведомлений; иначе применяет базовую политику.
    /// </summary>
    internal void SyncStartupPowerState()
    {
        int slot = _activeSlot;
        SystemProfile? profile = slot >= 0 ? GetProfileSlotSnapshot(slot) : null;
        if (profile is null)
        {
            GpuController.ApplyTurboBoostPolicy();
            return;
        }

        // #99: Apply iGPU/Windows Power Overlay BEFORE CPU power settings so OEM overlay transitions do not wipe PROCFREQMAX/PERFEPP.
        if (profile.IgpuMode.HasValue)
            GpuController.ApplyIntegratedGpuPowerMode(profile.IgpuMode.Value, persist: false);

        if (ProfileControlsCpu(profile))
        {
            ApplyProfileCpuSettings(profile);
            ScheduleCpuPowerReassert(slot, profile);
        }
        else
        {
            GpuController.ApplyTurboBoostPolicy();
        }

        ActiveStateChanged?.Invoke();
    }

    internal static bool HasProfileGpuOc(SystemProfile p)
        => p.ApplyGpuOc && (p.GpuCoreOffsetMhz != 0 || p.GpuMemOffsetMhz != 0);

    internal static bool HasProfileGpuClockOrOcTuning(SystemProfile p)
        => HasProfileGpuOc(p) || p.GpuClockLimitMhz > 0;

    internal static bool ShouldRestoreProfileGpuTuning(
        bool featureEnabled,
        bool safeModeAllowed,
        bool hasDiscreteNvidiaGpu,
        bool benchmarkActive,
        bool autoBatterySaverActive,
        bool profileAppliesGpuOc,
        int coreOffsetMhz,
        int memOffsetMhz,
        int clockLimitMhz,
        GpuController.DgpuPowerState dgpuState)
    {
        if (!featureEnabled || !safeModeAllowed || !hasDiscreteNvidiaGpu || benchmarkActive || autoBatterySaverActive)
            return false;
        bool hasOc = profileAppliesGpuOc && (coreOffsetMhz != 0 || memOffsetMhz != 0);
        bool hasClockCap = clockLimitMhz > 0;
        if (!hasOc && !hasClockCap)
            return false;
        // Strict D3cold non-wake: only restore when dGPU is already Active (D0).
        return dgpuState == GpuController.DgpuPowerState.Active;
    }

    internal bool HasPendingProfileGpuTuningRestore => Volatile.Read(ref _pendingGpuTuningRestore) != 0;

    internal void ClearPendingProfileGpuTuningRestore()
        => Interlocked.Exchange(ref _pendingGpuTuningRestore, 0);

    private SystemProfile? ResolveProfileForGpuTuningRestore()
    {
        int slot = _activeSlot;
        if (slot < 0)
            slot = HardwareSettings.LastProfileGpuTuningSlot;
        if (slot < 0)
            return null;
        var p = GetProfileSlotSnapshot(slot);
        if (p is null || !HasProfileGpuClockOrOcTuning(p))
            return null;
        return p;
    }

    internal void ScheduleProfileGpuTuningRestore(bool autoBatterySaverActive)
    {
        if (!HardwareSettings.ExperimentalRestoreProfileGpuTuning
            || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.RestoreProfileGpuTuning)
            || !HardwareCapabilities.Current.HasDiscreteNvidiaGpu)
        {
            Interlocked.Exchange(ref _pendingGpuTuningRestore, 0);
            return;
        }

        var profile = ResolveProfileForGpuTuningRestore();
        if (profile is null)
        {
            Interlocked.Exchange(ref _pendingGpuTuningRestore, 0);
            return;
        }

        if (BenchmarkGuard.IsActive || autoBatterySaverActive)
        {
            Interlocked.Exchange(ref _pendingGpuTuningRestore, 1);
            return;
        }

        var dgpuState = GpuController.GetDgpuPowerState();
        if (!ShouldRestoreProfileGpuTuning(
                featureEnabled: true,
                safeModeAllowed: true,
                hasDiscreteNvidiaGpu: true,
                benchmarkActive: false,
                autoBatterySaverActive: false,
                profileAppliesGpuOc: profile.ApplyGpuOc,
                coreOffsetMhz: profile.GpuCoreOffsetMhz,
                memOffsetMhz: profile.GpuMemOffsetMhz,
                clockLimitMhz: profile.GpuClockLimitMhz,
                dgpuState: dgpuState))
        {
            // Keep deferred until dGPU wakes naturally — NEVER wake a D3cold sleeping dGPU.
            Interlocked.Exchange(ref _pendingGpuTuningRestore, 1);
            return;
        }

        TriggerQuietProfileGpuTuningRestore(profile);
    }

    internal void TryRestorePendingProfileGpuTuningOnDgpuWake(bool autoBatterySaverActive)
    {
        if (Volatile.Read(ref _pendingGpuTuningRestore) == 0)
            return;
        ScheduleProfileGpuTuningRestore(autoBatterySaverActive);
    }

    private void TriggerQuietProfileGpuTuningRestore(SystemProfile profile)
    {
        if (Interlocked.CompareExchange(ref _gpuTuningRestoreInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (BenchmarkGuard.IsActive || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.RestoreProfileGpuTuning))
                    return;
                if (GpuController.GetDgpuPowerState(bypassCache: true) != GpuController.DgpuPowerState.Active)
                {
                    Interlocked.Exchange(ref _pendingGpuTuningRestore, 1);
                    return;
                }

                bool anyApplied = false;
                if (HasProfileGpuOc(profile))
                {
                    bool ocOk = await PrivilegedHardware.TryRunGpuOcTaskAsync(profile.GpuCoreOffsetMhz, profile.GpuMemOffsetMhz, Elevation.Never).ConfigureAwait(false);
                    if (!ocOk && ExtendedTools.IsAdmin())
                        ocOk = GpuOverclockController.TrySetOffsetsDirect(profile.GpuCoreOffsetMhz, profile.GpuMemOffsetMhz, out _);
                    if (ocOk)
                    {
                        GpuOverclockController.ClearPendingOcResetOnWake();
                        GpuOverclockController.UpdateCachedOffsets(profile.GpuCoreOffsetMhz, profile.GpuMemOffsetMhz);
                        anyApplied = true;
                    }
                }
                if (profile.GpuClockLimitMhz > 0)
                {
                    bool limOk = await PrivilegedHardware.TryRunGpuClockLimitTaskAsync(profile.GpuClockLimitMhz, Elevation.Never).ConfigureAwait(false);
                    if (!limOk && ExtendedTools.IsAdmin())
                        limOk = GpuOverclockController.TrySetGpuClockLimitDirect(profile.GpuClockLimitMhz, out _);
                    if (limOk)
                    {
                        GpuOverclockController.UpdateCachedClockLimit(profile.GpuClockLimitMhz);
                        anyApplied = true;
                    }
                }
                if (anyApplied)
                {
                    Interlocked.Exchange(ref _pendingGpuTuningRestore, 0);
                    AppLog.Info($"Restored profile '{profile.Name}' dGPU tuning ({profile.GpuCoreOffsetMhz:+#;-#;0}/{profile.GpuMemOffsetMhz:+#;-#;0} MHz, cap={profile.GpuClockLimitMhz} MHz).");
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Quiet profile dGPU tuning restore failed", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _gpuTuningRestoreInFlight, 0);
            }
        });
    }

    internal bool ReapplyActiveSlotQuiet()
    {
        int slot = _activeSlot;
        if (slot < 0)
            return false;
        SystemProfile? profile = GetProfileSlotSnapshot(slot);
        if (profile is null)
            return false;
        _ = Task.Run(() => ApplyProfileCoreAsync(profile, triggerReason: null, isUnattendedAutoTrigger: true, suppressNotification: true));
        return true;
    }

    internal event Action? ActiveStateChanged;
    internal event Action? ManualProfileChanged;

    internal static bool ResolveScenariosEnabled(object? rawRegistryValue)
    {
        if (rawRegistryValue is not null)
            return Convert.ToInt32(rawRegistryValue) != 0;
        // По умолчанию выключено на всех ноутбуках (включая iGPU-only), пока пользователь не включит сценарии явно.
        return false;
    }

    internal static bool ScenariosEnabled
    {
        get
        {
            if (SafeModeService.IsShiftSafeStartup)
                return false;
            return ResolveScenariosEnabled(AppSettingsStore.GetValue(ScenariosEnabledRegValue));
        }
        set => AppSettingsStore.SetBool(ScenariosEnabledRegValue, value);
    }

    internal SystemProfileService(Action<string> notify, Action updateTrayIcon)
    {
        _notify = notify;
        _updateTrayIcon = updateTrayIcon;

        ReloadFromDisk();
        RestoreBaselineIfRebooted();

        // Unknown (-1) until the first startup/resume reconciliation so booting on battery triggers OnBattery scenarios.
        _appliedOnAc = -1;
        _lastScreenCount = Screen.AllScreens.Length;

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SyncScheduleTimer();
    }

    /// <summary>
    /// Генерирует 5 стартовых профилей, адаптированных под конкретное железо (с NVIDIA dGPU или iGPU-only).
    /// </summary>
    internal static (int MaxFreqMhz, int EppPercent, int MaxThrottlePercent) GetRecommendedCpuTuningForTurboMode(
        GpuController.CpuTurboMode mode,
        bool hasDiscreteGpu,
        int? baseClockMhzOverride = null) => mode switch
    {
        GpuController.CpuTurboMode.Enabled => (0, 0, 100),
        GpuController.CpuTurboMode.GamingCap => (ComputeGamingProfileMaxMhz(hasDiscreteGpu, baseClockMhzOverride), hasDiscreteGpu ? 25 : 20, 100),
        GpuController.CpuTurboMode.Efficient => (0, 50, 100),
        GpuController.CpuTurboMode.Disabled => (0, 85, 100),
        _ => (0, -1, 0)
    };

    private static int ComputeGamingProfileMaxMhz(bool hasDiscreteGpu, int? baseClockMhzOverride = null)
    {
        int acCap = (int)GpuController.ComputeAdaptiveGamingCapMhz(baseClockMhzOverride ?? GpuController.GetCpuBaseClockMhz());
        return hasDiscreteGpu ? acCap : Math.Max(2800, acCap - 200);
    }

    internal static string DescribeEffectiveCpuProfile(
        GpuController.CpuTurboMode? mode,
        int maxFreqMhz,
        int eppPercent,
        int maxThrottlePercent)
    {
        if (!mode.HasValue && maxFreqMhz <= 0 && eppPercent < 0 && maxThrottlePercent <= 0)
        {
            return L.T(
                "Итог CPU: профиль не меняет настройки процессора (остаются текущие настройки MagicTray/Windows).",
                "Effective CPU: this profile leaves CPU settings unchanged.",
                "生效 CPU 策略：此配置不更改处理器设置。");
        }

        string boostDesc = mode switch
        {
            GpuController.CpuTurboMode.Enabled => L.T("Aggressive (полный Turbo Boost)", "Aggressive (full Turbo Boost)", "Aggressive（全速睿频）"),
            GpuController.CpuTurboMode.GamingCap => L.T("Efficient (игровой буст)", "Efficient (gaming boost)", "Efficient（游戏平滑睿频）"),
            GpuController.CpuTurboMode.Efficient => L.T("Efficient (мягкий буст)", "Efficient (smooth boost)", "Efficient（高效节能睿频）"),
            GpuController.CpuTurboMode.Disabled => L.T("Отключён (только базовая частота)", "Disabled (base clock only)", "关闭（仅基础频率）"),
            _ => L.T("Текущий режим Turbo", "Current Turbo mode", "保持当前睿频模式")
        };

        string freqDesc;
        if (mode == GpuController.CpuTurboMode.Disabled && maxFreqMhz == 0)
            freqDesc = L.T("Turbo выкл.", "Turbo off", "睿频已关");
        else if (maxFreqMhz > 0)
            freqDesc = L.T($"потолок {maxFreqMhz} МГц (приоритет у поля «Потолок CPU»)", $"cap {maxFreqMhz} MHz (from MHz field)", $"上限 {maxFreqMhz} MHz（优先采用下方上限）");
        else if (mode == GpuController.CpuTurboMode.GamingCap)
        {
            uint builtInCap = GpuController.CurrentGamingCapAcMhz;
            freqDesc = L.T(
                $"потолок {builtInCap} МГц от сети (встроенный в «Игровой» при 0)",
                $"{builtInCap} MHz AC cap (Gaming built-in at 0)",
                $"插电 {builtInCap} MHz（游戏模式内置默认值）");
        }
        else
            freqDesc = L.T("без потолка МГц", "uncapped MHz", "不限频");

        int effectiveEpp = eppPercent >= 0 ? eppPercent : 50;
        int effectiveThrottle = maxThrottlePercent > 0 ? maxThrottlePercent : 100;
        return L.T(
            $"Итог CPU: {boostDesc} • {freqDesc} • EPP {effectiveEpp} • макс. {effectiveThrottle}%.",
            $"Effective CPU: {boostDesc} • {freqDesc} • EPP {effectiveEpp} • max {effectiveThrottle}%.",
            $"生效 CPU：{boostDesc} • {freqDesc} • EPP {effectiveEpp} • 上限 {effectiveThrottle}%。");
    }

    internal static int ComputeQuietProfileMaxMhz(int? baseClockMhzOverride = null)
    {
        int baseMhz = baseClockMhzOverride ?? GpuController.GetCpuBaseClockMhz();
        if (baseMhz <= 0)
            return 2600;
        int scaled = (int)(Math.Round(baseMhz * 0.85 / 100.0) * 100);
        return Math.Clamp(scaled, 2400, 3200);
    }

    internal static List<SystemProfile> CreateHardwareDefaults(HardwareProfile hw)
    {
        bool hasDgpu = hw.HasDiscreteNvidiaGpu;
        bool hasHonor = hw.HasHonorWmi;
        bool hasIgpu = hw.IgpuVendor != IntegratedGpuVendor.Unknown;

        var batteryOffice = new SystemProfile
        {
            SlotIndex = 0,
            Name = L.T("От батареи (Офис)", "Battery (Office)", "电池办公"),
            Enabled = true,
            PowerMode = hasHonor ? ProfilePowerMode.Smart : ProfilePowerMode.Unchanged,
            CpuTurboMode = GpuController.CpuTurboMode.Disabled,
            CpuMaxFreqMhz = 0,
            CpuEppPercent = 85,
            CpuMaxThrottlePercent = 65,
            IgpuMode = hasIgpu ? GpuController.IntegratedGpuPowerMode.MaxBattery : null,
            DgpuAction = hasDgpu ? ProfileDgpuAction.Disable : ProfileDgpuAction.Unchanged,
            RefreshRateHz = hw.HasMultipleRefreshRates ? -1 : 0,
            Triggers = ProfileTrigger.None
        };

        var quiet = new SystemProfile
        {
            SlotIndex = 1,
            Name = L.T("Тихий", "Quiet", "静音模式"),
            Enabled = true,
            PowerMode = hasHonor ? ProfilePowerMode.Smart : ProfilePowerMode.Unchanged,
            CpuTurboMode = GpuController.CpuTurboMode.Efficient,
            CpuMaxFreqMhz = ComputeQuietProfileMaxMhz(),
            CpuEppPercent = 80,
            CpuMaxThrottlePercent = 100,
            IgpuMode = hasIgpu ? GpuController.IntegratedGpuPowerMode.MaxBattery : null,
            DgpuAction = ProfileDgpuAction.Unchanged,
            SuppressIdleGpuTriggers = true,
            RefreshRateHz = hw.HasMultipleRefreshRates ? -2 : 0,
            Triggers = ProfileTrigger.None
        };

        var (recCore, recMem) = hasDgpu
            ? GpuOverclockController.GetRecommendedGamingOffsets(hw.DiscreteGpuName)
            : (0, 0);

        ProfilePowerMode highPerfBiosMode = hw.SupportsHonorWinModes
            ? ProfilePowerMode.UltimateHunter
            : hw.SupportsHunterMode
                ? ProfilePowerMode.Hunter
                : (hasHonor ? ProfilePowerMode.Performance : ProfilePowerMode.Unchanged);

        var gaming = new SystemProfile
        {
            SlotIndex = 2,
            Name = L.T("Игровой", "Gaming", "游戏模式"),
            Enabled = true,
            PowerMode = highPerfBiosMode,
            CpuTurboMode = GpuController.CpuTurboMode.GamingCap,
            // На моделях с dGPU отдаём теплопакет RTX (адаптивный потолок под CPU), на моделях с iGPU оставляем небольшой запас (-200 МГц).
            CpuMaxFreqMhz = ComputeGamingProfileMaxMhz(hasDgpu),
            CpuEppPercent = hasDgpu ? 25 : 20,
            CpuMaxThrottlePercent = 100,
            IgpuMode = !hasIgpu
                ? null
                : (hasDgpu ? GpuController.IntegratedGpuPowerMode.Balanced : GpuController.IntegratedGpuPowerMode.MaxPerformance),
            DgpuAction = hasDgpu ? ProfileDgpuAction.Enable : ProfileDgpuAction.Unchanged,
            ApplyGpuOc = hasDgpu,
            GpuCoreOffsetMhz = recCore,
            GpuMemOffsetMhz = recMem,
            GpuFpsCap = 0,
            RefreshRateHz = hw.HasMultipleRefreshRates ? -2 : 0,
            Triggers = ProfileTrigger.None
        };

        var workMax = new SystemProfile
        {
            SlotIndex = 3,
            Name = L.T("Максимум (Работа)", "Maximum (Work)", "高性能办公"),
            Enabled = true,
            PowerMode = highPerfBiosMode,
            CpuTurboMode = GpuController.CpuTurboMode.Enabled,
            CpuMaxFreqMhz = 0,
            CpuEppPercent = 0,
            CpuMaxThrottlePercent = 100,
            IgpuMode = hasIgpu ? GpuController.IntegratedGpuPowerMode.MaxPerformance : null,
            DgpuAction = hasDgpu ? ProfileDgpuAction.Enable : ProfileDgpuAction.Unchanged,
            RefreshRateHz = hw.HasMultipleRefreshRates ? -2 : 0,
            Triggers = ProfileTrigger.None
        };

        var custom5 = new SystemProfile
        {
            SlotIndex = 4,
            Name = L.T("Свой профиль 5", "Custom Profile 5", "自定义配置 5"),
            Enabled = false,
            PowerMode = ProfilePowerMode.Unchanged,
            Triggers = ProfileTrigger.None
        };

        return [batteryOffice, quiet, gaming, workMax, custom5];
    }

    internal void UseMemoryDefaultsForScreenshot(HardwareProfile hw)
    {
        lock (_gate)
            _profiles = CreateHardwareDefaults(hw);
    }

    internal static bool TryMigrateLegacyPowerOrder(List<SystemProfile> profiles)
    {
        if (profiles.Count < 4)
            return false;

        static bool Match(SystemProfile p, params string[] names) =>
            names.Any(n => string.Equals(p.Name?.Trim(), n, StringComparison.OrdinalIgnoreCase));

        bool isLegacy = Match(profiles[0], "Игровой", "Gaming", "游戏模式")
            && Match(profiles[1], "От батареи (Офис)", "Battery (Office)", "电池办公")
            && Match(profiles[2], "Тихий", "Quiet", "静音模式")
            && Match(profiles[3], "Максимум (Работа)", "Maximum (Work)", "高性能办公");
        if (!isLegacy)
            return false;

        var oldGaming = profiles[0];
        var oldBattery = profiles[1];
        var oldQuiet = profiles[2];
        var oldMax = profiles[3];

        profiles[0] = oldBattery;
        profiles[1] = oldQuiet;
        profiles[2] = oldGaming;
        profiles[3] = oldMax;
        for (int i = 0; i < profiles.Count; i++)
            profiles[i].SlotIndex = i;
        return true;
    }

    internal static bool TryUpgradeLegacyQuietPreset(List<SystemProfile> profiles)
    {
        if (profiles is null || profiles.Count < 2)
            return false;

        var quiet = profiles[1];
        bool nameMatches = string.Equals(quiet.Name?.Trim(), "Тихий", StringComparison.OrdinalIgnoreCase)
            || string.Equals(quiet.Name?.Trim(), "Quiet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(quiet.Name?.Trim(), "静音模式", StringComparison.OrdinalIgnoreCase);

        if (!nameMatches)
            return false;

        if (quiet.CpuTurboMode == GpuController.CpuTurboMode.Disabled
            && quiet.CpuMaxFreqMhz == 0
            && quiet.CpuMaxThrottlePercent == 75)
        {
            quiet.CpuTurboMode = GpuController.CpuTurboMode.Efficient;
            quiet.CpuMaxFreqMhz = 2600;
            quiet.CpuMaxThrottlePercent = 100;
            return true;
        }
        return false;
    }

    internal static bool EvaluateTriggerMatch(
        SystemProfile p,
        ProfileTrigger firedEvent,
        bool onAc,
        int screenCount,
        TimeSpan localTime,
        int? currentBatteryPercent = null)
    {
        if (firedEvent == ProfileTrigger.None || !p.Enabled || !p.Triggers.HasFlag(firedEvent))
            return false;

        if (firedEvent == ProfileTrigger.OnLowBattery
            && currentBatteryPercent.HasValue
            && currentBatteryPercent.Value > Math.Clamp(p.LowBatteryThresholdPercent, 5, 60))
        {
            return false;
        }

        if (firedEvent == ProfileTrigger.OnSchedule)
        {
            int start = Math.Clamp(p.ScheduleStartHour, 0, 23);
            int end = Math.Clamp(p.ScheduleEndHour, 0, 23);
            int hour = Math.Clamp(localTime.Hours, 0, 23);
            bool inWindow = start == end
                ? hour == start
                : start < end
                    ? (hour >= start && hour < end)
                    : (hour >= start || hour < end);
            if (!inWindow)
                return false;
        }

        if (p.Conditions.HasFlag(ProfileCondition.RequireAc) && !onAc)
            return false;
        if (p.Conditions.HasFlag(ProfileCondition.RequireBattery) && onAc)
            return false;
        if (p.Conditions.HasFlag(ProfileCondition.RequireExternalMonitor) && screenCount <= 1)
            return false;

        return true;
    }

    internal static SystemProfile? FindTriggeredProfile(
        IReadOnlyList<SystemProfile> profiles,
        ProfileTrigger trigger,
        int? currentBatteryPercent = null,
        bool? onAc = null,
        int? screenCount = null,
        TimeSpan? localTime = null)
    {
        if (trigger == ProfileTrigger.None)
            return null;

        bool actualAc = onAc ?? true;
        int actualScreens = screenCount ?? 2;
        TimeSpan actualTime = localTime ?? DateTime.Now.TimeOfDay;

        foreach (var p in profiles)
        {
            if (onAc.HasValue || screenCount.HasValue || p.Conditions != ProfileCondition.None || trigger == ProfileTrigger.OnSchedule)
            {
                if (!EvaluateTriggerMatch(p, trigger, actualAc, actualScreens, actualTime, currentBatteryPercent))
                    continue;
                return p;
            }

            if (!p.Enabled || !p.Triggers.HasFlag(trigger))
                continue;

            if (trigger == ProfileTrigger.OnLowBattery
                && currentBatteryPercent.HasValue
                && currentBatteryPercent.Value > Math.Clamp(p.LowBatteryThresholdPercent, 5, 60))
            {
                continue;
            }
            return p;
        }
        return null;
    }

    internal static bool HasActiveTrigger(IReadOnlyList<SystemProfile> profiles, ProfileTrigger trigger)
        => trigger != ProfileTrigger.None && profiles.Any(p => p.Enabled && p.Triggers.HasFlag(trigger));

    internal bool HasActiveTrigger(ProfileTrigger trigger)
    {
        if (trigger == ProfileTrigger.None)
            return false;

        lock (_gate)
            return HasActiveTrigger(_profiles, trigger);
    }

    internal bool HasActiveTrigger(ProfileTrigger trigger, bool onAc, int screenCount)
    {
        if (trigger == ProfileTrigger.None)
            return false;

        TimeSpan now = DateTime.Now.TimeOfDay;
        lock (_gate)
            return FindTriggeredProfile(_profiles, trigger, null, onAc, screenCount, now) is not null;
    }

    internal static bool IsSafeToCloseProcess(string processName)
    {
        string normalized = AppProfileService.NormalizeProcessName(processName);
        return normalized.Length > 0 && !ProtectedProcessNames.Contains(normalized);
    }

    internal IReadOnlyList<SystemProfile> GetProfilesSnapshot()
    {
        lock (_gate)
            return _profiles.Select(CloneProfile).ToList();
    }

    internal string GetSlotDisplayName(int slotIndex)
    {
        lock (_gate)
        {
            if (slotIndex >= 0 && slotIndex < _profiles.Count && !string.IsNullOrWhiteSpace(_profiles[slotIndex].Name))
                return _profiles[slotIndex].Name;
        }
        return L.T($"Профиль {slotIndex + 1}", $"Profile {slotIndex + 1}", $"配置 {slotIndex + 1}");
    }

    internal static string BuildHardwareProfileKey(HardwareProfile hw)
        => $"{hw.ModelName}|{hw.BoardName}|{hw.HasDiscreteNvidiaGpu}|{hw.DiscreteGpuName}|{hw.SupportsHonorWinModes}";

    internal void ReloadFromDisk()
    {
        string? rawJson = AtomicFileWriter.ReadAllTextWithBackupFallback(ConfigPath, static s => !string.IsNullOrWhiteSpace(s));
        bool configExists = rawJson is not null || File.Exists(ConfigPath);
        List<SystemProfile>? loaded = null;
        try
        {
            if (rawJson is not null)
                loaded = JsonSerializer.Deserialize<List<SystemProfile>>(rawJson);
        }
        catch { }

        var hw = HardwareCapabilities.Current;
        string hwKey = BuildHardwareProfileKey(hw);
        string? savedHwKey = HardwareSettings.LastProfilesHardwareKey;
        var defaults = CreateHardwareDefaults(hw);

        List<SystemProfile> normalized;
        bool shouldSave = false;

        // Если конфиг перенесли с другого ноутбука — аккуратно обновляем слоты 1–4 под текущее железо,
        // не затирая включённый пользовательский слот 5.
        if (configExists && !string.IsNullOrWhiteSpace(savedHwKey)
            && !string.Equals(savedHwKey, hwKey, StringComparison.OrdinalIgnoreCase))
        {
            normalized = defaults;
            if (loaded is { Count: >= MaxSlots } && loaded[MaxSlots - 1].Enabled)
                normalized[MaxSlots - 1] = loaded[MaxSlots - 1];
            shouldSave = true;
        }
        else
        {
            normalized = new List<SystemProfile>(MaxSlots);
            for (int i = 0; i < MaxSlots; i++)
            {
                var found = loaded?.FirstOrDefault(p => p.SlotIndex == i) ?? (loaded is not null && i < loaded.Count ? loaded[i] : null);
                if (found is not null)
                {
                    found.SlotIndex = i;
                    found.LaunchApps ??= [];
                    found.CloseProcesses ??= [];
                    if (string.IsNullOrWhiteSpace(found.Name))
                        found.Name = defaults[i].Name;
                    normalized.Add(found);
                }
                else
                {
                    normalized.Add(defaults[i]);
                    shouldSave = true;
                }
            }
        }

        if (TryMigrateLegacyPowerOrder(normalized))
            shouldSave = true;
        if (TryUpgradeLegacyQuietPreset(normalized))
            shouldSave = true;

        if (!HardwareSettings.QuietTriggersMigrated && normalized.Count >= 2)
        {
            var slot1 = normalized[1];
            string slot1Name = slot1.Name?.Trim() ?? "";
            if (string.Equals(slot1Name, "Тихий", StringComparison.OrdinalIgnoreCase)
                || string.Equals(slot1Name, "Quiet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(slot1Name, "静音模式", StringComparison.OrdinalIgnoreCase))
            {
                if (!slot1.SuppressIdleGpuTriggers)
                {
                    slot1.SuppressIdleGpuTriggers = true;
                    shouldSave = true;
                }
            }
            HardwareSettings.QuietTriggersMigrated = true;
        }

        lock (_gate)
            _profiles = normalized;

        if (!configExists || shouldSave)
            SaveToDisk();

        if (!string.Equals(savedHwKey, hwKey, StringComparison.OrdinalIgnoreCase))
            HardwareSettings.LastProfilesHardwareKey = hwKey;
    }

    internal static IReadOnlyList<(int SlotIndex, string Name)> GetProfileSlotNamesForUi()
    {
        try
        {
            string? rawJson = AtomicFileWriter.ReadAllTextWithBackupFallback(ConfigPath, static s => !string.IsNullOrWhiteSpace(s));
            if (rawJson is not null)
            {
                var loaded = JsonSerializer.Deserialize<List<SystemProfile>>(rawJson);
                if (loaded is { Count: > 0 })
                {
                    var result = new List<(int, string)>(5);
                    for (int i = 0; i < 5; i++)
                    {
                        var found = loaded.FirstOrDefault(p => p.SlotIndex == i);
                        string name = found is not null && !string.IsNullOrWhiteSpace(found.Name)
                            ? found.Name.Trim()
                            : L.T($"Профиль #{i + 1}", $"Profile #{i + 1}", $"方案 #{i + 1}");
                        result.Add((i, name));
                    }
                    return result;
                }
            }
        }
        catch { }

        var defs = CreateHardwareDefaults(HardwareCapabilities.Current);
        return defs.Select(p => (p.SlotIndex, p.Name)).ToList();
    }

    internal sealed record AutoPowerProfileOverrides(
        string? ProfileName,
        bool ControlsDgpu,
        bool ControlsRefreshRate,
        bool ControlsDrr,
        bool ControlsTurboBoost,
        bool ControlsIgpu,
        bool ControlsAdaptiveBrightness,
        bool ControlsBrightness,
        bool ControlsRemoteWork,
        bool ControlsPowerMode = false)
    {
        internal static readonly AutoPowerProfileOverrides None = new(null, false, false, false, false, false, false, false, false, false);
        internal bool HasAny =>
            ControlsDgpu
            || ControlsRefreshRate
            || ControlsDrr
            || ControlsTurboBoost
            || ControlsIgpu
            || ControlsAdaptiveBrightness
            || ControlsBrightness
            || ControlsRemoteWork;
    }

    internal static SystemProfile? GetProfileSnapshotForUi(int slotIndex)
    {
        if (slotIndex is < 0 or >= MaxSlots)
            return null;

        try
        {
            string? rawJson = AtomicFileWriter.ReadAllTextWithBackupFallback(ConfigPath, static s => !string.IsNullOrWhiteSpace(s));
            if (rawJson is not null)
            {
                var loaded = JsonSerializer.Deserialize<List<SystemProfile>>(rawJson);
                if (loaded is { Count: > 0 })
                    return loaded.FirstOrDefault(p => p.SlotIndex == slotIndex);
            }
        }
        catch { }

        return CreateHardwareDefaults(HardwareCapabilities.Current).FirstOrDefault(p => p.SlotIndex == slotIndex);
    }

    internal static AutoPowerProfileOverrides ComputeAutoPowerOverrides(SystemProfile? profile)
    {
        if (profile is null)
            return AutoPowerProfileOverrides.None;

        bool controlsTurbo = profile.CpuTurboMode.HasValue
            || profile.CpuMaxFreqMhz > 0
            || profile.CpuMaxThrottlePercent > 0
            || profile.CpuEppPercent >= 0;
        bool controlsHz = profile.RefreshRateHz != 0;
        string name = string.IsNullOrWhiteSpace(profile.Name)
            ? L.T($"Профиль #{profile.SlotIndex + 1}", $"Profile #{profile.SlotIndex + 1}", $"方案 #{profile.SlotIndex + 1}")
            : profile.Name.Trim();

        return new AutoPowerProfileOverrides(
            ProfileName: name,
            ControlsDgpu: profile.DgpuAction != ProfileDgpuAction.Unchanged,
            ControlsRefreshRate: controlsHz,
            ControlsDrr: controlsHz,
            ControlsTurboBoost: controlsTurbo,
            ControlsIgpu: profile.IgpuMode.HasValue,
            ControlsAdaptiveBrightness: false,
            ControlsBrightness: false,
            ControlsRemoteWork: false,
            ControlsPowerMode: profile.PowerMode != ProfilePowerMode.Unchanged);
    }

    private void SaveToDisk()
    {
        try
        {
            List<SystemProfile> copy;
            lock (_gate)
                copy = _profiles.ToList();
            AtomicFileWriter.WriteAllTextAtomic(ConfigPath, JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to save system profiles", ex);
        }
    }

    private static long GetCurrentBootMinuteUtc()
    {
        if (CurrentBootMinuteUtcOverrideForTest is { } ov)
            return ov();
        var bootUtc = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new DateTimeOffset(bootUtc).ToUnixTimeSeconds() / 60;
    }

    /// <summary>
    /// Гарантирует, что временный профиль не «переживёт» перезагрузку Windows:
    /// если файл baseline остался от прошлой загрузки — возвращаем исходные параметры питания и Гц.
    /// </summary>
    internal static bool IsFromPreviousBoot(long savedBootMinuteUtc, long currentBootMinuteUtc)
        => Math.Abs(currentBootMinuteUtc - savedBootMinuteUtc) >= 2;

    internal static bool TryResolveSameBootActiveSlot(
        SessionBaseline? baseline,
        long currentBootMinuteUtc,
        int profileCount,
        out int slotIndex)
    {
        slotIndex = -1;
        if (baseline is null || IsFromPreviousBoot(baseline.BootMinuteUtc, currentBootMinuteUtc))
            return false;
        if (baseline.ActiveSlot < 0 || baseline.ActiveSlot >= profileCount)
            return false;
        slotIndex = baseline.ActiveSlot;
        return true;
    }

    private void PersistBaselineActiveSlot(int slotIndex)
    {
        try
        {
            string? rawBaseline = AtomicFileWriter.ReadAllTextWithBackupFallback(BaselinePath, static s => !string.IsNullOrWhiteSpace(s));
            if (rawBaseline is null)
                return;
            var baseline = JsonSerializer.Deserialize<SessionBaseline>(rawBaseline);
            if (baseline is null || baseline.ActiveSlot == slotIndex)
                return;
            baseline.ActiveSlot = slotIndex;
            AtomicFileWriter.WriteAllTextAtomic(BaselinePath, JsonSerializer.Serialize(baseline));
        }
        catch { }
    }

    private void RestoreBaselineIfRebooted()
    {
        try
        {
            string? rawBaseline = AtomicFileWriter.ReadAllTextWithBackupFallback(BaselinePath, static s => !string.IsNullOrWhiteSpace(s));
            if (rawBaseline is null)
            {
                ClearActiveSlotState();
                return;
            }

            var baseline = JsonSerializer.Deserialize<SessionBaseline>(rawBaseline);
            if (baseline is null)
            {
                AtomicFileWriter.DeleteWithBackup(BaselinePath);
                ClearActiveSlotState();
                return;
            }

            long currentBootMinuteUtc = GetCurrentBootMinuteUtc();
            if (IsFromPreviousBoot(baseline.BootMinuteUtc, currentBootMinuteUtc))
            {
                AppLog.Info("Reboot detected after temporary session profile; restoring baseline power/display settings.");
                ClearActiveSlotState();
                GpuController.ApplyTurboBoostPolicy();
                GpuController.ResetBaselineProcessorPowerSettings();
                GpuController.ApplyIntegratedGpuPowerMode(baseline.IgpuMode, persist: false);
                GpuController.ClearSessionIgpuOverride();
                if (baseline.RefreshRateHz > 0)
                    GpuController.SetDisplayRefreshRateExact(baseline.RefreshRateHz);
                if (baseline.AppliedFpsCap
                    && GpuController.HasDiscreteGpu()
                    && GpuController.IsDgpuEnabled()
                    && !GpuController.IsDgpuCurrentlySleeping())
                    GpuOverclockController.TrySetGlobalFpsCap(baseline.PreviousGlobalFpsCap ?? 0u, out _);
                AtomicFileWriter.DeleteWithBackup(BaselinePath);
                return;
            }

            if (SafeModeService.IsShiftSafeStartup)
            {
                ClearActiveSlotState();
                return;
            }

            lock (_gate)
            {
                if (TryResolveSameBootActiveSlot(baseline, currentBootMinuteUtc, _profiles.Count, out int restoredSlot))
                {
                    var p = _profiles[restoredSlot];
                    _activeSlot = restoredSlot;
                    _activeProfileFullName = p.Name;
                    _activeProfileShortName = FormatShortProfileName(p.Name);
                    PrimeSessionOverridesFromProfile(p);
                }
                else
                {
                    ClearActiveSlotState();
                }
            }
        }
        catch (Exception ex)
        {
            ClearActiveSlotState();
            AppLog.Error("Failed to check/restore session profile baseline", ex);
        }
    }

    private void CaptureBaselineIfNeeded(bool willApplyGpuOc, bool willApplyFpsCap)
    {
        try
        {
            uint? ReadCurrentFpsCapSafe()
            {
                if (!willApplyFpsCap || !GpuController.HasDiscreteGpu())
                    return null;
                if (GpuController.IsDgpuEnabled() && !GpuController.IsDgpuCurrentlySleeping()
                    && GpuOverclockController.TryGetGlobalFpsCap(out uint curFps))
                {
                    return curFps;
                }
                return GpuOverclockController.LastKnownFpsCap;
            }

            string? existingBaselineRaw = AtomicFileWriter.ReadAllTextWithBackupFallback(BaselinePath, static s => !string.IsNullOrWhiteSpace(s));
            if (existingBaselineRaw is not null)
            {
                var existing = JsonSerializer.Deserialize<SessionBaseline>(existingBaselineRaw);
                if (existing is not null)
                {
                    bool changed = false;
                    if (willApplyGpuOc && !existing.AppliedGpuOc)
                    {
                        existing.AppliedGpuOc = true;
                        changed = true;
                    }
                    if (willApplyFpsCap && !existing.AppliedFpsCap)
                    {
                        existing.AppliedFpsCap = true;
                        existing.PreviousGlobalFpsCap ??= ReadCurrentFpsCapSafe();
                        changed = true;
                    }
                    if (changed)
                        AtomicFileWriter.WriteAllTextAtomic(BaselinePath, JsonSerializer.Serialize(existing));
                }
                return;
            }

            var baseline = new SessionBaseline
            {
                BootMinuteUtc = GetCurrentBootMinuteUtc(),
                RefreshRateHz = GpuController.GetCurrentRefreshRate(),
                TurboMode = GpuController.TurboBoostMode,
                IgpuMode = GpuController.IgpuPowerMode,
                AppliedGpuOc = willApplyGpuOc,
                AppliedFpsCap = willApplyFpsCap,
                PreviousGlobalFpsCap = ReadCurrentFpsCapSafe()
            };
            AtomicFileWriter.WriteAllTextAtomic(BaselinePath, JsonSerializer.Serialize(baseline));
        }
        catch { }
    }

    private void RestoreBaselineFpsCapIfApplied()
    {
        try
        {
            if (!GpuController.HasDiscreteGpu())
                return;
            string? rawBaseline = AtomicFileWriter.ReadAllTextWithBackupFallback(BaselinePath, static s => !string.IsNullOrWhiteSpace(s));
            if (rawBaseline is null)
                return;
            var baseline = JsonSerializer.Deserialize<SessionBaseline>(rawBaseline);
            if (baseline is null || !baseline.AppliedFpsCap)
                return;

            if (GpuController.IsDgpuEnabled() && !GpuController.IsDgpuCurrentlySleeping())
                GpuOverclockController.TrySetGlobalFpsCap(baseline.PreviousGlobalFpsCap ?? 0u, out _);
            baseline.AppliedFpsCap = false;
            AtomicFileWriter.WriteAllTextAtomic(BaselinePath, JsonSerializer.Serialize(baseline));
        }
        catch { }
    }

    internal void ApplyProfileSlot(int slotIndex, string? triggerReason = null, bool isUnattendedAutoTrigger = false)
    {
        if (isUnattendedAutoTrigger && (IsAppProfileOverrideActive?.Invoke() == true || BenchmarkGuard.IsActive))
        {
            Interlocked.Exchange(ref _deferredAutoTriggerSlot, slotIndex);
            string guardReason = BenchmarkGuard.IsActive ? "benchmark active" : "app profile active";
            AppLog.Info($"SystemProfileService: deferred auto-trigger slot {slotIndex} ('{triggerReason}') while {guardReason}.");
            return;
        }

        if (!isUnattendedAutoTrigger)
        {
            Interlocked.Exchange(ref _deferredAutoTriggerSlot, -1);
            ManualProfileChanged?.Invoke();
        }

        SystemProfile? profile;
        lock (_gate)
            profile = slotIndex >= 0 && slotIndex < _profiles.Count ? CloneProfile(_profiles[slotIndex]) : null;

        if (profile is null)
            return;

        _ = Task.Run(() => ApplyProfileCoreAsync(profile, triggerReason, isUnattendedAutoTrigger));
    }

    internal void ResetActiveProfile()
    {
        Interlocked.Exchange(ref _deferredAutoTriggerSlot, -1);
        Interlocked.Exchange(ref _pendingGpuTuningRestore, 0);
        HardwareSettings.LastProfileGpuTuningSlot = -1;
        ClearActiveSlotState();
        ManualProfileChanged?.Invoke();
        _ = Task.Run(async () =>
        {
            await _applyGate.WaitAsync().ConfigureAwait(false);
            try
            {
                SessionBaseline? baseline = null;
                if (File.Exists(BaselinePath))
                {
                    baseline = JsonSerializer.Deserialize<SessionBaseline>(File.ReadAllText(BaselinePath));
                    AtomicFileWriter.DeleteWithBackup(BaselinePath);
                }

                GpuController.ApplyTurboBoostPolicy();
                GpuController.ResetBaselineProcessorPowerSettings();
                GpuController.ApplyIntegratedGpuPowerMode(baseline?.IgpuMode ?? GpuController.IgpuPowerMode, persist: false);
                GpuController.ClearSessionIgpuOverride();
                if (baseline is { RefreshRateHz: > 0 })
                    GpuController.SetDisplayRefreshRateExact(baseline.RefreshRateHz);
                if (baseline is { AppliedFpsCap: true }
                    && GpuController.HasDiscreteGpu()
                    && GpuController.IsDgpuEnabled()
                    && !GpuController.IsDgpuCurrentlySleeping())
                {
                    GpuOverclockController.TrySetGlobalFpsCap(baseline.PreviousGlobalFpsCap ?? 0u, out _);
                }
                if ((baseline is { AppliedGpuOc: true }
                    || GpuOverclockController.PendingOcResetOnWake
                    || GpuOverclockController.LastKnownCoreMhz != 0
                    || GpuOverclockController.LastKnownMemMhz != 0
                    || GpuOverclockController.LastKnownClockLimitMhz > 0
                    || GpuOverclockController.PendingClockLimitResetOnWake)
                    && GpuController.HasDiscreteGpu())
                {
                    bool dgpuOn = GpuController.IsDgpuEnabled();
                    bool needResetOc = baseline is { AppliedGpuOc: true }
                        || GpuOverclockController.PendingOcResetOnWake
                        || GpuOverclockController.LastKnownCoreMhz != 0
                        || GpuOverclockController.LastKnownMemMhz != 0;
                    bool needResetLim = GpuOverclockController.LastKnownClockLimitMhz > 0
                        || GpuOverclockController.PendingClockLimitResetOnWake;

                    if (dgpuOn && !GpuController.IsDgpuCurrentlySleeping())
                    {
                        if (needResetOc)
                        {
                            bool resetOcOk = await PrivilegedHardware.TryRunGpuOcTaskAsync(0, 0, Elevation.Never)
                                || (ExtendedTools.IsAdmin() && GpuOverclockController.TrySetOffsetsDirect(0, 0, out _));
                            if (resetOcOk)
                            {
                                GpuOverclockController.ClearPendingOcResetOnWake();
                                GpuOverclockController.UpdateCachedOffsets(0, 0);
                            }
                        }
                        if (needResetLim)
                        {
                            bool resetLimOk = await PrivilegedHardware.TryRunGpuClockLimitTaskAsync(0, Elevation.Never)
                                || (ExtendedTools.IsAdmin() && GpuOverclockController.TrySetGpuClockLimitDirect(0, out _));
                            if (resetLimOk)
                            {
                                GpuOverclockController.ClearPendingClockLimitResetOnWake();
                                GpuOverclockController.UpdateCachedClockLimit(0);
                            }
                        }
                    }
                    else if (dgpuOn)
                    {
                        // dGPU спит в D3cold: не будим сейчас, но пометим отложенный сброс на пробуждение в D0.
                        if (needResetOc)
                        {
                            GpuOverclockController.MarkPendingOcResetOnWake();
                            GpuOverclockController.UpdateCachedOffsets(0, 0);
                        }
                        if (needResetLim)
                        {
                            GpuOverclockController.MarkPendingClockLimitResetOnWake();
                            GpuOverclockController.UpdateCachedClockLimit(0);
                        }
                    }
                    else
                    {
                        GpuOverclockController.ClearPendingOcResetOnWake();
                        GpuOverclockController.ClearPendingClockLimitResetOnWake();
                        GpuOverclockController.ClearCachedOffsets();
                    }
                }

                await RestoreSuppressedServicesIfAnyAsync();

                _updateTrayIcon();
                ActiveStateChanged?.Invoke();
                _notify(L.T(
                    "Активный профиль сброшен — восстановлены базовые настройки.",
                    "Active profile reset — baseline settings restored.",
                    "已重置当前配置 — 已恢复默认设置。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to reset active session profile", ex);
            }
            finally
            {
                try { _applyGate.Release(); } catch (ObjectDisposedException) { }
            }
        });
    }

    private async Task ApplyProfileCoreAsync(SystemProfile p, string? triggerReason, bool isUnattendedAutoTrigger, bool suppressNotification = false)
    {
        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool willApplyFpsCap = p.ApplyGpuOc && p.GpuFpsCap > 0;
            CaptureBaselineIfNeeded(p.ApplyGpuOc, willApplyFpsCap);
            var hw = HardwareCapabilities.Current;
            var appliedParts = new List<string>();
            bool isAuto = isUnattendedAutoTrigger;
            Elevation elev = isAuto ? Elevation.Never : Elevation.Interactive;

            // 1. Режим производительности BIOS (если Honor WMI доступен)
            // Изолируем в отдельный try/catch: отказ BIOS из-за слабого БП или батареи
            // не должен срывать применение остальных настроек (CPU/iGPU/Гц/цвет/программы).
            string? biosSkippedNote = null;
            if (hw.HasHonorWmi && p.PowerMode != ProfilePowerMode.Unchanged)
            {
                try
                {
                    HonorBiosPowerMode targetBiosMode = ResolveTargetBiosMode(p.PowerMode, hw);

                    if (targetBiosMode != HonorBiosPowerMode.Smart && !PerformanceModePolicy.CanEnable(out _))
                    {
                        biosSkippedNote = L.T(
                            "режим BIOS пропущен: нужна зарядка от сети и ≥20%",
                            "BIOS mode skipped: AC charger & ≥20% required",
                            "已跳过 BIOS 模式：需要连接电源且电量 ≥20%");
                    }
                    else
                    {
                        byte rawCode = BiosPowerModeController.ToRawCode(targetBiosMode, hw.SupportsHonorWinModes);
                        var currentBiosMode = BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes);
                        if (currentBiosMode == targetBiosMode)
                        {
                            appliedParts.Add(BiosPowerModeController.GetShortLabel(targetBiosMode));
                        }
                        else
                        {
                            async Task<bool> TryApplyRawAsync(byte code)
                            {
                                try
                                {
                                    bool ok = await PrivilegedHardware.TryRunBiosPowerModeTaskAsync(code, elev);
                                    if (!ok && ExtendedTools.IsAdmin())
                                        ok = BiosPowerModeController.TrySetRawMode(code);
                                    return ok;
                                }
                                catch (PrivilegedCommandException ex)
                                {
                                    AppLog.Info($"BIOS raw mode {code} rejected in profile '{p.Name}': {ex.Message}");
                                    return false;
                                }
                            }

                            bool ok = await TryApplyRawAsync(rawCode);
                            if (ok)
                            {
                                BiosPowerModeController.SyncStateFromRawCode(rawCode, hw.SupportsHonorWinModes);
                                appliedParts.Add(BiosPowerModeController.GetShortLabel(targetBiosMode));
                            }
                            else if (isAuto && !PrivilegedHardware.AreTasksAvailable())
                            {
                                biosSkippedNote = L.T(
                                    "режим BIOS пропущен в фоне (один раз подтвердите UAC вручную)",
                                    "BIOS mode skipped in background (confirm UAC manually once)",
                                    "后台已跳过 BIOS 模式（请手动确认一次 UAC）");
                            }
                            else
                            {
                                // Если ноутбук с dGPU не поддерживает HUNTER или подключён слабый БП,
                                // мягко пробуем «Производительный» вместо полного отказа BIOS.
                                bool fallbackApplied = false;
                                if (BiosPowerModeController.IsHighPowerMode(targetBiosMode))
                                {
                                    HonorBiosPowerMode fallbackMode = hw.SupportsHonorWinModes
                                        ? HonorBiosPowerMode.Hunter
                                        : HonorBiosPowerMode.Performance;
                                    byte fallbackRaw = BiosPowerModeController.ToRawCode(fallbackMode, hw.SupportsHonorWinModes);
                                    if (fallbackRaw != rawCode)
                                    {
                                        if (currentBiosMode == fallbackMode || await TryApplyRawAsync(fallbackRaw))
                                        {
                                            BiosPowerModeController.SyncStateFromRawCode(fallbackRaw, hw.SupportsHonorWinModes);
                                            appliedParts.Add(BiosPowerModeController.GetShortLabel(fallbackMode));
                                            fallbackApplied = true;
                                        }
                                    }
                                }

                                if (!fallbackApplied)
                                {
                                    biosSkippedNote = L.T(
                                        "режим BIOS отклонён (подключите штатный БП)",
                                        "BIOS mode rejected (connect original AC charger)",
                                        "BIOS 拒绝切换（请连接原装充电器）");
                                }
                            }
                        }
                    }
                }
                catch (Exception biosEx)
                {
                    AppLog.Error($"BIOS power mode skipped in profile '{p.Name}'", biosEx);
                    biosSkippedNote = L.T(
                        "режим BIOS отклонён (подключите штатный БП)",
                        "BIOS mode rejected (connect original AC charger)",
                        "BIOS 拒绝切换（请连接原装充电器）");
                }
            }

            // 2. Дискретная видеокарта dGPU (соблюдаем аппаратное правило HasMonitorOnNvidia и защиту запущенных 3D-приложений!)
            if (hw.HasDiscreteNvidiaGpu && p.DgpuAction != ProfileDgpuAction.Unchanged)
            {
                if (p.DgpuAction == ProfileDgpuAction.Enable && !GpuController.IsDgpuEnabled())
                {
                    bool ok = await PrivilegedHardware.TryRunDgpuTaskAsync(true, elev);
                    if (!ok && ExtendedTools.IsAdmin())
                        ok = GpuController.SetDgpuStateDirect(true);
                    if (ok)
                    {
                        GpuController.InvalidateDgpuStateCache();
                        TrayCommandPopup.NotifyDgpuStateSynced();
                        appliedParts.Add("dGPU ON");
                    }
                }
                else if (p.DgpuAction == ProfileDgpuAction.Disable && !GpuController.HasActiveIntegratedGpu())
                {
                    AppLog.Info($"SystemProfileService: dGPU disable skipped ({triggerReason}): no active integrated GPU.");
                    _notify(GpuController.GetNoActiveIntegratedGpuReason());
                }
                else if (p.DgpuAction == ProfileDgpuAction.Disable && !GpuController.HasMonitorOnNvidia())
                {
                    if (GpuController.IsDgpuEnabled(bypassCache: true))
                    {
                        bool blockedBy3D = false;
                        var activeApps = await Task.Run(GpuController.GetActiveGpuProcessInfos);
                        if (activeApps.Count > 0)
                        {
                            if (isAuto)
                            {
                                blockedBy3D = true;
                                _notify(L.T(
                                    $"[{triggerReason}] Отключение dGPU пропущено: активны 3D-приложения ({string.Join(", ", activeApps.Take(3).Select(a => a.Name))}).",
                                    $"[{triggerReason}] dGPU disable skipped: 3D apps are active ({string.Join(", ", activeApps.Take(3).Select(a => a.Name))}).",
                                    $"[{triggerReason}] 已跳过关闭独显：有 3D 应用正在运行 ({string.Join(", ", activeApps.Take(3).Select(a => a.Name))})。"));
                            }
                            else
                            {
                                bool proceed = await ConfirmTerminate3DAppsOnUiAsync(activeApps);
                                if (!proceed)
                                {
                                    blockedBy3D = true;
                                    _notify(L.T(
                                        "Отключение dGPU отменено: активны 3D-приложения.",
                                        "dGPU disable cancelled: 3D apps remain running.",
                                        "已取消关闭独显：仍有 3D 应用在运行。"));
                                }
                            }
                        }

                        if (!blockedBy3D)
                        {
                            bool ok = await PrivilegedHardware.TryRunDgpuTaskAsync(false, elev);
                            if (!ok && ExtendedTools.IsAdmin())
                                ok = GpuController.SetDgpuStateDirect(false);
                            if (ok)
                            {
                                GpuController.InvalidateDgpuStateCache();
                                TrayCommandPopup.NotifyDgpuStateSynced();
                                appliedParts.Add("dGPU OFF");
                            }
                        }
                    }
                }
            }

            // 3. Встроенная графика iGPU и Windows Power Overlay — применяем ДО настроек CPU (#99),
            // чтобы реакция Intel IPF / OEM-схемы на смену Power Overlay не обнулила PROCFREQMAX/PERFEPP.
            if (p.IgpuMode.HasValue)
            {
                GpuController.ApplyIntegratedGpuPowerMode(p.IgpuMode.Value, persist: false);
                appliedParts.Add("iGPU");
            }

            // 4. Настройка CPU (временно, без перезаписи дефолта в реестре MagicTray)
            if (ProfileControlsCpu(p))
            {
                ApplyProfileCpuSettings(p);
                appliedParts.Add("CPU");
            }

            // 4б. Безопасное подавление бесполезных фоновых триггеров GPU/iGPU в тихом режиме (с возвратом при сбросе)
            if (p.SuppressIdleGpuTriggers)
            {
                var runningTriggers = IdleTriggerService.GetRunningQuietSuppressibleServices();
                if (runningTriggers.Count > 0)
                {
                    Elevation triggerElev = isAuto
                        ? Elevation.Never
                        : (PrivilegedHardware.AreTasksAvailable() ? Elevation.Never : Elevation.Interactive);
                    bool stoppedOk = await IdleTriggerService.TryControlServicesAsync(runningTriggers, start: false, triggerElev);
                    if (stoppedOk)
                    {
                        lock (_gate)
                        {
                            foreach (var svc in runningTriggers)
                            {
                                if (!_suppressedServicesForSession.Contains(svc, StringComparer.OrdinalIgnoreCase))
                                    _suppressedServicesForSession.Add(svc);
                            }
                        }
                        appliedParts.Add(L.T(
                            $"стоп триггеров GPU ({runningTriggers.Count})",
                            $"paused {runningTriggers.Count} idle GPU triggers",
                            $"已暂停 {runningTriggers.Count} 项后台 GPU 轮询"));
                    }
                }
            }
            else
            {
                await RestoreSuppressedServicesIfAnyAsync();
            }

            // 5. Разгон (ApplyGpuOc) и потолок частоты/FPS NVIDIA GPU (#100: потолок частоты работает независимо от флага разгона,
            // строго не будим спящую D3cold dGPU ради ограничения частоты — откладываем до естественного пробуждения).
            bool deferGpuTuningUntilWake = false;
            if (hw.HasDiscreteNvidiaGpu)
            {
                bool dgpuOn = GpuController.IsDgpuEnabled(bypassCache: true);
                bool dgpuSleeping = dgpuOn && GpuController.IsDgpuCurrentlySleeping();

                // 5a. Смещения разгона (+Core / +Mem): управляются флагом ApplyGpuOc.
                if (ShouldApplyGpuOcOnProfile(
                    hw.HasDiscreteNvidiaGpu,
                    p.ApplyGpuOc,
                    p.DgpuAction,
                    dgpuOn,
                    dgpuSleeping,
                    isAuto))
                {
                    bool ocOk = await PrivilegedHardware.TryRunGpuOcTaskAsync(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz, Elevation.Never);
                    if (!ocOk && ExtendedTools.IsAdmin())
                        ocOk = GpuOverclockController.TrySetOffsetsDirect(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz, out _);
                    if (!ocOk && !isAuto)
                        ocOk = GpuOverclockController.TrySetOffsetsWithElevation(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz, out _);
                    if (ocOk)
                    {
                        GpuOverclockController.ClearPendingOcResetOnWake();
                        GpuOverclockController.UpdateCachedOffsets(p.GpuCoreOffsetMhz, p.GpuMemOffsetMhz);
                        appliedParts.Add(L.T(
                            $"Разгон +{p.GpuCoreOffsetMhz}/+{p.GpuMemOffsetMhz} МГц",
                            $"OC +{p.GpuCoreOffsetMhz}/+{p.GpuMemOffsetMhz} MHz",
                            $"超频 +{p.GpuCoreOffsetMhz}/+{p.GpuMemOffsetMhz} MHz"));
                    }
                }
                else if (ShouldResetGpuOcOnProfile(
                    hw.HasDiscreteNvidiaGpu,
                    p.ApplyGpuOc,
                    GpuOverclockController.LastKnownCoreMhz,
                    GpuOverclockController.LastKnownMemMhz,
                    currentClockLimitMhz: 0)
                    || (!p.ApplyGpuOc && GpuOverclockController.PendingOcResetOnWake))
                {
                    if (dgpuOn && !dgpuSleeping)
                    {
                        bool resetOk = await PrivilegedHardware.TryRunGpuOcTaskAsync(0, 0, Elevation.Never);
                        if (!resetOk && ExtendedTools.IsAdmin())
                            resetOk = GpuOverclockController.TrySetOffsetsDirect(0, 0, out _);
                        if (!resetOk && !isAuto)
                            resetOk = GpuOverclockController.TrySetOffsetsWithElevation(0, 0, out _);
                        if (resetOk)
                        {
                            GpuOverclockController.ClearPendingOcResetOnWake();
                            GpuOverclockController.UpdateCachedOffsets(0, 0);
                            appliedParts.Add(L.T("Разгон сброшен (0/0)", "OC reset (0/0)", "已重置超频 (0/0)"));
                        }
                    }
                    else if (dgpuOn)
                    {
                        GpuOverclockController.MarkPendingOcResetOnWake();
                        GpuOverclockController.UpdateCachedOffsets(0, 0);
                    }
                    else
                    {
                        GpuOverclockController.ClearPendingOcResetOnWake();
                        GpuOverclockController.ClearCachedOffsets();
                    }
                }

                // 5b. Потолок частоты ядра GPU (GpuClockLimitMhz): независим от ApplyGpuOc (#100).
                if (p.DgpuAction != ProfileDgpuAction.Disable && p.GpuClockLimitMhz > 0)
                {
                    if (dgpuOn && !dgpuSleeping)
                    {
                        bool limOk = await PrivilegedHardware.TryRunGpuClockLimitTaskAsync(p.GpuClockLimitMhz, Elevation.Never);
                        if (!limOk && ExtendedTools.IsAdmin())
                            limOk = GpuOverclockController.TrySetGpuClockLimitDirect(p.GpuClockLimitMhz, out _);
                        if (!limOk && !isAuto)
                            limOk = GpuOverclockController.TrySetGpuClockLimitWithElevation(p.GpuClockLimitMhz, out _);
                        if (limOk)
                        {
                            GpuOverclockController.ClearPendingClockLimitResetOnWake();
                            GpuOverclockController.UpdateCachedClockLimit(p.GpuClockLimitMhz);
                            appliedParts.Add($"GPU ≤{p.GpuClockLimitMhz} MHz");
                        }
                    }
                    else if (dgpuOn && dgpuSleeping)
                    {
                        // Strict D3cold non-wake: defer clock cap until dGPU wakes naturally.
                        deferGpuTuningUntilWake = true;
                    }
                }
                else if (GpuOverclockController.LastKnownClockLimitMhz > 0 || GpuOverclockController.PendingClockLimitResetOnWake)
                {
                    if (dgpuOn && !dgpuSleeping)
                    {
                        bool resetLimOk = await PrivilegedHardware.TryRunGpuClockLimitTaskAsync(0, Elevation.Never)
                            || (ExtendedTools.IsAdmin() && GpuOverclockController.TrySetGpuClockLimitDirect(0, out _));
                        if (!resetLimOk && !isAuto)
                            resetLimOk = GpuOverclockController.TrySetGpuClockLimitWithElevation(0, out _);
                        if (resetLimOk)
                        {
                            GpuOverclockController.ClearPendingClockLimitResetOnWake();
                            GpuOverclockController.UpdateCachedClockLimit(0);
                        }
                    }
                    else if (dgpuOn)
                    {
                        GpuOverclockController.MarkPendingClockLimitResetOnWake();
                        GpuOverclockController.UpdateCachedClockLimit(0);
                    }
                    else
                    {
                        GpuOverclockController.ClearPendingClockLimitResetOnWake();
                        GpuOverclockController.UpdateCachedClockLimit(0);
                    }
                }

                // 5c. Лимит FPS GPU (GpuFpsCap): независим от ApplyGpuOc.
                if (p.DgpuAction != ProfileDgpuAction.Disable && p.GpuFpsCap > 0 && dgpuOn && !dgpuSleeping)
                    GpuOverclockController.TrySetGlobalFpsCap((uint)p.GpuFpsCap, out _);
                else if (p.GpuFpsCap <= 0 || p.DgpuAction == ProfileDgpuAction.Disable)
                    RestoreBaselineFpsCapIfApplied();
            }

            // 6. Частота обновления экрана (Гц)
            if (p.RefreshRateHz != 0)
            {
                int hz = p.RefreshRateHz switch
                {
                    -1 => GpuController.SetDisplayRefreshRate(false),
                    -2 => GpuController.SetDisplayRefreshRate(true),
                    > 0 => GpuController.SetDisplayRefreshRateExact(p.RefreshRateHz),
                    _ => 0
                };
                if (hz > 0) appliedParts.Add($"{hz} {L.T("Гц", "Hz", "Hz")}");
            }

            // 7. Цветовой профиль
            if (p.ColorPreset.HasValue)
            {
                ExtendedTools.DisplayColorManager.Apply(p.ColorPreset.Value);
                appliedParts.Add(p.ColorPreset.Value.ToString());
            }

            // 8. Закрытие и запуск программ сценария
            CloseConfiguredProcesses(p.CloseProcesses);
            LaunchConfiguredApps(p.LaunchApps);

            _activeSlot = p.SlotIndex;
            _activeProfileFullName = p.Name;
            _activeProfileShortName = FormatShortProfileName(p.Name);
            Interlocked.Exchange(ref _pendingGpuTuningRestore, deferGpuTuningUntilWake ? 1 : 0);
            HardwareSettings.LastProfileGpuTuningSlot = HasProfileGpuClockOrOcTuning(p)
                ? p.SlotIndex
                : -1;
            PersistBaselineActiveSlot(p.SlotIndex);
            ScheduleCpuPowerReassert(p.SlotIndex, p);
            _updateTrayIcon();
            ActiveStateChanged?.Invoke();

            if (!suppressNotification)
                _notify(FormatApplySummary(p.Name, triggerReason, appliedParts, biosSkippedNote));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to apply profile '{p.Name}'", ex);
        }
        finally
        {
            try { _applyGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    internal static string FormatShortProfileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";

        string trimmed = name.Trim();
        if (trimmed.Equals("Стандартный", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Standard", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("标准", StringComparison.OrdinalIgnoreCase))
            return L.T("Станд.", "Std.", "标准");
        if (trimmed.Equals("Тихий", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Quiet", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("安静", StringComparison.OrdinalIgnoreCase))
            return L.T("Тихий", "Quiet", "安静");
        if (trimmed.Equals("Игровой", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Gaming", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("游戏", StringComparison.OrdinalIgnoreCase))
            return L.T("Игров.", "Game", "游戏");
        if (trimmed.Equals("Сбалансированный", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Balanced", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("均衡", StringComparison.OrdinalIgnoreCase))
            return L.T("Сбал.", "Bal.", "均衡");
        if (trimmed.Equals("Максимальный", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Performance", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Max", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("极速", StringComparison.OrdinalIgnoreCase))
            return L.T("Макс.", "Max", "极速");

        return trimmed.Length <= 8 ? trimmed : trimmed[..7] + ".";
    }

    private async Task RestoreSuppressedServicesIfAnyAsync()
    {
        string[] toRestore;
        lock (_gate)
        {
            if (_suppressedServicesForSession.Count == 0)
                return;
            toRestore = [.. _suppressedServicesForSession];
            _suppressedServicesForSession.Clear();
        }
        await IdleTriggerService.TryControlServicesAsync(toRestore, start: true, Elevation.Never);
    }

    private static Task<bool> ConfirmTerminate3DAppsOnUiAsync(IReadOnlyList<GpuProcessInfo> apps)
    {
        if (GpuController.UiInvoke is not { } uiInvoke)
            return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        uiInvoke(() =>
        {
            try { tcs.TrySetResult(GpuController.ConfirmAndTerminateActive3DApps(apps)); }
            catch { tcs.TrySetResult(false); }
        });
        return tcs.Task;
    }

    internal static HonorBiosPowerMode ResolveTargetBiosMode(ProfilePowerMode profileMode, HardwareProfile hw)
    {
        HonorBiosPowerMode mapped = profileMode switch
        {
            ProfilePowerMode.Smart => HonorBiosPowerMode.Smart,
            ProfilePowerMode.Performance => HonorBiosPowerMode.Performance,
            ProfilePowerMode.SilentPerformance => HonorBiosPowerMode.SilentPerformance,
            ProfilePowerMode.Hunter => HonorBiosPowerMode.Hunter,
            ProfilePowerMode.UltimateHunter => HonorBiosPowerMode.UltimateHunter,
            ProfilePowerMode.Custom => HonorBiosPowerMode.Custom,
            _ => HonorBiosPowerMode.Smart
        };

        if (!hw.SupportsHunterMode && BiosPowerModeController.IsHighPowerMode(mapped))
            return HonorBiosPowerMode.Performance;

        return mapped;
    }

    internal static bool ShouldApplyGpuOcOnProfile(
        bool hasDiscreteNvidiaGpu,
        bool applyGpuOc,
        ProfileDgpuAction dgpuAction,
        bool dgpuEnabled,
        bool dgpuSleeping,
        bool isAutoTrigger)
    {
        if (!hasDiscreteNvidiaGpu || !applyGpuOc || dgpuAction == ProfileDgpuAction.Disable || !dgpuEnabled)
            return false;
        if (isAutoTrigger && dgpuSleeping)
            return false;
        return true;
    }

    internal static bool ShouldResetGpuOcOnProfile(
        bool hasDiscreteNvidiaGpu,
        bool applyGpuOc,
        int currentCoreMhz,
        int currentMemMhz,
        int currentClockLimitMhz = 0)
        => hasDiscreteNvidiaGpu && !applyGpuOc && (currentCoreMhz != 0 || currentMemMhz != 0 || currentClockLimitMhz > 0);

    internal static string DescribeProfileShort(SystemProfile p, HardwareProfile hw)
    {
        var parts = new List<string>();

        if (hw.HasHonorWmi && p.PowerMode != ProfilePowerMode.Unchanged)
        {
            parts.Add(p.PowerMode switch
            {
                ProfilePowerMode.Smart => L.T("BIOS: Умный", "BIOS: Smart", "BIOS：智能"),
                ProfilePowerMode.Performance => L.T("BIOS: Производительный", "BIOS: Performance", "BIOS：高性能"),
                ProfilePowerMode.SilentPerformance => L.T("BIOS: Тихий произв.", "BIOS: Silent Perf", "BIOS：高能静音"),
                ProfilePowerMode.Hunter => "BIOS: HUNTER",
                ProfilePowerMode.UltimateHunter => L.T("BIOS: Ультра-HUNTER", "BIOS: Ultimate HUNTER", "BIOS：狂战尊享"),
                ProfilePowerMode.Custom => L.T("BIOS: Свой", "BIOS: Custom", "BIOS：自定义"),
                _ => ""
            });
        }

        if (p.CpuTurboMode.HasValue)
        {
            string turboText = p.CpuTurboMode.Value switch
            {
                GpuController.CpuTurboMode.Disabled => L.T("Турбобуст: Выкл.", "Turbo Boost: Off", "睿频：关闭"),
                GpuController.CpuTurboMode.Enabled => L.T("Турбобуст: Полный", "Turbo Boost: Full", "睿频：全开"),
                GpuController.CpuTurboMode.Efficient => L.T("Турбобуст: Мягкий", "Turbo Boost: Efficient", "睿频：节能"),
                GpuController.CpuTurboMode.GamingCap => p.CpuMaxFreqMhz > 0
                    ? L.T($"Турбобуст: Игровой (≤{p.CpuMaxFreqMhz} МГц)", $"Turbo Boost: Gaming (≤{p.CpuMaxFreqMhz} MHz)", $"睿频：游戏限频 (≤{p.CpuMaxFreqMhz} MHz)")
                    : L.T($"Турбобуст: Игровой (≤{GpuController.CurrentGamingCapGhzLabel} ГГц)", $"Turbo Boost: Gaming (≤{GpuController.CurrentGamingCapGhzLabel} GHz)", $"睿频：游戏限频 (≤{GpuController.CurrentGamingCapGhzLabel} GHz)"),
                _ => ""
            };
            if (turboText.Length > 0)
                parts.Add(turboText);
        }

        if (p.CpuMaxFreqMhz > 0 && p.CpuTurboMode != GpuController.CpuTurboMode.GamingCap)
            parts.Add(L.T($"Частота CPU ≤{p.CpuMaxFreqMhz} МГц", $"CPU clock ≤{p.CpuMaxFreqMhz} MHz", $"CPU 频率 ≤{p.CpuMaxFreqMhz} MHz"));

        if (p.CpuMaxThrottlePercent is > 0 and < 100)
            parts.Add(L.T($"Потолок CPU: {p.CpuMaxThrottlePercent}%", $"CPU cap: {p.CpuMaxThrottlePercent}%", $"CPU 上限：{p.CpuMaxThrottlePercent}%"));

        if (p.IgpuMode.HasValue)
            parts.Add(L.T($"Встройка (iGPU): {GpuController.GetIgpuModeLabel(p.IgpuMode.Value)}", $"iGPU: {GpuController.GetIgpuModeLabel(p.IgpuMode.Value)}", $"核显：{GpuController.GetIgpuModeLabel(p.IgpuMode.Value)}"));

        if (p.SuppressIdleGpuTriggers)
            parts.Add(L.T("Стоп фоновых триггеров GPU/iGPU", "Pause idle GPU/iGPU triggers", "暂停后台 GPU/iGPU 轮询"));

        if (hw.HasDiscreteNvidiaGpu && p.DgpuAction != ProfileDgpuAction.Unchanged)
        {
            parts.Add(p.DgpuAction == ProfileDgpuAction.Enable
                ? L.T("dGPU: Вкл.", "dGPU: On", "独显：开")
                : L.T("dGPU: Выкл.", "dGPU: Off", "独显：关"));
        }

        if (hw.HasDiscreteNvidiaGpu && p.DgpuAction != ProfileDgpuAction.Disable)
        {
            if (p.ApplyGpuOc)
            {
                string fps = p.GpuFpsCap > 0 ? $", ≤{p.GpuFpsCap} FPS" : "";
                string clk = p.GpuClockLimitMhz > 0 ? $", ≤{p.GpuClockLimitMhz} MHz" : "";
                parts.Add(L.T(
                    $"Разгон GPU: {p.GpuCoreOffsetMhz:+#;-#;0}/{p.GpuMemOffsetMhz:+#;-#;0} МГц{fps}{clk}",
                    $"GPU OC: {p.GpuCoreOffsetMhz:+#;-#;0}/{p.GpuMemOffsetMhz:+#;-#;0} MHz{fps}{clk}",
                    $"显卡超频：{p.GpuCoreOffsetMhz:+#;-#;0}/{p.GpuMemOffsetMhz:+#;-#;0} MHz{fps}{clk}"));
            }
            else if (p.GpuClockLimitMhz > 0 || p.GpuFpsCap > 0)
            {
                var lims = new List<string>(2);
                if (p.GpuClockLimitMhz > 0) lims.Add($"≤{p.GpuClockLimitMhz} MHz");
                if (p.GpuFpsCap > 0) lims.Add($"≤{p.GpuFpsCap} FPS");
                parts.Add(L.T(
                    $"Лимит GPU: {string.Join(", ", lims)}",
                    $"GPU cap: {string.Join(", ", lims)}",
                    $"显卡限制：{string.Join(", ", lims)}"));
            }
        }

        if (p.RefreshRateHz == -1)
        {
            parts.Add(hw.HasMultipleRefreshRates
                ? L.T($"Экран: {hw.MinRefreshHz} Гц (мин.)", $"Display: {hw.MinRefreshHz} Hz (min)", $"屏幕：{hw.MinRefreshHz} Hz（最低）")
                : L.T("Экран: мин. Гц (встроенный)", "Display: min Hz (built-in)", "屏幕：最低刷新率（内置）"));
        }
        else if (p.RefreshRateHz == -2)
        {
            parts.Add(hw.HasMultipleRefreshRates
                ? L.T($"Экран: {hw.MaxRefreshHz} Гц (макс.)", $"Display: {hw.MaxRefreshHz} Hz (max)", $"屏幕：{hw.MaxRefreshHz} Hz（最高）")
                : L.T("Экран: макс. Гц (встроенный)", "Display: max Hz (built-in)", "屏幕：最高刷新率（内置）"));
        }
        else if (p.RefreshRateHz > 0)
        {
            parts.Add(L.T($"Экран: {p.RefreshRateHz} Гц", $"Display: {p.RefreshRateHz} Hz", $"屏幕：{p.RefreshRateHz} Hz"));
        }

        if (p.ColorPreset.HasValue)
            parts.Add(L.T($"Цвет: {p.ColorPreset.Value}", $"Color: {p.ColorPreset.Value}", $"色彩：{p.ColorPreset.Value}"));

        if (p.Triggers != ProfileTrigger.None)
        {
            var trigNames = new List<string>();
            if (p.Triggers.HasFlag(ProfileTrigger.OnBattery)) trigNames.Add(L.T("от батареи", "on battery", "电池供电"));
            if (p.Triggers.HasFlag(ProfileTrigger.OnAcConnected)) trigNames.Add(L.T("от сети", "on AC", "接通电源"));
            if (p.Triggers.HasFlag(ProfileTrigger.OnLowBattery)) trigNames.Add(L.T("заряд ≤25%", "battery ≤25%", "低电量"));
            if (p.Triggers.HasFlag(ProfileTrigger.OnExternalMonitorConnected) || p.Triggers.HasFlag(ProfileTrigger.OnExternalMonitorDisconnected))
                trigNames.Add(L.T("монитор", "monitor", "显示器"));
            if (p.Triggers.HasFlag(ProfileTrigger.OnSessionLock)) trigNames.Add("Win+L");
            parts.Add(L.T("Авто: ", "Auto: ", "自动触发：") + string.Join(", ", trigNames));
        }

        if (p.LaunchApps.Count > 0 || p.CloseProcesses.Count > 0)
            parts.Add(L.T($"Программы (+{p.LaunchApps.Count}/-{p.CloseProcesses.Count})", $"Apps (+{p.LaunchApps.Count}/-{p.CloseProcesses.Count})", $"程序 (+{p.LaunchApps.Count}/-{p.CloseProcesses.Count})"));

        return parts.Count > 0
            ? string.Join(" • ", parts)
            : L.T("Без изменений параметров", "No parameter changes", "未更改任何参数");
    }

    internal static string? GetBuiltInProfileIntentHint(SystemProfile p, HardwareProfile hw)
    {
        string name = p.Name?.Trim() ?? "";
        if (name.Equals("Игровой", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Gaming", StringComparison.OrdinalIgnoreCase)
            || name.Equals("游戏模式", StringComparison.OrdinalIgnoreCase))
        {
            string cpuPartRu;
            string cpuPartEn;
            string cpuPartZh;
            if (p.CpuMaxFreqMhz > 0)
            {
                string capStr = GpuController.FormatGamingCapGhz((uint)p.CpuMaxFreqMhz);
                cpuPartRu = $"потолок CPU {capStr} ГГц убирает лишний нагрев и троттлинг";
                cpuPartEn = $"{capStr} GHz CPU cap prevents thermal throttling";
                cpuPartZh = $"将 CPU 限制在 {capStr} GHz 以避免过热降频";
            }
            else if (p.CpuTurboMode == GpuController.CpuTurboMode.GamingCap)
            {
                string capStr = GpuController.CurrentGamingCapGhzLabel;
                cpuPartRu = $"потолок CPU {capStr} ГГц убирает лишний нагрев и троттлинг";
                cpuPartEn = $"{capStr} GHz CPU cap prevents thermal throttling";
                cpuPartZh = $"将 CPU 限制在 {capStr} GHz 以避免过热降频";
            }
            else if (p.CpuTurboMode == GpuController.CpuTurboMode.Disabled)
            {
                cpuPartRu = "Turbo Boost CPU отключён ради минимального нагрева";
                cpuPartEn = "CPU Turbo Boost disabled for minimal heat";
                cpuPartZh = "关闭 CPU 睿频以降低发热";
            }
            else if (p.CpuTurboMode == GpuController.CpuTurboMode.Efficient)
            {
                cpuPartRu = "мягкий Turbo Boost CPU сглаживает пики нагрева";
                cpuPartEn = "Efficient CPU Turbo Boost smooths heat spikes";
                cpuPartZh = "CPU 高效睿频以平滑温度峰值";
            }
            else
            {
                cpuPartRu = "полный Turbo Boost CPU без потолка частоты";
                cpuPartEn = "full CPU Turbo Boost without a clock cap";
                cpuPartZh = "CPU 全速睿频无频率上限";
            }

            bool hasActiveGpuTuning = hw.HasDiscreteNvidiaGpu
                && p.DgpuAction != ProfileDgpuAction.Disable
                && (HasProfileGpuOc(p) || p.GpuClockLimitMhz > 0 || p.GpuFpsCap > 0);

            if (hw.HasDiscreteNvidiaGpu)
            {
                return hasActiveGpuTuning
                    ? L.T(
                        $"Зачем: отдаёт теплопакет видеокарте RTX ({cpuPartRu} + включён разгон/лимит GPU) ради более высокого и ровного FPS.",
                        $"Why: frees shared thermal headroom for the RTX GPU ({cpuPartEn} + GPU tuning enabled) for steadier, higher gaming FPS.",
                        $"设计思路：{cpuPartZh}并启用显卡调校，将共享散热功耗留给独立显卡以换取更稳更高的帧率。")
                    : L.T(
                        $"Зачем: игровой баланс для видеокарты RTX ({cpuPartRu}, разгон GPU не применяется) ради ровного FPS.",
                        $"Why: gaming balance for the RTX GPU ({cpuPartEn}, GPU OC off) for steady gaming FPS.",
                        $"设计思路：针对独立显卡的游戏平衡配置（{cpuPartZh}，未启用显卡超频），换取稳定帧率。");
            }

            return L.T(
                $"Зачем: отдаёт теплопакет встроенной графике ({cpuPartRu}) ради более ровного FPS в играх.",
                $"Why: frees shared thermal headroom for the integrated GPU ({cpuPartEn}) for steadier gaming FPS.",
                $"设计思路：{cpuPartZh}，把共享散热功耗留给核显以换取更稳的游戏帧率。");
        }

        if (name.Equals("Максимум (Работа)", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Maximum (Work)", StringComparison.OrdinalIgnoreCase)
            || name.Equals("高性能办公", StringComparison.OrdinalIgnoreCase))
        {
            if (p.CpuMaxFreqMhz > 0)
            {
                string capStr = GpuController.FormatGamingCapGhz((uint)p.CpuMaxFreqMhz);
                return L.T(
                    $"Зачем: рабочий профиль с ручным потолком CPU {capStr} ГГц — стабильная скорость в тяжёлых задачах с контролем нагрева.",
                    $"Why: work profile with custom {capStr} GHz CPU cap — steady speed under heavy workloads with controlled thermals.",
                    $"设计思路：工作配置（自定义 CPU 上限 {capStr} GHz），在重负载下兼顾稳定速度与温控。");
            }
            return L.T(
                "Зачем: снимает потолок частоты CPU (полный Turbo Boost + EPP 0) без разгона GPU — максимум скорости для рендера, компиляции, архивов и процессорозависимых задач.",
                "Why: removes the CPU clock cap (full Turbo Boost + EPP 0) without GPU OC — maximum CPU speed for rendering, compiling, and CPU-bound tasks.",
                "设计思路：解除 CPU 频率上限（全速睿频 + EPP 0）且不对显卡超频，适合视频渲染、代码编译等 CPU 重载工作。");
        }

        return null;
    }

    internal static string FormatApplySummary(
        string profileName,
        string? triggerReason,
        IReadOnlyList<string> appliedParts,
        string? biosSkippedNote)
    {
        string suffix = appliedParts.Count > 0 ? $" ({string.Join(", ", appliedParts)})" : "";
        string prefix = string.IsNullOrWhiteSpace(triggerReason) ? "" : $"[{triggerReason}] ";
        string main = L.T(
            $"{prefix}Профиль «{profileName}» применён до перезагрузки{suffix}.",
            $"{prefix}Profile \"{profileName}\" applied for this session{suffix}.",
            $"{prefix}配置「{profileName}」已应用（重启后恢复）{suffix}。");
        return string.IsNullOrWhiteSpace(biosSkippedNote)
            ? main
            : $"{main} ({biosSkippedNote})";
    }

    private static void CloseConfiguredProcesses(List<string>? names)
    {
        if (names is null || names.Count == 0)
            return;

        foreach (var raw in names)
        {
            if (!IsSafeToCloseProcess(raw))
                continue;
            string name = AppProfileService.NormalizeProcessName(raw);
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (proc.Id == Environment.ProcessId) continue;
                        if (!proc.CloseMainWindow())
                            proc.Kill();
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
            }
            catch { }
        }
    }

    private static void LaunchConfiguredApps(List<string>? paths)
    {
        if (paths is null || paths.Count == 0)
            return;

        foreach (var raw in paths)
        {
            string target = (raw ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(target))
                continue;
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLog.Error($"Profile app launch failed: {target}", ex);
            }
        }
    }

    // --- Нулевые по нагрузке событийные триггеры Windows (0 таймеров!) ---

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_disposed || !ScenariosEnabled || !SessionContext.IsActiveConsoleSession())
            return;
        if (e.Mode is not (PowerModes.StatusChange or PowerModes.Resume))
            return;

        int delayMs = e.Mode == PowerModes.Resume ? 2500 : 2000;
        SchedulePowerLineEvaluation(delayMs);
    }

    private void SchedulePowerLineEvaluation(int delayMs)
    {
        CancellationTokenSource cts;
        lock (_powerDebounceLock)
        {
            try { _powerDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            cts = new CancellationTokenSource();
            _powerDebounceCts = cts;
        }

        _ = DebouncedEvaluatePowerLineAsync(delayMs, cts);
    }

    private async Task DebouncedEvaluatePowerLineAsync(int delayMs, CancellationTokenSource cts)
    {
        try
        {
            CancellationToken token = cts.Token;
            try
            {
                await Task.Delay(Math.Max(0, delayMs), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || !ScenariosEnabled || token.IsCancellationRequested || !SessionContext.IsActiveConsoleSession())
                return;

            bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            _ = ReconcilePowerState(onAc);
        }
        finally
        {
            lock (_powerDebounceLock)
            {
                if (ReferenceEquals(_powerDebounceCts, cts))
                    _powerDebounceCts = null;
            }
            cts.Dispose();
        }
    }

    internal bool ReconcilePowerState(bool onAc)
    {
        lock (_powerDebounceLock)
        {
            try { _powerDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            _powerDebounceCts = null;
        }

        if (_disposed || !ScenariosEnabled || !SessionContext.IsActiveConsoleSession())
            return false;

        var ps = SystemInformation.PowerStatus;
        int onAcInt = onAc ? 1 : 0;
        int pct = (int)Math.Round(ps.BatteryLifePercent * 100f);

        List<SystemProfile> snapshot;
        lock (_gate) snapshot = _profiles.ToList();

        if (Interlocked.Exchange(ref _appliedOnAc, onAcInt) != onAcInt)
        {
            if (onAc) Interlocked.Exchange(ref _lastLowBatteryFired, 0);

            var trig = onAc ? ProfileTrigger.OnAcConnected : ProfileTrigger.OnBattery;
            var matched = FindTriggeredProfile(snapshot, trig, null, onAc, Screen.AllScreens.Length, DateTime.Now.TimeOfDay);
            if (matched is not null)
            {
                string reason = onAc
                    ? L.T("Сеть AC", "AC Power", "接通电源")
                    : L.T("Батарея", "Battery", "电池供电");
                ApplyProfileSlot(matched.SlotIndex, reason, isUnattendedAutoTrigger: true);
                return true;
            }
        }

        if (!onAc && pct > 0 && Interlocked.Exchange(ref _lastLowBatteryFired, 1) == 0)
        {
            var matchedLow = FindTriggeredProfile(snapshot, ProfileTrigger.OnLowBattery, pct, onAc, Screen.AllScreens.Length, DateTime.Now.TimeOfDay);
            if (matchedLow is not null)
            {
                ApplyProfileSlot(matchedLow.SlotIndex, L.T($"Заряд {pct}%", $"Battery {pct}%", $"电量 {pct}%"), isUnattendedAutoTrigger: true);
                return true;
            }
            Interlocked.Exchange(ref _lastLowBatteryFired, 0);
        }

        return false;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        HardwareCapabilities.ResetCache();
        if (!ScenariosEnabled)
            return;

        int count = Screen.AllScreens.Length;
        if (count == _lastScreenCount)
            return;

        bool connected = count > 1 && _lastScreenCount <= 1;
        bool disconnected = count == 1 && _lastScreenCount > 1;
        _lastScreenCount = count;

        if (!connected && !disconnected)
            return;

        var trig = connected ? ProfileTrigger.OnExternalMonitorConnected : ProfileTrigger.OnExternalMonitorDisconnected;
        List<SystemProfile> snapshot;
        lock (_gate) snapshot = _profiles.ToList();

        var matched = FindTriggeredProfile(snapshot, trig, null, SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online, count, DateTime.Now.TimeOfDay);
        if (matched is not null)
        {
            string reason = connected
                ? L.T("Внешний монитор", "External monitor", "外接显示器")
                : L.T("Один экран", "Single display", "单屏模式");
            ApplyProfileSlot(matched.SlotIndex, reason, isUnattendedAutoTrigger: true);
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (_disposed || !ScenariosEnabled)
            return;

        ProfileTrigger trig = e.Reason switch
        {
            SessionSwitchReason.SessionLock => ProfileTrigger.OnSessionLock,
            SessionSwitchReason.SessionUnlock => ProfileTrigger.OnSessionUnlock,
            _ => ProfileTrigger.None
        };
        if (trig == ProfileTrigger.None)
            return;

        List<SystemProfile> snapshot;
        lock (_gate) snapshot = _profiles.ToList();

        var matched = FindTriggeredProfile(snapshot, trig, null, SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online, Screen.AllScreens.Length, DateTime.Now.TimeOfDay);
        if (matched is not null)
            ApplyProfileSlot(matched.SlotIndex, trig == ProfileTrigger.OnSessionLock ? "Win+L" : L.T("Разблокировка", "Unlock", "解锁"), isUnattendedAutoTrigger: true);
    }

    internal void DisableScenarios()
    {
        ScenariosEnabled = false;
        SyncScheduleTimer();
    }

    internal void SyncScheduleTimer()
    {
        if (_disposed)
            return;
        bool needSchedule;
        lock (_gate)
            needSchedule = ScenariosEnabled && _profiles.Any(p => p.Enabled && p.Triggers.HasFlag(ProfileTrigger.OnSchedule));

        if (!needSchedule)
        {
            _scheduleTimer?.Stop();
            return;
        }

        if (_scheduleTimer is null)
        {
            _scheduleTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
            _scheduleTimer.Tick += (_, _) => EvaluateScheduleTriggers();
        }
        if (!_scheduleTimer.Enabled)
            _scheduleTimer.Start();
    }

    private void EvaluateScheduleTriggers()
    {
        if (_disposed || !ScenariosEnabled || !SessionContext.IsActiveConsoleSession())
            return;

        List<SystemProfile> snapshot;
        lock (_gate) snapshot = _profiles.ToList();
        bool onAc = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
        var matched = FindTriggeredProfile(snapshot, ProfileTrigger.OnSchedule, null, onAc, Screen.AllScreens.Length, DateTime.Now.TimeOfDay);
        if (matched is not null && _activeSlot != matched.SlotIndex)
        {
            ApplyProfileSlot(
                matched.SlotIndex,
                L.T($"Расписание ({matched.ScheduleStartHour:00}–{matched.ScheduleEndHour:00})", $"Schedule ({matched.ScheduleStartHour:00}–{matched.ScheduleEndHour:00})", $"定时 ({matched.ScheduleStartHour:00}–{matched.ScheduleEndHour:00})"),
                isUnattendedAutoTrigger: true);
        }
    }

    // --- Графический редактор 5 профилей и сценариев ---

    internal Form BuildManagerFormForTest(HardwareProfile? hardwareOverride = null)
    {
        var hw = hardwareOverride ?? HardwareCapabilities.Current;
        var working = hardwareOverride is null
            ? GetProfilesSnapshot().ToList()
            : CreateHardwareDefaults(hw).Select(CloneProfile).ToList();
        return CreateManagerFormCore(working, hw, _activeSlot >= 0 ? _activeSlot : 0, out _);
    }

    internal void ShowManagerDialog()
    {
        if (_disposed || _isManagerDialogOpen)
            return;

        _isManagerDialogOpen = true;
        try
        {
            var working = GetProfilesSnapshot().ToList();
            var hw = HardwareCapabilities.Current;
            int selectedSlot = _activeSlot >= 0 ? _activeSlot : 0;

            using var form = CreateManagerFormCore(working, hw, selectedSlot, out var commitOnSave);
            CloseReason lastCloseReason = CloseReason.None;
            form.FormClosing += (_, e) => lastCloseReason = e.CloseReason;
            long openedAt = Environment.TickCount64;
            var result = form.ShowDialog();
            long elapsedMs = Environment.TickCount64 - openedAt;
            if (elapsedMs < 250)
                AppLog.Info($"SystemProfileManager closed unexpectedly quickly ({elapsedMs} ms, result={result}, reason={lastCloseReason})");
            if (result == DialogResult.OK)
            {
                commitOnSave();
            }
        }
        finally
        {
            _isManagerDialogOpen = false;
        }

        ProcessEfficiency.TrimWorkingSet();
    }

    private Form CreateManagerFormCore(
        List<SystemProfile> working,
        HardwareProfile hw,
        int selectedSlot,
        out Action commitOnSave)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Профили настроек и сценарии (5 слотов)", "MagicTray — Custom Profiles & Scenarios (5 slots)", "MagicTray — 自定义配置与场景（5 个槽位）"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false,
            TopMost = true
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 860, 650);
        form.MinimumSize = ThemePalette.ScaleSize(form, 700, 520);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var outer = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Верхняя полоса: пояснение + переключатель событийных сценариев
        var topPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8) };
        var lblTopDesc = new Label
        {
            Text = L.T(
                "Профили применяются только до перезагрузки Windows (безопасно для экспериментов). Каждый из 5 слотов можно повесить на горячую клавишу.",
                "Profiles apply for the current session only (safe rollback on reboot). Each of the 5 slots can be bound to a global hotkey.",
                "配置仅在当前会话生效（重启后自动恢复）。5 个槽位均可绑定全局快捷键。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 820), 0),
            Tag = "muted",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        topPanel.Controls.Add(lblTopDesc);
        var tip = new ThemePalette.WrappedToolTip { AutoPopDelay = 12000, InitialDelay = 250 };
        form.Disposed += (_, _) => tip.Dispose();
        var cbScenariosGlobal = new CheckBox
        {
            Text = L.T(
                "Автоматически включать профили по событиям (зарядка, батарея, монитор, блокировка)",
                "Auto-switch profiles on events (AC, battery, external monitor, lock screen)",
                "按系统事件自动切换配置（插拔电源、低电量、外接显示器、锁屏）"),
            Checked = ScenariosEnabled,
            AutoSize = true,
            Font = ThemePalette.BoldFont,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 2)
        };
        tip.SetToolTip(cbScenariosGlobal, L.T(
            "Зачем: чтобы нужный профиль сам включался при подключении зарядки, переходе на батарею, заряде ≤ 25%, подключении внешнего монитора или блокировке Win+L.\n" +
            "Как работает: слушает системные события Windows — без фоновых таймеров и с 0% нагрузки на процессор.\n" +
            "Укажите нужные события справа внизу для каждого профиля.",
            "Automatically switches to your chosen profile on AC/battery, ≤25% charge, external monitor, or Win+L lock.\n" +
            "Event-driven via Windows notifications (zero timers, 0% CPU overhead).\n" +
            "Assign triggers to any profile in the bottom-right section.",
            "在插拔电源、电量 ≤ 25%、连接外接显示器或锁屏时自动切换配置。\n" +
            "基于 Windows 原生事件（无轮询定时器，0% CPU 占用）。\n" +
            "可在右下角为各配置勾选触发条件。"));
        topPanel.Controls.Add(cbScenariosGlobal);
        Label? lblAutoNote = null;
        if (GpuController.AutoPowerModeEnabled)
        {
            lblAutoNote = new Label
            {
                Text = L.T(
                    "ℹ Сейчас также включена «Автоэкономия от батареи»: если на зарядку/батарею назначен профиль здесь, сработает именно профиль (без конфликта).",
                    "ℹ \"Auto battery saver\" is also enabled: if a profile here has an AC/Battery trigger, the profile takes priority without conflict.",
                    "ℹ 当前同时开启了「电池自动省电」：若此处为插拔电源指定了配置，将优先应用配置且不会冲突。"),
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(form, 820), 0),
                Tag = "warning",
                Font = ThemePalette.SmallFont,
                Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
            };
            tip.SetToolTip(lblAutoNote, L.T(
                "«Автоэкономия от батареи» (вкладка «Питание») — простой базовый режим, а профили здесь дают более гибкие правила. Если включены оба, приоритет на событии зарядки/батареи всегда у профиля.",
                "\"Auto battery saver\" (Power tab) is a simple baseline mode, while profiles here allow custom per-event rules. When both are on, a matching profile trigger takes priority.",
                "「电池自动省电」（电源页）是基础省电模式，而这里的配置支持更精细的规则；同时开启时，已配置事件的方案优先执行。"));
            topPanel.Controls.Add(lblAutoNote);
        }
        outer.Controls.Add(topPanel, 0, 0);

        // Основная область: слева список 5 слотов, справа редактор выбранного слота
        var body = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var leftCol = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = ThemePalette.ScalePadding(form, 0, 0, 10, 0) };
        leftCol.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        leftCol.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        leftCol.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        int leftBtnW = ThemePalette.Scale(form, 218);
        var lstSlots = new ListBox
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(leftBtnW, ThemePalette.Scale(form, 180)),
            IntegralHeight = false,
            Font = ThemePalette.BoldFont
        };
        var leftBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0) };
        var btnApplyNow = new Button { Text = L.T("Применить сейчас", "Apply now", "立即应用"), Tag = "primary", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(leftBtnW, ThemePalette.Scale(form, 32)), Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6) };
        var btnResetSession = new Button { Text = L.T("Сбросить активный профиль", "Reset active profile", "重置当前配置"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(leftBtnW, ThemePalette.Scale(form, 30)), Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6) };
        var btnResetDefaults = new Button { Text = L.T("Подобрать под мой ноутбук", "Match my laptop", "按本机硬件重设"), Tag = "danger", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(leftBtnW, ThemePalette.Scale(form, 30)), Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6) };
        var btnAppProfiles = new Button { Text = L.T("🎮 Автопрофили игр (.exe)…", "🎮 Game Auto-Profiles (.exe)…", "🎮 游戏自动配置 (.exe)…"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(leftBtnW, ThemePalette.Scale(form, 30)), Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4), Margin = new Padding(0), Visible = _openAppProfiles is not null };
        leftBtns.Controls.AddRange([btnApplyNow, btnResetSession, btnResetDefaults, btnAppProfiles]);
        tip.SetToolTip(lstSlots, L.T(
            "Список 5 слотов профилей.\n★ — активен сейчас • ● — включён • ○ — скрыт • ⚡ — есть авто-триггер по событию.",
            "5 profile slots.\n★ = active now • ● = enabled • ○ = hidden • ⚡ = auto-trigger enabled.",
            "5 个配置槽位。\n★ = 当前启用 • ● = 已启用 • ○ = 已隐藏 • ⚡ = 含自动触发事件。"));
        tip.SetToolTip(btnApplyNow, L.T(
            "Сохраняет изменения и сразу включает выбранный профиль до перезагрузки Windows.",
            "Saves edits and immediately activates the selected profile until reboot.",
            "保存修改并立即启用所选配置（重启后恢复）。"));
        tip.SetToolTip(btnResetSession, L.T(
            "Выключает временный профиль и возвращает ваши обычные базовые настройки.",
            "Deactivates the active temporary profile and restores your baseline settings.",
            "退出当前临时配置并恢复基础设置。"));
        tip.SetToolTip(btnResetDefaults, L.T(
            "Заново подбирает оптимальные заготовки профилей под ваш процессор, видеокарту и экран (слот 5 сохраняется).",
            "Rebuilds recommended profile presets matched to your CPU, GPU, and display (keeps slot 5).",
            "根据本机处理器、显卡与屏幕重新生成推荐预设（保留第 5 槽位）。"));
        tip.SetToolTip(btnAppProfiles, L.T(
            "Открывает редактор автопрофилей для отдельных игр и программ (.exe) с привязкой к базовому профилю и разгону dGPU.",
            "Opens per-game / per-app (.exe) auto-profiles linked to a base System Profile and dGPU tuning.",
            "打开针对特定游戏/应用 (.exe) 的自动配置管理器，支持绑定基础系统方案与独显调优。"));
        btnAppProfiles.Click += (_, _) => _openAppProfiles?.Invoke();

        leftCol.Controls.Add(lstSlots, 0, 0);
        leftCol.Controls.Add(leftBtns, 0, 1);

        var editorScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.None, Tag = "card", Padding = ThemePalette.ScalePadding(form, 12) };
        var ed = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Tag = "card" };
        ed.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ed.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        int r = 0;
        void AddSectionHeader(string title)
        {
            var hdr = new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 2, r == 0 ? 2 : 10, 2, 4)
            };
            ed.Controls.Add(hdr, 0, r);
            ed.SetColumnSpan(hdr, 2);
            r++;
        }

        void AddRow(string labelText, Control ctrl, string? rowTip = null, bool requiresAdmin = false)
        {
            var lbl = new Label { Text = labelText, AutoSize = true, Anchor = AnchorStyles.Left, Margin = ThemePalette.ScalePadding(form, 2, 6, 8, 4) };
            if (!string.IsNullOrWhiteSpace(rowTip))
            {
                tip.SetToolTip(lbl, rowTip);
                tip.SetToolTip(ctrl, rowTip);
            }
            if (requiresAdmin && !string.IsNullOrEmpty(labelText) && AdminBadgePainter.CreateShieldAIndicator(form, tip) is { } badge)
            {
                lbl.Margin = ThemePalette.ScalePadding(form, 2, 4, 2, 2);
                badge.Margin = ThemePalette.ScalePadding(form, 2, 5, 4, 2);
                var wrap = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(0),
                    Tag = "card"
                };
                wrap.Controls.Add(lbl);
                wrap.Controls.Add(badge);
                ed.Controls.Add(wrap, 0, r);
            }
            else
            {
                ed.Controls.Add(lbl, 0, r);
            }
            ctrl.Margin = ThemePalette.ScalePadding(form, 2, 3, 2, 4);
            ed.Controls.Add(ctrl, 1, r);
            r++;
        }

        var txtName = new TextBox { Width = ThemePalette.Scale(form, 300) };
        var cbEnabled = new CheckBox { Text = L.T("Слот активен", "Slot enabled", "启用此槽位"), AutoSize = true };
        var powerModeMap = new List<ProfilePowerMode>
        {
            ProfilePowerMode.Unchanged,
            ProfilePowerMode.Smart
        };
        var cmbPower = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbPower.Items.Add(L.T("Не менять", "Unchanged", "保持不变"));
        cmbPower.Items.Add(L.T("Умный (Smart)", "Smart", "智能模式"));
        if (hw.SupportsHonorWinModes)
        {
            powerModeMap.Add(ProfilePowerMode.SilentPerformance);
            cmbPower.Items.Add(L.T("Тихий производительный", "Silent Performance", "高能静音模式"));
            powerModeMap.Add(ProfilePowerMode.Hunter);
            cmbPower.Items.Add("HUNTER");
            powerModeMap.Add(ProfilePowerMode.UltimateHunter);
            cmbPower.Items.Add(L.T("Ультра-HUNTER", "Ultimate HUNTER", "狂战尊享模式"));
            powerModeMap.Add(ProfilePowerMode.Custom);
            cmbPower.Items.Add(L.T("Свой (BIOS)", "Custom (BIOS)", "自定义 (BIOS)"));
        }
        else
        {
            powerModeMap.Add(ProfilePowerMode.Performance);
            cmbPower.Items.Add(L.T("Производительный", "Performance", "高性能模式"));
            if (hw.SupportsHunterMode)
            {
                powerModeMap.Add(ProfilePowerMode.Hunter);
                cmbPower.Items.Add("HUNTER");
            }
        }
        cmbPower.Width = ThemePalette.MeasureComboWidth(cmbPower, form, 230);

        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbTurbo.Items.AddRange(new object[]
        {
            L.T("Не менять", "Unchanged", "保持不变"),
            L.T("Вкл. (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T("Игровой (Efficient + лимит)", "Gaming (Efficient + cap)", "游戏模式（高效限频）"),
            L.T("Мягкий (Efficient)", "Efficient", "高效节能"),
            L.T("Отключён (тишина/батарея)", "Disabled (quiet/battery)", "关闭（静音/续航）")
        });
        cmbTurbo.Width = ThemePalette.MeasureComboWidth(cmbTurbo, form, 240);

        var numMaxMhz = new NumericUpDown { Minimum = 0, Maximum = 6500, Increment = 100, Width = ThemePalette.Scale(form, 115) };
        var lblMaxMhzHint = new Label
        {
            Text = L.T(
                "0 = без ограничения (полный авто-буст вашей модели CPU, напр. 5100+ МГц); число > 0 = потолок частоты в МГц для снижения нагрева и шума.",
                "0 = uncapped (full auto-boost for your CPU, e.g. 5100+ MHz); > 0 = MHz cap to reduce heat and fan noise.",
                "0 = 不限频（保持当前 CPU 满血睿频，如 5100+ MHz）；> 0 = 限制最高频率 (MHz) 以降低发热与噪音。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
        };
        var maxMhzWrap = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
        maxMhzWrap.Controls.AddRange([numMaxMhz, lblMaxMhzHint]);
        var numEpp = new NumericUpDown { Minimum = -1, Maximum = 100, Increment = 5, Width = ThemePalette.Scale(form, 115) };
        var numThrottle = new NumericUpDown { Minimum = 0, Maximum = 100, Increment = 5, Width = ThemePalette.Scale(form, 115) };
        var lblCpuEffective = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "accent",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 4)
        };

        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbIgpu.Items.AddRange(new object[]
        {
            L.T("Не менять", "Unchanged", "保持不变"),
            L.T("Макс. производительность", "Max performance", "最高性能"),
            L.T("Сбалансированный", "Balanced", "平衡"),
            L.T("Экономия батареи", "Max battery", "最长续航")
        });
        cmbIgpu.Width = ThemePalette.MeasureComboWidth(cmbIgpu, form, 220);

        var cbSuppressIdleTriggers = new CheckBox
        {
            Text = L.T(
                "Останавливать фоновые триггеры GPU/iGPU (PresentMon, Intel Graphics, Live Wallpaper)",
                "Pause idle GPU/iGPU triggers (PresentMon, Intel Graphics, Live Wallpaper)",
                "暂停后台 GPU/iGPU 触发源（PresentMon、Intel Graphics、动态壁纸）"),
            AutoSize = true
        };

        var cmbDgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = hw.HasDiscreteNvidiaGpu };
        cmbDgpu.Items.AddRange(new object[]
        {
            L.T("Не менять", "Unchanged", "保持不变"),
            L.T("Включить dGPU", "Enable dGPU", "开启独立显卡"),
            L.T("Выключить dGPU (экономия)", "Disable dGPU (battery)", "关闭独立显卡（省电）")
        });
        cmbDgpu.Width = ThemePalette.MeasureComboWidth(cmbDgpu, form, 240);

        var ocFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = true };
        var cbOc = new CheckBox { Text = L.T("Разгон:", "OC:", "超频："), AutoSize = true, Enabled = hw.HasDiscreteNvidiaGpu, Margin = ThemePalette.ScalePadding(form, 0, 4, 4, 2) };
        var numCore = new NumericUpDown { Minimum = -200, Maximum = 250, Increment = 15, Width = ThemePalette.Scale(form, 68), Enabled = hw.HasDiscreteNvidiaGpu };
        var numMem = new NumericUpDown { Minimum = -500, Maximum = 1500, Increment = 50, Width = ThemePalette.Scale(form, 74), Enabled = hw.HasDiscreteNvidiaGpu };
        var numFps = new NumericUpDown { Minimum = 0, Maximum = 360, Increment = 10, Width = ThemePalette.Scale(form, 64), Enabled = hw.HasDiscreteNvidiaGpu };
        int[] currentClockCapPresets = GpuOverclockController.GetEffectiveClockLimitPresetsMhz();
        var cmbClockCap = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = hw.HasDiscreteNvidiaGpu };
        void RebuildClockCapItems(int activeCapMhz)
        {
            currentClockCapPresets = GpuOverclockController.GetEffectiveClockLimitPresetsMhz(activeCapMhz > 0 ? activeCapMhz : null);
            cmbClockCap.BeginUpdate();
            cmbClockCap.Items.Clear();
            int selIdx = 0;
            for (int i = 0; i < currentClockCapPresets.Length; i++)
            {
                int mhz = currentClockCapPresets[i];
                cmbClockCap.Items.Add(mhz == 0 ? L.T("Авто", "Auto", "自动") : $"≤{mhz}");
                if (mhz == activeCapMhz)
                    selIdx = i;
            }
            cmbClockCap.SelectedIndex = selIdx;
            cmbClockCap.EndUpdate();
        }
        RebuildClockCapItems(0);
        cmbClockCap.Width = ThemePalette.MeasureComboWidth(cmbClockCap, form, 76);
        ocFlow.Controls.AddRange([
            cbOc,
            new Label { Text = "Core", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 2, 5, 2, 2) }, numCore,
            new Label { Text = "Mem", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 4, 5, 2, 2) }, numMem,
            new Label { Text = "FPS", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 4, 5, 2, 2) }, numFps,
            new Label { Text = L.T("Макс. ядра", "Core cap", "核心上限"), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 4, 5, 2, 2) }, cmbClockCap
        ]);
        cmbClockCap.SelectedIndexChanged += (_, _) =>
        {
            bool capActive = cmbClockCap.SelectedIndex > 0;
            if (capActive && numCore.Value != 0)
                numCore.Value = 0;
            numCore.Enabled = hw.HasDiscreteNvidiaGpu && !capActive;
        };
        var ocWrap = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        ocWrap.Controls.Add(ocFlow);
        ocWrap.Controls.Add(new Label
        {
            Text = L.T(
                "⚠ Лимит FPS (0 = выкл) не используйте при включённой генерации кадров (DLSS / FSR FG).",
                "⚠ Do not use FPS cap (0 = off) when Frame Generation (DLSS / FSR FG) is enabled.",
                "⚠ 开启帧生成 (DLSS / FSR FG) 时请勿启用 FPS 上限（0 = 关闭）。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
        });

        var hzMap = new List<int> { 0, -1 };
        var cmbHz = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbHz.Items.Add(L.T("Не менять", "Unchanged", "保持不变"));
        cmbHz.Items.Add(L.T($"Минимум ({hw.MinRefreshHz} Гц)", $"Minimum ({hw.MinRefreshHz} Hz)", $"最低 ({hw.MinRefreshHz} Hz)"));
        foreach (int rate in GpuController.GetSupportedRefreshRates())
        {
            if (rate > hw.MinRefreshHz && rate < hw.MaxRefreshHz)
            {
                hzMap.Add(rate);
                cmbHz.Items.Add($"{rate} {L.T("Гц", "Hz", "Hz")}");
            }
        }
        hzMap.Add(-2);
        cmbHz.Items.Add(L.T($"Максимум ({hw.MaxRefreshHz} Гц)", $"Maximum ({hw.MaxRefreshHz} Hz)", $"最高 ({hw.MaxRefreshHz} Hz)"));
        cmbHz.Width = ThemePalette.MeasureComboWidth(cmbHz, form, 220);

        var cmbColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbColor.Items.AddRange(new object[]
        {
            L.T("Не менять", "Unchanged", "保持不变"),
            "Native", "sRGB", "DCI-P3"
        });
        cmbColor.Width = ThemePalette.MeasureComboWidth(cmbColor, form, 220);

        // Сценарии (флажки событий Windows)
        var trigFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        var cbTrigBat = new CheckBox { Text = L.T("При переходе на батарею (отключение зарядки)", "When switching to battery", "切换为电池供电时"), AutoSize = true };
        var cbTrigAc = new CheckBox { Text = L.T("При подключении зарядки (сеть AC)", "When AC power connected", "接通电源适配器时"), AutoSize = true };
        var cbTrigLow = new CheckBox { Text = L.T("При заряде батареи ≤ 25%", "When battery drops ≤ 25%", "电池电量低于 25% 时"), AutoSize = true };
        var cbTrigMonOn = new CheckBox { Text = L.T("При подключении внешнего монитора", "When external monitor connected", "连接外接显示器时"), AutoSize = true };
        var cbTrigMonOff = new CheckBox { Text = L.T("При отключении внешнего монитора", "When external monitor disconnected", "断开外接显示器时"), AutoSize = true };
        var cbTrigLock = new CheckBox { Text = L.T("При блокировке экрана (Win + L)", "On screen lock (Win + L)", "锁屏时 (Win + L)"), AutoSize = true };
        var schedRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var cbTrigSchedule = new CheckBox { Text = L.T("По расписанию (часы):", "On schedule (hours):", "定时生效（小时）："), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 3, 6, 0) };
        var numSchedStart = new NumericUpDown { Minimum = 0, Maximum = 23, Width = ThemePalette.Scale(form, 48) };
        var numSchedEnd = new NumericUpDown { Minimum = 0, Maximum = 23, Width = ThemePalette.Scale(form, 48) };
        schedRow.Controls.AddRange([cbTrigSchedule, numSchedStart, new Label { Text = "–", AutoSize = true, Margin = ThemePalette.ScalePadding(form, 3, 5, 3, 0) }, numSchedEnd]);

        var condRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 2) };
        var cbCondAc = new CheckBox { Text = L.T("Только от AC", "Only on AC", "仅插电"), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var cbCondBat = new CheckBox { Text = L.T("Только от батареи", "Only on battery", "仅电池"), AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0) };
        var cbCondMon = new CheckBox { Text = L.T("С внешним монитором", "With external monitor", "仅连接外接屏"), AutoSize = true };
        condRow.Controls.AddRange([cbCondAc, cbCondBat, cbCondMon]);

        var lblTriggerInactiveWarning = new Label
        {
            Text = L.T(
                "⚠ Эти триггеры сейчас не работают, пока вверху окна не включена главная галочка автосценариев.",
                "⚠ These triggers are inactive until the top auto-switch checkbox is enabled.",
                "⚠ 这些触发条件当前不生效，请先勾选窗口顶部的自动切换总开关。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 340), 0),
            Font = ThemePalette.SmallFont,
            Tag = "warning",
            Visible = false,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 2)
        };
        trigFlow.Controls.AddRange([cbTrigBat, cbTrigAc, cbTrigLow, cbTrigMonOn, cbTrigMonOff, cbTrigLock, schedRow, condRow, lblTriggerInactiveWarning]);

        var txtLaunch = new TextBox { Width = ThemePalette.Scale(form, 300), PlaceholderText = "steam.exe; C:\\Tools\\app.exe" };
        var txtClose = new TextBox { Width = ThemePalette.Scale(form, 300), PlaceholderText = "qbittorrent; chrome" };

        AddSectionHeader(L.T("Основное и производительность", "General & Performance", "常规与性能"));
        AddRow(L.T("Название профиля:", "Profile name:", "配置名称："), txtName, L.T(
            "Название этого слота в Пульте, меню трея и списке горячих клавиш.",
            "Display name shown in Control Deck, tray menu, and custom hotkeys.",
            "在控制台、托盘菜单与快捷键列表中显示的名称。"));
        AddRow("", cbEnabled, L.T(
            "Если снять галочку — слот скроется с главной вкладки Пульта и перестанет срабатывать автоматически.",
            "Uncheck to hide this slot from the Control Deck and disable its auto-triggers.",
            "取消勾选后，该槽位将从控制台隐藏且不再自动触发。"));
        if (hw.HasHonorWmi)
            AddRow(L.T("Режим BIOS:", "BIOS power mode:", "BIOS 性能模式："), cmbPower, L.T(
                "Фирменный теплопакет и кривая вентиляторов в BIOS:\n• Умный — баланс тишины и скорости\n• Произв. — повышенная мощность от розетки\n• HUNTER — максимум мощности и оборотов (нужен штатный БП).",
                "Firmware power limit & fan curve:\n• Smart — balanced\n• Performance — higher AC wattage\n• HUNTER — peak power & fan speed (requires original charger).",
                "BIOS 功耗与风扇策略：\n• 智能 — 均衡\n• 高性能 — 插电提高功耗\n• HUNTER — 极限性能与高风速（需原装电源）。"),
                requiresAdmin: true);
        uint gamingDefaultCap = GpuController.CurrentGamingCapAcMhz;
        int acCap = ComputeGamingProfileMaxMhz(hasDiscreteGpu: true);
        int igpuCap = ComputeGamingProfileMaxMhz(hasDiscreteGpu: false);
        AddRow(L.T("CPU Turbo Boost:", "CPU Turbo Boost:", "CPU 睿频模式："), cmbTurbo, L.T(
            "Управляет политикой Turbo Boost Windows (PERFBOOSTMODE) и при переключении подставляет рекомендуемые значения в поля ниже (их можно донастроить вручную):\n" +
            "• Вкл. (стандартный) — Aggressive, 0 МГц (без потолка), EPP 0 (для рендера и тяжёлой работы CPU)\n" +
            $"• Игровой — Efficient, потолок {acCap}/{igpuCap} МГц, EPP 25/20 (отдаёт теплопакет видеокарте в играх)\n" +
            "• Мягкий — Efficient, 0 МГц (плавный авто-буст), EPP 50\n" +
            "• Отключён — Disabled (только базовая частота), EPP 85.\n\n" +
            "Приоритет: если в поле «Потолок CPU (МГц)» указано число > 0, действует именно оно; если 0 — используется потолок выбранного режима.",
            "Controls Windows PERFBOOSTMODE and auto-fills recommended values in the fields below when changed (you can still customize them manually):\n" +
            "• Enabled — Aggressive, 0 MHz (uncapped), EPP 0 (best for heavy CPU work)\n" +
            $"• Gaming — Efficient, adaptive MHz cap ({acCap}/{igpuCap} MHz), EPP 25/20 (frees thermal headroom for GPU in games)\n" +
            "• Efficient — Efficient, 0 MHz (smooth boost), EPP 50\n" +
            "• Disabled — base clock only, EPP 85.\n\n" +
            "Priority: a non-zero CPU max MHz value overrides the preset cap; 0 uses the selected Turbo mode's default.",
            "控制 Windows 睿频策略 (PERFBOOSTMODE)，切换时会自动填充下方推荐数值（仍可手动微调）：\n" +
            "• 开启（标准）— Aggressive，0 MHz（不限频），EPP 0（适合 CPU 重载办公）\n" +
            $"• 游戏模式 — Efficient，{acCap}/{igpuCap} MHz 上限，EPP 25/20（为显卡留出散热功耗空间）\n" +
            "• 高效节能 — Efficient，0 MHz（平滑升频），EPP 50\n" +
            "• 关闭 — 仅基础频率，EPP 85。\n\n" +
            "优先级：下方 MHz 上限大于 0 时优先生效；为 0 时遵循所选睿频模式的默认上限。"));
        AddRow(L.T("Потолок CPU (МГц, 0=авто):", "CPU max MHz (0=auto):", "CPU 上限 (MHz, 0=自动)："), maxMhzWrap, L.T(
            $"Ограничивает максимальную частоту процессора (PROCFREQMAX, в МГц) и имеет приоритет над встроенным лимитом режима Turbo Boost при значении > 0.\n0 = по умолчанию режима (без потолка для «Вкл.»/«Мягкий», {gamingDefaultCap} МГц для «Игровой»).",
            $"Caps maximum CPU frequency (PROCFREQMAX, MHz) and overrides the Turbo preset when > 0.\n0 = mode default (uncapped for Enabled/Efficient, {gamingDefaultCap} MHz for Gaming).",
            $"限制 CPU 最高频率 (PROCFREQMAX, MHz)，大于 0 时优先覆盖睿频预设上限。\n0 = 使用模式默认（标准/节能为不限频，游戏模式为 {gamingDefaultCap} MHz）。"));
        tip.SetToolTip(numMaxMhz, L.T(
            "0 = по умолчанию режима (полная частота в «Вкл.»). Число > 0 принудительно задаёт потолок МГц (приоритетнее пресета Turbo).",
            "0 = mode default (uncapped in Enabled). Any value > 0 enforces an explicit MHz cap (takes priority over the Turbo preset).",
            "0 = 跟随模式默认（标准模式下不限频）。> 0 将强制应用该频率上限（优先于睿频预设）。"));
        AddRow(L.T("CPU EPP (-1=авто, 0..100):", "CPU EPP (-1=auto, 0..100):", "CPU 能效 EPP (-1=自动)："), numEpp, L.T(
            "EPP (Energy Performance Preference — баланс скорость/экономия процессора Windows):\n• -1 = как решил Windows\n• 0 = мгновенный отклик и максимум скорости\n• 50 = сбалансированно\n• 80–100 = процессор неохотно поднимает частоты (макс. тишина и автономность).",
            "EPP (Energy Performance Preference):\n• -1 = Windows default\n• 0 = peak responsiveness & speed\n• 50 = balanced\n• 80–100 = slower frequency ramp (quietest fans & max battery).",
            "EPP（能效偏好）：\n• -1 = 跟随 Windows 默认\n• 0 = 最高性能与响应\n• 50 = 平衡\n• 80–100 = 更保守升频，最静音最省电。"));
        AddRow(L.T("Макс. % CPU (0=авто):", "CPU max % (0=auto):", "CPU 最大百分比 (0=自动)："), numThrottle, L.T(
            "Аппаратное ограничение максимальной мощности CPU в процентах (PROCTHROTTLEMAX).\n0 или 100 = без урезания; 70–85% дополнительно снижает нагрев при лёгких задачах.",
            "Maximum processor state percentage limit (PROCTHROTTLEMAX).\n0 or 100 = full 100%; 70–85% further lowers heat on light workloads.",
            "处理器最大状态百分比上限 (PROCTHROTTLEMAX)。\n0 或 100 = 不限制；70–85% 可进一步降低轻负载发热。"));
        AddRow("", lblCpuEffective, L.T(
            "Показывает фактические параметры CPU, которые будут применены Windows (powrprof) при активации этого профиля.",
            "Shows the actual Windows power settings (powrprof) that will be applied when this profile activates.",
            "显示启用此配置时实际应用到 Windows (powrprof) 的 CPU 参数。"));
        AddRow(L.T("Встроенная iGPU:", "Integrated iGPU:", "核显模式 (iGPU)："), cmbIgpu, L.T(
            "Переключает режим энергопотребления встроенной графики Intel/AMD и системный слайдер питания Windows 11 (Экономия / Баланс / Производительность).",
            "Switches Intel/AMD integrated GPU power policy and Windows 11 Power Mode overlay (Max battery / Balanced / Max performance).",
            "切换 Intel/AMD 核显功耗策略与 Windows 11 系统电源模式滑块。"));
        AddRow("", cbSuppressIdleTriggers, L.T(
            "Полезно для «Тихого» профиля: на время работы профиля ставит на паузу фоновые 3D-процессы (Live Wallpaper, утилиты мониторинга GPU), чтобы ноутбук не грелся в простое.",
            "Great for Quiet profiles: temporarily pauses idle 3D/GPU wake triggers (e.g. Live Wallpaper, GPU monitors) so fans stay off at idle.",
            "适合静音配置：启用期间暂停 Live Wallpaper 等后台 3D 渲染与 GPU 唤醒源，保持空闲静音。"));
        if (hw.HasDiscreteNvidiaGpu)
        {
            AddRow(L.T("Дискретная dGPU:", "Discrete dGPU:", "独立显卡 (dGPU)："), cmbDgpu, L.T(
                "Аппаратно включает или отключает дискретную видеокарту NVIDIA RTX через BIOS (выключение убирает 10–15 Вт паразитного нагрева; блокируется, если к RTX подключён внешний монитор).",
                "Hardware BIOS enable/disable for NVIDIA RTX (turning off saves 10–15 W idle heat; safely blocked if an external display is connected to RTX).",
                "通过 BIOS 硬开关 NVIDIA 独显（关闭可节省约 10–15 W 空闲功耗；若外接显示器直连 RTX 将受保护禁止关闭）。"),
                requiresAdmin: true);
            AddRow(L.T("Разгон NVIDIA:", "NVIDIA Overclock:", "NVIDIA 超频："), ocWrap, L.T(
                "Безопасные сдвиги частот GPU и глобальный лимит кадров (применяются только если dGPU включена).",
                "GPU Core/Memory clock offsets and global NVIDIA FPS cap (applied only when dGPU is enabled).",
                "GPU 核心/显存频率偏移与全局 FPS 上限（仅在独显开启时应用）。"),
                requiresAdmin: true);
            tip.SetToolTip(cbOc, L.T("Включите, чтобы этот профиль применял указанные сдвиги частот GPU и лимит FPS.", "Enable to let this profile apply the GPU clock offsets and FPS limit.", "勾选后由本配置应用右侧超频与帧率上限。"));
            tip.SetToolTip(numCore, L.T("Сдвиг частоты ядра Core (МГц). Стабильный запас для игр обычно +105…+120 МГц (0 = сток).", "Core clock offset (MHz). Typical safe gaming range is +105…+120 MHz (0 = stock).", "核心频率偏移 (MHz)，常规游戏稳定推荐 +105…+120 MHz（0 = 默认）。"));
            tip.SetToolTip(numMem, L.T("Сдвиг частоты видеопамяти Mem (МГц). Обычно +250…+300 МГц (0 = сток).", "Memory clock offset (MHz). Typical safe gaming range is +250…+300 MHz (0 = stock).", "显存频率偏移 (MHz)，常规稳定推荐 +250…+300 MHz（0 = 默认）。"));
            tip.SetToolTip(numFps, L.T("Глобальный лимит кадров FPS в драйвере NVIDIA (0 = выкл). Не используйте вместе с генерацией кадров (DLSS / FSR FG).", "Global NVIDIA driver FPS cap (0 = off). Avoid enabling with Frame Generation (DLSS / FSR FG).", "NVIDIA 驱动级全局 FPS 上限（0 = 关闭）。开启帧生成 (DLSS / FSR FG) 时请保持 0。"));
        }

        AddSectionHeader(L.T("Экран и цвет", "Display & Color", "屏幕与色彩"));
        if (hw.HasMultipleRefreshRates)
            AddRow(L.T("Частота экрана (Гц):", "Refresh rate (Hz):", "屏幕刷新率 (Hz)："), cmbHz, L.T(
                $"Частота обновления встроенного экрана: минимум ({hw.MinRefreshHz} Гц) экономит 1–2 Вт от батареи, максимум ({hw.MaxRefreshHz} Гц) — плавная картинка и игры.",
                $"Built-in display refresh rate: minimum ({hw.MinRefreshHz} Hz) saves 1–2 W on battery; maximum ({hw.MaxRefreshHz} Hz) gives smoothest visuals.",
                $"内置屏幕刷新率：最低档（{hw.MinRefreshHz} Hz）更省电，最高档（{hw.MaxRefreshHz} Hz）更流畅。"));
        AddRow(L.T("Цветовой профиль:", "Color profile:", "色彩配置文件："), cmbColor, L.T(
            "• Native — полный родной цветовой охват экрана\n• sRGB — точные естественные цвета для браузера и работы\n• DCI-P3 — расширенный кино-охват.",
            "• Native — full native gamut\n• sRGB — accurate standard colors for web/office\n• DCI-P3 — wide cinema gamut.",
            "• Native — 原生完整色域\n• sRGB — 网页与办公标准精准色彩\n• DCI-P3 — 广色域电影效果。"));

        AddSectionHeader(L.T("Сценарий (события 0% фона) и программы", "Scenario (0% idle events) & Apps", "事件触发场景与程序"));
        AddRow(L.T("Триггеры Windows:", "Windows triggers:", "Windows 事件触发："), trigFlow, L.T(
            "События, при которых этот профиль включится сам (требует галочку вверху окна).\n" +
            "Фильтры «Только от AC / батареи / с внешним монитором» сужают выбранный триггер по условию «И» и не конфликтуют с другими правилами.\n" +
            "Важно: если включён сценарий «При переходе на батарею» или «При подключении зарядки», классическая «Автоэкономия от батареи» автоматически уступает ему и не мешает.",
            "Events that activate this profile (requires the top auto-switch checkbox).\n" +
            "Filters (Only on AC / battery / external monitor) narrow the trigger with AND logic.\n" +
            "Note: if AC/Battery scenarios are active, classic Auto Battery Saver yields automatically so they never collide.",
            "满足所选事件时自动切换（需开启顶部总开关）。\n过滤条件采用“与”逻辑精简触发时机；开启插拔电源场景后，传统自动省电会自动让出优先级避免冲突。"));
        tip.SetToolTip(cbTrigBat, L.T("Сработает при отключении зарядки (переход на аккумулятор).", "Fires when AC charger is unplugged (battery power).", "拔掉电源切换至电池供电时触发。"));
        tip.SetToolTip(cbTrigAc, L.T("Сработает при подключении блока питания к сети.", "Fires when AC charger is plugged in.", "接通电源适配器时触发。"));
        tip.SetToolTip(cbTrigLow, L.T("Сработает на батарее, когда заряд опустится до 25% или ниже.", "Fires on battery when remaining charge reaches ≤ 25%.", "电池电量降至 25% 或以下时触发。"));
        tip.SetToolTip(cbTrigMonOn, L.T("Сработает при подключении второго монитора (HDMI / Type-C).", "Fires when an external monitor is connected.", "连接外接显示器时触发。"));
        tip.SetToolTip(cbTrigMonOff, L.T("Сработает при отключении внешнего монитора.", "Fires when the external monitor is disconnected.", "断开外接显示器时触发。"));
        tip.SetToolTip(cbTrigLock, L.T("Сработает при блокировке экрана Windows (Win + L).", "Fires when Windows locks the screen (Win + L).", "锁屏 (Win + L) 时触发。"));
        tip.SetToolTip(cbCondAc, L.T("Доп. фильтр «И»: триггер сверху сработает только если ноутбук подключён к розетке (не конфликтует с другими профилями).", "AND filter: trigger activates only while on AC charger (does not conflict with other profiles).", "“与”过滤条件：仅在插电时允许触发（与其他方案不冲突）。"));
        tip.SetToolTip(cbCondBat, L.T("Доп. фильтр «И»: триггер сверху сработает только при работе от батареи (удобно для ночного расписания).", "AND filter: trigger activates only while on battery (great with schedule).", "“与”过滤条件：仅在使用电池时允许触发。"));
        tip.SetToolTip(cbCondMon, L.T("Доп. фильтр «И»: триггер сверху сработает только при подключённом внешнем мониторе.", "AND filter: trigger activates only when an external monitor is connected.", "“与”过滤条件：仅在连接外接显示器时允许触发。"));
        AddRow(L.T("Запустить программы (;):", "Launch apps (;):", "启动程序 (;)："), txtLaunch, L.T(
            "Что писать: имя файла из PATH или полный путь к .exe, несколько — через точку с запятой (;). Пример: steam.exe; C:\\Tools\\Monitor.exe.",
            "Format: executable name or full path to .exe separated by ';'. Example: steam.exe; C:\\Tools\\Monitor.exe.",
            "格式：文件名或 .exe 完整路径，多个用分号 ';' 分隔。示例：steam.exe; C:\\Tools\\Monitor.exe。"));
        AddRow(L.T("Закрыть процессы (;):", "Close processes (;):", "关闭进程 (;)："), txtClose, L.T(
            "Что писать: имена процессов БЕЗ «.exe» (как в Диспетчере задач → Подробности), через ';'. Пример: qbittorrent; chrome. Системные процессы защищены и не закрываются.",
            "Format: process names WITHOUT '.exe' separated by ';'. Example: qbittorrent; chrome. Critical Windows processes are protected.",
            "格式：不含 .exe 的进程名，多个用 ';' 分隔。示例：qbittorrent; chrome。系统关键进程受保护不会被关闭。"));

        editorScroll.Controls.Add(ed);
        body.Controls.Add(leftCol, 0, 0);
        body.Controls.Add(editorScroll, 1, 0);
        outer.Controls.Add(body, 0, 1);

        var footer = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 0, 10, 0, 0) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), DialogResult = DialogResult.Cancel };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0), DialogResult = DialogResult.OK };
        tip.SetToolTip(btnSave, L.T("Сохранить все изменения 5 слотов и закрыть окно.", "Save all 5 profile slots and close.", "保存全部 5 个槽位设置并关闭窗口。"));
        tip.SetToolTip(btnCancel, L.T("Закрыть окно без сохранения последних правок.", "Close without saving recent edits.", "不保存本次修改直接关闭。"));
        footer.Controls.AddRange([btnCancel, btnSave]);
        outer.Controls.Add(footer, 0, 2);

        bool loadingUi = false;

        void UpdateTriggerInactiveWarning()
        {
            bool anyTrigger = cbTrigBat.Checked || cbTrigAc.Checked || cbTrigLow.Checked
                || cbTrigMonOn.Checked || cbTrigMonOff.Checked || cbTrigLock.Checked || cbTrigSchedule.Checked;
            lblTriggerInactiveWarning.Visible = anyTrigger && !cbScenariosGlobal.Checked;
            numSchedStart.Enabled = cbTrigSchedule.Checked;
            numSchedEnd.Enabled = cbTrigSchedule.Checked;
        }

        cbScenariosGlobal.CheckedChanged += (_, _) => UpdateTriggerInactiveWarning();
        foreach (var cbTrig in new[] { cbTrigBat, cbTrigAc, cbTrigLow, cbTrigMonOn, cbTrigMonOff, cbTrigLock, cbTrigSchedule })
            cbTrig.CheckedChanged += (_, _) => UpdateTriggerInactiveWarning();

        void UpdateCpuEffectiveLabel()
        {
            GpuController.CpuTurboMode? mode = cmbTurbo.SelectedIndex > 0
                ? (GpuController.CpuTurboMode)(cmbTurbo.SelectedIndex - 1)
                : null;
            lblCpuEffective.Text = DescribeEffectiveCpuProfile(
                mode,
                (int)numMaxMhz.Value,
                (int)numEpp.Value,
                (int)numThrottle.Value);
        }

        cmbTurbo.SelectedIndexChanged += (_, _) =>
        {
            if (loadingUi) return;
            if (cmbTurbo.SelectedIndex > 0)
            {
                var mode = (GpuController.CpuTurboMode)(cmbTurbo.SelectedIndex - 1);
                var rec = GetRecommendedCpuTuningForTurboMode(mode, hw.HasDiscreteNvidiaGpu);
                loadingUi = true;
                numMaxMhz.Value = Math.Clamp(rec.MaxFreqMhz, 0, 6500);
                numEpp.Value = Math.Clamp(rec.EppPercent, -1, 100);
                numThrottle.Value = Math.Clamp(rec.MaxThrottlePercent, 0, 100);
                loadingUi = false;
            }
            UpdateCpuEffectiveLabel();
        };
        numMaxMhz.ValueChanged += (_, _) => { if (!loadingUi) UpdateCpuEffectiveLabel(); };
        numEpp.ValueChanged += (_, _) => { if (!loadingUi) UpdateCpuEffectiveLabel(); };
        numThrottle.ValueChanged += (_, _) => { if (!loadingUi) UpdateCpuEffectiveLabel(); };

        void RefreshSlotList()
        {
            loadingUi = true;
            lstSlots.Items.Clear();
            for (int i = 0; i < working.Count; i++)
            {
                var p = working[i];
                string activeMark = i == _activeSlot ? "★ " : (p.Enabled ? "● " : "○ ");
                string trigMark = p.Triggers != ProfileTrigger.None ? " ⚡" : "";
                lstSlots.Items.Add($"{activeMark}{i + 1}. {p.Name}{trigMark}");
            }
            lstSlots.SelectedIndex = Math.Clamp(selectedSlot, 0, working.Count - 1);
            loadingUi = false;
        }

        void LoadSlotToUi(int idx)
        {
            loadingUi = true;
            var p = working[idx];
            txtName.Text = p.Name;
            cbEnabled.Checked = p.Enabled;
            int pIdx = powerModeMap.IndexOf(p.PowerMode);
            cmbPower.SelectedIndex = pIdx >= 0 ? pIdx : 0;
            cmbTurbo.SelectedIndex = p.CpuTurboMode.HasValue ? (int)p.CpuTurboMode.Value + 1 : 0;
            numMaxMhz.Value = Math.Clamp(p.CpuMaxFreqMhz, 0, 6500);
            numEpp.Value = Math.Clamp(p.CpuEppPercent, -1, 100);
            numThrottle.Value = Math.Clamp(p.CpuMaxThrottlePercent, 0, 100);
            cmbIgpu.SelectedIndex = p.IgpuMode.HasValue ? (int)p.IgpuMode.Value + 1 : 0;
            cbSuppressIdleTriggers.Checked = p.SuppressIdleGpuTriggers;
            cmbDgpu.SelectedIndex = (int)p.DgpuAction;
            cbOc.Checked = p.ApplyGpuOc;
            numCore.Value = Math.Clamp(p.GpuCoreOffsetMhz, -200, 250);
            numMem.Value = Math.Clamp(p.GpuMemOffsetMhz, -500, 1500);
            numFps.Value = Math.Clamp(p.GpuFpsCap, 0, 360);
            RebuildClockCapItems(p.GpuClockLimitMhz);
            numCore.Enabled = hw.HasDiscreteNvidiaGpu && cmbClockCap.SelectedIndex <= 0;
            int hzIdx = hzMap.IndexOf(p.RefreshRateHz);
            if (hzIdx < 0 && p.RefreshRateHz > 0)
            {
                if (p.RefreshRateHz <= hw.MinRefreshHz) hzIdx = hzMap.IndexOf(-1);
                else if (p.RefreshRateHz >= hw.MaxRefreshHz) hzIdx = hzMap.IndexOf(-2);
            }
            cmbHz.SelectedIndex = hzIdx >= 0 ? hzIdx : 0;
            cmbColor.SelectedIndex = p.ColorPreset.HasValue ? (int)p.ColorPreset.Value + 1 : 0;

            cbTrigBat.Checked = p.Triggers.HasFlag(ProfileTrigger.OnBattery);
            cbTrigAc.Checked = p.Triggers.HasFlag(ProfileTrigger.OnAcConnected);
            cbTrigLow.Checked = p.Triggers.HasFlag(ProfileTrigger.OnLowBattery);
            cbTrigMonOn.Checked = p.Triggers.HasFlag(ProfileTrigger.OnExternalMonitorConnected);
            cbTrigMonOff.Checked = p.Triggers.HasFlag(ProfileTrigger.OnExternalMonitorDisconnected);
            cbTrigLock.Checked = p.Triggers.HasFlag(ProfileTrigger.OnSessionLock);
            cbTrigSchedule.Checked = p.Triggers.HasFlag(ProfileTrigger.OnSchedule);
            numSchedStart.Value = Math.Clamp(p.ScheduleStartHour, 0, 23);
            numSchedEnd.Value = Math.Clamp(p.ScheduleEndHour, 0, 23);
            cbCondAc.Checked = p.Conditions.HasFlag(ProfileCondition.RequireAc);
            cbCondBat.Checked = p.Conditions.HasFlag(ProfileCondition.RequireBattery);
            cbCondMon.Checked = p.Conditions.HasFlag(ProfileCondition.RequireExternalMonitor);

            txtLaunch.Text = string.Join("; ", p.LaunchApps);
            txtClose.Text = string.Join("; ", p.CloseProcesses);
            UpdateCpuEffectiveLabel();
            UpdateTriggerInactiveWarning();
            loadingUi = false;
        }

        void SaveUiToSlot(int idx)
        {
            if (loadingUi || idx < 0 || idx >= working.Count)
                return;
            var p = working[idx];
            p.Name = string.IsNullOrWhiteSpace(txtName.Text)
                ? L.T($"Профиль {idx + 1}", $"Profile {idx + 1}", $"配置 {idx + 1}")
                : txtName.Text.Trim();
            p.Enabled = cbEnabled.Checked;
            p.PowerMode = cmbPower.SelectedIndex >= 0 && cmbPower.SelectedIndex < powerModeMap.Count
                ? powerModeMap[cmbPower.SelectedIndex]
                : ProfilePowerMode.Unchanged;
            p.CpuTurboMode = cmbTurbo.SelectedIndex > 0 ? (GpuController.CpuTurboMode)(cmbTurbo.SelectedIndex - 1) : null;
            p.CpuMaxFreqMhz = (int)numMaxMhz.Value;
            p.CpuEppPercent = (int)numEpp.Value;
            p.CpuMaxThrottlePercent = (int)numThrottle.Value;
            p.IgpuMode = cmbIgpu.SelectedIndex > 0 ? (GpuController.IntegratedGpuPowerMode)(cmbIgpu.SelectedIndex - 1) : null;
            p.SuppressIdleGpuTriggers = cbSuppressIdleTriggers.Checked;
            p.DgpuAction = (ProfileDgpuAction)Math.Max(0, cmbDgpu.SelectedIndex);
            p.ApplyGpuOc = cbOc.Checked;
            p.GpuCoreOffsetMhz = cmbClockCap.SelectedIndex > 0 ? 0 : (int)numCore.Value;
            p.GpuMemOffsetMhz = (int)numMem.Value;
            p.GpuFpsCap = (int)numFps.Value;
            p.GpuClockLimitMhz = cmbClockCap.SelectedIndex >= 0 && cmbClockCap.SelectedIndex < currentClockCapPresets.Length
                ? currentClockCapPresets[cmbClockCap.SelectedIndex]
                : 0;
            p.RefreshRateHz = cmbHz.SelectedIndex >= 0 && cmbHz.SelectedIndex < hzMap.Count
                ? hzMap[cmbHz.SelectedIndex]
                : 0;
            p.ColorPreset = cmbColor.SelectedIndex > 0 ? (ExtendedTools.DisplayColorPreset)(cmbColor.SelectedIndex - 1) : null;

            ProfileTrigger tr = ProfileTrigger.None;
            if (cbTrigBat.Checked) tr |= ProfileTrigger.OnBattery;
            if (cbTrigAc.Checked) tr |= ProfileTrigger.OnAcConnected;
            if (cbTrigLow.Checked) tr |= ProfileTrigger.OnLowBattery;
            if (cbTrigMonOn.Checked) tr |= ProfileTrigger.OnExternalMonitorConnected;
            if (cbTrigMonOff.Checked) tr |= ProfileTrigger.OnExternalMonitorDisconnected;
            if (cbTrigLock.Checked) tr |= ProfileTrigger.OnSessionLock;
            if (cbTrigSchedule.Checked) tr |= ProfileTrigger.OnSchedule;
            p.Triggers = tr;
            p.ScheduleStartHour = (int)numSchedStart.Value;
            p.ScheduleEndHour = (int)numSchedEnd.Value;
            ProfileCondition cond = ProfileCondition.None;
            if (cbCondAc.Checked) cond |= ProfileCondition.RequireAc;
            if (cbCondBat.Checked) cond |= ProfileCondition.RequireBattery;
            if (cbCondMon.Checked) cond |= ProfileCondition.RequireExternalMonitor;
            p.Conditions = cond;

            p.LaunchApps = txtLaunch.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            p.CloseProcesses = txtClose.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        lstSlots.SelectedIndexChanged += (_, _) =>
        {
            if (loadingUi || lstSlots.SelectedIndex < 0) return;
            SaveUiToSlot(selectedSlot);
            selectedSlot = lstSlots.SelectedIndex;
            LoadSlotToUi(selectedSlot);
            RefreshSlotList();
        };

        btnApplyNow.Click += (_, _) =>
        {
            SaveUiToSlot(selectedSlot);
            lock (_gate) _profiles = working.Select(CloneProfile).ToList();
            SaveToDisk();
            SyncScheduleTimer();
            ApplyProfileSlot(selectedSlot);
            RefreshSlotList();
        };

        btnResetSession.Click += (_, _) =>
        {
            ResetActiveProfile();
            RefreshSlotList();
        };

        btnResetDefaults.Click += (_, _) =>
        {
            var confirm = MessageBox.Show(
                form,
                L.T(
                    "Перезаписать слоты 1–4 оптимальными заготовками под текущий ноутбук? Пользовательский слот 5 сохранится, если включён.",
                    "Reset slots 1–4 to presets matched to this laptop? Enabled custom slot 5 will be preserved.",
                    "是否将第 1–4 槽位重置为针对当前笔记本硬件匹配的预设？已启用的第 5 自定义槽位将保留。"),
                "MagicTray",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
                return;

            var matched = CreateHardwareDefaults(hw);
            if (working.Count >= MaxSlots && working[MaxSlots - 1].Enabled)
                matched[MaxSlots - 1] = working[MaxSlots - 1];
            working = matched;
            LoadSlotToUi(selectedSlot);
            RefreshSlotList();
        };

        form.Controls.Add(outer);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        RefreshSlotList();
        LoadSlotToUi(selectedSlot);
        void SyncTopWrapWidths()
        {
            int w = Math.Max(ThemePalette.Scale(form, 320), outer.ClientSize.Width - ThemePalette.Scale(form, 8));
            lblTopDesc.MaximumSize = new Size(w, 0);
            if (lblAutoNote is not null)
                lblAutoNote.MaximumSize = new Size(w, 0);
        }
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => SyncTopWrapWidths();
        form.Resize += (_, _) => SyncTopWrapWidths();

        commitOnSave = () =>
        {
            SaveUiToSlot(selectedSlot);
            ScenariosEnabled = cbScenariosGlobal.Checked;
            lock (_gate)
                _profiles = working.Select(CloneProfile).ToList();
            SaveToDisk();
            SyncScheduleTimer();
            _notify(L.T(
                "Профили настроек и сценарии сохранены.",
                "Custom profiles and scenarios saved.",
                "自定义配置与场景已保存。"));
        };
        return form;
    }

    private static SystemProfile CloneProfile(SystemProfile p) => new()
    {
        SlotIndex = p.SlotIndex,
        Name = p.Name,
        Enabled = p.Enabled,
        PowerMode = p.PowerMode,
        CpuTurboMode = p.CpuTurboMode,
        CpuMaxFreqMhz = p.CpuMaxFreqMhz,
        CpuEppPercent = p.CpuEppPercent,
        CpuMaxThrottlePercent = p.CpuMaxThrottlePercent,
        IgpuMode = p.IgpuMode,
        DgpuAction = p.DgpuAction,
        SuppressIdleGpuTriggers = p.SuppressIdleGpuTriggers,
        ApplyGpuOc = p.ApplyGpuOc,
        GpuCoreOffsetMhz = p.GpuCoreOffsetMhz,
        GpuMemOffsetMhz = p.GpuMemOffsetMhz,
        GpuFpsCap = p.GpuFpsCap,
        GpuClockLimitMhz = p.GpuClockLimitMhz,
        RefreshRateHz = p.RefreshRateHz,
        ColorPreset = p.ColorPreset,
        Triggers = p.Triggers,
        Conditions = p.Conditions,
        ScheduleStartHour = p.ScheduleStartHour,
        ScheduleEndHour = p.ScheduleEndHour,
        LowBatteryThresholdPercent = p.LowBatteryThresholdPercent,
        LaunchApps = [.. p.LaunchApps],
        CloseProcesses = [.. p.CloseProcesses]
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_powerDebounceLock)
        {
            try { _powerDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            _powerDebounceCts = null;
        }
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _scheduleTimer?.Stop();
        _scheduleTimer?.Dispose();
        _scheduleTimer = null;
    }
}
