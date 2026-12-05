using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Снижает фоновое потребление CPU и RAM: включает режим энергоэффективности
/// Windows 11 (EcoQoS) и аккуратно сбрасывает неиспользуемые страницы памяти.
/// </summary>
internal static class ProcessEfficiency
{
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        int processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint flags);

    /// <summary>Включает Windows 11 Efficiency Mode (EcoQoS) для фонового процесса.</summary>
    internal static void EnableEfficiencyMode()
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = ProcessPowerThrottlingExecutionSpeed
            };
            SetProcessInformation(
                GetCurrentProcess(),
                ProcessPowerThrottling,
                ref state,
                Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch
        {
            // На Windows 10 или старых сборках EcoQoS может быть недоступен — игнорируем.
        }
    }

    /// <summary>Освобождает неиспользуемый рабочий набор оперативной памяти процесса.</summary>
    internal static void TrimWorkingSet()
    {
        try
        {
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch
        {
        }
    }
}
