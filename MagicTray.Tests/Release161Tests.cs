using MagicTray;
using Xunit;

namespace MagicTray.Tests;

public sealed class Release161Tests
{
    [Fact]
    public void DriverUpdateService_WildcardModelPattern_MatchesFriHxxAndBrnHxx_WithoutFalseMatches()
    {
        var friHxx = new DriverUpdateService.MachineIdentity(
            DeviceName: "FermiH",
            CVersion: "C233",
            ProcessorName: "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics",
            MemoryGb: 16,
            Identifiers: ["FRI-HXX", "FRI-HXX-PCB", "FermiH"],
            HasDiscreteGpu: false);

        var prodH76 = new DriverUpdateService.SupportProduct("OFFE00325677", "HONOR MagicBook X 14 Pro 2023 R7 16GB+512GB (FRI-H76) Fermi-H7651");
        var prodH56 = new DriverUpdateService.SupportProduct("OFFE00325671", "HONOR MagicBook X 14 2024 R5 16GB+512GB (FRI-H56) Fermi-H5651");
        var prodG56 = new DriverUpdateService.SupportProduct("OFFE00349895", "HONOR MagicBook X 14 Pro 2024 RPL i5 UMA 16GB 512GB (FRI-G56) Fermi-G5651A");
        var prodF56 = new DriverUpdateService.SupportProduct("OFFE00302639", "HONOR MagicBook X 14 2023 i5 16GB+512GB (FRI-F56) Fermi-F5651U");

        int scoreH76 = DriverUpdateService.ScoreProduct(prodH76, friHxx);
        int scoreH56 = DriverUpdateService.ScoreProduct(prodH56, friHxx);
        int scoreG56 = DriverUpdateService.ScoreProduct(prodG56, friHxx);
        int scoreF56 = DriverUpdateService.ScoreProduct(prodF56, friHxx);

        Assert.True(scoreH76 >= 130, $"Expected FRI-H76 R7 score >= 130, got {scoreH76}");
        Assert.True(scoreH76 > scoreH56, $"Expected R7 ({scoreH76}) > R5 ({scoreH56})");
        Assert.Equal(0, scoreG56);
        Assert.Equal(0, scoreF56);

        var draXx = new DriverUpdateService.MachineIdentity(
            DeviceName: "DRA-XX",
            CVersion: "C233",
            ProcessorName: "Intel Core Ultra 7 155H",
            MemoryGb: 32,
            Identifiers: ["DRA-XX", "DRA-XX-PCB", "DarwinA"],
            HasDiscreteGpu: true);
        var prodDra72 = new DriverUpdateService.SupportProduct("OFFE00341625", "HONOR MagicBook Pro 16 HUNTER Ultra7 RTX4060 32G+1T (DRA-72) DarwinA-7216");
        Assert.True(DriverUpdateService.ScoreProduct(prodDra72, draXx) >= 130);

        var brnHxx = new DriverUpdateService.MachineIdentity(
            DeviceName: "BornH",
            CVersion: "C233",
            ProcessorName: "AMD Ryzen 7 7840HS",
            MemoryGb: 16,
            Identifiers: ["BRN-HXX", "BRN-HXX-PCB"],
            HasDiscreteGpu: false);
        var prodBrnH76 = new DriverUpdateService.SupportProduct("OFFE00325665", "HONOR MagicBook X 16 Pro AMD R7 16GB SSD 512GB (BRN-H76) Born-H7651");
        var prodBrnF56 = new DriverUpdateService.SupportProduct("OFFE00342177", "HONOR MagicBook X 16 ADL i5 16GB SSD 512GB (BRN-F56) Born-F5651C");
        Assert.True(DriverUpdateService.ScoreProduct(prodBrnH76, brnHxx) >= 130);
        Assert.Equal(0, DriverUpdateService.ScoreProduct(prodBrnF56, brnHxx));
    }

    [Fact]
    public void DriverUpdateService_ComponentCatalog_IncludesOsd_AndCameraPrefersMatchingBranch()
    {
        var amdMissing = DriverUpdateService.AddMissingCatalogComponents([], CpuVendor.Amd);
        Assert.Contains(amdMissing, c => c.Id == 38 && c.Name == "OSD");

        var camComp = new DriverComponent(76, "LuxvisionsCameraDrv", "Camera", "1.0.0.5", string.Empty, "Honor Camera", "HonorCamera");
        var candidates = new[]
        {
            new DriverUpdate(camComp, "1.5.5279.389", "", "https://example.com/15", 0, null, "2023-10-24", true, "Camera 1.5.5279.389"),
            new DriverUpdate(camComp, "1.0.0.5", "", "https://example.com/1005", 0, null, "2024-06-14", false, "HonorCamera 1.0.0.5"),
            new DriverUpdate(camComp, "1.0.0.38", "", "https://example.com/1038", 0, null, "2025-10-28", true, "Camera 1.0.0.38")
        };

        var best = DriverUpdateService.SelectBestPackageForComponent(candidates);
        Assert.Equal("1.0.0.38", best.Version);
        Assert.True(best.IsUpdate);
    }

    [Fact]
    public void CameraMuteController_MftChainShadowing_AndBuildBoundChain()
    {
        Assert.False(CameraMuteController.CanDriverMftSoftMuteWork(
            hasSonixMft: false,
            hasAsvidMft: true,
            hasHuaweiAsVidKey: false,
            hasHonorAsVidKey: true,
            hasMultipinMft: true,
            multipinBoundToCamera: false,
            multipinModelAllowlisted: true,
            biosSpoofActiveWithAllowlistedTarget: false));

        var arcSoftClsid = "{679E3D4C-DD35-4970-88B5-78BBB8887206}";
        var rebuiltWithPlatform = CameraMuteController.BuildMultipinBoundChain([CameraMuteController.PlatformDmftClsid, arcSoftClsid]);
        Assert.Equal([CameraMuteController.PlatformDmftClsid, "{0E313280-3169-4F41-A329-9E854169634F}"], rebuiltWithPlatform);

        var rebuiltDirect = CameraMuteController.BuildMultipinBoundChain(["{11111111-2222-3333-4444-555555555555}"]);
        Assert.Equal(["{0E313280-3169-4F41-A329-9E854169634F}"], rebuiltDirect);

        string diag = CameraMuteController.DescribeCameraDiagnosticStatus(
            hasSonixMft: false,
            hasMultipinMft: true,
            studioEffectsActive: false,
            hardPnpEnabled: false,
            systemProductName: "FRI-HXX",
            hasAsvidMft: true,
            resolvedMode: CameraMuteController.CameraMuteMode.WindowsPrivacy,
            biosSpoofActive: false,
            biosSpoofTarget: null,
            multipinChainShadowed: true);
        Assert.Contains("MultipinChainShadowed=True", diag);
    }

    [Fact]
    public void CameraSoftMuteSelfTest_DetermineVerdict_HandlesMftChainFixWorks_AndDialogFits()
    {
        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.MftChainFixWorks,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.SkippedNotApplicable,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.PassedOnReopen));

        using var dlg = CameraSoftMuteSelfTest.BuildTestDialogForTest();
        dlg.Show();
        Assert.True(dlg.ClientSize.Width > 300);
        Assert.True(dlg.ClientSize.Height > 200);
        dlg.Close();
    }
}
