// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

internal enum AudioEndpointKind
{
    Speakers,
    Headphones,
    Bluetooth,
    Monitor
}

internal sealed record AudioOutputEndpoint(string Id, string FriendlyName, AudioEndpointKind Kind);

internal enum AudioSwitchStatus
{
    Switched,
    SingleOutput,
    NoOutputs,
    Failed
}

internal sealed record AudioSwitchResult(
    AudioSwitchStatus Status,
    AudioOutputEndpoint? ActiveEndpoint,
    IReadOnlyList<AudioOutputEndpoint> Endpoints,
    int ActiveIndex,
    string? ErrorMessage = null);

/// <summary>Быстрое циклическое переключение активного аудиовыхода Windows.</summary>
internal static class AudioOutputSwitchService
{
    private const long SessionWindowMs = 2500;
    private const int ApplyDebounceMs = 130;

    private static readonly Lock SessionGate = new();
    private static readonly SemaphoreSlim ApplyGate = new(1, 1);
    private static IReadOnlyList<AudioOutputEndpoint> _sessionEndpoints = [];
    private static int _sessionActiveIndex = -1;
    private static long _sessionLastTick;
    private static CancellationTokenSource? _applyDebounceCts;
    private static long _applyGeneration;

    internal static int AdvanceSessionIndex(int currentIndex, int count)
        => count <= 1 ? (count == 1 ? 0 : -1) : (currentIndex + 1 + count) % count;

    internal static AudioEndpointKind InferEndpointKind(string? friendlyName)
    {
        if (string.IsNullOrWhiteSpace(friendlyName))
            return AudioEndpointKind.Speakers;

        string s = friendlyName.Trim();
        if (ContainsAny(s, "bluetooth", "hands-free", "hands free", "airpods", "buds", "freebuds", "tws", "wh-", "wf-"))
            return AudioEndpointKind.Bluetooth;

        if (ContainsAny(s, "headphone", "headset", "наушник", "гарнитур", "earphone", "hyperx", "steelseries", "razer", "logitech g"))
            return AudioEndpointKind.Headphones;

        if (ContainsAny(s, "hdmi", "displayport", "nvidia", "amd high definition", "monitor", "монитор", "экран", "tv"))
            return AudioEndpointKind.Monitor;

        return AudioEndpointKind.Speakers;
    }

    internal static (IReadOnlyList<AudioOutputEndpoint> Sorted, int NextIndex) SelectNextEndpoint(
        IReadOnlyList<AudioOutputEndpoint> endpoints,
        string? currentDefaultId)
    {
        if (endpoints.Count == 0)
            return ([], -1);

        var sorted = endpoints
            .OrderBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (sorted.Length == 1)
            return (sorted, 0);

        int currentIdx = string.IsNullOrWhiteSpace(currentDefaultId)
            ? -1
            : Array.FindIndex(sorted, e => string.Equals(e.Id, currentDefaultId, StringComparison.OrdinalIgnoreCase));

        int nextIdx = currentIdx >= 0 ? (currentIdx + 1) % sorted.Length : 0;
        return (sorted, nextIdx);
    }

    internal static string FormatOsdList(IReadOnlyList<AudioOutputEndpoint> endpoints, int activeIndex, int maxVisible = 5)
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

        var lines = new List<string>(take);
        for (int i = 0; i < take; i++)
        {
            int idx = start + i;
            var ep = endpoints[idx];
            string marker = idx == activeIndex ? "▸ " : "   ";
            lines.Add(marker + TruncateName(ep.FriendlyName, 44));
        }
        return string.Join(Environment.NewLine, lines);
    }

    internal static IReadOnlyList<AudioOutputEndpoint> ListActiveRenderEndpoints(out string? defaultId)
    {
        defaultId = null;
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        IntPtr collectionPtr = IntPtr.Zero;
        CoreAudio.IMMDeviceCollection? collection = null;
        CoreAudio.IMMDevice? currentDefault = null;

        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            if (CoreAudio.IsComSuccess(enumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowRender, CoreAudio.RoleConsole, out currentDefault))
                && currentDefault is not null)
            {
                _ = currentDefault.GetId(out defaultId);
            }

            int hr = enumerator.EnumAudioEndpoints(CoreAudio.DataFlowRender, CoreAudio.DeviceStateActive, out collectionPtr);
            if (!CoreAudio.IsComSuccess(hr) || collectionPtr == IntPtr.Zero)
                return [];

            collection = Marshal.GetObjectForIUnknown(collectionPtr) as CoreAudio.IMMDeviceCollection;
            if (collection is null || !CoreAudio.IsComSuccess(collection.GetCount(out uint count)))
                return [];

            var list = new List<AudioOutputEndpoint>((int)count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudio.IMMDevice? dev = null;
                try
                {
                    if (!CoreAudio.IsComSuccess(collection.Item(i, out dev)) || dev is null)
                        continue;
                    if (!CoreAudio.IsComSuccess(dev.GetId(out string? id)) || string.IsNullOrWhiteSpace(id))
                        continue;
                    string name = ReadEndpointFriendlyName(dev, id);
                    list.Add(new AudioOutputEndpoint(id, name, InferEndpointKind(name)));
                }
                finally
                {
                    ReleaseCom(dev);
                }
            }

            return list
                .OrderBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            AppLog.Error("ListActiveRenderEndpoints failed", ex);
            return [];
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

    internal static bool TrySetDefaultRenderById(string endpointId)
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
            return CoreAudio.IsComSuccess(c) || CoreAudio.IsComSuccess(m) || CoreAudio.IsComSuccess(cm);
        }
        catch (Exception ex)
        {
            AppLog.Error("TrySetDefaultRenderById failed", ex);
            return false;
        }
        finally
        {
            ReleaseCom(policy);
        }
    }

    internal static AudioSwitchResult CycleDefaultOutput()
    {
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        IntPtr collectionPtr = IntPtr.Zero;
        CoreAudio.IMMDeviceCollection? collection = null;
        CoreAudio.IMMDevice? currentDefault = null;
        CoreAudio.IPolicyConfig? policy = null;

        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            string? currentId = null;
            if (CoreAudio.IsComSuccess(enumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowRender, CoreAudio.RoleConsole, out currentDefault))
                && currentDefault is not null)
            {
                _ = currentDefault.GetId(out currentId);
            }

            int hr = enumerator.EnumAudioEndpoints(CoreAudio.DataFlowRender, CoreAudio.DeviceStateActive, out collectionPtr);
            if (!CoreAudio.IsComSuccess(hr) || collectionPtr == IntPtr.Zero)
            {
                return new AudioSwitchResult(
                    AudioSwitchStatus.Failed,
                    null,
                    [],
                    -1,
                    L.T("Не удалось получить список аудиоустройств.", "Failed to enumerate audio output devices.", "无法枚举音频输出设备。"));
            }

            collection = Marshal.GetObjectForIUnknown(collectionPtr) as CoreAudio.IMMDeviceCollection;
            if (collection is null)
            {
                return new AudioSwitchResult(
                    AudioSwitchStatus.Failed,
                    null,
                    [],
                    -1,
                    L.T("Список аудиоустройств недоступен.", "Audio endpoint collection is unavailable.", "音频设备集合不可用。"));
            }

            _ = collection.GetCount(out uint count);
            var list = new List<AudioOutputEndpoint>((int)count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudio.IMMDevice? dev = null;
                try
                {
                    if (!CoreAudio.IsComSuccess(collection.Item(i, out dev)) || dev is null)
                        continue;

                    if (!CoreAudio.IsComSuccess(dev.GetId(out string? id)) || string.IsNullOrWhiteSpace(id))
                        continue;

                    string name = ReadEndpointFriendlyName(dev, id);
                    list.Add(new AudioOutputEndpoint(id, name, InferEndpointKind(name)));
                }
                finally
                {
                    ReleaseCom(dev);
                }
            }

            if (list.Count == 0)
            {
                return new AudioSwitchResult(
                    AudioSwitchStatus.NoOutputs,
                    null,
                    [],
                    -1,
                    L.T("Активные аудиовыходы не найдены.", "No active audio output devices found.", "未检测到可用的音频输出设备。"));
            }

            var (sorted, nextIdx) = SelectNextEndpoint(list, currentId);
            if (sorted.Count == 1)
                return new AudioSwitchResult(AudioSwitchStatus.SingleOutput, sorted[0], sorted, 0);

            var target = sorted[nextIdx];
            policy = CoreAudio.CreatePolicyConfig();
            int setConsole = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleConsole);
            int setMedia = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleMultimedia);
            int setComm = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleCommunications);
            if (!CoreAudio.IsComSuccess(setConsole) && !CoreAudio.IsComSuccess(setMedia) && !CoreAudio.IsComSuccess(setComm))
            {
                return new AudioSwitchResult(
                    AudioSwitchStatus.Failed,
                    null,
                    sorted,
                    nextIdx,
                    $"PolicyConfig failed (0x{setConsole:X8})");
            }

            AppLog.Info($"AudioOutput: switched to '{target.FriendlyName}' [{target.Kind}] ({nextIdx + 1}/{sorted.Count})");
            return new AudioSwitchResult(AudioSwitchStatus.Switched, target, sorted, nextIdx);
        }
        catch (Exception ex)
        {
            AppLog.Error("Audio output switch failed", ex);
            return new AudioSwitchResult(
                AudioSwitchStatus.Failed,
                null,
                [],
                -1,
                L.T("Ошибка переключения аудиовыхода.", "Audio output switch error.", "切换音频输出时出错。"));
        }
        finally
        {
            ReleaseCom(policy);
            ReleaseCom(currentDefault);
            ReleaseCom(collection);
            if (collectionPtr != IntPtr.Zero)
                Marshal.Release(collectionPtr);
            ReleaseCom(enumerator);
        }
    }

    /// <summary>Быстрое переключение при серии нажатий с отложенным применением системной роли.</summary>
    internal static AudioSwitchResult CycleDefaultOutputFast(Action<string>? onError = null)
    {
        AudioOutputEndpoint? pendingTarget = null;
        IReadOnlyList<AudioOutputEndpoint> resultEndpoints;
        int nextIdx;
        long gen;

        long now = Environment.TickCount64;
        lock (SessionGate)
        {
            bool hasPending = _applyDebounceCts is not null;
            if (_sessionEndpoints.Count >= 2 && (hasPending || now - _sessionLastTick < SessionWindowMs))
            {
                _sessionActiveIndex = AdvanceSessionIndex(_sessionActiveIndex, _sessionEndpoints.Count);
                _sessionLastTick = now;
                resultEndpoints = _sessionEndpoints;
                nextIdx = _sessionActiveIndex;
                pendingTarget = resultEndpoints[nextIdx];
            }
            else
            {
                var (status, list, curId, errMsg) = ReadActiveRenderEndpoints();
                if (status != AudioSwitchStatus.Switched)
                {
                    _sessionEndpoints = [];
                    _sessionActiveIndex = -1;
                    _sessionLastTick = 0;
                    if (status == AudioSwitchStatus.SingleOutput && list.Count == 1)
                        return new AudioSwitchResult(AudioSwitchStatus.SingleOutput, list[0], list, 0);
                    return new AudioSwitchResult(status, null, list, -1, errMsg);
                }

                var (sorted, pickedIdx) = SelectNextEndpoint(list, curId);
                if (sorted.Count == 1)
                {
                    _sessionEndpoints = sorted;
                    _sessionActiveIndex = 0;
                    _sessionLastTick = now;
                    return new AudioSwitchResult(AudioSwitchStatus.SingleOutput, sorted[0], sorted, 0);
                }

                _sessionEndpoints = sorted;
                _sessionActiveIndex = pickedIdx;
                _sessionLastTick = now;
                resultEndpoints = sorted;
                nextIdx = pickedIdx;
                pendingTarget = sorted[pickedIdx];
            }

            CancellationTokenSource cts;
            try { _applyDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            cts = new CancellationTokenSource();
            _applyDebounceCts = cts;
            gen = ++_applyGeneration;
            _ = ApplyTargetDebouncedAsync(pendingTarget, gen, cts, onError);
        }

        return new AudioSwitchResult(AudioSwitchStatus.Switched, pendingTarget, resultEndpoints, nextIdx);
    }

    private static (AudioSwitchStatus Status, List<AudioOutputEndpoint> Endpoints, string? CurrentDefaultId, string? ErrorMessage)
        ReadActiveRenderEndpoints()
    {
        CoreAudio.IMMDeviceEnumerator? enumerator = null;
        IntPtr collectionPtr = IntPtr.Zero;
        CoreAudio.IMMDeviceCollection? collection = null;
        CoreAudio.IMMDevice? currentDefault = null;

        try
        {
            enumerator = CoreAudio.CreateEnumerator();
            string? currentId = null;
            if (CoreAudio.IsComSuccess(enumerator.GetDefaultAudioEndpoint(CoreAudio.DataFlowRender, CoreAudio.RoleConsole, out currentDefault))
                && currentDefault is not null)
            {
                _ = currentDefault.GetId(out currentId);
            }

            int hr = enumerator.EnumAudioEndpoints(CoreAudio.DataFlowRender, CoreAudio.DeviceStateActive, out collectionPtr);
            if (!CoreAudio.IsComSuccess(hr) || collectionPtr == IntPtr.Zero)
            {
                return (
                    AudioSwitchStatus.Failed,
                    [],
                    currentId,
                    L.T("Не удалось получить список аудиоустройств.", "Failed to enumerate audio output devices.", "无法枚举音频输出设备。"));
            }

            collection = Marshal.GetObjectForIUnknown(collectionPtr) as CoreAudio.IMMDeviceCollection;
            if (collection is null)
            {
                return (
                    AudioSwitchStatus.Failed,
                    [],
                    currentId,
                    L.T("Список аудиоустройств недоступен.", "Audio endpoint collection is unavailable.", "音频设备集合不可用。"));
            }

            _ = collection.GetCount(out uint count);
            var list = new List<AudioOutputEndpoint>((int)count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudio.IMMDevice? dev = null;
                try
                {
                    if (!CoreAudio.IsComSuccess(collection.Item(i, out dev)) || dev is null)
                        continue;
                    if (!CoreAudio.IsComSuccess(dev.GetId(out string? id)) || string.IsNullOrWhiteSpace(id))
                        continue;
                    string name = ReadEndpointFriendlyName(dev, id);
                    list.Add(new AudioOutputEndpoint(id, name, InferEndpointKind(name)));
                }
                finally
                {
                    ReleaseCom(dev);
                }
            }

            if (list.Count == 0)
            {
                return (
                    AudioSwitchStatus.NoOutputs,
                    list,
                    currentId,
                    L.T("Активные аудиовыходы не найдены.", "No active audio output devices found.", "未检测到可用的音频输出设备。"));
            }

            return list.Count == 1
                ? (AudioSwitchStatus.SingleOutput, list, currentId, null)
                : (AudioSwitchStatus.Switched, list, currentId, null);
        }
        catch (Exception ex)
        {
            AppLog.Error("Audio output enum failed", ex);
            return (
                AudioSwitchStatus.Failed,
                [],
                null,
                L.T("Ошибка чтения аудиоустройств.", "Audio output read error.", "读取音频设备时出错。"));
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

    private static async Task ApplyTargetDebouncedAsync(
        AudioOutputEndpoint target,
        long generation,
        CancellationTokenSource cts,
        Action<string>? onError)
    {
        try
        {
            CancellationToken token = cts.Token;
            try
            {
                await Task.Delay(ApplyDebounceMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await ApplyGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested || generation != Volatile.Read(ref _applyGeneration))
                    return;

                CoreAudio.IPolicyConfig? policy = null;
                try
                {
                    policy = CoreAudio.CreatePolicyConfig();
                    int setConsole = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleConsole);
                    int setMedia = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleMultimedia);
                    int setComm = policy.SetDefaultEndpoint(target.Id, CoreAudio.RoleCommunications);
                    if (!CoreAudio.IsComSuccess(setConsole) && !CoreAudio.IsComSuccess(setMedia) && !CoreAudio.IsComSuccess(setComm))
                    {
                        onError?.Invoke($"PolicyConfig failed (0x{setConsole:X8})");
                    }
                    else
                    {
                        AppLog.Info($"AudioOutput: switched to '{target.FriendlyName}' [{target.Kind}]");
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Error("Audio output fast apply failed", ex);
                    onError?.Invoke(L.T("Ошибка переключения аудиовыхода.", "Audio output switch error.", "切换音频输出时出错。"));
                }
                finally
                {
                    ReleaseCom(policy);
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
    }

    private static string ReadEndpointFriendlyName(CoreAudio.IMMDevice dev, string fallbackId)
    {
        IntPtr storePtr = IntPtr.Zero;
        CoreAudio.IPropertyStore? store = null;
        try
        {
            if (!CoreAudio.IsComSuccess(dev.OpenPropertyStore(CoreAudio.StgmRead, out storePtr)) || storePtr == IntPtr.Zero)
                return fallbackId;

            store = Marshal.GetObjectForIUnknown(storePtr) as CoreAudio.IPropertyStore;
            if (store is null)
                return fallbackId;

            string? friendly = TryReadStringProp(store, CoreAudio.PkeyDeviceFriendlyName);
            if (!string.IsNullOrWhiteSpace(friendly))
                return friendly.Trim();

            string? desc = TryReadStringProp(store, CoreAudio.PkeyDeviceDesc);
            if (!string.IsNullOrWhiteSpace(desc))
                return desc.Trim();

            return fallbackId;
        }
        catch
        {
            return fallbackId;
        }
        finally
        {
            ReleaseCom(store);
            if (storePtr != IntPtr.Zero)
                Marshal.Release(storePtr);
        }
    }

    private static string? TryReadStringProp(CoreAudio.IPropertyStore store, CoreAudio.PROPERTYKEY key)
    {
        CoreAudio.PROPVARIANT pv = default;
        try
        {
            if (CoreAudio.IsComSuccess(store.GetValue(ref key, out pv)))
                return pv.ReadUnicodeString();
        }
        finally
        {
            _ = CoreAudio.PropVariantClear(ref pv);
        }
        return null;
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    private static bool ContainsAny(string text, params string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string TruncateName(string value, int maxLen)
    {
        string trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..(maxLen - 1)] + "…";
    }
}
