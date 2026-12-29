// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

internal enum WifiAutoSwitchReason
{
    SleepDisable = 0,
    ResumeRestore = 1,
    AutoTrigger = 2
}

internal sealed record WifiLinkQualityInfo(
    bool IsConnected,
    bool IsRadioOn,
    int? SignalQualityPercent,
    string? BandLabel,
    int? ChannelNumber,
    int? RxRateMbps,
    int? TxRateMbps);

/// <summary>
/// Нативное управление программным состоянием Wi-Fi через wlanapi.dll
/// с резервным переключением через WinRT Windows.Devices.Radios.Radio
/// (без запуска netsh/net.exe/powershell и без ложных срабатываний Defender).
/// </summary>
internal static class WifiToggleController
{
    private const uint WlanIntfOpcodeRadioState = 6;
    private const uint WlanIntfOpcodeCurrentConnection = 7;
    private const uint WlanIntfOpcodeChannelNumber = 8;
    private const int WlanInterfaceStateConnected = 1;
    private const int Dot11RadioStateOn = 1;
    private const int Dot11RadioStateOff = 2;

    private const int QunsRunningD3dFullScreen = 3;

    private const string RadioRuntimeClass = "Windows.Devices.Radios.Radio";
    private const int RadioKindWifi = 1;
    private const int RadioStateOn = 1;
    private const int RadioStateOff = 2;
    private const int RadioAccessAllowed = 1;

    private static readonly Guid IidIRadioStatics = new("5fb6a12e-67cb-46ae-aae9-65919f86eff4");
    private static readonly Guid IidIRadio = new("252118df-b33e-416a-875f-1cf38ae2d83e");
    private static readonly Guid IidIAsyncInfo = new("00000036-0000-0000-c000-000000000046");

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

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DOT11_SSID
    {
        public uint uSSIDLength;
        public fixed byte ucSSID[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        public fixed byte dot11Bssid[6];
        public int dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_SECURITY_ATTRIBUTES
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool bSecurityEnabled;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bOneXEnabled;
        public int dot11AuthAlgorithm;
        public int dot11CipherAlgorithm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct WLAN_CONNECTION_ATTRIBUTES
    {
        public int isState;
        public int wlanConnectionMode;
        public fixed char strProfileName[256];
        public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
        public WLAN_SECURITY_ATTRIBUTES wlanSecurityAttributes;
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

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string? sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    internal static bool ShouldAllowAutoWifiSwitch(
        WifiAutoSwitchReason reason,
        bool featureEnabled,
        bool isActiveConsoleSession,
        bool isGameActive,
        bool isDgpu3DAppActive,
        bool wasAutoDisabledByApp)
    {
        if (!isActiveConsoleSession)
            return false;

        if (isGameActive || isDgpu3DAppActive)
            return false;

        return reason switch
        {
            WifiAutoSwitchReason.SleepDisable => featureEnabled,
            WifiAutoSwitchReason.ResumeRestore => wasAutoDisabledByApp,
            WifiAutoSwitchReason.AutoTrigger => featureEnabled,
            _ => false
        };
    }

    /// <summary>Пассивная проверка полноэкранного 3D-приложения/игры без пробуждения спящей dGPU.</summary>
    internal static bool IsFullscreenGameRunning()
    {
        try
        {
            return SHQueryUserNotificationState(out int state) == 0 && state == QunsRunningD3dFullScreen;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Возвращает текущее программное состояние Wi-Fi (true=вкл, false=выкл, null=недоступно).</summary>
    internal static bool? GetWifiState()
    {
        bool? wlanState = TryGetWlanApiState();
        if (wlanState.HasValue)
            return wlanState;

        return TryGetWinRtWifiState();
    }

    /// <summary>Неблокирующий опрос состояния Wi-Fi (WinRT fallback строго вне UI-потока).</summary>
    internal static async Task<bool?> GetWifiStateAsync(int timeoutMs = 4000)
    {
        bool? wlanState = TryGetWlanApiState();
        if (wlanState.HasValue)
            return wlanState;

        return await RunWinRtOffUiThreadAsync(TryGetWinRtWifiStateCore, timeoutMs, fallback: (bool?)null).ConfigureAwait(false);
    }

    /// <summary>Устанавливает программное состояние Wi-Fi без утилит командной строки.</summary>
    internal static bool SetWifiState(bool enable)
    {
        if (TrySetWlanApiState(enable))
            return true;

        return TrySetWinRtWifiState(enable);
    }

    /// <summary>Неблокирующее изменение состояния Wi-Fi (WinRT fallback строго вне UI-потока).</summary>
    internal static async Task<bool> SetWifiStateAsync(bool enable, int timeoutMs = 4000)
    {
        if (TrySetWlanApiState(enable))
            return true;

        return await RunWinRtOffUiThreadAsync(ct => TrySetWinRtWifiStateCore(enable, ct), timeoutMs, fallback: false).ConfigureAwait(false);
    }

    /// <summary>Переключает Wi-Fi (вкл/выкл). Возвращает новое состояние или null при ошибке.</summary>
    internal static bool? Toggle()
    {
        bool? currentlyOn = GetWifiState();
        if (!currentlyOn.HasValue)
            return null;

        bool nextOn = !currentlyOn.Value;
        return SetWifiState(nextOn) ? nextOn : null;
    }

    /// <summary>Неблокирующее переключение Wi-Fi (вкл/выкл). Возвращает новое состояние или null при ошибке.</summary>
    internal static async Task<bool?> ToggleAsync(int timeoutMs = 4000)
    {
        bool? currentlyOn = await GetWifiStateAsync(timeoutMs).ConfigureAwait(false);
        if (!currentlyOn.HasValue)
            return null;

        bool nextOn = !currentlyOn.Value;
        return await SetWifiStateAsync(nextOn, timeoutMs).ConfigureAwait(false) ? nextOn : null;
    }

    internal static string? ClassifyWifiBandFromChannelOrFreq(int? channelNumber, uint? centerFreqKhz = null)
    {
        if (centerFreqKhz is { } khz && khz > 0)
        {
            if (khz >= 5_925_000) return "6 GHz";
            if (khz >= 4_900_000) return "5 GHz";
            if (khz >= 2_400_000) return "2.4 GHz";
        }
        if (channelNumber is not { } ch || ch <= 0)
            return null;
        if (ch is >= 1 and <= 14) return "2.4 GHz";
        if (ch is >= 32 and <= 177) return "5 GHz";
        if (ch is > 177 and <= 233) return "6 GHz";
        return null;
    }

    /// <summary>
    /// Читает только технические параметры Wi-Fi линка (сигнал %, диапазон, Rx/Tx Мбит/с)
    /// через нативный wlanapi.dll — строго без SSID, BSSID, MAC и имени профиля.
    /// </summary>
    internal static WifiLinkQualityInfo? TryGetWifiLinkQuality()
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return null;
            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
                return null;

            int count = Marshal.ReadInt32(listPtr);
            if (count <= 0)
                return null;

            int infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
            IntPtr itemPtr = IntPtr.Add(listPtr, 8);
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(IntPtr.Add(itemPtr, i * infoSize));
                if (info.isState != WlanInterfaceStateConnected)
                    continue;

                IntPtr connPtr = IntPtr.Zero;
                IntPtr chPtr = IntPtr.Zero;
                try
                {
                    Guid guid = info.InterfaceGuid;
                    if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero, out uint connSize, out connPtr, IntPtr.Zero) != 0
                        || connPtr == IntPtr.Zero
                        || connSize < Marshal.SizeOf<WLAN_CONNECTION_ATTRIBUTES>())
                    {
                        continue;
                    }

                    var conn = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(connPtr);
                    int sig = Math.Clamp((int)conn.wlanAssociationAttributes.wlanSignalQuality, 0, 100);
                    int? rxMbps = conn.wlanAssociationAttributes.ulRxRate > 0
                        ? (int)Math.Max(1, Math.Round(conn.wlanAssociationAttributes.ulRxRate / 1000.0))
                        : null;
                    int? txMbps = conn.wlanAssociationAttributes.ulTxRate > 0
                        ? (int)Math.Max(1, Math.Round(conn.wlanAssociationAttributes.ulTxRate / 1000.0))
                        : null;

                    int? channel = null;
                    if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeChannelNumber, IntPtr.Zero, out uint chSize, out chPtr, IntPtr.Zero) == 0
                        && chPtr != IntPtr.Zero && chSize >= 4)
                    {
                        int rawCh = Marshal.ReadInt32(chPtr);
                        if (rawCh > 0 && rawCh <= 233)
                            channel = rawCh;
                    }

                    return new WifiLinkQualityInfo(
                        IsConnected: true,
                        IsRadioOn: true,
                        SignalQualityPercent: sig,
                        BandLabel: ClassifyWifiBandFromChannelOrFreq(channel),
                        ChannelNumber: channel,
                        RxRateMbps: rxMbps,
                        TxRateMbps: txMbps);
                }
                finally
                {
                    if (chPtr != IntPtr.Zero) WlanFreeMemory(chPtr);
                    if (connPtr != IntPtr.Zero) WlanFreeMemory(connPtr);
                }
            }

            bool? radioOn = GetWifiState();
            return new WifiLinkQualityInfo(
                IsConnected: false,
                IsRadioOn: radioOn != false,
                SignalQualityPercent: null,
                BandLabel: null,
                ChannelNumber: null,
                RxRateMbps: null,
                TxRateMbps: null);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private static bool? TryGetWlanApiState()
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

            int itemSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
            bool foundAny = false;
            bool anyOn = false;

            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = IntPtr.Add(listPtr, 8 + i * itemSize);
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                Guid guid = info.InterfaceGuid;

                if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeRadioState, IntPtr.Zero, out uint dataSize, out IntPtr dataPtr, IntPtr.Zero) == 0
                    && dataPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (dataSize >= 16)
                        {
                            foundAny = true;
                            int swState = Marshal.ReadInt32(dataPtr, 8);
                            if (swState == Dot11RadioStateOn)
                                anyOn = true;
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(dataPtr);
                    }
                }
            }

            return foundAny ? anyOn : null;
        }
        catch (Exception ex)
        {
            AppLog.Error("Native WLAN state read failed", ex);
            return null;
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private static bool TrySetWlanApiState(bool enable)
    {
        IntPtr clientHandle = IntPtr.Zero;
        IntPtr listPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out clientHandle) != 0 || clientHandle == IntPtr.Zero)
                return false;

            if (WlanEnumInterfaces(clientHandle, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero)
                return false;

            int count = Marshal.ReadInt32(listPtr, 0);
            if (count <= 0)
                return false;

            int itemSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
            bool anyOk = false;

            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = IntPtr.Add(listPtr, 8 + i * itemSize);
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                Guid guid = info.InterfaceGuid;

                uint phyCount = 1;
                if (WlanQueryInterface(clientHandle, ref guid, WlanIntfOpcodeRadioState, IntPtr.Zero, out uint dataSize, out IntPtr dataPtr, IntPtr.Zero) == 0
                    && dataPtr != IntPtr.Zero)
                {
                    try
                    {
                        if (dataSize >= 16)
                            phyCount = Math.Clamp((uint)Marshal.ReadInt32(dataPtr, 0), 1u, 64u);
                    }
                    finally
                    {
                        WlanFreeMemory(dataPtr);
                    }
                }

                for (uint phy = 0; phy < phyCount; phy++)
                {
                    var req = new WLAN_PHY_RADIO_STATE
                    {
                        dwPhyIndex = phy,
                        dot11SoftwareRadioState = enable ? Dot11RadioStateOn : Dot11RadioStateOff,
                        dot11HardwareRadioState = 0
                    };
                    if (WlanSetInterface(clientHandle, ref guid, WlanIntfOpcodeRadioState, (uint)Marshal.SizeOf<WLAN_PHY_RADIO_STATE>(), ref req, IntPtr.Zero) == 0)
                        anyOk = true;
                }
            }

            return anyOk;
        }
        catch (Exception ex)
        {
            AppLog.Error("Native WLAN state write failed", ex);
            return false;
        }
        finally
        {
            if (listPtr != IntPtr.Zero) WlanFreeMemory(listPtr);
            if (clientHandle != IntPtr.Zero) WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private static async Task<T> RunWinRtOffUiThreadAsync<T>(Func<CancellationToken, T> work, int timeoutMs, T fallback)
    {
        int clampedMs = Math.Clamp(timeoutMs, 250, 15_000);
        using var cts = new CancellationTokenSource(clampedMs);
        var task = Task.Run(() =>
        {
            try { return work(cts.Token); }
            catch (Exception ex)
            {
                AppLog.Error("WinRT Radio worker failed", ex);
                return fallback;
            }
        }, cts.Token);

        var completed = await Task.WhenAny(task, Task.Delay(clampedMs)).ConfigureAwait(false);
        if (!ReferenceEquals(completed, task))
        {
            try { cts.Cancel(); } catch { }
            return fallback;
        }
        return await task.ConfigureAwait(false);
    }

    private static bool? TryGetWinRtWifiState()
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return RunWinRtOffUiThreadAsync(TryGetWinRtWifiStateCore, 4000, fallback: (bool?)null).GetAwaiter().GetResult();
        return TryGetWinRtWifiStateCore(CancellationToken.None);
    }

    private static bool? TryGetWinRtWifiStateCore(CancellationToken ct)
    {
        try
        {
            bool? found = null;
            WithWinRtWifiRadios((radios) =>
            {
                foreach (IntPtr radio in radios)
                {
                    if (ct.IsCancellationRequested)
                        return;
                    if (GetRadioState(radio) == RadioStateOn)
                    {
                        found = true;
                        return;
                    }
                    found ??= false;
                }
            }, ct);
            return found;
        }
        catch (Exception ex)
        {
            AppLog.Error("WinRT Radio state read failed", ex);
            return null;
        }
    }

    private static bool TrySetWinRtWifiState(bool enable)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return RunWinRtOffUiThreadAsync(ct => TrySetWinRtWifiStateCore(enable, ct), 4000, fallback: false).GetAwaiter().GetResult();
        return TrySetWinRtWifiStateCore(enable, CancellationToken.None);
    }

    private static bool TrySetWinRtWifiStateCore(bool enable, CancellationToken ct)
    {
        try
        {
            bool anyOk = false;
            WithWinRtWifiRadios((radios) =>
            {
                foreach (IntPtr radio in radios)
                {
                    if (ct.IsCancellationRequested)
                        return;
                    if (SetRadioState(radio, enable ? RadioStateOn : RadioStateOff, ct))
                        anyOk = true;
                }
            }, ct);
            return anyOk;
        }
        catch (Exception ex)
        {
            AppLog.Error("WinRT Radio state write failed", ex);
            return false;
        }
    }

    private static unsafe void WithWinRtWifiRadios(Action<List<IntPtr>> action, CancellationToken ct)
    {
        int roHr = RoInitialize(1); // RO_INIT_MULTITHREADED
        bool uninit = roHr >= 0;
        IntPtr hClass = IntPtr.Zero;
        IntPtr statics = IntPtr.Zero;
        IntPtr accessOp = IntPtr.Zero;
        IntPtr radiosOp = IntPtr.Zero;
        IntPtr vector = IntPtr.Zero;
        var wifiRadios = new List<IntPtr>();

        try
        {
            if (WindowsCreateString(RadioRuntimeClass, (uint)RadioRuntimeClass.Length, out hClass) < 0 || hClass == IntPtr.Zero)
                return;

            Guid iidStatics = IidIRadioStatics;
            if (RoGetActivationFactory(hClass, ref iidStatics, out statics) < 0 || statics == IntPtr.Zero)
                return;

            // IRadioStatics::RequestAccessAsync is vtable slot 9 (IInspectable 0..5, GetRadiosAsync 6, GetDeviceSelector 7, FromIdAsync 8, RequestAccessAsync 9).
            var vtStatics = *(IntPtr**)statics;
            var requestAccess = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtStatics[9];
            if (requestAccess(statics, &accessOp) >= 0 && accessOp != IntPtr.Zero)
            {
                if (AwaitAsyncOpInt32(accessOp, ct, out int accessStatus) && accessStatus != RadioAccessAllowed)
                    return;
            }

            if (ct.IsCancellationRequested)
                return;

            // IRadioStatics::GetRadiosAsync is vtable slot 6.
            var getRadios = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtStatics[6];
            if (getRadios(statics, &radiosOp) < 0 || radiosOp == IntPtr.Zero)
                return;

            if (!AwaitAsyncOpPtr(radiosOp, ct, out vector) || vector == IntPtr.Zero)
                return;

            // IVectorView<Radio>: get_Size is slot 7, GetAt is slot 6.
            var vtVec = *(IntPtr**)vector;
            var getSize = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtVec[7];
            var getAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtVec[6];
            uint count = 0;
            if (getSize(vector, &count) < 0)
                return;

            Guid iidRadio = IidIRadio;
            for (uint i = 0; i < count; i++)
            {
                IntPtr item = IntPtr.Zero;
                IntPtr radioPtr = IntPtr.Zero;
                if (getAt(vector, i, &item) >= 0 && item != IntPtr.Zero)
                {
                    try
                    {
                        var vtItem = *(IntPtr**)item;
                        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtItem[0];
                        if (qi(item, &iidRadio, &radioPtr) >= 0 && radioPtr != IntPtr.Zero)
                        {
                            if (GetRadioKind(radioPtr) == RadioKindWifi)
                                wifiRadios.Add(radioPtr);
                            else
                                ReleaseCom(radioPtr);
                        }
                    }
                    finally
                    {
                        ReleaseCom(item);
                    }
                }
            }

            if (wifiRadios.Count > 0)
                action(wifiRadios);
        }
        finally
        {
            foreach (IntPtr r in wifiRadios)
                ReleaseCom(r);
            ReleaseCom(vector);
            ReleaseCom(radiosOp);
            ReleaseCom(accessOp);
            ReleaseCom(statics);
            if (hClass != IntPtr.Zero)
                _ = WindowsDeleteString(hClass);
            if (uninit)
                RoUninitialize();
        }
    }

    private static unsafe int GetRadioKind(IntPtr radio)
    {
        // IRadio: IInspectable 0..5, SetStateAsync 6, add_StateChanged 7, remove_StateChanged 8, get_State 9, get_Name 10, get_Kind 11.
        var vt = *(IntPtr**)radio;
        var getKind = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vt[11];
        int kind = -1;
        return getKind(radio, &kind) >= 0 ? kind : -1;
    }

    private static unsafe int GetRadioState(IntPtr radio)
    {
        var vt = *(IntPtr**)radio;
        var getState = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vt[9];
        int state = -1;
        return getState(radio, &state) >= 0 ? state : -1;
    }

    private static unsafe bool SetRadioState(IntPtr radio, int targetState, CancellationToken ct)
    {
        IntPtr op = IntPtr.Zero;
        try
        {
            var vt = *(IntPtr**)radio;
            var setState = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)vt[6];
            if (setState(radio, targetState, &op) < 0 || op == IntPtr.Zero)
                return false;

            return AwaitAsyncOpInt32(op, ct, out int status) && status == RadioAccessAllowed;
        }
        finally
        {
            ReleaseCom(op);
        }
    }

    private static unsafe bool WaitAsyncInfo(IntPtr asyncOp, CancellationToken ct, int timeoutMs = 4000)
    {
        Guid iidInfo = IidIAsyncInfo;
        IntPtr info = IntPtr.Zero;
        try
        {
            var vt = *(IntPtr**)asyncOp;
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vt[0];
            if (qi(asyncOp, &iidInfo, &info) < 0 || info == IntPtr.Zero)
                return false;

            var vtInfo = *(IntPtr**)info;
            var getStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtInfo[7];
            var deadline = Environment.TickCount64 + timeoutMs;
            while (!ct.IsCancellationRequested && Environment.TickCount64 < deadline)
            {
                int status = 0;
                if (getStatus(info, &status) < 0)
                    return false;
                if (status == 1) // Completed
                    return true;
                if (status is 2 or 3) // Canceled / Error
                    return false;
                if (ct.CanBeCanceled)
                {
                    if (ct.WaitHandle.WaitOne(15))
                        return false;
                }
                else
                {
                    Thread.Sleep(15);
                }
            }
            return false;
        }
        finally
        {
            ReleaseCom(info);
        }
    }

    private static unsafe bool AwaitAsyncOpInt32(IntPtr asyncOp, CancellationToken ct, out int result)
    {
        result = 0;
        if (!WaitAsyncInfo(asyncOp, ct))
            return false;
        var vt = *(IntPtr**)asyncOp;
        var getResults = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vt[8];
        int val = 0;
        if (getResults(asyncOp, &val) < 0)
            return false;
        result = val;
        return true;
    }

    private static unsafe bool AwaitAsyncOpPtr(IntPtr asyncOp, CancellationToken ct, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (!WaitAsyncInfo(asyncOp, ct))
            return false;
        var vt = *(IntPtr**)asyncOp;
        var getResults = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vt[8];
        IntPtr val = IntPtr.Zero;
        if (getResults(asyncOp, &val) < 0)
            return false;
        result = val;
        return true;
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
            _ = Marshal.Release(ptr);
    }
}
