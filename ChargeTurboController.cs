using System;

namespace MagicTray;

internal static class ChargeTurboController
{
    internal const ulong ReadChargeSpeedCommand = 0x00003406UL;
    internal const ulong SetChargeSpeedCommand = 0x00003306UL;

    internal const int ProtocolUnsupported = 0;
    internal const int ProtocolChargeSpeed06 = 1;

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
                return ProtocolChargeSpeed06;
            }
            catch (HonorWmiCommandException)
            {
                state = null;
                return ProtocolUnsupported;
            }
            catch
            {
                state = null;
                return ProtocolChargeSpeed06;
            }
        }

        // При cachedProtocol == null или устаревшем значении (например, 2 от старых сборок)
        // проверяем ТОЛЬКО безопасный протокол группы 0x06 (0x3406).
        try
        {
            var primary = ParseReadOutput(invoke(ReadChargeSpeedCommand));
            if (primary.HasValue)
            {
                state = primary;
                return ProtocolChargeSpeed06;
            }

            state = null;
            return null;
        }
        catch (HonorWmiCommandException)
        {
            state = null;
            return ProtocolUnsupported;
        }
        catch
        {
            state = null;
            return null;
        }
    }

    internal static bool? TryRead(HonorWmiSession session)
    {
        var resolved = ProbeAndRead(HardwareSettings.ChargeTurboProtocol, cmd => session.Call(cmd, silentOnRejected: true), out var state);
        if (resolved == ProtocolUnsupported)
        {
            HardwareSettings.ChargeTurboProtocol = ProtocolUnsupported;
            HardwareSettings.ChargeTurboSupported = false;
            HardwareSettings.ChargeTurboEnabled = false;
        }
        else if (resolved == ProtocolChargeSpeed06 && HardwareSettings.ChargeTurboProtocol != ProtocolChargeSpeed06)
        {
            HardwareSettings.ChargeTurboProtocol = ProtocolChargeSpeed06;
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
        bool? verified;
        try
        {
            verified = SetChargeSpeed06(session, enabled);
        }
        catch (HonorWmiCommandException ex)
        {
            HardwareSettings.ChargeTurboProtocol = ProtocolUnsupported;
            HardwareSettings.ChargeTurboSupported = false;
            HardwareSettings.ChargeTurboEnabled = false;
            throw new InvalidOperationException(L.T(
                "Быстрая зарядка (Charge Turbo) не поддерживается BIOS этой модели.",
                "Fast charging (Charge Turbo) is not supported by this model's BIOS.",
                "此机型的 BIOS 不支持极速充电 (Charge Turbo)。"), ex);
        }

        HardwareSettings.ChargeTurboProtocol = ProtocolChargeSpeed06;
        HardwareSettings.ChargeTurboSupported = true;
        HardwareSettings.ChargeTurboEnabled = verified ?? enabled;
    }

    private static bool? SetChargeSpeed06(HonorWmiSession session, bool enabled)
    {
        if (enabled)
        {
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeEnabled));
            return TryReadCommand(session, ReadChargeSpeedCommand);
        }

        try
        {
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeOff));
            return TryReadCommand(session, ReadChargeSpeedCommand);
        }
        catch (HonorWmiCommandException)
        {
            // Если BIOS отклонил 0 для выключения 0x3306, пробуем 2.
            session.Call(BuildSetCommand(SetChargeSpeedCommand, ModeDisabledOrLimited));
            return TryReadCommand(session, ReadChargeSpeedCommand);
        }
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