// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Globalization;

namespace MagicTray;

internal readonly record struct ScreenOnSnapshot(
    TimeSpan TodayTotal,
    TimeSpan TodayOnBattery,
    TimeSpan CurrentBatteryCycle,
    TimeSpan TodayOnAc,
    bool IsDisplayOn,
    bool IsOnBattery,
    int? UnplugBatteryPercent);

/// <summary>
/// Event-driven Screen-On Time tracker based on GUID_CONSOLE_DISPLAY_STATE, AC/DC transitions,
/// and Suspend/Resume events (0% background polling overhead).
/// </summary>
internal sealed class ScreenOnTimeService
{
    private readonly Lock _gate = new();
    private readonly Func<DateTime> _utcNow;
    private readonly bool _persistToSettings;

    private DateOnly _day;
    private TimeSpan _todayOnBattery;
    private TimeSpan _todayOnAc;
    private TimeSpan _currentBatteryCycle;
    private int? _unplugBatteryPercent;
    private bool _isDisplayOn = true;
    private bool _isOnBattery;
    private bool _isSuspended;
    private DateTime? _segmentStartedUtc;

    internal ScreenOnTimeService(
        Func<DateTime>? utcNow = null,
        bool initialOnBattery = false,
        bool persistToSettings = true)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _persistToSettings = persistToSettings;
        _isOnBattery = initialOnBattery;
        DateTime nowUtc = _utcNow();
        _day = DateOnly.FromDateTime(nowUtc.ToLocalTime());

        if (_persistToSettings)
            LoadStateLocked(nowUtc);

        _segmentStartedUtc = _isDisplayOn && !_isSuspended ? nowUtc : null;
    }

    internal void OnDisplayStateChanged(int consoleDisplayState)
    {
        // GUID_CONSOLE_DISPLAY_STATE: 0 = Off, 1 = On, 2 = Dimmed (treated as On).
        bool isOn = consoleDisplayState != 0;
        lock (_gate)
        {
            DateTime nowUtc = _utcNow();
            FlushLocked(nowUtc);
            _isDisplayOn = isOn;
            _segmentStartedUtc = _isDisplayOn && !_isSuspended ? nowUtc : null;
        }
    }

    internal void OnPowerSourceChanged(bool onBattery, int? batteryPercent = null)
    {
        bool shouldPersist;
        lock (_gate)
        {
            DateTime nowUtc = _utcNow();
            FlushLocked(nowUtc);

            bool changed = _isOnBattery != onBattery;
            if (changed)
            {
                _isOnBattery = onBattery;
                if (onBattery)
                {
                    _currentBatteryCycle = TimeSpan.Zero;
                    _unplugBatteryPercent = batteryPercent;
                }
                else
                {
                    _unplugBatteryPercent = null;
                }
            }
            else if (onBattery && !_unplugBatteryPercent.HasValue && batteryPercent.HasValue)
            {
                _unplugBatteryPercent = batteryPercent;
            }

            _segmentStartedUtc = _isDisplayOn && !_isSuspended ? nowUtc : null;
            shouldPersist = changed && _persistToSettings;
            if (shouldPersist)
                SaveStateLocked();
        }
    }

    internal void OnSuspend()
    {
        lock (_gate)
        {
            DateTime nowUtc = _utcNow();
            FlushLocked(nowUtc);
            _isSuspended = true;
            _segmentStartedUtc = null;
            if (_persistToSettings)
                SaveStateLocked();
        }
    }

    internal void OnResume(bool onBattery)
    {
        lock (_gate)
        {
            DateTime nowUtc = _utcNow();
            EnsureDayLocked(nowUtc);
            _isSuspended = false;
            if (_isOnBattery != onBattery)
            {
                _isOnBattery = onBattery;
                if (onBattery)
                    _currentBatteryCycle = TimeSpan.Zero;
                else
                    _unplugBatteryPercent = null;
            }
            _segmentStartedUtc = _isDisplayOn ? nowUtc : null;
        }
    }

    internal ScreenOnSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            DateTime nowUtc = _utcNow();
            FlushLocked(nowUtc);
            return new ScreenOnSnapshot(
                TodayTotal: _todayOnBattery + _todayOnAc,
                TodayOnBattery: _todayOnBattery,
                CurrentBatteryCycle: _currentBatteryCycle,
                TodayOnAc: _todayOnAc,
                IsDisplayOn: _isDisplayOn && !_isSuspended,
                IsOnBattery: _isOnBattery,
                UnplugBatteryPercent: _unplugBatteryPercent);
        }
    }

    internal void SaveState()
    {
        if (!_persistToSettings)
            return;
        lock (_gate)
        {
            FlushLocked(_utcNow());
            SaveStateLocked();
        }
    }

    internal void LoadState()
    {
        if (!_persistToSettings)
            return;
        lock (_gate)
        {
            LoadStateLocked(_utcNow());
        }
    }

    private void FlushLocked(DateTime nowUtc)
    {
        EnsureDayLocked(nowUtc);
        if (_segmentStartedUtc is not { } startedUtc || _isSuspended || !_isDisplayOn)
            return;

        TimeSpan delta = nowUtc - startedUtc;
        _segmentStartedUtc = nowUtc;
        if (delta <= TimeSpan.Zero)
            return;

        if (_isOnBattery)
        {
            _todayOnBattery += delta;
            _currentBatteryCycle += delta;
        }
        else
        {
            _todayOnAc += delta;
        }
    }

    private void EnsureDayLocked(DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc.ToLocalTime());
        if (today == _day)
            return;

        _day = today;
        _todayOnBattery = TimeSpan.Zero;
        _todayOnAc = TimeSpan.Zero;
    }

    private void SaveStateLocked()
    {
        try
        {
            HardwareSettings.ScreenOnTimeState = SerializeState(
                _day,
                _todayOnBattery,
                _todayOnAc,
                _currentBatteryCycle,
                _unplugBatteryPercent);
        }
        catch { }
    }

    private void LoadStateLocked(DateTime nowUtc)
    {
        try
        {
            if (!TryParseState(
                    HardwareSettings.ScreenOnTimeState,
                    out var savedDay,
                    out var bat,
                    out var ac,
                    out var cycle,
                    out var unplugPct))
                return;

            var today = DateOnly.FromDateTime(nowUtc.ToLocalTime());
            _day = today;
            if (savedDay == today)
            {
                _todayOnBattery = bat;
                _todayOnAc = ac;
            }
            else
            {
                _todayOnBattery = TimeSpan.Zero;
                _todayOnAc = TimeSpan.Zero;
            }

            if (_isOnBattery)
            {
                _currentBatteryCycle = cycle;
                _unplugBatteryPercent = unplugPct;
            }
        }
        catch { }
    }

    internal static string SerializeState(
        DateOnly day,
        TimeSpan todayOnBattery,
        TimeSpan todayOnAc,
        TimeSpan currentBatteryCycle,
        int? unplugBatteryPercent)
    {
        long batSec = Math.Max(0, (long)Math.Floor(todayOnBattery.TotalSeconds));
        long acSec = Math.Max(0, (long)Math.Floor(todayOnAc.TotalSeconds));
        long cycleSec = Math.Max(0, (long)Math.Floor(currentBatteryCycle.TotalSeconds));
        string pct = unplugBatteryPercent is >= 0 and <= 100
            ? unplugBatteryPercent.Value.ToString(CultureInfo.InvariantCulture)
            : "";
        return string.Join(
            '|',
            day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            batSec.ToString(CultureInfo.InvariantCulture),
            acSec.ToString(CultureInfo.InvariantCulture),
            cycleSec.ToString(CultureInfo.InvariantCulture),
            pct);
    }

    internal static bool TryParseState(
        string? raw,
        out DateOnly day,
        out TimeSpan todayOnBattery,
        out TimeSpan todayOnAc,
        out TimeSpan currentBatteryCycle,
        out int? unplugBatteryPercent)
    {
        day = default;
        todayOnBattery = TimeSpan.Zero;
        todayOnAc = TimeSpan.Zero;
        currentBatteryCycle = TimeSpan.Zero;
        unplugBatteryPercent = null;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string[] parts = raw.Split('|');
        if (parts.Length < 4)
            return false;
        if (!DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            return false;
        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long batSec) || batSec < 0)
            return false;
        if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long acSec) || acSec < 0)
            return false;
        if (!long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long cycleSec) || cycleSec < 0)
            return false;

        todayOnBattery = TimeSpan.FromSeconds(batSec);
        todayOnAc = TimeSpan.FromSeconds(acSec);
        currentBatteryCycle = TimeSpan.FromSeconds(cycleSec);
        if (parts.Length >= 5
            && int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct)
            && pct is >= 0 and <= 100)
        {
            unplugBatteryPercent = pct;
        }
        return true;
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
            return L.T("0 мин", "0 min", "0 分钟");

        int totalMinutes = (int)Math.Floor(duration.TotalMinutes);
        if (totalMinutes < 1)
            return L.T("<1 мин", "<1 min", "<1 分钟");
        if (totalMinutes < 60)
            return L.T($"{totalMinutes} мин", $"{totalMinutes} min", $"{totalMinutes} 分钟");

        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        return minutes == 0
            ? L.T($"{hours} ч", $"{hours} h", $"{hours} 小时")
            : L.T($"{hours} ч {minutes} мин", $"{hours}h {minutes}m", $"{hours} 小时 {minutes} 分钟");
    }
}
