using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Таймер сна «Уснуть через...»:
/// запрещает преждевременный автоматический сон Windows до окончания обратного отсчёта
/// (ES_CONTINUOUS | ES_SYSTEM_REQUIRED), предупреждает за 1 минуту и по истечении срока
/// переводит ноутбук в спящий режим.
/// </summary>
internal sealed class ThreadExecutionStateCoordinator
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, uint> _holds = new(StringComparer.Ordinal);
    private readonly Action<Action> _marshalToOwnerThread;
    private readonly Action<uint> _applyNative;
    private uint _lastAppliedFlags = KeepAwakeService.EsContinuous;
    private bool _hasApplied;

    internal ThreadExecutionStateCoordinator(
        Action<Action>? marshalToOwnerThread = null,
        Action<uint>? applyNative = null)
    {
        _marshalToOwnerThread = marshalToOwnerThread ?? (action => action());
        _applyNative = applyNative ?? (flags => _ = KeepAwakeService.ApplyNativeExecutionState(flags));
    }

    internal uint CurrentFlags
    {
        get
        {
            lock (_gate)
                return ComputeCombinedFlagsLocked();
        }
    }

    private uint ComputeCombinedFlagsLocked()
    {
        uint combined = KeepAwakeService.EsContinuous;
        foreach (uint hold in _holds.Values)
            combined |= hold & (KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired);
        return combined;
    }

    internal uint SetHold(string sourceId, uint flags)
    {
        uint effective = flags & (KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired);
        uint combined;
        lock (_gate)
        {
            if (effective == 0)
                _holds.Remove(sourceId);
            else
                _holds[sourceId] = effective;
            combined = ComputeCombinedFlagsLocked();
        }

        _marshalToOwnerThread(() =>
        {
            uint latest;
            lock (_gate)
            {
                latest = ComputeCombinedFlagsLocked();
                if (_hasApplied && latest == _lastAppliedFlags)
                    return;
                _lastAppliedFlags = latest;
                _hasApplied = true;
            }
            _applyNative(latest);
        });

        return combined;
    }

    internal uint ClearHold(string sourceId) => SetHold(sourceId, 0u);

    internal void ReapplyOnOwnerThread()
    {
        _marshalToOwnerThread(() =>
        {
            uint latest;
            lock (_gate)
            {
                latest = ComputeCombinedFlagsLocked();
                _lastAppliedFlags = latest;
                _hasApplied = true;
            }
            _applyNative(latest);
        });
    }
}

internal sealed class KeepAwakeService : IDisposable
{
    internal const uint EsContinuous = 0x80000000;
    internal const uint EsSystemRequired = 0x00000001;
    internal const uint EsDisplayRequired = 0x00000002;

    internal static readonly TimeSpan[] PresetDurations =
    [
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(3)
    ];

    internal const int AutoProcessPollIntervalMs = 12_000;
    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    internal static uint ApplyNativeExecutionState(uint esFlags) => SetThreadExecutionState(esFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint DwSize;
        public uint CntUsage;
        public uint Th32ProcessId;
        public IntPtr Th32DefaultHeapId;
        public uint Th32ModuleId;
        public uint CntThreads;
        public uint Th32ParentProcessId;
        public int PcPriClassBase;
        public uint DwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string SzExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly System.Windows.Forms.Timer _timer;
    private readonly System.Windows.Forms.Timer _autoProcessTimer;
    private readonly Action<string>? _notify;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<uint> _setExecutionState;
    private readonly Action _suspendAction;
    private readonly Func<bool> _getKeepDisplayOn;
    private readonly Func<bool> _getAllowDisplayOffWhileLocked;
    private readonly Func<bool> _isOtherSystemHoldActive;
    private readonly Func<bool> _getAutoProcessEnabled;
    private readonly Func<string?> _getAutoProcessList;
    private readonly Func<IEnumerable<string>> _getRunningProcessNames;
    private readonly Func<bool> _isActiveConsoleSession;
    private readonly ThreadExecutionStateCoordinator? _executionCoordinator;
    private readonly bool _usesDefaultProcessSnapshot;

    private TimeSpan? _selectedDuration;
    private DateTime? _expiresAtUtc;
    private bool _active;
    private bool _autoProcessHoldActive;
    private string? _matchedAutoProcessName;
    private bool _pausedByBatterySaver;
    private bool _pausedManualWasActive;
    private bool _pausedAutoProcessHold;
    private bool _isSessionLocked;
    private bool _preSleepWarningSent;
    private bool _disposed;
    private int _autoProcessScanInFlight;

    internal KeepAwakeService(
        Action<string>? notify = null,
        Func<DateTime>? utcNow = null,
        Action<uint>? setExecutionState = null,
        Action? suspendAction = null,
        Func<bool>? getKeepDisplayOn = null,
        Func<bool>? getAllowDisplayOffWhileLocked = null,
        Func<bool>? isOtherSystemHoldActive = null,
        Func<bool>? getAutoProcessEnabled = null,
        Func<string?>? getAutoProcessList = null,
        Func<IEnumerable<string>>? getRunningProcessNames = null,
        Func<bool>? isActiveConsoleSession = null,
        ThreadExecutionStateCoordinator? executionCoordinator = null)
    {
        _notify = notify;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _setExecutionState = setExecutionState ?? (flags => _ = SetThreadExecutionState(flags));
        _suspendAction = suspendAction ?? (() => Application.SetSuspendState(PowerState.Suspend, false, false));
        _getKeepDisplayOn = getKeepDisplayOn ?? (() => HardwareSettings.KeepAwakeKeepDisplayOn);
        _getAllowDisplayOffWhileLocked = getAllowDisplayOffWhileLocked ?? (() => HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked);
        _isOtherSystemHoldActive = isOtherSystemHoldActive ?? (() => ExtendedTools.RemoteWorkMode.IsEnabled);
        _getAutoProcessEnabled = getAutoProcessEnabled ?? (() => HardwareSettings.KeepAwakeAutoProcessesEnabled);
        _getAutoProcessList = getAutoProcessList ?? (() => HardwareSettings.KeepAwakeAutoProcessList);
        _usesDefaultProcessSnapshot = getRunningProcessNames is null;
        _getRunningProcessNames = getRunningProcessNames ?? EnumerateRunningProcessNames;
        _isActiveConsoleSession = isActiveConsoleSession ?? SessionContext.IsActiveConsoleSession;
        _executionCoordinator = executionCoordinator;

        _timer = new System.Windows.Forms.Timer { Interval = 5_000 };
        _timer.Tick += OnTick;

        _autoProcessTimer = new System.Windows.Forms.Timer { Interval = AutoProcessPollIntervalMs };
        _autoProcessTimer.Tick += (_, _) => _ = PollAutoProcessesAsync();
    }

    internal bool IsActive => _active && !_pausedByBatterySaver;
    internal bool IsAutoProcessHoldActive => _autoProcessHoldActive && !_pausedByBatterySaver;
    internal bool IsPausedByBatterySaver => _pausedByBatterySaver;
    internal string? MatchedAutoProcessName => (_autoProcessHoldActive && !_pausedByBatterySaver) ? _matchedAutoProcessName : null;
    internal bool IsAnyHoldActive => !_pausedByBatterySaver && (_active || _autoProcessHoldActive);
    internal bool IsAutoProcessTimerRunning => _autoProcessTimer.Enabled;
    internal bool IsSessionLocked => _isSessionLocked;
    internal TimeSpan? SelectedDuration => _active ? _selectedDuration : null;
    internal DateTime? ExpiresAtLocal => _active && _expiresAtUtc.HasValue ? _expiresAtUtc.Value.ToLocalTime() : null;

    internal static IReadOnlyList<string> ParseAutoProcessList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in raw.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clean = token.Trim().Trim('"');
            if (clean.Length == 0)
                continue;
            try
            {
                string fileName = Path.GetFileName(clean);
                if (!string.IsNullOrWhiteSpace(fileName))
                    clean = fileName;
            }
            catch { }

            if (string.IsNullOrWhiteSpace(clean))
                continue;

            if (!clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !clean.Contains('.'))
                clean += ".exe";

            if (seen.Add(clean))
                result.Add(clean);
        }
        return result;
    }

    internal static string NormalizeAutoProcessListForStorage(string? raw)
        => string.Join(", ", ParseAutoProcessList(raw));

    internal static string? FindMatchingProcess(IReadOnlyList<string> watchList, IEnumerable<string> runningProcessNames)
    {
        if (watchList.Count == 0)
            return null;

        var runningNormalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in runningProcessNames)
        {
            string n = NormalizeExeStem(name);
            if (n.Length > 0)
                runningNormalized.Add(n);
        }

        foreach (string target in watchList)
        {
            if (runningNormalized.Contains(NormalizeExeStem(target)))
                return target;
        }
        return null;
    }

    private static string NormalizeExeStem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        string trimmed = name.Trim().Trim('"');
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    private static IEnumerable<string> EnumerateRunningProcessNames()
    {
        var names = new List<string>();
        IntPtr snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == IntPtr.Zero || snap == InvalidHandleValue)
            return names;

        try
        {
            var entry = new ProcessEntry32W { DwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (!string.IsNullOrWhiteSpace(entry.SzExeFile))
                        names.Add(entry.SzExeFile);
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        catch { }
        finally
        {
            _ = CloseHandle(snap);
        }
        return names;
    }

    internal static uint ComputeExecutionStateFlags(
        bool isActive,
        bool isSessionLocked,
        bool keepDisplayOn,
        bool allowDisplayOffWhileLocked,
        bool otherSystemHoldActive)
    {
        if (!isActive)
            return otherSystemHoldActive ? (EsContinuous | EsSystemRequired) : EsContinuous;

        uint flags = EsContinuous | EsSystemRequired;
        if (keepDisplayOn && !(isSessionLocked && allowDisplayOffWhileLocked))
            flags |= EsDisplayRequired;
        return flags;
    }

    internal void OnSessionLockChanged(bool isLocked)
    {
        _isSessionLocked = isLocked;
        if (IsAnyHoldActive && !_disposed)
            ApplyExecutionState();
    }

    internal void RefreshExecutionState()
    {
        if (IsAnyHoldActive && !_disposed)
            ApplyExecutionState();
    }

    private void ApplyExecutionState()
    {
        if (_executionCoordinator is not null)
        {
            uint ownFlags = ComputeExecutionStateFlags(
                isActive: IsAnyHoldActive,
                isSessionLocked: _isSessionLocked,
                keepDisplayOn: _getKeepDisplayOn(),
                allowDisplayOffWhileLocked: _getAllowDisplayOffWhileLocked(),
                otherSystemHoldActive: false);
            _executionCoordinator.SetHold("keep_awake", ownFlags);
            return;
        }

        uint flags = ComputeExecutionStateFlags(
            isActive: IsAnyHoldActive,
            isSessionLocked: _isSessionLocked,
            keepDisplayOn: _getKeepDisplayOn(),
            allowDisplayOffWhileLocked: _getAllowDisplayOffWhileLocked(),
            otherSystemHoldActive: _isOtherSystemHoldActive());
        _setExecutionState(flags);
    }

    internal void SyncAutoProcessWatcher()
    {
        if (_disposed || _pausedByBatterySaver)
            return;

        bool enabled = _getAutoProcessEnabled();
        var watchList = enabled ? ParseAutoProcessList(_getAutoProcessList()) : [];
        if (!enabled || watchList.Count == 0)
        {
            _autoProcessTimer.Stop();
            if (_autoProcessHoldActive)
            {
                _autoProcessHoldActive = false;
                _matchedAutoProcessName = null;
                ApplyExecutionState();
            }
            return;
        }

        if (_usesDefaultProcessSnapshot)
            _ = PollAutoProcessesAsync();
        else
            CheckAutoProcessesTick();

        if (!_autoProcessTimer.Enabled && !_disposed)
            _autoProcessTimer.Start();
    }

    internal void CheckAutoProcessesTick()
    {
        if (_disposed || _pausedByBatterySaver)
            return;

        if (!_isActiveConsoleSession())
        {
            if (_autoProcessHoldActive)
            {
                _autoProcessHoldActive = false;
                _matchedAutoProcessName = null;
                ApplyExecutionState();
            }
            return;
        }

        if (!_getAutoProcessEnabled())
        {
            SyncAutoProcessWatcher();
            return;
        }

        var watchList = ParseAutoProcessList(_getAutoProcessList());
        if (watchList.Count == 0)
        {
            SyncAutoProcessWatcher();
            return;
        }

        string? matched = null;
        try
        {
            matched = FindMatchingProcess(watchList, _getRunningProcessNames());
        }
        catch { }

        ApplyAutoProcessMatch(matched);
    }

    internal async Task PollAutoProcessesAsync()
    {
        if (_disposed || _pausedByBatterySaver)
            return;

        if (!_isActiveConsoleSession())
        {
            if (_autoProcessHoldActive)
            {
                _autoProcessHoldActive = false;
                _matchedAutoProcessName = null;
                ApplyExecutionState();
            }
            return;
        }

        if (!_getAutoProcessEnabled())
        {
            SyncAutoProcessWatcher();
            return;
        }

        var watchList = ParseAutoProcessList(_getAutoProcessList());
        if (watchList.Count == 0)
        {
            SyncAutoProcessWatcher();
            return;
        }

        if (Interlocked.CompareExchange(ref _autoProcessScanInFlight, 1, 0) != 0)
            return;

        try
        {
            string? matched = await Task.Run(() =>
            {
                try { return FindMatchingProcess(watchList, _getRunningProcessNames()); }
                catch { return null; }
            }).ConfigureAwait(true);

            if (!_disposed && !_pausedByBatterySaver)
                ApplyAutoProcessMatch(matched);
        }
        finally
        {
            Interlocked.Exchange(ref _autoProcessScanInFlight, 0);
        }
    }

    private void ApplyAutoProcessMatch(string? matched)
    {
        bool shouldHold = matched is not null;
        bool changed = shouldHold != _autoProcessHoldActive
            || (shouldHold && !string.Equals(matched, _matchedAutoProcessName, StringComparison.OrdinalIgnoreCase));

        if (!changed)
            return;

        _autoProcessHoldActive = shouldHold;
        _matchedAutoProcessName = matched;
        ApplyExecutionState();
    }

    internal TimeSpan? Remaining
    {
        get
        {
            if (!_active || !_expiresAtUtc.HasValue)
                return null;
            var left = _expiresAtUtc.Value - _utcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    internal static bool TryBuildCustomDuration(int hours, int minutes, out TimeSpan duration)
    {
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || (hours == 0 && minutes == 0))
        {
            duration = TimeSpan.Zero;
            return false;
        }

        duration = new TimeSpan(hours, minutes, 0);
        return true;
    }

    internal void Start(TimeSpan duration)
    {
        if (_disposed) return;

        if (duration < TimeSpan.FromMinutes(1))
            duration = TimeSpan.FromMinutes(1);

        _pausedByBatterySaver = false;
        _pausedManualWasActive = false;
        _pausedAutoProcessHold = false;
        _active = true;
        _selectedDuration = duration;
        _expiresAtUtc = _utcNow() + duration;
        _preSleepWarningSent = duration <= TimeSpan.FromMinutes(2);

        ApplyExecutionState();
        _timer.Start();

        string sleepAt = _expiresAtUtc.Value.ToLocalTime().ToString("HH:mm");
        string msg = L.T(
            $"Ноутбук уснёт через {FormatDuration(duration)} (в {sleepAt}). Автосон до конца таймера заблокирован.",
            $"Laptop will sleep in {FormatDuration(duration)} (at {sleepAt}). Idle sleep is blocked until then.",
            $"笔记本将在 {FormatDuration(duration)} 后（{sleepAt}）休眠，倒计时结束前不会自动休眠。");
        _notify?.Invoke(msg);
    }

    internal void Stop(bool silent = false)
    {
        bool wasActive = _active;
        _pausedByBatterySaver = false;
        _pausedManualWasActive = false;
        _pausedAutoProcessHold = false;
        _active = false;
        _selectedDuration = null;
        _expiresAtUtc = null;
        _preSleepWarningSent = false;
        _timer.Stop();

        // Если активен другой системный держатель сна (автоудержание .exe / RemoteWorkMode / калибровка батареи), сохраняем ES_SYSTEM_REQUIRED.
        ApplyExecutionState();

        if (wasActive && !silent)
        {
            _notify?.Invoke(L.T(
                "Таймер сна отменён.",
                "Sleep timer cancelled.",
                "定时休眠已取消。"));
        }
    }

    internal bool PauseForBatterySaver(bool onAc)
    {
        if (_disposed || onAc || _pausedByBatterySaver || (!_active && !_autoProcessHoldActive))
            return false;

        _pausedByBatterySaver = true;
        _pausedManualWasActive = _active;
        _pausedAutoProcessHold = _autoProcessHoldActive;
        _timer.Stop();
        _autoProcessTimer.Stop();
        ApplyExecutionState();
        return true;
    }

    internal bool ResumeFromBatterySaver()
    {
        if (_disposed || !_pausedByBatterySaver)
            return false;

        bool wasManual = _pausedManualWasActive;
        bool wasAuto = _pausedAutoProcessHold;
        _pausedByBatterySaver = false;
        _pausedManualWasActive = false;
        _pausedAutoProcessHold = false;

        bool resumed = false;
        if (wasManual)
        {
            if (_expiresAtUtc.HasValue && _expiresAtUtc.Value > _utcNow())
            {
                _active = true;
                _timer.Start();
                resumed = true;
            }
            else
            {
                _active = false;
                _selectedDuration = null;
                _expiresAtUtc = null;
                _preSleepWarningSent = false;
            }
        }

        if (wasAuto)
        {
            _autoProcessHoldActive = false;
            _matchedAutoProcessName = null;
            SyncAutoProcessWatcher();
            if (_autoProcessHoldActive)
                resumed = true;
        }

        ApplyExecutionState();
        return resumed;
    }

    internal void CancelOnResume()
    {
        if (_active)
            Stop(silent: true);
        SyncAutoProcessWatcher();
    }

    internal void CheckTick()
    {
        if (!_isActiveConsoleSession())
            return;

        if (!_active || !_expiresAtUtc.HasValue)
        {
            _timer.Stop();
            return;
        }

        var remaining = _expiresAtUtc.Value - _utcNow();
        if (remaining <= TimeSpan.Zero)
        {
            _active = false;
            _selectedDuration = null;
            _expiresAtUtc = null;
            _preSleepWarningSent = false;
            _timer.Stop();

            ApplyExecutionState();
            AppLog.Info("Sleep timer expired — initiating system suspend.");
            try
            {
                _suspendAction();
            }
            catch (Exception ex)
            {
                AppLog.Error("Sleep timer suspend failed", ex);
                _notify?.Invoke(L.T(
                    $"Не удалось перевести ноутбук в спящий режим: {ex.Message}",
                    $"Failed to put laptop to sleep: {ex.Message}",
                    $"无法使笔记本进入休眠：{ex.Message}"));
            }
            return;
        }

        if (!_preSleepWarningSent && remaining <= TimeSpan.FromMinutes(1))
        {
            _preSleepWarningSent = true;
            _notify?.Invoke(L.T(
                "Ноутбук уснёт через 1 минуту (отменить можно в меню трея).",
                "Laptop will sleep in 1 minute (cancel from the tray menu).",
                "笔记本将在 1 分钟后休眠（可在托盘菜单取消）。"));
        }
    }

    private void OnTick(object? sender, EventArgs e) => CheckTick();

    internal static TimeSpan? ShowCustomDurationDialog(IWin32Window? owner = null, TimeSpan? initial = null)
    {
        int totalMins = initial.HasValue && initial.Value >= TimeSpan.FromMinutes(1)
            ? Math.Clamp((int)Math.Round(initial.Value.TotalMinutes), 1, 23 * 60 + 59)
            : 45;
        int initHours = totalMins / 60;
        int initMinutes = totalMins % 60;

        using var form = new Form
        {
            Text = L.T("Таймер сна — своё время", "Sleep Timer — Custom Time", "定时休眠 — 自定义时间"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = owner is null,
            StartPosition = FormStartPosition.CenterScreen,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        var lblDesc = new Label
        {
            Text = L.T(
                "До истечения времени ноутбук не уснёт автоматически, а по окончании сразу уйдёт в сон.",
                "Idle sleep stays blocked until the countdown ends, then the laptop enters sleep automatically.",
                "倒计时结束前阻止自动休眠，到时将自动进入睡眠模式。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 340), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        root.Controls.Add(lblDesc);

        var inputs = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var nudHours = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 23,
            Value = initHours,
            Width = ThemePalette.Scale(form, 58),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var lblH = new Label
        {
            Text = L.T("ч", "h", "小时"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 12, 0)
        };
        var nudMinutes = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 59,
            Value = initMinutes,
            Width = ThemePalette.Scale(form, 58),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var lblM = new Label
        {
            Text = L.T("мин", "min", "分钟"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0)
        };
        inputs.Controls.AddRange([nudHours, lblH, nudMinutes, lblM]);
        root.Controls.Add(inputs);

        var lblPreview = new Label
        {
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        root.Controls.Add(lblPreview);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.Cancel
        };
        var btnOk = new Button
        {
            Text = L.T("Запустить", "Start", "启动"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0),
            DialogResult = DialogResult.OK
        };
        buttons.Controls.AddRange([btnCancel, btnOk]);
        root.Controls.Add(buttons);

        TimeSpan selected = TimeSpan.Zero;
        void UpdatePreview()
        {
            bool valid = TryBuildCustomDuration((int)nudHours.Value, (int)nudMinutes.Value, out var dur);
            selected = dur;
            btnOk.Enabled = valid;
            if (valid)
            {
                string targetTime = (DateTime.Now + dur).ToString("HH:mm");
                lblPreview.Text = L.T(
                    $"Сон через {FormatDuration(dur)} (примерно в {targetTime})",
                    $"Sleep in {FormatDuration(dur)} (at ~{targetTime})",
                    $"将在 {FormatDuration(dur)} 后（约 {targetTime}）休眠");
                lblPreview.Tag = "accent";
            }
            else
            {
                lblPreview.Text = L.T(
                    "Укажите время не менее 1 минуты.",
                    "Enter at least 1 minute.",
                    "请至少设置 1 分钟。");
                lblPreview.Tag = "muted";
            }
            ThemePalette.Apply(lblPreview);
        }

        nudHours.ValueChanged += (_, _) => UpdatePreview();
        nudMinutes.ValueChanged += (_, _) => UpdatePreview();

        form.Controls.Add(root);
        form.AcceptButton = btnOk;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        UpdatePreview();
        ThemePalette.ClampFormToWorkingArea(form);

        return ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK && selected > TimeSpan.Zero
            ? selected
            : null;
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        int totalMinutes = Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes));
        if (totalMinutes < 60)
            return L.T($"{totalMinutes} мин", $"{totalMinutes} min", $"{totalMinutes} 分钟");

        int hours = totalMinutes / 60;
        int mins = totalMinutes % 60;
        return mins == 0
            ? L.T($"{hours} ч", $"{hours} h", $"{hours} 小时")
            : L.T($"{hours} ч {mins} мин", $"{hours}h {mins}m", $"{hours} 小时 {mins} 分钟");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        _autoProcessTimer.Stop();
        _autoProcessTimer.Dispose();
        if (_active || _autoProcessHoldActive)
        {
            _active = false;
            _autoProcessHoldActive = false;
            _matchedAutoProcessName = null;
            _selectedDuration = null;
            _expiresAtUtc = null;
            _preSleepWarningSent = false;
            ApplyExecutionState();
        }
    }
}
