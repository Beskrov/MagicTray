using System.Runtime.InteropServices;

namespace MagicTray;

internal enum ShadowBoostLevel
{
    Off = 0,
    Soft = 1,
    Strong = 2
}

/// <summary>
/// Высветление тёмных сцен встроенного экрана ноутбука (для тёмных онлайн-шутеров).
/// Основной путь — аппаратная 1D-таблица гаммы встроенного дисплея через GDI (SetDeviceGammaRamp),
/// работающая на любых матрицах и процессорах Intel / AMD / NVIDIA без вмешательства во внешние мониторы.
/// Запасной путь — матрица цветности Windows Magnification при блокировке 1D LUT (например, в режиме ACM).
/// </summary>
internal static class DisplayShadowBoostController
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDCW(string? pwszDriver, string pwszDevice, string? pszPort, IntPtr pdm);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool GetDeviceGammaRamp(IntPtr hdc, [Out] ushort[] lpRamp);

    [DllImport("gdi32.dll")]
    private static extern bool SetDeviceGammaRamp(IntPtr hdc, [In] ushort[] lpRamp);

    private static readonly Lock Gate = new();
    private static ushort[]? _savedBaselineRamp;
    private static string? _savedDeviceName;
    private static bool _usingMagnificationFallback;

    internal static ShadowBoostLevel CurrentLevel { get; private set; } = ShadowBoostLevel.Off;

    internal static string GetLevelLabel(ShadowBoostLevel level) => level switch
    {
        ShadowBoostLevel.Soft => L.T("Мягко", "Soft", "柔和"),
        ShadowBoostLevel.Strong => L.T("Сильно", "Strong", "强力"),
        _ => L.T("Выкл", "Off", "关")
    };

    /// <summary>
    /// Строит 1D-таблицу гаммы 256×3 (R, G, B) с подъёмом околочёрной области и опциональным
    /// масштабированием баланса белого по цветовой температуре (6500 K = без сдвига).
    /// </summary>
    internal static ushort[] BuildRamp(ShadowBoostLevel level, int colorTempKelvin = DisplayColorToneController.StandardKelvin)
    {
        var ramp = new ushort[768];
        var (mulR, mulG, mulB) = DisplayColorToneController.ComputeKelvinMultipliers(colorTempKelvin);
        bool identityTone = Math.Abs(mulR - 1.0) < 0.0001 && Math.Abs(mulG - 1.0) < 0.0001 && Math.Abs(mulB - 1.0) < 0.0001;

        if (level == ShadowBoostLevel.Off && identityTone)
        {
            for (int i = 0; i < 256; i++)
            {
                ushort v = (ushort)(i * 257);
                ramp[i] = v;
                ramp[256 + i] = v;
                ramp[512 + i] = v;
            }
            return ramp;
        }

        double gamma = level == ShadowBoostLevel.Strong ? 0.62 : 0.78;
        double gammaWeight = level == ShadowBoostLevel.Strong ? 0.78 : 0.72;
        double linearWeight = 1.0 - gammaWeight;
        double toeLift = level == ShadowBoostLevel.Strong ? 0.085 : 0.045;

        ushort prevR = 0, prevG = 0, prevB = 0;
        for (int i = 0; i < 256; i++)
        {
            double x = i / 255.0;
            double y = level == ShadowBoostLevel.Off
                ? x
                : Math.Pow(x, gamma) * gammaWeight + x * linearWeight + toeLift * Math.Pow(1.0 - x, 3.0);
            double clampedY = Math.Clamp(y, 0.0, 1.0);

            ushort r = (ushort)Math.Clamp((int)Math.Round(clampedY * mulR * 65535.0), prevR, 65535);
            ushort g = (ushort)Math.Clamp((int)Math.Round(clampedY * mulG * 65535.0), prevG, 65535);
            ushort b = (ushort)Math.Clamp((int)Math.Round(clampedY * mulB * 65535.0), prevB, 65535);
            prevR = r;
            prevG = g;
            prevB = b;

            ramp[i] = r;
            ramp[256 + i] = g;
            ramp[512 + i] = b;
        }
        return ramp;
    }

    internal static bool Apply(ShadowBoostLevel level, Action<string>? notify = null)
        => ApplyCombined(level, DisplayColorToneController.EffectiveKelvin, notify, silent: false);

    internal static bool ApplyCombined(
        ShadowBoostLevel level,
        int colorTempKelvin,
        Action<string>? notify = null,
        bool silent = false)
    {
        lock (Gate)
        {
            int clampedKelvin = Math.Clamp(colorTempKelvin, DisplayColorToneController.MinKelvin, DisplayColorToneController.MaxKelvin);
            if (level == ShadowBoostLevel.Off && clampedKelvin == DisplayColorToneController.StandardKelvin)
            {
                if (_usingMagnificationFallback)
                {
                    GpuController.SetMagnificationShadowLift(0);
                    _usingMagnificationFallback = false;
                }

                if (_savedBaselineRamp is not null)
                {
                    string? restoreDev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName() ?? _savedDeviceName;
                    if (!string.IsNullOrWhiteSpace(restoreDev))
                    {
                        if (!TrySetGammaRampOnDevice(restoreDev, _savedBaselineRamp))
                            _ = TrySetGammaRampOnDevice(restoreDev, BuildRamp(ShadowBoostLevel.Off, DisplayColorToneController.StandardKelvin));
                    }
                    _savedBaselineRamp = null;
                    _savedDeviceName = null;
                }

                CurrentLevel = ShadowBoostLevel.Off;
                if (!silent)
                {
                    notify?.Invoke(L.T(
                        "Высветление теней (шутеры): Выкл.",
                        "Shooter shadow boost: Off.",
                        "射击暗部提亮：关闭。"));
                }
                return true;
            }

            string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
            if (string.IsNullOrWhiteSpace(dev))
            {
                if (!silent)
                {
                    notify?.Invoke(L.T(
                        "Встроенный экран ноутбука сейчас не активен.",
                        "Built-in laptop display is not active.",
                        "笔记本内置屏幕当前未激活。"));
                }
                return false;
            }

            if (ExtendedTools.DisplayColorManager.IsBuiltInHdrActive())
            {
                if (!silent)
                {
                    notify?.Invoke(L.T(
                        "На встроенном экране включён HDR — настройка тона и теней работает только в режиме SDR.",
                        "HDR is active on the built-in display — tone and shadow boost work in SDR mode only.",
                        "内置屏幕已开启 HDR，色温与暗部提亮仅支持 SDR 模式。"));
                }
                return false;
            }

            if (TryApplyHardwareGamma(dev, BuildRamp(level, clampedKelvin)))
            {
                if (_usingMagnificationFallback)
                {
                    GpuController.SetMagnificationShadowLift(0);
                    _usingMagnificationFallback = false;
                }

                CurrentLevel = level;
                if (!silent)
                {
                    notify?.Invoke(L.T(
                        $"Высветление теней (шутеры): {GetLevelLabel(level)}.",
                        $"Shooter shadow boost: {GetLevelLabel(level)}.",
                        $"射击暗部提亮：{GetLevelLabel(level)}。"));
                }
                return true;
            }

            if (level != ShadowBoostLevel.Off && GpuController.SetMagnificationShadowLift((int)level))
            {
                _usingMagnificationFallback = true;
                CurrentLevel = level;
                if (!silent)
                {
                    notify?.Invoke(L.T(
                        $"Высветление теней (шутеры): {GetLevelLabel(level)} (программный фильтр).",
                        $"Shooter shadow boost: {GetLevelLabel(level)} (software filter).",
                        $"射击暗部提亮：{GetLevelLabel(level)}（软件滤镜）。"));
                }
                return true;
            }

            if (!silent)
            {
                notify?.Invoke(L.T(
                    "Не удалось применить 1D-коррекцию экрана для встроенной матрицы.",
                    "Could not apply 1D display correction to the built-in panel.",
                    "无法为内置屏幕应用一维色彩校正。"));
            }
            return false;
        }
    }

    internal static ShadowBoostLevel Cycle(Action<string>? notify = null)
    {
        ShadowBoostLevel next = CurrentLevel switch
        {
            ShadowBoostLevel.Off => ShadowBoostLevel.Soft,
            ShadowBoostLevel.Soft => ShadowBoostLevel.Strong,
            _ => ShadowBoostLevel.Off
        };
        Apply(next, notify);
        return CurrentLevel;
    }

    internal static void Reset()
    {
        try
        {
            if (CurrentLevel != ShadowBoostLevel.Off)
                Apply(ShadowBoostLevel.Off, notify: null);
        }
        catch { }
    }

    internal static void ResetAll()
    {
        try
        {
            bool needsReset;
            lock (Gate)
            {
                needsReset = _savedBaselineRamp is not null
                    || CurrentLevel != ShadowBoostLevel.Off
                    || _usingMagnificationFallback;
            }
            if (needsReset)
                _ = ApplyCombined(ShadowBoostLevel.Off, DisplayColorToneController.StandardKelvin, notify: null, silent: true);
        }
        catch { }
    }

    private static bool TryApplyHardwareGamma(string deviceName, ushort[] ramp)
    {
        IntPtr hdc = CreateDCW(null, deviceName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero)
            return false;

        try
        {
            ushort[]? capturedBaseline = null;
            if (_savedBaselineRamp is null)
            {
                var baseline = new ushort[768];
                capturedBaseline = GetDeviceGammaRamp(hdc, baseline)
                    ? baseline
                    : BuildRamp(ShadowBoostLevel.Off);
            }

            if (!SetDeviceGammaRamp(hdc, ramp))
                return false;

            if (_savedBaselineRamp is null && capturedBaseline is not null)
            {
                _savedBaselineRamp = capturedBaseline;
                _savedDeviceName = deviceName;
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _ = DeleteDC(hdc);
        }
    }

    private static bool TrySetGammaRampOnDevice(string deviceName, ushort[] ramp)
    {
        IntPtr hdc = CreateDCW(null, deviceName, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero)
            return false;

        try
        {
            return SetDeviceGammaRamp(hdc, ramp);
        }
        catch
        {
            return false;
        }
        finally
        {
            _ = DeleteDC(hdc);
        }
    }
}
