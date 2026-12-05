using System;

namespace MagicTray;

internal static class ChargeTurboController
{
    private const ulong GetStatusCommand = 0x00001303;
    private const ulong SetStateCommand = 0x00001203;

    private const byte ModeEnabled = 1;
    private const byte ModeDisabledOrLimited = 2;

    internal static bool? TryRead(HonorWmiSession session)
    {
        try
        {
            var output = session.Call(GetStatusCommand);
            return output.Length > 1 ? output[1] == ModeEnabled : null;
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
        byte mode = enabled ? ModeEnabled : ModeDisabledOrLimited;
        using var session = new HonorWmiSession();
        var command = SetStateCommand | ((ulong)mode << 16);
        session.Call(command);
        HardwareSettings.ChargeTurboSupported = true;
        HardwareSettings.ChargeTurboEnabled = enabled;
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