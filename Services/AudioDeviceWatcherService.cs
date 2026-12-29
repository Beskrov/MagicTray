// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MagicTray;

internal sealed record AudioEndpointSnapshot(
    IReadOnlyList<AudioOutputEndpoint> Outputs,
    IReadOnlyList<AudioInputEndpoint> Inputs,
    string? DefaultOutputId,
    string? DefaultInputId,
    long Revision)
{
    internal static readonly AudioEndpointSnapshot Empty = new([], [], null, null, 0);
}

/// <summary>
/// Hardened Core Audio IMMNotificationClient watcher:
/// - callbacks never invoke COM, never Dispose, and never acquire a shared lock (prevents Resume deadlocks);
/// - treats S_FALSE (0x1) as success;
/// - publishes the new immutable snapshot before releasing temporary COM objects;
/// - matches Bluetooth endpoints robustly across regenerated deviceIds via normalized names.
/// </summary>
internal sealed class AudioDeviceWatcherService : IMagicTrayModule
{
    private const int RefreshDebounceMs = 150;
    private static readonly Regex TrailingDupSuffix = new(@"\s*\(\d+\)\s*$", RegexOptions.Compiled);

    private readonly Lock _publishGate = new();
    private readonly NotificationSink _sink;
    private CoreAudio.IMMDeviceEnumerator? _enumerator;
    private AudioEndpointSnapshot _snapshot = AudioEndpointSnapshot.Empty;
    private long _roleRevision;
    private int _refreshScheduled;
    private int _refreshPendingAfterRun;
    private bool _registered;
    private bool _disposed;

    internal event Action<AudioEndpointSnapshot>? SnapshotChanged;

    internal AudioDeviceWatcherService()
    {
        _sink = new NotificationSink(this);
    }

    public string ModuleId => "audio_device_watcher";
    public bool IsRunning => _registered && !_disposed;
    internal long RoleRevision => Volatile.Read(ref _roleRevision);
    internal AudioEndpointSnapshot Snapshot => Volatile.Read(ref _snapshot);

    internal static string NormalizeEndpointName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        string trimmed = TrailingDupSuffix.Replace(name.Trim(), string.Empty).Trim();
        return Regex.Replace(trimmed, @"\s+", " ").ToLowerInvariant();
    }

    internal static AudioOutputEndpoint? FindMatchingOutput(
        IReadOnlyList<AudioOutputEndpoint> endpoints,
        string? preferredId,
        string? preferredName)
    {
        if (endpoints.Count == 0)
            return null;
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            var byId = endpoints.FirstOrDefault(e => string.Equals(e.Id, preferredId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
                return byId;
        }
        string norm = NormalizeEndpointName(preferredName);
        if (norm.Length > 0)
        {
            return endpoints.FirstOrDefault(e => string.Equals(NormalizeEndpointName(e.FriendlyName), norm, StringComparison.Ordinal));
        }
        return null;
    }

    internal static AudioInputEndpoint? FindMatchingInput(
        IReadOnlyList<AudioInputEndpoint> endpoints,
        string? preferredId,
        string? preferredName)
    {
        if (endpoints.Count == 0)
            return null;
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            var byId = endpoints.FirstOrDefault(e => string.Equals(e.Id, preferredId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
                return byId;
        }
        string norm = NormalizeEndpointName(preferredName);
        if (norm.Length > 0)
        {
            return endpoints.FirstOrDefault(e => string.Equals(NormalizeEndpointName(e.FriendlyName), norm, StringComparison.Ordinal));
        }
        return null;
    }

    public void Start()
    {
        if (_disposed || _registered)
            return;

        try
        {
            _enumerator ??= CoreAudio.CreateEnumerator();
            int hr = _enumerator.RegisterEndpointNotificationCallback(_sink);
            if (CoreAudio.IsComSuccess(hr))
                _registered = true;
        }
        catch (Exception ex)
        {
            AppLog.Error("AudioDeviceWatcherService registration failed", ex);
        }

        ScheduleRefresh();
    }

    public void Stop()
    {
        var enumerator = Interlocked.Exchange(ref _enumerator, null);
        bool wasReg = _registered;
        _registered = false;

        if (enumerator is not null)
        {
            if (wasReg)
            {
                try { _ = enumerator.UnregisterEndpointNotificationCallback(_sink); }
                catch { }
            }
            if (Marshal.IsComObject(enumerator))
            {
                try { Marshal.ReleaseComObject(enumerator); }
                catch { }
            }
        }
    }

    public void UnloadContent()
    {
        // No UI tree held.
    }

    internal void NotifyCallbackReceived()
    {
        if (_disposed)
            return;
        Interlocked.Increment(ref _roleRevision);
        ScheduleRefresh();
    }

    internal bool TryPublishSnapshot(AudioEndpointSnapshot next)
    {
        lock (_publishGate)
        {
            if (next.Revision < Volatile.Read(ref _snapshot).Revision)
                return false;
            Volatile.Write(ref _snapshot, next);
        }
        SnapshotChanged?.Invoke(next);
        return true;
    }

    internal void RefreshNow()
    {
        if (_disposed)
            return;

        long rev = Volatile.Read(ref _roleRevision);
        var outputs = AudioOutputSwitchService.ListActiveRenderEndpoints(out string? defOut);
        var inputs = AudioInputSwitchService.ListActiveCaptureEndpoints(out string? defIn);

        // If a newer callback arrived during enumeration, keep the revision check consistent.
        if (Volatile.Read(ref _roleRevision) != rev)
        {
            ScheduleRefresh();
            return;
        }

        var next = new AudioEndpointSnapshot(outputs, inputs, defOut, defIn, rev);
        _ = TryPublishSnapshot(next);
    }

    private void ScheduleRefresh()
    {
        if (_disposed)
            return;
        if (Interlocked.CompareExchange(ref _refreshScheduled, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _refreshPendingAfterRun, 1);
            return;
        }

        _ = Task.Run(async () =>
        {
            bool rerun = false;
            try
            {
                await Task.Delay(RefreshDebounceMs).ConfigureAwait(false);
                Interlocked.Exchange(ref _refreshPendingAfterRun, 0);
                RefreshNow();
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _refreshScheduled, 0);
                rerun = !_disposed && Interlocked.Exchange(ref _refreshPendingAfterRun, 0) != 0;
            }
            if (rerun)
                ScheduleRefresh();
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    private sealed class NotificationSink(AudioDeviceWatcherService owner) : CoreAudio.IMMNotificationClient
    {
        // Strict Rule 15.3: zero COM calls, zero Dispose(), zero shared locks inside callbacks.
        public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
        {
            owner.NotifyCallbackReceived();
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            owner.NotifyCallbackReceived();
            return 0;
        }

        public int OnDeviceRemoved(string pwstrDeviceId)
        {
            owner.NotifyCallbackReceived();
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string? pwstrDefaultDeviceId)
        {
            owner.NotifyCallbackReceived();
            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, CoreAudio.PROPERTYKEY key) => 0;
    }
}
