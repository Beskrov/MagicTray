using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Экспериментальный режим закрытой крышки (Clamshell от сети с внешним монитором):
/// при питании AC и наличии >= 2 экранов временно переводит LIDACTION AC в 0 (Действие не требуется),
/// а при отключении монитора, сети или самой опции возвращает прежнее значение Windows.
/// </summary>
internal static class ClamshellService
{
    private static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");
    private const string PrevLidAcRegValue = "ClamshellPrevLidActionAc";

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr RootPowerKey,
        ref Guid SchemeGuid,
        ref Guid SubGroupOfPowerSettingsGuid,
        ref Guid PowerSettingGuid,
        out uint AcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr RootPowerKey,
        ref Guid SchemeGuid,
        ref Guid SubGroupOfPowerSettingsGuid,
        ref Guid PowerSettingGuid,
        uint AcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static volatile bool _lastLidClosed;
    private static bool _fpAdminWarningLogged;
    private static bool _fpRestoreAdminWarningLogged;

    private static readonly System.Text.RegularExpressions.Regex BiometricVendorFpRegex = new(
        @"(?:\b(?:goodix|focaltech|validity|synaptics|elan|fpc)\b.*\b(?:fp|finger(?:print)?|biometric|wbdi|wbf|sensor)\b|\b(?:fp|finger(?:print)?|biometric|wbdi|wbf)\b.*\b(?:goodix|focaltech|validity|synaptics|elan|fpc)\b|\bwbf\b.*\b(?:fingerprint|biometric|sensor|wbdi)\b)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static Func<bool>? IsRemoteWorkActive;

    private static bool? TryGetBuiltInDisplayActive()
    {
        try
        {
            var (hasBuiltIn, isActive) = ExtendedTools.DisplayColorManager.GetBuiltInPanelPresence();
            return hasBuiltIn ? isActive : null;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsCurrentlyActive => ShouldActivateClamshell(
        HardwareSettings.ExperimentalClamshellAcEnabled,
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
        Screen.AllScreens.Length,
        TryGetBuiltInDisplayActive());

    internal static bool ShouldActivateClamshell(bool featureEnabled, bool onAc, int screenCount, bool? builtInDisplayActive = null)
        => featureEnabled
           && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.ClamshellActivate)
           && onAc
           && (screenCount >= 2 || (screenCount == 1 && builtInDisplayActive == false));

    internal static bool ShouldSuppressFingerprintWake(
        bool clamshellEnabled,
        bool disableFingerprintEnabled,
        bool onAc,
        bool isLidClosed,
        int screenCount,
        bool? builtInDisplayActive = null)
        => ShouldActivateClamshell(clamshellEnabled, onAc, screenCount, builtInDisplayActive)
           && disableFingerprintEnabled
           && isLidClosed;

    internal static IReadOnlyList<string> FindFingerprintWakeDevices(string? wakeArmedOutput)
    {
        if (string.IsNullOrWhiteSpace(wakeArmedOutput))
            return [];

        string[] excludeHints =
        [
            "keyboard", "mouse", "touchpad", "touchscreen", "touch screen",
            "клавиат", "мышь", "тачпад", "сенсорн",
            "audio", "webcam", "camera", "камера", "bluetooth", "wi-fi", "ethernet"
        ];
        string[] directFpHints =
        [
            "fingerprint", "biometric", "wbdi", "отпечат", "биометр"
        ];

        var matches = new List<string>();
        foreach (string rawLine in wakeArmedOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.Equals("NONE", StringComparison.OrdinalIgnoreCase)
                || rawLine.Equals("NONE.", StringComparison.OrdinalIgnoreCase)
                || rawLine.Equals("Нет", StringComparison.OrdinalIgnoreCase)
                || rawLine.Equals("Нет.", StringComparison.OrdinalIgnoreCase))
                continue;

            if (excludeHints.Any(h => rawLine.Contains(h, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (directFpHints.Any(h => rawLine.Contains(h, StringComparison.OrdinalIgnoreCase))
                || BiometricVendorFpRegex.IsMatch(rawLine))
                matches.Add(rawLine);
        }

        return matches.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static void OnLidStateChanged(bool isClosed)
    {
        _lastLidClosed = isClosed;
        Sync();
        SyncFingerprintWake(isClosed);
    }

    internal static void SyncFingerprintWake(
        bool isLidClosed,
        Func<string, string>? runPowerCfgOverride = null,
        bool? isElevatedOverride = null,
        bool? onAcOverride = null,
        int? screenCountOverride = null,
        bool? builtInDisplayActiveOverride = null)
    {
        try
        {
            bool onAc = onAcOverride ?? (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online);
            int screens = screenCountOverride ?? Screen.AllScreens.Length;
            bool? builtInActive = builtInDisplayActiveOverride ?? TryGetBuiltInDisplayActive();
            bool wantSuppress = ShouldSuppressFingerprintWake(
                HardwareSettings.ExperimentalClamshellAcEnabled,
                HardwareSettings.ExperimentalClamshellDisableFingerprint,
                onAc,
                isLidClosed,
                screens,
                builtInActive);

            bool isElevated = isElevatedOverride ?? ExtendedTools.IsAdmin();
            Func<string, string> run = runPowerCfgOverride ?? ModernStandbyService.RunPowerCfg;

            if (wantSuppress)
            {
                if (!isElevated)
                {
                    if (!_fpAdminWarningLogged)
                    {
                        _fpAdminWarningLogged = true;
                        AppLog.Info("Clamshell fingerprint wake suppression requires admin rights; skipped without UAC.");
                    }
                    return;
                }
                _fpAdminWarningLogged = false;

                var existing = ParseStoredDevices(HardwareSettings.ClamshellDisabledFingerprintDevices);
                if (existing.Count > 0)
                    return;

                string armedRaw = run("/devicequery wake_armed");
                var fpDevices = FindFingerprintWakeDevices(armedRaw);
                if (fpDevices.Count == 0)
                    return;

                var disabled = new List<string>();
                foreach (string dev in fpDevices)
                {
                    string safeName = dev.Replace("\"", string.Empty).Trim();
                    if (safeName.Length < 3)
                        continue;
                    string res = run($"/devicedisablewake \"{safeName}\"");
                    if (string.IsNullOrWhiteSpace(res) || !res.Contains("error", StringComparison.OrdinalIgnoreCase))
                        disabled.Add(safeName);
                }

                if (disabled.Count > 0)
                {
                    HardwareSettings.ClamshellDisabledFingerprintDevices = string.Join('|', disabled);
                    AppLog.Info($"Clamshell: suppressed fingerprint wake for {string.Join(", ", disabled)}");
                }
            }
            else
            {
                _fpAdminWarningLogged = false;
                var stored = ParseStoredDevices(HardwareSettings.ClamshellDisabledFingerprintDevices);
                if (stored.Count == 0)
                {
                    _fpRestoreAdminWarningLogged = false;
                    return;
                }
                if (!isElevated)
                {
                    if (!_fpRestoreAdminWarningLogged)
                    {
                        _fpRestoreAdminWarningLogged = true;
                        AppLog.Info($"Clamshell: cannot restore fingerprint wake ({string.Join(", ", stored)}) without admin rights; skipped without UAC.");
                    }
                    return;
                }
                _fpRestoreAdminWarningLogged = false;

                foreach (string dev in stored)
                {
                    string safeName = dev.Replace("\"", string.Empty).Trim();
                    if (safeName.Length < 3)
                        continue;
                    _ = run($"/deviceenablewake \"{safeName}\"");
                }
                HardwareSettings.ClamshellDisabledFingerprintDevices = null;
                AppLog.Info($"Clamshell: restored fingerprint wake for {string.Join(", ", stored)}");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("ClamshellService.SyncFingerprintWake failed", ex);
        }
    }

    private static List<string> ParseStoredDevices(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    internal static bool IsLastLidClosed => _lastLidClosed;

    internal static void Sync()
    {
        try
        {
            bool wantActive = IsCurrentlyActive;

            IntPtr ptr = IntPtr.Zero;
            if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero)
                return;

            try
            {
                Guid scheme = Marshal.PtrToStructure<Guid>(ptr);
                Guid sub = SubButtons;
                Guid lid = LidAction;

                if (wantActive)
                {
                    if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref lid, out uint currentAc) == 0
                        && currentAc != 0)
                    {
                        SavePreviousAcAction(currentAc);
                        if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref lid, 0) == 0)
                        {
                            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                            AppLog.Info($"Clamshell: AC LIDACTION switched {currentAc} -> 0 (Do Nothing)");
                        }
                    }
                }
                else
                {
                    uint? prev = ReadPreviousAcAction();
                    if (prev.HasValue)
                    {
                        if (IsRemoteWorkActive?.Invoke() != true)
                        {
                            if (PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref lid, prev.Value) == 0)
                            {
                                PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                                AppLog.Info($"Clamshell: AC LIDACTION restored -> {prev.Value}");
                            }
                        }
                        ClearPreviousAcAction();
                    }
                }
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("ClamshellService.Sync failed", ex);
        }
    }

    private static void SavePreviousAcAction(uint val)
    {
        if (!AppSettingsStore.HasValue(PrevLidAcRegValue))
            AppSettingsStore.SetInt(PrevLidAcRegValue, (int)val);
    }

    private static uint? ReadPreviousAcAction()
        => AppSettingsStore.GetInt(PrevLidAcRegValue) is int v ? (uint)v : null;

    private static void ClearPreviousAcAction()
        => AppSettingsStore.DeleteValue(PrevLidAcRegValue);
}
