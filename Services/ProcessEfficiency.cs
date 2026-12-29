using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Снижает фоновое потребление CPU и RAM: включает режим энергоэффективности
/// Windows 11 (EcoQoS) и аккуратно сбрасывает неиспользуемые страницы памяти.
/// </summary>
internal static class ProcessEfficiency
{
    private const int ProcessPowerThrottling = 4;
    private const int ThreadPowerThrottling = 3;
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

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        int processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadInformation(
        IntPtr hThread,
        int threadInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE threadInformation,
        int threadInformationSize);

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

    /// <summary>
    /// Выводит текущий UI-поток из режима EcoQoS (энергосберегающие ядра),
    /// чтобы открытие окон, раскладка и GDI+ отрисовка работали без рывков и задержек,
    /// пока остальные фоновые потоки процесса остаются в энергоэффективном режиме.
    /// </summary>
    internal static bool OptCurrentThreadOutOfEfficiencyMode()
        => OptCurrentThreadOutOfEfficiencyModeCore(HardwareSettings.UiEcoQoSOptOut);

    internal static bool OptWmiThreadOutOfEfficiencyMode()
        => OptCurrentThreadOutOfEfficiencyModeCore(HardwareSettings.WmiWorkerEcoQoSOptOut);

    /// <summary>
    /// Unconditionally opts an active benchmark worker thread out of EcoQoS so Windows 11
    /// does not park CPU benchmark threads onto E-cores on hybrid processors.
    /// </summary>
    internal static bool OptBenchmarkWorkerThreadOutOfEfficiencyMode()
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = 0
            };
            return SetThreadInformation(
                GetCurrentThread(),
                ThreadPowerThrottling,
                ref state,
                Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch
        {
            return false;
        }
    }

    private static bool OptCurrentThreadOutOfEfficiencyModeCore(bool enabled)
    {
        if (!SafeModePolicy.IsFeatureAllowed(SafeModeFeature.EcoQoSOptOut) || !enabled)
            return false;

        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = 0
            };
            return SetThreadInformation(
                GetCurrentThread(),
                ThreadPowerThrottling,
                ref state,
                Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch
        {
            return false;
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
