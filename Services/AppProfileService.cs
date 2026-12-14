using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Автопрофили под игры и программы:
/// при запуске выбранного .exe автоматически применяет Turbo Boost, цветовой профиль
/// и (по желанию) HUNTER от сети, а после закрытия игры возвращает всё обратно.
/// Когда активных профилей нет — фоновый таймер не работает (0% CPU, не будит dGPU).
/// </summary>
internal sealed class AppProfileService : IDisposable
{
    internal sealed class AppProfile
    {
        public string ExeName { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public GpuController.CpuTurboMode? TurboMode { get; set; } = GpuController.CpuTurboMode.GamingCap;
        public ExtendedTools.DisplayColorPreset? ColorPreset { get; set; }
        public bool EnableHunterOnAc { get; set; }
        public int? GpuCoreMhz { get; set; }
        public int? GpuMemMhz { get; set; }
        public int? GpuClockLimitMhz { get; set; }
    }

    private static string ConfigPath => AppPaths.GetDataFile("app_profiles.json");

    private readonly Action<string> _notify;
    private readonly Action _updateTrayIcon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly object _gate = new();
    private readonly object _gpuOcGate = new();
    private List<AppProfile> _profiles = [];
    private string? _activeProfileExe;
    private GpuController.CpuTurboMode? _savedTurboMode;
    private ExtendedTools.DisplayColorPreset? _savedColorPreset;
    private bool? _savedHunterActive;
    private int? _savedGpuCoreMhz;
    private int? _savedGpuMemMhz;
    private bool _savedGpuOcApplied;
    private int? _savedGpuClockLimitMhz;
    private bool _savedGpuClockLimitApplied;
    private DateTime? _profileLostSinceUtc;
    private int _consecutiveHotOcTicks;
    private bool _disposed;

    internal AppProfileService(Action<string> notify, Action updateTrayIcon)
    {
        _notify = notify;
        _updateTrayIcon = updateTrayIcon;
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
                && (_profiles.Any(p => p.Enabled) || _activeProfileExe is not null);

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
        if (_disposed) return;

        List<AppProfile> snapshot;
        lock (_gate)
            snapshot = _profiles.ToList();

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
                RestoreSavedBaseline();
            }
        }
        else
        {
            _profileLostSinceUtc = null;
        }

        if (HardwareSettings.GpuOcThermalResetEnabled
            && (GpuOverclockController.LastKnownCoreMhz != 0 || GpuOverclockController.LastKnownMemMhz != 0)
            && GpuController.HasDiscreteGpu()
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
                ApplyGpuOcInBackground(0, 0);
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

    private void ApplyGpuOcInBackground(int coreMhz, int memMhz)
    {
        _ = Task.Run(() =>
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

    private void ActivateProfile(AppProfile profile, string key)
    {
        if (_activeProfileExe is null)
        {
            _savedTurboMode = GpuController.TurboBoostMode;
            _savedColorPreset = ExtendedTools.DisplayColorManager.CurrentPreset;
            _savedHunterActive = HardwareSettings.HunterModeActive;
            _savedGpuCoreMhz = GpuOverclockController.LastKnownCoreMhz;
            _savedGpuMemMhz = GpuOverclockController.LastKnownMemMhz;
            _savedGpuOcApplied = false;
            _savedGpuClockLimitMhz = GpuOverclockController.LastKnownClockLimitMhz;
            _savedGpuClockLimitApplied = false;
        }

        _activeProfileExe = key;
        var appliedParts = new List<string>();

        if (profile.TurboMode.HasValue)
        {
            // Применяем временно, чтобы не затирать постоянную настройку CpuTurboMode в реестре.
            GpuController.ApplyTemporaryCpuProfile(profile.TurboMode.Value);
            appliedParts.Add($"Turbo: {GpuController.GetTurboBoostModeShortLabel(profile.TurboMode.Value)}");
        }

        if (profile.ColorPreset.HasValue)
        {
            ExtendedTools.DisplayColorManager.Apply(profile.ColorPreset.Value, silent: true);
            appliedParts.Add($"Color: {profile.ColorPreset.Value}");
        }

        if (profile.EnableHunterOnAc
            && GpuController.HasDiscreteGpu()
            && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online
            && !HardwareSettings.HunterModeActive
            && PerformanceModePolicy.CanEnable(out _))
        {
            appliedParts.Add("HUNTER");
            _ = ApplyHunterPrivilegedAsync(enable: true);
        }

        if (ShouldApplyGpuOc(
                HardwareCapabilities.Current.HasDiscreteNvidiaGpu,
                GpuController.IsDgpuEnabled(),
                profile.GpuCoreMhz,
                profile.GpuMemMhz))
        {
            var (c, m) = ClampProfileGpuOcTarget(profile.GpuCoreMhz, profile.GpuMemMhz, GpuOverclockController.GetEffectiveGpuName());
            _savedGpuOcApplied = true;
            appliedParts.Add($"dGPU OC: +{c}/+{m}");
            ApplyGpuOcInBackground(c, m);
        }

        if (HardwareCapabilities.Current.HasDiscreteNvidiaGpu
            && GpuController.IsDgpuEnabled()
            && profile.GpuClockLimitMhz is > 0)
        {
            int targetLimit = GpuOverclockController.ClampGpuClockLimitMhz(profile.GpuClockLimitMhz.Value);
            _savedGpuClockLimitApplied = true;
            appliedParts.Add($"dGPU ≤{targetLimit} MHz");
            _ = Task.Run(() =>
            {
                lock (_gpuOcGate)
                {
                    if (!PrivilegedHardware.TryRunGpuClockLimitTaskSync(targetLimit, Elevation.Never) && ExtendedTools.IsAdmin())
                        GpuOverclockController.TrySetGpuClockLimitDirect(targetLimit, out _);
                }
            });
        }

        string details = appliedParts.Count > 0 ? $" ({string.Join(", ", appliedParts)})" : "";
        _notify(L.T(
            $"Автопрофиль активен: {profile.ExeName}{details}",
            $"App profile active: {profile.ExeName}{details}",
            $"应用配置已激活：{profile.ExeName}{details}"));
    }

    private async Task ApplyHunterPrivilegedAsync(bool enable)
    {
        try
        {
            bool ok = await PrivilegedHardware.TryRunHunterTaskAsync(enable, Elevation.Never);
            if (ok)
            {
                HardwareSettings.HunterModeActive = enable;
                if (enable) HardwareSettings.PerformanceModeActive = false;
                _updateTrayIcon();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"AppProfileService HUNTER({enable}) failed", ex);
        }
    }

    private void RestoreSavedBaseline()
    {
        string prevExe = _activeProfileExe ?? "";
        _activeProfileExe = null;

        if (_savedTurboMode.HasValue)
        {
            GpuController.ApplyTurboBoostPolicy();
            _savedTurboMode = null;
        }

        if (_savedColorPreset.HasValue)
        {
            ExtendedTools.DisplayColorManager.Apply(_savedColorPreset.Value, silent: true);
            _savedColorPreset = null;
        }

        if (_savedHunterActive.HasValue)
        {
            bool targetHunter = _savedHunterActive.Value;
            _savedHunterActive = null;
            if (HardwareSettings.HunterModeActive != targetHunter)
                _ = ApplyHunterPrivilegedAsync(targetHunter);
        }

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
                // Не будим спящую видеокарту в D3cold ради обнуления: сбросим при следующем выходе в D0.
                if (restoreCore == 0 && restoreMem == 0)
                {
                    GpuOverclockController.MarkPendingOcResetOnWake();
                    GpuOverclockController.UpdateCachedOffsets(0, 0);
                }
            }
            else
            {
                ApplyGpuOcInBackground(restoreCore, restoreMem);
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
            if (GpuController.IsDgpuEnabled() && !GpuController.IsDgpuCurrentlySleeping())
            {
                _ = Task.Run(() =>
                {
                    lock (_gpuOcGate)
                    {
                        if (!PrivilegedHardware.TryRunGpuClockLimitTaskSync(restoreLimit, Elevation.Never) && ExtendedTools.IsAdmin())
                            GpuOverclockController.TrySetGpuClockLimitDirect(restoreLimit, out _);
                    }
                });
            }
        }
        else
        {
            _savedGpuClockLimitMhz = null;
        }

        _notify(L.T(
            $"Автопрофиль завершён ({prevExe}): прежние настройки восстановлены.",
            $"App profile ended ({prevExe}): previous settings restored.",
            $"应用配置已结束（{prevExe}）：已恢复原设置。"));
        SyncTimerState();
    }

    internal Form BuildManagerFormForTest() => CreateManagerDialogForm();

    internal static Form BuildProfileEditorFormForTest()
        => CreateProfileEditorDialogForm(
            "GameExample.exe",
            new AppProfile { ExeName = "GameExample.exe", GpuCoreMhz = 90, GpuMemMhz = 300 },
            forceShowGpuControls: true,
            out _);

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
                "При запуске указанного .exe MagicTray автоматически применит Turbo Boost, цвет, HUNTER и разгон dGPU, а после закрытия вернёт прежние настройки (или 0 / 0 МГц).",
                "When a listed .exe starts, MagicTray applies Turbo Boost, color, HUNTER, and dGPU OC automatically, then restores previous settings (or 0 / 0 MHz) when it exits.",
                "启动指定 .exe 时自动应用睿频、色彩、HUNTER 与显卡超频，退出后自动恢复原设置（或归零至 0 / 0 MHz）。"),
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
            lock (_gate)
            {
                foreach (var p in _profiles)
                {
                    string st = p.Enabled ? L.T("● ВКЛ", "● ON", "● 开") : L.T("○ ВЫКЛ", "○ OFF", "○ 关");
                    string tb = p.TurboMode.HasValue ? GpuController.GetTurboBoostModeShortLabel(p.TurboMode.Value) : "—";
                    string col = p.ColorPreset.HasValue ? p.ColorPreset.Value.ToString() : "—";
                    string h = p.EnableHunterOnAc ? ", HUNTER" : "";
                    string oc = (p.GpuCoreMhz.HasValue || p.GpuMemMhz.HasValue)
                        ? $", dGPU +{p.GpuCoreMhz ?? 0}/+{p.GpuMemMhz ?? 0}"
                        : "";
                    list.Items.Add($"{st}  •  {p.ExeName}  |  Turbo: {tb}, Color: {col}{h}{oc}");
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

        var cbThermalReset = new CheckBox
        {
            Text = L.T("Авар. сброс OC dGPU при °C:", "Thermal OC reset at °C:", "过热重置超频 (°C)："),
            Checked = HardwareSettings.GpuOcThermalResetEnabled,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 3, 4, 0)
        };
        var numThermalC = new NumericUpDown
        {
            Minimum = 85,
            Maximum = 92,
            Value = HardwareSettings.GpuOcThermalResetTempC,
            Enabled = cbThermalReset.Checked,
            Width = ThemePalette.Scale(form, 52)
        };
        cbThermalReset.CheckedChanged += (_, _) =>
        {
            HardwareSettings.GpuOcThermalResetEnabled = cbThermalReset.Checked;
            numThermalC.Enabled = cbThermalReset.Checked;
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

    private static AppProfile? ShowAddProfileDialog(IWin32Window owner)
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

    private static AppProfile? ShowProfileEditorDialog(IWin32Window? owner, string exeName, AppProfile? existing)
    {
        using var dlg = CreateProfileEditorDialogForm(exeName, existing, forceShowGpuControls: false, out var buildResult);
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
        out Func<AppProfile> buildResult)
    {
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
        dlg.Padding = ThemePalette.ScalePadding(dlg, 14);

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        flow.Controls.Add(new Label { Text = L.T("Режим Turbo Boost CPU:", "CPU Turbo Boost mode:", "CPU 睿频模式："), AutoSize = true });
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbTurbo.Items.AddRange([
            L.T("Не менять", "Do not change", "不更改"),
            L.T($"Игровой (≤{GpuController.CurrentGamingCapGhzLabel} ГГц, без фризов)", $"Gaming (≤{GpuController.CurrentGamingCapGhzLabel} GHz, stutter-free)", $"游戏限频 (≤{GpuController.CurrentGamingCapGhzLabel} GHz)"),
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T("Мягкий буст (Efficient)", "Efficient", "高效节能"),
            L.T("Отключён полностью", "Disabled", "完全关闭")
        ]);
        cmbTurbo.Width = ThemePalette.MeasureComboWidth(cmbTurbo, dlg, 280);
        cmbTurbo.SelectedIndex = existing?.TurboMode switch
        {
            GpuController.CpuTurboMode.GamingCap => 1,
            GpuController.CpuTurboMode.Enabled => 2,
            GpuController.CpuTurboMode.Efficient => 3,
            GpuController.CpuTurboMode.Disabled => 4,
            null => existing is null ? 1 : 0,
            _ => 1
        };
        flow.Controls.Add(cmbTurbo);

        flow.Controls.Add(new Label { Text = L.T("Цветовой профиль экрана:", "Display color profile:", "屏幕色彩配置："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 8, 0, 0) });
        var cmbColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbColor.Items.AddRange([L.T("Не менять", "Do not change", "不更改"), "Native", "sRGB", "DCI-P3"]);
        cmbColor.Width = ThemePalette.MeasureComboWidth(cmbColor, dlg, 280);
        cmbColor.SelectedIndex = existing?.ColorPreset switch
        {
            ExtendedTools.DisplayColorPreset.Native => 1,
            ExtendedTools.DisplayColorPreset.Srgb => 2,
            ExtendedTools.DisplayColorPreset.DciP3 => 3,
            _ => 0
        };
        flow.Controls.Add(cmbColor);

        bool hasNvidia = forceShowGpuControls || HardwareCapabilities.Current.HasDiscreteNvidiaGpu;
        var cbHunter = new CheckBox
        {
            Text = L.T("Включать режим HUNTER (только от сети)", "Enable HUNTER mode (when on AC)", "插电时自动开启 HUNTER 模式"),
            Checked = existing?.EnableHunterOnAc ?? false,
            AutoSize = true,
            Visible = forceShowGpuControls || GpuController.HasDiscreteGpu(),
            Margin = ThemePalette.ScalePadding(dlg, 0, 8, 0, 4)
        };
        flow.Controls.Add(cbHunter);

        var cbGpuOc = new CheckBox
        {
            Text = L.T("Разгон и потолок частоты dGPU NVIDIA при запуске", "Apply NVIDIA dGPU OC & clock cap on launch", "启动时应用 NVIDIA 显卡超频与锁频上限"),
            Checked = existing is { } ex && (ex.GpuCoreMhz.HasValue || ex.GpuMemMhz.HasValue || ex.GpuClockLimitMhz is > 0),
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
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Visible = hasNvidia,
            Margin = ThemePalette.ScalePadding(dlg, 14, 0, 0, 8)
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
            Width = ThemePalette.Scale(dlg, 72),
            Margin = ThemePalette.ScalePadding(dlg, 4, 0, 10, 0)
        };
        var numMem = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maxMem,
            Increment = 25,
            Value = Math.Clamp(existing?.GpuMemMhz ?? recMem, 0, maxMem),
            Width = ThemePalette.Scale(dlg, 78),
            Margin = ThemePalette.ScalePadding(dlg, 4, 0, 0, 0)
        };
        ocNumsFlow.Controls.AddRange([
            new Label { Text = L.T("Ядро (+МГц):", "Core (+MHz):", "核心 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 3, 0, 0) },
            numCore,
            new Label { Text = L.T("Память (+МГц):", "Mem (+MHz):", "显存 (+MHz)："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 3, 0, 0) },
            numMem
        ]);

        var clockCapFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 4, 0, 0) };
        var cmbClockLimit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        int selClk = 0;
        for (int i = 0; i < GpuOverclockController.ClockLimitPresetsMhz.Length; i++)
        {
            int mhz = GpuOverclockController.ClockLimitPresetsMhz[i];
            cmbClockLimit.Items.Add(mhz == 0 ? L.T("Не ограничивать", "No cap", "不限制") : $"≤{mhz} {L.T("МГц", "MHz", "MHz")}");
            if (existing?.GpuClockLimitMhz == mhz) selClk = i;
        }
        cmbClockLimit.Width = ThemePalette.MeasureComboWidth(cmbClockLimit, dlg, 130);
        cmbClockLimit.SelectedIndex = selClk;
        clockCapFlow.Controls.AddRange([
            new Label { Text = L.T("Макс. частота ядра (NVML):", "Max core clock (NVML):", "核心最高频率上限："), AutoSize = true, Margin = ThemePalette.ScalePadding(dlg, 0, 4, 6, 0) },
            cmbClockLimit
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
        }
        SyncOcEnabled();
        cbGpuOc.CheckedChanged += (_, _) => SyncOcEnabled();
        cmbClockLimit.SelectedIndexChanged += (_, _) => SyncOcEnabled();
        btnOcStock.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = 0; numMem.Value = 0; };
        btnOcGame.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = Math.Clamp(recCore, 0, maxCore); numMem.Value = Math.Clamp(recMem, 0, maxMem); };
        btnOcMax.Click += (_, _) => { cmbClockLimit.SelectedIndex = 0; numCore.Value = maxCore; numMem.Value = maxMem; };

        ocPanel.Controls.Add(ocPresetFlow);
        ocPanel.Controls.Add(ocNumsFlow);
        ocPanel.Controls.Add(clockCapFlow);
        flow.Controls.Add(cbGpuOc);
        flow.Controls.Add(ocPanel);

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = ThemePalette.ScalePadding(dlg, 0, 4, 0, 0) };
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
            GpuController.CpuTurboMode? turbo = cmbTurbo.SelectedIndex switch
            {
                1 => GpuController.CpuTurboMode.GamingCap,
                2 => GpuController.CpuTurboMode.Enabled,
                3 => GpuController.CpuTurboMode.Efficient,
                4 => GpuController.CpuTurboMode.Disabled,
                _ => null
            };
            ExtendedTools.DisplayColorPreset? color = cmbColor.SelectedIndex switch
            {
                1 => ExtendedTools.DisplayColorPreset.Native,
                2 => ExtendedTools.DisplayColorPreset.Srgb,
                3 => ExtendedTools.DisplayColorPreset.DciP3,
                _ => null
            };
            return new AppProfile
            {
                ExeName = exeName,
                Enabled = existing?.Enabled ?? true,
                TurboMode = turbo,
                ColorPreset = color,
                EnableHunterOnAc = cbHunter.Checked,
                GpuCoreMhz = cbGpuOc.Checked ? (int)numCore.Value : null,
                GpuMemMhz = cbGpuOc.Checked ? (int)numMem.Value : null,
                GpuClockLimitMhz = cbGpuOc.Checked && cmbClockLimit.SelectedIndex > 0 && cmbClockLimit.SelectedIndex < GpuOverclockController.ClockLimitPresetsMhz.Length
                    ? GpuOverclockController.ClockLimitPresetsMhz[cmbClockLimit.SelectedIndex]
                    : null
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
