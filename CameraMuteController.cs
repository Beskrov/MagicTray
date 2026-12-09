using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Выключатель камеры (клавиша F8).
///
/// Камера остаётся включённым устройством: кадры гасит Device MFT в драйвере
/// камеры. Он читает `HKLM\SOFTWARE\HONOR\ASvidDMFT\Settings\CameraStatus`
/// прямо в обработке кадра (`ControlPrivacy` в SonixDeviceMFT.dll), поэтому
/// запись значения меняет картинку сразу и на живом потоке - ни переподключения
/// устройства, ни перезапуска приложений не требуется. 1 - камера видит,
/// 0 - приложения получают чёрный кадр.
///
/// Тем же значением пользуется Honor PC Manager: снято зондом с работающего
/// MagicBook Pro 14 - по нажатию F8 (событие OemWMIEvent 0x288) он переключает
/// именно CameraStatus, не трогая ни выключатели приватности Windows,
/// ни состояние самого устройства.
///
/// Ветка принадлежит администраторам, поэтому право записи выдаётся текущему
/// пользователю один раз - привилегированной задачей, как и для ACPI-WMI.
/// </summary>
internal static class CameraMuteController
{
    private const string SettingsPath = @"SOFTWARE\HONOR\ASvidDMFT\Settings";
    private const string RootAsVidPath = @"SOFTWARE\HONOR\ASvidDMFT";
    private const string CameraStatusValue = "CameraStatus";
    private const string WindowsWebcamConsentPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string WindowsWebcamNonPackagedPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged";

    internal static bool UsesWindowsPrivacyFallback => !HasHonorCameraMftDriver();

    private static readonly string[] MultipinAllowlistedModels =
    [
        "FMI-XX",
        "BRI-XX",
        "FRI-GXXXA",
        "BRN-FXXC",
        "BRN-GXXXA",
        "DRA-XX",
        "MRA-XXX-PCB"
    ];

    internal static bool IsMultipinModelAllowlisted(string? systemProductName)
    {
        if (string.IsNullOrWhiteSpace(systemProductName))
            return false;
        string trimmed = systemProductName.Trim();
        foreach (string model in MultipinAllowlistedModels)
        {
            if (string.Equals(trimmed, model, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string DescribeCameraDiagnosticStatus(
        bool hasSonixMft,
        bool hasMultipinMft,
        bool studioEffectsActive,
        bool hardPnpEnabled,
        string? systemProductName)
    {
        string driver = hasSonixMft && hasMultipinMft ? "Sonix+Multipin"
            : hasMultipinMft ? "multipinmft"
            : hasSonixMft ? "SonixDeviceMFT"
            : "WindowsPrivacy";

        string modelNote = "";
        if (hasMultipinMft)
        {
            bool match = IsMultipinModelAllowlisted(systemProductName);
            string modelText = string.IsNullOrWhiteSpace(systemProductName) ? "?" : systemProductName.Trim();
            modelNote = match
                ? $", MultipinModelOk=True ({modelText})"
                : $", MultipinModelOk=False ({modelText}; soft mute skipped by driver)";
        }

        return $"Driver={driver}, StudioEffects={studioEffectsActive}, HardPnp={hardPnpEnabled}{modelNote}";
    }

    internal static string GetCameraDiagnosticSummary()
    {
        string? productName = null;
        try
        {
            productName = Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS",
                "SystemProductName",
                string.Empty));
        }
        catch { }

        return DescribeCameraDiagnosticStatus(
            HasSonixCameraMftDriver(),
            HasMultipinCameraMftDriver(),
            HasWindowsStudioEffectsActive(),
            ShouldUseHardPnpDisable(),
            productName);
    }

    internal static bool HasSonixCameraMftDriver()
    {
        try
        {
            return File.Exists(Path.Combine(Environment.SystemDirectory, "SonixDeviceMFT.dll"));
        }
        catch { return false; }
    }

    internal static bool HasMultipinCameraMftDriver()
    {
        try
        {
            return File.Exists(Path.Combine(Environment.SystemDirectory, "multipinmft.dll"));
        }
        catch { return false; }
    }

    /// <summary>
    /// Пассивно проверяет наличие компонента Windows Studio Effects (MEP / hvcam://) в реестре устройств.
    /// На Windows 11 со Studio Effects старые DMFT-драйверы камеры часто не могут закрасить MJPG-кадры.
    /// </summary>
    internal static bool HasWindowsStudioEffectsActive()
    {
        try
        {
            using var driverEnum = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\SWD\DRIVERENUM");
            if (driverEnum is not null)
            {
                foreach (var sub in driverEnum.GetSubKeyNames())
                {
                    if (sub.Contains("MEP_CAMERA_COMPONENT", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch { }

        try
        {
            using var devClasses = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\DeviceClasses\{e5323777-f976-4f5b-9b55-b94699c46e44}");
            if (devClasses is not null)
            {
                foreach (var iface in devClasses.GetSubKeyNames())
                {
                    try
                    {
                        using var dp = devClasses.OpenSubKey($@"{iface}\#GLOBAL\Device Parameters");
                        if (dp?.GetValue("FSMEnableMSEffects") is int fsm && fsm != 0)
                            return true;
                    }
                    catch { }
                }
            }
        }
        catch { }

        return false;
    }

    internal static bool ResolveDefaultHardPnpDisable(
        bool hasSonixMft,
        bool hasMultipinMft,
        bool hasWindowsStudioEffects,
        bool hasCameraPnpDevice)
    {
        // По умолчанию жёсткое PnP-отключение выключено на всех моделях, чтобы нажатие Fn+F8
        // не приводило к зависанию или вылету программ, уже использующих камеру.
        // Пользователь может включить его вручную галочкой во вкладке «Хоткеи».
        _ = hasSonixMft;
        _ = hasMultipinMft;
        _ = hasWindowsStudioEffects;
        _ = hasCameraPnpDevice;
        return false;
    }

    internal static bool ShouldUseHardPnpDisable()
    {
        if (HardwareSettings.CameraHardPnpDisable is { } explicitChoice)
            return explicitChoice;

        return ResolveDefaultHardPnpDisable(
            HasSonixCameraMftDriver(),
            HasMultipinCameraMftDriver(),
            HasWindowsStudioEffectsActive(),
            TryGetCameraPnpDisabledState().HasValue);
    }

    /// <summary>
    /// Проверяет, действительно ли установлен драйвер HONOR Camera MFT (SonixDeviceMFT / multipinmft)
    /// либо ветка ASvidDMFT содержит значения драйвера (а не только созданный нами ключ).
    /// </summary>
    internal static bool HasHonorCameraMftDriver()
    {
        try
        {
            string sysDir = Environment.SystemDirectory;
            if (File.Exists(Path.Combine(sysDir, "SonixDeviceMFT.dll"))
                || File.Exists(Path.Combine(sysDir, "multipinmft.dll")))
                return true;

            using var root = Registry.LocalMachine.OpenSubKey(RootAsVidPath);
            if (root is not null)
            {
                if (root.ValueCount > 0)
                    return true;
                foreach (string subName in root.GetSubKeyNames())
                {
                    if (!string.Equals(subName, "Settings", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            using var settings = Registry.LocalMachine.OpenSubKey(SettingsPath);
            if (settings is not null)
            {
                foreach (string valName in settings.GetValueNames())
                {
                    if (!string.Equals(valName, CameraStatusValue, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    internal static bool ParseWindowsPrivacyDenied(object? rawValue)
        => string.Equals(rawValue as string, "Deny", StringComparison.OrdinalIgnoreCase);

    internal static bool IsWindowsPrivacyCameraDenied()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsWebcamConsentPath);
            if (ParseWindowsPrivacyDenied(key?.GetValue("Value")))
                return true;

            using var nonPkg = Registry.CurrentUser.OpenSubKey(WindowsWebcamNonPackagedPath);
            return ParseWindowsPrivacyDenied(nonPkg?.GetValue("Value"));
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read Windows camera privacy switch", exception);
            return false;
        }
    }

    internal static bool TrySetWindowsPrivacyCameraDenied(bool denied)
    {
        try
        {
            string targetVal = denied ? "Deny" : "Allow";
            using (var key = Registry.CurrentUser.CreateSubKey(WindowsWebcamConsentPath, true))
                key?.SetValue("Value", targetVal, RegistryValueKind.String);
            using (var nonPkg = Registry.CurrentUser.CreateSubKey(WindowsWebcamNonPackagedPath, true))
                nonPkg?.SetValue("Value", targetVal, RegistryValueKind.String);
            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not write Windows camera privacy switch", exception);
            return false;
        }
    }

    private static readonly Guid DevClassCameraGuid = new("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
    private const uint DigcfPresent = 0x00000002;
    private const uint DifPropertyChange = 0x00000012;
    private const uint DicsEnable = 0x00000001;
    private const uint DicsDisable = 0x00000002;
    private const uint DicsFlagGlobal = 0x00000001;
    private const uint SpdrpFriendlyName = 0x0000000C;
    private const uint SpdrpDeviceDesc = 0x00000000;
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
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        StringBuilder? deviceInstanceId,
        uint deviceInstanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParamsW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        ref SpPropChangeParams classInstallParams,
        uint classInstallParamsSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(
        uint installFunction,
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(
        out uint status,
        out uint problemNumber,
        uint devInst,
        uint flags);

    internal static bool IsIrBiometricCameraName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return name.Contains("IR Camera", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Infrared", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Windows Hello", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(" IR", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadDevicePropertyString(IntPtr hDevInfo, ref SpDevInfoData devInfo, uint property)
    {
        var buf = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devInfo, property, out _, buf, (uint)buf.Length, out uint req)
            || req < 2)
            return string.Empty;
        int len = (int)Math.Min(req, (uint)buf.Length);
        return Encoding.Unicode.GetString(buf, 0, len).TrimEnd('\0').Trim();
    }

    private static string ReadDeviceInstanceId(IntPtr hDevInfo, ref SpDevInfoData devInfo)
    {
        var sb = new StringBuilder(256);
        return SetupDiGetDeviceInstanceIdW(hDevInfo, ref devInfo, sb, (uint)sb.Capacity, out _)
            ? sb.ToString()
            : string.Empty;
    }

    private sealed record CameraPnpEntry(uint Index, uint DevInst, string Name, string InstanceId, bool IsDisabled, bool IsIr);

    private static List<CameraPnpEntry> EnumerateCameraDevices(out IntPtr hDevInfo)
    {
        var list = new List<CameraPnpEntry>();
        Guid guid = DevClassCameraGuid;
        hDevInfo = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, DigcfPresent);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
        {
            hDevInfo = IntPtr.Zero;
            return list;
        }

        for (uint i = 0; i < 32; i++)
        {
            var dev = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
            if (!SetupDiEnumDeviceInfo(hDevInfo, i, ref dev))
                break;

            string name = ReadDevicePropertyString(hDevInfo, ref dev, SpdrpFriendlyName);
            if (string.IsNullOrWhiteSpace(name))
                name = ReadDevicePropertyString(hDevInfo, ref dev, SpdrpDeviceDesc);
            string instId = ReadDeviceInstanceId(hDevInfo, ref dev);

            bool disabled = CM_Get_DevNode_Status(out uint st, out uint prob, dev.DevInst, 0) == 0
                && (st & DnHasProblem) != 0
                && prob == CmProbDisabled;

            list.Add(new CameraPnpEntry(i, dev.DevInst, name, instId, disabled, IsIrBiometricCameraName(name)));
        }

        // Если есть обычная RGB-камера, не трогаем ИК-камеру Windows Hello.
        bool hasRgb = list.Any(e => !e.IsIr);
        if (hasRgb)
            list.RemoveAll(e => e.IsIr);

        return list;
    }

    /// <summary>
    /// Пассивно читает реальное состояние PnP-устройства камеры (Class=Camera).
    /// Возвращает null, если в системе нет камеры данного класса.
    /// </summary>
    internal static bool? TryGetCameraPnpDisabledState()
    {
        IntPtr hDevInfo = IntPtr.Zero;
        try
        {
            var cams = EnumerateCameraDevices(out hDevInfo);
            if (cams.Count == 0)
                return null;
            return cams.All(c => c.IsDisabled);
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

    /// <summary>
    /// Аппаратно отключает или включает PnP-устройство камеры через нативный SetupAPI (DIF_PROPERTYCHANGE).
    /// Требует прав администратора (выполняется через привилегированную задачу без UAC).
    /// Гарантированно перекрывает видеопоток в Telegram, браузерах, «Камере» и Windows Studio Effects.
    /// </summary>
    internal static bool SetCameraPnpDisabled(bool disable)
    {
        IntPtr hDevInfo = IntPtr.Zero;
        try
        {
            var cams = EnumerateCameraDevices(out hDevInfo);
            if (cams.Count == 0)
                return false;

            bool allOk = true;
            foreach (var cam in cams)
            {
                if (cam.IsDisabled == disable)
                    continue;

                var dev = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(hDevInfo, cam.Index, ref dev))
                {
                    allOk = false;
                    continue;
                }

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
                {
                    int err = Marshal.GetLastWin32Error();
                    AppLog.Error($"Camera PnP {(disable ? "disable" : "enable")} failed for '{cam.Name}' ({cam.InstanceId}): Win32={err}");
                    allOk = false;
                }
                else
                {
                    AppLog.Info($"Camera PnP {(disable ? "disabled" : "enabled")}: {cam.Name} ({cam.InstanceId})");
                }
            }
            return allOk;
        }
        catch (Exception ex)
        {
            AppLog.Error($"SetCameraPnpDisabled({disable}) failed", ex);
            return false;
        }
        finally
        {
            if (hDevInfo != IntPtr.Zero)
                _ = SetupDiDestroyDeviceInfoList(hDevInfo);
        }
    }

    internal static int? ReadHonorCameraStatusRaw()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SettingsPath);
            return key?.GetValue(CameraStatusValue) as int?;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read the camera switch", exception);
            return null;
        }
    }

    internal static bool ResolveCameraOffState(bool? pnpDisabled, bool hasHonorMft, int? honorCameraStatus, bool windowsPrivacyDenied)
    {
        if (pnpDisabled.HasValue)
            return pnpDisabled.Value;
        return hasHonorMft
            ? (honorCameraStatus == 0 || windowsPrivacyDenied)
            : windowsPrivacyDenied;
    }

    /// <summary>
    /// true - камера сейчас выключена (при жёстком режиме — по PnP-состоянию устройства камеры;
    /// при мягком режиме — по флагу HONOR CameraStatus или приватности Windows).
    /// </summary>
    internal static bool IsCameraOff()
    {
        bool useHardPnp = ShouldUseHardPnpDisable();
        bool? pnpDisabled = useHardPnp ? TryGetCameraPnpDisabledState() : null;
        bool hasMft = HasHonorCameraMftDriver();
        bool privacyDenied = pnpDisabled.HasValue ? false : IsWindowsPrivacyCameraDenied();
        int? rawStatus = (!pnpDisabled.HasValue && hasMft) ? ReadHonorCameraStatusRaw() : null;
        return ResolveCameraOffState(pnpDisabled, hasMft, rawStatus, privacyDenied);
    }

    /// <summary>
    /// true - право записи уже выдано (или используется HKCU Windows Privacy) и значение пишется прямо отсюда.
    /// </summary>
    internal static bool IsWriteAllowed()
    {
        if (ShouldUseHardPnpDisable() && TryGetCameraPnpDisabledState().HasValue)
            return ExtendedTools.IsAdmin();

        if (!HasHonorCameraMftDriver())
            return true;

        using var key = OpenForWrite();
        return key is not null;
    }

    /// <summary>
    /// Прямая запись из текущего процесса: в жёстком PnP-режиме требует прав администратора (иначе уходит
    /// в фоновую задачу); в мягком режиме пишет CameraStatus напрямую после однократной выдачи прав.
    /// </summary>
    internal static bool TrySetCameraOff(bool off)
    {
        bool recoveryPnpEnable = !off && TryGetCameraPnpDisabledState() == true;
        if ((ShouldUseHardPnpDisable() && TryGetCameraPnpDisabledState().HasValue) || recoveryPnpEnable)
        {
            if (!ExtendedTools.IsAdmin())
                return false;
            SetCameraOff(off);
            return true;
        }

        if (!HasHonorCameraMftDriver())
            return TrySetWindowsPrivacyCameraDenied(off);

        using var key = OpenForWrite();
        if (key is null)
            return false;

        try
        {
            key.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not write the camera switch", exception);
            return false;
        }
    }

    private static RegistryKey? OpenForWrite()
    {
        try
        {
            // Права выданы точечно, на два действия со значениями: открытие
            // ветки целиком на запись просило бы ещё и создание подразделов
            // и упиралось бы в отказ.
            return Registry.LocalMachine.OpenSubKey(
                SettingsPath,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.QueryValues | RegistryRights.SetValue);
        }
        catch (Exception)
        {
            // Отказ в доступе здесь штатный: ветка открыта на запись только
            // администраторам, пока право не выдано.
            return null;
        }
    }

    // Выполняется в привилегированном экземпляре приложения:
    // при активном жёстком PnP-режиме отключает устройство камеры (и синхронизирует CameraStatus);
    // при мягком режиме меняет только HONOR CameraStatus.
    internal static void SetCameraOff(bool off)
    {
        bool hardPnp = ShouldUseHardPnpDisable();
        bool pnpOk = (hardPnp || (!off && TryGetCameraPnpDisabledState() == true)) && SetCameraPnpDisabled(off);
        if (HasHonorCameraMftDriver())
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(SettingsPath, true);
                key?.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not write HONOR CameraStatus", ex);
                if (!pnpOk)
                    throw;
            }
        }
        else if (!pnpOk)
        {
            throw new InvalidOperationException(L.T(
                "Не удалось переключить устройство камеры.",
                "Could not toggle the camera device.",
                "无法切换摄像头设备。"));
        }
    }

    // Выполняется в привилегированном экземпляре при синхронизации с работающим HONOR OSD
    // (не трогает CameraStatus, чтобы не конфликтовать с OSD).
    internal static bool SetCameraPnpOnly(bool off) => SetCameraPnpDisabled(off);

    // Выполняется в привилегированном экземпляре приложения.
    internal static void GrantAccess()
    {
        var sid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException(L.T("Не удалось определить SID пользователя.", "Could not determine user SID.", "无法获取当前用户 SID。"));

        // Ветку заводит установщик драйвера камеры, но на свежей системе её
        // может ещё не быть: сначала создаём, потом выдаём права.
        Registry.LocalMachine.CreateSubKey(SettingsPath, true)?.Dispose();

        // Смена списка доступа требует отдельного права, в обычное открытие
        // на запись оно не входит.
        using var key = Registry.LocalMachine.OpenSubKey(
            SettingsPath,
            RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.ReadPermissions | RegistryRights.ChangePermissions)
            ?? throw new InvalidOperationException(L.T("Не удалось открыть ветку выключателя камеры.", "Could not open the camera switch registry key.", "无法打开摄像头开关注册表项。"));

        // Права выдаются точечно - на чтение и запись значений этой ветки:
        // остальное её содержимое настраивает драйвер камеры.
        var security = key.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new RegistryAccessRule(
            sid,
            RegistryRights.QueryValues | RegistryRights.SetValue,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Allow));
        key.SetAccessControl(security);
    }
}
