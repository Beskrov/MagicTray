namespace MagicTray;

internal enum KeyboardBacklightLevel
{
    Off,
    Low,
    High
}

internal sealed class KeyboardBacklightController
{
    private const ulong GetModeCommand = 0x00001306;
    private const ulong SetModeCommand = 0x00001406;
    private const ulong SetAutoLevelCommand = 0x00001506;
    private const ulong SetTimeoutCommand = 0x00001106;
    private const ulong LegacyGetLevelCommand = 0x00000702;
    private const ulong LegacySetLevelCommand = 0x00000602;
    private const byte ModeOff = 0x02;
    private const byte ModeLow = 0x03;
    private const byte ModeHigh = 0x04;
    private const byte ModeAuto = 0x10;

    internal void SetLevel(KeyboardBacklightLevel level)
    {
        using var session = new HonorWmiSession();
        SetLevel(session, level);
    }

    /// <summary>Уровень и таймаут за одно подключение к BIOS.</summary>
    internal void SetState(KeyboardBacklightLevel level, ushort timeoutSeconds)
    {
        using var session = new HonorWmiSession();
        SetLevel(session, level);
        session.Call(SetTimeoutCommand | ((ulong)timeoutSeconds << 16));
    }

    private static void SetLevel(HonorWmiSession session, KeyboardBacklightLevel level)
    {
        var mode = level switch
        {
            KeyboardBacklightLevel.Off => ModeOff,
            KeyboardBacklightLevel.Low => ModeLow,
            KeyboardBacklightLevel.High => ModeHigh,
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };

        bool useExperimentalLegacy = HardwareSettings.ExperimentalLegacyBacklightWmi
            && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.LegacyBacklightWmi);

        try
        {
            session.Call(SetModeCommand | ((ulong)mode << 16));
            if (useExperimentalLegacy)
            {
                try
                {
                    var rb = session.Call(GetModeCommand, silentOnRejected: true);
                    if (rb.Length > 0 && rb[0] != 0)
                        AppLog.Info($"Experimental WMI backlight readback (0x06 0x13): raw0=0x{rb[0]:X2}");
                }
                catch { }
            }
        }
        catch (HonorWmiCommandException exception) when (exception.ErrorCode == 1)
        {
            if (useExperimentalLegacy)
            {
                try
                {
                    byte legacyLevel = level switch
                    {
                        KeyboardBacklightLevel.Off => 0,
                        KeyboardBacklightLevel.Low => 1,
                        KeyboardBacklightLevel.High => 2,
                        _ => 0
                    };
                    _ = session.Call(LegacySetLevelCommand | ((ulong)legacyLevel << 16), silentOnRejected: true);
                    _ = session.Call(LegacyGetLevelCommand, silentOnRejected: true);
                    return;
                }
                catch { }
            }

            var brightness = level switch
            {
                KeyboardBacklightLevel.Off => 0,
                KeyboardBacklightLevel.Low => 50,
                KeyboardBacklightLevel.High => 100,
                _ => 0
            };
            session.Call(SetModeCommand | ((ulong)ModeAuto << 16));
            Thread.Sleep(10);
            session.Call(SetAutoLevelCommand | ((ulong)brightness << 16));
        }
    }

    internal void SetTimeout(ushort seconds)
    {
        HonorWmi.Call(SetTimeoutCommand | ((ulong)seconds << 16));
    }

    /// <summary>
    /// Определяет аппаратный таймаут EC (в секундах) для команды BIOS 0x00001106.
    /// При активном пробуждении от мыши отключаем клавиатурный таймер EC (0 = не выключать),
    /// чтобы подсветка не гасла во время работы мышью — простоем тогда управляет SmartBacklightService.
    /// </summary>
    internal static ushort ResolveHardwareTimeoutSeconds(ushort configuredTimeoutSeconds, bool mouseWakeEnabled)
        => mouseWakeEnabled ? (ushort)0 : configuredTimeoutSeconds;
}
