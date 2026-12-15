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

    private readonly Action<string> _reportError;
    private readonly Lock _actionLock = new();
    private readonly Lock _lifecycleLock = new();
    private CancellationTokenSource _cancellation = new();
    private (byte Type, byte Direction, long Time) _lastGesture;
    private bool _disposed;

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
            if (_disposed)
                return;
            if (!StartCore(_cancellation.Token))
                AppLog.Info("Compatible Goodix touchpad not detected; edge brightness gestures inactive.");
        }
    }

    // Пересоздаёт читателей после подключения/отключения устройства
    // (сон, переустановка драйвера тачпада): старые хендлы к этому моменту мертвы.
    internal void Restart()
    {
        TouchpadVendorLink.InvalidateCache();
        CancellationToken token;
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _cancellation.Cancel();
            _cancellation.Dispose();
            _cancellation = new CancellationTokenSource();
            token = _cancellation.Token;
            if (StartCore(token))
            {
                AppLog.Info("Touchpad readers restarted after device change");
                return;
            }
        }

        // После выхода из сна HID-стек тачпада может появляться с задержкой до ~2 секунд.
        _ = Task.Run(async () =>
        {
            int[] delaysMs = [500, 1000, 1500];
            foreach (int delay in delaysMs)
            {
                try { await Task.Delay(delay, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }

                lock (_lifecycleLock)
                {
                    if (_disposed || token.IsCancellationRequested)
                        return;
                    if (StartCore(token))
                    {
                        AppLog.Info($"Touchpad readers recovered on retry (+{delay}ms)");
                        return;
                    }
                }
            }
        }, token);
    }

    private bool StartCore(CancellationToken cancellation)
    {
        try
        {
            var candidates = HidDevice.Enumerate()
                .Where(device => TouchpadVendorLink.SupportedDevices.Contains((device.VendorId, device.ProductId)))
                .Where(device => device.UsagePage >= 0xFF00)
                .ToArray();

            foreach (var device in candidates)
                _ = ReadDevice(device, cancellation);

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
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _cancellation.Cancel();
            _cancellation.Dispose();
        }
    }

    private async Task ReadDevice(HidDeviceInfo device, CancellationToken cancellation)
    {
        using var handle = device.OpenForReading();
        if (handle.IsInvalid)
            return;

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
            // Устройство пропало (сон, переустановка драйвера) - читатель завершается,
            // WM_DEVICECHANGE перезапустит его при появлении устройства.
            AppLog.Error($"Touchpad reader stopped: {exception.Message}");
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
