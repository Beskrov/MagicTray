using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Автопрофили под игры и программы (v2.0):
/// при запуске выбранного .exe временно применяет выбранный базовый профиль настроек
/// и/или точечные параметры (BIOS, Turbo Boost, iGPU, Гц, цвет, тени, разгон/потолок/FPS dGPU),
/// а после выхода возвращает активный системный профиль (или базовые настройки).
/// Когда активных профилей нет — фоновый таймер не работает (0% CPU, не будит dGPU).
/// </summary>
internal sealed class AppProfileService : IDisposable
{
    internal sealed class AppProfile
    {
        public string ExeName { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public int? BaseSystemProfileSlot { get; set; }
        public ProfilePowerMode PowerMode { get; set; } = ProfilePowerMode.Unchanged;
        public GpuController.CpuTurboMode? TurboMode { get; set; } = GpuController.CpuTurboMode.GamingCap;
        public GpuController.IntegratedGpuPowerMode? IgpuMode { get; set; }
        public int RefreshRateHz { get; set; }
        public ExtendedTools.DisplayColorPreset? ColorPreset { get; set; }
        public ShadowBoostLevel? ShadowBoost { get; set; }
        public bool EnableHunterOnAc { get; set; }
        public int? GpuCoreMhz { get; set; }
        public int? GpuMemMhz { get; set; }
        public int? GpuClockLimitMhz { get; set; }
        public int? GpuFpsCap { get; set; }
    }

    internal sealed record EffectiveAppSettings(
        ProfilePowerMode PowerMode,
        GpuController.CpuTurboMode? TurboMode,
        int CpuMaxFreqMhz,
        int CpuEppPercent,
        int CpuMaxThrottlePercent,
        GpuController.IntegratedGpuPowerMode? IgpuMode,
        int RefreshRateHz,
        ExtendedTools.DisplayColorPreset? ColorPreset,
        ShadowBoostLevel? ShadowBoost,
        int? GpuCoreMhz,
        int? GpuMemMhz,
        int GpuClockLimitMhz,
        int? GpuFpsCap);

    private static string ConfigPath => AppPaths.GetDataFile("app_profiles.json");

    private readonly Action<string> _notify;
    private readonly Action _updateTrayIcon;
    private readonly SystemProfileService? _systemProfiles;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly object _gate = new();
    private readonly object _gpuOcGate = new();
    private List<AppProfile> _profiles = [];
    private string? _activeProfileExe;
    internal bool IsOverrideActive => _activeProfileExe is not null && !string.Equals(_pausedByFnPForExe, _activeProfileExe, StringComparison.OrdinalIgnoreCase);
    private string? _pausedByFnPForExe;

    internal void PauseOverrideForCurrentApp()
    {
        if (_activeProfileExe is { } exe)
            _pausedByFnPForExe = exe;
    }
    private HonorBiosPowerMode? _savedBiosMode;
    private bool _appliedBiosMode;
    private GpuController.CpuTurboMode? _savedTurboMode;
    private bool _appliedTurbo;
    private GpuController.IntegratedGpuPowerMode? _savedIgpuMode;
    private bool _appliedIgpu;
    private static long _manualRefreshChangeSerial;

    internal static void NotifyManualRefreshRateSelected(int newHz)
    {
        if (newHz > 0)
            Interlocked.Increment(ref _manualRefreshChangeSerial);
    }

    internal static bool ShouldRestoreRefreshRateAfterProfile(
        bool appliedRefresh,
        int savedRefreshHz,
        int appliedTargetHz,
        int currentHz,
        long serialWhenApplied,
        long currentManualSerial)
    {
        if (!appliedRefresh || savedRefreshHz <= 0)
            return false;
        if (currentManualSerial != serialWhenApplied)
            return false;
        if (appliedTargetHz > 0 && currentHz > 0 && Math.Abs(currentHz - appliedTargetHz) > 2)
            return false;
        return true;
    }

    private int _savedRefreshRateHz;
    private int _appliedRefreshTargetHz;
    private long _appliedRefreshManualSerial;
    private bool _appliedRefresh;
    private ExtendedTools.DisplayColorPreset? _savedColorPreset;
    private string? _savedCustomColorProfile;
    private bool _appliedColor;
    private ShadowBoostLevel _savedShadowBoost;
    private bool _appliedShadow;
    private int? _savedGpuCoreMhz;
    private int? _savedGpuMemMhz;
    private bool _savedGpuOcApplied;
    private int? _savedGpuClockLimitMhz;
    private bool _savedGpuClockLimitApplied;
    private uint? _savedGpuFpsCap;
    private bool _savedGpuFpsCapApplied;
    private DateTime? _profileLostSinceUtc;
    private int _consecutiveHotOcTicks;
    private bool _disposed;

    internal AppProfileService(Action<string> notify, Action updateTrayIcon, SystemProfileService? systemProfiles = null)
    {
        _notify = notify;
        _updateTrayIcon = updateTrayIcon;
        _systemProfiles = systemProfiles;
        _timer = new System.Windows.Forms.Timer { Interval = 4_000 };
        _timer.Tick += OnTimerTick;
        ReloadFromDisk();
    }

    internal static string NormalizeProcessName(string exeOrProcessName)
    {
        if (string.IsNullOrWhiteSpace(exeOrProcessName))
            return string.Empty;
        string file = Path.GetFileName(exeOrProcessName.Trim());
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? file[..^4]
            : file;
    }

    internal static readonly HashSet<string> IgnoredLauncherProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam",
        "steamwebhelper",
        "epicgameslauncher",
        "battlenet",
        "eadesktop",
        "gogalaxy",
        "ubisoftconnect",
        "riotclientservices"
    };

    internal static bool IsIgnoredLauncherProcess(string? exeOrProcessName)
    {
        string normalized = NormalizeProcessName(exeOrProcessName ?? string.Empty);
        return normalized.Length > 0 && IgnoredLauncherProcesses.Contains(normalized);
    }

    internal static AppProfile? FindMatchingProfile(
        IReadOnlyList<AppProfile> profiles,
        IEnumerable<string> runningProcessNames)
    {
        var active = new HashSet<string>(
            runningProcessNames.Select(NormalizeProcessName).Where(s => s.Length > 0 && !IgnoredLauncherProcesses.Contains(s)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var p in profiles)
        {
            if (!p.Enabled) continue;
            string key = NormalizeProcessName(p.ExeName);
            if (key.Length > 0 && !IgnoredLauncherProcesses.Contains(key) && active.Contains(key))
                return p;
        }
        return null;
    }

    internal static bool ShouldReleaseHeldProfile(DateTime utcNow, ref DateTime? lostSinceUtc, int holdSeconds)
    {
        int clampedHold = Math.Clamp(holdSeconds, 30, 120);
        lostSinceUtc ??= utcNow;
        if ((utcNow - lostSinceUtc.Value).TotalSeconds < clampedHold)
            return false;

        lostSinceUtc = null;
        return true;
    }

    internal static bool EvaluateThermalOcReset(
        int? activeDgpuTempC,
        int thresholdC,
        int activeCoreMhz,
        int activeMemMhz,
        ref int consecutiveHotTicks)
    {
        if (activeCoreMhz == 0 && activeMemMhz == 0)
        {
            consecutiveHotTicks = 0;
            return false;
        }

        if (!activeDgpuTempC.HasValue || activeDgpuTempC.Value < Math.Clamp(thresholdC, 85, 92))
        {
            consecutiveHotTicks = 0;
            return false;
        }

        consecutiveHotTicks++;
        if (consecutiveHotTicks >= 2)
        {
            consecutiveHotTicks = 0;
            return true;
        }
        return false;
    }

    internal void ReloadFromDisk()
    {
        lock (_gate)
        {
            try
            {
                string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(ConfigPath, static s => !string.IsNullOrWhiteSpace(s));
                if (json is not null)
                    _profiles = JsonSerializer.Deserialize<List<AppProfile>>(json) ?? [];
                else
                    _profiles = [];
            }
            catch
            {
                _profiles = [];
            }
        }
        SyncTimerState();
    }

    private void SaveToDisk()
    {
        try
        {
            List<AppProfile> copy;
            lock (_gate)
                copy = _profiles.ToList();
            AtomicFileWriter.WriteAllTextAtomic(ConfigPath, JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void SyncTimerState()
    {
        if (_disposed) return;
        bool needTimer;
        lock (_gate)
            needTimer = !SafeModeService.IsShiftSafeStartup
                && (_profiles.Any(p => p.Enabled)
                    || _activeProfileExe is not null
                    || (HardwareCapabilities.Current.HasDiscreteNvidiaGpu && HardwareSettings.GpuOcThermalResetEnabled));

        if (needTimer && !_timer.Enabled) _timer.Start();
        else if (!needTimer && _timer.Enabled) _timer.Stop();
    }

    private const uint Th32csSnapProcess = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static List<string> EnumerateRunningProcessNamesFast()
    {
        var list = new List<string>(96);
        IntPtr snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            return list;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (!string.IsNullOrEmpty(entry.szExeFile))
                        list.Add(entry.szExeFile);
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return list;
    }

    internal void DisableAllProfiles()
    {
        lock (_gate)
        {
            foreach (var p in _profiles)
                p.Enabled = false;
        }
        if (_activeProfileExe is not null)
            RestoreSavedBaseline();
        SaveToDisk();
        SyncTimerState();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession() || BenchmarkGuard.IsActive) return;

        if ((GpuOverclockController.PendingOcResetOnWake || GpuOverclockController.PendingClockLimitResetOnWake)
            && GpuController.HasDiscreteGpu()
            && GpuController.IsDgpuEnabled()
            && !GpuController.IsDgpuCurrentlySleeping())
        {
            _ = Task.Run(() =>
            {
                lock (_gpuOcGate)
                    _ = GpuOverclockController.FlushPendingOcResetIfAwake();
            });
        }

        List<AppProfile> snapshot;
        bool needProcessScan;
        lock (_gate)
        {
            snapshot = _profiles.ToList();
            needProcessScan = _profiles.Any(p => p.Enabled) || _activeProfileExe is not null;
        }

        if (needProcessScan)
        {
            var running = EnumerateRunningProcessNamesFast();

            var matched = FindMatchingProfile(snapshot, running);
            if (matched is not null)
            {
                _profileLostSinceUtc = null;
                string key = NormalizeProcessName(matched.ExeName);
                if (!string.Equals(_activeProfileExe, key, StringComparison.OrdinalIgnoreCase))
                    ActivateProfile(matched, key);
            }
            else if (_activeProfileExe is not null)
            {
                if (ShouldReleaseHeldProfile(DateTime.UtcNow, ref _profileLostSinceUtc, HardwareSettings.AppProfileHoldSeconds))
                {
                    _consecutiveHotOcTicks = 0;
        if (_activeProfileExe is null)
            _pausedByFnPForExe = null;
                    RestoreSavedBaseline();
                }
            }
            else
            {
                _profileLostSinceUtc = null;
            }
        }

        if (HardwareSettings.GpuOcThermalResetEnabled
            && (GpuOverclockController.LastKnownCoreMhz != 0 || GpuOverclockController.LastKnownMemMhz != 0)
            && GpuController.HasDiscreteGpu()
            && GpuController.IsDgpuEnabled()
            && !GpuController.IsDgpuCurrentlySleeping()
            && GpuController.GetDgpuPowerState() == GpuController.DgpuPowerState.Active)
        {
            int? gpuTemp = DiagnosticsService.CaptureHoverTelemetrySnapshot().DgpuTempC;
            if (EvaluateThermalOcReset(
                gpuTemp,
                HardwareSettings.GpuOcThermalResetTempC,
                GpuOverclockController.LastKnownCoreMhz,
                GpuOverclockController.LastKnownMemMhz,
                ref _consecutiveHotOcTicks))
            {
                _ = ApplyGpuOcInBackgroundAsync(0, 0);
                _notify(L.T(
                    $"⚠ Перегрев dGPU ({gpuTemp}°C): разгон автоматически сброшен в 0 / 0 МГц.",
                    $"⚠ dGPU overheat ({gpuTemp}°C): clock offsets reset to 0 / 0 MHz.",
                    $"⚠ 独立显卡过热 ({gpuTemp}°C)：已自动将超频重置为 0 / 0 MHz。"));
            }
        }
    }

    internal static bool ShouldApplyGpuOc(bool hasDiscreteGpu, bool dgpuEnabled, int? gpuCoreMhz, int? gpuMemMhz)
        => hasDiscreteGpu && dgpuEnabled && (gpuCoreMhz.HasValue || gpuMemMhz.HasValue);

    internal static (int CoreMhz, int MemMhz) ClampProfileGpuOcTarget(
        int? gpuCoreMhz,
        int? gpuMemMhz,
        string? gpuName,
        bool? extendedOverride = null)
    {
        int maxCore = GpuOverclockController.GetEffectiveMaxCoreMhz(gpuName, extendedOverride);
        int maxMem = GpuOverclockController.GetEffectiveMaxMemMhz(gpuName, extendedOverride);
        return (Math.Clamp(gpuCoreMhz ?? 0, 0, maxCore), Math.Clamp(gpuMemMhz ?? 0, 0, maxMem));
    }

    private Task ApplyGpuOcInBackgroundAsync(int coreMhz, int memMhz)
    {
        return Task.Run(() =>
        {
            lock (_gpuOcGate)
            {
                try
                {
                    bool ok = PrivilegedHardware.TryRunGpuOcTaskSync(coreMhz, memMhz, Elevation.Never);
                    if (!ok && ExtendedTools.IsAdmin())
                        ok = GpuOverclockController.TrySetOffsetsDirect(coreMhz, memMhz, out _);
                    if (ok)
                    {
                        GpuOverclockController.ClearPendingOcResetOnWake();
                        GpuOverclockController.UpdateCachedOffsets(coreMhz, memMhz);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error($"AppProfileService GPU OC ({coreMhz}/{memMhz}) failed", ex);
                }
            }
        });
    }

    internal static EffectiveAppSettings ResolveEffectiveSettings(
        AppProfile app,
        SystemProfileService.SystemProfile? baseProfile,
        HardwareProfile hw)
    {
        ProfilePowerMode powerMode = !hw.HasHonorWmi
            ? ProfilePowerMode.Unchanged
            : app.PowerMode != ProfilePowerMode.Unchanged
                ? app.PowerMode
                : app.EnableHunterOnAc
                    ? ProfilePowerMode.Hunter
                    : baseProfile?.PowerMode ?? ProfilePowerMode.Unchanged;

        GpuController.CpuTurboMode? turboMode = app.TurboMode ?? baseProfile?.CpuTurboMode;
        int maxFreqMhz = app.TurboMode.HasValue ? 0 : (baseProfile?.CpuMaxFreqMhz ?? 0);
        int eppPercent = app.TurboMode.HasValue ? -1 : (baseProfile?.CpuEppPercent ?? -1);
        int maxThrottlePct = app.TurboMode.HasValue ? 100 : (baseProfile?.CpuMaxThrottlePercent ?? 100);

        GpuController.IntegratedGpuPowerMode? igpuMode = hw.IgpuVendor == IntegratedGpuVendor.Unknown
            ? null
            : (app.IgpuMode ?? baseProfile?.IgpuMode);

        int refreshHz = !hw.HasMultipleRefreshRates
            ? 0
            : (app.RefreshRateHz != 0 ? app.RefreshRateHz : (baseProfile?.RefreshRateHz ?? 0));

        ExtendedTools.DisplayColorPreset? color = app.ColorPreset ?? baseProfile?.ColorPreset;

        int clockCap = 0;
        if (hw.HasDiscreteNvidiaGpu)
        {
            if (app.GpuClockLimitMhz.HasValue)
                clockCap = app.GpuClockLimitMhz.Value > 0 ? GpuOverclockController.ClampGpuClockLimitMhz(app.GpuClockLimitMhz.Value) : 0;
            else if (baseProfile is { ApplyGpuOc: true, GpuClockLimitMhz: > 0 })
                clockCap = GpuOverclockController.ClampGpuClockLimitMhz(baseProfile.GpuClockLimitMhz);
        }

        int? gpuCore = null;
        int? gpuMem = null;
        int? fpsCap = null;
        if (hw.HasDiscreteNvidiaGpu)
        {
            gpuMem = app.GpuMemMhz ?? (baseProfile is { ApplyGpuOc: true } ? baseProfile.GpuMemOffsetMhz : null);
            gpuCore = clockCap > 0
                ? (gpuMem.HasValue || app.GpuCoreMhz.HasValue ? 0 : null)
                : (app.GpuCoreMhz ?? (baseProfile is { ApplyGpuOc: true } ? baseProfile.GpuCoreOffsetMhz : null));
            fpsCap = app.GpuFpsCap ?? (baseProfile is { ApplyGpuOc: true, GpuFpsCap: > 0 } ? baseProfile.GpuFpsCap : null);
        }

        return new EffectiveAppSettings(
            PowerMode: powerMode,
            TurboMode: turboMode,
            CpuMaxFreqMhz: maxFreqMhz,
            CpuEppPercent: eppPercent,
            CpuMaxThrottlePercent: maxThrottlePct,
            IgpuMode: igpuMode,
            RefreshRateHz: refreshHz,
            ColorPreset: color,
            ShadowBoost: app.ShadowBoost,
            GpuCoreMhz: gpuCore,
            GpuMemMhz: gpuMem,
            GpuClockLimitMhz: clockCap,
            GpuFpsCap: fpsCap);
    }

    private void ActivateProfile(AppProfile profile, string key)
    {
        var hw = HardwareCapabilities.Current;
        var baseProfile = profile.BaseSystemProfileSlot is int slot && slot >= 0
            ? _systemProfiles?.GetProfileSlotSnapshot(slot)
            : null;
        var eff = ResolveEffectiveSettings(profile, baseProfile, hw);

        if (_activeProfileExe is null)
        {
            _savedBiosMode = hw.HasHonorWmi ? BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes) : null;
            _appliedBiosMode = false;
            _savedTurboMode = GpuController.TurboBoostMode;
            _appliedTurbo = false;
            _savedIgpuMode = GpuController.IgpuPowerMode;
            _appliedIgpu = false;
            _savedRefreshRateHz = hw.HasMultipleRefreshRates ? GpuController.GetCurrentRefreshRate() : 0;
            _appliedRefresh = false;
            _savedColorPreset = ExtendedTools.DisplayColorManager.CurrentPreset;
            _savedCustomColorProfile = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
            _appliedColor = false;
            _savedShadowBoost = DisplayShadowBoostController.CurrentLevel;
            _appliedShadow = false;
            _savedGpuCoreMhz = GpuOverclockController.LastKnownCoreMhz;
            _savedGpuMemMhz = GpuOverclockController.LastKnownMemMhz;
            _savedGpuOcApplied = false;
            _savedGpuClockLimitMhz = GpuOverclockController.LastKnownClockLimitMhz;
            _savedGpuClockLimitApplied = false;
            _savedGpuFpsCap = null;
            _savedGpuFpsCapApplied = false;
        }
        else
        {
            // При прямом переходе А -> Б откатываем параметры А, которые профиль Б оставил "Не менять".
            RestoreSupersededOverridesOnSwitch(eff, hw);
        }

        _activeProfileExe = key;
        var appliedParts = new List<string>();
        if (baseProfile is not null)
            appliedParts.Add(baseProfile.Name);

        if (hw.HasHonorWmi
            && eff.PowerMode != ProfilePowerMode.Unchanged
            && (eff.PowerMode == ProfilePowerMode.Smart || PerformanceModePolicy.CanEnable(out _)))
        {
            HonorBiosPowerMode targetBios = SystemProfileService.ResolveTargetBiosMode(eff.PowerMode, hw);
            if (BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes) != targetBios)
            {
                _appliedBiosMode = true;
                byte raw = BiosPowerModeController.ToRawCode(targetBios, hw.SupportsHonorWinModes);
                appliedParts.Add(BiosPowerModeController.GetShortLabel(targetBios));
                _ = ApplyBiosModePrivilegedAsync(raw, hw.SupportsHonorWinModes);
            }
        }

        if (eff.TurboMode.HasValue)
        {
            _appliedTurbo = true;
            uint maxFreq = (uint)Math.Max(0, eff.CpuMaxFreqMhz);
            uint epp = eff.CpuEppPercent >= 0 ? (uint)Math.Clamp(eff.CpuEppPercent, 0, 100) : 50u;
            uint throttle = eff.CpuMaxThrottlePercent is > 0 and <= 100 ? (uint)eff.CpuMaxThrottlePercent : 100u;
            GpuController.ApplyTemporaryCpuProfile(eff.TurboMode.Value, maxFreq, epp, throttle);
            appliedParts.Add($"Turbo: {GpuController.GetTurboBoostModeShortLabel(eff.TurboMode.Value)}");
        }

        if (eff.IgpuMode.HasValue)
        {
            _appliedIgpu = true;
            GpuController.ApplyIntegratedGpuPowerMode(eff.IgpuMode.Value, persist: false);
            appliedParts.Add($"iGPU: {GpuController.GetIgpuModeLabel(eff.IgpuMode.Value)}");
        }

        if (eff.RefreshRateHz != 0)
        {
            _appliedRefresh = true;
            _appliedRefreshManualSerial = Interlocked.Read(ref _manualRefreshChangeSerial);
            int hz = eff.RefreshRateHz switch
            {
                -1 => GpuController.SetDisplayRefreshRate(false),
                -2 => GpuController.SetDisplayRefreshRate(true),
                > 0 => GpuController.SetDisplayRefreshRateExact(eff.RefreshRateHz),
                _ => 0
            };
            _appliedRefreshTargetHz = hz;
            if (hz > 0)
                appliedParts.Add($"{hz} Hz");
        }

        if (eff.ColorPreset.HasValue && ExtendedTools.DisplayColorManager.SupportsBuiltInPresets())
        {
            _appliedColor = true;
            ExtendedTools.DisplayColorManager.Apply(eff.ColorPreset.Value, silent: true);
            appliedParts.Add(eff.ColorPreset.Value.ToString());
        }

        if (eff.ShadowBoost.HasValue && eff.ShadowBoost.Value != DisplayShadowBoostController.CurrentLevel)
        {
            if (DisplayShadowBoostController.Apply(eff.ShadowBoost.Value, notify: null))
            {
                _appliedShadow = true;
                appliedParts.Add(L.T($"Тени: {eff.ShadowBoost.Value}", $"Shadow: {eff.ShadowBoost.Value}", $"暗部：{eff.ShadowBoost.Value}"));
            }
        }

        bool dgpuReady = hw.HasDiscreteNvidiaGpu && GpuController.IsDgpuEnabled();
        if (dgpuReady)
        {
            if (eff.GpuClockLimitMhz > 0)
            {
                _savedGpuClockLimitApplied = true;
                int targetLimit = eff.GpuClockLimitMhz;
                appliedParts.Add($"dGPU ≤{targetLimit} MHz");
                _ = Task.Run(() =>
                {
                    lock (_gpuOcGate)
                    {
                        bool limOk = PrivilegedHardware.TryRunGpuClockLimitTaskSync(targetLimit, Elevation.Never);
                        if (!limOk && ExtendedTools.IsAdmin())
                            limOk = GpuOverclockController.TrySetGpuClockLimitDirect(targetLimit, out _);
                        if (limOk)
                            GpuOverclockController.UpdateCachedClockLimit(targetLimit);
                    }
                });
            }

            if (ShouldApplyGpuOc(hw.HasDiscreteNvidiaGpu, dgpuEnabled: true, eff.GpuCoreMhz, eff.GpuMemMhz))
            {
                var (c, m) = ClampProfileGpuOcTarget(eff.GpuCoreMhz, eff.GpuMemMhz, GpuOverclockController.GetEffectiveGpuName());
                if (eff.GpuClockLimitMhz > 0)
                    c = 0;
                _savedGpuOcApplied = true;
                appliedParts.Add($"dGPU +{c}/+{m}");
                _ = ApplyGpuOcInBackgroundAsync(c, m);
            }

            if (eff.GpuFpsCap.HasValue && !GpuController.IsDgpuCurrentlySleeping())
            {
                if (!_savedGpuFpsCapApplied)
                {
                    _savedGpuFpsCap = GpuOverclockController.TryGetGlobalFpsCap(out uint prevCap) ? prevCap : GpuOverclockController.LastKnownFpsCap;
                    _savedGpuFpsCapApplied = true;
                }
                uint targetFps = (uint)Math.Max(0, eff.GpuFpsCap.Value);
                if (GpuOverclockController.TrySetGlobalFpsCap(targetFps, out _))
                    appliedParts.Add(targetFps == 0 ? "FPS: ∞" : $"≤{targetFps} FPS");
            }
        }

        string details = appliedParts.Count > 0 ? $" ({string.Join(", ", appliedParts)})" : "";
        _notify(L.T(
            $"Автопрофиль активен: {profile.ExeName}{details}",
            $"App profile active: {profile.ExeName}{details}",
            $"应用配置已激活：{profile.ExeName}{details}"));
    }

    private async Task ApplyBiosModePrivilegedAsync(byte rawCode, bool supportsWinModes)
    {
        try
        {
            bool ok = await PrivilegedHardware.TryRunBiosPowerModeTaskAsync(rawCode, Elevation.Never);
            if (!ok && ExtendedTools.IsAdmin())
                ok = BiosPowerModeController.TrySetRawMode(rawCode);
            if (ok)
            {
                BiosPowerModeController.SyncStateFromRawCode(rawCode, supportsWinModes);
                _updateTrayIcon();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"AppProfileService BIOS raw mode ({rawCode}) failed", ex);
        }
    }

    private void RestoreSavedColorState()
    {
        string? custom = _savedCustomColorProfile;
        var preset = _savedColorPreset;
        _appliedColor = false;
        _savedCustomColorProfile = null;
        _savedColorPreset = null;
        if (!string.IsNullOrWhiteSpace(custom))
            ExtendedTools.DisplayColorManager.ApplyCustomProfile(custom, isEmbedded: false, silent: true);
        else if (preset.HasValue)
            ExtendedTools.DisplayColorManager.Apply(preset.Value, silent: true);
    }

    private void RestoreSupersededOverridesOnSwitch(EffectiveAppSettings nextEff, HardwareProfile hw)
    {
        if (_appliedShadow && !nextEff.ShadowBoost.HasValue)
        {
            _appliedShadow = false;
            DisplayShadowBoostController.Apply(_savedShadowBoost, notify: null);
        }
        if (_appliedColor && !nextEff.ColorPreset.HasValue)
            RestoreSavedColorState();
        if (_appliedRefresh && nextEff.RefreshRateHz == 0)
        {
            bool shouldRestore = ShouldRestoreRefreshRateAfterProfile(
                _appliedRefresh,
                _savedRefreshRateHz,
                _appliedRefreshTargetHz,
                GpuController.GetCurrentRefreshRate(),
                _appliedRefreshManualSerial,
                Interlocked.Read(ref _manualRefreshChangeSerial));
            int hz = _savedRefreshRateHz;
            _appliedRefresh = false;
            _appliedRefreshTargetHz = 0;
            if (shouldRestore)
                GpuController.SetDisplayRefreshRateExact(hz);
        }
        if (_appliedIgpu && !nextEff.IgpuMode.HasValue && _savedIgpuMode.HasValue)
        {
            var igpu = _savedIgpuMode.Value;
            _appliedIgpu = false;
            GpuController.ApplyIntegratedGpuPowerMode(igpu, persist: false);
        }
        if (_appliedTurbo && !nextEff.TurboMode.HasValue)
        {
            _appliedTurbo = false;
            GpuController.ApplyTurboBoostPolicy();
            GpuController.ResetBaselineProcessorPowerSettings();
        }
        if (_appliedBiosMode && nextEff.PowerMode == ProfilePowerMode.Unchanged && _savedBiosMode.HasValue && hw.HasHonorWmi)
        {
            var bios = _savedBiosMode.Value;
            _appliedBiosMode = false;
            if (BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes) != bios)
            {
                byte raw = BiosPowerModeController.ToRawCode(bios, hw.SupportsHonorWinModes);
                _ = ApplyBiosModePrivilegedAsync(raw, hw.SupportsHonorWinModes);
            }
        }

        bool nextDgpuReady = hw.HasDiscreteNvidiaGpu && GpuController.IsDgpuEnabled();
        if (_savedGpuClockLimitApplied && nextEff.GpuClockLimitMhz <= 0)
        {
            int lim = _savedGpuClockLimitMhz ?? 0;
            _savedGpuClockLimitApplied = false;
            _savedGpuClockLimitMhz = null;
            if (nextDgpuReady && !GpuController.IsDgpuCurrentlySleeping())
            {
                _ = Task.Run(() =>
                {
                    lock (_gpuOcGate)
                    {
                        bool ok = PrivilegedHardware.TryRunGpuClockLimitTaskSync(lim, Elevation.Never)
                            || (ExtendedTools.IsAdmin() && GpuOverclockController.TrySetGpuClockLimitDirect(lim, out _));
                        if (ok)
                            GpuOverclockController.UpdateCachedClockLimit(lim);
                    }
                });
            }
            else if (nextDgpuReady && lim == 0)
            {
                GpuOverclockController.MarkPendingClockLimitResetOnWake();
                GpuOverclockController.UpdateCachedClockLimit(0);
            }
        }

        if (_savedGpuOcApplied && !ShouldApplyGpuOc(hw.HasDiscreteNvidiaGpu, nextDgpuReady, nextEff.GpuCoreMhz, nextEff.GpuMemMhz))
        {
            int rc = _savedGpuCoreMhz ?? 0;
            int rm = _savedGpuMemMhz ?? 0;
            _savedGpuOcApplied = false;
            _savedGpuCoreMhz = null;
            _savedGpuMemMhz = null;
            if (!nextDgpuReady)
            {
                GpuOverclockController.ClearPendingOcResetOnWake();
                GpuOverclockController.UpdateCachedOffsets(0, 0);
            }
            else if (GpuController.IsDgpuCurrentlySleeping())
            {
                if (rc == 0 && rm == 0)
                {
                    GpuOverclockController.MarkPendingOcResetOnWake();
                    GpuOverclockController.UpdateCachedOffsets(0, 0);
                }
            }
            else
            {
                _ = ApplyGpuOcInBackgroundAsync(rc, rm);
            }
        }

        if (_savedGpuFpsCapApplied && !nextEff.GpuFpsCap.HasValue)
        {
            uint rf = _savedGpuFpsCap ?? 0u;
            _savedGpuFpsCapApplied = false;
            _savedGpuFpsCap = null;
            if (nextDgpuReady && !GpuController.IsDgpuCurrentlySleeping())
                GpuOverclockController.TrySetGlobalFpsCap(rf, out _);
        }
    }

    private void RestoreSavedBaseline()
    {
        string prevExe = _activeProfileExe ?? "";
        _activeProfileExe = null;
        var hw = HardwareCapabilities.Current;

        if (_appliedShadow)
        {
            _appliedShadow = false;
            DisplayShadowBoostController.Apply(_savedShadowBoost, notify: null);
        }

        int deferredSlot = _systemProfiles?.ConsumeDeferredAutoTriggerSlot() ?? -1;
        SystemProfileService.SystemProfile? targetSysProfile = deferredSlot >= 0
            ? _systemProfiles?.GetProfileSlotSnapshot(deferredSlot)
            : (_systemProfiles is { ActiveSlot: >= 0 } sp ? sp.GetProfileSlotSnapshot(sp.ActiveSlot) : null);

        if (targetSysProfile is not null)
        {
            // Откатываем те поля, которые возвращаемый системный профиль не переопределяет сам.
            if (_appliedColor && !targetSysProfile.ColorPreset.HasValue)
                RestoreSavedColorState();
            if (_appliedRefresh && targetSysProfile.RefreshRateHz == 0
                && ShouldRestoreRefreshRateAfterProfile(
                    _appliedRefresh,
                    _savedRefreshRateHz,
                    _appliedRefreshTargetHz,
                    GpuController.GetCurrentRefreshRate(),
                    _appliedRefreshManualSerial,
                    Interlocked.Read(ref _manualRefreshChangeSerial)))
                GpuController.SetDisplayRefreshRateExact(_savedRefreshRateHz);
            if (_appliedIgpu && !targetSysProfile.IgpuMode.HasValue && _savedIgpuMode.HasValue)
                GpuController.ApplyIntegratedGpuPowerMode(_savedIgpuMode.Value, persist: false);
            if (_appliedTurbo
                && !targetSysProfile.CpuTurboMode.HasValue
                && targetSysProfile.CpuMaxFreqMhz <= 0
                && targetSysProfile.CpuEppPercent < 0
                && targetSysProfile.CpuMaxThrottlePercent <= 0)
            {
                GpuController.ApplyTurboBoostPolicy();
                GpuController.ResetBaselineProcessorPowerSettings();
            }
            if (_appliedBiosMode && targetSysProfile.PowerMode == ProfilePowerMode.Unchanged && _savedBiosMode.HasValue && hw.HasHonorWmi)
            {
                var targetBios = _savedBiosMode.Value;
                if (BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes) != targetBios)
                {
                    byte raw = BiosPowerModeController.ToRawCode(targetBios, hw.SupportsHonorWinModes);
                    _ = ApplyBiosModePrivilegedAsync(raw, hw.SupportsHonorWinModes);
                }
            }

            Task cleanupTask = CleanupDgpuGameOverridesAsync();
            _savedTurboMode = null;
            _savedIgpuMode = null;
            _savedColorPreset = null;
            _savedCustomColorProfile = null;
            _savedBiosMode = null;
            _appliedTurbo = _appliedIgpu = _appliedRefresh = _appliedColor = _appliedBiosMode = false;

            _ = cleanupTask.ContinueWith(_ =>
            {
                if (_disposed)
                    return;
                if (deferredSlot >= 0)
                {
                    _systemProfiles?.ApplyProfileSlot(
                        deferredSlot,
                        L.T("после выхода из игры", "after game exit", "游戏退出后"),
                        isUnattendedAutoTrigger: true);
                }
                else
                {
                    _systemProfiles?.ReapplyActiveSlotQuiet();
                    _notify(L.T(
                        $"Автопрофиль завершён ({prevExe}): возвращён активный профиль настроек.",
                        $"App profile ended ({prevExe}): active System Profile restored.",
                        $"应用配置已结束（{prevExe}）：已恢复当前系统配置方案。"));
                }
            }, TaskScheduler.Default);
            SyncTimerState();
            return;
        }

        if (_appliedTurbo || _savedTurboMode.HasValue)
        {
            _appliedTurbo = false;
            _savedTurboMode = null;
            GpuController.ApplyTurboBoostPolicy();
            GpuController.ResetBaselineProcessorPowerSettings();
        }

        if (_appliedIgpu && _savedIgpuMode.HasValue)
        {
            var restoreIgpu = _savedIgpuMode.Value;
            _appliedIgpu = false;
            _savedIgpuMode = null;
            GpuController.ApplyIntegratedGpuPowerMode(restoreIgpu, persist: false);
        }

        if (_appliedRefresh)
        {
            bool shouldRestore = ShouldRestoreRefreshRateAfterProfile(
                _appliedRefresh,
                _savedRefreshRateHz,
                _appliedRefreshTargetHz,
                GpuController.GetCurrentRefreshRate(),
                _appliedRefreshManualSerial,
                Interlocked.Read(ref _manualRefreshChangeSerial));
            int hz = _savedRefreshRateHz;
            _appliedRefresh = false;
            _savedRefreshRateHz = 0;
            _appliedRefreshTargetHz = 0;
            if (shouldRestore)
                GpuController.SetDisplayRefreshRateExact(hz);
        }

        if (_appliedColor)
            RestoreSavedColorState();
        else
        {
            _savedColorPreset = null;
            _savedCustomColorProfile = null;
        }

        if (_appliedBiosMode && _savedBiosMode.HasValue && hw.HasHonorWmi)
        {
            var targetBios = _savedBiosMode.Value;
            _appliedBiosMode = false;
            _savedBiosMode = null;
            if (BiosPowerModeController.GetCurrentMode(hw.SupportsHonorWinModes) != targetBios)
            {
                byte raw = BiosPowerModeController.ToRawCode(targetBios, hw.SupportsHonorWinModes);
                _ = ApplyBiosModePrivilegedAsync(raw, hw.SupportsHonorWinModes);
            }
        }
        else
        {
            _appliedBiosMode = false;
            _savedBiosMode = null;
        }

        _ = CleanupDgpuGameOverridesAsync();

        _notify(L.T(
            $"Автопрофиль завершён ({prevExe}): прежние настройки восстановлены.",
            $"App profile ended ({prevExe}): previous settings restored.",
            $"应用配置已结束（{prevExe}）：已恢复原设置。"));
        SyncTimerState();
    }

    private Task CleanupDgpuGameOverridesAsync()
    {
        var tasks = new List<Task>(2);

        if (_savedGpuOcApplied)
        {
            int restoreCore = _savedGpuCoreMhz ?? 0;
            int restoreMem = _savedGpuMemMhz ?? 0;
            _savedGpuOcApplied = false;
            _savedGpuCoreMhz = null;
            _savedGpuMemMhz = null;

            if (!GpuController.IsDgpuEnabled())
            {
                GpuOverclockController.ClearPendingOcResetOnWake();
                GpuOverclockController.UpdateCachedOffsets(0, 0);
            }
            else if (GpuController.IsDgpuCurrentlySleeping())
            {
                if (restoreCore == 0 && restoreMem == 0)
                {
                    GpuOverclockController.MarkPendingOcResetOnWake();
                    GpuOverclockController.UpdateCachedOffsets(0, 0);
                }
            }
            else
            {
                tasks.Add(ApplyGpuOcInBackgroundAsync(restoreCore, restoreMem));
            }
        }
        else
        {
            _savedGpuCoreMhz = null;
            _savedGpuMemMhz = null;
        }

        if (_savedGpuClockLimitApplied)
        {
            int restoreLimit = _savedGpuClockLimitMhz ?? 0;
            _savedGpuClockLimitApplied = false;
            _savedGpuClockLimitMhz = null;
            if (!GpuController.IsDgpuEnabled())
            {
                GpuOverclockController.ClearPendingClockLimitResetOnWake();
                GpuOverclockController.UpdateCachedClockLimit(0);
            }
            else if (GpuController.IsDgpuCurrentlySleeping())
            {
                if (restoreLimit == 0)
                {
                    GpuOverclockController.MarkPendingClockLimitResetOnWake();
                    GpuOverclockController.UpdateCachedClockLimit(0);
                }
            }
            else
            {
                tasks.Add(Task.Run(() =>
                {
                    lock (_gpuOcGate)
                    {
                        bool limOk = PrivilegedHardware.TryRunGpuClockLimitTaskSync(restoreLimit, Elevation.Never);
                        if (!limOk && ExtendedTools.IsAdmin())
                            limOk = GpuOverclockController.TrySetGpuClockLimitDirect(restoreLimit, out _);
                        if (limOk)
                            GpuOverclockController.UpdateCachedClockLimit(restoreLimit);
                    }
                }));
            }
        }
        else
        {
            _savedGpuClockLimitMhz = null;
        }

        if (_savedGpuFpsCapApplied)
        {
            uint restoreFps = _savedGpuFpsCap ?? 0u;
            _savedGpuFpsCapApplied = false;
            _savedGpuFpsCap = null;
            if (GpuController.IsDgpuEnabled() && !GpuController.IsDgpuCurrentlySleeping())
                GpuOverclockController.TrySetGlobalFpsCap(restoreFps, out _);
        }
        else
        {
            _savedGpuFpsCap = null;
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    internal Form BuildManagerFormForTest() => CreateManagerDialogForm();

    internal static Form BuildProfileEditorFormForTest()
        => CreateProfileEditorDialogForm(
            "GameExample.exe",
            new AppProfile { ExeName = "GameExample.exe", GpuCoreMhz = 90, GpuMemMhz = 300 },
            forceShowGpuControls: true,
            out _);

    internal static Form BuildProfileEditorFormForHardwareTest(
        HardwareProfile hwProfile,
        IReadOnlyList<SystemProfileService.SystemProfile>? systemProfilesSnapshot = null,
        AppProfile? existing = null,
        bool forceShowGpuControls = false)
        => CreateProfileEditorDialogForm(
            existing?.ExeName ?? "GameExample.exe",
            existing,
            forceShowGpuControls: forceShowGpuControls,
            out _,
            hwOverride: hwProfile,
            systemProfilesSnapshot: systemProfilesSnapshot);

    internal void ShowDialog()
    {
        using var form = CreateManagerDialogForm();
        form.ShowDialog();
        ProcessEfficiency.TrimWorkingSet();
    }

    private Form CreateManagerDialogForm()
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Автопрофили игр и программ", "MagicTray — Game & App Auto-Profiles", "MagicTray — 游戏与应用自动配置"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false
        };
        form.Shown += (_, _) => form.Activate();
        form.ClientSize = ThemePalette.ScaleSize(form, 640, 430);
        form.MinimumSize = ThemePalette.ScaleSize(form, 500, 340);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblHint = new Label
        {
            Text = L.T(
                "При запуске выбранного .exe применяется базовый профиль настроек и ваши точечные правки (BIOS, CPU, iGPU, Гц, цвет/тени, разгон и FPS dGPU). После выхода из игры возвращается прежний профиль.",
                "When a listed .exe launches, MagicTray applies your base System Profile plus per-app overrides (BIOS, CPU, iGPU, Hz, color/shadow, dGPU OC & FPS), then restores the previous profile on exit.",
                "启动指定 .exe 时自动应用基础系统配置与单独微调（BIOS、CPU、核显、刷新率、色彩/暗部与独显设置），退出后恢复原配置。"),
            AutoSize = true,
            Tag = "muted",
            MaximumSize = new Size(ThemePalette.Scale(form, 600), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var list = new ListBox
        {
            Dock = DockStyle.Fill,
            IntegralHeight = false
        };

        void RefreshList()
        {
            list.Items.Clear();
            var sysSnap = _systemProfiles?.GetProfilesSnapshot();
            lock (_gate)
            {
                foreach (var p in _profiles)
                {
                    string st = p.Enabled ? L.T("● ВКЛ", "● ON", "● 开") : L.T("○ ВЫКЛ", "○ OFF", "○ 关");
                    var summary = new List<string>();
                    if (p.BaseSystemProfileSlot is int sIdx && sIdx >= 0)
                    {
                        string pName = sysSnap is not null && sIdx < sysSnap.Count ? sysSnap[sIdx].Name : $"#{sIdx + 1}";
                        summary.Add(L.T($"Профиль: {pName}", $"Profile: {pName}", $"方案：{pName}"));
                    }
                    ProfilePowerMode effBios = p.PowerMode != ProfilePowerMode.Unchanged
                        ? p.PowerMode
                        : (p.EnableHunterOnAc ? ProfilePowerMode.Hunter : ProfilePowerMode.Unchanged);
                    if (effBios != ProfilePowerMode.Unchanged)
                        summary.Add($"BIOS: {effBios}");
                    if (p.TurboMode.HasValue)
                        summary.Add($"CPU: {GpuController.GetTurboBoostModeShortLabel(p.TurboMode.Value)}");
                    if (p.IgpuMode.HasValue)
                        summary.Add($"iGPU: {GpuController.GetIgpuModeLabel(p.IgpuMode.Value)}");
                    if (p.RefreshRateHz != 0)
                        summary.Add(p.RefreshRateHz == -1 ? "Min Hz" : p.RefreshRateHz == -2 ? "Max Hz" : $"{p.RefreshRateHz} Hz");
                    if (p.ColorPreset.HasValue)
                        summary.Add(p.ColorPreset.Value.ToString());
                    if (p.ShadowBoost.HasValue)
                        summary.Add($"Shadow: {p.ShadowBoost.Value}");
                    if (p.GpuClockLimitMhz is > 0)
                        summary.Add($"dGPU ≤{p.GpuClockLimitMhz} MHz");
                    else if (p.GpuCoreMhz.HasValue || p.GpuMemMhz.HasValue)
                        summary.Add($"dGPU +{p.GpuCoreMhz ?? 0}/+{p.GpuMemMhz ?? 0}");
                    if (p.GpuFpsCap is > 0)
                        summary.Add($"≤{p.GpuFpsCap} FPS");
                    string tail = summary.Count > 0 ? string.Join(", ", summary) : "—";
                    list.Items.Add($"{st}  •  {p.ExeName}  |  {tail}");
                }
            }
        }
        RefreshList();

        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };

        var btnAdd = new Button { Text = L.T("+ Добавить .exe...", "+ Add .exe...", "+ 添加 .exe..."), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnEdit = new Button { Text = L.T("Изменить...", "Edit...", "编辑..."), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnToggle = new Button { Text = L.T("Вкл / Выкл", "Enable / Disable", "启用 / 禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnDelete = new Button { Text = L.T("Удалить", "Remove", "删除"), Tag = "danger", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2), DialogResult = DialogResult.OK };

        void EditSelected()
        {
            int idx = list.SelectedIndex;
            if (idx < 0) return;
            AppProfile? existing;
            lock (_gate)
                existing = idx < _profiles.Count ? _profiles[idx] : null;
            if (existing is null) return;

            if (ShowProfileEditorDialog(form, existing.ExeName, existing) is { } updated)
            {
                lock (_gate)
                {
                    if (idx < _profiles.Count)
                        _profiles[idx] = updated;
                }
                SaveToDisk();
                SyncTimerState();
                RefreshList();
                if (idx < list.Items.Count) list.SelectedIndex = idx;
            }
        }

        btnAdd.Click += (_, _) =>
        {
            if (ShowAddProfileDialog(form) is { } created)
            {
                lock (_gate) _profiles.Add(created);
                SaveToDisk();
                SyncTimerState();
                RefreshList();
            }
        };
        btnEdit.Click += (_, _) => EditSelected();
        list.DoubleClick += (_, _) => EditSelected();

        btnToggle.Click += (_, _) =>
        {
            int idx = list.SelectedIndex;
            if (idx < 0) return;
            lock (_gate)
            {
                if (idx < _profiles.Count)
                    _profiles[idx].Enabled = !_profiles[idx].Enabled;
            }
            SaveToDisk();
            SyncTimerState();
            RefreshList();
            if (idx < list.Items.Count) list.SelectedIndex = idx;
        };

        btnDelete.Click += (_, _) =>
        {
            int idx = list.SelectedIndex;
            if (idx < 0) return;
            lock (_gate)
            {
                if (idx < _profiles.Count)
                    _profiles.RemoveAt(idx);
            }
            SaveToDisk();
            SyncTimerState();
            RefreshList();
        };

        var guardPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 2)
        };
        guardPanel.Controls.Add(new Label
        {
            Text = L.T("Удержание (сек):", "Alt+Tab hold (s):", "切出保持 (秒)："),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 4, 0)
        });
        var numHold = new NumericUpDown
        {
            Minimum = 30,
            Maximum = 120,
            Increment = 15,
            Value = HardwareSettings.AppProfileHoldSeconds,
            Width = ThemePalette.Scale(form, 58),
            Margin = ThemePalette.ScalePadding(form, 0, 1, 10, 0)
        };
        numHold.ValueChanged += (_, _) => HardwareSettings.AppProfileHoldSeconds = (int)numHold.Value;

        bool showGpuGuard = HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        var cbThermalReset = new CheckBox
        {
            Text = L.T("Авар. сброс OC dGPU при °C:", "Thermal OC reset at °C:", "过热重置超频 (°C)："),
            Checked = HardwareSettings.GpuOcThermalResetEnabled,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Visible = showGpuGuard,
            Margin = ThemePalette.ScalePadding(form, 0, 3, 4, 0)
        };
        var numThermalC = new NumericUpDown
        {
            Minimum = 85,
            Maximum = 92,
            Value = HardwareSettings.GpuOcThermalResetTempC,
            Enabled = cbThermalReset.Checked,
            Visible = showGpuGuard,
            Width = ThemePalette.Scale(form, 52)
        };
        cbThermalReset.CheckedChanged += (_, _) =>
        {
            HardwareSettings.GpuOcThermalResetEnabled = cbThermalReset.Checked;
            numThermalC.Enabled = cbThermalReset.Checked;
            SyncTimerState();
        };
        numThermalC.ValueChanged += (_, _) => HardwareSettings.GpuOcThermalResetTempC = (int)numThermalC.Value;
        guardPanel.Controls.AddRange([numHold, cbThermalReset, numThermalC]);

        btnPanel.Controls.AddRange([btnAdd, btnEdit, btnToggle, btnDelete, btnClose]);
        root.Controls.Add(lblHint, 0, 0);
        root.Controls.Add(list, 0, 1);
        root.Controls.Add(guardPanel, 0, 2);
        root.Controls.Add(btnPanel, 0, 3);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.Resize += (_, _) => lblHint.MaximumSize = new Size(Math.Max(ThemePalette.Scale(form, 260), root.ClientSize.Width - ThemePalette.Scale(form, 8)), 0);
        return form;
    }

    private AppProfile? ShowAddProfileDialog(IWin32Window owner)
    {
        using var ofd = new OpenFileDialog
        {
            Title = L.T("Выберите .exe игры или программы", "Select game or app .exe", "选择游戏或应用 .exe"),
            Filter = "EXE (*.exe)|*.exe"
        };
        if ((ThemePalette.ResolveSafeOwner(owner) is { } safeOwner ? ofd.ShowDialog(safeOwner) : ofd.ShowDialog()) != DialogResult.OK)
            return null;

        string exeName = Path.GetFileName(ofd.FileName);
        return ShowProfileEditorDialog(owner, exeName, existing: null);
    }

    private AppProfile? ShowProfileEditorDialog(IWin32Window? owner, string exeName, AppProfile? existing)
    {
        using var dlg = CreateProfileEditorDialogForm(
            exeName,
            existing,
            forceShowGpuControls: false,
            out var buildResult,
            systemProfilesSnapshot: _systemProfiles?.GetProfilesSnapshot());
        var safeOwner = ThemePalette.ResolveSafeOwner(owner);
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed)
        {
            dlg.TopMost = ownerForm.TopMost;
            dlg.StartPosition = FormStartPosition.CenterParent;
        }
        dlg.Shown += (_, _) =>
        {
            dlg.Activate();
            dlg.BringToFront();
        };
        var dialogRes = ThemePalette.ShowDialogSafe(dlg, safeOwner);
        return dialogRes == DialogResult.OK ? buildResult() : null;
    }

    private static Form CreateProfileEditorDialogForm(
        string exeName,
        AppProfile? existing,
        bool forceShowGpuControls,
        out Func<AppProfile> buildResult,
        HardwareProfile? hwOverride = null,
        IReadOnlyList<SystemProfileService.SystemProfile>? systemProfilesSnapshot = null)
    {
        var hw = hwOverride ?? HardwareCapabilities.Current;
        var dlg = new Form
        {
            Text = L.T($"Профиль для {exeName}", $"Profile for {exeName}", $"{exeName} 的配置"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        dlg.Padding = ThemePalette.ScalePadding(dlg, 12);

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0)
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(dlg, 0, 0, 0, 10),
            Margin = new Padding(0)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int comboW = ThemePalette.Scale(dlg, 250);
        int rowIdx = 0;
        var badgeTip = new ToolTip { AutoPopDelay = 12000, InitialDelay = 250, ShowAlways = true };
        dlg.Disposed += (_, _) => badgeTip.Dispose();

        void AddGridRow(string labelText, Control ctrl, bool requiresAdmin = false)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var lbl = new Label
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = ThemePalette.ScalePadding(dlg, 0, 4, 10, 2)
            };
            if (requiresAdmin && AdminBadgePainter.CreateShieldAIndicator(dlg, badgeTip) is { } badge)
            {
                lbl.Margin = ThemePalette.ScalePadding(dlg, 0, 2, 2, 2);
                badge.Margin = ThemePalette.ScalePadding(dlg, 2, 3, 6, 2);
                var wrap = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(0)
                };
                wrap.Controls.Add(lbl);
                wrap.Controls.Add(badge);
                grid.Controls.Add(wrap, 0, rowIdx);
            }
            else
            {
                grid.Controls.Add(lbl, 0, rowIdx);
            }
            ctrl.Anchor = AnchorStyles.Left;
            ctrl.Margin = ThemePalette.ScalePadding(dlg, 0, 2, 0, 2);
            grid.Controls.Add(ctrl, 1, rowIdx);
            rowIdx++;
        }

        // 1. Базовый профиль настроек (Вариант Б)
        var sysSlots = systemProfilesSnapshot ?? SystemProfileService.CreateHardwareDefaults(hw);
        var cmbBaseProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbBaseProfile" };
        cmbBaseProfile.Items.Add(L.T("Не менять (ручная настройка ниже)", "None (use overrides below)", "不切换（仅下方单独覆盖）"));
        int selBaseIdx = 0;
        for (int i = 0; i < sysSlots.Count; i++)
        {
            var sp = sysSlots[i];
            cmbBaseProfile.Items.Add($"{sp.SlotIndex + 1}. {sp.Name}");
            if (existing?.BaseSystemProfileSlot == sp.SlotIndex)
                selBaseIdx = i + 1;
        }
        cmbBaseProfile.Width = ThemePalette.MeasureComboWidth(cmbBaseProfile, dlg, comboW);
        cmbBaseProfile.SelectedIndex = selBaseIdx;
        AddGridRow(L.T("Базовый профиль:", "Base System Profile:", "基础系统方案："), cmbBaseProfile);

        // 2. Режим BIOS (только при наличии HONOR WMI)
        bool showBios = hw.HasHonorWmi || forceShowGpuControls;
        var biosChoices = new List<(ProfilePowerMode Mode, string Label)>
        {
            (ProfilePowerMode.Unchanged, L.T("Не менять", "Do not change", "不更改"))
        };
        if (hw.SupportsHonorWinModes)
        {
            foreach (var m in BiosPowerModeController.FiveModeOrder)
            {
                ProfilePowerMode mapped = m switch
                {
                    HonorBiosPowerMode.Smart => ProfilePowerMode.Smart,
                    HonorBiosPowerMode.Performance => ProfilePowerMode.Performance,
                    HonorBiosPowerMode.SilentPerformance => ProfilePowerMode.SilentPerformance,
                    HonorBiosPowerMode.Hunter => ProfilePowerMode.Hunter,
                    HonorBiosPowerMode.UltimateHunter => ProfilePowerMode.UltimateHunter,
                    _ => ProfilePowerMode.Smart
                };
                biosChoices.Add((mapped, BiosPowerModeController.GetDisplayName(m)));
            }
        }
        else
        {
            biosChoices.Add((ProfilePowerMode.Smart, L.T("Умный", "Smart", "智能")));
            biosChoices.Add((ProfilePowerMode.Performance, L.T("Производительный", "Performance", "高性能")));
            if (hw.SupportsHunterMode || forceShowGpuControls)
                biosChoices.Add((ProfilePowerMode.Hunter, L.T("HUNTER (только от сети)", "HUNTER (AC only)", "HUNTER（仅插电）")));
        }

        var cmbPowerMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbPowerMode" };
        foreach (var ch in biosChoices)
            cmbPowerMode.Items.Add(ch.Label);
        ProfilePowerMode existingPower = existing is null
            ? ProfilePowerMode.Unchanged
            : (existing.PowerMode != ProfilePowerMode.Unchanged
                ? existing.PowerMode
                : (existing.EnableHunterOnAc ? ProfilePowerMode.Hunter : ProfilePowerMode.Unchanged));
        int selPowerIdx = biosChoices.FindIndex(c => c.Mode == existingPower);
        cmbPowerMode.Width = ThemePalette.MeasureComboWidth(cmbPowerMode, dlg, comboW);
        cmbPowerMode.SelectedIndex = selPowerIdx >= 0 ? selPowerIdx : 0;
        if (showBios)
            AddGridRow(L.T("Режим BIOS (от сети):", "BIOS power mode (AC):", "BIOS 性能模式（插电）："), cmbPowerMode, requiresAdmin: true);

        // 3. CPU Turbo Boost
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbTurbo" };
        cmbTurbo.Items.AddRange([
            L.T("Не менять", "Do not change", "不更改"),
            L.T($"Игровой (≤{GpuController.CurrentGamingCapGhzLabel} ГГц, без фризов)", $"Gaming (≤{GpuController.CurrentGamingCapGhzLabel} GHz, stutter-free)", $"游戏限频 (≤{GpuController.CurrentGamingCapGhzLabel} GHz)"),
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T("Мягкий буст (Efficient)", "Efficient", "高效节能"),
            L.T("Отключён полностью", "Disabled", "完全关闭")
        ]);
        cmbTurbo.Width = ThemePalette.MeasureComboWidth(cmbTurbo, dlg, comboW);
        cmbTurbo.SelectedIndex = existing is null
            ? 0
            : existing.TurboMode switch
            {
                GpuController.CpuTurboMode.GamingCap => 1,
                GpuController.CpuTurboMode.Enabled => 2,
                GpuController.CpuTurboMode.Efficient => 3,
                GpuController.CpuTurboMode.Disabled => 4,
                null => 0,
                _ => 0
            };
        AddGridRow(L.T("CPU Turbo Boost:", "CPU Turbo Boost:", "CPU 睿频模式："), cmbTurbo);

        // 4. Встроенная графика (iGPU)
        bool showIgpu = hw.IgpuVendor != IntegratedGpuVendor.Unknown || forceShowGpuControls;
        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbIgpu" };
        cmbIgpu.Items.AddRange([
            L.T("Не менять", "Do not change", "不更改"),
            GpuController.GetIgpuModeLabel(GpuController.IntegratedGpuPowerMode.MaxPerformance),
            GpuController.GetIgpuModeLabel(GpuController.IntegratedGpuPowerMode.Balanced),
            GpuController.GetIgpuModeLabel(GpuController.IntegratedGpuPowerMode.MaxBattery)
        ]);
        cmbIgpu.Width = ThemePalette.MeasureComboWidth(cmbIgpu, dlg, comboW);
        cmbIgpu.SelectedIndex = existing?.IgpuMode switch
        {
            GpuController.IntegratedGpuPowerMode.MaxPerformance => 1,
            GpuController.IntegratedGpuPowerMode.Balanced => 2,
            GpuController.IntegratedGpuPowerMode.MaxBattery => 3,
            _ => 0
        };
        if (showIgpu)
        {
            string igpuLbl = hw.IgpuVendor == IntegratedGpuVendor.Amd
                ? L.T("Встройка AMD Radeon:", "AMD Radeon (iGPU):", "AMD 核显模式：")
                : L.T("Встроенная iGPU:", "Integrated iGPU:", "核显模式：");
            AddGridRow(igpuLbl, cmbIgpu);
        }

        // 5. Частота экрана (Гц) — скрывается при одном поддерживаемом значении
        var supportedRates = hwOverride is null ? GpuController.GetSupportedRefreshRates() : [];
        bool showRefresh = supportedRates.Count > 1 || hw.HasMultipleRefreshRates || forceShowGpuControls;
        var refreshChoices = new List<(int Hz, string Label)>
        {
            (0, L.T("Не менять", "Do not change", "不更改")),
            (-1, L.T("Минимальная", "Minimum", "最低刷新率")),
            (-2, L.T("Максимальная", "Maximum", "最高刷新率"))
        };
        foreach (int hz in supportedRates)
            refreshChoices.Add((hz, $"{hz} {L.T("Гц", "Hz", "Hz")}"));
        if (existing is { RefreshRateHz: > 0 } && refreshChoices.All(c => c.Hz != existing.RefreshRateHz))
            refreshChoices.Add((existing.RefreshRateHz, $"{existing.RefreshRateHz} {L.T("Гц", "Hz", "Hz")}"));

        var cmbRefresh = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbRefresh" };
        foreach (var rc in refreshChoices)
            cmbRefresh.Items.Add(rc.Label);
        int selRefresh = existing is null ? 0 : refreshChoices.FindIndex(c => c.Hz == existing.RefreshRateHz);
        cmbRefresh.Width = ThemePalette.MeasureComboWidth(cmbRefresh, dlg, comboW);
        cmbRefresh.SelectedIndex = selRefresh >= 0 ? selRefresh : 0;
        if (showRefresh)
            AddGridRow(L.T("Частота экрана (Гц):", "Refresh rate (Hz):", "屏幕刷新率 (Hz)："), cmbRefresh);

        // 6. Цветовой профиль экрана (только если поддерживаются пресеты)
        bool showColor = hwOverride is not null
            ? (hw.IsHonorOrHuaweiDevice || forceShowGpuControls)
            : (ExtendedTools.DisplayColorManager.SupportsBuiltInPresets() || forceShowGpuControls);
        var cmbColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbColor" };
        cmbColor.Items.AddRange([L.T("Не менять", "Do not change", "不更改"), "Native", "sRGB", "DCI-P3"]);
        cmbColor.Width = ThemePalette.MeasureComboWidth(cmbColor, dlg, comboW);
        cmbColor.SelectedIndex = existing?.ColorPreset switch
        {
            ExtendedTools.DisplayColorPreset.Native => 1,
            ExtendedTools.DisplayColorPreset.Srgb => 2,
            ExtendedTools.DisplayColorPreset.DciP3 => 3,
            _ => 0
        };
        if (showColor)
            AddGridRow(L.T("Цветовой профиль:", "Color profile:", "屏幕色彩配置："), cmbColor);

        // 7. Тени в шутерах (универсально для Intel / AMD)
        var cmbShadow = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbShadow" };
        cmbShadow.Items.AddRange([
            L.T("Не менять", "Do not change", "不更改"),
            L.T("Выкл", "Off", "关"),
            L.T("Мягко", "Soft", "柔和"),
            L.T("Сильно", "Strong", "强力")
        ]);
        cmbShadow.Width = ThemePalette.MeasureComboWidth(cmbShadow, dlg, comboW);
        cmbShadow.SelectedIndex = existing?.ShadowBoost switch
        {
            ShadowBoostLevel.Off => 1,
            ShadowBoostLevel.Soft => 2,
            ShadowBoostLevel.Strong => 3,
            _ => 0
        };
        AddGridRow(L.T("Тени (шутеры):", "Shadow boost:", "暗部提亮："), cmbShadow);

        flow.Controls.Add(grid);

        bool hasNvidia = forceShowGpuControls || hw.HasDiscreteNvidiaGpu;
        var cbGpuOc = new CheckBox
        {
            Name = "cbGpuOc",
            Text = L.T("Переопределить разгон / потолок / FPS NVIDIA dGPU", "Override NVIDIA dGPU OC / clock cap / FPS", "覆盖 NVIDIA 独显超频 / 锁频 / FPS 上限"),
            Checked = existing is { } ex && (ex.GpuCoreMhz.HasValue || ex.GpuMemMhz.HasValue || ex.GpuClockLimitMhz is > 0 || ex.GpuFpsCap.HasValue),
            AutoSize = true,
            Visible = hasNvidia,
            Margin = ThemePalette.ScalePadding(dlg, 0, 6, 0, 4)
        };

        string gpuName = GpuOverclockController.GetEffectiveGpuName();
        int maxCore = GpuOverclockController.GetEffectiveMaxCoreMhz(gpuName);
        int maxMem = GpuOverclockController.GetEffectiveMaxMemMhz(gpuName);
        var (recCore, recMem) = GpuOverclockController.GetRecommendedGamingOffsets(gpuName);

        var ocPanel = new FlowLayoutPanel
        {
            Name = "ocPanel",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Visible = hasNvidia,
            Margin = ThemePalette.ScalePadding(dlg, 12, 0, 0, 6)
        };

        var ocPresetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 4) };
        var btnOcStock = new Button { Text = L.T("Сток (0/0)", "Stock (0/0)", "默认 (0/0)"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 6, 2, 6, 2), Margin = ThemePalette.ScalePadding(dlg, 0, 0, 4, 2) };
        var btnOcGame = new Button { Text = L.T($"Игровой (+{recCore}/+{recMem})", $"Gaming (+{recCore}/+{recMem})", $"游戏 (+{recCore}/+{recMem})"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 6, 2, 6, 2), Margin = ThemePalette.ScalePadding(dlg, 0, 0, 4, 2) };
        var btnOcMax = new Button { Text = L.T($"Макс (+{maxCore}/+{maxMem})", $"Max (+{maxCore}/+{maxMem})", $"最大 (+{maxCore}/+{maxMem})"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 6, 2, 6, 2), Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 2) };
        ocPresetFlow.Controls.AddRange([btnOcStock, btnOcGame, btnOcMax]);

        var ocNumsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var numCore = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maxCore,
            Increment = 15,
            Value = Math.Clamp(existing?.GpuCoreMhz ?? recCore, 0, maxCore),
            Width = ThemePalette.Scale(dlg, 68),
            Margin = ThemePalette.ScalePadding(dlg, 4, 0, 8, 0)
        };
        var numMem = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maxMem,
            Increment = 25,
            Value = Math.Clamp(existing?.GpuMemMhz ?? recMem, 0, maxMem),
            Width = ThemePalette.Scale(dlg, 74),
            Margin = ThemePalette.ScalePadding(dlg, 4, 0, 0, 0)
        };
        ocNumsFlow.Controls.AddRange([
            new Label { Text = L.T("Ядро (+МГц):", "Core (+MHz):", "核心 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 3, 0, 0) },
            numCore,
            new Label { Text = L.T("Память (+МГц):", "Mem (+MHz):", "显存 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 3, 0, 0) },
            numMem
        ]);

        var capAndFpsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 4, 0, 0) };
        int[] clockLimitPresets = GpuOverclockController.GetEffectiveClockLimitPresetsMhz(existing?.GpuClockLimitMhz is > 0 ? existing.GpuClockLimitMhz : null);
        var cmbClockLimit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbClockLimit" };
        int selClk = 0;
        for (int i = 0; i < clockLimitPresets.Length; i++)
        {
            int mhz = clockLimitPresets[i];
            cmbClockLimit.Items.Add(mhz == 0 ? L.T("Не ограничивать", "No cap", "不限制") : $"≤{mhz} {L.T("МГц", "MHz", "MHz")}");
            if (existing?.GpuClockLimitMhz == mhz) selClk = i;
        }
        cmbClockLimit.Width = ThemePalette.MeasureComboWidth(cmbClockLimit, dlg, 128);
        cmbClockLimit.SelectedIndex = selClk;

        int[] fpsValues = [-1, 0, 60, 90, 120, 144, 165];
        var cmbFpsCap = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Name = "cmbFpsCap" };
        int selFps = 0;
        for (int i = 0; i < fpsValues.Length; i++)
        {
            int f = fpsValues[i];
            cmbFpsCap.Items.Add(f < 0 ? L.T("Не менять", "Unchanged", "不更改") : f == 0 ? L.T("Без лимита", "Uncapped", "不限制") : $"{f} FPS");
            if (existing?.GpuFpsCap is { } ef && ef == f) selFps = i;
        }
        cmbFpsCap.Width = ThemePalette.MeasureComboWidth(cmbFpsCap, dlg, 110);
        cmbFpsCap.SelectedIndex = selFps;

        capAndFpsFlow.Controls.AddRange([
            new Label { Text = L.T("Потолок ядра:", "Core cap:", "锁频："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 4, 4, 0) },
            cmbClockLimit,
            new Label { Text = "FPS:", AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 8, 4, 4, 0) },
            cmbFpsCap
        ]);

        void SyncOcEnabled()
        {
            bool on = cbGpuOc.Checked;
            bool capActive = cmbClockLimit.SelectedIndex > 0;
            if (capActive && numCore.Value != 0)
                numCore.Value = 0;
            btnOcStock.Enabled = on;
            btnOcGame.Enabled = on && !capActive;
            btnOcMax.Enabled = on && !capActive;
            numCore.Enabled = on && !capActive;
            numMem.Enabled = on;
            cmbClockLimit.Enabled = on;
            cmbFpsCap.Enabled = on;
        }
        SyncOcEnabled();
        cbGpuOc.CheckedChanged += (_, _) => SyncOcEnabled();
        cmbClockLimit.SelectedIndexChanged += (_, _) => SyncOcEnabled();
        btnOcStock.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = 0; numMem.Value = 0; };
        btnOcGame.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = Math.Clamp(recCore, 0, maxCore); numMem.Value = Math.Clamp(recMem, 0, maxMem); };
        btnOcMax.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = maxCore; numMem.Value = maxMem; };

        if (hasNvidia)
        {
            ocPanel.Controls.Add(ocPresetFlow);
            ocPanel.Controls.Add(ocNumsFlow);
            ocPanel.Controls.Add(capAndFpsFlow);
            flow.Controls.Add(cbGpuOc);
            flow.Controls.Add(ocPanel);
        }

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = ThemePalette.ScalePadding(dlg, 0, 6, 0, 0) };
        var btnOk = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(dlg, 8, 0, 0, 0), DialogResult = DialogResult.OK };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(dlg, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnCancel, btnOk]);
        flow.Controls.Add(btns);

        dlg.Controls.Add(flow);
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;
        ThemePalette.Apply(dlg);
        ThemePalette.ClampFormToWorkingArea(dlg);
        dlg.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(dlg);
        dlg.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(dlg);

        buildResult = () =>
        {
            int? baseSlot = cmbBaseProfile.SelectedIndex > 0 && cmbBaseProfile.SelectedIndex - 1 < sysSlots.Count
                ? sysSlots[cmbBaseProfile.SelectedIndex - 1].SlotIndex
                : null;
            ProfilePowerMode powerMode = showBios && cmbPowerMode.SelectedIndex >= 0 && cmbPowerMode.SelectedIndex < biosChoices.Count
                ? biosChoices[cmbPowerMode.SelectedIndex].Mode
                : ProfilePowerMode.Unchanged;
            GpuController.CpuTurboMode? turbo = cmbTurbo.SelectedIndex switch
            {
                1 => GpuController.CpuTurboMode.GamingCap,
                2 => GpuController.CpuTurboMode.Enabled,
                3 => GpuController.CpuTurboMode.Efficient,
                4 => GpuController.CpuTurboMode.Disabled,
                _ => null
            };
            GpuController.IntegratedGpuPowerMode? igpu = showIgpu
                ? cmbIgpu.SelectedIndex switch
                {
                    1 => GpuController.IntegratedGpuPowerMode.MaxPerformance,
                    2 => GpuController.IntegratedGpuPowerMode.Balanced,
                    3 => GpuController.IntegratedGpuPowerMode.MaxBattery,
                    _ => null
                }
                : null;
            int refreshHz = showRefresh && cmbRefresh.SelectedIndex >= 0 && cmbRefresh.SelectedIndex < refreshChoices.Count
                ? refreshChoices[cmbRefresh.SelectedIndex].Hz
                : 0;
            ExtendedTools.DisplayColorPreset? color = showColor
                ? cmbColor.SelectedIndex switch
                {
                    1 => ExtendedTools.DisplayColorPreset.Native,
                    2 => ExtendedTools.DisplayColorPreset.Srgb,
                    3 => ExtendedTools.DisplayColorPreset.DciP3,
                    _ => null
                }
                : null;
            ShadowBoostLevel? shadow = cmbShadow.SelectedIndex switch
            {
                1 => ShadowBoostLevel.Off,
                2 => ShadowBoostLevel.Soft,
                3 => ShadowBoostLevel.Strong,
                _ => null
            };
            int? fpsCap = hasNvidia && cbGpuOc.Checked && cmbFpsCap.SelectedIndex > 0 && cmbFpsCap.SelectedIndex < fpsValues.Length
                ? fpsValues[cmbFpsCap.SelectedIndex]
                : null;
            int? clockLimit = hasNvidia && cbGpuOc.Checked && cmbClockLimit.SelectedIndex > 0 && cmbClockLimit.SelectedIndex < clockLimitPresets.Length
                ? clockLimitPresets[cmbClockLimit.SelectedIndex]
                : null;

            return new AppProfile
            {
                ExeName = exeName,
                Enabled = existing?.Enabled ?? true,
                BaseSystemProfileSlot = baseSlot,
                PowerMode = powerMode,
                TurboMode = turbo,
                IgpuMode = igpu,
                RefreshRateHz = refreshHz,
                ColorPreset = color,
                ShadowBoost = shadow,
                EnableHunterOnAc = powerMode == ProfilePowerMode.Hunter,
                GpuCoreMhz = hasNvidia && cbGpuOc.Checked ? (clockLimit is > 0 ? 0 : (int)numCore.Value) : null,
                GpuMemMhz = hasNvidia && cbGpuOc.Checked ? (int)numMem.Value : null,
                GpuClockLimitMhz = clockLimit,
                GpuFpsCap = fpsCap
            };
        };

        return dlg;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
    }
}
