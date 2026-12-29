using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

internal static class ExtendedTools
{
    private const string SettingsPath = @"Software\MagicTray";
    private const string BuiltInPresetPanelId = "LHC90E2";
    private static Action<string>? _notify;

    internal static void Initialize(Action<string> notifyCallback)
    {
        _notify = notifyCallback;
        RemoteWorkMode.ResumeIfActive();
        DisplayColorManager.RestoreSavedIfNeeded();
    }

    internal static void Notify(string text) => _notify?.Invoke(text);

    internal static bool IsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // =========================================================================
    // 1. Здоровье батареи и циклы зарядки (IOCTL_BATTERY_QUERY_*)
    // =========================================================================

    internal readonly record struct BatteryHealthInfo(int DesignedMwh, int FullMwh, int? Cycles)
    {
        public double DesignedWh => DesignedMwh / 1000.0;
        public double FullWh => FullMwh / 1000.0;
        public int HealthPercent => DesignedMwh > 0 ? (int)Math.Round(100.0 * FullMwh / DesignedMwh) : 0;
        public int WearPercent => Math.Max(0, 100 - HealthPercent);
    }

    internal readonly record struct BatteryLiveStatus(
        bool OnAc,
        bool IsCharging,
        bool IsDischarging,
        int? CapacityMwh,
        int? FullMwh,
        int? RateMw)
    {
        public double? Watts => RateMw.HasValue ? RateMw.Value / 1000.0 : null;
    }

    internal static unsafe class BatteryHealthReader
    {
        private static readonly Guid GuidDeviceBattery = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
        private const uint DigcfPresent = 0x02;
        private const uint DigcfDeviceInterface = 0x10;
        private const uint IoctlBatteryQueryTag = 0x294040;
        private const uint IoctlBatteryQueryInformation = 0x294044;
        private const uint IoctlBatteryQueryStatus = 0x29404C;
        private const uint GenericRead = 0x80000000;
        private const uint UnknownValue = uint.MaxValue;
        private const int UnknownRate = unchecked((int)0x80000000);
        private const uint BatteryPowerOnLine = 0x00000001;
        private const uint BatteryDischarging = 0x00000002;
        private const uint BatteryCharging = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_QUERY_INFORMATION
        {
            public uint BatteryTag;
            public int InformationLevel;
            public int AtRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_WAIT_STATUS
        {
            public uint BatteryTag;
            public uint Timeout;
            public uint PowerState;
            public uint LowCapacity;
            public uint HighCapacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_STATUS
        {
            public uint PowerState;
            public uint Capacity;
            public uint Voltage;
            public int Rate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_INFORMATION
        {
            public uint Capabilities;
            public byte Technology;
            public byte Reserved1, Reserved2, Reserved3;
            public uint Chemistry;
            public uint DesignedCapacity;
            public uint FullChargedCapacity;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
            public uint CriticalBias;
            public uint CycleCount;
        }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfoSet, IntPtr devInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr devInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr devInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr secAttr, uint creationDisp, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle hDevice, uint ioControlCode, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint bytesReturned, IntPtr overlapped);

        public static BatteryHealthInfo? Read()
        {
            try
            {
                var guid = GuidDeviceBattery;
                IntPtr hDevInfo = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
                if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                    return null;

                try
                {
                    var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    for (uint i = 0; SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, i, ref iface); i++)
                    {
                        SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref iface, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                        if (reqSize == 0) continue;

                        IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                        try
                        {
                            Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                            if (!SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref iface, detailBuf, reqSize, out _, IntPtr.Zero))
                                continue;

                            string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                            if (string.IsNullOrWhiteSpace(path)) continue;

                            using var handle = CreateFileW(path, GenericRead, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                            if (handle.IsInvalid) continue;

                            uint wait = 0, tag = 0;
                            if (!DeviceIoControl(handle, IoctlBatteryQueryTag, &wait, sizeof(uint), &tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
                                continue;

                            var query = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0 };
                            BATTERY_INFORMATION info;
                            if (!DeviceIoControl(handle, IoctlBatteryQueryInformation, &query, (uint)sizeof(BATTERY_QUERY_INFORMATION), &info, (uint)sizeof(BATTERY_INFORMATION), out _, IntPtr.Zero))
                                continue;

                            if (info.DesignedCapacity is 0 or UnknownValue || info.FullChargedCapacity is 0 or UnknownValue)
                                continue;

                            int? cycles = info.CycleCount is 0 or UnknownValue ? null : (int)info.CycleCount;
                            return new BatteryHealthInfo((int)info.DesignedCapacity, (int)info.FullChargedCapacity, cycles);
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(detailBuf);
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(hDevInfo);
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Быстрое чтение текущей мощности (мВт) и ёмкости (мВт·ч) напрямую через
        /// IOCTL_BATTERY_QUERY_STATUS (без WMI и без прав администратора).
        /// </summary>
        public static BatteryLiveStatus? ReadLiveStatus()
        {
            try
            {
                var guid = GuidDeviceBattery;
                IntPtr hDevInfo = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
                if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
                    return null;

                try
                {
                    var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    for (uint i = 0; SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, i, ref iface); i++)
                    {
                        SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref iface, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                        if (reqSize == 0) continue;

                        IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                        try
                        {
                            Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                            if (!SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref iface, detailBuf, reqSize, out _, IntPtr.Zero))
                                continue;

                            string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                            if (string.IsNullOrWhiteSpace(path)) continue;

                            using var handle = CreateFileW(path, GenericRead, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                            if (handle.IsInvalid) continue;

                            uint wait = 0, tag = 0;
                            if (!DeviceIoControl(handle, IoctlBatteryQueryTag, &wait, sizeof(uint), &tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
                                continue;

                            var waitStatus = new BATTERY_WAIT_STATUS { BatteryTag = tag };
                            BATTERY_STATUS status;
                            if (!DeviceIoControl(handle, IoctlBatteryQueryStatus, &waitStatus, (uint)sizeof(BATTERY_WAIT_STATUS), &status, (uint)sizeof(BATTERY_STATUS), out _, IntPtr.Zero))
                                continue;

                            int? fullMwh = null;
                            var query = new BATTERY_QUERY_INFORMATION { BatteryTag = tag, InformationLevel = 0 };
                            BATTERY_INFORMATION info;
                            if (DeviceIoControl(handle, IoctlBatteryQueryInformation, &query, (uint)sizeof(BATTERY_QUERY_INFORMATION), &info, (uint)sizeof(BATTERY_INFORMATION), out _, IntPtr.Zero)
                                && info.FullChargedCapacity is not (0 or UnknownValue))
                            {
                                fullMwh = (int)info.FullChargedCapacity;
                            }

                            int? capMwh = status.Capacity == UnknownValue ? null : (int)status.Capacity;
                            int? rateMw = status.Rate == UnknownRate ? null : status.Rate;
                            bool onAc = (status.PowerState & BatteryPowerOnLine) != 0;
                            bool charging = (status.PowerState & BatteryCharging) != 0;
                            bool discharging = (status.PowerState & BatteryDischarging) != 0;

                            if (rateMw.HasValue)
                            {
                                if (discharging && rateMw.Value > 0) rateMw = -rateMw.Value;
                                else if (charging && rateMw.Value < 0) rateMw = Math.Abs(rateMw.Value);
                            }

                            return new BatteryLiveStatus(onAc, charging, discharging, capMwh, fullMwh, rateMw);
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(detailBuf);
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(hDevInfo);
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Оценивает оставшееся время зарядки в минутах до заданного порога (%).
        /// </summary>
        internal static int? CalculateChargeEtaMinutes(int? currentMwh, int? fullMwh, int? chargeRateMw, int targetPercent)
        {
            if (!currentMwh.HasValue || !fullMwh.HasValue || !chargeRateMw.HasValue)
                return null;
            if (fullMwh.Value <= 0 || chargeRateMw.Value < 500)
                return null;

            double targetMwh = fullMwh.Value * Math.Clamp(targetPercent, 1, 100) / 100.0;
            double remainingMwh = targetMwh - currentMwh.Value;
            if (remainingMwh <= 0)
                return null;

            int minutes = (int)Math.Ceiling((remainingMwh / chargeRateMw.Value) * 60.0);
            return Math.Clamp(minutes, 1, 1440);
        }

        internal static string FormatEta(int minutes)
        {
            if (minutes < 60)
                return L.T($"~{minutes} мин", $"~{minutes} min", $"约 {minutes} 分钟");
            int hours = minutes / 60;
            int mins = minutes % 60;
            return mins == 0
                ? L.T($"~{hours} ч", $"~{hours} h", $"约 {hours} 小时")
                : L.T($"~{hours} ч {mins} мин", $"~{hours}h {mins}m", $"约 {hours} 小时 {mins} 分钟");
        }
    }

    // =========================================================================
    // 2. Режим удалённой работы (крышка от сети = ничего + без сна/троттлинга)
    // =========================================================================

    internal static class RemoteWorkMode
    {
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
        private static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, out uint acValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroup, ref Guid setting, uint acValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static bool IsEnabled
        {
            get => AppSettingsStore.GetBool("RemoteWorkMode", false);
            private set => AppSettingsStore.SetBool("RemoteWorkMode", value);
        }

        private static uint? SavedAcLidAction
        {
            get => AppSettingsStore.GetNullableUInt("SavedAcLidAction");
            set => AppSettingsStore.SetInt("SavedAcLidAction", value.HasValue ? unchecked((int)value.Value) : null);
        }

        public static Func<bool>? IsKeepAwakeActive { get; set; }
        public static Func<bool>? IsCalibrationHoldActive { get; set; }
        public static Func<bool>? IsClamshellActive { get; set; }
        public static Action? OnManualUserStateChanged { get; set; }
        public static bool IsPausedByBatterySaver { get; internal set; }

        internal static bool ShouldPauseOnBatterySaver(bool pauseOptionEnabled, bool remoteWorkEnabled, bool onAc)
            => pauseOptionEnabled && remoteWorkEnabled && !onAc;

        internal static bool ShouldRestoreAfterBatterySaver(bool wasPausedByBatterySaver, bool remoteWorkCurrentlyEnabled)
            => wasPausedByBatterySaver && !remoteWorkCurrentlyEnabled;

        internal static (bool NextEnabled, bool ClearPausedFlag) EvaluateManualToggle(bool currentlyEnabled, bool wasPausedByBatterySaver)
            => (!currentlyEnabled, true);

        internal sealed class RemoteWorkBatteryPauseCoordinator(
            Func<bool> getRemoteEnabled,
            Func<bool> pauseRemote,
            Func<bool> resumeRemote,
            Action<bool> persistPausedState)
        {
            private bool _paused;

            internal bool IsPaused => _paused;

            internal void LoadPersistedPausedState(bool paused) => _paused = paused;

            internal bool OnBatterySaverActivated(bool pauseOptionEnabled, bool onAc)
            {
                if (!ShouldPauseOnBatterySaver(pauseOptionEnabled, getRemoteEnabled(), onAc))
                    return false;
                if (!pauseRemote())
                    return false;
                _paused = true;
                persistPausedState(true);
                return true;
            }

            internal bool OnBatterySaverDeactivatedOrAcRestored()
            {
                bool wasPaused = _paused;
                _paused = false;
                persistPausedState(false);
                if (!ShouldRestoreAfterBatterySaver(wasPaused, getRemoteEnabled()))
                    return false;
                return resumeRemote();
            }

            internal void OnManualRemoteWorkChanged()
            {
                if (!_paused)
                    return;
                _paused = false;
                persistPausedState(false);
            }
        }

        public static void Toggle()
        {
            var (nextEnabled, _) = EvaluateManualToggle(IsEnabled, IsPausedByBatterySaver);
            if (nextEnabled) Enable(silent: false);
            else Disable(silent: false);
        }

        internal static ThreadExecutionStateCoordinator? ExecutionCoordinator { get; set; }

        public static void Enable() => Enable(silent: false);

        public static void Enable(bool silent)
        {
            var curLid = ReadAcLidAction();
            if (curLid.HasValue && curLid.Value != 0 && !SavedAcLidAction.HasValue)
                SavedAcLidAction = curLid.Value;

            SetAcLidAction(0); // 0 = Действие не требуется (от сети)
            if (ExecutionCoordinator is { } coord)
                coord.SetHold("remote_work", ES_SYSTEM_REQUIRED);
            else
                SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
            IsPausedByBatterySaver = false;
            IsEnabled = true;
            if (!silent)
            {
                OnManualUserStateChanged?.Invoke();
                Notify(L.T(
                    "Режим удалённой работы ВКЛ: ноутбук не засыпает и не тормозит с закрытой крышкой от сети.",
                    "Remote work mode ON: laptop stays awake with lid closed on AC.",
                    "远程工作模式已开启：插电合盖时不休眠不降频。"));
            }
        }

        public static void Disable() => Disable(silent: false);

        public static void Disable(bool silent)
        {
            if (ExecutionCoordinator is { } coord)
                coord.ClearHold("remote_work");
            else if (IsKeepAwakeActive?.Invoke() != true && IsCalibrationHoldActive?.Invoke() != true)
                SetThreadExecutionState(ES_CONTINUOUS);
            if (IsClamshellActive?.Invoke() != true)
            {
                uint restore = SavedAcLidAction ?? 1; // 1 = Сон
                SetAcLidAction(restore);
            }
            SavedAcLidAction = null;
            IsPausedByBatterySaver = false;
            IsEnabled = false;
            if (!silent)
            {
                OnManualUserStateChanged?.Invoke();
                Notify(L.T(
                    "Режим удалённой работы ВЫКЛ: прежние настройки крышки и сна восстановлены.",
                    "Remote work mode OFF: previous lid & sleep settings restored.",
                    "远程工作模式已关闭：已恢复原有合盖与休眠设置。"));
            }
        }

        public static bool PauseForBatterySaver()
        {
            if (!IsEnabled)
                return false;

            if (ExecutionCoordinator is { } coord)
                coord.ClearHold("remote_work");
            else if (IsKeepAwakeActive?.Invoke() != true && IsCalibrationHoldActive?.Invoke() != true)
                SetThreadExecutionState(ES_CONTINUOUS);
            if (IsClamshellActive?.Invoke() != true)
            {
                uint restore = SavedAcLidAction ?? 1;
                SetAcLidAction(restore);
            }
            SavedAcLidAction = null;
            IsEnabled = false;
            IsPausedByBatterySaver = true;
            return true;
        }

        public static bool ResumeFromBatterySaver()
        {
            IsPausedByBatterySaver = false;
            if (IsEnabled)
                return false;

            Enable(silent: true);
            return true;
        }

        public static void ResumeIfActive()
        {
            if (IsEnabled && !IsPausedByBatterySaver)
            {
                if (ExecutionCoordinator is { } coord)
                    coord.SetHold("remote_work", ES_SYSTEM_REQUIRED);
                else
                    SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED);
            }
        }

        private static uint? ReadAcLidAction()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return null;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubButtons, lid = LidAction;
                return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref lid, out uint val) == 0 ? val : null;
            }
            finally { LocalFree(ptr); }
        }

        private static void SetAcLidAction(uint val)
        {
            bool ok = false;
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                    Guid sub = SubButtons, lid = LidAction;
                    if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref lid, val) == 0)
                        ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
                }
                finally { LocalFree(ptr); }
            }
            if (!ok)
            {
                try
                {
                    var psi = new ProcessStartInfo("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION {val}")
                    { UseShellExecute = false, CreateNoWindow = true };
                    Process.Start(psi)?.WaitForExit(2000);
                    Process.Start(new ProcessStartInfo("powercfg.exe", "/setactive SCHEME_CURRENT")
                    { UseShellExecute = false, CreateNoWindow = true })?.WaitForExit(2000);
                }
                catch { }
            }
        }
    }

    // =========================================================================
    // 2.5. Пробуждение при открытии крышки (Windows LIDOPENWAKE) и вход в BIOS (UEFI)
    // =========================================================================

    internal static class LidAndBiosTools
    {
        private static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
        private static readonly Guid LidOpenWake = new("99ff10e7-23b1-4c07-a9d1-5c3206d741b4");

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRoot, out IntPtr activeGuid);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);

        internal static bool IsLidOpenWakeEnabled()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return true;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubButtons, setting = LidOpenWake;
                return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == 0
                    ? val != 0
                    : true;
            }
            finally { LocalFree(ptr); }
        }

        internal static void SetLidOpenWakeEnabled(bool enabled)
        {
            uint val = enabled ? 1u : 0u;
            bool ok = false;
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                    Guid sub = SubButtons, setting = LidOpenWake;
                    bool ac = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, val) == 0;
                    bool dc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, val) == 0;
                    if (ac || dc)
                        ok = PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
                }
                finally { LocalFree(ptr); }
            }

            if (ok)
            {
                Notify(enabled
                    ? L.T("Пробуждение из сна при открытии крышки (Windows): ВКЛ.", "Wake from sleep on lid open (Windows): ON.", "开盖唤醒（Windows 睡眠）：已开启。")
                    : L.T("Пробуждение из сна при открытии крышки (Windows): ВЫКЛ.", "Wake from sleep on lid open (Windows): OFF.", "开盖唤醒（Windows 睡眠）：已关闭。"));
            }
        }

        internal static void RebootToBiosInteractive()
        {
            var confirm = MessageBox.Show(
                L.T(
                    "Перезагрузить ноутбук сразу в BIOS (UEFI)?\n\n" +
                    "Подсказка: настройка холодного старта при открытии крышки находится в разделе Advanced → Lid Power On.\n\n" +
                    "Сохраните все открытые документы перед продолжением.",
                    "Reboot laptop directly into BIOS (UEFI)?\n\n" +
                    "Tip: the cold-boot lid switch is located under Advanced → Lid Power On.\n\n" +
                    "Save all open documents before continuing.",
                    "立即重启电脑并进入 BIOS (UEFI)？\n\n" +
                    "提示：关机状态下的开盖开机设置位于 Advanced → Lid Power On。\n\n" +
                    "继续前请保存所有打开的文档。"),
                L.T("MagicTray — Перезагрузка в BIOS (UEFI)", "MagicTray — Reboot to BIOS (UEFI)", "MagicTray — 重启进入 BIOS (UEFI)"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);

            if (confirm != DialogResult.Yes)
                return;

            try
            {
                var psi = new ProcessStartInfo("shutdown.exe", "/r /fw /t 0");
                if (IsAdmin())
                {
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                }
                else
                {
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                }
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    L.T($"Не удалось запустить перезагрузку в BIOS:\n{ex.Message}", $"Failed to reboot into BIOS:\n{ex.Message}", $"无法重启进入 BIOS：\n{ex.Message}"),
                    "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // =========================================================================
    // 2.6. Универсальные инструменты питания и экрана (Windows 10/11)
    // =========================================================================

    internal static class UniversalPowerTools
    {
        private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        private static readonly Guid HibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");
        private static readonly Guid SubEnergySaver = new("de830923-a562-41af-a086-e3a2c6bad2da");
        private static readonly Guid EnergySaverThreshold = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");

        private const byte VkLWin = 0x5B;
        private const byte VkLControl = 0xA2;
        private const byte VkLShift = 0xA0;
        private const byte VkB = 0x42;
        private const uint KeyEventfKeyUp = 0x0002;

        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRoot, out IntPtr activeGuid);
        [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint val);
        [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint val);
        [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        internal static int NormalizeEnergySaverPreset(int percent) => Math.Clamp(percent, 0, 100);

        internal static string FormatHibernateMinutes(int minutes) => minutes switch
        {
            <= 0 => L.T("Выкл", "Off", "关闭"),
            < 60 => L.T($"{minutes} мин", $"{minutes} min", $"{minutes} 分钟"),
            _ when minutes % 60 == 0 => L.T($"{minutes / 60} ч", $"{minutes / 60} h", $"{minutes / 60} 小时"),
            _ => L.T($"{minutes} мин", $"{minutes} min", $"{minutes} 分钟")
        };

        private static uint ReadDcValue(Guid sub, Guid setting, uint fallbackValue)
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return fallbackValue;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                return PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == 0
                    ? val
                    : fallbackValue;
            }
            catch
            {
                return fallbackValue;
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        private static bool WriteDcValue(Guid sub, Guid setting, uint value)
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero)
                return false;
            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                if (PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value) != 0)
                    return false;
                return PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                LocalFree(ptr);
            }
        }

        internal static int GetBatteryHibernateAfterMinutes()
        {
            uint seconds = ReadDcValue(SubSleep, HibernateIdle, 0);
            if (seconds == 0)
                return 0;
            return (int)Math.Clamp(Math.Round(seconds / 60.0), 1, 1440);
        }

        internal static bool SetBatteryHibernateAfterMinutes(int minutes)
        {
            int clamped = Math.Clamp(minutes, 0, 1440);
            uint seconds = (uint)clamped * 60u;
            bool ok = WriteDcValue(SubSleep, HibernateIdle, seconds);
            if (ok)
            {
                Notify(clamped == 0
                    ? L.T("Автогибернация во сне от батареи: Выкл.", "Sleep-to-hibernate on battery: Off.", "电池睡眠转休眠：关闭。")
                    : L.T($"Автогибернация во сне от батареи: через {FormatHibernateMinutes(clamped)}.",
                        $"Sleep-to-hibernate on battery: after {FormatHibernateMinutes(clamped)}.",
                        $"电池睡眠转休眠：{FormatHibernateMinutes(clamped)} 后。"));
            }
            return ok;
        }

        internal static int GetEnergySaverThresholdPercent()
        {
            uint val = ReadDcValue(SubEnergySaver, EnergySaverThreshold, 20);
            return NormalizeEnergySaverPreset((int)val);
        }

        internal static bool SetEnergySaverThresholdPercent(int percent)
        {
            int normalized = NormalizeEnergySaverPreset(percent);
            bool ok = WriteDcValue(SubEnergySaver, EnergySaverThreshold, (uint)normalized);
            if (ok)
            {
                Notify(normalized == 0
                    ? L.T("Автоэкономия заряда Windows: Выкл.", "Windows Battery Saver auto-threshold: Off.", "Windows 节电模式阈值：关闭。")
                    : normalized == 100
                        ? L.T("Экономия заряда Windows: всегда от батареи (100%).", "Windows Battery Saver: always on battery (100%).", "Windows 节电模式：使用电池时始终开启 (100%)。")
                        : L.T($"Экономия заряда Windows: включать при {normalized}%.", $"Windows Battery Saver: activate at {normalized}%.", $"Windows 节电模式：电量低于 {normalized}% 时开启。"));
            }
            return ok;
        }

        internal static void RestartGraphicsDriver()
        {
            try
            {
                keybd_event(VkLWin, 0, 0, UIntPtr.Zero);
                keybd_event(VkLControl, 0, 0, UIntPtr.Zero);
                keybd_event(VkLShift, 0, 0, UIntPtr.Zero);
                keybd_event(VkB, 0, 0, UIntPtr.Zero);
                keybd_event(VkB, 0, KeyEventfKeyUp, UIntPtr.Zero);
                keybd_event(VkLShift, 0, KeyEventfKeyUp, UIntPtr.Zero);
                keybd_event(VkLControl, 0, KeyEventfKeyUp, UIntPtr.Zero);
                keybd_event(VkLWin, 0, KeyEventfKeyUp, UIntPtr.Zero);
                Notify(L.T(
                    "Видеодрайвер и звук HDMI/USB-C перезапущены (Win+Ctrl+Shift+B).",
                    "Graphics driver & HDMI/USB-C display audio restarted (Win+Ctrl+Shift+B).",
                    "已软重启显卡驱动与 HDMI/USB-C 显示器音频 (Win+Ctrl+Shift+B)。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("RestartGraphicsDriver failed", ex);
            }
        }
    }

    // =========================================================================
    // 3. Бэкап драйверов и пресетов калибровки (.zip)
    // =========================================================================

    internal const string WindowsSystemBackupCommand = "control.exe";
    internal const string WindowsSystemBackupArguments = "/name Microsoft.BackupAndRestore";

    internal static void OpenWindowsSystemBackup(Action<string>? notify = null)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(WindowsSystemBackupCommand, WindowsSystemBackupArguments)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("OpenWindowsSystemBackup failed", ex);
            string msg = L.T(
                $"Не удалось открыть «Резервное копирование и восстановление (Windows 7)»: {ex.Message}",
                $"Failed to open Windows Backup & Restore: {ex.Message}",
                $"无法打开 Windows 备份与还原：{ex.Message}");
            if (notify is not null)
                notify(msg);
            else
                Notify(msg);
        }
    }

    internal static class DriverBackupTool
    {
        public static void RunBackupInteractive()
        {
            string toastTitle = L.T("MagicTray — Бэкап драйверов", "MagicTray — Driver Backup", "MagicTray — 驱动备份");
            if (DriverTransferService.IsExportBusy)
            {
                ToastPopup.ShowProgress(
                    toastTitle,
                    L.T("Бэкап драйверов уже выполняется…", "Driver backup is already in progress…", "正在执行驱动备份…"));
                return;
            }

            using var sfd = new SaveFileDialog
            {
                Title = L.T("Сохранить бэкап драйверов и калибровки экрана", "Save drivers & display calibration backup", "保存驱动与屏幕校色备份"),
                Filter = L.T("ZIP-архив (*.zip)|*.zip", "ZIP archive (*.zip)|*.zip", "ZIP 压缩包 (*.zip)|*.zip"),
                FileName = $"Honor-Drivers-Backup-{DateTime.Now:yyyy-MM-dd}.zip"
            };
            if (sfd.ShowDialog() != DialogResult.OK)
                return;

            _ = DriverTransferService.ExportWithProgressAsync(sfd.FileName, showToastProgress: true);
        }
    }

    // =========================================================================
    // 4. Гибридная калибровка экрана (вшитые ICC для LHC90E2 -> Intel 3D LUT по EDID)
    // =========================================================================

    internal enum DisplayColorPreset
    {
        Native = 0,
        Srgb = 1,
        DciP3 = 2
    }

    internal enum DisplayColorPipelineState
    {
        Sdr = 0,
        Acm = 1,
        Hdr = 2
    }

    internal static unsafe class DisplayColorManager
    {
        private static string ColorDirectory => Path.Combine(Environment.SystemDirectory, "spool", "drivers", "color");

        [StructLayout(LayoutKind.Sequential)]
        private struct AdapterId { public uint Low; public int High; }

        private sealed record PanelInfo(AdapterId Adapter, uint SourceId, uint TargetId, int ActivePaths, string DevicePath);

        [StructLayout(LayoutKind.Sequential)]
        private struct PathInfo
        {
            public AdapterId SourceAdapter;
            public uint SourceId, SourceModeIndex, SourceFlags;
            public AdapterId TargetAdapter;
            public uint TargetId, TargetModeIndex, OutputTechnology, Rotation, Scaling, RefreshNumerator, RefreshDenominator, ScanLineOrdering;
            public int TargetAvailable;
            public uint TargetFlags, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfoHeader
        {
            public int Type;
            public uint Size;
            public AdapterId Adapter;
            public uint Id;
        }

        private const int DisplayConfigDeviceInfoGetAdvancedColorInfo = 9;
        private const int DisplayConfigDeviceInfoGetAdvancedColorInfo2 = 15;

        [StructLayout(LayoutKind.Sequential)]
        private struct AdvancedColorInfo
        {
            public DeviceInfoHeader Header;
            public uint Value;
            public int ColorEncoding;
            public uint BitsPerColorChannel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdvancedColorInfo2
        {
            public DeviceInfoHeader Header;
            public uint Value;
            public int ColorEncoding;
            public uint BitsPerColorChannel;
            public int ActiveColorMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TargetName
        {
            public DeviceInfoHeader Header;
            public uint Flags, OutputTechnology;
            public ushort EdidManufacturer, EdidProduct;
            public uint ConnectorInstance;
            public fixed char FriendlyName[64];
            public fixed char DevicePath[128];
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SourceName
        {
            public DeviceInfoHeader Header;
            public fixed char ViewGdiDeviceName[32];
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, PathInfo* paths, ref uint modeCount, byte* modes, IntPtr topology);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(DeviceInfoHeader* request);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
        private static extern int ColorProfileAddDisplayAssociation(int scope, string profile, AdapterId adapter, uint sourceId, int setAsDefault, int advancedColor);

        [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool InstallColorProfileW(string? pMachineName, string pProfileName);

        private const uint ClassMonitor = 0x6D6E7472u; // 'mntr'

        [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
        private static extern bool WcsSetUsePerUserProfiles(string pDeviceName, uint dwDeviceClass, bool usePerUserProfiles);

        private static void TryEnablePerUserProfiles(PanelInfo panel)
        {
            if (string.IsNullOrWhiteSpace(panel.DevicePath))
                return;
            try
            {
                _ = WcsSetUsePerUserProfiles(panel.DevicePath, ClassMonitor, true);
            }
            catch { }
        }

        private const string CustomColorProfileRegValue = "DisplayCustomColorProfile";

        public static DisplayColorPreset CurrentPreset
        {
            get
            {
                int v = AppSettingsStore.GetInt("DisplayColorPreset", -1);
                return v is >= 0 and <= 2 ? (DisplayColorPreset)v : DisplayColorPreset.Native;
            }
            private set
            {
                AppSettingsStore.SetInt("DisplayColorPreset", (int)value);
                AppSettingsStore.DeleteValue(CustomColorProfileRegValue);
            }
        }

        private static string? SavedCustomProfileName
        {
            get
            {
                string? v = AppSettingsStore.GetString(CustomColorProfileRegValue);
                return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            }
            set
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    AppSettingsStore.DeleteValue(CustomColorProfileRegValue);
                }
                else
                {
                    AppSettingsStore.SetString(CustomColorProfileRegValue, value.Trim());
                    AppSettingsStore.DeleteValue("DisplayColorPreset");
                }
            }
        }

        private static bool HasSavedPreset()
            => AppSettingsStore.HasValue("DisplayColorPreset");

        internal enum SavedColorRestoreKind
        {
            None = 0,
            CustomProfile = 1,
            Preset = 2
        }

        internal static SavedColorRestoreKind ResolveSavedColorRestoreTarget(
            string? savedCustomProfile,
            bool customFileExists,
            bool hasSavedPreset)
        {
            if (!string.IsNullOrWhiteSpace(savedCustomProfile) && customFileExists)
                return SavedColorRestoreKind.CustomProfile;
            if (hasSavedPreset)
                return SavedColorRestoreKind.Preset;
            return SavedColorRestoreKind.None;
        }

        private static readonly Lock ColorReapplyLock = new();
        private static CancellationTokenSource? _colorReapplyCts;

        public static void ScheduleReapplyAfterDisplayChange(int delayMs = 1000)
        {
            string? savedCustom = SavedCustomProfileName;
            bool customExists = !string.IsNullOrWhiteSpace(savedCustom) && File.Exists(Path.Combine(ColorDirectory, savedCustom));
            bool hasColorTarget = ResolveSavedColorRestoreTarget(savedCustom, customExists, HasSavedPreset()) != SavedColorRestoreKind.None;
            bool hasToneOverride = DisplayColorToneController.HasActiveToneOrShadowOverride();
            if (!hasColorTarget && !hasToneOverride)
                return;

            CancellationTokenSource cts;
            lock (ColorReapplyLock)
            {
                _colorReapplyCts?.Cancel();
                _colorReapplyCts?.Dispose();
                cts = new CancellationTokenSource();
                _colorReapplyCts = cts;
            }

            _ = Task.Delay(Math.Max(100, delayMs), cts.Token).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || cts.IsCancellationRequested)
                    return;
                try
                {
                    if (hasColorTarget)
                        RestoreSavedCore();
                    DisplayColorToneController.ReapplyIfNeeded();
                }
                catch (Exception ex)
                {
                    AppLog.Error("DisplayColorManager reapply after display change failed", ex);
                }
            }, TaskScheduler.Default);
        }

        internal static bool SupportsBuiltInPresets(bool isBuiltInPresetPanel, bool hasIntelControlLib)
            => isBuiltInPresetPanel || hasIntelControlLib;

        public static bool SupportsBuiltInPresets()
        {
            var panel = FindBuiltInPanel();
            return panel is not null && SupportsBuiltInPresets(IsBuiltInPresetPanel(panel), IsIntelControlLibAvailable());
        }

        public static bool CanApplyCustomProfiles()
        {
            var panel = FindBuiltInPanel();
            return panel is not null && QueryPanelColorPipeline(panel) != DisplayColorPipelineState.Hdr;
        }

        private static (bool IsActive, string Label)? _cachedMenuState;
        private static long _cachedMenuStateTick;
        private static int _menuStateRefreshNeeded;
        private static int _menuStateRefreshInFlight;
        private const long MenuStateCacheTtlMs = 60_000;
        private static bool? _cachedIntelControlLibAvailable;

        internal static void InvalidateMenuStateCache()
        {
            Volatile.Write(ref _menuStateRefreshNeeded, 1);
            _cachedIntelControlLibAvailable = null;
        }

        internal static void WarmupCache()
        {
            try
            {
                _ = ComputeAndStoreMenuState();
            }
            catch { }
        }

        public static (bool IsActive, string Label) GetMenuState()
        {
            long now = Environment.TickCount64;
            long cachedAt = Interlocked.Read(ref _cachedMenuStateTick);
            bool stale = Volatile.Read(ref _menuStateRefreshNeeded) != 0
                || cachedAt == 0
                || (now - cachedAt) >= MenuStateCacheTtlMs;

            if (_cachedMenuState is { } cached)
            {
                if (stale)
                    TriggerAsyncMenuStateRefresh();
                return cached;
            }

            return ComputeAndStoreMenuState();
        }

        private static void TriggerAsyncMenuStateRefresh()
        {
            if (Interlocked.CompareExchange(ref _menuStateRefreshInFlight, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try { _ = ComputeAndStoreMenuState(); }
                catch { }
                finally { Interlocked.Exchange(ref _menuStateRefreshInFlight, 0); }
            });
        }

        private static (bool IsActive, string Label) ComputeAndStoreMenuState()
        {
            long now = Environment.TickCount64;
            var panel = FindBuiltInPanel();
            (bool IsActive, string Label) state;
            if (panel is null)
                state = (false, L.T("Встроенный экран отключён", "Built-in display disabled", "内置屏幕已关闭"));
            else
            {
                var pipeline = QueryPanelColorPipeline(panel);
                if (pipeline == DisplayColorPipelineState.Hdr)
                    state = (false, L.T("Встроенный экран: активен HDR (SDR-профили отключены)", "Built-in display: HDR active (SDR profiles disabled)", "内置屏幕：已开启 HDR（SDR 校色已停用）"));
                else if (!SupportsBuiltInPresets(IsBuiltInPresetPanel(panel), IsIntelControlLibAvailable()))
                    state = (false, L.T(
                        "Другая матрица: встроенные профили LHC90E2 скрыты (добавьте свой .icc/.icm или создайте базовые профили по EDID)",
                        "Different panel: built-in LHC90E2 presets hidden (add your own .icc/.icm or generate EDID base profiles)",
                        "检测到非 LHC90E2 面板：已隐藏内置预设（可添加自定义 .icc/.icm 或按 EDID 生成基础配置）"));
                else if (pipeline == DisplayColorPipelineState.Acm)
                    state = (true, L.T("Встроенный экран: Windows ACM + ICC (меняет цвета сразу)", "Built-in display: Windows ACM + ICC (live desktop gamut)", "内置屏幕：Windows ACM + ICC（即时生效）"));
                else if (IsBuiltInPresetPanel(panel))
                    state = (true, L.T($"Только встроенный экран ({BuiltInPresetPanelId})", $"Built-in display only ({BuiltInPresetPanelId})", $"仅内置屏幕 ({BuiltInPresetPanelId})"));
                else
                    state = (true, L.T("Только встроенный экран (Intel 3D LUT)", "Built-in display only (Intel 3D LUT)", "仅内置屏幕 (Intel 3D LUT)"));
            }
            _cachedMenuState = state;
            Volatile.Write(ref _menuStateRefreshNeeded, 0);
            Interlocked.Exchange(ref _cachedMenuStateTick, now == 0 ? 1 : now);
            return state;
        }

        private static bool IsIntelControlLibAvailable()
        {
            if (_cachedIntelControlLibAvailable is { } cached)
                return cached;

            bool available = false;
            try
            {
                if (NativeLibrary.TryLoad("ControlLib.dll", out IntPtr handle))
                {
                    NativeLibrary.Free(handle);
                    available = true;
                }
            }
            catch { }
            _cachedIntelControlLibAvailable = available;
            return available;
        }

        public static string GetModeEngineLabel() => GetMenuState().Label;

        public static void RestoreSavedIfNeeded()
        {
            string? savedCustom = SavedCustomProfileName;
            bool customExists = !string.IsNullOrWhiteSpace(savedCustom) && File.Exists(Path.Combine(ColorDirectory, savedCustom));
            if (ResolveSavedColorRestoreTarget(savedCustom, customExists, HasSavedPreset()) == SavedColorRestoreKind.None)
                return;
            _ = Task.Run(RestoreSavedCore);
        }

        private static void RestoreSavedCore()
        {
            string? savedCustom = SavedCustomProfileName;
            bool customExists = !string.IsNullOrWhiteSpace(savedCustom) && File.Exists(Path.Combine(ColorDirectory, savedCustom));
            switch (ResolveSavedColorRestoreTarget(savedCustom, customExists, HasSavedPreset()))
            {
                case SavedColorRestoreKind.CustomProfile when !string.IsNullOrWhiteSpace(savedCustom):
                    ApplyCustomProfile(savedCustom, isEmbedded: false, silent: true);
                    break;
                case SavedColorRestoreKind.Preset:
                    Apply(CurrentPreset, silent: true);
                    break;
            }
        }

        public static void Apply(DisplayColorPreset preset, bool silent = false)
        {
            InvalidateMenuStateCache();
            var panel = FindBuiltInPanel();
            if (panel is null)
            {
                if (!silent) Notify(L.T("Встроенный дисплей ноутбука сейчас не активен.", "Built-in laptop display is not active.", "笔记本内置屏幕当前未激活。"));
                return;
            }
            if (QueryPanelColorPipeline(panel) == DisplayColorPipelineState.Hdr)
            {
                if (!silent) Notify(L.T(
                    "На встроенном экране включён Windows HDR. SDR-калибровка и 3D LUT пропущены, чтобы не исказить HDR-сигнал.",
                    "Windows HDR is active on the built-in display. SDR calibration and 3D LUT were skipped to avoid corrupting the HDR signal.",
                    "内置屏幕已开启 Windows HDR。为避免破坏 HDR 画面，已跳过 SDR 校色与 3D LUT。"));
                return;
            }

            if (IsBuiltInPresetPanel(panel))
            {
                // Сбрасываем Intel 3D LUT в Native, если доступен Intel ControlLib
                if (IsIntelControlLibAvailable())
                    IntelLutEngine.RestoreDefaultQuiet(panel);

                string iccName = preset switch
                {
                    DisplayColorPreset.Srgb => "HonorsRGB.icc",
                    DisplayColorPreset.DciP3 => "HonorP3.icc",
                    _ => "HonorNative.icc"
                };

                string targetPath = Path.Combine(ColorDirectory, iccName);
                if (!File.Exists(targetPath))
                    ExtractEmbeddedProfile(iccName, targetPath);

                if (!File.Exists(targetPath))
                {
                    if (!silent) Notify(L.T($"Нет прав для распаковки {iccName} в папку color (запустите от администратора).", $"No permission to extract {iccName} to system color folder (run as admin).", $"无权将 {iccName} 解压到系统 color 目录（请以管理员运行）。"));
                    return;
                }

                TryEnablePerUserProfiles(panel);
                int hrUser = CallMscms(() => ColorProfileAddDisplayAssociation(1, iccName, panel.Adapter, panel.SourceId, 1, 0));
                int hrSys = (IsAdmin() || hrUser != 0)
                    ? CallMscms(() => ColorProfileAddDisplayAssociation(0, iccName, panel.Adapter, panel.SourceId, 1, 0))
                    : -1;

                if (hrUser == 0 || hrSys == 0)
                {
                    CurrentPreset = preset;
                    CurrentCustomProfile = null;
                    if (!silent) Notify(L.T($"Профиль экрана: {PresetTitle(preset)} ({iccName})", $"Display profile: {PresetTitle(preset)} ({iccName})", $"屏幕色彩配置：{PresetTitle(preset)} ({iccName})"));
                }
                else
                {
                    if (!silent) Notify(L.T($"Не удалось применить профиль {iccName} (0x{hrUser:X}).", $"Failed to apply profile {iccName} (0x{hrUser:X}).", $"无法应用配置文件 {iccName} (0x{hrUser:X})。"));
                }
            }
            else if (IsIntelControlLibAvailable())
            {
                // Другой экран на Intel GPU: используем расчёт 3D LUT по EDID через Intel ControlLib.dll
                if (IntelLutEngine.ApplyEdidPreset(panel, preset, out string err))
                {
                    CurrentPreset = preset;
                    CurrentCustomProfile = null;
                    if (!silent) Notify(L.T($"Профиль экрана (Intel EDID 3D LUT): {PresetTitle(preset)}", $"Display profile (Intel EDID 3D LUT): {PresetTitle(preset)}", $"屏幕色彩配置 (Intel EDID 3D LUT)：{PresetTitle(preset)}"));
                }
                else if (!silent)
                {
                    Notify(L.T($"Калибровка Intel недоступна: {err}", $"Intel calibration unavailable: {err}", $"Intel 校色不可用：{err}"));
                }
            }
            else
            {
                if (!silent)
                {
                    Notify(L.T(
                        "Встроенные профили LHC90E2 не предназначены для этой матрицы. Добавьте свой .icc/.icm профиль или используйте «Создать базовые профили (EDID)».",
                        "Built-in LHC90E2 profiles are not intended for this display panel. Add your own .icc/.icm profile or use \"Create base profiles (EDID)\".",
                        "内置 LHC90E2 色彩配置不适用于当前屏幕面板。请添加自定义 .icc/.icm 配置文件或使用“创建基础色彩配置 (EDID)”。"));
                }
            }
        }

        private static string PresetTitle(DisplayColorPreset preset) => preset switch
        {
            DisplayColorPreset.Srgb => "sRGB",
            DisplayColorPreset.DciP3 => "DCI-P3",
            _ => "Native"
        };

        private static bool IsBuiltInPresetPanel(PanelInfo panel)
            => panel.DevicePath.Contains(BuiltInPresetPanelId, StringComparison.OrdinalIgnoreCase);

        private static int CallMscms(Func<int> call)
        {
            try { return call(); }
            catch { return unchecked((int)0x80004001); }
        }

        private static string? _currentCustomProfile = SavedCustomProfileName;
        public static string? CurrentCustomProfile
        {
            get => _currentCustomProfile;
            private set => _currentCustomProfile = value;
        }

        private static string UserProfilesListPath => Path.Combine(AppPaths.DataDir, "custom_color_profiles.txt");

        internal static DisplayColorPipelineState ClassifyAdvancedColorModeV2(int activeColorMode) => activeColorMode switch
        {
            2 => DisplayColorPipelineState.Hdr,
            1 => DisplayColorPipelineState.Acm,
            _ => DisplayColorPipelineState.Sdr
        };

        internal static DisplayColorPipelineState ClassifyLegacyAdvancedColorFlags(uint value)
        {
            if ((value & 0x02u) == 0)
                return DisplayColorPipelineState.Sdr;
            return (value & 0x04u) != 0
                ? DisplayColorPipelineState.Acm
                : DisplayColorPipelineState.Hdr;
        }

        private static DisplayColorPipelineState QueryPanelColorPipeline(PanelInfo panel)
        {
            var info2 = new AdvancedColorInfo2
            {
                Header = new DeviceInfoHeader
                {
                    Type = DisplayConfigDeviceInfoGetAdvancedColorInfo2,
                    Size = (uint)sizeof(AdvancedColorInfo2),
                    Adapter = panel.Adapter,
                    Id = panel.TargetId
                }
            };
            if (DisplayConfigGetDeviceInfo(&info2.Header) == 0)
                return ClassifyAdvancedColorModeV2(info2.ActiveColorMode);

            var info = new AdvancedColorInfo
            {
                Header = new DeviceInfoHeader
                {
                    Type = DisplayConfigDeviceInfoGetAdvancedColorInfo,
                    Size = (uint)sizeof(AdvancedColorInfo),
                    Adapter = panel.Adapter,
                    Id = panel.TargetId
                }
            };
            if (DisplayConfigGetDeviceInfo(&info.Header) == 0)
                return ClassifyLegacyAdvancedColorFlags(info.Value);

            return DisplayColorPipelineState.Sdr;
        }

        public static bool IsBuiltInHdrActive()
        {
            var panel = FindBuiltInPanel();
            return panel is not null && QueryPanelColorPipeline(panel) == DisplayColorPipelineState.Hdr;
        }

        internal readonly record struct SelfCheckColorInfo(
            bool PanelActive,
            DisplayColorPipelineState? Pipeline,
            string MenuLabel);

        internal static SelfCheckColorInfo GetSelfCheckInfo()
        {
            var panel = FindBuiltInPanel();
            var (_, label) = GetMenuState();
            if (panel is null)
                return new SelfCheckColorInfo(false, null, label);
            return new SelfCheckColorInfo(true, QueryPanelColorPipeline(panel), label);
        }

        /// <summary>
        /// Возвращает (есть ли встроенная матрица в системе, активна ли она сейчас).
        /// Позволяет отличить режим «Только внешний экран» (матрица есть, но отключена)
        /// от настольного ПК без встроенного дисплея.
        /// </summary>
        internal static (bool HasAnyBuiltInPanel, bool BuiltInPanelActive) GetBuiltInPanelPresence()
        {
            if (FindBuiltInPanel() is not null)
                return (true, true);

            const uint AllPaths = 0x1;
            const uint TechInternal = 0x80000000;
            const uint TechEdp = 11;
            const int GetTargetName = 2;

            try
            {
                if (GetDisplayConfigBufferSizes(AllPaths, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
                    return (false, false);

                var paths = new PathInfo[pathCount];
                var modes = new byte[modeCount * 64];
                fixed (PathInfo* pPaths = paths)
                fixed (byte* pModes = modes)
                {
                    if (QueryDisplayConfig(AllPaths, ref pathCount, pPaths, ref modeCount, pModes, IntPtr.Zero) != 0)
                        return (false, false);
                }

                for (int i = 0; i < pathCount; i++)
                {
                    var p = paths[i];
                    if (p.TargetAvailable == 0)
                        continue;

                    if (p.OutputTechnology is (TechInternal or TechEdp))
                        return (true, false);

                    var target = new TargetName
                    {
                        Header = new DeviceInfoHeader
                        {
                            Type = GetTargetName,
                            Size = (uint)sizeof(TargetName),
                            Adapter = p.TargetAdapter,
                            Id = p.TargetId
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(&target.Header) == 0
                        && target.OutputTechnology is (TechInternal or TechEdp))
                    {
                        return (true, false);
                    }
                }
            }
            catch { }

            return (false, false);
        }

        public static bool IsWindowsAcmEnabled()
        {
            var panel = FindBuiltInPanel();
            if (panel is not null)
                return QueryPanelColorPipeline(panel) == DisplayColorPipelineState.Acm;

            try
            {
                using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\MonitorDataStore");
                if (root is null) return false;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(name);
                    var val = sub?.GetValue("AdvancedColorEnabled");
                    if (val is int i && i == 1) return true;
                }
            }
            catch { }
            return false;
        }

        public static bool IsBuiltInPanelDetected()
        {
            var panel = FindBuiltInPanel();
            return panel is not null && IsBuiltInPresetPanel(panel);
        }

        internal static bool IsVisibleAsBuiltInButton(string? fileName, bool hasBuiltInPresets, bool isBuiltInPanel)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return false;
            string name = Path.GetFileName(fileName.Trim());
            if (string.Equals(name, "notebookcheck.icm", StringComparison.OrdinalIgnoreCase))
                return hasBuiltInPresets && isBuiltInPanel;
            if (string.Equals(name, "HonorsRGB.icc", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "HonorP3.icc", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "HonorNative.icc", StringComparison.OrdinalIgnoreCase))
                return hasBuiltInPresets;
            return false;
        }

        internal static bool IsVisibleAsBuiltInButton(string? fileName)
            => IsVisibleAsBuiltInButton(fileName, SupportsBuiltInPresets(), IsBuiltInPanelDetected());

        public static System.Collections.Generic.List<string> GetUserProfiles()
        {
            try
            {
                bool hasBuiltIn = SupportsBuiltInPresets();
                bool isBuiltInPanel = hasBuiltIn && IsBuiltInPanelDetected();
                var list = new List<string>();
                if (File.Exists(UserProfilesListPath))
                {
                    foreach (string raw in File.ReadAllLines(UserProfilesListPath))
                    {
                        string name = raw.Trim();
                        if (string.IsNullOrWhiteSpace(name))
                            continue;
                        if (IsVisibleAsBuiltInButton(name, hasBuiltIn, isBuiltInPanel))
                            continue;
                        if (!list.Contains(name, StringComparer.OrdinalIgnoreCase))
                            list.Add(name);
                    }
                }

                // Never hide an actively applied custom profile if no built-in button displays it.
                string? active = CurrentCustomProfile;
                if (!string.IsNullOrWhiteSpace(active)
                    && !IsVisibleAsBuiltInButton(active, hasBuiltIn, isBuiltInPanel)
                    && !list.Contains(active, StringComparer.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(ColorDirectory, active)))
                {
                    list.Insert(0, active);
                }

                return list;
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to read custom color profiles list", ex);
                return new();
            }
        }

        private static void SaveUserProfiles(System.Collections.Generic.IEnumerable<string> list)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UserProfilesListPath)!);
                File.WriteAllLines(UserProfilesListPath, list.Distinct(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to save custom color profiles list", ex);
            }
        }

        public static void ApplyCustomProfile(string fileName, bool isEmbedded = false, bool silent = false)
        {
            InvalidateMenuStateCache();
            var panel = FindBuiltInPanel();
            if (panel is null)
            {
                if (!silent) Notify(L.T("Встроенная матрица дисплея не найдена.", "Built-in display panel not found.", "未找到内置显示面板。"));
                return;
            }
            if (QueryPanelColorPipeline(panel) == DisplayColorPipelineState.Hdr)
            {
                if (!silent) Notify(L.T(
                    "На встроенном экране включён Windows HDR. SDR-профиль не применён, чтобы не исказить HDR-сигнал.",
                    "Windows HDR is active on the built-in display. The SDR profile was not applied to avoid corrupting the HDR signal.",
                    "内置屏幕已开启 Windows HDR。为避免破坏 HDR 画面，未应用 SDR 配置文件。"));
                return;
            }

            IntelLutEngine.RestoreDefaultQuiet(panel);
            string targetPath = Path.Combine(ColorDirectory, fileName);

            if (isEmbedded && !File.Exists(targetPath))
                ExtractEmbeddedProfile(fileName, targetPath);

            if (!File.Exists(targetPath))
            {
                if (!silent) Notify(L.T($"Файл профиля {fileName} не найден в системной папке color (запустите от администратора).", $"Profile {fileName} not found in system color folder (run as admin).", $"系统 color 文件夹中未找到 {fileName}（请以管理员运行）。"));
                return;
            }

            TryEnablePerUserProfiles(panel);
            try { _ = InstallColorProfileW(null, targetPath); } catch { }
            int hrUser = CallMscms(() => ColorProfileAddDisplayAssociation(1, fileName, panel.Adapter, panel.SourceId, 1, 0));
            int hrSys = (IsAdmin() || hrUser != 0)
                ? CallMscms(() => ColorProfileAddDisplayAssociation(0, fileName, panel.Adapter, panel.SourceId, 1, 0))
                : -1;

            if (hrUser == 0 || hrSys == 0)
            {
                CurrentCustomProfile = fileName;
                SavedCustomProfileName = fileName;
                if (!silent) Notify(L.T($"Профиль применён: {fileName}", $"Profile applied: {fileName}", $"已应用配置文件：{fileName}"));
            }
            else if (!silent)
            {
                Notify(L.T($"Не удалось применить профиль {fileName} (0x{hrUser:X}).", $"Failed to apply profile {fileName} (0x{hrUser:X}).", $"无法应用配置文件 {fileName} (0x{hrUser:X})。"));
            }
        }

        public static void AddCustomProfileInteractive(IWin32Window? owner = null)
        {
            using var dlg = new System.Windows.Forms.OpenFileDialog
            {
                Title = L.T("Выберите цветовой профиль (.icc / .icm)", "Select color profile (.icc / .icm)", "选择色彩配置文件 (.icc / .icm)"),
                Filter = L.T("Цветовые профили (*.icc;*.icm)|*.icc;*.icm|Все файлы (*.*)|*.*", "Color profiles (*.icc;*.icm)|*.icc;*.icm|All files (*.*)|*.*", "色彩配置文件 (*.icc;*.icm)|*.icc;*.icm|所有文件 (*.*)|*.*")
            };
            var safeOwner = ThemePalette.ResolveSafeOwner(owner);
            var dr = safeOwner is not null ? dlg.ShowDialog(safeOwner) : dlg.ShowDialog();
            if (dr != System.Windows.Forms.DialogResult.OK)
                return;

            string fileName = Path.GetFileName(dlg.FileName);
            string targetPath = Path.Combine(ColorDirectory, fileName);

            try
            {
                if (!string.Equals(dlg.FileName, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(targetPath))
                    {
                        var attrs = File.GetAttributes(targetPath);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(targetPath, attrs & ~FileAttributes.ReadOnly);
                    }
                    File.Copy(dlg.FileName, targetPath, true);
                }
                _ = InstallColorProfileW(null, targetPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                AppLog.Error($"No permission to copy color profile '{fileName}'", ex);
                System.Windows.Forms.MessageBox.Show(
                    safeOwner,
                    L.T("Нет прав для копирования профиля в системную папку Windows.\nЗапустите MagicTray от имени администратора.",
                        "No permission to copy the profile to the Windows system folder.\nRun MagicTray as administrator.",
                        "无权将配置文件复制到 Windows 系统文件夹。\n请以管理员身份运行 MagicTray。"),
                    "MagicTray", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error($"Color profile copy failed for '{fileName}'", ex);
                Notify(L.T($"Ошибка копирования профиля: {ex.Message}", $"Profile copy error: {ex.Message}", $"复制配置文件出错：{ex.Message}"));
                return;
            }

            InvalidateMenuStateCache();
            bool shownAsBuiltIn = IsVisibleAsBuiltInButton(fileName);
            if (!shownAsBuiltIn)
            {
                var list = GetUserProfiles();
                if (!list.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(fileName);
                    SaveUserProfiles(list);
                }
            }
            ApplyCustomProfile(fileName, isEmbedded: IsProtectedBuiltInProfileName(fileName));
            if (shownAsBuiltIn)
            {
                Notify(L.T(
                    $"Профиль «{fileName}» активирован (отображается среди встроенных кнопок выше).",
                    $"Profile \"{fileName}\" applied (shown in the built-in buttons above).",
                    $"配置文件“{fileName}”已启用（显示在上方内置按钮中）。"));
            }
        }

        private static readonly HashSet<string> ProtectedBuiltInProfiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "HonorsRGB.icc",
            "HonorP3.icc",
            "HonorNative.icc",
            "notebookcheck.icm"
        };

        internal static bool IsProtectedBuiltInProfileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return false;
            string name = Path.GetFileName(fileName.Trim());
            return ProtectedBuiltInProfiles.Contains(name);
        }

        public static void RemoveUserProfile(string fileName)
        {
            InvalidateMenuStateCache();
            if (string.IsNullOrWhiteSpace(fileName))
                return;
            if (IsVisibleAsBuiltInButton(fileName))
            {
                Notify(L.T(
                    $"Встроенный профиль {fileName} защищён от удаления.",
                    $"Built-in profile {fileName} is protected and cannot be deleted.",
                    $"内置配置文件 {fileName} 受保护，无法删除。"));
                return;
            }

            var list = GetUserProfiles();
            int removed = list.RemoveAll(x => string.Equals(x, fileName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return;

            SaveUserProfiles(list);
            if (string.Equals(CurrentCustomProfile, fileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(SavedCustomProfileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                CurrentCustomProfile = null;
                SavedCustomProfileName = null;
            }
            Notify(L.T($"Профиль удалён из списка: {fileName}", $"Profile removed from list: {fileName}", $"已从列表移除配置文件：{fileName}"));
        }
        public static bool ExtractEmbeddedProfile(string fileName, string destinationPath)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));
                if (resName is null) return false;
                using var stream = asm.GetManifestResourceStream(resName);
                if (stream is null) return false;
                using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.CopyTo(fs);
                return true;
            }
            catch { return false; }
        }

        internal static bool IsBuiltInOutputTechnology(uint outputTechnology)
            => outputTechnology is 0x80000000u or 11u or 6u; // INTERNAL, DISPLAYPORT_EMBEDDED (eDP), LVDS

        internal static string? TryGetBuiltInDisplayGdiName()
        {
            const uint OnlyActivePaths = 0x2;
            const int GetSourceName = 1;
            const int GetTargetName = 2;

            try
            {
                if (GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount) != 0
                    || pathCount == 0)
                    return null;

                var paths = new PathInfo[pathCount];
                var modes = new byte[modeCount * 64];
                fixed (PathInfo* pPaths = paths)
                fixed (byte* pModes = modes)
                {
                    if (QueryDisplayConfig(OnlyActivePaths, ref pathCount, pPaths, ref modeCount, pModes, IntPtr.Zero) != 0)
                        return null;
                }

                for (int i = 0; i < pathCount; i++)
                {
                    var p = paths[i];
                    var target = new TargetName
                    {
                        Header = new DeviceInfoHeader
                        {
                            Type = GetTargetName,
                            Size = (uint)sizeof(TargetName),
                            Adapter = p.TargetAdapter,
                            Id = p.TargetId
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(&target.Header) != 0) continue;
                    if (!IsBuiltInOutputTechnology(target.OutputTechnology)) continue;

                    var source = new SourceName
                    {
                        Header = new DeviceInfoHeader
                        {
                            Type = GetSourceName,
                            Size = (uint)sizeof(SourceName),
                            Adapter = p.SourceAdapter,
                            Id = p.SourceId
                        }
                    };
                    if (DisplayConfigGetDeviceInfo(&source.Header) != 0) continue;

                    string gdi = new string(source.ViewGdiDeviceName).TrimEnd('\0');
                    if (!string.IsNullOrWhiteSpace(gdi))
                        return gdi;
                }
            }
            catch { }
            return null;
        }

        private static PanelInfo? FindBuiltInPanel()
        {
            const uint OnlyActivePaths = 0x2;
            const uint TechInternal = 0x80000000;
            const uint TechEdp = 11;
            const int GetTargetName = 2;

            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
                return null;
            var paths = new PathInfo[pathCount];
            var modes = new byte[modeCount * 64];
            fixed (PathInfo* pPaths = paths)
            fixed (byte* pModes = modes)
            {
                if (QueryDisplayConfig(OnlyActivePaths, ref pathCount, pPaths, ref modeCount, pModes, IntPtr.Zero) != 0)
                    return null;
            }

            for (int i = 0; i < pathCount; i++)
            {
                var p = paths[i];
                var target = new TargetName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetTargetName,
                        Size = (uint)sizeof(TargetName),
                        Adapter = p.TargetAdapter,
                        Id = p.TargetId
                    }
                };
                if (DisplayConfigGetDeviceInfo(&target.Header) != 0) continue;
                if (target.OutputTechnology is not (TechInternal or TechEdp)) continue;
                return new PanelInfo(p.TargetAdapter, p.SourceId, p.TargetId, (int)pathCount, new string(target.DevicePath));
            }
            return null;
        }

        // --- Резервный движок Intel ControlLib.dll + расчёт 3D LUT по EDID ---
        private static class IntelLutEngine
        {
            private const int InitArgsSize = 36;
            private const int DisplayPropsSize = 200;
            private const int PixelFormatSize = 120;
            private const int ColorPrimariesSize = 72;
            private const int BlockConfigSize = 144;
            private const int ThreeDLutConfigSize = 24;
            private const int PipeGetConfigSize = 272;
            private const int PipeSetConfigSize = 32;
            private const int BlockType3DLut = 2;

            [DllImport("ControlLib.dll", EntryPoint = "ctlInit")]
            private static extern int ctlInit(IntPtr args, out IntPtr api);
            [DllImport("ControlLib.dll", EntryPoint = "ctlClose")]
            private static extern int ctlClose(IntPtr api);
            [DllImport("ControlLib.dll", EntryPoint = "ctlEnumerateDevices")]
            private static extern int ctlEnumerateDevices(IntPtr api, ref uint count, [Out] IntPtr[]? devices);
            [DllImport("ControlLib.dll", EntryPoint = "ctlEnumerateDisplayOutputs")]
            private static extern int ctlEnumerateDisplayOutputs(IntPtr dev, ref uint count, [Out] IntPtr[]? outputs);
            [DllImport("ControlLib.dll", EntryPoint = "ctlGetDisplayProperties")]
            private static extern int ctlGetDisplayProperties(IntPtr output, IntPtr props);
            [DllImport("ControlLib.dll", EntryPoint = "ctlPixelTransformationGetConfig")]
            private static extern int ctlPixelTransformationGetConfig(IntPtr output, IntPtr args);
            [DllImport("ControlLib.dll", EntryPoint = "ctlPixelTransformationSetConfig")]
            private static extern int ctlPixelTransformationSetConfig(IntPtr output, IntPtr args);

            private static bool IsControlLibPresent()
            {
                if (!NativeLibrary.TryLoad("ControlLib.dll", out IntPtr lib)) return false;
                NativeLibrary.Free(lib);
                return true;
            }

            public static void RestoreDefaultQuiet(PanelInfo panel)
            {
                try { ApplyEdidPreset(panel, DisplayColorPreset.Native, out _); } catch { }
            }

            public static bool ApplyEdidPreset(PanelInfo panel, DisplayColorPreset preset, out string error)
            {
                error = "";
                if (!IsControlLibPresent()) { error = L.T("ControlLib.dll (драйвер Intel) не найден", "ControlLib.dll (Intel driver) not found", "未找到 ControlLib.dll（Intel 驱动）"); return false; }

                IntPtr api = IntPtr.Zero;
                try
                {
                    IntPtr initArgs = Marshal.AllocHGlobal(InitArgsSize);
                    try
                    {
                        Zero(initArgs, InitArgsSize);
                        Marshal.WriteInt32(initArgs, 0, InitArgsSize);
                        Marshal.WriteInt32(initArgs, 8, 0x00010001);
                        if (ctlInit(initArgs, out api) != 0 || api == IntPtr.Zero)
                        { error = L.T("не удалось инициализировать ControlLib", "failed to initialize ControlLib", "无法初始化 ControlLib"); return false; }
                    }
                    finally { Marshal.FreeHGlobal(initArgs); }

                    IntPtr output = FindIntelOutput(api, panel);
                    if (output == IntPtr.Zero) { error = L.T("дисплей Intel не найден (возможно режим Only GPU)", "Intel display not found (possibly dGPU-only mode)", "未找到 Intel 显示输出（可能处于仅独显模式）"); return false; }

                    if (!FindLutBlock(output, out uint blockId, out int lutSize))
                    { error = L.T("блок 3D LUT не поддерживается", "3D LUT block not supported", "不支持 3D LUT 硬件模块"); return false; }

                    if (preset == DisplayColorPreset.Native)
                        return SendLut(output, blockId, lutSize, null);

                    var edid = ReadEdidPrimaries(panel.DevicePath);
                    if (edid is null) { error = L.T("не удалось прочитать EDID матрицы", "failed to read panel EDID", "无法读取屏幕面板 EDID"); return false; }

                    var target = preset == DisplayColorPreset.Srgb
                        ? new double[] { 0.64, 0.33, 0.30, 0.60, 0.15, 0.06, 0.3127, 0.3290 }
                        : new double[] { 0.68, 0.32, 0.265, 0.69, 0.15, 0.06, 0.3127, 0.3290 };

                    double[] lut = Build3DLut(edid, target, lutSize);
                    if (!SendLut(output, blockId, lutSize, lut))
                    { error = L.T("драйвер Intel отклонил загрузку 3D LUT", "Intel driver rejected 3D LUT upload", "Intel 驱动拒绝加载 3D LUT"); return false; }

                    return true;
                }
                catch (Exception ex) { error = ex.Message; return false; }
                finally { if (api != IntPtr.Zero) try { ctlClose(api); } catch { } }
            }

            private static IntPtr FindIntelOutput(IntPtr api, PanelInfo panel)
            {
                uint devCount = 0;
                if (ctlEnumerateDevices(api, ref devCount, null) != 0 || devCount == 0) return IntPtr.Zero;
                var devs = new IntPtr[devCount];
                if (ctlEnumerateDevices(api, ref devCount, devs) != 0) return IntPtr.Zero;

                var active = new List<(IntPtr Out, uint Enc)>();
                IntPtr props = Marshal.AllocHGlobal(DisplayPropsSize);
                try
                {
                    foreach (var d in devs)
                    {
                        uint outCount = 0;
                        if (ctlEnumerateDisplayOutputs(d, ref outCount, null) != 0 || outCount == 0) continue;
                        var outs = new IntPtr[outCount];
                        if (ctlEnumerateDisplayOutputs(d, ref outCount, outs) != 0) continue;
                        foreach (var o in outs)
                        {
                            Zero(props, DisplayPropsSize);
                            Marshal.WriteInt32(props, 0, DisplayPropsSize);
                            if (ctlGetDisplayProperties(o, props) != 0) continue;
                            int flags = Marshal.ReadInt32(props, 48);
                            if ((flags & 3) != 3) continue;
                            active.Add((o, (uint)Marshal.ReadInt32(props, 8)));
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(props); }

                foreach (var (o, enc) in active)
                    if (enc == panel.TargetId) return o;
                return active.Count == 1 && panel.ActivePaths == 1 ? active[0].Out : IntPtr.Zero;
            }

            private static bool FindLutBlock(IntPtr output, out uint blockId, out int lutSize)
            {
                blockId = 0; lutSize = 0;
                IntPtr args = Marshal.AllocHGlobal(PipeGetConfigSize);
                IntPtr blocks = IntPtr.Zero;
                try
                {
                    PrepGet(args);
                    if (ctlPixelTransformationGetConfig(output, args) != 0) return false;
                    int count = Marshal.ReadInt32(args, 256);
                    if (count <= 0) return false;

                    blocks = Marshal.AllocHGlobal(count * BlockConfigSize);
                    Zero(blocks, count * BlockConfigSize);
                    for (int i = 0; i < count; i++) Marshal.WriteInt32(blocks, i * BlockConfigSize, BlockConfigSize);
                    PrepGet(args);
                    Marshal.WriteInt32(args, 256, count);
                    Marshal.WriteIntPtr(args, 264, blocks);
                    if (ctlPixelTransformationGetConfig(output, args) != 0) return false;

                    for (int i = 0; i < count; i++)
                    {
                        IntPtr b = IntPtr.Add(blocks, i * BlockConfigSize);
                        if (Marshal.ReadInt32(b, 12) != BlockType3DLut) continue;
                        blockId = (uint)Marshal.ReadInt32(b, 8);
                        lutSize = Marshal.ReadInt32(b, 24);
                        return lutSize > 1;
                    }
                    return false;
                }
                finally
                {
                    if (blocks != IntPtr.Zero) Marshal.FreeHGlobal(blocks);
                    Marshal.FreeHGlobal(args);
                }
            }

            private static void PrepGet(IntPtr args)
            {
                Zero(args, PipeGetConfigSize);
                Marshal.WriteInt32(args, 0, PipeGetConfigSize);
                Marshal.WriteInt32(args, 8, 0);
                foreach (int off in new[] { 16, 136 })
                {
                    Marshal.WriteInt32(args, off, PixelFormatSize);
                    Marshal.WriteInt32(args, off + 32, ColorPrimariesSize);
                }
            }

            private static bool SendLut(IntPtr output, uint blockId, int lutSize, double[]? samples)
            {
                IntPtr data = IntPtr.Zero;
                IntPtr block = Marshal.AllocHGlobal(BlockConfigSize);
                IntPtr args = Marshal.AllocHGlobal(PipeSetConfigSize);
                try
                {
                    Zero(block, BlockConfigSize);
                    Marshal.WriteInt32(block, 0, BlockConfigSize);
                    Marshal.WriteInt32(block, 8, (int)blockId);
                    Marshal.WriteInt32(block, 12, BlockType3DLut);
                    int op = 1, flags = 0;
                    if (samples is not null)
                    {
                        data = Marshal.AllocHGlobal(samples.Length * sizeof(double));
                        Marshal.Copy(samples, 0, data, samples.Length);
                        Marshal.WriteInt32(block, 16, ThreeDLutConfigSize);
                        Marshal.WriteInt32(block, 24, lutSize);
                        Marshal.WriteIntPtr(block, 32, data);
                        op = 2; flags = 1;
                    }
                    Zero(args, PipeSetConfigSize);
                    Marshal.WriteInt32(args, 0, PipeSetConfigSize);
                    Marshal.WriteInt32(args, 8, op);
                    Marshal.WriteInt32(args, 12, flags);
                    Marshal.WriteInt32(args, 16, 1);
                    Marshal.WriteIntPtr(args, 24, block);
                    return ctlPixelTransformationSetConfig(output, args) == 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(args);
                    Marshal.FreeHGlobal(block);
                    if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
                }
            }

            private static double[]? ReadEdidPrimaries(string devicePath)
            {
                try
                {
                    string? prefix = null;
                    var parts = devicePath.TrimStart('\\', '?').Split('#');
                    if (parts.Length >= 3) prefix = $"{parts[0]}\\{parts[1]}\\{parts[2]}";

                    using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, Red, Green, Blue, DefaultWhite FROM WmiMonitorColorCharacteristics");
                    using var results = searcher.Get();
                    double[]? fallback = null;
                    foreach (ManagementBaseObject obj in results)
                    {
                        using (obj)
                        {
                            var raw = new double[8];
                            string[] names = { "Red", "Green", "Blue", "DefaultWhite" };
                            for (int i = 0; i < 4; i++)
                            {
                                using var pt = (ManagementBaseObject)obj[names[i]];
                                raw[i * 2] = Convert.ToDouble(pt["X"]);
                                raw[i * 2 + 1] = Convert.ToDouble(pt["Y"]);
                            }
                            double unit = raw.Max() > 255 ? 1024.0 : 256.0;
                            for (int i = 0; i < 8; i++) raw[i] /= unit;
                            if (raw.Any(v => v <= 0.01 || v >= 0.99)) continue;

                            fallback ??= raw;
                            string inst = obj["InstanceName"]?.ToString() ?? "";
                            if (prefix is not null && inst.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                return raw;
                        }
                    }
                    return fallback;
                }
                catch { return null; }
            }

            private static double[] Build3DLut(double[] panelXy, double[] targetXy, int size)
            {
                var mPanel = RgbToXyzMatrix(panelXy);
                var mTarget = RgbToXyzMatrix(targetXy);
                var invPanel = Invert3x3(mPanel);
                var xform = Multiply3x3(invPanel, mTarget);

                // Сохраняем родную точку белого матрицы (без потери яркости)
                double[] whiteOut = {
                    xform[0, 0] + xform[0, 1] + xform[0, 2],
                    xform[1, 0] + xform[1, 1] + xform[1, 2],
                    xform[2, 0] + xform[2, 1] + xform[2, 2]
                };
                for (int r = 0; r < 3; r++)
                    if (whiteOut[r] > 1e-6)
                        for (int c = 0; c < 3; c++) xform[r, c] /= whiteOut[r];

                var lut = new double[size * size * size * 3];
                double step = 1.0 / (size - 1);
                int idx = 0;
                for (int ri = 0; ri < size; ri++)
                {
                    double rl = Math.Pow(ri * step, 2.2);
                    for (int gi = 0; gi < size; gi++)
                    {
                        double gl = Math.Pow(gi * step, 2.2);
                        for (int bi = 0; bi < size; bi++)
                        {
                            double bl = Math.Pow(bi * step, 2.2);
                            double rOut = Math.Clamp(xform[0, 0] * rl + xform[0, 1] * gl + xform[0, 2] * bl, 0.0, 1.0);
                            double gOut = Math.Clamp(xform[1, 0] * rl + xform[1, 1] * gl + xform[1, 2] * bl, 0.0, 1.0);
                            double bOut = Math.Clamp(xform[2, 0] * rl + xform[2, 1] * gl + xform[2, 2] * bl, 0.0, 1.0);
                            lut[idx++] = Math.Pow(rOut, 1.0 / 2.2);
                            lut[idx++] = Math.Pow(gOut, 1.0 / 2.2);
                            lut[idx++] = Math.Pow(bOut, 1.0 / 2.2);
                        }
                    }
                }
                return lut;
            }

            private static double[,] RgbToXyzMatrix(double[] xy)
            {
                double[,] p = {
                    { xy[0] / xy[1], xy[2] / xy[3], xy[4] / xy[5] },
                    { 1.0, 1.0, 1.0 },
                    { (1.0 - xy[0] - xy[1]) / xy[1], (1.0 - xy[2] - xy[3]) / xy[3], (1.0 - xy[4] - xy[5]) / xy[5] }
                };
                var invP = Invert3x3(p);
                double wx = xy[6] / xy[7], wy = 1.0, wz = (1.0 - xy[6] - xy[7]) / xy[7];
                double sr = invP[0, 0] * wx + invP[0, 1] * wy + invP[0, 2] * wz;
                double sg = invP[1, 0] * wx + invP[1, 1] * wy + invP[1, 2] * wz;
                double sb = invP[2, 0] * wx + invP[2, 1] * wy + invP[2, 2] * wz;
                return new double[,] {
                    { p[0, 0] * sr, p[0, 1] * sg, p[0, 2] * sb },
                    { p[1, 0] * sr, p[1, 1] * sg, p[1, 2] * sb },
                    { p[2, 0] * sr, p[2, 1] * sg, p[2, 2] * sb }
                };
            }

            private static double[,] Invert3x3(double[,] m)
            {
                double a = m[0, 0], b = m[0, 1], c = m[0, 2];
                double d = m[1, 0], e = m[1, 1], f = m[1, 2];
                double g = m[2, 0], h = m[2, 1], i = m[2, 2];
                double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
                return new double[,] {
                    { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det },
                    { (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det },
                    { (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det }
                };
            }

            private static double[,] Multiply3x3(double[,] a, double[,] b)
            {
                var r = new double[3, 3];
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
                return r;
            }

            private static void Zero(IntPtr buf, int size)
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
            }
        }
    }

    // =========================================================================
    // 5. Инструмент исправления встроенной лицензии Office (OEM Digital Attach)
    // =========================================================================

    internal static class OfficeLicenseFixer
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr hService, uint dwControl, ref ServiceStatus lpServiceStatus);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartServiceW(IntPtr hService, uint dwNumServiceArgs, IntPtr lpServiceArgVectors);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct ServiceStatus
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
        }

        private static bool RestartServiceNative(string serviceName)
        {
            IntPtr scm = OpenSCManagerW(null, null, 0x0001); // SC_MANAGER_CONNECT
            if (scm == IntPtr.Zero) return false;
            try
            {
                IntPtr svc = OpenServiceW(scm, serviceName, 0x0010 | 0x0020 | 0x0004); // START | STOP | QUERY
                if (svc == IntPtr.Zero) return false;
                try
                {
                    var st = new ServiceStatus();
                    ControlService(svc, 1, ref st); // SERVICE_CONTROL_STOP
                    Thread.Sleep(600);
                    return StartServiceW(svc, 0, IntPtr.Zero);
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static void RunInteractive()
        {
            var confirm = MessageBox.Show(
                L.T(
                    "Инструмент сбросит кэш лицензий Microsoft Office и перезапустит службы лицензирования Windows (sppsvc, ClipSVC), чтобы Office заново подхватил встроенную OEM-лицензию ноутбука.\n\nВсе открытые окна Word/Excel/PowerPoint будут закрыты. Продолжить?",
                    "This tool clears the Microsoft Office license cache and restarts Windows licensing services (sppsvc, ClipSVC) so Office re-reads the built-in OEM license.\n\nAll open Word/Excel/PowerPoint windows will be closed. Continue?",
                    "此工具将清理 Microsoft Office 许可证缓存并重启 Windows 许可服务 (sppsvc, ClipSVC)，让 Office 重新识别预装 OEM 许可证。\n\n所有打开的 Word/Excel/PowerPoint 窗口将被关闭。是否继续？"),
                L.T("MagicTray — Исправление лицензии Office", "MagicTray — Repair Office License", "MagicTray — 修复 Office 许可证"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            _ = Task.Run(() =>
            {
                var log = new StringBuilder();
                try
                {
                    // 1. Закрываем процессы Office
                    string[] procs = { "WINWORD", "EXCEL", "POWERPNT", "OUTLOOK", "ONENOTE", "MSACCESS", "MSPUB" };
                    foreach (var name in procs)
                    {
                        foreach (var pr in Process.GetProcessesByName(name))
                        {
                            try { pr.Kill(); pr.WaitForExit(2000); } catch { }
                        }
                    }
                    log.AppendLine(L.T("1. Приложения Office закрыты.", "1. Office apps closed.", "1. Office 应用已关闭。"));

                    // 2. Очищаем кэш лицензий пользователя
                    string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string[] dirs = {
                        Path.Combine(localApp, "Microsoft", "Office", "Licenses"),
                        Path.Combine(localApp, "Microsoft", "IdentityCache"),
                        Path.Combine(localApp, "Microsoft", "OneAuth")
                    };
                    foreach (var d in dirs)
                    {
                        if (!Directory.Exists(d)) continue;
                        try { Directory.Delete(d, recursive: true); } catch { }
                    }

                    try
                    {
                        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Office\16.0\Common\Licensing", writable: true);
                        key?.DeleteSubKeyTree("CurrentSkuIdForApp", throwOnMissingSubKey: false);
                    }
                    catch { }
                    log.AppendLine(L.T("2. Кэш лицензий и токенов Office очищен.", "2. Office license & token cache cleared.", "2. Office 许可证和令牌缓存已清理。"));

                    // 3. Перезапускаем службы лицензирования Windows нативным Win32 SCM (без net.exe/sc.exe).
                    if (IsAdmin())
                    {
                        RestartServiceNative("sppsvc");
                        RestartServiceNative("ClipSVC");
                        log.AppendLine(L.T("3. Службы лицензирования Windows (sppsvc, ClipSVC) перезапущены.", "3. Windows licensing services (sppsvc, ClipSVC) restarted.", "3. Windows 许可服务 (sppsvc, ClipSVC) 已重启。"));
                    }
                    else
                    {
                        log.AppendLine(L.T("3. Для перезапуска служб (sppsvc, ClipSVC) запустите MagicTray от имени администратора или перезагрузите ПК.", "3. Run MagicTray as administrator (or reboot) to restart sppsvc/ClipSVC services.", "3. 请以管理员身份运行 MagicTray 或重启电脑以重启 sppsvc/ClipSVC 服务。"));
                    }

                    // 4. Проверяем статус через ospp.vbs
                    string[] osppPaths = {
                        @"C:\Program Files\Microsoft Office\Office16\OSPP.VBS",
                        @"C:\Program Files (x86)\Microsoft Office\Office16\OSPP.VBS"
                    };
                    string? ospp = osppPaths.FirstOrDefault(File.Exists);
                    if (ospp is not null)
                    {
                        var oemEncoding = AppPaths.GetConsoleOemEncoding();
                        var p = new ProcessStartInfo("cscript.exe", $"//nologo \"{ospp}\" /dstatus")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = oemEncoding,
                            StandardErrorEncoding = oemEncoding
                        };
                        using var proc = Process.Start(p);
                        string? outText = proc?.StandardOutput.ReadToEnd();
                        proc?.WaitForExit(10000);
                        if (!string.IsNullOrWhiteSpace(outText))
                        {
                            var lines = outText.Split('\n')
                                .Select(l => l.Trim())
                                .Where(l => l.StartsWith("LICENSE NAME:", StringComparison.OrdinalIgnoreCase)
                                         || l.StartsWith("LICENSE STATUS:", StringComparison.OrdinalIgnoreCase))
                                .Take(8);
                            log.AppendLine(L.T("\nНайденные лицензии (OSPP):", "\nDetected licenses (OSPP):", "\n检测到的许可证 (OSPP)："));
                            foreach (var l in lines) log.AppendLine("  " + l);
                        }
                    }

                    log.AppendLine(L.T(
                        "\nТеперь откройте Word или Excel — Office заново считает встроенную лицензию ноутбука.",
                        "\nNow open Word or Excel — Office will re-read the laptop's built-in license.",
                        "\n现在请打开 Word 或 Excel，Office 将重新读取笔记本内置许可证。"));
                    MessageBox.Show(log.ToString(), L.T("MagicTray — Лицензия Office", "MagicTray — Office License", "MagicTray — Office 许可证"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(L.T($"Ошибка при сбросе лицензии Office:\n{ex.Message}", $"Office license reset error:\n{ex.Message}", $"重置 Office 许可证出错：\n{ex.Message}"), "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        }
    }

    // =========================================================================
    // 6. Окно «Справка и батарея» (BatteryHealth + шпаргалка + ссылки)
    // =========================================================================

    internal sealed class InfoAndHelpForm : Form
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        public InfoAndHelpForm()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    private static InfoAndHelpForm? _infoAndHelpForm;

    internal static void ShowInfoAndHelpDialog()
    {
        TrayCommandPopup.CloseIfUnpinned();
        if (_infoAndHelpForm is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized)
                existing.WindowState = FormWindowState.Normal;
            existing.Activate();
            existing.BringToFront();
            return;
        }

        var form = BuildInfoAndHelpFormCore(forTest: false);
        _infoAndHelpForm = form;
        form.Show();
        form.Activate();
        form.BringToFront();
    }

    internal static InfoAndHelpForm BuildInfoAndHelpFormForTest() => BuildInfoAndHelpFormCore(forTest: true);

    private sealed class CrispQrPictureBox : PictureBox
    {
        public CrispQrPictureBox()
        {
            BackColor = Color.White;
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs pe)
        {
            var g = pe.Graphics;
            g.Clear(Color.White);
            if (Image is null)
                return;

            int side = Math.Min(ClientSize.Width, ClientSize.Height);
            if (side <= 0)
                return;

            // Quiet zone around QR ensures reliable instant scanning on dark and light themes at all DPI scales.
            int quiet = Math.Max(6, (int)Math.Round(side * 0.055f));
            int drawSide = Math.Max(16, side - quiet * 2);
            int x = (ClientSize.Width - drawSide) / 2;
            int y = (ClientSize.Height - drawSide) / 2;

            bool downscaling = drawSide < Image.Width || drawSide < Image.Height;
            g.InterpolationMode = downscaling ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.SmoothingMode = downscaling ? SmoothingMode.HighQuality : SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            using var attrs = new System.Drawing.Imaging.ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(
                Image,
                new Rectangle(x, y, drawSide, drawSide),
                0, 0, Image.Width, Image.Height,
                GraphicsUnit.Pixel,
                attrs);

            using var rimPen = new Pen(Color.FromArgb(203, 213, 225), 1f);
            g.DrawRectangle(rimPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    internal static (string ResourceFileName, string Url, string Caption) ResolveDonationQrInfo(AppLanguage language) => language switch
    {
        AppLanguage.Russian => ("cloudtips_qr.png", "https://pay.cloudtips.ru/p/09ab6461", "QR: CloudTips (СБП)"),
        AppLanguage.Chinese => ("tribute_web_qr.png", "https://web.tribute.tg/d/ViY", "QR：Tribute 网页版"),
        _ => ("tribute_web_qr.png", "https://web.tribute.tg/d/ViY", "QR: Tribute Web")
    };

    internal static bool NeedsBatteryCalibrationStar(DateTime? lastFullCalibrationUtc, DateTime nowUtc, int staleDays = 90)
    {
        if (!lastFullCalibrationUtc.HasValue)
            return true;
        var age = nowUtc - lastFullCalibrationUtc.Value;
        return age.TotalDays >= staleDays;
    }

    internal static string FormatCompactBatteryHelpLine(int healthPercent, int? cycles)
        => cycles.HasValue
            ? L.T($"🔋 {healthPercent}% · {cycles.Value} ц.", $"🔋 {healthPercent}% · {cycles.Value} cyc.", $"🔋 {healthPercent}% · {cycles.Value} 次")
            : L.T($"🔋 {healthPercent}%", $"🔋 {healthPercent}%", $"🔋 {healthPercent}%");

    private static InfoAndHelpForm BuildInfoAndHelpFormCore(bool forTest)
    {
        var health = BatteryHealthReader.Read();
        var linkTip = new ThemePalette.WrappedToolTip
        {
            AutoPopDelay = 12000,
            InitialDelay = 250,
            ReshowDelay = 150,
            ShowAlways = true
        };
        var disposables = new List<IDisposable> { linkTip };
        _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
        var form = new InfoAndHelpForm
        {
            Text = L.T("MagicTray — Справка и контакты", "MagicTray — Help & Contacts", "MagicTray — 帮助与联系"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true,
            TopMost = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        try
        {
        form.SuspendLayout();
        form.Padding = ThemePalette.ScalePadding(form, 16);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Panel MakeGroup(string title, params Control[] controls)
        {
            var card = new Panel
            {
                Tag = "card",
                BorderStyle = BorderStyle.None,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = ThemePalette.ScalePadding(form, 16, 12, 16, 13),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Tag = "card"
            };
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            });
            foreach (var c in controls) flow.Controls.Add(c);
            card.Controls.Add(flow);
            return card;
        }

        // --- Карточка 1 (Шапка): бренд «MagicTray vX.Y.Z — от beskrov» + Тема/Язык/Админ в углу + компактная батарея ---
        var appVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.1";
        var topStripCard = new Panel
        {
            Tag = "card",
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = ThemePalette.ScalePadding(form, 14, 10, 14, 10),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        var topCardRows = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = Padding.Empty
        };
        topCardRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var topHeaderRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        topHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        topHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var brandRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left,
            Tag = "card",
            Margin = Padding.Empty
        };
        int brandIconPx = ThemePalette.Scale(form, 20);
        var brandLogoBmp = TrayIconFactory.CreatePreviewBitmap(TrayIconStyle.ClassicM, TrayIconPowerVisualState.Smart, Math.Max(20, brandIconPx * 2), darkOverride: true);
        disposables.Add(brandLogoBmp);
        var picBrandLogo = new PictureBox
        {
            Image = brandLogoBmp,
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(brandIconPx, brandIconPx),
            Margin = ThemePalette.ScalePadding(form, 0, 1, 7, 0),
            BackColor = Color.Transparent
        };
        var lblBrand = new Label
        {
            Text = L.T($"MagicTray v{appVer} — от beskrov", $"MagicTray v{appVer} — by beskrov", $"MagicTray v{appVer} — beskrov 开发"),
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 0)
        };
        linkTip.SetToolTip(lblBrand, EasterEggForm.GetScatteredClue(1));
        brandRow.Controls.AddRange([picBrandLogo, lblBrand]);

        var batRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left,
            Tag = "card",
            Margin = Padding.Empty
        };
        string healthTag = health.HasValue
            ? (health.Value.HealthPercent >= 85 ? "success" : health.Value.HealthPercent >= 70 ? "warning" : "danger")
            : "muted";
        var lblBatCompact = new Label
        {
            Name = "lblHelpBatteryCompact",
            Text = health.HasValue
                ? FormatCompactBatteryHelpLine(health.Value.HealthPercent, health.Value.Cycles)
                : L.T("🔋 Батарея: —", "🔋 Battery: —", "🔋 电池：—"),
            Font = ThemePalette.BoldFont,
            Tag = healthTag,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 2, 0)
        };
        batRow.Controls.Add(lblBatCompact);

        bool showCalibStar = health.HasValue && NeedsBatteryCalibrationStar(HardwareSettings.LastBatteryFullCalibrationUtc, DateTime.UtcNow);
        if (showCalibStar)
        {
            var lblCalibStar = new Label
            {
                Name = "lblHelpBatteryCalibStar",
                Text = "*",
                Font = ThemePalette.BoldFont,
                Tag = "warning",
                AutoSize = true,
                Cursor = Cursors.Help,
                Margin = ThemePalette.ScalePadding(form, 0, 2, 6, 0)
            };
            linkTip.SetToolTip(lblCalibStar, L.T(
                "Расчётный % здоровья: батарея давно не калибровалась (или дата неизвестна), значение может быть неточным.\nРаз в 2–3 месяца разрядите до ~15%, включите «Зарядить до 100% один раз» и подержите от сети ещё 20–30 мин.",
                "Estimated health %: battery has not been calibrated recently (or date is unknown), so the reading may be inaccurate.\nEvery 2–3 months, discharge to ~15%, run \"Charge to 100% once\", and leave plugged in 20–30 min.",
                "估算健康度 %：电池长时间未校准（或日期未知），数值可能存在偏差。\n建议每 2–3 个月放电至约 15%，运行“单次充至 100%”，充满后再插电 20–30 分钟。"));
            batRow.Controls.Add(lblCalibStar);
            linkTip.SetToolTip(lblBatCompact, L.T(
                "Наведите на «*» для пояснения по калибровке батареи.",
                "Hover over '*' for battery calibration details.",
                "将鼠标悬停在“*”上查看电池校准说明。"));
        }
        else
        {
            lblBatCompact.Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 0);
        }

        var btnBatCard = new Button
        {
            Name = "btnHelpBatteryCard",
            Text = L.T("Карточка батареи…", "Battery card…", "电池详情…"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 4, 0, 0, 0)
        };
        btnBatCard.Click += (_, _) => BatteryCardDialog.Show(form);
        linkTip.SetToolTip(btnBatCard, L.T(
            "Подробный паспорт батареи, график износа и отчёт Windows.",
            "Detailed battery card, wear history, and Windows battery report.",
            "详细电池档案、损耗曲线与 Windows 电池报告。"));
        batRow.Controls.Add(btnBatCard);

        // Компактный правый угол: Тема · Язык · Права администратора
        var cornerRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 12, 0, 0, 0)
        };

        Action? refreshCustomHelpColors = null;
        string ThemeButtonGlyph() => ThemePalette.Mode switch
        {
            AppThemeMode.Light => "☀",
            AppThemeMode.Dark => "☾",
            _ => "◐"
        };
        var btnTheme = new Button
        {
            Name = "btnHelpTheme",
            Text = ThemeButtonGlyph(),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        var themeMenu = new ContextMenuStrip();
        disposables.Add(themeMenu);
        void AddThemeChoice(string label, AppThemeMode mode)
        {
            var item = new ToolStripMenuItem(label) { Checked = ThemePalette.Mode == mode };
            item.Click += (_, _) =>
            {
                ThemePalette.Mode = mode;
                btnTheme.Text = ThemeButtonGlyph();
                foreach (ToolStripMenuItem mi in themeMenu.Items)
                    mi.Checked = mi == item;
                ThemePalette.Apply(form);
                refreshCustomHelpColors?.Invoke();
                TrayCommandPopup.RefreshThemeIfOpen();
            };
            themeMenu.Items.Add(item);
        }
        AddThemeChoice(L.T("Как в системе (Авто)", "System (Auto)", "跟随系统（自动）"), AppThemeMode.Auto);
        AddThemeChoice(L.T("Светлая", "Light", "浅色"), AppThemeMode.Light);
        AddThemeChoice(L.T("Тёмная", "Dark", "深色"), AppThemeMode.Dark);
        btnTheme.Click += (_, _) =>
        {
            for (int ti = 0; ti < themeMenu.Items.Count; ti++)
                ((ToolStripMenuItem)themeMenu.Items[ti]).Checked = (int)ThemePalette.Mode == ti;
            themeMenu.Show(btnTheme, new Point(0, btnTheme.Height));
        };
        linkTip.SetToolTip(btnTheme, L.T("Тема оформления (Авто / Светлая / Тёмная)", "Theme (Auto / Light / Dark)", "界面主题（自动 / 浅色 / 深色）"));

        var btnLang = new Button
        {
            Name = "btnHelpLang",
            Text = L.Current switch
            {
                AppLanguage.Russian => "🌐 RU",
                AppLanguage.Chinese => "🌐 中文",
                _ => "🌐 EN"
            },
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        var langMenu = new ContextMenuStrip();
        disposables.Add(langMenu);
        void AddLangChoice(string label, string code)
        {
            var item = new ToolStripMenuItem(label)
            {
                Checked = string.Equals(L.GetUserLanguageCode(), code, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) =>
            {
                L.SetUserLanguage(code);
                TrayCommandPopup.CloseIfUnpinned();
                if (!form.IsDisposed)
                {
                    form.BeginInvoke(() =>
                    {
                        if (form.IsDisposed)
                            return;
                        var prevLoc = form.Location;
                        form.Close();
                        ShowInfoAndHelpDialog();
                        if (_infoAndHelpForm is { IsDisposed: false } reopened)
                        {
                            reopened.Location = prevLoc;
                            ThemePalette.ClampFormToWorkingArea(reopened);
                        }
                    });
                }
            };
            langMenu.Items.Add(item);
        }
        AddLangChoice(L.T("Авто (система)", "Auto (system)", "自动（跟随系统）"), "auto");
        AddLangChoice("Русский (RU)", "ru");
        AddLangChoice("English (EN)", "en");
        AddLangChoice("中文 (ZH)", "zh");
        btnLang.Click += (_, _) => langMenu.Show(btnLang, new Point(0, btnLang.Height));
        linkTip.SetToolTip(btnLang, L.T(
            "Сменить язык интерфейса (Авто / RU / EN / 中文)",
            "Switch interface language (Auto / RU / EN / 中文)",
            "切换界面语言（自动 / RU / EN / 中文）"));

        bool elevatedTaskActive = !AppPaths.IsPortable && HardwareSettings.ElevatedStartupTaskEnabled && StartupManager.IsElevatedStartupTaskInstalled();
        var btnElevated = new Button
        {
            Name = "btnHelpElevated",
            Text = elevatedTaskActive ? "🛡✓" : "🛡",
            Tag = elevatedTaskActive ? "primary" : null,
            Font = ThemePalette.SmallFont,
            Enabled = !AppPaths.IsPortable,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 6, 2, 6, 2),
            Margin = Padding.Empty,
            Cursor = Cursors.Hand
        };
        btnElevated.Click += async (_, _) =>
        {
            bool target = !elevatedTaskActive;
            btnElevated.Enabled = false;
            try
            {
                bool ok = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunElevatedStartupTaskAsync(target, Elevation.Interactive),
                    "--set-elevated-startup",
                    target.ToString(),
                    L.T("Не удалось настроить повышенный автозапуск.", "Could not configure elevated startup task.", "无法配置管理员开机自启任务。"),
                    () => ok = true);
                if (ok)
                {
                    elevatedTaskActive = target;
                    HardwareSettings.ElevatedStartupTaskEnabled = target;
                    btnElevated.Text = target ? "🛡✓" : "🛡";
                    btnElevated.Tag = target ? "primary" : null;
                    ThemePalette.Apply(btnElevated);
                    Notify(target
                        ? L.T("Автозапуск без UAC через Планировщик включён.", "Elevated startup without UAC enabled.", "已开启管理员免 UAC 开机自启。")
                        : L.T("Повышенный автозапуск через Планировщик отключён.", "Elevated startup task disabled.", "已关闭管理员开机自启任务。"));
                }
            }
            finally
            {
                if (!btnElevated.IsDisposed)
                    btnElevated.Enabled = !AppPaths.IsPortable;
            }
        };
        linkTip.SetToolTip(btnElevated, AppPaths.IsPortable
            ? StartupManager.PortableStartupBlockedMessage
            : L.T(
                "Запуск MagicTray с правами администратора без UAC (через Планировщик).\nМинус Windows: нельзя перетаскивать файлы мышкой (Drag-and-Drop) из обычного Проводника в окна программы; сторонние ссылки и приложения из хоткеев запускаются с обычными правами.",
                "Start MagicTray as Administrator without UAC (via Task Scheduler).\nWindows limitation: drag-and-drop from standard Explorer into elevated windows is blocked; external URLs and hotkey apps still launch non-elevated.",
                "通过计划任务以管理员身份开机自启（免 UAC 弹窗）。\nWindows 限制：无法从普通资源管理器向提权窗口拖拽文件；快捷键启动的外部链接与程序仍以普通权限运行。"));

        cornerRow.Controls.AddRange([btnTheme, btnLang, btnElevated]);
        topHeaderRow.Controls.Add(brandRow, 0, 0);
        topHeaderRow.Controls.Add(cornerRow, 1, 0);
        topCardRows.Controls.Add(topHeaderRow, 0, 0);
        topCardRows.Controls.Add(batRow, 0, 1);
        topStripCard.Controls.Add(topCardRows);

        ContextMenuStrip CreateCopyUrlMenu(string url)
        {
            var ctx = new ContextMenuStrip();
            disposables.Add(ctx);
            ctx.Items.Add(L.T("Копировать ссылку", "Copy link", "复制链接"), null, (_, _) =>
            {
                if (ThemePalette.TrySetClipboardText(url))
                    Notify(L.T("Ссылка скопирована в буфер обмена.", "Link copied to clipboard.", "链接已复制到剪贴板。"));
                else
                    Notify(L.T("Не удалось скопировать: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
            });
            return ctx;
        }

        LinkLabel MakeLink(string text, string url, Padding margin, Color? customColor = null)
        {
            var lnk = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                Margin = margin
            };
            if (customColor.HasValue)
            {
                lnk.Tag = "keep-color";
                lnk.LinkColor = customColor.Value;
                lnk.ActiveLinkColor = ControlPaint.Light(customColor.Value);
                lnk.VisitedLinkColor = customColor.Value;
            }
            lnk.LinkClicked += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    OpenUrl(url);
            };
            lnk.ContextMenuStrip = CreateCopyUrlMenu(url);
            linkTip.SetToolTip(lnk, $"{url}\n({L.T("ПКМ — скопировать ссылку", "Right-click to copy", "右键复制链接")})");
            return lnk;
        }

        // --- Карточка 2: О проекте, контакты (сетка 2×2) + утилиты ---
        var contactsGrid = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        contactsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        contactsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lnkGitHub = MakeLink("GitHub: github.com/Beskrov/MagicTray", "https://github.com/Beskrov/MagicTray", ThemePalette.ScalePadding(form, 0, 0, 22, 5));
        var lnkTg = MakeLink("Telegram: @beskrov", "https://t.me/beskrov", ThemePalette.ScalePadding(form, 0, 0, 0, 5));
        var lnkMail = MakeLink(
            L.T("Почта: frozencorehc24@gmail.com", "Email: frozencorehc24@gmail.com", "邮箱：frozencorehc24@gmail.com"),
            "mailto:frozencorehc24@gmail.com",
            ThemePalette.ScalePadding(form, 0, 0, 22, 2));
        var lnk4pda = MakeLink(
            L.T("Пост о ноутбуках Honor на 4PDA", "Honor laptops guide on 4PDA", "4PDA 上的 Honor 笔记本指南"),
            "https://4pda.to/forum/index.php?showtopic=1110319&view=findpost&p=138779011",
            ThemePalette.ScalePadding(form, 0, 0, 0, 2));
        contactsGrid.Controls.Add(lnkGitHub, 0, 0);
        contactsGrid.Controls.Add(lnkTg, 1, 0);
        contactsGrid.Controls.Add(lnkMail, 0, 1);
        contactsGrid.Controls.Add(lnk4pda, 1, 1);

        var lblGitHubStars = new Label
        {
            Text = L.T(
                "★ Поставьте MagicTray звезду на GitHub — это бесплатно и помогает развитию проекта.",
                "★ Star MagicTray on GitHub — it's free and helps the project grow.",
                "★ 在 GitHub 上为 MagicTray 点 Star —— 免费且有助于项目持续发展。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 560), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 8)
        };

        var contactsSep = new Panel
        {
            Tag = "keep-color",
            Height = 1,
            Width = ThemePalette.Scale(form, 560),
            BackColor = ThemePalette.Current.Border,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var utilRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = Padding.Empty
        };
        var btnChangelog = new Button
        {
            Name = "btnHelpChangelog",
            Text = L.T("История версий…", "Changelog…", "更新日志…"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 2)
        };
        btnChangelog.Click += (_, _) => AppChangelog.ShowDialog(form);

        var btnDiag = new Button
        {
            Name = "btnHelpCopyDiagnostics",
            Text = L.T("Скопировать диагностику", "Copy diagnostics", "复制诊断信息"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 10, 2)
        };
        var cbDiagAdmin = new CheckBox
        {
            Name = "cbHelpDiagAdmin",
            Text = L.T("С правами админа", "As Administrator", "管理员权限"),
            Checked = IsAdmin(),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 0, 2)
        };
        btnDiag.Click += async (_, _) =>
        {
            btnDiag.Enabled = false;
            try
            {
                await SettingsBackupService.CopyDiagnosticsToClipboardAsync(form, includeAdminData: cbDiagAdmin.Checked);
            }
            finally
            {
                if (!btnDiag.IsDisposed)
                    btnDiag.Enabled = true;
            }
        };
        linkTip.SetToolTip(cbDiagAdmin, L.T(
            "Дополнительно опросит живые датчики BIOS, задачу планировщика и статус NVIDIA.\nЗапросит UAC, если MagicTray запущен без прав администратора.",
            "Also queries live BIOS sensors, scheduled task health, and NVIDIA service status.\nPrompts UAC if MagicTray is running without administrator rights.",
            "额外查询实时 BIOS 传感器、计划任务与 NVIDIA 服务状态。\n若当前未提权将弹出 UAC。"));
        utilRow.Controls.AddRange([btnChangelog, btnDiag, cbDiagAdmin]);

        var grpContacts = MakeGroup(
            L.T("О проекте и контакты (ПКМ — копировать ссылку)", "About & Contacts (right-click to copy link)", "关于与联系（右键复制链接）"),
            contactsGrid,
            lblGitHubStars,
            contactsSep,
            utilRow);

        // --- Карточка 3: Поддержать проект (сразу вся видна, с тёплым акцентом, кнопками + ПКМ и крупным чётким QR) ---
        var supportCard = new Panel
        {
            Tag = "card",
            BorderStyle = BorderStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Padding = ThemePalette.ScalePadding(form, 16, 12, 16, 12),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        var supportLayout = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = Padding.Empty
        };
        supportLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        supportLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var supportLeft = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Tag = "card",
            Margin = ThemePalette.ScalePadding(form, 0, 0, 18, 0)
        };
        var lblSupportTitle = new Label
        {
            Text = L.T("♥ Поддержать проект", "♥ Support the project", "♥ 支持项目"),
            Font = ThemePalette.BoldFont,
            Tag = "keep-color",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblSupportNote = new Label
        {
            Text = L.T(
                "MagicTray полностью бесплатен и без рекламы — любая поддержка помогает развитию. ПКМ по кнопке или QR копирует ссылку.",
                "MagicTray is completely free and ad-free — any support helps development. Right-click any button or the QR to copy the link.",
                "MagicTray 完全免费且无广告——您的支持将助力持续更新。右键任意按钮或二维码可复制链接。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 370), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var supportButtons = new List<Button>(3);
        Button MakeSupportBtn(string text, string url)
        {
            var b = new Button
            {
                Text = text,
                Tag = "keep-color",
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Cursor = Cursors.Hand,
                Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 6)
            };
            b.Click += (_, _) => OpenUrl(url);
            b.ContextMenuStrip = CreateCopyUrlMenu(url);
            linkTip.SetToolTip(b, $"{url}\n({L.T("ЛКМ — открыть · ПКМ — скопировать ссылку", "Click to open · Right-click to copy", "左键打开 · 右键复制链接")})");
            supportButtons.Add(b);
            return b;
        }

        var supportBtnFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(ThemePalette.Scale(form, 380), 0),
            Tag = "card",
            Margin = Padding.Empty
        };
        supportBtnFlow.Controls.AddRange([
            MakeSupportBtn(L.T("♥ CloudTips (РФ / СБП)", "♥ CloudTips (RU / SBP)", "♥ CloudTips（俄罗斯）"), "https://pay.cloudtips.ru/p/09ab6461"),
            MakeSupportBtn(L.T("♥ Telegram Tribute", "♥ Telegram Tribute", "♥ Telegram Tribute"), "https://t.me/tribute/app?startapp=dViY"),
            MakeSupportBtn(L.T("♥ Tribute Web", "♥ Tribute Web", "♥ Tribute 网页版"), "https://web.tribute.tg/d/ViY")
        ]);
        supportLeft.Controls.AddRange([lblSupportTitle, lblSupportNote, supportBtnFlow]);
        supportLayout.Controls.Add(supportLeft, 0, 0);

        var qrInfo = ResolveDonationQrInfo(L.Current);
        CrispQrPictureBox? picQrRef = null;
        var asm = Assembly.GetExecutingAssembly();
        var qrRes = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(qrInfo.ResourceFileName, StringComparison.OrdinalIgnoreCase));
        if (qrRes is not null)
        {
            using var qrStream = asm.GetManifestResourceStream(qrRes);
            if (qrStream is not null)
            {
                using var tmpImg = Image.FromStream(qrStream);
                var qrPanel = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Anchor = AnchorStyles.Right | AnchorStyles.Top,
                    Tag = "card",
                    Margin = Padding.Empty
                };
                var picQr = new CrispQrPictureBox
                {
                    Image = new Bitmap(tmpImg),
                    Size = ThemePalette.ScaleSize(form, 144, 144),
                    Cursor = Cursors.Hand,
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
                };
                picQrRef = picQr;
                picQr.Click += (_, _) => OpenUrl(qrInfo.Url);
                picQr.ContextMenuStrip = CreateCopyUrlMenu(qrInfo.Url);
                linkTip.SetToolTip(picQr, $"{qrInfo.Url}\n({L.T("ЛКМ — открыть · ПКМ — скопировать ссылку", "Click to open · Right-click to copy", "左键打开 · 右键复制链接")})");
                form.FormClosed += (_, _) => { picQr.Image?.Dispose(); picQr.Image = null; };
                var lblQr = new Label
                {
                    Text = qrInfo.Caption,
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Tag = "muted",
                    Margin = ThemePalette.ScalePadding(form, 4, 0, 0, 0)
                };
                qrPanel.Controls.Add(picQr);
                qrPanel.Controls.Add(lblQr);
                supportLayout.Controls.Add(qrPanel, 1, 0);
            }
        }
        supportCard.Controls.Add(supportLayout);

        refreshCustomHelpColors = () =>
        {
            var p = ThemePalette.Current;
            Color warmText = p.IsDark ? Color.FromArgb(251, 191, 36) : Color.FromArgb(194, 65, 12);
            Color warmBorder = p.IsDark ? Color.FromArgb(120, 82, 34) : Color.FromArgb(243, 194, 128);
            Color warmBtnBg = p.IsDark ? Color.FromArgb(44, 37, 29) : Color.FromArgb(255, 247, 237);
            Color warmBtnHover = p.IsDark ? Color.FromArgb(62, 50, 36) : Color.FromArgb(254, 235, 209);
            contactsSep.BackColor = p.Border;
            lblSupportTitle.ForeColor = warmText;
            foreach (var b in supportButtons)
            {
                b.ForeColor = warmText;
                b.BackColor = warmBtnBg;
                b.FlatAppearance.BorderSize = 1;
                b.FlatAppearance.BorderColor = warmBorder;
                b.FlatAppearance.MouseOverBackColor = warmBtnHover;
            }
        };

        var footerPanel = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 2, 0, 0)
        };
        footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        // Инженерная панель AUX-8: 8-битный двоичный регистр + единая проверка на 3-м шаге.
        bool puzzleUnlocked = EasterEggForm.IsUnlockedForCurrentPuzzle();
        bool[] leverStates = new bool[8];
        int currentStage = 0;
        int stage1Value = 0;
        int stage2Value = 0;
        bool latchBusy = false;

        var leverPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0)
        };
        var levers = new RetroLeverControl[8];
        var latchBtn = new RetroLatchButton
        {
            Margin = ThemePalette.ScalePadding(form, 4, 0, 0, 0),
            Stage = puzzleUnlocked ? 3 : 0
        };

        void ResetLeversOnly()
        {
            for (int k = 0; k < 8; k++)
            {
                leverStates[k] = false;
                levers[k].IsUp = false;
            }
        }

        void UpdateConsoleHints()
        {
            string hint = puzzleUnlocked
                ? EasterEggForm.GetUnlockedHint()
                : EasterEggForm.GetLockedSwitchHint();
            for (int k = 0; k < 8; k++)
                linkTip.SetToolTip(levers[k], hint);
            linkTip.SetToolTip(latchBtn, hint);
        }

        for (int i = 0; i < 8; i++)
        {
            int idx = i;
            int rightGap = i == 3 ? 7 : 2; // Визуальное деление 8-битного регистра на 4 + 4.
            var lever = new RetroLeverControl { Margin = ThemePalette.ScalePadding(form, 0, 0, rightGap, 0) };
            lever.Toggled += (_, _) =>
            {
                if (latchBusy)
                {
                    levers[idx].IsUp = leverStates[idx];
                    return;
                }
                leverStates[idx] = levers[idx].IsUp;
            };
            levers[i] = lever;
            leverPanel.Controls.Add(lever);
        }

        UpdateConsoleHints();

        // Контекстное меню на кнопке ●: позволяет снова закрыть замок (например, чтобы загадать другу).
        var latchMenu = new ContextMenuStrip();
        disposables.Add(latchMenu);
        var lockItem = new ToolStripMenuItem(
            L.T("Снова заблокировать пульт (пройти загадку заново)", "Re-lock console (replay puzzle)", "重新锁定控制台（重玩谜题）"));
        lockItem.Click += (_, _) =>
        {
            if (latchBusy) return;
            EasterEggForm.ClearUnlock();
            if (HardwareSettings.ExperimentalTrayIconStyle is not (TrayIconStyle.ClassicM or TrayIconStyle.MonochromeM))
            {
                HardwareSettings.ExperimentalTrayIconStyle = TrayIconStyle.ClassicM;
                ExperimentalFeaturesForm.NotifyAppearanceOrBehaviorChanged();
            }
            puzzleUnlocked = false;
            currentStage = 0;
            stage1Value = 0;
            stage2Value = 0;
            ResetLeversOnly();
            latchBtn.Stage = 0;
            UpdateConsoleHints();
        };
        latchMenu.Opening += (_, e) =>
        {
            if (!puzzleUnlocked) e.Cancel = true;
        };
        latchMenu.Items.Add(lockItem);
        latchBtn.ContextMenuStrip = latchMenu;

        latchBtn.Click += async (_, _) =>
        {
            try
            {
                if (latchBusy)
                    return;

                int val = EasterEggForm.EncodeByte(leverStates);
                ResetLeversOnly();

                // Если замок текущей редакции уже открыт — запуск консоли в 1 клик.
                if (puzzleUnlocked && currentStage == 0 && val == 0)
                {
                    var defaultGame = EasterEggForm.GetDefaultGameForLanguage(
                        L.Detect(System.Globalization.CultureInfo.CurrentUICulture));
                    EasterEggForm.ShowGame(defaultGame, form);
                    return;
                }

                // Первые два этапа принимают любой байт вслепую — единая криптопроверка только на 3-м шаге.
                if (currentStage == 0)
                {
                    stage1Value = val;
                    currentStage = 1;
                    latchBtn.Stage = 1;
                    return;
                }

                if (currentStage == 1)
                {
                    stage2Value = val;
                    currentStage = 2;
                    latchBtn.Stage = 2;
                    return;
                }

                latchBusy = true;
                int s1 = stage1Value;
                int s2 = stage2Value;
                var match = await Task.Run(() => EasterEggForm.MatchUnifiedCode(s1, s2, val));
                currentStage = 0;
                stage1Value = 0;
                stage2Value = 0;

                if (match is { } unlocked)
                {
                    puzzleUnlocked = true;
                    EasterEggForm.MarkUnlockedForCurrentPuzzle();
                    latchBtn.Stage = 3;
                    UpdateConsoleHints();
                    ToastPopup.Show(
                        "MagicTray",
                        L.T(
                            "Открыт набор секретных значков трея (включая «★ 16-бит Аркада M»)! Выбрать можно в «Сервис → Оформление и трей».",
                            "Secret tray icon set unlocked (including \"★ 16-bit Arcade M\")! Select in Tools → Appearance & Tray.",
                            "已解锁隐藏托盘图标套装（含「★ 16位街机 M」）！可在「工具 → 外观与托盘」中选择。"),
                        ToastIconKind.None,
                        durationMs: 4200);
                    await Task.Delay(240);
                    latchBusy = false;
                    if (latchBtn.IsDisposed) return;
                    EasterEggForm.ShowDeclassifiedAndGame(unlocked.Milestone, unlocked.Game, form);
                    return;
                }

                latchBtn.Stage = -1;
                await Task.Delay(340);
                latchBusy = false;
                if (!latchBtn.IsDisposed)
                    latchBtn.Stage = puzzleUnlocked ? 3 : 0;
            }
            catch { }
        };
        leverPanel.Controls.Add(latchBtn);

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 16, 4, 16, 4),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            DialogResult = DialogResult.OK
        };
        btnClose.Click += (_, _) => form.Close();

        footerPanel.Controls.Add(leverPanel, 0, 0);
        footerPanel.Controls.Add(btnClose, 1, 0);

        root.Controls.Add(topStripCard, 0, 0);
        root.Controls.Add(grpContacts, 0, 1);
        root.Controls.Add(supportCard, 0, 2);
        root.Controls.Add(footerPanel, 0, 3);

        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        form.DpiChanged += (_, _) =>
        {
            form.Padding = ThemePalette.ScalePadding(form, 16);
            topStripCard.Padding = ThemePalette.ScalePadding(form, 14, 10, 14, 10);
            int nextLogoPx = ThemePalette.Scale(form, 20);
            picBrandLogo.Size = new Size(nextLogoPx, nextLogoPx);
            lblGitHubStars.MaximumSize = new Size(ThemePalette.Scale(form, 560), 0);
            contactsSep.Width = ThemePalette.Scale(form, 560);
            lblSupportNote.MaximumSize = new Size(ThemePalette.Scale(form, 370), 0);
            supportBtnFlow.MaximumSize = new Size(ThemePalette.Scale(form, 380), 0);
            if (picQrRef is { IsDisposed: false })
                picQrRef.Size = ThemePalette.ScaleSize(form, 144, 144);
            for (int k = 0; k < levers.Length; k++)
            {
                int rightGap = k == 3 ? 7 : 2;
                levers[k].Margin = ThemePalette.ScalePadding(form, 0, 0, rightGap, 0);
                levers[k].RefreshDpiScale();
            }
            latchBtn.Margin = ThemePalette.ScalePadding(form, 4, 0, 0, 0);
            latchBtn.RefreshDpiScale();
            btnClose.Padding = ThemePalette.ScalePadding(form, 16, 4, 16, 4);
            ThemePalette.Apply(form);
            refreshCustomHelpColors?.Invoke();
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_infoAndHelpForm, form))
                _infoAndHelpForm = null;
            foreach (var d in disposables)
            {
                try { d.Dispose(); } catch { }
            }
            ProcessEfficiency.TrimWorkingSet();
        };
        ThemePalette.Apply(form);
        refreshCustomHelpColors?.Invoke();
        form.ResumeLayout(false);
        ThemePalette.ClampFormToWorkingArea(form);
        return form;
        }
        catch
        {
            foreach (var d in disposables)
            {
                try { d.Dispose(); } catch { }
            }
            try { form.Dispose(); } catch { }
            throw;
        }
    }

    private static void OpenUrl(string url)
    {
        StartupManager.LaunchNonElevated(url);
    }

    internal static void OpenWindowsBatteryReport()
    {
        try
        {
            string outHtml = Path.Combine(Path.GetTempPath(), "honor-battery-report.html");
            var psi = new ProcessStartInfo("powercfg.exe", $"/batteryreport /output \"{outHtml}\"")
            { UseShellExecute = false, CreateNoWindow = true };
            Process.Start(psi)?.WaitForExit(5000);
            if (File.Exists(outHtml))
                Process.Start(new ProcessStartInfo(outHtml) { UseShellExecute = true });
        }
        catch { }
    }
}