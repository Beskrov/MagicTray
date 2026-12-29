// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Media;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Stepped-exponential reminder countdown timer adjusted via mouse wheel over the tray icon.
/// Keeps zero active timers when idle (0% background overhead).
/// </summary>
internal sealed class ReminderTimerService : IMagicTrayModule
{
    internal const int CommitDebounceMs = 500;
    internal const int ExpirationToastDurationMs = 7000;

    internal static readonly int[] StepMinutes =
    [
        0, 1, 2, 3, 5, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 360
    ];

    private readonly System.Windows.Forms.Timer _commitTimer;
    private readonly System.Windows.Forms.Timer _countdownTimer;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<string, int> _showToast;
    private readonly Action _playChime;
    private readonly Action? _onStateChanged;

    private bool _active;
    private int _selectedMinutes;
    private DateTime? _expiresAtUtc;
    private bool _hasPendingCommit;
    private int _pendingMinutes;
    private bool _disposed;

    internal ReminderTimerService(
        Action<string, int>? showToast = null,
        Func<DateTime>? utcNow = null,
        Action? playChime = null,
        Action? onStateChanged = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _showToast = showToast ?? DefaultShowToast;
        _playChime = playChime ?? PlayDefaultChime;
        _onStateChanged = onStateChanged;

        _commitTimer = new System.Windows.Forms.Timer { Interval = CommitDebounceMs };
        _commitTimer.Tick += (_, _) => CommitPending();

        _countdownTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _countdownTimer.Tick += (_, _) => CheckTick();
    }

    public string ModuleId => "reminder_timer";
    public bool IsRunning => _active || _hasPendingCommit;
    internal bool IsActive => _active;
    internal bool HasPendingCommit => _hasPendingCommit;
    internal int PendingMinutes => _pendingMinutes;
    internal int SelectedMinutes => _active ? _selectedMinutes : 0;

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

    public void Start()
    {
        // Countdown starts strictly on demand.
    }

    public void Stop() => Stop(silent: true);

    public void UnloadContent()
    {
        // No persistent UI tree to unload.
    }

    internal static int ResolveNextStepMinutes(
        TimeSpan? activeRemaining,
        bool hasPendingCommit,
        int pendingMinutes,
        int wheelDirection)
    {
        double current = hasPendingCommit
            ? pendingMinutes
            : (activeRemaining?.TotalMinutes ?? 0.0);

        if (wheelDirection > 0)
        {
            foreach (int step in StepMinutes)
            {
                if (step > current + 0.001)
                    return step;
            }
            return StepMinutes[^1];
        }

        if (wheelDirection < 0)
        {
            for (int i = StepMinutes.Length - 1; i >= 0; i--)
            {
                if (StepMinutes[i] < current - 0.001)
                    return StepMinutes[i];
            }
            return StepMinutes[0];
        }

        return hasPendingCommit ? pendingMinutes : (int)Math.Round(Math.Max(0.0, current));
    }

    internal static string FormatStepDuration(int minutes)
    {
        if (minutes <= 0)
            return L.T("выкл", "off", "关闭");
        if (minutes < 60)
            return L.T($"{minutes} мин", $"{minutes} min", $"{minutes} 分钟");
        if (minutes == 90)
            return L.T("1,5 ч", "1.5 h", "1.5 小时");
        int hours = minutes / 60;
        return L.T($"{hours} ч", $"{hours} h", $"{hours} 小时");
    }

    internal static string FormatRemainingCountdown(TimeSpan remaining)
    {
        int totalSeconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int seconds = totalSeconds % 60;
        return hours > 0
            ? $"{hours}:{minutes:00}:{seconds:00}"
            : $"{minutes:00}:{seconds:00}";
    }

    internal string? FormatRemainingForTray()
    {
        if (!_active || Remaining is not { } left || left <= TimeSpan.Zero)
            return null;
        return FormatRemainingCountdown(left);
    }

    internal void AdjustByWheelStep(int wheelDirection)
    {
        if (_disposed || wheelDirection == 0)
            return;

        int next = ResolveNextStepMinutes(Remaining, _hasPendingCommit, _pendingMinutes, wheelDirection);
        _pendingMinutes = next;
        _hasPendingCommit = true;

        _commitTimer.Stop();
        _commitTimer.Interval = CommitDebounceMs;
        _commitTimer.Start();

        string label = FormatStepDuration(next);
        _showToast(
            L.T($"⏱ Напоминание: {label}", $"⏱ Reminder: {label}", $"⏱ 提醒：{label}"),
            ToastPopup.DefaultQuickDurationMs);
        _onStateChanged?.Invoke();
    }

    internal void CommitPending()
    {
        _commitTimer.Stop();
        if (!_hasPendingCommit || _disposed)
            return;

        int targetMinutes = _pendingMinutes;
        _hasPendingCommit = false;

        if (targetMinutes <= 0)
        {
            Stop(silent: true);
            return;
        }

        _selectedMinutes = targetMinutes;
        _expiresAtUtc = _utcNow() + TimeSpan.FromMinutes(targetMinutes);
        _active = true;
        _countdownTimer.Start();
        _onStateChanged?.Invoke();
    }

    internal void Stop(bool silent = false)
    {
        bool wasActive = _active || _hasPendingCommit;
        _commitTimer.Stop();
        _countdownTimer.Stop();
        _hasPendingCommit = false;
        _pendingMinutes = 0;
        _active = false;
        _selectedMinutes = 0;
        _expiresAtUtc = null;

        if (wasActive && !silent && !_disposed)
        {
            _showToast(
                L.T("Таймер-напоминалка отменён.", "Reminder timer cancelled.", "倒计时提醒已取消。"),
                ToastPopup.DefaultQuickDurationMs);
        }
        _onStateChanged?.Invoke();
    }

    internal void CheckTick()
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession())
            return;

        if (!_active || !_expiresAtUtc.HasValue)
        {
            _countdownTimer.Stop();
            return;
        }

        if (_utcNow() >= _expiresAtUtc.Value)
        {
            int finishedMinutes = _selectedMinutes;
            _active = false;
            _selectedMinutes = 0;
            _expiresAtUtc = null;
            _countdownTimer.Stop();

            try { _playChime(); }
            catch { }

            string dur = FormatStepDuration(finishedMinutes);
            _showToast(
                L.T($"⏱ Время вышло! Напоминание ({dur})", $"⏱ Time's up! Reminder ({dur})", $"⏱ 时间到！提醒（{dur}）"),
                ExpirationToastDurationMs);
            _onStateChanged?.Invoke();
        }
    }

    private static void DefaultShowToast(string text, int durationMs)
        => ToastPopup.Show("MagicTray", text, ToastIconKind.Timer, accentOverride: null, durationMs: durationMs);

    private static void PlayDefaultChime() => SystemSounds.Asterisk.Play();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _commitTimer.Stop();
        _commitTimer.Dispose();
        _countdownTimer.Stop();
        _countdownTimer.Dispose();
    }
}
