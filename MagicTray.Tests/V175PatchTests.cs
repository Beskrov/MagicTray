// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
using Xunit;

namespace MagicTray.Tests;

public sealed class V175PatchTests
{
    [Fact]
    public void ComputeCoolingScore_SmoothMonotonicAcross78To101C_NoInversionAt95C()
    {
        int[] temps = [78, 85, 90, 94, 95, 100, 101];
        int prevScore = 101;
        foreach (int t in temps)
        {
            int score = LaptopCheckupService.ComputeCoolingScore(
                ThermalLoadProfile.AllCoreCooling,
                peakCpuTempC: t,
                sustainedCpuTempC: t,
                peakGpuTempC: null,
                cpuThroughputDropPercent: 0.2,
                gpuThroughputDropPercent: null,
                cpuBaseClockPercent: 110.0,
                gpuTgpPercent: null,
                coolDownDropC: Math.Max(20, (int)Math.Round((t - 40) * 0.70)),
                coolDownDurationSeconds: 20,
                batteryDrainedOnAc: false,
                thermalAutoStopped: false,
                fanAsymmetry: false,
                fansNotSpinning: false,
                gpuTdrDetected: false,
                sustainedCpuWatts: 65.0);

            Assert.True(score <= prevScore, $"Expected monotonic score at {t} °C (got {score} > previous {prevScore}).");
            prevScore = score;
        }
    }

    [Fact]
    public void AnalyzeCoolingSamples_Brief100CPeakOnCoolPlateau_IsNormalNotThrottling()
    {
        var samples = new List<ThermalSamplePoint>();
        samples.Add(new ThermalSamplePoint(1, false, 100, 65.0, 3.80, 100, 3600, 3500, 65, 30, 0, 900.0));
        for (int s = 2; s <= 12; s++)
            samples.Add(new ThermalSamplePoint(s, false, 86, 65.0, 3.80, 100, 3800, 3700, 65, 30, 0, 900.0));
        for (int s = 13; s <= 32; s++)
            samples.Add(new ThermalSamplePoint(s, true, 48, 8.0, 1.50, 5, 2200, 2100, 35, 30, 0, 0));

        var res = LaptopCheckupService.AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 2.40);

        Assert.Equal(CoolingVerdict.Normal, res.Verdict);
        Assert.InRange(res.CoolingScore ?? 0, 90, 96);
    }

    [Fact]
    public void ShouldPenalizeGpuTgp_SkipsCoolVoltageWall_AndPenalizesHotOrStarvedGpu()
    {
        // Cool RTX 4060 140W hitting NVIDIA voltage wall (~102W = 73% TGP at 72 °C): no penalty.
        Assert.False(LaptopCheckupService.ShouldPenalizeGpuTgp(73.0, 72, 0.0, false));
        int coolVoltageWall = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, null, null, 72,
            null, 0.0, null, 73.0, 20, 20,
            false, false, false, false, false,
            avgGpuTempC: 72, gpuTargetIsDiscrete: true, onAcPower: true);
        Assert.Equal(100, coolVoltageWall);

        // Hot GPU (85 °C) stuck at 65% TGP IS penalized.
        Assert.True(LaptopCheckupService.ShouldPenalizeGpuTgp(65.0, 85, 0.0, false));
        // Severely starved GPU (< 60% TGP) IS penalized even if cool.
        Assert.True(LaptopCheckupService.ShouldPenalizeGpuTgp(52.0, 70, 0.0, false));
    }

    [Fact]
    public void AnalyzeCoolingSamples_NoWattSensorAndHealthyUltrabook_AreNormal_CloggedHeatsinkIsThrottling()
    {
        // Missing watt sensor (null), 99 °C, 0% drop, -45 °C cool-down -> Normal.
        var noWattSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            noWattSamples.Add(new ThermalSamplePoint(s, false, 99, null, 3.60, 100, 3800, 3700, 70, 30, 0, 900.0));
        for (int s = 13; s <= 32; s++)
            noWattSamples.Add(new ThermalSamplePoint(s, true, 54, null, 1.50, 5, 2200, 2100, 35, 30, 0, 0));
        var noWattRes = LaptopCheckupService.AnalyzeCoolingSamples(
            noWattSamples, ThermalLoadProfile.AllCoreCooling, 120, 20, true, true, 80, 80, true, false, cpuBaseClockGhz: 3.20);
        Assert.Equal(CoolingVerdict.Normal, noWattRes.Verdict);
        Assert.True(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(noWattRes));

        // Clogged heatsink: same 99 °C load but weak cool-down (-18 °C = 33% recovery on 45 °C base) -> ThermalThrottling & penalized below healthy ceiling.
        var cloggedSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            cloggedSamples.Add(new ThermalSamplePoint(s, false, 99, 35.0, 3.60, 100, 4200, 4100, 70, 30, 0, 900.0));
        for (int s = 13; s <= 32; s++)
            cloggedSamples.Add(new ThermalSamplePoint(s, true, 81, 8.0, 1.50, 5, 2600, 2500, 40, 30, 0, 0));
        var cloggedRes = LaptopCheckupService.AnalyzeCoolingSamples(
            cloggedSamples, ThermalLoadProfile.AllCoreCooling, 120, 20, true, true, 80, 80, true, false, cpuBaseClockGhz: 3.20);
        Assert.Equal(CoolingVerdict.ThermalThrottling, cloggedRes.Verdict);
        Assert.True((cloggedRes.CoolingScore ?? 100) < (noWattRes.CoolingScore ?? 0));
    }

    [Fact]
    public void CombineCoolingScores_MatchesLeaderboardEntriesAndEnforcesSafetyFloor()
    {
        // Live leaderboard entries (CoolingScore v3 smooth blend):
        Assert.Equal(86, LaptopCheckupService.CombineCoolingScores(82, 100)); // FRI-HXX & DRA-XX iGPU
        Assert.Equal(84, LaptopCheckupService.CombineCoolingScores(82, 90));  // BRI-XX wlatcher
        Assert.Equal(83, LaptopCheckupService.CombineCoolingScores(82, 88));  // DRA-XX dGPU (#4 & #6)
        Assert.Equal(84, LaptopCheckupService.CombineCoolingScores(80, 100)); // Smooth weight w=0.1875

        // Critical safety floor below 65: strictly returns min.
        Assert.Equal(55, LaptopCheckupService.CombineCoolingScores(97, 55));
        Assert.Equal(55, LaptopCheckupService.CombineCoolingScores(55, 97));
    }
}
