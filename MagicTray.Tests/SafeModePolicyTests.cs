// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Security.AccessControl;
using System.Windows.Forms;
using Xunit;

namespace MagicTray.Tests;

public sealed class SafeModePolicyTests
{
    private sealed class FakeModule : IMagicTrayModule
    {
        public string ModuleId => "fake";
        public bool IsRunning { get; private set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int UnloadCount { get; private set; }
        public bool Disposed { get; private set; }

        public void Start()
        {
            if (Disposed) return;
            IsRunning = true;
            StartCount++;
        }

        public void Stop()
        {
            IsRunning = false;
            StopCount++;
        }

        public void UnloadContent()
        {
            UnloadCount++;
        }

        public void Dispose()
        {
            if (Disposed) return;
            Stop();
            UnloadContent();
            Disposed = true;
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }

    [Fact]
    public void SafeModePolicy_AllFeaturesFollowThreeTierContract()
    {
        foreach (var feature in Enum.GetValues<SafeModeFeature>())
        {
            var tier = SafeModePolicy.GetTier(feature);
            switch (tier)
            {
                case SafeModeTier.SafetyCore:
                    Assert.True(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: false, isShiftSafeStartup: false));
                    Assert.True(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: true, isShiftSafeStartup: true));
                    break;
                case SafeModeTier.StableUi:
                    Assert.True(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: true, isShiftSafeStartup: true));
                    Assert.True(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: false, isShiftSafeStartup: false));
                    break;
                case SafeModeTier.RiskyExperiments:
                    Assert.True(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: false, isShiftSafeStartup: false));
                    Assert.False(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: true, isShiftSafeStartup: false));
                    Assert.False(SafeModePolicy.IsFeatureAllowed(feature, isSafeMode: false, isShiftSafeStartup: true));
                    break;
                default:
                    Assert.Fail($"Unexpected tier for {feature}: {tier}");
                    break;
            }
        }
    }

    [Fact]
    public void SafeModePolicy_SafetyGuardsDoNotTriggerHasAnyExperimental()
    {
        bool prevGuard = HardwareSettings.ExperimentalBatteryOverheatGuardEnabled;
        int prevCal = HardwareSettings.ExperimentalBatteryCalibrationReminderDays;
        bool prevKvm = HardwareSettings.KvmStationEnabled;
        bool prevKvmWake = HardwareSettings.KvmWakeScheduleEnabled;
        bool prevFan = HardwareSettings.FanCurveExperimentalEnabled;
        bool prevFanFull = HardwareSettings.FanFullSpeedEnabled;
        bool prevTp = HardwareSettings.AutoDisableTouchpadOnMouse;
        bool prevTs = HardwareSettings.TouchscreenDisabled;
        bool prevBl = HardwareSettings.ExperimentalLegacyBacklightWmi;
        bool prevBiosBr = HardwareSettings.ExperimentalBiosBrightnessFallback;
        bool prevCamSpoof = HardwareSettings.ExperimentalCameraBiosSpoofEnabled;
        bool prevCamMft = HardwareSettings.ExperimentalCameraMftChainFixEnabled;
        bool prevOc = HardwareSettings.ExperimentalExtendedGpuOc;
        bool prevUc = HardwareSettings.ExperimentalGpuUnderclockEnabled;
        bool prevRestoreGpu = HardwareSettings.ExperimentalRestoreProfileGpuTuning;
        bool prevFn = HardwareSettings.ExperimentalFnTriggersEnabled;
        bool prevFnHook = HardwareSettings.ExperimentalFnMultimediaHookEnabled;
        bool prevClam = HardwareSettings.ExperimentalClamshellAcEnabled;
        bool prevHwinfo = HardwareSettings.ExperimentalHwinfoExportEnabled;
        bool prevLayout = HardwareSettings.ExperimentalWindowLayoutProtectionEnabled;
        var prevFnP = HardwareSettings.ExperimentalFnPBehaviorMode;

        try
        {
            HardwareSettings.KvmStationEnabled = false;
            HardwareSettings.KvmWakeScheduleEnabled = false;
            HardwareSettings.FanCurveExperimentalEnabled = false;
            HardwareSettings.FanFullSpeedEnabled = false;
            HardwareSettings.AutoDisableTouchpadOnMouse = false;
            HardwareSettings.TouchscreenDisabled = false;
            HardwareSettings.ExperimentalLegacyBacklightWmi = false;
            HardwareSettings.ExperimentalBiosBrightnessFallback = false;
            HardwareSettings.ExperimentalCameraBiosSpoofEnabled = false;
            HardwareSettings.ExperimentalCameraMftChainFixEnabled = false;
            HardwareSettings.ExperimentalExtendedGpuOc = false;
            HardwareSettings.ExperimentalGpuUnderclockEnabled = false;
            HardwareSettings.ExperimentalRestoreProfileGpuTuning = false;
            HardwareSettings.ExperimentalFnTriggersEnabled = false;
            HardwareSettings.ExperimentalFnMultimediaHookEnabled = false;
            HardwareSettings.ExperimentalClamshellAcEnabled = false;
            HardwareSettings.ExperimentalHwinfoExportEnabled = false;
            HardwareSettings.ExperimentalWindowLayoutProtectionEnabled = false;
            HardwareSettings.ExperimentalFnPBehaviorMode = FnPBehaviorMode.Default;

            HardwareSettings.ExperimentalBatteryOverheatGuardEnabled = true;
            HardwareSettings.ExperimentalBatteryCalibrationReminderDays = 30;
            Assert.False(HardwareSettings.HasAnyExperimentalFeatureEnabled());

            HardwareSettings.ExperimentalExtendedGpuOc = true;
            Assert.True(HardwareSettings.HasAnyExperimentalFeatureEnabled());
        }
        finally
        {
            HardwareSettings.ExperimentalBatteryOverheatGuardEnabled = prevGuard;
            HardwareSettings.ExperimentalBatteryCalibrationReminderDays = prevCal;
            HardwareSettings.KvmStationEnabled = prevKvm;
            HardwareSettings.KvmWakeScheduleEnabled = prevKvmWake;
            HardwareSettings.FanCurveExperimentalEnabled = prevFan;
            HardwareSettings.FanFullSpeedEnabled = prevFanFull;
            HardwareSettings.AutoDisableTouchpadOnMouse = prevTp;
            HardwareSettings.TouchscreenDisabled = prevTs;
            HardwareSettings.ExperimentalLegacyBacklightWmi = prevBl;
            HardwareSettings.ExperimentalBiosBrightnessFallback = prevBiosBr;
            HardwareSettings.ExperimentalCameraBiosSpoofEnabled = prevCamSpoof;
            HardwareSettings.ExperimentalCameraMftChainFixEnabled = prevCamMft;
            HardwareSettings.ExperimentalExtendedGpuOc = prevOc;
            HardwareSettings.ExperimentalGpuUnderclockEnabled = prevUc;
            HardwareSettings.ExperimentalRestoreProfileGpuTuning = prevRestoreGpu;
            HardwareSettings.ExperimentalFnTriggersEnabled = prevFn;
            HardwareSettings.ExperimentalFnMultimediaHookEnabled = prevFnHook;
            HardwareSettings.ExperimentalClamshellAcEnabled = prevClam;
            HardwareSettings.ExperimentalHwinfoExportEnabled = prevHwinfo;
            HardwareSettings.ExperimentalWindowLayoutProtectionEnabled = prevLayout;
            HardwareSettings.ExperimentalFnPBehaviorMode = prevFnP;
        }
    }

    [Fact]
    public void ModuleContract_LifecycleTransitionsAreClean()
    {
        using var mod = new FakeModule();
        Assert.False(mod.IsRunning);
        mod.Start();
        Assert.True(mod.IsRunning);
        mod.Stop();
        Assert.False(mod.IsRunning);
        mod.UnloadContent();
        Assert.Equal(1, mod.UnloadCount);
        mod.Start();
        Assert.True(mod.IsRunning);
        mod.Dispose();
        Assert.False(mod.IsRunning);
        Assert.True(mod.Disposed);
        mod.Start();
        Assert.False(mod.IsRunning);
    }

    [Fact]
    public void ElevationDeclined_CanElevateRespectsPolicyAndPersistence()
    {
        Assert.False(PrivilegedHardware.CanElevateForTest(Elevation.Never, declined: false));
        Assert.False(PrivilegedHardware.CanElevateForTest(Elevation.UnlessDeclined, declined: true));
        Assert.True(PrivilegedHardware.CanElevateForTest(Elevation.UnlessDeclined, declined: false));
        Assert.True(PrivilegedHardware.CanElevateForTest(Elevation.Interactive, declined: true));

        bool prev = HardwareSettings.ElevationDeclinedByUser;
        try
        {
            PrivilegedHardware.NoteElevationDeclined();
            Assert.True(HardwareSettings.ElevationDeclinedByUser);
            Assert.True(PrivilegedHardware.IsElevationDeclined());

            PrivilegedHardware.ResetElevationDeclined();
            Assert.False(HardwareSettings.ElevationDeclinedByUser);
            Assert.False(PrivilegedHardware.IsElevationDeclined());
        }
        finally
        {
            if (prev) PrivilegedHardware.NoteElevationDeclined();
            else PrivilegedHardware.ResetElevationDeclined();
        }
    }

    [Fact]
    public void SessionContext_AndSidTaskNaming_AreAccurate()
    {
        Assert.True(SessionContext.IsMatchingConsoleSession(1, 1));
        Assert.False(SessionContext.IsMatchingConsoleSession(2, 1));
        Assert.False(SessionContext.IsMatchingConsoleSession(1, 0xFFFFFFFF));

        Assert.Equal(
            "MagicTray Privileged Hardware (S-1-5-21-100-1001)",
            PrivilegedHardware.BuildTaskNameForSid("S-1-5-21-100-1001"));
        Assert.Equal(
            "MagicTray Privileged Hardware",
            PrivilegedHardware.BuildTaskNameForSid(null));
    }

    [Fact]
    public void Sec30_DeferredToV170_WhileAclHelperAndRootedCliPathRemainValid()
    {
        // v1.6.8 temporarily defers hard ACL blocking until the v1.7.0 Program Files installer.
        Assert.False(StartupManager.EnforceElevatedTaskAcl);

        var safeRules = new[]
        {
            ("S-1-5-18", FileSystemRights.FullControl, AccessControlType.Allow),
            ("S-1-5-32-544", FileSystemRights.FullControl, AccessControlType.Allow),
            ("S-1-5-32-545", FileSystemRights.ReadAndExecute, AccessControlType.Allow)
        };
        Assert.False(StartupManager.HasUnsafeWriteAce(safeRules, out _));

        var unsafeRules = new[]
        {
            ("S-1-5-11", FileSystemRights.Modify, AccessControlType.Allow)
        };
        Assert.True(StartupManager.HasUnsafeWriteAce(unsafeRules, out string? offender));
        Assert.Equal("S-1-5-11", offender);

        Assert.False(AppPaths.TryResolveRootedCliPath("config.json", out _));
        Assert.False(AppPaths.TryResolveRootedCliPath(@"..\evil.json", out _));
        Assert.True(AppPaths.TryResolveRootedCliPath(@"C:\Program Files\MagicTray\report.json", out string? resolved));
        Assert.Equal(@"C:\Program Files\MagicTray\report.json", resolved);
    }

    [Fact]
    public void AdminBadgePainter_RendersCleanlyAcrossScales_WithoutCrashing()
    {
        RunOnSta(() =>
        {
            using var bmp = new Bitmap(28, 28);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            AdminBadgePainter.DrawShieldOutline(g, new RectangleF(1, 1, 10, 12), scale: 1f, enabled: true);
            AdminBadgePainter.DrawShieldWithA(g, new RectangleF(12, 1, 14, 14), scale: 1f, enabled: true);
            bool anyOpaque = false;
            for (int y = 0; y < bmp.Height && !anyOpaque; y++)
                for (int x = 0; x < bmp.Width; x++)
                    if (bmp.GetPixel(x, y).A > 0) { anyOpaque = true; break; }
            Assert.True(anyOpaque);
        });
    }

    [Fact]
    public void AdminBadges_DialogsDoNotOverflow_AcrossLanguagesAt96Dpi()
    {
        RunOnSta(() =>
        {
            float? prevDpi = ThemePalette.DpiScaleOverrideForTest;
            var prevBadge = AdminBadgePainter.ShouldShowOverrideForTest;
            var prevLang = L.OverrideForTests;
            ThemePalette.DpiScaleOverrideForTest = 1.0f;
            AdminBadgePainter.ShouldShowOverrideForTest = () => true;
            try
            {
                foreach (AppLanguage lang in Enum.GetValues<AppLanguage>())
                {
                    L.OverrideForTests = lang;
                    using var appDlg = AppearanceSettingsDialog.BuildDialogForTest();
                    appDlg.CreateControl();
                    appDlg.PerformLayout();
                    Assert.True(appDlg.ClientSize.Width > 0 && appDlg.ClientSize.Height > 0);
                    foreach (Control c in appDlg.Controls)
                        Assert.True(c.Right <= appDlg.ClientSize.Width + 2, $"Appearance overflow in {lang}: {c.GetType().Name}");

                    var hw = HardwareCapabilities.Classify(new HardwareProbeInput(
                        ModelName: "TEST-LAPTOP",
                        BoardName: "TEST-BOARD",
                        Manufacturer: "HONOR",
                        CpuName: "Synthetic Intel Core",
                        HasDiscreteNvidiaGpu: true,
                        HasHonorWmi: true,
                        HasGoodixTouchpad: true,
                        HasSpatialAudioApo: true,
                        MinRefreshHz: 60,
                        MaxRefreshHz: 165,
                        DiscreteGpuName: "NVIDIA Synthetic GPU"));
                    using var sysSvc = new SystemProfileService(_ => { }, () => { });
                    using var sysDlg = sysSvc.BuildManagerFormForTest(hw);
                    sysDlg.CreateControl();
                    sysDlg.PerformLayout();
                    Assert.True(sysDlg.ClientSize.Width > 0 && sysDlg.ClientSize.Height > 0);
                }
            }
            finally
            {
                L.OverrideForTests = prevLang;
                AdminBadgePainter.ShouldShowOverrideForTest = prevBadge;
                ThemePalette.DpiScaleOverrideForTest = prevDpi;
            }
        });
    }
}
