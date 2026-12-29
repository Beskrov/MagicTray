// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Collections.Concurrent;
using Xunit;

namespace MagicTray.Tests;

public sealed class Checkpoint2Tests
{
    [Fact]
    public void A5_WeakChargerMessage_WarnsAboutPerformanceModes_AcrossAllLanguages()
    {
        var prev = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            string ru = PowerModeEventService.DescribeFirmwareAlert(0x296)!;
            Assert.Contains("Производительный", ru);
            Assert.Contains("HUNTER", ru);

            L.OverrideForTests = AppLanguage.English;
            string en = PowerModeEventService.DescribeFirmwareAlert(0x296)!;
            Assert.Contains("Performance", en);
            Assert.Contains("HUNTER", en);

            L.OverrideForTests = AppLanguage.Chinese;
            string zh = PowerModeEventService.DescribeFirmwareAlert(0x296)!;
            Assert.Contains("HUNTER", zh);
        }
        finally
        {
            L.OverrideForTests = prev;
        }
    }

    [Fact]
    public void A5_PerCodeDebounce_DoesNotDropWeakChargerDuringSimultaneousEvents()
    {
        var map = new ConcurrentDictionary<uint, long>();
        Assert.True(PowerModeEventService.AcceptPerCodeForTest(map, 0x2A5, 1000, 400));
        Assert.True(PowerModeEventService.AcceptPerCodeForTest(map, 0x296, 1050, 400));
        Assert.False(PowerModeEventService.AcceptPerCodeForTest(map, 0x296, 1200, 400));
        Assert.True(PowerModeEventService.AcceptPerCodeForTest(map, 0x296, 1650, 400));
    }

    [Fact]
    public void A6_ParseNvmeHealthLogPayload_ExtractsTempWearTbwHours()
    {
        byte[] payload = new byte[512];
        // Temperature = 318 K (45 C)
        BitConverter.GetBytes((ushort)318).CopyTo(payload, 1);
        // PercentageUsed = 12% -> Remaining = 88%
        payload[5] = 12;
        // DataUnitsWritten = 250_000_000 * 512_000 bytes = 128.0 TB
        BitConverter.GetBytes(250_000_000UL).CopyTo(payload, 48);
        // PowerOnHours = 1234
        BitConverter.GetBytes(1234UL).CopyTo(payload, 128);

        var info = SsdTelemetryService.ParseNvmeHealthLogPayload("PhysicalDrive0", "Synthetic NVMe", payload);
        Assert.NotNull(info);
        Assert.Equal(45, info!.TemperatureC);
        Assert.Equal(12, info.PercentageUsed);
        Assert.Equal(88, info.RemainingPercent);
        Assert.NotNull(info.WrittenTb);
        Assert.InRange(info.WrittenTb!.Value, 127.9, 128.1);
        Assert.Equal(1234UL, info.PowerOnHours);

        string suffix = SsdTelemetryService.FormatHealthSuffix(info);
        Assert.Contains("88%", suffix);
        Assert.Contains("128.0", suffix);
        Assert.DoesNotContain("TBW", suffix, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("45 °C", suffix);
    }

    [Fact]
    public void A6_AlertCooldown_PreventsSpam()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Assert.True(SsdTelemetryService.ShouldEmitAlert(map, "drv0", 10_000, 60_000));
        Assert.False(SsdTelemetryService.ShouldEmitAlert(map, "drv0", 30_000, 60_000));
        Assert.True(SsdTelemetryService.ShouldEmitAlert(map, "drv1", 30_000, 60_000));
        Assert.True(SsdTelemetryService.ShouldEmitAlert(map, "drv0", 70_001, 60_000));
    }

    [Fact]
    public void A11_AppIconFile_ContainsAllExpectedPngFrames()
    {
        string icoPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Assets", "MagicTray.ico");
        icoPath = Path.GetFullPath(icoPath);
        Assert.True(File.Exists(icoPath), $"Missing icon file: {icoPath}");

        byte[] data = File.ReadAllBytes(icoPath);
        Assert.True(data.Length > 1000);
        Assert.Equal(0, BitConverter.ToUInt16(data, 0));
        Assert.Equal(1, BitConverter.ToUInt16(data, 2));
        ushort count = BitConverter.ToUInt16(data, 4);
        Assert.Equal(7, count);

        var sizes = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            int entryOff = 6 + i * 16;
            int w = data[entryOff] == 0 ? 256 : data[entryOff];
            int h = data[entryOff + 1] == 0 ? 256 : data[entryOff + 1];
            Assert.Equal(w, h);
            sizes.Add(w);
        }
        foreach (int expected in new[] { 16, 24, 32, 48, 64, 128, 256 })
            Assert.Contains(expected, sizes);
    }

    [Fact]
    public void Display_FilterCanonicalRefreshRates_RemovesNtscDuplicates()
    {
        var filtered = GpuController.FilterCanonicalRefreshRates([30, 59, 60, 119, 120, 165, 239, 240]);
        Assert.Equal([60, 120, 165, 240], filtered);

        var onlyNtsc = GpuController.FilterCanonicalRefreshRates([59, 119]);
        Assert.Equal([59, 119], onlyNtsc);
    }

    [Fact]
    public void DisplayColorManager_ProtectsBuiltInProfilesFromDeletion()
    {
        Assert.True(ExtendedTools.DisplayColorManager.IsProtectedBuiltInProfileName("HonorsRGB.icc"));
        Assert.True(ExtendedTools.DisplayColorManager.IsProtectedBuiltInProfileName("HonorP3.icc"));
        Assert.True(ExtendedTools.DisplayColorManager.IsProtectedBuiltInProfileName("HonorNative.icc"));
        Assert.True(ExtendedTools.DisplayColorManager.IsProtectedBuiltInProfileName("notebookcheck.icm"));
        Assert.False(ExtendedTools.DisplayColorManager.IsProtectedBuiltInProfileName("MyCustomCalib.icc"));
    }

    [Fact]
    public void FnP_0x2A6DecisionMatrix_AndCycleSlotResolver_WorkCleanly()
    {
        Assert.Equal(
            PowerModeEventService.FnP0x2A6Action.ConfirmedMode,
            PowerModeEventService.ResolveFnP0x2A6Decision(0, 1, canEnablePerformance: true, isFiveMode: false, out bool perf1));
        Assert.True(perf1);

        Assert.Equal(
            PowerModeEventService.FnP0x2A6Action.Rejected,
            PowerModeEventService.ResolveFnP0x2A6Decision(0, 0, canEnablePerformance: false, isFiveMode: false, out bool perf2));
        Assert.False(perf2);

        Assert.Equal(
            PowerModeEventService.FnP0x2A6Action.Rejected,
            PowerModeEventService.ResolveFnP0x2A6Decision(0, null, canEnablePerformance: false, isFiveMode: false, out _));

        Assert.Equal(
            PowerModeEventService.FnP0x2A6Action.SyncRequired,
            PowerModeEventService.ResolveFnP0x2A6Decision(0, null, canEnablePerformance: true, isFiveMode: false, out _));

        Assert.Equal(2, MagicTrayContext.ResolveNextCycleSlot("0,1,2", 1, _ => true));
        Assert.Equal(0, MagicTrayContext.ResolveNextCycleSlot("0,1,2", 2, _ => true));
        Assert.Equal(1, MagicTrayContext.ResolveNextCycleSlot("0,1,2", 0, idx => idx != 2));

        BiosPowerModeController.SuppressFnPEventWindow(2000);
        Assert.True(BiosPowerModeController.IsFnPEventSuppressed());
        BiosPowerModeController.SuppressFnPEventWindow(0);
    }
}
