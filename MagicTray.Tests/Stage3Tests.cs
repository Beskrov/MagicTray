using Xunit;

namespace MagicTray.Tests;

public class Stage3Tests
{
    [Fact]
    public void ThemePalette_ResolveIsDark_RespectsAutoLightAndDark()
    {
        Assert.True(ThemePalette.ResolveIsDark(AppThemeMode.Auto, systemUsesDark: true));
        Assert.False(ThemePalette.ResolveIsDark(AppThemeMode.Auto, systemUsesDark: false));
        Assert.False(ThemePalette.ResolveIsDark(AppThemeMode.Light, systemUsesDark: true));
        Assert.True(ThemePalette.ResolveIsDark(AppThemeMode.Dark, systemUsesDark: false));
    }

    [Fact]
    public void AdminShortcutService_GetShortcutPaths_BuildsExpectedTargets()
    {
        var both = AdminShortcutService.GetShortcutPaths(true, true, @"C:\Desk", @"C:\Start");
        Assert.Equal([@"C:\Desk\MagicTray.lnk", @"C:\Start\MagicTray.lnk"], both);

        var onlyDesktop = AdminShortcutService.GetShortcutPaths(true, false, @"C:\Desk", @"C:\Start");
        Assert.Equal([@"C:\Desk\MagicTray.lnk"], onlyDesktop);

        var none = AdminShortcutService.GetShortcutPaths(false, false, @"C:\Desk", @"C:\Start");
        Assert.Empty(none);
    }
}
