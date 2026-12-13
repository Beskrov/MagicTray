using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Xunit;

namespace MagicTray.Tests;

public class Release152Tests
{
    [Fact]
    public void GpuController_ManualDgpuDisableHelpers_RespectAllGuards()
    {
        Assert.True(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: true,
            hasDiscreteGpu: true,
            dgpuCurrentlyEnabled: true,
            hasMonitorOnNvidia: false,
            hunterActive: false,
            active3DAppsCount: 0));

        Assert.False(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: false, true, true, false, false, 0));
        Assert.False(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: true, true, true, hasMonitorOnNvidia: true, false, 0));
        Assert.False(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: true, true, true, false, hunterActive: true, 0));
        Assert.False(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: true, true, true, false, false, active3DAppsCount: 1));

        Assert.False(GpuController.ShouldAllowAutoAcDgpuRestore(
            manualDgpuDisabled: true, autoPowerModeEnabled: true, hasPendingAutoAcRestore: true));
        Assert.True(GpuController.ShouldAllowAutoAcDgpuRestore(
            manualDgpuDisabled: false, autoPowerModeEnabled: true, hasPendingAutoAcRestore: true));
    }

    [Fact]
    public void DisplayColorManager_ResolveSavedColorRestoreTarget_PrioritizesExistingCustomProfile()
    {
        Assert.Equal(
            ExtendedTools.DisplayColorManager.SavedColorRestoreKind.CustomProfile,
            ExtendedTools.DisplayColorManager.ResolveSavedColorRestoreTarget("my.icc", customFileExists: true, hasSavedPreset: true));

        Assert.Equal(
            ExtendedTools.DisplayColorManager.SavedColorRestoreKind.Preset,
            ExtendedTools.DisplayColorManager.ResolveSavedColorRestoreTarget("missing.icc", customFileExists: false, hasSavedPreset: true));

        Assert.Equal(
            ExtendedTools.DisplayColorManager.SavedColorRestoreKind.None,
            ExtendedTools.DisplayColorManager.ResolveSavedColorRestoreTarget(null, customFileExists: false, hasSavedPreset: false));
    }

    [Fact]
    public void CameraMuteController_SoftMuteFallback_UsesWindowsPrivacyWithoutHardPnp()
    {
        Assert.True(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: true,
            hasAsvidMft: false,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: false,
            multipinBoundToCamera: null,
            multipinModelAllowlisted: false,
            biosSpoofActiveWithAllowlistedTarget: false));

        Assert.True(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: false,
            hasAsvidMft: false,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: true,
            multipinBoundToCamera: true,
            multipinModelAllowlisted: true,
            biosSpoofActiveWithAllowlistedTarget: false));

        Assert.False(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: false,
            hasAsvidMft: false,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: true,
            multipinBoundToCamera: true,
            multipinModelAllowlisted: false,
            biosSpoofActiveWithAllowlistedTarget: false));

        Assert.True(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: false,
            hasAsvidMft: false,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: true,
            multipinBoundToCamera: true,
            multipinModelAllowlisted: false,
            biosSpoofActiveWithAllowlistedTarget: true));

        Assert.False(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: false,
            hasAsvidMft: false,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: true,
            multipinBoundToCamera: false,
            multipinModelAllowlisted: true,
            biosSpoofActiveWithAllowlistedTarget: true));

        Assert.Equal(
            CameraMuteController.CameraMuteMode.WindowsPrivacy,
            CameraMuteController.ResolveCameraMuteMode(
                hardPnpEnabled: false,
                hasCameraPnpDevice: true,
                LaptopVendor.Honor,
                hasHonorAsVidKey: true,
                hasHuaweiAsVidKey: false,
                hasMftDll: true,
                driverMftSoftMuteWorks: false));

        Assert.Equal(
            CameraMuteController.CameraMuteMode.HonorAsVidMft,
            CameraMuteController.ResolveCameraMuteMode(
                hardPnpEnabled: false,
                hasCameraPnpDevice: true,
                LaptopVendor.Honor,
                hasHonorAsVidKey: true,
                hasHuaweiAsVidKey: false,
                hasMftDll: true,
                driverMftSoftMuteWorks: true));

        Assert.False(CameraMuteController.ResolveCameraOffState(
            pnpDisabled: null,
            hasHonorMft: false,
            honorCameraStatus: 0,
            windowsPrivacyDenied: false));

        string spoofDiag = CameraMuteController.DescribeCameraDiagnosticStatus(
            hasSonixMft: false,
            hasMultipinMft: true,
            studioEffectsActive: true,
            hardPnpEnabled: false,
            systemProductName: "940XHA",
            hasAsvidMft: false,
            resolvedMode: CameraMuteController.CameraMuteMode.HonorAsVidMft,
            biosSpoofActive: true,
            biosSpoofTarget: "DRA-XX");
        Assert.Contains("soft MFT via DRA-XX", spoofDiag);

        string fallbackDiag = CameraMuteController.DescribeCameraDiagnosticStatus(
            hasSonixMft: false,
            hasMultipinMft: true,
            studioEffectsActive: false,
            hardPnpEnabled: false,
            systemProductName: "FRI-HXX",
            hasAsvidMft: false,
            resolvedMode: CameraMuteController.CameraMuteMode.WindowsPrivacy);
        Assert.Contains("WindowsPrivacy soft fallback", fallbackDiag);
    }

    [Fact]
    public void PrivilegedHardware_DoesTaskOwnerMatch_AndAllowsNewCommands()
    {
        Assert.True(PrivilegedHardware.IsAllowedPrivilegedCommand("--startup-batch"));
        Assert.True(PrivilegedHardware.IsAllowedPrivilegedCommand("--apply-elevated-startup"));

        Assert.True(PrivilegedHardware.DoesTaskOwnerMatch(@"HOST\User", @"HOST\User", "S-1-5-21-100"));
        Assert.True(PrivilegedHardware.DoesTaskOwnerMatch("S-1-5-21-100", @"HOST\User", "S-1-5-21-100"));
        Assert.False(PrivilegedHardware.DoesTaskOwnerMatch(@"HOST\Admin", @"HOST\User", "S-1-5-21-100"));
    }

    [Fact]
    public void DriverUpdateService_SupportsHonorCdn_MissingBiosCheck_AndFailureReasons()
    {
        Assert.True(DriverUpdateService.IsOfficialDownloadHost("update.hihonorcdn.com"));
        Assert.False(DriverUpdateService.IsOfficialDownloadHost("evil-hihonorcdn.com"));

        var cdnUri = DriverUpdateService.GetDownloadUrl("https://update.hihonorcdn.com/TDS/data/files/p1/f1/");
        Assert.Equal("https://update.hihonorcdn.com/TDS/data/files/p1/f1/full/update.zip", cdnUri.ToString());

        var requested = new List<DriverComponent>
        {
            new(1, "Chipset", "Chipset", "1.0", "1"),
            new(23, "BIOS", "BIOS", "1.10", "23"),
            new(52, "NFC", "NFC", "1.0", "52")
        };
        var partialApiVersions = new Dictionary<int, string> { [1] = "1.1", [52] = "1.0" };
        Assert.False(DriverUpdateService.ShouldSkipSupportCatalog(
            LaptopVendor.Honor, false, requested, [], partialApiVersions));

        var coveredBiosApiVersions = new Dictionary<int, string> { [1] = "1.1", [23] = "1.12" };
        Assert.True(DriverUpdateService.ShouldSkipSupportCatalog(
            LaptopVendor.Honor, false, requested, [], coveredBiosApiVersions));

        using (var errorDoc = System.Text.Json.JsonDocument.Parse("{\"responseCode\":\"500000\",\"responseData\":{\"result\":{\"errCode\":\"FAIL\"}}}"))
        {
            Assert.False(DriverUpdateService.TryGetSupportCatalogList(errorDoc.RootElement, out _));
            Assert.False(DriverUpdateService.TryGetSupportPolicyDetails(errorDoc.RootElement, out _));
        }

        using (var okCatalogDoc = System.Text.Json.JsonDocument.Parse("{\"responseCode\":\"200\",\"responseData\":{\"catalogList\":[{\"knowTypeId\":\"631\"}]}}"))
        {
            Assert.True(DriverUpdateService.TryGetSupportCatalogList(okCatalogDoc.RootElement, out var list));
            Assert.Equal(1, list.GetArrayLength());
        }

        using (var okPolicyDoc = System.Text.Json.JsonDocument.Parse("{\"responseCode\":\"200\",\"responseData\":{\"detailList\":[]}}"))
        {
            Assert.True(DriverUpdateService.TryGetSupportPolicyDetails(okPolicyDoc.RootElement, out _));
        }

        Assert.Equal("Timeout", DriverUpdateService.FormatNetworkFailureReason(new OperationCanceledException()));
        Assert.Contains("DNS", DriverUpdateService.FormatNetworkFailureReason(
            new HttpRequestException("fail", new SocketException((int)SocketError.HostNotFound))));
        Assert.Contains("403", DriverUpdateService.FormatNetworkFailureReason(
            new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden)));
    }

    [Fact]
    public void PcManagerCompatService_DetectsOptionalVendorUtilities()
    {
        Assert.True(PcManagerCompatService.IsOptionalVendorUtilityDisplayName("HUNTERCAMP", "Honor Device Co., Ltd."));
        Assert.True(PcManagerCompatService.IsOptionalVendorUtilityDisplayName("MagicAnimation", "HONOR"));
        Assert.True(PcManagerCompatService.IsOptionalVendorUtilityDisplayName("PCMagicAI", "Honor"));
        Assert.True(PcManagerCompatService.IsOptionalVendorUtilityDisplayName("QAXDefender", "Honor Device"));
        Assert.False(PcManagerCompatService.IsOptionalVendorUtilityDisplayName("Fortemedia Audio Effects", "Fortemedia"));
    }

    [Fact]
    public void PowerModeEventService_DistinguishesTouchpadOnOff_AndMapsIcons()
    {
        Assert.True(PowerModeEventService.TryResolveTouchpadEvent(0x283, out bool on));
        Assert.True(on);
        Assert.True(PowerModeEventService.TryResolveTouchpadEvent(0x2A3, out bool off));
        Assert.False(off);
        Assert.False(PowerModeEventService.TryResolveTouchpadEvent(0x287, out _));

        Assert.Equal(ToastIconKind.WinLockOn, PowerModeEventService.ResolveFirmwareAlertIcon(0x28C));
        Assert.Equal(ToastIconKind.WinLockOff, PowerModeEventService.ResolveFirmwareAlertIcon(0x28D));
        Assert.Equal(ToastIconKind.PowerWarning, PowerModeEventService.ResolveFirmwareAlertIcon(0x2A5));
        Assert.Equal(ToastIconKind.Warning, PowerModeEventService.ResolveFirmwareAlertIcon(0x296));
        Assert.Equal(ToastIconKind.CameraOff, PowerModeEventService.ResolveFirmwareAlertIcon(0x2E0));
        Assert.Equal(ToastIconKind.CameraOn, PowerModeEventService.ResolveFirmwareAlertIcon(0x2E1));
        Assert.Equal(ToastIconKind.None, PowerModeEventService.ResolveFirmwareAlertIcon(0x999));
    }

    [Fact]
    public void ToastPopup_AccentColors_AndIconPainting_CoverAllKinds()
    {
        var palette = ThemePalette.DarkPaletteForTests;
        Assert.Equal(ThemePalette.SuccessColor, ToastPopup.ResolveDefaultAccent(ToastIconKind.TouchpadOn, palette));
        Assert.Equal(ThemePalette.DangerColor, ToastPopup.ResolveDefaultAccent(ToastIconKind.TouchpadOff, palette));
        Assert.Equal(ThemePalette.WarningColor, ToastPopup.ResolveDefaultAccent(ToastIconKind.Warning, palette));
        Assert.NotEqual(
            ToastPopup.ResolveDefaultAccent(ToastIconKind.PowerHunter, palette),
            ToastPopup.ResolveDefaultAccent(ToastIconKind.PowerSmart, palette));

        foreach (int size in new[] { 28, 56 })
        {
            foreach (ToastIconKind kind in Enum.GetValues<ToastIconKind>())
            {
                using var bmp = new System.Drawing.Bitmap(size, size);
                using var g = System.Drawing.Graphics.FromImage(bmp);
                var ex = Record.Exception(() => ToastPopup.PaintToastIcon(
                    g, new System.Drawing.Rectangle(0, 0, size, size), kind, System.Drawing.Color.SteelBlue, isDark: true));
                Assert.Null(ex);
            }
        }
    }

    [Fact]
    public void CameraSoftMuteSelfTest_AnalyzesFramesAndVerdictsCorrectly()
    {
        byte[] blackRgb = new byte[400];
        var blackStats = CameraSoftMuteSelfTest.AnalyzeRgb32Buffer(blackRgb);
        Assert.Equal(0, blackStats.MeanLuma, 3);
        Assert.Equal((byte)0, blackStats.MaxChannel);
        Assert.Equal(0, blackStats.StdDev, 3);
        Assert.True(CameraSoftMuteSelfTest.IsBaselineTooDarkOrFlat(blackStats));

        byte[] liveRgb = new byte[400];
        for (int p = 0; p < 100; p++)
        {
            liveRgb[p * 4] = (byte)(30 + (p % 150));
            liveRgb[p * 4 + 1] = (byte)(60 + (p % 160));
            liveRgb[p * 4 + 2] = (byte)(80 + (p % 140));
            liveRgb[p * 4 + 3] = 255;
        }
        var liveStats = CameraSoftMuteSelfTest.AnalyzeRgb32Buffer(liveRgb);
        Assert.False(CameraSoftMuteSelfTest.IsBaselineTooDarkOrFlat(liveStats));
        Assert.False(CameraSoftMuteSelfTest.IsFrameEffectivelyMuted(liveStats, liveStats));
        Assert.True(CameraSoftMuteSelfTest.IsFrameEffectivelyMuted(blackStats, liveStats));

        // Ограниченный диапазон чёрного (16, 16, 16) и нулевой YUV (зелёный 0, 135, 0) при живой картинке
        byte[] limitedBlack = new byte[400];
        byte[] zeroYuvGreen = new byte[400];
        for (int p = 0; p < 100; p++)
        {
            limitedBlack[p * 4] = 16;
            limitedBlack[p * 4 + 1] = 16;
            limitedBlack[p * 4 + 2] = 16;
            zeroYuvGreen[p * 4] = 0;
            zeroYuvGreen[p * 4 + 1] = 135;
            zeroYuvGreen[p * 4 + 2] = 0;
        }
        Assert.True(CameraSoftMuteSelfTest.IsFrameEffectivelyMuted(
            CameraSoftMuteSelfTest.AnalyzeRgb32Buffer(limitedBlack), liveStats));
        Assert.True(CameraSoftMuteSelfTest.IsFrameEffectivelyMuted(
            CameraSoftMuteSelfTest.AnalyzeRgb32Buffer(zeroYuvGreen), liveStats));

        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.NativeDriverWorksLive,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.PassedLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.SkippedNotApplicable,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied));

        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.BiosSpoofWorksLive,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.PassedLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied));

        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.BiosSpoofWorksOnReopen,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.PassedOnReopen,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied));

        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.WindowsPrivacyWorks,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied));

        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.AllSoftFailed,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive));

        Assert.True(PrivilegedHardware.IsAllowedPrivilegedCommand("--apply-camera-bios-test"));
        Assert.False(CameraMuteController.TryApplyCameraBiosTestModel("INVALID-MODEL-XYZ"));
    }
}
