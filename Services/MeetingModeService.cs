// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Text.Json;
using Microsoft.Win32;

namespace MagicTray;

internal sealed record MeetingModeSnapshot(
    string? PreviousOutputId,
    string? PreviousOutputName,
    string? PreviousInputId,
    string? PreviousInputName,
    int PreviousProfileSlot,
    bool AppliedQuietProfile,
    int? PreviousToastsEnabled,
    bool ChangedDnd);

/// <summary>
/// Reversible Meeting Mode (B4): switches to the chosen headset (output & mic),
/// applies the Quiet profile, suppresses Windows toast notifications (Do Not Disturb),
/// and optionally displays a compact draggable mic-status pill. Restores everything on exit.
/// </summary>
internal sealed class MeetingModeService : IMagicTrayModule
{
    internal const string SnapshotFileName = "meeting_mode_snapshot.json";
    internal static string? SnapshotPathOverrideForTest { get; set; }
    internal static string SnapshotPath => SnapshotPathOverrideForTest ?? AppPaths.GetDataFile(SnapshotFileName);
    internal static Func<int?>? ReadWindowsToastsOverrideForTest { get; set; }
    internal static Action<int?>? WriteWindowsToastsOverrideForTest { get; set; }

    private const string NotificationsSettingsRegPath = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string ToastsEnabledValue = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";
    private const int QuietProfileSlotIndex = 1;

    private readonly Action<string> _notify;
    private readonly Func<int> _getActiveProfileSlot;
    private readonly Action<int, string> _applyProfileSlot;
    private readonly Action _resetActiveProfile;
    private readonly Func<bool> _isMicMuted;
    private readonly Action _toggleMicMute;
    private readonly Func<bool> _isBatterySaverActive;
    private readonly bool _skipAudioHardware;

    private MeetingModeSnapshot? _snapshot;
    private MicMuteIndicatorOverlay? _overlay;
    private bool _active;
    private bool _disposed;

    internal event Action? StateChanged;

    internal MeetingModeService(
        Action<string> notify,
        Func<int> getActiveProfileSlot,
        Action<int, string> applyProfileSlot,
        Action resetActiveProfile,
        Func<bool> isMicMuted,
        Action toggleMicMute,
        Func<bool>? isBatterySaverActive = null,
        bool skipAudioHardwareForTest = false)
    {
        _notify = notify;
        _getActiveProfileSlot = getActiveProfileSlot;
        _applyProfileSlot = applyProfileSlot;
        _resetActiveProfile = resetActiveProfile;
        _isMicMuted = isMicMuted;
        _toggleMicMute = toggleMicMute;
        _isBatterySaverActive = isBatterySaverActive ?? (() => false);
        _skipAudioHardware = skipAudioHardwareForTest;
    }

    public string ModuleId => "meeting_mode";
    public bool IsRunning => _active;
    internal bool IsActive => _active;
    internal MeetingModeSnapshot? ActiveSnapshot => _snapshot;

    public void Start()
    {
        // Strictly on demand.
    }

    public void Stop()
    {
        if (_active)
            Disable(silent: true);
    }

    public void UnloadContent() => CloseOverlay();

    internal static MeetingModeSnapshot CaptureSnapshot(
        string? prevOutId,
        string? prevOutName,
        string? prevInId,
        string? prevInName,
        int prevProfileSlot,
        bool applyQuietProfile,
        int? prevToastsEnabled,
        bool enableDnd) => new(
        PreviousOutputId: prevOutId,
        PreviousOutputName: prevOutName,
        PreviousInputId: prevInId,
        PreviousInputName: prevInName,
        PreviousProfileSlot: prevProfileSlot,
        AppliedQuietProfile: applyQuietProfile,
        PreviousToastsEnabled: prevToastsEnabled,
        ChangedDnd: enableDnd);

    internal static (bool SwitchOutput, bool SwitchInput, bool RestoreQuietProfile, bool RestoreDnd) ComputeRestoreActions(
        MeetingModeSnapshot snapshot)
        => (
            SwitchOutput: !string.IsNullOrWhiteSpace(snapshot.PreviousOutputId) || !string.IsNullOrWhiteSpace(snapshot.PreviousOutputName),
            SwitchInput: !string.IsNullOrWhiteSpace(snapshot.PreviousInputId) || !string.IsNullOrWhiteSpace(snapshot.PreviousInputName),
            RestoreQuietProfile: snapshot.AppliedQuietProfile,
            RestoreDnd: snapshot.ChangedDnd);

    internal static bool ShouldRestoreProfileOnExit(
        MeetingModeSnapshot snapshot,
        int currentActiveProfileSlot,
        bool isBatterySaverActive = false)
        => snapshot.AppliedQuietProfile
           && !isBatterySaverActive
           && currentActiveProfileSlot == QuietProfileSlotIndex;

    private static void SaveSnapshot(MeetingModeSnapshot snapshot)
    {
        try
        {
            string json = JsonSerializer.Serialize(snapshot);
            AtomicFileWriter.WriteAllTextAtomic(SnapshotPath, json);
        }
        catch (Exception ex)
        {
            AppLog.Error("MeetingMode: failed to persist snapshot", ex);
        }
    }

    private static void DeleteSnapshot()
    {
        try
        {
            AtomicFileWriter.DeleteWithBackup(SnapshotPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("MeetingMode: failed to delete snapshot", ex);
        }
    }

    private static MeetingModeSnapshot? TryLoadSnapshot()
    {
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(SnapshotPath, s => !string.IsNullOrWhiteSpace(s));
            if (string.IsNullOrWhiteSpace(json))
                return null;
            return JsonSerializer.Deserialize<MeetingModeSnapshot>(json);
        }
        catch (Exception ex)
        {
            AppLog.Error("MeetingMode: failed to load snapshot", ex);
            return null;
        }
    }

    internal bool RecoverFromUncleanShutdownIfNeeded()
    {
        if (_disposed || _active)
            return false;

        var snap = TryLoadSnapshot();
        if (snap is null)
            return false;

        try
        {
            RestoreFromSnapshot(snap);
            AppLog.Info("MeetingMode: recovered state after unclean shutdown.");
            return true;
        }
        finally
        {
            DeleteSnapshot();
        }
    }

    private void RestoreFromSnapshot(MeetingModeSnapshot snap)
    {
        var restore = ComputeRestoreActions(snap);
        if (!_skipAudioHardware)
        {
            if (restore.SwitchOutput)
            {
                var outputs = AudioOutputSwitchService.ListActiveRenderEndpoints(out _);
                var prevOut = AudioDeviceWatcherService.FindMatchingOutput(outputs, snap.PreviousOutputId, snap.PreviousOutputName);
                if (prevOut is not null)
                    _ = AudioOutputSwitchService.TrySetDefaultRenderById(prevOut.Id);
            }
            if (restore.SwitchInput)
            {
                var inputs = AudioInputSwitchService.ListActiveCaptureEndpoints(out _);
                var prevIn = AudioDeviceWatcherService.FindMatchingInput(inputs, snap.PreviousInputId, snap.PreviousInputName);
                if (prevIn is not null)
                    _ = AudioInputSwitchService.TrySetDefaultCaptureById(prevIn.Id);
            }
        }

        if (ShouldRestoreProfileOnExit(snap, _getActiveProfileSlot(), _isBatterySaverActive()))
        {
            if (snap.PreviousProfileSlot >= 0)
                _applyProfileSlot(snap.PreviousProfileSlot, L.T("Возврат после созвона", "Meeting Exit", "会议结束恢复"));
            else
                _resetActiveProfile();
        }

        if (restore.RestoreDnd)
            WriteWindowsToastsEnabled(snap.PreviousToastsEnabled);
    }

    internal bool Toggle()
    {
        if (_active)
        {
            Disable(silent: false);
            return false;
        }
        Enable(silent: false);
        return true;
    }

    internal void Enable(bool silent = false)
    {
        if (_disposed || _active)
            return;

        IReadOnlyList<AudioOutputEndpoint> outputs = [];
        string? curOutId = null;
        string? curInId = null;
        IReadOnlyList<AudioInputEndpoint> inputs = [];
        if (!_skipAudioHardware)
        {
            outputs = AudioOutputSwitchService.ListActiveRenderEndpoints(out curOutId);
            inputs = AudioInputSwitchService.ListActiveCaptureEndpoints(out curInId);
        }
        var prevOut = outputs.FirstOrDefault(e => string.Equals(e.Id, curOutId, StringComparison.OrdinalIgnoreCase));
        var prevIn = inputs.FirstOrDefault(e => string.Equals(e.Id, curInId, StringComparison.OrdinalIgnoreCase));

        int prevProfile = _getActiveProfileSlot();
        int? prevToasts = ReadWindowsToastsEnabled();
        bool useQuiet = HardwareSettings.MeetingUseQuietProfile;
        bool useDnd = HardwareSettings.MeetingEnableDnd;

        _snapshot = CaptureSnapshot(
            prevOut?.Id ?? curOutId,
            prevOut?.FriendlyName,
            prevIn?.Id ?? curInId,
            prevIn?.FriendlyName,
            prevProfile,
            useQuiet,
            prevToasts,
            useDnd);
        SaveSnapshot(_snapshot);

        // 1. Switch to preferred headset output & mic (ID match with normalized-name fallback for Bluetooth).
        if (!_skipAudioHardware)
        {
            var targetOut = AudioDeviceWatcherService.FindMatchingOutput(
                outputs,
                HardwareSettings.MeetingPreferredOutputId,
                HardwareSettings.MeetingPreferredOutputName);
            if (targetOut is not null && !string.Equals(targetOut.Id, curOutId, StringComparison.OrdinalIgnoreCase))
                _ = AudioOutputSwitchService.TrySetDefaultRenderById(targetOut.Id);

            var targetIn = AudioDeviceWatcherService.FindMatchingInput(
                inputs,
                HardwareSettings.MeetingPreferredInputId,
                HardwareSettings.MeetingPreferredInputName);
            if (targetIn is not null && !string.Equals(targetIn.Id, curInId, StringComparison.OrdinalIgnoreCase))
                _ = AudioInputSwitchService.TrySetDefaultCaptureById(targetIn.Id);
        }

        // 2. Apply Quiet profile.
        if (useQuiet)
            _applyProfileSlot(QuietProfileSlotIndex, L.T("Режим созвона", "Meeting Mode", "会议模式"));

        // 3. Enable Windows Do Not Disturb (suppress toast popups).
        if (useDnd)
            WriteWindowsToastsEnabled(0);

        _active = true;
        SyncOverlay();
        StateChanged?.Invoke();

        if (!silent)
        {
            _notify(L.T(
                "Режим созвона включён (гарнитура, тихий профиль и «Не беспокоить»).",
                "Meeting Mode enabled (headset, quiet profile, and Do Not Disturb).",
                "会议模式已开启（耳机、静音方案与勿扰模式）。"));
        }
    }

    internal void Disable(bool silent = false)
    {
        if (!_active && _snapshot is null)
            return;

        var snap = _snapshot;
        _snapshot = null;
        _active = false;
        CloseOverlay();

        if (snap is not null)
            RestoreFromSnapshot(snap);
        DeleteSnapshot();

        StateChanged?.Invoke();
        if (!silent)
        {
            _notify(L.T(
                "Режим созвона выключен — исходные настройки восстановлены.",
                "Meeting Mode disabled — previous settings restored.",
                "会议模式已关闭 — 已恢复原有设置。"));
        }
    }

    internal void SyncOverlay()
    {
        if (!_active || !HardwareSettings.MeetingShowMicOverlay || _disposed)
        {
            CloseOverlay();
            return;
        }

        bool muted = _isMicMuted();
        int opacity = HardwareSettings.MeetingMicOverlayOpacityPercent;
        if (_overlay is null || _overlay.IsDisposed)
        {
            _overlay = new MicMuteIndicatorOverlay(muted, opacity, _toggleMicMute);
            _overlay.Show();
        }
        else
        {
            _overlay.UpdateState(muted, opacity);
            if (!_overlay.Visible)
                _overlay.Show();
        }
    }

    private void CloseOverlay()
    {
        if (_overlay is null)
            return;
        var old = _overlay;
        _overlay = null;
        try
        {
            if (!old.IsDisposed)
            {
                old.Close();
                old.Dispose();
            }
        }
        catch { }
    }

    private static int? ReadWindowsToastsEnabled()
    {
        if (ReadWindowsToastsOverrideForTest is { } ov)
            return ov();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NotificationsSettingsRegPath);
            object? raw = key?.GetValue(ToastsEnabledValue);
            return raw is null ? null : Convert.ToInt32(raw);
        }
        catch { return null; }
    }

    private static void WriteWindowsToastsEnabled(int? value)
    {
        if (WriteWindowsToastsOverrideForTest is { } ov)
        {
            ov(value);
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(NotificationsSettingsRegPath);
            if (key is null)
                return;
            if (value.HasValue)
                key.SetValue(ToastsEnabledValue, value.Value, RegistryValueKind.DWord);
            else
                key.DeleteValue(ToastsEnabledValue, throwOnMissingValue: false);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_active)
            Disable(silent: true);
        else
            CloseOverlay();
    }
}
