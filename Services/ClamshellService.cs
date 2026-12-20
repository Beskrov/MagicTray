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

    internal static Func<bool>? IsRemoteWorkActive;

    internal static bool IsCurrentlyActive => ShouldActivateClamshell(
        HardwareSettings.ExperimentalClamshellAcEnabled,
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
        Screen.AllScreens.Length);

    internal static bool ShouldActivateClamshell(bool featureEnabled, bool onAc, int screenCount)
        => featureEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.ClamshellActivate) && onAc && screenCount >= 2;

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
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\MagicTray", true);
            if (k?.GetValue(PrevLidAcRegValue) is null)
                k?.SetValue(PrevLidAcRegValue, (int)val, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static uint? ReadPreviousAcAction()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\MagicTray", false);
            return k?.GetValue(PrevLidAcRegValue) is int v ? (uint)v : null;
        }
        catch { return null; }
    }

    private static void ClearPreviousAcAction()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\MagicTray", true);
            k?.DeleteValue(PrevLidAcRegValue, false);
        }
        catch { }
    }
}
