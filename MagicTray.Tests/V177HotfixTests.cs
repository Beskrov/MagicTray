// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Windows.Forms;
using MagicTray;
using Xunit;

namespace MagicTray.Tests;

[Collection("UI")]
public class V177HotfixTests
{
    private static void RunOnSta(Action body)
    {
        Exception? err = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { err = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();
    }

    private static ThermalLoadTestResult MakeResult(
        ThermalLoadProfile profile,
        bool? isDiscrete = null,
        int? cpuPeak = 82,
        int? cpuSust = 80,
        int? gpuPeak = 76,
        int? gpuMed = 74,
        double? cpuW = 55.0,
        double? gpuW = 95.0,
        int? coolingScore = 86,
        int? coolDrop = 34,
        int durSec = 120,
        bool completed = true,
        bool onAc = true,
        string powerMode = "HUNTER",
        int? cpuSc = null,
        int? cpuMc = 10400,
        int? gpuScore = 21900,
        CoolingVerdict verdict = CoolingVerdict.Normal,
        bool thermalAutoStopped = false,
        bool gpuTdr = false,
        bool drainedOnAc = false,
        string? gpuAdapter = null)
    {
        bool isCpu = profile is ThermalLoadProfile.AllCoreCooling or ThermalLoadProfile.Light or ThermalLoadProfile.SingleCore;
        bool isGpu = profile is ThermalLoadProfile.GpuD3d11;
        return new ThermalLoadTestResult(
            DurationSeconds: durSec,
            IdleCpuTempC: 44,
            PeakCpuTempC: isGpu ? null : cpuPeak,
            EndCpuTempC: isGpu ? null : cpuSust,
            RamPeakTempC: null,
            Fan1MaxRpm: 4200,
            Fan2MaxRpm: 4100,
            ScoreMopsPerSec: isGpu ? 0 : 950.0,
            OnAcPower: onAc,
            BatteryDrainedOnAc: drainedOnAc,
            BatteryDeltaPercent: 0,
            CompletedFullDuration: completed,
            SustainedCpuTempC: isGpu ? null : cpuSust,
            CoolDownDropC: profile == ThermalLoadProfile.SingleCore ? null : coolDrop,
            CoolDownDurationSeconds: profile == ThermalLoadProfile.SingleCore ? 0 : 20,
            PeakCpuWatts: isGpu ? null : (cpuW.HasValue ? cpuW.Value + 12.0 : null),
            SustainedCpuWatts: isGpu ? null : cpuW,
            PeakCpuGhz: isGpu ? null : 4.55,
            SustainedCpuGhz: isGpu ? null : 4.24,
            ThroughputDropPercent: profile == ThermalLoadProfile.SingleCore ? null : 0.4,
            FanPwmMaxPercent: 84,
            ThermalAutoStopped: thermalAutoStopped,
            LoadProfile: profile,
            Verdict: verdict,
            PeakGpuTempC: isCpu ? null : gpuPeak,
            AvgGpuTempC: isCpu ? null : gpuMed,
            GpuThroughputDropPercent: isCpu ? null : 0.2,
            GpuAdapterName: isCpu ? null : (gpuAdapter ?? (isDiscrete == true ? "NVIDIA GeForce RTX 4060 Laptop GPU" : "AMD Radeon(TM) 780M Graphics")),
            GpuDeviceRemovedTdr: gpuTdr,
            CpuBaseClockGhz: isGpu ? null : 3.2,
            AvgGpuWatts: isCpu ? null : gpuW,
            PeakGpuWatts: isCpu ? null : (gpuW.HasValue ? gpuW.Value + 8.0 : null),
            GpuPowerLimitWatts: isDiscrete == true ? 115.0 : null,
            CpuScore: isGpu ? null : (cpuMc ?? cpuSc),
            GpuScore: isGpu ? gpuScore : null,
            PowerModeLabel: powerMode,
            InitialCpuTempC: 44,
            InitialGpuTempC: isCpu ? null : 42,
            CoolingScore: profile == ThermalLoadProfile.SingleCore ? null : coolingScore,
            BenchVersion: LaptopCheckupService.CurrentBenchVersion,
            CpuSingleScore: isCpu ? cpuSc : null,
            CpuMultiScore: profile == ThermalLoadProfile.AllCoreCooling ? cpuMc : null,
            GpuTargetIsDiscrete: isCpu ? null : isDiscrete,
            MedianGpuClockMhz: isCpu ? null : 2580,
            PeakGpuClockMhz: isCpu ? null : 2640,
            GpuTotalVramMb: isDiscrete == true ? 8192 : 512,
            PowerPlanName: "Balanced",
            MeasureStats: new ThermalMeasureStats(
                CpuTempC: isGpu ? null : new MetricStats<int>(76, cpuSust ?? 80, cpuPeak ?? 82),
                CpuClockGhz: isGpu ? null : new MetricStats<double>(4.10, 4.24, 4.55),
                CpuPowerWatts: isGpu || !cpuW.HasValue ? null : new MetricStats<double>(Math.Max(1, cpuW.Value - 2), cpuW.Value, cpuW.Value + 12),
                GpuTempC: isCpu ? null : new MetricStats<int>(70, gpuMed ?? 74, gpuPeak ?? 76),
                GpuClockMhz: isCpu ? null : new MetricStats<int>(2520, 2580, 2640),
                GpuPowerWatts: isCpu || !gpuW.HasValue ? null : new MetricStats<double>(Math.Max(1, gpuW.Value - 3), gpuW.Value, gpuW.Value + 8)));
    }

    // -------------------------------------------------------------------------
    // 1. Unified ComputeSustainedCombinedWatts parity (dGPU, Intel iGPU, AMD iGPU) + C# <-> JS parity
    // -------------------------------------------------------------------------

    [Fact]
    public void ComputeSustainedCombinedWatts_PhysicalAccuracy_AndJsParity()
    {
        // dGPU: sum strictly when BOTH sensors >= 1.0 W; otherwise null (never masquerade GPU-only as combined budget)
        Assert.Equal(135.0, LaptopCheckupService.ComputeSustainedCombinedWatts(true, 40.0, 95.0));
        Assert.Equal(148.3, LaptopCheckupService.ComputeSustainedCombinedWatts(true, 48.1, 100.2));
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(true, null, 95.0));
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(true, 40.0, null));
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(true, 0.5, 95.0));

        // Intel iGPU (SoC PKG includes iGPU GT): never double-count 55 + 18 -> must be 55.0
        Assert.Equal(55.0, LaptopCheckupService.ComputeSustainedCombinedWatts(false, 55.0, 18.2));
        Assert.Equal(45.0, LaptopCheckupService.ComputeSustainedCombinedWatts(false, 45.0, null));

        // AMD APU (ADL2 ASIC_POWER can slightly exceed PDH PKG): take Max(42, 48) = 48.0, never sum 42 + 48 = 90!
        Assert.Equal(48.0, LaptopCheckupService.ComputeSustainedCombinedWatts(false, 42.0, 48.0));
        Assert.Equal(54.0, LaptopCheckupService.ComputeSustainedCombinedWatts(false, 54.0, 18.0));
        // When CPU package is missing on iGPU, never trust GPU-only rail (may be Intel GT or AMD GFX_POWER sub-rail)
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(false, null, 15.0));
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(null, 40.0, 95.0));

        // VRAM type inference (only unambiguous laptop series)
        Assert.Equal("GDDR7", LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce RTX 5070 Laptop GPU"));
        Assert.Equal("GDDR7", LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce RTX 5080 Laptop GPU"));
        Assert.Equal("GDDR6", LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce RTX 4060 Laptop GPU"));
        Assert.Equal("GDDR6", LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce RTX 3070 Ti Laptop GPU"));
        Assert.Equal("GDDR6", LaptopCheckupService.InferLaptopDgpuVramType("AMD Radeon RX 7700S"));
        Assert.Equal("GDDR6", LaptopCheckupService.InferLaptopDgpuVramType("Intel Arc A730M Graphics"));
        Assert.Null(LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce RTX 5050 Laptop GPU"));
        Assert.Null(LaptopCheckupService.InferLaptopDgpuVramType("NVIDIA GeForce GTX 1650"));
        Assert.Null(LaptopCheckupService.InferLaptopDgpuVramType("AMD Radeon(TM) 780M Graphics"));

        // Verify exact JS parity in scripts/leaderboard-verify.mjs & MIN_APP_VERSION == 1.7.7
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
        proc.StandardInput.Write(@"
import { MIN_APP_VERSION, computeSustainedCombinedWatts } from './scripts/leaderboard-verify.mjs';
console.log(JSON.stringify({
  minVer: MIN_APP_VERSION,
  dgpuBoth: computeSustainedCombinedWatts('dGPU', 40.0, 95.0),
  dgpuNoCpu: computeSustainedCombinedWatts('dGPU', null, 95.0),
  igpuIntel: computeSustainedCombinedWatts('iGPU', 55.0, 18.2),
  igpuAmd: computeSustainedCombinedWatts('iGPU', 42.0, 48.0),
  igpuNoCpu: computeSustainedCombinedWatts('iGPU', null, 15.0)
}));
");
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(10_000), "Node check timed out");
        Assert.True(proc.ExitCode == 0, $"Node exited {proc.ExitCode}: {stderr}");

        using var doc = JsonDocument.Parse(stdout.Trim());
        Assert.Equal("1.7.7", doc.RootElement.GetProperty("minVer").GetString());
        Assert.Equal(135.0, doc.RootElement.GetProperty("dgpuBoth").GetDouble());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("dgpuNoCpu").ValueKind);
        Assert.Equal(55.0, doc.RootElement.GetProperty("igpuIntel").GetDouble());
        Assert.Equal(48.0, doc.RootElement.GetProperty("igpuAmd").GetDouble());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("igpuNoCpu").ValueKind);
    }

    // -------------------------------------------------------------------------
    // 2. Unified 4-stage Full Combo, 30s pause, single-cooling-score reports, and Stage 4 fault anti-bypass
    // -------------------------------------------------------------------------

    [Fact]
    public void UnifiedFullCombo_Stage4FaultBlocksLeaderboard_AndPartialStage4ExcludedFromSummary()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var scRun = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 963, cpuMc: null, durSec: 15, coolingScore: null);
        var mcRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 9617, cpuW: 71.9, coolingScore: 82);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21929, gpuW: 100.2, coolingScore: 88);

        // 1) Incomplete Stage 4 (e.g. manual Stop at 40s during PL2 burst) MUST NOT pollute SustainedCombinedWatts on summary
        var partialStage4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuW: 80.0, gpuW: 115.0, coolingScore: 90, completed: false);
        var stPartial = new LaptopCheckupState(snap);
        stPartial.ThermalSlotResults[ThermalBaselineSlot.Cpu] = mcRun;
        stPartial.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        stPartial.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = partialStage4;
        var sumPartial = LaptopCheckupService.ResolveEffectiveCoolingSummary(stPartial);
        Assert.Equal("split", sumPartial.Scope);
        Assert.Equal(83, sumPartial.SplitScore);
        Assert.Null(sumPartial.SustainedCombinedWatts);
        Assert.Null(sumPartial.CombinedScore);

        // 2) Hardware fault on Stage 4 (ThermalAutoStopped): saved history entry MUST retain fault flag,
        //    MUST be blocked from leaderboard submission, and MUST NOT auto-save baseline!
        string tempHist = Path.Combine(Path.GetTempPath(), $"mt_v177_fault_hist_{Guid.NewGuid():N}.json");
        string tempBase = Path.Combine(Path.GetTempPath(), $"mt_v177_fault_base_{Guid.NewGuid():N}.json");
        try
        {
            var faultStage4 = MakeResult(
                ThermalLoadProfile.CpuAndGpu,
                isDiscrete: true,
                cpuPeak: 105,
                cpuSust: 104,
                cpuW: 65.0,
                gpuW: 95.0,
                coolingScore: 15,
                completed: false,
                verdict: CoolingVerdict.OverheatAutoStop,
                thermalAutoStopped: true);

            var faultEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                scRun, mcRun, gpuRun, "HONOR DRA-XX",
                out bool autoSavedFault,
                historyPathOverride: tempHist,
                baselinePathOverride: tempBase,
                snapshot: snap,
                comboRun: faultStage4);

            Assert.NotNull(faultEntry);
            Assert.False(autoSavedFault);
            Assert.Contains("thermal_autostop", faultEntry!.CoolingFlags ?? []);
            Assert.Null(faultEntry.ComboCpuAvgW);
            Assert.Null(faultEntry.ComboGpuAvgW);
            Assert.False(LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(faultEntry));

            var baseStoreAfterFault = LaptopCheckupService.LoadThermalBaselineStore(tempBase);
            Assert.Null(baseStoreAfterFault.CpuAndGpu);

            // 3) Clean completed 4-stage Full Combo saves baseline with ComboCpuAvgW/ComboGpuAvgW and correct ResolvePowerWattsForHistory
            var cleanStage4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 95, cpuSust: 93, gpuPeak: 84, gpuMed: 82, cpuW: 40.0, gpuW: 95.0, coolingScore: 79);
            var cleanEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                scRun, mcRun, gpuRun, "HONOR DRA-XX",
                out bool autoSavedClean,
                historyPathOverride: tempHist,
                baselinePathOverride: tempBase,
                snapshot: snap,
                comboRun: cleanStage4);

            Assert.NotNull(cleanEntry);
            Assert.True(autoSavedClean);
            Assert.Equal(40.0, cleanEntry!.ComboCpuAvgW);
            Assert.Equal(95.0, cleanEntry.ComboGpuAvgW);
            // ResolvePowerWattsForHistory must return Stage 4 sustained 135W, NOT standalone 71.9 + 100.2 = 172.1W!
            Assert.Equal(135.0, LaptopCheckupService.ResolvePowerWattsForHistory(cleanEntry));

            var cleanStore = LaptopCheckupService.LoadThermalBaselineStore(tempBase);
            Assert.NotNull(cleanStore.CpuAndGpu);
            Assert.Equal(40.0, cleanStore.CpuAndGpu!.ComboCpuAvgW);
            Assert.Equal(95.0, cleanStore.CpuAndGpu.ComboGpuAvgW);
            Assert.Equal(cleanEntry.ComboScore, cleanStore.CpuAndGpu.ComboScore);
            Assert.Equal(83, cleanStore.CpuAndGpu.CoolingScore);

            // Split cooling details report includes Stage 4 sustained watts & breakdown
            var diag = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(mcRun, gpuRun, cleanStage4);
            var details = LaptopCheckupService.BuildSplitCoolingDetailsReport(mcRun, gpuRun, cleanStage4, diag);
            Assert.Equal(83, details.Score);
            Assert.Contains(details.Metrics, m => m.Value.Contains("⚡ 135", StringComparison.Ordinal));
        }
        finally
        {
            if (File.Exists(tempHist)) File.Delete(tempHist);
            if (File.Exists(tempBase)) File.Delete(tempBase);
        }
    }

    // -------------------------------------------------------------------------
    // 3. Compare-with-baseline uses standalone CPU/GPU stages (no false red minus from Stage 4) + Thermal Budget row
    // -------------------------------------------------------------------------

    [Fact]
    public void FullCombo_CompareTable_UsesStandaloneChipWatts_AndShowsThermalBudgetRow()
    {
        RunOnSta(() =>
        {
            var prevLang = L.OverrideForTests;
            L.OverrideForTests = AppLanguage.Russian;
            try
            {
                var scMcRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 963, cpuMc: 9617, cpuW: 72.0, coolingScore: 82, coolDrop: 38);
                var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21929, gpuW: 100.0, coolingScore: 88, coolDrop: 36);
                var stage4Run = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 95, cpuSust: 93, gpuPeak: 84, gpuMed: 82, cpuW: 40.0, gpuW: 95.0, coolingScore: 79, coolDrop: 31);

                var baseStore = new ThermalBaselineStore
                {
                    Cpu = LaptopCheckupService.CreateBaselineRecordFromResult(scMcRun with { SustainedCpuWatts = 70.0 }, "HONOR DRA-XX"),
                    Gpu = LaptopCheckupService.CreateBaselineRecordFromResult(gpuRun with { AvgGpuWatts = 98.0 }, "HONOR DRA-XX"),
                    CpuAndGpu = LaptopCheckupService.CreateBaselineRecordFromResult(stage4Run, "HONOR DRA-XX") with
                    {
                        ComboScore = 13210,
                        CoolingScore = 79,
                        ComboCpuAvgW = 37.0,
                        ComboGpuAvgW = 85.0
                    }
                };

                using var form = (LaptopCheckupWizardForm)LaptopCheckupWizardForm.BuildDialogForTest(
                    initialStep: 4,
                    seedStep5Results: false,
                    runMode: BenchmarkRunMode.ComboSequential,
                    hasDiscreteGpuOverride: true,
                    baselineStoreOverride: baseStore);
                _ = form.Handle;
                form.PopulateSyntheticThermalStateForTest(scMcRun, gpuRun, stage4Run, BenchmarkRunMode.ComboSequential, targetStep: 4);
                form.PerformLayout();

                var tblCompare = form.Controls.Find("tblModelBaselineCompare", true).OfType<TableLayoutPanel>().Single();
                var rows = new Dictionary<string, (string Cur, string Bas, string Delta)>(StringComparer.Ordinal);
                for (int r = 1; r < tblCompare.RowCount; r++)
                {
                    string m = tblCompare.GetControlFromPosition(0, r)?.Text ?? "";
                    string c = tblCompare.GetControlFromPosition(1, r)?.Text ?? "";
                    string b = tblCompare.GetControlFromPosition(2, r)?.Text ?? "";
                    string d = tblCompare.GetControlFromPosition(3, r)?.Text ?? "";
                    if (!string.IsNullOrEmpty(m))
                        rows[m] = (c, b, d);
                }

                // CPU Power MUST come from Stage 2 (72.0 Вт), NOT Stage 4 (40.0 Вт)!
                Assert.True(rows.TryGetValue("Мощность CPU", out var cpuRow));
                Assert.Contains("72", cpuRow.Cur);
                Assert.DoesNotContain("40", cpuRow.Cur);

                // GPU Power MUST come from Stage 3 (100.0 Вт), NOT Stage 4 (95.0 Вт)!
                Assert.True(rows.TryGetValue("Мощность GPU", out var gpuRow));
                Assert.Contains("100", gpuRow.Cur);

                // Thermal budget row MUST compare 135 Вт vs 122 Вт -> +13 Вт, with NO second cooling score row!
                Assert.True(rows.TryGetValue("Теплопакет (CPU + GPU)", out var budgetRow));
                Assert.Contains("135", budgetRow.Cur);
                Assert.Contains("122", budgetRow.Bas);
                Assert.Contains("+13", budgetRow.Delta);
                Assert.DoesNotContain(rows.Keys, k => k.Contains("Охлаждение (CPU + GPU)", StringComparison.Ordinal));
            }
            finally
            {
                L.OverrideForTests = prevLang;
            }
        });
    }

    // -------------------------------------------------------------------------
    // 4. Multi-DPI (6 profiles x RU/EN/ZH) audit for v1.7.7 UI + optional real screenshot capture
    // -------------------------------------------------------------------------

    [Fact]
    public void V177_UnifiedHeroModeTiles_CoolingDetails_HistoryDetails_CleanAcross6DpiProfiles()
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

            string? shotDir = Environment.GetEnvironmentVariable("MAGICTRAY_CAPTURE_V177_SHOTS");
            if (!string.IsNullOrWhiteSpace(shotDir))
                Directory.CreateDirectory(shotDir);

            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
            {
                IsLaptop = true,
                SystemVendor = "HONOR",
                SystemModel = "DRA-XX",
                SystemFamily = "HONOR MagicBook",
                CpuName = "Intel Core Ultra 9 185H",
                GpuSummary = "NVIDIA GeForce RTX 4060 Laptop GPU"
            };
            var scMcRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 963, cpuMc: 9617, cpuPeak: 101, cpuSust: 99, cpuW: 71.9, coolingScore: 82, coolDrop: 38);
            var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuPeak: 84, gpuMed: 82, gpuW: 100.2, gpuScore: 21929, coolingScore: 88, coolDrop: 36);
            var stage4Run = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 95, cpuSust: 93, gpuPeak: 84, gpuMed: 82, cpuW: 40.0, gpuW: 95.0, coolingScore: 79, coolDrop: 31);
            var stage4Diag = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(scMcRun, gpuRun, stage4Run);
            var sampleHistoryEntry = LaptopCheckupService.CreateComboHistoryEntry(scMcRun, scMcRun, gpuRun, "HONOR DRA-XX", snap, stage4Run);
            var baseStore = new ThermalBaselineStore
            {
                Cpu = LaptopCheckupService.CreateBaselineRecordFromResult(scMcRun with { SustainedCpuWatts = 66.0, PeakCpuTempC = 104 }, "HONOR DRA-XX"),
                Gpu = LaptopCheckupService.CreateBaselineRecordFromResult(gpuRun with { AvgGpuWatts = 96.0, PeakGpuTempC = 86 }, "HONOR DRA-XX"),
                CpuAndGpu = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(sampleHistoryEntry) with
                {
                    ComboScore = 13210,
                    CoolingScore = 79,
                    ComboCpuAvgW = 37.0,
                    ComboGpuAvgW = 85.0
                }
            };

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
                            // A) Main Wizard Step 4 (dGPU laptop: 1 hero Full Combo + 4 single tiles, NO cmbThermalDuration)
                            using var form = (LaptopCheckupWizardForm)LaptopCheckupWizardForm.BuildDialogForTest(
                                initialStep: 4,
                                seedStep5Results: false,
                                runMode: BenchmarkRunMode.ComboSequential,
                                hasDiscreteGpuOverride: true,
                                baselineStoreOverride: baseStore);
                            _ = form.Handle;
                            form.PopulateSyntheticThermalStateForTest(scMcRun, gpuRun, stage4Run, BenchmarkRunMode.ComboSequential, targetStep: 4);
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

                            Assert.Empty(form.Controls.Find("cmbThermalDuration", true));
                            var lblWatts = form.Controls.Find("lblThermalCoolingWatts", true).OfType<Label>().FirstOrDefault();
                            Assert.NotNull(lblWatts);
                            Assert.Contains("⚡ 135", lblWatts!.Text);

                            var issuesMain = ThemePalette.InspectLayoutOverflow(form);
                            Assert.True(
                                issuesMain.Count == 0,
                                $"v1.7.7 Wizard Step 4 overflow [{lang}, {name}]:\n"
                                + string.Join("\n", issuesMain.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            // B) Unified Cooling Details dialog (with Stage 4 sustained watts & breakdown)
                            using var coolDlg = LaptopCheckupWizardForm.BuildCoolingDetailsDialogForTest(
                                gpuRun, scMcRun, gpuRun, "split", stage4Run, stage4Diag);
                            _ = coolDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(coolDlg, workingAreaOverride: wa);
                            coolDlg.PerformLayout();
                            var issuesCool = ThemePalette.InspectLayoutOverflow(coolDlg);
                            Assert.True(
                                issuesCool.Count == 0,
                                $"v1.7.7 CoolingDetails overflow [{lang}, {name}]:\n"
                                + string.Join("\n", issuesCool.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            // C) History Entry Details dialog (with GDDR6 VRAM type + ⚡ 135 W)
                            using var histDlg = form.BuildHistoryEntryDetailsDialogForTest(sampleHistoryEntry, baseStore);
                            _ = histDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(histDlg, workingAreaOverride: wa);
                            histDlg.PerformLayout();
                            var issuesHist = ThemePalette.InspectLayoutOverflow(histDlg);
                            Assert.True(
                                issuesHist.Count == 0,
                                $"v1.7.7 HistoryDetails overflow [{lang}, {name}]:\n"
                                + string.Join("\n", issuesHist.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            // D) Leaderboard Preview dialog (single cooling pill + ⚡ 135 W pill)
                            using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(
                                hmacKeyOverride: "v177-test-key", withCombinedAndUpdateWarn: true);
                            _ = lbDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(lbDlg, workingAreaOverride: wa);
                            lbDlg.PerformLayout();
                            var issuesLb = ThemePalette.InspectLayoutOverflow(lbDlg);
                            Assert.True(
                                issuesLb.Count == 0,
                                $"v1.7.7 LeaderboardPreview overflow [{lang}, {name}]:\n"
                                + string.Join("\n", issuesLb.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            // Capture real WinForms screenshots at 150% DPI RU (matching typical laptop display) when requested
                            if (!string.IsNullOrWhiteSpace(shotDir) && lang == AppLanguage.Russian && name == "1920x1040_150")
                            {
                                using (var bmp = new Bitmap(form.Width, form.Height))
                                {
                                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_wizard_step4_top_150.png"), ImageFormat.Png);
                                }
                                form.ScrollToControlForTest("kpiCardCooling");
                                Application.DoEvents();
                                using (var bmp = new Bitmap(form.Width, form.Height))
                                {
                                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_wizard_step4_cooling_compare_150.png"), ImageFormat.Png);
                                }
                                // Switch to Step 5 Report tab
                                form.PopulateSyntheticThermalStateForTest(scMcRun, gpuRun, stage4Run, BenchmarkRunMode.ComboSequential, targetStep: 5);
                                Application.DoEvents();
                                using (var bmp = new Bitmap(form.Width, form.Height))
                                {
                                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_wizard_step5_report_150.png"), ImageFormat.Png);
                                }
                                // Capture Cooling Details, History Details, and Leaderboard Preview dialogs
                                coolDlg.Show();
                                Application.DoEvents();
                                using (var bmp = new Bitmap(coolDlg.Width, coolDlg.Height))
                                {
                                    coolDlg.DrawToBitmap(bmp, new Rectangle(0, 0, coolDlg.Width, coolDlg.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_cooling_details_150.png"), ImageFormat.Png);
                                }
                                coolDlg.Hide();

                                histDlg.Show();
                                Application.DoEvents();
                                using (var bmp = new Bitmap(histDlg.Width, histDlg.Height))
                                {
                                    histDlg.DrawToBitmap(bmp, new Rectangle(0, 0, histDlg.Width, histDlg.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_history_details_150.png"), ImageFormat.Png);
                                }
                                histDlg.Hide();

                                lbDlg.Show();
                                Application.DoEvents();
                                using (var bmp = new Bitmap(lbDlg.Width, lbDlg.Height))
                                {
                                    lbDlg.DrawToBitmap(bmp, new Rectangle(0, 0, lbDlg.Width, lbDlg.Height));
                                    bmp.Save(Path.Combine(shotDir, "real_leaderboard_preview_150.png"), ImageFormat.Png);
                                }
                                lbDlg.Hide();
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
        });
    }

    // -------------------------------------------------------------------------
    // 5. Local History Table: single cooling score + ⚡ W, ☑ deltas, sorting by PowerWatts, and real screenshot
    // -------------------------------------------------------------------------

    [Fact]
    public void LocalHistoryGrid_ShowsThermalWatts_CompareDeltas_AndPowerWattsSort()
    {
        RunOnSta(() =>
        {
            var prevLang = L.OverrideForTests;
            float? prevScale = ThemePalette.DpiScaleOverrideForTest;
            L.OverrideForTests = AppLanguage.Russian;
            ThemePalette.DpiScaleOverrideForTest = 1.50f;
            try
            {
                var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
                {
                    IsLaptop = true,
                    SystemVendor = "HONOR",
                    SystemModel = "DRA-XX",
                    SystemFamily = "HONOR MagicBook",
                    CpuName = "Intel Core Ultra 9 185H",
                    GpuSummary = "NVIDIA GeForce RTX 4060 Laptop GPU"
                };
                var baseScMc = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuSc: 963, cpuMc: 9617, cpuPeak: 101, cpuSust: 99, cpuW: 71.9, coolingScore: 82, coolDrop: 38);
                var baseGpu = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuPeak: 84, gpuMed: 82, gpuW: 100.2, gpuScore: 21929, coolingScore: 88, coolDrop: 36);
                var baseS4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 95, cpuSust: 93, gpuPeak: 84, gpuMed: 82, cpuW: 40.0, gpuW: 95.0, coolingScore: 79, coolDrop: 31);

                var e1 = LaptopCheckupService.CreateComboHistoryEntry(baseScMc, baseScMc, baseGpu, "HONOR DRA-XX", snap, baseS4) with
                {
                    Id = "v177-h1",
                    CapturedAtUtc = DateTime.UtcNow.AddMinutes(-10),
                    Note = "После чистки"
                };
                var e2 = LaptopCheckupService.CreateComboHistoryEntry(
                    baseScMc with { CpuSingleScore = 958 },
                    baseScMc with { CpuMultiScore = 9120, CpuScore = 9120, PeakCpuTempC = 104, SustainedCpuTempC = 102, SustainedCpuWatts = 66.0, CoolingScore = 76, CoolDownDropC = 29, ThroughputDropPercent = 4.6 },
                    baseGpu with { GpuScore = 20980, PeakGpuTempC = 86, AvgGpuTempC = 84, AvgGpuWatts = 96.0, CoolingScore = 82, CoolDownDropC = 29 },
                    "HONOR DRA-XX", snap,
                    baseS4 with { SustainedCpuWatts = 37.0, AvgGpuWatts = 85.0, CoolingScore = 74 }) with
                {
                    Id = "v177-h2",
                    CapturedAtUtc = DateTime.UtcNow.AddHours(-5),
                    Note = "До замены пасты"
                };
                var e3 = LaptopCheckupService.CreateComboHistoryEntry(
                    baseScMc with { CpuSingleScore = 920, PowerModeLabel = "Smart" },
                    baseScMc with { CpuMultiScore = 7450, CpuScore = 7450, PeakCpuTempC = 86, SustainedCpuTempC = 84, SustainedCpuWatts = 45.0, CoolingScore = 91, CoolDownDropC = 34, PowerModeLabel = "Smart" },
                    baseGpu with { GpuScore = 15620, PeakGpuTempC = 74, AvgGpuTempC = 72, AvgGpuWatts = 70.0, CoolingScore = 93, CoolDownDropC = 33, PowerModeLabel = "Smart" },
                    "HONOR DRA-XX", snap,
                    baseS4 with { SustainedCpuWatts = 28.0, AvgGpuWatts = 64.0, CoolingScore = 89, PowerModeLabel = "Smart" }) with
                {
                    Id = "v177-h3",
                    CapturedAtUtc = DateTime.UtcNow.AddDays(-1),
                    Note = "Тихий Smart"
                };
                var e4 = LaptopCheckupService.CreateHistoryEntryFromResult(baseScMc, "HONOR DRA-XX", snap) with
                {
                    Id = "v177-h4",
                    CapturedAtUtc = DateTime.UtcNow.AddDays(-2),
                    Note = "Только CPU"
                };

                var baseStore = new ThermalBaselineStore { CpuAndGpu = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(e1) };

                using var form = (LaptopCheckupWizardForm)LaptopCheckupWizardForm.BuildDialogForTest(
                    initialStep: 4,
                    seedStep5Results: false,
                    runMode: BenchmarkRunMode.ComboSequential,
                    hasDiscreteGpuOverride: true,
                    baselineStoreOverride: baseStore,
                    historyEntriesOverride: [e1, e2, e3, e4]);
                _ = form.Handle;
                ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: new Rectangle(0, 0, 1920, 1040));

                string? shotDir = Environment.GetEnvironmentVariable("MAGICTRAY_CAPTURE_V177_SHOTS");
                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    Directory.CreateDirectory(shotDir);
                    form.Show();
                    Application.DoEvents();
                }

                // Switch to Run History sub-tab
                var btnHistTab = form.Controls.Find("btnStep5SubHistory", true).OfType<Button>().Single();
                btnHistTab.PerformClick();
                if (!string.IsNullOrWhiteSpace(shotDir))
                    Application.DoEvents();

                var dgv = form.Controls.Find("dgvThermalHistory", true).OfType<DataGridView>().Single();
                var cmbSort = form.Controls.Find("cmbHistorySort", true).OfType<ComboBox>().Single();
                Assert.Equal(4, dgv.Rows.Count);

                // Row 0 (e1): single cooling score + ⚡ 135 Вт, NO duplicate "CPU+GPU 79"
                string cool0 = dgv.Rows[0].Cells[7].Value?.ToString() ?? "";
                Assert.Contains("83/100", cool0);
                Assert.Contains("⚡ 135 Вт", cool0);
                Assert.DoesNotContain("CPU+GPU 79", cool0);

                // Row 3 (e4 single CPU): explicit (CPU) tag, NO combined watts
                string cool3 = dgv.Rows[3].Cells[7].Value?.ToString() ?? "";
                Assert.Contains("82/100 (CPU)", cool3);
                Assert.DoesNotContain("⚡", cool3);

                // Sort by ⚡ Теплопакет (Вт) (index 3): e1 (135W) > e2 (122W) > e3 (92W) > e4 (71.9W)
                cmbSort.SelectedIndex = 3;
                if (!string.IsNullOrWhiteSpace(shotDir))
                    Application.DoEvents();
                Assert.Equal("v177-h1", ((BenchmarkHistoryEntry)dgv.Rows[0].Tag!).Id);
                Assert.Equal("v177-h2", ((BenchmarkHistoryEntry)dgv.Rows[1].Tag!).Id);
                Assert.Equal("v177-h3", ((BenchmarkHistoryEntry)dgv.Rows[2].Tag!).Id);

                // Audit M2: Clicking Cooling (W) header while sorted by PowerWatts toggles asc/desc instead of resetting to CoolingScore
                var onColHdrClick = typeof(DataGridView).GetMethod("OnColumnHeaderMouseClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                onColHdrClick!.Invoke(dgv, [new DataGridViewCellMouseEventArgs(7, -1, 10, 10, new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0))]);
                Assert.Equal(3, cmbSort.SelectedIndex);
                Assert.Equal("v177-h4", ((BenchmarkHistoryEntry)dgv.Rows[0].Tag!).Id); // ascending: lowest watts first
                // Toggle back to descending for compare check & screenshot
                onColHdrClick.Invoke(dgv, [new DataGridViewCellMouseEventArgs(7, -1, 10, 10, new MouseEventArgs(MouseButtons.Left, 1, 10, 10, 0))]);
                Assert.Equal("v177-h1", ((BenchmarkHistoryEntry)dgv.Rows[0].Tag!).Id);

                // Activate ☑ compare on Row 0 (e1, 83/100, 135W) via CellClick reflection/simulation -> verify cooling & watt deltas
                var onCellClick = typeof(DataGridView).GetMethod("OnCellClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                onCellClick!.Invoke(dgv, [new DataGridViewCellEventArgs(0, 0)]);
                if (!string.IsNullOrWhiteSpace(shotDir))
                    Application.DoEvents();

                string coolAfterCmpRow1 = dgv.Rows[1].Cells[7].Value?.ToString() ?? "";
                string coolAfterCmpRow2 = dgv.Rows[2].Cells[7].Value?.ToString() ?? "";
                string coolAfterCmpRow3 = dgv.Rows[3].Cells[7].Value?.ToString() ?? "";
                Assert.Contains("(-13)", coolAfterCmpRow1.Replace('−', '-'));
                Assert.Contains("(-43)", coolAfterCmpRow2.Replace('−', '-'));
                // Single-chip CPU row MUST NOT show delta against Full Combo
                Assert.DoesNotContain("(-", coolAfterCmpRow3.Replace('−', '-'));
                Assert.DoesNotContain("(+", coolAfterCmpRow3);

                var issuesHistGrid = ThemePalette.InspectLayoutOverflow(form);
                Assert.True(
                    issuesHistGrid.Count == 0,
                    $"v1.7.7 LocalHistoryGrid overflow:\n"
                    + string.Join("\n", issuesHistGrid.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                if (!string.IsNullOrWhiteSpace(shotDir))
                {
                    form.ScrollToControlForTest("dgvThermalHistory");
                    Application.DoEvents();
                    using var bmp = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(Path.Combine(shotDir, "real_wizard_history_table_150.png"), ImageFormat.Png);
                    form.Hide();
                }
            }
            finally
            {
                L.OverrideForTests = prevLang;
                ThemePalette.DpiScaleOverrideForTest = prevScale;
            }
        });
    }

    // -------------------------------------------------------------------------
    // 6. Audit Round 1 regressions: B1 (no standalone watt leak into Stage 4 history export),
    //    B2 (JS _isGroup never fabricates watts from separate medians), M4 (Stage 4 VramErrorCount)
    // -------------------------------------------------------------------------

    [Fact]
    public void AuditRegressions_HistoryExportNoStage23Leak_Stage4VramErrors_AndJsGroupNullGuard()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var scRun = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 963, cpuMc: null, durSec: 15, coolingScore: null);
        var mcRun = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 9617, cpuW: 72.0, cpuSust: 99, cpuPeak: 101, coolingScore: 82);
        var gpuRun = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuScore: 21929, gpuW: 100.0, gpuMed: 82, gpuPeak: 84, coolingScore: 88) with { VramErrorCount = 0 };

        // B1: Stage 4 on dGPU had NO CPU watt sensor (ComboCpuAvgW = null), only GPU 95W ->
        // BuildLeaderboardPayloadFromHistoryEntry MUST keep ComboCpuAvgW == null (NEVER fabricate 72 + 95 = 167W from Stage 2!).
        var stage4NoCpuW = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuW: null, gpuW: 95.0, cpuSust: 93, gpuMed: 82, coolingScore: 79) with
        {
            VramErrorCount = 3 // M4: VRAM error occurring only under hot Stage 4
        };
        var entry = LaptopCheckupService.CreateComboHistoryEntry(scRun, mcRun, gpuRun, "HONOR DRA-XX", snap, stage4NoCpuW);
        Assert.Null(entry.ComboCpuAvgW);
        Assert.Equal(95.0, entry.ComboGpuAvgW);
        Assert.Equal(3, entry.VramErrorCount);
        Assert.Contains("vram_errors", entry.CoolingFlags ?? []);

        const string key = "v177-b1-test-key";
        var signedEntry = entry with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(entry, key) };
        var payload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(signedEntry, snap, hmacKeyOverride: key);
        Assert.Equal("split", payload.CoolingScope);
        Assert.Null(payload.ComboCpuAvgW);
        Assert.Equal(95.0, payload.ComboGpuAvgW);
        Assert.Null(LaptopCheckupService.ComputeSustainedCombinedWatts(true, payload.ComboCpuAvgW, payload.ComboGpuAvgW));
        Assert.Equal(3, payload.VramErrors);

        // Positive inverse: when Stage 4 DOES have both sensors (40 + 95), history export preserves both accurately
        var stage4Full = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuW: 40.0, gpuW: 95.0, cpuSust: 93, gpuMed: 82, coolingScore: 79);
        var fullEntry = LaptopCheckupService.CreateComboHistoryEntry(scRun, mcRun, gpuRun, "HONOR DRA-XX", snap, stage4Full);
        var fullSigned = fullEntry with { IntegritySig = LaptopCheckupService.ComputeHistoryEntryIntegritySig(fullEntry, key) };
        var fullPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(fullSigned, snap, hmacKeyOverride: key);
        Assert.Equal(40.0, fullPayload.ComboCpuAvgW);
        Assert.Equal(95.0, fullPayload.ComboGpuAvgW);
        Assert.Equal(135.0, LaptopCheckupService.ComputeSustainedCombinedWatts(true, fullPayload.ComboCpuAvgW, fullPayload.ComboGpuAvgW));

        // B2: Verify leaderboard/app.js computeSustainedCombinedWatts NEVER fabricates watts on _isGroup when comboTotalW == null
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string appJsPath = Path.Combine(repoRoot, "leaderboard", "app.js");
        string appJs = File.ReadAllText(appJsPath);
        int fnStart = appJs.IndexOf("function computeSustainedCombinedWatts(row)", StringComparison.Ordinal);
        int fnEnd = appJs.IndexOf("function resolveEffectiveCoolingScope(row)", fnStart, StringComparison.Ordinal);
        Assert.True(fnStart >= 0 && fnEnd > fnStart);
        string fnSrc = appJs[fnStart..fnEnd];

        var psi = new ProcessStartInfo("node", "--input-type=module")
        {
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
{fnSrc}
console.log(JSON.stringify({{
  groupNull: computeSustainedCombinedWatts({{ _isGroup: true, gpuType: 'dGPU', comboTotalW: null, comboCpuAvgW: 40, comboGpuAvgW: 95 }}),
  groupValid: computeSustainedCombinedWatts({{ _isGroup: true, gpuType: 'dGPU', comboTotalW: 135, comboCpuAvgW: 40, comboGpuAvgW: 95 }}),
  singleDgpu: computeSustainedCombinedWatts({{ _isGroup: false, gpuType: 'dGPU', comboCpuAvgW: 40, comboGpuAvgW: 95 }}),
  singleIgpu: computeSustainedCombinedWatts({{ _isGroup: false, gpuType: 'iGPU', comboCpuAvgW: 42, comboGpuAvgW: 48 }})
}}));
");
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(10_000), "Node check timed out");
        Assert.True(proc.ExitCode == 0, $"Node failed: {stderr}");

        using var doc = JsonDocument.Parse(stdout.Trim());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("groupNull").ValueKind);
        Assert.Equal(135.0, doc.RootElement.GetProperty("groupValid").GetDouble());
        Assert.Equal(135.0, doc.RootElement.GetProperty("singleDgpu").GetDouble());
        Assert.Equal(48.0, doc.RootElement.GetProperty("singleIgpu").GetDouble());
    }

    [Fact]
    public void V177_BiosPowerModes_HonorWinMaxAndHuaweiBalancedLabels()
    {
        // 5-mode HONOR Win: only Ultimate HUNTER is max; regular HUNTER (code 1) is NOT max yet.
        Assert.True(LaptopCheckupService.IsPowerModeMax("Ultimate HUNTER", supportsHonorWinModes: true, hasDiscreteNvidiaGpu: true));
        Assert.False(LaptopCheckupService.IsPowerModeMax("HUNTER", supportsHonorWinModes: true, hasDiscreteNvidiaGpu: true));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Silent Performance", supportsHonorWinModes: true, hasDiscreteNvidiaGpu: true));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Smart", supportsHonorWinModes: true, hasDiscreteNvidiaGpu: true));

        // 3-mode HONOR dGPU (DRA-XX / DRB-P): only HUNTER is max; Performance is NOT max.
        Assert.True(LaptopCheckupService.IsPowerModeMax("HUNTER", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: true));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Performance", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: true));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Smart", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: true));

        // 2-mode HONOR/HUAWEI iGPU: Performance is max; Smart / Balanced are NOT max.
        Assert.True(LaptopCheckupService.IsPowerModeMax("Performance", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: false));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Smart", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: false));
        Assert.False(LaptopCheckupService.IsPowerModeMax("Balanced", supportsHonorWinModes: false, hasDiscreteNvidiaGpu: false));

        // HUAWEI MateBook WMI maps base mode (0) to Balanced rather than HONOR's Smart.
        Assert.Equal("Balanced", LaptopCheckupService.ResolvePowerModeKey(
            hasHonorWmi: true, supportsHonorWinModes: false, honorFiveMode: null,
            honorHunterActive: false, honorPerformanceActive: false,
            windowsOverlayLabel: null, activePowerPlanName: null, isHuaweiDevice: true));
        Assert.Equal("Performance", LaptopCheckupService.ResolvePowerModeKey(
            hasHonorWmi: true, supportsHonorWinModes: false, honorFiveMode: null,
            honorHunterActive: false, honorPerformanceActive: true,
            windowsOverlayLabel: null, activePowerPlanName: null, isHuaweiDevice: true));
        Assert.Equal("Smart", LaptopCheckupService.ResolvePowerModeKey(
            hasHonorWmi: true, supportsHonorWinModes: false, honorFiveMode: null,
            honorHunterActive: false, honorPerformanceActive: false,
            windowsOverlayLabel: null, activePowerPlanName: null, isHuaweiDevice: false));

        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal("Сбалансированный", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("Сбаланс.", BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("Умный (Smart)", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: false));
            Assert.Equal("Умный", BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart, isHuawei: false));

            L.OverrideForTests = AppLanguage.English;
            Assert.Equal("Balanced", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("Balanced", BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("Smart", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: false));

            L.OverrideForTests = AppLanguage.Chinese;
            Assert.Equal("平衡模式", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("平衡", BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart, isHuawei: true));
            Assert.Equal("智能模式", BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, isHuawei: false));
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void V177_Audit2_FullComboBaselineDelta_NoFalseOverheatAndRealDegradationDetected()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        // Healthy 4-stage Full Combo where Stage 4 naturally runs hotter & with lower shared-budget scores than standalone Stage 2/3.
        var sc = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 1050);
        var mc = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 11000, cpuPeak: 82, cpuSust: 80, cpuW: 72.0, coolingScore: 92, coolDrop: 34);
        var gpu = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuPeak: 72, gpuMed: 70, gpuW: 105.0, gpuScore: 22000, coolingScore: 96, coolDrop: 32);
        var stage4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 94, cpuSust: 92, gpuPeak: 82, gpuMed: 80, cpuW: 40.0, gpuW: 95.0, gpuScore: 18000, coolingScore: 79, coolDrop: 28) with
        {
            CpuScore = 6500,
            CpuMultiScore = 6500
        };

        var comboEntry = LaptopCheckupService.CreateComboHistoryEntry(sc, mc, gpu, "HONOR DRA-XX", snap, stage4);
        var cpuBase = LaptopCheckupService.CreateBaselineRecordFromResult(mc, "HONOR DRA-XX");
        var gpuBase = LaptopCheckupService.CreateBaselineRecordFromResult(gpu, "HONOR DRA-XX");
        var comboBase = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(comboEntry);

        Assert.True(LaptopCheckupService.IsCompositeComboBaseline(comboBase));
        Assert.Equal(92, comboBase.ComboCpuMedianC);
        Assert.Equal(80, comboBase.ComboGpuMedianC);
        Assert.Equal("split", comboBase.CoolingScope);

        // Comparing the exact same healthy Stage 4 against its own composite Full Combo baseline MUST be Normal (NOT MaintenanceRecommended).
        var cpuDelta = LaptopCheckupService.EvaluateThermalDelta(cpuBase, mc, "HONOR DRA-XX");
        var gpuDelta = LaptopCheckupService.EvaluateThermalDelta(gpuBase, gpu, "HONOR DRA-XX");
        var stage4Delta = LaptopCheckupService.EvaluateThermalDelta(comboBase, stage4, "HONOR DRA-XX");
        Assert.Equal(ThermalDeltaVerdict.Normal, stage4Delta.Verdict);
        Assert.Equal(0, stage4Delta.PeakDeltaC);
        Assert.Equal(0, stage4Delta.GpuPeakDeltaC);
        Assert.Equal(92, stage4Delta.CurrentPeakC);
        Assert.Equal(80, stage4Delta.CurrentGpuPeakC);
        string normalSummary = LaptopCheckupService.FormatThermalDeltaSummary(stage4Delta);
        Assert.Contains("CPU 92°C vs 92°C (0°C)", normalSummary);
        Assert.Contains("GPU 80°C vs 80°C (0°C)", normalSummary);
        Assert.DoesNotContain("vs 82°C", normalSummary);
        Assert.DoesNotContain("vs 72°C", normalSummary);

        var cross = LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuDelta, gpuDelta, stage4Delta);
        Assert.Equal(CrossThermalDiagnosisKind.Healthy, cross.Kind);

        // Real cooling degradation on Stage 4 (+9 C higher temp or -24% total thermal budget) MUST trigger MaintenanceRecommended.
        var hotStage4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 103, cpuSust: 101, gpuPeak: 90, gpuMed: 88, cpuW: 40.0, gpuW: 95.0, gpuScore: 18000, coolingScore: 68, coolDrop: 20) with
        {
            CpuScore = 6500,
            CpuMultiScore = 6500
        };
        var hotDelta = LaptopCheckupService.EvaluateThermalDelta(comboBase, hotStage4, "HONOR DRA-XX");
        Assert.Equal(ThermalDeltaVerdict.MaintenanceRecommended, hotDelta.Verdict);
        var crossHot = LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuDelta, gpuDelta, hotDelta);
        Assert.Equal(CrossThermalDiagnosisKind.GeneralCoolingDustFirst, crossHot.Kind);

        var throttledWStage4 = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 94, cpuSust: 92, gpuPeak: 82, gpuMed: 80, cpuW: 30.0, gpuW: 72.0, gpuScore: 15000, coolingScore: 76, coolDrop: 26) with
        {
            CpuScore = 5200,
            CpuMultiScore = 5200
        };
        var lowWDelta = LaptopCheckupService.EvaluateThermalDelta(comboBase, throttledWStage4, "HONOR DRA-XX");
        Assert.Equal(ThermalDeltaVerdict.MaintenanceRecommended, lowWDelta.Verdict);
        Assert.NotNull(lowWDelta.ComboWattsDeltaPercent);
        string lowWSummary = LaptopCheckupService.FormatThermalDeltaSummary(lowWDelta);
        Assert.Contains("⚡ 102", lowWSummary);
        Assert.Contains("vs 135", lowWSummary);
        Assert.Contains("-24.4%", lowWSummary);

        // Runs with VRAM errors MUST NOT be eligible for auto or manual baseline save.
        Assert.True(LaptopCheckupService.CanSaveThermalBaseline(gpu));
        Assert.False(LaptopCheckupService.CanSaveThermalBaseline(gpu with { VramErrorCount = 1 }));

        // Legacy split baseline without Stage 4 telemetry (even if CombinedCoolingScore was set on v1.7.6 without temps/watts) MUST return NoBaseline instead of false overheat/Normal.
        var legacyEntryNoStage4 = LaptopCheckupService.CreateComboHistoryEntry(sc, mc, gpu, "HONOR DRA-XX", snap, comboRun: null);
        var legacyComboBase = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(legacyEntryNoStage4);
        var legacyDelta = LaptopCheckupService.EvaluateThermalDelta(legacyComboBase, stage4, "HONOR DRA-XX");
        Assert.Equal(ThermalDeltaVerdict.NoBaseline, legacyDelta.Verdict);
        var legacyCombinedOnlyBase = legacyComboBase with { CombinedCoolingScore = 79, ComboCpuAvgW = null, ComboGpuAvgW = null, ComboCpuMedianC = null, ComboGpuMedianC = null };
        Assert.Equal(ThermalDeltaVerdict.NoBaseline, LaptopCheckupService.EvaluateThermalDelta(legacyCombinedOnlyBase, hotStage4, "HONOR DRA-XX").Verdict);
    }

    [Fact]
    public void V177_Audit2_HistoryCompareOverrideAndBaselineGuards()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook"
        };
        var sc = MakeResult(ThermalLoadProfile.SingleCore, cpuSc: 1050);
        var mcOld = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 9000, cpuPeak: 95, cpuSust: 92, cpuW: 65.0, coolingScore: 80, coolDrop: 30);
        var gpuOld = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuPeak: 82, gpuMed: 80, gpuW: 95.0, gpuScore: 20000, coolingScore: 86, coolDrop: 30);
        var s4Old = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 94, cpuSust: 92, gpuPeak: 82, gpuMed: 80, cpuW: 40.0, gpuW: 95.0, coolingScore: 79, coolDrop: 28);
        var oldComboEntry = LaptopCheckupService.CreateComboHistoryEntry(sc, mcOld, gpuOld, "HONOR DRA-XX", snap, s4Old) with { Id = "old-combo" };

        var mcNew = MakeResult(ThermalLoadProfile.AllCoreCooling, cpuMc: 12000, cpuPeak: 84, cpuSust: 82, cpuW: 74.0, coolingScore: 90, coolDrop: 36);
        var gpuNew = MakeResult(ThermalLoadProfile.GpuD3d11, isDiscrete: true, gpuPeak: 76, gpuMed: 74, gpuW: 108.0, gpuScore: 24000, coolingScore: 94, coolDrop: 34);
        var s4New = MakeResult(ThermalLoadProfile.CpuAndGpu, isDiscrete: true, cpuPeak: 90, cpuSust: 88, gpuPeak: 78, gpuMed: 76, cpuW: 45.0, gpuW: 100.0, coolingScore: 85, coolDrop: 32);
        var newComboEntry = LaptopCheckupService.CreateComboHistoryEntry(sc, mcNew, gpuNew, "HONOR DRA-XX", snap, s4New) with { Id = "new-combo" };

        var store = new ThermalBaselineStore
        {
            Cpu = LaptopCheckupService.CreateBaselineRecordFromResult(mcOld, "HONOR DRA-XX"),
            Gpu = LaptopCheckupService.CreateBaselineRecordFromResult(gpuOld, "HONOR DRA-XX"),
            CpuAndGpu = LaptopCheckupService.CreateBaselineRecordFromHistoryEntry(oldComboEntry)
        };

        // 1. ResolveComparisonBaselineSlots for Full Combo history override MUST replace ALL 3 slots (never mix old store.Cpu/Gpu with override.Combo).
        var resolved = LaptopCheckupWizardForm.ResolveComparisonBaselineSlots(store, newComboEntry);
        Assert.Equal(12000, resolved.Cpu?.CpuMultiScore);
        Assert.Equal(24000, resolved.Gpu?.GpuScore);
        Assert.Equal(newComboEntry.ComboScore, resolved.Combo?.ComboScore);
        Assert.Equal(newComboEntry.CoolingScore, resolved.Combo?.CoolingScore);
        Assert.Equal("split", resolved.Combo?.CoolingScope);
        Assert.Equal(45.0, resolved.Combo?.ComboCpuAvgW);
        Assert.Equal(100.0, resolved.Combo?.ComboGpuAvgW);

        // 2. Cross-condition baseline isolation & fault promotion guards.
        string tmpDir = Path.Combine(Path.GetTempPath(), "MagicTray_V177_Audit2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string histPath = Path.Combine(tmpDir, "history.json");
            string basePath = Path.Combine(tmpDir, "baselines.json");

            // Seed AC/HUNTER/dGPU baseline with 135W Stage 4.
            var acComboEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                sc, mcOld, gpuOld, "HONOR DRA-XX", out _, histPath, basePath, snap, s4Old);
            Assert.NotNull(acComboEntry);

            // Promote an incompatible Battery/Smart/iGPU combo (without Stage 4) -> MUST NOT inherit 135W from old AC/HUNTER/dGPU baseline!
            var mcIgpuBat = mcOld with { OnAcPower = false, PowerModeLabel = "Smart" };
            var gpuIgpuBat = gpuOld with { OnAcPower = false, PowerModeLabel = "Smart", GpuTargetIsDiscrete = false, AvgGpuWatts = 25.0 };
            var igpuEntry = LaptopCheckupService.CreateComboHistoryEntry(sc with { OnAcPower = false, PowerModeLabel = "Smart" }, mcIgpuBat, gpuIgpuBat, "HONOR DRA-XX", snap, comboRun: null) with
            {
                Id = "igpu-bat-no-s4"
            };
            var faultedEntry = oldComboEntry with
            {
                Id = "faulted-tdr",
                CoolingFlags = ["gpu_tdr"]
            };
            var vramErrEntry = oldComboEntry with
            {
                Id = "faulted-vram",
                VramErrorCount = 2
            };
            var hist = LaptopCheckupService.LoadBenchmarkHistory(histPath);
            hist.Insert(0, igpuEntry);
            hist.Insert(0, faultedEntry);
            hist.Insert(0, vramErrEntry);
            LaptopCheckupService.SaveBenchmarkHistory(hist, histPath);

            // Faulted entries CANNOT be promoted manually to baseline.
            Assert.False(LaptopCheckupService.CanPromoteHistoryEntryToBaseline(faultedEntry));
            Assert.False(LaptopCheckupService.PromoteHistoryEntryToBaseline("faulted-tdr", out _, histPath, basePath));
            Assert.False(LaptopCheckupService.CanPromoteHistoryEntryToBaseline(vramErrEntry));
            Assert.False(LaptopCheckupService.PromoteHistoryEntryToBaseline("faulted-vram", out _, histPath, basePath));

            // Promoting incompatible iGPU Battery combo succeeds, and does NOT inherit dGPU 135W Stage 4 watts.
            Assert.True(LaptopCheckupService.CanPromoteHistoryEntryToBaseline(igpuEntry));
            Assert.True(LaptopCheckupService.PromoteHistoryEntryToBaseline("igpu-bat-no-s4", out _, histPath, basePath));
            var afterPromote = LaptopCheckupService.LoadThermalBaselineStore(basePath);
            Assert.NotNull(afterPromote.CpuAndGpu);
            Assert.False(afterPromote.CpuAndGpu!.OnAcPower);
            Assert.Equal(igpuEntry.CoolingScore, afterPromote.CpuAndGpu.CoolingScore);
            Assert.Null(afterPromote.Cpu!.CoolingScore);
            Assert.Null(afterPromote.Gpu!.CoolingScore);
            Assert.Null(afterPromote.CpuAndGpu.ComboCpuAvgW);
            Assert.Null(afterPromote.CpuAndGpu.ComboGpuAvgW);
            Assert.Null(afterPromote.CpuAndGpu.CombinedCoolingScore);

            // Now an AC/HUNTER/dGPU run with Stage 4 MUST NOT attach its 135W onto the Battery/Smart/iGPU baseline.
            _ = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                sc, mcNew, gpuNew, "HONOR DRA-XX", out _, histPath, basePath, snap, s4New);
            var afterMismatchAuto = LaptopCheckupService.LoadThermalBaselineStore(basePath);
            Assert.Null(afterMismatchAuto.CpuAndGpu!.ComboCpuAvgW);
            Assert.Null(afterMismatchAuto.CpuAndGpu.ComboGpuAvgW);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }
}
