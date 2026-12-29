using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Подсистема экспериментальных аппаратных модулей (не активны в Безопасном режиме).
/// Содержит: «Системник / KVM-станция», автоотключение тачпада при внешней мыши,
/// переключатель сенсорного экрана, переключатель VBS/HVCI и запасную яркость BIOS (0x06 0x35).
/// </summary>
internal static partial class ExperimentalController
{
    private const string KvmWakeTaskName = "MagicTray KVM Wake";

    // =========================================================================
    // 1. Системник / KVM-станция
    // =========================================================================

    internal readonly record struct KvmDiagnosticStatus(
        bool SupportsS0,
        bool SupportsS3,
        bool SupportsS4,
        bool SupportsS5UsbWake,
        string WakeArmedSummary,
        int? CurrentAcHibernateSeconds);

    private static KvmDiagnosticStatus? _cachedKvmStatus;
    private static long _cachedKvmStatusTick;
    internal static void InvalidateKvmProbeCache() => _cachedKvmStatus = null;

    internal static KvmDiagnosticStatus ProbeKvmCapabilities(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedKvmStatus is not null && Environment.TickCount64 - _cachedKvmStatusTick < 15_000)
            return _cachedKvmStatus.Value;
        string sleepOut = RunPowerCfg("/a");
        bool s0 = sleepOut.Contains("S0", StringComparison.OrdinalIgnoreCase);
        bool s3 = Regex.IsMatch(sleepOut, @"\bS3\b", RegexOptions.IgnoreCase);
        bool s4 = sleepOut.Contains("S4", StringComparison.OrdinalIgnoreCase)
            || sleepOut.Contains("Гибернация", StringComparison.OrdinalIgnoreCase)
            || sleepOut.Contains("Hibernate", StringComparison.OrdinalIgnoreCase);

        string armedOut = RunPowerCfg("/devicequery wake_armed");
        var armedLines = armedOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith("NONE", StringComparison.OrdinalIgnoreCase)
                        && !l.StartsWith("Нет", StringComparison.OrdinalIgnoreCase))
            .Take(4)
            .ToArray();
        string armedSummary = armedLines.Length > 0
            ? string.Join(", ", armedLines)
            : L.T("нет активных устройств пробуждения", "none armed", "无已启用的唤醒设备");

        int? acHibSec = QueryCurrentAcHibernateSeconds();
        // На ноутбуках Honor ACPI-контроллер не поддерживает S5 Wake-on-USB при полном обесточивании.
        var result = new KvmDiagnosticStatus(s0, s3, s4, SupportsS5UsbWake: false, armedSummary, acHibSec);
        _cachedKvmStatus = result;
        _cachedKvmStatusTick = Environment.TickCount64;
        return result;
    }

    internal static int? QueryCurrentAcHibernateSeconds()
    {
        try
        {
            string outText = RunPowerCfg("/q SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE");
            // Ищем строку "Текущий индекс настройки питания от сети: 0x0000...." или английскую "Current AC Power Setting Index: 0x..."
            foreach (string line in outText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if ((line.Contains("AC Power", StringComparison.OrdinalIgnoreCase)
                     || line.Contains("от сети", StringComparison.OrdinalIgnoreCase))
                    && line.Contains("0x", StringComparison.OrdinalIgnoreCase))
                {
                    int idx = line.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0 && int.TryParse(line[(idx + 2)..].Trim(), System.Globalization.NumberStyles.HexNumber, null, out int sec))
                        return sec;
                }
            }
        }
        catch { }
        return null;
    }

    internal static bool ApplyKvmAcHibernatePolicy(bool preventHibernateOnAc)
    {
        InvalidateKvmProbeCache();
        try
        {
            if (preventHibernateOnAc)
            {
                int? prev = QueryCurrentAcHibernateSeconds();
                if (prev.HasValue && prev.Value > 0 && HardwareSettings.KvmPreviousAcHibernateSeconds is null)
                    HardwareSettings.KvmPreviousAcHibernateSeconds = prev.Value;

                _ = RunPowerCfg("/SETACVALUEINDEX SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0");
                _ = RunPowerCfg("/SETACTIVE SCHEME_CURRENT");
            }
            else
            {
                int restore = HardwareSettings.KvmPreviousAcHibernateSeconds ?? 10_800; // 3ч по умолчанию Windows
                _ = RunPowerCfg($"/SETACVALUEINDEX SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE {Math.Max(0, restore)}");
                _ = RunPowerCfg("/SETACTIVE SCHEME_CURRENT");
                HardwareSettings.KvmPreviousAcHibernateSeconds = null;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("ApplyKvmAcHibernatePolicy failed", ex);
            return false;
        }
    }

    internal static (int EnabledCount, string Details) TryArmUsbInputWakeDevices()
    {
        int count = 0;
        var names = new List<string>();
        try
        {
            string progOut = RunPowerCfg("/devicequery wake_programmable");
            foreach (string rawLine in progOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (rawLine.Contains("HID", StringComparison.OrdinalIgnoreCase)
                    || rawLine.Contains("Mouse", StringComparison.OrdinalIgnoreCase)
                    || rawLine.Contains("мышь", StringComparison.OrdinalIgnoreCase)
                    || rawLine.Contains("Keyboard", StringComparison.OrdinalIgnoreCase)
                    || rawLine.Contains("клавиат", StringComparison.OrdinalIgnoreCase)
                    || rawLine.Contains("USB", StringComparison.OrdinalIgnoreCase))
                {
                    string safeName = rawLine.Replace("\"", string.Empty).Trim();
                    if (safeName.Length < 3)
                        continue;
                    string res = RunPowerCfg($"/deviceenablewake \"{safeName}\"");
                    if (string.IsNullOrWhiteSpace(res) || !res.Contains("error", StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                        if (names.Count < 3)
                            names.Add(safeName);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("TryArmUsbInputWakeDevices failed", ex);
        }
        return (count, string.Join(", ", names));
    }

    internal static bool TryParseWakeTime(string? text, out int hour, out int minute)
    {
        hour = 8;
        minute = 55;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Trim().Split(':');
        if (parts.Length != 2)
            return false;
        if (!int.TryParse(parts[0], out hour) || !int.TryParse(parts[1], out minute))
            return false;
        return hour is >= 0 and <= 23 && minute is >= 0 and <= 59;
    }

    internal static bool ConfigureKvmWakeScheduleTask(bool enabled, string timeHhMm)
    {
        dynamic? service = null;
        dynamic? folder = null;
        dynamic? definition = null;
        dynamic? trigger = null;
        dynamic? action = null;
        try
        {
            var schedulerType = Type.GetTypeFromProgID("Schedule.Service");
            if (schedulerType is null)
                return false;
            service = Activator.CreateInstance(schedulerType);
            if (service is null)
                return false;
            service.Connect();
            folder = service.GetFolder("\\");

            if (!enabled)
            {
                try { folder.DeleteTask(KvmWakeTaskName, 0); } catch { }
                HardwareSettings.KvmWakeScheduleEnabled = false;
                return true;
            }

            if (!TryParseWakeTime(timeHhMm, out int hour, out int minute))
                return false;

            string formattedTime = $"{hour:D2}:{minute:D2}";
            DateTime startDt = DateTime.Today.AddHours(hour).AddMinutes(minute);
            if (startDt <= DateTime.Now)
                startDt = startDt.AddDays(1);

            definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "MagicTray KVM Station RTC Wake (wakes laptop from S0/S4)";
            definition.Principal.UserId = WindowsIdentity.GetCurrent().Name;
            definition.Principal.LogonType = 3;
            definition.Settings.Enabled = true;
            definition.Settings.WakeToRun = true;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;

            // 2 = TASK_TRIGGER_DAILY
            trigger = definition.Triggers.Create(2);
            trigger.StartBoundary = startDt.ToString("yyyy-MM-dd'T'HH:mm:ss");
            trigger.DaysInterval = 1;
            trigger.Enabled = true;

            string wakeExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
            action = definition.Actions.Create(0);
            action.Path = wakeExe;
            action.Arguments = "--wake-noop";

            folder.RegisterTaskDefinition(KvmWakeTaskName, definition, 6, null, null, 3, null);
            HardwareSettings.KvmWakeScheduleTime = formattedTime;
            HardwareSettings.KvmWakeScheduleEnabled = true;
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("ConfigureKvmWakeScheduleTask failed", ex);
            return false;
        }
        finally
        {
            ReleaseCom(action);
            ReleaseCom(trigger);
            ReleaseCom(definition);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    private static string RunPowerCfg(string arguments)
    {
        try
        {
            var oemEncoding = AppPaths.GetConsoleOemEncoding();
            using var p = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = oemEncoding,
                StandardErrorEncoding = oemEncoding
            });
            if (p is null)
                return string.Empty;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(3500);
            return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
        }
        catch
        {
            return string.Empty;
        }
    }

    // =========================================================================
    // 2. Автоотключение тачпада при внешней мыши (GetRawInputDeviceList)
    // =========================================================================

    private const uint RimTypeMouse = 0;
    private const uint RidiDeviceName = 0x20000007;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        StringBuilder? pData,
        ref uint pcbSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    internal static bool IsExternalPhysicalMouseDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return false;

        string u = deviceName.ToUpperInvariant();
        if (!u.Contains("HID", StringComparison.Ordinal))
            return false;

        // Исключаем встроенные тачпады I2C/ACPI, Goodix/Elan/Synaptics и виртуальные драйверы.
        if (u.Contains(@"ROOT\", StringComparison.Ordinal)
            || u.Contains("RDP_MOU", StringComparison.Ordinal)
            || u.Contains("ACPI", StringComparison.Ordinal)
            || u.Contains("I2C", StringComparison.Ordinal)
            || u.Contains("GXTP", StringComparison.Ordinal)
            || u.Contains("SYNA", StringComparison.Ordinal)
            || u.Contains("ELAN", StringComparison.Ordinal)
            || u.Contains("MSFT0001", StringComparison.Ordinal)
            || u.Contains("PTP", StringComparison.Ordinal))
            return false;

        return u.Contains(@"HID#VID_", StringComparison.Ordinal)
            || u.Contains(@"HID\VID_", StringComparison.Ordinal)
            || u.Contains("BTHLEDEVICE", StringComparison.Ordinal)
            || u.Contains("{00001812-0000-1000-8000-00805F9B34FB}", StringComparison.Ordinal);
    }

    internal static int CountExternalPhysicalMice()
    {
        try
        {
            uint count = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            _ = GetRawInputDeviceList(null, ref count, structSize);
            if (count == 0)
                return 0;

            var list = new RAWINPUTDEVICELIST[count];
            if (GetRawInputDeviceList(list, ref count, structSize) == uint.MaxValue)
                return 0;

            int externalCount = 0;
            for (int i = 0; i < count; i++)
            {
                if (list[i].dwType != RimTypeMouse)
                    continue;
                uint nameLen = 512;
                var sb = new StringBuilder(512);
                if (GetRawInputDeviceInfoW(list[i].hDevice, RidiDeviceName, sb, ref nameLen) > 0)
                {
                    if (IsExternalPhysicalMouseDeviceName(sb.ToString()))
                        externalCount++;
                }
            }
            return externalCount;
        }
        catch
        {
            return 0;
        }
    }

    internal static bool SetTouchpadEnabledDirect(bool enabled)
    {
        if (HardwareCapabilities.Current.HasHonorWmi)
        {
            try
            {
                using var session = new HonorWmiSession();
                // 0x02 0x10 <0|1> — типовой код переключения тачпада на части прошивок Honor/Huawei
                ulong cmd = 0x00001002UL | ((ulong)(enabled ? 1 : 0) << 16);
                _ = session.Call(cmd, silentOnRejected: true);
                return true;
            }
            catch { }
        }

        // Универсальный резерв: управление Precision Touchpad HID (UsagePage 0x0D, Usage 0x05) через SetupAPI.
        return SetHidDevicesByHardwareIdDisabled("HID_DEVICE_UP:000D_U:0005", disable: !enabled);
    }

    // =========================================================================
    // 3. Сенсорный экран (HID Touch Screen U:0004)
    // =========================================================================

    private const int SmDigitizer = 94;

    private static bool? _cachedTouchscreenSupported;
    private static long _cachedTouchscreenSupportedTick;

    internal static bool IsTouchscreenSupported(bool bypassCache = false)
    {
        if (!bypassCache && _cachedTouchscreenSupported is { } cached && Environment.TickCount64 - _cachedTouchscreenSupportedTick < 15_000)
            return cached;

        bool supported;
        try
        {
            int digitizer = GetSystemMetrics(SmDigitizer);
            if ((digitizer & 0xC0) != 0) // NID_INTEGRATED_TOUCH | NID_EXTERNAL_TOUCH
                supported = TryGetHidDeviceDisabledStateByHardwareId("HID_DEVICE_UP:000D_U:0004").HasValue;
            else
                supported = TryGetHidDeviceDisabledStateByHardwareId("HID_DEVICE_UP:000D_U:0004").HasValue;
        }
        catch
        {
            supported = TryGetHidDeviceDisabledStateByHardwareId("HID_DEVICE_UP:000D_U:0004").HasValue;
        }

        _cachedTouchscreenSupported = supported;
        _cachedTouchscreenSupportedTick = Environment.TickCount64;
        return supported;
    }

    internal static bool? TryGetTouchscreenDisabledState()
        => TryGetHidDeviceDisabledStateByHardwareId("HID_DEVICE_UP:000D_U:0004");

    internal static bool SetTouchscreenDisabledDirect(bool disable)
    {
        bool ok = SetHidDevicesByHardwareIdDisabled("HID_DEVICE_UP:000D_U:0004", disable);
        if (ok)
            HardwareSettings.TouchscreenDisabled = disable;
        return ok;
    }

    // =========================================================================
    // 4. Изоляция ядра VBS / HVCI
    // =========================================================================

    internal readonly record struct VbsStatusInfo(bool VbsEnabled, bool HvciEnabled);

    internal static VbsStatusInfo ReadVbsHvciStatus()
    {
        bool vbs = false;
        bool hvci = false;
        try
        {
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard", "EnableVirtualizationBasedSecurity", 0) is int v)
                vbs = v != 0;
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", 0) is int h)
                hvci = h != 0;
        }
        catch { }
        return new VbsStatusInfo(vbs, hvci);
    }

    internal static bool SetVbsHvciEnabledDirect(bool enabled)
    {
        try
        {
            int val = enabled ? 1 : 0;
            using (var dg = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard", true))
                dg?.SetValue("EnableVirtualizationBasedSecurity", val, RegistryValueKind.DWord);
            using (var hvci = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", true))
                hvci?.SetValue("Enabled", val, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("SetVbsHvciEnabledDirect failed", ex);
            return false;
        }
    }

    // =========================================================================
    // 5. Запасная яркость экрана через BIOS WMI (0x06 0x35)
    // =========================================================================

    internal static bool TryStepBiosDisplayBrightness(bool increase)
    {
        if (!HardwareCapabilities.Current.HasHonorWmi)
            return false;
        try
        {
            ulong cmd = 0x00003506UL | ((ulong)(increase ? 1 : 0) << 16);
            HonorWmi.Call(cmd);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error($"TryStepBiosDisplayBrightness({increase}) failed", ex);
            return false;
        }
    }

    // =========================================================================
    // SetupAPI helper для HID TouchScreen (000D:0004) / TouchPad (000D:0005)
    // =========================================================================

    private static readonly Guid DevClassHidGuid = new("745a17a0-74d3-11d0-b6fe-00a0c90f57da");
    private const uint DigcfPresent = 0x00000002;
    private const uint DifPropertyChange = 0x00000012;
    private const uint DicsEnable = 0x00000001;
    private const uint DicsDisable = 0x00000002;
    private const uint DicsFlagGlobal = 0x00000001;
    private const uint SpdrpHardwareId = 0x00000001;
    private const uint DnHasProblem = 0x00000400;
    private const uint CmProbDisabled = 22;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpClassInstallHeader
    {
        public uint cbSize;
        public uint InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpPropChangeParams
    {
        public SpClassInstallHeader ClassInstallHeader;
        public uint StateChange;
        public uint Scope;
        public uint HwProfile;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet, ref SpDevInfoData deviceInfoData, uint property,
        out uint propertyRegDataType, byte[]? propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParamsW(
        IntPtr deviceInfoSet, ref SpDevInfoData deviceInfoData, ref SpPropChangeParams classInstallParams, uint classInstallParamsSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint installFunction, IntPtr deviceInfoSet, ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);

    private static bool? TryGetHidDeviceDisabledStateByHardwareId(string hwIdSubstring)
    {
        IntPtr hDevInfo = IntPtr.Zero;
        try
        {
            Guid hidGuid = DevClassHidGuid;
            hDevInfo = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DigcfPresent);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            {
                hDevInfo = IntPtr.Zero;
                return null;
            }

            bool foundAny = false;
            bool allDisabled = true;
            var buf = new byte[1024];
            for (uint i = 0; i < 256; i++)
            {
                var dev = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(hDevInfo, i, ref dev))
                    break;

                if (!SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref dev, SpdrpHardwareId, out _, buf, (uint)buf.Length, out uint req) || req < 4)
                    continue;

                string hwIds = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(req, (uint)buf.Length));
                if (!hwIds.Contains(hwIdSubstring, StringComparison.OrdinalIgnoreCase))
                    continue;

                foundAny = true;
                bool isDisabled = CM_Get_DevNode_Status(out uint st, out uint prob, dev.DevInst, 0) == 0
                    && (st & DnHasProblem) != 0
                    && prob == CmProbDisabled;
                if (!isDisabled)
                    allDisabled = false;
            }

            return foundAny ? allDisabled : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hDevInfo != IntPtr.Zero)
                _ = SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    private static bool SetHidDevicesByHardwareIdDisabled(string hwIdSubstring, bool disable)
    {
        IntPtr hDevInfo = IntPtr.Zero;
        try
        {
            Guid hidGuid = DevClassHidGuid;
            hDevInfo = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DigcfPresent);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            {
                hDevInfo = IntPtr.Zero;
                return false;
            }

            bool foundAny = false;
            bool allOk = true;
            var buf = new byte[1024];
            for (uint i = 0; i < 256; i++)
            {
                var dev = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(hDevInfo, i, ref dev))
                    break;

                if (!SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref dev, SpdrpHardwareId, out _, buf, (uint)buf.Length, out uint req) || req < 4)
                    continue;

                string hwIds = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(req, (uint)buf.Length));
                if (!hwIds.Contains(hwIdSubstring, StringComparison.OrdinalIgnoreCase))
                    continue;

                foundAny = true;
                var prop = new SpPropChangeParams
                {
                    ClassInstallHeader = new SpClassInstallHeader
                    {
                        cbSize = (uint)Marshal.SizeOf<SpClassInstallHeader>(),
                        InstallFunction = DifPropertyChange
                    },
                    StateChange = disable ? DicsDisable : DicsEnable,
                    Scope = DicsFlagGlobal,
                    HwProfile = 0
                };

                bool ok = SetupDiSetClassInstallParamsW(hDevInfo, ref dev, ref prop, (uint)Marshal.SizeOf<SpPropChangeParams>())
                    && SetupDiCallClassInstaller(DifPropertyChange, hDevInfo, ref dev);
                if (!ok)
                    allOk = false;
            }
            return foundAny && allOk;
        }
        catch (Exception ex)
        {
            AppLog.Error($"SetHidDevicesByHardwareIdDisabled({hwIdSubstring}, {disable}) failed", ex);
            return false;
        }
        finally
        {
            if (hDevInfo != IntPtr.Zero)
                _ = SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null)
        {
            try { Marshal.FinalReleaseComObject(obj); } catch { }
        }
    }
}
