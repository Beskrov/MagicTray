// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

internal enum PrivacyResourceKind
{
    Camera,
    Microphone
}

internal sealed record PrivacyAccessEntry(
    PrivacyResourceKind Kind,
    string RawKey,
    string DisplayName,
    string? ExecutablePath,
    DateTime? LastUsedStartLocal,
    DateTime? LastUsedStopLocal,
    bool IsCurrentlyActive);

/// <summary>
/// Passive camera & microphone access history from Windows ConsentStore (zero UAC).
/// Optional real-time alert watcher uses RegNotifyChangeKeyValue (strictly event-driven, 0% idle CPU).
/// </summary>
internal sealed class PrivacyAccessHistoryService : IMagicTrayModule
{
    private const string ConsentRoot = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    private const string WebcamSubPath = ConsentRoot + @"\webcam";
    private const string MicrophoneSubPath = ConsentRoot + @"\microphone";
    private const uint RegNotifyChangeName = 0x00000001;
    private const uint RegNotifyChangeLastSet = 0x00000004;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        SafeWaitHandle hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);

    private readonly Lock _lifecycleGate = new();
    private readonly Action<PrivacyAccessEntry>? _onActiveDetected;
    private CancellationTokenSource? _watchCts;
    private Thread? _watchThread;
    private ManualResetEvent? _stopEvent;
    private bool _running;
    private bool _disposed;

    internal PrivacyAccessHistoryService(Action<PrivacyAccessEntry>? onActiveDetected = null)
    {
        _onActiveDetected = onActiveDetected;
    }

    public string ModuleId => "privacy_access_history";
    public bool IsRunning => _running && !_disposed;

    public void Start()
    {
        CancellationTokenSource cts;
        ManualResetEvent stopEv;
        Thread thread;
        lock (_lifecycleGate)
        {
            if (_disposed || _running || !HardwareSettings.PrivacyAccessAlertsEnabled)
                return;

            _running = true;
            var initialKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in ReadHistory().Where(e => e.IsCurrentlyActive))
                initialKnown.Add($"{entry.Kind}:{entry.RawKey}");

            cts = new CancellationTokenSource();
            stopEv = new ManualResetEvent(false);
            _watchCts = cts;
            _stopEvent = stopEv;

            thread = new Thread(() => WatchLoop(cts, stopEv, initialKnown))
            {
                IsBackground = true,
                Name = "MagicTray.ConsentStoreWatcher"
            };
            _watchThread = thread;
        }

        try
        {
            thread.Start();
        }
        catch
        {
            lock (_lifecycleGate)
            {
                if (ReferenceEquals(_watchThread, thread))
                {
                    _running = false;
                    _watchThread = null;
                    _watchCts = null;
                    _stopEvent = null;
                }
            }
            try { stopEv.Dispose(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        ManualResetEvent? stopEv;
        Thread? thread;
        lock (_lifecycleGate)
        {
            if (!_running)
                return;
            _running = false;
            cts = _watchCts;
            _watchCts = null;
            stopEv = _stopEvent;
            _stopEvent = null;
            thread = _watchThread;
            _watchThread = null;
        }

        // Do not dispose cts/stopEv here: WatchLoop owns and disposes them in its finally block
        // so a thread delayed past Join(500) can never hit ObjectDisposedException.
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { stopEv?.Set(); } catch (ObjectDisposedException) { }
        try { thread?.Join(500); } catch { }
    }

    public void UnloadContent()
    {
        // No UI tree held.
    }

    internal static string FormatAppDisplayName(string subKeyName, bool isNonPackaged, out string? exePath)
    {
        exePath = null;
        if (string.IsNullOrWhiteSpace(subKeyName))
            return L.T("Неизвестно", "Unknown", "未知");

        if (isNonPackaged)
        {
            string decoded = subKeyName.Replace('#', '\\');
            exePath = decoded;
            string fileName = Path.GetFileNameWithoutExtension(decoded);
            return string.IsNullOrWhiteSpace(fileName) ? decoded : fileName;
        }

        // Strip trailing publisher hash suffix (e.g. Microsoft.WindowsCamera_8wekyb3d8bbwe).
        int us = subKeyName.LastIndexOf('_');
        string clean = us > 0 ? subKeyName[..us] : subKeyName;
        int dot = clean.LastIndexOf('.');
        if (dot >= 0 && dot < clean.Length - 1)
            clean = clean[(dot + 1)..];
        return clean;
    }

    internal static PrivacyAccessEntry ParseConsentStoreEntry(
        string subKeyName,
        bool isNonPackaged,
        long startFileTime,
        long stopFileTime,
        PrivacyResourceKind kind)
    {
        string display = FormatAppDisplayName(subKeyName, isNonPackaged, out string? exePath);
        DateTime? startLocal = startFileTime > 0 ? SafeFromFileTime(startFileTime) : null;
        DateTime? stopLocal = stopFileTime > 0 ? SafeFromFileTime(stopFileTime) : null;
        bool active = startFileTime > 0 && stopFileTime == 0;
        return new PrivacyAccessEntry(kind, subKeyName, display, exePath, startLocal, stopLocal, active);
    }

    private static DateTime? SafeFromFileTime(long fileTime)
    {
        try { return DateTime.FromFileTimeUtc(fileTime).ToLocalTime(); }
        catch { return null; }
    }

    internal static IReadOnlyList<PrivacyAccessEntry> ReadHistory()
    {
        var list = new List<PrivacyAccessEntry>();
        ReadBranch(WebcamSubPath, PrivacyResourceKind.Camera, list);
        ReadBranch(MicrophoneSubPath, PrivacyResourceKind.Microphone, list);
        return list
            .Where(e => e.LastUsedStartLocal.HasValue || e.IsCurrentlyActive)
            .OrderByDescending(e => e.IsCurrentlyActive)
            .ThenByDescending(e => e.LastUsedStartLocal ?? DateTime.MinValue)
            .ToArray();
    }

    private static void ReadBranch(string path, PrivacyResourceKind kind, List<PrivacyAccessEntry> target)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(path);
            if (root is null)
                return;

            foreach (string name in root.GetSubKeyNames())
            {
                if (string.Equals(name, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using var nonPkg = root.OpenSubKey(name);
                    if (nonPkg is null)
                        continue;
                    foreach (string appKey in nonPkg.GetSubKeyNames())
                        AddEntry(nonPkg, appKey, isNonPackaged: true, kind, target);
                }
                else
                {
                    AddEntry(root, name, isNonPackaged: false, kind, target);
                }
            }
        }
        catch { }
    }

    private static void AddEntry(RegistryKey parent, string subName, bool isNonPackaged, PrivacyResourceKind kind, List<PrivacyAccessEntry> target)
    {
        try
        {
            using var sub = parent.OpenSubKey(subName);
            if (sub is null)
                return;
            long start = ConvertToInt64(sub.GetValue("LastUsedTimeStart"));
            long stop = ConvertToInt64(sub.GetValue("LastUsedTimeStop"));
            target.Add(ParseConsentStoreEntry(subName, isNonPackaged, start, stop, kind));
        }
        catch { }
    }

    private static long ConvertToInt64(object? raw)
    {
        if (raw is null)
            return 0;
        try { return Convert.ToInt64(raw); }
        catch { return 0; }
    }

    private void WatchLoop(CancellationTokenSource cts, ManualResetEvent stopEvent, HashSet<string> knownActiveKeys)
    {
        var token = cts.Token;
        RegistryKey? camKey = null;
        RegistryKey? micKey = null;
        using var camEvent = new AutoResetEvent(false);
        using var micEvent = new AutoResetEvent(false);
        try
        {
            camKey = Registry.CurrentUser.OpenSubKey(WebcamSubPath);
            micKey = Registry.CurrentUser.OpenSubKey(MicrophoneSubPath);

            var waits = new WaitHandle[] { stopEvent, camEvent, micEvent };
            uint filter = RegNotifyChangeName | RegNotifyChangeLastSet;

            while (!token.IsCancellationRequested)
            {
                bool anyRegistered = false;
                if (camKey is not null)
                    anyRegistered |= RegNotifyChangeKeyValue(camKey.Handle, true, filter, camEvent.SafeWaitHandle, true) == 0;
                if (micKey is not null)
                    anyRegistered |= RegNotifyChangeKeyValue(micKey.Handle, true, filter, micEvent.SafeWaitHandle, true) == 0;

                if (!anyRegistered)
                    break;

                int idx = WaitHandle.WaitAny(waits);
                if (idx == 0 || token.IsCancellationRequested)
                    break;

                if (!SessionContext.IsActiveConsoleSession())
                    continue;

                var current = ReadHistory();
                var nowActiveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in current)
                {
                    if (!entry.IsCurrentlyActive)
                        continue;
                    string key = $"{entry.Kind}:{entry.RawKey}";
                    nowActiveKeys.Add(key);
                    if (knownActiveKeys.Add(key)
                        && !entry.DisplayName.Contains("MagicTray", StringComparison.OrdinalIgnoreCase))
                    {
                        _onActiveDetected?.Invoke(entry);
                    }
                }
                knownActiveKeys.IntersectWith(nowActiveKeys);
            }
        }
        catch { }
        finally
        {
            try { camKey?.Dispose(); } catch { }
            try { micKey?.Dispose(); } catch { }
            try { stopEvent.Dispose(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }
}
