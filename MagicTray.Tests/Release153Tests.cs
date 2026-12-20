using System.Drawing;
using System.Windows.Forms;
using MagicTray;
using Xunit;

namespace MagicTray.Tests;

public sealed class Release153Tests
{
    [Fact]
    public void AnalogToggleButton_TogglesStateFiresEventAndScalesPreferredSize()
    {
        using var btn = new AnalogToggleButton();
        Assert.False(btn.Checked);
        Assert.Equal("ON", btn.OnText);
        Assert.Equal("OFF", btn.OffText);

        int changedCount = 0;
        btn.CheckedChanged += (_, _) => changedCount++;

        btn.Checked = true;
        Assert.True(btn.Checked);
        Assert.Equal(1, changedCount);

        btn.Checked = true;
        Assert.Equal(1, changedCount);

        Size pref = btn.GetPreferredSize(Size.Empty);
        Assert.True(pref.Width >= 60 && pref.Height >= 24);
    }

    [Fact]
    public void FanNoiseDiagnosticsService_VerdictAndSpoilerButton_LocalizeCleanly()
    {
        var origLang = L.OverrideForTests;
        try
        {
            var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
                OnAc: true,
                BatteryPercent: 80,
                BatteryWatts: 12.5,
                TotalCpuPercent: 8.4,
                TopCpuProcesses: [],
                ActivePowerSchemeGuid: null,
                ActivePowerSchemeName: "Balanced",
                IsHighPerfPowerScheme: false,
                TurboBoostMode: GpuController.CpuTurboMode.Efficient,
                HasDiscreteNvidiaGpu: true,
                DgpuEnabled: true,
                DgpuSleeping: true,
                ActiveDgpuProcesses: [],
                HasHonorWmi: true,
                BiosModeLabel: "Smart",
                IsHighPowerBiosMode: false,
                ChargeTurboActive: false,
                Fan1Rpm: 1500,
                Fan2Rpm: 1300,
                CpuTempC: 51,
                BoardTempC: null,
                AcpiTempC: 50,
                CapturedAt: DateTime.UtcNow,
                DgpuWakePingPong: false,
                MinProcessorStatePercent: 5);

            foreach (AppLanguage lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string cleanVerdict = FanNoiseDiagnosticsService.BuildConciseVerdict(snap, []);
                Assert.Contains("51°C", cleanVerdict);
                Assert.Contains($"CPU {8.4:0.0}%", cleanVerdict);

                string collapsed = FanNoiseDiagnosticsService.GetToggleDetailsButtonText(false, 4);
                string expanded = FanNoiseDiagnosticsService.GetToggleDetailsButtonText(true, 4);
                Assert.Contains("4", collapsed);
                Assert.NotEqual(collapsed, expanded);
            }
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }

    [Fact]
    public void CircleToSearch_CopyImageButtonTextAndScreenshotSave_WorkCorrectly()
    {
        var origLang = L.OverrideForTests;
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_ShotTest_{Guid.NewGuid():N}");
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal("🖼 Копировать фото", CircleToSearchService.GetCopyImageButtonText(false));
            Assert.Equal("🖼 Копировать и сохранить", CircleToSearchService.GetCopyImageButtonText(true));

            L.OverrideForTests = AppLanguage.English;
            Assert.Equal("🖼 Copy image", CircleToSearchService.GetCopyImageButtonText(false));
            Assert.Equal("🖼 Copy & Save", CircleToSearchService.GetCopyImageButtonText(true));

            L.OverrideForTests = AppLanguage.Chinese;
            Assert.Equal("🖼 复制图片", CircleToSearchService.GetCopyImageButtonText(false));
            Assert.Equal("🖼 复制并保存", CircleToSearchService.GetCopyImageButtonText(true));

            using var bmp = new Bitmap(16, 16);
            string? saved = CircleToSearchService.TrySaveBitmapToScreenshots(bmp, tempDir);
            Assert.NotNull(saved);
            Assert.True(File.Exists(saved));
            Assert.EndsWith(".png", saved, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            L.OverrideForTests = origLang;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DiagnosticsService_BuildCompactToolTipFromSnapshot_RespectsLimitAndSeparateLines()
    {
        var origLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            var dgpuSnap = new TrayTelemetrySnapshot(
                BiosModeShort: "Умный",
                BiosModeFull: "Умный",
                ActiveProfileShort: "Станд.",
                ActiveProfileFull: "Стандартный",
                CpuTempC: 54,
                CpuWatts: 18.2,
                HasDiscreteGpu: true,
                DgpuState: GpuController.DgpuPowerState.Active,
                DgpuTempC: 61,
                DgpuWatts: 22.0,
                IgpuLabel: "Intel Arc/UHD",
                IgpuWatts: 0.4,
                BatteryProtectionText: "70–90%",
                BatteryWatts: -12.4,
                BatteryTempC: 30,
                SystemWatts: 12.4,
                SystemPowerKind: SystemPowerKind.BatteryTotal,
                Fan1Rpm: 1620,
                Fan2Rpm: 1380,
                Fan1TargetRpm: 1600,
                Fan2TargetRpm: 1400);

            string dgpuTip = DiagnosticsService.BuildCompactToolTipFromSnapshot(dgpuSnap);
            Assert.True(dgpuTip.Length <= DiagnosticsService.MaxTooltipLength);
            Assert.StartsWith("⚡ Умный · Станд.", dgpuTip, StringComparison.Ordinal);
            Assert.Contains("\nCPU:", dgpuTip, StringComparison.Ordinal);
            Assert.Contains("\ndGPU:", dgpuTip, StringComparison.Ordinal);
            Assert.DoesNotContain("MHz", dgpuTip, StringComparison.Ordinal);
            Assert.DoesNotContain("GHz", dgpuTip, StringComparison.Ordinal);
            Assert.DoesNotContain("Подсветка:", dgpuTip, StringComparison.Ordinal);

            var igpuSnap = dgpuSnap with { HasDiscreteGpu = false };
            string igpuTip = DiagnosticsService.BuildCompactToolTipFromSnapshot(igpuSnap);
            Assert.True(igpuTip.Length <= DiagnosticsService.MaxTooltipLength);
            Assert.Contains("\niGPU:", igpuTip, StringComparison.Ordinal);
            Assert.DoesNotContain("\ndGPU:", igpuTip, StringComparison.Ordinal);
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }

    [Fact]
    public void TouchpadBrightnessService_ParseTouchpadGestureReport_ParsesAllEdgeCommands()
    {
        Assert.Equal(TouchpadGestureAction.BrightnessUp, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x03, 0x01]));
        Assert.Equal(TouchpadGestureAction.BrightnessDown, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x03, 0x02]));
        Assert.Equal(TouchpadGestureAction.VolumeUp, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x04, 0x01]));
        Assert.Equal(TouchpadGestureAction.VolumeDown, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x04, 0x02]));
        Assert.Equal(TouchpadGestureAction.KnuckleScreenshot, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x06, 0x01]));
        Assert.Equal(TouchpadGestureAction.CornerTap, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x0A, 0x01]));
        Assert.Equal(TouchpadGestureAction.None, TouchpadBrightnessService.ParseTouchpadGestureReport([0x01, 0x03, 0x01]));
        Assert.Equal(TouchpadGestureAction.None, TouchpadBrightnessService.ParseTouchpadGestureReport([0x0E, 0x03]));
    }

    [Fact]
    public void GpuOverclockController_UnderclockFlag_GatesNegativeOffsetsSafely()
    {
        bool prev = HardwareSettings.ExperimentalGpuUnderclockEnabled;
        try
        {
            HardwareSettings.ExperimentalGpuUnderclockEnabled = false;
            Assert.Equal(0, GpuOverclockController.GetEffectiveMinCoreMhz());
            Assert.Equal(0, GpuOverclockController.GetEffectiveMinMemMhz());
            Assert.False(GpuOverclockController.IsSafeOffsetRequest(-10, 0));
            Assert.True(GpuOverclockController.IsSafeOffsetRequest(0, 0));

            HardwareSettings.ExperimentalGpuUnderclockEnabled = true;
            if (!SafeModeService.IsSafeMode)
            {
                Assert.Equal(-300, GpuOverclockController.GetEffectiveMinCoreMhz());
                Assert.Equal(-500, GpuOverclockController.GetEffectiveMinMemMhz());
                Assert.True(GpuOverclockController.IsSafeOffsetRequest(-150, -200));
                Assert.False(GpuOverclockController.IsSafeOffsetRequest(-500, 0));
                Assert.False(GpuOverclockController.IsSafeOffsetRequest(0, -999));
            }
        }
        finally
        {
            HardwareSettings.ExperimentalGpuUnderclockEnabled = prev;
        }
    }

    [Fact]
    public void ExperimentalFeaturesForm_HasEightThematicGroups()
    {
        Assert.Equal(8, ExperimentalFeaturesForm.FeatureTabs.Length);
    }
}
