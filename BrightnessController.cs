using System.Management;

namespace MagicTray;

internal static class BrightnessController
{
    private static readonly Lock Gate = new();
    private static ManagementObject? _brightness;
    private static ManagementObject[] _methods = [];

    // Меняет яркость через WMI. Возвращает новое значение в процентах или -1, если монитор недоступен.
    // WMI-объекты кэшируются: жест тачпада вызывает метод десятки раз подряд, а поиск
    // через ManagementObjectSearcher на каждый тик заметно дороже самого вызова.
    internal static int Change(int delta)
    {
        lock (Gate)
        {
            try
            {
                return ChangeCore(delta);
            }
            catch (ManagementException)
            {
                // Кэш устарел (смена монитора, перезапуск WMI) - переинициализация и одна повторная попытка.
                Reset();
                return ChangeCore(delta);
            }
        }
    }

    private static int ChangeCore(int delta)
    {
        if (_brightness is null || _methods.Length == 0)
            Initialize();
        if (_brightness is null)
            return -1;

        _brightness.Get(); // обновить CurrentBrightness
        var current = Convert.ToInt32(_brightness["CurrentBrightness"]);
        var target = (byte)Math.Clamp(current + delta, 0, 100);
        foreach (var monitor in _methods)
            monitor.InvokeMethod("WmiSetBrightness", new object[] { 0u, target });

        return target;
    }

    internal static int GetCurrentBrightness()
    {
        lock (Gate)
        {
            try
            {
                return GetCurrentBrightnessCore();
            }
            catch (ManagementException)
            {
                Reset();
                try { return GetCurrentBrightnessCore(); }
                catch { return -1; }
            }
            catch
            {
                return -1;
            }
        }
    }

    private static int GetCurrentBrightnessCore()
    {
        if (_brightness is null || _methods.Length == 0)
            Initialize();
        if (_brightness is null)
            return -1;

        _brightness.Get();
        return Math.Clamp(Convert.ToInt32(_brightness["CurrentBrightness"]), 0, 100);
    }

    internal static int GetMinimumReadableBrightness()
    {
        lock (Gate)
        {
            try
            {
                if (_brightness is null || _methods.Length == 0)
                    Initialize();
                if (_brightness is null)
                    return 10;

                if (_brightness["Level"] is byte[] levels && levels.Length > 0)
                {
                    int minReadable = int.MaxValue;
                    foreach (byte lvl in levels)
                    {
                        if (lvl >= 10 && lvl < minReadable)
                            minReadable = lvl;
                    }
                    if (minReadable != int.MaxValue)
                        return Math.Clamp(minReadable, 10, 25);
                }
            }
            catch (ManagementException)
            {
                Reset();
            }
            catch { }
            return 10;
        }
    }

    internal static bool SetBrightness(int percent)
    {
        lock (Gate)
        {
            try
            {
                return SetBrightnessCore(percent);
            }
            catch (ManagementException)
            {
                Reset();
                try { return SetBrightnessCore(percent); }
                catch { return false; }
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool SetBrightnessCore(int percent)
    {
        if (_brightness is null || _methods.Length == 0)
            Initialize();
        if (_methods.Length == 0)
            return false;

        byte target = (byte)Math.Clamp(percent, 0, 100);
        foreach (var monitor in _methods)
            monitor.InvokeMethod("WmiSetBrightness", new object[] { 0u, target });
        return true;
    }

    internal static bool IsBrightnessControlAvailable() => GetCurrentBrightness() >= 0;

    internal static int ComputeRelativeDimTarget(int currentBrightness, int dropPercent, int minBrightness = 10)
    {
        if (currentBrightness < 0)
            return -1;

        int clampedDrop = Math.Clamp(dropPercent, 5, 60);
        int floor = Math.Clamp(minBrightness, 5, 50);
        if (currentBrightness <= floor)
            return currentBrightness;

        return Math.Max(floor, currentBrightness - clampedDrop);
    }

    private static void Initialize()
    {
        Reset();
        using var brightnessSearcher = new ManagementObjectSearcher(
            @"root\WMI", "SELECT * FROM WmiMonitorBrightness WHERE Active=True");
        using (var brightnessResults = brightnessSearcher.Get())
        {
            foreach (ManagementBaseObject item in brightnessResults)
            {
                if (_brightness is null && item is ManagementObject mo)
                    _brightness = mo;
                else
                    item.Dispose();
            }
        }

        using var methodsSearcher = new ManagementObjectSearcher(
            @"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=True");
        using (var methodResults = methodsSearcher.Get())
        {
            var list = new List<ManagementObject>();
            foreach (ManagementBaseObject item in methodResults)
            {
                if (item is ManagementObject mo)
                    list.Add(mo);
                else
                    item.Dispose();
            }
            _methods = [.. list];
        }
    }

    private static void Reset()
    {
        _brightness?.Dispose();
        _brightness = null;
        foreach (var monitor in _methods)
            monitor.Dispose();
        _methods = [];
    }
}
