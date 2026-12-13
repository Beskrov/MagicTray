namespace MagicTray;

/// <summary>
/// Аппаратное управление опцией BIOS «Включение выключенного ноутбука при открытии крышки»
/// (Power on by opening lid / Lid Power On) через HONOR BIOS WMI (OemWMIfun):
/// - Group 0x06, Cmd 0x1E (ACPI GPLO) — чтение состояния (output[1]: 1 = вкл, 0 = выкл);
/// - Group 0x06, Cmd 0x1D (ACPI SPLO) — запись состояния (arg16: 1 = вкл, 0 = выкл; пишет в H_EC.LOPO и сохраняет в EC/CMOS).
/// </summary>
internal static class LidPowerOnController
{
    internal const ulong GetCommand = 0x00001E06; // Group 0x06, Subcommand 0x1E (GPLO)
    internal const ulong SetCommand = 0x00001D06; // Group 0x06, Subcommand 0x1D (SPLO)

    internal static ulong BuildSetCommand(bool enabled)
        => SetCommand | ((ulong)(enabled ? 1 : 0) << 16);

    internal static bool? ParseGetOutput(byte[]? output)
    {
        if (output is null || output.Length < 2 || output[0] != 0)
            return null;

        return output[1] switch
        {
            1 => true,
            0 => false,
            _ => null
        };
    }

    /// <summary>
    /// Читает состояние Lid Power On в рамках открытой сессии HonorWmiSession.
    /// Возвращает null, если прошивка модели не поддерживает GPLO.
    /// </summary>
    internal static bool? TryRead(HonorWmiSession session)
    {
        try
        {
            return ParseGetOutput(session.Call(GetCommand, silentOnRejected: true));
        }
        catch (HonorWmiCommandException)
        {
            return null;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read BIOS Lid Power On state (GPLO)", exception);
            return null;
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        using var session = new HonorWmiSession();
        session.Call(BuildSetCommand(enabled));
        var verified = TryRead(session);
        HardwareSettings.LidPowerOnSupported = true;
        HardwareSettings.LidPowerOnEnabled = verified ?? enabled;
    }
}
