// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
using Xunit;

namespace MagicTray.Tests;

public sealed class V174PatchTests
{
    [Fact]
    public void IsHealthyHighPowerThermalCeiling_SupportsUniversalThinAndLightLaptops_AndRejectsDustyThrottling()
    {
        // BRI-XX profile: 45 W AMD Ryzen 7 8845HS @ 100 °C, 0.1% drop, 110.8% base clock, -50 °C cool-down.
        var briSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            briSamples.Add(new ThermalSamplePoint(s, false, 100, 45.0, 4.21, 100, 3800, 3700, 70, 30, 0, s <= 6 ? 1024.0 : 1023.0));
        for (int s = 13; s <= 32; s++)
            briSamples.Add(new ThermalSamplePoint(s, true, 50, 8.0, 1.80, 5, 2200, 2100, 35, 30, 0, 0));

        var briRes = LaptopCheckupService.AnalyzeCoolingSamples(
            briSamples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 3.80);

        Assert.True(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(briRes));
        Assert.Equal(CoolingVerdict.Normal, briRes.Verdict);
        Assert.Equal(80, briRes.CoolingScore);

        // FRI-HXX profile: 31.7 W ultrabook Ryzen 7 7840HS @ 100 °C, 0% drop, 95% base clock, -59 °C cool-down.
        var friSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            friSamples.Add(new ThermalSamplePoint(s, false, 100, 31.7, 3.61, 100, 3600, 3500, 70, 30, 0, 886.6));
        for (int s = 13; s <= 32; s++)
            friSamples.Add(new ThermalSamplePoint(s, true, 41, 6.0, 1.60, 5, 2000, 1950, 32, 30, 0, 0));

        var friRes = LaptopCheckupService.AnalyzeCoolingSamples(
            friSamples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 3.80);

        Assert.True(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(friRes));
        Assert.Equal(CoolingVerdict.Normal, friRes.Verdict);
        Assert.Equal(80, friRes.CoolingScore);

        // Healthy low-watt ultrabook (18 W, fast cool-down, steady clock) now qualifies cleanly.
        Assert.True(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(
            ThermalLoadProfile.AllCoreCooling, 100, 98, 0.5, 95.0, 18.0, 40, 20));
        // Weak cool-down (< 33% recovery) at 100 °C must NOT qualify for healthy thermal ceiling.
        Assert.False(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(
            ThermalLoadProfile.AllCoreCooling, 100, 100, 0.5, 95.0, 22.0, 15, 20));
        // >= 5% drop at 35 W must NOT qualify for efficiency ceiling path.
        Assert.False(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(
            ThermalLoadProfile.AllCoreCooling, 100, 100, 6.0, 96.0, 35.0, 35, 20));
        // Weak cool-down (< 20 °C) at 40 W must NOT qualify for efficiency ceiling path.
        Assert.False(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(
            ThermalLoadProfile.AllCoreCooling, 100, 100, 0.5, 98.0, 40.0, 15, 20));

        var dustySamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            dustySamples.Add(new ThermalSamplePoint(s, false, 100, 35.0, 3.60, 100, 3600, 3500, 70, 30, 0, s <= 6 ? 900.0 : 810.0));
        for (int s = 13; s <= 32; s++)
            dustySamples.Add(new ThermalSamplePoint(s, true, 88, 8.0, 1.60, 5, 2200, 2100, 40, 30, 0, 0));

        var dustyRes = LaptopCheckupService.AnalyzeCoolingSamples(
            dustySamples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 3.80);

        Assert.False(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(dustyRes));
        Assert.Equal(CoolingVerdict.ThermalThrottling, dustyRes.Verdict);
        Assert.True((dustyRes.CoolingScore ?? 100) <= 72);
    }

    [Fact]
    public void SelectPreferredMonitorValue_PrefersBuiltInBrightnessPanel_EvenWhenLidClosed()
    {
        var candidates = new List<(string InstanceName, bool Active, string Value)>
        {
            (@"DISPLAY\DEL419A\5&1234&0&UID4352_0", true, "DELL-EXT"),
            (@"DISPLAY\BOE0C97\4&1234&0&UID8388688_0", false, "BOE-INTERNAL")
        };

        string? picked = HardwarePassportCollector.SelectPreferredMonitorValue(
            candidates,
            [@"DISPLAY\BOE0C97\4&1234&0&UID8388688_0"]);
        Assert.Equal("BOE-INTERNAL", picked);

        // Desktop fallback (no built-in WmiMonitorBrightness instance): returns active external monitor.
        string? desktopPicked = HardwarePassportCollector.SelectPreferredMonitorValue(candidates, []);
        Assert.Equal("DELL-EXT", desktopPicked);
    }

    [Fact]
    public void UpdatesAndDrivers_VendorCatalogGateAndTrayLabels_WorkForHonorHuaweiAndGeneric()
    {
        var honorProfile = new HardwareProfile(
            "DRA-XX", "DRA-XX", "Intel Core Ultra 7 155H", CpuVendor.Intel, IntegratedGpuVendor.Intel,
            HasDiscreteNvidiaGpu: true, IsHonorDevice: true, HasHonorWmi: true,
            HasGoodixTouchpad: false, HasSpatialAudioApo: false, HasMagneticCamera: false,
            MinRefreshHz: 60, MaxRefreshHz: 165, Archetype: HonorArchetype.FlagshipNvidiaDgpu,
            Vendor: LaptopVendor.Honor);

        var huaweiProfile = new HardwareProfile(
            "MRG-XX", "MRG-XX", "Intel Core i7-1360P", CpuVendor.Intel, IntegratedGpuVendor.Intel,
            HasDiscreteNvidiaGpu: false, IsHonorDevice: false, HasHonorWmi: true,
            HasGoodixTouchpad: false, HasSpatialAudioApo: false, HasMagneticCamera: false,
            MinRefreshHz: 60, MaxRefreshHz: 120, Archetype: HonorArchetype.FlagshipIntelIgpu,
            Vendor: LaptopVendor.Huawei);

        var genericProfile = new HardwareProfile(
            "GENERIC-PC", "BOARD", "AMD Ryzen 7 7840HS", CpuVendor.Amd, IntegratedGpuVendor.Amd,
            HasDiscreteNvidiaGpu: false, IsHonorDevice: false, HasHonorWmi: false,
            HasGoodixTouchpad: false, HasSpatialAudioApo: false, HasMagneticCamera: false,
            MinRefreshHz: 60, MaxRefreshHz: 60, Archetype: HonorArchetype.GenericWindowsLaptop,
            Vendor: LaptopVendor.Generic);

        Assert.True(DriverManagerForm.ShouldScanVendorDriverCatalog(honorProfile));
        Assert.True(DriverManagerForm.ShouldScanVendorDriverCatalog(huaweiProfile));
        Assert.False(DriverManagerForm.ShouldScanVendorDriverCatalog(genericProfile));

        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            var ruItem = TrayMenuVisibility.Sections.Single(x => x.Id == "drivers");
            Assert.Equal("Обновления и драйверы", L.T(ruItem.Ru, ruItem.En, ruItem.Zh));
            var ruQuick = TrayMenuVisibility.QuickHeaderOptions.Single(x => x.Id == "drivers");
            Assert.Equal("Обновления и драйверы", L.T(ruQuick.Ru, ruQuick.En, ruQuick.Zh));

            L.OverrideForTests = AppLanguage.English;
            Assert.Equal("Updates & Drivers", L.T(ruItem.Ru, ruItem.En, ruItem.Zh));
            Assert.Equal("Updates & Drivers", L.T(ruQuick.Ru, ruQuick.En, ruQuick.Zh));
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }
}
