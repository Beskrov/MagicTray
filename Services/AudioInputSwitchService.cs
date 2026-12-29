// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

internal sealed record AudioInputEndpoint(string Id, string FriendlyName, bool IsMuted);

internal sealed record AudioInputSwitchResult(
    AudioSwitchStatus Status,
    AudioInputEndpoint? ActiveEndpoint,
    IReadOnlyList<AudioInputEndpoint> Endpoints,
    int ActiveIndex,
    string? ErrorMessage = null);

/// <summary>
/// Fast cyclic switcher for Windows audio capture (microphone) devices.
/// Maintains an independent session from AudioOutputSwitchService, switches all 3 roles,
/// wraps GetMute() against Bluetooth Hands-Free COM errors, and never wakes a sleeping dGPU.
/// </summary>
internal static class AudioInputSwitchService
{
    private const long SessionWindowMs = 2500;
    private const int ApplyDebounceMs = 130;

    private static readonly Lock SessionGate = new();
    private static readonly SemaphoreSlim ApplyGate = new(1, 1);
    private static IReadOnlyList<AudioInputEndpoint> _sessionEndpoints = [];
    private static int _sessionActiveIndex = -1;
    private static long _sessionLastTick;
    private static CancellationTokenSource? _applyDebounceCts;
    private static long _applyGeneration;

    internal static Action? AfterDefaultInputChanged;

    internal static IReadOnlyList<AudioInputEndpoint> ListActiveCaptureEndpoints(out string? defaultId)
    {
        defaultId = null;
        var (sorted, _, err) = ProbeCaptureEndpoints(out defaultId);
        return err is null ? sorted : [];
    }

    internal static bool TrySetDefaultCaptureById(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return false;
        CoreAudio.IPolicyConfig? policy = null;
        try
        {
            policy = CoreAudio.CreatePolicyConfig();
            int c = policy.SetDefaultEndpoint(endpointId, CoreAudio.RoleConsole);
            int m = policy.SetDefaultEndpoint(endpointId, CoreAudio.RoleMultimedia);
            int cm = policy.SetDefaultEndpoint(endpointId, CoreAudio.RoleCommunications);
            if (!CoreAudio.IsComSuccess(c) && !CoreAudio.IsComSuccess(m) && !CoreAudio.IsComSuccess(cm))
                return false;
            try { AfterDefaultInputChanged?.Invoke(); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("TrySetDefaultCaptureById failed", ex);
            return false;
        }
        finally
        {
            ReleaseCom(policy);
        }
    }

    /// <summary>
    /// Toggles mute across every active capture endpoint in Windows without waking a sleeping dGPU.
    /// If at least one microphone is unmuted, mutes all; otherwise unmutes all.
    /// </summary>
    internal static (int TotalCount, bool MutedNow) ToggleMuteAllCaptureEndpoints(Action<string>? onError = null)
    {
        var endpoints = ListActiveCaptureEndpoints(out _);
        if (endpoints.Count == 0)
        {
            onError?.Invoke(L.T("Активные микрофоны не найдены.", "No active microphone devices found.", "未检测到可用的麦克风设备。"));
            return (0, false);
        }

        bool targetMute = endpoints.Any(e => !e.IsMuted);
        int changed = SetAllCaptureMuted(targetMute, out int total);
        if (changed == 0 && total == 0)
        {
            onError?.Invoke(L.T("Не удалось изменить состояние микрофонов.", "Could not change microphone mute state.", "无法切换麦克风静音状态。"));
            return (0, false);
        }

        return (total, targetMute);
    }

    internal static int SetAllCaptureMuted(bool mute, out int totalCount)
    {
        totalCount = 0;
        int changed = 0;
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        IntPtr collectionPtr = IntPtr.Zero;
        CoreAudio.IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            int hr = enumerator.EnumAudioEndpoints(CoreAudio.DataFlowCapture, CoreAudio.DeviceStateActive, out collectionPtr);
            if (!CoreAudio.IsComSuccess(hr) || collectionPtr == IntPtr.Zero)
                return 0;

            collection = Marshal.GetObjectForIUnknown(collectionPtr) as CoreAudio.IMMDeviceCollection;
            if (collection is null || !CoreAudio.IsComSuccess(collection.GetCount(out uint count)))
                return 0;

            totalCount = (int)count;
            for (uint i = 0; i < count; i++)
            {
                CoreAudio.IMMDevice? dev = null;
                object? volObj = null;
                try
                {
                    if (!CoreAudio.IsComSuccess(collection.Item(i, out dev)) || dev is null)
                        continue;
                    var iid = CoreAudio.AudioEndpointVolumeId;
                    if (CoreAudio.IsComSuccess(dev.Activate(ref iid, CoreAudio.ClsCtxInprocServer, IntPtr.Zero, out volObj))
                        && volObj is CoreAudio.IAudioEndpointVolume vol)
                    {
                        if (CoreAudio.IsComSuccess(vol.SetMute(mute, IntPtr.Zero)))
                            changed++;
                    }
                }
                catch
                {
                    // Bluetooth Hands-Free devices can reject SetMute(); skip gracefully.
                }
                finally
                {
                    ReleaseCom(volObj);
                    ReleaseCom(dev);
                }
            }

            if (changed > 0)
            {
                try { AfterDefaultInputChanged?.Invoke(); } catch { }
            }
            return changed;
        }
        catch (Exception ex)
        {
            AppLog.Error("SetAllCaptureMuted failed", ex);
            return changed;
        }
        finally
        {
            ReleaseCom(collection);
            if (collectionPtr != IntPtr.Zero)
                Marshal.Release(collectionPtr);
            ReleaseCom(enumerator);
        }
    }

    internal static string FormatOsdList(IReadOnlyList<AudioInputEndpoint> endpoints, int activeIndex, int maxVisible = 5)
    {
        if (endpoints.Count == 0)
            return string.Empty;

        int clampedMax = Math.Max(1, maxVisible);
        int count = endpoints.Count;
        int start = 0;
        int take = count;
        if (count > clampedMax)
        {
            take = clampedMax;
            int safeActive = Math.Clamp(activeIndex, 0, count - 1);
            start = Math.Clamp(safeActive - (clampedMax / 2), 0, count - clampedMax);
        }

        string mutedSuffix = L.T(" [выкл]", " [muted]", " [静音]");
        var lines = new List<string>(take);
        for (int i = 0; i < take; i++)
        {
            int idx = start + i;
            var ep = endpoints[idx];
            string marker = idx == activeIndex ? "▸ " : "   ";
            string name = ep.FriendlyName.Length > 38 ? ep.FriendlyName[..37].TrimEnd() + "…" : ep.FriendlyName;
            lines.Add(marker + name + (ep.IsMuted ? mutedSuffix : string.Empty));
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal static AudioInputSwitchResult CycleDefaultInputFast(Action<string>? onError = null)
    {
        AudioInputEndpoint? pendingTarget = null;
        IReadOnlyList<AudioInputEndpoint> resultEndpoints;
        int nextIdx;
        long gen;

        long now = Environment.TickCount64;
        lock (SessionGate)
        {
            bool hasPending = _applyDebounceCts is not null;
            if (_sessionEndpoints.Count >= 2 && (hasPending || now - _sessionLastTick < SessionWindowMs))
            {
                _sessionActiveIndex = AudioOutputSwitchService.AdvanceSessionIndex(_sessionActiveIndex, _sessionEndpoints.Count);
                _sessionLastTick = now;
                resultEndpoints = _sessionEndpoints;
                nextIdx = _sessionActiveIndex;
                pendingTarget = _sessionEndpoints[nextIdx];
            }
            else
            {
                var (sorted, initialNext, err) = ProbeCaptureEndpoints();
                if (err is not null)
                    return new AudioInputSwitchResult(AudioSwitchStatus.Failed, null, [], -1, err);
                if (sorted.Count == 0)
                {
                    return new AudioInputSwitchResult(
                        AudioSwitchStatus.NoOutputs,
                        null,
                        [],
                        -1,
                        L.T("Активные микрофоны не найдены.", "No active microphone devices found.", "未检测到可用的麦克风设备。"));
                }
                if (sorted.Count == 1)
                {
                    _sessionEndpoints = sorted;
                    _sessionActiveIndex = 0;
                    _sessionLastTick = now;
                    return new AudioInputSwitchResult(AudioSwitchStatus.SingleOutput, sorted[0], sorted, 0);
                }

                _sessionEndpoints = sorted;
                _sessionActiveIndex = initialNext;
                _sessionLastTick = now;
                resultEndpoints = sorted;
                nextIdx = initialNext;
                pendingTarget = sorted[nextIdx];
            }

            try { _applyDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            if (pendingTarget is not null)
            {
                var cts = new CancellationTokenSource();
                _applyDebounceCts = cts;
                gen = ++_applyGeneration;
                var capturedTarget = pendingTarget;
                long capturedGen = gen;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        CancellationToken localToken = cts.Token;
                        try
                        {
                            await Task.Delay(ApplyDebounceMs, localToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }

                        await ApplyGate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            if (localToken.IsCancellationRequested || capturedGen != Volatile.Read(ref _applyGeneration))
                                return;
                            bool ok = ApplyDefaultCaptureEndpoint(capturedTarget, out string? applyErr);
                            if (ok)
                            {
                                try { AfterDefaultInputChanged?.Invoke(); } catch { }
                            }
                            else if (!string.IsNullOrWhiteSpace(applyErr))
                            {
                                onError?.Invoke(applyErr);
                            }
                        }
                        finally
                        {
                            ApplyGate.Release();
                        }
                    }
                    finally
                    {
                        lock (SessionGate)
                        {
                            if (ReferenceEquals(_applyDebounceCts, cts))
                            {
                                _applyDebounceCts = null;
                                _sessionLastTick = Environment.TickCount64;
                            }
                        }
                        cts.Dispose();
                    }
                });
            }
            else
            {
                _applyDebounceCts = null;
            }
        }

        return new AudioInputSwitchResult(
            AudioSwitchStatus.Switched,
            resultEndpoints[nextIdx],
            resultEndpoints,
            nextIdx);
    }

    private static (IReadOnlyList<AudioInputEndpoint> Sorted, int NextIndex, string? Error) ProbeCaptureEndpoints()
        => ProbeCaptureEndpoints(out _);

    private static (IReadOnlyList<AudioInputEndpoint> Sorted, int NextIndex, string? Error) ProbeCaptureEndpoints(out string? defaultId)
    {
        defaultId = null;
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        IntPtr collectionPtr = IntPtr.Zero;
        CoreAudio.IMMDeviceCollection? collection = null;
        CoreAudio.IMMDevice? currentDefault = null;

        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            string? currentId = null;
            if (CoreAudio.IsComSuccess(enumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowCapture, CoreAudio.RoleConsole, out currentDefault))
                && currentDefault is not null)
            {
                _ = currentDefault.GetId(out currentId);
            }
            defaultId = currentId;

            int hr = enumerator.EnumAudioEndpoints(CoreAudio.DataFlowCapture, CoreAudio.DeviceStateActive, out collectionPtr);
            if (!CoreAudio.IsComSuccess(hr) || collectionPtr == IntPtr.Zero)
                return ([], -1, L.T("Не удалось получить список микрофонов.", "Failed to enumerate microphones.", "无法枚举麦克风设备。"));

            collection = Marshal.GetObjectForIUnknown(collectionPtr) as CoreAudio.IMMDeviceCollection;
            if (collection is null)
                return ([], -1, L.T("Список микрофонов недоступен.", "Microphone collection unavailable.", "麦克风集合不可用。"));

            _ = collection.GetCount(out uint count);
            var list = new List<AudioInputEndpoint>((int)count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudio.IMMDevice? dev = null;
                try
                {
                    if (!CoreAudio.IsComSuccess(collection.Item(i, out dev)) || dev is null)
                        continue;
                    if (!CoreAudio.IsComSuccess(dev.GetId(out string? id)) || string.IsNullOrWhiteSpace(id))
                        continue;

                    string name = ReadFriendlyName(dev, id);
                    bool muted = TryReadMutedSafe(dev);
                    list.Add(new AudioInputEndpoint(id, name, muted));
                }
                finally
                {
                    ReleaseCom(dev);
                }
            }

            var sorted = list
                .OrderBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            int curIdx = string.IsNullOrWhiteSpace(currentId)
                ? -1
                : Array.FindIndex(sorted, e => string.Equals(e.Id, currentId, StringComparison.OrdinalIgnoreCase));
            int nextIdx = sorted.Length <= 1 ? (sorted.Length == 1 ? 0 : -1) : (curIdx >= 0 ? (curIdx + 1) % sorted.Length : 0);
            return (sorted, nextIdx, null);
        }
        catch (Exception ex)
        {
            AppLog.Error("AudioInputSwitchService enumeration failed", ex);
            return ([], -1, L.T("Ошибка чтения микрофонов.", "Microphone read error.", "读取麦克风时出错。"));
        }
        finally
        {
            ReleaseCom(currentDefault);
            ReleaseCom(collection);
            if (collectionPtr != IntPtr.Zero)
                Marshal.Release(collectionPtr);
            ReleaseCom(enumerator);
        }
    }

    private static bool TryReadMutedSafe(CoreAudio.IMMDevice device)
    {
        object? volObj = null;
        try
        {
            var iid = typeof(CoreAudio.IAudioEndpointVolume).GUID;
            if (CoreAudio.IsComSuccess(device.Activate(ref iid, CoreAudio.ClsCtxInprocServer, IntPtr.Zero, out volObj))
                && volObj is CoreAudio.IAudioEndpointVolume vol)
            {
                if (CoreAudio.IsComSuccess(vol.GetMute(out bool muted)))
                    return muted;
            }
        }
        catch
        {
            // Bluetooth Hands-Free endpoints can throw COM exceptions on GetMute(); ignore safely.
        }
        finally
        {
            ReleaseCom(volObj);
        }
        return false;
    }

    private static bool ApplyDefaultCaptureEndpoint(AudioInputEndpoint target, out string? error)
    {
        error = null;
        CoreAudio.IPolicyConfig? policy = null;
        try
        {
            policy = CoreAudio.CreatePolicyConfig();
            int c = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleConsole);
            int m = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleMultimedia);
            int cm = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleCommunications);
            if (!CoreAudio.IsComSuccess(c) && !CoreAudio.IsComSuccess(m) && !CoreAudio.IsComSuccess(cm))
            {
                error = $"PolicyConfig capture failed (0x{c:X8})";
                return false;
            }
            AppLog.Info($"AudioInput: switched to '{target.FriendlyName}' (muted={target.IsMuted})");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("AudioInput apply failed", ex);
            error = L.T("Ошибка переключения микрофона.", "Microphone switch error.", "切换麦克风时出错。");
            return false;
        }
        finally
        {
            ReleaseCom(policy);
        }
    }

    private static string ReadFriendlyName(CoreAudio.IMMDevice device, string fallbackId)
    {
        IntPtr storePtr = IntPtr.Zero;
        CoreAudio.IPropertyStore? store = null;
        try
        {
            if (!CoreAudio.IsComSuccess(device.OpenPropertyStore(CoreAudio.StgmRead, out storePtr)) || storePtr == IntPtr.Zero)
                return fallbackId;

            store = Marshal.GetObjectForIUnknown(storePtr) as CoreAudio.IPropertyStore;
            if (store is null)
                return fallbackId;

            var key = CoreAudio.PkeyDeviceFriendlyName;
            CoreAudio.PROPVARIANT pv = default;
            if (!CoreAudio.IsComSuccess(store.GetValue(ref key, out pv)))
                return fallbackId;

            try
            {
                string? s = pv.ReadUnicodeString();
                if (!string.IsNullOrWhiteSpace(s))
                    return s.Trim();
            }
            finally
            {
                _ = CoreAudio.PropVariantClear(ref pv);
            }
        }
        catch { }
        finally
        {
            ReleaseCom(store);
            if (storePtr != IntPtr.Zero)
                Marshal.Release(storePtr);
        }
        return fallbackId;
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            // Use ReleaseComObject (not FinalReleaseComObject) so shared RCWs held by MicMuteService stay valid.
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }
}
