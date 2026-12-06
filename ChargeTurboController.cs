using System;

namespace MagicTray;

internal static class ChargeTurboController
{
    internal const ulong ReadChargeSpeedCommand = 0x00003406UL;
    internal const ulong SetChargeSpeedCommand = 0x00003306UL;

    internal const ulong LegacyGetStatusCommand = 0x00001303UL;
    internal const ulong LegacySetStateCommand = 0x00001203UL;

    internal const int ProtocolUnsupported = 0;
    internal const int ProtocolChargeSpeed06 = 1;
    internal const int ProtocolLegacy03 = 2;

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

    internal static int? ProbeAndRead(int? cachedProtocol, Func<ulong, byte[]?> invoke, out bool? state)
    {
        if (cachedProtocol == ProtocolUnsupported)
        {
            state = null;
            return ProtocolUnsupported;
        }

        if (cachedProtocol == ProtocolChargeSpeed06)
        {
            try
            {
                state = ParseReadOutput(invoke(ReadChargeSpeedCommand));
            }
            catch
            {
                state = null;
            }
            return ProtocolChargeSpeed06;
        }

        if (cachedProtocol == ProtocolLegacy03)
        {
            try
            {
                state = ParseReadOutput(invoke(LegacyGetStatusCommand));
            }
            catch
            {
                state = null;
            }
            return ProtocolLegacy03;
        }

        bool primaryRejected = false;
        try
        {
            var primary = ParseReadOutput(invoke(ReadChargeSpeedCommand));
            if (primary.HasValue)
            {
                state = primary;
                return ProtocolChargeSpeed06;
            }
        }
        catch (HonorWmiCommandException)
        {
            primaryRejected = true;
        }
        catch
        {
            state = null;
            return null;
        }

        try
        {
            var legacy = ParseReadOutput(invoke(LegacyGetStatusCommand));
            if (legacy.HasValue)
            {
                state = legacy;
                return ProtocolLegacy03;
            }
        }
        catch (HonorWmiCommandException)
        {
            state = null;
            return primaryRejected ? ProtocolUnsupported : null;
        }
        catch
        {
            state = null;
            return null;
        }

        state = null;
        return null;
    }

    internal static bool? TryRead(HonorWmiSession session)
    {
        var resolved = ProbeAndRead(HardwareSettings.ChargeTurboProtocol, session.Call, out var state);
        if (resolved.HasValue && resolved != HardwareSettings.ChargeTurboProtocol)
        {
            HardwareSettings.ChargeTurboProtocol = resolved.Value;
            if (resolved.Value == ProtocolUnsupported)
                HardwareSettings.ChargeTurboSupported = false;
        }
        return state;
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
        int? proto = HardwareSettings.ChargeTurboProtocol;
        if (proto is null)
        {
            TryRead(session);
            proto = HardwareSettings.ChargeTurboProtocol;
        }

        bool? verified = null;
        if (proto == ProtocolLegacy03)
        {
            verified = SetLegacy(session, enabled);
        }
        else if (proto == ProtocolChargeSpeed06)
        {
            verified = SetChargeSpeed06(session, enabled);
        }
        else
        {
            bool primarySupported = false;
            try
            {
                verified = SetChargeSpeed06(session, enabled, () => primarySupported = true);
                HardwareSettings.ChargeTurboProtocol = ProtocolChargeSpeed06;
            }
            catch (HonorWmiCommandException) when (!primarySupported)
            {
                verified = SetLegacy(session, enabled);
                HardwareSettings.ChargeTurboProtocol = ProtocolLegacy03;
            }
        }

        HardwareSettings.ChargeTurboSupported = true;
        HardwareSettings.ChargeTurboEnabled = verified ?? enabled;
    }

    private static bool? SetChargeSpeed06(HonorWmiSession session, bool enabled, Action? onAccepted = null)
    {
        if (enabled)
        {
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeEnabled));
            onAccepted?.Invoke();
            return TryReadCommand(session, ReadChargeSpeedCommand);
        }

        bool accepted = false;
        bool? verified;
        try
        {
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeOff));
            accepted = true;
            onAccepted?.Invoke();
            verified = TryReadCommand(session, ReadChargeSpeedCommand);
        }
        catch (HonorWmiCommandException)
        {
            verified = true;
        }

        if (verified == true || !accepted)
        {
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeDisabledOrLimited));
            onAccepted?.Invoke();
            verified = TryReadCommand(session, ReadChargeSpeedCommand);
        }

        return verified;
    }

    private static bool? SetLegacy(HonorWmiSession session, bool enabled)
    {
        byte legacyMode = enabled ? ModeEnabled : ModeDisabledOrLimited;
        session.Call(BuildSetCommand(LegacySetStateCommand, legacyMode));
        return TryReadCommand(session, LegacyGetStatusCommand);
    }

    private static bool? TryReadCommand(HonorWmiSession session, ulong cmd)
    {
        try
        {
            return ParseReadOutput(session.Call(cmd));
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