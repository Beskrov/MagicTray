using Xunit;

namespace MagicTray.Tests;

public class GpuControllerTests
{
    [Fact]
    public void ParseNvidiaSmiProcesses_DetectsGamesWithMemoryAndNA_AndIgnoresSystem()
    {
        const string sampleOutput = """
            +-----------------------------------------------------------------------------------------+
            | NVIDIA-SMI 566.14                 Driver Version: 566.14         CUDA Version: 12.7     |
            +-----------------------------------------------------------------------------------------+
            | Processes:                                                                              |
            |  GPU   GI   CI        PID   Type   Process name                              GPU Memory |
            |        ID   ID                                                               Usage      |
            |=========================================================================================|
            |    0   N/A  N/A      1234      G   C:\Windows\System32\dwm.exe                  N/A     |
            |    0   N/A  N/A      2345    C+G   C:\Games\Cyberpunk2077\bin\Cyberpunk2077.exe N/A     |
            |    0   N/A  N/A      3456      G   C:\Games\Witcher3\witcher3.exe              1524MiB  |
            |    0   N/A  N/A      4567      G   C:\Games\Witcher3\witcher3.exe              1524MiB  |
            |    0   N/A  N/A      5678      C   C:\Windows\explorer.exe                      12MiB   |
            +-----------------------------------------------------------------------------------------+
            """;

        var procs = GpuController.ParseNvidiaSmiProcesses(sampleOutput);

        Assert.Equal(["Cyberpunk2077.exe", "witcher3.exe"], procs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("No running processes found")]
    public void ParseNvidiaSmiProcesses_ReturnsEmptyForEmptyOrNoProcesses(string? output)
    {
        Assert.Empty(GpuController.ParseNvidiaSmiProcesses(output));
    }

    [Fact]
    public void ParseCmPowerData_MapsDevicePowerStateFailSafe()
    {
        (int RawState, GpuController.DgpuPowerState Expected)[] cases =
        [
            (1, GpuController.DgpuPowerState.Active),
            (2, GpuController.DgpuPowerState.Sleeping),
            (3, GpuController.DgpuPowerState.Sleeping),
            (4, GpuController.DgpuPowerState.Sleeping),
            (0, GpuController.DgpuPowerState.Unknown),
            (99, GpuController.DgpuPowerState.Unknown)
        ];

        foreach (var (rawState, expected) in cases)
        {
            byte[] buf = new byte[56];
            BitConverter.GetBytes(56u).CopyTo(buf, 0);
            BitConverter.GetBytes(rawState).CopyTo(buf, 4);

            Assert.Equal(expected, GpuController.ParseCmPowerData(buf, 56));
        }
    }

    [Fact]
    public void ParseCmPowerData_ReturnsUnknownOnTruncatedOrInvalidBuffer()
    {
        Assert.Equal(GpuController.DgpuPowerState.Unknown, GpuController.ParseCmPowerData(new byte[16], 16));

        byte[] zeroSize = new byte[56];
        BitConverter.GetBytes(0u).CopyTo(zeroSize, 0);
        BitConverter.GetBytes(1).CopyTo(zeroSize, 4);
        Assert.Equal(GpuController.DgpuPowerState.Unknown, GpuController.ParseCmPowerData(zeroSize, 56));
    }

    [Theory]
    [InlineData(0x00000001u, @"PCI\VEN_10DE&DEV_28A0&SUBSYS_204D1EE7", "NVIDIA GeForce RTX 4060 Laptop GPU", true)]
    [InlineData(0x00000001u, @"PCI\VEN_10DE&DEV_28A0", "Microsoft Basic Display Adapter", true)]
    [InlineData(0x00000001u, @"PCI\VEN_0000", "NVIDIA RTX", true)]
    [InlineData(0x00000000u, @"PCI\VEN_10DE&DEV_28A0", "NVIDIA GeForce RTX 4060 Laptop GPU", false)]
    [InlineData(0x00000009u, @"PCI\VEN_10DE&DEV_28A0", "NVIDIA Mirroring Driver", false)]
    [InlineData(0x00000001u, @"PCI\VEN_8086&DEV_7D55", "Intel(R) Arc(TM) Graphics", false)]
    public void IsNvidiaDisplayAdapter_RespectsAttachedMirroringAndVen10De(
        uint flags, string? deviceId, string? deviceString, bool expected)
    {
        Assert.Equal(expected, GpuController.IsNvidiaDisplayAdapter(flags, deviceId, deviceString));
    }

    [Fact]
    public void ResolveTurboBoostValues_ReturnsExpectedPoliciesForAllModes()
    {
        var enabledNoAuto = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.Enabled, autoPowerModeEnabled: false);
        Assert.Equal(new GpuController.TurboBoostPlanValues(2, 2, 0, 0), enabledNoAuto);

        var enabledAuto = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.Enabled, autoPowerModeEnabled: true);
        Assert.Equal(new GpuController.TurboBoostPlanValues(2, 0, 0, 0), enabledAuto);

        var gamingNoAuto = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.GamingCap, autoPowerModeEnabled: false, baseClockMhzOverride: 3000);
        Assert.Equal(new GpuController.TurboBoostPlanValues(3, 3, 3600, 3000), gamingNoAuto);

        var gamingAuto = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.GamingCap, autoPowerModeEnabled: true, baseClockMhzOverride: 3000);
        Assert.Equal(new GpuController.TurboBoostPlanValues(3, 3, 3600, 2800), gamingAuto);

        var gamingLowBase = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.GamingCap, autoPowerModeEnabled: false, baseClockMhzOverride: 2000);
        Assert.Equal(new GpuController.TurboBoostPlanValues(3, 3, 3000, 2400), gamingLowBase);

        var gamingHighBase = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.GamingCap, autoPowerModeEnabled: false, baseClockMhzOverride: 3800);
        Assert.Equal(new GpuController.TurboBoostPlanValues(3, 3, 4400, 3600), gamingHighBase);

        var efficient = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.Efficient, autoPowerModeEnabled: true);
        Assert.Equal(new GpuController.TurboBoostPlanValues(3, 3, 0, 0), efficient);

        var disabled = GpuController.ResolveTurboBoostValues(GpuController.CpuTurboMode.Disabled, autoPowerModeEnabled: false);
        Assert.Equal(new GpuController.TurboBoostPlanValues(0, 0, 0, 0), disabled);
    }
}
