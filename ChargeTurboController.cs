using System;

namespace MagicTray;

internal static class ChargeTurboController
{
    internal const ulong ReadChargeSpeedCommand = 0x00003406UL;
    internal const ulong SetChargeSpeedCommand = 0x00003306UL;

    private const ulong LegacyGetStatusCommand = 0x00001303UL;
    private const ulong LegacySetStateCommand = 0x00001203UL;

    private const byte ModeEnabled = 1;
    private const byte ModeOff = 0;
    private const byte ModeDisabledOrLimited = 2;

    internal static ulong BuildSetCommand(ulong baseCmd, byte mode) => baseCmd | ((ulong)mode << 16);

    internal static bool? ParseReadOutput(byte[]? output)
    {
        if (output is null || output.Length < 2 || output[0] != 0)
            return null;

        return output[1] switch
        {
            ModeEnabled => true,
            ModeOff or ModeDisabledOrLimited => false,
            _ => null
        };
    }

    internal static bool? TryRead(HonorWmiSession session)
    {
        try
        {
            var primary = ParseReadOutput(session.Call(ReadChargeSpeedCommand));
            if (primary.HasValue)
                return primary;
        }
        catch (HonorWmiCommandException)
        {
            // Пробуем запасную команду для моделей без 0x3406.
        }
        catch
        {
            return null;
        }

        try
        {
            return ParseReadOutput(session.Call(LegacyGetStatusCommand));
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryGetEnabled(out bool enabled)
    {
        enabled = false;
        try
        {
            using var session = new HonorWmiSession();
            var state = TryRead(session);
            if (!state.HasValue)
                return false;

            enabled = state.Value;
            HardwareSettings.ChargeTurboSupported = true;
            HardwareSettings.ChargeTurboEnabled = enabled;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        using var session = new HonorWmiSession();
        bool? verified = null;
        bool primarySupported = false;

        try
        {
            if (enabled)
            {
                session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeEnabled));
                primarySupported = true;
                verified = TryReadPrimary(session);
            }
            else
            {
                try
                {
                    session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeOff));
                    primarySupported = true;
                    verified = TryReadPrimary(session);
                }
                catch (HonorWmiCommandException)
                {
                    verified = true;
                }

                if (verified == true || !primarySupported)
                {
                    session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeDisabledOrLimited));
                    primarySupported = true;
                    verified = TryReadPrimary(session);
                }
            }
        }
        catch (HonorWmiCommandException) when (!primarySupported)
        {
            // Запасной путь для более старых прошивок без 0x3306.
            byte legacyMode = enabled ? ModeEnabled : ModeDisabledOrLimited;
            session.Call(BuildSetCommand(LegacySetStateCommand, legacyMode));
            verified = TryRead(session);
        }

        HardwareSettings.ChargeTurboSupported = true;
        HardwareSettings.ChargeTurboEnabled = verified ?? enabled;
    }

    private static bool? TryReadPrimary(HonorWmiSession session)
    {
        try
        {
            return ParseReadOutput(session.Call(ReadChargeSpeedCommand));
        }
        catch
        {
            return null;
        }
    }

    internal static bool TrySetEnabled(bool enabled)
    {
        try
        {
            SetEnabled(enabled);
            return true;
        }
        catch
        {
            return false;
        }
    }
}