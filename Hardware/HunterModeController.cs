using System;

namespace MagicTray;

internal static class HunterModeController
{
    private const ulong GetModeCommand = 0x00000E04;
    private const ulong SetModeCommand = 0x00000F04;

    private const byte SmartMode = 0;
    private const byte HunterMode = 3;

    internal static bool IsHunterActive()
    {
        try
        {
            using var session = new HonorWmiSession();
            var output = session.Call(GetModeCommand);
            if (output.Length > 1)
            {
                bool active = output[1] == HunterMode;
                HardwareSettings.HunterModeActive = active;
                return active;
            }
        }
        catch
        {
        }
        return HardwareSettings.HunterModeActive;
    }

    internal static void SetEnabled(bool enabled)
    {
        bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
        var targetMode = enabled
            ? (isFiveMode ? HonorBiosPowerMode.UltimateHunter : HonorBiosPowerMode.Hunter)
            : HonorBiosPowerMode.Smart;
        byte rawCode = BiosPowerModeController.ToRawCode(targetMode, isFiveMode);
        BiosPowerModeController.SetRawMode(rawCode);
    }

    internal static bool TrySetHunterEnabled(bool enabled)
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

    internal static bool Toggle() => TrySetHunterEnabled(!IsHunterActive());
}