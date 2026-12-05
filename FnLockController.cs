namespace MagicTray;

/// <summary>
/// Управление Fn-Lock через HONOR BIOS WMI (0x0604 чтение / 0x0704 запись):
/// 1 = стандартные F1–F12, 2 = мультимедийные клавиши.
/// </summary>
internal static class FnLockController
{
    private const ulong GetFnLockCommand = 0x00000604;
    private const ulong SetFnLockCommand = 0x00000704;

    private const byte StandardFKeys = 1;
    private const byte MediaKeys = 2;

    /// <summary>
    /// Читает состояние Fn-Lock в рамках уже открытой сессии HonorWmiSession.
    /// Возвращает null, если модель не поддерживает команду.
    /// </summary>
    internal static bool? TryRead(HonorWmiSession session)
    {
        try
        {
            var output = session.Call(GetFnLockCommand);
            if (output.Length > 1)
            {
                return output[1] switch
                {
                    StandardFKeys => true,
                    MediaKeys => false,
                    _ => null
                };
            }
            return null;
        }
        catch (HonorWmiCommandException)
        {
            return null;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read Fn-Lock state", exception);
            return null;
        }
    }

    internal static void SetEnabled(bool standardFKeys)
    {
        using var session = new HonorWmiSession();
        byte mode = standardFKeys ? StandardFKeys : MediaKeys;
        session.Call(SetFnLockCommand | ((ulong)mode << 16));
        HardwareSettings.FnLockEnabled = standardFKeys;
        HardwareSettings.FnLockSupported = true;
    }
}
