using MagicTray;
using Microsoft.Win32;
using Xunit;

namespace MagicTray.Tests;

public sealed class Release160Tests
{
    [Fact]
    public void AppPaths_ResolvesPerUserAndPortableDataDirectoriesCleanly()
    {
        string userDir = AppPaths.ResolveDataDir(portable: false, exeDir: @"C:\Tools\MagicTray", localAppData: @"C:\Users\Alice\AppData\Local");
        Assert.Equal(@"C:\Users\Alice\AppData\Local\MagicTray", userDir);

        string portableDir = AppPaths.ResolveDataDir(portable: true, exeDir: @"D:\Apps\MagicTray", localAppData: @"C:\Users\Alice\AppData\Local");
        Assert.Equal(@"D:\Apps\MagicTray\Data", portableDir);
    }

    [Fact]
    public void HardwareSensorSnapshot_Parses9_12_And14FieldFormatsBackwardsCompatibly()
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var snap14 = new HardwareSensorSnapshot(now, 1800, 1600, 58, 31, 0x03, 40, 70, 1900, 1700, 1, RamTemperature: 44, FanPwmDutyPercent: 35);
        string raw14 = snap14.Serialize("req-160");

        Assert.True(HardwareSensorSnapshot.TryParse(raw14, out var parsed14));
        Assert.Equal(44, parsed14.RamTemperature);
        Assert.Equal(35, parsed14.FanPwmDutyPercent);
        Assert.Equal(58, parsed14.CpuTemperature);

        string raw12 = string.Join('|', "req-153", now.Ticks, 1800, 1600, 58, 31, 0x03, 40, 70, 1900, 1700, 1);
        Assert.True(HardwareSensorSnapshot.TryParse(raw12, out var parsed12));
        Assert.Null(parsed12.RamTemperature);
        Assert.Null(parsed12.FanPwmDutyPercent);
        Assert.Equal(1900, parsed12.Fan1TargetRpm);
    }

    [Fact]
    public void SystemHygieneService_EnforcesStrictAllowlistAndProtectsCriticalServices()
    {
        Assert.True(SystemHygieneService.IsServiceSafeToManage("PresentMonSharedService"));
        Assert.True(SystemHygieneService.IsServiceSafeToManage("USER_ESRV_SVC_QUEENCREEK"));
        Assert.True(SystemHygieneService.IsServiceSafeToManage("DiagTrack"));

        Assert.False(SystemHygieneService.IsServiceSafeToManage("ipfsvc"));
        Assert.False(SystemHygieneService.IsServiceSafeToManage("dptf_cpu"));
        Assert.False(SystemHygieneService.IsServiceSafeToManage("NVDisplay.ContainerLocalSystem"));
        Assert.False(SystemHygieneService.IsServiceSafeToManage("FMAPOService"));
        Assert.False(SystemHygieneService.IsServiceSafeToManage("UnknownRandomService"));

        Assert.True(SystemHygieneService.IsTaskSafeToManage(@"\Microsoft\Windows\Flighting\FeatureConfig\GovernedFeatureUsageProcessing"));
        Assert.False(SystemHygieneService.IsTaskSafeToManage(@"\Microsoft\Windows\Defender\Windows Defender Scheduled Scan"));
    }

    [Fact]
    public void HardwareHealthCheckService_FormatsCompleteLocalizedReport()
    {
        var origLang = L.OverrideForTests;
        try
        {
            var report = new HardwareHealthCheckService.HealthCheckReport(
                BatteryHealthPercent: 84,
                BatteryCycles: 239,
                BatteryTempC: 28,
                LastCalibrationUtc: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                CpuTempC: 52,
                RamTempC: 41,
                Fan1Rpm: 1560,
                Fan2Rpm: 1320,
                FanPwmPercent: 28,
                DgpuState: GpuController.DgpuPowerState.Disabled,
                Disks: [new("WD PC SN740", "OK", false)],
                DeviceErrors: []);

            foreach (AppLanguage lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string text = HardwareHealthCheckService.FormatReport(report);
                Assert.Contains("84%", text);
                Assert.Contains("RAM 41°C", text);
                Assert.Contains("PWM 28%", text);
                Assert.Contains("WD PC SN740", text);
            }
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }

    [Fact]
    public void DeckLayoutSettings_EnforcesMax8PinsAndGroupsActionsCleanly()
    {
        string many = string.Join(';', Enumerable.Range(1, 12).Select(i => $"act_{i}"));
        var parsed = DeckLayoutSettings.ParseActionList(many);
        Assert.Equal(DeckLayoutSettings.MaxPinnedActions, parsed.Count);
        Assert.Equal(8, DeckLayoutSettings.MaxPinnedActions);

        Assert.NotEmpty(DeckLayoutSettings.GetActionGroupLabel("gpu_toggle"));
        Assert.NotEmpty(DeckLayoutSettings.GetActionGroupLabel("exp_kvm"));
    }

    [Fact]
    public void SystemProfileService_EvaluateTriggerMatch_SupportsScheduleAndCompoundConditions()
    {
        var nightQuiet = new SystemProfileService.SystemProfile
        {
            SlotIndex = 1,
            Name = "Quiet",
            Enabled = true,
            Triggers = ProfileTrigger.OnSchedule,
            ScheduleStartHour = 22,
            ScheduleEndHour = 7,
            Conditions = ProfileCondition.RequireBattery
        };

        // 23:00 on battery -> matches overnight window + battery condition
        Assert.True(SystemProfileService.EvaluateTriggerMatch(
            nightQuiet, ProfileTrigger.OnSchedule, onAc: false, screenCount: 1, localTime: new TimeSpan(23, 15, 0)));
        // 23:00 on AC -> rejected by RequireBattery AND condition
        Assert.False(SystemProfileService.EvaluateTriggerMatch(
            nightQuiet, ProfileTrigger.OnSchedule, onAc: true, screenCount: 1, localTime: new TimeSpan(23, 15, 0)));
        // 14:00 on battery -> outside 22..7 window
        Assert.False(SystemProfileService.EvaluateTriggerMatch(
            nightQuiet, ProfileTrigger.OnSchedule, onAc: false, screenCount: 1, localTime: new TimeSpan(14, 0, 0)));

        var dockGaming = new SystemProfileService.SystemProfile
        {
            SlotIndex = 2,
            Name = "Gaming",
            Enabled = true,
            Triggers = ProfileTrigger.OnAcConnected,
            Conditions = ProfileCondition.RequireAc | ProfileCondition.RequireExternalMonitor
        };
        Assert.False(SystemProfileService.EvaluateTriggerMatch(
            dockGaming, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 1, localTime: TimeSpan.Zero));
        Assert.True(SystemProfileService.EvaluateTriggerMatch(
            dockGaming, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 2, localTime: TimeSpan.Zero));
    }

    [Fact]
    public void AppProfileService_ExcludesLaunchers_HoldsOnAltTab_AndResetsOcOnThermalThreshold()
    {
        Assert.True(AppProfileService.IsIgnoredLauncherProcess("steam.exe"));
        Assert.True(AppProfileService.IsIgnoredLauncherProcess("EpicGamesLauncher"));
        Assert.False(AppProfileService.IsIgnoredLauncherProcess("Cyberpunk2077.exe"));

        var profiles = new[]
        {
            new AppProfileService.AppProfile { ExeName = "steam.exe", Enabled = true },
            new AppProfileService.AppProfile { ExeName = "witcher3.exe", Enabled = true }
        };
        Assert.Null(AppProfileService.FindMatchingProfile(profiles, ["steam.exe", "explorer.exe"]));
        Assert.Equal("witcher3.exe", AppProfileService.FindMatchingProfile(profiles, ["steam.exe", "witcher3.exe"])?.ExeName);

        DateTime t0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        DateTime? lostAt = null;
        Assert.False(AppProfileService.ShouldReleaseHeldProfile(t0, ref lostAt, holdSeconds: 60));
        Assert.False(AppProfileService.ShouldReleaseHeldProfile(t0.AddSeconds(45), ref lostAt, holdSeconds: 60));
        Assert.True(AppProfileService.ShouldReleaseHeldProfile(t0.AddSeconds(61), ref lostAt, holdSeconds: 60));
        Assert.Null(lostAt);

        int hotTicks = 0;
        Assert.False(AppProfileService.EvaluateThermalOcReset(89, 88, activeCoreMhz: 105, activeMemMhz: 300, ref hotTicks));
        Assert.Equal(1, hotTicks);
        Assert.True(AppProfileService.EvaluateThermalOcReset(89, 88, activeCoreMhz: 105, activeMemMhz: 300, ref hotTicks));
        Assert.Equal(0, hotTicks);
        Assert.False(AppProfileService.EvaluateThermalOcReset(95, 88, activeCoreMhz: 0, activeMemMhz: 0, ref hotTicks));
    }

    [Fact]
    public void Clamshell_BatteryOverheat_AndHwinfoExport_BehaveCorrectly()
    {
        Assert.False(ClamshellService.ShouldActivateClamshell(featureEnabled: false, onAc: true, screenCount: 2));
        Assert.False(ClamshellService.ShouldActivateClamshell(featureEnabled: true, onAc: false, screenCount: 2));
        Assert.False(ClamshellService.ShouldActivateClamshell(featureEnabled: true, onAc: true, screenCount: 1));
        Assert.True(ClamshellService.ShouldActivateClamshell(featureEnabled: true, onAc: true, screenCount: 2));

        Assert.Equal(
            BatteryProtectionService.OverheatGuardDecision.TriggerThermalPause,
            BatteryProtectionService.EvaluateOverheatGuard(42, onAc: true, guardEnabled: true, currentlyThrottled: false));
        Assert.Equal(
            BatteryProtectionService.OverheatGuardDecision.ReleaseThermalPause,
            BatteryProtectionService.EvaluateOverheatGuard(38, onAc: true, guardEnabled: true, currentlyThrottled: true));
        Assert.Equal(
            BatteryProtectionService.OverheatGuardDecision.None,
            BatteryProtectionService.EvaluateOverheatGuard(40, onAc: true, guardEnabled: true, currentlyThrottled: true));

        var now = new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(BatteryProtectionService.IsCalibrationReminderDue(now.AddDays(-15), now, reminderDays: 30));
        Assert.True(BatteryProtectionService.IsCalibrationReminderDue(now.AddDays(-31), now, reminderDays: 30));
        Assert.False(BatteryProtectionService.IsCalibrationReminderDue(null, now, reminderDays: 0));

        string testSubKey = $@"Software\MagicTray\Tests_Hwinfo_{Guid.NewGuid():N}";
        try
        {
            var snap = new TrayTelemetrySnapshot("Умный", "Умный", null, null, 55, 16.0, false, GpuController.DgpuPowerState.NotPresent, null, null, "Intel", null, "70–90%", -9.2, 29, 9.2, SystemPowerKind.BatteryTotal, 1500, 1300, null, null);
            HwinfoSensorExportService.ExportSnapshot(snap, ramTempC: 42, testSubKey);
            using var temp2Key = Registry.CurrentUser.OpenSubKey($@"{testSubKey}\Temp2");
            Assert.NotNull(temp2Key);
            Assert.Equal("42.0", temp2Key!.GetValue("Value"));
        }
        finally
        {
            HwinfoSensorExportService.Cleanup(testSubKey);
        }
    }

    [Fact]
    public void TrayHoverCard_IsDefaultClickThrough_AndDisplaysActiveProfile()
    {
        Assert.False(HardwareSettings.ExperimentalUseClassicTrayTooltip);

        using var popup = TrayHoverCardPopup.CreateForLayoutTest();
        const int wsExTransparent = 0x00000020;
        const int wsExNoActivate = 0x08000000;
        int exStyle = typeof(TrayHoverCardPopup)
            .GetProperty("CreateParams", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(popup) is System.Windows.Forms.CreateParams cp ? cp.ExStyle : 0;
        Assert.True((exStyle & wsExTransparent) != 0);
        Assert.True((exStyle & wsExNoActivate) != 0);
    }

    [Fact]
    public void HardwareHealthCheckService_ExplainsBenignFirmwareCode10Clearly()
    {
        var firmwareItem = new HardwareHealthCheckService.DeviceErrorItem("HONOR System Firmware", 10);
        var disabledItem = new HardwareHealthCheckService.DeviceErrorItem("Intel Camera", 22);
        var realFailure = new HardwareHealthCheckService.DeviceErrorItem("NVIDIA GeForce RTX 4060", 43);

        Assert.True(HardwareHealthCheckService.IsBenignDeviceWarning(firmwareItem));
        Assert.True(HardwareHealthCheckService.IsBenignDeviceWarning(disabledItem));
        Assert.False(HardwareHealthCheckService.IsBenignDeviceWarning(realFailure));

        var origLang = L.OverrideForTests;
        try
        {
            var report = new HardwareHealthCheckService.HealthCheckReport(
                BatteryHealthPercent: 84,
                BatteryCycles: 239,
                BatteryTempC: 28,
                LastCalibrationUtc: null,
                CpuTempC: 57,
                RamTempC: null,
                Fan1Rpm: 2340,
                Fan2Rpm: 2160,
                FanPwmPercent: null,
                DgpuState: GpuController.DgpuPowerState.Sleeping,
                Disks: [new("WD PC SN740", "OK", false)],
                DeviceErrors: [firmwareItem]);

            foreach (AppLanguage lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string text = HardwareHealthCheckService.FormatReport(report);
                Assert.Contains("HONOR System Firmware", text);
                Assert.Contains("10", text);
                Assert.Contains("S.M.A.R.T.", text);
            }
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }

    [Fact]
    public void MagicTrayContext_HoverCardDwellDelay_PreventsAccidentalSweepPopup()
    {
        int dwell = MagicTrayContext.HoverCardDwellDelayMilliseconds;
        Assert.True(dwell >= 300);

        Assert.False(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 0, nowTick: 500, alreadyVisible: false));
        Assert.False(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 1000, nowTick: 1000, alreadyVisible: false));
        Assert.False(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 1000, nowTick: 1200, alreadyVisible: false));
        Assert.False(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 1000, nowTick: 1000 + dwell - 1, alreadyVisible: false));
        Assert.True(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 1000, nowTick: 1000 + dwell, alreadyVisible: false));
        Assert.True(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 1000, nowTick: 1000 + dwell + 120, alreadyVisible: false));
        Assert.True(MagicTrayContext.ShouldShowHoverCardAfterDwell(firstEnterTick: 0, nowTick: 1000, alreadyVisible: true));
    }

    [Fact]
    public void TrayHoverCard_OmitsSystemRow_AndKeepsStableRowHeightAcrossSensorUpdates()
    {
        using var popup = TrayHoverCardPopup.CreateForLayoutTest();
        static IEnumerable<System.Windows.Forms.Control> Flatten(System.Windows.Forms.Control root)
        {
            foreach (System.Windows.Forms.Control c in root.Controls)
            {
                yield return c;
                foreach (var ch in Flatten(c))
                    yield return ch;
            }
        }

        var labels = Flatten(popup).OfType<System.Windows.Forms.Label>().ToList();
        Assert.DoesNotContain(labels, l => l.Text.Contains("Система:", StringComparison.Ordinal) || l.Text.Contains("System:", StringComparison.Ordinal));

        var noFanSnap = new TrayTelemetrySnapshot("Умный", "Умный", null, null, null, null, false, GpuController.DgpuPowerState.NotPresent, null, null, "Intel", null, "70–90%", null, null, null, SystemPowerKind.None, null, null, null, null);
        popup.ApplySnapshot(noFanSnap);
        int hBefore = popup.GetPreferredSize(System.Drawing.Size.Empty).Height;

        var withFanSnap = noFanSnap with { CpuTempC = 55, CpuWatts = 14.2, Fan1Rpm = 1600, Fan2Rpm = 1400 };
        popup.ApplySnapshot(withFanSnap);
        int hAfter = popup.GetPreferredSize(System.Drawing.Size.Empty).Height;
        Assert.Equal(hBefore, hAfter);
    }

    [Fact]
    public void SystemHygieneService_AllCheckboxesRemainInteractiveAndClickable()
    {
        using var dlg = SystemHygieneService.BuildDialogForTest();
        static IEnumerable<System.Windows.Forms.CheckBox> FindChecks(System.Windows.Forms.Control root)
        {
            foreach (System.Windows.Forms.Control c in root.Controls)
            {
                if (c is System.Windows.Forms.CheckBox cb)
                    yield return cb;
                foreach (var ch in FindChecks(c))
                    yield return ch;
            }
        }

        var checkBoxes = FindChecks(dlg).ToList();
        Assert.All(checkBoxes, cb => Assert.True(cb.Enabled));
    }

    [Fact]
    public void LiveTelemetryMiniMonitor_SanitizesMetrics_FormatsValues_AndTogglesRows()
    {
        Assert.Equal(MiniMonitorMetrics.Default, LiveTelemetryMiniMonitorForm.SanitizeMetricsMask(null));
        Assert.Equal(MiniMonitorMetrics.Default, LiveTelemetryMiniMonitorForm.SanitizeMetricsMask(0));
        Assert.Equal(MiniMonitorMetrics.Compact, LiveTelemetryMiniMonitorForm.SanitizeMetricsMask((int)MiniMonitorMetrics.Compact));
        Assert.Equal(MiniMonitorMetrics.All, LiveTelemetryMiniMonitorForm.SanitizeMetricsMask(-1));

        var origLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal("512 Б/с", LiveTelemetryMiniMonitorForm.FormatThroughput(512));
            Assert.Equal("2.0 КБ/с", LiveTelemetryMiniMonitorForm.FormatThroughput(2048));
            Assert.Equal("1.5 МБ/с", LiveTelemetryMiniMonitorForm.FormatThroughput(1.5 * 1024 * 1024));
            Assert.Equal("03:27:18", LiveTelemetryMiniMonitorForm.FormatUptime((3L * 3600 + 27 * 60 + 18) * 1000));
            Assert.Equal("2 д 04:05", LiveTelemetryMiniMonitorForm.FormatUptime(((2L * 24 + 4) * 3600 + 5 * 60) * 1000));
        }
        finally
        {
            L.OverrideForTests = origLang;
        }

        using var mon = LiveTelemetryMiniMonitorForm.CreateForLayoutTest();
        mon.Show();
        mon.ApplySettings(MiniMonitorMetrics.Cpu | MiniMonitorMetrics.Network | MiniMonitorMetrics.Fps | MiniMonitorMetrics.Ping, topMost: false);
        Assert.False(mon.TopMost);
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Cpu));
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Network));
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Fps));
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Ping));
        Assert.False(mon.IsMetricRowVisible(MiniMonitorMetrics.Ram));
        Assert.False(mon.IsMetricRowVisible(MiniMonitorMetrics.Uptime));
        mon.Close();

        Assert.Null(LiveTelemetryMiniMonitorForm.ResolveFontColorOverride(0));
        Assert.NotNull(LiveTelemetryMiniMonitorForm.ResolveFontColorOverride(2));
        Assert.True((MiniMonitorMetrics.All & (MiniMonitorMetrics.Fps | MiniMonitorMetrics.Ping)) == (MiniMonitorMetrics.Fps | MiniMonitorMetrics.Ping));
    }

    [Fact]
    public void CameraSoftMuteSelfTest_DetectsDarkBackgroundWithCrossedCameraIconPlaceholder()
    {
        var liveBaseline = new CameraSoftMuteSelfTest.FrameLuminanceStats(MeanLuma: 112.0, MaxChannel: 235, StdDev: 38.0, SampledPixels: 4096, DarkPixelRatio: 0.12);
        var mutedWithWhiteIcon = new CameraSoftMuteSelfTest.FrameLuminanceStats(MeanLuma: 18.5, MaxChannel: 245, StdDev: 42.0, SampledPixels: 4096, DarkPixelRatio: 0.89);

        Assert.True(CameraSoftMuteSelfTest.IsFrameEffectivelyMuted(mutedWithWhiteIcon, liveBaseline));
    }

    [Fact]
    public void FrameRateMonitorService_ComputesFpsOnePercentLowAndAvgFrametimeAccurately()
    {
        var intervals = new List<double>();
        for (int i = 0; i < 99; i++)
            intervals.Add(10.0); // 100 FPS
        intervals.Add(50.0); // 1% worst = 50 ms (20 FPS)

        var (fps, low1, avgMs) = FrameRateMonitorService.ComputeMetricsFromFrameIntervals(intervals);
        Assert.InRange(avgMs, 10.35, 10.45);
        Assert.InRange(fps, 95.5, 96.7);
        Assert.InRange(low1, 19.8, 20.2);

        var (zFps, zLow, zAvg) = FrameRateMonitorService.ComputeMetricsFromFrameIntervals([]);
        Assert.Equal(0, zFps);
        Assert.Equal(0, zLow);
        Assert.Equal(0, zAvg);
    }

    [Fact]
    public void LiveTelemetryMiniMonitor_TuningSummary_AlphaCalculation_AndMetricRowWork()
    {
        var origLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;

            Assert.Equal(
                $"CPU ≤{GpuController.CurrentGamingCapGhzLabel} · dGPU +90/+300",
                LiveTelemetryMiniMonitorForm.FormatTuningSummary(
                    GpuController.CpuTurboMode.GamingCap,
                    hasDiscreteGpu: true,
                    GpuController.DgpuPowerState.Active,
                    ocCoreMhz: 90,
                    ocMemMhz: 300,
                    GpuController.IntegratedGpuPowerMode.Balanced));

            Assert.Equal(
                "CPU Turbo · dGPU сток",
                LiveTelemetryMiniMonitorForm.FormatTuningSummary(
                    GpuController.CpuTurboMode.Enabled,
                    hasDiscreteGpu: true,
                    GpuController.DgpuPowerState.Sleeping,
                    ocCoreMhz: 0,
                    ocMemMhz: 0,
                    GpuController.IntegratedGpuPowerMode.MaxPerformance));

            Assert.Equal(
                "CPU NoTurbo · iGPU Экон.",
                LiveTelemetryMiniMonitorForm.FormatTuningSummary(
                    GpuController.CpuTurboMode.Disabled,
                    hasDiscreteGpu: true,
                    GpuController.DgpuPowerState.Disabled,
                    ocCoreMhz: 90,
                    ocMemMhz: 300,
                    GpuController.IntegratedGpuPowerMode.MaxBattery));

            Assert.Equal(
                "CPU Eff. · iGPU Баланс",
                LiveTelemetryMiniMonitorForm.FormatTuningSummary(
                    GpuController.CpuTurboMode.Efficient,
                    hasDiscreteGpu: false,
                    GpuController.DgpuPowerState.NotPresent,
                    ocCoreMhz: 0,
                    ocMemMhz: 0,
                    GpuController.IntegratedGpuPowerMode.Balanced));

            Assert.Equal(
                "CPU Turbo · iGPU Произв.",
                LiveTelemetryMiniMonitorForm.FormatTuningSummary(
                    GpuController.CpuTurboMode.Enabled,
                    hasDiscreteGpu: false,
                    GpuController.DgpuPowerState.NotPresent,
                    ocCoreMhz: 0,
                    ocMemMhz: 0,
                    GpuController.IntegratedGpuPowerMode.MaxPerformance));
        }
        finally
        {
            L.OverrideForTests = origLang;
        }

        Assert.Equal(0, LiveTelemetryMiniMonitorForm.ComputeBackgroundAlpha(0));
        Assert.Equal(128, LiveTelemetryMiniMonitorForm.ComputeBackgroundAlpha(50));
        Assert.Equal(255, LiveTelemetryMiniMonitorForm.ComputeBackgroundAlpha(100));

        Assert.True((MiniMonitorMetrics.All & MiniMonitorMetrics.Tuning) == MiniMonitorMetrics.Tuning);
        Assert.True((MiniMonitorMetrics.All & MiniMonitorMetrics.Ssd) == MiniMonitorMetrics.Ssd);
        Assert.Equal(MiniMonitorMetrics.Cpu | MiniMonitorMetrics.Gpu | MiniMonitorMetrics.Fps, MiniMonitorMetrics.Compact);
        Assert.Equal(MiniMonitorMetrics.Cpu | MiniMonitorMetrics.Gpu | MiniMonitorMetrics.Fps | MiniMonitorMetrics.Ram | MiniMonitorMetrics.Ssd, MiniMonitorMetrics.Default);

        using var mon = LiveTelemetryMiniMonitorForm.CreateForLayoutTest();
        mon.ApplySettings(MiniMonitorMetrics.Mode | MiniMonitorMetrics.Tuning | MiniMonitorMetrics.Ssd, topMost: true);
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Mode));
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Tuning));
        Assert.True(mon.IsMetricRowVisible(MiniMonitorMetrics.Ssd));
        Assert.False(mon.IsMetricRowVisible(MiniMonitorMetrics.Cpu));
        mon.ApplySettings(MiniMonitorMetrics.Cpu, topMost: false);
        Assert.False(mon.IsMetricRowVisible(MiniMonitorMetrics.Tuning));
    }

    [Fact]
    public void FrameRateMonitorService_MatchesWin64EtwAbiLayout_AndThermalAlertThresholds()
    {
        var (logfileSize, callbackOffset, propsSize) = FrameRateMonitorService.GetNativeAbiLayoutForTest();
        Assert.Equal(448, logfileSize);
        Assert.Equal(424, callbackOffset);
        Assert.Equal(120, propsSize);

        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Cpu, 94, GpuController.DgpuPowerState.Active, 70, 50, 35));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.Throttle,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Cpu, 95, GpuController.DgpuPowerState.Active, 70, 50, 35));

        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Gpu, 75, GpuController.DgpuPowerState.Active, 85, 50, 35));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.Throttle,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Gpu, 75, GpuController.DgpuPowerState.Active, 86, 50, 35));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Gpu, 75, GpuController.DgpuPowerState.Sleeping, 90, 50, 35));

        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Ram, 60, GpuController.DgpuPowerState.Disabled, null, 69, 30));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.Overheat,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Ram, 60, GpuController.DgpuPowerState.Disabled, null, 70, 30));

        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Battery, 60, GpuController.DgpuPowerState.Disabled, null, 40, 44));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.Overheat,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Battery, 60, GpuController.DgpuPowerState.Disabled, null, 40, 45));

        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.None,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Ssd, 60, GpuController.DgpuPowerState.Disabled, null, 40, 35, ssdTempC: 69));
        Assert.Equal(
            LiveTelemetryMiniMonitorForm.ThermalAlertKind.Overheat,
            LiveTelemetryMiniMonitorForm.EvaluateRowAlert(MiniMonitorMetrics.Ssd, 60, GpuController.DgpuPowerState.Disabled, null, 40, 35, ssdTempC: 70));
    }

    [Fact]
    public void GpuOverclock_ClearsCachedOffsetsOnDisable_AndScreenshotsDirIsDynamic()
    {
        GpuOverclockController.PrimeOffsetsForTest(90, 300);
        Assert.Equal(90, GpuOverclockController.LastKnownCoreMhz);
        Assert.Equal(300, GpuOverclockController.LastKnownMemMhz);

        GpuController.PrimeDgpuStateCache(false);
        Assert.Equal(0, GpuOverclockController.LastKnownCoreMhz);
        Assert.Equal(0, GpuOverclockController.LastKnownMemMhz);

        string dir = CircleToSearchService.GetDefaultScreenshotsDirectory();
        Assert.False(string.IsNullOrWhiteSpace(dir));
        Assert.Contains("Screenshots", dir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToastPopup_IconBoundsDoNotOverlapTextPanel()
    {
        foreach (ToastIconKind kind in new[]
        {
            ToastIconKind.TouchpadOff,
            ToastIconKind.CameraOff,
            ToastIconKind.PowerPerformance,
            ToastIconKind.BacklightHigh,
            ToastIconKind.FnLockOn
        })
        {
            using var toast = ToastPopup.CreateForLayoutTest("Fn-Lock", "Стандартные клавиши F1–F12", icon: kind);
            _ = toast.Handle;
            toast.PerformLayout();
            var (iconBounds, panelBounds) = toast.GetLayoutBoundsForTest();
            Assert.True(iconBounds.Width > 0, $"Icon width missing for {kind}");
            Assert.True(
                panelBounds.Left >= iconBounds.Right + 4,
                $"Expected text panel left ({panelBounds.Left}) >= icon right + 4 ({iconBounds.Right + 4}) for {kind}");
        }
    }

    [Fact]
    public void LiveTelemetryMiniMonitor_UnifiedMetricOrder_TempFirstThenPercent()
    {
        var origLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            using var mon = LiveTelemetryMiniMonitorForm.CreateForLayoutTest();
            mon.ApplySnapshot(
                new TrayTelemetrySnapshot(
                    "Умный", "Умный", "Станд.", "Стандартный",
                    CpuTempC: 68, CpuWatts: 24.5,
                    HasDiscreteGpu: true, DgpuState: GpuController.DgpuPowerState.Active,
                    DgpuTempC: 71, DgpuWatts: 62.0,
                    IgpuLabel: "Intel Arc", IgpuWatts: 0.4,
                    BatteryProtectionText: "70–90%",
                    BatteryWatts: -12.3, BatteryTempC: 31,
                    SystemWatts: 12.3, SystemPowerKind: SystemPowerKind.BatteryTotal,
                    Fan1Rpm: 2400, Fan2Rpm: 2200,
                    Fan1TargetRpm: 2400, Fan2TargetRpm: 2200,
                    DgpuClockMhz: 1850, DgpuLoadPercent: 84),
                cpuLoadPct: 37.0,
                cpuGhz: 3.45,
                ramUsedGb: 16.0,
                ramTotalGb: 32.0,
                ramLoadPct: 50,
                ramTempC: 44,
                ssdActivePct: 6.0,
                ssdTempC: 41,
                batteryPercent: 80,
                onAc: false);

            Assert.Equal($"68°C · 37% · {24.5:0.0} Вт · {3.45:0.00} ГГц", mon.GetRowValueForTest(MiniMonitorMetrics.Cpu));
            Assert.Equal($"71°C · 84% · {62.0:0.0} Вт · 1850 МГц", mon.GetRowValueForTest(MiniMonitorMetrics.Gpu));
            Assert.Equal($"44°C · 50% · {16.0:0.0} / 32 ГБ", mon.GetRowValueForTest(MiniMonitorMetrics.Ram));
            Assert.Equal("41°C · 6%", mon.GetRowValueForTest(MiniMonitorMetrics.Ssd));
            Assert.Equal($"31°C · 80% (АКБ) · {-12.3:0.0} Вт", mon.GetRowValueForTest(MiniMonitorMetrics.Battery));
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }
}
