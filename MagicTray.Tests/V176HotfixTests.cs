// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Forms;
using Xunit;

namespace MagicTray.Tests;

public sealed class V176HotfixTests
{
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

    private static ThermalLoadTestResult MakeResult(
        ThermalLoadProfile profile,
        bool isDiscrete = false,
        int? cpuMed = 95,
        int? cpuPeak = 98,
        int? gpuMed = 78,
        int? gpuPeak = 80,
        double? cpuDrop = 0.0,
        double? gpuDrop = 0.0,
        int? coolDrop = 35,
        int coolDur = 20,
        int? coolingScore = 84,
        bool onAc = true,
        string powerMode = "Performance",
        int durSec = 120,
        int? cpuSc = null,
        int? cpuMc = 10000,
        int? gpuScore = null,
        int? initialCpu = 44,
        int? initialGpu = 41,
        int? startBiosRaw = 1)
    {
        bool isCpu = profile != ThermalLoadProfile.GpuD3d11;
        bool isGpu = profile is ThermalLoadProfile.GpuD3d11 or ThermalLoadProfile.CpuAndGpu;
        return new ThermalLoadTestResult(
            DurationSeconds: durSec,
            IdleCpuTempC: initialCpu,
            PeakCpuTempC: isCpu ? cpuPeak : null,
            EndCpuTempC: isCpu ? cpuMed : null,
            RamPeakTempC: null,
            Fan1MaxRpm: 4600,
            Fan2MaxRpm: 4550,
            ScoreMopsPerSec: isCpu ? 1000 : 0,
            OnAcPower: onAc,
            BatteryDrainedOnAc: false,
            BatteryDeltaPercent: 0,
            CompletedFullDuration: true,
            SustainedCpuTempC: isCpu ? cpuMed : null,
            CoolDownEndCpuTempC: isCpu && cpuPeak.HasValue && coolDrop.HasValue ? cpuPeak.Value - coolDrop.Value : null,
            CoolDownDropC: profile == ThermalLoadProfile.SingleCore ? null : coolDrop,
            CoolDownDurationSeconds: profile == ThermalLoadProfile.SingleCore ? 0 : coolDur,
            PeakCpuWatts: isCpu ? 48.0 : null,
            SustainedCpuWatts: isCpu ? 45.0 : null,
            PeakCpuGhz: isCpu ? 4.2 : null,
            SustainedCpuGhz: isCpu ? 4.1 : null,
            ThroughputDropPercent: isCpu && profile != ThermalLoadProfile.SingleCore ? cpuDrop : null,
            FanPwmMaxPercent: 84,
            LoadProfile: profile,
            Verdict: CoolingVerdict.Normal,
            PeakGpuTempC: isGpu ? gpuPeak : null,
            GpuThroughputDropPercent: isGpu ? gpuDrop : null,
            GpuAdapterName: isGpu ? (isDiscrete ? "NVIDIA GeForce RTX 4060 Laptop GPU" : "AMD Radeon 780M Graphics") : null,
            CpuBaseClockGhz: isCpu ? 3.8 : null,
            CpuBaseClockPercent: isCpu ? 107.9 : null,
            CpuScore: isCpu ? (profile == ThermalLoadProfile.SingleCore ? cpuSc : cpuMc) : null,
            AvgGpuWatts: isGpu ? (isDiscrete ? 105.0 : 38.0) : null,
            PeakGpuWatts: isGpu ? (isDiscrete ? 115.0 : 48.0) : null,
            GpuPowerLimitWatts: isGpu && isDiscrete ? 115.0 : null,
            GpuTgpPercent: isGpu && isDiscrete ? 91.3 : null,
            GpuScore: isGpu ? (gpuScore ?? (profile == ThermalLoadProfile.GpuD3d11 ? 10000 : null)) : null,
            PowerModeLabel: powerMode,
            InitialCpuTempC: initialCpu,
            InitialGpuTempC: initialGpu,
            AvgGpuTempC: isGpu ? gpuMed : null,
            CoolingScore: profile == ThermalLoadProfile.SingleCore ? null : coolingScore,
            GpuTargetIsDiscrete: isGpu ? isDiscrete : null,
            CpuSingleScore: cpuSc,
            CpuMultiScore: profile == ThermalLoadProfile.SingleCore ? null : (isCpu ? cpuMc : null),
            CpuWarmupDropPercent: isCpu && profile != ThermalLoadProfile.SingleCore ? 3.2 : null,
            GpuWarmupDropPercent: isGpu ? 1.8 : null,
            StartBiosPowerModeRawCode: startBiosRaw);
    }

    // -------------------------------------------------------------------------
    // 1. Two original v1.7.6 bugfixes: [device] SMBIOS corruption & start BIOS raw code
    // -------------------------------------------------------------------------

    [Fact]
    public void NormalizeSmbiosLabel_DoesNotCorruptFamilyWithMachineName_ButStillStripsPii()
    {
        // Even if the user's Windows PC hostname happens to match a word in SystemFamily (e.g. "MagicBook"),
        // NormalizeSmbiosLabel / SanitizeHardwareIdentity must never turn "HONOR MagicBook" into "HONOR [device]".
        string machine = Environment.MachineName;
        string familyContainingMachine = $"HONOR {machine}";
        string normalized = LaptopCheckupService.NormalizeSmbiosLabel(familyContainingMachine);
        Assert.DoesNotContain("[device]", normalized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(machine, normalized, StringComparison.OrdinalIgnoreCase);

        // Real PII (profile paths, GUIDs, usernames) must still be redacted.
        string dirty = @"HONOR MagicBook C:\Users\SecretUser\Desktop {12345678-1234-1234-1234-1234567890ab}";
        string cleaned = LaptopCheckupService.NormalizeSmbiosLabel(dirty, userNameOverride: "SecretUser");
        Assert.DoesNotContain("SecretUser", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[profile]", cleaned);
        Assert.Contains("[id]", cleaned);

        // General SanitizeReportText still redacts MachineName when redactMachineName=true (default).
        string general = LaptopCheckupService.SanitizeReportText("Host is MagicBook here", machineNameOverride: "MagicBook");
        Assert.Contains("[device]", general);

        // Universal SanitizeHardwareIdentity: NEVER turns ANY factory laptop/model/brand name (XWC-P, Katana, ThinkBook,
        // MagicBook-14, Ryzen, etc.) into "[device]", while STILL stripping usernames, profile paths, GUIDs, MACs, IPs, and serials.
        Assert.Equal("AMD Ryzen 7 8845HS", LaptopCheckupService.SanitizeHardwareIdentity("AMD Ryzen 7 8845HS", machineNameOverride: "Ryzen"));
        Assert.Equal("HONOR MagicBook (XWC-P)", LaptopCheckupService.SanitizeHardwareIdentity("HONOR MagicBook (XWC-P)", machineNameOverride: "XWC-P"));
        Assert.Equal("MSI Katana 15 B13V", LaptopCheckupService.SanitizeHardwareIdentity("MSI Katana 15 B13V", machineNameOverride: "Katana"));
        Assert.Equal("Lenovo ThinkBook 14 G6", LaptopCheckupService.SanitizeHardwareIdentity("Lenovo ThinkBook 14 G6", machineNameOverride: "ThinkBook"));
        Assert.DoesNotContain("SecretUser", LaptopCheckupService.SanitizeHardwareIdentity(@"HONOR XWC-P C:\Users\SecretUser\file", userNameOverride: "SecretUser", machineNameOverride: "XWC-P"));
    }

    [Fact]
    public void BuildLeaderboardCompatibilityDiagnostics_UsesStartBiosRawCodeFromRun()
    {
        int? prevCode = HardwareSettings.ActiveBiosPowerModeCode;
        try
        {
            // Simulate user switching back to Smart (0x00) AFTER the Performance (0x01) benchmark finished.
            HardwareSettings.ActiveBiosPowerModeCode = 0x00;

            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
            {
                IsLaptop = true,
                SystemVendor = "HONOR",
                SystemModel = "XWC-P",
                SystemFamily = "HONOR MagicBook"
            };
            var state = new LaptopCheckupState(snap);
            var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, powerMode: "Performance", startBiosRaw: 0x01);
            var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, powerMode: "Performance", startBiosRaw: 0x01);
            state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
            state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
            state.ThermalResult = gpuRun;

            var payload = LaptopCheckupService.BuildLeaderboardPayload(state, machineNameOverride: "MagicBook");
            Assert.Equal("HONOR MagicBook", payload.SystemFamily);

            string diag = LaptopCheckupService.BuildLeaderboardCompatibilityDiagnostics(state, payload, machineNameOverride: "MagicBook");
            Assert.Contains("Family: HONOR MagicBook", diag);
            Assert.DoesNotContain("[device]", diag);
            Assert.Contains("raw=0x01, label=Performance", diag);
        }
        finally
        {
            HardwareSettings.ActiveBiosPowerModeCode = prevCode;
        }
    }

    // -------------------------------------------------------------------------
    // 2. CoolingScore v3: All 8 live entries + 5 boundary cases + Combine monotonicity
    // -------------------------------------------------------------------------

    [Theory]
    // 9 real leaderboard runs (baseTemp=45 when initialTempC=null):
    [InlineData(103, 108, 0.7, 80, 80, 0.0, true, 30, 83)]  // #12 JxSerJ DRB-P (C:80, G:94 -> 83)
    [InlineData(70, 72, 1.2, 89, 99, 12.3, false, 34, 88)]  // #11 QAMaxim BRI-XX (C:100, G:84 -> 88)
    [InlineData(100, 100, 0.0, 75, 77, 0.3, false, 59, 86)] // #3 Beskrov FRI-HXX (C:82, G:100 -> 86)
    [InlineData(101, 101, 0.0, 84, 85, 0.0, false, 39, 86)] // #5 Beskrov DRA-XX iGPU (C:82, G:100 -> 86)
    [InlineData(100, 100, 0.1, 93, 96, 0.3, false, 50, 84)] // #7 wlatcher BRI-XX (C:82, G:90 -> 84)
    [InlineData(101, 101, 0.0, 84, 86, 0.9, true, 35, 83)]  // #4/#6 Beskrov DRA-XX RTX (C:82, G:88 -> 83)
    [InlineData(106, 106, 0.0, 71, 72, 1.7, false, 24, 82)] // #9 Eclipsot XWC-P (C:78, G:100 -> 82)
    [InlineData(100, 100, 1.3, 99, 102, 0.0, false, 39, 77)] // #8 gimrock BRI-XX (C:82, G:76 -> 77)
    public void CoolingScoreV3_MatchesAllLiveLeaderboardReferenceScores(
        int cpuMed, int cpuPeak, double cpuDrop,
        int gpuMed, int gpuPeak, double gpuDrop, bool isDiscrete,
        int coolDrop, int expectedCombined)
    {
        int c = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.AllCoreCooling, cpuPeak, cpuMed, null, cpuDrop, null, 100.0, null,
            coolDrop, 20, false, false, false, false, false, initialTempC: 45);
        int g = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, null, null, gpuPeak, null, gpuDrop, null, null,
            coolDrop, 20, false, false, false, false, false, avgGpuTempC: gpuMed, gpuTargetIsDiscrete: isDiscrete, initialTempC: 45);
        int? combined = LaptopCheckupService.CombineCoolingScores(c, g);
        Assert.Equal(expectedCombined, combined);
    }

    [Fact]
    public void CoolingScoreV3_MatchesAllFiveBoundaryCases()
    {
        // 1) Cool laptop 74/68 -> 100
        int c1 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.AllCoreCooling, 74, 74, null, 0, null, 105, null, null, 0, false, false, false, false, false, initialTempC: 45);
        int g1 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.GpuD3d11, null, null, 68, null, 0, null, null, null, 0, false, false, false, false, false, avgGpuTempC: 68, gpuTargetIsDiscrete: true, initialTempC: 45);
        Assert.Equal(100, LaptopCheckupService.CombineCoolingScores(c1, g1));

        // 2) Hot RTX 95/87 -> 79 (C:86, G:78)
        int c2 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.AllCoreCooling, 95, 95, null, 0, null, 105, null, null, 0, false, false, false, false, false, initialTempC: 45);
        int g2 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.GpuD3d11, null, null, 87, null, 0, null, null, null, 0, false, false, false, false, false, avgGpuTempC: 87, gpuTargetIsDiscrete: true, initialTempC: 45);
        Assert.Equal(86, c2);
        Assert.Equal(78, g2);
        Assert.Equal(79, LaptopCheckupService.CombineCoolingScores(c2, g2));

        // 3) Boiling RTX 95/90 + 8% drop -> 64 (C:86, G:64)
        int g3 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.GpuD3d11, null, null, 90, null, 8.0, null, null, null, 0, false, false, false, false, false, avgGpuTempC: 90, gpuTargetIsDiscrete: true, initialTempC: 45);
        Assert.Equal(64, g3);
        Assert.Equal(64, LaptopCheckupService.CombineCoolingScores(c2, g3));

        // 4) Throttling CPU 100 + 15% drop + coolDown -12C -> 64
        int c4 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.AllCoreCooling, 100, 100, null, 15.0, null, 100, null, 12, 20, false, false, false, false, false, initialTempC: 45);
        Assert.Equal(64, c4);

        // 5) Overheated CPU 110 -> 66
        int c5 = LaptopCheckupService.ComputeCoolingScore(ThermalLoadProfile.AllCoreCooling, 110, 110, null, 0, null, 100, null, null, 0, false, false, false, false, false, initialTempC: 45);
        Assert.Equal(66, c5);
    }

    [Fact]
    public void CombineCoolingScores_IsSmoothAndMonotonicAcross64To66Boundary()
    {
        int prev = -1;
        for (int min = 50; min <= 100; min++)
        {
            int combined = LaptopCheckupService.CombineCoolingScores(min, 100)!.Value;
            if (prev >= 0)
            {
                Assert.True(combined >= prev, $"Not monotonic at min={min}: {combined} < {prev}");
                Assert.True(combined - prev <= 2, $"Jump too large at min={min}: {prev} -> {combined}");
            }
            prev = combined;
        }
        Assert.Equal(64, LaptopCheckupService.CombineCoolingScores(64, 100));
        Assert.Equal(65, LaptopCheckupService.CombineCoolingScores(65, 100));
        Assert.Equal(66, LaptopCheckupService.CombineCoolingScores(66, 100));
    }

    // -------------------------------------------------------------------------
    // 3. Combined CPU+GPU physics & 3-stage diagnosis
    // -------------------------------------------------------------------------

    [Fact]
    public void CpuAndGpuSoak_SkipsTgpPenalty_Uses70PctBaseClockFloor_AndNoDoublePenaltyOnIgpu()
    {
        // Dynamic Boost / SmartShift: GPU at 65% TGP, CPU at 82% base clock -> ZERO TGP/base-clock penalty in CpuAndGpu!
        int dgpuComboClean = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.CpuAndGpu, 92, 90, 82, 0, 0,
            cpuBaseClockPercent: 82.0, gpuTgpPercent: 65.0,
            coolDownDropC: 35, coolDownDurationSeconds: 20,
            false, false, false, false, false,
            avgGpuTempC: 80, gpuTargetIsDiscrete: true, initialTempC: 45);
        int dgpuComboFull = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.CpuAndGpu, 92, 90, 82, 0, 0,
            cpuBaseClockPercent: 105.0, gpuTgpPercent: 100.0,
            coolDownDropC: 35, coolDownDurationSeconds: 20,
            false, false, false, false, false,
            avgGpuTempC: 80, gpuTargetIsDiscrete: true, initialTempC: 45);
        Assert.Equal(dgpuComboFull, dgpuComboClean);

        // Catastrophic CPU collapse (55% base clock) IS penalized even in CpuAndGpu.
        int dgpuComboCollapsed = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.CpuAndGpu, 92, 90, 82, 0, 0,
            cpuBaseClockPercent: 55.0, gpuTgpPercent: 65.0,
            coolDownDropC: 35, coolDownDurationSeconds: 20,
            false, false, false, false, false,
            avgGpuTempC: 80, gpuTargetIsDiscrete: true, initialTempC: 45);
        Assert.True(dgpuComboCollapsed < dgpuComboClean - 6);

        // Single-die CPU+iGPU at 95C/93C must NOT add +0.25 double penalty for the same die!
        int igpuCombo = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.CpuAndGpu, 95, 95, 93, 0, 0, 95.0, null,
            35, 20, false, false, false, false, false,
            avgGpuTempC: 93, gpuTargetIsDiscrete: false, initialTempC: 45);
        // cpuPen(95)=13.6, igpuPen(93)=9.9 -> max(13.6, 9.9)=13.6 -> 86
        Assert.Equal(86, igpuCombo);
    }

    [Fact]
    public void EvaluateComboCoolingRunDiagnosis_ModernThresholds_HealthyVsDegraded()
    {
        // Healthy modern laptop: 100C CPU, 84C dGPU, 93C iGPU -> Healthy
        var cpuOk = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMed: 100, cpuPeak: 100, coolDrop: 38);
        var dgpuOk = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuMed: 84, gpuPeak: 85, coolDrop: 32);
        var comboDgpuOk = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 98, cpuPeak: 100, gpuMed: 83, gpuPeak: 85, coolDrop: 35);
        var diagDgpu = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(cpuOk, dgpuOk, comboDgpuOk);
        Assert.Equal(ComboCoolingDiagnosisKind.Healthy, diagDgpu.Kind);

        var igpuOk = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuMed: 93, gpuPeak: 96, coolDrop: 38);
        var comboIgpuOk = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: false, cpuMed: 98, cpuPeak: 100, gpuMed: 93, gpuPeak: 96, coolDrop: 36);
        Assert.Equal(ComboCoolingDiagnosisKind.Healthy, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(cpuOk, igpuOk, comboIgpuOk).Kind);

        // Degraded iGPU 99C -> SingleChipGpu
        var igpuHot = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuMed: 99, gpuPeak: 102, coolDrop: 35);
        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipGpu, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(cpuOk, igpuHot, comboIgpuOk).Kind);

        // Degraded dGPU 87C -> SingleChipGpu
        var dgpuHot = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuMed: 87, gpuPeak: 89, coolDrop: 30);
        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipGpu, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(cpuOk, dgpuHot, comboDgpuOk).Kind);
    }

    // -------------------------------------------------------------------------
    // 4. All 7 user scenarios, slot compatibility, history restore, reports & pause estimate
    // -------------------------------------------------------------------------

    [Fact]
    public void CoolingScope_And_LeaderboardPayload_CoverAllScenariosAndSlotCompatibility()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR", SystemModel = "DRA-XX", SystemFamily = "HONOR MagicBook" };

        // Scenario 1: Single-Core alone -> coolingScore=null, coolingScope=null
        var stSc = new LaptopCheckupState(snap);
        var scOnly = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 1180, cpuMc: null, coolingScore: null);
        stSc.ThermalSlotResults[ThermalBaselineSlot.Cpu] = scOnly;
        stSc.ThermalResult = scOnly;
        var sumSc = LaptopCheckupService.ResolveEffectiveCoolingSummary(stSc);
        Assert.Null(sumSc.Scope);
        Assert.Null(sumSc.PrimaryScore);
        var pSc = LaptopCheckupService.BuildLeaderboardPayload(stSc);
        Assert.Null(pSc.CoolingScope);
        Assert.Null(pSc.CoolingScore);

        // Scenario 2: 3-stage Combo: Cooling (CPU -> GPU -> CPU+GPU) WITHOUT Single-Core -> BOTH scores preserved!
        var st3 = new LaptopCheckupState(snap);
        var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 11000, coolingScore: 82, coolDrop: 44);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21000, coolingScore: 88, coolDrop: 36);
        var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 30);
        st3.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        st3.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        st3.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = combRun;
        st3.ThermalResult = combRun;

        var sum3 = LaptopCheckupService.ResolveEffectiveCoolingSummary(st3);
        Assert.Equal("split", sum3.Scope);
        Assert.Equal(83, sum3.SplitScore); // Combine(82, 88) = 83 — NOT overwritten by 79!
        Assert.Equal(79, sum3.CombinedScore);

        var p3 = LaptopCheckupService.BuildLeaderboardPayload(st3);
        Assert.Equal("split", p3.CoolingScope);
        Assert.Equal(83, p3.CoolingScore);
        Assert.Equal(79, p3.CombinedCoolingScore);
        Assert.Null(p3.CpuSingleScore);
        Assert.Null(p3.ComboScore);
        Assert.Equal(44, p3.CoolDownCpuC);
        Assert.Equal(36, p3.CoolDownGpuC);
        Assert.Equal(96, p3.ComboCpuMedianC);
        Assert.Equal(82, p3.ComboGpuMedianC);
        Assert.Equal(30, p3.ComboCoolDownC);

        // Scenario 3: History roundtrip preserves split + combined + 6 combo fields!
        var histEntry = LaptopCheckupService.CreateComboHistoryEntry(null, cpuRun, gpuRun, "HONOR DRA-XX", snap, combRun);
        Assert.Equal("split", histEntry.CoolingScope);
        Assert.Equal(83, histEntry.CoolingScore);
        Assert.Equal(79, histEntry.CombinedCoolingScore);
        var pFromHist = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(histEntry, snap);
        Assert.Equal("split", pFromHist.CoolingScope);
        Assert.Equal(83, pFromHist.CoolingScore);
        Assert.Equal(79, pFromHist.CombinedCoolingScore);
        Assert.Equal(44, pFromHist.CoolDownCpuC);
        Assert.Equal(36, pFromHist.CoolDownGpuC);
        Assert.Equal(96, pFromHist.ComboCpuMedianC);
        Assert.Equal(82, pFromHist.ComboGpuMedianC);

        // Scenario 4: Incompatible slots (CPU on AC Performance, GPU on Battery Smart) MUST NOT merge into "split"!
        var stMismatch = new LaptopCheckupState(snap);
        var gpuBat = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, onAc: false, powerMode: "Smart", coolingScore: 95);
        stMismatch.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        stMismatch.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuBat;
        stMismatch.ThermalResult = gpuBat;
        var sumMismatch = LaptopCheckupService.ResolveEffectiveCoolingSummary(stMismatch);
        Assert.Equal("gpu", sumMismatch.Scope);
        Assert.True(sumMismatch.IsPartialSingleChip);
        Assert.Equal(95, sumMismatch.SplitScore);
        var pMismatch = LaptopCheckupService.BuildLeaderboardPayload(stMismatch);
        Assert.Equal("gpu", pMismatch.CoolingScope);
        Assert.Null(pMismatch.CpuMultiScore);

        // Scenario 5: Preset mismatch (Standard vs Deep) MUST NOT merge into "split"!
        var gpuDeep = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, durSec: 300, coolingScore: 88);
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(cpuRun, gpuDeep));
    }

    [Fact]
    public void EstimateBenchmarkTotalSeconds_Includes30SecondPauseBeforeCpuAndGpuStage()
    {
        // v1.7.7 unified 4-stage Full Combo (SC 20s + MC 200s + 10s + GPU 200s + 30s + CPU+GPU 200s = 660s)
        int stdSec = LaptopCheckupService.EstimateBenchmarkTotalSeconds(BenchmarkRunMode.ComboSequential, isDeep: false, hasDiscreteNvidiaGpu: true);
        Assert.Equal(660, stdSec);
        // Deep preset (internal compatibility): SC 20s + 3 * 420s + 10s + 30s = 1320s
        int deepSec = LaptopCheckupService.EstimateBenchmarkTotalSeconds(BenchmarkRunMode.ComboSequential, isDeep: true, hasDiscreteNvidiaGpu: true);
        Assert.Equal(1320, deepSec);
    }

    [Fact]
    public void ReportsAndPngCard_IncludeAppVersion_AndHonestCoolingLabels()
    {
        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            string ver = LaptopCheckupService.GetAppVersionThreePart();
            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX", SystemFamily = "HONOR MagicBook" };

            // 4-stage combo report: single 0-100 cooling score + sustained CPU+GPU watts + app version
            var stCombo = new LaptopCheckupState(snap);
            stCombo.ThermalSlotResults[ThermalBaselineSlot.Cpu] = MakeResult(ThermalLoadProfile.AllCoreCooling, coolingScore: 82);
            stCombo.ThermalSlotResults[ThermalBaselineSlot.Gpu] = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, coolingScore: 88);
            stCombo.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, coolingScore: 79) with { SustainedCpuWatts = 40.0, AvgGpuWatts = 95.0 };
            stCombo.ThermalResult = stCombo.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu];

            string txt = LaptopCheckupService.BuildPlainTextReport(stCombo);
            Assert.Contains($"MagicTray v{ver}", txt);
            Assert.Contains("83/100 (CPU → GPU) · ⚡ 135 Вт (CPU + GPU)", txt);
            Assert.DoesNotContain("79/100 (CPU + GPU)", txt);

            string html = LaptopCheckupService.BuildHtmlReport(stCombo);
            string htmlDecoded = System.Net.WebUtility.HtmlDecode(html);
            Assert.Contains($"MagicTray v{ver}", htmlDecoded);
            Assert.Contains("83/100 (CPU → GPU) · ⚡ 135 Вт (CPU + GPU)", htmlDecoded);
            Assert.DoesNotContain("79/100 (CPU + GPU)", htmlDecoded);

            // Single-chip CPU report: explicit "только CPU" + neutral gray badge (not green "ok"!)
            var stSingle = new LaptopCheckupState(snap);
            var cpuOnly = MakeResult(ThermalLoadProfile.AllCoreCooling, coolingScore: 95);
            stSingle.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuOnly;
            stSingle.ThermalResult = cpuOnly;

            string txtSingle = LaptopCheckupService.BuildPlainTextReport(stSingle);
            Assert.Contains("95/100 (только CPU)", txtSingle);
            string htmlSingle = LaptopCheckupService.BuildHtmlReport(stSingle);
            string htmlSingleDecoded = System.Net.WebUtility.HtmlDecode(htmlSingle);
            Assert.Contains("95/100 (только CPU)", htmlSingleDecoded);
            Assert.Contains("class=\"badge neutral\">Охлаждение: 95/100 (только CPU)", htmlSingleDecoded);

            using var bmp = LaptopCheckupService.RenderReportImage(stCombo);
            Assert.True(bmp.Width == 920 && bmp.Height >= 360);
        }
        finally
        {
            L.OverrideForTests = null;
        }
    }

    // -------------------------------------------------------------------------
    // 5. Update watcher 60-minute cooldown (never spams GitHub, never blocks manual checks)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ApplicationUpdateWatcher_CooldownPreventsRepeatedWizardNetworkChecks()
    {
        ApplicationUpdateWatcher.ResetStateForTests();
        try
        {
            int calls = 0;
            ApplicationUpdateWatcher.CheckOverrideForTests = _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<ApplicationUpdateCheck?>(new ApplicationUpdateCheck(new Version(1, 7, 6), null));
            };

            var first = await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60));
            Assert.Null(first);
            Assert.Equal(1, calls);

            // Second call inside 60 min must NOT hit network again.
            var second = await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60));
            Assert.Null(second);
            Assert.Equal(1, calls);

            // If Publish finds a new version (e.g. from manual Updates & Drivers check), TryCheckIfStaleAsync returns it immediately (0 extra calls).
            var upd = new ApplicationUpdate(new Version(1, 7, 7), new Uri("https://github.com/Beskrov/MagicTray/releases/latest"), new Uri("https://github.com/Beskrov/MagicTray/releases/latest"), 1024L, null);
            ApplicationUpdateWatcher.Publish(upd);
            var third = await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60));
            Assert.Equal(new Version(1, 7, 7), third?.Version);
            Assert.Equal(1, calls);
        }
        finally
        {
            ApplicationUpdateWatcher.ResetStateForTests();
        }
    }

    // -------------------------------------------------------------------------
    // 6. C# <-> Node.js HMAC byte-for-byte parity (including Scenario 2 without Single-Core)
    // -------------------------------------------------------------------------

    [Fact]
    public void LeaderboardHmac_CSharpAndNodeVerifyScript_MatchByteForByte()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var st = new LaptopCheckupState(snap);
        st.ThermalSlotResults[ThermalBaselineSlot.Cpu] = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: null, cpuMc: 12000, coolingScore: 82, coolDrop: 44);
        st.ThermalSlotResults[ThermalBaselineSlot.Gpu] = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 22000, coolingScore: 88, coolDrop: 36);
        st.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 30);
        st.ThermalResult = st.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu];

        const string secret = "test-v176-cross-hmac-key";
        var payload = LaptopCheckupService.BuildLeaderboardPayload(st, hmacKeyOverride: secret);
        Assert.Equal("1.7.7", payload.AppVersion);
        string json = LaptopCheckupService.SerializeLeaderboardCompactJson(payload);

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string scriptPath = Path.Combine(repoRoot, "scripts", "leaderboard-verify.mjs");
        Assert.True(File.Exists(scriptPath), $"Missing verifier script at {scriptPath}");

        string csCanonical = LaptopCheckupService.BuildCanonicalLeaderboardPayload(payload);
        var psi = new ProcessStartInfo("node", "--input-type=module")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        proc.StandardInput.Write($@"
import {{ buildCanonicalPayload, verifyHmacSignature, validateSubmissionPayload }} from './scripts/leaderboard-verify.mjs';
const raw = {json};
const v = validateSubmissionPayload(raw);
const s = verifyHmacSignature(raw, '{secret}');
const jsCanon = buildCanonicalPayload(raw);
console.log(JSON.stringify({{ ok: v.ok, errors: v.errors, sigStatus: s.status, verified: s.verified, jsCanon }}));
");
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(10_000), "Node verifier timed out");
        Assert.True(proc.ExitCode == 0, $"Node exited with {proc.ExitCode}: {stderr}");

        using var doc = JsonDocument.Parse(stdout.Trim());
        string jsCanon = doc.RootElement.GetProperty("jsCanon").GetString() ?? "";
        Assert.Equal(csCanonical, jsCanon);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), stdout);
        Assert.Equal("valid", doc.RootElement.GetProperty("sigStatus").GetString());
        Assert.True(doc.RootElement.GetProperty("verified").GetBoolean());
    }

    // -------------------------------------------------------------------------
    // 7. Multi-DPI 6-profile x RU/EN/ZH audit of v1.7.6 UI + optional visual screenshot capture
    // -------------------------------------------------------------------------

    [Fact]
    public void WizardCoolingCard_UpdateBanner_AndReport_CleanAcrossAll6DpiProfilesAndLanguages()
    {
        RunOnSta(() =>
        {
            var profiles = new (string Name, Rectangle WorkArea, float Scale)[]
            {
                ("1366x728_100",  new Rectangle(0, 0, 1366, 728),  1.00f),
                ("1600x900_125",  new Rectangle(0, 0, 1600, 900),  1.25f),
                ("1920x1040_150", new Rectangle(0, 0, 1920, 1040), 1.50f),
                ("2560x1560_167", new Rectangle(0, 0, 2560, 1560), 1.67f),
                ("1920x1040_175", new Rectangle(0, 0, 1920, 1040), 1.75f),
                ("3840x2100_200", new Rectangle(0, 0, 3840, 2100), 2.00f),
            };

            string? shotDir = Environment.GetEnvironmentVariable("MAGICTRAY_CAPTURE_V176_SHOTS");
            if (!string.IsNullOrWhiteSpace(shotDir))
                Directory.CreateDirectory(shotDir);

            var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 1180, cpuMc: 11400, coolingScore: 82, coolDrop: 44);
            var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21500, coolingScore: 88, coolDrop: 36);
            var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 30) with { SustainedCpuWatts = 40.0, AvgGpuWatts = 95.0 };

            foreach (AppLanguage lang in Enum.GetValues<AppLanguage>())
            {
                L.OverrideForTests = lang;
                try
                {
                    foreach (var (name, wa, scale) in profiles)
                    {
                        float? prevScale = ThemePalette.DpiScaleOverrideForTest;
                        ThemePalette.DpiScaleOverrideForTest = scale;
                        try
                        {
                            using var form = (LaptopCheckupWizardForm)LaptopCheckupWizardForm.BuildDialogForTest(
                                initialStep: 4,
                                seedStep5Results: false,
                                runMode: BenchmarkRunMode.ComboSequential,
                                hasDiscreteGpuOverride: true);
                            _ = form.Handle;
                            form.ShowUpdateBannerForTest(new Version(1, 7, 8));
                            form.PopulateSyntheticThermalStateForTest(cpuRun, gpuRun, combRun, BenchmarkRunMode.ComboSequential, targetStep: 4);
                            ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);
                            if (!string.IsNullOrWhiteSpace(shotDir))
                            {
                                form.Show();
                                Application.DoEvents();
                            }
                            else
                            {
                                form.PerformLayout();
                            }

                            // Verify unified single cooling score + sustained watts + update banner
                            var lblScope = form.Controls.Find("lblThermalCoolingScope", true).OfType<Label>().FirstOrDefault();
                            var lblWatts = form.Controls.Find("lblThermalCoolingWatts", true).OfType<Label>().FirstOrDefault();
                            var pnlUpd = form.Controls.Find("pnlWizardUpdateBanner", true).FirstOrDefault();
                            var lblUpd = form.Controls.Find("lblWizardUpdateBannerText", true).OfType<Label>().FirstOrDefault();
                            Assert.NotNull(lblScope);
                            Assert.NotNull(lblWatts);
                            Assert.NotNull(pnlUpd);
                            Assert.NotNull(lblUpd);
                            Assert.Contains("1.7.8", lblUpd!.Text, StringComparison.Ordinal);
                            Assert.True(pnlUpd!.Height > 0);
                            Assert.Equal("CPU → GPU", lblScope!.Text);
                            Assert.Contains("⚡ 135", lblWatts!.Text);

                            var issues = ThemePalette.InspectLayoutOverflow(form);
                            Assert.True(
                                issues.Count == 0,
                                $"Wizard Step4 2-scores+banner overflow [{lang}, {name}]:\n"
                                + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian && name is "1366x728_100" or "1920x1040_150" or "3840x2100_200")
                            {
                                using var bmp = new Bitmap(form.Width, form.Height);
                                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                bmp.Save(Path.Combine(shotDir, $"wizard_step4_two_scores_{name}.png"), ImageFormat.Png);
                                if (name == "1920x1040_150")
                                {
                                    form.ScrollToControlForTest("kpiCardCooling");
                                    Application.DoEvents();
                                    using var bmpCool = new Bitmap(form.Width, form.Height);
                                    form.DrawToBitmap(bmpCool, new Rectangle(0, 0, form.Width, form.Height));
                                    bmpCool.Save(Path.Combine(shotDir, "wizard_step4_cooling_card_two_scores_150.png"), ImageFormat.Png);
                                    using var cardCrop = form.CaptureControlBitmapForTest("kpiCardCooling");
                                    cardCrop?.Save(Path.Combine(shotDir, "kpi_cooling_card_two_scores_150.png"), ImageFormat.Png);
                                }
                            }

                            // Also verify single-chip gray state & Step 5 Report at key DPI scales
                            if (name is "1366x728_100" or "1920x1040_150" or "3840x2100_200")
                            {
                                form.PopulateSyntheticThermalStateForTest(cpuRun, null, null, BenchmarkRunMode.MultiCore, targetStep: 4);
                                if (!string.IsNullOrWhiteSpace(shotDir))
                                    Application.DoEvents();
                                else
                                    form.PerformLayout();
                                var lblMainScore = form.Controls.Find("lblThermalCoolingScore", true).OfType<Label>().FirstOrDefault();
                                var lblScopeSingle = form.Controls.Find("lblThermalCoolingScope", true).OfType<Label>().FirstOrDefault();
                                Assert.NotNull(lblMainScore);
                                Assert.Equal(ThemePalette.Current.MutedForeground, lblMainScore!.ForeColor);
                                Assert.Equal(LaptopCheckupService.FormatCoolingScopeLabel("cpu"), lblScopeSingle!.Text);

                                if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian && name == "1920x1040_150")
                                {
                                    form.ScrollToControlForTest("kpiCardCooling");
                                    Application.DoEvents();
                                    using var bmp = new Bitmap(form.Width, form.Height);
                                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                    bmp.Save(Path.Combine(shotDir, "wizard_step4_cooling_card_single_gray_150.png"), ImageFormat.Png);
                                    using var cardCrop = form.CaptureControlBitmapForTest("kpiCardCooling");
                                    cardCrop?.Save(Path.Combine(shotDir, "kpi_cooling_card_single_gray_150.png"), ImageFormat.Png);
                                }

                                // Step 5 Report tab with unified cooling score + sustained watts
                                form.PopulateSyntheticThermalStateForTest(cpuRun, gpuRun, combRun, BenchmarkRunMode.ComboSequential, targetStep: 5);
                                if (!string.IsNullOrWhiteSpace(shotDir))
                                    Application.DoEvents();
                                else
                                    form.PerformLayout();
                                var issuesStep5 = ThemePalette.InspectLayoutOverflow(form);
                                Assert.True(
                                    issuesStep5.Count == 0,
                                    $"Wizard Step5 Report overflow [{lang}, {name}]:\n"
                                    + string.Join("\n", issuesStep5.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                                if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian && name == "1920x1040_150")
                                {
                                    using var bmp = new Bitmap(form.Width, form.Height);
                                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                    bmp.Save(Path.Combine(shotDir, "wizard_step5_report_150.png"), ImageFormat.Png);
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(shotDir))
                                form.Hide();
                        }
                        finally
                        {
                            ThemePalette.DpiScaleOverrideForTest = prevScale;
                        }
                    }
                }
                finally
                {
                    L.OverrideForTests = null;
                }
            }

            // Capture PNG export share cards (2-scores combo + single-chip gray) when screenshot mode is enabled
            if (!string.IsNullOrWhiteSpace(shotDir))
            {
                L.OverrideForTests = AppLanguage.Russian;
                try
                {
                    var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX", SystemFamily = "HONOR MagicBook" };
                    var st2 = new LaptopCheckupState(snap);
                    st2.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
                    st2.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
                    st2.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = combRun;
                    st2.ThermalResult = combRun;
                    using (var card2 = LaptopCheckupService.RenderReportImage(st2))
                        card2.Save(Path.Combine(shotDir, "share_card_two_scores.png"), ImageFormat.Png);

                    var st1 = new LaptopCheckupState(snap);
                    st1.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
                    st1.ThermalResult = cpuRun;
                    using (var card1 = LaptopCheckupService.RenderReportImage(st1))
                        card1.Save(Path.Combine(shotDir, "share_card_single_gray.png"), ImageFormat.Png);

                    // Leaderboard preview dialog with 2 scores + update warning banner at 150% DPI
                    float? prevScale = ThemePalette.DpiScaleOverrideForTest;
                    ThemePalette.DpiScaleOverrideForTest = 1.50f;
                    ApplicationUpdateWatcher.ResetStateForTests();
                    try
                    {
                        ApplicationUpdateWatcher.Publish(new ApplicationUpdate(
                            new Version(1, 7, 7),
                            new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
                            new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
                            1024L,
                            null,
                            AppBuildFlavor.Lite));
                        using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(withCombinedAndUpdateWarn: true);
                        _ = lbDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(lbDlg, workingAreaOverride: new Rectangle(0, 0, 1920, 1040));
                        var lbIssues = ThemePalette.InspectLayoutOverflow(lbDlg);
                        Assert.True(lbIssues.Count == 0, "LeaderboardPreviewDialog overflow: " + string.Join("; ", lbIssues.Select(x => x.Reason)));
                        lbDlg.Show();
                        Application.DoEvents();
                        using var lbBmp = new Bitmap(lbDlg.Width, lbDlg.Height);
                        lbDlg.DrawToBitmap(lbBmp, new Rectangle(0, 0, lbDlg.Width, lbDlg.Height));
                        lbBmp.Save(Path.Combine(shotDir, "leaderboard_preview_two_scores_150.png"), ImageFormat.Png);
                        lbDlg.Hide();
                    }
                    finally
                    {
                        ApplicationUpdateWatcher.ResetStateForTests();
                        ThemePalette.DpiScaleOverrideForTest = prevScale;
                    }
                }
                finally
                {
                    L.OverrideForTests = null;
                }
            }
        });
    }

    // -------------------------------------------------------------------------
    // 8. Independent audit follow-up regressions: [device] in TXT/HTML/PNG/History,
    //    split Cooling Details dialog (6 DPI x 3 languages), XWC-P 106 C diagnosis,
    //    offline update backoff, and CoolDownCpuC isolation in CpuAndGpu history.
    // -------------------------------------------------------------------------

    [Fact]
    public void ReportsAndSingleHistory_PreserveHardwareBrands_RedactCustomHost_AndIsolateCoolDownCpuC()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "XWC-P",
            SystemFamily = "HONOR MagicBook",
            CpuName = "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics",
            GpuSummary = "AMD Radeon 780M Graphics"
        };
        var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMed: 98, cpuPeak: 100, coolingScore: 82, coolDrop: 48);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuMed: 72, gpuPeak: 75, coolingScore: 100, coolDrop: 28);
        var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: false, cpuMed: 99, gpuMed: 84, coolingScore: 83, coolDrop: 31);
        var st = new LaptopCheckupState(snap) { ThermalResult = combRun };
        st.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        st.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        st.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = combRun;

        // 1) PC named after ANY laptop/model code ("MagicBook", "Ryzen", "XWC-P", "Katana") must NOT corrupt Model/CPU/GPU into "[device]" in TXT, HTML, PNG, CSV, or History HTML
        foreach (string pcName in new[] { "MagicBook", "Ryzen", "XWC-P" })
        {
            string txt = LaptopCheckupService.BuildPlainTextReport(st, userNameOverride: "AliceUser", machineNameOverride: pcName);
            Assert.Contains("HONOR MagicBook (XWC-P)", txt);
            Assert.Contains("AMD Ryzen 7 8845HS", txt);
            Assert.DoesNotContain("[device]", txt);

            string html = System.Net.WebUtility.HtmlDecode(LaptopCheckupService.BuildHtmlReport(st, userNameOverride: "AliceUser", machineNameOverride: pcName));
            Assert.Contains("HONOR MagicBook (XWC-P)", html);
            Assert.Contains("AMD Ryzen 7 8845HS", html);
            Assert.DoesNotContain("[device]", html);
        }

        using (var pngMagic = LaptopCheckupService.RenderReportImage(st, userNameOverride: "AliceUser", machineNameOverride: "XWC-P"))
            Assert.True(pngMagic.Width >= 800 && pngMagic.Height >= 400);

        // 2) Private custom hostname in non-hardware text (notes, OS, logs) MUST still be redacted in TXT and HTML
        var leakedState = new LaptopCheckupState(snap) { ThermalResult = cpuRun, ScreenNote = "Checked on LAB-HOST-99 by AliceUser" };
        string txtLeak = LaptopCheckupService.BuildPlainTextReport(leakedState, userNameOverride: "AliceUser", machineNameOverride: "LAB-HOST-99");
        Assert.DoesNotContain("LAB-HOST-99", txtLeak);
        Assert.DoesNotContain("AliceUser", txtLeak);
        Assert.Contains("HONOR MagicBook (XWC-P)", txtLeak);

        string htmlLeak = System.Net.WebUtility.HtmlDecode(LaptopCheckupService.BuildHtmlReport(leakedState, userNameOverride: "AliceUser", machineNameOverride: "LAB-HOST-99"));
        Assert.DoesNotContain("LAB-HOST-99", htmlLeak);
        Assert.DoesNotContain("AliceUser", htmlLeak);

        // 3) Single-run CreateHistoryEntryFromResult on CpuAndGpu must NOT leak Combo cool-down into CoolDownCpuC
        var combEntry = LaptopCheckupService.CreateHistoryEntryFromResult(combRun, "HONOR MagicBook (XWC-P)", snap);
        Assert.Equal("combined", combEntry.CoolingScope);
        Assert.Equal(83, combEntry.CombinedCoolingScore);
        Assert.Null(combEntry.CoolDownCpuC);
        Assert.Null(combEntry.CoolDownGpuC);
        Assert.Equal(31, combEntry.ComboCoolDownC);
        Assert.Equal(31, combEntry.CoolDownDropC);

        // History CSV & HTML exports also preserve arbitrary model/CPU/GPU names (e.g. PC named "XWC-P") and redact hostnames in notes
        var histWithNote = combEntry with { Note = "Tested on LAB-HOST-99" };
        string histCsv = LaptopCheckupService.BuildBenchmarkHistoryCsv(st, [histWithNote], userNameOverride: "AliceUser", machineNameOverride: "XWC-P");
        Assert.Contains("HONOR MagicBook (XWC-P)", histCsv);
        Assert.Contains("CPU + GPU", histCsv);
        Assert.DoesNotContain("[device]", histCsv);
        string histCsvHost = LaptopCheckupService.BuildBenchmarkHistoryCsv(st, [histWithNote], userNameOverride: "AliceUser", machineNameOverride: "LAB-HOST-99");
        Assert.DoesNotContain("LAB-HOST-99", histCsvHost);

        string histHtml = System.Net.WebUtility.HtmlDecode(LaptopCheckupService.BuildBenchmarkHistoryHtml(st, [histWithNote], userNameOverride: "AliceUser", machineNameOverride: "XWC-P"));
        Assert.Contains("HONOR MagicBook (XWC-P)", histHtml);
        Assert.DoesNotContain("[device]", histHtml);

        // Standalone CPU entry DOES populate CoolDownCpuC
        var cpuEntry = LaptopCheckupService.CreateHistoryEntryFromResult(cpuRun, "HONOR MagicBook (XWC-P)", snap);
        Assert.Equal("cpu", cpuEntry.CoolingScope);
        Assert.Equal(48, cpuEntry.CoolDownCpuC);
        Assert.Null(cpuEntry.ComboCoolDownC);
    }

    [Fact]
    public void EvaluateComboCoolingRunDiagnosis_HealthyXwcPAt106C_IsHealthy_While107COrThrottledFlagsIssue()
    {
        var xwcCpu = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMed: 106, cpuPeak: 106, cpuDrop: 0.0, coolDrop: 52, coolingScore: 78);
        var xwcGpu = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuMed: 72, gpuPeak: 75, gpuDrop: 0.0, coolDrop: 30, coolingScore: 100);
        var xwcCombo = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: false, cpuMed: 106, cpuPeak: 106, gpuMed: 86, gpuPeak: 88, cpuDrop: 0.0, gpuDrop: 0.0, coolDrop: 46, coolingScore: 78);

        var okDiag = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(xwcCpu, xwcGpu, xwcCombo);
        Assert.Equal(ComboCoolingDiagnosisKind.Healthy, okDiag.Kind);

        // 107 C sustained crosses thermal stress ceiling -> flagged as SingleChipCpu
        var hot107Cpu = xwcCpu with { SustainedCpuTempC = 107, PeakCpuTempC = 107 };
        var hot107Combo = xwcCombo with { SustainedCpuTempC = 107, PeakCpuTempC = 107 };
        var hotDiag = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(hot107Cpu, xwcGpu, hot107Combo);
        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipCpu, hotDiag.Kind);

        // 100 C WITH real 6% throttling drop -> still flagged
        var dropCpu = xwcCpu with { SustainedCpuTempC = 100, PeakCpuTempC = 101, ThroughputDropPercent = 6.0 };
        var dropCombo = xwcCombo with { SustainedCpuTempC = 100, PeakCpuTempC = 101, ThroughputDropPercent = 6.0 };
        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipCpu, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(dropCpu, xwcGpu, dropCombo).Kind);
    }

    [Fact]
    public async Task ApplicationUpdateWatcher_OfflineOrException_AppliesBackoff_WhileCallerCancelDoesNot()
    {
        ApplicationUpdateWatcher.ResetStateForTests();
        try
        {
            int calls = 0;

            // 1) Offline / null check sets backoff so repeated wizard opens don't spam GitHub
            ApplicationUpdateWatcher.CheckOverrideForTests = _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<ApplicationUpdateCheck?>(null);
            };
            Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60)));
            Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60)));
            Assert.Equal(1, calls);

            // 2) Exception sets backoff as well
            ApplicationUpdateWatcher.ResetStateForTests();
            calls = 0;
            ApplicationUpdateWatcher.CheckOverrideForTests = _ =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException("offline simulated");
            };
            Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60)));
            Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60)));
            Assert.Equal(1, calls);

            // 3) Caller cancellation (e.g. closing wizard immediately) must NOT apply backoff
            ApplicationUpdateWatcher.ResetStateForTests();
            calls = 0;
            ApplicationUpdateWatcher.CheckOverrideForTests = ct =>
            {
                Interlocked.Increment(ref calls);
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<ApplicationUpdateCheck?>(new ApplicationUpdateCheck(new Version(1, 7, 6), null));
            };
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60), cancelled.Token));
            }
            Assert.Null(await ApplicationUpdateWatcher.TryCheckIfStaleAsync(TimeSpan.FromMinutes(60)));
            Assert.Equal(2, calls);
        }
        finally
        {
            ApplicationUpdateWatcher.ResetStateForTests();
        }
    }

    [Fact]
    public void CoolingDetailsDialog_SplitSingleAndCombined_MatchCardAndPass6DpiMatrix()
    {
        RunOnSta(() =>
        {
            var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMed: 100, cpuPeak: 100, coolingScore: 82, coolDrop: 50);
            var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuMed: 70, gpuPeak: 72, coolingScore: 100, coolDrop: 30);
            var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 30);

            // Split report merges CPU 82 + GPU 100 = 86 and includes CPU penalty (no fake "No penalties" from GPU)
            var splitReport = LaptopCheckupService.BuildSplitCoolingDetailsReport(cpuRun, gpuRun);
            Assert.Equal(86, splitReport.Score);
            Assert.Contains(splitReport.Penalties, p => p.StartsWith("[CPU]", StringComparison.Ordinal));
            Assert.DoesNotContain(splitReport.Penalties, p => p.Contains("Штрафов нет", StringComparison.Ordinal) || p.Contains("No penalties", StringComparison.Ordinal));

            var profiles = new (string Name, Rectangle WorkArea, float Scale)[]
            {
                ("1366x728_100",  new Rectangle(0, 0, 1366, 728),  1.00f),
                ("1600x900_125",  new Rectangle(0, 0, 1600, 900),  1.25f),
                ("1920x1040_150", new Rectangle(0, 0, 1920, 1040), 1.50f),
                ("2560x1560_167", new Rectangle(0, 0, 2560, 1560), 1.67f),
                ("1920x1040_175", new Rectangle(0, 0, 1920, 1040), 1.75f),
                ("3840x2100_200", new Rectangle(0, 0, 3840, 2100), 2.00f),
            };
            string? shotDir = Environment.GetEnvironmentVariable("MAGICTRAY_CAPTURE_V176_SHOTS");
            if (!string.IsNullOrWhiteSpace(shotDir))
                Directory.CreateDirectory(shotDir);

            foreach (AppLanguage lang in Enum.GetValues<AppLanguage>())
            {
                L.OverrideForTests = lang;
                try
                {
                    foreach (var (name, wa, scale) in profiles)
                    {
                        float? prevScale = ThemePalette.DpiScaleOverrideForTest;
                        ThemePalette.DpiScaleOverrideForTest = scale;
                        try
                        {
                            using var splitDlg = LaptopCheckupWizardForm.BuildCoolingDetailsDialogForTest(gpuRun, cpuRun, gpuRun, "split");
                            _ = splitDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(splitDlg, workingAreaOverride: wa);
                            var lbl = splitDlg.Controls.Find("lblCoolingDetailsScore", true).OfType<Label>().First();
                            Assert.Contains("86/100", splitDlg.Text);
                            Assert.Contains("CPU → GPU", splitDlg.Text);
                            Assert.Contains("CPU 82/GPU 100", lbl.Text);
                            var issues = ThemePalette.InspectLayoutOverflow(splitDlg);
                            Assert.True(issues.Count == 0, $"Split CoolingDetailsDialog overflow [{lang}, {name}]: " + string.Join("; ", issues.Select(x => x.Reason)));

                            if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian && name == "1920x1040_150")
                            {
                                splitDlg.Show();
                                Application.DoEvents();
                                using var bmp = new Bitmap(splitDlg.Width, splitDlg.Height);
                                splitDlg.DrawToBitmap(bmp, new Rectangle(0, 0, splitDlg.Width, splitDlg.Height));
                                bmp.Save(Path.Combine(shotDir, "cooling_details_split_150.png"), ImageFormat.Png);
                                splitDlg.Hide();
                            }

                            if (name == "1920x1040_150")
                            {
                                using var singleDlg = LaptopCheckupWizardForm.BuildCoolingDetailsDialogForTest(cpuRun, scope: "cpu");
                                _ = singleDlg.Handle;
                                ThemePalette.EnsureFormFitsContent(singleDlg, workingAreaOverride: wa);
                                var lblSingle = singleDlg.Controls.Find("lblCoolingDetailsScore", true).OfType<Label>().First();
                                Assert.Contains(LaptopCheckupService.FormatCoolingScopeLabel("cpu"), singleDlg.Text);
                                Assert.Equal(ThemePalette.Current.MutedForeground, lblSingle.ForeColor);
                                Assert.Empty(ThemePalette.InspectLayoutOverflow(singleDlg));

                                if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian)
                                {
                                    singleDlg.Show();
                                    Application.DoEvents();
                                    using var bmp = new Bitmap(singleDlg.Width, singleDlg.Height);
                                    singleDlg.DrawToBitmap(bmp, new Rectangle(0, 0, singleDlg.Width, singleDlg.Height));
                                    bmp.Save(Path.Combine(shotDir, "cooling_details_single_gray_150.png"), ImageFormat.Png);
                                    singleDlg.Hide();
                                }

                                using var combDlg = LaptopCheckupWizardForm.BuildCoolingDetailsDialogForTest(combRun, scope: "combined");
                                _ = combDlg.Handle;
                                ThemePalette.EnsureFormFitsContent(combDlg, workingAreaOverride: wa);
                                Assert.Contains("CPU + GPU", combDlg.Text);
                                Assert.Empty(ThemePalette.InspectLayoutOverflow(combDlg));
                            }
                        }
                        finally
                        {
                            ThemePalette.DpiScaleOverrideForTest = prevScale;
                        }
                    }
                }
                finally
                {
                    L.OverrideForTests = null;
                }
            }
        });
    }

    // -------------------------------------------------------------------------
    // 9. Third-agent audit regressions: pure CpuAndGpu history isolation, partial tile badge,
    //    verdict severity order, split vs combined baseline isolation, and LeaderboardPreviewDialog 6 DPI x 3 langs.
    // -------------------------------------------------------------------------

    [Fact]
    public void PureCombinedHistorySubmit_EmitsNoDirtyPerfScores_AndPassesNodeVerifier()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var soak = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 31, cpuMc: 7200, gpuScore: 9100);
        var entry = LaptopCheckupService.CreateHistoryEntryFromResult(soak, "HONOR MagicBook (DRA-XX)", snap);
        Assert.True(LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(entry));

        const string secret = "test-v176-pure-combined-key";
        var payload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(entry, snap, hmacKeyOverride: secret);
        Assert.Equal("combined", payload.CoolingScope);
        Assert.Null(payload.CoolingScore);
        Assert.Equal(79, payload.CombinedCoolingScore);
        Assert.Null(payload.CpuSingleScore);
        Assert.Null(payload.CpuMultiScore);
        Assert.Null(payload.CpuScore);
        Assert.Null(payload.GpuScore);
        Assert.Null(payload.ComboScore);
        Assert.Null(payload.CoolDownCpuC);
        Assert.Null(payload.CoolDownGpuC);
        Assert.Equal(31, payload.ComboCoolDownC);

        // Also test legacy pre-v1.7.6 standalone CpuAndGpu history entry (CoolingScope == null, ComboScore == null)
        var legacyEntry = entry with { CoolingScope = null, CombinedCoolingScore = null };
        var legacyPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(legacyEntry, snap, hmacKeyOverride: secret);
        Assert.Equal("combined", legacyPayload.CoolingScope);
        Assert.Null(legacyPayload.CoolingScore);
        Assert.Equal(79, legacyPayload.CombinedCoolingScore);
        Assert.Null(legacyPayload.CpuMultiScore);
        Assert.Null(legacyPayload.GpuScore);

        // Verify pure combined payload passes Node verifier cleanly
        string json = LaptopCheckupService.SerializeLeaderboardCompactJson(payload);
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var psi = new ProcessStartInfo("node", "--input-type=module")
        {
            WorkingDirectory = repoRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        proc.StandardInput.Write($@"
import {{ validateSubmissionPayload, verifyHmacSignature }} from './scripts/leaderboard-verify.mjs';
const raw = {json};
const v = validateSubmissionPayload(raw);
const s = verifyHmacSignature(raw, '{secret}');
// Also verify split without coolingScore is rejected
const badSplit = {{ ...raw, coolingScope: 'split', coolingScore: null, cpuMultiScore: 10000, gpuScore: 10000 }};
const vBad = validateSubmissionPayload(badSplit);
console.log(JSON.stringify({{ ok: v.ok, errors: v.errors, verified: s.verified, badSplitOk: vBad.ok }}));
");
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        Assert.True(proc.WaitForExit(10_000));
        Assert.Equal(0, proc.ExitCode);
        using var doc = JsonDocument.Parse(stdout.Trim());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), stdout);
        Assert.True(doc.RootElement.GetProperty("verified").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("badSplitOk").GetBoolean());
    }

    [Fact]
    public void PartialSingleChipTile_ShowsPartialNotUntested_AndVerdictSeverityPrioritizesOverheatOverWeakCharger()
    {
        // 1) Partial single-chip HTML passport tile says "Частично (CPU)" / "Partial (CPU)", NEVER "Не проверено" / "Not tested"
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX", SystemFamily = "HONOR MagicBook" };
        var cpuOnly = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMed: 88, cpuPeak: 90, coolingScore: 92, coolDrop: 40);
        var st = new LaptopCheckupState(snap) { ThermalResult = cpuOnly };
        st.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuOnly;

        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            string htmlRu = System.Net.WebUtility.HtmlDecode(LaptopCheckupService.BuildHtmlReport(st));
            Assert.Contains("Частично (CPU)", htmlRu);
            Assert.DoesNotContain("<span class=\"tile-name\">Охлаждение и баллы</span><span class=\"badge neutral\">Не проверено</span>", htmlRu);
        }
        finally { L.OverrideForTests = null; }

        L.OverrideForTests = AppLanguage.English;
        try
        {
            string htmlEn = System.Net.WebUtility.HtmlDecode(LaptopCheckupService.BuildHtmlReport(st));
            Assert.Contains("Partial (CPU)", htmlEn);
            Assert.DoesNotContain("<span class=\"tile-name\">Cooling & Scores</span><span class=\"badge neutral\">Not tested</span>", htmlEn);
        }
        finally { L.OverrideForTests = null; }

        // 2) Verdict severity order: OverheatAutoStop MUST outrank WeakCharger (even though WeakCharger has a larger enum value)
        Assert.True(LaptopCheckupService.GetCoolingVerdictSeverity(CoolingVerdict.OverheatAutoStop)
            > LaptopCheckupService.GetCoolingVerdictSeverity(CoolingVerdict.WeakCharger));
        Assert.True(LaptopCheckupService.GetCoolingVerdictSeverity(CoolingVerdict.GpuTdrDetected)
            > LaptopCheckupService.GetCoolingVerdictSeverity(CoolingVerdict.WeakCharger));
        var overheatRun = cpuOnly with { Verdict = CoolingVerdict.OverheatAutoStop, ThermalAutoStopped = true, CoolingScore = 15 };
        var weakPsuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, coolingScore: 82) with { Verdict = CoolingVerdict.WeakCharger, BatteryDrainedOnAc = true };
        var worst = LaptopCheckupService.SelectWorstCoolingVerdictRun(overheatRun, weakPsuRun);
        Assert.Equal(CoolingVerdict.OverheatAutoStop, worst?.Verdict);

        // 3) 3-stage ComboCoolingSoak saves CombinedCoolingScore on CpuAndGpu baseline slot without mixing split into CombinedCoolingScore
        string tmpDir = Path.Combine(Path.GetTempPath(), $"MagicTray_V176_Base_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string histPath = Path.Combine(tmpDir, "hist.json");
            string basePath = Path.Combine(tmpDir, "base.json");
            var gpuOk = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21000, coolingScore: 88);
            var comb3 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, coolingScore: 79, cpuMc: 8000, gpuScore: 14000);
            var entry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                null, cpuOnly, gpuOk, "HONOR DRA-XX", out bool saved, histPath, basePath, snap, comb3);
            Assert.NotNull(entry);
            Assert.True(saved);
            var store = LaptopCheckupService.LoadThermalBaselineStore(basePath);
            Assert.NotNull(store.CpuAndGpu);
            Assert.Equal(79, store.CpuAndGpu!.CombinedCoolingScore);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void LeaderboardPreviewDialog_WithUpdateWarnAndTwoCoolingScores_CleanAcross6DpiProfilesAnd3Languages()
    {
        RunOnSta(() =>
        {
            var profiles = new (string Name, Rectangle WorkArea, float Scale)[]
            {
                ("1366x728_100",  new Rectangle(0, 0, 1366, 728),  1.00f),
                ("1600x900_125",  new Rectangle(0, 0, 1600, 900),  1.25f),
                ("1920x1040_150", new Rectangle(0, 0, 1920, 1040), 1.50f),
                ("2560x1560_167", new Rectangle(0, 0, 2560, 1560), 1.67f),
                ("1920x1040_175", new Rectangle(0, 0, 1920, 1040), 1.75f),
                ("3840x2100_200", new Rectangle(0, 0, 3840, 2100), 2.00f),
            };

            ApplicationUpdateWatcher.ResetStateForTests();
            try
            {
                ApplicationUpdateWatcher.Publish(new ApplicationUpdate(
                    new Version(1, 7, 7),
                    new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
                    new Uri("https://github.com/Beskrov/MagicTray/releases/latest"),
                    1024L,
                    null,
                    AppBuildFlavor.Lite));

                foreach (AppLanguage lang in Enum.GetValues<AppLanguage>())
                {
                    L.OverrideForTests = lang;
                    try
                    {
                        foreach (var (name, wa, scale) in profiles)
                        {
                            float? prevScale = ThemePalette.DpiScaleOverrideForTest;
                            ThemePalette.DpiScaleOverrideForTest = scale;
                            try
                            {
                                using var dlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(withCombinedAndUpdateWarn: true);
                                _ = dlg.Handle;
                                ThemePalette.EnsureFormFitsContent(dlg, workingAreaOverride: wa);
                                Assert.NotNull(dlg.Controls.Find("pnlLeaderboardUpdateWarn", true).FirstOrDefault());
                                var issues = ThemePalette.InspectLayoutOverflow(dlg);
                                Assert.True(issues.Count == 0, $"LeaderboardPreviewDialog overflow [{lang}, {name}]: " + string.Join("; ", issues.Select(x => x.Reason)));
                            }
                            finally
                            {
                                ThemePalette.DpiScaleOverrideForTest = prevScale;
                            }
                        }
                    }
                    finally
                    {
                        L.OverrideForTests = null;
                    }
                }
            }
            finally
            {
                ApplicationUpdateWatcher.ResetStateForTests();
            }
        });
    }

    // -------------------------------------------------------------------------
    // 10. Anti-cheat, runtime audit hardening, baseline ordering, history tamper & server sanity
    // -------------------------------------------------------------------------

    [Fact]
    public void AntiCheat_RuntimeAudit_CatchesAcSwitch_Epp_IgpuMode_AndGpuClockCapMidTest()
    {
        var scheme = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");

        // 1) AC <-> Battery switch mid-test (e.g. run measure on AC, unplug on cool-down) -> SettingsChangedDuringTest
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "Performance", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0),
            new(scheme, 2, 100, 0, "Performance", true, 0, 0, 0, "Balanced", OnAcPower: false, GpuClockLimitMhz: 0)
        ], checkGpuOffsets: true).SettingsChangedDuringTest);

        // 2) CPU EPP changed mid-test -> SettingsChangedDuringTest
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "Performance", false, 0, 0, 80, "Balanced", OnAcPower: true),
            new(scheme, 2, 100, 0, "Performance", false, 0, 0, 0, "Balanced", OnAcPower: true)
        ], checkGpuOffsets: false).SettingsChangedDuringTest);

        // 3) iGPU power mode changed mid-test -> SettingsChangedDuringTest
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "Performance", false, 0, 0, 0, "Max Battery Life", OnAcPower: true),
            new(scheme, 2, 100, 0, "Performance", false, 0, 0, 0, "Max Performance", OnAcPower: true)
        ], checkGpuOffsets: false).SettingsChangedDuringTest);

        // 4) NVIDIA GPU clock cap changed mid-test -> SettingsChangedDuringTest
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 1800),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0)
        ], checkGpuOffsets: true).SettingsChangedDuringTest);

        // 5) Inter-stage AC/BIOS switch during Combo pause -> RecordCompletedComboAndAutoBaselines refuses to merge
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX" };
        var cpuSmart = MakeResult(ThermalLoadProfile.AllCoreCooling, powerMode: "Smart", onAc: true, cpuMc: 11000, coolingScore: 84);
        var gpuHunter = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, powerMode: "HUNTER", onAc: true, gpuScore: 22000, coolingScore: 86);
        string tmpDir = Path.Combine(Path.GetTempPath(), $"MagicTray_AC_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string hPath = Path.Combine(tmpDir, "h.json");
            string bPath = Path.Combine(tmpDir, "b.json");
            var forged = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(null, cpuSmart, gpuHunter, "DRA-XX", out bool saved, hPath, bPath, snap);
            Assert.Null(forged);
            Assert.False(saved);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void AntiCheat_HistoryTamper_LegacyVersionSpoof_CriticalFlags_AndBoundsClamping()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 1180, cpuMc: 11400, coolingScore: 82, coolDrop: 44);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21500, coolingScore: 88, coolDrop: 36);
        var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, coolDrop: 30);

        const string secret = "test-v176-integrity-key";
        var entry = LaptopCheckupService.CreateComboHistoryEntry(cpuRun, cpuRun, gpuRun, "HONOR DRA-XX", snap, combRun);
        Assert.Equal("1.7.7", entry.AppVersion);
        string? sig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(entry, secret);
        Assert.False(string.IsNullOrWhiteSpace(sig));
        var signedEntry = entry with { IntegritySig = sig };
        Assert.True(LaptopCheckupService.VerifyHistoryEntryIntegritySig(signedEntry, secret));

        // 1) Hand-editing coolingScore or cpuMultiScore in benchmark_history.json breaks IntegritySig -> payload.Sig == null
        var tampered = signedEntry with { CoolingScore = 100 };
        Assert.False(LaptopCheckupService.VerifyHistoryEntryIntegritySig(tampered, secret));
        var tamperedPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(tampered, snap, hmacKeyOverride: secret);
        Assert.Null(tamperedPayload.Sig);

        // 2) Untampered signed entry signs cleanly
        var okPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(signedEntry, snap, hmacKeyOverride: secret);
        Assert.False(string.IsNullOrWhiteSpace(okPayload.Sig));
        Assert.Equal("1.7.7", okPayload.AppVersion);

        // 3) Legacy pre-v1.7.6 history entry (AppVersion == null) NEVER spoofs "1.7.6"
        var legacy = entry with { AppVersion = null, IntegritySig = null };
        var legacyPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(legacy, snap, hmacKeyOverride: secret);
        Assert.Equal("1.7.0", legacyPayload.AppVersion);

        // 4) Critical flags (thermal_autostop / gpu_tdr) block history submission eligibility
        Assert.False(LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(entry with { CoolingFlags = ["thermal_autostop"] }));
        Assert.False(LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(entry with { CoolingFlags = ["gpu_tdr"] }));

        // 5) Glitchy sensor bounds in history entry are clamped to null before signing
        var glitchy = entry with { Fan1MaxRpm = 65000, ComboCpuAvgW = 0.05, ComboGpuAvgW = 0.2, CpuBaseGhz = 0.05 };
        var clampedPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(glitchy, snap, hmacKeyOverride: secret);
        Assert.Null(clampedPayload.Fan1MaxRpm);
        Assert.Null(clampedPayload.ComboCpuAvgW);
        Assert.Null(clampedPayload.ComboGpuAvgW);
        Assert.Null(clampedPayload.CpuBaseGhz);
    }

    [Fact]
    public void Baselines_PerfComboAndCoolingCombo_BothOrdersPreserveComboScoreAndCombinedCooling()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX" };
        var scRun = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 1200, cpuMc: null, coolingScore: null);
        var mcRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: null, cpuMc: 11400, coolingScore: 82);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21500, coolingScore: 88);
        var combRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 96, gpuMed: 82, coolingScore: 79, cpuMc: 7500, gpuScore: 13000);

        // Order A: Perf Combo first -> then 3-stage Cooling Combo (must NOT overwrite Perf Combo scores or SourceHistoryId)
        string dirA = Path.Combine(Path.GetTempPath(), $"MagicTray_OrdA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dirA);
        try
        {
            string hA = Path.Combine(dirA, "h.json");
            string bA = Path.Combine(dirA, "b.json");
            var perfEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(scRun, mcRun, gpuRun, "DRA-XX", out bool s1, hA, bA, snap);
            Assert.NotNull(perfEntry);
            Assert.True(s1);
            var coolEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(null, mcRun, gpuRun, "DRA-XX", out bool s2, hA, bA, snap, combRun);
            Assert.NotNull(coolEntry);
            Assert.True(s2);
            var storeA = LaptopCheckupService.LoadThermalBaselineStore(bA);
            Assert.Equal(perfEntry!.Id, storeA.CpuAndGpu!.SourceHistoryId);
            Assert.Equal(perfEntry.ComboScore, storeA.CpuAndGpu.ComboScore);
            Assert.Equal(83, storeA.CpuAndGpu.CoolingScore);
            Assert.Equal(79, storeA.CpuAndGpu.CombinedCoolingScore);
        }
        finally { try { Directory.Delete(dirA, true); } catch { } }

        // Order B: 3-stage Cooling Combo first -> then Perf Combo (must fill ComboScore & CpuSingleScore while keeping CombinedCoolingScore)
        string dirB = Path.Combine(Path.GetTempPath(), $"MagicTray_OrdB_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dirB);
        try
        {
            string hB = Path.Combine(dirB, "h.json");
            string bB = Path.Combine(dirB, "b.json");
            var coolEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(null, mcRun, gpuRun, "DRA-XX", out bool s1, hB, bB, snap, combRun);
            Assert.NotNull(coolEntry);
            Assert.True(s1);
            var perfEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(scRun, mcRun, gpuRun, "DRA-XX", out bool s2, hB, bB, snap);
            Assert.NotNull(perfEntry);
            Assert.True(s2);
            var storeB = LaptopCheckupService.LoadThermalBaselineStore(bB);
            Assert.Equal(1200, storeB.Cpu!.CpuSingleScore);
            Assert.Equal(perfEntry!.ComboScore, storeB.CpuAndGpu!.ComboScore);
            Assert.Equal(79, storeB.CpuAndGpu.CombinedCoolingScore);

            // Manual Promote on 3-stage Cooling Combo updates Cpu, Gpu, and CpuAndGpu while preserving ComboScore
            Assert.True(LaptopCheckupService.PromoteHistoryEntryToBaseline(coolEntry!.Id, out _, hB, bB));
            var storePromoted = LaptopCheckupService.LoadThermalBaselineStore(bB);
            Assert.Equal(perfEntry.ComboScore, storePromoted.CpuAndGpu!.ComboScore);
            Assert.Equal(79, storePromoted.CpuAndGpu.CombinedCoolingScore);
            Assert.Equal(1200, storePromoted.Cpu!.CpuSingleScore);
        }
        finally { try { Directory.Delete(dirB, true); } catch { } }
    }

    [Fact]
    public void AntiCheat_FullJsonHistoryIntegritySig_ProtectsAllTelemetryFieldsExceptNote()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "FRI-HXX",
            SystemFamily = "HONOR MagicBook"
        };
        var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 1180, cpuMc: 11400, coolingScore: 84, coolDrop: 42);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, gpuScore: 9800, coolingScore: 88, coolDrop: 35) with
        {
            GpuPackageWatts = 38.5,
            MedianGpuClockMhz = 2400,
            PeakGpuClockMhz = 2600
        };
        const string secret = "test-v176-full-json-key";
        var entry = LaptopCheckupService.CreateComboHistoryEntry(cpuRun, cpuRun, gpuRun, "HONOR FRI-HXX", snap);
        string? sig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(entry, secret);
        Assert.False(string.IsNullOrWhiteSpace(sig));
        var signed = entry with { IntegritySig = sig };

        // Editing local Note MUST keep IntegritySig valid
        var withNote = signed with { Note = "Cleaned fans + PTM7950" };
        Assert.True(LaptopCheckupService.VerifyHistoryEntryIntegritySig(withNote, secret));
        Assert.False(string.IsNullOrWhiteSpace(
            LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(withNote, snap, hmacKeyOverride: secret).Sig));

        // Tampering with ANY previously uncovered telemetry/passport field MUST invalidate IntegritySig and strip payload.Sig
        BenchmarkHistoryEntry[] tamperedVariants =
        [
            signed with { GpuPackageWatts = 1.0 },
            signed with { SustainedCpuGhz = 8.9 },
            signed with { MedianGpuClockMhz = 4999 },
            signed with { CoolDownCpuC = 89 },
            signed with { GpuAdapterName = "NVIDIA GeForce RTX 5090" },
            signed with { Fan1MaxRpm = 1200 },
            signed with { ExtendedPassport = (signed.ExtendedPassport ?? new ExtendedHardwarePassport()) with { PanelInfo = "FakePanel 4K" } }
        ];

        foreach (var tampered in tamperedVariants)
        {
            Assert.False(LaptopCheckupService.VerifyHistoryEntryIntegritySig(tampered, secret));
            var payload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(tampered, snap, hmacKeyOverride: secret);
            Assert.Null(payload.Sig);
        }
    }

    [Fact]
    public void AntiCheat_InterStageCompatibility_MergeSingleCoreAndComboPauseGuards()
    {
        var scHunter = MakeResult(ThermalLoadProfile.SingleCore, powerMode: "HUNTER", onAc: true, cpuSc: 1350, cpuMc: null, coolingScore: null) with
        {
            CpuTurboBoostMode = 2,
            PowerPlanName = "Balanced",
            CpuEppPercent = 0
        };
        var mcBase = MakeResult(ThermalLoadProfile.AllCoreCooling, powerMode: "HUNTER", onAc: true, cpuSc: null, cpuMc: 11400, coolingScore: 84) with
        {
            CpuTurboBoostMode = 2,
            PowerPlanName = "Balanced",
            CpuEppPercent = 0
        };

        // Matching clean SC + MC merges cleanly
        var mergedOk = LaptopCheckupService.MergeThermalSlotResult(scHunter, mcBase);
        Assert.Equal(1350, mergedOk.CpuSingleScore);
        Assert.NotNull(mergedOk.CpuScore);

        // 1) Tampered SC (SettingsChangedDuringTest) MUST NOT merge into clean MC
        var scTampered = scHunter with { SettingsChangedDuringTest = true };
        Assert.Null(LaptopCheckupService.MergeThermalSlotResult(scTampered, mcBase).CpuSingleScore);

        // 2) AC/Battery mismatch between SC and MC MUST NOT merge
        var mcBattery = mcBase with { OnAcPower = false };
        Assert.Null(LaptopCheckupService.MergeThermalSlotResult(scHunter, mcBattery).CpuSingleScore);

        // 3) BIOS mode mismatch (HUNTER SC + Smart MC) MUST NOT merge
        var mcSmart = mcBase with { PowerModeLabel = "Smart" };
        Assert.Null(LaptopCheckupService.MergeThermalSlotResult(scHunter, mcSmart).CpuSingleScore);

        // 4) Turbo Boost disabled between stages MUST NOT merge
        var mcNoTurbo = mcBase with { CpuTurboBoostMode = 0 };
        Assert.Null(LaptopCheckupService.MergeThermalSlotResult(scHunter, mcNoTurbo).CpuSingleScore);

        // 5) AreSlotsCompatibleForSplit catches PowerPlanName, CpuEppPercent, CpuTurboBoostMode, and GPU clock limit changes
        var gpuBase = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, powerMode: "HUNTER", onAc: true, gpuScore: 21500, coolingScore: 86) with
        {
            CpuTurboBoostMode = 2,
            PowerPlanName = "Balanced",
            CpuEppPercent = 0,
            GpuClockLimitMhz = 0
        };
        var combBase = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, powerMode: "HUNTER", onAc: true, cpuMed: 95, gpuMed: 81, coolingScore: 80) with
        {
            CpuTurboBoostMode = 2,
            PowerPlanName = "Balanced",
            CpuEppPercent = 0,
            GpuClockLimitMhz = 0
        };
        Assert.True(LaptopCheckupService.AreSlotsCompatibleForSplit(mcBase, gpuBase));
        Assert.True(LaptopCheckupService.AreSlotsCompatibleForSplit(gpuBase, combBase));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(mcBase, gpuBase with { PowerPlanName = "Power Saver" }));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(mcBase, gpuBase with { CpuEppPercent = 80 }));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(mcBase, combBase with { CpuTurboBoostMode = 0 }));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(gpuBase, combBase with { GpuClockLimitMhz = 1650 }));

        // 6) RecordCompletedComboAndAutoBaselines drops tampered/incompatible SC and incompatible 3rd-stage Combo
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { SystemModel = "DRA-XX" };
        string tmpDir = Path.Combine(Path.GetTempPath(), $"MagicTray_StageGuard_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string hPath = Path.Combine(tmpDir, "h.json");
            string bPath = Path.Combine(tmpDir, "b.json");
            var entry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                scHunter with { CpuTurboBoostMode = 0 },
                mcBase,
                gpuBase,
                "DRA-XX",
                out bool saved,
                hPath,
                bPath,
                snap,
                combBase with { GpuClockLimitMhz = 1500 });
            Assert.NotNull(entry);
            Assert.True(saved);
            Assert.Null(entry!.CpuSingleScore);
            Assert.Null(entry.ComboScore);
            Assert.Null(entry.CombinedCoolingScore);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void AntiCheat_RuntimeAudit_LiveNvapiTruth_ExternalClockCap_AndCoolDownBiosSwitch()
    {
        var scheme = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");

        // 1) Live NVAPI verified 0/0 overrides stale MagicTray OC cache (GpuOffsetsVerified == true, DetectedGpuOc == false)
        var verifiedStock = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", GpuOffsetsAvailable: true, GpuCoreOffsetMhz: 0, GpuMemOffsetMhz: 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0),
            new(scheme, 2, 100, 0, "HUNTER", GpuOffsetsAvailable: true, GpuCoreOffsetMhz: 0, GpuMemOffsetMhz: 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0)
        ], checkGpuOffsets: true);
        Assert.True(verifiedStock.GpuOffsetsVerified);
        Assert.False(verifiedStock.DetectedGpuOc);
        Assert.False(verifiedStock.SettingsChangedDuringTest);

        // 2) External nvidia-smi -lgc cap detected consistently across run -> reported in DetectedGpuClockLimitMhz without false tamper
        var extCap = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 1650),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 1665)
        ], checkGpuOffsets: true);
        Assert.Equal(1650, extCap.DetectedGpuClockLimitMhz);
        Assert.False(extCap.SettingsChangedDuringTest);

        // 3) Pre-run warnings surface external GPU clock cap even when MagicTray cache is 0
        var warnItems = LaptopCheckupService.DetectPreRunTuningItems(
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 1650),
            savedGpuCoreOffsetMhz: 0, savedGpuMemOffsetMhz: 0, savedGpuClockLimitMhz: 0, includeGpu: true);
        Assert.Contains(warnItems, s => s.Contains("1650", StringComparison.Ordinal));

        // 4) Switching BIOS mode during cool-down (Smart -> HUNTER) flags SettingsChangedDuringTest
        var coolDownBiosCheat = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "Smart", false, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: null),
            new(scheme, 2, 100, 0, "Smart", false, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: null),
            new(scheme, 2, 100, 0, "HUNTER", false, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: null)
        ], checkGpuOffsets: false);
        Assert.True(coolDownBiosCheat.SettingsChangedDuringTest);
    }

    [Fact]
    public void AntiCheat_ExternalClockCapFlapping_FirstSecondSwitch_PreRunReset_AndCombinedHistoryFidelity()
    {
        var scheme = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");

        // 1a) Honest external nvidia-smi -lgc 0,1650 where TGP periodically dips clock below cap (ExternalGpuClockLimitMhz: 1650 -> null -> 1650)
        // MUST NOT trigger SettingsChangedDuringTest, and MUST report DetectedGpuClockLimitMhz == 1650.
        var tgpDipHonest = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", false, 0, 0, 0, "Balanced", OnAcPower: true), // t=0 seed (no dGPU wake)
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: 1650, LiveGpuClockMhz: 1650),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: null, LiveGpuClockMhz: 1510),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: 1665, LiveGpuClockMhz: 1665)
        ], checkGpuOffsets: true);
        Assert.False(tgpDipHonest.SettingsChangedDuringTest);
        Assert.Equal(1650, tgpDipHonest.DetectedGpuClockLimitMhz);

        // 1b) Mid-test nvidia-smi -rgc removal (1650 cap -> live clock jumps to 2400) MUST trigger SettingsChangedDuringTest.
        var midRunRgcCheat = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: 1650, LiveGpuClockMhz: 1650),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: null, LiveGpuClockMhz: 2400)
        ], checkGpuOffsets: true);
        Assert.True(midRunRgcCheat.SettingsChangedDuringTest);

        // 1c) Mid-test nvidia-smi -lgc added after running uncapped at 2400 MHz MUST trigger SettingsChangedDuringTest.
        var midRunLgcCheat = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: null, LiveGpuClockMhz: 2400),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: 1650, LiveGpuClockMhz: 1650)
        ], checkGpuOffsets: true);
        Assert.True(midRunLgcCheat.SettingsChangedDuringTest);

        // 1d) AreSlotsCompatibleForSplit allows +-15..45 MHz boost bin jitter on GPU clock cap, rejects 0 vs capped or >45 MHz delta.
        var gpuCapA = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21000, coolingScore: 86) with { GpuClockLimitMhz = 1650 };
        var combCapJitter = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuMed: 94, gpuMed: 80, coolingScore: 81) with { GpuClockLimitMhz = 1665 };
        var combCapZero = combCapJitter with { GpuClockLimitMhz = 0 };
        var combCapFar = combCapJitter with { GpuClockLimitMhz = 1800 };
        Assert.True(LaptopCheckupService.AreSlotsCompatibleForSplit(gpuCapA, combCapJitter));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(gpuCapA, combCapZero));
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(gpuCapA, combCapFar));

        // 2) First-second BIOS switch (t=0 Balanced -> t=1s HUNTER) caught via t=0 audit seed.
        var firstSecondBiosCheat = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(scheme, 2, 100, 0, "Balanced", false, 0, 0, 0, "Balanced", OnAcPower: true),
            new(scheme, 2, 100, 0, "HUNTER", true, 0, 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0)
        ], checkGpuOffsets: true);
        Assert.True(firstSecondBiosCheat.SettingsChangedDuringTest);

        // 3) Pre-run warning respects live NVAPI 0/0 (Afterburner reset) and live 0 clock cap (nvidia-smi -rgc reset).
        var preRunAfterReset = LaptopCheckupService.DetectPreRunTuningItems(
            new(scheme, 2, 100, 0, "HUNTER", GpuOffsetsAvailable: true, GpuCoreOffsetMhz: 0, GpuMemOffsetMhz: 0, 0, "Balanced", OnAcPower: true, GpuClockLimitMhz: 0, ExternalGpuClockLimitMhz: null, LiveGpuClockMhz: 2400),
            savedGpuCoreOffsetMhz: 150, savedGpuMemOffsetMhz: 500, savedGpuClockLimitMhz: 1800, includeGpu: true);
        Assert.Empty(preRunAfterReset);

        // 4) Standalone CPU+GPU (combined) and GPU-only history submissions MUST preserve recorded OC, limits, real peaks & telemetry
        // and NEVER inherit clean stock host Snapshot settings.
        var cleanStockSnap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook",
            PowerPlanName = "High Performance",
            BiosModeKey = "HUNTER",
            CpuTurboBoostMode = 2,
            CpuMaxThrottlePercent = 100,
            CpuMaxFreqMhz = 0,
            CpuEppPercent = 0,
            IgpuPowerMode = "Max Performance"
        };
        var combinedRun = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, powerMode: "Smart", onAc: true, cpuMed: 92, gpuMed: 80, coolingScore: 81, coolDrop: 31) with
        {
            PeakCpuTempC = 99,
            PeakGpuTempC = 86,
            GpuOcEnabled = true,
            GpuCoreOffsetMhz = 150,
            GpuMemOffsetMhz = 500,
            GpuClockLimitMhz = 1200,
            CpuTurboBoostMode = 0,
            CpuMaxThrottlePercent = 60,
            CpuMaxFreqMhz = 2800,
            CpuEppPercent = 75,
            PowerPlanName = "Power Saver",
            GpuDriverVersion = "566.36",
            GpuPowerLimitWatts = 115.0,
            VramAllocatedMb = 2048,
            VramErrorCount = 0,
            MedianGpuClockMhz = 1190,
            PeakGpuClockMhz = 1200,
            PeakCpuWatts = 62.5,
            SustainedCpuGhz = 2.75,
            PeakCpuGhz = 2.80,
            PeakGpuWatts = 78.0,
            CpuBaseClockGhz = 2.40
        };
        const string key = "test-v176-combined-hist-key";
        var combHist = LaptopCheckupService.CreateHistoryEntryFromResult(combinedRun, "HONOR DRA-XX", cleanStockSnap);
        combHist = combHist with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(combHist, key) };
        var combPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(combHist, cleanStockSnap, hmacKeyOverride: key);

        Assert.Equal("combined", combPayload.CoolingScope);
        Assert.Null(combPayload.CoolingScore);
        Assert.Equal(81, combPayload.CombinedCoolingScore);
        Assert.True(combPayload.OcEnabled);
        Assert.Equal(150, combPayload.GpuCoreOffsetMhz);
        Assert.Equal(500, combPayload.GpuMemOffsetMhz);
        Assert.Equal(1200, combPayload.GpuClockLimitMhz);
        Assert.Equal("Disabled", combPayload.CpuTurboMode);
        Assert.Equal(60, combPayload.CpuMaxPercent);
        Assert.Equal(2800, combPayload.CpuMaxMhz);
        Assert.Equal(75, combPayload.CpuEppPercent);
        Assert.Equal("Power Saver", combPayload.PowerPlan);
        Assert.Equal("Smart", combPayload.BiosMode);
        Assert.Equal(99, combPayload.CpuPeakC);
        Assert.Equal(92, combPayload.ComboCpuMedianC);
        Assert.Equal(86, combPayload.GpuPeakC);
        Assert.Equal(80, combPayload.ComboGpuMedianC);
        Assert.Equal(2048, combPayload.VramMb);
        Assert.Equal(1190, combPayload.GpuMedianMhz);
        Assert.Equal(115, combPayload.VbiosTgpW);
        Assert.Equal("566.36", combPayload.GpuDriver);
        Assert.False(string.IsNullOrWhiteSpace(combPayload.Sig));

        // GPU-only history run with CPU Turbo disabled + 70% throttle must NOT pull cleanStockSnap's Turbo=2 / 100%.
        var gpuOnlyLimited = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, powerMode: "Smart", onAc: true, gpuScore: 19500, coolingScore: 87) with
        {
            CpuTurboBoostMode = 0,
            CpuMaxThrottlePercent = 70,
            CpuMaxFreqMhz = 3000,
            CpuEppPercent = 65,
            PowerPlanName = "Balanced"
        };
        var gpuHist = LaptopCheckupService.CreateHistoryEntryFromResult(gpuOnlyLimited, "HONOR DRA-XX", cleanStockSnap);
        gpuHist = gpuHist with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(gpuHist, key) };
        var gpuPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(gpuHist, cleanStockSnap, hmacKeyOverride: key);
        Assert.Equal("Disabled", gpuPayload.CpuTurboMode);
        Assert.Equal(70, gpuPayload.CpuMaxPercent);
        Assert.Equal(3000, gpuPayload.CpuMaxMhz);
        Assert.Equal(65, gpuPayload.CpuEppPercent);
        Assert.Equal("Balanced", gpuPayload.PowerPlan);
    }

    [Fact]
    public void SubagentAudit_IgpuDgpuIsolation_GpuFallbackEligibility_NoMixedCombinedScope_AndHistoryCoolDownParity()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };

        // 1) iGPU vs dGPU mismatch: AreSlotsCompatibleForSplit rejects iGPU <-> dGPU;
        // ResolveEffectiveCoolingSummary and BuildLeaderboardPayload drop leftover dGPU comboRun when GPU slot is iGPU (or OC-changed).
        var cpuRun = MakeResult(ThermalLoadProfile.AllCoreCooling, powerMode: "HUNTER", onAc: true, cpuMc: 11400, coolingScore: 84, coolDrop: 42);
        var dgpuCombo = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, powerMode: "HUNTER", onAc: true, cpuMed: 94, gpuMed: 81, coolingScore: 79, coolDrop: 30) with
        {
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            AvgGpuWatts = 80.0
        };
        var igpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: false, powerMode: "HUNTER", onAc: true, gpuScore: 9800, coolingScore: 88, coolDrop: 35) with
        {
            GpuAdapterName = "Intel(R) Arc(TM) Graphics"
        };
        Assert.False(LaptopCheckupService.AreSlotsCompatibleForSplit(igpuRun, dgpuCombo));
        Assert.True(LaptopCheckupService.AreSlotsCompatibleForSplit(
            MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, powerMode: "HUNTER", onAc: true, gpuScore: 22000, coolingScore: 86),
            dgpuCombo));

        var mixedGpuState = new LaptopCheckupState(snap);
        mixedGpuState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        mixedGpuState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = igpuRun;
        mixedGpuState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = dgpuCombo;
        mixedGpuState.ThermalResult = igpuRun;

        var summary = LaptopCheckupService.ResolveEffectiveCoolingSummary(mixedGpuState);
        Assert.Equal("split", summary.Scope);
        Assert.Null(summary.CombinedScore);

        var igpuPayload = LaptopCheckupService.BuildLeaderboardPayload(mixedGpuState, hmacKeyOverride: "test-k1");
        Assert.Equal("iGPU", igpuPayload.GpuType);
        Assert.Equal("split", igpuPayload.CoolingScope);
        Assert.Null(igpuPayload.CombinedCoolingScore);
        Assert.Null(igpuPayload.ComboGpuAvgW);

        // Even when state.ThermalResult points to the dropped incompatible comboRun (Smart/Battery/Deep/OC/dGPU),
        // primary MUST NOT leak dropped comboRun metadata (BiosMode, PowerSource, Preset, OcEnabled, VramMb, DisplayOutput) into the surviving split payload.
        var hostileCombo = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, powerMode: "Smart", onAc: false, durSec: 300, cpuMed: 95, gpuMed: 82, coolingScore: 76) with
        {
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuOcEnabled = true,
            GpuCoreOffsetMhz = 180,
            GpuMemOffsetMhz = 600,
            VramAllocatedMb = 4096,
            DisplayOutput = "External (dGPU)"
        };
        var droppedFallbackState = new LaptopCheckupState(snap) { ThermalResult = hostileCombo };
        droppedFallbackState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun with { DisplayOutput = "Internal (iGPU)" };
        droppedFallbackState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = igpuRun with { VramAllocatedMb = 512, DisplayOutput = "Internal (iGPU)" };
        droppedFallbackState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = hostileCombo;
        var cleanSplitPayload = LaptopCheckupService.BuildLeaderboardPayload(droppedFallbackState, hmacKeyOverride: "test-k1b");
        Assert.Equal("split", cleanSplitPayload.CoolingScope);
        Assert.Null(cleanSplitPayload.CombinedCoolingScore);
        Assert.Equal("HUNTER", cleanSplitPayload.BiosMode);
        Assert.Equal("AC", cleanSplitPayload.PowerSource);
        Assert.Equal("Standard", cleanSplitPayload.Preset);
        Assert.False(cleanSplitPayload.OcEnabled);
        Assert.Equal(0, cleanSplitPayload.GpuCoreOffsetMhz);
        Assert.Equal(512, cleanSplitPayload.VramMb);
        Assert.Equal("Internal (iGPU)", cleanSplitPayload.DisplayOutput);

        // OC mismatch on dGPU slot vs stock dGPU comboRun also drops comboRun in ResolveEffectiveCoolingSummary
        var ocDgpuState = new LaptopCheckupState(snap);
        ocDgpuState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        ocDgpuState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, powerMode: "HUNTER", onAc: true, gpuScore: 23000, coolingScore: 85) with
        {
            GpuOcEnabled = true,
            GpuCoreOffsetMhz = 150
        };
        ocDgpuState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = dgpuCombo;
        ocDgpuState.ThermalResult = ocDgpuState.ThermalSlotResults[ThermalBaselineSlot.Gpu];
        Assert.Null(LaptopCheckupService.ResolveEffectiveCoolingSummary(ocDgpuState).CombinedScore);

        // 2) GpuFallbackUnavailable is NOT eligible for leaderboard, and BuildLeaderboardPayload NEVER emits
        // coolingScope="combined" together with non-null cpuMultiScore / gpuScore.
        var fallbackCombo = dgpuCombo with { GpuFallbackUnavailable = true };
        var fallbackState = new LaptopCheckupState(snap) { ThermalResult = fallbackCombo };
        fallbackState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = fallbackCombo;
        Assert.False(LaptopCheckupService.EvaluateLeaderboardEligibility(fallbackState).CanSubmit);

        // Partial state: valid CPU + valid CpuAndGpu (no GPU slot) -> if ThermalResult is CPU, emit scope="cpu" (drop comboRun);
        // if ThermalResult is CpuAndGpu, emit scope="combined" with null cpuMultiScore/cpuScore/gpuScore.
        var cpuLatestState = new LaptopCheckupState(snap) { ThermalResult = cpuRun };
        cpuLatestState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        cpuLatestState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = dgpuCombo;
        var cpuLatestPayload = LaptopCheckupService.BuildLeaderboardPayload(cpuLatestState, hmacKeyOverride: "test-k2");
        Assert.Equal("cpu", cpuLatestPayload.CoolingScope);
        Assert.Equal(84, cpuLatestPayload.CoolingScore);
        Assert.Null(cpuLatestPayload.CombinedCoolingScore);
        Assert.Equal(11400, cpuLatestPayload.CpuMultiScore);

        var comboLatestState = new LaptopCheckupState(snap) { ThermalResult = dgpuCombo };
        comboLatestState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        comboLatestState.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = dgpuCombo;
        var comboLatestPayload = LaptopCheckupService.BuildLeaderboardPayload(comboLatestState, hmacKeyOverride: "test-k2");
        Assert.Equal("combined", comboLatestPayload.CoolingScope);
        Assert.Null(comboLatestPayload.CoolingScore);
        Assert.Equal(79, comboLatestPayload.CombinedCoolingScore);
        Assert.Null(comboLatestPayload.CpuSingleScore);
        Assert.Null(comboLatestPayload.CpuMultiScore);
        Assert.Null(comboLatestPayload.CpuScore);
        Assert.Null(comboLatestPayload.GpuScore);

        // 3) History split entry with CoolDownCpuC=44 and null CoolDownGpuC/ComboCoolDownC MUST NOT bleed 44 into GPU/Combo cool-down;
        // and CPU-only history entry MUST preserve IgpuPowerMode.
        var histBase = LaptopCheckupService.CreateComboHistoryEntry(cpuRun, cpuRun, igpuRun, "HONOR DRA-XX", snap, dgpuCombo with { GpuTargetIsDiscrete = false });
        var histNoGpuCool = histBase with
        {
            CoolDownDropC = 44,
            CoolDownCpuC = 44,
            CoolDownGpuC = null,
            ComboCoolDownC = null,
            CombinedCoolingScore = 79
        };
        const string hk = "test-k3";
        histNoGpuCool = histNoGpuCool with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(histNoGpuCool, hk) };
        var pNoBleed = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(histNoGpuCool, snap, hmacKeyOverride: hk);
        Assert.Equal(44, pNoBleed.CoolDownCpuC);
        Assert.Null(pNoBleed.CoolDownGpuC);
        Assert.Null(pNoBleed.ComboCoolDownC);

        var cpuOnlyHist = LaptopCheckupService.CreateHistoryEntryFromResult(
            cpuRun with { IgpuPowerMode = "Max Performance" }, "HONOR DRA-XX", snap);
        cpuOnlyHist = cpuOnlyHist with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(cpuOnlyHist, hk) };
        var pCpuIgpuMode = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(cpuOnlyHist, snap, hmacKeyOverride: hk);
        Assert.Equal("Max Performance", pCpuIgpuMode.IgpuPowerMode);

        // 4) OEM "PowerSave" plan normalizes to "Power Saver"; DRB-P (103 C CPU, 80 C dGPU 113W/115W) scores 80 / 94 -> 83.
        Assert.Equal("Power Saver", LaptopCheckupService.NormalizeCanonicalPowerPlanName("PowerSave"));
        Assert.Equal("Power Saver", LaptopCheckupService.NormalizePowerModeKey("PowerSave"));
        int drbCpu = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.AllCoreCooling, 108, 103, null, 0.7, null, 100.0, null,
            null, 0, false, false, false, false, false, initialTempC: 55);
        int drbGpu = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, null, null, 80, null, 0.0, null, 98.3,
            30, 20, false, false, false, false, false, avgGpuTempC: 80, gpuTargetIsDiscrete: true, initialTempC: 50);
        Assert.Equal(80, drbCpu);
        Assert.Equal(94, drbGpu);
        Assert.Equal(83, LaptopCheckupService.CombineCoolingScores(drbCpu, drbGpu));
    }
}
