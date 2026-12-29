using System.Runtime.InteropServices;

namespace MagicTray;

internal enum TouchpadGestureAction
{
    None = 0,
    BrightnessUp = 1,
    BrightnessDown = 2,
    VolumeUp = 3,
    VolumeDown = 4,
    KnuckleScreenshot = 5,
    CornerTap = 6
}

internal sealed class TouchpadBrightnessService : IDisposable
{
    private const byte DirectionUp = 0x01;
    private const byte DirectionDown = 0x02;
    private const int RepeatSuppressMilliseconds = 150;
    private const byte VkVolumeDown = 0xAE;
    private const byte VkVolumeUp = 0xAF;
    private const uint KeyeventfKeyUp = 0x0002;
    // Шаг запасного пути WmiSetBrightness: мельче прошивочных 10%,
    // чтобы движение по краю тачпада меняло яркость плавно.
    private const int BrightnessStepPercent = 3;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    internal static readonly int[] ReaderRecoveryDelaysMs = [500, 1500, 3000, 5000, 10000, 10000];

    internal static async Task<bool> RunReaderRecoveryLoopAsync(
        Func<bool> tryStartReaders,
        Func<int, CancellationToken, Task> delayAsync,
        CancellationToken ct,
        Action<string>? logStateTransition = null)
    {
        int elapsed = 0;
        foreach (int delay in ReaderRecoveryDelaysMs)
        {
            try { await delayAsync(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }

            if (ct.IsCancellationRequested)
                return false;

            elapsed += delay;
            if (tryStartReaders())
            {
                logStateTransition?.Invoke($"Touchpad readers recovered on retry (+{elapsed}ms)");
                return true;
            }
        }
        return false;
    }

    private sealed class OwnedCts
    {
        private readonly CancellationTokenSource _cts = new();
        private int _refs = 1;

        public CancellationToken Token => _cts.Token;

        public bool TryAcquire()
        {
            while (true)
            {
                int current = Volatile.Read(ref _refs);
                if (current <= 0)
                    return false;
                if (Interlocked.CompareExchange(ref _refs, current + 1, current) == current)
                    return true;
            }
        }

        public void Cancel()
        {
            if (Volatile.Read(ref _refs) <= 0)
                return;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _refs) == 0)
                _cts.Dispose();
        }
    }

    private readonly Action<string> _reportError;
    private readonly Lock _actionLock = new();
    private readonly Lock _lifecycleLock = new();
    private OwnedCts? _cancellation = new();
    private (byte Type, byte Direction, long Time) _lastGesture;
    private bool _disposed;
    private bool _everDetected;
    private int _activeReaders;
    private int _recoveryInFlight;

    internal TouchpadBrightnessService(Action<string> reportError)
    {
        _reportError = reportError;
    }

    // Проверяет по интерфейсному пути устройства (WM_DEVICECHANGE), относится ли оно
    // к поддерживаемым тачпадам, чтобы не перезапускать читателей на чужие устройства.
    internal static bool IsSupportedDevicePath(string devicePath)
        => TouchpadVendorLink.SupportedDevices.Any(device =>
            devicePath.Contains($"vid_{device.Vendor:x4}", StringComparison.OrdinalIgnoreCase));

    internal void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || _cancellation is null)
                return;
            if (!StartCore(_cancellation))
                AppLog.Info("Compatible Goodix touchpad not detected; edge brightness gestures inactive.");
        }
    }

    // Пересоздаёт читателей после подключения/отключения устройства
    // (сон, переустановка драйвера тачпада): старые хендлы к этому моменту мертвы.
    internal void Restart()
    {
        TouchpadVendorLink.InvalidateCache();
        OwnedCts? prev;
        OwnedCts? next = null;
        bool needRecovery = false;
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            prev = _cancellation;
            next = new OwnedCts();
            _cancellation = next;
            if (StartCore(next))
            {
                AppLog.Info("Touchpad readers restarted after device change");
            }
            else if (next.TryAcquire())
            {
                needRecovery = true;
            }
        }

        prev?.Cancel();
        prev?.Release();

        if (needRecovery && next is not null)
        {
            // После выхода из сна HID-стек тачпада может появляться с задержкой (повторы до ~30 с).
            ScheduleReaderRecovery(next, alreadyAcquired: true);
        }
    }

    internal void EnsureReaderHealthyAfterResume()
    {
        if (_disposed || !_everDetected)
            return;
        if (Volatile.Read(ref _activeReaders) <= 0)
            Restart();
    }

    private void ScheduleReaderRecovery(OwnedCts owned, bool alreadyAcquired = false)
    {
        bool acquired = alreadyAcquired;
        try
        {
            if (!acquired)
            {
                if (!owned.TryAcquire())
                    return;
                acquired = true;
            }

            if (_disposed || owned.Token.IsCancellationRequested)
                return;
            if (Interlocked.Exchange(ref _recoveryInFlight, 1) != 0)
                return;

            CancellationToken token = owned.Token;
            bool handoff = false;
            try
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await RunReaderRecoveryLoopAsync(
                            tryStartReaders: () =>
                            {
                                lock (_lifecycleLock)
                                {
                                    if (_disposed || token.IsCancellationRequested || !ReferenceEquals(_cancellation, owned))
                                        return false;
                                    TouchpadVendorLink.InvalidateCache();
                                    return StartCore(owned);
                                }
                            },
                            delayAsync: (ms, ct) => Task.Delay(ms, ct),
                            ct: token,
                            logStateTransition: AppLog.Info).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _recoveryInFlight, 0);
                        owned.Release();
                    }
                });
                handoff = true;
            }
            finally
            {
                if (!handoff)
                {
                    Interlocked.Exchange(ref _recoveryInFlight, 0);
                }
                else
                {
                    acquired = false;
                }
            }
        }
        finally
        {
            if (acquired)
                owned.Release();
        }
    }

    private bool StartCore(OwnedCts owned)
    {
        try
        {
            var candidates = HidDevice.Enumerate()
                .Where(device => TouchpadVendorLink.SupportedDevices.Contains((device.VendorId, device.ProductId)))
                .Where(device => device.UsagePage >= 0xFF00)
                .ToArray();

            if (candidates.Length > 0)
                _everDetected = true;

            foreach (var device in candidates)
            {
                if (owned.TryAcquire())
                    _ = ReadDevice(device, owned);
            }

            return candidates.Length > 0;
        }
        catch (Exception exception)
        {
            _reportError(L.T(
                $"Ошибка запуска тачпада: {exception.Message}",
                $"Touchpad startup failed: {exception.Message}",
                $"触控板启动失败：{exception.Message}"));
            return false;
        }
    }

    public void Dispose()
    {
        OwnedCts? prev;
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            prev = _cancellation;
            _cancellation = null;
        }
        prev?.Cancel();
        prev?.Release();
    }

    private async Task ReadDevice(HidDeviceInfo device, OwnedCts owned)
    {
        try
        {
            CancellationToken cancellation = owned.Token;
            using var handle = device.OpenForReading();
            if (handle.IsInvalid)
                return;

            bool unexpectedStop = false;
            Interlocked.Increment(ref _activeReaders);
            try
            {
                await using var stream = new FileStream(handle, FileAccess.Read,
                    Math.Max(device.InputReportLength, (ushort)64), true);
                var buffer = new byte[Math.Max(device.InputReportLength, (ushort)64)];
                while (!cancellation.IsCancellationRequested)
                {
                    var count = await stream.ReadAsync(buffer, cancellation);
                    if (count >= 3 && buffer[0] == TouchpadVendorLink.ReportId)
                        ProcessGestureReport(buffer.AsSpan(0, count));
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                // Устройство пропало (сон, переустановка драйвера) — пробуем переподключиться
                // даже если WM_DEVICECHANGE не пришёл.
                unexpectedStop = true;
                AppLog.Error($"Touchpad reader stopped: {exception.Message}");
            }
            finally
            {
                int remaining = Interlocked.Decrement(ref _activeReaders);
                if (unexpectedStop && !_disposed && !cancellation.IsCancellationRequested && remaining <= 0)
                    ScheduleReaderRecovery(owned);
            }
        }
        finally
        {
            owned.Release();
        }
    }

    internal static TouchpadGestureAction ParseTouchpadGestureReport(ReadOnlySpan<byte> report)
    {
        if (report.Length < 3 || report[0] != TouchpadVendorLink.ReportId)
            return TouchpadGestureAction.None;

        byte type = report[1];
        byte direction = report[2];
        return type switch
        {
            TouchpadVendorLink.GestureEventCommand => direction switch
            {
                DirectionUp => TouchpadGestureAction.BrightnessUp,
                DirectionDown => TouchpadGestureAction.BrightnessDown,
                _ => TouchpadGestureAction.None
            },
            TouchpadVendorLink.RightEdgeVolumeCommand => direction switch
            {
                DirectionUp => TouchpadGestureAction.VolumeUp,
                DirectionDown => TouchpadGestureAction.VolumeDown,
                _ => TouchpadGestureAction.None
            },
            TouchpadVendorLink.KnuckleEventCommand => TouchpadGestureAction.KnuckleScreenshot,
            TouchpadVendorLink.CornerTapCommand => TouchpadGestureAction.CornerTap,
            _ => TouchpadGestureAction.None
        };
    }

    private void ProcessGestureReport(ReadOnlySpan<byte> report)
    {
        var action = ParseTouchpadGestureReport(report);
        switch (action)
        {
            case TouchpadGestureAction.KnuckleScreenshot:
                if (!TouchpadGesturesController.IsEnabled(TouchpadEdgeGesture.KnuckleScreenshot))
                    return;
                lock (_actionLock)
                {
                    var now = Environment.TickCount64;
                    if (_lastGesture.Type == report[1] && now - _lastGesture.Time < 600)
                        return;
                    _lastGesture = (report[1], report[2], now);
                }
                if (GpuController.UiInvoke is { } uiInvoke)
                    uiInvoke(GpuController.TakeScreenshot);
                else
                    GpuController.TakeScreenshot();
                return;

            case TouchpadGestureAction.CornerTap:
                AppLog.Info($"Touchpad corner tap HID report: 0E {report[1]:X2} {report[2]:X2}");
                return;

            case TouchpadGestureAction.VolumeUp:
            case TouchpadGestureAction.VolumeDown:
                if (!TouchpadGesturesController.IsEnabled(TouchpadEdgeGesture.Volume))
                    return;
                lock (_actionLock)
                {
                    var now = Environment.TickCount64;
                    if (_lastGesture.Type == report[1] && _lastGesture.Direction == report[2]
                        && now - _lastGesture.Time < RepeatSuppressMilliseconds)
                        return;
                    _lastGesture = (report[1], report[2], now);
                    byte vk = action == TouchpadGestureAction.VolumeUp ? VkVolumeUp : VkVolumeDown;
                    try
                    {
                        keybd_event(vk, 0, 0, UIntPtr.Zero);
                        keybd_event(vk, 0, KeyeventfKeyUp, UIntPtr.Zero);
                    }
                    catch { }
                }
                return;

            case TouchpadGestureAction.BrightnessUp:
            case TouchpadGestureAction.BrightnessDown:
                if (!TouchpadGesturesController.IsEnabled(TouchpadEdgeGesture.Brightness))
                    return;
                lock (_actionLock)
                {
                    var now = Environment.TickCount64;
                    if (_lastGesture.Type == report[1] && _lastGesture.Direction == report[2]
                        && now - _lastGesture.Time < RepeatSuppressMilliseconds)
                        return;
                    _lastGesture = (report[1], report[2], now);
                    try
                    {
                        bool up = action == TouchpadGestureAction.BrightnessUp;
                        if (!HonorAcpiBrightness.TryStep(up))
                            BrightnessController.Change(up ? BrightnessStepPercent : -BrightnessStepPercent);
                    }
                    catch (Exception exception)
                    {
                        _reportError(L.T(
                            $"Не удалось изменить яркость: {exception.Message}",
                            $"Could not change brightness: {exception.Message}",
                            $"无法调整亮度：{exception.Message}"));
                    }
                }
                return;
        }
    }
}
