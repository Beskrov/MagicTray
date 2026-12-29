// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Controls display color temperature (manual Cool / Standard / Warm + slider) and optional
/// ambient Auto-Tone (true KELVIN / chromaticity CCT when supported, adaptive lux curve otherwise).
/// Composes into a single 1D gamma ramp with DisplayShadowBoostController without touching 3D LUT/ICC.
/// </summary>
internal sealed class DisplayColorToneController : IMagicTrayModule
{
    internal const int CoolKelvin = 7500;
    internal const int StandardKelvin = 6500;
    internal const int WarmKelvin = 5500;
    internal const int MinKelvin = 4500;
    internal const int MaxKelvin = 8500;

    private const int AutoToneHysteresisKelvin = 75;
    private const long AutoToneMinIntervalMs = 1500;
    private const string AlsOwnerKey = "display_auto_tone";

    private static readonly Lock Gate = new();
    private static int? _autoTargetKelvin;
    private static int _lastAppliedAutoKelvin = StandardKelvin;
    private static long _lastAutoApplyTick;
    private static bool _subscribed;
    private static bool _disposed;

    internal static Func<bool>? IsBuiltInHdrActiveOverrideForTest { get; set; }
    internal static Func<ShadowBoostLevel, int, Action<string>?, bool, bool>? ApplyCombinedOverrideForTest { get; set; }

    internal static readonly DisplayColorToneController Instance = new();

    private static bool IsBuiltInHdrActive()
        => IsBuiltInHdrActiveOverrideForTest?.Invoke() ?? ExtendedTools.DisplayColorManager.IsBuiltInHdrActive();

    private static bool ApplyCombinedCore(ShadowBoostLevel level, int colorTempKelvin, Action<string>? notify, bool silent)
        => ApplyCombinedOverrideForTest is { } ov
            ? ov(level, colorTempKelvin, notify, silent)
            : DisplayShadowBoostController.ApplyCombined(level, colorTempKelvin, notify, silent);

    public string ModuleId => "display_color_tone";
    public bool IsRunning
    {
        get
        {
            lock (Gate)
                return HardwareSettings.DisplayAutoToneEnabled && _subscribed;
        }
    }

    internal static int EffectiveKelvin
    {
        get
        {
            int? autoK;
            lock (Gate)
                autoK = _autoTargetKelvin;
            if (HardwareSettings.DisplayAutoToneEnabled && autoK is { } k)
                return Math.Clamp(k, MinKelvin, MaxKelvin);
            return Math.Clamp(HardwareSettings.DisplayColorTempKelvin, MinKelvin, MaxKelvin);
        }
    }

    internal static bool HasActiveToneOrShadowOverride()
        => DisplayShadowBoostController.CurrentLevel != ShadowBoostLevel.Off
           || EffectiveKelvin != StandardKelvin
           || HardwareSettings.DisplayAutoToneEnabled;

    /// <summary>
    /// Computes normalized RGB multipliers for the given color temperature (6500 K => 1.0, 1.0, 1.0).
    /// </summary>
    internal static (double R, double G, double B) ComputeKelvinMultipliers(int kelvin)
    {
        int clamped = Math.Clamp(kelvin, MinKelvin, MaxKelvin);
        if (clamped == StandardKelvin)
            return (1.0, 1.0, 1.0);

        var (r, g, b) = RawTannerHellandRgb(clamped);
        var (r65, g65, b65) = RawTannerHellandRgb(StandardKelvin);

        double rn = r / Math.Max(0.01, r65);
        double gn = g / Math.Max(0.01, g65);
        double bn = b / Math.Max(0.01, b65);
        double maxChannel = Math.Max(rn, Math.Max(gn, bn));
        if (maxChannel <= 0.0)
            return (1.0, 1.0, 1.0);

        return (
            Math.Clamp(rn / maxChannel, 0.25, 1.0),
            Math.Clamp(gn / maxChannel, 0.25, 1.0),
            Math.Clamp(bn / maxChannel, 0.25, 1.0));
    }

    private static (double R, double G, double B) RawTannerHellandRgb(int kelvin)
    {
        double temp = kelvin / 100.0;
        double r, g, b;

        if (temp <= 66.0)
        {
            r = 255.0;
            g = 99.4708025861 * Math.Log(temp) - 161.1195681661;
            b = temp <= 19.0 ? 0.0 : 138.5177312231 * Math.Log(temp - 10.0) - 305.0447927307;
        }
        else
        {
            r = 329.698727446 * Math.Pow(temp - 60.0, -0.1332047592);
            g = 288.1221695283 * Math.Pow(temp - 60.0, -0.0755148492);
            b = 255.0;
        }

        return (
            Math.Clamp(r / 255.0, 0.01, 1.0),
            Math.Clamp(g / 255.0, 0.01, 1.0),
            Math.Clamp(b / 255.0, 0.01, 1.0));
    }

    /// <summary>
    /// Converts CIE 1931 xy chromaticity coordinates to correlated color temperature (McCamy formula).
    /// </summary>
    internal static int? ComputeCctFromChromaticity(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || y <= 0.1f || x <= 0.05f || x >= 0.8f || y >= 0.8f)
            return null;

        double denom = 0.1858 - y;
        if (Math.Abs(denom) < 0.0001)
            return null;

        double n = (x - 0.3320) / denom;
        double cct = 449.0 * n * n * n + 3525.0 * n * n + 6823.3 * n + 5520.33;
        if (!double.IsFinite(cct))
            return null;

        return Math.Clamp((int)Math.Round(cct), 2000, 12000);
    }

    /// <summary>
    /// Maps an ambient light reading to a comfortable screen color temperature.
    /// Uses true KELVIN / chromaticity when available; falls back to an adaptive lux curve otherwise.
    /// </summary>
    internal static (int TargetKelvin, bool UsedTrueColorSensor) ComputeAutoToneKelvin(AmbientLightReading reading)
    {
        int? ambientCct = null;
        if (reading.ColorTempKelvin is { } rawK && float.IsFinite(rawK) && rawK is >= 2000f and <= 12000f)
            ambientCct = (int)Math.Round(rawK);
        else if (reading.ChromaticityX is { } cx && reading.ChromaticityY is { } cy)
            ambientCct = ComputeCctFromChromaticity(cx, cy);

        if (ambientCct.HasValue)
        {
            double blended = StandardKelvin + (ambientCct.Value - StandardKelvin) * 0.45;
            return (Math.Clamp((int)Math.Round(blended / 25.0) * 25, 5200, 7200), true);
        }

        float lux = Math.Max(0f, reading.Lux);
        if (lux <= 10f)
            return (5400, false);
        if (lux >= 400f)
            return (StandardKelvin, false);

        // Smooth logarithmic interpolation from 10 lx (5400 K) to 400 lx (6500 K).
        double t = Math.Log10(lux / 10.0) / Math.Log10(400.0 / 10.0);
        double kelvin = 5400.0 + (StandardKelvin - 5400.0) * Math.Clamp(t, 0.0, 1.0);
        int rounded = (int)Math.Round(kelvin / 25.0) * 25;
        return (Math.Clamp(rounded, 5400, StandardKelvin), false);
    }

    public void Start()
    {
        if (_disposed)
            return;
        if (HardwareSettings.DisplayAutoToneEnabled)
        {
            AttachAls();
            EvaluateAutoToneNow(force: true);
        }
        else if (HardwareSettings.DisplayColorTempKelvin != StandardKelvin)
        {
            ReapplyIfNeeded();
        }
    }

    public void Stop() => DetachAls();

    public void UnloadContent()
    {
        // No UI tree held in memory.
    }

    internal static bool SetManualKelvin(int kelvin, Action<string>? notify = null, bool silent = false)
    {
        int clamped = Math.Clamp(kelvin, MinKelvin, MaxKelvin);
        if (IsBuiltInHdrActive())
        {
            if (!silent)
            {
                notify?.Invoke(L.T(
                    "На встроенном экране включён HDR — настройка тона работает только в режиме SDR.",
                    "HDR is active on the built-in display — color tone works in SDR mode only.",
                    "内置屏幕已开启 HDR，色温调节仅支持 SDR 模式。"));
            }
            return false;
        }

        bool ok = ApplyCombinedCore(
            DisplayShadowBoostController.CurrentLevel,
            clamped,
            notify,
            silent: true);
        if (!ok)
            return false;

        if (HardwareSettings.DisplayAutoToneEnabled)
            Instance.SetAutoToneEnabled(false, notify: null, reapplyManual: false);

        HardwareSettings.DisplayColorTempKelvin = clamped;
        lock (Gate)
            _autoTargetKelvin = null;

        if (!silent)
        {
            notify?.Invoke(L.T(
                $"Тон экрана: {clamped} K.",
                $"Display tone: {clamped} K.",
                $"屏幕色温：{clamped} K。"));
        }
        return true;
    }

    internal bool SetAutoToneEnabled(bool enabled, Action<string>? notify = null, bool reapplyManual = true)
    {
        if (enabled && IsBuiltInHdrActive())
        {
            notify?.Invoke(L.T(
                "На встроенном экране включён HDR — автотон работает только в режиме SDR.",
                "HDR is active on the built-in display — Auto-Tone works in SDR mode only.",
                "内置屏幕已开启 HDR，自动色温仅支持 SDR 模式。"));
            return false;
        }

        HardwareSettings.DisplayAutoToneEnabled = enabled;
        if (enabled)
        {
            AttachAls();
            EvaluateAutoToneNow(force: true);
            notify?.Invoke(L.T(
                "Автотон экрана включён.",
                "Display Auto-Tone enabled.",
                "屏幕自动色温已开启。"));
        }
        else
        {
            DetachAls();
            lock (Gate)
                _autoTargetKelvin = null;
            if (reapplyManual)
            {
                _ = ApplyCombinedCore(
                    DisplayShadowBoostController.CurrentLevel,
                    HardwareSettings.DisplayColorTempKelvin,
                    notify,
                    silent: true);
            }
            notify?.Invoke(L.T(
                "Автотон экрана выключен.",
                "Display Auto-Tone disabled.",
                "屏幕自动色温已关闭。"));
        }
        return true;
    }

    internal static void ReapplyIfNeeded()
    {
        if (IsBuiltInHdrActive())
            return;

        if (DisplayShadowBoostController.CurrentLevel == ShadowBoostLevel.Off
            && EffectiveKelvin == StandardKelvin)
            return;

        _ = ApplyCombinedCore(
            DisplayShadowBoostController.CurrentLevel,
            EffectiveKelvin,
            notify: null,
            silent: true);
    }

    internal static void ResetToStandardOnExit()
    {
        Instance.DetachAls();
        if (ApplyCombinedOverrideForTest is { } ov)
        {
            if (HasActiveToneOrShadowOverride())
                _ = ov(ShadowBoostLevel.Off, StandardKelvin, null, true);
            return;
        }
        DisplayShadowBoostController.ResetAll();
    }

    private void AttachAls()
    {
        lock (Gate)
        {
            if (_subscribed || _disposed)
                return;
            AmbientLightSensor.FullReadingUpdated += OnAlsReading;
            _subscribed = true;
        }
        AmbientLightSensor.SetPersistentSubscriptionOwner(AlsOwnerKey, true);
    }

    private void DetachAls()
    {
        bool wasSub;
        lock (Gate)
        {
            wasSub = _subscribed;
            if (_subscribed)
            {
                AmbientLightSensor.FullReadingUpdated -= OnAlsReading;
                _subscribed = false;
            }
        }
        if (wasSub)
            AmbientLightSensor.SetPersistentSubscriptionOwner(AlsOwnerKey, false);
    }

    private void EvaluateAutoToneNow(bool force)
    {
        if (!SessionContext.IsActiveConsoleSession())
            return;
        var reading = AmbientLightSensor.TryReadLux();
        if (reading.HasReading)
            ApplyAutoToneReading(reading, force);
    }

    private void OnAlsReading(AmbientLightReading reading)
    {
        if (!HardwareSettings.DisplayAutoToneEnabled || !SessionContext.IsActiveConsoleSession())
            return;
        ApplyAutoToneReading(reading, force: false);
    }

    private void ApplyAutoToneReading(AmbientLightReading reading, bool force)
    {
        if (IsBuiltInHdrActive())
            return;

        var (target, _) = ComputeAutoToneKelvin(reading);
        long now = Environment.TickCount64;
        if (!force)
        {
            lock (Gate)
            {
                if (Math.Abs(target - _lastAppliedAutoKelvin) < AutoToneHysteresisKelvin)
                    return;
                if (now - _lastAutoApplyTick < AutoToneMinIntervalMs)
                    return;
            }
        }

        if (!ApplyCombinedCore(
            DisplayShadowBoostController.CurrentLevel,
            target,
            notify: null,
            silent: true))
        {
            return;
        }

        lock (Gate)
        {
            _autoTargetKelvin = target;
            _lastAppliedAutoKelvin = target;
            _lastAutoApplyTick = now;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        DetachAls();
    }
}
