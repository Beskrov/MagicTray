using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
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
    private const string HonorSettingsPath = @"SOFTWARE\HONOR\ASvidDMFT\Settings";
    private const string RootAsVidHonorPath = @"SOFTWARE\HONOR\ASvidDMFT";
    private const string HuaweiSettingsPath = @"SOFTWARE\Huawei\ASvidDMFT\Settings";
    private const string RootAsVidHuaweiPath = @"SOFTWARE\Huawei\ASvidDMFT";
    private const string CameraStatusValue = "CameraStatus";
    private const string BiosRegistryPath = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string BiosProductNameValue = "SystemProductName";
    private const string WindowsWebcamConsentPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
    private const string WindowsWebcamNonPackagedPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged";
    private const string MultipinMftClsid = "{0E313280-3169-4F41-A329-9E854169634F}";
    internal const string PlatformDmftClsid = "{3D096DDE-8971-4AD5-98F9-C74F56492630}";
    private const string BackupMftChainValueName = "MagicTrayOrigMftChain";
    private const string CameraDeviceClassesPath = @"SYSTEM\CurrentControlSet\Control\DeviceClasses\{e5323777-f976-4f5b-9b55-b94699c46e44}";

    internal enum CameraMuteMode
    {
        HardPnp,
        HonorAsVidMft,
        HuaweiAsVidMft,
        WindowsPrivacy
    }

    internal static bool UsesWindowsPrivacyFallback => GetActiveCameraMuteMode() == CameraMuteMode.WindowsPrivacy;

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

    private static IReadOnlyList<string>? _cachedDiscoveredModels;
    private static string? _cachedRealSmbiosProduct;
    private static bool _realSmbiosProbed;
    private static MultipinChainDiagnostics? _cachedMultipinChainDiag;
    private static long _cachedMultipinChainTick;

    internal sealed record MultipinChainDiagnostics(
        bool? IsBound,
        bool IsShadowedByChain,
        bool HasBackupChain,
        IReadOnlyList<string> ActiveChainClsids);

    internal sealed record CameraBiosSpoofDiagnostics(
        bool HasMultipinMft,
        bool HasSonixMft,
        bool StudioEffectsActive,
        string CurrentBiosProductName,
        string? RealSmbiosProductName,
        bool CurrentBiosSupportedByMultipin,
        IReadOnlyList<string> AvailableModels,
        string? RecommendedModel,
        bool AutoCheckRecommendsEnable);

    internal static IReadOnlyList<string> DiscoverMultipinAllowlistedModels()
    {
        if (_cachedDiscoveredModels is not null)
            return _cachedDiscoveredModels;

        var result = new List<string>();
        try
        {
            string dllPath = Path.Combine(Environment.SystemDirectory, "multipinmft.dll");
            if (File.Exists(dllPath))
            {
                byte[] bytes = File.ReadAllBytes(dllPath);
                byte[] anchor = Encoding.Unicode.GetBytes("Sample_CameraExtensionMft");
                int idx = bytes.AsSpan().IndexOf(anchor);
                if (idx >= 0)
                {
                    int start = idx + anchor.Length;
                    int len = Math.Min(2048, bytes.Length - start);
                    string window = Encoding.Unicode.GetString(bytes, start, len);
                    foreach (Match m in Regex.Matches(window, @"\b[A-Z]{2,5}-[A-Z0-9\-]{2,12}\b"))
                    {
                        if (!result.Contains(m.Value, StringComparer.OrdinalIgnoreCase))
                            result.Add(m.Value);
                    }
                }
            }
        }
        catch
        {
        }

        foreach (string baseline in MultipinAllowlistedModels)
        {
            if (!result.Contains(baseline, StringComparer.OrdinalIgnoreCase))
                result.Add(baseline);
        }

        _cachedDiscoveredModels = result;
        return result;
    }

    internal static bool IsMultipinModelAllowlisted(string? systemProductName)
        => IsMultipinModelAllowlisted(systemProductName, DiscoverMultipinAllowlistedModels());

    internal static bool IsMultipinModelAllowlisted(string? systemProductName, IReadOnlyList<string> availableModels)
    {
        if (string.IsNullOrWhiteSpace(systemProductName))
            return false;
        string trimmed = systemProductName.Trim();
        foreach (string model in availableModels)
        {
            if (string.Equals(trimmed, model, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string? ResolveRecommendedMultipinModel(string? realSmbiosModel, IReadOnlyList<string> availableModels)
    {
        if (string.IsNullOrWhiteSpace(realSmbiosModel) || availableModels.Count == 0)
            return null;

        string trimmed = realSmbiosModel.Trim();
        foreach (string candidate in availableModels)
        {
            if (string.Equals(trimmed, candidate, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        int dash = trimmed.IndexOf('-');
        string familyPrefix = dash > 0 ? trimmed[..(dash + 1)] : trimmed[..Math.Min(3, trimmed.Length)] + "-";

        // Если после дефиса есть уточняющая буква (например BRN-F... vs BRN-G...), сначала ищем более точное совпадение.
        if (dash > 0 && dash + 1 < trimmed.Length)
        {
            string extendedPrefix = trimmed[..(dash + 2)];
            var exactSub = availableModels.FirstOrDefault(m =>
                m.StartsWith(extendedPrefix, StringComparison.OrdinalIgnoreCase));
            if (exactSub is not null)
                return exactSub;
        }

        var familyMatch = availableModels.FirstOrDefault(m =>
            m.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase));
        if (familyMatch is not null)
            return familyMatch;

        // Пример: DRA72 -> DRA-XX.
        if (trimmed.Length >= 3)
        {
            string head3 = trimmed[..3] + "-";
            return availableModels.FirstOrDefault(m => m.StartsWith(head3, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    internal static string ReadCurrentBiosProductName()
    {
        try
        {
            return (Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\" + BiosRegistryPath,
                BiosProductNameValue,
                string.Empty)) ?? string.Empty).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static string? ReadRealSmbiosProductName()
    {
        if (_realSmbiosProbed)
            return _cachedRealSmbiosProduct;

        string? found = null;
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT SystemProductName FROM MS_SystemInformation"));
            using var results = searcher.Get();
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (found is not null) continue;
                    string? v = Convert.ToString(item["SystemProductName"])?.Trim();
                    if (!string.IsNullOrWhiteSpace(v)
                        && !v.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
                        && !v.Equals("Default string", StringComparison.OrdinalIgnoreCase))
                    {
                        found = v;
                    }
                }
            }
        }
        catch
        {
        }

        if (string.IsNullOrWhiteSpace(found))
        {
            try
            {
                using var cs = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
                using var results = cs.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        if (found is not null) continue;
                        string? v = Convert.ToString(item["Model"])?.Trim();
                        if (!string.IsNullOrWhiteSpace(v)
                            && !v.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
                            && !v.Equals("Default string", StringComparison.OrdinalIgnoreCase))
                        {
                            found = v;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        _cachedRealSmbiosProduct = found;
        _realSmbiosProbed = true;
        return found;
    }

    private static CameraBiosSpoofDiagnostics? _cachedCameraSpoofDiag;
    private static long _cachedCameraSpoofDiagTick;

    internal static CameraBiosSpoofDiagnostics ProbeCameraBiosSpoofDiagnostics(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedCameraSpoofDiag is not null && Environment.TickCount64 - _cachedCameraSpoofDiagTick < 15_000)
            return _cachedCameraSpoofDiag;
        bool hasMultipin = HasMultipinCameraMftDriver();
        bool hasSonix = HasSonixCameraMftDriver();
        bool studio = HasWindowsStudioEffectsActive();
        IReadOnlyList<string> models = DiscoverMultipinAllowlistedModels();
        string currentBios = ReadCurrentBiosProductName();
        string? realSmbios = ReadRealSmbiosProductName();
        bool currentOk = IsMultipinModelAllowlisted(currentBios, models);
        string? recommended = ResolveRecommendedMultipinModel(realSmbios, models);
        bool recommendEnable = hasMultipin && !currentOk;
        var result = new CameraBiosSpoofDiagnostics(
            hasMultipin,
            hasSonix,
            studio,
            currentBios,
            realSmbios,
            currentOk,
            models,
            recommended,
            recommendEnable);
        _cachedCameraSpoofDiag = result;
        _cachedCameraSpoofDiagTick = Environment.TickCount64;
        return result;
    }

    internal static bool ShouldUseCameraBiosSpoof()
        => !SafeModeService.IsSafeMode
           && HardwareSettings.ExperimentalCameraBiosSpoofEnabled
           && !ShouldUseHardPnpDisable()
           && HasMultipinCameraMftDriver();

    internal static string? ResolveTargetBiosSpoofModel()
    {
        string? explicitModel = HardwareSettings.ExperimentalCameraBiosTargetModel?.Trim();
        if (!string.IsNullOrWhiteSpace(explicitModel)
            && !string.Equals(explicitModel, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            return explicitModel;
        }

        var models = DiscoverMultipinAllowlistedModels();
        return ResolveRecommendedMultipinModel(ReadRealSmbiosProductName(), models);
    }

    internal static string DescribeCameraDiagnosticStatus(
        bool hasSonixMft,
        bool hasMultipinMft,
        bool studioEffectsActive,
        bool hardPnpEnabled,
        string? systemProductName,
        bool hasAsvidMft = false,
        CameraMuteMode? resolvedMode = null,
        bool biosSpoofActive = false,
        string? biosSpoofTarget = null,
        bool multipinChainShadowed = false)
    {
        string driver = hasSonixMft && hasMultipinMft ? "Sonix+Multipin"
            : hasMultipinMft ? "multipinmft"
            : hasSonixMft ? "SonixDeviceMFT"
            : hasAsvidMft ? "ASvidDMFT"
            : "WindowsPrivacy";

        string modeNote = resolvedMode.HasValue ? $", Mode={resolvedMode.Value}" : "";
        string chainNote = hasMultipinMft && multipinChainShadowed ? ", MultipinChainShadowed=True" : "";
        string modelNote = "";
        if (hasMultipinMft)
        {
            bool match = IsMultipinModelAllowlisted(systemProductName);
            string modelText = string.IsNullOrWhiteSpace(systemProductName) ? "?" : systemProductName.Trim();
            if (match)
            {
                modelNote = $", MultipinModelOk=True ({modelText})";
            }
            else if (biosSpoofActive && !string.IsNullOrWhiteSpace(biosSpoofTarget))
            {
                modelNote = $", MultipinModelOk=False ({modelText}; soft MFT via {biosSpoofTarget})";
            }
            else if (resolvedMode == CameraMuteMode.WindowsPrivacy)
            {
                modelNote = $", MultipinModelOk=False ({modelText}; WindowsPrivacy soft fallback)";
            }
            else
            {
                modelNote = $", MultipinModelOk=False ({modelText}; soft mute skipped by driver)";
            }
        }

        return $"Driver={driver}{modeNote}, StudioEffects={studioEffectsActive}, HardPnp={hardPnpEnabled}{chainNote}{modelNote}";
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

        bool hasSonix = HasSonixCameraMftDriver();
        bool hasMultipin = HasMultipinCameraMftDriver();
        bool hasAsvid = HasAsvidCameraMftDriver() || HasHuaweiAsVidRegistryDriver() || HasHonorAsVidRegistryDriver();
        bool hardPnp = ShouldUseHardPnpDisable();
        var mode = GetActiveCameraMuteMode();
        bool biosSpoof = ShouldUseCameraBiosSpoof();
        string? spoofTarget = biosSpoof ? ResolveTargetBiosSpoofModel() : null;
        bool chainShadowed = hasMultipin && ProbeMultipinChainDiagnostics().IsShadowedByChain;

        return DescribeCameraDiagnosticStatus(
            hasSonix,
            hasMultipin,
            HasWindowsStudioEffectsActive(),
            hardPnp,
            productName,
            hasAsvid,
            mode,
            biosSpoof,
            spoofTarget,
            chainShadowed);
    }

    internal static void InvalidateMultipinProbeCache()
    {
        _cachedMultipinChainDiag = null;
        _cachedMultipinChainTick = 0;
        _cachedCameraSpoofDiag = null;
        _cachedCameraSpoofDiagTick = 0;
    }

    private static List<string> ParseRegMultiString(object? raw)
    {
        var items = new List<string>();
        if (raw is string[] arr)
        {
            foreach (var s in arr)
            {
                string trimmed = s?.Trim() ?? string.Empty;
                if (trimmed.Length > 0)
                    items.Add(trimmed);
            }
        }
        else if (raw is string single && !string.IsNullOrWhiteSpace(single))
        {
            foreach (var part in single.Split(['\0', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 0)
                    items.Add(part);
            }
        }
        return items;
    }

    /// <summary>
    /// Проверяет, активен ли multipinmft.dll на интерфейсе камеры в DeviceClasses.
    /// Учитывает правило Windows FrameServer: непустой список CameraDeviceMftCLSIDChain
    /// полностью перекрывает одиночный параметр CameraDeviceMftClsid.
    /// </summary>
    internal static MultipinChainDiagnostics ProbeMultipinChainDiagnostics(bool forceRefresh = false)
    {
        if (!forceRefresh
            && _cachedMultipinChainDiag is not null
            && Environment.TickCount64 - _cachedMultipinChainTick < 15_000)
        {
            return _cachedMultipinChainDiag;
        }

        bool hasMultipinFile = HasMultipinCameraMftDriver();
        MultipinChainDiagnostics result;
        try
        {
            using var devClasses = Registry.LocalMachine.OpenSubKey(CameraDeviceClassesPath);
            if (devClasses is null)
            {
                result = new MultipinChainDiagnostics(null, false, false, []);
            }
            else
            {
                bool anyCameraParam = false;
                bool anyBound = false;
                bool anyShadowed = false;
                bool anyBackup = false;
                List<string>? firstChain = null;

                foreach (var iface in devClasses.GetSubKeyNames())
                {
                    try
                    {
                        using var dp = devClasses.OpenSubKey($@"{iface}\#GLOBAL\Device Parameters");
                        if (dp is null)
                            continue;

                        anyCameraParam = true;
                        var chain = ParseRegMultiString(dp.GetValue("CameraDeviceMftCLSIDChain"));
                        if (firstChain is null && chain.Count > 0)
                            firstChain = chain;

                        if (dp.GetValue(BackupMftChainValueName) is not null)
                            anyBackup = true;

                        string singleClsid = (dp.GetValue("CameraDeviceMftClsid") as string)?.Trim() ?? string.Empty;
                        bool singleMatches = string.Equals(singleClsid, MultipinMftClsid, StringComparison.OrdinalIgnoreCase);

                        if (chain.Count > 0)
                        {
                            if (chain.Any(c => string.Equals(c, MultipinMftClsid, StringComparison.OrdinalIgnoreCase)))
                                anyBound = true;
                            else if (singleMatches || hasMultipinFile)
                                anyShadowed = true;
                        }
                        else if (singleMatches)
                        {
                            anyBound = true;
                        }
                    }
                    catch { }
                }

                bool? isBound = anyCameraParam ? anyBound : null;
                bool isShadowed = !anyBound && anyShadowed;
                result = new MultipinChainDiagnostics(
                    isBound,
                    isShadowed,
                    anyBackup,
                    firstChain is not null ? firstChain : []);
            }
        }
        catch
        {
            result = new MultipinChainDiagnostics(null, false, false, []);
        }

        _cachedMultipinChainDiag = result;
        _cachedMultipinChainTick = Environment.TickCount64;
        return result;
    }

    internal static bool? IsMultipinBoundToCameraInterface()
        => ProbeMultipinChainDiagnostics().IsBound;

    internal static string[] BuildMultipinBoundChain(IReadOnlyList<string>? existingChain)
    {
        if (existingChain is not null
            && existingChain.Any(c => string.Equals(c?.Trim(), MultipinMftClsid, StringComparison.OrdinalIgnoreCase)))
        {
            return existingChain.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToArray();
        }

        if (existingChain is not null
            && existingChain.Any(c => string.Equals(c?.Trim(), PlatformDmftClsid, StringComparison.OrdinalIgnoreCase)))
        {
            return [PlatformDmftClsid, MultipinMftClsid];
        }

        return [MultipinMftClsid];
    }

    internal static bool TryApplyMultipinMftChainFix(bool enable)
    {
        try
        {
            if (enable && !HasMultipinCameraMftDriver())
                return false;

            using var devClasses = Registry.LocalMachine.OpenSubKey(CameraDeviceClassesPath);
            if (devClasses is null)
                return !enable;

            bool anyBoundOrUpdated = false;
            foreach (var iface in devClasses.GetSubKeyNames())
            {
                using var dpRead = devClasses.OpenSubKey($@"{iface}\#GLOBAL\Device Parameters");
                if (dpRead is null)
                    continue;

                if (enable)
                {
                    var chain = ParseRegMultiString(dpRead.GetValue("CameraDeviceMftCLSIDChain"));
                    string singleClsid = (dpRead.GetValue("CameraDeviceMftClsid") as string)?.Trim() ?? string.Empty;

                    if (chain.Count > 0)
                    {
                        if (chain.Any(c => string.Equals(c, MultipinMftClsid, StringComparison.OrdinalIgnoreCase)))
                        {
                            anyBoundOrUpdated = true;
                            continue;
                        }

                        using var dpWrite = devClasses.OpenSubKey($@"{iface}\#GLOBAL\Device Parameters", writable: true);
                        if (dpWrite is null)
                            return false;

                        if (dpWrite.GetValue(BackupMftChainValueName) is null)
                            dpWrite.SetValue(BackupMftChainValueName, chain.ToArray(), RegistryValueKind.MultiString);

                        var nextChain = BuildMultipinBoundChain(chain);
                        dpWrite.SetValue("CameraDeviceMftCLSIDChain", nextChain, RegistryValueKind.MultiString);
                        AppLog.Info($"Camera MFT chain bound to multipinmft on '{iface}': [{string.Join(", ", chain)}] -> [{string.Join(", ", nextChain)}]");
                        anyBoundOrUpdated = true;
                    }
                    else if (string.Equals(singleClsid, MultipinMftClsid, StringComparison.OrdinalIgnoreCase))
                    {
                        anyBoundOrUpdated = true;
                    }
                }
                else
                {
                    object? rawBackup = dpRead.GetValue(BackupMftChainValueName);
                    if (rawBackup is null)
                        continue;

                    using var dpWrite = devClasses.OpenSubKey($@"{iface}\#GLOBAL\Device Parameters", writable: true);
                    if (dpWrite is null)
                        return false;

                    var backupChain = ParseRegMultiString(rawBackup);
                    if (backupChain.Count > 0)
                        dpWrite.SetValue("CameraDeviceMftCLSIDChain", backupChain.ToArray(), RegistryValueKind.MultiString);
                    else
                        dpWrite.DeleteValue("CameraDeviceMftCLSIDChain", throwOnMissingValue: false);

                    dpWrite.DeleteValue(BackupMftChainValueName, throwOnMissingValue: false);
                    AppLog.Info($"Camera MFT chain restored on '{iface}': [{string.Join(", ", backupChain)}]");
                }
            }

            InvalidateMultipinProbeCache();
            return enable ? anyBoundOrUpdated : true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLog.Error($"TryApplyMultipinMftChainFix({enable}) failed", ex);
            return false;
        }
    }

    internal static bool TryApplyMultipinMftChainCommand(string? mode)
    {
        string normalized = mode?.Trim() ?? string.Empty;
        if (normalized.Equals("bind", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("true", StringComparison.OrdinalIgnoreCase)
            || normalized == "1")
        {
            return TryApplyMultipinMftChainFix(true);
        }

        if (normalized.Equals("restore", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("false", StringComparison.OrdinalIgnoreCase)
            || normalized == "0")
        {
            return TryApplyMultipinMftChainFix(false);
        }

        return false;
    }

    internal static bool CanDriverMftSoftMuteWork(
        bool hasSonixMft,
        bool hasAsvidMft,
        bool hasHuaweiAsVidKey,
        bool hasHonorAsVidKey,
        bool hasMultipinMft,
        bool? multipinBoundToCamera,
        bool multipinModelAllowlisted,
        bool biosSpoofActiveWithAllowlistedTarget)
    {
        if (hasSonixMft || hasHuaweiAsVidKey)
            return true;

        if (hasMultipinMft)
        {
            if (multipinBoundToCamera == false)
                return false;
            return multipinModelAllowlisted || biosSpoofActiveWithAllowlistedTarget;
        }

        return hasAsvidMft || hasHonorAsVidKey;
    }

    internal static bool IsDriverMftSoftMuteActive()
    {
        bool hasSonix = HasSonixCameraMftDriver();
        bool hasAsvid = HasAsvidCameraMftDriver();
        bool hasHuaweiKey = HasHuaweiAsVidRegistryDriver();
        bool hasHonorKey = HasHonorAsVidRegistryDriver();
        bool hasMultipin = HasMultipinCameraMftDriver();

        bool? bound = hasMultipin ? IsMultipinBoundToCameraInterface() : null;
        bool modelOk = !hasMultipin || IsMultipinModelAllowlisted(ReadCurrentBiosProductName());
        string? spoofTarget = ShouldUseCameraBiosSpoof() ? ResolveTargetBiosSpoofModel() : null;
        bool spoofOk = !string.IsNullOrWhiteSpace(spoofTarget) && IsMultipinModelAllowlisted(spoofTarget);

        return CanDriverMftSoftMuteWork(
            hasSonix,
            hasAsvid,
            hasHuaweiKey,
            hasHonorKey,
            hasMultipin,
            bound,
            modelOk,
            spoofOk);
    }

    internal static bool ShouldSyncWindowsPrivacyWithOsd()
        => !ShouldUseHardPnpDisable()
           && !ShouldUseCameraBiosSpoof()
           && HasMultipinCameraMftDriver()
           && !IsDriverMftSoftMuteActive();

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

    internal static bool HasAsvidCameraMftDriver()
    {
        try
        {
            return File.Exists(Path.Combine(Environment.SystemDirectory, "ASvidDMFT.dll"));
        }
        catch { return false; }
    }

    private static bool HasAnyKnownMftDll()
        => HasSonixCameraMftDriver() || HasMultipinCameraMftDriver() || HasAsvidCameraMftDriver();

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

    private static bool HasRegistryAsVidDriverKey(string rootPath, string settingsPath, bool countCameraStatusValueAsPresent)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(rootPath);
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

            using var settings = Registry.LocalMachine.OpenSubKey(settingsPath);
            if (settings is not null)
            {
                foreach (string valName in settings.GetValueNames())
                {
                    if (countCameraStatusValueAsPresent
                        || !string.Equals(valName, CameraStatusValue, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }

    internal static bool HasHonorAsVidRegistryDriver()
        => HasRegistryAsVidDriverKey(RootAsVidHonorPath, HonorSettingsPath, countCameraStatusValueAsPresent: false);

    internal static bool HasHuaweiAsVidRegistryDriver()
        => HasRegistryAsVidDriverKey(RootAsVidHuaweiPath, HuaweiSettingsPath, countCameraStatusValueAsPresent: true);

    internal static IReadOnlyList<string> ResolveActiveAsVidSettingsPaths(
        LaptopVendor vendor,
        bool hasHonorAsVidKey,
        bool hasHuaweiAsVidKey,
        bool hasMftDll)
    {
        var paths = new List<string>(2);
        if (vendor == LaptopVendor.Huawei)
        {
            if (hasHuaweiAsVidKey || hasMftDll)
                paths.Add(HuaweiSettingsPath);
            if (hasHonorAsVidKey)
                paths.Add(HonorSettingsPath);
        }
        else if (vendor == LaptopVendor.Honor)
        {
            if (hasHonorAsVidKey || hasMftDll)
                paths.Add(HonorSettingsPath);
            if (hasHuaweiAsVidKey)
                paths.Add(HuaweiSettingsPath);
        }
        else
        {
            if (hasHonorAsVidKey)
                paths.Add(HonorSettingsPath);
            if (hasHuaweiAsVidKey)
                paths.Add(HuaweiSettingsPath);
            if (paths.Count == 0 && hasMftDll)
                paths.Add(HonorSettingsPath);
        }
        return paths;
    }

    internal static IReadOnlyList<string> ResolveActiveAsVidSettingsPaths()
        => ResolveActiveAsVidSettingsPaths(
            HardwareCapabilities.Current.Vendor,
            HasHonorAsVidRegistryDriver(),
            HasHuaweiAsVidRegistryDriver(),
            HasAnyKnownMftDll());

    internal static CameraMuteMode ResolveCameraMuteMode(
        bool hardPnpEnabled,
        bool hasCameraPnpDevice,
        LaptopVendor vendor,
        bool hasHonorAsVidKey,
        bool hasHuaweiAsVidKey,
        bool hasMftDll,
        bool driverMftSoftMuteWorks = true)
    {
        if (hardPnpEnabled && hasCameraPnpDevice)
            return CameraMuteMode.HardPnp;

        if (!driverMftSoftMuteWorks)
            return CameraMuteMode.WindowsPrivacy;

        var paths = ResolveActiveAsVidSettingsPaths(vendor, hasHonorAsVidKey, hasHuaweiAsVidKey, hasMftDll);
        if (paths.Count == 0)
            return CameraMuteMode.WindowsPrivacy;

        return string.Equals(paths[0], HuaweiSettingsPath, StringComparison.OrdinalIgnoreCase)
            ? CameraMuteMode.HuaweiAsVidMft
            : CameraMuteMode.HonorAsVidMft;
    }

    internal static CameraMuteMode GetActiveCameraMuteMode()
        => ResolveCameraMuteMode(
            ShouldUseHardPnpDisable(),
            TryGetCameraPnpDisabledState().HasValue,
            HardwareCapabilities.Current.Vendor,
            HasHonorAsVidRegistryDriver(),
            HasHuaweiAsVidRegistryDriver(),
            HasAnyKnownMftDll(),
            IsDriverMftSoftMuteActive());

    /// <summary>
    /// Проверяет, действительно ли установлен драйвер HONOR / HUAWEI Camera MFT
    /// (SonixDeviceMFT / multipinmft / ASvidDMFT) либо ветка ASvidDMFT бренда.
    /// На всех прочих ноутбуках автоматически используется системная приватность Windows (ConsentStore) или PnP.
    /// </summary>
    internal static bool HasHonorCameraMftDriver()
        => ResolveActiveAsVidSettingsPaths().Count > 0;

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
            long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();
            using (var key = Registry.CurrentUser.CreateSubKey(WindowsWebcamConsentPath, true))
            {
                key?.SetValue("Value", targetVal, RegistryValueKind.String);
                key?.SetValue("LastSetTime", nowFileTime, RegistryValueKind.QWord);
            }
            using (var nonPkg = Registry.CurrentUser.CreateSubKey(WindowsWebcamNonPackagedPath, true))
            {
                nonPkg?.SetValue("Value", targetVal, RegistryValueKind.String);
                nonPkg?.SetValue("LastSetTime", nowFileTime, RegistryValueKind.QWord);
            }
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
        foreach (string settingsPath in ResolveActiveAsVidSettingsPaths())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(settingsPath);
                if (key?.GetValue(CameraStatusValue) is int val)
                    return val;
            }
            catch (Exception exception)
            {
                AppLog.Error($"Could not read the camera switch ({settingsPath})", exception);
            }
        }
        return null;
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
        bool useDriverMft = !pnpDisabled.HasValue && IsDriverMftSoftMuteActive();
        bool privacyDenied = pnpDisabled.HasValue ? false : IsWindowsPrivacyCameraDenied();
        int? rawStatus = useDriverMft ? ReadHonorCameraStatusRaw() : null;
        return ResolveCameraOffState(pnpDisabled, useDriverMft, rawStatus, privacyDenied);
    }

    /// <summary>
    /// true - право записи уже выдано (или используется HKCU Windows Privacy) и значение пишется прямо отсюда.
    /// </summary>
    internal static bool IsWriteAllowed()
    {
        if (ShouldUseHardPnpDisable() && TryGetCameraPnpDisabledState().HasValue)
            return ExtendedTools.IsAdmin();

        if (!IsDriverMftSoftMuteActive())
            return true;

        var paths = ResolveActiveAsVidSettingsPaths();
        if (paths.Count == 0)
            return true;

        if (ShouldUseCameraBiosSpoof())
        {
            using var biosKey = OpenBiosProductNameForWrite();
            if (biosKey is null)
                return false;
        }

        foreach (string settingsPath in paths)
        {
            using var key = OpenForWrite(settingsPath);
            if (key is null)
                return false;
        }
        return true;
    }

    internal static bool CanWriteBiosProductName()
    {
        using var biosKey = OpenBiosProductNameForWrite();
        return biosKey is not null;
    }

    internal static bool TryWriteCameraStatusOnlyDirect(bool off)
    {
        var paths = ResolveActiveAsVidSettingsPaths();
        if (paths.Count == 0)
            return false;

        var keys = new List<RegistryKey>(paths.Count);
        try
        {
            foreach (string settingsPath in paths)
            {
                var key = OpenForWrite(settingsPath);
                if (key is null)
                    return false;
                keys.Add(key);
            }

            foreach (var key in keys)
                key.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not write CameraStatus during self-test", ex);
            return false;
        }
        finally
        {
            foreach (var key in keys)
                key.Dispose();
        }
    }

    internal static string? ResolveBestMultipinTestTargetModel()
    {
        var available = DiscoverMultipinAllowlistedModels();
        string? configured = ResolveTargetBiosSpoofModel();
        if (!string.IsNullOrWhiteSpace(configured) && IsMultipinModelAllowlisted(configured, available))
            return configured.Trim();

        string? recommended = ResolveRecommendedMultipinModel(ReadRealSmbiosProductName(), available);
        if (!string.IsNullOrWhiteSpace(recommended) && IsMultipinModelAllowlisted(recommended, available))
            return recommended;

        return available.FirstOrDefault();
    }

    internal static bool TryApplyCameraBiosTestModel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string target = value.Trim();
        if (string.Equals(target, "RESTORE", StringComparison.OrdinalIgnoreCase))
            return TryRestoreSavedCameraBiosModel();

        if (!IsMultipinModelAllowlisted(target))
            return false;

        string current = ReadCurrentBiosProductName();
        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
            return true;

        using var biosKey = OpenBiosProductNameForWrite();
        if (biosKey is null)
            return false;

        try
        {
            if (!string.IsNullOrWhiteSpace(current)
                && string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosSavedModel))
            {
                HardwareSettings.ExperimentalCameraBiosSavedModel = current;
            }
            biosKey.SetValue(BiosProductNameValue, target, RegistryValueKind.String);
            AppLog.Info($"Camera soft-mute self-test set temporary BIOS SystemProductName: '{current}' -> '{target}'");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not write temporary BIOS SystemProductName during camera self-test", ex);
            return false;
        }
    }

    private static void TrySyncCameraStatusBestEffort(bool off)
    {
        foreach (string settingsPath in ResolveActiveAsVidSettingsPaths())
        {
            try
            {
                using var key = OpenForWrite(settingsPath);
                key?.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Прямая запись из текущего процесса: в жёстком PnP-режиме требует прав администратора (иначе уходит
    /// в фоновую задачу); на ноутбуках с работающим HONOR/HUAWEI MFT пишет CameraStatus (и при включённой опции — временное имя модели BIOS);
    /// на остальных ноутбуках и моделях, пропускаемых драйвером multipinmft, переключает системный тумблер приватности камеры Windows (HKCU ConsentStore).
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

        if (!IsDriverMftSoftMuteActive())
        {
            bool privacyOk = TrySetWindowsPrivacyCameraDenied(off);
            if (privacyOk)
                TrySyncCameraStatusBestEffort(off);
            return privacyOk;
        }

        var paths = ResolveActiveAsVidSettingsPaths();
        if (paths.Count == 0)
            return TrySetWindowsPrivacyCameraDenied(off);

        var keys = new List<RegistryKey>(paths.Count);
        try
        {
            foreach (string settingsPath in paths)
            {
                var key = OpenForWrite(settingsPath);
                if (key is null)
                    return false;
                keys.Add(key);
            }

            if (ShouldUseCameraBiosSpoof())
            {
                if (!TryPrepareOrRestoreBiosSpoof(off, allowDirectWrite: true))
                    return false;
            }

            foreach (var key in keys)
                key.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);

            if (!off && IsWindowsPrivacyCameraDenied())
                _ = TrySetWindowsPrivacyCameraDenied(false);

            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not write the camera switch", exception);
            return false;
        }
        finally
        {
            foreach (var key in keys)
                key.Dispose();
        }
    }

    private static RegistryKey? OpenBiosProductNameForWrite()
    {
        try
        {
            return Registry.LocalMachine.OpenSubKey(
                BiosRegistryPath,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.QueryValues | RegistryRights.SetValue);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryPrepareOrRestoreBiosSpoof(bool off, bool allowDirectWrite)
    {
        _ = allowDirectWrite;
        if (off)
        {
            string? target = ResolveTargetBiosSpoofModel();
            if (string.IsNullOrWhiteSpace(target))
                return true;

            string current = ReadCurrentBiosProductName();
            if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
                return true;

            using var biosKey = OpenBiosProductNameForWrite();
            if (biosKey is null)
                return false;

            try
            {
                if (!string.IsNullOrWhiteSpace(current)
                    && string.IsNullOrWhiteSpace(HardwareSettings.ExperimentalCameraBiosSavedModel))
                {
                    HardwareSettings.ExperimentalCameraBiosSavedModel = current;
                }
                biosKey.SetValue(BiosProductNameValue, target, RegistryValueKind.String);
                AppLog.Info($"Camera mute temporary BIOS SystemProductName set: '{current}' -> '{target}'");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not write temporary BIOS SystemProductName for camera mute", ex);
                return false;
            }
        }
        else
        {
            return TryRestoreSavedCameraBiosModel();
        }
    }

    internal static bool TryRestoreSavedCameraBiosModel()
    {
        string? saved = HardwareSettings.ExperimentalCameraBiosSavedModel;
        if (string.IsNullOrWhiteSpace(saved))
            return true;

        string current = ReadCurrentBiosProductName();
        if (string.Equals(current, saved, StringComparison.OrdinalIgnoreCase))
        {
            HardwareSettings.ExperimentalCameraBiosSavedModel = null;
            return true;
        }

        // Восстанавливаем только если в BIOS всё ещё стоит временное допустимое имя драйвера.
        if (!IsMultipinModelAllowlisted(current))
        {
            HardwareSettings.ExperimentalCameraBiosSavedModel = null;
            return true;
        }

        using var biosKey = OpenBiosProductNameForWrite();
        if (biosKey is null)
            return false;

        try
        {
            biosKey.SetValue(BiosProductNameValue, saved, RegistryValueKind.String);
            HardwareSettings.ExperimentalCameraBiosSavedModel = null;
            AppLog.Info($"Camera unmute restored BIOS SystemProductName: '{current}' -> '{saved}'");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not restore BIOS SystemProductName after camera unmute", ex);
            return false;
        }
    }

    internal static bool DoesBiosSpoofNeedSync(bool wantOff)
    {
        if (!ShouldUseCameraBiosSpoof())
            return false;

        string current = ReadCurrentBiosProductName();
        if (wantOff)
        {
            string? target = ResolveTargetBiosSpoofModel();
            if (string.IsNullOrWhiteSpace(target))
                return false;
            return !string.Equals(current, target, StringComparison.OrdinalIgnoreCase);
        }

        string? saved = HardwareSettings.ExperimentalCameraBiosSavedModel;
        return !string.IsNullOrWhiteSpace(saved)
               && !string.Equals(current, saved, StringComparison.OrdinalIgnoreCase)
               && IsMultipinModelAllowlisted(current);
    }

    internal static bool TrySyncBiosSpoofForOsdState(bool wantOff)
    {
        if (!ShouldUseCameraBiosSpoof())
            return true;

        return TryPrepareOrRestoreBiosSpoof(wantOff, allowDirectWrite: true);
    }

    private static RegistryKey? OpenForWrite(string settingsPath)
    {
        try
        {
            // Права выданы точечно, на два действия со значениями: открытие
            // ветки целиком на запись просило бы ещё и создание подразделов
            // и упиралось бы в отказ.
            return Registry.LocalMachine.OpenSubKey(
                settingsPath,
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
    // при мягком режиме меняет HONOR/HUAWEI CameraStatus (и при включённой опции — временное имя модели BIOS)
    // либо переключает системную приватность Windows на обычных ноутбуках.
    internal static void SetCameraOff(bool off)
    {
        bool hardPnp = ShouldUseHardPnpDisable();
        bool pnpOk = (hardPnp || (!off && TryGetCameraPnpDisabledState() == true)) && SetCameraPnpDisabled(off);
        var paths = ResolveActiveAsVidSettingsPaths();
        if (!hardPnp && !IsDriverMftSoftMuteActive())
        {
            bool privacyOk = TrySetWindowsPrivacyCameraDenied(off);
            foreach (string settingsPath in paths)
            {
                try
                {
                    using var key = Registry.LocalMachine.CreateSubKey(settingsPath, true);
                    key?.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
                }
                catch { }
            }
            if (privacyOk)
                return;
        }

        if (paths.Count > 0)
        {
            if (!hardPnp && ShouldUseCameraBiosSpoof())
                _ = TryPrepareOrRestoreBiosSpoof(off, allowDirectWrite: true);

            bool anyWritten = false;
            Exception? lastEx = null;
            foreach (string settingsPath in paths)
            {
                try
                {
                    using var key = Registry.LocalMachine.CreateSubKey(settingsPath, true);
                    key?.SetValue(CameraStatusValue, off ? 0 : 1, RegistryValueKind.DWord);
                    anyWritten = true;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    AppLog.Error($"Could not write CameraStatus ({settingsPath})", ex);
                }
            }

            if (!hardPnp && !off && IsWindowsPrivacyCameraDenied())
                _ = TrySetWindowsPrivacyCameraDenied(false);

            if (!anyWritten && !pnpOk && lastEx is not null)
                throw lastEx;
        }
        else if (!hardPnp && TrySetWindowsPrivacyCameraDenied(off))
        {
            return;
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

        var paths = ResolveActiveAsVidSettingsPaths();
        if (paths.Count == 0)
        {
            paths = [HardwareCapabilities.Current.Vendor == LaptopVendor.Huawei ? HuaweiSettingsPath : HonorSettingsPath];
        }

        foreach (string settingsPath in paths)
        {
            // Ветку заводит установщик драйвера камеры, но на свежей системе её
            // может ещё не быть: сначала создаём, потом выдаём права.
            Registry.LocalMachine.CreateSubKey(settingsPath, true)?.Dispose();

            // Смена списка доступа требует отдельного права, в обычное открытие
            // на запись оно не входит.
            using var key = Registry.LocalMachine.OpenSubKey(
                settingsPath,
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

        if (HardwareSettings.ExperimentalCameraBiosSpoofEnabled)
        {
            using var biosKey = Registry.LocalMachine.OpenSubKey(
                BiosRegistryPath,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ReadPermissions | RegistryRights.ChangePermissions);
            if (biosKey is not null)
            {
                var biosSec = biosKey.GetAccessControl(AccessControlSections.Access);
                biosSec.AddAccessRule(new RegistryAccessRule(
                    sid,
                    RegistryRights.QueryValues | RegistryRights.SetValue,
                    InheritanceFlags.None,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                biosKey.SetAccessControl(biosSec);
            }
        }
    }
}
