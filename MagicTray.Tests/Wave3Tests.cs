using Xunit;

namespace MagicTray.Tests;

public class Wave3Tests
{
    [Fact]
    public void FanCoolingController_IsValidMonotonicCurve_ValidatesPresetsAndRejectsBadCurves()
    {
        Assert.True(FanCoolingController.IsValidMonotonicCurve(FanCoolingController.QuietPreset));
        Assert.True(FanCoolingController.IsValidMonotonicCurve(FanCoolingController.BalancedPreset));
        Assert.True(FanCoolingController.IsValidMonotonicCurve(FanCoolingController.GamingPreset));

        // Падение скорости при росте температуры -> недопустимо.
        Assert.False(FanCoolingController.IsValidMonotonicCurve([new(50, 60), new(70, 40)]));
        // Не растущая температура -> недопустимо.
        Assert.False(FanCoolingController.IsValidMonotonicCurve([new(60, 40), new(60, 60)]));
        // Выход за 0..100% -> недопустимо.
        Assert.False(FanCoolingController.IsValidMonotonicCurve([new(50, 20), new(80, 120)]));
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(10u, 20u)]
    [InlineData(60u, 60u)]
    [InlineData(165u, 165u)]
    [InlineData(5000u, 1000u)]
    public void GpuOverclockController_ClampGlobalFpsCap_ClampsSafely(uint input, uint expected)
    {
        Assert.Equal(expected, GpuOverclockController.ClampGlobalFpsCap(input));
    }

    [Fact]
    public void AppProfileService_FindMatchingProfile_MatchesNormalizedCaseInsensitive()
    {
        var profiles = new List<AppProfileService.AppProfile>
        {
            new() { ExeName = "disabled_game.exe", Enabled = false },
            new() { ExeName = @"C:\Games\Cyberpunk2077.exe", Enabled = true, TurboMode = GpuController.CpuTurboMode.GamingCap }
        };

        Assert.Null(AppProfileService.FindMatchingProfile(profiles, ["explorer", "disabled_game"]));
        var matched = AppProfileService.FindMatchingProfile(profiles, ["explorer", "cyberpunk2077"]);
        Assert.NotNull(matched);
        Assert.Equal(GpuController.CpuTurboMode.GamingCap, matched!.TurboMode);
    }
}
