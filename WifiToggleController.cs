using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Нативное переключение программного состояния Wi-Fi через wlanapi.dll
/// (без запуска netsh/powershell и без ложных срабатываний Defender).
/// </summary>
internal static class WifiToggleController
{
    private const uint WlanIntfOpcodeRadioState = 6;
    private const int Dot11RadioStateOn = 1;
    private const int Dot11RadioStateOff = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_PHY_RADIO_STATE
    {
        public uint dwPhyIndex;
        public int dot11SoftwareRadioState;
        public int dot11HardwareRadioState;
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        uint opCode,
        IntPtr pReserved,
        out uint pdwDataSize,
        out IntPtr ppData,
        IntPtr pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanSetInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        uint opCode,
        uint dwDataSize,
        ref WLAN_PHY_RADIO_STATE pData,
        IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    /// <summary>Переключает Wi-Fi (вкл/выкл). Возвращает новое состояние или null при ошибке.</summary>
    internal static bool? Toggle()
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return null;

            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
                return null;

            int count = Marshal.ReadInt32(listPtr, 0);
            if (count <= 0)
                return null;

            // WLAN_INTERFACE_INFO_LIST: dwNumberOfItems (4) + dwIndex (4) + WLAN_INTERFACE_INFO[]
            IntPtr itemPtr = IntPtr.Add(listPtr, 8);
            var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
            Guid guid = info.InterfaceGuid;

            bool currentlyOn = true;
            uint phyCount = 1;
            if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeRadioState, IntPtr.Zero, out uint dataSize, out IntPtr dataPtr, IntPtr.Zero) == 0
                && dataPtr != IntPtr.Zero)
            {
                try
                {
                    if (dataSize >= 16)
                    {
                        phyCount = Math.Clamp((uint)Marshal.ReadInt32(dataPtr, 0), 1u, 64u);
                        int swState = Marshal.ReadInt32(dataPtr, 8);
                        currentlyOn = swState == Dot11RadioStateOn;
                    }
                }
                finally
                {
                    WlanFreeMemory(dataPtr);
                }
            }

            bool nextOn = !currentlyOn;
            bool anyOk = false;
            for (uint phy = 0; phy < phyCount; phy++)
            {
                var req = new WLAN_PHY_RADIO_STATE
                {
                    dwPhyIndex = phy,
                    dot11SoftwareRadioState = nextOn ? Dot11RadioStateOn : Dot11RadioStateOff,
                    dot11HardwareRadioState = 0
                };
                if (WlanSetInterface(clientHandle, ref guid, WlanIntfOpcodeRadioState, (uint)Marshal.SizeOf<WLAN_PHY_RADIO_STATE>(), ref req, IntPtr.Zero) == 0)
                    anyOk = true;
            }

            return anyOk ? nextOn : null;
        }
        catch (Exception ex)
        {
            AppLog.Error("Native Wi-Fi toggle failed", ex);
            return null;
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }
}
