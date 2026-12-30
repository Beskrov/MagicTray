// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using Xunit;

namespace MagicTray.Tests;

public class V170Checkpoint3Tests
{
    private static void ForAllLanguages(Action<AppLanguage> action)
    {
        var orig = L.OverrideForTests;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                action(lang);
            }
        }
        finally { L.OverrideForTests = orig; }
    }

    // ---------- Block 1: battery ----------

    [Fact]
    public void SailingMode_PausedByLimit_AndBannersLocalized()
    {
        var paused = BatteryProtectionService.EvaluateChargePresentationState(
            true, false, false, 80, 0.0, BatteryProtectionMode.Office, 70, 90, false, false);
        Assert.Equal(BatteryChargePresentationState.PausedByLimit, paused);

        Assert.Equal(BatteryChargePresentationState.Charging,
            BatteryProtectionService.EvaluateChargePresentationState(true, true, false, 60, 20, BatteryProtectionMode.Office, 70, 90, false, false));
        Assert.Equal(BatteryChargePresentationState.Discharging,
            BatteryProtectionService.EvaluateChargePresentationState(false, false, true, 60, -8, BatteryProtectionMode.Home, 40, 70, false, false));
        Assert.Equal(BatteryChargePresentationState.FullOnAc,
            BatteryProtectionService.EvaluateChargePresentationState(true, false, false, 100, 0, BatteryProtectionMode.Disabled, 0, 100, false, false));
        Assert.Equal(BatteryChargePresentationState.CalibrationHold,
            BatteryProtectionService.EvaluateChargePresentationState(true, false, false, 100, 0, BatteryProtectionMode.Disabled, 0, 100, true, true));

        ForAllLanguages(lang =>
        {
            string banner = BatteryProtectionService.FormatChargePresentationBanner(paused, 70, 90);
            Assert.Contains("70", banner);
            Assert.Contains("90", banner);
            Assert.NotNull(BatteryProtectionService.FormatCompactHoverBatteryStatus(paused));
            Assert.Null(BatteryProtectionService.FormatCompactHoverBatteryStatus(BatteryChargePresentationState.Charging));
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", banner);
        });
    }

    [Fact]
    public void ChargeThresholds_MinimumStopIs50Percent()
    {
        Assert.True(BatteryProtectionController.IsSafeChargeThresholds(40, 70));
        Assert.True(BatteryProtectionController.IsSafeChargeThresholds(0, 100));
        Assert.False(BatteryProtectionController.IsSafeChargeThresholds(20, 40));
        Assert.False(BatteryProtectionController.IsSafeChargeThresholds(0, 0));
        Assert.True(BatteryProtectionController.IsSafeChargeThresholds(0, 0, allowDisabledReset: true));
        Assert.Equal((40, 50), BatteryProtectionController.ClampSafeThresholds(20, 30));
        Assert.Equal((0, 100), BatteryProtectionController.ClampSafeThresholds(0, 100));
        Assert.True(BatteryProtectionController.IsUnsafeLowChargeCeiling(10, 40));
        Assert.False(BatteryProtectionController.IsUnsafeLowChargeCeiling(40, 70));
        foreach (var m in Enum.GetValues<BatteryProtectionMode>())
        {
            var t = BatteryProtectionController.Thresholds(m);
            Assert.True(BatteryProtectionController.IsSafeChargeThresholds(t.Start, t.End));
        }
    }

    [Fact]
    public void CalibrationSleepGuard_EngagesAndAlwaysReleases()
    {
        Assert.True(BatteryProtectionService.ShouldInhibitSleepForCalibration(BatteryProtectionMode.Home, true, null));
        Assert.False(BatteryProtectionService.ShouldInhibitSleepForCalibration(BatteryProtectionMode.Home, false, null));
        Assert.False(BatteryProtectionService.ShouldInhibitSleepForCalibration(null, true, null));

        var states = new List<uint>();
        bool otherHold = false;
        var svc = new BatteryProtectionService(states.Add, () => otherHold, startTimer: false);
        svc.SyncCalibrationSleepBlock(true, BatteryProtectionMode.Office, useOverride: true);
        Assert.True(svc.IsCalibrationSleepBlocked);
        Assert.Equal(BatteryProtectionService.EsContinuous | BatteryProtectionService.EsSystemRequired, states[^1]);

        svc.SyncCalibrationSleepBlock(true, null, useOverride: true);
        Assert.False(svc.IsCalibrationSleepBlocked);
        Assert.Equal(BatteryProtectionService.EsContinuous, states[^1]);

        svc.SyncCalibrationSleepBlock(true, BatteryProtectionMode.Office, useOverride: true);
        otherHold = true;
        svc.Dispose();
        Assert.False(svc.IsCalibrationSleepBlocked);
        Assert.Equal(BatteryProtectionService.EsContinuous | BatteryProtectionService.EsSystemRequired, states[^1]);
    }

    [Fact]
    public void ScreenOnTime_AccumulatesByDisplayAndPowerEvents()
    {
        var now = new DateTime(2026, 12, 20, 5, 0, 0, DateTimeKind.Utc);
        var svc = new ScreenOnTimeService(() => now, initialOnBattery: false, persistToSettings: false);
        now = now.AddMinutes(30);
        svc.OnPowerSourceChanged(true, 90);
        now = now.AddMinutes(20);
        svc.OnDisplayStateChanged(2); // dimmed still on
        now = now.AddMinutes(10);
        svc.OnDisplayStateChanged(0);
        now = now.AddMinutes(60); // off: not counted
        svc.OnDisplayStateChanged(1);
        now = now.AddMinutes(5);
        svc.OnSuspend();
        now = now.AddMinutes(100);
        svc.OnResume(true);
        now = now.AddMinutes(5);

        var s = svc.GetSnapshot();
        Assert.Equal(TimeSpan.FromMinutes(30), s.TodayOnAc);
        Assert.Equal(TimeSpan.FromMinutes(40), s.TodayOnBattery);
        Assert.Equal(TimeSpan.FromMinutes(40), s.CurrentBatteryCycle);
        Assert.Equal(90, s.UnplugBatteryPercent);

        string raw = ScreenOnTimeService.SerializeState(new DateOnly(2026, 12, 20), s.TodayOnBattery, s.TodayOnAc, s.CurrentBatteryCycle, 90);
        Assert.True(ScreenOnTimeService.TryParseState(raw, out var day, out var bat, out var ac, out var cyc, out var pct));
        Assert.Equal(new DateOnly(2026, 12, 20), day);
        Assert.Equal(s.TodayOnBattery, bat);
        Assert.Equal(s.TodayOnAc, ac);
        Assert.Equal(90, pct);
        Assert.False(ScreenOnTimeService.TryParseState("bad", out _, out _, out _, out _, out _));
    }

    [Fact]
    public void BatteryInsights_GroupsProcessesAndSkipsIdle()
    {
        var before = new Dictionary<int, (string, long)> { [0] = ("Idle", 0), [10] = ("chrome", 0), [11] = ("chrome", 0), [20] = ("code", 0) };
        var after = new Dictionary<int, (string, long)> { [0] = ("Idle", 9_000_000), [10] = ("chrome", 1_000_000), [11] = ("chrome", 500_000), [20] = ("code", 2_000_000) };
        var top = BatteryInsightsService.ComputeTopConsumers(before, after, 10_000_000, 1);
        Assert.Equal(2, top.Count);
        Assert.Equal("code", top[0].ProcessName);
        Assert.Equal(20.0, top[0].CpuPercent, 1);
        Assert.Equal(2, top[1].InstanceCount);
        Assert.Equal(15.0, top[1].CpuPercent, 1);
        Assert.DoesNotContain(top, t => t.ProcessName == "Idle");
    }

    // ---------- Block 2: keep awake ----------

    [Fact]
    public void KeepAwake_AllowDisplayOffWhileLocked_KeepsSystemAwake()
    {
        const uint sys = KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired;
        const uint disp = sys | KeepAwakeService.EsDisplayRequired;
        Assert.Equal(disp, KeepAwakeService.ComputeExecutionStateFlags(true, false, true, true, false));
        Assert.Equal(sys, KeepAwakeService.ComputeExecutionStateFlags(true, true, true, true, false));
        Assert.Equal(disp, KeepAwakeService.ComputeExecutionStateFlags(true, true, true, false, false));
        Assert.Equal(sys, KeepAwakeService.ComputeExecutionStateFlags(false, false, true, true, true));
        Assert.Equal(KeepAwakeService.EsContinuous, KeepAwakeService.ComputeExecutionStateFlags(false, false, true, true, false));

        var states = new List<uint>();
        bool other = false;
        using var svc = new KeepAwakeService(_ => { }, () => DateTime.UtcNow, states.Add, () => { }, () => true, () => true, () => other);
        svc.Start(TimeSpan.FromMinutes(30));
        Assert.Equal(disp, states[^1]);
        svc.OnSessionLockChanged(true);
        Assert.Equal(sys, states[^1]);
        svc.OnSessionLockChanged(false);
        Assert.Equal(disp, states[^1]);
        other = true;
        svc.Stop(silent: true);
        Assert.Equal(sys, states[^1]);
    }

    // ---------- Block 3: Modern Standby / thermal / clamshell ----------

    [Fact]
    public void ModernStandby_ParsesPowercfgOutputs()
    {
        Assert.Equal(StandbyConnectivityMode.Disabled, ModernStandbyService.NormalizeConnectivityMode(0));
        Assert.Equal(StandbyConnectivityMode.Enabled, ModernStandbyService.NormalizeConnectivityMode(1));
        Assert.Equal(StandbyConnectivityMode.WindowsManaged, ModernStandbyService.NormalizeConnectivityMode(7));

        const string en = "DISPLAY:\r\nNone.\r\n\r\nSYSTEM:\r\n[PROCESS] \\Device\\chrome.exe\r\nPlaying audio\r\n\r\nEXECUTION:\r\n[SERVICE] BITS\r\n\r\nPERFBOOST:\r\nNone.\r\n";
        var (items, admin) = ModernStandbyService.ParsePowerRequests(en);
        Assert.False(admin);
        Assert.Equal(2, items.Count);
        Assert.Equal("SYSTEM", items[0].Category);
        Assert.Equal("Playing audio", items[0].Reason);

        var (ruItems, _) = ModernStandbyService.ParsePowerRequests("DISPLAY:\r\nНет.\r\nSYSTEM:\r\nНет.\r\n");
        Assert.Empty(ruItems);
        Assert.True(ModernStandbyService.ParsePowerRequests("This command requires administrator privileges and must be executed from an elevated command prompt.").RequiresAdmin);

        var (summary, _) = ModernStandbyService.ParseLastWake("Wake History Count - 1\r\nWake History [0]\r\n  Wake Source Count - 1\r\n  Wake Source [0]\r\n    Type: Device\r\n    Friendly Name: Goodix Fingerprint\r\n");
        Assert.Contains("Goodix Fingerprint", summary);
        var (zeroSummary, zeroDetails) = ModernStandbyService.ParseLastWake("Wake History Count - 0");
        Assert.Empty(zeroDetails);
        Assert.False(string.IsNullOrWhiteSpace(zeroSummary));

        Assert.Equal(2, ModernStandbyService.ParseWakeArmedDevices("HID Keyboard Device\r\nGoodix Fingerprint\r\n").Count);
        Assert.Empty(ModernStandbyService.ParseWakeArmedDevices("NONE"));
    }

    [Fact]
    public void ThermalCache_InvalidatedOnResume_AndFanSafeHold()
    {
        try
        {
            var resume = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
            DiagnosticsService.InvalidateThermalCachesOnResume(resume);
            Assert.True(DiagnosticsService.IsThermalSampleStaleAfterResume(resume.AddSeconds(-5)));
            Assert.False(DiagnosticsService.IsThermalSampleStaleAfterResume(resume.AddSeconds(2)));
        }
        finally { DiagnosticsService.ClearThermalInvalidationForTest(); }
        Assert.False(DiagnosticsService.IsThermalSampleStaleAfterResume(DateTime.UtcNow.AddDays(-1)));

        var snap = new HardwareSensorSnapshot(DateTime.UtcNow, 2000, 2000, 60, 30, 3, 40, 70, 2100, 2100, 0, 45, 30);
        var cleared = snap.WithoutThermalReadings();
        Assert.Null(cleared.CpuTemperature);
        Assert.Null(cleared.RamTemperature);
        Assert.Equal(70, cleared.ChargeEnd);
        Assert.Equal(30, cleared.FanPwmDutyPercent);

        Assert.Equal((true, 100), FanCoolingController.EvaluateResumeFanTarget(FanCoolingController.QuietPreset, 50, null, true));
        Assert.Equal((true, 100), FanCoolingController.EvaluateResumeFanTarget(FanCoolingController.QuietPreset, null, null, false));
        var live = FanCoolingController.EvaluateResumeFanTarget(FanCoolingController.QuietPreset, 60, null, false);
        Assert.False(live.UseSafeHold);
        Assert.InRange(live.TargetSpeedPercent, 25, 40);
        Assert.Equal(100, FanCoolingController.EvaluateResumeFanTarget(FanCoolingController.QuietPreset, 92, null, false).TargetSpeedPercent);
    }

    [Fact]
    public void Clamshell_FingerprintWakeSuppression_DetectsOnlyBiometricDevices()
    {
        Assert.True(ClamshellService.ShouldSuppressFingerprintWake(true, true, true, true, 2));
        Assert.False(ClamshellService.ShouldSuppressFingerprintWake(true, true, true, false, 2));
        Assert.False(ClamshellService.ShouldSuppressFingerprintWake(true, false, true, true, 2));
        Assert.False(ClamshellService.ShouldSuppressFingerprintWake(true, true, false, true, 2));

        var devices = ClamshellService.FindFingerprintWakeDevices(
            "HID Keyboard Device\r\nGoodix Fingerprint Sensor\r\nHID-compliant mouse\r\nСканер отпечатков пальцев\r\nIntel Ethernet\r\n");
        Assert.Equal(2, devices.Count);
        Assert.Contains("Goodix Fingerprint Sensor", devices);
        Assert.DoesNotContain(devices, d => d.Contains("Keyboard"));
        Assert.Empty(ClamshellService.FindFingerprintWakeDevices("NONE"));
    }

    // ---------- Block 4: DDRS / PWM ----------

    [Fact]
    public void Sensors_DdrsAndPwmParsers_AreSafeOnUnsupportedModels()
    {
        Assert.Equal(45, HardwareSensorController.ParseRamTemperatureResponse([0, 0, 45]));
        Assert.Null(HardwareSensorController.ParseRamTemperatureResponse([0, 0, 0]));
        Assert.Null(HardwareSensorController.ParseRamTemperatureResponse([0, 0, 255]));
        Assert.Null(HardwareSensorController.ParseRamTemperatureResponse([0]));
        Assert.Null(HardwareSensorController.ParseRamTemperatureResponse(null));
        Assert.Equal(35, HardwareSensorController.ParseFanPwmDutyResponse([0, 35]));
        Assert.Equal(0, HardwareSensorController.ParseFanPwmDutyResponse([0, 0]));
        Assert.Null(HardwareSensorController.ParseFanPwmDutyResponse([0, 101]));
        Assert.Null(HardwareSensorController.ParseFanPwmDutyResponse([0]));
    }

    [Fact]
    public void HealthReportAndMiniMonitor_ShowDdrsAndPwm()
    {
        ForAllLanguages(_ =>
        {
            var r = new HardwareHealthCheckService.HealthCheckReport(84, 239, 28, null, 52, 41, null, null, 35,
                GpuController.DgpuPowerState.Sleeping, [], []);
            string text = HardwareHealthCheckService.FormatReport(r);
            Assert.Contains(L.T("ОЗУ 41°C", "RAM 41°C", "内存 41°C"), text);
            Assert.Contains("PWM 35%", text);

            var none = r with { RamTempC = null, FanPwmPercent = null, CpuTempC = null };
            string noneText = HardwareHealthCheckService.FormatReport(none);
            Assert.DoesNotContain("DDRS", noneText);
            Assert.DoesNotContain("PWM", noneText);

            Assert.StartsWith("44°C", LiveTelemetryMiniMonitorForm.FormatRamMetricRow(44, 50, 8.0, 16.0));
            Assert.DoesNotContain("DDRS", LiveTelemetryMiniMonitorForm.FormatRamMetricRow(44, 50, 8.0, 16.0));
            Assert.Equal("—", LiveTelemetryMiniMonitorForm.FormatRamMetricRow(null, null, null, null));
            Assert.Equal("1800 / 1600 RPM · PWM 30%", LiveTelemetryMiniMonitorForm.FormatFansMetricRow(1800, 1600, 30));
            Assert.Equal("PWM 30%", LiveTelemetryMiniMonitorForm.FormatFansMetricRow(null, null, 30));
            Assert.Equal("—", LiveTelemetryMiniMonitorForm.FormatFansMetricRow(null, null, null));
        });
    }

    // ---------- Checkpoint 3B: B2/B6 checkup, portable USB, Wi-Fi guard, RemoteWork pause ----------

    [Fact]
    public void LaptopCheckup_ReportSanitization_StripsPiiSerialsGuidsAndPaths()
    {
        const string fakeUser = "AliceTester";
        const string fakeHost = "DESKTOP-ABC998";
        const string fakeSerial = "SN-987654321-XZ";
        const string fakeGuid = "123e4567-e89b-12d3-a456-426614174000";

        string raw = $"User={fakeUser} Host={fakeHost} Path=C:\\Users\\{fakeUser}\\Documents\\x.txt SerialNumber={fakeSerial} UUID={fakeGuid}";
        string clean = LaptopCheckupService.SanitizeReportText(raw, fakeUser, fakeHost);
        Assert.DoesNotContain(fakeUser, clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeHost, clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeSerial, clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeGuid, clean, StringComparison.OrdinalIgnoreCase);

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            SystemModel = $"Laptop SerialNumber: {fakeSerial}",
            CpuName = $"CPU {fakeGuid}"
        };
        var state = new LaptopCheckupState(snap)
        {
            ScreenOutcome = CheckStepOutcome.Passed,
            ScreenNote = $"checked on {fakeHost} by {fakeUser} at C:\\Users\\{fakeUser}\\Desktop",
            KeyboardOutcome = CheckStepOutcome.Passed,
            TestedKeysCount = 62,
            MediaOutcome = CheckStepOutcome.Passed,
            MediaNote = $"S/N={fakeSerial}",
            ThermalResult = new ThermalLoadTestResult(15, 44, 72, 70, 41, 1800, 1700, 12.5, true, false, 0, true),
            ThermalDelta = LaptopCheckupService.EvaluateThermalDelta(
                new ThermalBaselineRecord(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), "Model", 15, 42, 68, null, null, null, true),
                72, 44)
        };

        ForAllLanguages(_ =>
        {
            string plain = LaptopCheckupService.BuildPlainTextReport(state, fakeUser, fakeHost);
            string html = LaptopCheckupService.BuildHtmlReport(state, fakeUser, fakeHost);
            foreach (string outText in new[] { plain, html })
            {
                Assert.DoesNotContain(fakeUser, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeHost, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeSerial, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeGuid, outText, StringComparison.OrdinalIgnoreCase);
            }

            using var bmp = LaptopCheckupService.RenderReportImage(state, fakeUser, fakeHost);
            Assert.True(bmp.Width >= 800 && bmp.Height >= 300);
        });
    }

    [Fact]
    public void PortableExport_SanitizesHardwarePersonalDataAndWritesPortableBundle()
    {
        var source = new SettingsBackupService.SettingsBackupDto
        {
            AppVersion = "1.7.0",
            CustomHotkeysJson = "[{\"ActionId\":\"run_app\",\"ExePath\":\"C:\\\\Secret\\\\tool.exe\"}]",
            AppProfilesJson = "[{\"ExeName\":\"game.exe\"}]",
            SystemProfilesJson = "[{\"LaunchApps\":[\"C:\\\\Secret\\\\app.exe\"]}]",
            CustomColorProfiles = ["C:\\Users\\Alice\\custom.icc"],
            RegistryValues = new Dictionary<string, SettingsBackupService.RegistryEntryDto>
            {
                ["AppLanguageOverride"] = new() { Kind = "String", Value = "English" },
                ["ThemeMode"] = new() { Kind = "String", Value = "Dark" },
                ["ExperimentalTrayIconStyle"] = new() { Kind = "String", Value = nameof(TrayIconStyle.MonochromeM) },
                ["TrayMenu_power"] = new() { Kind = "DWord", Value = "1" },
                ["PowerModeMask"] = new() { Kind = "DWord", Value = "31" },
                ["BuiltInMaxRefreshHz"] = new() { Kind = "DWord", Value = "165" },
                ["GpuOcCoreMhz"] = new() { Kind = "DWord", Value = "120" },
                ["ManualDgpuDisabled"] = new() { Kind = "DWord", Value = "1" },
                ["ExperimentalCameraMftChainFixEnabled"] = new() { Kind = "DWord", Value = "1" },
                ["ClipboardHistoryEnabled"] = new() { Kind = "DWord", Value = "1" },
                ["ElevatedStartupTaskEnabled"] = new() { Kind = "DWord", Value = "1" },
                ["FnKey_F12_Exe"] = new() { Kind = "String", Value = @"C:\Tools\my.exe" },
                ["AutoPowerPauseRemoteWork"] = new() { Kind = "DWord", Value = "1" },
                ["WifiAutoOffOnSleep"] = new() { Kind = "DWord", Value = "1" }
            }
        };

        var sanitized = PortableExportService.BuildSanitizedPortableBackup(source);
        Assert.Contains("AppLanguageOverride", sanitized.RegistryValues.Keys);
        Assert.Contains("ThemeMode", sanitized.RegistryValues.Keys);
        Assert.Contains("ExperimentalTrayIconStyle", sanitized.RegistryValues.Keys);
        Assert.Contains("TrayMenu_power", sanitized.RegistryValues.Keys);
        Assert.Contains("AutoPowerPauseRemoteWork", sanitized.RegistryValues.Keys);
        Assert.Contains("WifiAutoOffOnSleep", sanitized.RegistryValues.Keys);

        Assert.DoesNotContain("PowerModeMask", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("BuiltInMaxRefreshHz", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("GpuOcCoreMhz", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("ManualDgpuDisabled", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("ExperimentalCameraMftChainFixEnabled", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("ClipboardHistoryEnabled", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("ElevatedStartupTaskEnabled", sanitized.RegistryValues.Keys);
        Assert.DoesNotContain("FnKey_F12_Exe", sanitized.RegistryValues.Keys);
        Assert.Null(sanitized.CustomHotkeysJson);
        Assert.Null(sanitized.AppProfilesJson);
        Assert.Null(sanitized.SystemProfilesJson);
        Assert.Empty(sanitized.CustomColorProfiles);

        string tempRoot = Path.Combine(Path.GetTempPath(), $"mt_portable_test_{Guid.NewGuid():N}");
        string fakeExe = Path.Combine(tempRoot, "src.exe");
        string usbDir = Path.Combine(tempRoot, "usb");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(fakeExe, "stub");
            var res = PortableExportService.CreatePortableCopy(usbDir, fakeExe, source);
            Assert.True(File.Exists(res.ExePath));
            Assert.True(File.Exists(res.MarkerPath));
            Assert.True(File.Exists(res.ConfigPath));
            string savedJson = File.ReadAllText(res.ConfigPath);
            Assert.DoesNotContain("PowerModeMask", savedJson);
            Assert.DoesNotContain("custom.icc", savedJson);
            Assert.Contains("AppLanguageOverride", savedJson);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LaptopCheckup_ThermalBaselineDelta_ComputesDeltaAndClassifiesMaintenance()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_b6_test_{Guid.NewGuid():N}");
        string baselineFile = Path.Combine(tempDir, "thermal_baseline.json");
        try
        {
            var rec = new ThermalBaselineRecord(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), "TestModel", 20, 42, 70, 40, 2000, 1900, true);
            LaptopCheckupService.SaveThermalBaseline(rec, baselineFile);
            var loaded = LaptopCheckupService.LoadThermalBaseline(baselineFile);
            Assert.NotNull(loaded);
            Assert.Equal(70, loaded!.PeakCpuTempC);

            Assert.Equal(ThermalDeltaVerdict.Improved, LaptopCheckupService.EvaluateThermalDelta(loaded, 65, 40).Verdict);
            Assert.Equal(ThermalDeltaVerdict.Normal, LaptopCheckupService.EvaluateThermalDelta(loaded, 73, 43).Verdict);
            Assert.Equal(ThermalDeltaVerdict.Notice, LaptopCheckupService.EvaluateThermalDelta(loaded, 76, 45).Verdict);
            var hot = LaptopCheckupService.EvaluateThermalDelta(loaded, 80, 48);
            Assert.Equal(ThermalDeltaVerdict.MaintenanceRecommended, hot.Verdict);
            Assert.Equal(10, hot.PeakDeltaC);

            ForAllLanguages(_ =>
            {
                string summary = LaptopCheckupService.FormatThermalDeltaSummary(hot);
                Assert.Contains("+10°C", summary);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WifiAutoSwitch_StrictlyBlockedDuringActiveGameAndInactiveSession()
    {
        Assert.True(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.SleepDisable, true, true, false, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.SleepDisable, false, true, false, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.SleepDisable, true, false, false, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.SleepDisable, true, true, true, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.SleepDisable, true, true, false, true, false));

        Assert.True(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.ResumeRestore, false, true, false, false, true));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.ResumeRestore, true, true, false, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.ResumeRestore, true, true, true, false, true));

        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.AutoTrigger, true, true, true, false, false));
        Assert.False(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.AutoTrigger, true, true, false, true, false));
        Assert.True(WifiToggleController.ShouldAllowAutoWifiSwitch(WifiAutoSwitchReason.AutoTrigger, true, true, false, false, false));
    }

    [Fact]
    public void RemoteWorkBatteryPause_PausesRestoresAndRespectsManualDisableAndRestart()
    {
        var snap = new HardwareSettings.AutoBatteryRestoreSnapshot(
            DisabledDgpu: false, PreviousRefreshHz: 0, PreviousIgpuMode: null,
            EnabledDrr: false, PreviousAdaptiveBrightness: null, PreviousBrightness: -1,
            PausedRemoteWork: true);
        Assert.True(snap.HasAnyPending);
        string raw = HardwareSettings.SerializeAutoBatteryRestore(snap);
        Assert.Contains("remwork=1", raw);
        var parsed = HardwareSettings.ParseAutoBatteryRestore(raw);
        Assert.True(parsed.PausedRemoteWork);
        Assert.False(HardwareSettings.ParseAutoBatteryRestore("dgpu=1;hz=120;igpu=-1;drr=0;als=-1;bright=-1").PausedRemoteWork);

        bool remoteEnabled = true;
        bool persistedPaused = false;
        int pauseCalls = 0;
        int resumeCalls = 0;

        var coord = new ExtendedTools.RemoteWorkMode.RemoteWorkBatteryPauseCoordinator(
            getRemoteEnabled: () => remoteEnabled,
            pauseRemote: () => { pauseCalls++; remoteEnabled = false; return true; },
            resumeRemote: () => { resumeCalls++; remoteEnabled = true; return true; },
            persistPausedState: p => persistedPaused = p);

        // AC does not pause
        Assert.False(coord.OnBatterySaverActivated(pauseOptionEnabled: true, onAc: true));
        Assert.True(remoteEnabled);

        // Battery saver pauses Remote Work and persists flag across sleep/restart
        Assert.True(coord.OnBatterySaverActivated(pauseOptionEnabled: true, onAc: false));
        Assert.False(remoteEnabled);
        Assert.True(persistedPaused);

        // Restart simulation: reload persisted pause state, then return to AC -> resumes
        var restarted = new ExtendedTools.RemoteWorkMode.RemoteWorkBatteryPauseCoordinator(
            getRemoteEnabled: () => remoteEnabled,
            pauseRemote: () => { pauseCalls++; remoteEnabled = false; return true; },
            resumeRemote: () => { resumeCalls++; remoteEnabled = true; return true; },
            persistPausedState: p => persistedPaused = p);
        restarted.LoadPersistedPausedState(persistedPaused);
        Assert.True(restarted.OnBatterySaverDeactivatedOrAcRestored());
        Assert.True(remoteEnabled);
        Assert.False(persistedPaused);
        Assert.Equal(1, pauseCalls);
        Assert.Equal(1, resumeCalls);

        // Manual toggle while paused clears paused flag so AC return won't re-enable
        Assert.True(coord.OnBatterySaverActivated(pauseOptionEnabled: true, onAc: false));
        Assert.False(remoteEnabled);
        coord.OnManualRemoteWorkChanged();
        Assert.False(persistedPaused);
        Assert.False(coord.OnBatterySaverDeactivatedOrAcRestored());
        Assert.False(remoteEnabled);
    }

    // ---------- Checkpoint 3C: Real cooling test, RAM quick test, sweep WAV, MAC sanitization, SVG/PNG ----------

    private static List<ThermalSamplePoint> BuildSeries(int count, int startTemp, int endTemp, double startWatts, double endWatts, int? fan1, int? fan2, double startMops = 200, double endMops = 195, double? batWatts = 0, int coolCount = 0, int coolEndTemp = 58)
    {
        var list = new List<ThermalSamplePoint>(count + coolCount);
        for (int i = 0; i < count; i++)
        {
            double frac = count <= 1 ? 1.0 : (double)i / (count - 1);
            int temp = (int)Math.Round(startTemp + (endTemp - startTemp) * frac);
            double watts = startWatts + (endWatts - startWatts) * frac;
            double mops = startMops + (endMops - startMops) * frac;
            list.Add(new ThermalSamplePoint(i + 1, false, temp, watts, 3.5, 98, fan1, fan2, 60, 42, batWatts, mops));
        }
        for (int i = 0; i < coolCount; i++)
        {
            double frac = coolCount <= 1 ? 1.0 : (double)i / (coolCount - 1);
            int temp = (int)Math.Round(endTemp + (coolEndTemp - endTemp) * frac);
            list.Add(new ThermalSamplePoint(count + i + 1, true, temp, 12.0, 1.8, 12, fan1, fan2, 35, 41, batWatts, 0));
        }
        return list;
    }

    [Fact]
    public void CoolingAnalysis_EvaluatesAllVerdictsAndPowerTransitions()
    {
        // Excellent (peak <= 82, cool-down drop >= 12)
        var exc = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(12, 48, 76, 62, 54, 3400, 3300, 210, 200, 0, coolCount: 5, coolEndTemp: 60),
            ThermalLoadProfile.AllCoreCooling, 12, 5, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.Excellent, exc.Verdict);
        Assert.Equal(16, exc.CoolDownDropC);

        // Normal (peak 87 with normal PL2->PL1 stepdown, no throttling)
        var norm = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(12, 50, 87, 75, 58, 4200, 4100, 210, 195, 0, coolCount: 4, coolEndTemp: 72),
            ThermalLoadProfile.AllCoreCooling, 12, 4, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.Normal, norm.Verdict);

        // Thermal throttling by peak >= 95C
        var hot = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(12, 55, 97, 75, 48, 4800, 4700, 210, 160, 0, coolCount: 4, coolEndTemp: 82),
            ThermalLoadProfile.AllCoreCooling, 12, 4, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.ThermalThrottling, hot.Verdict);

        // Thermal throttling without temperature sensor (throughput drop >= 30%)
        var noSensor = Enumerable.Range(1, 12)
            .Select(i => new ThermalSamplePoint(i, false, null, null, null, 99, null, null, null, null, 0, i <= 4 ? 220 : 120))
            .ToList();
        var thrNoTemp = LaptopCheckupService.AnalyzeCoolingSamples(noSensor, ThermalLoadProfile.AllCoreCooling, 12, 0, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.ThermalThrottling, thrNoTemp.Verdict);

        // Overheat auto-stop
        var autoStop = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(6, 70, 101, 75, 50, 4800, 4800),
            ThermalLoadProfile.AllCoreCooling, 12, 0, true, true, 80, 80, false, thermalAutoStopped: true);
        Assert.Equal(CoolingVerdict.OverheatAutoStop, autoStop.Verdict);

        // Fan asymmetry (one fan stalled)
        var asym = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(10, 50, 78, 55, 50, 3500, 0),
            ThermalLoadProfile.AllCoreCooling, 10, 0, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.FanAnomaly, asym.Verdict);
        Assert.True(asym.FanAsymmetryDetected);

        // Both fans not spinning under heavy load >= 80C
        var deadFans = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(10, 50, 84, 55, 50, 200, 150),
            ThermalLoadProfile.AllCoreCooling, 10, 0, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.FanAnomaly, deadFans.Verdict);
        Assert.True(deadFans.FansNotSpinningUnderLoad);

        // Weak charger (sustained -3W on AC even before % drops)
        var weakByWatts = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(10, 50, 78, 60, 55, 3200, 3100, batWatts: -3.5),
            ThermalLoadProfile.AllCoreCooling, 10, 0, true, true, 80, 80, true, false);
        Assert.Equal(CoolingVerdict.WeakCharger, weakByWatts.Verdict);
        Assert.True(weakByWatts.BatteryDrainedOnAc);

        // Weak charger (battery % dropped by 2 on AC)
        var weakByPct = LaptopCheckupService.AnalyzeCoolingSamples(
            BuildSeries(10, 50, 78, 60, 55, 3200, 3100, batWatts: 0),
            ThermalLoadProfile.AllCoreCooling, 10, 0, true, true, 80, 78, true, false);
        Assert.Equal(CoolingVerdict.WeakCharger, weakByPct.Verdict);

        // Verdict localization
        ForAllLanguages(lang =>
        {
            foreach (var r in new[] { exc, norm, hot, autoStop, asym, deadFans, weakByWatts })
            {
                string txt = LaptopCheckupService.FormatCoolingVerdict(r);
                Assert.False(string.IsNullOrWhiteSpace(txt));
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", txt);
            }
        });
    }

    [Fact]
    public async Task LaptopCheckup_QuickRamTest_VerifiesMemoryAndBandwidth()
    {
        var res = await LaptopCheckupService.RunQuickRamTestAsync(overrideSizeMb: 8);
        Assert.True(res.Passed);
        Assert.Equal(0, res.ErrorCount);
        Assert.Equal(8, res.TestedMegabytes);
        Assert.True(res.BandwidthGbPerSec > 0.01);
    }

    [Fact]
    public void LaptopCheckup_SweepWav_BuildsValidPcmStream()
    {
        byte[] wav = LaptopCheckupService.BuildSweepTestWav(150.0, 2200.0, 500);
        Assert.True(wav.Length > 44);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Contains(wav.Skip(44), b => b != 0);
    }

    [Fact]
    public void LaptopCheckup_SanitizationAndRichReports_StripMacAndEmbedSvgChart()
    {
        const string fakeMac = "AA:BB:CC:DD:EE:FF";
        string clean = LaptopCheckupService.SanitizeReportText($"Adapter MAC {fakeMac}", "Alice", "HOST-1");
        Assert.DoesNotContain(fakeMac, clean, StringComparison.OrdinalIgnoreCase);

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap)
        {
            ScreenOutcome = CheckStepOutcome.Passed,
            KeyboardOutcome = CheckStepOutcome.Passed,
            TestedKeysCount = 58,
            TouchpadMoveOk = true,
            MediaOutcome = CheckStepOutcome.Passed,
            MicPeakPercent = 32,
            MicLoopbackVerified = true,
            RamTestResult = new RamQuickTestResult(256, 0, 18.2, 0.7, true),
            ThermalResult = LaptopCheckupService.CreateSyntheticThermalResultForTest(),
            MediaNote = $"BT {fakeMac}"
        };

        ForAllLanguages(_ =>
        {
            var ov = LaptopCheckupService.EvaluateOverallVerdict(state);
            Assert.Equal(CheckStepOutcome.Passed, ov.OverallOutcome);
            Assert.Equal(5, ov.CompletedSteps);

            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "HOST-1");
            Assert.DoesNotContain(fakeMac, html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<svg", html, StringComparison.OrdinalIgnoreCase);

            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "HOST-1");
            Assert.DoesNotContain(fakeMac, plain, StringComparison.OrdinalIgnoreCase);

            using var bmp = LaptopCheckupService.RenderReportImage(state, "Alice", "HOST-1");
            Assert.True(bmp.Width >= 900 && bmp.Height >= 500);
        });
    }

    [Fact]
    public void LaptopCheckup_ThermalBaseline_BackwardCompatibleWithLegacyJson()
    {
        const string legacyJson = """
            {
              "SavedAtUtc": "2026-06-01T12:00:00Z",
              "ModelHint": "Legacy Laptop",
              "LoadDurationSeconds": 15,
              "IdleCpuTempC": 44,
              "PeakCpuTempC": 72,
              "RamPeakTempC": 40,
              "Fan1MaxRpm": 2100,
              "Fan2MaxRpm": 2000,
              "OnAcPower": true
            }
            """;
        var parsed = System.Text.Json.JsonSerializer.Deserialize<ThermalBaselineRecord>(legacyJson);
        Assert.NotNull(parsed);
        Assert.Equal(72, parsed!.PeakCpuTempC);
        Assert.Null(parsed.SustainedCpuTempC);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, parsed.LoadProfile);
    }

    // ---------- Checkpoint 3D: Windows risks, RAM channel, D3D11 GPU stress, inspection, portable offer ----------

    [Fact]
    public void LaptopCheckup_StabilityEvents_Counts41_1001_WheaAndLatestDate()
    {
        var t1 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Local);
        var t2 = new DateTime(2026, 12, 15, 18, 30, 0, DateTimeKind.Local);
        var t3 = new DateTime(2026, 12, 18, 9, 15, 0, DateTimeKind.Local);

        var events = new[]
        {
            new SystemEventEntry("Microsoft-Windows-Kernel-Power", 41, t1),
            new SystemEventEntry("Microsoft-Windows-Kernel-Power", 42, t3.AddDays(1)), // ignored
            new SystemEventEntry("BugCheck", 1001, t2),
            new SystemEventEntry("Microsoft-Windows-WER-SystemErrorReporting", 1001, t2.AddMinutes(1)),
            new SystemEventEntry("Microsoft-Windows-WHEA-Logger", 17, t3),
            new SystemEventEntry("Service Control Manager", 7036, t3.AddDays(1)) // ignored
        };

        var sum = LaptopCheckupService.SummarizeSystemEvents(events);
        Assert.True(sum.ReadSucceeded);
        Assert.Equal(1, sum.KernelPower41Count);
        Assert.Equal(2, sum.BugCheck1001Count);
        Assert.Equal(1, sum.WheaLoggerCount);
        Assert.Equal(t3, sum.LastCrashLocal);

        ForAllLanguages(lang =>
        {
            string line = LaptopCheckupService.FormatStabilitySummary(sum);
            Assert.Contains("1", line);
            Assert.Contains("2", line);
            Assert.Contains("2026-12-18", line);
            Assert.DoesNotContain("KP41", line);
            Assert.DoesNotContain("WHEA", line);
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", line);

            string cleanLine = LaptopCheckupService.FormatStabilitySummary(new SystemStabilitySummary(0, 0, 0, null, true));
            Assert.False(string.IsNullOrWhiteSpace(cleanLine));
            Assert.DoesNotContain("KP41", cleanLine);
        });
    }

    [Fact]
    public void LaptopCheckup_WindowsLocks_ClassifiesRiskAndNeverLeaksIdsInHtmlOrPng()
    {
        Assert.Equal(LockRiskLevel.Clean, LaptopCheckupService.EvaluateWindowsLocks(false, true, false, false, true).RiskLevel);
        Assert.Equal(LockRiskLevel.Notice, LaptopCheckupService.EvaluateWindowsLocks(false, false, false, false, true).RiskLevel);
        Assert.Equal(LockRiskLevel.Notice, LaptopCheckupService.EvaluateWindowsLocks(false, true, false, false, false).RiskLevel);
        Assert.Equal(LockRiskLevel.Notice, LaptopCheckupService.EvaluateWindowsLocks(true, true, false, false, true).RiskLevel);
        Assert.Equal(LockRiskLevel.Risk, LaptopCheckupService.EvaluateWindowsLocks(false, true, true, false, true).RiskLevel);
        Assert.Equal(LockRiskLevel.Risk, LaptopCheckupService.EvaluateWindowsLocks(false, true, false, true, true).RiskLevel);
        Assert.Equal(LockRiskLevel.Unknown, LaptopCheckupService.EvaluateWindowsLocks(null, null, null, null, null).RiskLevel);

        const string fakeUser = "SecretBuyer";
        const string fakeHost = "CORP-PC-7788";
        const string fakeGuid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        const string fakeSerial = "SN-XYZ-998877";

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            SystemModel = $"Book S/N={fakeSerial} {fakeGuid}",
            Stability = new SystemStabilitySummary(2, 1, 0, new DateTime(2026, 12, 10), true),
            WindowsLocks = LaptopCheckupService.EvaluateWindowsLocks(true, true, true, false, true)
        };
        var state = new LaptopCheckupState(snap) { ScreenNote = $"Host {fakeHost}" };
        state.PhysicalInspection.ChassisClean = true;
        state.PhysicalInspection.PortsWorking = true;

        ForAllLanguages(_ =>
        {
            string plain = LaptopCheckupService.BuildPlainTextReport(state, fakeUser, fakeHost);
            string html = LaptopCheckupService.BuildHtmlReport(state, fakeUser, fakeHost);
            foreach (string outText in new[] { plain, html })
            {
                Assert.DoesNotContain(fakeUser, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeHost, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeGuid, outText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(fakeSerial, outText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("30", outText);
                Assert.Contains("MDM/BitLocker", outText);
                Assert.Contains("Dual Channel", outText);
                Assert.Contains("2/5", outText);
            }
            using var bmp = LaptopCheckupService.RenderReportImage(state, fakeUser, fakeHost);
            Assert.True(bmp.Width >= 900 && bmp.Height >= 400);
        });
    }

    [Fact]
    public void LaptopCheckup_RamChannelAnalysis_AndSsdAdminHint()
    {
        var single = LaptopCheckupService.AnalyzeRamConfiguration(
            16UL * 1024 * 1024 * 1024,
            [new RamModuleInfo(16UL * 1024 * 1024 * 1024, 5600, 5200, 34)],
            totalSlotsFromArray: 2);
        Assert.Equal("Single Channel", single.ChannelMode);
        Assert.Equal(1, single.UsedSlots);
        Assert.Equal(2, single.TotalSlots);
        Assert.Equal("DDR5", single.MemoryType);
        Assert.Equal(5200, single.SpeedMhz);
        Assert.Contains("Single Channel (1/2)", LaptopCheckupService.FormatRamSummary(single));

        var lpddr = LaptopCheckupService.AnalyzeRamConfiguration(
            32UL * 1024 * 1024 * 1024,
            [
                new RamModuleInfo(8UL * 1024 * 1024 * 1024, 7467, 0, 35),
                new RamModuleInfo(8UL * 1024 * 1024 * 1024, 7467, 0, 35),
                new RamModuleInfo(8UL * 1024 * 1024 * 1024, 7467, 0, 35),
                new RamModuleInfo(8UL * 1024 * 1024 * 1024, 7467, 0, 35)
            ],
            totalSlotsFromArray: null);
        Assert.Equal("Dual/Multi Channel", lpddr.ChannelMode);
        Assert.Equal("LPDDR5", lpddr.MemoryType);
        Assert.Equal(7467, lpddr.SpeedMhz);

        var noWearDisk = new HardwareHealthCheckService.DiskStatus("SSD", "OK", false, Details: "38°C", BusType: "NVMe");
        var withWearDisk = new HardwareHealthCheckService.DiskStatus("SSD", "OK", false, Details: "98%, 12.0 TBW", BusType: "NVMe");
        Assert.True(LaptopCheckupService.NeedsAdminForSsdWearDetails(isAdmin: false, [noWearDisk]));
        Assert.False(LaptopCheckupService.NeedsAdminForSsdWearDetails(isAdmin: true, [noWearDisk]));
        Assert.False(LaptopCheckupService.NeedsAdminForSsdWearDetails(isAdmin: false, [withWearDisk]));
        Assert.StartsWith("[NVMe] ", HardwareHealthCheckService.FormatDiskStatusLine(noWearDisk));
    }

    [Fact]
    public void LaptopCheckup_PhysicalInspection_PersistsToReports()
    {
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        Assert.Equal(0, state.PhysicalInspection.CheckedCount);

        state.PhysicalInspection.ChassisClean = true;
        state.PhysicalInspection.HingesOk = true;
        state.PhysicalInspection.OriginalCharger = true;
        Assert.Equal(3, state.PhysicalInspection.CheckedCount);

        ForAllLanguages(_ =>
        {
            Assert.Contains("3/5", LaptopCheckupService.BuildPlainTextReport(state));
            Assert.Contains("3/5", LaptopCheckupService.BuildHtmlReport(state));
        });

        state.PhysicalInspection.NoTamperOrLiquid = true;
        state.PhysicalInspection.PortsWorking = true;
        Assert.Equal(5, state.PhysicalInspection.CheckedCount);
        Assert.Contains("5/5", LaptopCheckupService.BuildPlainTextReport(state));
    }

    [Fact]
    public void PortableExport_OfferCheckupFlag_WrittenAndEvaluated()
    {
        var source = new SettingsBackupService.SettingsBackupDto { AppVersion = "1.7.0" };
        string tempRoot = Path.Combine(Path.GetTempPath(), $"mt_portable_offer_{Guid.NewGuid():N}");
        string fakeExe = Path.Combine(tempRoot, "src.exe");
        string usbDir = Path.Combine(tempRoot, "usb");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(fakeExe, "stub");
            var res = PortableExportService.CreatePortableCopy(usbDir, fakeExe, source);
            string json = File.ReadAllText(res.ConfigPath);
            Assert.Contains("\"OfferCheckupOnPortableStart\": true", json);

            Assert.True(PortableExportService.ShouldOfferCheckupOnPortableStart(res.ConfigPath, isPortableOverride: true, dismissedOverride: false));
            Assert.False(PortableExportService.ShouldOfferCheckupOnPortableStart(res.ConfigPath, isPortableOverride: false, dismissedOverride: false));
            Assert.False(PortableExportService.ShouldOfferCheckupOnPortableStart(res.ConfigPath, isPortableOverride: true, dismissedOverride: true));

            string noFlagPath = Path.Combine(tempRoot, "noflag.json");
            File.WriteAllText(noFlagPath, SettingsBackupService.SerializeBackup(new SettingsBackupService.SettingsBackupDto { OfferCheckupOnPortableStart = false }));
            Assert.False(PortableExportService.ShouldOfferCheckupOnPortableStart(noFlagPath, isPortableOverride: true, dismissedOverride: false));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LaptopCheckup_DgpuThermalCutoffAndD3d11Analysis()
    {
        // Emergency auto-stop requires 10 consecutive seconds >= 92C for dGPU (CPU >= 105C, iGPU >= 102C, BAT >= 50C).
        int cpu = 0, gpu = 0, bat = 0;
        for (int i = 0; i < 9; i++)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 75, 92, 35));
        Assert.Equal(9, gpu);
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 75, 93, 35));
        Assert.Equal(10, gpu);
        // Cooling below 92C resets the streak.
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 70, 91, 30));
        Assert.Equal(0, gpu);

        // Pure D3D11 adapter selection (ignores software adapter)
        var adapters = new[]
        {
            new D3d11AdapterCandidate(0, "Intel Arc", 0x8086, 128UL * 1024 * 1024, false),
            new D3d11AdapterCandidate(1, "NVIDIA RTX Laptop", 0x10DE, 8192UL * 1024 * 1024, false),
            new D3d11AdapterCandidate(2, "Microsoft Basic Render Driver", 0x1414, 0, true)
        };
        Assert.Equal(0, D3d11StressRunner.SelectAdapterIndex(adapters, GpuStressTarget.Integrated));
        Assert.Equal(1, D3d11StressRunner.SelectAdapterIndex(adapters, GpuStressTarget.Discrete));
        Assert.Equal(-1, D3d11StressRunner.SelectAdapterIndex([adapters[2]], GpuStressTarget.Discrete));
        Assert.Equal(-1, D3d11StressRunner.SelectAdapterIndex([], GpuStressTarget.Integrated));

        // GPU normal
        var gpuNormSamples = Enumerable.Range(1, 10)
            .Select(i => new ThermalSamplePoint(i, false, 68, 35, 3.2, 60, 3200, 3100, 55, 42, 0, 100, GpuTempC: 70 + i / 2, GpuWatts: 95, GpuFps: 120))
            .ToList();
        var gpuNorm = LaptopCheckupService.AnalyzeCoolingSamples(gpuNormSamples, ThermalLoadProfile.CpuAndGpu, 10, 0, true, true, 80, 80, true, false, gpuAdapterName: "Sample RTX");
        Assert.Equal(CoolingVerdict.Excellent, gpuNorm.Verdict);
        Assert.Equal(75, gpuNorm.PeakGpuTempC);
        Assert.Equal(120, gpuNorm.AvgGpuFps!.Value, 1);

        // GPU TDR detected -> Failed
        var gpuTdr = LaptopCheckupService.AnalyzeCoolingSamples(gpuNormSamples, ThermalLoadProfile.GpuD3d11, 10, 0, true, true, 80, 80, false, false, gpuAdapterName: "Sample RTX", gpuDeviceRemovedTdr: true);
        Assert.Equal(CoolingVerdict.GpuTdrDetected, gpuTdr.Verdict);
        Assert.Equal(CheckStepOutcome.Failed, LaptopCheckupService.EvaluateThermalOutcome(gpuTdr));

        // GPU thermal throttling via FPS drop
        var gpuDropSamples = Enumerable.Range(1, 12)
            .Select(i => new ThermalSamplePoint(i, false, 70, 30, 3.0, 50, 3400, 3300, 65, 42, 0, 0, GpuTempC: 84, GpuWatts: 80, GpuFps: i <= 5 ? 120 : 75))
            .ToList();
        var gpuThr = LaptopCheckupService.AnalyzeCoolingSamples(gpuDropSamples, ThermalLoadProfile.GpuD3d11, 12, 0, true, true, 80, 80, true, false, gpuAdapterName: "Sample RTX");
        Assert.Equal(CoolingVerdict.ThermalThrottling, gpuThr.Verdict);

        // GPU overheat auto-stop
        var gpuHot = LaptopCheckupService.AnalyzeCoolingSamples(gpuNormSamples, ThermalLoadProfile.GpuD3d11, 10, 0, true, true, 80, 80, false, thermalAutoStopped: true, gpuAdapterName: "Sample RTX");
        Assert.Equal(CoolingVerdict.OverheatAutoStop, gpuHot.Verdict);

        ForAllLanguages(lang =>
        {
            string tdrTxt = LaptopCheckupService.FormatCoolingVerdict(gpuTdr);
            Assert.False(string.IsNullOrWhiteSpace(tdrTxt));
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", tdrTxt);
        });
    }

    [Fact]
    public void LaptopCheckup_ObjectiveBenchmarks_ComputesBaseClockPercentTgpPercentAndScores()
    {
        Assert.Equal(126.0, LaptopCheckupService.ComputeBaseClockPercent(3.15, 2.50));
        Assert.Null(LaptopCheckupService.ComputeBaseClockPercent(3.15, null));
        Assert.Equal(90.4, LaptopCheckupService.ComputeTgpPercent(104.0, 115.0));
        Assert.Null(LaptopCheckupService.ComputeTgpPercent(104.0, 0.0));
        Assert.Equal(2000, LaptopCheckupService.ComputeCpuScore(200.0));
        Assert.Null(LaptopCheckupService.ComputeCpuScore(0.0));
        Assert.Equal(18, LaptopCheckupService.ComputeGpuScore(4500.0, 120.0));
        Assert.Equal(1200, LaptopCheckupService.ComputeGpuScore(null, 120.0));

        var samples = Enumerable.Range(1, 10)
            .Select(i => new ThermalSamplePoint(i, false, 72, 60.0, 3.15, 99, 3200, 3100, 60, 42, 0.0, 195.0, GpuTempC: 76, GpuWatts: 104.0, GpuFps: 112.0))
            .ToList();
        var tr = LaptopCheckupService.AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.CpuAndGpu,
            targetLoadSec: 10,
            targetCoolDownSec: 0,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            gpuAdapterName: "Sample RTX",
            cpuBaseClockGhz: 2.50,
            gpuPowerLimitWatts: 115.0,
            gpuWorkUnitsPerSec: 18500.0);

        Assert.Equal(2.50, tr.CpuBaseClockGhz);
        Assert.Equal(126.0, tr.CpuBaseClockPercent);
        Assert.Equal(1950, tr.CpuScore);
        Assert.Equal(115.0, tr.GpuPowerLimitWatts);
        Assert.Equal(90.4, tr.GpuTgpPercent);
        Assert.Equal(74, tr.GpuScore);

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap) { ThermalResult = tr };

        ForAllLanguages(lang =>
        {
            string txt = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            Assert.Contains("CPU Score 1950", txt);
            Assert.Contains("GPU Score 74", txt);
            Assert.Contains("TGP", txt);
            Assert.Contains("126%", txt);
            Assert.Contains("CPU Score 1950", html);
            Assert.Contains("TGP", html);
            Assert.DoesNotContain("Alice", txt);
            Assert.DoesNotContain("LAB-PC", html);
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", txt);
        });

        using var bmp = LaptopCheckupService.RenderReportImage(state, "Alice", "LAB-PC");
        Assert.True(bmp.Width >= 900 && bmp.Height >= 360);

        // Legacy ThermalBaselineRecord JSON without new fields stays compatible
        const string legacyJson = """{"SavedAtUtc":"2026-01-01T00:00:00Z","ModelHint":"DRA-XX","LoadDurationSeconds":30,"IdleCpuTempC":42,"PeakCpuTempC":76,"RamPeakTempC":null,"Fan1MaxRpm":3200,"Fan2MaxRpm":3100,"OnAcPower":true}""";
        var parsedLegacy = System.Text.Json.JsonSerializer.Deserialize<ThermalBaselineRecord>(legacyJson);
        Assert.NotNull(parsedLegacy);
        Assert.Equal(76, parsedLegacy.PeakCpuTempC);
        Assert.Null(parsedLegacy.CpuScore);
        Assert.Null(parsedLegacy.GpuPowerLimitWatts);
    }

    [Fact]
    public void BatteryPassport_RecordsAtMostOncePerDayOrOnChange_ComputesForecastAndHandlesPortable()
    {
        var t0 = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var e0 = new BatteryPassportEntry(t0, 70500, 75000, 94, 100);
        Assert.True(BatteryInsightsService.ShouldRecordPassportSnapshot([], e0));
        // Same day, no meaningful change -> skip
        Assert.False(BatteryInsightsService.ShouldRecordPassportSnapshot([e0], new BatteryPassportEntry(t0.AddHours(3), 70450, 75000, 94, 100)));
        // Same day, capacity changed >= 250 mWh -> record
        Assert.True(BatteryInsightsService.ShouldRecordPassportSnapshot([e0], new BatteryPassportEntry(t0.AddHours(3), 70100, 75000, 93, 100)));
        // Same day, cycles changed -> record
        Assert.True(BatteryInsightsService.ShouldRecordPassportSnapshot([e0], new BatteryPassportEntry(t0.AddHours(3), 70500, 75000, 94, 101)));
        // Next day -> record
        Assert.True(BatteryInsightsService.ShouldRecordPassportSnapshot([e0], new BatteryPassportEntry(t0.AddHours(25), 70500, 75000, 94, 100)));

        // Portable mode never silently writes host history
        Assert.False(BatteryInsightsService.TryRecordPassportSnapshot(
            new ExtendedTools.BatteryHealthInfo(75000, 69000, 110),
            t0,
            pathOverride: null,
            isPortableOverride: true,
            allowWriteInPortable: false));

        // Atomic write & reload
        string tempDir = Path.Combine(Path.GetTempPath(), "MagicTray_Passport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string file = Path.Combine(tempDir, BatteryInsightsService.PassportFileName);
            Assert.True(BatteryInsightsService.TryRecordPassportSnapshot(
                new ExtendedTools.BatteryHealthInfo(75000, 70500, 100), t0, pathOverride: file));
            Assert.False(BatteryInsightsService.TryRecordPassportSnapshot(
                new ExtendedTools.BatteryHealthInfo(75000, 70480, 100), t0.AddHours(2), pathOverride: file));
            Assert.True(BatteryInsightsService.TryRecordPassportSnapshot(
                new ExtendedTools.BatteryHealthInfo(75000, 67500, 160), t0.AddDays(120), pathOverride: file));

            var loaded = BatteryInsightsService.LoadPassportHistory(file);
            Assert.Equal(2, loaded.Count);

            var noData = BatteryInsightsService.ComputeWearForecast([loaded[0]]);
            Assert.False(noData.HasEnoughData);
            Assert.Contains(L.T("Копим историю", "Collecting measurement history", "正在收集"), BatteryInsightsService.FormatForecastText(noData));

            var flat = BatteryInsightsService.ComputeWearForecast([e0, new BatteryPassportEntry(t0.AddDays(30), 70500, 75000, 94, 110)]);
            Assert.False(flat.HasEnoughData);

            var fc = BatteryInsightsService.ComputeWearForecast(loaded);
            Assert.True(fc.HasEnoughData);
            Assert.False(fc.AlreadyBelow80Percent);
            Assert.Equal(300, fc.EstimatedDaysTo80Percent); // 94% -> 90% in 120d => 4% per 120d => 10% left = 300d
            Assert.Equal(150, fc.EstimatedCyclesTo80Percent); // 4% per 60 cycles => 10% left = 150 cycles

            var below = BatteryInsightsService.ComputeWearForecast([new BatteryPassportEntry(t0, 58500, 75000, 78, 400)]);
            Assert.True(below.AlreadyBelow80Percent);

            ForAllLanguages(lang =>
            {
                string fTxt = BatteryInsightsService.FormatForecastText(fc);
                string waitTxt = BatteryInsightsService.FormatForecastText(noData);
                string tipTxt = BatteryInsightsService.BuildChargingHabitTip(BatteryProtectionMode.Office, 90, 30, true);
                Assert.False(string.IsNullOrWhiteSpace(fTxt));
                Assert.False(string.IsNullOrWhiteSpace(waitTxt));
                Assert.False(string.IsNullOrWhiteSpace(tipTxt));
                if (lang != AppLanguage.Russian)
                {
                    Assert.DoesNotMatch("[А-Яа-я]", fTxt);
                    Assert.DoesNotMatch("[А-Яа-я]", waitTxt);
                    Assert.DoesNotMatch("[А-Яа-я]", tipTxt);
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TrayMenuVisibility_V170SectionsRegisteredDefaultHidden_NoDuplicatesAndNoDeadPopulateBranches()
    {
        string[] v170Ids =
        [
            "laptop_checkup",
            "meeting_mode",
            "mute_all_mics",
            "privacy_history",
            "battery_card",
            "wake_audit",
            "display_color_tone",
            "battery_saver_toggle"
        ];

        var defaults = TrayMenuVisibility.ParseLayout(null);
        var sectionIds = TrayMenuVisibility.Sections.Select(s => s.Id).ToList();
        Assert.Equal(sectionIds.Count, sectionIds.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var quickIds = TrayMenuVisibility.QuickHeaderOptions.Select(o => o.Id).ToList();
        Assert.Equal(quickIds.Count, quickIds.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (string id in v170Ids)
        {
            Assert.True(defaults.TryGetValue(id, out var place), $"Missing section: {id}");
            var expectedPlace = id == "laptop_checkup" ? TrayMenuPlacement.Extra : TrayMenuPlacement.Hidden;
            Assert.Equal(expectedPlace, place);
            Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        // Verify no duplicate section ids appear in Main or Extra for default Honor layout
        var mainSet = defaults.Where(kv => kv.Value == TrayMenuPlacement.Main).Select(kv => kv.Key).ToList();
        var extraSet = defaults.Where(kv => kv.Value == TrayMenuPlacement.Extra).Select(kv => kv.Key).ToList();
        Assert.Empty(mainSet.Intersect(extraSet, StringComparer.OrdinalIgnoreCase));

        // Audit MagicTrayContext.PopulateMenuSection switch cases match TrayMenuVisibility.Sections 1-to-1
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string ctxPath = Path.Combine(repoRoot, "UI", "MagicTrayContext.cs");
        string ctxText = File.ReadAllText(ctxPath);
        int start = ctxText.IndexOf("private bool PopulateMenuSection(", StringComparison.Ordinal);
        int end = ctxText.IndexOf("private DriverManagerForm ShowDriverManager(", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        string body = ctxText[start..end];
        var caseMatches = System.Text.RegularExpressions.Regex.Matches(body, @"^\s*case\s+""([^""]+)"":", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var expectedSet = sectionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deadCases = caseMatches.Except(expectedSet, StringComparer.OrdinalIgnoreCase).ToList();
        var missingCases = expectedSet.Except(caseMatches, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(deadCases.Count == 0, "Dead PopulateMenuSection cases: " + string.Join(", ", deadCases));
        Assert.True(missingCases.Count == 0, "Unimplemented TrayMenuVisibility sections: " + string.Join(", ", missingCases));
    }

    [Fact]
    public void KeepAwake_AutoProcessList_ZeroTimersWhenIdle_RespectsSessionLockAndManualTimer()
    {
        var parsed = KeepAwakeService.ParseAutoProcessList(" \"qbittorrent.exe\" , 7z ; ffmpeg\nFFMPEG.EXE ");
        Assert.Equal(["qbittorrent.exe", "7z.exe", "ffmpeg.exe"], parsed);
        Assert.Equal("qbittorrent.exe, 7z.exe, ffmpeg.exe", KeepAwakeService.NormalizeAutoProcessListForStorage("qbittorrent, 7z.exe; ffmpeg"));
        Assert.Equal("7z.exe", KeepAwakeService.FindMatchingProcess(parsed, ["explorer", "7z"]));
        Assert.Null(KeepAwakeService.FindMatchingProcess(parsed, ["explorer", "notepad.exe"]));

        bool enabled = false;
        string rawList = "";
        bool locked = false;
        bool activeSession = true;
        int suspendCount = 0;
        var running = new List<string> { "explorer.exe" };
        var calls = new List<uint>();

        using var svc = new KeepAwakeService(
            notify: null,
            utcNow: () => new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
            setExecutionState: f => calls.Add(f),
            suspendAction: () => suspendCount++,
            getKeepDisplayOn: () => true,
            getAllowDisplayOffWhileLocked: () => true,
            isOtherSystemHoldActive: () => false,
            getAutoProcessEnabled: () => enabled,
            getAutoProcessList: () => rawList,
            getRunningProcessNames: () => running,
            isActiveConsoleSession: () => activeSession);

        // Disabled or empty list -> 0 timers running
        svc.SyncAutoProcessWatcher();
        Assert.False(svc.IsAutoProcessTimerRunning);
        Assert.False(svc.IsAutoProcessHoldActive);

        enabled = true;
        svc.SyncAutoProcessWatcher();
        Assert.False(svc.IsAutoProcessTimerRunning);

        // Enabled with list, process not running -> timer armed, hold inactive
        rawList = "qbittorrent.exe, 7z.exe, ffmpeg.exe";
        svc.SyncAutoProcessWatcher();
        Assert.True(svc.IsAutoProcessTimerRunning);
        Assert.False(svc.IsAutoProcessHoldActive);

        // Process starts -> auto hold engages
        running.Add("ffmpeg");
        svc.CheckAutoProcessesTick();
        Assert.True(svc.IsAutoProcessHoldActive);
        Assert.True(svc.IsAnyHoldActive);
        Assert.Equal("ffmpeg.exe", svc.MatchedAutoProcessName);
        Assert.Equal(KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired, calls[^1]);

        // Win+L lock with AllowDisplayOffWhileLocked -> clears ES_DISPLAY_REQUIRED but keeps ES_SYSTEM_REQUIRED
        locked = true;
        svc.OnSessionLockChanged(locked);
        Assert.Equal(KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired, calls[^1]);
        locked = false;
        svc.OnSessionLockChanged(locked);
        Assert.Equal(KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired, calls[^1]);

        // Inactive console session -> releases auto hold
        activeSession = false;
        svc.CheckAutoProcessesTick();
        Assert.False(svc.IsAutoProcessHoldActive);
        Assert.Equal(KeepAwakeService.EsContinuous, calls[^1]);
        activeSession = true;
        svc.CheckAutoProcessesTick();
        Assert.True(svc.IsAutoProcessHoldActive);

        // Manual timer + stop while process still active -> auto hold remains intact
        svc.Start(TimeSpan.FromMinutes(30));
        Assert.True(svc.IsActive);
        svc.Stop(silent: true);
        Assert.False(svc.IsActive);
        Assert.True(svc.IsAutoProcessHoldActive);
        Assert.True((calls[^1] & KeepAwakeService.EsSystemRequired) != 0);

        // Process closes -> auto hold released without suspending
        running.Remove("ffmpeg");
        svc.CheckAutoProcessesTick();
        Assert.False(svc.IsAutoProcessHoldActive);
        Assert.False(svc.IsAnyHoldActive);
        Assert.Equal(KeepAwakeService.EsContinuous, calls[^1]);
        Assert.Equal(0, suspendCount);

        // Portable export strips personal .exe watchlist
        var backup = new SettingsBackupService.SettingsBackupDto
        {
            RegistryValues = new Dictionary<string, SettingsBackupService.RegistryEntryDto>(StringComparer.OrdinalIgnoreCase)
            {
                ["ThemeMode"] = new() { Kind = "DWord", Value = "1" },
                ["KeepAwakeAutoProcessesEnabled"] = new() { Kind = "DWord", Value = "1" },
                ["KeepAwakeAutoProcessList"] = new() { Kind = "String", Value = "qbittorrent.exe, ffmpeg.exe" }
            }
        };
        var sanitized = PortableExportService.BuildSanitizedPortableBackup(backup);
        Assert.True(sanitized.RegistryValues.ContainsKey("ThemeMode"));
        Assert.False(sanitized.RegistryValues.ContainsKey("KeepAwakeAutoProcessesEnabled"));
        Assert.False(sanitized.RegistryValues.ContainsKey("KeepAwakeAutoProcessList"));
    }

    [Fact]
    public void LaptopCheckup_ThreeSlotBaselineStore_MigratesLegacyAndKeepsSlotsIndependent()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_b6_3slot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string path = Path.Combine(tempDir, LaptopCheckupService.BaselineFileName);
        try
        {
            // Legacy single-slot JSON (v1) loads cleanly into CPU slot.
            string legacyJson = """
                {
                  "SavedAtUtc": "2026-06-01T12:00:00Z",
                  "ModelHint": "LegacyModel",
                  "LoadDurationSeconds": 45,
                  "IdleCpuTempC": 42,
                  "PeakCpuTempC": 74,
                  "OnAcPower": true
                }
                """;
            File.WriteAllText(path, legacyJson);
            var migrated = LaptopCheckupService.LoadThermalBaselineStore(path);
            Assert.NotNull(migrated.Cpu);
            Assert.Equal(74, migrated.Cpu!.PeakCpuTempC);
            Assert.Null(migrated.Gpu);
            Assert.Null(migrated.CpuAndGpu);

            // Saving GPU and CPU+GPU slots preserves CPU slot and run conditions.
            var gpuBase = new ThermalBaselineRecord(
                DateTime.UtcNow, "TestModel", 45, 41, 66, null, 3100, 3000, true,
                LoadProfile: ThermalLoadProfile.GpuD3d11,
                GpuScore: 1200,
                GpuPowerLimitWatts: 115.0,
                PowerModeLabel: "HUNTER",
                PeakGpuTempC: 72,
                AvgGpuWatts: 108.0,
                GpuTgpPercent: 93.9);
            var combBase = new ThermalBaselineRecord(
                DateTime.UtcNow, "TestModel", 45, 42, 82, null, 3800, 3700, true,
                LoadProfile: ThermalLoadProfile.CpuAndGpu,
                CpuScore: 1650,
                GpuScore: 1050,
                PowerModeLabel: "HUNTER",
                PeakGpuTempC: 76,
                GpuTgpPercent: 85.0);

            LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.Gpu, gpuBase, path);
            LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.CpuAndGpu, combBase, path);

            var reloaded = LaptopCheckupService.LoadThermalBaselineStore(path);
            Assert.Equal(3, reloaded.FormatVersion);
            Assert.Equal(74, reloaded.Cpu!.PeakCpuTempC);
            Assert.Equal(72, reloaded.Gpu!.PeakGpuTempC);
            Assert.Equal("HUNTER", reloaded.Gpu.PowerModeLabel);
            Assert.Equal(93.9, reloaded.Gpu.GpuTgpPercent);
            Assert.Equal(82, reloaded.CpuAndGpu!.PeakCpuTempC);
            Assert.Equal(76, reloaded.CpuAndGpu.PeakGpuTempC);
            Assert.Equal(1050, reloaded.CpuAndGpu.GpuScore);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LaptopCheckup_CrossThermalDiagnosis_CoversAllBranchesAndReports()
    {
        var baseCpu = new ThermalBaselineRecord(DateTime.UtcNow, "Model", 45, 40, 72, null, 3200, 3100, true, LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 2000, PowerModeLabel: "HUNTER");
        var baseGpu = new ThermalBaselineRecord(DateTime.UtcNow, "Model", 45, 40, 65, null, 3200, 3100, true, LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 1200, PowerModeLabel: "HUNTER", PeakGpuTempC: 70, GpuTgpPercent: 92.0);
        var baseComb = new ThermalBaselineRecord(DateTime.UtcNow, "Model", 45, 42, 80, null, 3600, 3500, true, LoadProfile: ThermalLoadProfile.CpuAndGpu, CpuScore: 1700, GpuScore: 1050, PowerModeLabel: "HUNTER", PeakGpuTempC: 74, GpuTgpPercent: 86.0);

        ThermalLoadTestResult MakeRun(ThermalLoadProfile profile, int cpuPeak, int? gpuPeak, int? cpuScore, int? gpuScore, double? tgpPct, string mode = "HUNTER", bool onAc = true, int dur = 45, bool completed = true, bool autoStop = false)
            => new(dur, 40, cpuPeak, cpuPeak, null, 3200, 3100, 100.0, onAc, false, 0, completed, ThermalAutoStopped: autoStop, LoadProfile: profile, PeakGpuTempC: gpuPeak, CpuScore: cpuScore, GpuScore: gpuScore, GpuTgpPercent: tgpPct, PowerModeLabel: mode);

        var cpuOk = LaptopCheckupService.EvaluateThermalDelta(baseCpu, MakeRun(ThermalLoadProfile.AllCoreCooling, 73, null, 1980, null, null));
        var cpuBad = LaptopCheckupService.EvaluateThermalDelta(baseCpu, MakeRun(ThermalLoadProfile.AllCoreCooling, 82, null, 1700, null, null));
        var gpuOk = LaptopCheckupService.EvaluateThermalDelta(baseGpu, MakeRun(ThermalLoadProfile.GpuD3d11, 66, 71, null, 1190, 91.5));
        var gpuBad = LaptopCheckupService.EvaluateThermalDelta(baseGpu, MakeRun(ThermalLoadProfile.GpuD3d11, 66, 80, null, 980, 76.0));
        var combBad = LaptopCheckupService.EvaluateThermalDelta(baseComb, MakeRun(ThermalLoadProfile.CpuAndGpu, 89, 83, 1400, 880, 72.0));

        Assert.Equal(CrossThermalDiagnosisKind.Healthy, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuOk, gpuOk, null).Kind);
        Assert.Equal(CrossThermalDiagnosisKind.CpuInterfaceSuspected, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuBad, gpuOk, null).Kind);
        Assert.Equal(CrossThermalDiagnosisKind.GpuInterfaceSuspected, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuOk, gpuBad, null).Kind);
        Assert.Equal(CrossThermalDiagnosisKind.GeneralCoolingDustFirst, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuBad, gpuBad, null).Kind);
        Assert.Equal(CrossThermalDiagnosisKind.GeneralCoolingDustFirst, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuOk, gpuOk, combBad).Kind);
        Assert.Equal(CrossThermalDiagnosisKind.SingleSlotDegraded, LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuBad, null, null).Kind);

        var cpuDiag = LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuBad, gpuOk, null);
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest())
        {
            ThermalResult = MakeRun(ThermalLoadProfile.AllCoreCooling, 82, null, 1700, null, null),
            ThermalDelta = cpuBad,
            CrossThermalDiagnosis = cpuDiag
        };
        state.ThermalSlotDeltas[ThermalBaselineSlot.Cpu] = cpuBad;
        state.ThermalSlotDeltas[ThermalBaselineSlot.Gpu] = gpuOk;

        ForAllLanguages(lang =>
        {
            string cpuTxt = LaptopCheckupService.FormatCrossThermalDiagnosis(cpuDiag);
            string gpuTxt = LaptopCheckupService.FormatCrossThermalDiagnosis(LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuOk, gpuBad, null));
            string dustTxt = LaptopCheckupService.FormatCrossThermalDiagnosis(LaptopCheckupService.EvaluateCrossThermalDiagnosis(cpuBad, gpuBad, null));
            Assert.False(string.IsNullOrWhiteSpace(cpuTxt));
            Assert.False(string.IsNullOrWhiteSpace(gpuTxt));
            Assert.False(string.IsNullOrWhiteSpace(dustTxt));
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", cpuTxt);
                Assert.DoesNotMatch("[А-Яа-я]", gpuTxt);
                Assert.DoesNotMatch("[А-Яа-я]", dustTxt);
            }

            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            Assert.Contains(cpuTxt, plain);
            Assert.Contains(cpuTxt, html);
        });

        using var bmp = LaptopCheckupService.RenderReportImage(state, "Alice", "LAB-PC");
        Assert.True(bmp.Width > 500 && bmp.Height > 300);
    }

    [Fact]
    public void LaptopCheckup_ConditionMismatchAndBetterBaselineDetector_WorkAccurately()
    {
        var baseCpu = new ThermalBaselineRecord(
            DateTime.UtcNow, "Model", 45, 42, 76, null, 3200, 3100, true,
            LoadProfile: ThermalLoadProfile.AllCoreCooling,
            CpuScore: 2000,
            PowerModeLabel: "HUNTER",
            BenchVersion: LaptopCheckupService.CurrentBenchVersion);

        // Matching conditions + cooler temp -> IsBetterThanBaseline = true, no mismatch warning.
        var betterCool = new ThermalLoadTestResult(45, 41, 71, 71, null, 3200, 3100, 100.0, true, false, 0, true, LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 1990, PowerModeLabel: "HUNTER");
        var deltaCool = LaptopCheckupService.EvaluateThermalDelta(baseCpu, betterCool);
        Assert.Null(deltaCool.ConditionMismatch);
        Assert.True(deltaCool.IsBetterThanBaseline);

        // Matching conditions + higher score without temp regression -> IsBetterThanBaseline = true.
        var betterScore = betterCool with { PeakCpuTempC = 76, CpuScore = 2150 };
        var deltaScore = LaptopCheckupService.EvaluateThermalDelta(baseCpu, betterScore);
        Assert.True(deltaScore.IsBetterThanBaseline);

        // Mismatched power mode (HUNTER vs Smart) -> warning present, IsBetterThanBaseline = false.
        var wrongMode = betterCool with { PowerModeLabel = "Smart" };
        var deltaWrongMode = LaptopCheckupService.EvaluateThermalDelta(baseCpu, wrongMode);
        Assert.NotNull(deltaWrongMode.ConditionMismatch);
        Assert.True(deltaWrongMode.ConditionMismatch!.PowerModeDiffers);
        Assert.False(deltaWrongMode.IsBetterThanBaseline);

        // Mismatched AC/battery or duration -> warning present, IsBetterThanBaseline = false.
        var wrongAc = betterCool with { OnAcPower = false };
        Assert.True(LaptopCheckupService.EvaluateThermalDelta(baseCpu, wrongAc).ConditionMismatch!.PowerSourceDiffers);
        Assert.False(LaptopCheckupService.EvaluateThermalDelta(baseCpu, wrongAc).IsBetterThanBaseline);

        var wrongDur = betterCool with { DurationSeconds = 20 };
        Assert.True(LaptopCheckupService.EvaluateThermalDelta(baseCpu, wrongDur).ConditionMismatch!.DurationDiffers);
        Assert.False(LaptopCheckupService.EvaluateThermalDelta(baseCpu, wrongDur).IsBetterThanBaseline);

        // Incomplete / auto-stopped run never proposes baseline update.
        var incomplete = betterCool with { CompletedFullDuration = false };
        Assert.False(LaptopCheckupService.EvaluateThermalDelta(baseCpu, incomplete).IsBetterThanBaseline);

        ForAllLanguages(lang =>
        {
            string warn = LaptopCheckupService.FormatConditionMismatchWarning(deltaWrongMode.ConditionMismatch!);
            Assert.Contains("HUNTER", warn);
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", warn);
        });
    }

    [Fact]
    public void FanNoiseDiagnostics_ParsesWindowsBootEvents100To109_AndHandlesEmptyFallback()
    {
        var ev100 = (100, (DateTime?)new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc), """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="BootTime">31500</Data>
                <Data Name="MainPathBootTime">15200</Data>
                <Data Name="BootPostBootTime">16300</Data>
                <Data Name="BootIsDegraded">true</Data>
              </EventData>
            </Event>
            """);
        var ev101 = (101, (DateTime?)new DateTime(2026, 12, 20, 8, 0, 5, DateTimeKind.Utc), """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="FileName">C:\Users\Alice\AppData\Local\SlowApp.exe</Data>
                <Data Name="DegradationTime">4200</Data>
                <Data Name="TotalTime">6500</Data>
              </EventData>
            </Event>
            """);
        var ev103 = (103, (DateTime?)new DateTime(2026, 12, 20, 8, 0, 6, DateTimeKind.Utc), """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="FriendlyName">SampleSlowSvc</Data>
                <Data Name="DegradationTime">2100</Data>
              </EventData>
            </Event>
            """);
        var ev101Dup = (101, (DateTime?)new DateTime(2026, 12, 20, 7, 0, 0, DateTimeKind.Utc), """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="FileName">SlowApp.exe</Data>
                <Data Name="DegradationTime">1500</Data>
              </EventData>
            </Event>
            """);

        var report = FanNoiseDiagnosticsService.ParseBootPerformanceEvents([ev100, ev101, ev103, ev101Dup]);
        Assert.Equal(FanNoiseDiagnosticsService.BootLogReadStatus.Available, report.Status);
        Assert.Equal(31500, report.TotalBootMs);
        Assert.Equal(15200, report.MainPathBootMs);
        Assert.Equal(16300, report.PostBootMs);
        Assert.True(report.IsDegraded);
        Assert.Equal(2, report.TopBlockers.Count);
        Assert.Equal("SlowApp.exe", report.TopBlockers[0].Name);
        Assert.DoesNotContain("Alice", report.TopBlockers[0].Name);
        Assert.Equal(4200, report.TopBlockers[0].DelayMs);
        Assert.Equal(FanNoiseDiagnosticsService.BootBlockerKind.Service, report.TopBlockers[1].Kind);

        var empty = FanNoiseDiagnosticsService.ParseBootPerformanceEvents([]);
        Assert.Equal(FanNoiseDiagnosticsService.BootLogReadStatus.EmptyOrDisabled, empty.Status);

        var denied = new FanNoiseDiagnosticsService.WindowsBootPerformanceReport(
            FanNoiseDiagnosticsService.BootLogReadStatus.AccessDenied, null, null, null, false, null, []);

        ForAllLanguages(lang =>
        {
            string sAvail = FanNoiseDiagnosticsService.FormatBootPerformanceSummary(report);
            string sEmpty = FanNoiseDiagnosticsService.FormatBootPerformanceSummary(empty);
            string sDenied = FanNoiseDiagnosticsService.FormatBootPerformanceSummary(denied);
            Assert.Contains("SlowApp.exe", sAvail);
            Assert.False(string.IsNullOrWhiteSpace(sEmpty));
            Assert.False(string.IsNullOrWhiteSpace(sDenied));
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", sAvail);
                Assert.DoesNotMatch("[А-Яа-я]", sEmpty);
                Assert.DoesNotMatch("[А-Яа-я]", sDenied);
            }
        });
    }

    [Fact]
    public void LaptopCheckup_IncludesDdrsAndPwmSensors_AndHandlesMissingSensorsCleanly()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap);

        string sensors = LaptopCheckupService.BuildPassiveSensorsLine(snap.HardwareHealth)!;
        Assert.Contains(L.T("ОЗУ 40°C", "RAM 40°C", "内存 40°C"), sensors);
        Assert.DoesNotContain("DDRS", sensors);
        Assert.Contains("PWM 28%", sensors);

        string step1Text = HardwareHealthCheckService.FormatReport(snap.HardwareHealth);
        Assert.Contains(L.T("ОЗУ 40°C", "RAM 40°C", "内存 40°C"), step1Text);
        Assert.DoesNotContain("DDRS", step1Text);
        Assert.Contains("PWM 28%", step1Text);

        string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
        string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
        Assert.DoesNotContain("DDRS", plain);
        Assert.Contains("PWM 28%", plain);
        Assert.DoesNotContain("DDRS", html);
        Assert.Contains("PWM 28%", html);

        var noSensorsHealth = snap.HardwareHealth with { CpuTempC = null, RamTempC = null, Fan1Rpm = null, Fan2Rpm = null, FanPwmPercent = null };
        Assert.Null(LaptopCheckupService.BuildPassiveSensorsLine(noSensorsHealth));

        // Verify no duplicate HardwareHealthCheckService.ShowDialog button in UI entry points.
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string popupSrc = File.ReadAllText(Path.Combine(repoRoot, "UI", "TrayCommandPopup.cs"));
        string fanSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "FanNoiseDiagnosticsService.cs"));
        Assert.DoesNotContain("HardwareHealthCheckService.ShowDialog", popupSrc);
        Assert.DoesNotContain("HardwareHealthCheckService.ShowDialog", fanSrc);
    }

    [Fact]
    public void AutoBatterySaver_ProfileOverrideMatrix_LocksOverlappingControlsAndUnlocksOnNone()
    {
        var prof = new SystemProfileService.SystemProfile
        {
            SlotIndex = 0,
            Name = "EcoProfile",
            DgpuAction = ProfileDgpuAction.Disable,
            RefreshRateHz = -1,
            CpuTurboMode = GpuController.CpuTurboMode.Disabled,
            IgpuMode = GpuController.IntegratedGpuPowerMode.MaxBattery
        };

        var ov = SystemProfileService.ComputeAutoPowerOverrides(prof);
        Assert.True(ov.ControlsDgpu);
        Assert.True(ov.ControlsRefreshRate);
        Assert.True(ov.ControlsDrr);
        Assert.True(ov.ControlsTurboBoost);
        Assert.True(ov.ControlsIgpu);
        Assert.False(ov.ControlsBrightness);
        Assert.False(ov.ControlsRemoteWork);

        var noneOv = SystemProfileService.ComputeAutoPowerOverrides(null);
        Assert.False(noneOv.HasAny);

        using var form = HubDialogs.BuildAutoBatterySaverDialogForTest(selectedSlotOverride: 0, profileOverride: prof);
        _ = form.Handle;
        var allCheckBoxes = EnumerateControls(form).OfType<System.Windows.Forms.CheckBox>().ToList();
        var cmbProf = EnumerateControls(form).OfType<System.Windows.Forms.ComboBox>()
            .First(c => c.Items.Count == SystemProfileService.MaxSlots + 1);
        Assert.Equal(1, cmbProf.SelectedIndex);

        // Overlapping controls are locked with a compact profile tag (no right-edge clipping), while full profile name appears in the info note below.
        string shortProfileTag = L.T("из профиля", "from profile", "由方案管理");
        var locked = allCheckBoxes.Where(c => !c.Enabled).ToList();
        Assert.NotEmpty(locked);
        Assert.All(locked, cb => Assert.Contains(shortProfileTag, cb.Text));
        Assert.Contains(EnumerateControls(form).OfType<System.Windows.Forms.Label>(), l => l.Text.Contains("EcoProfile", StringComparison.Ordinal));

        // Non-overlapping Remote Work option stays editable.
        var remoteCb = allCheckBoxes.First(c => c.Text.Contains("удалённ", StringComparison.OrdinalIgnoreCase) || c.Text.Contains("Remote Work", StringComparison.OrdinalIgnoreCase) || c.Text.Contains("远程工作", StringComparison.OrdinalIgnoreCase));
        Assert.True(remoteCb.Enabled);

        // Switching back to "Do not switch profile" unlocks all profile-managed controls.
        cmbProf.SelectedIndex = 0;
        var stillLockedWithProfileTag = allCheckBoxes.Where(c => c.Text.Contains(shortProfileTag, StringComparison.Ordinal)).ToList();
        Assert.Empty(stillLockedWithProfileTag);
        Assert.True(remoteCb.Enabled);
        Assert.True(allCheckBoxes.First(c => c.Text.Contains("Turbo Boost", StringComparison.OrdinalIgnoreCase) || c.Text.Contains("睿频", StringComparison.OrdinalIgnoreCase)).Enabled);
    }

    [Fact]
    public void AutoBatteryRestore_ExtendedFields_RoundTripAndLegacyCompatible()
    {
        var snap = new HardwareSettings.AutoBatteryRestoreSnapshot(
            DisabledDgpu: true,
            PreviousRefreshHz: 120,
            PreviousIgpuMode: GpuController.IntegratedGpuPowerMode.Balanced,
            EnabledDrr: false,
            PreviousAdaptiveBrightness: false,
            PreviousBrightness: 70,
            AppliedBatteryProfileSlot: 1,
            PreviousProfileSlot: 0,
            ManualOnAc: false,
            PausedRemoteWork: true,
            PreviousEnergySaverThreshold: 20,
            PreviousRtcWake: 2,
            PreviousHibernateIdleSec: 10800,
            PreviousPcieAspm: 1,
            PreviousUsbSuspend: 0,
            PausedKeepAwake: true,
            PausedHwinfoExport: true);

        string raw = HardwareSettings.SerializeAutoBatteryRestore(snap);
        var parsed = HardwareSettings.ParseAutoBatteryRestore(raw);

        Assert.Equal(20, parsed.PreviousEnergySaverThreshold);
        Assert.Equal(2, parsed.PreviousRtcWake);
        Assert.Equal(10800, parsed.PreviousHibernateIdleSec);
        Assert.Equal(1, parsed.PreviousPcieAspm);
        Assert.Equal(0, parsed.PreviousUsbSuspend);
        Assert.True(parsed.PausedKeepAwake);
        Assert.True(parsed.PausedHwinfoExport);

        // Legacy format parses cleanly with null/false defaults.
        var legacy = HardwareSettings.ParseAutoBatteryRestore("dgpu=1;hz=120;igpu=-1;drr=0;als=-1;bright=-1");
        Assert.True(legacy.DisabledDgpu);
        Assert.Null(legacy.PreviousEnergySaverThreshold);
        Assert.Null(legacy.PreviousRtcWake);
        Assert.Null(legacy.PreviousHibernateIdleSec);
        Assert.Null(legacy.PreviousPcieAspm);
        Assert.Null(legacy.PreviousUsbSuspend);
        Assert.False(legacy.PausedKeepAwake);
        Assert.False(legacy.PausedHwinfoExport);

        // Even a single new field counts as pending restore.
        Assert.True(new HardwareSettings.AutoBatteryRestoreSnapshot(
            false, 0, null, false, null, -1, PreviousEnergySaverThreshold: 30).HasAnyPending);
    }

    [Fact]
    public void KeepAwakeService_PauseAndResumeForBatterySaver_RespectsAcGuardAndExpiration()
    {
        var nowUtc = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var flags = new List<uint>();
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ffmpeg" };

        using var svc = new KeepAwakeService(
            notify: null,
            utcNow: () => nowUtc,
            setExecutionState: f => flags.Add(f),
            suspendAction: () => { },
            getKeepDisplayOn: () => false,
            getAllowDisplayOffWhileLocked: () => true,
            isOtherSystemHoldActive: () => false,
            getAutoProcessEnabled: () => true,
            getAutoProcessList: () => "ffmpeg.exe",
            getRunningProcessNames: () => running,
            isActiveConsoleSession: () => true);

        svc.Start(TimeSpan.FromMinutes(30));
        svc.SyncAutoProcessWatcher();
        Assert.True(svc.IsActive);
        Assert.True(svc.IsAutoProcessHoldActive);

        // Manual battery saver on AC must NOT pause KeepAwake.
        Assert.False(svc.PauseForBatterySaver(onAc: true));
        Assert.True(svc.IsActive);

        // On battery -> pauses both manual and auto-process holds and releases ES_SYSTEM_REQUIRED.
        Assert.True(svc.PauseForBatterySaver(onAc: false));
        Assert.True(svc.IsPausedByBatterySaver);
        Assert.False(svc.IsActive);
        Assert.False(svc.IsAutoProcessHoldActive);
        Assert.Equal(KeepAwakeService.EsContinuous, flags[^1]);

        // Returning to AC while timer & process still active resumes both.
        nowUtc = nowUtc.AddMinutes(5);
        Assert.True(svc.ResumeFromBatterySaver());
        Assert.False(svc.IsPausedByBatterySaver);
        Assert.True(svc.IsActive);
        Assert.True(svc.IsAutoProcessHoldActive);
        Assert.True((flags[^1] & KeepAwakeService.EsSystemRequired) != 0);

        // Pause again, let timer expire and close process -> resume clears cleanly.
        Assert.True(svc.PauseForBatterySaver(onAc: false));
        nowUtc = nowUtc.AddMinutes(60);
        running.Clear();
        Assert.False(svc.ResumeFromBatterySaver());
        Assert.False(svc.IsAnyHoldActive);
        Assert.Equal(KeepAwakeService.EsContinuous, flags[^1]);
    }

    [Fact]
    public void HwinfoSensorExportService_PauseAndResumeForBatterySaver_TogglesExportGate()
    {
        _ = HwinfoSensorExportService.ResumeFromBatterySaver();
        try
        {
            Assert.True(HwinfoSensorExportService.ShouldExport(featureEnabled: true, safeModeAllowed: true, pausedByBatterySaver: false));
            Assert.False(HwinfoSensorExportService.ShouldExport(featureEnabled: true, safeModeAllowed: true, pausedByBatterySaver: true));

            // No-op when feature is disabled.
            Assert.False(HwinfoSensorExportService.PauseForBatterySaver(featureEnabledOverride: false));
            Assert.False(HwinfoSensorExportService.IsPausedByBatterySaver);

            Assert.True(HwinfoSensorExportService.PauseForBatterySaver(featureEnabledOverride: true));
            Assert.True(HwinfoSensorExportService.IsPausedByBatterySaver);
            Assert.False(HwinfoSensorExportService.PauseForBatterySaver(featureEnabledOverride: true));

            Assert.True(HwinfoSensorExportService.ResumeFromBatterySaver());
            Assert.False(HwinfoSensorExportService.IsPausedByBatterySaver);
            Assert.False(HwinfoSensorExportService.ResumeFromBatterySaver());
        }
        finally
        {
            _ = HwinfoSensorExportService.ResumeFromBatterySaver();
        }
    }

    [Fact]
    public void AutoBatterySaver_NewSystemOptions_DefaultSafeAndStayUnlockedWithProfile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_ap_sys_{Guid.NewGuid():N}");
        string settingsPath = Path.Combine(tempDir, "Data", AppSettingsStore.PortableSettingsFileName);
        int regHits = 0;
        try
        {
            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regHits);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                Assert.True(GpuController.AutoPowerEnableEnergySaver);
                Assert.True(GpuController.AutoPowerPauseKeepAwake);
                Assert.True(GpuController.AutoPowerSleepBackpackGuard);
                Assert.False(GpuController.AutoPowerDeepBusSleep);
                Assert.True(GpuController.AutoPowerPauseHwinfoExport);

                // Verify settings persist cleanly in portable storage with 0 registry access.
                GpuController.AutoPowerDeepBusSleep = true;
                Assert.True(GpuController.AutoPowerDeepBusSleep);
                Assert.Equal(0, regHits);
                Assert.Contains("AutoPowerDeepBusSleep", File.ReadAllText(settingsPath));

                var prof = new SystemProfileService.SystemProfile
                {
                    SlotIndex = 0,
                    Name = "EcoProfile",
                    DgpuAction = ProfileDgpuAction.Disable,
                    RefreshRateHz = -1,
                    CpuTurboMode = GpuController.CpuTurboMode.Disabled,
                    IgpuMode = GpuController.IntegratedGpuPowerMode.MaxBattery
                };
                using var form = HubDialogs.BuildAutoBatterySaverDialogForTest(selectedSlotOverride: 0, profileOverride: prof);
                _ = form.Handle;
                var cbs = EnumerateControls(form).OfType<System.Windows.Forms.CheckBox>().ToList();

                foreach (string marker in new[] { "100%", "Keep Awake", "Кофеин", "PCIe ASPM", "HWiNFO64", "22 Вт", "22 W" })
                {
                    var match = cbs.FirstOrDefault(c => c.Text.Contains(marker, StringComparison.OrdinalIgnoreCase));
                    if (match is not null)
                        Assert.True(match.Enabled, $"System option '{match.Text}' must stay unlocked when profile is selected.");
                }
            }
        }
        finally
        {
            AppSettingsStore.OnRegistryAccessForTest = null;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LaptopCheckup_WifiLinkQualityFormatting_AndSanitizationHaveNoSsidOrMac()
    {
        Assert.Equal("2.4 GHz", WifiToggleController.ClassifyWifiBandFromChannelOrFreq(6));
        Assert.Equal("5 GHz", WifiToggleController.ClassifyWifiBandFromChannelOrFreq(36));
        Assert.Equal("6 GHz", WifiToggleController.ClassifyWifiBandFromChannelOrFreq(195));
        Assert.Equal("6 GHz", WifiToggleController.ClassifyWifiBandFromChannelOrFreq(null, 5_955_000));

        var info = new WifiLinkQualityInfo(true, true, 84, "5 GHz", 36, 866, 780);
        var off = new WifiLinkQualityInfo(false, false, null, null, null, null, null);
        var disc = new WifiLinkQualityInfo(false, true, null, null, null, null, null);

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            NetworkSummary = "Intel Wi-Fi 6E AX211 • MAC AA:BB:CC:DD:EE:FF",
            WifiLink = info
        };
        var state = new LaptopCheckupState(snap);

        ForAllLanguages(lang =>
        {
            string sConn = LaptopCheckupService.FormatWifiLinkQuality(info);
            string sOff = LaptopCheckupService.FormatWifiLinkQuality(off);
            string sDisc = LaptopCheckupService.FormatWifiLinkQuality(disc);
            Assert.Contains("84%", sConn);
            Assert.Contains("5 GHz", sConn);
            Assert.Contains("866/780", sConn);
            Assert.False(string.IsNullOrWhiteSpace(sOff));
            Assert.False(string.IsNullOrWhiteSpace(sDisc));
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", sConn);
                Assert.DoesNotMatch("[А-Яа-я]", sOff);
                Assert.DoesNotMatch("[А-Яа-я]", sDisc);
            }

            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            Assert.Contains("84%", plain);
            Assert.Contains("84%", html);
            Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", plain, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", html, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task LaptopCheckup_QuickSsdReadTest_CleansUpFileAndHandlesReadOnly()
    {
        Assert.True(LaptopCheckupService.IsSsdReadSpeedSlow(120.0, isNvme: true));
        Assert.False(LaptopCheckupService.IsSsdReadSpeedSlow(450.0, isNvme: true));
        Assert.True(LaptopCheckupService.IsSsdReadSpeedSlow(60.0, isNvme: false));
        Assert.False(LaptopCheckupService.IsSsdReadSpeedSlow(120.0, isNvme: false));

        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_ssd_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var res = await LaptopCheckupService.RunQuickSsdReadTestAsync(isNvme: true, directoryOverride: tempDir, testSizeMb: 8);
            Assert.False(res.SkippedReadOnly);
            Assert.True(res.ReadSpeedMbPerSec > 0);
            Assert.Empty(Directory.GetFiles(tempDir, "ssd_read_probe_*.bin"));

            // Using a file path instead of a directory triggers IOException -> clean SkippedReadOnly fallback.
            string blockerFile = Path.Combine(tempDir, "not_a_dir");
            File.WriteAllText(blockerFile, "x");
            var fallback = await LaptopCheckupService.RunQuickSsdReadTestAsync(isNvme: true, directoryOverride: blockerFile, testSizeMb: 4);
            Assert.True(fallback.SkippedReadOnly);
            Assert.False(string.IsNullOrWhiteSpace(fallback.Note));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LaptopCheckup_BatteryStressDropDetector_FlagsRapidUnpluggedDrop()
    {
        Assert.True(LaptopCheckupService.EvaluateBatteryStressDropWarning(onAcPower: false, batteryDeltaPercent: -5, durationSeconds: 45));
        Assert.True(LaptopCheckupService.EvaluateBatteryStressDropWarning(onAcPower: false, batteryDeltaPercent: -8, durationSeconds: 90));
        Assert.False(LaptopCheckupService.EvaluateBatteryStressDropWarning(onAcPower: true, batteryDeltaPercent: -5, durationSeconds: 45));
        Assert.False(LaptopCheckupService.EvaluateBatteryStressDropWarning(onAcPower: false, batteryDeltaPercent: -2, durationSeconds: 45));

        var tr = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            OnAcPower = false,
            AvgBatteryDischargeWatts = 32.5,
            PeakBatteryDischargeWatts = 40.0,
            BatteryDeltaPercent = -5,
            BatteryDropWarning = true
        };
        ForAllLanguages(lang =>
        {
            string line = LaptopCheckupService.FormatBatteryStressDropSummary(tr)!;
            Assert.Contains("32", line);
            Assert.Contains("-5%", line);
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", line);
        });
    }

    [Fact]
    public void BatteryHighDrainGuard_TriggersAfterSustainedDrain_RespectsGameAcAndCooldown()
    {
        var guard = new BatteryInsightsService.BatteryHighDrainGuard();
        var t0 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

        // First high sample starts sustained window, does not alert yet.
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -26.5, t0, out _));
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -28.0, t0.AddMinutes(1), out _));

        // Ignored during 3D game or on AC (resets window).
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: true, batteryWatts: -30.0, t0.AddMinutes(2), out _));
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -25.0, t0.AddMinutes(2.1), out _));

        // 2.6 min later with no interruption -> triggers alert!
        Assert.True(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -27.2, t0.AddMinutes(4.7), out double dw));
        Assert.Equal(27.2, dw);

        // Cooldown prevents repeat alert for 50 min.
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -29.0, t0.AddMinutes(10), out _));
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -29.0, t0.AddMinutes(13), out _));

        // After 50 min cooldown expires -> re-arms and alerts again.
        Assert.False(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -29.0, t0.AddMinutes(56), out _));
        Assert.True(guard.EvaluateSample(true, true, onAc: false, is3DGameActive: false, batteryWatts: -29.0, t0.AddMinutes(59), out _));

        ForAllLanguages(lang =>
        {
            string msg = BatteryInsightsService.BatteryHighDrainGuard.FormatHighDrainAlertMessage(27.2);
            Assert.Contains("27", msg);
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", msg);
        });
    }

    [Fact]
    public void AutoBatterySaver_AdvancedSpoiler_CollapsedByDefaultShowsBadgeAndTogglesHeight()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_ap_spoiler_{Guid.NewGuid():N}");
        string settingsPath = Path.Combine(tempDir, "Data", AppSettingsStore.PortableSettingsFileName);
        int regHits = 0;
        try
        {
            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regHits);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                ForAllLanguages(lang =>
                {
                    GpuController.AutoPowerDeepBusSleep = false;
                    using var form = HubDialogs.BuildAutoBatterySaverDialogForTest();
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var btn = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnAutoBatteryAdvancedSpoiler"));
                        var pnl = controls.Single(c => c.Name == "pnlAutoBatteryAdvancedContent");

                        Assert.False(pnl.Visible);
                        Assert.Contains("▸", btn.Text);
                        Assert.Contains("4/5", btn.Text);
                        if (lang != AppLanguage.Russian)
                            Assert.DoesNotMatch("[А-Яа-я]", btn.Text);

                        int collapsedH = form.Height;
                        btn.PerformClick();
                        Assert.True(pnl.Visible);
                        Assert.Contains("▾", btn.Text);
                        Assert.True(form.Height >= collapsedH);

                        btn.PerformClick();
                        Assert.False(pnl.Visible);
                        Assert.Contains("▸", btn.Text);
                        Assert.True(form.Height <= collapsedH + 2);
                    }
                    finally
                    {
                        form.Close();
                    }
                });

                GpuController.AutoPowerDeepBusSleep = true;
                ForAllLanguages(lang =>
                {
                    using var form = HubDialogs.BuildAutoBatterySaverDialogForTest();
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var btn = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnAutoBatteryAdvancedSpoiler"));
                        var pnl = controls.Single(c => c.Name == "pnlAutoBatteryAdvancedContent");

                        Assert.False(pnl.Visible);
                        Assert.Contains("5/5", btn.Text);
                        Assert.Contains("PCIe/USB", btn.Text);
                        if (lang != AppLanguage.Russian)
                            Assert.DoesNotMatch("[А-Яа-я]", btn.Text);
                    }
                    finally
                    {
                        form.Close();
                    }
                });

                Assert.Equal(0, regHits);
            }
        }
        finally
        {
            AppSettingsStore.OnRegistryAccessForTest = null;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PowerHub_KeepAwakeAutoProcessesSpoiler_AutoStateMatchesListAndToggles()
    {
        ForAllLanguages(lang =>
        {
            using var formEmpty = HubDialogs.BuildPowerHubForTest(autoProcessListOverride: "");
            formEmpty.ShowInTaskbar = false;
            formEmpty.Opacity = 0;
            formEmpty.Show();
            try
            {
                var controls = EnumerateControls(formEmpty).ToList();
                var btn = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnKeepAwakeAutoProcSpoiler"));
                var pnl = controls.Single(c => c.Name == "pnlKeepAwakeAutoProcContent");

                Assert.False(pnl.Visible);
                Assert.Contains("▸", btn.Text);
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", btn.Text);

                int collapsedH = formEmpty.Height;
                btn.PerformClick();
                Assert.True(pnl.Visible);
                Assert.Contains("▾", btn.Text);
                Assert.True(formEmpty.Height >= collapsedH);

                btn.PerformClick();
                Assert.False(pnl.Visible);
                Assert.Contains("▸", btn.Text);
                Assert.True(formEmpty.Height <= collapsedH + 2);
            }
            finally
            {
                formEmpty.Close();
            }

            using var formPopulated = HubDialogs.BuildPowerHubForTest(autoProcessListOverride: "qbittorrent.exe, ffmpeg.exe");
            formPopulated.ShowInTaskbar = false;
            formPopulated.Opacity = 0;
            formPopulated.Show();
            try
            {
                var controls = EnumerateControls(formPopulated).ToList();
                var btn = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnKeepAwakeAutoProcSpoiler"));
                var pnl = controls.Single(c => c.Name == "pnlKeepAwakeAutoProcContent");

                Assert.True(pnl.Visible);
                Assert.Contains("▾", btn.Text);
                Assert.Contains("2", btn.Text);
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", btn.Text);
            }
            finally
            {
                formPopulated.Close();
            }
        });
    }

    [Fact]
    public void LaptopCheckup_Step5_ContextualControlsHiddenInitiallyAndGpuToggleLeavesNoGap()
    {
        ForAllLanguages(_ =>
        {
            using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: false, hasDiscreteGpuOverride: true);
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
            try
            {
                var controls = EnumerateControls(form).ToList();
                var modeTiles = controls.OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().ToList();
                var lblVerdict = controls.Single(c => c.Name == "lblThermalVerdict");
                var lblMismatchWarn = controls.Single(c => c.Name == "lblThermalMismatchWarn");
                var lblCrossDiag = controls.Single(c => c.Name == "lblThermalCrossDiag");
                var btnUpdate = controls.Single(c => c.Name == "btnThermalUpdateBetterBaseline");
                var lblAdvice = controls.Single(c => c.Name == "lblThermalAdvice");
                var pnlScores = controls.Single(c => c.Name == "pnlThermalScores");
                var btnSaveBase = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnThermalSaveBaseline"));

                // Separate Cooling & Stability tab button, dropdown, and second GPU target combo are removed.
                Assert.DoesNotContain(controls, c => c.Name == "btnThermalTabCooling");
                Assert.DoesNotContain(controls, c => c.Name == "btnThermalTabPerformance");
                Assert.DoesNotContain(controls, c => c.Name == "cmbThermalProfile");
                Assert.DoesNotContain(controls, c => c.Name == "cmbThermalGpuTarget");
                Assert.DoesNotContain(controls, c => c.Name == "lblThermalGpuNote");
                Assert.Equal(5, modeTiles.Count);
                Assert.False(btnSaveBase.Visible);
                Assert.False(btnSaveBase.Enabled);
                Assert.True(controls.Single(c => c.Name == "lblStep5EmptyHint").Visible);
                Assert.False(controls.Single(c => c.Name == "pnlThermalTablesPair").Visible);
                Assert.True(controls.Single(c => c.Name == "pnlLeaderboardHero").Visible);
                Assert.True(controls.Single(c => c.Name == "btnThermalOpenLeaderboard").Enabled);

                Assert.False(lblVerdict.Visible);
                Assert.False(lblMismatchWarn.Visible);
                Assert.False(lblCrossDiag.Visible);
                Assert.False(btnUpdate.Visible);
                Assert.False(lblAdvice.Visible);
                // #108/#109: Top performance score strip stays visible above the chart; bottom cooling card stays hidden until a run completes.
                Assert.True(pnlScores.Visible);
                Assert.False(controls.Single(c => c.Name == "kpiCardCooling").Visible);
            }
            finally
            {
                form.Close();
            }
        });
    }

    [Fact]
    public async Task MagicTrayContext_ResumeRestoreDeduplication_ClaimsOnceWithinWindowAndReclaimsAfter()
    {
        long lastTicks = -MagicTrayContext.ResumeDebounceMilliseconds;
        Assert.Equal(4000, MagicTrayContext.ResumeDebounceMilliseconds);
        Assert.True(MagicTrayContext.TryClaimResumeRestoreWindow(1000, ref lastTicks));
        Assert.False(MagicTrayContext.TryClaimResumeRestoreWindow(2500, ref lastTicks));
        Assert.False(MagicTrayContext.TryClaimResumeRestoreWindow(4999, ref lastTicks));
        Assert.True(MagicTrayContext.TryClaimResumeRestoreWindow(5000, ref lastTicks));

        int wins = 0;
        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                if (MagicTrayContext.TryClaimResumeRestoreWindow(10_000, ref lastTicks))
                    Interlocked.Increment(ref wins);
            }))
            .ToArray();
        await Task.WhenAll(tasks);
        Assert.Equal(1, wins);
    }

    [Fact]
    public async Task PowerModeEventService_ReconnectLoop_UsesBackoffRespectsSessionAndLogsTransitionsOnly()
    {
        Assert.Equal(2000, PowerModeEventService.GetReconnectDelayMs(0));
        Assert.Equal(5000, PowerModeEventService.GetReconnectDelayMs(1));
        Assert.Equal(10000, PowerModeEventService.GetReconnectDelayMs(2));
        Assert.Equal(10000, PowerModeEventService.GetReconnectDelayMs(3));
        Assert.Equal(10000, PowerModeEventService.GetReconnectDelayMs(4));
        Assert.Null(PowerModeEventService.GetReconnectDelayMs(5));

        var delays = new List<int>();
        var logs = new List<string>();
        int attempt = 0;
        int startCalls = 0;
        bool ok = await PowerModeEventService.RunReconnectLoopAsync(
            tryStartWatcher: () =>
            {
                startCalls++;
                return startCalls >= 2;
            },
            isActiveConsoleSession: () =>
            {
                bool active = attempt > 0;
                attempt++;
                return active;
            },
            delayAsync: (ms, _) =>
            {
                delays.Add(ms);
                return Task.CompletedTask;
            },
            ct: CancellationToken.None,
            logStateTransition: logs.Add);

        Assert.True(ok);
        Assert.Equal([2000, 5000, 10000], delays);
        Assert.Equal(2, startCalls);
        Assert.Equal(2, logs.Count);
        Assert.Contains("stopped", logs[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("recovered", logs[1], StringComparison.OrdinalIgnoreCase);

        delays.Clear();
        logs.Clear();
        bool exhausted = await PowerModeEventService.RunReconnectLoopAsync(
            tryStartWatcher: () => false,
            isActiveConsoleSession: () => true,
            delayAsync: (ms, _) =>
            {
                delays.Add(ms);
                return Task.CompletedTask;
            },
            ct: CancellationToken.None,
            logStateTransition: logs.Add);

        Assert.False(exhausted);
        Assert.Equal([2000, 5000, 10000, 10000, 10000], delays);
        Assert.Equal(2, logs.Count);
        Assert.Contains("failed", logs[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SafeModeService_HandleUnobservedTaskException_LogsAndMarksObservedWithoutTriggeringSafeMode()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_unobs_{Guid.NewGuid():N}");
        string settingsPath = Path.Combine(tempDir, "Data", AppSettingsStore.PortableSettingsFileName);
        int regHits = 0;
        try
        {
            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regHits);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                HardwareSettings.LastCrashDetected = false;
                var logged = new List<(string Message, Exception Exception)>();
                var args = new UnobservedTaskExceptionEventArgs(
                    new AggregateException(new InvalidOperationException("bg boom")));

                SafeModeService.HandleUnobservedTaskException(args, (msg, ex) => logged.Add((msg, ex)));

                Assert.True(args.Observed);
                Assert.Single(logged);
                Assert.Contains("Unobserved", logged[0].Message, StringComparison.OrdinalIgnoreCase);
                Assert.False(HardwareSettings.LastCrashDetected);
                Assert.Equal(0, regHits);
            }
        }
        finally
        {
            AppSettingsStore.OnRegistryAccessForTest = null;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppLog_RateLimitAndTruncation_DropsFloodAndEmitsSummaryAfterWindow()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_lograte_{Guid.NewGuid():N}");
        string tempLog = Path.Combine(tempDir, "MagicTray.log");
        string prevLog = AppLog.FilePath;
        long now = 1_000;
        try
        {
            AppLog.SetLogFilePathForTests(tempLog);
            AppLog.ResetRateLimitForTests(() => now);

            string huge = new('x', AppLog.MaxLineLength + 500);
            string truncated = AppLog.TruncatePayload(huge);
            Assert.Equal(AppLog.MaxLineLength, truncated.Length);
            Assert.EndsWith("[truncated]", truncated);

            for (int i = 0; i < AppLog.MaxLinesPerMinute + 15; i++)
                AppLog.Info($"line-{i}");

            now += 61_000;
            AppLog.Info("after-window");

            string[] lines = File.ReadAllLines(tempLog);
            Assert.Equal(AppLog.MaxLinesPerMinute + 3, lines.Length); // 120 + limit notice + summary + after-window
            Assert.Contains(lines, l => l.Contains("rate limit reached", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(lines, l => l.Contains("15 message(s) dropped", StringComparison.OrdinalIgnoreCase));
            Assert.EndsWith("after-window", lines[^1]);
        }
        finally
        {
            AppLog.SetLogFilePathForTests(prevLog);
            AppLog.ResetRateLimitForTests();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppPaths_ResolveScreenshotsDirectory_UsesKnownFolderOverrideAndSafeFallback()
    {
        Assert.Equal(
            @"D:\CustomShots",
            AppPaths.ResolveScreenshotsDirectory(@" D:\CustomShots ", () => @"E:\OneDrive\Shots", () => @"C:\Pics", () => @"C:\Desk"));
        Assert.Equal(
            @"E:\OneDrive\Shots",
            AppPaths.ResolveScreenshotsDirectory("", () => @"E:\OneDrive\Shots", () => @"C:\Pics", () => @"C:\Desk"));
        Assert.Equal(
            Path.Combine(@"C:\Pics", "Screenshots"),
            AppPaths.ResolveScreenshotsDirectory(null, () => null, () => @"C:\Pics", () => @"C:\Desk"));
        Assert.Equal(
            Path.Combine(@"C:\Desk", "Screenshots"),
            AppPaths.ResolveScreenshotsDirectory(null, () => "", () => "", () => @"C:\Desk"));

        Assert.NotNull(AppPaths.GetConsoleOemEncoding());
    }

    [Fact]
    public async Task TouchpadBrightnessService_ReaderRecoveryLoop_RetriesUpTo30sAndCancelsCleanly()
    {
        Assert.Equal(30_000, TouchpadBrightnessService.ReaderRecoveryDelaysMs.Sum());

        var delays = new List<int>();
        var logs = new List<string>();
        int tries = 0;
        bool recovered = await TouchpadBrightnessService.RunReaderRecoveryLoopAsync(
            tryStartReaders: () => ++tries == 3,
            delayAsync: (ms, _) =>
            {
                delays.Add(ms);
                return Task.CompletedTask;
            },
            ct: CancellationToken.None,
            logStateTransition: logs.Add);

        Assert.True(recovered);
        Assert.Equal([500, 1500, 3000], delays);
        Assert.Single(logs);
        Assert.Contains("recovered", logs[0], StringComparison.OrdinalIgnoreCase);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool cancelled = await TouchpadBrightnessService.RunReaderRecoveryLoopAsync(
            tryStartReaders: () => true,
            delayAsync: (ms, ct) => Task.Delay(ms, ct),
            ct: cts.Token);
        Assert.False(cancelled);
    }

    [Fact]
    public void MagicTrayContext_ColdStartWmiRetry_SchedulesOnlyWhenWmiOrWatcherMissing()
    {
        Assert.Equal(60_000, MagicTrayContext.ColdStartWmiRetryDelayMs);
        Assert.False(MagicTrayContext.ShouldScheduleColdStartWmiRetry(hasHonorWmi: true, hasEventWatcher: true));
        Assert.True(MagicTrayContext.ShouldScheduleColdStartWmiRetry(hasHonorWmi: false, hasEventWatcher: true));
        Assert.True(MagicTrayContext.ShouldScheduleColdStartWmiRetry(hasHonorWmi: true, hasEventWatcher: false));
        Assert.True(MagicTrayContext.ShouldScheduleColdStartWmiRetry(hasHonorWmi: false, hasEventWatcher: false));
    }

    [Fact]
    public void StartupManager_ElevatedTaskPrincipal_OmitsInteractiveLogonTypeWhenUsingGroupId()
    {
        var shared = StartupManager.ResolveElevatedTaskPrincipal(useSharedUsersGroup: true, @"PC\User");
        Assert.Equal("S-1-5-32-545", shared.GroupId);
        Assert.Null(shared.UserId);
        Assert.Null(shared.PrincipalLogonType);
        Assert.Equal(StartupManager.TaskLogonGroup, shared.RegisterLogonType);

        var perUser = StartupManager.ResolveElevatedTaskPrincipal(useSharedUsersGroup: false, @"PC\User");
        Assert.Null(perUser.GroupId);
        Assert.Equal(@"PC\User", perUser.UserId);
        Assert.Equal(StartupManager.TaskLogonInteractiveToken, perUser.PrincipalLogonType);
        Assert.Equal(StartupManager.TaskLogonInteractiveToken, perUser.RegisterLogonType);
    }

    [Fact]
    public void LaptopCheckup_StepTabEvaluationsAndCoreCards_ReflectHardwareAndTestProgress()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap)
        {
            ScreenOutcome = CheckStepOutcome.Passed,
            KeyboardOutcome = CheckStepOutcome.Passed,
            TestedKeysCount = 42,
            KeyChatterWarning = "possible chatter on A (12 ms)",
            MediaOutcome = CheckStepOutcome.Warning,
            MicPeakPercent = 37
        };

        var groupsClean = LaptopCheckupService.EvaluateCoreGroups(state);
        Assert.Equal(5, groupsClean.Count);
        Assert.Equal(StepBadgeLevel.Normal, groupsClean[CoreCardGroup.StorageSsd].Level);
        Assert.Equal(StepBadgeLevel.Normal, groupsClean[CoreCardGroup.Network].Level);

        state.SsdSpeedResult = new SsdSpeedTestResult(95.0, 64, 0.67, IsSlowWarning: true, SkippedReadOnly: false, Note: null, IsNvmeDrive: true);
        state.Snapshot = snap with
        {
            WifiLink = new WifiLinkQualityInfo(true, true, 20, "2.4 GHz", 6, 72, 65),
            WindowsLocks = new WindowsLocksSummary(true, true, true, false, true, LockRiskLevel.Risk)
        };
        var groupsRisk = LaptopCheckupService.EvaluateCoreGroups(state);
        Assert.Equal(StepBadgeLevel.Risk, groupsRisk[CoreCardGroup.SystemSecurity].Level);
        Assert.Equal(StepBadgeLevel.Warning, groupsRisk[CoreCardGroup.StorageSsd].Level);
        Assert.Equal(StepBadgeLevel.Warning, groupsRisk[CoreCardGroup.Network].Level);

        ForAllLanguages(lang =>
        {
            var tabs = LaptopCheckupService.EvaluateAllStepTabs(state);
            Assert.Equal(6, tabs.Count);
            Assert.Equal(StepBadgeLevel.Risk, tabs[0].Level);
            Assert.Equal("100%", tabs[1].ScoreText);
            Assert.Equal(StepBadgeLevel.Warning, tabs[2].Level); // elevated by KeyChatterWarning
            Assert.Equal("🎙 37%", tabs[3].ScoreText);
            Assert.Equal(StepBadgeLevel.NotTested, tabs[4].Level);
            Assert.NotNull(tabs[5].ScoreText);

            foreach (var tab in tabs)
            {
                Assert.False(string.IsNullOrWhiteSpace(tab.StatusText));
                Assert.False(string.IsNullOrWhiteSpace(tab.TooltipText));
                if (lang != AppLanguage.Russian)
                {
                    Assert.DoesNotMatch("[А-Яа-я]", tab.StatusText);
                    Assert.DoesNotMatch("[А-Яа-я]", tab.TooltipText);
                }
            }
        });
    }

    [Fact]
    public void LaptopCheckup_ScreenTestModes_IncludeHintsAndThreeUfoModesInAllLanguages()
    {
        var modes = LaptopCheckupService.GetScreenTestModes();
        Assert.Equal(11, modes.Count);
        Assert.Equal([480, 960, 1440], LaptopCheckupService.MotionClaritySpeedsPxPerSec);
        Assert.Contains(modes, m => m.Kind == ScreenTestPatternKind.UfoGhosting);
        Assert.Contains(modes, m => m.Kind == ScreenTestPatternKind.UfoFrameSkipping);
        Assert.Contains(modes, m => m.Kind == ScreenTestPatternKind.UfoMotionClarity);

        ForAllLanguages(lang =>
        {
            foreach (var m in modes)
            {
                string title = m.GetTitle();
                string hint = m.GetInspectionHint();
                Assert.False(string.IsNullOrWhiteSpace(title));
                Assert.False(string.IsNullOrWhiteSpace(hint));
                if (lang != AppLanguage.Russian)
                {
                    Assert.DoesNotMatch("[А-Яа-я]", title);
                    Assert.DoesNotMatch("[А-Яа-я]", hint);
                }
            }
        });
    }

    [Fact]
    public void LaptopCheckup_Step1CoreCardsAndHeaderPill_RenderCleanlyAndUpdateBadges()
    {
        ForAllLanguages(lang =>
        {
            _ = lang;
            using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 0);
            _ = form.Handle;
            var names = EnumerateControls(form).Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("pillActiveStepStatus", names);
            Assert.Contains("cardCoreSystem", names);
            Assert.Contains("cardCoreCpuRam", names);
            Assert.Contains("cardCoreStorage", names);
            Assert.Contains("cardCoreBattery", names);
            Assert.Contains("cardCoreNetwork", names);
        });
    }

    [Fact]
    public void LaptopCheckup_WarmupExcludedFromMetricsAndScores_InitialTempPreserved()
    {
        var samples = new List<ThermalSamplePoint>
        {
            new(0, false, 41, 10, 1.8, 5, 1200, 1200, 20, 35, 0.0, 0.0, IsWarmup: true),
            new(15, false, 99, 95, 4.2, 100, 4800, 4700, 99, 72, 0.0, 999.0, IsWarmup: true), // extreme warm-up spike must be ignored
            new(61, false, 78, 55, 3.4, 98, 3200, 3100, 62, 42, 0.0, 200.0, IsWarmup: false),
            new(90, false, 80, 56, 3.5, 98, 3300, 3200, 64, 43, 0.0, 205.0, IsWarmup: false),
            new(120, false, 81, 55, 3.4, 98, 3300, 3200, 65, 44, 0.0, 198.0, IsWarmup: false),
            new(140, true, 63, 12, 1.8, 10, 2100, 2000, 35, 41, 0.0, 0.0, IsWarmup: false)
        };

        var res = LaptopCheckupService.AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 85,
            batEndPct: 85,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 2.50,
            warmupSeconds: 60);

        Assert.Equal(41, res.InitialCpuTempC);
        Assert.Equal(81, res.PeakCpuTempC);
        Assert.Equal(44, res.RamPeakTempC);
        Assert.Equal(3300, res.Fan1MaxRpm);
        Assert.Equal(65, res.FanPwmMaxPercent);
        Assert.True(res.ScoreMopsPerSec < 250.0);
        Assert.Equal(60, res.WarmupDurationSeconds);
        Assert.InRange(res.CoolingScore ?? -1, 0, 100);
    }

    [Fact]
    public void LaptopCheckup_BaselineV2ToV3MigrationAndGpuOcMismatch()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"mt_b3_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "thermal_baseline.json");
        try
        {
            const string v2Json = """
                {
                  "FormatVersion": 2,
                  "Gpu": {
                    "SavedAtUtc": "2026-01-10T10:00:00Z",
                    "ModelHint": "SampleBook",
                    "LoadDurationSeconds": 120,
                    "IdleCpuTempC": 42,
                    "PeakCpuTempC": 68,
                    "PeakGpuTempC": 72,
                    "GpuScore": 1400,
                    "PowerModeLabel": "HUNTER",
                    "OnAcPower": true,
                    "LoadProfile": 2
                  }
                }
                """;
            File.WriteAllText(path, v2Json);
            var loaded = LaptopCheckupService.LoadThermalBaselineStore(path);
            Assert.NotNull(loaded.Gpu);
            Assert.False(loaded.Gpu!.GpuOcEnabled);

            var current = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                LoadProfile = ThermalLoadProfile.GpuD3d11,
                DurationSeconds = 120,
                PowerModeLabel = "HUNTER",
                OnAcPower = true,
                PeakGpuTempC = 70,
                GpuScore = 1520,
                CoolingScore = 90,
                ComboScore = 1520,
                InitialCpuTempC = 44,
                GpuOcEnabled = true,
                GpuCoreOffsetMhz = 120,
                GpuMemOffsetMhz = 250
            };

            var delta = LaptopCheckupService.EvaluateThermalDelta(loaded.Gpu, current);
            Assert.NotNull(delta.ConditionMismatch);
            Assert.True(delta.ConditionMismatch!.GpuOcDiffers);
            Assert.False(delta.ConditionMismatch.InitialTempDiffers); // v2 baseline had no InitialCpuTempC
            Assert.False(delta.IsBetterThanBaseline);

            var rec = LaptopCheckupService.CreateBaselineRecordFromResult(current, "SampleBook");
            LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.Gpu, rec, path);
            var reloaded = LaptopCheckupService.LoadThermalBaselineStore(path);
            Assert.Equal(3, reloaded.FormatVersion);
            Assert.Equal(44, reloaded.Gpu!.InitialCpuTempC);
            Assert.Equal(90, reloaded.Gpu.CoolingScore);
            Assert.Equal(1520, reloaded.Gpu.ComboScore);
            Assert.True(reloaded.Gpu.GpuOcEnabled);
            Assert.Equal(120, reloaded.Gpu.GpuCoreOffsetMhz);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void LaptopCheckup_DualScore_PerformanceOpenEnded_CoolingCapped100()
    {
        int? highCpu = LaptopCheckupService.ComputeCpuScore(12500.0);
        int? highGpu = LaptopCheckupService.ComputeGpuScore(workUnitsPerSec: 95000.0, avgFps: null);
        int? combo = LaptopCheckupService.ComputeComboScore(highCpu, highGpu);
        Assert.NotNull(highCpu);
        Assert.NotNull(highGpu);
        Assert.True(combo > 10000);

        int idealCool = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.CpuAndGpu,
            peakCpuTempC: 70, sustainedCpuTempC: 68, peakGpuTempC: 65,
            cpuThroughputDropPercent: 0.5, gpuThroughputDropPercent: 0.5,
            cpuBaseClockPercent: 140.0, gpuTgpPercent: 105.0,
            coolDownDropC: 20, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false);
        Assert.Equal(100, idealCool);

        int throttledCool = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.AllCoreCooling,
            peakCpuTempC: 96, sustainedCpuTempC: 94, peakGpuTempC: null,
            cpuThroughputDropPercent: 25.0, gpuThroughputDropPercent: null,
            cpuBaseClockPercent: 80.0, gpuTgpPercent: null,
            coolDownDropC: 5, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: true, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false);
        Assert.InRange(throttledCool, 0, 50);
    }

    [Fact]
    public void LaptopCheckup_BuildComboTestSequence_AdaptsToDgpuPresence()
    {
        var hybrid = LaptopCheckupService.BuildComboTestSequence(hasDiscreteNvidiaGpu: true);
        Assert.Equal(3, hybrid.Count);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, hybrid[0].Profile);
        Assert.Equal(GpuStressTarget.Discrete, hybrid[1].Target);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, hybrid[2].Profile);
        Assert.Equal(GpuStressTarget.Discrete, hybrid[2].Target);

        var igpuOnly = LaptopCheckupService.BuildComboTestSequence(hasDiscreteNvidiaGpu: false);
        Assert.Equal(3, igpuOnly.Count);
        Assert.Equal(GpuStressTarget.Integrated, igpuOnly[1].Target);
        Assert.Equal(GpuStressTarget.Integrated, igpuOnly[2].Target);
        Assert.Contains("iGPU", igpuOnly[1].LabelEn);
    }

    [Fact]
    public void LaptopCheckup_BuildThermalAdvice_All5CategoriesLocalizedNoCyrillicInEnZh()
    {
        var badResult = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.CpuAndGpu,
            PeakCpuTempC = 96,
            SustainedCpuTempC = 94,
            PeakGpuTempC = 74,
            CpuBaseClockPercent = 82.0,
            GpuTgpPercent = 70.0,
            CoolDownDropC = 5,
            CoolDownDurationSeconds = 20,
            BatteryDrainedOnAc = true,
            Verdict = CoolingVerdict.ThermalThrottling
        };
        var mismatch = new ThermalConditionMismatch(
            true, true, true, "HUNTER", "Smart", 120, 60, true, "HUNTER", false, "Smart", GpuOcDiffers: true, BaselineGpuOcEnabled: false, CurrentGpuOcEnabled: true);
        var delta = new ThermalDeltaResult(
            ThermalDeltaVerdict.Notice, 6, 2,
            LaptopCheckupService.CreateBaselineRecordFromResult(badResult, "Model"),
            96, 44, ConditionMismatch: mismatch);

        ForAllLanguages(lang =>
        {
            var advice = LaptopCheckupService.BuildThermalAdvice(badResult, delta);
            Assert.True(advice.Count >= 4);
            string block = LaptopCheckupService.FormatThermalAdviceBlock(advice);
            Assert.False(string.IsNullOrWhiteSpace(block));
            if (lang != AppLanguage.Russian)
                Assert.DoesNotMatch("[А-Яа-я]", block);
        });
    }

    [Fact]
    public void LaptopCheckup_EvaluateBatteryRecalibration_DetectsAll3SignsAndHealthyBattery()
    {
        var baseSnap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var healthySnap = baseSnap with
        {
            BatteryDesignMwh = 60000,
            BatteryFullMwh = 55000,
            HardwareHealth = baseSnap.HardwareHealth with { BatteryHealthPercent = 92, BatteryCycles = 80 }
        };
        var healthyHistory = new List<BatteryPassportEntry>
        {
            new(DateTime.UtcNow.AddDays(-60), 56000, 60000, 93, 70),
            new(DateTime.UtcNow, 55000, 60000, 92, 80)
        };
        Assert.False(LaptopCheckupService.EvaluateBatteryRecalibration(
            healthySnap, null, healthyHistory, BatteryProtectionMode.Home, DateTime.UtcNow.AddDays(-20)).Suspected);

        // Sign A: unplugged stress draw vs OS % drop mismatch (stuck 0%).
        var stressMismatch = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            OnAcPower = false,
            DurationSeconds = 180,
            AvgBatteryDischargeWatts = 40.0, // ~2 Wh => ~3.3% expected on 60 Wh
            BatteryDeltaPercent = 0
        };
        Assert.True(LaptopCheckupService.EvaluateBatteryRecalibration(healthySnap, stressMismatch).Suspected);

        // Sign B: unrealistic 100% health at high cycles.
        var highCyclesSnap = healthySnap with
        {
            HardwareHealth = healthySnap.HardwareHealth with { BatteryHealthPercent = 100, BatteryCycles = 180 }
        };
        Assert.True(LaptopCheckupService.EvaluateBatteryRecalibration(highCyclesSnap).Suspected);

        // Sign C1: sharp >=8% jump in passport FullMwh.
        var jumpHistory = new List<BatteryPassportEntry>
        {
            new(DateTime.UtcNow.AddDays(-30), 56000, 60000, 93, 75),
            new(DateTime.UtcNow, 48000, 60000, 80, 80)
        };
        Assert.True(LaptopCheckupService.EvaluateBatteryRecalibration(healthySnap, null, jumpHistory).Suspected);

        // Sign C2: long Home/Office limit >= 90 days & >= 30 cycles without calibration.
        Assert.True(LaptopCheckupService.EvaluateBatteryRecalibration(
            healthySnap, null, healthyHistory, BatteryProtectionMode.Office, DateTime.UtcNow.AddDays(-120)).Suspected);
    }

    [Fact]
    public void UsbWirelessBattery_HidppParsers_ParseUnifiedStatusAndVoltageCorrectly()
    {
        Assert.Equal(72, UsbWirelessBatteryService.HidpValueCapsSize);

        // 0x1004 Unified Battery: exact SOC + discharging
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([84, 0x08, 0, 0], out int pct, out bool chg));
        Assert.Equal(84, pct);
        Assert.False(chg);

        // 0x1004 Unified Battery: charging via status
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([45, 0x04, 1, 0], out pct, out chg));
        Assert.Equal(45, pct);
        Assert.True(chg);

        // 0x1004 Unified Battery: charging via external power bit
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([60, 0x04, 0, 0x01], out pct, out chg));
        Assert.Equal(60, pct);
        Assert.True(chg);

        // 0x1004 Unified Battery: fallback to levelMask when SOC == 0
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([0, 0x08, 0, 0], out pct, out chg));
        Assert.Equal(90, pct);
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([0, 0x04, 0, 0], out pct, out chg));
        Assert.Equal(50, pct);
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([0, 0x02, 0, 0], out pct, out chg));
        Assert.Equal(20, pct);
        Assert.True(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([0, 0x01, 0, 0], out pct, out chg));
        Assert.Equal(5, pct);

        // 0x1004 Unified Battery: invalid status >= 5
        Assert.False(UsbWirelessBatteryService.TryParseHidppUnifiedBattery([70, 0x08, 5, 0], out _, out _));

        // 0x1000 Battery Status: valid discharging/charging & rejects out-of-range/error
        Assert.True(UsbWirelessBatteryService.TryParseHidppBatteryStatus([73, 50, 0], out pct, out chg));
        Assert.Equal(73, pct);
        Assert.False(chg);
        Assert.True(UsbWirelessBatteryService.TryParseHidppBatteryStatus([32, 0, 2], out pct, out chg));
        Assert.Equal(32, pct);
        Assert.True(chg);
        Assert.False(UsbWirelessBatteryService.TryParseHidppBatteryStatus([0, 0, 0], out _, out _));
        Assert.False(UsbWirelessBatteryService.TryParseHidppBatteryStatus([101, 0, 0], out _, out _));
        Assert.False(UsbWirelessBatteryService.TryParseHidppBatteryStatus([50, 0, 5], out _, out _));

        // 0x1001 Battery Voltage & Li-Po curve
        Assert.Equal(100, UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(4200));
        Assert.Equal(50, UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(3830));
        Assert.Equal(1, UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(3400));
        Assert.InRange(UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(3915)!.Value, 64, 66);
        Assert.Null(UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(2400));
        Assert.Null(UsbWirelessBatteryService.ConvertLiPoMillivoltsToPercent(4600));

        // 3950 mV = 0x0F6E, discharging (flags = 0x00)
        Assert.True(UsbWirelessBatteryService.TryParseHidppBatteryVoltage([0x0F, 0x6E, 0x00], out pct, out chg));
        Assert.Equal(70, pct);
        Assert.False(chg);

        // Charging flag (0x80)
        Assert.True(UsbWirelessBatteryService.TryParseHidppBatteryVoltage([0x0F, 0x6E, 0x80], out pct, out chg));
        Assert.Equal(70, pct);
        Assert.True(chg);

        // Full charge (0x83) overrides voltage to 100%
        Assert.True(UsbWirelessBatteryService.TryParseHidppBatteryVoltage([0x0F, 0x6E, 0x83], out pct, out chg));
        Assert.Equal(100, pct);
        Assert.True(chg);

        // Invalid voltage rejected
        Assert.False(UsbWirelessBatteryService.TryParseHidppBatteryVoltage([0x05, 0x00, 0x00], out _, out _));

        // Device type mapping
        Assert.Equal(BluetoothDeviceKind.Keyboard, UsbWirelessBatteryService.MapHidppDeviceType(0));
        Assert.Equal(BluetoothDeviceKind.Keyboard, UsbWirelessBatteryService.MapHidppDeviceType(2));
        Assert.Equal(BluetoothDeviceKind.Mouse, UsbWirelessBatteryService.MapHidppDeviceType(3));
        Assert.Equal(BluetoothDeviceKind.Mouse, UsbWirelessBatteryService.MapHidppDeviceType(5));
        Assert.Equal(BluetoothDeviceKind.Headphones, UsbWirelessBatteryService.MapHidppDeviceType(8));
        Assert.Equal(BluetoothDeviceKind.Gamepad, UsbWirelessBatteryService.MapHidppDeviceType(10));
        Assert.Equal(BluetoothDeviceKind.Generic, UsbWirelessBatteryService.MapHidppDeviceType(99));
    }

    [Fact]
    public void UsbWirelessBattery_HidBatteryAndXInput_NormalizeAndMapCorrectly()
    {
        // Standard HID Battery normalization
        Assert.Equal(75, UsbWirelessBatteryService.NormalizeHidBatteryValue(75, 0, 100));
        Assert.Equal(50, UsbWirelessBatteryService.NormalizeHidBatteryValue(5, 0, 10));
        Assert.Equal(100, UsbWirelessBatteryService.NormalizeHidBatteryValue(255, 0, 255));
        Assert.Equal(50, UsbWirelessBatteryService.NormalizeHidBatteryValue(128, 0, 255));
        Assert.Equal(60, UsbWirelessBatteryService.NormalizeHidBatteryValue(60, 0, 0));
        Assert.Equal(50, UsbWirelessBatteryService.NormalizeHidBatteryValue(128, 0, 0));
        Assert.Null(UsbWirelessBatteryService.NormalizeHidBatteryValue(120, 0, 100));
        Assert.Null(UsbWirelessBatteryService.NormalizeHidBatteryValue(300, 0, 0));

        // XInput battery mapping
        Assert.Equal(5, UsbWirelessBatteryService.MapXInputBatteryLevel(0x02, 0x00));
        Assert.Equal(25, UsbWirelessBatteryService.MapXInputBatteryLevel(0x02, 0x01));
        Assert.Equal(65, UsbWirelessBatteryService.MapXInputBatteryLevel(0x03, 0x02));
        Assert.Equal(100, UsbWirelessBatteryService.MapXInputBatteryLevel(0x03, 0x03));
        Assert.Null(UsbWirelessBatteryService.MapXInputBatteryLevel(0x00, 0x03)); // Disconnected
        Assert.Null(UsbWirelessBatteryService.MapXInputBatteryLevel(0x01, 0x03)); // Wired
        Assert.Null(UsbWirelessBatteryService.MapXInputBatteryLevel(0xFF, 0x03)); // Unknown
    }

    [Fact]
    public void UsbWirelessBattery_DeduplicatesDualModeDevicesWithBluetooth()
    {
        var raw = new BluetoothBatteryDevice[]
        {
            new(@"BTHLE\DEV_MX", "MX Master 3S", 78, BluetoothDeviceKind.Mouse, IsCharging: false, Transport: WirelessDeviceTransport.Bluetooth),
            new("hidpp:046D:C548:s1", "Logitech MX Master 3S", 80, BluetoothDeviceKind.Mouse, IsCharging: true, Transport: WirelessDeviceTransport.UsbHidPlusPlus),
            new(@"BTHENUM\DEV_XB", "Xbox Wireless Controller", 82, BluetoothDeviceKind.Gamepad, IsCharging: false, Transport: WirelessDeviceTransport.Bluetooth),
            new("xinput:0", "Xbox Controller", 100, BluetoothDeviceKind.Gamepad, IsCharging: false, Transport: WirelessDeviceTransport.XInput),
            new("hidbat:2B89:1234", "UGREEN Wireless Keyboard", 90, BluetoothDeviceKind.Keyboard, IsCharging: false, Transport: WirelessDeviceTransport.UsbHidBattery)
        };

        var deduped = BluetoothBatteryService.DeduplicateDevices(raw);
        Assert.Equal(3, deduped.Count);

        var mouse = Assert.Single(deduped, d => d.Kind == BluetoothDeviceKind.Mouse);
        Assert.Equal(WirelessDeviceTransport.UsbHidPlusPlus, mouse.Transport);
        Assert.Equal(80, mouse.BatteryPercent);
        Assert.True(mouse.IsCharging);

        var gamepad = Assert.Single(deduped, d => d.Kind == BluetoothDeviceKind.Gamepad);
        Assert.Equal(WirelessDeviceTransport.Bluetooth, gamepad.Transport);
        Assert.Equal(82, gamepad.BatteryPercent);

        var kb = Assert.Single(deduped, d => d.Kind == BluetoothDeviceKind.Keyboard);
        Assert.Equal(WirelessDeviceTransport.UsbHidBattery, kb.Transport);
        Assert.Equal(90, kb.BatteryPercent);
    }

    [Fact]
    public void UsbWirelessBattery_SleepCache_PreservesLastReadingUpTo15MinutesAndDropsOnUnplug()
    {
        var cache = new UsbWirelessBatteryService.SleepReadingCache();
        var t0 = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var mouse = new BluetoothBatteryDevice("hidpp:046D:C548:s1", "MX Master 3S", 72, BluetoothDeviceKind.Mouse, false, WirelessDeviceTransport.UsbHidPlusPlus);

        cache.RecordValid("hidpp:046D:C548:s1", mouse, t0);

        Assert.True(cache.TryGetCached("hidpp:046D:C548:s1", t0.AddSeconds(30), out var hit30));
        Assert.Equal(72, hit30.BatteryPercent);

        Assert.True(cache.TryGetCached("hidpp:046D:C548:s1", t0.AddMinutes(4.5), out var hit270));
        Assert.Equal(72, hit270.BatteryPercent);

        Assert.False(cache.TryGetCached("hidpp:046D:C548:s1", t0.AddMinutes(6), out _));

        // Re-insert and verify unplug pruning removes receiver entries immediately.
        cache.RecordValid("hidpp:046D:C548:s1", mouse, t0);
        cache.RecordValid("hidpp:046D:C547:s1", mouse with { DeviceInstanceId = "hidpp:046D:C547:s1" }, t0);
        cache.PruneAbsentReceivers(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "hidpp:046D:C548" });
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetCached("hidpp:046D:C548:s1", t0.AddMinutes(1), out _));
        Assert.False(cache.TryGetCached("hidpp:046D:C547:s1", t0.AddMinutes(1), out _));

        // Explicit remove on NotPaired
        cache.Remove("hidpp:046D:C548:s1");
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void UsbWirelessBattery_BuildHidppRequest_SupportsLongBoltAndShortPackets()
    {
        var longReq = UsbWirelessBatteryService.BuildHidppRequest(useLongPacket: true, deviceIndex: 1, featureIndex: 0x06, functionId: 0x01, swId: 0x0A, p0: 0x10, p1: 0x04);
        Assert.Equal(20, longReq.Length);
        Assert.Equal(0x11, longReq[0]);
        Assert.Equal(0x01, longReq[1]);
        Assert.Equal(0x06, longReq[2]);
        Assert.Equal(0x1A, longReq[3]);
        Assert.Equal(0x10, longReq[4]);
        Assert.Equal(0x04, longReq[5]);

        var shortReq = UsbWirelessBatteryService.BuildHidppRequest(useLongPacket: false, deviceIndex: 0xFF, featureIndex: 0x00, functionId: 0x00, swId: 0x0A, p0: 0x10, p1: 0x00);
        Assert.Equal(7, shortReq.Length);
        Assert.Equal(0x10, shortReq[0]);
        Assert.Equal(0xFF, shortReq[1]);

        Assert.True(UsbWirelessBatteryService.IsRelevantDeviceChangePath(@"\\?\HID#VID_046D&PID_C548#6&1234"));
        Assert.True(UsbWirelessBatteryService.IsRelevantDeviceChangePath(@"\\?\USB#VID_045E&PID_0B12#xusb"));
        Assert.False(UsbWirelessBatteryService.IsRelevantDeviceChangePath(""));
    }

    [Fact]
    public void PortableExport_AutoOpenCheckupFlag_WrittenAndDetected()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_port_auto_{Guid.NewGuid():N}");
        string fakeExe = Path.Combine(tempDir, "src", "MagicTray.exe");
        string usbOn = Path.Combine(tempDir, "usb_on");
        string usbOff = Path.Combine(tempDir, "usb_off");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fakeExe)!);
            File.WriteAllBytes(fakeExe, [0x4D, 0x5A]);
            var backup = new SettingsBackupService.SettingsBackupDto();

            var resOn = PortableExportService.CreatePortableCopy(usbOn, fakeExe, backup, autoOpenCheckupOnStart: true);
            string settingsOn = File.ReadAllText(resOn.ConfigPath);
            string configOnPath = Path.Combine(usbOn, "Data", PortableExportService.PortableConfigFileName);
            Assert.True(File.Exists(configOnPath));
            string configOn = File.ReadAllText(configOnPath);
            Assert.Contains("\"AutoOpenCheckupOnPortableStart\": true", settingsOn);
            Assert.Contains("\"AutoOpenCheckupOnPortableStart\": true", configOn);
            Assert.True(PortableExportService.ShouldAutoOpenCheckupOnPortableStart(configOnPath, isPortableOverride: true));
            Assert.True(PortableExportService.ShouldAutoOpenCheckupOnPortableStart(resOn.ConfigPath, isPortableOverride: true));
            Assert.False(PortableExportService.ShouldAutoOpenCheckupOnPortableStart(configOnPath, isPortableOverride: false));

            var resOff = PortableExportService.CreatePortableCopy(usbOff, fakeExe, backup, autoOpenCheckupOnStart: false);
            Assert.False(File.Exists(Path.Combine(usbOff, "Data", PortableExportService.PortableConfigFileName)));
            Assert.False(PortableExportService.ShouldAutoOpenCheckupOnPortableStart(resOff.ConfigPath, isPortableOverride: true));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    // ---------- v1.7.0 VRAM Stress, VRAM Error Detector, BenchVersion & Leaderboard ----------

    [Fact]
    public void D3d11StressRunner_CalculateSafeVramPlan_RespectsDgpuAndIgpuBounds()
    {
        const ulong mb = 1024UL * 1024UL;
        const ulong gb = 1024UL * mb;

        // dGPU cases (~62.5%, clamped [256, 4096], chunk 64/128, verify 32/64)
        var d8 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 8 * gb, 16 * gb);
        Assert.Equal(4096, d8.TargetTotalMb);
        Assert.Equal(128, d8.ChunkSizeMb);
        Assert.Equal(64, d8.VerifyBufferMb);

        var d6 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 6 * gb, 16 * gb);
        Assert.Equal(3840, d6.TargetTotalMb);
        Assert.Equal(128, d6.ChunkSizeMb);
        Assert.Equal(64, d6.VerifyBufferMb);

        var d4 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 4 * gb, 16 * gb);
        Assert.Equal(2560, d4.TargetTotalMb);
        Assert.Equal(128, d4.ChunkSizeMb);
        Assert.Equal(64, d4.VerifyBufferMb);

        var d512 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 512 * mb, 16 * gb);
        Assert.Equal(320, d512.TargetTotalMb);
        Assert.Equal(64, d512.ChunkSizeMb);
        Assert.Equal(32, d512.VerifyBufferMb);

        var d128 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 128 * mb, 16 * gb);
        Assert.Equal(256, d128.TargetTotalMb);
        Assert.Equal(64, d128.ChunkSizeMb);
        Assert.Equal(32, d128.VerifyBufferMb);

        var d0 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 0, 16 * gb);
        Assert.Equal(256, d0.TargetTotalMb);

        var d24 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Discrete, 24 * gb, 32 * gb);
        Assert.Equal(4096, d24.TargetTotalMb);
        Assert.Equal(128, d24.ChunkSizeMb);
        Assert.Equal(64, d24.VerifyBufferMb);

        // iGPU cases (compact 256..512 MB, <= ~15% free RAM with step-down)
        var i16 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Integrated, 128 * mb, 16 * gb);
        Assert.Equal(512, i16.TargetTotalMb);
        Assert.Equal(64, i16.ChunkSizeMb);
        Assert.Equal(32, i16.VerifyBufferMb);

        var i25 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Integrated, 128 * mb, 2560 * mb);
        Assert.Equal(384, i25.TargetTotalMb);
        Assert.True(i25.TargetTotalMb <= 2560 * 0.15 + 0.1);

        var i2 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Integrated, 128 * mb, 2 * gb);
        Assert.Equal(256, i2.TargetTotalMb);
        Assert.True(i2.TargetTotalMb <= 2048 * 0.15);

        var i1 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Integrated, 128 * mb, 1 * gb);
        Assert.Equal(128, i1.TargetTotalMb);
        Assert.Equal(32, i1.VerifyBufferMb);
        Assert.True(i1.TargetTotalMb <= 1024 * 0.15);

        var i512 = D3d11StressRunner.CalculateSafeVramPlan(GpuStressTarget.Integrated, 128 * mb, 512 * mb);
        Assert.Equal(64, i512.TargetTotalMb);
        Assert.Equal(16, i512.VerifyBufferMb);
        Assert.True(i512.TargetTotalMb <= 512 * 0.15);
    }

    [Fact]
    public void D3d11StressRunner_VramPatternVerification_DetectsBitFlipsDeterministically()
    {
        const uint seed = 0x12345678u;
        uint[] buf = new uint[4096];
        D3d11StressRunner.FillVramPattern(buf, seed);

        Assert.Equal(0, D3d11StressRunner.CountVramPatternErrors(buf, seed));

        buf[17] ^= 0x1u;
        Assert.Equal(1, D3d11StressRunner.CountVramPatternErrors(buf, seed));

        buf[512] ^= 0x80000000u;
        buf[4095] = ~buf[4095];
        Assert.Equal(3, D3d11StressRunner.CountVramPatternErrors(buf, seed));
    }

    [Fact]
    public void LaptopCheckup_VramErrors_PenalizeCoolingScoreAndEmitLocalizedAdvice()
    {
        int scoreOk = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, 70, 68, 72, 2.0, 2.0, 100.0, 95.0, 16, 20, false, false, false, false, false, vramErrorCount: 0);
        int scoreErr = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, 70, 68, 72, 2.0, 2.0, 100.0, 95.0, 16, 20, false, false, false, false, false, vramErrorCount: 2);
        Assert.True(scoreErr < scoreOk);
        Assert.True(scoreErr <= 65);

        ThermalSamplePoint[] samples =
        [
            new(1, false, 58, 35, 3.0, 40, 2600, 2500, 50, 40, 0, 0, GpuTempC: 60, GpuWatts: 90, GpuFps: 50),
            new(5, false, 64, 38, 3.1, 45, 3000, 2900, 58, 41, 0, 0, GpuTempC: 70, GpuWatts: 98, GpuFps: 49),
            new(10, false, 66, 38, 3.1, 45, 3200, 3100, 62, 42, 0, 0, GpuTempC: 72, GpuWatts: 100, GpuFps: 49),
            new(25, true, 52, 12, 1.8, 12, 2200, 2100, 38, 40, 0, 0, GpuTempC: 50, GpuWatts: 12, GpuFps: 0)
        ];

        var resErr = LaptopCheckupService.AnalyzeCoolingSamples(
            samples, ThermalLoadProfile.GpuD3d11, 10, 15, true, true, 80, 80, true, false,
            gpuAdapterName: "Sample RTX", gpuPowerLimitWatts: 105, vramAllocatedMb: 4096, vramErrorCount: 2, gpuTargetIsDiscrete: true);

        Assert.Equal(4096, resErr.VramAllocatedMb);
        Assert.Equal(2, resErr.VramErrorCount);
        Assert.Equal(LaptopCheckupService.CurrentBenchVersion, resErr.BenchVersion);
        Assert.Equal(CoolingVerdict.VramErrorsDetected, resErr.Verdict);
        Assert.Equal(CheckStepOutcome.Warning, LaptopCheckupService.EvaluateThermalOutcome(resErr));
        Assert.True(resErr.CoolingScore <= 65);

        var gpuBase = LaptopCheckupService.CreateBaselineRecordFromResult(resErr with { VramErrorCount = 0, PeakGpuTempC = 80 }, "Sample");
        Assert.False(LaptopCheckupService.IsBetterThanBaseline(gpuBase, resErr, mismatch: null));

        var resOk = resErr with { VramErrorCount = 0, Verdict = CoolingVerdict.Excellent };
        var stateErr = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest()) { ThermalResult = resErr };
        var stateOk = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest()) { ThermalResult = resOk };

        ForAllLanguages(lang =>
        {
            var advice = LaptopCheckupService.BuildThermalAdvice(resErr);
            Assert.NotEmpty(advice);
            string block = LaptopCheckupService.FormatThermalAdviceBlock(advice);
            string verdictText = LaptopCheckupService.FormatCoolingVerdict(resErr);
            Assert.Contains("VRAM", verdictText);
            Assert.Contains("VRAM", block);
            if (lang == AppLanguage.Russian)
                Assert.Contains("Обнаружены ошибки видеопамяти (VRAM) — снизьте разгон памяти GPU или проверьте охлаждение чипов памяти", block);
            else
            {
                Assert.DoesNotMatch("[А-Яа-я]", verdictText);
                Assert.DoesNotMatch("[А-Яа-я]", block);
            }

            string plainErr = LaptopCheckupService.BuildPlainTextReport(stateErr, "Alice", "LAB-PC");
            string htmlErr = LaptopCheckupService.BuildHtmlReport(stateErr, "Alice", "LAB-PC");
            Assert.Contains("4096", plainErr);
            Assert.Contains("4096", htmlErr);
            Assert.Contains("2", plainErr);

            string plainOk = LaptopCheckupService.BuildPlainTextReport(stateOk, "Alice", "LAB-PC");
            string htmlOk = LaptopCheckupService.BuildHtmlReport(stateOk, "Alice", "LAB-PC");
            Assert.Contains("4096", plainOk);
            Assert.Contains(lang == AppLanguage.Chinese ? "校验正常" : "OK", plainOk);
            Assert.Contains("4096", htmlOk);
        });
    }

    [Fact]
    public void LaptopCheckup_BenchVersionCompatibility_HandlesLegacyJsonAndExplainsGpuMethodologyUpdate()
    {
        const string legacySingleJson = """
        {
          "SavedAtUtc": "2026-06-01T12:00:00Z",
          "ModelHint": "Legacy Laptop",
          "LoadDurationSeconds": 120,
          "IdleCpuTempC": 42,
          "PeakCpuTempC": 68,
          "OnAcPower": true,
          "LoadProfile": 2,
          "PeakGpuTempC": 70,
          "GpuScore": 1200,
          "PowerModeLabel": "HUNTER"
        }
        """;

        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_bv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string singlePath = Path.Combine(tempDir, "single.json");
            File.WriteAllText(singlePath, legacySingleJson);
            var loadedSingle = LaptopCheckupService.LoadThermalBaselineStore(singlePath);
            Assert.NotNull(loadedSingle.Gpu);
            Assert.Equal(1, loadedSingle.Gpu!.BenchVersion);
            Assert.Equal(0, loadedSingle.Gpu.VramAllocatedMb);
            Assert.Equal(0, loadedSingle.Gpu.VramErrorCount);

            const string legacyMultiJson = """
            {
              "FormatVersion": 3,
              "Cpu": {
                "SavedAtUtc": "2026-06-01T12:00:00Z",
                "ModelHint": "Legacy Laptop",
                "LoadDurationSeconds": 120,
                "IdleCpuTempC": 42,
                "PeakCpuTempC": 74,
                "OnAcPower": true,
                "LoadProfile": 0,
                "CpuScore": 2000,
                "PowerModeLabel": "HUNTER"
              },
              "Gpu": {
                "SavedAtUtc": "2026-06-01T12:00:00Z",
                "ModelHint": "Legacy Laptop",
                "LoadDurationSeconds": 120,
                "IdleCpuTempC": 42,
                "PeakCpuTempC": 65,
                "OnAcPower": true,
                "LoadProfile": 2,
                "PeakGpuTempC": 70,
                "GpuScore": 1200,
                "PowerModeLabel": "HUNTER"
              }
            }
            """;
            string multiPath = Path.Combine(tempDir, "multi.json");
            File.WriteAllText(multiPath, legacyMultiJson);
            var loadedMulti = LaptopCheckupService.LoadThermalBaselineStore(multiPath);
            Assert.Equal(1, loadedMulti.Cpu!.BenchVersion);
            Assert.Equal(1, loadedMulti.Gpu!.BenchVersion);

            // Future v2 GPU run vs v1 GPU baseline => calm BenchVersionDiffers only
            int nextVer = LaptopCheckupService.CurrentBenchVersion + 1;
            var gpuRunNext = new ThermalLoadTestResult(
                120, 42, 65, 65, null, 3200, 3100, 0.0, true, false, 0, true,
                LoadProfile: ThermalLoadProfile.GpuD3d11, PeakGpuTempC: 72, GpuScore: 1180,
                PowerModeLabel: "HUNTER", VramAllocatedMb: 4096, VramErrorCount: 0,
                BenchVersion: nextVer, GpuTargetIsDiscrete: true,
                GpuRenderWidth: 2560, GpuRenderHeight: 1440);

            var gpuDelta = LaptopCheckupService.EvaluateThermalDelta(loadedMulti.Gpu, gpuRunNext);
            Assert.NotNull(gpuDelta.ConditionMismatch);
            Assert.True(gpuDelta.ConditionMismatch!.BenchVersionDiffers);
            Assert.True(gpuDelta.ConditionMismatch.HasOnlyBenchVersionDiff);
            Assert.Empty(LaptopCheckupService.BuildThermalAdvice(gpuRunNext, gpuDelta));

            ForAllLanguages(lang =>
            {
                string msg = LaptopCheckupService.FormatConditionMismatchWarning(gpuDelta.ConditionMismatch);
                Assert.False(string.IsNullOrWhiteSpace(msg));
                Assert.Contains("v1", msg);
                Assert.Contains($"v{nextVer}", msg);
                Assert.DoesNotContain("⚠", msg);
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", msg);
            });

            // Future v2 CPU-only run vs v1 CPU baseline => BenchVersionDiffers IS true
            var cpuRunNext = gpuRunNext with
            {
                LoadProfile = ThermalLoadProfile.AllCoreCooling,
                PeakCpuTempC = 74,
                CpuScore = 8140,
                CpuSingleScore = 1600,
                CpuMultiScore = 14000,
                VramAllocatedMb = 0
            };
            var cpuDelta = LaptopCheckupService.EvaluateThermalDelta(loadedMulti.Cpu, cpuRunNext);
            Assert.NotNull(cpuDelta.ConditionMismatch);
            Assert.True(cpuDelta.ConditionMismatch!.BenchVersionDiffers);
            Assert.True(cpuDelta.ConditionMismatch.HasOnlyBenchVersionDiff);

            // Same v1 baseline vs current v1 run => NO BenchVersionDiffers
            var currentRun = gpuRunNext with { BenchVersion = LaptopCheckupService.CurrentBenchVersion };
            var sameVerDelta = LaptopCheckupService.EvaluateThermalDelta(loadedMulti.Gpu, currentRun);
            Assert.False(sameVerDelta.ConditionMismatch?.BenchVersionDiffers == true);

            // Different baseline version (e.g. old v7 saved before v1 reset) vs current v1 run => BenchVersionDiffers IS true
            var oldVerBaseline = loadedMulti.Gpu with { BenchVersion = 7, VramAllocatedMb = 4096 };
            var oldToCurDelta = LaptopCheckupService.EvaluateThermalDelta(oldVerBaseline, currentRun);
            Assert.NotNull(oldToCurDelta.ConditionMismatch);
            Assert.True(oldToCurDelta.ConditionMismatch!.BenchVersionDiffers);
            Assert.True(oldToCurDelta.ConditionMismatch.HasOnlyBenchVersionDiff);

            // Save & reload baseline preserves VRAM, 1C/MC & CurrentBenchVersion fields
            string v4Path = Path.Combine(tempDir, "v4.json");
            var v4Rec = LaptopCheckupService.CreateBaselineRecordFromResult(
                cpuRunNext with { BenchVersion = LaptopCheckupService.CurrentBenchVersion, VramAllocatedMb = 4096 },
                "Sample Pro");
            LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.Cpu, v4Rec, v4Path);
            var reloaded = LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, v4Path);
            Assert.NotNull(reloaded);
            Assert.Equal(4096, reloaded!.VramAllocatedMb);
            Assert.Equal(0, reloaded.VramErrorCount);
            Assert.Equal(LaptopCheckupService.CurrentBenchVersion, reloaded.BenchVersion);
            Assert.Equal(1600, reloaded.CpuSingleScore);
            Assert.Equal(14000, reloaded.CpuMultiScore);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LaptopCheckup_LeaderboardSubmission_EligibilitySanitizationAndGpuTypeSeparation()
    {
        // Form factor detection: desktop chassis beats internal UPS battery.
        Assert.True(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: false, [10]));
        Assert.True(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: true, [9]));
        Assert.False(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: true, [3]));
        Assert.False(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: true, [6]));
        Assert.True(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: true, []));
        Assert.False(LaptopCheckupService.IsLaptopFormFactor(hasInternalBattery: false, null));

        var baseSnap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "MagicBook Pro 16 SerialNumber: SN998877 C:\\Users\\AliceSecret\\file",
            CpuName = "Intel Core Ultra 7 155H",
            OsVersion = "Windows 11 24H2 LAB-HOST-99",
            GpuSummary = "Intel Arc + NVIDIA GeForce RTX 4060 Laptop GPU (D3cold — спит)"
        };

        var stdCpu = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            CpuSingleScore = 1600,
            CpuMultiScore = 14000,
            CpuScore = 10900,
            PeakCpuTempC = 79,
            CoolingScore = 88
        };

        // Desktop blocked
        var desktopState = new LaptopCheckupState(baseSnap with { IsLaptop = false }) { ThermalResult = stdCpu };
        var desktopElig = LaptopCheckupService.EvaluateLeaderboardEligibility(desktopState);
        Assert.False(desktopElig.CanSubmit);
        Assert.True(desktopElig.IsDesktopBlocked);

        // Battery clean run is allowed and records powerSource = "Battery" + batteryDropPct / Wh
        var batState = new LaptopCheckupState(baseSnap)
        {
            ThermalResult = stdCpu with
            {
                OnAcPower = false,
                BatteryDropPct = 4.2,
                BatteryDropWh = 2.71,
                ChargerPowerNote = "100W PD"
            }
        };
        Assert.True(LaptopCheckupService.EvaluateLeaderboardEligibility(batState).CanSubmit);
        var batPayload = LaptopCheckupService.BuildLeaderboardPayload(batState, hmacKeyOverride: "unit-test-key");
        Assert.Equal("Battery", batPayload.PowerSource);
        Assert.Equal(4.2, batPayload.BatteryDropPct);
        Assert.Equal(2.71, batPayload.BatteryDropWh);
        Assert.Null(batPayload.ChargerPowerNote);

        // Too short blocked
        var shortState = new LaptopCheckupState(baseSnap) { ThermalResult = stdCpu with { DurationSeconds = 45 } };
        Assert.False(LaptopCheckupService.EvaluateLeaderboardEligibility(shortState).CanSubmit);

        // Standard (120s) & Deep (300s) on AC allowed
        var stdDgpuState = new LaptopCheckupState(baseSnap);
        var stdDgpuRun = stdCpu with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU AA:BB:CC:DD:EE:FF 12345678-1234-1234-1234-123456789abc",
            GpuTargetIsDiscrete = true,
            GpuScore = 1520,
            PeakGpuTempC = 75,
            GpuOcEnabled = true,
            VramAllocatedMb = 4096,
            VramErrorCount = 0
        };
        stdDgpuState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = stdCpu;
        stdDgpuState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = stdDgpuRun;
        stdDgpuState.ThermalResult = stdDgpuRun;
        Assert.True(LaptopCheckupService.EvaluateLeaderboardEligibility(stdDgpuState).CanSubmit);

        var payloadDgpu = LaptopCheckupService.BuildLeaderboardPayload(stdDgpuState, "AliceSecret", "LAB-HOST-99");
        string jsonDgpu = LaptopCheckupService.SerializeLeaderboardJson(payloadDgpu);
        string urlDgpu = LaptopCheckupService.BuildLeaderboardIssueUrl(payloadDgpu);

        Assert.Equal("dGPU", payloadDgpu.GpuType);
        Assert.Equal("Standard", payloadDgpu.Preset);
        Assert.Equal(LaptopCheckupService.CurrentBenchVersion, payloadDgpu.BenchVersion);
        Assert.Equal(1600, payloadDgpu.CpuSingleScore);
        Assert.Equal(14000, payloadDgpu.CpuMultiScore);
        Assert.Equal(4096, payloadDgpu.VramMb);
        Assert.Equal(0, payloadDgpu.VramErrors);
        Assert.True(payloadDgpu.OcEnabled);

        using (var doc = System.Text.Json.JsonDocument.Parse(jsonDgpu))
        {
            string[] requiredKeys =
            [
                "benchVersion", "appVersion", "laptopModel", "systemFamily", "cpu", "gpu", "gpuType", "ramGb",
                "preset", "ocEnabled", "gpuCoreOffsetMhz", "gpuMemOffsetMhz",
                "cpuScore", "cpuSingleScore", "cpuMultiScore",
                "gpuScore", "comboScore", "coolingScore",
                "cpuPeakC", "gpuPeakC", "vramMb", "vramErrors"
            ];
            foreach (string key in requiredKeys)
                Assert.True(doc.RootElement.TryGetProperty(key, out _), $"Missing JSON key: {key}");
        }

        // Strict PII check on JSON & issue URL
        foreach (string leak in new[] { "AliceSecret", "LAB-HOST-99", "SN998877", @"C:\Users\AliceSecret", "AA:BB:CC:DD:EE:FF", "12345678-1234-1234-1234-123456789abc" })
        {
            Assert.DoesNotContain(leak, jsonDgpu, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Uri.EscapeDataString(leak), urlDgpu, StringComparison.OrdinalIgnoreCase);
        }
        Assert.StartsWith("https://github.com/Beskrov/MagicTray/issues/new?template=leaderboard-submission.yml&title=", urlDgpu);

        // Deep preset + iGPU separation
        var deepIgpuState = new LaptopCheckupState(baseSnap)
        {
            ThermalResult = stdCpu with
            {
                DurationSeconds = 300,
                LoadProfile = ThermalLoadProfile.GpuD3d11,
                GpuAdapterName = "Intel(R) Arc(TM) Graphics",
                GpuTargetIsDiscrete = false,
                GpuScore = 640,
                VramAllocatedMb = 512,
                VramErrorCount = 0
            }
        };
        Assert.True(LaptopCheckupService.EvaluateLeaderboardEligibility(deepIgpuState).CanSubmit);
        var payloadIgpu = LaptopCheckupService.BuildLeaderboardPayload(deepIgpuState, "AliceSecret", "LAB-HOST-99");
        Assert.Equal("iGPU", payloadIgpu.GpuType);
        Assert.Equal("Deep", payloadIgpu.Preset);
        Assert.Equal(512, payloadIgpu.VramMb);
    }

    [Fact]
    public void LaptopCheckup_DeterministicCpuKernel_RepeatabilityAndSingleMultiScoreFormula()
    {
        static (float[] Vec, ulong[] Ints) MakeTables()
        {
            var vec = new float[1024];
            var ints = new ulong[512];
            for (int i = 0; i < vec.Length; i++) vec[i] = 1.0f + (i & 63) * 0.015625f;
            for (int i = 0; i < ints.Length; i++) ints[i] = 0xD1B54A32D192ED03UL ^ ((ulong)(i + 1) * 0x9E3779B97F4A7C15UL);
            return (vec, ints);
        }

        var (v1, i1) = MakeTables();
        var (v2, i2) = MakeTables();
        var (v3, i3) = MakeTables();

        ulong c1 = LaptopCheckupService.ExecuteDeterministicCpuBatch(2048, 0x123456789ABCDEF0UL, v1, i1);
        ulong c2 = LaptopCheckupService.ExecuteDeterministicCpuBatch(2048, 0x123456789ABCDEF0UL, v2, i2);
        ulong c3 = LaptopCheckupService.ExecuteDeterministicCpuBatch(2048, 0x0FEDCBA987654321UL, v3, i3);
        Assert.NotEqual(0UL, c1);
        Assert.Equal(c1, c2);
        Assert.NotEqual(c1, c3);

        // Single-Core phase duration rules
        Assert.Equal(12, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.AllCoreCooling, 120));
        Assert.Equal(12, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.Light, 300));
        Assert.Equal(5, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.AllCoreCooling, 20));
        Assert.Equal(0, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.AllCoreCooling, 10));
        Assert.Equal(0, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.GpuD3d11, 120));
        Assert.Equal(0, LaptopCheckupService.ComputeSingleCorePhaseSeconds(ThermalLoadProfile.CpuAndGpu, 120));

        // Weighted geometric mean CPU formula: single^0.25 * multi^0.75
        Assert.Equal(8140, LaptopCheckupService.ComputeCompositeCpuScore(1600, 14000));
        Assert.Equal(1500, LaptopCheckupService.ComputeCompositeCpuScore(1500, 1500));
        Assert.Equal(14000, LaptopCheckupService.ComputeCompositeCpuScore(null, 14000));
        Assert.Equal(1600, LaptopCheckupService.ComputeCompositeCpuScore(1600, null));
        Assert.Null(LaptopCheckupService.ComputeCompositeCpuScore(null, null));

        // AnalyzeCoolingSamples separates 1C and MC cleanly without false throttling drop.
        var samples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 5; s++)
            samples.Add(new ThermalSamplePoint(s, false, 58, 18, 4.2, 12, 1800, 1750, 35, 39, 0, 160.0, IsSingleCore: true));
        for (int s = 6; s <= 15; s++)
            samples.Add(new ThermalSamplePoint(s, false, 78, 62, 3.4, 98, 3400, 3300, 68, 41, 0, 1400.0, IsSingleCore: false));
        for (int s = 16; s <= 20; s++)
            samples.Add(new ThermalSamplePoint(s, true, 60, 12, 1.8, 12, 2200, 2100, 38, 40, 0, 0.0));

        var res = LaptopCheckupService.AnalyzeCoolingSamples(
            samples, ThermalLoadProfile.AllCoreCooling, 15, 5, true, true, 80, 80, true, false,
            cpuBaseClockGhz: 2.50);

        Assert.Equal(LaptopCheckupService.CurrentBenchVersion, res.BenchVersion);
        Assert.Equal(1600, res.CpuSingleScore);
        Assert.Equal(14000, res.CpuMultiScore);
        Assert.Equal(8140, res.CpuScore);
        Assert.Equal(78, res.PeakCpuTempC);
        Assert.True(res.ThroughputDropPercent is null or < 1.0);
    }

    [Fact]
    public void D3d11StressRunner_FixedResolutionAndProceduralTexture_AreDeterministic()
    {
        var (w, h) = D3d11StressRunner.GetFixedRenderResolution();
        Assert.Equal(2560, w);
        Assert.Equal(1440, h);

        byte[] t1 = D3d11StressRunner.BuildProceduralTextureRgba8(64, 64);
        byte[] t2 = D3d11StressRunner.BuildProceduralTextureRgba8(64, 64);
        Assert.Equal(64 * 64 * 4, t1.Length);
        Assert.Equal(t1, t2);
        Assert.True(t1.Distinct().Count() > 32, "Procedural texture should have high-frequency entropy.");
    }

    [Fact]
    public void LaptopCheckup_PerformanceVsCoolingTabs_ScoreIsolationAndSequences()
    {
        var dgpuSeq = LaptopCheckupService.BuildPerformanceBenchmarkSequence(GpuStressTarget.Discrete);
        Assert.Equal(4, dgpuSeq.Count);
        Assert.Equal(ThermalLoadProfile.SingleCore, dgpuSeq[0].Profile);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, dgpuSeq[1].Profile);
        Assert.Equal(ThermalLoadProfile.GpuD3d11, dgpuSeq[2].Profile);
        Assert.Equal(GpuStressTarget.Discrete, dgpuSeq[2].Target);
        Assert.Contains("2560×1440", dgpuSeq[2].LabelEn);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, dgpuSeq[3].Profile);
        Assert.Equal(GpuStressTarget.Discrete, dgpuSeq[3].Target);

        var igpuSeq = LaptopCheckupService.BuildPerformanceBenchmarkSequence(GpuStressTarget.Integrated);
        Assert.Equal(4, igpuSeq.Count);
        Assert.Equal(GpuStressTarget.Integrated, igpuSeq[2].Target);
        Assert.Contains("2560×1440", igpuSeq[2].LabelRu);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, igpuSeq[3].Profile);
        Assert.Equal(GpuStressTarget.Integrated, igpuSeq[3].Target);

        Assert.Equal(4895, LaptopCheckupService.ComputeOverallPerformanceScore(1600, 14000, 1800));
        Assert.Equal(8343, LaptopCheckupService.ComputeComboScore(14000, 1800));
        // #107: Strict Combo requires BOTH CPU and GPU (never masquerade a single standalone test as Combo).
        Assert.Null(LaptopCheckupService.ComputeComboScore(14000, null));
        Assert.Null(LaptopCheckupService.ComputeComboScore(null, 1800));
        Assert.Null(LaptopCheckupService.ComputeComboScore(null, null));

        // Combined CPU+GPU thermal soak must NOT set ComboScore (cooling/PSU diagnostics only).
        ThermalSamplePoint[] soakSamples =
        [
            new(1, false, 65, 50, 3.0, 95, 2800, 2700, 55, 42, 0, 100.0, GpuTempC: 68, GpuWatts: 90, GpuFps: 30),
            new(5, false, 84, 48, 2.7, 98, 3600, 3500, 75, 45, 0, 80.0, GpuTempC: 77, GpuWatts: 85, GpuFps: 25),
            new(20, true, 64, 12, 1.8, 12, 2200, 2100, 38, 42, 0, 0.0, GpuTempC: 54, GpuWatts: 10, GpuFps: 0)
        ];
        var soakRes = LaptopCheckupService.AnalyzeCoolingSamples(
            soakSamples, ThermalLoadProfile.CpuAndGpu, 10, 15, true, true, 80, 80, true, false,
            gpuAdapterName: "RTX 4060 Laptop", gpuPowerLimitWatts: 115, gpuWorkUnitsPerSec: 18000,
            vramAllocatedMb: 4096, vramErrorCount: 0, gpuTargetIsDiscrete: true, gpuRenderWidth: 2560, gpuRenderHeight: 1440);
        Assert.Null(soakRes.ComboScore);
        Assert.NotNull(soakRes.CoolingScore);
        Assert.InRange(soakRes.CoolingScore!.Value, 0, 100);

        // Strict score isolation: adding throttled CpuAndGpu run must not alter clean Performance scores or Leaderboard scores.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR" };
        var state = new LaptopCheckupState(snap);
        var cleanCpu = soakRes with
        {
            LoadProfile = ThermalLoadProfile.AllCoreCooling,
            DurationSeconds = 120,
            CpuSingleScore = 1600,
            CpuMultiScore = 14000,
            CpuScore = 8140,
            GpuScore = null,
            ComboScore = 8140,
            CoolingScore = 89
        };
        var cleanGpu = soakRes with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            CpuSingleScore = null,
            CpuMultiScore = null,
            CpuScore = null,
            GpuScore = 1800,
            ComboScore = 1800,
            CoolingScore = 87
        };
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cleanCpu;
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = cleanGpu;
        state.ThermalResult = cleanGpu;

        var perfBefore = LaptopCheckupService.ComputeCleanPerformanceSummary(state);
        var lbBefore = LaptopCheckupService.BuildLeaderboardPayload(state);
        Assert.Equal(1600, perfBefore.CpuSingleScore);
        Assert.Equal(14000, perfBefore.CpuMultiScore);
        Assert.Equal(8140, perfBefore.CpuScore);
        Assert.Equal(1800, perfBefore.GpuScore);
        Assert.Equal(4895, perfBefore.OverallScore);
        Assert.Equal(4895, lbBefore.ComboScore);

        var throttledSoak = soakRes with
        {
            DurationSeconds = 120,
            CpuSingleScore = 900,
            CpuMultiScore = 7000,
            CpuScore = 5475,
            GpuScore = 950,
            ComboScore = null,
            CoolingScore = 61
        };
        state.ThermalSlotResults[ThermalBaselineSlot.CpuAndGpu] = throttledSoak;
        state.ThermalResult = throttledSoak;

        var perfAfter = LaptopCheckupService.ComputeCleanPerformanceSummary(state);
        var lbAfter = LaptopCheckupService.BuildLeaderboardPayload(state);
        Assert.Equal(perfBefore, perfAfter);
        Assert.Equal(lbBefore.CpuSingleScore, lbAfter.CpuSingleScore);
        Assert.Equal(lbBefore.CpuMultiScore, lbAfter.CpuMultiScore);
        Assert.Equal(lbBefore.CpuScore, lbAfter.CpuScore);
        Assert.Equal(lbBefore.GpuScore, lbAfter.GpuScore);
        Assert.Equal(lbBefore.ComboScore, lbAfter.ComboScore);
        Assert.Equal(88, lbAfter.CoolingScore);
        Assert.Equal("split", lbAfter.CoolingScope);
        Assert.Equal(61, lbAfter.CombinedCoolingScore);
    }

    [Fact]
    public void LaptopCheckup_StressTabsAndLeaderboardStarLink_NoOverflowAcross6DpiAnd3Languages()
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var prevOverride = ThemePalette.DpiScaleOverrideForTest;
                try
                {
                    var configs = new (System.Drawing.Rectangle WorkArea, float Scale)[]
                    {
                        (new System.Drawing.Rectangle(0, 0, 1366, 728), 1.00f),
                        (new System.Drawing.Rectangle(0, 0, 1920, 1032), 1.25f),
                        (new System.Drawing.Rectangle(0, 0, 1920, 1032), 1.50f),
                        (new System.Drawing.Rectangle(0, 0, 2560, 1520), 1.67f),
                        (new System.Drawing.Rectangle(0, 0, 2560, 1520), 1.75f),
                        (new System.Drawing.Rectangle(0, 0, 3840, 2100), 2.00f)
                    };

                    ForAllLanguages(lang =>
                    {
                        foreach (var (wa, scale) in configs)
                        {
                            ThemePalette.DpiScaleOverrideForTest = scale;
                            foreach (var tab in new[] { ThermalTestModeTab.Performance, ThermalTestModeTab.CoolingStability })
                            {
                                using var form = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true, thermalTab: tab);
                                form.Font = new System.Drawing.Font("Segoe UI", 9f * scale, System.Drawing.FontStyle.Regular);
                                _ = form.Handle;
                                ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);
                                var issues = ThemePalette.InspectLayoutOverflow(form);
                                Assert.True(
                                    issues.Count == 0,
                                    $"Step5(tab={tab}) overflow [{lang}] at {scale}x:\n"
                                    + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                            }

                            using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(hmacKeyOverride: "");
                            lbDlg.Font = new System.Drawing.Font("Segoe UI", 9f * scale, System.Drawing.FontStyle.Regular);
                            _ = lbDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(lbDlg, workingAreaOverride: wa);
                            var lbIssues = ThemePalette.InspectLayoutOverflow(lbDlg);
                            Assert.True(
                                lbIssues.Count == 0,
                                $"LeaderboardPreviewDialog overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", lbIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            var chkNames = new[]
                            {
                                "chkLeaderboardTagUndervolt",
                                "chkLeaderboardTagCustomPowerLimits",
                                "chkLeaderboardTagCoolingPad",
                                "chkLeaderboardTagThermalMod"
                            };
                            foreach (string chkName in chkNames)
                            {
                                var chk = EnumerateControls(lbDlg).OfType<System.Windows.Forms.CheckBox>().FirstOrDefault(c => c.Name == chkName);
                                Assert.NotNull(chk);
                                if (lang != AppLanguage.Russian)
                                    Assert.DoesNotMatch("[А-Яа-я]", chk!.Text);
                            }

                            var starLink = EnumerateControls(lbDlg).OfType<System.Windows.Forms.LinkLabel>().FirstOrDefault(l => l.Name == "lnkLeaderboardStar");
                            Assert.NotNull(starLink);
                            Assert.Contains("github.com/Beskrov/MagicTray", starLink!.Text);
                            Assert.Contains("Star", starLink.Text);
                            if (lang != AppLanguage.Russian)
                                Assert.DoesNotMatch("[А-Яа-я]", starLink.Text);
                        }
                    });
                }
                finally
                {
                    ThemePalette.DpiScaleOverrideForTest = prevOverride;
                }
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            throw staError;
    }

    [Fact]
    public void LaptopCheckup_SuspendDuringStressTest_CancelsImmediatelyNeverResumesAndBlocksBaselineAndSubmit()
    {
        using var guard = new ThermalSuspendInterruptGuard(CancellationToken.None, hookSystemEvents: false);
        Assert.False(guard.WasSuspended);
        Assert.False(guard.Token.IsCancellationRequested);

        guard.HandlePowerMode(Microsoft.Win32.PowerModes.Suspend);
        Assert.True(guard.WasSuspended);
        Assert.True(guard.Token.IsCancellationRequested);

        // Wake (Resume) must NEVER clear the aborted latch or allow continuation.
        guard.HandlePowerMode(Microsoft.Win32.PowerModes.Resume);
        Assert.True(guard.WasSuspended);
        Assert.True(guard.Token.IsCancellationRequested);

        ThermalSamplePoint[] samples =
        [
            new(1, false, 60, 42, 3.2, 95, 2800, 2700, 50, 40, 0, 1200.0),
            new(5, false, 88, 55, 3.0, 98, 3600, 3500, 75, 43, 0, 1100.0)
        ];
        var suspendedRes = LaptopCheckupService.AnalyzeCoolingSamples(
            samples, ThermalLoadProfile.AllCoreCooling, 120, 20, true, true, 80, 80,
            completedFullDuration: true, thermalAutoStopped: false, interruptedBySuspend: true);

        Assert.False(suspendedRes.CompletedFullDuration);
        Assert.True(suspendedRes.InterruptedBySuspend);
        Assert.Equal(CoolingVerdict.InterruptedBySuspend, suspendedRes.Verdict);
        Assert.Equal(CheckStepOutcome.Failed, LaptopCheckupService.EvaluateThermalOutcome(suspendedRes));
        Assert.Null(suspendedRes.CoolingScore);
        Assert.Null(suspendedRes.CpuSingleScore);
        Assert.Null(suspendedRes.CpuMultiScore);
        Assert.Null(suspendedRes.CpuScore);
        Assert.Null(suspendedRes.GpuScore);
        Assert.Null(suspendedRes.ComboScore);

        Assert.False(LaptopCheckupService.CanSaveThermalBaseline(suspendedRes));
        var baseline = LaptopCheckupService.CreateBaselineRecordFromResult(
            suspendedRes with { InterruptedBySuspend = false, Verdict = CoolingVerdict.Normal, CompletedFullDuration = true, PeakCpuTempC = 92 }, "Model");
        Assert.False(LaptopCheckupService.IsBetterThanBaseline(baseline, suspendedRes, mismatch: null));

        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_susp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string basePath = Path.Combine(tempDir, "thermal_baseline.json");
            Assert.False(LaptopCheckupService.TrySaveThermalBaselineFromResult(ThermalBaselineSlot.Cpu, suspendedRes, "Model", basePath));
            Assert.False(File.Exists(basePath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // Leaderboard submission MUST be blocked even when an earlier clean run exists in another slot.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR" };
        var state = new LaptopCheckupState(snap);
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuScore = 1500
        };
        state.ThermalResult = suspendedRes;
        var elig = LaptopCheckupService.EvaluateLeaderboardEligibility(state);
        Assert.False(elig.CanSubmit);
        Assert.False(elig.IsDesktopBlocked);
        Assert.False(string.IsNullOrWhiteSpace(elig.Reason));

        ForAllLanguages(lang =>
        {
            string verdict = LaptopCheckupService.FormatCoolingVerdict(suspendedRes);
            var advice = LaptopCheckupService.BuildThermalAdvice(suspendedRes);
            Assert.NotEmpty(advice);
            string adviceText = LaptopCheckupService.FormatThermalAdviceBlock(advice);
            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            Assert.Contains(verdict, plain);
            Assert.Contains(verdict, html);
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", verdict);
                Assert.DoesNotMatch("[А-Яа-я]", adviceText);
            }
        });
    }

    [Fact]
    public void LaptopCheckup_GpuTdrDiagnostics_FormatsExactCodeBlocksBaselineAndSubmit()
    {
        Assert.True(D3d11StressRunner.IsDeviceRemovedHresult(D3d11StressRunner.DxgiErrorDeviceRemoved));
        Assert.True(D3d11StressRunner.IsDeviceRemovedHresult(D3d11StressRunner.DxgiErrorDeviceHung));
        Assert.True(D3d11StressRunner.IsDeviceRemovedHresult(D3d11StressRunner.DxgiErrorDeviceReset));
        Assert.False(D3d11StressRunner.IsDeviceRemovedHresult(0));

        string remText = D3d11StressRunner.FormatTdrReasonCode(D3d11StressRunner.DxgiErrorDeviceRemoved);
        string resetText = D3d11StressRunner.FormatTdrReasonCode(D3d11StressRunner.DxgiErrorDeviceReset);
        Assert.Contains("DXGI_ERROR_DEVICE_REMOVED", remText);
        Assert.Contains("DXGI_ERROR_DEVICE_RESET", resetText);

        ThermalSamplePoint[] samples =
        [
            new(1, false, 60, 35, 3.1, 45, 2800, 2700, 55, 41, 0, 0, GpuTempC: 72, GpuWatts: 105, GpuFps: 30),
            new(6, false, 66, 38, 3.0, 48, 3400, 3300, 72, 42, 0, 0, GpuTempC: 86, GpuWatts: 112, GpuFps: 0)
        ];
        var tdrRes = LaptopCheckupService.AnalyzeCoolingSamples(
            samples, ThermalLoadProfile.GpuD3d11, 120, 20, true, true, 80, 80,
            completedFullDuration: false, thermalAutoStopped: false,
            gpuAdapterName: "RTX 4060 Laptop", gpuDeviceRemovedTdr: true, gpuTdrReason: resetText);

        Assert.Equal(CoolingVerdict.GpuTdrDetected, tdrRes.Verdict);
        Assert.Equal(CheckStepOutcome.Failed, LaptopCheckupService.EvaluateThermalOutcome(tdrRes));
        Assert.Equal(resetText, tdrRes.GpuTdrReason);
        Assert.False(LaptopCheckupService.CanSaveThermalBaseline(tdrRes));

        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_tdr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string basePath = Path.Combine(tempDir, "thermal_baseline.json");
            Assert.False(LaptopCheckupService.TrySaveThermalBaselineFromResult(ThermalBaselineSlot.Gpu, tdrRes, "Model", basePath));
            Assert.False(File.Exists(basePath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        var baseline = LaptopCheckupService.CreateBaselineRecordFromResult(
            tdrRes with { GpuDeviceRemovedTdr = false, Verdict = CoolingVerdict.Normal, CompletedFullDuration = true, PeakGpuTempC = 80 }, "Model");
        Assert.False(LaptopCheckupService.IsBetterThanBaseline(baseline, tdrRes, mismatch: null));

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR" };
        var state = new LaptopCheckupState(snap) { ThermalResult = tdrRes };
        var elig = LaptopCheckupService.EvaluateLeaderboardEligibility(state);
        Assert.False(elig.CanSubmit);
        Assert.Contains("TDR", elig.Reason ?? "");

        ForAllLanguages(lang =>
        {
            string verdict = LaptopCheckupService.FormatCoolingVerdict(tdrRes);
            var advice = LaptopCheckupService.BuildThermalAdvice(tdrRes);
            Assert.NotEmpty(advice);
            string adviceText = LaptopCheckupService.FormatThermalAdviceBlock(advice);
            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");

            Assert.Contains("TDR", verdict);
            Assert.Contains("DXGI_ERROR_DEVICE_RESET", verdict);
            Assert.Contains("DXGI_ERROR_DEVICE_RESET", adviceText);
            Assert.Contains("DXGI_ERROR_DEVICE_RESET", plain);
            Assert.Contains("DXGI_ERROR_DEVICE_RESET", html);
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", verdict);
                Assert.DoesNotMatch("[А-Яа-я]", adviceText);
            }
        });
    }

    [Fact]
    public void DgpuDisableGuard_BlocksWithoutActiveIgpuBeforeStoppingNvidiaService_AndFixesRyzen7435HsDetection()
    {
        // Active integrated display adapter classification
        Assert.True(GpuController.IsActiveIntegratedDisplayAdapter(1, @"PCI\VEN_8086&DEV_7D55", "Intel(R) Arc(TM) Graphics"));
        Assert.True(GpuController.IsActiveIntegratedDisplayAdapter(1, @"PCI\VEN_1002&DEV_15BF", "AMD Radeon(TM) 780M Graphics"));
        Assert.True(GpuController.IsActiveIntegratedDisplayAdapter(1, @"PCI\VEN_5143&DEV_0001", "Qualcomm Adreno GPU"));
        Assert.False(GpuController.IsActiveIntegratedDisplayAdapter(1, @"PCI\VEN_10DE&DEV_28A0", "NVIDIA GeForce RTX 4060 Laptop GPU"));
        Assert.False(GpuController.IsActiveIntegratedDisplayAdapter(1, @"ROOT\BasicDisplay", "Microsoft Basic Display Adapter"));
        Assert.False(GpuController.IsActiveIntegratedDisplayAdapter(1, @"PCI\VEN_1414&DEV_008C", "Microsoft Basic Render Driver"));
        Assert.False(GpuController.IsActiveIntegratedDisplayAdapter(0, @"PCI\VEN_8086&DEV_7D55", "Intel(R) Arc(TM) Graphics"));
        Assert.False(GpuController.IsActiveIntegratedDisplayAdapter(1 | 8, @"PCI\VEN_8086&DEV_7D55", "Intel(R) Arc(TM) Graphics"));

        // Startup reapply guard blocks disable without active iGPU
        Assert.False(GpuController.ShouldReapplyManualDgpuDisableOnStartup(
            manualDgpuDisabled: true,
            hasDiscreteGpu: true,
            dgpuCurrentlyEnabled: true,
            hasMonitorOnNvidia: false,
            hunterActive: false,
            active3DAppsCount: 0,
            hasActiveIntegratedGpu: false));

        // SetDgpuStateDirect(false) MUST return false BEFORE calling SCM stop or HonorWmi when no active iGPU exists.
        var prevIgpu = GpuController.HasActiveIntegratedGpuOverrideForTest;
        var prevMon = GpuController.HasMonitorOnNvidiaOverrideForTest;
        var prevScm = GpuController.ControlNvidiaServiceScmOverrideForTest;
        var prevNotify = GpuController.NotifyCallback;
        var prevUiInvoke = GpuController.UiInvoke;
        try
        {
            GpuController.HasActiveIntegratedGpuOverrideForTest = () => false;
            GpuController.HasMonitorOnNvidiaOverrideForTest = () => false;
            bool scmCalled = false;
            GpuController.ControlNvidiaServiceScmOverrideForTest = (_, _) => scmCalled = true;
            GpuController.UiInvoke = null;

            ForAllLanguages(lang =>
            {
                string? capturedMsg = null;
                GpuController.NotifyCallback = m => capturedMsg = m;
                bool ok = GpuController.SetDgpuStateDirect(false);
                Assert.False(ok);
                Assert.False(scmCalled, "ControlNvidiaServiceScm must NOT be called when active iGPU is missing.");
                Assert.False(string.IsNullOrWhiteSpace(capturedMsg));
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", capturedMsg!);
            });
        }
        finally
        {
            GpuController.HasActiveIntegratedGpuOverrideForTest = prevIgpu;
            GpuController.HasMonitorOnNvidiaOverrideForTest = prevMon;
            GpuController.ControlNvidiaServiceScmOverrideForTest = prevScm;
            GpuController.NotifyCallback = prevNotify;
            GpuController.UiInvoke = prevUiInvoke;
        }

        // CPUs without integrated graphics (e.g. Ryzen 7 7435HS + RTX 4060) MUST report Unknown iGPU vendor.
        Assert.Equal(IntegratedGpuVendor.Unknown, HardwareCapabilities.DetectIgpuVendor(["NVIDIA GeForce RTX 4060 Laptop GPU PCI\\VEN_10DE", "Microsoft Basic Display Adapter"]));
        var ryzen7435NoList = HardwareCapabilities.Classify(new HardwareProbeInput(
            "Gaming Laptop", "BOARD-X", "Vendor", "AMD Ryzen 7 7435HS",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: false, HasGoodixTouchpad: false, HasSpatialAudioApo: false,
            MinRefreshHz: 60, MaxRefreshHz: 144, DiscreteGpuName: "NVIDIA GeForce RTX 4060 Laptop GPU"));
        Assert.Equal(IntegratedGpuVendor.Unknown, ryzen7435NoList.IgpuVendor);

        var ryzen7435WithList = HardwareCapabilities.Classify(new HardwareProbeInput(
            "Gaming Laptop", "BOARD-X", "Vendor", "AMD Ryzen 7 7435HS",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: false, HasGoodixTouchpad: false, HasSpatialAudioApo: false,
            MinRefreshHz: 60, MaxRefreshHz: 144, DiscreteGpuName: "NVIDIA GeForce RTX 4060 Laptop GPU",
            SystemFamily: "ROG Strix",
            DisplayAdapters: ["NVIDIA GeForce RTX 4060 Laptop GPU", "Microsoft Basic Display Adapter"]));
        Assert.Equal(IntegratedGpuVendor.Unknown, ryzen7435WithList.IgpuVendor);
        Assert.Equal("ROG Strix", ryzen7435WithList.SystemFamily);
    }

    [Fact]
    public void D3d11StressRunner_UnifiedWorkloadAndVerifyOverheadExclusion_KeepGpuScoreFair()
    {
        var wDiscrete = D3d11StressRunner.GetUnifiedDispatchWorkload(GpuStressTarget.Discrete);
        var wIntegrated = D3d11StressRunner.GetUnifiedDispatchWorkload(GpuStressTarget.Integrated);
        Assert.Equal(wDiscrete, wIntegrated);
        Assert.Equal(2u, wDiscrete.MemSteps);
        Assert.Equal(2u, wDiscrete.TexSteps);

        Assert.Equal(
            D3d11StressRunner.ComputeDispatchWorkUnits(6u, wDiscrete),
            D3d11StressRunner.ComputeDispatchWorkUnits(6u, wIntegrated));

        // 60s pure compute with 0s verify vs 64.5s wall time with 4.5s VRAM verify readback must yield identical GpuScore.
        double wupsSmallVram = D3d11StressRunner.ComputeEffectiveWorkUnitsPerSec(1_200_000L, totalElapsedSeconds: 60.0, verifyOverheadSeconds: 0.0);
        double wupsLargeVram = D3d11StressRunner.ComputeEffectiveWorkUnitsPerSec(1_200_000L, totalElapsedSeconds: 64.5, verifyOverheadSeconds: 4.5);
        Assert.Equal(wupsSmallVram, wupsLargeVram, precision: 6);
        Assert.Equal(
            LaptopCheckupService.ComputeGpuScore(wupsSmallVram, avgFps: null),
            LaptopCheckupService.ComputeGpuScore(wupsLargeVram, avgFps: null));
    }

    [Fact]
    public void LaptopCheckup_RuntimeAuditWarmupAnomalyAndSystemFamily_DetectTamperingAndSanitizeJson()
    {
        var schemeA = Guid.NewGuid();
        var schemeB = Guid.NewGuid();

        // Transition from GpuOffsetsAvailable=false (first tick) to (true, 0, 0) must NOT trip tamper guard.
        var cleanAudit = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 2, 100, 0, "HUNTER", false, 0, 0),
            new(schemeA, 2, 100, 0, "HUNTER", true, 0, 0),
            new(schemeA, 2, 100, 0, "HUNTER", true, 0, 0)
        ], checkGpuOffsets: true);
        Assert.False(cleanAudit.SettingsChangedDuringTest);
        Assert.False(cleanAudit.DetectedGpuOc);

        // External OC detected via NVAPI (constant +120/+300) => DetectedGpuOc=true, SettingsChangedDuringTest=false.
        var externalOcAudit = LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 2, 100, 0, "HUNTER", true, 120, 300),
            new(schemeA, 2, 100, 0, "HUNTER", true, 120, 300)
        ], checkGpuOffsets: true);
        Assert.True(externalOcAudit.DetectedGpuOc);
        Assert.Equal(120, externalOcAudit.DetectedGpuCoreOffsetMhz);
        Assert.Equal(300, externalOcAudit.DetectedGpuMemOffsetMhz);
        Assert.False(externalOcAudit.SettingsChangedDuringTest);

        // Mid-run power scheme / BIOS / Turbo / GPU offset change => SettingsChangedDuringTest=true.
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 2, 100, 0, "Smart", false, 0, 0),
            new(schemeB, 2, 100, 0, "Smart", false, 0, 0)
        ], checkGpuOffsets: false).SettingsChangedDuringTest);
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 0, 100, 0, "Smart", false, 0, 0),
            new(schemeA, 2, 100, 0, "Smart", false, 0, 0)
        ], checkGpuOffsets: false).SettingsChangedDuringTest);
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 2, 100, 0, "Smart", false, 0, 0),
            new(schemeA, 2, 100, 0, "HUNTER", false, 0, 0)
        ], checkGpuOffsets: false).SettingsChangedDuringTest);
        Assert.True(LaptopCheckupService.EvaluateRuntimeAuditSnapshots(
        [
            new(schemeA, 2, 100, 0, "HUNTER", true, 0, 0),
            new(schemeA, 2, 100, 0, "HUNTER", true, 150, 300)
        ], checkGpuOffsets: true).SettingsChangedDuringTest);

        // Warm-up anomaly detector: +5% is OK, +35% jump after throttled warm-up is flagged for CPU and GPU.
        var steadyCpu = new List<ThermalSamplePoint>();
        for (int i = 1; i <= 6; i++) steadyCpu.Add(new(i, false, 68, 55, 3.2, 98, 3000, 2900, 60, 40, 0, 1000, IsWarmup: true));
        for (int i = 7; i <= 12; i++) steadyCpu.Add(new(i, false, 72, 58, 3.3, 98, 3200, 3100, 64, 41, 0, 1050, IsWarmup: false));
        Assert.False(LaptopCheckupService.DetectWarmupThroughputAnomaly(steadyCpu, ThermalLoadProfile.AllCoreCooling));

        var spikedCpu = new List<ThermalSamplePoint>();
        for (int i = 1; i <= 6; i++) spikedCpu.Add(new(i, false, 55, 25, 2.2, 98, 2200, 2100, 40, 39, 0, 800, IsWarmup: true));
        for (int i = 7; i <= 12; i++) spikedCpu.Add(new(i, false, 78, 70, 3.6, 98, 3400, 3300, 72, 42, 0, 1080, IsWarmup: false));
        Assert.True(LaptopCheckupService.DetectWarmupThroughputAnomaly(spikedCpu, ThermalLoadProfile.AllCoreCooling));

        var spikedGpu = new List<ThermalSamplePoint>();
        for (int i = 1; i <= 6; i++) spikedGpu.Add(new(i, false, 60, 30, 2.8, 40, 2500, 2400, 50, 40, 0, 0, GpuTempC: 62, GpuFps: 20, IsWarmup: true, GpuWorkUnitsPerSec: 10000));
        for (int i = 7; i <= 12; i++) spikedGpu.Add(new(i, false, 68, 35, 3.0, 45, 3300, 3200, 70, 41, 0, 0, GpuTempC: 76, GpuFps: 28, IsWarmup: false, GpuWorkUnitsPerSec: 13600));
        Assert.True(LaptopCheckupService.DetectWarmupThroughputAnomaly(spikedGpu, ThermalLoadProfile.GpuD3d11));

        // Leaderboard blocks submission on SettingsChangedDuringTest / WarmupAnomalyDetected and includes sanitized systemFamily.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            SystemFamily = "MagicBook Pro 16 Serial Number: SN998877"
        };
        var baseGpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuScore = 1800,
            GpuTargetIsDiscrete = true,
            GpuOcEnabled = true,
            GpuCoreOffsetMhz = 120,
            GpuMemOffsetMhz = 300
        };

        var tamperedState = new LaptopCheckupState(snap)
        {
            ThermalResult = baseGpuRun with { SettingsChangedDuringTest = true }
        };
        var warmupBadState = new LaptopCheckupState(snap)
        {
            ThermalResult = baseGpuRun with { WarmupAnomalyDetected = true }
        };
        ForAllLanguages(lang =>
        {
            var e1 = LaptopCheckupService.EvaluateLeaderboardEligibility(tamperedState);
            var e2 = LaptopCheckupService.EvaluateLeaderboardEligibility(warmupBadState);
            Assert.False(e1.CanSubmit);
            Assert.False(e2.CanSubmit);
            Assert.False(string.IsNullOrWhiteSpace(e1.Reason));
            Assert.False(string.IsNullOrWhiteSpace(e2.Reason));
            if (lang != AppLanguage.Russian)
            {
                Assert.DoesNotMatch("[А-Яа-я]", e1.Reason!);
                Assert.DoesNotMatch("[А-Яа-я]", e2.Reason!);
            }
        });
        Assert.False(LaptopCheckupService.CanSaveThermalBaseline(tamperedState.ThermalResult));
        Assert.False(LaptopCheckupService.CanSaveThermalBaseline(warmupBadState.ThermalResult));

        var cleanState = new LaptopCheckupState(snap) { ThermalResult = baseGpuRun };
        var payload = LaptopCheckupService.BuildLeaderboardPayload(cleanState, "AliceSecret", "LAB-HOST-99");
        string json = LaptopCheckupService.SerializeLeaderboardJson(payload);
        Assert.Contains("MagicBook Pro 16", payload.SystemFamily);
        Assert.DoesNotContain("SN998877", json, StringComparison.OrdinalIgnoreCase);
        Assert.True(payload.OcEnabled);
        Assert.Equal(120, payload.GpuCoreOffsetMhz);
        Assert.Equal(300, payload.GpuMemOffsetMhz);
        Assert.Contains("MagicBook Pro 16", LaptopCheckupService.BuildPlainTextReport(cleanState));
        Assert.Contains("MagicBook Pro 16", LaptopCheckupService.BuildHtmlReport(cleanState));
    }

    [Fact]
    public void LaptopCheckup_LeaderboardExtendedPassport_FieldsSanitizationAndNoPsuDeficit()
    {
        // OS version formatting
        Assert.Equal("Windows 11 24H2", LaptopCheckupService.FormatShortOsVersion(26100, "24H2"));
        Assert.Equal("Windows 11 24H2", LaptopCheckupService.FormatShortOsVersion(26100, null));
        Assert.Equal("Windows 10 22H2", LaptopCheckupService.FormatShortOsVersion(19045, null));

        // GPU driver formatting (NVIDIA WDDM -> short consumer version; Intel/AMD kept as-is)
        Assert.Equal("566.14", LaptopCheckupService.FormatGpuDriverVersion("32.0.15.6614", isNvidia: true));
        Assert.Equal("621.40", LaptopCheckupService.FormatGpuDriverVersion("32.0.16.2140", isNvidia: true));
        Assert.Equal("32.0.101.6078", LaptopCheckupService.FormatGpuDriverVersion("32.0.101.6078", isNvidia: false));

        // RAM channels normalization
        Assert.Equal("Single", LaptopCheckupService.NormalizeLeaderboardRamChannels(new RamDetailsSummary(16, 1, 2, "Single Channel", "DDR5", 5600)));
        Assert.Equal("Dual", LaptopCheckupService.NormalizeLeaderboardRamChannels(new RamDetailsSummary(32, 2, 2, "Dual Channel", "LPDDR5X", 7467)));
        Assert.Equal("Quad", LaptopCheckupService.NormalizeLeaderboardRamChannels(new RamDetailsSummary(64, 4, 4, "Quad/Multi Channel", "DDR5", 5200)));
        Assert.Null(LaptopCheckupService.NormalizeLeaderboardRamChannels(new RamDetailsSummary(16, 0, null, "", "DDR5", 5600)));
        Assert.Null(LaptopCheckupService.NormalizeLeaderboardRamChannels(null));

        // Display spec formatting
        Assert.Equal("3072x1920@165Hz", LaptopCheckupService.FormatLeaderboardDisplaySpec("3072×1920 @ 165 Hz, 1920×1080 @ 60 Hz"));
        Assert.Equal("1920x1080", LaptopCheckupService.FormatLeaderboardDisplaySpec("1920×1080"));
        Assert.Null(LaptopCheckupService.FormatLeaderboardDisplaySpec("unknown"));

        // SSD sanitization: skips USB, strips serials/paths/GUIDs, keeps model code + bus type
        var disks = new[]
        {
            new HardwareHealthCheckService.DiskStatus("USB Flash Drive", "OK", false, null, "USB"),
            new HardwareHealthCheckService.DiskStatus(@"WD PC SN740 SDDPNQD-1T00-1036 S/N: ZX99887766 \\.\PhysicalDrive0 12345678-1234-1234-1234-123456789abc C:\Users\AliceSecret\d", "OK", false, "98%", "NVMe")
        };
        string? ssdClean = LaptopCheckupService.BuildLeaderboardSsdModel(disks, "AliceSecret", "LAB-HOST-99");
        Assert.NotNull(ssdClean);
        Assert.Contains("SN740", ssdClean);
        Assert.Contains("NVMe", ssdClean);
        Assert.DoesNotContain("USB", ssdClean);
        Assert.DoesNotContain("ZX99887766", ssdClean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PhysicalDrive", ssdClean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AliceSecret", ssdClean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("12345678-1234-1234-1234-123456789abc", ssdClean, StringComparison.OrdinalIgnoreCase);

        // Full payload serialization + tag allowlist + no psuDeficitW
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "DRA-XX",
            DisplaySummary = "3072×1920 @ 165 Hz",
            RamDetails = new RamDetailsSummary(32, 2, 2, "Dual Channel", "LPDDR5X", 7467),
            HardwareHealth = LaptopCheckupService.CreateSyntheticSnapshotForTest().HardwareHealth with { Disks = disks },
            OsVersion = "Windows 11 24H2",
            IgpuDriverVersion = "32.0.101.6078",
            DgpuDriverVersion = "566.14",
            PowerPlanName = "Balanced",
            BiosModeKey = "HUNTER",
            CpuTurboBoostMode = 2,
            CpuMaxThrottlePercent = 100,
            CpuMaxFreqMhz = 0
        };
        var cpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            CpuSingleScore = 1620,
            CpuMultiScore = 14800,
            CpuScore = 11500,
            SustainedCpuWatts = 74.36,
            InitialCpuTempC = 44,
            PeakCpuTempC = 82,
            PowerPlanName = "Balanced",
            PowerModeLabel = "HUNTER",
            CpuTurboBoostMode = 2,
            CpuMaxThrottlePercent = 100,
            CpuMaxFreqMhz = 0
        };
        var gpuRun = cpuRun with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuTargetIsDiscrete = true,
            GpuDriverVersion = "566.14",
            GpuScore = 1520,
            AvgGpuWatts = 104.24,
            GpuPowerLimitWatts = 115.0,
            InitialGpuTempC = 41,
            PeakGpuTempC = 78
        };
        var state = new LaptopCheckupState(snap) { ThermalResult = gpuRun };
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;

        var payload = LaptopCheckupService.BuildLeaderboardPayload(
            state,
            "AliceSecret",
            "LAB-HOST-99",
            tags: ["thermal_mod", "invalid_free_text", "AliceSecret", "cooling_pad", "thermal_mod"],
            hmacKeyOverride: "unit-test-hmac-key");

        Assert.Equal("LPDDR5X", payload.RamType);
        Assert.Equal(7467, payload.RamMhz);
        Assert.Equal("Dual", payload.RamChannels);
        Assert.Equal("3072x1920@165Hz", payload.DisplaySpec);
        Assert.Equal("Windows 11 24H2", payload.OsVersion);
        Assert.Equal("566.14", payload.GpuDriver);
        Assert.Equal(74.4, payload.CpuAvgW);
        Assert.Equal(104.2, payload.GpuAvgW);
        Assert.Equal(115, payload.VbiosTgpW);
        Assert.Equal(44, payload.InitialCpuC);
        Assert.Equal(41, payload.InitialGpuC);
        Assert.Equal("Balanced", payload.PowerPlan);
        Assert.Equal("HUNTER", payload.BiosMode);
        Assert.Equal("Aggressive", payload.CpuTurboMode);
        Assert.Equal(100, payload.CpuMaxPercent);
        Assert.Equal(0, payload.CpuMaxMhz);
        Assert.NotNull(payload.Tags);
        Assert.Equal<string>(["cooling_pad", "thermal_mod"], payload.Tags!);

        string json = LaptopCheckupService.SerializeLeaderboardJson(payload);
        Assert.DoesNotContain("psuDeficit", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AliceSecret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("LAB-HOST-99", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ZX99887766", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LaptopCheckup_LeaderboardHmacSignature_DeterministicTamperEvidentAndUnsignedFallback()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR" };
        var gpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuTargetIsDiscrete = true,
            GpuScore = 1520,
            PeakGpuTempC = 76
        };
        var state = new LaptopCheckupState(snap) { ThermalResult = gpuRun };
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;

        const string key = "unit-test-secret-hmac-key";
        var p1 = LaptopCheckupService.BuildLeaderboardPayload(state, tags: ["thermal_mod", "undervolt"], hmacKeyOverride: key);
        var p2 = LaptopCheckupService.BuildLeaderboardPayload(state, tags: ["undervolt", "thermal_mod"], hmacKeyOverride: key);

        Assert.NotNull(p1.Sig);
        Assert.Matches("^[0-9a-f]{64}$", p1.Sig!);
        Assert.Equal(p1.Sig, p2.Sig);

        // Changing 1 digit in gpuScore breaks signature.
        var tamperedScore = LaptopCheckupService.SignLeaderboardPayload(p1 with { GpuScore = 1521 }, hmacKeyOverride: key);
        Assert.NotEqual(p1.Sig, tamperedScore.Sig);

        // Changing tags breaks signature.
        var tamperedTag = LaptopCheckupService.WithLeaderboardTags(p1, ["cooling_pad"], hmacKeyOverride: key);
        Assert.NotEqual(p1.Sig, tamperedTag.Sig);

        // Empty key yields unsigned payload (sig == null).
        var unsigned = LaptopCheckupService.BuildLeaderboardPayload(state, hmacKeyOverride: "");
        Assert.Null(unsigned.Sig);
        Assert.Contains("\"sig\": null", LaptopCheckupService.SerializeLeaderboardJson(unsigned));
    }

    [Fact]
    public void LaptopCheckup_LeaderboardIssueUrl_PrefillsCompactJsonAndFallsBackOver4500()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with { IsLaptop = true, SystemVendor = "HONOR" };
        var gpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuTargetIsDiscrete = true,
            GpuScore = 1500
        };
        var state = new LaptopCheckupState(snap) { ThermalResult = gpuRun };
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;
        var payload = LaptopCheckupService.BuildLeaderboardPayload(state, tags: ["undervolt"], hmacKeyOverride: "unit-test-key");

        // Default v1.7.1 behavior: always emit short URL without &payload= to avoid GitHub HTTP 500 login redirect cookie overflow.
        var defaultShort = LaptopCheckupService.BuildLeaderboardIssueUrlResult(payload);
        Assert.False(defaultShort.PayloadPrefilledInUrl);
        Assert.DoesNotContain("&payload=", defaultShort.Url);
        Assert.True(defaultShort.Url.Length <= 260, $"Expected short GitHub URL, got {defaultShort.Url.Length} chars");
        Assert.Contains("template=leaderboard-submission.yml", defaultShort.Url);

        // Explicit prefill mode still works when requested and within limit
        var prefilled = LaptopCheckupService.BuildLeaderboardIssueUrlResult(payload, allowPayloadInUrl: true);
        Assert.True(prefilled.PayloadPrefilledInUrl);
        Assert.True(prefilled.Url.Length <= LaptopCheckupService.MaxLeaderboardIssueUrlLength);
        Assert.Contains("template=leaderboard-submission.yml", prefilled.Url);
        Assert.Contains("&payload=", prefilled.Url);
        string encodedPart = prefilled.Url.Split("&payload=", 2)[1];
        string decoded = Uri.UnescapeDataString(encodedPart);
        using (var doc = System.Text.Json.JsonDocument.Parse(decoded))
        {
            Assert.Equal(LaptopCheckupService.CurrentBenchVersion, doc.RootElement.GetProperty("benchVersion").GetInt32());
            Assert.Equal(1500, doc.RootElement.GetProperty("gpuScore").GetInt32());
            Assert.Equal(payload.Sig, doc.RootElement.GetProperty("sig").GetString());
        }

        // Forced fallback when URL exceeds limit
        var fallback = LaptopCheckupService.BuildLeaderboardIssueUrlResult(payload, maxUrlLength: 100, allowPayloadInUrl: true);
        Assert.False(fallback.PayloadPrefilledInUrl);
        Assert.DoesNotContain("&payload=", fallback.Url);
        Assert.Contains("template=leaderboard-submission.yml", fallback.Url);
        Assert.Equal(prefilled.CompactJson, fallback.CompactJson);
        Assert.Equal(defaultShort.CompactJson, prefilled.CompactJson);
    }

    [Fact]
    public void V171Hotfix_ComboCoolingScoreParity_AndPreRunTuningDetection()
    {
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            SystemModel = "FRI-HXX",
            CpuName = "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics",
            GpuSummary = "AMD Radeon 780M Graphics"
        };

        var cpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.AllCoreCooling,
            DurationSeconds = 120,
            WarmupDurationSeconds = 60,
            OnAcPower = true,
            CompletedFullDuration = true,
            CpuMultiScore = 8827,
            CpuSingleScore = 1162,
            CoolingScore = 72
        };
        var gpuRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            WarmupDurationSeconds = 60,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuScore = 9475,
            GpuAdapterName = "AMD Radeon 780M Graphics",
            GpuTargetIsDiscrete = false,
            CoolingScore = 100
        };

        var state = new LaptopCheckupState(snap) { ThermalResult = gpuRun };
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = cpuRun;
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRun;

        Assert.Equal(74, LaptopCheckupService.ResolveEffectiveCoolingScore(state));
        var payload = LaptopCheckupService.BuildLeaderboardPayload(state);
        Assert.Equal(74, payload.CoolingScore);
        var tab4 = LaptopCheckupService.EvaluateStepTab(4, state);
        Assert.Equal("74/100", tab4.ScoreText);
        string plain = LaptopCheckupService.BuildPlainTextReport(state);
        Assert.Contains("74/100", plain);
        string html = LaptopCheckupService.BuildHtmlReport(state);
        Assert.Contains("74/100", html);

        // Pre-run tuning detection: clean stock vs active limits/Afterburner
        var cleanAudit = new ThermalRuntimeAuditSnapshot(Guid.Empty, 2, 100, 0, "Performance", true, 0, 0, 0, "Balanced");
        Assert.Empty(LaptopCheckupService.DetectPreRunTuningItems(cleanAudit, 0, 0, 0, includeGpu: true));

        var tunedAudit = new ThermalRuntimeAuditSnapshot(Guid.Empty, 0, 85, 3200, "Performance", true, 150, 400, 70, "Balanced");
        var warnings = LaptopCheckupService.DetectPreRunTuningItems(tunedAudit, 0, 0, 2400, includeGpu: true);
        Assert.True(warnings.Count >= 5, $"Expected >=5 tuning warnings, got {warnings.Count}");
        Assert.Contains(warnings, w => w.Contains("Afterburner", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(warnings, w => w.Contains("2400", StringComparison.OrdinalIgnoreCase));

        // 1.6.8 -> 1.7.2 upgrade still shows What's New dialog; 1.7.0/1.7.1 -> 1.7.2 stays quiet
        Assert.True(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: null));
        Assert.True(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: "1.6"));
        Assert.False(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: "1.7"));

        // v1.7.2: Stale HUNTER after reboot heuristic
        Assert.True(BiosPowerModeController.ShouldReassertStaleHunterAfterBoot(true, true, true, true, null, "boot100"));
        Assert.False(BiosPowerModeController.ShouldReassertStaleHunterAfterBoot(true, true, true, true, "boot100", "boot100"));
        Assert.False(BiosPowerModeController.ShouldReassertStaleHunterAfterBoot(true, true, false, true, null, "boot100"));
        Assert.False(BiosPowerModeController.ShouldReassertStaleHunterAfterBoot(true, true, true, false, null, "boot100"));

        // v1.7.3: Built-in panel behind NVIDIA Advanced Optimus / MUX (DisplayPort_External) still resolves as Internal (dGPU)
        var builtInIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            GpuController.ExtractMonitorEdidIdFromPath(@"DISPLAY\TMA2024\4&4b85a40&1&UID8388688_0")!
        };
        Assert.True(GpuController.IsInternalMonitorPathMatch(@"\\?\DISPLAY#TMA2024#5&2c9a123&0&UID256#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", builtInIds));
        Assert.False(GpuController.IsInternalMonitorPathMatch(@"\\?\DISPLAY#DELA1C2#5&2c9a123&0&UID260#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", builtInIds));
        Assert.True(GpuController.IsInternalDisplayTechnology(0x80000000u));
        Assert.True(GpuController.IsInternalDisplayTechnology(11u));
        Assert.True(GpuController.IsInternalDisplayTechnology(13u));
        Assert.False(GpuController.IsInternalDisplayTechnology(10u));

        // v1.7.2: Compatibility diagnostics & clipboard bundle (no PII, clean <details> wrapper)
        string diag = LaptopCheckupService.BuildLeaderboardCompatibilityDiagnostics(state, payload, "AliceSecret", "LAB-HOST-99");
        Assert.Contains("App:", diag);
        Assert.Contains("Platform:", diag);
        Assert.Contains("Missing:", diag);
        Assert.Contains("Errors(session):", diag);
        Assert.DoesNotContain("AliceSecret", diag);
        Assert.DoesNotContain("LAB-HOST-99", diag);
        string bundle = LaptopCheckupService.BuildLeaderboardClipboardBundle(LaptopCheckupService.SerializeLeaderboardJson(payload), diag);
        Assert.Contains("```json", bundle);
        Assert.Contains("<details>", bundle);
        Assert.Contains("```text", bundle);
    }

    [Fact]
    public void LaptopCheckup_LeaderboardPreviewDialog_TagCheckboxesUpdateJsonAndSigLive()
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                static bool GetSelfVisible(System.Windows.Forms.Control c)
                {
                    var m = typeof(System.Windows.Forms.Control).GetMethod(
                        "GetState",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    return m is not null && (bool)m.Invoke(c, [2])!;
                }

                using var signedDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest("unit-test-live-key");
                _ = signedDlg.Handle;
                var txtSigned = EnumerateControls(signedDlg).OfType<System.Windows.Forms.TextBox>().First(t => t.Name == "txtLeaderboardJson");
                var lblSigSigned = EnumerateControls(signedDlg).OfType<System.Windows.Forms.Label>().First(l => l.Name == "lblLeaderboardSigStatus");
                var chkUv = EnumerateControls(signedDlg).OfType<System.Windows.Forms.CheckBox>().First(c => c.Name == "chkLeaderboardTagUndervolt");
                var chkPad = EnumerateControls(signedDlg).OfType<System.Windows.Forms.CheckBox>().First(c => c.Name == "chkLeaderboardTagCoolingPad");
                Assert.False(GetSelfVisible(lblSigSigned));

                string jsonBefore = txtSigned.Text;
                using var docBefore = System.Text.Json.JsonDocument.Parse(jsonBefore);
                string sigBefore = docBefore.RootElement.GetProperty("sig").GetString()!;
                Assert.Matches("^[0-9a-f]{64}$", sigBefore);

                chkUv.Checked = true;
                chkPad.Checked = true;
                using var docAfter = System.Text.Json.JsonDocument.Parse(txtSigned.Text);
                string sigAfter = docAfter.RootElement.GetProperty("sig").GetString()!;
                string[] tags = docAfter.RootElement.GetProperty("tags").EnumerateArray().Select(e => e.GetString()!).ToArray();
                Assert.Equal<string>(["cooling_pad", "undervolt"], tags);
                Assert.NotEqual(sigBefore, sigAfter);

                using var unsignedDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest("");
                _ = unsignedDlg.Handle;
                var lblSigUnsigned = EnumerateControls(unsignedDlg).OfType<System.Windows.Forms.Label>().First(l => l.Name == "lblLeaderboardSigStatus");
                var txtUnsigned = EnumerateControls(unsignedDlg).OfType<System.Windows.Forms.TextBox>().First(t => t.Name == "txtLeaderboardJson");
                Assert.True(GetSelfVisible(lblSigUnsigned));
                using var docUnsigned = System.Text.Json.JsonDocument.Parse(txtUnsigned.Text);
                Assert.Equal(System.Text.Json.JsonValueKind.Null, docUnsigned.RootElement.GetProperty("sig").ValueKind);
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            throw staError;
    }

    [Fact]
    public void LaptopCheckup_HtmlReportSvg_UsesInvariantCultureUnderRuLocale()
    {
        var prevCulture = System.Globalization.CultureInfo.CurrentCulture;
        var prevUiCulture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
            System.Globalization.CultureInfo.CurrentCulture = ru;
            System.Globalization.CultureInfo.CurrentUICulture = ru;

            var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest())
            {
                ThermalResult = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
                {
                    Samples =
                    [
                        new ThermalSamplePoint(0.5, false, 46, 18.3, 2.4, 30, 1800, 1750, 35, 38, -12.4, 45.2, 42, 10.5, 18.2, IsWarmup: true),
                        new ThermalSamplePoint(3.7, false, 67, 52.8, 3.6, 98, 2900, 2850, 62, 42, -32.1, 180.5, 58, 44.3, 62.7, IsWarmup: false),
                        new ThermalSamplePoint(9.3, false, 78, 56.1, 3.5, 99, 3400, 3300, 74, 44, -34.0, 212.4, 69, 55.2, 65.1, IsWarmup: false),
                        new ThermalSamplePoint(15.8, true, 59, 14.2, 1.9, 10, 2100, 2000, 38, 40, -9.5, 0.0, 49, 8.1, 0.0, IsWarmup: false)
                    ]
                }
            };

            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            int svgStart = html.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
            int svgEnd = html.IndexOf("</svg>", StringComparison.OrdinalIgnoreCase);
            Assert.True(svgStart >= 0 && svgEnd > svgStart);
            string svg = html[svgStart..svgEnd];

            Assert.DoesNotMatch(@"\s(x|y|x1|y1|x2|y2|width|height|viewBox)=""[^""]*,[^""]*""", svg);
            Assert.DoesNotMatch(@"points=""[^""]*\d+,\d+,\d+", svg);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prevCulture;
            System.Globalization.CultureInfo.CurrentUICulture = prevUiCulture;
        }
    }

    [Fact]
    public void LaptopCheckup_BluetoothFilter_ExcludesGattAndPicksHardwareController()
    {
        var entries = new (string Name, string? PnpDeviceId)[]
        {
            ("Универсальная служба атрибутов Bluetooth с низким энергопотреблением", @"BTHLEDEVICE\{00001800-0000-1000-8000-00805F9B34FB}\8&123"),
            ("Generic Bluetooth Low Energy GATT Service", @"BTHLEDEVICE\{00001801}\8&456"),
            ("Microsoft Bluetooth Enumerator", @"BTH\MS_BTHBRB\6&123"),
            ("Bluetooth Device (Personal Area Network)", @"BTH\MS_BTHPAN\6&456"),
            ("WH-1000XM5 Hands-Free", @"BTHENUM\DEV_001122334455\7&789"),
            ("Intel(R) Wireless Bluetooth(R)", @"USB\VID_8087&PID_0033\5&123456")
        };

        Assert.Equal("Intel(R) Wireless Bluetooth(R)", LaptopCheckupService.SelectPrimaryBluetoothAdapterName(entries));
        Assert.Null(LaptopCheckupService.SelectPrimaryBluetoothAdapterName(entries.Take(5)));
    }

    [Fact]
    public void D3d11StressRunner_AdaptAluLoops_ScalesUpOnFastGpuAndDownOnSlowGpu()
    {
        Assert.True(D3d11StressRunner.PipelineDepth >= 2);
        // Uniform fixed DefaultAluLoops across modern fast/medium/iGPU dispatch times (5 ms..250 ms) — never traps 20 ms AMD iGPU at 1!
        Assert.Equal(D3d11StressRunner.DefaultAluLoops, D3d11StressRunner.AdaptAluLoops(D3d11StressRunner.DefaultAluLoops, 5.0));
        Assert.Equal(D3d11StressRunner.DefaultAluLoops, D3d11StressRunner.AdaptAluLoops(D3d11StressRunner.DefaultAluLoops, 20.0));
        Assert.Equal(D3d11StressRunner.DefaultAluLoops, D3d11StressRunner.AdaptAluLoops(D3d11StressRunner.DefaultAluLoops, 120.0));
        // Emergency TDR clamp only when dispatch exceeds 300 ms, and recovers upward toward DefaultAluLoops when fast again.
        Assert.True(D3d11StressRunner.AdaptAluLoops(D3d11StressRunner.DefaultAluLoops, 360.0) < D3d11StressRunner.DefaultAluLoops);
        Assert.Equal(1u, D3d11StressRunner.AdaptAluLoops(1u, 450.0));
        Assert.True(D3d11StressRunner.AdaptAluLoops(12u, 40.0) > 12u);
    }

    [Fact]
    public void LaptopCheckup_OpenAtStep5_ChartsCheckboxesAndAdminTile_WorkAcrossLanguages()
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    try
                    {
                        LaptopCheckupWizardForm.IsAdminOverrideForTest = false;
                        using var form = (LaptopCheckupWizardForm)LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true);
                        _ = form.Handle;
                        form.ShowInTaskbar = false;
                        form.Opacity = 0;
                        form.Show();
                        try
                        {
                            Assert.Equal(4, form.CurrentStepIndex);

                            var controls = EnumerateControls(form).ToList();
                            Assert.Contains(controls.OfType<System.Windows.Forms.Button>(), b => b.Text.Contains(lang switch
                            {
                                AppLanguage.Russian => "Бенчмарк CPU / GPU",
                                AppLanguage.Chinese => "CPU / GPU 基准测试",
                                _ => "CPU / GPU Benchmark"
                            }));

                            Assert.Contains(controls, c => c.Name == "pnlModelBaselineCompare");
                            Assert.Contains(controls, c => c.Name == "lblThermalRunConditions");
                            Assert.Contains(controls, c => c.Name == "tblModelBaselineCompare");
                            Assert.Contains(controls, c => c.Name == "btnThermalOpenCpuSettings");
                            Assert.Contains(controls, c => c.Name == "lblThermalLiveSettings");
                            Assert.Contains(controls, c => c.Name == "btnAdminSensorsTile");
                            Assert.DoesNotContain(controls, c => c.Name == "chkThermalUseGpuOc");
                            Assert.DoesNotContain(controls, c => c.Name == "lblThermalGpuNote");

                            var chart = controls.Single(c => c.Name == "thermalChartCanvas");
                            var chartModeProp = chart.GetType().GetProperty("ChartMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                            var isSeriesMethod = chart.GetType().GetMethod("IsSeriesEnabled", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                            Assert.NotNull(chartModeProp);
                            Assert.NotNull(isSeriesMethod);

                            var btnTemps = (System.Windows.Forms.Button)controls.Single(c => c.Name == "btnChartModeTemps");
                            var btnPower = (System.Windows.Forms.Button)controls.Single(c => c.Name == "btnChartModePower");
                            var btnPerf = (System.Windows.Forms.Button)controls.Single(c => c.Name == "btnChartModePerf");
                            var btnCool = (System.Windows.Forms.Button)controls.Single(c => c.Name == "btnChartModeCooling");

                            btnPower.PerformClick();
                            Assert.Equal(LaptopCheckupWizardForm.ThermalChartMode.PowerAndClocks, (LaptopCheckupWizardForm.ThermalChartMode)chartModeProp!.GetValue(chart)!);
                            var chkCpuW = (System.Windows.Forms.CheckBox)EnumerateControls(form).Single(c => c.Name == "chkSeriesCpuWatts");
                            chkCpuW.Checked = false;
                            Assert.False((bool)isSeriesMethod!.Invoke(chart, ["cpu_w"])!);

                            btnPerf.PerformClick();
                            Assert.Equal(LaptopCheckupWizardForm.ThermalChartMode.Performance, (LaptopCheckupWizardForm.ThermalChartMode)chartModeProp.GetValue(chart)!);
                            Assert.Contains(EnumerateControls(form), c => c.Name == "chkSeriesPlateau");

                            btnCool.PerformClick();
                            Assert.Equal(LaptopCheckupWizardForm.ThermalChartMode.Cooling, (LaptopCheckupWizardForm.ThermalChartMode)chartModeProp.GetValue(chart)!);
                            Assert.Contains(EnumerateControls(form), c => c.Name == "chkSeriesFan1");
                            Assert.Contains(EnumerateControls(form), c => c.Name == "chkSeriesFan2");

                            btnTemps.PerformClick();
                            Assert.Equal(LaptopCheckupWizardForm.ThermalChartMode.Temperatures, (LaptopCheckupWizardForm.ThermalChartMode)chartModeProp.GetValue(chart)!);
                        }
                        finally
                        {
                            form.Hide();
                        }

                        LaptopCheckupWizardForm.IsAdminOverrideForTest = true;
                        using var adminForm = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true);
                        _ = adminForm.Handle;
                        var adminControls = EnumerateControls(adminForm).ToList();
                        var fullBadge = adminControls.SingleOrDefault(c => c.Name == "lblAdminSensorsFullAccess");
                        Assert.NotNull(fullBadge);
                        Assert.IsType<System.Windows.Forms.Label>(fullBadge);
                        Assert.DoesNotContain(adminControls, c => c.Name == "btnAdminSensorsTile");
                    }
                    finally
                    {
                        LaptopCheckupWizardForm.IsAdminOverrideForTest = null;
                    }
                });

                using var popup = TrayCommandPopup.CreateForScreenshot(initialTab: 1);
                Assert.Contains(EnumerateControls(popup), c => c.Name == "btnDeckCpuGpuBenchmark");
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            throw staError;
    }

    [Fact]
    public void LaptopCheckup_PowerSourceBatteryDropAndDisplayOutput_IncludedInReportsAndHmac()
    {
        // AC must always yield null battery drop
        Assert.Equal((null, null), LaptopCheckupService.ComputeBatteryRunDrop(true, 90, 88, 50000, 48000, 60000, 45.0, 120));

        // Battery: mWh delta priority
        var mwhDrop = LaptopCheckupService.ComputeBatteryRunDrop(false, 80, 75, 48000, 45300, 60000, 30.0, 120);
        Assert.Equal(4.5, mwhDrop.DropPct);
        Assert.Equal(2.70, mwhDrop.DropWh);

        // Battery: avgDischargeWatts fallback when mWh missing
        var wattDrop = LaptopCheckupService.ComputeBatteryRunDrop(false, null, null, null, null, 60000, 36.0, 200);
        Assert.Equal(2.00, wattDrop.DropWh);
        Assert.Equal(3.3, wattDrop.DropPct);

        // Display output topology formatting
        Assert.Null(GpuController.FormatDisplayOutputTopology([]));
        Assert.Equal("Internal (iGPU)", GpuController.FormatDisplayOutputTopology([new(true, false)]));
        Assert.Equal("Internal (dGPU)", GpuController.FormatDisplayOutputTopology([new(true, true)]));
        Assert.Equal("External (dGPU)", GpuController.FormatDisplayOutputTopology([new(false, true)]));
        Assert.Equal("External (iGPU)", GpuController.FormatDisplayOutputTopology([new(false, false)]));
        Assert.Equal("Internal (iGPU) + External (dGPU)", GpuController.FormatDisplayOutputTopology([new(true, false), new(false, true)]));
        Assert.Equal("Internal (iGPU) + External (iGPU)", GpuController.FormatDisplayOutputTopology([new(true, false), new(false, false)]));
        Assert.Equal("Internal (dGPU) + 2× External (dGPU)", GpuController.FormatDisplayOutputTopology([new(true, true), new(false, true), new(false, true)]));
        Assert.Equal("External (iGPU) + External (dGPU)", GpuController.FormatDisplayOutputTopology([new(false, false), new(false, true)]));
        var prevLangDisp = L.OverrideForTests;
        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            Assert.Contains("Встроенный (iGPU) + Внешний (dGPU)", LaptopCheckupService.FormatDisplayOutputLocalized("Internal (iGPU) + External (dGPU)"));
            Assert.Contains("2× Внешний (dGPU)", LaptopCheckupService.FormatDisplayOutputLocalized("Internal (dGPU) + 2× External (dGPU)"));
        }
        finally
        {
            L.OverrideForTests = prevLangDisp;
        }

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            IsLaptop = true,
            SystemVendor = "HONOR",
            DisplayOutput = "External (dGPU)"
        };
        var acRun = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            OnAcPower = true,
            CompletedFullDuration = true,
            GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
            GpuTargetIsDiscrete = true,
            GpuScore = 1520,
            DisplayOutput = "External (dGPU)",
            ChargerPowerNote = "140W USB-C"
        };
        var acState = new LaptopCheckupState(snap) { ThermalResult = acRun };
        acState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = acRun;

        const string key = "unit-test-power-hmac-key";
        var pAc = LaptopCheckupService.BuildLeaderboardPayload(acState, hmacKeyOverride: key);
        Assert.Equal("AC", pAc.PowerSource);
        Assert.Equal("140W USB-C", pAc.ChargerPowerNote);
        Assert.Null(pAc.BatteryDropPct);
        Assert.Null(pAc.BatteryDropWh);
        Assert.Equal("External (dGPU)", pAc.DisplayOutput);

        // Verify strict alphabetical order of canonical JSON keys
        string canonical = LaptopCheckupService.BuildCanonicalLeaderboardPayload(pAc);
        using (var doc = System.Text.Json.JsonDocument.Parse(canonical))
        {
            var keys = doc.RootElement.EnumerateObject().Select(pr => pr.Name).ToList();
            var sorted = keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            Assert.Equal(sorted, keys);
            Assert.Equal(90, keys.Count);
        }

        // Tampering any of the 5 new fields invalidates HMAC signature
        Assert.NotEqual(pAc.Sig, LaptopCheckupService.SignLeaderboardPayload(pAc with { PowerSource = "Battery" }, key).Sig);
        Assert.NotEqual(pAc.Sig, LaptopCheckupService.SignLeaderboardPayload(pAc with { BatteryDropPct = 3.5 }, key).Sig);
        Assert.NotEqual(pAc.Sig, LaptopCheckupService.SignLeaderboardPayload(pAc with { BatteryDropWh = 2.1 }, key).Sig);
        Assert.NotEqual(pAc.Sig, LaptopCheckupService.SignLeaderboardPayload(pAc with { ChargerPowerNote = "100W" }, key).Sig);
        Assert.NotEqual(pAc.Sig, LaptopCheckupService.SignLeaderboardPayload(pAc with { DisplayOutput = "Internal (iGPU)" }, key).Sig);

        // Reports contain localized display output and battery drop only when on battery
        string txtAc = LaptopCheckupService.BuildPlainTextReport(acState, "Alice", "LAB-PC");
        string htmlAc = LaptopCheckupService.BuildHtmlReport(acState, "Alice", "LAB-PC");
        string expectedExtDisp = LaptopCheckupService.FormatDisplayOutputLocalized("External (dGPU)");
        string expectedIntDisp = LaptopCheckupService.FormatDisplayOutputLocalized("Internal (iGPU)");
        Assert.Contains(expectedExtDisp, txtAc);
        Assert.Contains(expectedExtDisp, htmlAc);
        Assert.Contains("140W USB-C", txtAc);

        var batState = new LaptopCheckupState(snap)
        {
            ThermalResult = acRun with
            {
                OnAcPower = false,
                BatteryDropPct = 5.4,
                BatteryDropWh = 3.24,
                DisplayOutput = "Internal (iGPU)"
            }
        };
        string txtBat = LaptopCheckupService.BuildPlainTextReport(batState, "Alice", "LAB-PC");
        string htmlBat = LaptopCheckupService.BuildHtmlReport(batState, "Alice", "LAB-PC");
        Assert.Contains("5.4%", txtBat);
        Assert.Contains("3.24", txtBat);
        Assert.Contains("5.4%", htmlBat);
        Assert.Contains(expectedIntDisp, htmlBat);
    }

    [Fact]
    public void BluetoothBattery_DetectBrand_MatchesUsbVidAndBluetoothNames()
    {
        // USB VID detection
        Assert.Equal(PeripheralBrand.Logitech, BluetoothBatteryService.DetectBrand("hidpp:046D:C548:s1", "Wireless Receiver"));
        Assert.Equal(PeripheralBrand.Razer, BluetoothBatteryService.DetectBrand("hidbat:1532:0084", "Mouse"));
        Assert.Equal(PeripheralBrand.Sony, BluetoothBatteryService.DetectBrand(@"USB\VID_054C&PID_0CE6\5&123", "Controller"));
        Assert.Equal(PeripheralBrand.Apple, BluetoothBatteryService.DetectBrand(@"BTHLE\DEV_VID&000205AC_PID&01", "Device"));
        Assert.Equal(PeripheralBrand.Samsung, BluetoothBatteryService.DetectBrand(@"USB\VID_04E8&PID_1234", "Audio"));
        Assert.Equal(PeripheralBrand.SteelSeries, BluetoothBatteryService.DetectBrand("hidbat:1038:1836", "Mouse"));
        Assert.Equal(PeripheralBrand.HyperX, BluetoothBatteryService.DetectBrand("hidbat:0951:16D5", "Headset"));
        Assert.Equal(PeripheralBrand.AsusRog, BluetoothBatteryService.DetectBrand("hidbat:0B05:1958", "Mouse"));
        Assert.Equal(PeripheralBrand.Microsoft, BluetoothBatteryService.DetectBrand(@"USB\VID_045E&PID_02FD", "Gamepad"));
        Assert.Equal(PeripheralBrand.Honor, BluetoothBatteryService.DetectBrand(@"USB\VID_12D1&PID_0001", "HONOR Earbuds"));
        Assert.Equal(PeripheralBrand.Huawei, BluetoothBatteryService.DetectBrand(@"USB\VID_12D1&PID_0001", "HUAWEI FreeBuds"));

        // Bluetooth name detection
        Assert.Equal(PeripheralBrand.Apple, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_1", "AirPods Pro"));
        Assert.Equal(PeripheralBrand.Apple, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_2", "Beats Studio Pro"));
        Assert.Equal(PeripheralBrand.Samsung, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_3", "Galaxy Buds2 Pro"));
        Assert.Equal(PeripheralBrand.Sony, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_4", "WH-1000XM5"));
        Assert.Equal(PeripheralBrand.Microsoft, BluetoothBatteryService.DetectBrand("xinput:0", "Xbox Wireless Controller"));
        Assert.Equal(PeripheralBrand.AsusRog, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_5", "ROG Harpe Ace"));
        Assert.Equal(PeripheralBrand.HyperX, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_6", "HyperX Cloud III"));
        Assert.Equal(PeripheralBrand.SteelSeries, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_7", "Arctis Nova Pro"));
        Assert.Equal(PeripheralBrand.Logitech, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_8", "MX Master 3S"));
        Assert.Equal(PeripheralBrand.Razer, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_9", "DeathAdder V3 Pro"));
        Assert.Equal(PeripheralBrand.Honor, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_10", "HONOR Choice Earbuds"));
        Assert.Equal(PeripheralBrand.Huawei, BluetoothBatteryService.DetectBrand("BTHENUM\\DEV_11", "FreeBuds Pro 3"));
        Assert.Equal(PeripheralBrand.Unknown, BluetoothBatteryService.DetectBrand("BTHLE\\DEV_12", "Keychron K3"));

        // Unified single-icon renderer smoke test (dark & light, 100% & 200% DPI, all brands & device kinds)
        foreach (bool dark in new[] { true, false })
        {
            var colors = dark ? ThemePalette.DarkPaletteForTests : ThemePalette.LightPaletteForTests;
            foreach (float scale in new[] { 1.0f, 2.0f })
            {
                int sz = (int)Math.Ceiling(16 * scale);
                using var bmp = new System.Drawing.Bitmap(sz + 4, sz + 4);
                using var g = System.Drawing.Graphics.FromImage(bmp);
                foreach (PeripheralBrand brand in Enum.GetValues<PeripheralBrand>())
                {
                    foreach (BluetoothDeviceKind kind in Enum.GetValues<BluetoothDeviceKind>())
                    {
                        g.Clear(System.Drawing.Color.Transparent);
                        PeripheralBrandBadgePainter.PaintDeviceIcon(
                            g,
                            new System.Drawing.RectangleF(2, 2, sz, sz),
                            kind,
                            brand,
                            batteryPercent: 64,
                            isCharging: false,
                            scale,
                            colors);
                    }
                }
            }
        }
    }

    [Fact]
    public void PeripheralIcons_SingleUnifiedIconPerDevice_RendersDistinctBrandAccentsWithoutDoubleIcon()
    {
        static int CountMatchingPixels(System.Drawing.Bitmap bmp, Func<System.Drawing.Color, bool> predicate)
        {
            int count = 0;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.A > 20 && predicate(px))
                        count++;
                }
            }
            return count;
        }

        static bool DiffersFrom(System.Drawing.Bitmap a, System.Drawing.Bitmap b)
        {
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y))
                        return true;
            return false;
        }

        foreach (bool dark in new[] { true, false })
        {
            var colors = dark ? ThemePalette.DarkPaletteForTests : ThemePalette.LightPaletteForTests;
            foreach (float scale in new[] { 1.0f, 2.0f })
            {
                int sz = (int)Math.Ceiling(16 * scale);
                System.Drawing.Bitmap Render(BluetoothDeviceKind kind, PeripheralBrand brand)
                {
                    var bmp = new System.Drawing.Bitmap(sz + 4, sz + 4);
                    using var g = System.Drawing.Graphics.FromImage(bmp);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(colors.Surface);
                    PeripheralBrandBadgePainter.PaintDeviceIcon(
                        g,
                        new System.Drawing.RectangleF(2, 2, sz, sz),
                        kind,
                        brand,
                        batteryPercent: 75,
                        isCharging: false,
                        scale,
                        colors);
                    return bmp;
                }

                using var unknownMouse = Render(BluetoothDeviceKind.Mouse, PeripheralBrand.Unknown);
                using var logiMouse = Render(BluetoothDeviceKind.Mouse, PeripheralBrand.Logitech);
                using var razerMouse = Render(BluetoothDeviceKind.Mouse, PeripheralBrand.Razer);
                using var appleBuds = Render(BluetoothDeviceKind.Headphones, PeripheralBrand.Apple);
                using var sonyHeadphones = Render(BluetoothDeviceKind.Headphones, PeripheralBrand.Sony);
                using var xboxPad = Render(BluetoothDeviceKind.Gamepad, PeripheralBrand.Microsoft);

                Assert.True(DiffersFrom(unknownMouse, logiMouse));
                Assert.True(DiffersFrom(unknownMouse, razerMouse));
                Assert.True(DiffersFrom(appleBuds, sonyHeadphones));
                Assert.True(CountMatchingPixels(logiMouse, p => p.B > p.R + 25 && p.B > 120) > 4);
                Assert.True(CountMatchingPixels(razerMouse, p => p.G > p.R + 25 && p.G > p.B + 15) > 4);
                Assert.True(CountMatchingPixels(xboxPad, p => p.G > p.R + 15 && p.G > p.B + 15) > 4);
                Assert.True(DiffersFrom(appleBuds, unknownMouse));
            }
        }

        // No double icon slot: branded and unknown devices with identical label/battery have the exact same chip width.
        var logiDev = new BluetoothBatteryDevice("hidpp:046D:C548:s1", "MX Master", 65, BluetoothDeviceKind.Mouse, Brand: PeripheralBrand.Logitech);
        var unknownDev = new BluetoothBatteryDevice("BTHLE\\DEV_1", "MX Master", 65, BluetoothDeviceKind.Mouse, Brand: PeripheralBrand.Unknown);
        foreach (float scale in new[] { 1.0f, 1.5f, 2.0f })
        {
            Assert.Equal(
                TrayHoverCardPopup.MeasureSingleHoverItemWidthForTest(unknownDev, scale),
                TrayHoverCardPopup.MeasureSingleHoverItemWidthForTest(logiDev, scale));
            Assert.Equal(
                TrayCommandPopup.MeasurePeripheralChipWidthForTest(unknownDev, 500, scale),
                TrayCommandPopup.MeasurePeripheralChipWidthForTest(logiDev, 500, scale));
        }
    }

    [Fact]
    public void PeripheralStrip_SortsByLowestBatteryFirst_AndComputesOverflowPlusNWithLowBatteryWarning()
    {
        // Unsorted devices with duplicate percentage (15%) to verify stable ascending order.
        var devices = new BluetoothBatteryDevice[]
        {
            new("d1", "Logi Keyboard", 82, BluetoothDeviceKind.Keyboard, Brand: PeripheralBrand.Logitech),
            new("d2", "Sony Cans", 15, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.Sony),
            new("d3", "Razer Mouse", 95, BluetoothDeviceKind.Mouse, Brand: PeripheralBrand.Razer),
            new("d4", "Xbox Pad", 15, BluetoothDeviceKind.Gamepad, Brand: PeripheralBrand.Microsoft),
            new("d5", "AirPods Pro", 8, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.Apple),
            new("d6", "HyperX Cloud", 44, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.HyperX),
            new("d7", "Keychron K3", 60, BluetoothDeviceKind.Keyboard, Brand: PeripheralBrand.Unknown)
        };

        var sorted = PeripheralBrandBadgePainter.SortDevicesByPriority(devices);
        Assert.Equal(["d5", "d2", "d4", "d6", "d7", "d1", "d3"], sorted.Select(d => d.DeviceInstanceId).ToArray());

        // Fixed item width 50px, sep 10px, overflowGap 6px, badge 24px -> width 210 fits 3 items + badge (50+10+50+10+50+6+24 = 200 <= 210).
        var plan = PeripheralBrandBadgePainter.ComputeHoverStripPlan(
            devices,
            availableWidthPx: 210,
            measureItemWidth: _ => 50,
            separatorWidthPx: 10,
            overflowGapPx: 6,
            measureOverflowBadgeWidth: _ => 24);
        Assert.Equal(3, plan.VisibleDevices.Count);
        Assert.Equal(4, plan.HiddenCount);
        Assert.True(plan.RequiredWidth <= 210);
        Assert.Equal(["d5", "d2", "d4"], plan.VisibleDevices.Select(d => d.DeviceInstanceId).ToArray());
        Assert.False(plan.HasLowBatteryHidden);
        Assert.False(plan.HasCriticalBatteryHidden);

        // When hidden devices still contain <= 20% (not charging), warning must light up.
        var manyLow = new BluetoothBatteryDevice[]
        {
            new("a", "A", 5, BluetoothDeviceKind.Mouse),
            new("b", "B", 11, BluetoothDeviceKind.Keyboard),
            new("c", "C", 14, BluetoothDeviceKind.Headphones),
            new("d", "D", 19, BluetoothDeviceKind.Gamepad),
            new("e", "E", 75, BluetoothDeviceKind.Mouse)
        };
        var lowPlan = PeripheralBrandBadgePainter.ComputeHoverStripPlan(
            manyLow,
            availableWidthPx: 210,
            measureItemWidth: _ => 50,
            separatorWidthPx: 10,
            overflowGapPx: 6,
            measureOverflowBadgeWidth: _ => 24);
        Assert.Equal(3, lowPlan.VisibleDevices.Count);
        Assert.Equal(2, lowPlan.HiddenCount);
        Assert.True(lowPlan.HasLowBatteryHidden);
        Assert.False(lowPlan.HasCriticalBatteryHidden);

        // Critical <= 10% hidden must set both flags.
        var manyCritical = new BluetoothBatteryDevice[]
        {
            new("a", "A", 4, BluetoothDeviceKind.Mouse),
            new("b", "B", 6, BluetoothDeviceKind.Keyboard),
            new("c", "C", 8, BluetoothDeviceKind.Headphones),
            new("d", "D", 9, BluetoothDeviceKind.Gamepad)
        };
        var critPlan = PeripheralBrandBadgePainter.ComputeHoverStripPlan(
            manyCritical,
            availableWidthPx: 210,
            measureItemWidth: _ => 50,
            separatorWidthPx: 10,
            overflowGapPx: 6,
            measureOverflowBadgeWidth: _ => 24);
        Assert.True(critPlan.HasLowBatteryHidden);
        Assert.True(critPlan.HasCriticalBatteryHidden);

        // Smoke test overflow badge drawing across normal / warning / critical and 100% / 200% DPI.
        foreach (float scale in new[] { 1.0f, 2.0f })
        {
            using var font = new System.Drawing.Font("Consolas", 11.5f * scale, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Pixel);
            var sz = PeripheralBrandBadgePainter.MeasureOverflowBadgeSize(5, font, scale);
            using var bmp = new System.Drawing.Bitmap(sz.Width + 4, sz.Height + 4);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            foreach (var (low, crit) in new[] { (false, false), (true, false), (true, true) })
            {
                g.Clear(ThemePalette.DarkPaletteForTests.Surface);
                PeripheralBrandBadgePainter.PaintOverflowBadge(
                    g,
                    new System.Drawing.RectangleF(2, 2, sz.Width, sz.Height),
                    5,
                    low,
                    crit,
                    font,
                    scale,
                    ThemePalette.DarkPaletteForTests);
            }
        }
    }

    private sealed class FakePowerPlanBackend : GpuController.IPowerPlanBackend
    {
        public Guid ActiveScheme { get; set; } = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        public Dictionary<(Guid Sub, Guid Set), uint> AcValues { get; } = [];
        public Dictionary<(Guid Sub, Guid Set), uint> DcValues { get; } = [];
        public List<(bool IsAc, Guid Sub, Guid Set, uint Value)> Writes { get; } = [];
        public int SetActiveSchemeCalls { get; set; }

        public Guid? GetActiveScheme() => ActiveScheme;

        public bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value)
        {
            AcValues[(subGroup, setting)] = value;
            Writes.Add((true, subGroup, setting, value));
            return true;
        }

        public bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value)
        {
            DcValues[(subGroup, setting)] = value;
            Writes.Add((false, subGroup, setting, value));
            return true;
        }

        public uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting)
            => AcValues.TryGetValue((subGroup, setting), out uint v) ? v : null;

        public uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting)
            => DcValues.TryGetValue((subGroup, setting), out uint v) ? v : null;

        public bool SetActiveScheme(Guid scheme)
        {
            SetActiveSchemeCalls++;
            return true;
        }
    }

    [Fact]
    public void GpuController_NonGamingTurboModes_ExplicitlyResetProcFreqMaxAndMax1ToZero_AndNeverClassifyAsGaming()
    {
        var fake = new FakePowerPlanBackend();
        var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
        var prevTurbo = GpuController.TurboBoostMode;
        try
        {
            GpuController.PowerPlanBackendOverrideForTest = fake;

            // Start in GamingCap (3600 MHz cap on both PROCFREQMAX and PROCFREQMAX1).
            GpuController.TurboBoostMode = GpuController.CpuTurboMode.GamingCap;
            GpuController.ApplyTurboBoostPolicy();
            Assert.True(fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] > 0);
            Assert.True(fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] > 0);
            Assert.Equal(GpuController.CpuTurboMode.GamingCap, GpuController.ReadActivePowerPlanTurboBoostMode(onAc: true));

            // Switch to "Maximum (Work)" profile via ApplyTemporaryCpuProfile (Enabled, maxFreqMhz=0).
            int callsBefore = fake.SetActiveSchemeCalls;
            Assert.True(GpuController.ApplyTemporaryCpuProfile(
                GpuController.CpuTurboMode.Enabled, maxFreqMhz: 0, eppPercent: 0, maxThrottlePercent: 100, passiveCooling: false));
            Assert.True(fake.SetActiveSchemeCalls > callsBefore);
            Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
            Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
            Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
            Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
            Assert.Equal(GpuController.CpuTurboMode.Enabled, GpuController.ReadActivePowerPlanTurboBoostMode(onAc: true));

            // Each non-gaming ApplyTurboBoostPolicy() must re-zero both PROCFREQMAX and PROCFREQMAX1 for AC and DC.
            foreach (var (mode, expectedRead) in new[]
            {
                (GpuController.CpuTurboMode.Enabled, GpuController.CpuTurboMode.Enabled),
                (GpuController.CpuTurboMode.Efficient, GpuController.CpuTurboMode.Efficient),
                (GpuController.CpuTurboMode.Disabled, GpuController.CpuTurboMode.Disabled)
            })
            {
                // Seed stale 3600 MHz cap to simulate stuck GamingCap value.
                fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3600;
                fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3000;
                fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3600;
                fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3000;

                int before = fake.SetActiveSchemeCalls;
                GpuController.TurboBoostMode = mode;
                GpuController.ApplyTurboBoostPolicy();

                Assert.True(fake.SetActiveSchemeCalls > before);
                Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
                Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
                Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
                Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
                Assert.Equal(expectedRead, GpuController.ReadActivePowerPlanTurboBoostMode(onAc: true));
                Assert.NotEqual(GpuController.CpuTurboMode.GamingCap, GpuController.ReadActivePowerPlanTurboBoostMode(onAc: true));
            }

            // ClassifyTurboBoostMode must never classify zero/cleared freq limit as GamingCap.
            for (int boostCode = 0; boostCode <= 6; boostCode++)
            {
                Assert.NotEqual(
                    GpuController.CpuTurboMode.GamingCap,
                    GpuController.ClassifyTurboBoostMode(boostCode, procFreqMaxMhz: 0, procFreqMax1Mhz: 0));
            }
            Assert.Equal(
                GpuController.CpuTurboMode.GamingCap,
                GpuController.ClassifyTurboBoostMode(3, procFreqMaxMhz: 0, procFreqMax1Mhz: 3600));
            Assert.Equal(
                GpuController.CpuTurboMode.Efficient,
                GpuController.ClassifyTurboBoostMode(3, procFreqMaxMhz: 0, procFreqMax1Mhz: 0));
        }
        finally
        {
            GpuController.TurboBoostMode = prevTurbo;
            GpuController.PowerPlanBackendOverrideForTest = prevBackend;
            GpuController.ClearSessionOverrides();
        }
    }

    [Fact]
    public void SystemProfileService_RestartInSameBoot_PreservesActiveSlotAndSyncsCpuIgpu_AndRebootResetsBoth()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_prof_sync_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        var fake = new FakePowerPlanBackend();
        var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
        var prevDataDir = SystemProfileService.DataDirOverrideForTest;
        var prevBootFn = SystemProfileService.CurrentBootMinuteUtcOverrideForTest;
        var prevTurbo = GpuController.TurboBoostMode;
        var prevIgpu = GpuController.IgpuPowerMode;
        var prevOverride = L.OverrideForTests;
        long bootMinute = 200_000;

        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            GpuController.PowerPlanBackendOverrideForTest = fake;
            SystemProfileService.DataDirOverrideForTest = tempDir;
            SystemProfileService.CurrentBootMinuteUtcOverrideForTest = () => bootMinute;

            // Seed hardware defaults with an explicit Intel iGPU so the test does not depend on CI VM GPU hardware.
            var synthDefaults = SystemProfileService.CreateHardwareDefaults(
                HardwareCapabilities.Current with { IgpuVendor = IntegratedGpuVendor.Intel });
            File.WriteAllText(
                Path.Combine(tempDir, "system_profiles.json"),
                System.Text.Json.JsonSerializer.Serialize(synthDefaults));

            // Persisted user defaults differ from slot 3 ("Maximum (Work)").
            GpuController.TurboBoostMode = GpuController.CpuTurboMode.GamingCap;
            GpuController.IgpuPowerMode = GpuController.IntegratedGpuPowerMode.Balanced;

            // Simulate stale GamingCap frequency limit still written in OS power scheme.
            fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3600;
            fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3000;
            fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3600;
            fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3000;
            fake.AcValues[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)] = 3;

            var baseline = new SystemProfileService.SessionBaseline
            {
                BootMinuteUtc = bootMinute,
                RefreshRateHz = 0,
                TurboMode = GpuController.CpuTurboMode.GamingCap,
                IgpuMode = GpuController.IntegratedGpuPowerMode.Balanced,
                ActiveSlot = 3
            };
            File.WriteAllText(
                Path.Combine(tempDir, "session_profile_baseline.json"),
                System.Text.Json.JsonSerializer.Serialize(baseline));

            // 1) Simulate app restart in the SAME Windows boot session.
            using (var svc = new SystemProfileService(_ => { }, () => { }))
            {
                Assert.Equal(3, svc.ActiveSlot);
                Assert.Equal(GpuController.CpuTurboMode.Enabled, GpuController.CurrentEffectiveTurboBoostMode);
                Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, GpuController.CurrentEffectiveIgpuPowerMode);

                int callsBefore = fake.SetActiveSchemeCalls;
                svc.SyncStartupPowerState();

                Assert.True(fake.SetActiveSchemeCalls > callsBefore);
                Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
                Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
                Assert.Equal(0u, fake.AcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
                Assert.Equal(0u, fake.DcValues[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
                Assert.Equal(GpuController.CpuTurboMode.Enabled, GpuController.ReadActivePowerPlanTurboBoostMode(onAc: true));
                Assert.Equal(GpuController.CpuTurboMode.Enabled, GpuController.CurrentEffectiveTurboBoostMode);
                Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, GpuController.CurrentEffectiveIgpuPowerMode);
            }

            // 2) Simulate Windows reboot (+10 min boot timestamp) -> baseline & ActiveSlot must both reset cleanly.
            bootMinute += 10;
            using (var svcAfterReboot = new SystemProfileService(_ => { }, () => { }))
            {
                Assert.Equal(-1, svcAfterReboot.ActiveSlot);
                Assert.Null(SystemProfileService.ActiveProfileFullName);
                Assert.False(File.Exists(Path.Combine(tempDir, "session_profile_baseline.json")));
                Assert.Equal(GpuController.TurboBoostMode, GpuController.CurrentEffectiveTurboBoostMode);
                Assert.Equal(GpuController.IgpuPowerMode, GpuController.CurrentEffectiveIgpuPowerMode);
            }
        }
        finally
        {
            L.OverrideForTests = prevOverride;
            GpuController.TurboBoostMode = prevTurbo;
            GpuController.IgpuPowerMode = prevIgpu;
            GpuController.ClearSessionOverrides();
            GpuController.PowerPlanBackendOverrideForTest = prevBackend;
            SystemProfileService.DataDirOverrideForTest = prevDataDir;
            SystemProfileService.CurrentBootMinuteUtcOverrideForTest = prevBootFn;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LaptopCheckup_Step5_CompareTable_IsDoubleBuffered_FullWidth_AndShowsComboCpuGpuRowsByDefault()
    {
        static bool IsDoubleBuffered(System.Windows.Forms.Control ctrl)
        {
            var prop = typeof(System.Windows.Forms.Control).GetProperty(
                "DoubleBuffered",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return prop?.GetValue(ctrl) is true;
        }

        static List<string> ReadMetricColumn(System.Windows.Forms.TableLayoutPanel tbl)
        {
            var rows = new List<string>(tbl.RowCount);
            for (int r = 1; r < tbl.RowCount; r++)
            {
                if (tbl.GetControlFromPosition(0, r) is System.Windows.Forms.Label lbl)
                    rows.Add(lbl.Text);
            }
            return rows;
        }

        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    string peakCpu = L.T("Пик CPU °C", "Peak CPU °C", "CPU 峰值温度");
                    string peakGpu = L.T("Пик GPU °C", "Peak GPU °C", "GPU 峰值温度");
                    string cpuPower = L.T("Мощность CPU", "CPU Power", "CPU 功耗");
                    string gpuPower = L.T("Мощность GPU", "GPU Power", "GPU 功耗");
                    string cpuClock = L.T("Частота CPU", "CPU Clock", "CPU 频率");

                    // 1) Default ComboSequential mode (before any run) -> DoubleBuffered, full width, full CPU+GPU+Combo rows.
                    using var perfForm = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true, runMode: BenchmarkRunMode.ComboSequential, hasDiscreteGpuOverride: true);
                    perfForm.ShowInTaskbar = false;
                    perfForm.Opacity = 0;
                    perfForm.Show();
                    try
                    {
                        var controls = EnumerateControls(perfForm).ToList();
                        var pnl = Assert.IsAssignableFrom<System.Windows.Forms.Panel>(controls.Single(c => c.Name == "pnlModelBaselineCompare"));
                        var tbl = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblModelBaselineCompare"));

                        Assert.True(IsDoubleBuffered(pnl));
                        Assert.True(IsDoubleBuffered(tbl));

                        Assert.Equal(4, tbl.ColumnStyles.Count);
                        Assert.Equal(36f, tbl.ColumnStyles[0].Width);
                        Assert.Equal(21f, tbl.ColumnStyles[1].Width);
                        Assert.Equal(22f, tbl.ColumnStyles[2].Width);
                        Assert.Equal(21f, tbl.ColumnStyles[3].Width);
                        Assert.True(tbl.Width >= pnl.ClientSize.Width - pnl.Padding.Horizontal - 8,
                            $"[{lang}] Expected table width {tbl.Width} to fill panel inner width {pnl.ClientSize.Width - pnl.Padding.Horizontal}");

                        var perfRows = ReadMetricColumn(tbl);
                        Assert.Contains("Combo Score", perfRows);
                        Assert.Contains("CPU Score", perfRows);
                        Assert.Contains("GPU Score", perfRows);
                        Assert.Contains(perfRows, r => r.StartsWith(L.T("Охлаждение", "Cooling", "散热"), StringComparison.Ordinal));
                        Assert.DoesNotContain("CoolingScore", perfRows);
                        Assert.Contains(peakCpu, perfRows);
                        Assert.Contains(peakGpu, perfRows);
                        Assert.Contains(cpuPower, perfRows);
                        Assert.Contains(gpuPower, perfRows);
                        Assert.Contains(cpuClock, perfRows);
                    }
                    finally
                    {
                        perfForm.Close();
                    }

                    // 2) Unified mode ComboBox filters rows cleanly for GPU-only, CPU-only, and Combo modes.
                    using var coolForm = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true, runMode: BenchmarkRunMode.ComboSequential, hasDiscreteGpuOverride: true);
                    coolForm.ShowInTaskbar = false;
                    coolForm.Opacity = 0;
                    coolForm.Show();
                    try
                    {
                        var controls = EnumerateControls(coolForm).ToList();
                        var modeTiles = controls.OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().ToDictionary(t => t.Mode);
                        var tbl = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblModelBaselineCompare"));

                        var defaultRows = ReadMetricColumn(tbl);
                        Assert.Contains("Combo Score", defaultRows);
                        Assert.Contains("CPU Score", defaultRows);
                        Assert.Contains("GPU Score", defaultRows);
                        Assert.Contains(peakGpu, defaultRows);
                        Assert.Contains(gpuPower, defaultRows);

                        // Select DiscreteGpu
                        modeTiles[BenchmarkRunMode.DiscreteGpu].TriggerClickForTest();
                        var gpuRows = ReadMetricColumn(tbl);
                        Assert.Contains("GPU Score", gpuRows);
                        Assert.Contains(peakGpu, gpuRows);
                        Assert.Contains(gpuPower, gpuRows);
                        Assert.DoesNotContain("CPU Score", gpuRows);
                        Assert.DoesNotContain(cpuPower, gpuRows);

                        // Select MultiCore (CPU-only)
                        modeTiles[BenchmarkRunMode.MultiCore].TriggerClickForTest();
                        var cpuRows = ReadMetricColumn(tbl);
                        Assert.Contains("CPU Score", cpuRows);
                        Assert.Contains(peakCpu, cpuRows);
                        Assert.Contains(cpuPower, cpuRows);
                        Assert.DoesNotContain("Combo Score", cpuRows);
                        Assert.DoesNotContain("GPU Score", cpuRows);
                        Assert.DoesNotContain(peakGpu, cpuRows);
                        Assert.DoesNotContain(gpuPower, cpuRows);

                        // Select unified Full Combo (ComboSequential)
                        modeTiles[BenchmarkRunMode.ComboSequential].TriggerClickForTest();
                        var comboRows = ReadMetricColumn(tbl);
                        Assert.Contains("Combo Score", comboRows);
                        Assert.Contains("CPU Score", comboRows);
                        Assert.Contains("GPU Score", comboRows);
                        Assert.Contains(peakGpu, comboRows);
                        Assert.Contains(gpuPower, comboRows);
                    }
                    finally
                    {
                        coolForm.Close();
                    }
                });
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void LaptopCheckup_DirectOpenStep5_PopulatesModelNameBaselineAndDisplayOutputPassively()
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var hw = new HardwareProfile(
                    ModelName: "HONOR MagicBook Pro 16",
                    BoardName: "DRA-XX-PCB",
                    CpuName: "Intel Core Ultra 7 155H",
                    CpuVendor: CpuVendor.Intel,
                    IgpuVendor: IntegratedGpuVendor.Intel,
                    HasDiscreteNvidiaGpu: true,
                    IsHonorDevice: true,
                    HasHonorWmi: true,
                    HasGoodixTouchpad: false,
                    HasSpatialAudioApo: false,
                    HasMagneticCamera: false,
                    MinRefreshHz: 60,
                    MaxRefreshHz: 165,
                    Archetype: HonorArchetype.FlagshipNvidiaDgpu,
                    DiscreteGpuName: "RTX 4060 Laptop",
                    SystemFamily: "DRA-XX");

                var store = new ThermalBaselineStore();
                store.SetSlot(ThermalBaselineSlot.Cpu, new ThermalBaselineRecord(
                    SavedAtUtc: DateTime.UtcNow,
                    ModelHint: "HONOR MagicBook Pro 16",
                    LoadDurationSeconds: 180,
                    IdleCpuTempC: 42,
                    PeakCpuTempC: 84,
                    RamPeakTempC: 48,
                    Fan1MaxRpm: 4200,
                    Fan2MaxRpm: 4100,
                    OnAcPower: true,
                    AvgCpuWatts: 62.0,
                    LoadProfile: ThermalLoadProfile.AllCoreCooling,
                    CpuScore: 950));

                ForAllLanguages(lang =>
                {
                    using var form = LaptopCheckupWizardForm.BuildDirectStep5DialogForTest(
                        hwOverride: hw,
                        displayOutputOverride: "Internal (iGPU)",
                        baselineOverride: store);
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var header = Assert.IsType<System.Windows.Forms.Label>(controls.Single(c => c.Name == "lblModelBaselineHeader"));
                        var conditions = Assert.IsType<System.Windows.Forms.Label>(controls.Single(c => c.Name == "lblThermalRunConditions"));

                        Assert.Contains("HONOR MagicBook Pro 16", header.Text);
                        Assert.DoesNotContain("—  —", header.Text);
                        Assert.DoesNotContain("— —", header.Text);
                        Assert.Contains("CPU ✓", conditions.Text);

                        Assert.Contains(LaptopCheckupService.FormatDisplayOutputLabel("Internal (iGPU)"), conditions.Text);
                        Assert.DoesNotContain(L.T("не определён", "unknown", "未知"), conditions.Text);
                    }
                    finally
                    {
                        form.Close();
                    }
                });
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void LaptopCheckup_SmartOverheatAutoStop_Requires10SustainedSecondsAndResetsOnCooldown()
    {
        int cpu = 0, gpu = 0, bat = 0;

        // Short turbo spikes (< 10s) at >= 105C must NOT abort the test.
        for (int i = 0; i < 3; i++)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 106, 70, 35));
        Assert.Equal(3, cpu);

        // Dropping to 104C resets streak to 0.
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 104, 70, 35));
        Assert.Equal(0, cpu);

        // 9 consecutive seconds >= 105C still running; 10th second stops.
        for (int i = 0; i < 9; i++)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 105, 70, 35));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 105, 70, 35));
        Assert.Equal(10, cpu);

        // dGPU: 9 consecutive seconds >= 92C do not stop, dip to 91C resets, 10 consecutive seconds stop.
        cpu = 0; gpu = 0; bat = 0;
        for (int i = 0; i < 9; i++)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 70, 92, 35));
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 70, 91, 35));
        Assert.Equal(0, gpu);
        for (int i = 0; i < 9; i++)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 70, 94, 35));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 70, 92, 35));

        // Disabled auto-stop resets counters and never triggers.
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpu, ref gpu, ref bat, 105, 98, 60, enabled: false));
        Assert.Equal(0, cpu);
        Assert.Equal(0, gpu);
        Assert.Equal(0, bat);
    }

    [Fact]
    public void LaptopCheckup_MeasurePhaseStats_ComputesMinMedianMaxStrictlyFromMeasurePhaseAndGpuClock()
    {
        var samples = new List<ThermalSamplePoint>
        {
            // Extreme warm-up spike must be completely excluded.
            new(1, false, 103, 95.0, 4.90, 100, 4500, 4400, 95, 50, 0.0, 500.0, GpuTempC: 94, GpuWatts: 120.0, GpuFps: 90, IsWarmup: true, GpuClockMhz: 2600),
            // Measure phase (5 samples with a single 1s outlier spike for CPU/GPU temp & clock).
            new(10, false, 78, 55.0, 3.10, 100, 3600, 3500, 70, 44, 0.0, 200.0, GpuTempC: 72, GpuWatts: 90.0, GpuFps: 100, IsWarmup: false, GpuClockMhz: 1900),
            new(11, false, 79, 56.0, 3.15, 100, 3600, 3500, 70, 44, 0.0, 200.0, GpuTempC: 73, GpuWatts: 92.0, GpuFps: 100, IsWarmup: false, GpuClockMhz: 1950),
            new(12, false, 80, 57.0, 3.20, 100, 3600, 3500, 70, 44, 0.0, 200.0, GpuTempC: 74, GpuWatts: 94.0, GpuFps: 100, IsWarmup: false, GpuClockMhz: 2000),
            new(13, false, 81, 58.0, 3.25, 100, 3600, 3500, 70, 44, 0.0, 200.0, GpuTempC: 75, GpuWatts: 96.0, GpuFps: 100, IsWarmup: false, GpuClockMhz: 2050),
            new(14, false, 99, 85.0, 4.40, 100, 3800, 3700, 80, 45, 0.0, 210.0, GpuTempC: 88, GpuWatts: 115.0, GpuFps: 105, IsWarmup: false, GpuClockMhz: 2400),
            // Cool-down sample must be excluded.
            new(20, true, 48, 12.0, 1.40, 10, 2000, 1900, 30, 40, 0.0, 0.0, GpuTempC: 45, GpuWatts: 10.0, GpuFps: 0, IsWarmup: false, GpuClockMhz: 300)
        };

        var stats = LaptopCheckupService.ComputeMeasurePhaseStats(samples);
        Assert.Equal(new MetricStats<int>(78, 80, 99), stats.CpuTempC);
        Assert.Equal(new MetricStats<double>(3.10, 3.20, 4.40), stats.CpuClockGhz);
        Assert.Equal(new MetricStats<double>(55.0, 57.0, 85.0), stats.CpuPowerWatts);
        Assert.Equal(new MetricStats<int>(72, 74, 88), stats.GpuTempC);
        Assert.Equal(new MetricStats<int>(1900, 2000, 2400), stats.GpuClockMhz);
        Assert.Equal(new MetricStats<double>(90.0, 94.0, 115.0), stats.GpuPowerWatts);

        // Verify iGPU (no GpuClockMhz) yields null cleanly.
        var igpuSamples = samples.Select(s => s with { GpuClockMhz = null }).ToList();
        var igpuStats = LaptopCheckupService.ComputeMeasurePhaseStats(igpuSamples);
        Assert.Null(igpuStats.GpuClockMhz);

        // Verify Step 5 UI contains banner, auto-stop checkbox, 3-column Min/Median/Max telemetry table + GPU clock row, and stretches on maximize.
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true, thermalTab: ThermalTestModeTab.Performance);
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        Assert.Contains(controls, c => c.Name == "pnlBenchmarkStatusBanner");
                        var chk = Assert.IsType<System.Windows.Forms.CheckBox>(controls.Single(c => c.Name == "chkOverheatAutoStop"));
                        Assert.False(chk.Checked);
                        Assert.Contains("105", chk.Text);

                        var tblTel = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblThermalTelemetryStats"));
                        var tblCmp = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblModelBaselineCompare"));
                        Assert.Equal(4, tblTel.ColumnCount);

                        string minHdr = L.T("Мин.", "Min", "最小");
                        string medHdr = L.T("Медиана", "Median", "中位");
                        string maxHdr = L.T("Макс.", "Max", "最大");
                        string gpuClk = L.T("Частота GPU (МГц)", "GPU Clock (MHz)", "GPU 频率 (MHz)");

                        Assert.Equal(minHdr, ((System.Windows.Forms.Label)tblTel.GetControlFromPosition(1, 0)!).Text);
                        Assert.Equal(medHdr, ((System.Windows.Forms.Label)tblTel.GetControlFromPosition(2, 0)!).Text);
                        Assert.Equal(maxHdr, ((System.Windows.Forms.Label)tblTel.GetControlFromPosition(3, 0)!).Text);

                        var telMetrics = Enumerable.Range(1, tblTel.RowCount - 1)
                            .Select(r => ((System.Windows.Forms.Label)tblTel.GetControlFromPosition(0, r)!).Text)
                            .ToList();
                        var cmpMetrics = Enumerable.Range(1, tblCmp.RowCount - 1)
                            .Select(r => ((System.Windows.Forms.Label)tblCmp.GetControlFromPosition(0, r)!).Text)
                            .ToList();
                        Assert.Contains(gpuClk, telMetrics);
                        Assert.Contains(gpuClk, cmpMetrics);

                        form.ClientSize = new System.Drawing.Size(1280, 800);
                        System.Windows.Forms.Application.DoEvents();
                        int maxTableW = form.ClientSize.Width >= 1200 ? 760 : Math.Max(760, form.ClientSize.Width);
                        Assert.InRange(tblCmp.Width, 300, maxTableW);
                        Assert.InRange(tblTel.Width, 300, maxTableW);
                        Assert.Equal(System.Drawing.ContentAlignment.MiddleRight, ((System.Windows.Forms.Label)tblTel.GetControlFromPosition(1, 1)!).TextAlign);
                        Assert.Equal(System.Drawing.ContentAlignment.MiddleRight, ((System.Windows.Forms.Label)tblCmp.GetControlFromPosition(1, 1)!).TextAlign);
                    }
                    finally
                    {
                        form.Close();
                    }
                });
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void LaptopCheckup_OpenBenchmarkCliFlag_AndMinimizableTaskbarWindowProperties()
    {
        Assert.True(Program.ShouldOpenBenchmarkOnStart(["--open-benchmark"]));
        Assert.True(Program.ShouldOpenBenchmarkOnStart(["--restart-after", "1234", "--OPEN-BENCHMARK"]));
        Assert.False(Program.ShouldOpenBenchmarkOnStart([]));
        Assert.False(Program.ShouldOpenBenchmarkOnStart(["--open-mini-monitor"]));
        Assert.False(Program.ShouldOpenBenchmarkOnStart(null));

        string step5Args = LaptopCheckupWizardForm.BuildRestartElevatedArgsForStep(4321, 4);
        Assert.Contains("--restart-after 4321", step5Args);
        Assert.Contains("--open-benchmark", step5Args);
        string step0Args = LaptopCheckupWizardForm.BuildRestartElevatedArgsForStep(4321, 0);
        Assert.DoesNotContain("--open-benchmark", step0Args);

        ForAllLanguages(lang =>
        {
            string running = LaptopCheckupWizardForm.FormatBenchmarkBannerStatus(
                isRunning: true, stageIndex: 1, stageCount: 3, stageLabel: "GPU",
                phase: ThermalTestPhase.Measure, remainingSeconds: 74, warmupCompleted: true, lastResult: null);
            Assert.Contains("2/3", running);
            Assert.Contains("GPU", running);
            Assert.Contains("01:14", running);

            string idle = LaptopCheckupWizardForm.FormatBenchmarkBannerStatus(
                isRunning: false, stageIndex: 0, stageCount: 0, stageLabel: "",
                phase: null, remainingSeconds: 0, warmupCompleted: false, lastResult: null);
            Assert.False(string.IsNullOrWhiteSpace(idle));
        });

        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: false);
                Assert.True(form.MinimizeBox);
                Assert.True(form.MaximizeBox);
                Assert.True(form.ShowInTaskbar);
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void CustomHotkeyManager_NewBenchmarkAndProfileCycleActions_LocalizedCuratedAndSlotOrderCorrect()
    {
        string[] required = ["profile_next", "profile_prev", "open_benchmark", "laptop_checkup"];
        ForAllLanguages(lang =>
        {
            var actions = CustomHotkeyManager.BuildLocalizedActions();
            var byId = actions.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
            var pickerIds = CustomHotkeyManager.GetHotkeyPickerActions(DeckLayoutSettings.DeckSupportSnapshot.AllSupported)
                .Select(a => a.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (string id in required)
            {
                Assert.True(byId.TryGetValue(id, out var def), $"[{lang}] Missing action {id}");
                Assert.False(string.IsNullOrWhiteSpace(def!.Label), $"[{lang}] Blank label for {id}");
                Assert.Contains(id, CustomHotkeyManager.CuratedHotkeyActionIds);
                Assert.Contains(id, pickerIds);
            }
        });

        // Slot stepping helper: forward/backward wrap-around, disabled slot skip, start from -1, empty list.
        Assert.Null(MagicTrayContext.ResolveAdjacentProfileSlot([], 0, +1));
        Assert.Equal(2, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 0, +1));
        Assert.Equal(0, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 4, +1));
        Assert.Equal(4, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 0, -1));
        Assert.Equal(2, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 4, -1));
        Assert.Equal(0, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], -1, +1));
        Assert.Equal(4, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], -1, -1));
        Assert.Equal(4, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 3, +1));
        Assert.Equal(2, MagicTrayContext.ResolveAdjacentProfileSlot([0, 2, 4], 3, -1));
    }

    [Fact]
    public void LaptopCheckup_OverheatAutoStop_IsDisabledByDefault_AndCoolDownRecordsDgpuTempOnlyForDgpuRuns()
    {
        Assert.False(LaptopCheckupService.DefaultOverheatAutoStopEnabled);

        var baseCool = new ThermalSamplePoint(30, true, 52, 14.0, 1.8, 12, 2400, 2300, 40, 40, 0.0, 0.0);
        var dgpuCool = LaptopCheckupService.BuildCoolDownSample(baseCool, trackDgpu: true, dgpuTempC: 61, dgpuWatts: 18.5, dgpuClockMhz: 750);
        Assert.Equal(61, dgpuCool.GpuTempC);
        Assert.Equal(18.5, dgpuCool.GpuWatts);
        Assert.Equal(750, dgpuCool.GpuClockMhz);

        // CPU-only / iGPU cooldown never attaches stale or probed dGPU telemetry.
        var cpuCool = LaptopCheckupService.BuildCoolDownSample(baseCool, trackDgpu: false, dgpuTempC: 61, dgpuWatts: 18.5, dgpuClockMhz: 750);
        Assert.Null(cpuCool.GpuTempC);
        Assert.Null(cpuCool.GpuWatts);
        Assert.Null(cpuCool.GpuClockMhz);
    }

    [Fact]
    public void LaptopCheckup_Step5_TablesRenderVisibleContrastingCellsAcrossSizes()
    {
        static void AssertTableCellsVisible(System.Windows.Forms.TableLayoutPanel tbl, string label)
        {
            Assert.True(tbl.RowCount >= 2, $"{label}: expected >= 2 rows, got {tbl.RowCount}");
            for (int r = 0; r < tbl.RowCount; r++)
            {
                for (int c = 0; c < tbl.ColumnCount; c++)
                {
                    var lbl = Assert.IsType<System.Windows.Forms.Label>(tbl.GetControlFromPosition(c, r));
                    Assert.True(lbl.Visible, $"{label}[{r},{c}] not visible");
                    Assert.False(string.IsNullOrWhiteSpace(lbl.Text), $"{label}[{r},{c}] empty text");
                    Assert.NotEqual(lbl.BackColor, lbl.ForeColor);
                    Assert.NotEqual(tbl.BackColor, lbl.ForeColor);
                    Assert.True(lbl.Width > 20, $"{label}[{r},{c}] width={lbl.Width}");
                    Assert.True(lbl.Height >= 14, $"{label}[{r},{c}] height={lbl.Height}");
                }
            }

            using var bmp = new System.Drawing.Bitmap(Math.Max(1, tbl.Width), Math.Max(1, tbl.Height));
            tbl.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            var bg = tbl.BackColor;
            int nonBgPixels = 0;
            for (int y = 0; y < bmp.Height; y += 2)
            {
                for (int x = 0; x < bmp.Width; x += 2)
                {
                    var px = bmp.GetPixel(x, y);
                    if (Math.Abs(px.R - bg.R) + Math.Abs(px.G - bg.G) + Math.Abs(px.B - bg.B) > 25)
                        nonBgPixels++;
                }
            }
            Assert.True(nonBgPixels > 50, $"{label}: expected visible painted text pixels, got {nonBgPixels}");
        }

        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true, runMode: BenchmarkRunMode.ComboSequential, hasDiscreteGpuOverride: true);
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var tblTel = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblThermalTelemetryStats"));
                        var tblCmp = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(controls.Single(c => c.Name == "tblModelBaselineCompare"));

                        foreach (var sz in new System.Drawing.Size[] { new(820, 680), new(1280, 800), new(1920, 1080) })
                        {
                            form.ClientSize = sz;
                            System.Windows.Forms.Application.DoEvents();
                            AssertTableCellsVisible(tblTel, $"[{lang} {sz.Width}x{sz.Height}] tblTelemetry");
                            AssertTableCellsVisible(tblCmp, $"[{lang} {sz.Width}x{sz.Height}] tblCompare");
                        }
                    }
                    finally
                    {
                        form.Close();
                    }
                });
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void LaptopCheckup_UnifiedSixModes_CoolingScoreRules_ClickableBadge_AndSaveBaseline()
    {
        var withDgpu = LaptopCheckupService.GetAvailableBenchmarkModes(hasDiscreteNvidiaGpu: true);
        Assert.Equal(5, withDgpu.Count);
        Assert.Contains(withDgpu, m => m.Mode == BenchmarkRunMode.DiscreteGpu);
        Assert.Equal(BenchmarkRunMode.ComboSequential, withDgpu[0].Mode);

        var noDgpu = LaptopCheckupService.GetAvailableBenchmarkModes(hasDiscreteNvidiaGpu: false);
        Assert.Equal(4, noDgpu.Count);
        Assert.DoesNotContain(noDgpu, m => m.Mode == BenchmarkRunMode.DiscreteGpu);
        Assert.Equal(BenchmarkRunMode.ComboSequential, noDgpu[0].Mode);

        var cpuSamples = Enumerable.Range(1, 10)
            .Select(i => new ThermalSamplePoint(i, false, 70 + i % 5, 45.0, 3.3, 100, 3200, 3100, 58, 42, 0.0, 220.0, IsSingleCore: true))
            .ToList();
        var singleRes = LaptopCheckupService.AnalyzeCoolingSamples(cpuSamples, ThermalLoadProfile.SingleCore, 10, 0, true, true, 90, 90, true, false);
        Assert.Null(singleRes.CoolingScore);

        var multiRes = LaptopCheckupService.AnalyzeCoolingSamples(
            cpuSamples.Select(s => s with { IsSingleCore = false }).ToList(),
            ThermalLoadProfile.AllCoreCooling, 10, 0, true, true, 90, 90, true, false);
        Assert.NotNull(multiRes.CoolingScore);

        var details = LaptopCheckupService.BuildCoolingDetailsReport(multiRes);
        Assert.NotEmpty(details.Metrics);
        Assert.NotEmpty(details.Penalties);

        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    using var detailsDlg = LaptopCheckupWizardForm.BuildCoolingDetailsDialogForTest(multiRes);
                    _ = detailsDlg.Handle;
                    var overflow = ThemePalette.InspectLayoutOverflow(detailsDlg);
                    Assert.True(overflow.Count == 0, $"[{lang}] CoolingDetailsDialog overflow: " + string.Join("; ", overflow.Select(o => $"{o.ControlPath}:{o.Reason}")));

                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true, runMode: BenchmarkRunMode.ComboSequential, hasDiscreteGpuOverride: true);
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var badge = Assert.IsType<System.Windows.Forms.Label>(controls.Single(c => c.Name == "lblThermalCoolingScore"));
                        Assert.True(badge.Visible);
                        Assert.Equal(System.Windows.Forms.Cursors.Hand, badge.Cursor);
                        Assert.Contains("/100", badge.Text);

                        var btnSave = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnThermalSaveBaseline"));
                        Assert.True(btnSave.Visible);
                        Assert.True(btnSave.Enabled);
                    }
                    finally
                    {
                        form.Close();
                    }

                    using var igpuOnlyForm = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: false, runMode: BenchmarkRunMode.ComboSequential, hasDiscreteGpuOverride: false);
                    var tiles = EnumerateControls(igpuOnlyForm).OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().ToList();
                    Assert.Equal(4, tiles.Count);
                    Assert.DoesNotContain(tiles, t => t.Mode == BenchmarkRunMode.DiscreteGpu);
                });
            }
            catch (Exception ex)
            {
                staError = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void TrayMenuVisibility_OpenBenchmark_RegisteredHiddenAndInQuickHeader_AndLazyExtraResolvesOnDemand()
    {
        var defaults = TrayMenuVisibility.ParseLayout(null);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["open_benchmark"]);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["open_leaderboard"]);
        Assert.Contains(TrayMenuVisibility.Sections, s => s.Id == "open_benchmark");
        Assert.Contains(TrayMenuVisibility.Sections, s => s.Id == "open_leaderboard");
        Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => o.Id == "open_benchmark");
        Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => o.Id == "open_leaderboard");

        // Lazy ChildrenFactory must NOT be evaluated during FlattenEntriesToTwoLevels.
        int calls = 0;
        var raw = new List<CapturedTrayMenuEntry>
        {
            new("More", true, false, false, null, null, null, TrayMenuEntryRole.MoreSettingsSubMenu,
                ChildrenFactory: () =>
                {
                    calls++;
                    return [new CapturedTrayMenuEntry("Inner", true, false, false, null, null, null)];
                })
        };
        var flattened = StyledTrayMenuPopup.FlattenEntriesToTwoLevels(raw);
        Assert.Equal(0, calls);
        Assert.True(flattened[0].HasChildren);
        var resolved = flattened[0].ResolveChildren();
        Assert.Equal(1, calls);
        Assert.NotNull(resolved);
        Assert.Single(resolved!);
        // Cached on subsequent calls
        _ = flattened[0].ResolveChildren();
        Assert.Equal(1, calls);
    }

    // ---------- Pass A: Core reliability, SafeMode, MeetingMode, AudioWatcher, ColorTone, Clamshell ----------

    [Fact]
    public async Task PassA_ThreadExecutionStateCoordinator_CombinesHoldsAndMarshalsToOwnerThread()
    {
        int expectedOwnerThreadId = 0;
        var applied = new List<uint>();
        var callThreadIds = new List<int>();
        var marshaledActions = new System.Collections.Concurrent.ConcurrentQueue<Action>();

        var coord = new ThreadExecutionStateCoordinator(
            marshalToOwnerThread: act => marshaledActions.Enqueue(act),
            applyNative: flags =>
            {
                callThreadIds.Add(Environment.CurrentManagedThreadId);
                applied.Add(flags);
            });

        void DrainOwnerQueue()
        {
            expectedOwnerThreadId = Environment.CurrentManagedThreadId;
            while (marshaledActions.TryDequeue(out var act))
                act();
        }

        using var keepAwake = new KeepAwakeService(
            getKeepDisplayOn: () => true,
            getAllowDisplayOffWhileLocked: () => false,
            executionCoordinator: coord);
        using var battery = new BatteryProtectionService(
            startTimer: false,
            executionCoordinator: coord);

        keepAwake.Start(TimeSpan.FromMinutes(10));
        DrainOwnerQueue();
        Assert.Equal(
            KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired,
            coord.CurrentFlags);
        Assert.Equal(coord.CurrentFlags, applied[^1]);
        Assert.Equal(expectedOwnerThreadId, callThreadIds[^1]);

        // Simulate pool timer thread engaging and releasing calibration hold.
        int workerThreadId = 0;
        await Task.Run(() =>
        {
            workerThreadId = Environment.CurrentManagedThreadId;
            battery.SyncCalibrationSleepBlock(onAcOverride: true, chargeOnceReturnOverride: BatteryProtectionMode.Office, useOverride: true);
        });
        DrainOwnerQueue();
        Assert.True(battery.IsCalibrationSleepBlocked);
        Assert.Equal(
            KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired,
            coord.CurrentFlags);

        await Task.Run(() =>
        {
            workerThreadId = Environment.CurrentManagedThreadId;
            battery.SyncCalibrationSleepBlock(onAcOverride: true, chargeOnceReturnOverride: null, useOverride: true);
        });
        // Even if the pool thread runs DrainOwnerQueue via continuation, applyNative must never be called inside SyncCalibrationSleepBlock itself.
        int countBeforeDrain = applied.Count;
        Assert.True(workerThreadId != 0);
        DrainOwnerQueue();
        Assert.Equal(countBeforeDrain, applied.Count); // Combined flags unchanged while KeepAwake is active.
        Assert.False(battery.IsCalibrationSleepBlocked);
        // ES_DISPLAY_REQUIRED from KeepAwake MUST remain intact after calibration releases!
        Assert.Equal(
            KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired | KeepAwakeService.EsDisplayRequired,
            coord.CurrentFlags);

        keepAwake.Stop(silent: true);
        DrainOwnerQueue();
        Assert.Equal(KeepAwakeService.EsContinuous, coord.CurrentFlags);
        Assert.Equal(KeepAwakeService.EsContinuous, applied[^1]);
        Assert.Equal(expectedOwnerThreadId, callThreadIds[^1]);
    }

    [Fact]
    public void PassA_SafeModeAndDisableAll_CoverNewV170ServicesAndIdleBtPolicy()
    {
        SafeModeFeature[] newFeatures =
        [
            SafeModeFeature.AudioDeviceWatcher,
            SafeModeFeature.BluetoothBatteryMonitor,
            SafeModeFeature.PrivacyAccessWatcher,
            SafeModeFeature.DisplayColorTone,
            SafeModeFeature.KeepAwakeAutoProcesses,
            SafeModeFeature.BatteryPassportSnapshot
        ];

        foreach (var f in newFeatures)
        {
            Assert.True(SafeModePolicy.IsFeatureAllowed(f, isSafeMode: false, isShiftSafeStartup: false));
            Assert.False(SafeModePolicy.IsFeatureAllowed(f, isSafeMode: true, isShiftSafeStartup: false));
            Assert.False(SafeModePolicy.IsFeatureAllowed(f, isSafeMode: false, isShiftSafeStartup: true));
        }

        Assert.False(BluetoothBatteryService.ShouldRunBackgroundPolling(isSafeMode: false, isShiftSafeStartup: false, backgroundPollEnabled: false));
        Assert.False(BluetoothBatteryService.ShouldRunBackgroundPolling(isSafeMode: true, isShiftSafeStartup: false, backgroundPollEnabled: true));
        Assert.False(BluetoothBatteryService.ShouldRunBackgroundPolling(isSafeMode: false, isShiftSafeStartup: true, backgroundPollEnabled: true));
        Assert.True(BluetoothBatteryService.ShouldRunBackgroundPolling(isSafeMode: false, isShiftSafeStartup: false, backgroundPollEnabled: true));

        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassA_Safe_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var scope = AppSettingsStore.UsePortableScopeForTest(Path.Combine(tempDir, "portable_settings.json"));
            HardwareSettings.HighBatteryDrainAlertEnabled = true;
            HardwareSettings.PeripheralBatteryBackgroundPollEnabled = true;
            HardwareSettings.PrivacyAccessAlertsEnabled = true;
            HardwareSettings.DisplayAutoToneEnabled = true;
            HardwareSettings.KeepAwakeAutoProcessesEnabled = true;
            HardwareSettings.WifiAutoOffOnSleep = true;
            HardwareSettings.WifiAutoRestorePending = true;

            MagicTrayContext.ResetBackgroundServiceSettingsForDisableAll();

            Assert.False(HardwareSettings.HighBatteryDrainAlertEnabled);
            Assert.False(HardwareSettings.PeripheralBatteryBackgroundPollEnabled);
            Assert.False(HardwareSettings.PrivacyAccessAlertsEnabled);
            Assert.False(HardwareSettings.DisplayAutoToneEnabled);
            Assert.False(HardwareSettings.KeepAwakeAutoProcessesEnabled);
            Assert.False(HardwareSettings.WifiAutoOffOnSleep);
            Assert.False(HardwareSettings.WifiAutoRestorePending);
            Assert.True(MagicTrayContext.ShouldBlockProfileCycle(cleaningModeActive: true));
            Assert.False(MagicTrayContext.ShouldBlockProfileCycle(cleaningModeActive: false));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassA_UsbWirelessBattery_DiagnosticSummaryUsesCacheAndMasksPid()
    {
        string formatted = UsbWirelessBatteryService.FormatMaskedDiagnosticSummary(
            [(0x046D, 0xC548, "HID++2.0"), (0x046D, 0xC548, "HID++2.0"), (0x1532, 0x00B6, "HID-Battery")],
            xinputCount: 1);

        Assert.Contains("VID_046D:PID_****(HID++2.0)", formatted);
        Assert.Contains("VID_1532:PID_****(HID-Battery)", formatted);
        Assert.Contains("XInput(1)", formatted);
        Assert.DoesNotContain("C548", formatted);
        Assert.DoesNotContain("00B6", formatted);
        Assert.Equal("none", UsbWirelessBatteryService.FormatMaskedDiagnosticSummary([], 0));

        UsbWirelessBatteryService.UpdateDiagnosticSummaryCacheForTest(formatted);
        try
        {
            Assert.Equal(formatted, UsbWirelessBatteryService.BuildDiagnosticSummary());
        }
        finally
        {
            UsbWirelessBatteryService.UpdateDiagnosticSummaryCacheForTest(null);
        }
    }

    [Fact]
    public void PassA_AudioDeviceWatcher_PublishesOnlyMonotonicRevisions()
    {
        using var watcher = new AudioDeviceWatcherService();
        int notified = 0;
        watcher.SnapshotChanged += _ => notified++;

        var rev2 = new AudioEndpointSnapshot([], [], "out-2", "in-2", Revision: 2);
        var rev1 = new AudioEndpointSnapshot([], [], "out-1", "in-1", Revision: 1);
        var rev2Updated = new AudioEndpointSnapshot([], [], "out-2b", "in-2b", Revision: 2);
        var rev5 = new AudioEndpointSnapshot([], [], "out-5", "in-5", Revision: 5);

        Assert.True(watcher.TryPublishSnapshot(rev2));
        Assert.Equal("out-2", watcher.Snapshot.DefaultOutputId);
        Assert.Equal(1, notified);

        Assert.False(watcher.TryPublishSnapshot(rev1));
        Assert.Equal("out-2", watcher.Snapshot.DefaultOutputId);
        Assert.Equal(2, watcher.Snapshot.Revision);
        Assert.Equal(1, notified);

        Assert.True(watcher.TryPublishSnapshot(rev2Updated));
        Assert.Equal("out-2b", watcher.Snapshot.DefaultOutputId);
        Assert.Equal(2, notified);

        Assert.True(watcher.TryPublishSnapshot(rev5));
        Assert.Equal(5, watcher.Snapshot.Revision);
        Assert.Equal(3, notified);
    }

    [Fact]
    public void PassA_MeetingMode_PersistsAtomicSnapshotRecoversDndAndChecksProfileBeforeRestore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassA_Meet_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string snapPath = Path.Combine(tempDir, MeetingModeService.SnapshotFileName);
        int? fakeToasts = 1;
        int currentProfile = 0;
        int restoredProfile = -99;
        bool batterySaverActive = false;

        var prevSnapOverride = MeetingModeService.SnapshotPathOverrideForTest;
        var prevReadOverride = MeetingModeService.ReadWindowsToastsOverrideForTest;
        var prevWriteOverride = MeetingModeService.WriteWindowsToastsOverrideForTest;
        try
        {
            using var scope = AppSettingsStore.UsePortableScopeForTest(Path.Combine(tempDir, "portable_settings.json"));
            HardwareSettings.MeetingUseQuietProfile = true;
            HardwareSettings.MeetingEnableDnd = true;
            HardwareSettings.MeetingShowMicOverlay = false;

            MeetingModeService.SnapshotPathOverrideForTest = snapPath;
            MeetingModeService.ReadWindowsToastsOverrideForTest = () => fakeToasts;
            MeetingModeService.WriteWindowsToastsOverrideForTest = v => fakeToasts = v;

            using var firstRun = new MeetingModeService(
                _ => { },
                () => currentProfile,
                (slot, _) => { currentProfile = slot; restoredProfile = slot; },
                () => { currentProfile = -1; restoredProfile = -1; },
                () => false,
                () => { },
                isBatterySaverActive: () => batterySaverActive,
                skipAudioHardwareForTest: true);

            firstRun.Enable(silent: true);
            Assert.True(File.Exists(snapPath));
            Assert.Equal(0, fakeToasts);
            Assert.Equal(1, currentProfile);

            // Simulate crash recovery without calling Disable on firstRun.
            using var secondRun = new MeetingModeService(
                _ => { },
                () => currentProfile,
                (slot, _) => { currentProfile = slot; restoredProfile = slot; },
                () => { currentProfile = -1; restoredProfile = -1; },
                () => false,
                () => { },
                isBatterySaverActive: () => batterySaverActive,
                skipAudioHardwareForTest: true);

            restoredProfile = -99;
            Assert.True(secondRun.RecoverFromUncleanShutdownIfNeeded());
            Assert.Equal(1, fakeToasts);
            Assert.Equal(0, restoredProfile);
            Assert.False(File.Exists(snapPath));
            Assert.False(File.Exists(AtomicFileWriter.GetBackupPath(snapPath)));

            var snap = MeetingModeService.CaptureSnapshot(null, null, null, null, 0, applyQuietProfile: true, 1, enableDnd: true);
            Assert.True(MeetingModeService.ShouldRestoreProfileOnExit(snap, currentActiveProfileSlot: 1, isBatterySaverActive: false));
            Assert.False(MeetingModeService.ShouldRestoreProfileOnExit(snap, currentActiveProfileSlot: 2, isBatterySaverActive: false));
            Assert.False(MeetingModeService.ShouldRestoreProfileOnExit(snap, currentActiveProfileSlot: 1, isBatterySaverActive: true));
        }
        finally
        {
            MeetingModeService.SnapshotPathOverrideForTest = prevSnapOverride;
            MeetingModeService.ReadWindowsToastsOverrideForTest = prevReadOverride;
            MeetingModeService.WriteWindowsToastsOverrideForTest = prevWriteOverride;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassA_DisplayColorTone_SetManualKelvin_FailsSafeOnHdrWithoutDisablingAutoTone()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassA_Tone_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var prevHdr = DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest;
        var prevApply = DisplayColorToneController.ApplyCombinedOverrideForTest;
        try
        {
            using var scope = AppSettingsStore.UsePortableScopeForTest(Path.Combine(tempDir, "portable_settings.json"));
            HardwareSettings.DisplayAutoToneEnabled = true;
            HardwareSettings.DisplayColorTempKelvin = DisplayColorToneController.StandardKelvin;
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = () => true;
            bool applyCalled = false;
            DisplayColorToneController.ApplyCombinedOverrideForTest = (_, _, _, _) => { applyCalled = true; return true; };

            var notices = new List<string>();
            bool ok = DisplayColorToneController.SetManualKelvin(DisplayColorToneController.WarmKelvin, notices.Add, silent: false);

            Assert.False(ok);
            Assert.False(applyCalled);
            Assert.True(HardwareSettings.DisplayAutoToneEnabled);
            Assert.Equal(DisplayColorToneController.StandardKelvin, HardwareSettings.DisplayColorTempKelvin);
            Assert.Single(notices);

            // Also verify failed ApplyCombined leaves Auto-Tone and saved Kelvin intact.
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = () => false;
            DisplayColorToneController.ApplyCombinedOverrideForTest = (_, _, _, _) => false;
            bool failOk = DisplayColorToneController.SetManualKelvin(DisplayColorToneController.WarmKelvin, null, silent: true);
            Assert.False(failOk);
            Assert.True(HardwareSettings.DisplayAutoToneEnabled);
            Assert.Equal(DisplayColorToneController.StandardKelvin, HardwareSettings.DisplayColorTempKelvin);
        }
        finally
        {
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = prevHdr;
            DisplayColorToneController.ApplyCombinedOverrideForTest = prevApply;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassA_Clamshell_FindFingerprintWakeDevices_RejectsNonBiometricVendorDevices()
    {
        var devices = ClamshellService.FindFingerprintWakeDevices(
            "Goodix Touch HID\r\nFPC USB Controller\r\nWBF Audio Device\r\nGoodix Precision Touchpad\r\n" +
            "Goodix Fingerprint Sensor\r\nСканер отпечатков пальцев\r\nELAN WBF Fingerprint Sensor\r\n");

        Assert.Equal(3, devices.Count);
        Assert.Contains("Goodix Fingerprint Sensor", devices);
        Assert.Contains("Сканер отпечатков пальцев", devices);
        Assert.Contains("ELAN WBF Fingerprint Sensor", devices);
        Assert.DoesNotContain("Goodix Touch HID", devices);
        Assert.DoesNotContain("FPC USB Controller", devices);
        Assert.DoesNotContain("WBF Audio Device", devices);
    }

    // ---------- Pass B: GPU-only advice, RSMB, HTML sanitizer, SingleCore, Stopwatch auto-stop, CoolingScore, History/Export ----------

    [Fact]
    public void PassB_GpuOnlyTest_HasNoCpuBaseClockPenaltyOrAdvice()
    {
        var samples = Enumerable.Range(1, 14)
            .Select(i => new ThermalSamplePoint(
                ElapsedSeconds: i,
                IsCoolDown: false,
                CpuTempC: 52,
                CpuWatts: 10.0,
                CpuGhz: 1.15,
                CpuLoadPercent: 4,
                Fan1Rpm: 2400,
                Fan2Rpm: 2400,
                FanPwmPercent: 45,
                RamTempC: 34,
                BatteryWatts: 0.0,
                InstantMopsPerSec: 0.0,
                GpuTempC: 71,
                GpuWatts: 95.0,
                GpuFps: 98.0,
                IsWarmup: false,
                IsSingleCore: false,
                GpuWorkUnitsPerSec: 4200.0,
                GpuClockMhz: 2100))
            .ToList();

        var tr = LaptopCheckupService.AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.GpuD3d11,
            targetLoadSec: 14,
            targetCoolDownSec: 0,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 3.20,
            gpuPowerLimitWatts: 100.0,
            gpuWorkUnitsPerSec: 4200.0,
            gpuTargetIsDiscrete: true);

        Assert.Null(tr.CpuBaseClockPercent);
        var details = LaptopCheckupService.BuildCoolingDetailsReport(tr);
        Assert.DoesNotContain(details.Penalties, p => p.Contains("CPU", StringComparison.OrdinalIgnoreCase) && p.Contains("баз", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(details.Metrics, m => m.Label.Contains("базовой частоты", StringComparison.OrdinalIgnoreCase) || m.Label.Contains("base clock", StringComparison.OrdinalIgnoreCase));
        var advice = LaptopCheckupService.BuildThermalAdvice(tr);
        Assert.DoesNotContain(advice, a => a.Found.Contains("CPU", StringComparison.OrdinalIgnoreCase) && (a.Found.Contains("баз", StringComparison.OrdinalIgnoreCase) || a.Found.Contains("base", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void PassB_SmbiosRsmbParser_ReadsType1AndType2AndOverridesSpoofedRegistry()
    {
        var table = new List<byte>();
        // Type 1: System Information (len 27 -> Family at offset 26)
        byte[] t1 = new byte[27];
        t1[0] = 1;
        t1[1] = 27;
        t1[4] = 1; // Manufacturer
        t1[5] = 2; // ProductName
        t1[26] = 3; // Family
        table.AddRange(t1);
        table.AddRange(System.Text.Encoding.ASCII.GetBytes("HONOR\0SYN-MODEL\0MagicBook\0\0"));

        // Type 2: Baseboard Information (len 8)
        byte[] t2 = new byte[8];
        t2[0] = 2;
        t2[1] = 8;
        t2[4] = 1; // BoardManufacturer
        t2[5] = 2; // BoardProduct
        table.AddRange(t2);
        table.AddRange(System.Text.Encoding.ASCII.GetBytes("HONOR\0SYN-BOARD\0\0"));

        // Type 127: End-of-table
        table.AddRange([127, 4, 0, 0, 0, 0]);

        // RawSMBIOSData header (8 bytes)
        var raw = new List<byte> { 0, 3, 2, 0 };
        raw.AddRange(BitConverter.GetBytes((uint)table.Count));
        raw.AddRange(table);

        var parsed = HardwareCapabilities.ParseRawSmbiosTable(raw.ToArray());
        Assert.NotNull(parsed);
        Assert.Equal("HONOR", parsed!.Value.Manufacturer);
        Assert.Equal("SYN-MODEL", parsed.Value.ProductName);
        Assert.Equal("MagicBook", parsed.Value.Family);
        Assert.Equal("SYN-BOARD", parsed.Value.BoardProduct);

        Assert.Equal("SYN-MODEL", LaptopCheckupService.ReadHardwareModelPreferred(parsed, () => "SPOOFED-SAMSUNG"));
        Assert.Equal("FALLBACK-MODEL", LaptopCheckupService.ReadHardwareModelPreferred(
            new SmbiosIdentity("", "", "", "", ""),
            () => "FALLBACK-MODEL"));
    }

    [Fact]
    public void PassB_BuildHtmlReport_PreservesHtmlTagsWithShortHostNameAndMasksIpAndSerial()
    {
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        string html = LaptopCheckupService.BuildHtmlReport(state, userNameOverride: "tr", machineNameOverride: "td");
        Assert.Contains("<tr>", html);
        Assert.Contains("</tr>", html);
        Assert.Contains("<td>", html);
        Assert.Contains("</td>", html);
        Assert.DoesNotContain("<[user]>", html);
        Assert.DoesNotContain("<[device]>", html);

        string htmlPc = LaptopCheckupService.BuildHtmlReport(state, userNameOverride: "pc", machineNameOverride: "hp");
        Assert.Contains("<tr>", htmlPc);
        Assert.Contains("<th>", htmlPc);

        string sanitized = LaptopCheckupService.SanitizeReportText(
            "IP 192.168.1.42 v6 fe80::1a2b:3c4d Serial Number ABC123456 driver 10.0.26100.1");
        Assert.DoesNotContain("192.168.1.42", sanitized);
        Assert.DoesNotContain("fe80::1a2b:3c4d", sanitized);
        Assert.DoesNotContain("ABC123456", sanitized);
        Assert.Contains("[ip]", sanitized);
        Assert.Contains("10.0.26100.1", sanitized);
    }

    [Fact]
    public void PassB_SingleCoreFallback_IncludedInCleanSummaryAndLeaderboard()
    {
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        state.ThermalSlotResults.Clear();
        state.ThermalResult = new ThermalLoadTestResult(
            DurationSeconds: 120,
            IdleCpuTempC: 45,
            PeakCpuTempC: 74,
            EndCpuTempC: 68,
            RamPeakTempC: 42,
            Fan1MaxRpm: 2800,
            Fan2MaxRpm: 2800,
            ScoreMopsPerSec: 120.0,
            OnAcPower: true,
            BatteryDrainedOnAc: false,
            BatteryDeltaPercent: 0,
            CompletedFullDuration: true,
            LoadProfile: ThermalLoadProfile.SingleCore,
            Verdict: CoolingVerdict.Excellent,
            CoolingScore: null,
            BenchVersion: LaptopCheckupService.CurrentBenchVersion,
            CpuSingleScore: 1250,
            CpuScore: 1250,
            SingleCoreMopsPerSec: 125.0);

        var summary = LaptopCheckupService.ComputeCleanPerformanceSummary(state);
        Assert.Equal(1250, summary.CpuSingleScore);
        Assert.Equal(1250, summary.CpuScore);
        // #107: Standalone SingleCore run without GPU must leave OverallScore null.
        Assert.Null(summary.OverallScore);

        var lb = LaptopCheckupService.BuildLeaderboardPayload(state);
        Assert.Equal(1250, lb.CpuSingleScore);
        Assert.Equal(1250, lb.CpuScore);
    }

    [Fact]
    public void PassB_EvaluateThermalAutoStop_UsesRealElapsedTimeAndDefaultDisabled()
    {
        Assert.False(LaptopCheckupService.DefaultOverheatAutoStopEnabled);

        long cpuMs = -1, gpuMs = -1, batMs = -1;
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 1000, 105, 70, 35));
        Assert.Equal(1000, cpuMs);
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 10999, 106, 70, 35));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 11000, 106, 70, 35));

        // Dip below threshold resets timer.
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 11500, 101, 70, 35));
        Assert.Equal(-1, cpuMs);
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 12000, 105, 70, 35));
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 21000, 105, 70, 35));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cpuMs, ref gpuMs, ref batMs, 22000, 105, 70, 35));
    }

    [Fact]
    public void PassB_CoolingScore_UsesGpuPlateauAndEndCpuCoolDown()
    {
        int spikeWithCoolPlateau = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11,
            peakCpuTempC: 60, sustainedCpuTempC: 58, peakGpuTempC: 89,
            cpuThroughputDropPercent: 0, gpuThroughputDropPercent: 0,
            cpuBaseClockPercent: null, gpuTgpPercent: 98,
            coolDownDropC: 16, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            vramErrorCount: 0, avgGpuTempC: 77);
        int hotPlateau = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11,
            peakCpuTempC: 60, sustainedCpuTempC: 58, peakGpuTempC: 89,
            cpuThroughputDropPercent: 0, gpuThroughputDropPercent: 0,
            cpuBaseClockPercent: null, gpuTgpPercent: 98,
            coolDownDropC: 16, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            vramErrorCount: 0, avgGpuTempC: 88);

        Assert.InRange(spikeWithCoolPlateau, 94, 100);
        Assert.True(hotPlateau < spikeWithCoolPlateau);

        // CoolDownDropC must be measured from endCpu (76), NOT from early spike peakCpu (92).
        var series = new List<ThermalSamplePoint>
        {
            new(1, false, 92, 65, 3.8, 100, 3000, 3000, 70, 35, 0, 200),
            new(2, false, 78, 55, 3.2, 100, 3000, 3000, 70, 35, 0, 200),
            new(3, false, 76, 55, 3.2, 100, 3000, 3000, 70, 35, 0, 200),
            new(4, true, 70, 12, 1.5, 10, 2500, 2500, 50, 35, 0, 0),
            new(5, true, 64, 10, 1.4, 8, 2200, 2200, 40, 35, 0, 0)
        };
        var analyzed = LaptopCheckupService.AnalyzeCoolingSamples(
            series, ThermalLoadProfile.AllCoreCooling, 3, 2, true, true, 80, 80, true, false);
        Assert.Equal(92, analyzed.PeakCpuTempC);
        Assert.Equal(76, analyzed.EndCpuTempC);
        Assert.Equal(12, analyzed.CoolDownDropC); // 76 - 64 = 12, NOT 92 - 64 = 28
    }

    [Fact]
    public void PassB_BenchmarkHistory_AutoBaselineDeleteAndSanitizedCsvHtmlExport()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassB_Hist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string histPath = Path.Combine(tempDir, LaptopCheckupService.BenchmarkHistoryFileName);
        string basePath = Path.Combine(tempDir, LaptopCheckupService.BaselineFileName);
        try
        {
            var run1 = new ThermalLoadTestResult(
                DurationSeconds: 120, IdleCpuTempC: 45, PeakCpuTempC: 82, EndCpuTempC: 76, RamPeakTempC: 44,
                Fan1MaxRpm: 3200, Fan2MaxRpm: 3200, ScoreMopsPerSec: 210.0, OnAcPower: true, BatteryDrainedOnAc: false,
                BatteryDeltaPercent: 0, CompletedFullDuration: true, LoadProfile: ThermalLoadProfile.AllCoreCooling,
                Verdict: CoolingVerdict.Excellent, CoolingScore: 94, BenchVersion: LaptopCheckupService.CurrentBenchVersion,
                CpuMultiScore: 2100, CpuScore: 2100, SustainedCpuTempC: 77, SustainedCpuWatts: 55.0, SustainedCpuGhz: 3.4);
            var run2 = run1 with { CpuMultiScore = 1800, CpuScore = 1800, PeakCpuTempC = 88, SustainedCpuTempC = 84 };

            var e1 = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(run1, "HONOR XWC-P Serial Number ZX999999", out bool saved1, histPath, basePath);
            Assert.NotNull(e1);
            Assert.True(saved1);
            LaptopCheckupService.UpdateBenchmarkHistoryNote(e1!.Id, "Tested on AlicePC by Alice", histPath);

            var e2 = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(run2, "Model-B", out bool saved2, histPath, basePath);
            Assert.NotNull(e2);
            Assert.False(saved2); // Existing baseline slot must NOT be overwritten automatically.

            Assert.Equal(2100, LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, basePath)?.CpuMultiScore);

            var history = LaptopCheckupService.LoadBenchmarkHistory(histPath);
            Assert.Equal(2, history.Count);

            var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, history, userNameOverride: "Alice", machineNameOverride: "AlicePC");
            Assert.Contains(";", csv);
            Assert.DoesNotContain("AlicePC", csv);
            Assert.DoesNotContain("ZX999999", csv);

            string html = LaptopCheckupService.BuildBenchmarkHistoryHtml(state, history, userNameOverride: "tr", machineNameOverride: "td");
            Assert.Contains("<tr>", html);
            Assert.Contains("<td>", html);
            Assert.DoesNotContain("ZX999999", html);

            Assert.True(LaptopCheckupService.DeleteBenchmarkHistoryEntry(e2!.Id, histPath));
            Assert.Single(LaptopCheckupService.LoadBenchmarkHistory(histPath));
            Assert.False(LaptopCheckupService.DeleteBenchmarkHistoryEntry("missing", histPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassC_GpuScore_ExcludesWarmupPhase()
    {
        var samples = new List<ThermalSamplePoint>();
        for (int i = 1; i <= 10; i++)
        {
            samples.Add(new ThermalSamplePoint(
                ElapsedSeconds: i, IsCoolDown: false, CpuTempC: 60, CpuWatts: 12.0, CpuGhz: 2.0, CpuLoadPercent: 5,
                Fan1Rpm: 2500, Fan2Rpm: 2500, FanPwmPercent: 50, RamTempC: 35, BatteryWatts: 0.0, InstantMopsPerSec: 0.0,
                GpuTempC: 65, GpuWatts: 95.0, GpuFps: 90.0, IsWarmup: true, IsSingleCore: false,
                GpuWorkUnitsPerSec: 9000.0, GpuClockMhz: 2200));
        }
        for (int i = 11; i <= 22; i++)
        {
            samples.Add(new ThermalSamplePoint(
                ElapsedSeconds: i, IsCoolDown: false, CpuTempC: 68, CpuWatts: 12.0, CpuGhz: 2.0, CpuLoadPercent: 5,
                Fan1Rpm: 3100, Fan2Rpm: 3100, FanPwmPercent: 65, RamTempC: 38, BatteryWatts: 0.0, InstantMopsPerSec: 0.0,
                GpuTempC: 76, GpuWatts: 90.0, GpuFps: 70.0, IsWarmup: false, IsSingleCore: false,
                GpuWorkUnitsPerSec: 5000.0, GpuClockMhz: 1950));
        }

        // Caller passes an inflated combined (warm-up + measure) runner average of 7000.
        var tr = LaptopCheckupService.AnalyzeCoolingSamples(
            samples,
            ThermalLoadProfile.GpuD3d11,
            targetLoadSec: 12,
            targetCoolDownSec: 0,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 90,
            batEndPct: 90,
            completedFullDuration: true,
            thermalAutoStopped: false,
            gpuPowerLimitWatts: 100.0,
            gpuWorkUnitsPerSec: 7000.0,
            warmupSeconds: 10,
            gpuTargetIsDiscrete: true);

        Assert.Equal(20, tr.GpuScore);
    }

    [Fact]
    public void PassC_GpuDrop_UsesWorkUnitsNotAdaptiveFps()
    {
        // Case A: FPS drops (adaptive aluLoops increased) while real work units stay flat -> ~0% drop.
        var stableWuSamples = Enumerable.Range(1, 14)
            .Select(i => new ThermalSamplePoint(
                ElapsedSeconds: i, IsCoolDown: false, CpuTempC: 60, CpuWatts: 12.0, CpuGhz: 2.0, CpuLoadPercent: 5,
                Fan1Rpm: 2800, Fan2Rpm: 2800, FanPwmPercent: 55, RamTempC: 36, BatteryWatts: 0.0, InstantMopsPerSec: 0.0,
                GpuTempC: 70, GpuWatts: 90.0, GpuFps: i <= 6 ? 60.0 : 25.0, IsWarmup: false, IsSingleCore: false,
                GpuWorkUnitsPerSec: 1000.0, GpuClockMhz: 2000))
            .ToList();

        var resA = LaptopCheckupService.AnalyzeCoolingSamples(
            stableWuSamples, ThermalLoadProfile.GpuD3d11, 14, 0, true, true, 80, 80, true, false,
            gpuPowerLimitWatts: 100.0, gpuTargetIsDiscrete: true);
        Assert.NotNull(resA.GpuThroughputDropPercent);
        Assert.InRange(resA.GpuThroughputDropPercent!.Value, 0.0, 0.5);

        // Case B: FPS stays flat (adaptive aluLoops decreased) while real work units drop 1000 -> 600 -> ~40% drop.
        var dropWuSamples = Enumerable.Range(1, 14)
            .Select(i => new ThermalSamplePoint(
                ElapsedSeconds: i, IsCoolDown: false, CpuTempC: 65, CpuWatts: 12.0, CpuGhz: 2.0, CpuLoadPercent: 5,
                Fan1Rpm: 3200, Fan2Rpm: 3200, FanPwmPercent: 65, RamTempC: 38, BatteryWatts: 0.0, InstantMopsPerSec: 0.0,
                GpuTempC: 79, GpuWatts: 85.0, GpuFps: 40.0, IsWarmup: false, IsSingleCore: false,
                GpuWorkUnitsPerSec: i <= 6 ? 1000.0 : 600.0, GpuClockMhz: 1650))
            .ToList();

        var resB = LaptopCheckupService.AnalyzeCoolingSamples(
            dropWuSamples, ThermalLoadProfile.GpuD3d11, 14, 0, true, true, 80, 80, true, false,
            gpuPowerLimitWatts: 100.0, gpuTargetIsDiscrete: true);
        Assert.NotNull(resB.GpuThroughputDropPercent);
        Assert.InRange(resB.GpuThroughputDropPercent!.Value, 38.0, 42.0);
    }

    [Fact]
    public void PassC_SingleCore_RecordsHistory_WithoutPollutingCpuBaselineSlot()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassC_SC_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string histPath = Path.Combine(tempDir, LaptopCheckupService.BenchmarkHistoryFileName);
        string basePath = Path.Combine(tempDir, LaptopCheckupService.BaselineFileName);
        try
        {
            var singleCore = new ThermalLoadTestResult(
                DurationSeconds: 120, IdleCpuTempC: 42, PeakCpuTempC: 62, EndCpuTempC: 59, RamPeakTempC: 38,
                Fan1MaxRpm: 2000, Fan2MaxRpm: 2000, ScoreMopsPerSec: 25.0, OnAcPower: true, BatteryDrainedOnAc: false,
                BatteryDeltaPercent: 0, CompletedFullDuration: true, LoadProfile: ThermalLoadProfile.SingleCore,
                Verdict: CoolingVerdict.Normal, CoolingScore: null, BenchVersion: LaptopCheckupService.CurrentBenchVersion,
                CpuSingleScore: 250, CpuScore: 250, SustainedCpuTempC: 58, SustainedCpuWatts: 18.0, SustainedCpuGhz: 4.1);

            var eSc = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(singleCore, "SYN-MODEL", out bool scAutoSaved, histPath, basePath);
            Assert.NotNull(eSc);
            Assert.False(scAutoSaved);
            Assert.Null(LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, basePath));
            Assert.Single(LaptopCheckupService.LoadBenchmarkHistory(histPath));

            var multiCore = singleCore with
            {
                LoadProfile = ThermalLoadProfile.AllCoreCooling,
                PeakCpuTempC = 85,
                SustainedCpuTempC = 81,
                CoolingScore = 91,
                CpuMultiScore = 2200,
                CpuScore = 1350,
                SustainedCpuWatts = 55.0
            };

            var eMc = LaptopCheckupService.RecordCompletedRunAndAutoBaseline(multiCore, "SYN-MODEL", out bool mcAutoSaved, histPath, basePath);
            Assert.NotNull(eMc);
            Assert.True(mcAutoSaved);
            Assert.Equal(2200, LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, basePath)?.CpuMultiScore);
            Assert.Equal(2, LaptopCheckupService.LoadBenchmarkHistory(histPath).Count);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassC_IgpuCoolingScore_PenalizesHighSocTemp_WhenNoDiscreteGpuSensor()
    {
        int hotSocScore = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11,
            peakCpuTempC: 94, sustainedCpuTempC: 94, peakGpuTempC: null,
            cpuThroughputDropPercent: null, gpuThroughputDropPercent: 0.0,
            cpuBaseClockPercent: null, gpuTgpPercent: null,
            coolDownDropC: null, coolDownDurationSeconds: 0,
            batteryDrainedOnAc: false, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            vramErrorCount: 0, avgGpuTempC: null, gpuTargetIsDiscrete: false);

        int coolSocScore = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11,
            peakCpuTempC: 75, sustainedCpuTempC: 75, peakGpuTempC: null,
            cpuThroughputDropPercent: null, gpuThroughputDropPercent: 0.0,
            cpuBaseClockPercent: null, gpuTgpPercent: null,
            coolDownDropC: null, coolDownDurationSeconds: 0,
            batteryDrainedOnAc: false, thermalAutoStopped: false,
            fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            vramErrorCount: 0, avgGpuTempC: null, gpuTargetIsDiscrete: false);

        Assert.True(hotSocScore < 90, $"Expected hot iGPU/SoC score < 90, got {hotSocScore}");
        Assert.Equal(100, coolSocScore);
    }

    [Fact]
    public void PassC_ParseRawSmbiosTable_HandlesEmptyStringSetBeforeType1AndType2()
    {
        var table = new List<byte>();
        // Type 0 structure with ZERO strings -> MUST be terminated by double NUL (0x00, 0x00)
        table.AddRange([0, 4, 1, 0, 0, 0]);

        // Type 1: System Information (len 27 -> Family at offset 26)
        byte[] t1 = new byte[27];
        t1[0] = 1; t1[1] = 27; t1[4] = 1; t1[5] = 2; t1[26] = 3;
        table.AddRange(t1);
        table.AddRange(System.Text.Encoding.ASCII.GetBytes("HONOR\0SYN-PRO16\0MagicBook\0\0"));

        // Type 2: Baseboard Information (len 8)
        byte[] t2 = new byte[8];
        t2[0] = 2; t2[1] = 8; t2[4] = 1; t2[5] = 2;
        table.AddRange(t2);
        table.AddRange(System.Text.Encoding.ASCII.GetBytes("HONOR\0SYN-PCB\0\0"));

        // Type 127: End-of-table
        table.AddRange([127, 4, 0, 0, 0, 0]);

        var raw = new List<byte> { 0, 3, 2, 0 };
        raw.AddRange(BitConverter.GetBytes((uint)table.Count));
        raw.AddRange(table);

        var parsed = HardwareCapabilities.ParseRawSmbiosTable(raw.ToArray());
        Assert.NotNull(parsed);
        Assert.Equal("HONOR", parsed!.Value.Manufacturer);
        Assert.Equal("SYN-PRO16", parsed.Value.ProductName);
        Assert.Equal("MagicBook", parsed.Value.Family);
        Assert.Equal("SYN-PCB", parsed.Value.BoardProduct);
    }

    [Fact]
    public void PassC_ExecutionStateCoordinator_ReapplyForcesNativeCallAfterResume()
    {
        var applied = new List<uint>();
        var coord = new ThreadExecutionStateCoordinator(
            marshalToOwnerThread: act => act(),
            applyNative: flags => applied.Add(flags));

        uint expected = KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired;
        coord.SetHold("remote_work", KeepAwakeService.EsSystemRequired);
        Assert.Single(applied);
        Assert.Equal(expected, applied[0]);

        // Duplicate SetHold with identical combined mask is deduplicated.
        coord.SetHold("remote_work", KeepAwakeService.EsSystemRequired);
        Assert.Single(applied);

        // Resume reapplies the native state even when combined mask didn't change.
        coord.ReapplyOnOwnerThread();
        Assert.Equal(2, applied.Count);
        Assert.Equal(expected, applied[1]);
    }

    [Fact]
    public void PassC_SystemProfileService_DefersAutoTrigger_WhileBenchmarkGuardActive()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassC_BG_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string settingsPath = Path.Combine(tempDir, AppSettingsStore.PortableSettingsFileName);
        try
        {
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            using (var svc = new SystemProfileService(_ => { }, () => { }))
            {
                using (var outer = BenchmarkGuard.Acquire())
                {
                    Assert.True(BenchmarkGuard.IsActive);
                    using (var inner = BenchmarkGuard.Acquire())
                    {
                        Assert.True(BenchmarkGuard.IsActive);
                        svc.ApplyProfileSlot(1, "auto-schedule", isUnattendedAutoTrigger: true);
                        Assert.Equal(1, svc.DeferredAutoTriggerSlotForTest);
                    }
                    // Inner release must NOT drop BenchmarkGuard while outer guard is still held.
                    Assert.True(BenchmarkGuard.IsActive);
                }
                Assert.False(BenchmarkGuard.IsActive);
                Assert.Equal(1, svc.ConsumeDeferredAutoTriggerSlot());
                Assert.Equal(-1, svc.DeferredAutoTriggerSlotForTest);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassC_SanitizeDriverVersion_PreservesFourOctetDriverVersion()
    {
        Assert.Equal("31.0.101.212", LaptopCheckupService.SanitizeDriverVersion("31.0.101.212"));
        Assert.Equal("566.14", LaptopCheckupService.SanitizeDriverVersion(" 566.14 "));
        Assert.Equal("LAN [ip]", LaptopCheckupService.SanitizeReportText("LAN 192.168.1.50"));
    }

    [Fact]
    public void PassD_FilterAndSortBenchmarkHistory_FiltersByModePowerOcAndSortsNumerically()
    {
        var t0 = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        var entries = new List<BenchmarkHistoryEntry>
        {
            new("sc1", t0.AddMinutes(1), "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.SingleCore, false, 120, 310, null, 310, null, null, null, 61, 58, null, null, 18.0, null, 4.1, null, true, "HUNTER", "OK"),
            new("mc1", t0.AddMinutes(2), "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.AllCoreCooling, false, 120, 290, 950, 720, null, null, 88, 86, 82, null, null, 55.0, null, 3.2, 14, true, "HUNTER", "OK"),
            new("mc2", t0.AddMinutes(3), "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.AllCoreCooling, false, 120, 300, 1200, 900, null, null, 92, 82, 78, null, null, 62.0, null, 3.5, 16, false, "Smart", "OK"),
            new("dg1", t0.AddMinutes(4), "SYN", ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11, true, 120, null, null, null, 2400, null, 85, null, null, 74, 70, null, 105.0, null, 12, true, "HUNTER", "OK", MedianGpuClockMhz: 2150, GpuOcEnabled: true, GpuOcLabel: "+150/+400 MHz", PresetLabel: "Standard"),
            new("ig1", t0.AddMinutes(5), "SYN", ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11, false, 120, null, null, null, 450, null, 90, 76, 74, null, null, null, 25.0, null, 10, true, "Performance", "OK", GpuOcEnabled: false, PresetLabel: "Deep"),
            new("cb1", t0.AddMinutes(6), "SYN", ThermalBaselineSlot.CpuAndGpu, ThermalLoadProfile.CpuAndGpu, true, 120, null, null, null, null, null, 79, 91, 88, 80, 76, 45.0, 95.0, 2.9, 11, true, "HUNTER", "OK", GpuOcEnabled: false)
        };

        Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.SingleCore, BenchmarkHistoryConditionFilter.All));
        Assert.Equal(2, LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.MultiCore, BenchmarkHistoryConditionFilter.All).Count);
        Assert.Equal("dg1", Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.DiscreteGpu, BenchmarkHistoryConditionFilter.All)).Id);
        Assert.Equal("ig1", Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.IntegratedGpu, BenchmarkHistoryConditionFilter.All)).Id);
        Assert.Equal("cb1", Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.CpuAndGpu, BenchmarkHistoryConditionFilter.All)).Id);

        Assert.Equal("mc2", Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.BatteryOnly)).Id);
        Assert.Equal("dg1", Assert.Single(LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.OcOnly)).Id);
        Assert.Equal(5, LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.StockOnly).Count);

        // Numerical sort: 2400 > 1200 > 950 > 450 > 310 > 79 (combo fallback cooling score)
        var sortedDesc = LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.All, BenchmarkHistorySortColumn.Score, descending: true);
        Assert.Equal("dg1", sortedDesc[0].Id);
        Assert.Equal("mc2", sortedDesc[1].Id);
        Assert.Equal("mc1", sortedDesc[2].Id);

        // Nulls must stay at the end regardless of ascending/descending direction.
        var coolAsc = LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.All, BenchmarkHistorySortColumn.CoolingScore, descending: false);
        Assert.Equal("cb1", coolAsc[0].Id);
        Assert.Equal("sc1", coolAsc[^1].Id);
        var coolDesc = LaptopCheckupService.FilterAndSortBenchmarkHistory(entries, BenchmarkHistoryModeFilter.All, BenchmarkHistoryConditionFilter.All, BenchmarkHistorySortColumn.CoolingScore, descending: true);
        Assert.Equal("mc2", coolDesc[0].Id);
        Assert.Equal("sc1", coolDesc[^1].Id);
    }

    [Fact]
    public void PassD_UpdateHistoryNote_AndPromoteHistoryToBaseline_RespectsSingleCoreGuardAndSanitization()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"MagicTray_PassD_Note_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string histPath = Path.Combine(tempDir, LaptopCheckupService.BenchmarkHistoryFileName);
        string basePath = Path.Combine(tempDir, LaptopCheckupService.BaselineFileName);
        try
        {
            var t0 = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
            var sc = new BenchmarkHistoryEntry("sc1", t0, "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.SingleCore, false, 120, 300, null, 300, null, null, null, 60, 57, null, null, 18.0, null, 4.1, null, true, "HUNTER", "OK");
            var mc = new BenchmarkHistoryEntry("mc1", t0.AddMinutes(5), "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.AllCoreCooling, false, 120, 290, 2100, 1400, null, null, 93, 82, 78, null, null, 58.0, null, 3.4, 15, true, "HUNTER", "OK");
            LaptopCheckupService.SaveBenchmarkHistory([sc, mc], histPath);

            string rawNote = "After cleaning on AlicePC Serial Number ABC1234567890 - extra long trailing text that exceeds sixty chars";
            Assert.True(LaptopCheckupService.UpdateBenchmarkHistoryNote("mc1", rawNote, histPath, userNameOverride: "Alice", machineNameOverride: "AlicePC"));
            var loaded = LaptopCheckupService.LoadBenchmarkHistory(histPath).Single(e => e.Id == "mc1");
            Assert.NotNull(loaded.Note);
            Assert.True(loaded.Note!.Length <= 60);
            Assert.DoesNotContain("AlicePC", loaded.Note);
            Assert.DoesNotContain("ABC1234567890", loaded.Note);

            // SingleCore must NOT be promotable to the Cpu thermal baseline slot.
            Assert.False(LaptopCheckupService.PromoteHistoryEntryToBaseline("sc1", out _, histPath, basePath));
            Assert.Null(LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, basePath));

            Assert.True(LaptopCheckupService.PromoteHistoryEntryToBaseline("mc1", out var promotedSlot, histPath, basePath));
            Assert.Equal(ThermalBaselineSlot.Cpu, promotedSlot);
            Assert.Equal(2100, LaptopCheckupService.LoadThermalBaseline(ThermalBaselineSlot.Cpu, basePath)?.CpuMultiScore);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PassD_BenchmarkHistoryExport_IncludesGpuClockOcPresetNoteAndSanitizesCsvInjection()
    {
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        var entry = new BenchmarkHistoryEntry(
            "dg1", new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc), "SYN-MODEL",
            ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11, true, 120,
            null, null, null, 2400, null, 90, null, null, 75, 71, null, 102.0, null, 12,
            true, "HUNTER", "Excellent",
            MedianGpuClockMhz: 2180, GpuOcEnabled: true, GpuOcLabel: "+120/+350 MHz", PresetLabel: "Deep",
            Note: "=SUM(A1)");

        string expectedDeep = L.T("Глубокий", "Deep", "深度");
        string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, [entry]);
        Assert.Contains("GPU MHz", csv);
        Assert.Contains("▲ GPU +120/+350 MHz", csv);
        Assert.Contains("2180", csv);
        Assert.Contains(expectedDeep, csv);
        Assert.Contains("'=SUM(A1)", csv);

        string html = LaptopCheckupService.BuildBenchmarkHistoryHtml(state, [entry], userNameOverride: "tr", machineNameOverride: "td");
        Assert.Contains("<tr>", html);
        Assert.Contains("<td", html);
        Assert.Contains("2180", html);
        Assert.Contains("▲ GPU +120/+350 MHz", html);
        Assert.Contains(expectedDeep, html);
        Assert.Contains("=SUM(A1)", html);
    }

    [Fact]
    public void PassD_Step5Tables_CappedWidthAndChartLimit100LabelAndHistoryTabExist()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var prevDpi = ThemePalette.DpiScaleOverrideForTest;
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                try
                {
                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                    form.Size = new Size(1600, 960);
                    _ = form.Handle;
                    form.PerformLayout();
                    var controls = EnumerateControls(form).ToList();

                    var chkLimit = Assert.IsAssignableFrom<System.Windows.Forms.CheckBox>(controls.Single(c => c.Name == "chkSeriesLimit95"));
                    Assert.Contains("100 °C", chkLimit.Text);
                    Assert.True(
                        chkLimit.Text.Contains("Линия", StringComparison.OrdinalIgnoreCase)
                        || chkLimit.Text.Contains("line", StringComparison.OrdinalIgnoreCase)
                        || chkLimit.Text.Contains("线", StringComparison.OrdinalIgnoreCase),
                        $"Expected guide-line label on chkSeriesLimit95, got '{chkLimit.Text}'");

                    Assert.Contains(controls, c => c.Name == "btnStep5SubSummary");
                    Assert.Contains(controls, c => c.Name == "btnStep5SubHistory");
                    var dgv = Assert.IsAssignableFrom<System.Windows.Forms.DataGridView>(controls.Single(c => c.Name == "dgvThermalHistory"));
                    Assert.Equal(11, dgv.Columns.Count);
                    Assert.Contains(dgv.Columns.Cast<System.Windows.Forms.DataGridViewColumn>(), c => c.Name == "colHistCmp");
                    Assert.Contains(dgv.Columns.Cast<System.Windows.Forms.DataGridViewColumn>(), c => c.Name == "colHistCombo");
                    Assert.Contains(dgv.Columns.Cast<System.Windows.Forms.DataGridViewColumn>(), c => c.Name == "colHistCpuSc");
                    Assert.Contains(dgv.Columns.Cast<System.Windows.Forms.DataGridViewColumn>(), c => c.Name == "colHistTelemetry");

                    var pnlTel = controls.Single(c => c.Name == "pnlThermalTelemetryStats");
                    var pnlCmp = controls.Single(c => c.Name == "pnlModelBaselineCompare");
                    Assert.True(pnlTel.Width <= 760, $"Expected telemetry table card <= 760px, got {pnlTel.Width}px");
                    Assert.True(pnlCmp.Width <= 760, $"Expected compare table card <= 760px, got {pnlCmp.Width}px");
                }
                finally
                {
                    ThemePalette.DpiScaleOverrideForTest = prevDpi;
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void PassD1_SsdProbe_PortableModeUsesFixedSystemDisk_AndFormatsDriveAndCache()
    {
        string resolved = LaptopCheckupService.ResolveFixedDiskProbeDirectory(
            directoryOverride: null,
            isPortableOverride: true,
            dataDirOverride: @"Z:\FakeUsb\Data",
            tempDirOverride: Path.GetTempPath());

        Assert.False(resolved.StartsWith(@"Z:\FakeUsb", StringComparison.OrdinalIgnoreCase),
            $"Portable SSD probe must not target USB DataDir, got '{resolved}'");
        Assert.True(LaptopCheckupService.IsFixedDrivePath(resolved),
            $"Expected a DriveType.Fixed path, got '{resolved}'");

        var res = new SsdSpeedTestResult(
            ReadSpeedMbPerSec: 1850.5,
            TestedMegabytes: 64,
            DurationSeconds: 0.04,
            IsSlowWarning: false,
            SkippedReadOnly: false,
            Note: null,
            IsNvmeDrive: true,
            TestedDriveLetter: "C:",
            UsedBufferedFallback: true);
        string formatted = LaptopCheckupService.FormatSsdSpeedResult(res);
        Assert.Contains("C:", formatted);
        Assert.True(
            formatted.Contains("кэш", StringComparison.OrdinalIgnoreCase)
            || formatted.Contains("cache", StringComparison.OrdinalIgnoreCase)
            || formatted.Contains("缓存", StringComparison.OrdinalIgnoreCase),
            $"Expected OS cache note in '{formatted}'");
    }

    [Fact]
    public void PassD1_ResolveMaxPowerModeRawCode_SupportsThreeAndFiveModeHonor()
    {
        // 5-mode HONOR Win: UltimateHunter = 3 (NOT 4 SilentPerformance!)
        Assert.Equal((byte)3, LaptopCheckupWizardForm.ResolveMaxPowerModeRawCode(isFiveMode: true, hasDiscreteNvidiaGpu: true));
        // 3-mode HONOR with dGPU (e.g. DRA-XX): Hunter = 3
        Assert.Equal((byte)3, LaptopCheckupWizardForm.ResolveMaxPowerModeRawCode(isFiveMode: false, hasDiscreteNvidiaGpu: true));
        // 3-mode HONOR iGPU-only: Performance = 1
        Assert.Equal((byte)1, LaptopCheckupWizardForm.ResolveMaxPowerModeRawCode(isFiveMode: false, hasDiscreteNvidiaGpu: false));
    }

    [Fact]
    public void PassD1_ResolveComparisonBaselineSlots_AppliesHistoryOverrideForFullCombo()
    {
        var t0 = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        var store = new ThermalBaselineStore
        {
            Cpu = new ThermalBaselineRecord(t0, "SYN", 120, null, 82, null, null, null, true, LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 1500),
            Gpu = new ThermalBaselineRecord(t0, "SYN", 120, null, 0, null, null, null, true, LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 2000, PeakGpuTempC: 72),
            CpuAndGpu = new ThermalBaselineRecord(t0, "SYN", 120, null, 90, null, null, null, true, LoadProfile: ThermalLoadProfile.CpuAndGpu, CoolingScore: 84)
        };

        var gpuHist = new BenchmarkHistoryEntry(
            "g-hist", t0.AddDays(1), "SYN", ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11, true, 120,
            null, null, null, 2450, null, 91, null, null, 70, 68, null, 105.0, null, 12, true, "HUNTER", "OK");
        var resolvedGpu = LaptopCheckupWizardForm.ResolveComparisonBaselineSlots(store, gpuHist);
        Assert.Equal(1500, resolvedGpu.Cpu?.CpuScore);
        Assert.Equal(2450, resolvedGpu.Gpu?.GpuScore);
        Assert.Equal(84, resolvedGpu.Combo?.CoolingScore);
        // Promoted GPU-only history entry keeps PeakCpuTempC == 0 (rendered as "—", never real "0 °C").
        Assert.Equal(0, resolvedGpu.Gpu?.PeakCpuTempC);

        var cpuHist = new BenchmarkHistoryEntry(
            "c-hist", t0.AddDays(2), "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.AllCoreCooling, false, 120,
            300, 1800, 1750, null, null, 89, 80, 77, null, null, 58.0, null, 3.4, 15, true, "HUNTER", "OK");
        var resolvedCpu = LaptopCheckupWizardForm.ResolveComparisonBaselineSlots(store, cpuHist);
        Assert.Equal(1750, resolvedCpu.Cpu?.CpuScore);
        Assert.Equal(2000, resolvedCpu.Gpu?.GpuScore);
        Assert.Equal(84, resolvedCpu.Combo?.CoolingScore);
    }

    [Fact]
    public void PassD1_Step5PerformanceChart_UsesWorkUnitsSeriesLabel_AndNoZeroPeakCpuInTable()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var prevDpi = ThemePalette.DpiScaleOverrideForTest;
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                try
                {
                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                    form.Show();
                    try
                    {
                        var controls = EnumerateControls(form).ToList();
                        var btnPerf = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnChartModePerf"));
                        btnPerf.PerformClick();

                        var chkGpuPerf = Assert.IsType<System.Windows.Forms.CheckBox>(EnumerateControls(form).Single(c => c.Name == "chkSeriesGpuPerf"));
                        Assert.DoesNotContain("FPS", chkGpuPerf.Text, StringComparison.OrdinalIgnoreCase);

                        var tblCmp = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(EnumerateControls(form).Single(c => c.Name == "tblModelBaselineCompare"));
                        for (int r = 1; r < tblCmp.RowCount; r++)
                        {
                            var basCell = tblCmp.GetControlFromPosition(2, r) as System.Windows.Forms.Label;
                            Assert.NotEqual("0 °C", basCell?.Text);
                        }
                    }
                    finally
                    {
                        form.Hide();
                    }
                }
                finally
                {
                    ThemePalette.DpiScaleOverrideForTest = prevDpi;
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<System.Windows.Forms.Control> EnumerateControls(System.Windows.Forms.Control root)
    {
        foreach (System.Windows.Forms.Control child in root.Controls)
        {
            yield return child;
            foreach (var sub in EnumerateControls(child))
                yield return sub;
        }
    }

    // ---------- Pass D2: UX copy gate, short Single-Core preset, Step 5 empty state, delete confirm, DPI, hover label ----------

    [Fact]
    public void PassD2_UserFacingStrings_NoInternalTagsOrJargon()
    {
        string[] forbidden = ["(B2+B6)", "(B6)", "Эталон B6", "Baseline B6", "温度基准 B6", "DDRS", "DwmFlush", "sig = null", "HMAC-SHA256", "S0→S4", "PCIe ASPM"];
        ForAllLanguages(lang =>
        {
            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
            var baseRec = new ThermalBaselineRecord(
                DateTime.UtcNow.AddDays(-7), "SYN", 120, 42, 78, 40, 3000, 3000, true,
                LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 1500, CoolingScore: 86);
            var state = new LaptopCheckupState(snap)
            {
                ThermalResult = LaptopCheckupService.CreateSyntheticThermalResultForTest(),
                ThermalDelta = new ThermalDeltaResult(ThermalDeltaVerdict.Normal, 0, 0, baseRec, 78, 42)
            };
            string plain = LaptopCheckupService.BuildPlainTextReport(state, "Alice", "LAB-PC");
            string html = LaptopCheckupService.BuildHtmlReport(state, "Alice", "LAB-PC");
            string health = HardwareHealthCheckService.FormatReport(snap.HardwareHealth);
            foreach (string token in forbidden)
            {
                Assert.DoesNotContain(token, plain, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(token, html, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(token, health, StringComparison.OrdinalIgnoreCase);
            }

            Exception? staError = null;
            var t = new Thread(() =>
            {
                try
                {
                    using var healthDlg = HardwareHealthCheckService.BuildDialogForTest();
                    string healthUi = string.Join("\n", EnumerateControls(healthDlg).Select(c => c.Text));
                    Assert.DoesNotContain("(B2+B6)", healthUi, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("(B6)", healthUi, StringComparison.OrdinalIgnoreCase);

                    using var step0 = LaptopCheckupWizardForm.BuildDialogForTest(0, seedStep5Results: false);
                    string step0Ui = string.Join("\n", EnumerateControls(step0).Select(c => c.Text));
                    Assert.DoesNotContain("PnP", step0Ui, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("DDRS", step0Ui, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("TBW", step0Ui, StringComparison.OrdinalIgnoreCase);

                    using var step1 = LaptopCheckupWizardForm.BuildDialogForTest(1, seedStep5Results: false);
                    string step1Ui = string.Join("\n", EnumerateControls(step1).Select(c => c.Text));
                    Assert.DoesNotContain("DwmFlush", step1Ui, StringComparison.OrdinalIgnoreCase);

                    using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(hmacKeyOverride: "");
                    string lbUi = string.Join("\n", EnumerateControls(lbDlg).Where(c => c is System.Windows.Forms.Label).Select(c => c.Text));
                    Assert.DoesNotContain("sig = null", lbUi, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("HMAC-SHA256", lbUi, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) { staError = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (staError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
        });
    }

    [Fact]
    public void PassD2_SingleCorePreset_IsShort35s_AndCompatibleWithBenchV4()
    {
        var sc = LaptopCheckupService.SingleCorePreset;
        Assert.Equal(10, sc.WarmupSeconds);
        Assert.Equal(25, sc.MeasureSeconds);
        Assert.Equal(0, sc.CoolDownSeconds);
        Assert.Equal(35, sc.WarmupSeconds + sc.MeasureSeconds + sc.CoolDownSeconds);
        Assert.Equal(1, LaptopCheckupService.CurrentBenchVersion);
        Assert.Equal(sc, LaptopCheckupService.ResolvePresetForMode(BenchmarkRunMode.SingleCore, isDeep: false));
        Assert.Equal(sc, LaptopCheckupService.ResolvePresetForMode(BenchmarkRunMode.SingleCore, isDeep: true));
        Assert.Equal(LaptopCheckupService.StandardPreset, LaptopCheckupService.ResolvePresetForMode(BenchmarkRunMode.MultiCore, isDeep: false));
        Assert.Equal(LaptopCheckupService.DeepPreset, LaptopCheckupService.ResolvePresetForMode(BenchmarkRunMode.MultiCore, isDeep: true));

        // v1.7.7 unified measurement standard: cmbThermalDuration removed from UI; verify mode tiles switch cleanly.
        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                using var form = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: false, runMode: BenchmarkRunMode.MultiCore);
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                try
                {
                    var controls = EnumerateControls(form).ToList();
                    var modeTiles = controls.OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().ToDictionary(t => t.Mode);
                    Assert.DoesNotContain(controls, c => c.Name == "cmbThermalDuration");
                    Assert.True(modeTiles.ContainsKey(BenchmarkRunMode.ComboSequential));
                    Assert.True(modeTiles.ContainsKey(BenchmarkRunMode.SingleCore));
                    Assert.True(modeTiles.ContainsKey(BenchmarkRunMode.MultiCore));

                    modeTiles[BenchmarkRunMode.SingleCore].TriggerClickForTest();
                    Assert.True(modeTiles[BenchmarkRunMode.SingleCore].Selected);

                    modeTiles[BenchmarkRunMode.MultiCore].TriggerClickForTest();
                    Assert.True(modeTiles[BenchmarkRunMode.MultiCore].Selected);
                }
                finally
                {
                    form.Close();
                }
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void PassD2_Step5EmptyState_CleanBeforeFirstRun_AndVisibleAfterRun()
    {
        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                ForAllLanguages(_ =>
                {
                    using var idleForm = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: false);
                    idleForm.ShowInTaskbar = false;
                    idleForm.Opacity = 0;
                    idleForm.Show();
                    try
                    {
                        var controls = EnumerateControls(idleForm).ToList();
                        Assert.True(controls.Single(c => c.Name == "lblStep5EmptyHint").Visible);
                        Assert.False(controls.Single(c => c.Name == "pnlThermalTablesPair").Visible);
                        Assert.True(controls.Single(c => c.Name == "pnlLeaderboardHero").Visible);
                        Assert.True(controls.Single(c => c.Name == "btnThermalOpenLeaderboard").Enabled);
                    }
                    finally { idleForm.Close(); }

                    using var doneForm = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                    doneForm.ShowInTaskbar = false;
                    doneForm.Opacity = 0;
                    doneForm.Show();
                    try
                    {
                        var controls = EnumerateControls(doneForm).ToList();
                        Assert.False(controls.Single(c => c.Name == "lblStep5EmptyHint").Visible);
                        Assert.True(controls.Single(c => c.Name == "pnlThermalTablesPair").Visible);
                        Assert.True(controls.Single(c => c.Name == "pnlLeaderboardHero").Visible);
                    }
                    finally { doneForm.Close(); }
                });
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void PassD2_HoverCardPeripheralLabel_AndStep6DisabledSubmitHint()
    {
        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                ForAllLanguages(_ =>
                {
                    using var btOnly = TrayHoverCardPopup.CreateForLayoutTest(
                        withActiveTimers: false,
                        bluetoothDevicesOverride: [new BluetoothBatteryDevice("BT1", "Buds", 80, BluetoothDeviceKind.Headphones, Transport: WirelessDeviceTransport.Bluetooth)]);
                    Assert.Contains(EnumerateControls(btOnly).OfType<System.Windows.Forms.Label>(), l => l.Text == "Bluetooth:");

                    using var mixed = TrayHoverCardPopup.CreateForLayoutTest(
                        withActiveTimers: false,
                        bluetoothDevicesOverride: [new BluetoothBatteryDevice("USB1", "MX Mouse", 65, BluetoothDeviceKind.Mouse, Transport: WirelessDeviceTransport.UsbHidPlusPlus)]);
                    Assert.Contains(EnumerateControls(mixed).OfType<System.Windows.Forms.Label>(), l => l.Text == L.T("Периферия:", "Peripherals:", "外设:"));

                    using var step6 = LaptopCheckupWizardForm.BuildDialogForTest(5, seedStep5Results: false);
                    var step6Controls = EnumerateControls(step6).ToList();
                    var btnSubmit = Assert.IsType<System.Windows.Forms.Button>(step6Controls.Single(c => c.Name == "btnReportSubmitLeaderboard"));
                    Assert.False(btnSubmit.Enabled);
                    var hint = Assert.IsType<System.Windows.Forms.Label>(step6Controls.Single(c => c.Name == "lblReportLeaderboardHint"));
                    Assert.False(string.IsNullOrWhiteSpace(hint.Text));
                });
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    // ---------- Header pills, smart non-scrolling event bar, constructors (checkup/benchmark + Deck constructor in Service) ----------

    [Fact]
    public void TrayHeader_DismissAndSnoozeHelpers_RoundTripAndExpire()
    {
        var t0 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        Assert.Empty(HardwareSettings.ParseDismissedTickerIds(null));
        var set = HardwareSettings.ParseDismissedTickerIds("tip_a ; tip_b;TIP_A");
        Assert.Equal(2, set.Count);
        Assert.Contains("tip_a", set);
        Assert.Contains("tip_b", set);

        long future = (t0 + TimeSpan.FromHours(12)).ToUnixTimeSeconds();
        long past = (t0 - TimeSpan.FromMinutes(1)).ToUnixTimeSeconds();
        var snoozed = HardwareSettings.ParseSnoozedTickerMap($"upd:1.8.0={future};old={past}", t0);
        Assert.True(snoozed.ContainsKey("upd:1.8.0"));
        Assert.False(snoozed.ContainsKey("old"));
    }

    [Fact]
    public void TrayHeader_FourModes_PillToggle_AndSmartEventBarDismissCollapse()
    {
        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                var quick = new List<StyledTrayMenuPopup.QuickHeaderItem>
                {
                    new("circle_search", "OCR", static () => { }, IsActive: false),
                    new("live_mini_monitor", "Monitor", static () => { }, IsActive: true)
                };
                var pills = new List<StyledTrayMenuPopup.StatusPillItem>
                {
                    new("keep_awake", "☕ 45m", "Keep awake", static () => { }),
                    new("mic_muted", "🎤 Muted", "Mic muted", static () => { }, IsWarning: true)
                };
                var entries = new List<CapturedTrayMenuEntry>
                {
                    new("Item 1", true, false, false, static () => { }, null, null)
                };
                var dismissed = new List<string>();
                var tickers = new List<StyledTrayMenuPopup.TickerItem>
                {
                    new("Tip A", static () => { }, Id: "tip_a", Priority: StyledTrayMenuPopup.TickerPriority.Tip, CanDismiss: true),
                    new("Warn B", static () => { }, IsWarning: true, Id: "warn_b", Priority: StyledTrayMenuPopup.TickerPriority.Warning, CanDismiss: true, SnoozeOnDismiss: true)
                };

                // IconsAndPillsToggle: shows icons + ● 2 badge, swaps cleanly to pills and back.
                using (var p = new StyledTrayMenuPopup(
                    quick, tickers, entries, static () => { }, static () => { }, static () => { }, true, static () => { }, null,
                    headerMode: HardwareSettings.TrayHeaderMode.IconsAndPillsToggle,
                    statusPills: pills,
                    onDismissTicker: it => dismissed.Add(it.Id ?? "")))
                {
                    _ = p.Handle;
                    p.Show();
                    try
                    {
                        Assert.True(p.PillToggleBadgeVisibleForTest);
                        Assert.False(p.IsShowingPillsForTest);
                        p.ToggleHeaderPillsForTest();
                        Assert.True(p.IsShowingPillsForTest);
                        p.ToggleHeaderPillsForTest();
                        Assert.False(p.IsShowingPillsForTest);

                        Assert.True(p.TickerVisibleForTest);
                        Assert.Equal("Tip A", p.CurrentTickerTextForTest);
                        p.StepTickerForTest(+1);
                        Assert.Equal("Warn B", p.CurrentTickerTextForTest);
                        p.DismissCurrentTickerForTest();
                        Assert.Equal(1, p.TickerCountForTest);
                        p.DismissCurrentTickerForTest();
                        Assert.Equal(0, p.TickerCountForTest);
                        Assert.False(p.TickerVisibleForTest);
                        Assert.Equal(["warn_b", "tip_a"], dismissed);
                    }
                    finally { p.Close(); }
                }

                // IconsOnly: no pill toggle badge.
                using (var p = new StyledTrayMenuPopup(
                    quick, [], entries, static () => { }, static () => { }, static () => { }, true, static () => { }, null,
                    headerMode: HardwareSettings.TrayHeaderMode.IconsOnly,
                    statusPills: pills))
                {
                    _ = p.Handle;
                    Assert.False(p.PillToggleBadgeVisibleForTest);
                    Assert.False(p.IsShowingPillsForTest);
                    Assert.False(p.TickerVisibleForTest);
                }

                // PillsOnly: shows pills when active; collapses when empty.
                using (var p = new StyledTrayMenuPopup(
                    quick, [], entries, static () => { }, static () => { }, static () => { }, true, static () => { }, null,
                    headerMode: HardwareSettings.TrayHeaderMode.PillsOnly,
                    statusPills: pills))
                {
                    _ = p.Handle;
                    Assert.True(p.IsShowingPillsForTest);
                }
                using (var p = new StyledTrayMenuPopup(
                    quick, [], entries, static () => { }, static () => { }, static () => { }, true, static () => { }, null,
                    headerMode: HardwareSettings.TrayHeaderMode.PillsOnly,
                    statusPills: []))
                {
                    _ = p.Handle;
                    Assert.False(p.IsShowingPillsForTest);
                    Assert.False(p.PillToggleBadgeVisibleForTest);
                }

                // Hidden: neither icons nor pills shown.
                using (var p = new StyledTrayMenuPopup(
                    quick, [], entries, static () => { }, static () => { }, static () => { }, true, static () => { }, null,
                    headerMode: HardwareSettings.TrayHeaderMode.Hidden,
                    statusPills: pills))
                {
                    _ = p.Handle;
                    Assert.False(p.IsShowingPillsForTest);
                    Assert.False(p.PillToggleBadgeVisibleForTest);
                }
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void Constructors_IncludeLaptopCheckupAndBenchmark_InBothTrayAndDeck()
    {
        ForAllLanguages(_ =>
        {
            var deckIds = DeckLayoutSettings.GetAvailableDeckActions(DeckLayoutSettings.DeckSupportSnapshot.AllSupported)
                .Select(a => a.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("laptop_checkup", deckIds);
            Assert.Contains("open_benchmark", deckIds);

            var quickIds = TrayMenuVisibility.QuickHeaderOptions
                .Select(o => o.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("laptop_checkup", quickIds);
            Assert.Contains("open_benchmark", quickIds);
        });
    }

    [Fact]
    public void HelpDialog_CompactBatteryStar_AllSupportVisible_AndNoDuplicateBackupOrReport()
    {
        var now = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(ExtendedTools.NeedsBatteryCalibrationStar(null, now));
        Assert.True(ExtendedTools.NeedsBatteryCalibrationStar(now.AddDays(-120), now));
        Assert.True(ExtendedTools.NeedsBatteryCalibrationStar(now.AddDays(-90), now));
        Assert.False(ExtendedTools.NeedsBatteryCalibrationStar(now.AddDays(-30), now));
        Assert.False(ExtendedTools.NeedsBatteryCalibrationStar(now.AddDays(5), now));

        ForAllLanguages(_ =>
        {
            Assert.Contains("82%", ExtendedTools.FormatCompactBatteryHelpLine(82, 242));
            Assert.Contains("242", ExtendedTools.FormatCompactBatteryHelpLine(82, 242));
            Assert.DoesNotContain("·", ExtendedTools.FormatCompactBatteryHelpLine(82, null));
        });

        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    using var dlg = ExtendedTools.BuildInfoAndHelpFormForTest();
                    _ = dlg.Handle;
                    var controls = EnumerateControls(dlg).ToList();
                    Assert.Contains(controls, c => c.Name == "lblHelpBatteryCompact");
                    Assert.Contains(controls, c => c.Name == "btnHelpBatteryCard");
                    Assert.Contains(controls, c => c.Name == "btnHelpTheme");
                    Assert.Contains(controls, c => c.Name == "btnHelpLang");
                    Assert.Contains(controls, c => c.Name == "btnHelpElevated");
                    Assert.Contains(controls, c => c.Name == "btnHelpChangelog");
                    Assert.Contains(controls, c => c.Name == "btnHelpCopyDiagnostics");

                    string allText = string.Join("\n", controls.Select(c => c.Text));
                    Assert.Contains("CloudTips", allText);
                    Assert.Contains("Telegram Tribute", allText);
                    Assert.Contains(L.T("Tribute Web", "Tribute Web", "Tribute 网页版"), allText);
                    Assert.DoesNotContain("batteryreport", allText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(L.T("Экспорт / импорт настроек", "Export / Import settings", "导出 / 导入设置"), allText);
                });
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void RetroLeversAndLatch_ScaleProportionallyAcrossDpi()
    {
        float? prev = ThemePalette.DpiScaleOverrideForTest;
        try
        {
            ThemePalette.DpiScaleOverrideForTest = 1.0f;
            using (var lever1 = new RetroLeverControl())
            using (var latch1 = new RetroLatchButton())
            {
                Assert.Equal(new Size(21, 34), lever1.Size);
                Assert.Equal(new Size(36, 34), latch1.Size);
            }

            ThemePalette.DpiScaleOverrideForTest = 2.0f;
            using (var lever2 = new RetroLeverControl())
            using (var latch2 = new RetroLatchButton())
            {
                Assert.Equal(new Size(42, 68), lever2.Size);
                Assert.Equal(new Size(72, 68), latch2.Size);
            }
        }
        finally
        {
            ThemePalette.DpiScaleOverrideForTest = prev;
        }
    }

    [Fact]
    public void FinalAuditPolish_DdcClamshell_DiagTempPath_CsvNoEnums_AndNoPnpJargon()
    {
        // DDC/CI must probe a single monitor when the built-in panel is inactive (closed lid / external-only).
        Assert.True(DdcBrightnessController.ShouldProbeScreenForExternalBrightness(isPrimary: true, screenCount: 1, builtInDisplayActive: false));
        Assert.False(DdcBrightnessController.ShouldProbeScreenForExternalBrightness(isPrimary: true, screenCount: 1, builtInDisplayActive: true));
        Assert.True(DdcBrightnessController.ShouldProbeScreenForExternalBrightness(isPrimary: true, screenCount: 2, builtInDisplayActive: true));
        Assert.False(DdcBrightnessController.ShouldProbeScreenForExternalBrightness(isPrimary: true, screenCount: 0, builtInDisplayActive: false));

        // Elevated diagnostics CLI accepts only direct magictray-diag-*.txt children of %TEMP%.
        string tempRoot = Path.Combine(Path.GetTempPath(), "mt-diag-unit-root");
        Assert.True(SettingsBackupService.IsSafeAdminDiagnosticsOutputPath(Path.Combine(tempRoot, "magictray-diag-1234.txt"), tempRoot));
        Assert.False(SettingsBackupService.IsSafeAdminDiagnosticsOutputPath(Path.Combine(tempRoot, "other.txt"), tempRoot));
        Assert.False(SettingsBackupService.IsSafeAdminDiagnosticsOutputPath(Path.Combine(tempRoot, "magictray-diag-1234.exe"), tempRoot));
        Assert.False(SettingsBackupService.IsSafeAdminDiagnosticsOutputPath(Path.Combine(tempRoot, "sub", "magictray-diag-1234.txt"), tempRoot));
        Assert.False(SettingsBackupService.IsSafeAdminDiagnosticsOutputPath(Path.Combine(tempRoot, "..", "magictray-diag-1234.txt"), tempRoot));

        // CSV history export must use human-readable profile labels instead of raw C# enum names.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap);
        var entries = new List<BenchmarkHistoryEntry>
        {
            new("e1", DateTime.UtcNow, "SYN", ThermalBaselineSlot.Cpu, ThermalLoadProfile.AllCoreCooling, true, 120,
                1500, 14000, 11000, null, null, 80, 76, null, null, null, 60.0, null, 3.6, 15, true, "HUNTER", "OK"),
            new("e2", DateTime.UtcNow, "SYN", ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11, true, 120,
                null, null, null, 1800, null, 70, null, null, 72, 68, null, 95.0, null, 10, true, "HUNTER", "OK")
        };
        ForAllLanguages(_ =>
        {
            string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, entries, "Alice", "LAB-PC");
            Assert.DoesNotContain("AllCoreCooling", csv);
            Assert.DoesNotContain("GpuD3d11", csv);
            Assert.DoesNotContain("PnP", GpuController.FormatPnpProblemCode(99), StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Decisions1A2A_DdcResumeRetry_AndSsdBusResolver()
    {
        // DDC/CI post-resume pause suppresses commands immediately after wake and lifts after PostResumePauseMs.
        long baseTick = 100_000;
        DdcBrightnessController.NoteSystemResume(baseTick);
        Assert.True(DdcBrightnessController.IsInPostResumePause(baseTick + 1_000));
        Assert.False(DdcBrightnessController.IsInPostResumePause(baseTick + DdcBrightnessController.PostResumePauseMs + 1));

        // Transient retry executes up to 3 attempts after pause lifts.
        DdcBrightnessController.NoteSystemResume(Environment.TickCount64 - DdcBrightnessController.PostResumePauseMs - 1000);
        int tries = 0;
        Assert.True(DdcBrightnessController.ExecuteWithTransientRetry(() => ++tries >= 3, maxAttempts: 3, delayMs: 0));
        Assert.Equal(3, tries);

        // Single-disk bus lookup directly honors the disk's BusType without guessing.
        Assert.False(LaptopCheckupService.ResolveIsNvmeForProbeDirectory("C:\\", [new("SATA SSD", "OK", false, BusType: "SATA")]));
        Assert.True(LaptopCheckupService.ResolveIsNvmeForProbeDirectory("C:\\", [new("NVMe SSD", "OK", false, BusType: "NVMe")]));
        Assert.False(LaptopCheckupService.ResolveIsNvmeForProbeDirectory("C:\\", []));
    }

    [Fact]
    public void VariantA_UpdaterSecurity_TrustedHosts_AndTargetPinning()
    {
        Assert.True(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://github.com/Beskrov/MagicTray/releases/download/v1.7.0/MagicTray.exe")));
        Assert.True(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://api.github.com/repos/Beskrov/MagicTray/releases/latest")));
        Assert.True(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://objects.githubusercontent.com/github-production-release-asset/123")));
        Assert.True(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://release-assets.githubusercontent.com/asset/123")));

        Assert.False(ApplicationUpdateService.IsTrustedReleaseUri(null));
        Assert.False(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("http://github.com/Beskrov/MagicTray/releases/latest")));
        Assert.False(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://evil.example.com/MagicTray.exe")));
        Assert.False(ApplicationUpdateService.IsTrustedReleaseUri(new Uri("https://github.com.evil.com/MagicTray.exe")));

        string root = Path.Combine(Path.GetTempPath(), $"mt-va-upd-{Guid.NewGuid():N}");
        string otherDir = Path.Combine(Path.GetTempPath(), $"mt-va-upd-other-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(otherDir);
        try
        {
            string newExe = Path.Combine(root, "new.exe");
            string targetExe = Path.Combine(root, "MagicTray.exe");
            string backupExe = Path.Combine(root, "MagicTray.exe.old");
            string foreignBackup = Path.Combine(otherDir, "MagicTray.exe.old");
            byte[] payload = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00];
            File.WriteAllBytes(newExe, payload);
            File.WriteAllBytes(targetExe, [0x4D, 0x5A, 0x01, 0x02]);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));

            // Mismatched expectedTargetPath must be rejected.
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(
                newExe, targetExe, backupExe, sha, expectedTargetPath: Path.Combine(otherDir, "Other.exe")));

            // Backup outside target directory must be rejected.
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(
                newExe, targetExe, foreignBackup, sha, expectedTargetPath: targetExe));

            // Exact target + same-dir .old backup + matching SHA succeeds.
            Assert.True(ApplicationUpdateService.ReplaceBinaryCore(
                newExe, targetExe, backupExe, sha, expectedTargetPath: targetExe));
            Assert.Equal(payload, File.ReadAllBytes(targetExe));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
            try { Directory.Delete(otherDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VariantA_PortableIsolation_CorruptJsonBakRecovery_TrayPromote_Hwinfo_AndExportKeys()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt-va-port-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string primaryPath = Path.Combine(tempDir, AppSettingsStore.PortableSettingsFileName);
            string bakPath = primaryPath + ".bak";

            var validDoc = new PortableSettingsDocument();
            validDoc.Values["UiLanguage"] = new PortableSettingEntry { Kind = "String", Value = "en" };
            File.WriteAllText(bakPath, AppSettingsStore.SerializePortableDocument(validDoc));
            File.WriteAllText(primaryPath, "{ corrupt-json-truncated");

            using (AppSettingsStore.UsePortableScopeForTest(primaryPath, isPortable: true))
            {
                Assert.Equal("en", AppSettingsStore.GetString("UiLanguage"));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        Assert.False(StartupManager.TryPromoteCurrentTrayIcon(isPortableOverride: true));
        Assert.False(HwinfoSensorExportService.ShouldExport(
            featureEnabled: true, safeModeAllowed: true, pausedByBatterySaver: false, isPortable: true));
        Assert.True(HwinfoSensorExportService.ShouldExport(
            featureEnabled: true, safeModeAllowed: true, pausedByBatterySaver: false, isPortable: false));

        Assert.True(PortableExportService.IsSafePortableRegistryKey("TrayHeaderMode"));
        Assert.True(PortableExportService.IsSafePortableRegistryKey("DisplayAutoToneEnabled"));
        Assert.True(PortableExportService.IsSafePortableRegistryKey("PeripheralBatteryBackgroundPollEnabled"));
    }

    [Fact]
    public void VariantA_DriverTransfer_SafeTempResultPath_AndSharedDiagnosticsSanitizer()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "mt-drv-unit-root");
        Assert.True(DriverTransferService.IsSafeResultPath(Path.Combine(tempRoot, "magictray-drv-abc123.json"), tempRoot));
        Assert.False(DriverTransferService.IsSafeResultPath(@"C:\ProgramData\MagicTray\driver-transfer.json", tempRoot));
        Assert.False(DriverTransferService.IsSafeResultPath(Path.Combine(tempRoot, "other.json"), tempRoot));
        Assert.False(DriverTransferService.IsSafeResultPath(Path.Combine(tempRoot, "sub", "magictray-drv-abc123.json"), tempRoot));
        Assert.False(DriverTransferService.IsSafeResultPath(Path.Combine(tempRoot, "..", "magictray-drv-abc123.json"), tempRoot));

        string sanitized = SettingsBackupService.SanitizeDiagnosticsLine(
            "Host=192.168.10.42 MAC=AA:BB:CC:DD:EE:FF Guid={12345678-1234-1234-1234-1234567890AB} SerialNumber: SN9876543210");
        Assert.DoesNotContain("192.168.10.42", sanitized);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("12345678-1234-1234-1234-1234567890AB", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SN9876543210", sanitized);
    }

    [Fact]
    public void VariantA_DisplayColorTone_HdrBlocksAutoTone_AndExitResetsGammaWithoutShadowBoost()
    {
        bool prevAuto = HardwareSettings.DisplayAutoToneEnabled;
        int prevKelvin = HardwareSettings.DisplayColorTempKelvin;
        var prevHdrOverride = DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest;
        var prevApplyOverride = DisplayColorToneController.ApplyCombinedOverrideForTest;
        try
        {
            HardwareSettings.DisplayAutoToneEnabled = false;
            HardwareSettings.DisplayColorTempKelvin = DisplayColorToneController.StandardKelvin;
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = () => true;

            string? hdrNote = null;
            bool enabled = DisplayColorToneController.Instance.SetAutoToneEnabled(true, m => hdrNote = m);
            Assert.False(enabled);
            Assert.False(HardwareSettings.DisplayAutoToneEnabled);
            Assert.False(string.IsNullOrWhiteSpace(hdrNote));

            // Now apply manual warm tone in SDR (ShadowBoost stays Off) and verify ResetToStandardOnExit restores 6500K.
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = () => false;
            var calls = new List<(ShadowBoostLevel Level, int Kelvin)>();
            DisplayColorToneController.ApplyCombinedOverrideForTest = (lvl, k, _, _) =>
            {
                calls.Add((lvl, k));
                return true;
            };

            Assert.True(DisplayColorToneController.SetManualKelvin(5500, notify: null, silent: true));
            calls.Clear();
            DisplayColorToneController.ResetToStandardOnExit();
            Assert.Contains(calls, c => c.Level == ShadowBoostLevel.Off && c.Kelvin == DisplayColorToneController.StandardKelvin);
        }
        finally
        {
            DisplayColorToneController.IsBuiltInHdrActiveOverrideForTest = prevHdrOverride;
            DisplayColorToneController.ApplyCombinedOverrideForTest = prevApplyOverride;
            HardwareSettings.DisplayAutoToneEnabled = prevAuto;
            HardwareSettings.DisplayColorTempKelvin = prevKelvin;
        }
    }

    [Fact]
    public void VariantA_ClamshellSingleExternalClosedLid_AndDdcSkipsBuiltInScreen()
    {
        Assert.True(ClamshellService.ShouldActivateClamshell(
            featureEnabled: true, onAc: true, screenCount: 1, builtInDisplayActive: false));
        Assert.False(ClamshellService.ShouldActivateClamshell(
            featureEnabled: true, onAc: true, screenCount: 1, builtInDisplayActive: true));
        Assert.False(ClamshellService.ShouldActivateClamshell(
            featureEnabled: true, onAc: true, screenCount: 1, builtInDisplayActive: null));
        Assert.False(ClamshellService.ShouldActivateClamshell(
            featureEnabled: true, onAc: false, screenCount: 1, builtInDisplayActive: false));
        Assert.True(ClamshellService.ShouldSuppressFingerprintWake(
            clamshellEnabled: true, disableFingerprintEnabled: true, onAc: true, isLidClosed: true, screenCount: 1, builtInDisplayActive: false));

        Assert.True(DdcBrightnessController.IsBuiltInDisplayScreen(@"\\.\DISPLAY1", @"\\.\DISPLAY1", builtInDisplayActive: true));
        Assert.False(DdcBrightnessController.IsBuiltInDisplayScreen(@"\\.\DISPLAY2", @"\\.\DISPLAY1", builtInDisplayActive: true));
        Assert.False(DdcBrightnessController.IsBuiltInDisplayScreen(@"\\.\DISPLAY1", @"\\.\DISPLAY1", builtInDisplayActive: false));
    }

    [Fact]
    public void VariantA_GpuD3d11CooldownFromGpuTemp_AndSingleCorePreservesMultiCoreSlot()
    {
        // Build GPU-only samples: CPU stays idle at 52C, GPU heats to 74C and cools to 54C (20C drop).
        var goodGpuSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 30; s++)
            goodGpuSamples.Add(new ThermalSamplePoint(s, false, CpuTempC: 52, CpuWatts: 10.0, CpuGhz: 1.2, CpuLoadPercent: 12,
                Fan1Rpm: 3200, Fan2Rpm: 3200, FanPwmPercent: 60, RamTempC: 44, BatteryWatts: 0, InstantMopsPerSec: 0,
                GpuTempC: 74, GpuWatts: 95.0, GpuFps: 90.0, GpuWorkUnitsPerSec: 120.0));
        for (int s = 31; s <= 55; s++)
            goodGpuSamples.Add(new ThermalSamplePoint(s, true, CpuTempC: 52, CpuWatts: 8.0, CpuGhz: 1.1, CpuLoadPercent: 5,
                Fan1Rpm: 2500, Fan2Rpm: 2500, FanPwmPercent: 45, RamTempC: 42, BatteryWatts: 0, InstantMopsPerSec: 0,
                GpuTempC: Math.Max(54, 74 - (s - 30))));

        var goodRes = LaptopCheckupService.AnalyzeCoolingSamples(
            goodGpuSamples, ThermalLoadProfile.GpuD3d11, targetLoadSec: 30, targetCoolDownSec: 25,
            onAcStart: true, onAcEnd: true, batStartPct: 100, batEndPct: 100,
            completedFullDuration: true, thermalAutoStopped: false, gpuPowerLimitWatts: 100.0);

        Assert.Equal(20, goodRes.CoolDownDropC);
        Assert.Equal(CoolingVerdict.Excellent, goodRes.Verdict);
        Assert.True(goodRes.CoolingScore is >= 95);

        // Poor GPU cool-down (74C -> 70C, only 4C drop over 25s) must penalize CoolingScore.
        var poorGpuSamples = goodGpuSamples.Select(pt => pt.IsCoolDown ? pt with { GpuTempC = 70 } : pt).ToList();
        var poorRes = LaptopCheckupService.AnalyzeCoolingSamples(
            poorGpuSamples, ThermalLoadProfile.GpuD3d11, targetLoadSec: 30, targetCoolDownSec: 25,
            onAcStart: true, onAcEnd: true, batStartPct: 100, batEndPct: 100,
            completedFullDuration: true, thermalAutoStopped: false, gpuPowerLimitWatts: 100.0);

        Assert.Equal(4, poorRes.CoolDownDropC);
        Assert.True(poorRes.CoolingScore < goodRes.CoolingScore);

        // Single-Core run must enrich an existing Multi-Core session slot without overwriting Multi-Core or CoolingScore.
        var multiExisting = goodRes with
        {
            LoadProfile = ThermalLoadProfile.AllCoreCooling,
            DurationSeconds = 120,
            CpuSingleScore = null,
            CpuMultiScore = 18000,
            CpuScore = 18000,
            GpuScore = null,
            ComboScore = null,
            CoolingScore = 92
        };
        var singleIncoming = multiExisting with
        {
            LoadProfile = ThermalLoadProfile.SingleCore,
            DurationSeconds = 35,
            CpuSingleScore = 2400,
            CpuMultiScore = null,
            CpuScore = 2400,
            CoolingScore = null
        };

        var merged = LaptopCheckupService.MergeThermalSlotResult(multiExisting, singleIncoming);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, merged.LoadProfile);
        Assert.Equal(120, merged.DurationSeconds);
        Assert.Equal(18000, merged.CpuMultiScore);
        Assert.Equal(2400, merged.CpuSingleScore);
        Assert.Equal(92, merged.CoolingScore);
        Assert.Equal(LaptopCheckupService.ComputeCompositeCpuScore(2400, 18000), merged.CpuScore);

        // Cancelled Single-Core must leave existing Multi-Core completely untouched.
        var cancelledSingle = singleIncoming with { CompletedFullDuration = false };
        Assert.Same(multiExisting, LaptopCheckupService.MergeThermalSlotResult(multiExisting, cancelledSingle));
    }

    [Fact]
    public void VariantA_BuildWorkflowPassesHmacSecret_AndCoreGroupTooltipsHaveNoJargon()
    {
        // Locate .github/workflows/build.yml walking up from test binary directory.
        string? dir = AppContext.BaseDirectory;
        string? workflowPath = null;
        for (int i = 0; i < 8 && !string.IsNullOrWhiteSpace(dir); i++)
        {
            string candidate = Path.Combine(dir, ".github", "workflows", "build.yml");
            if (File.Exists(candidate))
            {
                workflowPath = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(workflowPath);
        string yml = File.ReadAllText(workflowPath!);
        Assert.Contains("MAGIC_TRAY_LEADERBOARD_HMAC_KEY: ${{ secrets.MAGIC_TRAY_LEADERBOARD_HMAC_KEY }}", yml);

        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var riskHealth = snap.HardwareHealth with
        {
            RamTempC = 75,
            DeviceErrors = [new HardwareHealthCheckService.DeviceErrorItem("Audio", 10)]
        };
        var state = new LaptopCheckupState(snap with { HardwareHealth = riskHealth });
        ForAllLanguages(_ =>
        {
            var groups = LaptopCheckupService.EvaluateCoreGroups(state);
            foreach (var g in groups.Values)
            {
                Assert.DoesNotContain("PnP", g.SummaryTooltip, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("DDRS", g.SummaryTooltip, StringComparison.OrdinalIgnoreCase);
            }
        });
    }

    [Fact]
    public void LiveTestPass_BluetoothActiveMacMatching_DetectsBuds4HfpAndHidesDisconnectedJbl()
    {
        string budsDev = @"BTHENUM\DEV_B064E036F327\8&147021DF&0&BLUETOOTHDEVICE_B064E036F327";
        string budsHfp = @"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&00010075_PID&A013\8&147021DF&0&B064E036F327_C00000000";
        string jblHfp = @"BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_LOCALMFG&005D\8&147021DF&0&E826CF735790_C00000000";

        Assert.Equal("B064E036F327", BluetoothBatteryService.ExtractBluetoothMacFromDeviceId(budsDev));
        Assert.Equal("B064E036F327", BluetoothBatteryService.ExtractBluetoothMacFromDeviceId(budsHfp));
        Assert.Equal("E826CF735790", BluetoothBatteryService.ExtractBluetoothMacFromDeviceId(jblHfp));

        var activeMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "B064E036F327" };
        Assert.True(BluetoothBatteryService.IsBluetoothServiceNodeMatchingActiveMac(budsHfp, isNodeConnected: false, activeMacs));
        Assert.False(BluetoothBatteryService.IsBluetoothServiceNodeMatchingActiveMac(jblHfp, isNodeConnected: false, activeMacs));
        Assert.True(BluetoothBatteryService.IsBluetoothServiceNodeMatchingActiveMac(jblHfp, isNodeConnected: true, activeMacs));
    }

    [Fact]
    public void LiveTestPass_WindowsLocks_NoFalsePositiveOnCleanWin11MdmAndAutopilot()
    {
        // Clean Win11 24H2/26300 built-in Local/Deploy/Cloud Authority enrollments (types 28/30/31) with empty UPN.
        Assert.False(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "", "Local Authority", 1, 28));
        Assert.False(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "", "Deploy Authority", 1, 30));
        Assert.False(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "", "Cloud Authority", 1, 31));
        Assert.False(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "", "Local_Management", 1, 6));

        // Real corporate MDM enrollments must still trigger.
        Assert.True(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("user@corp.com", "", "MS DM Server", 1, 6));
        Assert.True(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "https://manage.corp.com", "", 1, 13));
        Assert.True(LaptopCheckupService.IsCorporateMdmEnrollmentEntry("", "", "MS DM Server", 1, 6));

        // Clean Win11 placeholder AutopilotPolicyCache JSON (ProfileAvailable = 0, empty domain).
        const string win11Placeholder = """{"CloudAssignedTenantDomain":"","ProfileAvailable":0,"CloudAssignedForcedEnrollment":0}""";
        Assert.False(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson(win11Placeholder));
        Assert.False(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson("{}"));
        Assert.False(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson(""));

        // Real Autopilot profiles must trigger.
        Assert.True(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson("""{"ProfileAvailable":1,"CloudAssignedTenantDomain":""}"""));
        Assert.True(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson("""{"ProfileAvailable":0,"CloudAssignedTenantDomain":"contoso.com"}"""));
        Assert.True(LaptopCheckupService.IsActiveAutopilotPolicyCacheJson("""{"ProfileAvailable":0,"CloudAssignedForcedEnrollment":1}"""));
    }

    [Fact]
    public void LiveTestPass_ComboModesAndDifferentialCoolingDiagnosis_AndPage1HtmlPassport()
    {
        // Unified Full Combo = 4 stages (1C -> MC -> GPU -> CPU+GPU).
        var perfHybrid = LaptopCheckupService.BuildBenchmarkStagesForMode(BenchmarkRunMode.ComboSequential, hasDiscreteNvidiaGpu: true);
        Assert.Equal(4, perfHybrid.Count);
        Assert.Equal(ThermalLoadProfile.SingleCore, perfHybrid[0].Profile);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, perfHybrid[1].Profile);
        Assert.Equal(ThermalLoadProfile.GpuD3d11, perfHybrid[2].Profile);
        Assert.Equal(GpuStressTarget.Discrete, perfHybrid[2].Target);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, perfHybrid[3].Profile);
        Assert.Equal(GpuStressTarget.Discrete, perfHybrid[3].Target);

        // Legacy 3-stage helper remains intact for direct tests.
        var coolHybrid = LaptopCheckupService.BuildComboTestSequence(hasDiscreteNvidiaGpu: true);
        Assert.Equal(3, coolHybrid.Count);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, coolHybrid[0].Profile);
        Assert.Equal(ThermalLoadProfile.GpuD3d11, coolHybrid[1].Profile);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, coolHybrid[2].Profile);

        static ThermalLoadTestResult MakeRes(ThermalLoadProfile p, int? cpuT, int? gpuT, double? cpuW, double? gpuW, int? coolDrop, CoolingVerdict v = CoolingVerdict.Normal)
            => new(120, 45, cpuT, cpuT, null, 3800, 3800, 800, true, false, 0, true,
                SustainedCpuTempC: cpuT, CoolDownDropC: coolDrop, CoolDownDurationSeconds: 20,
                SustainedCpuWatts: cpuW, LoadProfile: p, Verdict: v, PeakGpuTempC: gpuT, AvgGpuTempC: gpuT, AvgGpuWatts: gpuW, CoolingScore: 85);

        var okCpu = MakeRes(ThermalLoadProfile.AllCoreCooling, 78, null, 55, null, 18, CoolingVerdict.Excellent);
        var hotCpu = MakeRes(ThermalLoadProfile.AllCoreCooling, 96, null, 45, null, 6, CoolingVerdict.ThermalThrottling);
        var okGpu = MakeRes(ThermalLoadProfile.GpuD3d11, 65, 72, null, 95, 16, CoolingVerdict.Excellent);
        var hotGpu = MakeRes(ThermalLoadProfile.GpuD3d11, 65, 88, null, 85, 7, CoolingVerdict.ThermalThrottling);
        var okCombo = MakeRes(ThermalLoadProfile.CpuAndGpu, 82, 76, 50, 88, 15, CoolingVerdict.Normal);
        var hotCombo = MakeRes(ThermalLoadProfile.CpuAndGpu, 95, 87, 35, 75, 7, CoolingVerdict.ThermalThrottling);
        var powerCapCombo = MakeRes(ThermalLoadProfile.CpuAndGpu, 80, 74, 32, 70, 16, CoolingVerdict.Normal);

        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipCpu, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(hotCpu, okGpu, hotCombo).Kind);
        Assert.Equal(ComboCoolingDiagnosisKind.SingleChipGpu, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(okCpu, hotGpu, hotCombo).Kind);
        Assert.Equal(ComboCoolingDiagnosisKind.BothChipsDegraded, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(hotCpu, hotGpu, hotCombo).Kind);
        Assert.Equal(ComboCoolingDiagnosisKind.CombinedThermalLimit, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(okCpu, okGpu, hotCombo).Kind);
        Assert.Equal(ComboCoolingDiagnosisKind.CombinedPowerBudget, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(okCpu, okGpu, powerCapCombo).Kind);
        Assert.Equal(ComboCoolingDiagnosisKind.Healthy, LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(okCpu, okGpu, okCombo).Kind);

        // HTML report contains concise Page 1 summary + Page 2 details.
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest())
        {
            ThermalResult = okCombo,
            ComboCoolingDiagnosis = LaptopCheckupService.EvaluateComboCoolingRunDiagnosis(okCpu, okGpu, hotCombo)
        };
        string html = LaptopCheckupService.BuildHtmlReport(state, "SecretUser", "HOST-99");
        Assert.Contains("sheet-summary", html);
        Assert.Contains("sheet-details", html);
        Assert.Contains("callout-warn", html);
        Assert.DoesNotContain("SecretUser", html);
    }

    [Fact]
    public void LiveTestPass_TrayHeaderLimits_DeckExclusions_TooltipWrap_AndHistoryGridNoHeaderJump()
    {
        Assert.Equal(5, TrayMenuVisibility.GetEffectiveMaxQuickHeaderIcons(HardwareSettings.TrayHeaderMode.IconsAndPillsToggle));
        Assert.Equal(6, TrayMenuVisibility.GetEffectiveMaxQuickHeaderIcons(HardwareSettings.TrayHeaderMode.IconsOnly));

        int[] xs5 = StyledTrayMenuPopup.ComputeQuickHeaderIconOffsets(5, 30, 220, 10, 4);
        Assert.Equal(5, xs5.Length);
        Assert.Equal(0, xs5[0]);
        Assert.Equal(190, xs5[^1]); // evenly fills available width

        int[] xs2 = StyledTrayMenuPopup.ComputeQuickHeaderIconOffsets(2, 30, 220, 10, 4);
        Assert.Equal(2, xs2.Length);
        Assert.Equal(0, xs2[0]);
        Assert.Equal(40, xs2[1]); // stays neatly left-aligned with compact gap

        var deckIds = DeckLayoutSettings.GetAvailableDeckActions().Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("media_play_pause", deckIds);
        Assert.DoesNotContain("media_next_track", deckIds);
        Assert.DoesNotContain("text_layout_convert", deckIds);
        Assert.DoesNotContain("win_always_on_top", deckIds);
        Assert.DoesNotContain("profile_next", deckIds);
        Assert.Contains("laptop_checkup", deckIds);
        Assert.Contains("open_benchmark", deckIds);

        string longTip = "Очень длинная однострочная подсказка которая раньше растягивалась на половину экрана и плохо читалась пользователем при наведении на элемент интерфейса.";
        string wrapped = ThemePalette.WrapTooltipText(longTip, 62);
        Assert.Contains("\n", wrapped);
        foreach (string line in wrapped.Split('\n'))
            Assert.True(line.Length <= 68, $"Line too long ({line.Length}): {line}");

        Exception? staError = null;
        var t = new Thread(() =>
        {
            try
            {
                using var form = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                try
                {
                    var dgv = Assert.IsAssignableFrom<System.Windows.Forms.DataGridView>(
                        EnumerateControls(form).Single(c => c.Name == "dgvThermalHistory"));
                    Assert.Equal(System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.DisableResizing, dgv.ColumnHeadersHeightSizeMode);
                    Assert.Equal(System.Windows.Forms.DataGridViewTriState.False, dgv.ColumnHeadersDefaultCellStyle.WrapMode);
                    foreach (System.Windows.Forms.DataGridViewColumn col in dgv.Columns)
                        Assert.Equal(System.Windows.Forms.DataGridViewColumnSortMode.NotSortable, col.SortMode);
                }
                finally { form.Close(); }
            }
            catch (Exception ex) { staError = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (staError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staError).Throw();
    }

    [Fact]
    public void LiveTestPassRound2_HeaderTiles_MotionRocket_DisplayLocalization_BootScope_CustomIcc_AndReportUi()
    {
        // #27: Equal-width header tiles fill available width cleanly with uniform gap
        var slots4 = StyledTrayMenuPopup.ComputeQuickHeaderTileSlots(4, 212, 4);
        Assert.Equal(4, slots4.Length);
        Assert.Equal(0, slots4[0].X);
        Assert.Equal(212, slots4[^1].X + slots4[^1].Width);
        Assert.True(slots4.All(s => s.Width is 50 or 51));

        // #29: Motion lanes adapt cleanly for 165/240/360 Hz vs 60 Hz, cyclic offset wraps seamlessly, zero UFO text
        var hiLanes = MotionTestSprites.GetMotionClarityLanes(165);
        Assert.Equal(3, hiLanes.Count);
        Assert.Equal(0, hiLanes[0].TargetFps);
        Assert.Equal(60, hiLanes[1].TargetFps);
        Assert.Equal(24, hiLanes[2].TargetFps);

        var loLanes = MotionTestSprites.GetMotionClarityLanes(60);
        Assert.Equal(3, loLanes.Count);
        Assert.Equal(0, loLanes[0].TargetFps);
        Assert.Equal(30, loLanes[1].TargetFps);
        Assert.Equal(15, loLanes[2].TargetFps);

        double offA = MotionTestSprites.ComputeCyclicOffset(1.0, 960.0, 220.0);
        Assert.InRange(offA, 0.0, 220.0);
        double offQ1 = MotionTestSprites.ComputeCyclicOffset(0.010, 960.0, 220.0, quantizedFps: 24);
        double offQ2 = MotionTestSprites.ComputeCyclicOffset(0.030, 960.0, 220.0, quantizedFps: 24);
        Assert.Equal(offQ1, offQ2);

        using (var rocketBmp = MotionTestSprites.RenderSpaceRocketSprite(1.5f, System.Drawing.Color.Black))
        {
            Assert.True(rocketBmp.Width >= 90);
            Assert.True(rocketBmp.Height >= 48);
        }

        ForAllLanguages(_ =>
        {
            foreach (var m in LaptopCheckupService.GetScreenTestModes())
            {
                Assert.DoesNotContain("UFO", m.GetTitle(), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("UFO", m.GetInspectionHint(), StringComparison.OrdinalIgnoreCase);
            }
        });

        // #30: Localized display output label
        ForAllLanguages(lang =>
        {
            string ext = LaptopCheckupService.FormatDisplayOutputLocalized("External (dGPU)");
            Assert.False(string.IsNullOrWhiteSpace(ext));
            if (lang == AppLanguage.Russian) Assert.Contains("Внешний", ext);
            else if (lang == AppLanguage.English) Assert.Contains("External", ext);
        });

        // #31: Benign firmware Code 10 stays out of warning advice and renders only as benign muted note
        var baseSnap = LaptopCheckupService.CreateInitialPlaceholderSnapshot();
        var benignSnap = baseSnap with
        {
            WindowsLocks = new WindowsLocksSummary(
                BitLockerActive: false,
                SecureBootEnabled: true,
                MdmEnrolled: false,
                AutopilotRegistered: false,
                WindowsActivated: true,
                RiskLevel: LockRiskLevel.Clean),
            HardwareHealth = baseSnap.HardwareHealth with
            {
                DeviceErrors = [new HardwareHealthCheckService.DeviceErrorItem("HONOR System Firmware", 10)]
            }
        };
        Assert.Null(LaptopCheckupService.BuildSystemSecurityPlainAdvice(benignSnap));
        Assert.NotNull(LaptopCheckupService.BuildBenignFirmwareNote(benignSnap));

        // #34: Power & Noise clean state exposes 3-stage cooling button and no raw PROCTHROTTLEMIN/PCIe ASPM jargon
        var cleanNoiseSnap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 90, BatteryWatts: 0, TotalCpuPercent: 2.0, TopCpuProcesses: [],
            ActivePowerSchemeGuid: Guid.Empty, ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Efficient, HasDiscreteNvidiaGpu: true, DgpuEnabled: true, DgpuSleeping: true,
            ActiveDgpuProcesses: [], HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 0, Fan2Rpm: 0, CpuTempC: 44, BoardTempC: 36, AcpiTempC: 44, CapturedAt: DateTime.Now,
            DgpuWakePingPong: false, SuspectedDgpuPollers: [], RunningIdleServices: [],
            MinProcessorStatePercent: 5, PcieAspmMode: 2, SensorsNeedAdmin: false);
        var noiseFindings = FanNoiseDiagnosticsService.EvaluateFindings(cleanNoiseSnap);
        Assert.Single(noiseFindings);
        Assert.Equal("open_cooling_check", noiseFindings[0].SuggestedActionId);
        Assert.DoesNotContain("PROCTHROTTLEMIN", noiseFindings[0].Details, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PCIe ASPM", noiseFindings[0].Details, StringComparison.OrdinalIgnoreCase);

        // #37: Built-in button visibility vs custom list
        Assert.True(ExtendedTools.DisplayColorManager.IsVisibleAsBuiltInButton("notebookcheck.icm", hasBuiltInPresets: true, isBuiltInPanel: true));
        Assert.False(ExtendedTools.DisplayColorManager.IsVisibleAsBuiltInButton("notebookcheck.icm", hasBuiltInPresets: true, isBuiltInPanel: false));
        Assert.False(ExtendedTools.DisplayColorManager.IsVisibleAsBuiltInButton("notebookcheck.icm", hasBuiltInPresets: false, isBuiltInPanel: false));
        Assert.False(ExtendedTools.DisplayColorManager.IsVisibleAsBuiltInButton("CustomUser.icc", hasBuiltInPresets: true, isBuiltInPanel: true));

        // #38: Boot log scopes 101-109 to latest Event 100 window and classifies background services cleanly
        var boot100 = (100, (DateTime?)new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            "<Event><EventData><Data Name=\"BootTime\">40000</Data><Data Name=\"MainPathBootTime\">18000</Data><Data Name=\"BootPostBootTime\">22000</Data></EventData></Event>");
        var svc101 = (101, (DateTime?)new DateTime(2026, 12, 20, 10, 1, 0, DateTimeKind.Utc),
            "<Event><EventData><Data Name=\"FriendlyName\">Microsoft Defender Antimalware Service</Data><Data Name=\"DegradationTime\">12000</Data></EventData></Event>");
        var stale101 = (101, (DateTime?)new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc),
            "<Event><EventData><Data Name=\"FriendlyName\">OldManualApp.exe</Data><Data Name=\"DegradationTime\">55000</Data></EventData></Event>");
        var bootRep = FanNoiseDiagnosticsService.ParseBootPerformanceEvents([boot100, svc101, stale101]);
        Assert.Single(bootRep.TopBlockers);
        Assert.Equal(FanNoiseDiagnosticsService.BootBlockerKind.Service, bootRep.TopBlockers[0].Kind);
        Assert.DoesNotContain(bootRep.TopBlockers, b => b.Name.Contains("OldManualApp", StringComparison.OrdinalIgnoreCase));

        // #35 & #36: Checkup Wizard Step 6 uses RichTextBox with step badges and sanitized plain text without GUID/MAC/TBW
        Exception? staErr = null;
        var st = new Thread(() =>
        {
            try
            {
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(5);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                try
                {
                    var ctrls = EnumerateControls(wiz).ToList();
                    Assert.Contains(ctrls, c => c is System.Windows.Forms.RichTextBox && c.Name == "rtbCheckupReport");
                    Assert.Contains(ctrls, c => c.Name == "pnlReportStepBadges");
                    Assert.Contains(ctrls, c => c.Name == "pillActiveStepStatus");
                    var rtb = (System.Windows.Forms.RichTextBox)ctrls.Single(c => c.Name == "rtbCheckupReport");
                    Assert.DoesNotContain("GUID", rtb.Text, StringComparison.OrdinalIgnoreCase);
                }
                finally { wiz.Close(); }
            }
            catch (Exception ex) { staErr = ex; }
        });
        st.SetApartmentState(ApartmentState.STA);
        st.Start();
        st.Join();
        if (staErr is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staErr).Throw();
    }

    [Fact]
    public void LiveTestPassRound3_RocketScale_TaskbarClamp_WizardTopRowCompact_HelpVariant1_AndProfileGpuRestoreGuard()
    {
        // #40: Space Rocket M scales cleanly with display band height (large on 3K/1080p)
        float scale3k = MotionTestSprites.ComputeRocketScaleForBand(640, 2.0f);
        Assert.InRange(scale3k, 4.0f, 5.2f);
        float scale1080 = MotionTestSprites.ComputeRocketScaleForBand(360, 1.0f);
        Assert.InRange(scale1080, 2.2f, 3.2f);
        using (var bigRocket = MotionTestSprites.RenderSpaceRocketSprite(scale3k, System.Drawing.Color.FromArgb(28, 28, 28)))
        {
            Assert.True(bigRocket.Width >= 300);
            Assert.True(bigRocket.Height >= 150);
        }

        // #45: Tray popup location ALWAYS clamps bottom above taskbar even when clicked at very bottom of taskbar
        var work3k = new System.Drawing.Rectangle(0, 0, 3072, 1824); // taskbar is 1824..1920
        var popupSz = new System.Drawing.Size(560, 920);
        var locBottomClick = StyledTrayMenuPopup.ComputePopupLocation(new System.Drawing.Point(2700, 1914), popupSz, work3k, marginPx: 16, gapPx: 16);
        Assert.True(locBottomClick.Y + popupSz.Height <= work3k.Bottom - 16,
            $"Popup bottom {locBottomClick.Y + popupSz.Height} must stay above taskbar {work3k.Bottom - 16}");
        Assert.True(locBottomClick.Y >= work3k.Top + 16);

        var workTopTaskbar = new System.Drawing.Rectangle(0, 96, 1920, 984);
        var locTopClick = StyledTrayMenuPopup.ComputePopupLocation(new System.Drawing.Point(1700, 30), new System.Drawing.Size(300, 420), workTopTaskbar, marginPx: 8, gapPx: 8);
        Assert.True(locTopClick.Y >= workTopTaskbar.Top + 8);
        Assert.True(locTopClick.Y + 420 <= workTopTaskbar.Bottom - 8);

        // #43: Profile dGPU OC/limit restore gate strictly respects SafeMode, D3cold non-wake, BenchmarkGuard, and BatterySaver
        Assert.True(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.True(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 0, memOffsetMhz: 0, clockLimitMhz: 1800,
            dgpuState: GpuController.DgpuPowerState.Active));
        // Sleeping or Disabled dGPU MUST NOT be woken
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Sleeping));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Disabled));
        // Blocked in SafeMode, BenchmarkGuard, AutoBatterySaver, or when disabled
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: false, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: false, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: true, autoBatterySaverActive: false,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: true,
            profileAppliesGpuOc: true, coreOffsetMhz: 90, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.Equal(SafeModeTier.RiskyExperiments, SafeModePolicy.GetTier(SafeModeFeature.RestoreProfileGpuTuning));

        // #44 & #41: Wizard top tab row stays compact (no ~170px gap on wide/maximized window), and Help dialog Variant 1 renders cleanly with RMB copy menus
        Exception? staErr2 = null;
        var st2 = new Thread(() =>
        {
            try
            {
                using (var wiz = LaptopCheckupWizardForm.BuildDialogForTest(0))
                {
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.ClientSize = new System.Drawing.Size(1400, 800);
                    wiz.Show();
                    try
                    {
                        var topRow = EnumerateControls(wiz).Single(c => c.Name == "pnlWizardStepTopRow");
                        Assert.True(topRow.Height <= 56, $"Expected compact single-row wizard tab bar at 1400px width, got {topRow.Height}px");
                    }
                    finally { wiz.Close(); }
                }

                using (var help = ExtendedTools.BuildInfoAndHelpFormForTest())
                {
                    help.ShowInTaskbar = false;
                    help.Opacity = 0;
                    help.Show();
                    try
                    {
                        var all = EnumerateControls(help).ToList();
                        var supportBtns = all.OfType<System.Windows.Forms.Button>().Where(b => b.Text.Contains("♥")).ToList();
                        Assert.Equal(3, supportBtns.Count);
                        foreach (var sb in supportBtns)
                            Assert.NotNull(sb.ContextMenuStrip);
                    }
                    finally { help.Close(); }
                }
            }
            catch (Exception ex) { staErr2 = ex; }
        });
        st2.SetApartmentState(ApartmentState.STA);
        st2.Start();
        st2.Join();
        if (staErr2 is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staErr2).Throw();
    }

    private sealed class FakeBenchmarkPowerBackend : GpuController.IPowerPlanBackend
    {
        public Guid ActiveScheme { get; set; } = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        public Dictionary<(Guid Sub, Guid Setting), uint> Ac { get; } = [];
        public Dictionary<(Guid Sub, Guid Setting), uint> Dc { get; } = [];
        public int SetActiveCalls { get; private set; }

        public Guid? GetActiveScheme() => ActiveScheme;
        public bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value) { Ac[(subGroup, setting)] = value; return true; }
        public bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value) { Dc[(subGroup, setting)] = value; return true; }
        public uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting) => Ac.TryGetValue((subGroup, setting), out uint v) ? v : null;
        public uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting) => Dc.TryGetValue((subGroup, setting), out uint v) ? v : null;
        public bool SetActiveScheme(Guid scheme) { SetActiveCalls++; return true; }
    }

    [Fact]
    public void LiveTestPassRound4_CpuClockPdh_HighIpcLoad_GpuTgp_BaselineModelGuard_CpuCapUnlock_And1cMcTables()
    {
        // #47: PDH effective CPU clock & hybrid weighted base clock selection (Intel hybrid HWP fix)
        Assert.Equal(2.485, DiagnosticsService.ComputeEffectiveCpuFrequencyGhz(1154.0, 215.3)!.Value, 3);
        Assert.Equal(3.439, DiagnosticsService.ComputeEffectiveCpuFrequencyGhz(1400.0, 245.63)!.Value, 3);
        Assert.Null(DiagnosticsService.ComputeEffectiveCpuFrequencyGhz(0.0, 200.0));
        Assert.Null(DiagnosticsService.ComputeEffectiveCpuFrequencyGhz(1154.0, 0.0));
        Assert.Equal(1.15, DiagnosticsService.SelectCpuBaseFrequencyGhz(1154.0, 2995, 3800, isHybridCpu: true));
        Assert.Equal(2.60, DiagnosticsService.SelectCpuBaseFrequencyGhz(800.0, 2600, 2600, isHybridCpu: false));
        Assert.Equal(3.80, DiagnosticsService.SelectCpuBaseFrequencyGhz(3800.0, 3800, 3800, isHybridCpu: false));
        Assert.Equal(2.40, DiagnosticsService.SelectCpuBaseFrequencyGhz(null, 2400, 3800, isHybridCpu: false));

        // #47: Intentional CPU cap skips the -18 base-clock cooling penalty, while uncapped low clock still penalizes
        Assert.True(LaptopCheckupService.IsCpuIntentionallyCapped(cpuTurboBoostMode: 3, cpuMaxFreqMhz: 3600));
        Assert.True(LaptopCheckupService.IsCpuIntentionallyCapped(cpuTurboBoostMode: 0, cpuMaxFreqMhz: 0));
        Assert.False(LaptopCheckupService.IsCpuIntentionallyCapped(cpuTurboBoostMode: 2, cpuMaxFreqMhz: 0));

        int scoreUncapped = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.AllCoreCooling, peakCpuTempC: 70, sustainedCpuTempC: 70, peakGpuTempC: null,
            cpuThroughputDropPercent: 0, gpuThroughputDropPercent: null,
            cpuBaseClockPercent: 60.0, gpuTgpPercent: null,
            coolDownDropC: 14, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false, fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            cpuIntentionallyCapped: false);
        int scoreCapped = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.AllCoreCooling, peakCpuTempC: 70, sustainedCpuTempC: 70, peakGpuTempC: null,
            cpuThroughputDropPercent: 0, gpuThroughputDropPercent: null,
            cpuBaseClockPercent: 60.0, gpuTgpPercent: null,
            coolDownDropC: 14, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false, fanAsymmetry: false, fansNotSpinning: false, gpuTdrDetected: false,
            cpuIntentionallyCapped: true);
        Assert.Equal(100, scoreCapped);
        Assert.True(scoreUncapped <= 85, $"Expected uncapped base-clock penalty, got {scoreUncapped}");

        // #50: GPU Dynamic Boost 2.0 TGP limit resolution (55W base -> 115W max when live draw is 109.1W; user 70W cap preserved)
        Assert.Equal(115.0, DiagnosticsService.ResolveEffectiveGpuPowerLimitWatts(55_000, 55_000, 115_000, 109.1));
        Assert.Equal(70.0, DiagnosticsService.ResolveEffectiveGpuPowerLimitWatts(70_000, 55_000, 115_000, 68.5));
        Assert.Equal(115.0, DiagnosticsService.ResolveEffectiveGpuPowerLimitWatts(115_000, 55_000, 115_000, 109.1));

        // #46: High-IPC ExecuteDeterministicCpuBatch stays deterministic for pow2 and small non-pow2 buffers
        float[] va = Enumerable.Range(0, 1024).Select(i => 1.0f + (i & 31) * 0.015625f).ToArray();
        float[] vb = (float[])va.Clone();
        ulong[] ia = Enumerable.Range(0, 512).Select(i => 0xD1B54A32D192ED03UL ^ (ulong)(i + 1)).ToArray();
        ulong[] ib = (ulong[])ia.Clone();
        ulong r1 = LaptopCheckupService.ExecuteDeterministicCpuBatch(2048, 0x123456789ABCDEF0UL, va, ia);
        ulong r2 = LaptopCheckupService.ExecuteDeterministicCpuBatch(2048, 0x123456789ABCDEF0UL, vb, ib);
        Assert.Equal(r1, r2);
        Assert.NotEqual(0UL, r1);
        float[] smallV = [1.1f, 1.2f, 1.3f, 1.4f, 1.5f, 1.6f];
        ulong[] smallI = [0x111UL, 0x222UL, 0x333UL];
        Assert.NotEqual(0UL, LaptopCheckupService.ExecuteDeterministicCpuBatch(128, 42UL, smallV, smallI));

        // #46: CPU benchmark unlock + lossless restore via mocked power plan backend
        var fakeBackend = new FakeBenchmarkPowerBackend();
        fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)] = 3u;
        fakeBackend.Dc[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)] = 3u;
        fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3600u;
        fakeBackend.Dc[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 3000u;
        fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3600u;
        fakeBackend.Dc[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 3000u;

        var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
        var prevTurbo = GpuController.CurrentEffectiveTurboBoostMode;
        var prevCap = GpuController.CurrentEffectiveCpuMaxFreqMhz;
        var prevIgpu = GpuController.CurrentEffectiveIgpuPowerMode;
        try
        {
            GpuController.PowerPlanBackendOverrideForTest = fakeBackend;
            GpuController.SetSessionOverridesForTest(GpuController.CpuTurboMode.GamingCap, 3600, prevIgpu);
            Assert.True(GpuController.IsCpuLimitedForBenchmark(onAc: true));

            var snap = GpuController.TryUnlockCpuForBenchmark();
            Assert.NotNull(snap);
            Assert.Equal(2u, fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)]);
            Assert.Equal(0u, fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
            Assert.Equal(0u, fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)]);
            Assert.Equal(GpuController.CpuTurboMode.Enabled, GpuController.CurrentEffectiveTurboBoostMode);
            Assert.Null(GpuController.CurrentEffectiveCpuMaxFreqMhz);
            Assert.False(GpuController.IsCpuLimitedForBenchmark(onAc: true));

            GpuController.RestoreCpuAfterBenchmark(snap);
            Assert.Equal(3u, fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)]);
            Assert.Equal(3600u, fakeBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
            Assert.Equal(3000u, fakeBackend.Dc[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)]);
            Assert.Equal(GpuController.CpuTurboMode.GamingCap, GpuController.CurrentEffectiveTurboBoostMode);
            Assert.Equal(3600, GpuController.CurrentEffectiveCpuMaxFreqMhz);
        }
        finally
        {
            GpuController.PowerPlanBackendOverrideForTest = prevBackend;
            GpuController.SetSessionOverridesForTest(prevTurbo, prevCap, prevIgpu);
        }

        // #48: Baseline model mismatch guard & ClearAllThermalBaselines
        Assert.True(LaptopCheckupService.AreBaselineModelsIncompatible("940XHA", "DRA-XX"));
        Assert.False(LaptopCheckupService.AreBaselineModelsIncompatible("DRA-XX", "dra-xx"));
        Assert.False(LaptopCheckupService.AreBaselineModelsIncompatible("Windows Laptop", "DRA-XX"));

        var foreignBase = new ThermalBaselineRecord(
            SavedAtUtc: new DateTime(2026, 12, 23, 16, 17, 0, DateTimeKind.Utc),
            ModelHint: "940XHA", LoadDurationSeconds: 120, IdleCpuTempC: 55, PeakCpuTempC: 68,
            RamPeakTempC: null, Fan1MaxRpm: 2300, Fan2MaxRpm: 2100, OnAcPower: true,
            SustainedCpuTempC: 68, CoolDownDropC: 10, AvgCpuWatts: 29.3,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 1925,
            PowerModeLabel: "HUNTER", CoolingScore: 82, BenchVersion: LaptopCheckupService.CurrentBenchVersion,
            CpuSingleScore: 290, CpuMultiScore: 3617);
        var curCpuRun = new ThermalLoadTestResult(
            DurationSeconds: 120, IdleCpuTempC: 56, PeakCpuTempC: 70, EndCpuTempC: 70,
            RamPeakTempC: null, Fan1MaxRpm: 3200, Fan2MaxRpm: 3000, ScoreMopsPerSec: 460.9,
            OnAcPower: true, BatteryDrainedOnAc: false, BatteryDeltaPercent: 0, CompletedFullDuration: true,
            SustainedCpuTempC: 70, CoolDownEndCpuTempC: 58, CoolDownDropC: 12, CoolDownDurationSeconds: 20,
            PeakCpuWatts: 68.0, SustainedCpuWatts: 62.0, PeakCpuGhz: 4.1, SustainedCpuGhz: 3.6,
            ThroughputDropPercent: 2.0, FanPwmMaxPercent: null, MinBatteryWattsOnAc: null,
            ThermalAutoStopped: false, FanAsymmetryDetected: false, FansNotSpinningUnderLoad: false,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, Verdict: CoolingVerdict.Excellent, Samples: [],
            CpuScore: 2316, ComboScore: 2316, CoolingScore: 98, PowerModeLabel: "HUNTER",
            BenchVersion: LaptopCheckupService.CurrentBenchVersion, CpuSingleScore: 294, CpuMultiScore: 4609);

        var foreignDelta = LaptopCheckupService.EvaluateThermalDelta(foreignBase, curCpuRun, "DRA-XX");
        Assert.NotNull(foreignDelta.ConditionMismatch);
        Assert.True(foreignDelta.ConditionMismatch!.ModelDiffers);
        Assert.False(foreignDelta.IsBetterThanBaseline);
        string warnText = LaptopCheckupService.FormatConditionMismatchWarning(foreignDelta.ConditionMismatch);
        Assert.Contains("940XHA", warnText);
        Assert.Contains("DRA-XX", warnText);

        string tmpBasePath = Path.Combine(Path.GetTempPath(), $"mt_round4_base_{Guid.NewGuid():N}.json");
        try
        {
            LaptopCheckupService.SaveThermalBaselineSlot(ThermalBaselineSlot.Cpu, foreignBase, tmpBasePath);
            Assert.NotNull(LaptopCheckupService.LoadThermalBaselineStore(tmpBasePath).Cpu);
            Assert.True(LaptopCheckupService.ClearAllThermalBaselines(tmpBasePath));
            var cleared = LaptopCheckupService.LoadThermalBaselineStore(tmpBasePath);
            Assert.Null(cleared.Cpu);
            Assert.Null(cleared.Gpu);
            Assert.Null(cleared.CpuAndGpu);
        }
        finally
        {
            try { File.Delete(tmpBasePath); } catch { }
            try { File.Delete(tmpBasePath + ".bak"); } catch { }
        }

        // #48 & #49: Step 5 comparison table exposes separate 1C & MC rows + baseline date header + Reset baseline button
        Exception? staErr = null;
        var st = new Thread(() =>
        {
            try
            {
                var seededStore = new ThermalBaselineStore { Cpu = foreignBase };
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(
                    initialStep: 4,
                    seedStep5Results: true,
                    runMode: BenchmarkRunMode.MultiCore,
                    baselineStoreOverride: seededStore);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                try
                {
                    var all = EnumerateControls(wiz).ToList();
                    var tblCmp = Assert.IsAssignableFrom<System.Windows.Forms.TableLayoutPanel>(all.Single(c => c.Name == "tblModelBaselineCompare"));
                    var metricLabels = Enumerable.Range(1, tblCmp.RowCount - 1)
                        .Select(r => ((System.Windows.Forms.Label)tblCmp.GetControlFromPosition(0, r)!).Text)
                        .ToList();
                    Assert.Contains(metricLabels, m => m.Contains("(SC)", StringComparison.Ordinal));
                    Assert.Contains(metricLabels, m => m.Contains("(MC)", StringComparison.Ordinal));

                    string refHdr = ((System.Windows.Forms.Label)tblCmp.GetControlFromPosition(2, 0)!).Text;
                    Assert.Contains("23.12", refHdr);

                    var btnReset = Assert.IsType<System.Windows.Forms.Button>(all.Single(c => c.Name == "btnThermalResetBaseline"));
                    Assert.True(btnReset.Visible);
                }
                finally { wiz.Close(); }
            }
            catch (Exception ex) { staErr = ex; }
        });
        st.SetApartmentState(ApartmentState.STA);
        st.Start();
        st.Join();
        if (staErr is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staErr).Throw();
    }

    [Fact]
    public void LiveTestPassRound5_Step5Variant1_ThreeStageCombo_ChartFix_ProfileHint_UncheckedReport_AndAutoStopDefault()
    {
        // #52: Dynamic Gaming profile intent hint reflects user's actual CpuMaxFreqMhz / CpuTurboMode / ApplyGpuOc.
        var hw = HardwareCapabilities.Current with { HasDiscreteNvidiaGpu = true };
        var gamingCustom = SystemProfileService.CreateHardwareDefaults(hw).Single(p => p.SlotIndex == 2);
        gamingCustom.CpuTurboMode = GpuController.CpuTurboMode.GamingCap;
        gamingCustom.CpuMaxFreqMhz = 4000;
        gamingCustom.ApplyGpuOc = true;
        gamingCustom.GpuCoreOffsetMhz = 120;
        string hint4000 = SystemProfileService.GetBuiltInProfileIntentHint(gamingCustom, hw) ?? "";
        Assert.True(hint4000.Contains("4,0", StringComparison.Ordinal) || hint4000.Contains("4.0", StringComparison.Ordinal),
            $"Expected dynamic 4.0 GHz cap in hint, got '{hint4000}'");

        gamingCustom.CpuTurboMode = GpuController.CpuTurboMode.Enabled;
        gamingCustom.CpuMaxFreqMhz = 0;
        gamingCustom.ApplyGpuOc = false;
        string hintNoCap = SystemProfileService.GetBuiltInProfileIntentHint(gamingCustom, hw) ?? "";
        Assert.DoesNotContain("3,6", hintNoCap);
        Assert.DoesNotContain("3.6", hintNoCap);
        Assert.DoesNotContain("4,0", hintNoCap);
        Assert.DoesNotContain("4.0", hintNoCap);

        // #53: Explicit unchecked / non-admin report section in both plain text and HTML page 1.
        var reportState = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        var uncheckedNoAdmin = LaptopCheckupService.CollectUncheckedReportItems(reportState, isAdminOverride: false);
        Assert.True(uncheckedNoAdmin.HasAny);
        Assert.True(uncheckedNoAdmin.UncheckedSteps.Count >= 4);
        string plainReport = LaptopCheckupService.BuildPlainTextReport(reportState);
        Assert.Contains(L.T("Не проверено", "Not tested", "未检测"), plainReport);
        string htmlReport = LaptopCheckupService.BuildHtmlReport(reportState);
        Assert.Contains(L.T("Не проверено", "Not tested", "未检测"), htmlReport);

        // #54 / v1.7.7: 4-stage unified Full Combo, ResolvePresetForStage, bidirectional MergeThermalSlotResult, exact WarmupDurationSeconds.
        var perfSeq = LaptopCheckupService.BuildPerformanceBenchmarkSequence(GpuStressTarget.Discrete);
        Assert.Equal(4, perfSeq.Count);
        Assert.Equal(ThermalLoadProfile.SingleCore, perfSeq[0].Profile);
        Assert.Equal(ThermalLoadProfile.AllCoreCooling, perfSeq[1].Profile);
        Assert.Equal(ThermalLoadProfile.GpuD3d11, perfSeq[2].Profile);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, perfSeq[3].Profile);

        var stage1Preset = LaptopCheckupService.ResolvePresetForStage(BenchmarkRunMode.ComboSequential, ThermalLoadProfile.SingleCore, isDeep: false);
        Assert.Equal(5, stage1Preset.WarmupSeconds);
        Assert.Equal(15, stage1Preset.MeasureSeconds);
        var stage2Preset = LaptopCheckupService.ResolvePresetForStage(BenchmarkRunMode.ComboSequential, ThermalLoadProfile.AllCoreCooling, isDeep: false);
        Assert.Equal(60, stage2Preset.WarmupSeconds);
        Assert.Equal(120, stage2Preset.MeasureSeconds);

        var scRes = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.SingleCore,
            DurationSeconds = 20,
            WarmupDurationSeconds = 0,
            CpuSingleScore = 720,
            CpuMultiScore = null,
            CpuScore = 720,
            CoolingScore = null,
            SingleCoreMopsPerSec = 72.0,
            ScoreMopsPerSec = 72.0,
            CpuTurboBoostMode = 3,
            CpuMaxFreqMhz = 0
        };
        var mcRes = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.AllCoreCooling,
            DurationSeconds = 120,
            WarmupDurationSeconds = 60,
            CpuSingleScore = null,
            CpuMultiScore = 8820,
            CpuScore = 8820,
            CoolingScore = 97,
            ScoreMopsPerSec = 882.0,
            CpuTurboBoostMode = 3,
            CpuMaxFreqMhz = 0
        };
        var mergedCpu = LaptopCheckupService.MergeThermalSlotResult(scRes, mcRes);
        Assert.Equal(720, mergedCpu.CpuSingleScore);
        Assert.Equal(8820, mergedCpu.CpuMultiScore);
        Assert.Equal(LaptopCheckupService.ComputeCompositeCpuScore(720, 8820), mergedCpu.CpuScore);
        Assert.Equal(97, mergedCpu.CoolingScore);

        var warmSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 180; s++)
            warmSamples.Add(new ThermalSamplePoint(s, false, s <= 60 ? 78 : 83, 50.0, 3.24, 99, 4400, 4200, 65, 42, 0, 880.0, IsWarmup: s <= 60));
        var warmOnlyCount = LaptopCheckupService.AnalyzeCoolingSamples(
            warmSamples, ThermalLoadProfile.AllCoreCooling, targetLoadSec: 120, targetCoolDownSec: 0,
            onAcStart: true, onAcEnd: true, batStartPct: 90, batEndPct: 90,
            completedFullDuration: true, thermalAutoStopped: false, warmupSeconds: 60);
        Assert.Equal(60, warmOnlyCount.WarmupDurationSeconds);

        // #56: Leaderboard payload prefers CPU run's turbo/cap fields over GPU run.
        var lbState = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        var gpuRes = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
        {
            LoadProfile = ThermalLoadProfile.GpuD3d11,
            DurationSeconds = 120,
            WarmupDurationSeconds = 60,
            GpuScore = 405000,
            PeakGpuTempC = 81,
            CoolingScore = 98,
            CpuTurboBoostMode = null,
            CpuMaxFreqMhz = null
        };
        lbState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = mergedCpu;
        lbState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = gpuRes;
        lbState.ThermalResult = gpuRes;
        var payload = LaptopCheckupService.BuildLeaderboardPayload(lbState);
        Assert.Equal("Efficient Enabled", payload.CpuTurboMode);
        Assert.Equal(720, payload.CpuSingleScore);
        Assert.Equal(8820, payload.CpuMultiScore);
        Assert.Equal(405000, payload.GpuScore);

        // #57: Auto-stop off by default.
        Assert.False(LaptopCheckupService.DefaultOverheatAutoStopEnabled);

        // #59: ComputeBaselineComboScore + InitialTempDiffers skipped when both warmed up >= 30s.
        var bCpu = new ThermalBaselineRecord(
            DateTime.UtcNow.AddDays(-1), "DRA-XX", 120, 50, 84, null, 4500, 4300, true,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, CpuScore: 4708, PowerModeLabel: "HUNTER",
            InitialCpuTempC: 71, CoolingScore: 96, WarmupDurationSeconds: 60, BenchVersion: LaptopCheckupService.CurrentBenchVersion);
        var bGpu = new ThermalBaselineRecord(
            DateTime.UtcNow.AddDays(-1), "DRA-XX", 120, 50, 69, null, 4500, 4300, true,
            LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 407133, PowerModeLabel: "HUNTER", PeakGpuTempC: 81,
            InitialCpuTempC: 71, CoolingScore: 98, WarmupDurationSeconds: 60, BenchVersion: LaptopCheckupService.CurrentBenchVersion);
        // Strict 3-component Combo: missing SC/MC returns null; all 3 components return exact 3-component score.
        Assert.Null(LaptopCheckupService.ComputeBaselineComboScore(bCpu, bGpu, null));
        var bCpuFull = bCpu with { CpuSingleScore = 713, CpuMultiScore = 8833 };
        Assert.Equal(LaptopCheckupService.ComputeOverallPerformanceScore(713, 8833, 407133), LaptopCheckupService.ComputeBaselineComboScore(bCpuFull, bGpu, null));

        var warmCurRun = mergedCpu with { InitialCpuTempC = 51, WarmupDurationSeconds = 60, PowerModeLabel = "HUNTER", OnAcPower = true };
        var warmDelta = LaptopCheckupService.EvaluateThermalDelta(bCpu, warmCurRun, "DRA-XX");
        Assert.True(warmDelta.ConditionMismatch is null || !warmDelta.ConditionMismatch.InitialTempDiffers);

        // #51, #55, #56, #59, #60: Step 5 STA UI verification (RU + EN + ZH).
        Exception? staErr = null;
        var st = new Thread(() =>
        {
            try
            {
                ForAllLanguages(lang =>
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    try
                    {
                        var all = EnumerateControls(wiz).ToList();

                        // #51: Highlighted Max-mode button
                        var btnPrep = Assert.IsType<System.Windows.Forms.Button>(all.Single(c => c.Name == "btnThermalPrepMaxMode"));
                        Assert.Equal("keep-color", btnPrep.Tag);
                        Assert.True(btnPrep.Font.Bold);

                        // #55: Chart tab renamed from Cooling to Fans (RPM) / Кулеры (RPM)
                        var btnCool = Assert.IsType<System.Windows.Forms.Button>(all.Single(c => c.Name == "btnChartModeCooling"));
                        Assert.Contains("RPM", btnCool.Text);

                        // #59 + #84: Variant 1 full dashboard (unified cards, 4 KPI cards, left-column verdict, localized conditions)
                        var launchCard = all.Single(c => c.Name == "pnlStep5LaunchCard");
                        var chartCard = all.Single(c => c.Name == "pnlStep5ChartCard");
                        var heroCard = all.Single(c => c.Name == "pnlLeaderboardHero");
                        var pairRow = all.Single(c => c.Name == "pnlThermalTablesPair");
                        Assert.Contains(all, c => c.Name == "kpiCardCombo");
                        Assert.Contains(all, c => c.Name == "kpiCardCpu");
                        Assert.Contains(all, c => c.Name == "kpiCardGpu");
                        Assert.Contains(all, c => c.Name == "kpiCardCooling");
                        Assert.Contains(all, c => c.Name == "pnlThermalLeftColumn");
                        Assert.Contains(all, c => c.Name == "pnlThermalVerdictCard");
                        Assert.Equal(launchCard.MinimumSize.Width, chartCard.MinimumSize.Width);
                        Assert.Equal(launchCard.MinimumSize.Width, heroCard.MinimumSize.Width);
                        Assert.Equal(launchCard.MinimumSize.Width, pairRow.MinimumSize.Width);
                        var lblCond = Assert.IsType<System.Windows.Forms.Label>(all.Single(c => c.Name == "lblThermalRunConditions"));
                        if (lang == AppLanguage.Russian)
                            Assert.DoesNotContain("Internal (iGPU)", lblCond.Text);

                        // #83: Redundant bottom footer removed completely
                        Assert.DoesNotContain(all, c => c.Name == "pnlWizardFooter");
                    }
                    finally { wiz.Close(); }
                });
            }
            catch (Exception ex) { staErr = ex; }
        });
        st.SetApartmentState(ApartmentState.STA);
        st.Start();
        st.Join();
        if (staErr is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(staErr).Throw();
    }

    [Fact]
    public void LiveTestPassRound6_SecurityStabilityPerformanceAndVramRamGuards()
    {
        // #61: Progressive tab prepopulation order
        var pop = new bool[] { true, false, false, true, false, false };
        Assert.Equal(1, TrayCommandPopup.FindNextUnpopulatedTabIndex(pop, 0));
        pop[1] = true;
        Assert.Equal(2, TrayCommandPopup.FindNextUnpopulatedTabIndex(pop, 0));
        pop[2] = pop[4] = pop[5] = true;
        Assert.Equal(-1, TrayCommandPopup.FindNextUnpopulatedTabIndex(pop, 0));

        // #62: NVML suspend/resume/display pause gate
        try
        {
            DiagnosticsService.ResetNvmlPauseForTest();
            Assert.False(DiagnosticsService.IsNvmlPaused());
            DiagnosticsService.PauseNvmlForSuspend();
            Assert.True(DiagnosticsService.IsNvmlPaused());
            DiagnosticsService.PauseNvmlForResume(5000);
            Assert.True(DiagnosticsService.IsNvmlPaused());
            DiagnosticsService.PauseNvmlForDisplayChange(3000);
            Assert.True(DiagnosticsService.IsNvmlPaused());
        }
        finally
        {
            DiagnosticsService.ResetNvmlPauseForTest();
        }

        // #64: Fail-closed HasMonitorOnNvidia
        Assert.True(GpuController.ResolveHasMonitorOnNvidiaFailClosed(false, false, false, false));
        Assert.False(GpuController.ResolveHasMonitorOnNvidiaFailClosed(true, false, false, false));
        Assert.False(GpuController.ResolveHasMonitorOnNvidiaFailClosed(false, false, true, false));
        Assert.True(GpuController.ResolveHasMonitorOnNvidiaFailClosed(true, false, true, true));
        Assert.True(GpuController.ResolveHasMonitorOnNvidiaFailClosed(true, true, true, false));

        // #66: Backlight schedule respects lock and low battery constraints
        Assert.Equal(KeyboardBacklightLevel.Off, BacklightScheduleService.ResolveEffectiveLevel(KeyboardBacklightLevel.High, isLidClosed: false, isSessionLocked: true, isLowBattery: false));
        Assert.Equal(KeyboardBacklightLevel.Off, BacklightScheduleService.ResolveEffectiveLevel(KeyboardBacklightLevel.High, isLidClosed: false, isSessionLocked: false, isLowBattery: true));
        Assert.Equal(KeyboardBacklightLevel.High, BacklightScheduleService.ResolveEffectiveLevel(KeyboardBacklightLevel.High, isLidClosed: false, isSessionLocked: false, isLowBattery: false));

        // #68: AppProfileService respects manual Hz overrides
        Assert.True(AppProfileService.ShouldRestoreRefreshRateAfterProfile(true, 165, 60, 60, 10, 10));
        Assert.False(AppProfileService.ShouldRestoreRefreshRateAfterProfile(true, 165, 60, 60, 10, 11));
        Assert.False(AppProfileService.ShouldRestoreRefreshRateAfterProfile(true, 165, 60, 120, 10, 10));

        // #69: Duplicate conflicting SHA256SUMS rejected; backup bounds validated; powerPlan canonicalized
        string hashA = new string('a', 64);
        string hashB = new string('b', 64);
        Assert.Null(ApplicationUpdateService.TryParseSha256FromSums($"{hashA}  MagicTray.exe\n{hashB}  MagicTray.exe\n", "MagicTray.exe"));
        Assert.Equal(hashA, ApplicationUpdateService.TryParseSha256FromSums($"{hashA}  MagicTray.exe\n{hashA}  MagicTray.exe\n", "MagicTray.exe"));

        Assert.False(SettingsBackupService.TryValidateBackupRegistryEntry(
            "BatteryChargeEnd", new SettingsBackupService.RegistryEntryDto { Kind = "DWord", Value = "999" }, out _, out _));
        Assert.True(SettingsBackupService.TryValidateBackupRegistryEntry(
            "BatteryChargeEnd", new SettingsBackupService.RegistryEntryDto { Kind = "DWord", Value = "80" }, out var validVal, out var validKind));
        Assert.Equal(80, validVal);
        Assert.Equal(Microsoft.Win32.RegistryValueKind.DWord, validKind);

        Assert.Equal("Balanced", LaptopCheckupService.NormalizeCanonicalPowerPlanName("Сбалансированная"));
        Assert.Equal("High Performance", LaptopCheckupService.NormalizeCanonicalPowerPlanName("Высокая производительность"));
        Assert.Equal("Power Saver", LaptopCheckupService.NormalizeCanonicalPowerPlanName("节能"));
        Assert.Equal("Ultimate Performance", LaptopCheckupService.NormalizeCanonicalPowerPlanName("Максимальная производительность"));

        // #70: L3-evicting quick RAM test plan
        var ram32Gb = LaptopCheckupService.ComputeQuickRamPlan(availablePhysicalMb: 18000);
        Assert.Equal(512, ram32Gb.TotalMb);
        Assert.Equal(16, ram32Gb.ChunkMb);
        Assert.Equal(32, ram32Gb.ChunkCount);
        var ramTight = LaptopCheckupService.ComputeQuickRamPlan(availablePhysicalMb: 400);
        Assert.Equal(128, ramTight.TotalMb);
        var ramUnit = LaptopCheckupService.ComputeQuickRamPlan(availablePhysicalMb: 18000, overrideSizeMb: 8);
        Assert.Equal((8, 8, 1), ramUnit);

        // #71: Mini-monitor dGPU VRAM formatting
        ForAllLanguages(_ =>
        {
            string gpuRow = LiveTelemetryMiniMonitorForm.FormatDiscreteGpuRow(74, 96, 108.5, 2715, 4.2, 8.0, 65);
            Assert.Contains("74°C", gpuRow);
            Assert.Contains("96%", gpuRow);
            Assert.Contains($"VRAM {4.2:0.0}/{8.0:0.0}", gpuRow);
            Assert.Contains("(65%)", gpuRow);
        });

        // #72: Distributed 8x16 MB VRAM verify plan & distinct seeds
        var vp4096 = D3d11StressRunner.CalculateDistributedVramVerifyPlan(4096, 64);
        Assert.Equal((8, 16, 128), vp4096);
        var vp512 = D3d11StressRunner.CalculateDistributedVramVerifyPlan(512, 64);
        Assert.Equal((4, 16, 64), vp512);
        var vp256 = D3d11StressRunner.CalculateDistributedVramVerifyPlan(256, 32);
        Assert.Equal((2, 16, 32), vp256);
        Assert.NotEqual(
            D3d11StressRunner.ComputeVerifyBankSeed(0x12345678u, 0),
            D3d11StressRunner.ComputeVerifyBankSeed(0x12345678u, 7));

        // #73: HonorAcpiDirect surgical ACE merge preserves existing ACEs
        var customSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null);
        var userSid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var seedDesc = new System.Security.AccessControl.CommonSecurityDescriptor(
            isContainer: false, isDS: false, $"O:BAG:BAD:(A;;0x1fffff;;;SY)(A;;0x1fffff;;;BA)(A;;0x0001;;;{customSid.Value})");
        var seedBin = new byte[seedDesc.BinaryLength];
        seedDesc.GetBinaryForm(seedBin, 0);
        var mergedBin = HonorAcpiDirect.MergeDirectAccessDescriptor(seedBin, userSid);
        var parsedMerged = new System.Security.AccessControl.CommonSecurityDescriptor(false, false, mergedBin, 0);
        var aces = parsedMerged.DiscretionaryAcl!.Cast<System.Security.AccessControl.CommonAce>().ToList();
        Assert.Contains(aces, a => a.SecurityIdentifier == customSid);
        Assert.Contains(aces, a => a.SecurityIdentifier == userSid && (a.AccessMask & 0x2001f) == 0x2001f);

        // #74: DriverUpdateService "zh-cn" fix + UI-language endpoint ordering
        Assert.All(DriverUpdateService.SupportEndpoints, ep => Assert.DoesNotContain("_", ep.Language));
        Assert.Equal("CN", DriverUpdateService.ResolveOrderedSupportEndpoints(AppLanguage.Chinese)[0].CountryCode);
        Assert.Equal("GB", DriverUpdateService.ResolveOrderedSupportEndpoints(AppLanguage.English)[0].CountryCode);
        Assert.Equal("UZ", DriverUpdateService.ResolveOrderedSupportEndpoints(AppLanguage.Russian)[0].CountryCode);

        // #75: DriverTransferService rejects non-zero pnputil exit even when some packages exported
        Assert.True(DriverTransferService.ShouldFailDriverExport(exitCode: 2, exportedPackageCount: 15));
        Assert.True(DriverTransferService.ShouldFailDriverExport(exitCode: 0, exportedPackageCount: 0));
        Assert.False(DriverTransferService.ShouldFailDriverExport(exitCode: 0, exportedPackageCount: 15));

        // #76: ApplicationUpdateService skips draft and prerelease releases
        using (var draftDoc = System.Text.Json.JsonDocument.Parse("""{"draft":true,"prerelease":false,"tag_name":"v9.9.9"}"""))
            Assert.False(ApplicationUpdateService.IsEligibleStableRelease(draftDoc.RootElement));
        using (var preDoc = System.Text.Json.JsonDocument.Parse("""{"draft":false,"prerelease":true,"tag_name":"v9.9.9-beta.1"}"""))
            Assert.False(ApplicationUpdateService.IsEligibleStableRelease(preDoc.RootElement));
        using (var stableDoc = System.Text.Json.JsonDocument.Parse("""{"draft":false,"prerelease":false,"tag_name":"v1.7.0"}"""))
            Assert.True(ApplicationUpdateService.IsEligibleStableRelease(stableDoc.RootElement));

        // #77: CameraMuteService skips ASvidDMFT grant when key is absent and PnP is off
        Assert.False(CameraMuteService.ShouldAttemptAsVidGrant(hasAsVidDriver: false, hardPnpEnabled: false, hasCameraPnpDevice: true, biosSpoofEnabled: false));
        Assert.True(CameraMuteService.ShouldAttemptAsVidGrant(hasAsVidDriver: true, hardPnpEnabled: false, hasCameraPnpDevice: true, biosSpoofEnabled: false));
        Assert.False(CameraMuteService.ShouldAttemptAsVidGrant(hasAsVidDriver: true, hardPnpEnabled: true, hasCameraPnpDevice: true, biosSpoofEnabled: false));

        // #79: TouchpadVendorLink dynamic GoodixForcePad HWID parsing
        var parsedPads = TouchpadVendorLink.ParseHwidVendorProductPairs([
            @"HID\VEN_GXTP&DEV_7863&VID_27C6&PID_0F9A",
            @"ACPI\GOODIX\VID_35CC&PID_0208&REV_01"
        ]);
        Assert.Contains((Vendor: (ushort)0x27C6, Product: (ushort)0x0F9A), parsedPads);
        Assert.Contains((Vendor: (ushort)0x35CC, Product: (ushort)0x0208), parsedPads);

        // #80: One-shot unhandled OemWMIEvent recording + diagnostics filter
        try
        {
            PowerModeEventService.ClearObservedUnhandledWmiCodesForTest();
            Assert.True(PowerModeEventService.RecordUnhandledWmiCodeOnce(0x2F9));
            Assert.False(PowerModeEventService.RecordUnhandledWmiCodeOnce(0x2F9));
            Assert.Contains(0x2F9u, PowerModeEventService.GetObservedUnhandledWmiCodes());
            Assert.True(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-26 [INFO] Unhandled HONOR WMI event: 0x2F9"));
        }
        finally
        {
            PowerModeEventService.ClearObservedUnhandledWmiCodesForTest();
        }

        // #81: WeakChargerGuard AC-drain >= 60s + once-per-connection dedup + unplug reset
        var wcg = new BatteryInsightsService.WeakChargerGuard();
        var t0 = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(wcg.EvaluateAcDrainSample(true, true, onAc: true, batteryWatts: -8.5, t0, out _));
        Assert.False(wcg.EvaluateAcDrainSample(true, true, onAc: true, batteryWatts: -8.5, t0.AddSeconds(30), out _));
        Assert.True(wcg.EvaluateAcDrainSample(true, true, onAc: true, batteryWatts: -8.5, t0.AddSeconds(59), out double drainW));
        Assert.InRange(drainW, 8.4, 8.6);
        // Deduplicated for same AC connection (both drain and firmware alert)
        Assert.False(wcg.EvaluateAcDrainSample(true, true, onAc: true, batteryWatts: -8.5, t0.AddSeconds(180), out _));
        Assert.False(wcg.TryConsumeFirmwareAlert(true, true, onAc: true));
        // Unplug + reconnect resets dedup
        wcg.OnPowerLineChanged(onAc: false);
        wcg.OnPowerLineChanged(onAc: true);
        Assert.True(wcg.TryConsumeFirmwareAlert(true, true, onAc: true));
        Assert.False(wcg.TryConsumeFirmwareAlert(true, true, onAc: true));
        // Disabled setting suppresses
        wcg.OnPowerLineChanged(onAc: false);
        Assert.False(wcg.TryConsumeFirmwareAlert(enabled: false, true, onAc: true));
    }

    private sealed class FakeOverlayPowerPlanBackend : GpuController.IPowerPlanBackend
    {
        public Guid Scheme { get; } = Guid.NewGuid();
        public Dictionary<(Guid Sub, Guid Set), uint> Ac { get; } = new();
        public Dictionary<(Guid Sub, Guid Set), uint> Dc { get; } = new();
        public Guid CurrentOverlay { get; set; } = GpuController.OverlayBalancedGuid;
        public List<Guid> OverlayHistory { get; } = [];

        public Guid? GetActiveScheme() => Scheme;
        public bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value) { Ac[(subGroup, setting)] = value; return true; }
        public bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value) { Dc[(subGroup, setting)] = value; return true; }
        public uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting) => Ac.TryGetValue((subGroup, setting), out uint v) ? v : null;
        public uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting) => Dc.TryGetValue((subGroup, setting), out uint v) ? v : null;
        public bool SetActiveScheme(Guid scheme) => true;
        public Guid? GetActiveOverlayScheme() => CurrentOverlay;
        public bool SetActiveOverlayScheme(Guid overlayGuid)
        {
            CurrentOverlay = overlayGuid;
            OverlayHistory.Add(overlayGuid);
            return true;
        }
    }

    [Fact]
    public void LiveTestPassRound8_CoolingVerdictsCsvCpuOverlayDeckCloseAndBatteryGuard()
    {
        // #86: High-power sustained CPU hitting 101°C at 72W with flat clock & strong cool-down is Normal Turbo ceiling (not dust/paste).
        var highPowerCpuSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            highPowerCpuSamples.Add(new ThermalSamplePoint(s, false, 101, 72.2, 3.35, 100, 3840, 3660, 75, 30, 0, 922.8));
        for (int s = 13; s <= 32; s++)
            highPowerCpuSamples.Add(new ThermalSamplePoint(s, true, 75, 10.0, 1.50, 5, 2200, 2100, 40, 30, 0, 0));

        var highPowerRes = LaptopCheckupService.AnalyzeCoolingSamples(
            highPowerCpuSamples,
            ThermalLoadProfile.AllCoreCooling,
            targetLoadSec: 120,
            targetCoolDownSec: 20,
            onAcStart: true,
            onAcEnd: true,
            batStartPct: 80,
            batEndPct: 80,
            completedFullDuration: true,
            thermalAutoStopped: false,
            cpuBaseClockGhz: 1.15);

        Assert.Equal(CoolingVerdict.Normal, highPowerRes.Verdict);
        Assert.True(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(highPowerRes));
        Assert.InRange(highPowerRes.CoolingScore ?? 0, 77, 83);
        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Contains("потолок", LaptopCheckupService.FormatCoolingVerdict(highPowerRes), StringComparison.OrdinalIgnoreCase);
            var det = LaptopCheckupService.BuildCoolingDetailsReport(highPowerRes);
            Assert.Contains(det.Penalties, p => p.Contains("потолок", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }

        // #86: Actual thermal throttling (101°C + low wattage 34W + 22% drop + weak cool-down) STILL flags ThermalThrottling.
        var realThrottleSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            realThrottleSamples.Add(new ThermalSamplePoint(s, false, 101, 34.0, 1.80, 100, 4800, 4700, 90, 35, 0, s <= 5 ? 800.0 : 580.0));
        for (int s = 13; s <= 32; s++)
            realThrottleSamples.Add(new ThermalSamplePoint(s, true, 92, 10.0, 1.20, 5, 3000, 2900, 50, 35, 0, 0));
        var realThrottleRes = LaptopCheckupService.AnalyzeCoolingSamples(
            realThrottleSamples,
            ThermalLoadProfile.AllCoreCooling,
            120, 20, true, true, 80, 80, true, false, cpuBaseClockGhz: 2.40);
        Assert.Equal(CoolingVerdict.ThermalThrottling, realThrottleRes.Verdict);
        Assert.False(LaptopCheckupService.IsHealthyHighPowerThermalCeiling(realThrottleRes));

        // #86: Cool quiet GPU on battery (54°C, 40W/55W TGP, −7°C cool-down) gets 100/100 and Excellent (no battery TGP penalty or cold cool-down penalty).
        var quietBatGpuSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            quietBatGpuSamples.Add(new ThermalSamplePoint(s, false, 60, 14.0, 1.60, 35, 2100, 2000, 30, 30, -45.0, 0, GpuTempC: 54, GpuWatts: 40.0, GpuFps: 110, GpuWorkUnitsPerSec: 2750, GpuClockMhz: 1410));
        for (int s = 13; s <= 32; s++)
            quietBatGpuSamples.Add(new ThermalSamplePoint(s, true, 48, 6.0, 1.20, 5, 1600, 1500, 20, 30, -10.0, 0, GpuTempC: 47, GpuWatts: 4.0, GpuFps: 0));
        var quietBatGpuRes = LaptopCheckupService.AnalyzeCoolingSamples(
            quietBatGpuSamples,
            ThermalLoadProfile.GpuD3d11,
            120, 20, onAcStart: false, onAcEnd: false, 80, 75, true, false,
            gpuPowerLimitWatts: 55.0, gpuTargetIsDiscrete: true);
        Assert.Equal(100, quietBatGpuRes.CoolingScore);
        Assert.Equal(CoolingVerdict.Excellent, quietBatGpuRes.Verdict);

        // #86: Cool quiet CPU on battery (66°C, −9°C cool-down) gets 100/100 and Excellent.
        var quietBatCpuSamples = new List<ThermalSamplePoint>();
        for (int s = 1; s <= 12; s++)
            quietBatCpuSamples.Add(new ThermalSamplePoint(s, false, 66, 30.3, 2.45, 100, 2200, 2100, 30, 30, -35.0, 663.6));
        for (int s = 13; s <= 32; s++)
            quietBatCpuSamples.Add(new ThermalSamplePoint(s, true, 57, 6.0, 1.20, 5, 1600, 1500, 20, 30, -10.0, 0));
        var quietBatCpuRes = LaptopCheckupService.AnalyzeCoolingSamples(
            quietBatCpuSamples,
            ThermalLoadProfile.AllCoreCooling,
            120, 20, onAcStart: false, onAcEnd: false, 80, 77, true, false,
            cpuBaseClockGhz: 1.15);
        Assert.Equal(100, quietBatCpuRes.CoolingScore);
        Assert.Equal(CoolingVerdict.Excellent, quietBatCpuRes.Verdict);

        // #87: Standalone history entries leave ComboScore empty and CSV localizes SingleCore.
        var cpuHistEntry = LaptopCheckupService.CreateHistoryEntryFromResult(highPowerRes, "SYN-MODEL");
        Assert.Null(cpuHistEntry.ComboScore);
        var legacySingleCoreWithCopiedCombo = new BenchmarkHistoryEntry(
            "sc1", new DateTime(2026, 12, 27, 0, 47, 0, DateTimeKind.Utc), "SYN-MODEL",
            ThermalBaselineSlot.Cpu, ThermalLoadProfile.SingleCore, false, 15,
            CpuSingleScore: 950, CpuMultiScore: null, CpuScore: 950, GpuScore: null, ComboScore: 950,
            CoolingScore: null, PeakCpuTempC: 94, SustainedCpuTempC: 93, PeakGpuTempC: null, AvgGpuTempC: null,
            SustainedCpuWatts: 32.9, AvgGpuWatts: null, SustainedCpuGhz: 4.62, CoolDownDropC: null,
            OnAcPower: true, PowerModeLabel: "HUNTER", VerdictLabel: "OK");
        var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, [legacySingleCoreWithCopiedCombo]);
            string[] lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            string[] headers = lines[0].Split(';');
            string[] cols = lines[1].Split(';');
            Assert.Equal("CPU Single-Core", cols[Array.IndexOf(headers, "Режим теста")]);
            Assert.Equal("950", cols[Array.IndexOf(headers, "CPU SC")]);     // CPU SC
            Assert.Equal("950", cols[Array.IndexOf(headers, "CPU Score")]);  // CPU Score
            Assert.Equal("", cols[Array.IndexOf(headers, "Combo Score")]);   // Combo Score must be empty on single-stage run
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }

        // #88: TryUnlockCpuForBenchmark switches Windows Power Overlay to BestPerformance and restores Balanced (Guid.Empty).
        var fakeOverlayBackend = new FakeOverlayPowerPlanBackend
        {
            CurrentOverlay = GpuController.OverlayBalancedGuid
        };
        fakeOverlayBackend.Ac[(GpuController.SubProcessorGuid, GpuController.PerfBoostModeGuid)] = 2u;
        fakeOverlayBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMaxGuid)] = 0u;
        fakeOverlayBackend.Ac[(GpuController.SubProcessorGuid, GpuController.ProcFreqMax1Guid)] = 0u;
        var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
        var prevTurbo = GpuController.CurrentEffectiveTurboBoostMode;
        var prevCap = GpuController.CurrentEffectiveCpuMaxFreqMhz;
        var prevIgpu = GpuController.CurrentEffectiveIgpuPowerMode;
        try
        {
            GpuController.PowerPlanBackendOverrideForTest = fakeOverlayBackend;
            GpuController.SetSessionOverridesForTest(GpuController.CpuTurboMode.Enabled, null, GpuController.IntegratedGpuPowerMode.Balanced);
            Assert.True(GpuController.IsCpuLimitedForBenchmark(onAc: true));

            var snap = GpuController.TryUnlockCpuForBenchmark();
            Assert.NotNull(snap);
            Assert.True(snap!.OverlayChanged);
            Assert.Equal(GpuController.OverlayBalancedGuid, snap.PrevOverlayGuid);
            Assert.Equal(GpuController.OverlayBestPerformanceGuid, fakeOverlayBackend.CurrentOverlay);
            Assert.False(GpuController.IsCpuLimitedForBenchmark(onAc: true));

            GpuController.RestoreCpuAfterBenchmark(snap);
            Assert.Equal(GpuController.OverlayBalancedGuid, fakeOverlayBackend.CurrentOverlay);
            Assert.Equal(GpuController.IntegratedGpuPowerMode.Balanced, GpuController.CurrentEffectiveIgpuPowerMode);
        }
        finally
        {
            GpuController.PowerPlanBackendOverrideForTest = prevBackend;
            GpuController.SetSessionOverridesForTest(prevTurbo, prevCap, prevIgpu);
        }

        // #85 + #88 + #89 (WinForms STA): Chart series visibility & keep-color, unlock badge exists, Deck recognizes CheckupWizard & owned dialog.
        Exception? uiFail = null;
        var sta = new Thread(() =>
        {
            try
            {
                var prevDpi = ThemePalette.DpiScaleOverrideForTest;
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                try
                {
                    using var form = LaptopCheckupWizardForm.BuildDialogForTest(initialStep: 4, seedStep5Results: true);
                    form.Show();
                    _ = form.Handle;
                    try
                    {
                        // #89: Deck auto-close recognizes LaptopCheckupWizardForm and any child Form owned by it
                        Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(form));
                        using var childOwned = new System.Windows.Forms.Form { Owner = form };
                        Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(childOwned));

                        var controls = EnumerateControls(form).ToList();
                        // #88: Unlock status badge exists and starts hidden
                        var unlockBadge = Assert.IsType<System.Windows.Forms.Label>(controls.Single(c => c.Name == "lblThermalCpuUnlocked"));
                        Assert.False(unlockBadge.Visible);

                        // #85: Power & Clocks tab with CPU-only seeded samples hides empty chkSeriesGpuWatts and keeps series accent color
                        var btnPower = Assert.IsType<System.Windows.Forms.Button>(controls.Single(c => c.Name == "btnChartModePower"));
                        btnPower.PerformClick();
                        var afterControls = EnumerateControls(form).ToList();
                        var chkCpuW = Assert.IsType<System.Windows.Forms.CheckBox>(afterControls.Single(c => c.Name == "chkSeriesCpuWatts"));
                        var chkGpuW = Assert.IsType<System.Windows.Forms.CheckBox>(afterControls.Single(c => c.Name == "chkSeriesGpuWatts"));
                        var chkCpuGhz = Assert.IsType<System.Windows.Forms.CheckBox>(afterControls.Single(c => c.Name == "chkSeriesCpuGhz"));
                        Assert.Equal("keep-color", chkCpuW.Tag);
                        Assert.True(chkCpuW.Visible);
                        Assert.True(chkCpuGhz.Visible);
                        Assert.False(chkGpuW.Visible);
                    }
                    finally
                    {
                        form.Hide();
                    }
                }
                finally
                {
                    ThemePalette.DpiScaleOverrideForTest = prevDpi;
                }
            }
            catch (Exception ex) { uiFail = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiFail is not null)
            throw new Xunit.Sdk.XunitException($"Round 8 UI test failed: {uiFail}");
    }

    [Fact]
    public void LeaderboardVerifierNodeScript_MatchesCSharpCanonicalJsonAndHmacByteForByte()
    {
        // Locate repo root from test assembly directory.
        string? dir = AppContext.BaseDirectory;
        string? verifierPath = null;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "scripts", "leaderboard-verify.mjs");
            if (File.Exists(candidate))
            {
                verifierPath = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(verifierPath);

        const string testKey = "unit-test-hmac-key-2026-cross-lang";
        var baseSnap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(baseSnap with
        {
            SystemModel = "DRA-XX",
            SystemFamily = "HONOR MagicBook Pro 16",
            CpuName = "Intel(R) Core(TM) Ultra 7 155H",
            DisplayOutput = "Internal (iGPU)",
            ChargerPowerNote = "100W USB-C"
        });
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = new ThermalLoadTestResult(
            DurationSeconds: 120, IdleCpuTempC: 48, PeakCpuTempC: 101, EndCpuTempC: 100,
            RamPeakTempC: null, Fan1MaxRpm: 3840, Fan2MaxRpm: 3660, ScoreMopsPerSec: 922.8,
            OnAcPower: true, BatteryDrainedOnAc: false, BatteryDeltaPercent: 0, CompletedFullDuration: true,
            ThermalAutoStopped: false, FanAsymmetryDetected: false, FansNotSpinningUnderLoad: false,
            SustainedCpuTempC: 101, CoolDownDropC: 26, SustainedCpuWatts: 72.0, PeakCpuWatts: 80.5,
            SustainedCpuGhz: 3.35, PeakCpuGhz: 4.62, ThroughputDropPercent: 0.4,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, Verdict: CoolingVerdict.Normal,
            CpuSingleScore: 950, CpuMultiScore: 9228, CpuScore: 5227, CoolingScore: 82,
            PowerModeLabel: "HUNTER", PowerPlanName: "Honor Performance",
            CpuTurboBoostMode: 2, CpuMaxThrottlePercent: 100, CpuMaxFreqMhz: 0,
            WarmupDurationSeconds: 60, InitialCpuTempC: 52);
        state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = new ThermalLoadTestResult(
            DurationSeconds: 120, IdleCpuTempC: 55, PeakCpuTempC: 75, EndCpuTempC: 73,
            RamPeakTempC: null, Fan1MaxRpm: 4740, Fan2MaxRpm: 4560, ScoreMopsPerSec: 0,
            OnAcPower: true, BatteryDrainedOnAc: false, BatteryDeltaPercent: 0, CompletedFullDuration: true,
            ThermalAutoStopped: false, FanAsymmetryDetected: false, FansNotSpinningUnderLoad: false,
            SustainedCpuTempC: 73, CoolDownDropC: 26, SustainedCpuWatts: 18.8, PeakCpuWatts: 28.9,
            SustainedCpuGhz: 4.52, PeakCpuGhz: 4.58, ThroughputDropPercent: 0,
            LoadProfile: ThermalLoadProfile.GpuD3d11, Verdict: CoolingVerdict.Normal,
            GpuAdapterName: "NVIDIA GeForce RTX 4060 Laptop GPU", PeakGpuTempC: 83, AvgGpuTempC: 83,
            GpuThroughputDropPercent: 1.4,
            AvgGpuWatts: 111.5, PeakGpuWatts: 115.0, GpuPowerLimitWatts: 115.0, GpuTgpPercent: 97.0,
            GpuScore: 16188, CoolingScore: 90, PowerModeLabel: "HUNTER",
            GpuOcEnabled: true, GpuCoreOffsetMhz: 120, GpuMemOffsetMhz: 300,
            VramAllocatedMb: 4096, VramErrorCount: 0, GpuTargetIsDiscrete: true,
            WarmupDurationSeconds: 60, InitialGpuTempC: 54,
            MedianGpuClockMhz: 2580, PeakGpuClockMhz: 2655, GpuTotalVramMb: 8192);

        var signedPayload = LaptopCheckupService.BuildLeaderboardPayload(
            state,
            tags: ["age_1_2y", "cooling_pad", "dust_cleaned", "undervolt"],
            hmacKeyOverride: testKey);
        string csharpCanonical = LaptopCheckupService.BuildCanonicalLeaderboardPayload(signedPayload);
        string csharpSig = signedPayload.Sig!;
        Assert.NotNull(csharpSig);
        Assert.Equal(64, csharpSig.Length);
        string payloadJson = LaptopCheckupService.SerializeLeaderboardJson(signedPayload);

        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_lb_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string entriesPath = Path.Combine(tempDir, "entries.json");
            string resultPath = Path.Combine(tempDir, "result.json");
            string payloadFile = Path.Combine(tempDir, "payload.json");
            string canonicalFile = Path.Combine(tempDir, "csharp_canonical.txt");
            var utf8NoBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(payloadFile, payloadJson, utf8NoBom);
            File.WriteAllText(canonicalFile, csharpCanonical, utf8NoBom);

            // 1. Direct canonical + HMAC parity check via ESM import
            string verifierUrl = new Uri(verifierPath!).AbsoluteUri;
            string checkScript = Path.Combine(tempDir, "parity.mjs");
            File.WriteAllText(checkScript, $$"""
                import fs from 'node:fs';
                import { buildCanonicalPayload, computeHmacSignature, verifyHmacSignature } from '{{verifierUrl}}';
                const p = JSON.parse(fs.readFileSync(process.env.PAYLOAD_FILE, 'utf8'));
                const expectedCanon = fs.readFileSync(process.env.CANON_FILE, 'utf8');
                const jsCanon = buildCanonicalPayload(p);
                if (jsCanon !== expectedCanon) {
                  console.error('CANONICAL_MISMATCH\nCS=' + expectedCanon + '\nJS=' + jsCanon);
                  process.exit(11);
                }
                const jsSig = computeHmacSignature(p, process.env.TEST_KEY);
                if (jsSig !== process.env.CS_SIG) {
                  console.error('SIG_MISMATCH\nCS=' + process.env.CS_SIG + '\nJS=' + jsSig);
                  process.exit(12);
                }
                const v = verifyHmacSignature(p, process.env.TEST_KEY);
                if (!v.verified || v.status !== 'valid') {
                  console.error('VERIFY_FAIL', v);
                  process.exit(13);
                }
                """, utf8NoBom);

            static (int ExitCode, string Output) RunNode(string args, Dictionary<string, string> env)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("node", args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                foreach (var kv in env)
                    psi.Environment[kv.Key] = kv.Value;
                using var proc = System.Diagnostics.Process.Start(psi)!;
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(15_000), "node process timed out");
                return (proc.ExitCode, stdout + stderr);
            }

            var parity = RunNode($"\"{checkScript}\"", new()
            {
                ["PAYLOAD_FILE"] = payloadFile,
                ["CANON_FILE"] = canonicalFile,
                ["TEST_KEY"] = testKey,
                ["CS_SIG"] = csharpSig
            });
            Assert.True(parity.ExitCode == 0, $"Parity failed ({parity.ExitCode}): {parity.Output}");

            // 2. End-to-end CLI ingestion: valid signed issue body -> accepted + verified=true
            string issueBody = $"### Benchmark JSON Payload\n\n```json\n{payloadJson}\n```\n\n### Optional Notes\nAmbient 22C";
            var envBase = new Dictionary<string, string>
            {
                ["ISSUE_BODY"] = issueBody,
                ["ISSUE_NUMBER"] = "42",
                ["ISSUE_AUTHOR"] = "tester",
                ["ISSUE_URL"] = "https://github.com/Beskrov/MagicTray/issues/42",
                ["MANUAL_APPROVED"] = "false",
                ["MAGIC_TRAY_LEADERBOARD_HMAC_KEY"] = testKey,
                ["LEADERBOARD_DATA_PATH"] = entriesPath,
                ["RESULT_JSON_PATH"] = resultPath
            };
            var ingestOk = RunNode($"\"{verifierPath}\" ingest", envBase);
            Assert.True(ingestOk.ExitCode == 0, ingestOk.Output);
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
            {
                Assert.Equal("accepted", doc.RootElement.GetProperty("decision").GetString());
                Assert.True(doc.RootElement.GetProperty("verified").GetBoolean());
            }

            // 3. Exact duplicate -> decision=duplicate
            var ingestDup = RunNode($"\"{verifierPath}\" ingest", envBase);
            Assert.True(ingestDup.ExitCode == 0, ingestDup.Output);
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
                Assert.Equal("duplicate", doc.RootElement.GetProperty("decision").GetString());

            // 4. Tampered score -> decision=invalid (sig mismatch)
            var tamperedEnv = new Dictionary<string, string>(envBase)
            {
                ["ISSUE_NUMBER"] = "43",
                ["ISSUE_BODY"] = issueBody.Replace("16188", "99999")
            };
            var ingestTampered = RunNode($"\"{verifierPath}\" ingest", tamperedEnv);
            Assert.True(ingestTampered.ExitCode == 0, ingestTampered.Output);
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
            {
                Assert.Equal("invalid", doc.RootElement.GetProperty("decision").GetString());
                Assert.Equal("mismatch", doc.RootElement.GetProperty("sigStatus").GetString());
            }

            // 5. Unsigned payload -> needs_review, then manual approval -> accepted (verified=false)
            var unsignedPayload = signedPayload with { Sig = null, CpuMultiScore = 9100 };
            string unsignedBody = $"```json\n{LaptopCheckupService.SerializeLeaderboardJson(unsignedPayload)}\n```";
            var unsignedEnv = new Dictionary<string, string>(envBase)
            {
                ["ISSUE_NUMBER"] = "44",
                ["ISSUE_BODY"] = unsignedBody
            };
            var ingestUnsigned = RunNode($"\"{verifierPath}\" ingest", unsignedEnv);
            Assert.True(ingestUnsigned.ExitCode == 0, ingestUnsigned.Output);
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
                Assert.Equal("needs_review", doc.RootElement.GetProperty("decision").GetString());

            unsignedEnv["MANUAL_APPROVED"] = "true";
            var ingestManual = RunNode($"\"{verifierPath}\" ingest", unsignedEnv);
            Assert.True(ingestManual.ExitCode == 0, ingestManual.Output);
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(resultPath)))
            {
                Assert.Equal("accepted", doc.RootElement.GetProperty("decision").GetString());
                Assert.False(doc.RootElement.GetProperty("verified").GetBoolean());
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LiveTestPassRound9_GpuV6RasterCooldownLabelsHistoryAndDiagnostics()
    {
        // Release v1 benchmark formula, linear raster scaling (safe on low-end Intel/AMD iGPU & full load on dGPU), boost transient gating.
        Assert.Equal(1, LaptopCheckupService.CurrentBenchVersion);
        Assert.Equal(64u, D3d11StressRunner.ComputeRasterInstanceCount(1u));
        Assert.Equal(64u * 24u, D3d11StressRunner.ComputeRasterInstanceCount(24u));
        Assert.Equal(64u, D3d11StressRunner.ComputeRasterInstanceCount(0u));
        Assert.False(D3d11StressRunner.ShouldRunBoostTransientCheck(0));
        Assert.False(D3d11StressRunner.ShouldRunBoostTransientCheck(5));
        Assert.True(D3d11StressRunner.ShouldRunBoostTransientCheck(10));
        Assert.True(D3d11StressRunner.ShouldRunBoostTransientCheck(60));

        // #97: Hold idle D3D11 device handle strictly for discrete GPU cool-down (NVIDIA Optimus / AMD BACO), never on iGPU-only or TDR.
        Assert.True(D3d11StressRunner.ShouldHoldIdleDeviceForCoolDown(GpuStressTarget.Discrete, 20, tdrDetected: false, hardwareAvailable: true));
        Assert.False(D3d11StressRunner.ShouldHoldIdleDeviceForCoolDown(GpuStressTarget.Integrated, 20, tdrDetected: false, hardwareAvailable: true));
        Assert.False(D3d11StressRunner.ShouldHoldIdleDeviceForCoolDown(GpuStressTarget.Discrete, 0, tdrDetected: false, hardwareAvailable: true));
        Assert.False(D3d11StressRunner.ShouldHoldIdleDeviceForCoolDown(GpuStressTarget.Discrete, 20, tdrDetected: true, hardwareAvailable: true));
        Assert.False(D3d11StressRunner.ShouldHoldIdleDeviceForCoolDown(GpuStressTarget.Discrete, 20, tdrDetected: false, hardwareAvailable: false));

        // Live short D3D11 v6 smoke on Integrated GPU (does not wake D3cold dGPU; gracefully tolerates GPU-less CI VMs).
        D3d11StressStatus? loadCompletedSnapshot = null;
        using (var gpuCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1400)))
        {
            var st = await D3d11StressRunner.RunAsync(
                GpuStressTarget.Integrated,
                gpuCts.Token,
                runBoostTransientCheck: false,
                onLoadCompleted: s => loadCompletedSnapshot = s);
            if (st.HardwareAvailable)
            {
                Assert.False(st.DeviceRemovedTdr);
                Assert.True(st.RasterPipelineActive, "D3D11 v6 3D raster pipeline (VS+PS+Depth+Blend+ROP) should initialize on FL11.0 hardware.");
                Assert.True(st.CompletedDispatches > 0);
                Assert.True(st.WorkUnitsPerSec > 0.0);
                Assert.NotNull(loadCompletedSnapshot);
                Assert.True(loadCompletedSnapshot!.RasterPipelineActive);
            }
        }

        // #91: SC / MC and CPU Single-Core / CPU Multi-Core labels + #95 ClearBenchmarkHistory.
        var prevLang = L.OverrideForTests;
        string tempHist = Path.Combine(Path.GetTempPath(), $"mt_r9_hist_{Guid.NewGuid():N}.json");
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            var modes = LaptopCheckupService.GetAvailableBenchmarkModes(hasDiscreteNvidiaGpu: true);
            Assert.Contains(modes, m => m.Mode == BenchmarkRunMode.SingleCore && m.LabelRu == "CPU Single-Core");
            Assert.Contains(modes, m => m.Mode == BenchmarkRunMode.MultiCore && m.LabelRu == "CPU Multi-Core");
            Assert.Contains(modes, m => m.Mode == BenchmarkRunMode.ComboSequential && m.LabelRu.Contains("SC → MC", StringComparison.Ordinal));

            var scEntry = new BenchmarkHistoryEntry(
                "r9-sc", DateTime.UtcNow, "SYN-AMD", ThermalBaselineSlot.Cpu, ThermalLoadProfile.SingleCore, false, 25,
                CpuSingleScore: 980, CpuMultiScore: null, CpuScore: 980, GpuScore: null, ComboScore: null,
                CoolingScore: null, PeakCpuTempC: 74, SustainedCpuTempC: 72, PeakGpuTempC: null, AvgGpuTempC: null,
                SustainedCpuWatts: 28.5, AvgGpuWatts: null, SustainedCpuGhz: 4.75, CoolDownDropC: null,
                OnAcPower: true, PowerModeLabel: "Performance", VerdictLabel: "OK");
            var mcEntry = scEntry with { Id = "r9-mc", LoadProfile = ThermalLoadProfile.AllCoreCooling, CpuMultiScore = 9400, CpuScore = 9400 };
            Assert.Equal("CPU SC", LaptopCheckupService.FormatHistoryModeShort(scEntry));
            Assert.Equal("CPU MC", LaptopCheckupService.FormatHistoryModeShort(mcEntry));

            var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, [scEntry, mcEntry]);
            Assert.Contains(";CPU SC;CPU MC;", csv);
            Assert.Contains(";CPU Single-Core;", csv);
            Assert.Contains(";CPU Multi-Core;", csv);

            string html = LaptopCheckupService.BuildBenchmarkHistoryHtml(state, [scEntry]);
            Assert.Contains("CPU SC / MC", html);

            LaptopCheckupService.SaveBenchmarkHistory([scEntry, mcEntry], tempHist);
            Assert.Equal(2, LaptopCheckupService.LoadBenchmarkHistory(tempHist).Count);
            Assert.True(LaptopCheckupService.ClearBenchmarkHistory(tempHist));
            Assert.Empty(LaptopCheckupService.LoadBenchmarkHistory(tempHist));
            Assert.False(LaptopCheckupService.ClearBenchmarkHistory(tempHist));
        }
        finally
        {
            L.OverrideForTests = prevLang;
            try { if (File.Exists(tempHist)) File.Delete(tempHist); } catch { }
        }

        // #93: Expanded passive v1.7.0 diagnostics blocks (no D3cold wake, no PII).
        string diag = SettingsBackupService.BuildDiagnosticsReport(includeAdminData: false);
        Assert.Contains("Portable=", diag);
        Assert.Contains("SafeMode=", diag);
        Assert.Contains("ShiftSafe=", diag);
        Assert.Contains("Overlay=", diag);
        Assert.Contains("TurboAudit=(", diag);
        Assert.Contains("WeakChargerAlert=", diag);
        Assert.Contains("AutoProfileSlot=", diag);
        Assert.Contains("EnergySaver=", diag);
        Assert.Contains("BackpackGuard=", diag);
        Assert.Contains("DeepBusSleep=", diag);
        Assert.Contains("Tone=", diag);
        Assert.Contains("AutoTone=", diag);
        Assert.Contains("Services: KeepAwake(", diag);
        Assert.Contains("Meeting(", diag);
        Assert.Contains("WifiAutoOffOnSleep=", diag);
        Assert.Contains("PrivacyAlerts=", diag);
        Assert.Contains("Tray(Header=", diag);
        Assert.Contains("Experimental: RestoreProfileGpuTuning=", diag);
        Assert.Contains("ClamshellAc=", diag);
        Assert.Contains($"Benchmark: BenchVer={LaptopCheckupService.CurrentBenchVersion}", diag);

        // #92, #94, #95, #96: UI verification on STA thread (subtab switching does not jump window size, clear-all history button, leaderboard link).
        Exception? uiFail = null;
        var sta = new Thread(() =>
        {
            var prevUiLang = L.OverrideForTests;
            try
            {
                L.OverrideForTests = AppLanguage.Russian;
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                Application.DoEvents();

                var sizeBefore = wiz.Size;
                var locBefore = wiz.Location;
                var btnSubHist = wiz.Controls.Find("btnStep5SubHistory", true).OfType<Button>().FirstOrDefault();
                var btnSubSum = wiz.Controls.Find("btnStep5SubSummary", true).OfType<Button>().FirstOrDefault();
                var btnClearAll = wiz.Controls.Find("btnThermalClearHistory", true).OfType<Button>().FirstOrDefault();
                Assert.NotNull(btnSubHist);
                Assert.NotNull(btnSubSum);
                Assert.NotNull(btnClearAll);
                Assert.Equal(AutoSizeMode.GrowAndShrink, btnSubHist!.AutoSizeMode);

                btnSubHist.PerformClick();
                Application.DoEvents();
                Assert.Equal(sizeBefore, wiz.Size);
                Assert.Equal(locBefore, wiz.Location);

                btnSubSum!.PerformClick();
                Application.DoEvents();
                Assert.Equal(sizeBefore, wiz.Size);
                Assert.Equal(locBefore, wiz.Location);

                // #92: Leaderboard preview dialog exposes direct View Leaderboard button.
                using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest();
                lbDlg.ShowInTaskbar = false;
                lbDlg.Opacity = 0;
                lbDlg.Show();
                Application.DoEvents();
                var btnSite = lbDlg.Controls.Find("btnLeaderboardOpenSite", true).OfType<Button>().FirstOrDefault();
                Assert.NotNull(btnSite);
                Assert.True(btnSite!.Visible);
                Assert.Equal("https://beskrov.github.io/MagicTray/", LaptopCheckupService.LeaderboardSiteUrl);
            }
            catch (Exception ex)
            {
                uiFail = ex;
            }
            finally
            {
                L.OverrideForTests = prevUiLang;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiFail is not null)
            throw new Xunit.Sdk.XunitException($"Round 9 UI test failed: {uiFail}");
    }

    private sealed class OrderTrackingPowerPlanBackend : GpuController.IPowerPlanBackend
    {
        public Guid Scheme = Guid.NewGuid();
        public Guid CurrentOverlay = GpuController.OverlayBestPowerEfficiencyGuid;
        public readonly List<string> Ops = [];
        public readonly Dictionary<Guid, uint> AcValues = new()
        {
            [GpuController.PerfBoostModeGuid] = 3u,
            [GpuController.ProcFreqMaxGuid] = 2500u,
            [GpuController.ProcFreqMax1Guid] = 2500u,
            [GpuController.ProcFreqMax2Guid] = 2500u
        };

        public Guid? GetActiveScheme() => Scheme;
        public bool WriteAcValue(Guid scheme, Guid subGroup, Guid setting, uint value)
        {
            AcValues[setting] = value;
            Ops.Add($"write:{setting}");
            return true;
        }
        public bool WriteDcValue(Guid scheme, Guid subGroup, Guid setting, uint value) => true;
        public uint? ReadAcValue(Guid scheme, Guid subGroup, Guid setting) => AcValues.TryGetValue(setting, out uint v) ? v : null;
        public uint? ReadDcValue(Guid scheme, Guid subGroup, Guid setting) => ReadAcValue(scheme, subGroup, setting);
        public bool SetActiveScheme(Guid scheme)
        {
            Ops.Add("commitScheme");
            return true;
        }
        public Guid? GetActiveOverlayScheme() => CurrentOverlay;
        public bool SetActiveOverlayScheme(Guid overlayGuid)
        {
            CurrentOverlay = overlayGuid;
            Ops.Add($"overlay:{overlayGuid}");
            return true;
        }
    }

    [Fact]
    public void LiveTestPassRound10_CpuOverlayOrderReassert_GpuClockCapIndependent_ChartLegend_AndTgpSmartMode()
    {
        // #99: ShouldReassertProfileCpuSettings detects OEM/IPF wipe of PROCFREQMAX and PERFEPP.
        var quietProfile = new SystemProfileService.SystemProfile
        {
            SlotIndex = 1,
            Name = "Тихий",
            PowerMode = ProfilePowerMode.Smart,
            CpuTurboMode = GpuController.CpuTurboMode.Efficient,
            CpuMaxFreqMhz = 2500,
            CpuEppPercent = 80,
            CpuMaxThrottlePercent = 100,
            ApplyGpuOc = false,
            GpuClockLimitMhz = 1200
        };
        var wipedByIpf = new GpuController.CpuPowerAuditState(Guid.NewGuid(), BoostMode: 3, MaxThrottlePercent: 100, MaxFreqMhz: 0, MaxFreq1Mhz: 0, PerfEppPercent: 0);
        var intactQuiet = new GpuController.CpuPowerAuditState(Guid.NewGuid(), BoostMode: 3, MaxThrottlePercent: 100, MaxFreqMhz: 2500, MaxFreq1Mhz: 2500, PerfEppPercent: 80);
        var onlyEppWiped = intactQuiet with { PerfEppPercent = 0 };
        Assert.True(SystemProfileService.ShouldReassertProfileCpuSettings(quietProfile, wipedByIpf));
        Assert.True(SystemProfileService.ShouldReassertProfileCpuSettings(quietProfile, onlyEppWiped));
        Assert.False(SystemProfileService.ShouldReassertProfileCpuSettings(quietProfile, intactQuiet));

        // #99: TryUnlockCpuForBenchmark and RestoreCpuAfterBenchmark switch Power Overlay BEFORE writing PROCFREQMAX/PERFEPP.
        var orderBackend = new OrderTrackingPowerPlanBackend();
        var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
        try
        {
            GpuController.PowerPlanBackendOverrideForTest = orderBackend;
            var snap = GpuController.TryUnlockCpuForBenchmark();
            Assert.NotNull(snap);
            int firstOverlayIdx = orderBackend.Ops.FindIndex(o => o.StartsWith("overlay:", StringComparison.Ordinal));
            int firstWriteIdx = orderBackend.Ops.FindIndex(o => o.StartsWith("write:", StringComparison.Ordinal));
            Assert.True(firstOverlayIdx >= 0 && firstWriteIdx > firstOverlayIdx,
                $"Unlock must set overlay before CPU power writes. Ops: {string.Join(", ", orderBackend.Ops)}");

            orderBackend.Ops.Clear();
            GpuController.RestoreCpuAfterBenchmark(snap);
            int restoreOverlayIdx = orderBackend.Ops.FindIndex(o => o.StartsWith("overlay:", StringComparison.Ordinal));
            int restoreWriteIdx = orderBackend.Ops.FindIndex(o => o.StartsWith("write:", StringComparison.Ordinal));
            Assert.True(restoreOverlayIdx >= 0 && restoreWriteIdx > restoreOverlayIdx,
                $"Restore must set overlay before restoring CPU power writes. Ops: {string.Join(", ", orderBackend.Ops)}");
        }
        finally
        {
            GpuController.PowerPlanBackendOverrideForTest = prevBackend;
        }

        // #100: GpuClockLimitMhz works independently of ApplyGpuOc (while still never waking sleeping D3cold dGPU).
        Assert.True(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: false, coreOffsetMhz: 0, memOffsetMhz: 0, clockLimitMhz: 1200,
            dgpuState: GpuController.DgpuPowerState.Active));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: false, coreOffsetMhz: 0, memOffsetMhz: 0, clockLimitMhz: 1200,
            dgpuState: GpuController.DgpuPowerState.Sleeping));
        Assert.False(SystemProfileService.ShouldRestoreProfileGpuTuning(
            featureEnabled: true, safeModeAllowed: true, hasDiscreteNvidiaGpu: true,
            benchmarkActive: false, autoBatterySaverActive: false,
            profileAppliesGpuOc: false, coreOffsetMhz: 120, memOffsetMhz: 300, clockLimitMhz: 0,
            dgpuState: GpuController.DgpuPowerState.Active));

        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            var hwDgpu = HardwareCapabilities.Current with { HasDiscreteNvidiaGpu = true };
            string quietDesc = SystemProfileService.DescribeProfileShort(quietProfile, hwDgpu);
            Assert.Contains("1200 MHz", quietDesc);
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }

        // #102: Smart/Quiet BIOS modes skip GPU TGP penalty, and v6 3D+Compute threshold is 82% in max modes.
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Smart"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Умный"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Quiet"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("HUNTER"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Performance"));

        int smartGpuCool = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, peakCpuTempC: 71, sustainedCpuTempC: 70, peakGpuTempC: 63,
            cpuThroughputDropPercent: null, gpuThroughputDropPercent: 0.5, cpuBaseClockPercent: null,
            gpuTgpPercent: 49.3, coolDownDropC: 14, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false, fanAsymmetry: false,
            fansNotSpinning: false, gpuTdrDetected: false, avgGpuTempC: 62,
            gpuTargetIsDiscrete: true, onAcPower: true, gpuClockLimitMhz: 0, powerModeLabel: "Smart");
        Assert.Equal(100, smartGpuCool);

        int hunterV6GpuCool = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, peakCpuTempC: 80, sustainedCpuTempC: 75, peakGpuTempC: 77,
            cpuThroughputDropPercent: null, gpuThroughputDropPercent: 0.5, cpuBaseClockPercent: null,
            gpuTgpPercent: 85.7, coolDownDropC: 31, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false, fanAsymmetry: false,
            fansNotSpinning: false, gpuTdrDetected: false, avgGpuTempC: 76,
            gpuTargetIsDiscrete: true, onAcPower: true, gpuClockLimitMhz: 0, powerModeLabel: "HUNTER");
        Assert.Equal(100, hunterV6GpuCool);

        int hunterStarvedGpuCool = LaptopCheckupService.ComputeCoolingScore(
            ThermalLoadProfile.GpuD3d11, peakCpuTempC: 80, sustainedCpuTempC: 75, peakGpuTempC: 77,
            cpuThroughputDropPercent: null, gpuThroughputDropPercent: 0.5, cpuBaseClockPercent: null,
            gpuTgpPercent: 60.0, coolDownDropC: 31, coolDownDurationSeconds: 20,
            batteryDrainedOnAc: false, thermalAutoStopped: false, fanAsymmetry: false,
            fansNotSpinning: false, gpuTdrDetected: false, avgGpuTempC: 76,
            gpuTargetIsDiscrete: true, onAcPower: true, gpuClockLimitMhz: 0, powerModeLabel: "HUNTER");
        Assert.True(hunterStarvedGpuCool < 90, $"Expected TGP penalty in HUNTER at 60% TGP, got {hunterStarvedGpuCool}.");

        // #101: Step 5 chart checkboxes carry live peak summaries directly (no duplicate legend bar inside canvas).
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            var prevUiLang = L.OverrideForTests;
            try
            {
                L.OverrideForTests = AppLanguage.Russian;
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                Application.DoEvents();
                var chkCpu = wiz.Controls.Find("chkSeriesCpuTemp", true).OfType<CheckBox>().FirstOrDefault();
                var chkLim = wiz.Controls.Find("chkSeriesLimit95", true).OfType<CheckBox>().FirstOrDefault();
                Assert.NotNull(chkCpu);
                Assert.NotNull(chkLim);
                Assert.Contains("макс.", chkCpu!.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("макс.", chkLim!.Text, StringComparison.Ordinal);
            }
            catch (Exception ex) { uiErr = ex; }
            finally { L.OverrideForTests = prevUiLang; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 10 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound11_Step5NoJump_DisabledDgpuEcoParity_AndTickerDismissOnClick()
    {
        // #104: Passive dGPU usability & actual DXGI adapter discrete classification.
        Assert.True(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.DgpuPowerState.Active));
        Assert.True(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.DgpuPowerState.Sleeping));
        Assert.True(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.DgpuPowerState.Unknown));
        Assert.False(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.DgpuPowerState.Disabled));
        Assert.False(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(true, GpuController.DgpuPowerState.NotPresent));
        Assert.False(LaptopCheckupService.IsDiscreteGpuUsableForBenchmark(false, GpuController.DgpuPowerState.Active));

        Assert.True(LaptopCheckupService.ResolveActualGpuTargetIsDiscrete(GpuStressTarget.Discrete, "NVIDIA GeForce RTX 4060 Laptop GPU"));
        Assert.False(LaptopCheckupService.ResolveActualGpuTargetIsDiscrete(GpuStressTarget.Discrete, "Intel(R) Arc(TM) Graphics"));
        Assert.False(LaptopCheckupService.ResolveActualGpuTargetIsDiscrete(GpuStressTarget.Integrated, "NVIDIA GeForce RTX 4060 Laptop GPU"));

        var ecoComboStages = LaptopCheckupService.BuildBenchmarkStagesForMode(BenchmarkRunMode.ComboSequential, hasDiscreteNvidiaGpu: false);
        Assert.Equal(4, ecoComboStages.Count);
        Assert.Equal(GpuStressTarget.Integrated, ecoComboStages[2].Target);
        Assert.Contains("iGPU", ecoComboStages[2].LabelRu, StringComparison.Ordinal);
        Assert.DoesNotContain("dGPU", ecoComboStages[2].LabelRu, StringComparison.Ordinal);
        Assert.Equal(ThermalLoadProfile.CpuAndGpu, ecoComboStages[3].Profile);
        Assert.Equal(GpuStressTarget.Integrated, ecoComboStages[3].Target);

        // #103, #104, #105 UI checks on STA thread.
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            var prevUiLang = L.OverrideForTests;
            try
            {
                L.OverrideForTests = AppLanguage.Russian;

                // #103: Clicking Step 5 mode tiles must not resize/move the wizard window, jump scroll, or shift Start button.
                using (var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true, hasDiscreteGpuOverride: true, dgpuDisabledOverride: false))
                {
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();

                    var btnRun = wiz.Controls.Find("btnThermalRunPerf", true).OfType<Button>().Single();
                    Panel? scrollHost = null;
                    for (Control? p = btnRun.Parent; p is not null; p = p.Parent)
                    {
                        if (p is Panel pnl && pnl.AutoScroll)
                        {
                            scrollHost = pnl;
                            break;
                        }
                    }
                    Assert.NotNull(scrollHost);

                    // 1) At top of Step 5, switching across all mode tiles must never move/resize the form or shift Start button.
                    scrollHost!.AutoScrollPosition = Point.Empty;
                    Application.DoEvents();
                    var sizeBefore = wiz.Size;
                    var locBefore = wiz.Location;
                    var runBtnScreenBefore = btnRun.PointToScreen(Point.Empty);

                    var tileModes = new[]
                    {
                        BenchmarkRunMode.SingleCore,
                        BenchmarkRunMode.MultiCore,
                        BenchmarkRunMode.IntegratedGpu,
                        BenchmarkRunMode.ComboSequential
                    };
                    foreach (var mode in tileModes)
                    {
                        var tile = wiz.Controls.Find($"btnModeTile_{mode}", true).OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().Single();
                        tile.Focus();
                        tile.TriggerClickForTest();
                        Application.DoEvents();

                        Assert.Equal(sizeBefore, wiz.Size);
                        Assert.Equal(locBefore, wiz.Location);
                        Assert.Equal(Point.Empty, scrollHost.AutoScrollPosition);
                        Assert.Equal(runBtnScreenBefore, btnRun.PointToScreen(Point.Empty));
                    }

                    // 2) When scrolled down, focusing controls inside Step 5 must NOT trigger ScrollToControl auto-scroll jumps.
                    scrollHost.AutoScrollPosition = new Point(0, 30);
                    Application.DoEvents();
                    var scrollBefore = scrollHost.AutoScrollPosition;
                    Assert.True(scrollBefore.Y < 0, $"Expected scrollable Step 5 panel, got AutoScrollPosition={scrollBefore}");
                    btnRun.Focus();
                    Application.DoEvents();
                    Assert.Equal(scrollBefore, scrollHost.AutoScrollPosition);
                }

                // #104: With dGPU disabled (ECO), dGPU tile is disabled with visible ECO label and Combo tiles show iGPU.
                using (var ecoWiz = LaptopCheckupWizardForm.BuildDialogForTest(
                    4,
                    seedStep5Results: false,
                    runMode: BenchmarkRunMode.DiscreteGpu,
                    hasDiscreteGpuOverride: true,
                    dgpuDisabledOverride: true))
                {
                    ecoWiz.ShowInTaskbar = false;
                    ecoWiz.Opacity = 0;
                    ecoWiz.Show();
                    Application.DoEvents();

                    var dgpuTile = ecoWiz.Controls.Find("btnModeTile_DiscreteGpu", true).OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().Single();
                    var igpuTile = ecoWiz.Controls.Find("btnModeTile_IntegratedGpu", true).OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().Single();
                    var comboPerfTile = ecoWiz.Controls.Find("btnModeTile_ComboSequential", true).OfType<LaptopCheckupWizardForm.BenchmarkModeTileButton>().Single();
                    var lblSettings = ecoWiz.Controls.Find("lblThermalLiveSettings", true).OfType<Label>().Single();

                    Assert.True(dgpuTile.Visible);
                    Assert.False(dgpuTile.Enabled);
                    Assert.False(dgpuTile.Selected);
                    Assert.Contains("ECO", dgpuTile.Subtitle, StringComparison.OrdinalIgnoreCase);
                    Assert.True(igpuTile.Selected);
                    Assert.Contains("iGPU", comboPerfTile.Subtitle, StringComparison.Ordinal);
                    Assert.DoesNotContain("dGPU", comboPerfTile.Subtitle, StringComparison.Ordinal);
                    Assert.Contains("ECO", lblSettings.Text, StringComparison.OrdinalIgnoreCase);
                }

                // #105: Clicking a feature-discovery ticker tip (DismissOnClick = true) permanently dismisses it;
                // clicking a regular active ticker item (DismissOnClick = false) does not dismiss it.
                var dismissedIds = new List<string>();
                int tipClicks = 0;
                int activeClicks = 0;
                using (var tipPopup = new StyledTrayMenuPopup(
                    [],
                    [new("Новое: тест", () => tipClicks++, Id: "tip_v170_benchmark", Priority: StyledTrayMenuPopup.TickerPriority.Tip, CanDismiss: true, DismissOnClick: true)],
                    [],
                    onOpenConstructor: static () => { },
                    onOpenHelp: static () => { },
                    onToggleStartup: static () => { },
                    startupEnabled: false,
                    onExit: static () => { },
                    scheduleAction: act => act(),
                    onDismissTicker: it => dismissedIds.Add(it.Id ?? "")))
                {
                    tipPopup.ShowInTaskbar = false;
                    tipPopup.Opacity = 0;
                    tipPopup.Show();
                    Application.DoEvents();
                    tipPopup.ClickCurrentTickerForTest();
                    Application.DoEvents();
                }
                Assert.Equal(1, tipClicks);
                Assert.Equal(["tip_v170_benchmark"], dismissedIds);

                dismissedIds.Clear();
                using (var actPopup = new StyledTrayMenuPopup(
                    [],
                    [new("Активный режим", () => activeClicks++, Id: "active_mode", Priority: StyledTrayMenuPopup.TickerPriority.Active, CanDismiss: false, DismissOnClick: false)],
                    [],
                    onOpenConstructor: static () => { },
                    onOpenHelp: static () => { },
                    onToggleStartup: static () => { },
                    startupEnabled: false,
                    onExit: static () => { },
                    scheduleAction: act => act(),
                    onDismissTicker: it => dismissedIds.Add(it.Id ?? "")))
                {
                    actPopup.ShowInTaskbar = false;
                    actPopup.Opacity = 0;
                    actPopup.Show();
                    Application.DoEvents();
                    actPopup.ClickCurrentTickerForTest();
                    Application.DoEvents();
                }
                Assert.Equal(1, activeClicks);
                Assert.Empty(dismissedIds);
            }
            catch (Exception ex) { uiErr = ex; }
            finally { L.OverrideForTests = prevUiLang; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 11 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound12_StrictComboScore_AlwaysVisibleTopHeroBar_AndBottomCooling()
    {
        // #107: Strict Combo score — null unless BOTH CPU and GPU are present.
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(950, null, null));
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(950, 9300, null));
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(null, null, 13960));
        Assert.Equal(10959, LaptopCheckupService.ComputeOverallPerformanceScore(951, 9379, 13960));

        var baseCpu = new ThermalBaselineRecord(
            DateTime.UtcNow.AddDays(-1), "DRA-XX", 120, 45, 95, null, 4200, 4100, true,
            SustainedCpuTempC: 90, CoolDownDropC: 30, AvgCpuWatts: 70, LoadProfile: ThermalLoadProfile.AllCoreCooling,
            CpuScore: 5300, CpuSingleScore: 951, CpuMultiScore: 9379, BenchVersion: LaptopCheckupService.CurrentBenchVersion);
        var baseDgpu = new ThermalBaselineRecord(
            DateTime.UtcNow.AddDays(-1), "DRA-XX", 120, 45, 80, null, 4300, 4200, true,
            LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 13960, GpuPowerLimitWatts: 115, PeakGpuTempC: 84,
            VramAllocatedMb: 4096, BenchVersion: LaptopCheckupService.CurrentBenchVersion, GpuTargetIsDiscrete: true);
        var baseIgpu = new ThermalBaselineRecord(
            DateTime.UtcNow.AddDays(-1), "SYN-IGPU", 120, 45, 76, null, null, null, false,
            LoadProfile: ThermalLoadProfile.GpuD3d11, GpuScore: 5961, VramAllocatedMb: 512,
            BenchVersion: LaptopCheckupService.CurrentBenchVersion, GpuTargetIsDiscrete: false);

        Assert.True(LaptopCheckupService.IsBaselineGpuDiscrete(baseDgpu, true));
        Assert.False(LaptopCheckupService.IsBaselineGpuDiscrete(baseIgpu, true));
        Assert.Null(LaptopCheckupService.ComputeBaselineComboScore(baseCpu, null, null));
        Assert.Null(LaptopCheckupService.ComputeBaselineComboScore(null, baseDgpu, null));
        Assert.Equal(10959, LaptopCheckupService.ComputeBaselineComboScore(baseCpu, baseDgpu, null));

        // #108 & #109: STA UI checks (always-visible top strip above chart, baseline display before run, 4 cards hybrid vs 3 cards iGPU-only, cooling card in bottom left column).
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            var prevLang = L.OverrideForTests;
            try
            {
                L.OverrideForTests = AppLanguage.Russian;

                // Hybrid laptop with saved baseline, BEFORE running a test: top bar is visible above chart and displays baseline scores!
                var store = new ThermalBaselineStore { Cpu = baseCpu, Gpu = baseDgpu };
                using (var wiz = LaptopCheckupWizardForm.BuildDialogForTest(
                    4, seedStep5Results: false, hasDiscreteGpuOverride: true, baselineStoreOverride: store))
                {
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();

                    var scores = wiz.Controls.Find("pnlThermalScores", true).Single();
                    var chartCard = wiz.Controls.Find("pnlStep5ChartCard", true).Single();
                    var leftCol = wiz.Controls.Find("pnlThermalLeftColumn", true).Single();
                    var coolingCard = wiz.Controls.Find("kpiCardCooling", true).Single();
                    var cpuCard = wiz.Controls.Find("kpiCardCpu", true).Single();
                    var dgpuCard = wiz.Controls.Find("kpiCardGpu", true).Single();
                    var igpuCard = wiz.Controls.Find("kpiCardIgpu", true).Single();
                    var comboCard = wiz.Controls.Find("kpiCardCombo", true).Single();
                    var lblComboVal = wiz.Controls.Find("lblThermalPerfScore", true).OfType<Label>().Single();

                    Assert.True(scores.Visible);
                    Assert.True(scores.Top < chartCard.Top, $"Expected pnlThermalScores above chartCard ({scores.Top} < {chartCard.Top})");
                    Assert.Equal(4, scores.Controls.Count);
                    Assert.Same(cpuCard, scores.Controls[0]);
                    Assert.Same(dgpuCard, scores.Controls[1]);
                    Assert.Same(igpuCard, scores.Controls[2]);
                    Assert.Same(comboCard, scores.Controls[3]);
                    Assert.Same(leftCol, coolingCard.Parent);
                    Assert.False(coolingCard.Visible);
                    Assert.Contains("10", lblComboVal.Text); // Baseline Combo 10 646 shown before run!
                }

                // iGPU-only laptop: 3 cards (CPU | iGPU | Combo), no separate kpiCardIgpu.
                using (var igpuWiz = LaptopCheckupWizardForm.BuildDialogForTest(
                    4, seedStep5Results: true, hasDiscreteGpuOverride: false))
                {
                    igpuWiz.ShowInTaskbar = false;
                    igpuWiz.Opacity = 0;
                    igpuWiz.Show();
                    Application.DoEvents();

                    var scores = igpuWiz.Controls.Find("pnlThermalScores", true).Single();
                    var coolingCard = igpuWiz.Controls.Find("kpiCardCooling", true).Single();
                    Assert.True(scores.Visible);
                    Assert.Equal(3, scores.Controls.Count);
                    Assert.Empty(igpuWiz.Controls.Find("kpiCardIgpu", true));
                    Assert.True(coolingCard.Visible);
                }
            }
            catch (Exception ex) { uiErr = ex; }
            finally { L.OverrideForTests = prevLang; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 12 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound13_FullCpuGpuTuningLimits_NegativeGpuOffset_AndCleanPresetLabels()
    {
        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;

            // Negative GPU offset (downclock) must NOT be mislabeled as "GPU OC"; positive offset MUST say "GPU OC".
            Assert.True(LaptopCheckupService.IsGpuNegativeOffsetOnly(-150, -200));
            Assert.True(LaptopCheckupService.IsGpuNegativeOffsetOnly(-100, 0));
            Assert.False(LaptopCheckupService.IsGpuNegativeOffsetOnly(120, -100));
            Assert.False(LaptopCheckupService.IsGpuNegativeOffsetOnly(0, 0));

            string downclock = LaptopCheckupService.FormatGpuTuningShort(true, -150, -200, 1200);
            Assert.Contains("▼ GPU -150/-200 MHz", downclock, StringComparison.Ordinal);
            Assert.DoesNotContain("OC", downclock, StringComparison.Ordinal);
            Assert.Contains("GPU ≤1200 MHz", downclock, StringComparison.Ordinal);

            string ocPlusCap = LaptopCheckupService.FormatGpuTuningShort(true, 120, 300, 0);
            Assert.Contains("▲ GPU +120/+300 MHz", ocPlusCap, StringComparison.Ordinal);

            // Clean localized preset names replace raw "15s" / "16s" in History Conditions (no misleading "Quick" preset).
            Assert.Equal("1 ядро", LaptopCheckupService.FormatHistoryPresetLabel("16s", ThermalLoadProfile.SingleCore, 16));
            Assert.Equal("Стандарт", LaptopCheckupService.FormatHistoryPresetLabel("Standard", ThermalLoadProfile.AllCoreCooling, 120));
            Assert.Equal("Глубокий", LaptopCheckupService.FormatHistoryPresetLabel("Deep", ThermalLoadProfile.GpuD3d11, 300));

            // IsCpuIntentionallyCapped recognizes CPU max throttle percent < 100% as well as Turbo off & MHz cap.
            Assert.True(LaptopCheckupService.IsCpuIntentionallyCapped(2, 0, 80));
            Assert.False(LaptopCheckupService.IsCpuIntentionallyCapped(2, 0, 100));

            // History conditions summary shows Turbo off/Efficient, CPU MHz/%, EPP, GPU downclock & GPU MHz limit.
            var quietHist = new BenchmarkHistoryEntry(
                "r13-quiet", DateTime.UtcNow, "DRA-XX", ThermalBaselineSlot.Gpu, ThermalLoadProfile.GpuD3d11,
                IsDiscreteGpu: true, DurationSeconds: 120,
                CpuSingleScore: null, CpuMultiScore: null, CpuScore: null, GpuScore: 203829, ComboScore: null, CoolingScore: 100,
                PeakCpuTempC: 59, SustainedCpuTempC: 57, PeakGpuTempC: 54, AvgGpuTempC: 53,
                SustainedCpuWatts: 7.3, AvgGpuWatts: 35.9, SustainedCpuGhz: 1.93, CoolDownDropC: 8,
                OnAcPower: true, PowerModeLabel: "Smart", VerdictLabel: "OK", MedianGpuClockMhz: 1200,
                GpuOcEnabled: true, GpuOcLabel: "-150/-200 MHz", PresetLabel: "Standard", Note: null,
                CpuTurboBoostMode: 3, CpuMaxFreqMhz: 2500, CpuMaxThrottlePercent: 85, CpuEppPercent: 80,
                GpuClockLimitMhz: 1200, GpuCoreOffsetMhz: -150, GpuMemOffsetMhz: -200);
            string cond = LaptopCheckupService.FormatHistoryConditionsSummary(quietHist);
            Assert.Contains("CPU ≤2500", cond, StringComparison.Ordinal);
            Assert.Contains("CPU ≤85%", cond, StringComparison.Ordinal);
            Assert.Contains("EPP 80%", cond, StringComparison.Ordinal);
            Assert.Contains("▼ GPU -150/-200 MHz", cond, StringComparison.Ordinal);
            Assert.DoesNotContain("GPU OC", cond, StringComparison.Ordinal);
            Assert.Contains("GPU ≤1200 MHz", cond, StringComparison.Ordinal);
            Assert.Contains("Стандарт", cond, StringComparison.Ordinal);

            // Standalone SingleCore history entry omits meaningless GPU Stock and shows clean "1 ядро" label + Turbo off.
            var scHist = quietHist with
            {
                Slot = ThermalBaselineSlot.Cpu,
                LoadProfile = ThermalLoadProfile.SingleCore,
                DurationSeconds = 16,
                PresetLabel = "16s",
                GpuOcEnabled = false,
                GpuOcLabel = null,
                GpuCoreOffsetMhz = 0,
                GpuMemOffsetMhz = 0,
                GpuClockLimitMhz = 0,
                CpuTurboBoostMode = 0
            };
            string scCond = LaptopCheckupService.FormatHistoryConditionsSummary(scHist);
            Assert.Contains("Turbo выкл.", scCond, StringComparison.Ordinal);
            Assert.Contains("1 ядро", scCond, StringComparison.Ordinal);
            Assert.DoesNotContain("16s", scCond, StringComparison.Ordinal);
            Assert.DoesNotContain("Сток", scCond, StringComparison.Ordinal);

            // Leaderboard payload carries cpuEppPercent and gpuClockLimitMhz inside 47-field signed canonical JSON.
            var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                CpuSingleScore = 479, CpuMultiScore = 7045, CpuScore = 3600,
                CpuTurboBoostMode = 3, CpuMaxFreqMhz = 2500, CpuMaxThrottlePercent = 90, CpuEppPercent = 80
            };
            state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                LoadProfile = ThermalLoadProfile.GpuD3d11, GpuTargetIsDiscrete = true, GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
                GpuScore = 203829, GpuOcEnabled = true, GpuCoreOffsetMhz = -150, GpuMemOffsetMhz = -200, GpuClockLimitMhz = 1200
            };
            var payload = LaptopCheckupService.BuildLeaderboardPayload(state, hmacKeyOverride: "r13-secret-key");
            Assert.Equal(80, payload.CpuEppPercent);
            Assert.Equal(1200, payload.GpuClockLimitMhz);
            Assert.Equal(-150, payload.GpuCoreOffsetMhz);
            string canon = LaptopCheckupService.BuildCanonicalLeaderboardPayload(payload);
            Assert.Contains("\"cpuEppPercent\":80", canon, StringComparison.Ordinal);
            Assert.Contains("\"gpuClockLimitMhz\":1200", canon, StringComparison.Ordinal);
            Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { GpuClockLimitMhz = 1500 }, "r13-secret-key").Sig);
            Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { CpuEppPercent = 0 }, "r13-secret-key").Sig);
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void LiveTestPassRound14_V7NormalizedScale_VramTelemetry56Fields_ColoredHistoryAndMaintenanceTags()
    {
        var prevLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;

            // 1. Release v1 normalized GPU scale (÷25) and 55/45 × 1.5 Combo formula.
            Assert.Equal(1, LaptopCheckupService.CurrentBenchVersion);
            Assert.Equal(13960, LaptopCheckupService.ComputeGpuScore(3489960.0, null));
            Assert.Equal(5961, LaptopCheckupService.ComputeGpuScore(1490220.0, null));
            Assert.Equal(10959, LaptopCheckupService.ComputeOverallPerformanceScore(951, 9379, 13960));

            // 2. Dedicated VRAM rounding (DXGI DedicatedVideoMemoryBytes -> GB) + real WDDM SharedSystemMemory for iGPU.
            Assert.Equal(8, LaptopCheckupService.ConvertDedicatedVramMbToGb(7957));
            Assert.Equal(6, LaptopCheckupService.ConvertDedicatedVramMbToGb(5921));
            Assert.Equal(4, LaptopCheckupService.ConvertDedicatedVramMbToGb(3960));
            Assert.Null(LaptopCheckupService.ConvertDedicatedVramMbToGb(128));

            // 3. 60-field signed canonical JSON includes all telemetry, stability, coolDown, VRAM & WDDM shared VRAM fields + 14 maintenance/age/mod tags.
            var state = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                MeasureStats = null,
                CpuSingleScore = 951, CpuMultiScore = 9379, CpuScore = 5280,
                PeakCpuTempC = 101, SustainedCpuTempC = 96,
                SustainedCpuWatts = 73.6, PeakCpuWatts = 81.2,
                SustainedCpuGhz = 3.38, PeakCpuGhz = 4.55
            };
            state.ThermalSlotResults[ThermalBaselineSlot.Gpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                MeasureStats = null,
                LoadProfile = ThermalLoadProfile.GpuD3d11,
                GpuTargetIsDiscrete = true,
                GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
                GpuScore = 13960,
                PeakGpuTempC = 84, AvgGpuTempC = 81,
                AvgGpuWatts = 99.8, PeakGpuWatts = 108.4,
                MedianGpuClockMhz = 2580, PeakGpuClockMhz = 2655,
                GpuTotalVramMb = 7957,
                GpuSharedVramMb = 16384
            };

            var payload = LaptopCheckupService.BuildLeaderboardPayload(
                state,
                tags: ["dust_cleaned", "repaste_cpu", "age_1_2y", "thermal_mod"],
                hmacKeyOverride: "r14-secret-key");

            Assert.Equal(1, payload.BenchVersion);
            Assert.Equal(96, payload.CpuMedianC);
            Assert.Equal(81.2, payload.CpuMaxW);
            Assert.Equal(3.38, payload.CpuMedianGhz);
            Assert.Equal(4.55, payload.CpuMaxGhz);
            Assert.Equal(81, payload.GpuMedianC);
            Assert.Equal(108.4, payload.GpuMaxW);
            Assert.Equal(2580, payload.GpuMedianMhz);
            Assert.Equal(2655, payload.GpuMaxMhz);
            Assert.Equal(8, payload.GpuVramGb);
            Assert.Null(payload.GpuSharedVramGb); // dGPU reports dedicated VRAM only
            Assert.NotNull(payload.Tags);
            Assert.Equal<string>(["age_1_2y", "dust_cleaned", "repaste_cpu", "thermal_mod"], payload.Tags!);

            string canon = LaptopCheckupService.BuildCanonicalLeaderboardPayload(payload);
            using (var doc = System.Text.Json.JsonDocument.Parse(canon))
            {
                var keys = doc.RootElement.EnumerateObject().Select(pr => pr.Name).ToList();
                Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), keys);
                Assert.Equal(90, keys.Count);
            }
            Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { GpuVramGb = 12 }, "r14-secret-key").Sig);
            Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { CpuMedianGhz = 4.0 }, "r14-secret-key").Sig);

            // iGPU payload reports real WDDM GpuSharedVramGb and only sets GpuVramGb when BIOS UMA >= 1 GB (e.g. AMD 4 GB UMA).
            var igpuState = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            igpuState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = state.ThermalSlotResults[ThermalBaselineSlot.Gpu] with
            {
                GpuTargetIsDiscrete = false,
                GpuAdapterName = "Intel(R) Arc(TM) Graphics",
                GpuScore = 5961,
                GpuTotalVramMb = 128,
                GpuSharedVramMb = 16128
            };
            var igpuPayload = LaptopCheckupService.BuildLeaderboardPayload(igpuState, hmacKeyOverride: "r14-secret-key");
            Assert.Equal("iGPU", igpuPayload.GpuType);
            Assert.Null(igpuPayload.GpuVramGb);
            Assert.Equal(16, igpuPayload.GpuSharedVramGb);

            // AMD iGPU with 4 GB BIOS UMA reports both GpuVramGb=4 and GpuSharedVramGb=6 cleanly.
            var amdUmaState = new LaptopCheckupState(LaptopCheckupService.CreateSyntheticSnapshotForTest());
            amdUmaState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = state.ThermalSlotResults[ThermalBaselineSlot.Gpu] with
            {
                GpuTargetIsDiscrete = false,
                GpuAdapterName = "AMD Radeon 780M Graphics",
                GpuScore = 5200,
                GpuTotalVramMb = 4096,
                GpuSharedVramMb = 6144
            };
            var amdUmaPayload = LaptopCheckupService.BuildLeaderboardPayload(amdUmaState, hmacKeyOverride: "r14-secret-key");
            Assert.Equal("iGPU", amdUmaPayload.GpuType);
            Assert.Equal(4, amdUmaPayload.GpuVramGb);
            Assert.Equal(6, amdUmaPayload.GpuSharedVramGb);

            // 4. History entry records BenchVersion=1 and DisplayOutput, shown in Conditions and CSV.
            var histEntry = LaptopCheckupService.CreateHistoryEntryFromResult(
                state.ThermalSlotResults[ThermalBaselineSlot.Gpu] with { DisplayOutput = "Internal (iGPU) + External (dGPU)" },
                "DRA-XX");
            Assert.Equal(1, histEntry.BenchVersion);
            Assert.Equal("Internal (iGPU) + External (dGPU)", histEntry.DisplayOutput);
            string histCond = LaptopCheckupService.FormatHistoryConditionsSummary(histEntry);
            Assert.Contains("v1", histCond, StringComparison.Ordinal);
            Assert.Contains("Встроенный (iGPU) + Внешний (dGPU)", histCond, StringComparison.Ordinal);
            string histCsv = LaptopCheckupService.BuildBenchmarkHistoryCsv(state, [histEntry]);
            Assert.Contains("v1", histCsv, StringComparison.Ordinal);
            Assert.Contains("Встроенный (iGPU) + Внешний (dGPU)", histCsv, StringComparison.Ordinal);

            // 5. STA UI checks: Step 5 has Open Folder button, Preview Dialog handles mutual exclusion & age combo live.
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                try
                {
                    using (var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true))
                    {
                        wiz.ShowInTaskbar = false;
                        wiz.Opacity = 0;
                        wiz.Show();
                        Application.DoEvents();
                        Assert.NotEmpty(wiz.Controls.Find("btnThermalOpenHistoryFolder", true));
                    }

                    using var dlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest("r14-ui-key");
                    dlg.ShowInTaskbar = false;
                    dlg.Opacity = 0;
                    dlg.Show();
                    Application.DoEvents();

                    var chkNew = EnumerateControls(dlg).OfType<System.Windows.Forms.CheckBox>().Single(c => c.Name == "chkLeaderboardTagBrandNew");
                    var chkUnserv = EnumerateControls(dlg).OfType<System.Windows.Forms.CheckBox>().Single(c => c.Name == "chkLeaderboardTagUnserviced");
                    var cmbAge = EnumerateControls(dlg).OfType<System.Windows.Forms.ComboBox>().Single(c => c.Name == "cmbLeaderboardAge");
                    var txtJson = EnumerateControls(dlg).OfType<System.Windows.Forms.TextBox>().Single(c => c.Name == "txtLeaderboardJson");

                    chkNew.Checked = true;
                    cmbAge.SelectedIndex = 1; // age_lt_6m
                    Assert.Contains("\"brand_new\"", txtJson.Text, StringComparison.Ordinal);
                    Assert.Contains("\"age_lt_6m\"", txtJson.Text, StringComparison.Ordinal);

                    // Mutual exclusion: checking stock_unserviced automatically unchecks brand_new.
                    chkUnserv.Checked = true;
                    Assert.False(chkNew.Checked);
                    Assert.Contains("\"stock_unserviced\"", txtJson.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("\"brand_new\"", txtJson.Text, StringComparison.Ordinal);
                }
                catch (Exception ex) { uiErr = ex; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 14 UI test failed: {uiErr}");
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void LiveTestPassRound16_UnifiedComboHistory_CompareBars_SubmitFromHistory_TelemetryIsolation_AndDeckMigration()
    {
        var prevLang = L.OverrideForTests;
        string? prevPinned = HardwareSettings.DeckPinnedActionsRaw;
        bool prevMigrated = HardwareSettings.DeckV170BenchmarkMigrated;
        string tempDir = Path.Combine(Path.GetTempPath(), $"mt_r16_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            string histPath = Path.Combine(tempDir, "benchmark_history.json");
            string basePath = Path.Combine(tempDir, "thermal_baseline.json");

            // 1. Telemetry isolation (Trap #1): GPU-only run must NOT leak idle CPU temp/watts; CPU-only run must NOT leak idle GPU temp/watts.
            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
            {
                IsLaptop = true,
                SystemModel = "DRA-XX",
                SystemFamily = "HONOR MagicBook Pro 16",
                CpuName = "Intel Core Ultra 7 155H",
                GpuSummary = "NVIDIA GeForce RTX 4060 Laptop GPU",
                RamSummary = "32 GB LPDDR5X",
                DisplayOutput = "Internal (iGPU) + External (dGPU)"
            };
            var gpuOnlyState = new LaptopCheckupState(snap);
            gpuOnlyState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                LoadProfile = ThermalLoadProfile.GpuD3d11,
                GpuTargetIsDiscrete = true,
                GpuAdapterName = "NVIDIA GeForce RTX 4060 Laptop GPU",
                GpuScore = 21662,
                PeakCpuTempC = 64, SustainedCpuTempC = 60, SustainedCpuWatts = 14.5, PeakCpuWatts = 22.0,
                PeakGpuTempC = 87, AvgGpuTempC = 84, AvgGpuWatts = 104.4, PeakGpuWatts = 115.0,
                MedianGpuClockMhz = 2505, PeakGpuClockMhz = 2580,
                GpuThroughputDropPercent = 1.2, CoolDownDropC = 34, CoolingScore = 91,
                MeasureStats = null
            };
            var gpuOnlyPayload = LaptopCheckupService.BuildLeaderboardPayload(gpuOnlyState, hmacKeyOverride: "r16-key");
            Assert.Null(gpuOnlyPayload.CpuPeakC);
            Assert.Null(gpuOnlyPayload.CpuMedianC);
            Assert.Null(gpuOnlyPayload.CpuAvgW);
            Assert.Null(gpuOnlyPayload.CpuMaxW);
            Assert.Null(gpuOnlyPayload.CpuStabilityPct);
            Assert.Equal(21662, gpuOnlyPayload.GpuScore);
            Assert.Equal(87, gpuOnlyPayload.GpuPeakC);
            Assert.Equal(84, gpuOnlyPayload.GpuMedianC);
            Assert.Equal(104.4, gpuOnlyPayload.GpuAvgW);
            Assert.Equal(98.8, gpuOnlyPayload.GpuStabilityPct);
            Assert.Equal(34, gpuOnlyPayload.CoolDownDropC);

            var cpuOnlyState = new LaptopCheckupState(snap);
            cpuOnlyState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
            {
                DurationSeconds = 120,
                LoadProfile = ThermalLoadProfile.AllCoreCooling,
                CpuSingleScore = 959, CpuMultiScore = 9919, CpuScore = 5439,
                PeakCpuTempC = 101, SustainedCpuTempC = 99, SustainedCpuWatts = 70.6, PeakCpuWatts = 80.1,
                SustainedCpuGhz = 3.52, PeakCpuGhz = 4.69,
                PeakGpuTempC = 45, AvgGpuTempC = 44, AvgGpuWatts = 4.0,
                ThroughputDropPercent = 0.8, CoolDownDropC = 30, CoolingScore = 88,
                MeasureStats = null
            };
            var cpuOnlyPayload = LaptopCheckupService.BuildLeaderboardPayload(cpuOnlyState, hmacKeyOverride: "r16-key");
            Assert.Null(cpuOnlyPayload.GpuPeakC);
            Assert.Null(cpuOnlyPayload.GpuMedianC);
            Assert.Null(cpuOnlyPayload.GpuAvgW);
            Assert.Null(cpuOnlyPayload.GpuStabilityPct);
            Assert.Equal(9919, cpuOnlyPayload.CpuMultiScore);
            Assert.Equal(101, cpuOnlyPayload.CpuPeakC);
            Assert.Equal(99.2, cpuOnlyPayload.CpuStabilityPct);
            Assert.Equal(30, cpuOnlyPayload.CoolDownDropC);

            // 2. Single-Core at 96 °C (normal boost peak on Intel Core Ultra) must NOT be flagged as ThermalThrottling.
            var scSamples = new List<ThermalSamplePoint>();
            for (int s = 0; s <= 20; s++)
                scSamples.Add(new ThermalSamplePoint(s, false, 96, 28.0, 4.69, 12, 2400, 2400, 40, 45, 0.0, 95.0, IsSingleCore: true));
            var scAnalyzed = LaptopCheckupService.AnalyzeCoolingSamples(
                scSamples, ThermalLoadProfile.SingleCore, targetLoadSec: 20, targetCoolDownSec: 0,
                onAcStart: true, onAcEnd: true, batStartPct: 100, batEndPct: 100,
                completedFullDuration: true, thermalAutoStopped: false);
            Assert.Equal(CoolingVerdict.Normal, scAnalyzed.Verdict);

            // 3. Unified ◆ Комбо history entry + automatic baseline star + full CSV/HTML passport + submit from history.
            var scRes = cpuOnlyState.ThermalSlotResults[ThermalBaselineSlot.Cpu] with
            {
                LoadProfile = ThermalLoadProfile.SingleCore,
                DurationSeconds = 20,
                CpuSingleScore = 959,
                CpuMultiScore = null,
                CpuScore = 959
            };
            var mcRes = cpuOnlyState.ThermalSlotResults[ThermalBaselineSlot.Cpu];
            var gpuRes = gpuOnlyState.ThermalSlotResults[ThermalBaselineSlot.Gpu] with { DisplayOutput = "Internal (iGPU) + External (dGPU)" };

            var comboEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                scRes, mcRes, gpuRes, "DRA-XX", out bool autoSaved, histPath, basePath, snapshot: snap);
            Assert.NotNull(comboEntry);
            Assert.True(autoSaved);
            Assert.Equal(ThermalLoadProfile.CpuAndGpu, comboEntry!.LoadProfile);
            Assert.True(comboEntry.ComboScore is > 0);
            Assert.Equal(959, comboEntry.CpuSingleScore);
            Assert.Equal(9919, comboEntry.CpuMultiScore);
            Assert.Equal(21662, comboEntry.GpuScore);
            Assert.Equal(99.2, comboEntry.CpuStabilityPercent);
            Assert.Equal(98.8, comboEntry.GpuStabilityPercent);
            Assert.Equal("Internal (iGPU) + External (dGPU)", comboEntry.DisplayOutput);
            Assert.Equal("Intel Core Ultra 7 155H", comboEntry.CpuName);
            Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", comboEntry.GpuAdapterName);

            var savedBaseStore = LaptopCheckupService.LoadThermalBaselineStore(basePath);
            Assert.True(LaptopCheckupService.IsHistoryEntryCurrentBaseline(comboEntry, savedBaseStore));
            Assert.True(LaptopCheckupService.IsHistoryEntryEligibleForLeaderboard(comboEntry));

            // Full passport CSV & HTML exports include laptop model, CPU, GPU, baseline star, stability % and DisplayOutput.
            string csv = LaptopCheckupService.BuildBenchmarkHistoryCsv(gpuOnlyState, [comboEntry], baselineStore: savedBaseStore);
            Assert.Contains("HONOR MagicBook Pro 16 (DRA-XX)", csv, StringComparison.Ordinal);
            Assert.Contains("Intel Core Ultra 7 155H", csv, StringComparison.Ordinal);
            Assert.Contains("NVIDIA GeForce RTX 4060 Laptop GPU", csv, StringComparison.Ordinal);
            Assert.Contains("★", csv, StringComparison.Ordinal);
            Assert.Contains("Встроенный (iGPU) + Внешний (dGPU)", csv, StringComparison.Ordinal);

            string html = LaptopCheckupService.BuildBenchmarkHistoryHtml(gpuOnlyState, [comboEntry], baselineStore: savedBaseStore);
            Assert.Contains("HONOR MagicBook Pro 16 (DRA-XX)", html, StringComparison.Ordinal);
            Assert.Contains("★", html, StringComparison.Ordinal);
            Assert.Contains("99.2%", html, StringComparison.Ordinal);

            // Submitting a saved history entry builds a valid signed 60-field leaderboard payload.
            var fromHistPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(
                comboEntry, snap, hmacKeyOverride: "r16-hist-key");
            Assert.Equal(comboEntry.ComboScore, fromHistPayload.ComboScore);
            Assert.Equal(959, fromHistPayload.CpuSingleScore);
            Assert.Equal(9919, fromHistPayload.CpuMultiScore);
            Assert.Equal(21662, fromHistPayload.GpuScore);
            Assert.Equal(99.2, fromHistPayload.CpuStabilityPct);
            Assert.Equal(98.8, fromHistPayload.GpuStabilityPct);
            Assert.Equal("Internal (iGPU) + External (dGPU)", fromHistPayload.DisplayOutput);
            Assert.NotNull(fromHistPayload.Sig);
            Assert.Equal(64, fromHistPayload.Sig!.Length);

            // 4. Deck one-time migration pins open_benchmark safely without exceeding MaxPinnedActions or re-adding after unpin.
            HardwareSettings.DeckV170BenchmarkMigrated = false;
            HardwareSettings.DeckPinnedActionsRaw = "toggle_dgpu,toggle_hz,toggle_battery";
            DeckLayoutSettings.EnsureDefaultBenchmarkPinnedOnce();
            Assert.True(HardwareSettings.DeckV170BenchmarkMigrated);
            Assert.Contains("open_benchmark", DeckLayoutSettings.GetPinnedActionIds());

            // Simulate user manually unpinning open_benchmark — second call must NOT re-add it.
            DeckLayoutSettings.SetPinnedActions(["toggle_dgpu", "toggle_hz", "toggle_battery"]);
            DeckLayoutSettings.EnsureDefaultBenchmarkPinnedOnce();
            Assert.DoesNotContain("open_benchmark", DeckLayoutSettings.GetPinnedActionIds());

            // Full 8-pin custom layout must NOT be overwritten.
            HardwareSettings.DeckV170BenchmarkMigrated = false;
            DeckLayoutSettings.SetPinnedActions(["toggle_dgpu", "toggle_hz", "toggle_battery", "toggle_overdrive", "toggle_turbo", "toggle_fn_lock", "open_gpu_oc", "toggle_wifi"]);
            DeckLayoutSettings.EnsureDefaultBenchmarkPinnedOnce();
            Assert.Equal(DeckLayoutSettings.MaxPinnedActions, DeckLayoutSettings.GetPinnedActionIds().Count);
            Assert.DoesNotContain("open_benchmark", DeckLayoutSettings.GetPinnedActionIds());

            // 5. STA UI check: Step 5 has baseline tips, Run Details, Submit from History, 10-col history with ☑ + Clock.
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                try
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();
                    Assert.NotEmpty(wiz.Controls.Find("btnThermalBaselineGuide", true));
                    Assert.NotEmpty(wiz.Controls.Find("btnHistDetails", true));
                    Assert.NotEmpty(wiz.Controls.Find("btnHistSubmitLeaderboard", true));
                    var dgv = wiz.Controls.Find("dgvThermalHistory", true).OfType<DataGridView>().Single();
                    Assert.Equal(11, dgv.Columns.Count);
                    Assert.Equal("colHistCmp", dgv.Columns[0].Name);
                    Assert.Equal("colHistDate", dgv.Columns[1].Name);
                    Assert.Equal("colHistCombo", dgv.Columns[3].Name);
                    Assert.Equal("colHistCpuSc", dgv.Columns[4].Name);
                    Assert.Equal("colHistCpu", dgv.Columns[5].Name);
                    Assert.Equal("colHistGpu", dgv.Columns[6].Name);
                    Assert.Equal("colHistTelemetry", dgv.Columns[8].Name);
                }
                catch (Exception ex) { uiErr = ex; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 16 UI test failed: {uiErr}");
        }
        finally
        {
            HardwareSettings.DeckPinnedActionsRaw = prevPinned;
            HardwareSettings.DeckV170BenchmarkMigrated = prevMigrated;
            L.OverrideForTests = prevLang;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LiveTestPassRound17_UniformGpuAlu_SingleFan_AmdAdl_ExactIgpu_AndExtendedPassport69Fields()
    {
        // #134: Single-fan iGPU-only laptop (e.g. HONOR MagicBook X Pro FRI-HXX: Fan1=4162 RPM, Fan2=0 RPM) must NOT trigger FanAnomaly.
        var singleFanSamples = Enumerable.Range(1, 12)
            .Select(i => new ThermalSamplePoint(i, false, 82, 50, null, 100, 4162, 0, 50, null, 0, 120))
            .ToList();
        var singleFanRes = LaptopCheckupService.AnalyzeCoolingSamples(
            singleFanSamples, ThermalLoadProfile.AllCoreCooling, 12, 0, true, true, 100, 100, true, false, dualFanExpected: false);
        Assert.NotEqual(CoolingVerdict.FanAnomaly, singleFanRes.Verdict);
        Assert.False(singleFanRes.FanAsymmetryDetected);
        Assert.Equal(4162, singleFanRes.Fan1MaxRpm);
        Assert.Null(singleFanRes.Fan2MaxRpm);

        // Dual-fan laptop (dGPU) with Fan2 stuck at 0 RPM MUST still trigger FanAnomaly.
        var dualFanFail = LaptopCheckupService.AnalyzeCoolingSamples(
            singleFanSamples, ThermalLoadProfile.AllCoreCooling, 12, 0, true, true, 100, 100, true, false, dualFanExpected: true);
        Assert.Equal(CoolingVerdict.FanAnomaly, dualFanFail.Verdict);
        Assert.True(dualFanFail.FanAsymmetryDetected);

        // Single-fan laptop where the ONLY fan is dead (<=500 RPM at >=85C) MUST still trigger FanAnomaly.
        var deadSingleFan = Enumerable.Range(1, 12)
            .Select(i => new ThermalSamplePoint(i, false, 90, 50, null, 100, 120, 0, 50, null, 0, 100))
            .ToList();
        var deadSingleRes = LaptopCheckupService.AnalyzeCoolingSamples(
            deadSingleFan, ThermalLoadProfile.AllCoreCooling, 12, 0, true, true, 100, 100, true, false, dualFanExpected: false);
        Assert.Equal(CoolingVerdict.FanAnomaly, deadSingleRes.Verdict);
        Assert.True(deadSingleRes.FansNotSpinningUnderLoad);

        // #135/#136: AMD ADL2 PMLOG & D3DKMT NodePerfData parsing.
        Assert.Equal(2700, IntegratedGpuMonitor.ParseD3dKmtNodeClockMhz(2_700_000_000UL));
        Assert.Null(IntegratedGpuMonitor.ParseD3dKmtNodeClockMhz(0UL));

        var pmSensors = new (int Supported, int Value)[32];
        pmSensors[1] = (1, 2700);  // GFXCLK MHz
        pmSensors[8] = (1, 67);    // EDGE C
        pmSensors[19] = (1, 99);   // ACTIVITY %
        pmSensors[23] = (1, 29);   // ASIC_POWER W
        pmSensors[30] = (1, 24);   // GFX_POWER W
        var parsedPm = IntegratedGpuMonitor.ParseAmdPmLogSensors(pmSensors);
        Assert.Equal(67, parsedPm.TempC);
        Assert.Equal(2700, parsedPm.ClockMhz);
        Assert.Equal(24.0, parsedPm.PowerWatts);
        Assert.Equal(99, parsedPm.LoadPercent);

        // #131: Exact iGPU model resolution from generic Windows adapter strings + CPU model.
        Assert.Equal("AMD Radeon 780M (12 CU)", HardwarePassportCollector.ResolveExactIntegratedGpuName("AMD Radeon(TM) Graphics", "AMD Ryzen 7 7840HS"));
        Assert.Equal("AMD Radeon RX Vega 8 (8 CU)", HardwarePassportCollector.ResolveExactIntegratedGpuName("AMD Radeon(TM) Graphics", "AMD Ryzen 7 5800H"));
        Assert.Equal("Intel Arc 8-Core (Xe-LPG, 128 EU)", HardwarePassportCollector.ResolveExactIntegratedGpuName("Intel(R) Arc(TM) Graphics", "Intel Core Ultra 7 155H"));
        Assert.Equal("AMD Radeon 780M Graphics", HardwarePassportCollector.ResolveExactIntegratedGpuName("AMD Radeon 780M Graphics", "AMD Ryzen 7 7840HS"));

        // #132: Extended zero-PII hardware passport helpers & 69-field canonical leaderboard payload.
        Assert.Equal("1 TB", HardwarePassportCollector.FormatStorageCapacity(1_024_209_543_168UL));
        Assert.Equal("512 GB", HardwarePassportCollector.FormatStorageCapacity(512_110_190_592UL));
        var multiDisks = new List<HardwareHealthCheckService.DiskStatus>
        {
            new("WD PC SN740 S/N: SECRET123", "OK", false, null, "NVMe", 1_024_209_543_168UL),
            new("Samsung 990 PRO", "OK", false, null, "NVMe", 2_000_398_934_016UL),
            new("SanDisk USB Flash", "OK", false, null, "USB", 64_000_000_000UL)
        };
        string? storageSummary = HardwarePassportCollector.BuildAllInternalStorageSummary(multiDisks);
        Assert.NotNull(storageSummary);
        Assert.Contains("WD PC SN740 1 TB (NVMe)", storageSummary);
        Assert.Contains("Samsung 990 PRO 2 TB (NVMe)", storageSummary);
        Assert.DoesNotContain("SECRET123", storageSummary);
        Assert.DoesNotContain("SanDisk", storageSummary);

        Assert.Equal("Soldered (4/4)", HardwarePassportCollector.FormatRamFormFactorSummary(
            new RamDetailsSummary(16.0, 4, 4, "Quad Channel", "LPDDR5", 6400), [0]));
        Assert.Equal("SO-DIMM (2/2)", HardwarePassportCollector.FormatRamFormFactorSummary(
            new RamDetailsSummary(32.0, 2, 2, "Dual Channel", "DDR5", 5600), [12, 12]));
        Assert.Equal("BOE0B9A", HardwarePassportCollector.FormatEdidPanelCode(['B', 'O', 'E', '\0'], ['0', 'B', '9', 'A', '\0']));
        Assert.Equal("15.9\"", HardwarePassportCollector.FormatPanelDiagonalInches(34, 22));
        Assert.Equal("60 / 120 / 165 Hz", HardwarePassportCollector.FormatSupportedRefreshRates([165, 60, 120, 60]));
        Assert.Equal("On", HardwarePassportCollector.ResolveVbsHvciStatus(2, [1, 2], 1));
        Assert.Equal("Off", HardwarePassportCollector.ResolveVbsHvciStatus(0, [], 0));

        // Verify all 69 canonical properties are serialized in strict alphabetical order.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap);
        state.ThermalSlotResults[ThermalBaselineSlot.Cpu] = new ThermalLoadTestResult(
            120, 46, 86, 84, null, 4100, 4050, 140.0, true, false, 0, true,
            SustainedCpuTempC: 84, CoolDownDropC: 24, PeakCpuWatts: 62.0, SustainedCpuWatts: 55.0,
            PeakCpuGhz: 4.1, SustainedCpuGhz: 3.5, ThroughputDropPercent: 1.5,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, Verdict: CoolingVerdict.Normal,
            CpuScore: 6800, CpuSingleScore: 950, CpuMultiScore: 9100, CoolingScore: 94,
            PowerModeLabel: "Performance");
        var payload = LaptopCheckupService.BuildLeaderboardPayload(state, hmacKeyOverride: "round17-test-key");
        Assert.Equal("16C / 22T", payload.CpuTopology);
        Assert.Equal("SO-DIMM (2/2)", payload.RamFormFactor);
        Assert.Equal("NVMe SSD 1 TB (NVMe)", payload.StorageSummary);
        Assert.Equal("BOE0B9A · 16.0\" · 2560x1600 · 8-bit · SDR", payload.PanelInfo);
        Assert.Equal("60 / 120 / 165 Hz", payload.SupportedRefreshRates);
        Assert.Equal("1.12", payload.BiosVersion);
        Assert.Equal(75, payload.BatteryDesignWh);
        Assert.Equal("Intel Wi-Fi 6E AX211", payload.WifiAdapter);
        Assert.Equal("On", payload.VbsHvci);

        string canonical = LaptopCheckupService.BuildCanonicalLeaderboardPayload(payload);
        using var doc = System.Text.Json.JsonDocument.Parse(canonical);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(90, keys.Count);
        var sorted = keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(sorted, keys);
    }

    [Fact]
    public void LiveTestPassRound18_IgpuThreshold_RamNominal_History1To1Parity_AndRedesignedSubmitDialog()
    {
        // #137: iGPU on CPU/APU die at 88/89 C with 99.7% stability must NOT trigger NVIDIA 87 C thermal throttling.
        var igpuSamples = Enumerable.Range(1, 15)
            .Select(i => new ThermalSamplePoint(i, false, 88, 50, null, 20, 3060, 0, 50, null, 0, 0,
                GpuTempC: i == 15 ? 89 : 88, GpuWatts: 31.0, GpuFps: 35.0, GpuWorkUnitsPerSec: 2_094_000.0))
            .ToList();
        var igpuRes = LaptopCheckupService.AnalyzeCoolingSamples(
            igpuSamples, ThermalLoadProfile.GpuD3d11, 15, 0, true, true, 100, 100, true, false,
            gpuAdapterName: "Intel Arc 8-Core (Xe-LPG, 128 EU)",
            gpuTargetIsDiscrete: false,
            dualFanExpected: false);
        Assert.Equal(CoolingVerdict.Normal, igpuRes.Verdict);
        Assert.True(igpuRes.CoolingScore >= 90, $"Expected healthy iGPU cooling score >= 90 at 88 C, got {igpuRes.CoolingScore}");

        // dGPU at 88/92 C MUST still flag ThermalThrottling.
        var dgpuHotSamples = Enumerable.Range(1, 15)
            .Select(i => new ThermalSamplePoint(i, false, 78, 50, null, 20, 4800, 4800, 80, null, 0, 0,
                GpuTempC: i == 15 ? 92 : 88, GpuWatts: 100.0, GpuFps: 60.0, GpuWorkUnitsPerSec: 5_000_000.0))
            .ToList();
        var dgpuHotRes = LaptopCheckupService.AnalyzeCoolingSamples(
            dgpuHotSamples, ThermalLoadProfile.GpuD3d11, 15, 0, true, true, 100, 100, true, false,
            gpuAdapterName: "NVIDIA GeForce RTX 4060 Laptop GPU",
            gpuTargetIsDiscrete: true,
            dualFanExpected: true);
        Assert.Equal(CoolingVerdict.ThermalThrottling, dgpuHotRes.Verdict);

        // #141b: Nominal RAM normalization (31.5 -> 32, 15.2 -> 16, 63.1 -> 64).
        Assert.Equal(32, LaptopCheckupService.NormalizeNominalRamGb(31.5));
        Assert.Equal(16, LaptopCheckupService.NormalizeNominalRamGb(15.2));
        Assert.Equal(64, LaptopCheckupService.NormalizeNominalRamGb(63.1));
        Assert.Equal(24, LaptopCheckupService.NormalizeNominalRamGb(23.4));
        Assert.Equal(8, LaptopCheckupService.NormalizeNominalRamGb(7.7));

        // #139 & #141a: STA UI verification of 1-to-1 History grid columns + Leaderboard Submit Preview Card & JSON Spoiler.
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            try
            {
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                Application.DoEvents();

                var dgv = wiz.Controls.Find("dgvThermalHistory", true).OfType<DataGridView>().Single();
                Assert.Equal(11, dgv.Columns.Count);
                Assert.Equal(DataGridViewContentAlignment.MiddleRight, dgv.Columns["colHistCombo"]!.HeaderCell.Style.Alignment);
                Assert.Equal(DataGridViewContentAlignment.MiddleRight, dgv.Columns["colHistCpuSc"]!.HeaderCell.Style.Alignment);
                Assert.Equal(DataGridViewContentAlignment.MiddleRight, dgv.Columns["colHistCpu"]!.HeaderCell.Style.Alignment);
                Assert.Equal(DataGridViewContentAlignment.MiddleRight, dgv.Columns["colHistGpu"]!.HeaderCell.Style.Alignment);
                Assert.Equal(DataGridViewContentAlignment.MiddleRight, dgv.Columns["colHistCool"]!.HeaderCell.Style.Alignment);

                using var lbDlg = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest("round18-key");
                lbDlg.ShowInTaskbar = false;
                lbDlg.Opacity = 0;
                lbDlg.Show();
                Application.DoEvents();

                Assert.NotEmpty(lbDlg.Controls.Find("pnlLeaderboardPreviewCard", true));
                var btnJson = lbDlg.Controls.Find("btnLeaderboardToggleJson", true).OfType<Button>().Single();
                var txtJson = lbDlg.Controls.Find("txtLeaderboardJson", true).OfType<TextBox>().Single();
                Assert.False(txtJson.Visible);
                btnJson.PerformClick();
                Application.DoEvents();
                Assert.True(txtJson.Visible);
                Assert.Contains("\"ramGb\": 16", txtJson.Text);
            }
            catch (Exception ex) { uiErr = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 18 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound19_Strict3ComponentCombo_AutoStopThresholds_ExternalHzFallback_AndBaselineStar()
    {
        // #142: Strict 3-component Combo score — NEVER fabricate from 2 components (MC+GPU or SC+GPU).
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(null, 9578, 21814));
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(963, null, 21814));
        Assert.Null(LaptopCheckupService.ComputeOverallPerformanceScore(963, 9578, null));
        Assert.Equal(13826, LaptopCheckupService.ComputeOverallPerformanceScore(963, 9578, 21814));

        // BuildLeaderboardPayload must also leave ComboScore = null when Single-Core is missing.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var twoCompState = new LaptopCheckupState(snap);
        twoCompState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = new ThermalLoadTestResult(
            120, 46, 86, 84, null, 4100, 4050, 140.0, true, false, 0, true,
            SustainedCpuTempC: 84, CoolDownDropC: 24, PeakCpuWatts: 62.0, SustainedCpuWatts: 55.0,
            LoadProfile: ThermalLoadProfile.AllCoreCooling, Verdict: CoolingVerdict.Normal,
            CpuScore: 9578, CpuSingleScore: null, CpuMultiScore: 9578, CoolingScore: 90, PowerModeLabel: "HUNTER");
        twoCompState.ThermalSlotResults[ThermalBaselineSlot.Gpu] = new ThermalLoadTestResult(
            120, 46, 68, 66, null, 4500, 4500, 0.0, true, false, 0, true,
            LoadProfile: ThermalLoadProfile.GpuD3d11, Verdict: CoolingVerdict.Normal,
            PeakGpuTempC: 83, AvgGpuTempC: 81, GpuScore: 21814, CoolingScore: 88, GpuTargetIsDiscrete: true, PowerModeLabel: "HUNTER");
        var twoCompPayload = LaptopCheckupService.BuildLeaderboardPayload(twoCompState, hmacKeyOverride: "r19-key");
        Assert.Null(twoCompPayload.ComboScore);
        Assert.Null(LaptopCheckupService.ComputeCleanPerformanceSummary(twoCompState).OverallScore);

        // With all 3 components (SC + MC + GPU), ComboScore is populated identically.
        twoCompState.ThermalSlotResults[ThermalBaselineSlot.Cpu] = twoCompState.ThermalSlotResults[ThermalBaselineSlot.Cpu] with { CpuSingleScore = 963 };
        var threeCompPayload = LaptopCheckupService.BuildLeaderboardPayload(twoCompState, hmacKeyOverride: "r19-key");
        Assert.Equal(13826, threeCompPayload.ComboScore);
        Assert.Equal(13826, LaptopCheckupService.ComputeCleanPerformanceSummary(twoCompState).OverallScore);

        // #145: Split overheat auto-stop thresholds (CPU >= 105 C, dGPU >= 92 C, iGPU >= 102 C, Battery >= 50 C).
        Assert.Equal(105, LaptopCheckupService.CpuOverheatThresholdC);
        Assert.Equal(92, LaptopCheckupService.GpuOverheatThresholdC);
        Assert.Equal(102, LaptopCheckupService.IgpuOverheatThresholdC);
        Assert.Equal(50, LaptopCheckupService.BatteryOverheatThresholdC);

        // Healthy Core Ultra 7 155H at 101 C CPU + healthy iGPU at 94 C must NOT trigger auto-stop even after 30 s.
        long cMs = -1, gMs = -1, bMs = -1;
        for (long t = 0; t <= 30_000; t += 1000)
            Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cMs, ref gMs, ref bMs, t, 101, 94, 42, enabled: true, gpuIsIntegrated: true));

        // Same 94 C on dGPU MUST trigger after 10 s.
        cMs = -1; gMs = -1; bMs = -1;
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cMs, ref gMs, ref bMs, 0, 75, 94, 38, enabled: true, gpuIsIntegrated: false));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cMs, ref gMs, ref bMs, 10_000, 75, 94, 38, enabled: true, gpuIsIntegrated: false));

        // iGPU at 102 C MUST trigger after 10 s.
        cMs = -1; gMs = -1; bMs = -1;
        Assert.False(LaptopCheckupService.EvaluateThermalAutoStop(ref cMs, ref gMs, ref bMs, 0, 99, 102, 38, enabled: true, gpuIsIntegrated: true));
        Assert.True(LaptopCheckupService.EvaluateThermalAutoStop(ref cMs, ref gMs, ref bMs, 10_000, 99, 102, 38, enabled: true, gpuIsIntegrated: true));

        // #144: RecordCompletedComboAndAutoBaselines populates Cpu, Gpu, AND CpuAndGpu slots linked via SourceHistoryId -> star matches!
        string tmpDir = Path.Combine(Path.GetTempPath(), "MagicTray_R19_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        try
        {
            string histPath = Path.Combine(tmpDir, "history.json");
            string basePath = Path.Combine(tmpDir, "baseline.json");
            var scRun = twoCompState.ThermalSlotResults[ThermalBaselineSlot.Cpu] with
            {
                LoadProfile = ThermalLoadProfile.SingleCore, CpuSingleScore = 963, CpuMultiScore = null, CpuScore = 963
            };
            var mcRun = twoCompState.ThermalSlotResults[ThermalBaselineSlot.Cpu];
            var gpuRun = twoCompState.ThermalSlotResults[ThermalBaselineSlot.Gpu];
            var comboEntry = LaptopCheckupService.RecordCompletedComboAndAutoBaselines(
                scRun, mcRun, gpuRun, "HONOR DRA-XX", out bool autoSaved, histPath, basePath, snap);
            Assert.NotNull(comboEntry);
            Assert.True(autoSaved);
            Assert.Equal(13826, comboEntry!.ComboScore);

            var savedStore = LaptopCheckupService.LoadThermalBaselineStore(basePath);
            Assert.NotNull(savedStore.Cpu);
            Assert.NotNull(savedStore.Gpu);
            Assert.NotNull(savedStore.CpuAndGpu);
            Assert.Equal(comboEntry.Id, savedStore.Cpu!.SourceHistoryId);
            Assert.Equal(comboEntry.Id, savedStore.Gpu!.SourceHistoryId);
            Assert.Equal(comboEntry.Id, savedStore.CpuAndGpu!.SourceHistoryId);
            Assert.Equal(13826, savedStore.CpuAndGpu.ComboScore);
            Assert.True(LaptopCheckupService.IsHistoryEntryCurrentBaseline(comboEntry, savedStore));

            // #144b: Top-button TrySaveThermalBaselineFromResult with sourceHistoryId links star even > 10 min after capture.
            string basePath2 = Path.Combine(tmpDir, "baseline2.json");
            Assert.True(LaptopCheckupService.TrySaveThermalBaselineFromResult(
                ThermalBaselineSlot.Gpu, gpuRun, "HONOR DRA-XX", basePath2, sourceHistoryId: comboEntry.Id));
            var store2 = LaptopCheckupService.LoadThermalBaselineStore(basePath2);
            var oldEntry = comboEntry with { CapturedAtUtc = DateTime.UtcNow.AddMinutes(-20) };
            Assert.True(LaptopCheckupService.IsHistoryEntryCurrentBaseline(oldEntry, store2));
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        // #143: Active primary display fallback returns a clean list (never throws on headless/external-only hosts).
        var fallbackRates = GpuController.GetActivePrimaryDisplayRefreshRatesFallback();
        Assert.NotNull(fallbackRates);

        // #145 UI check: chkOverheatAutoStop displays updated >=105° label.
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            try
            {
                using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                wiz.ShowInTaskbar = false;
                wiz.Opacity = 0;
                wiz.Show();
                Application.DoEvents();
                var chk = wiz.Controls.Find("chkOverheatAutoStop", true).OfType<CheckBox>().Single();
                Assert.Contains("105", chk.Text);
            }
            catch (Exception ex) { uiErr = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 19 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound20_SmbiosBiosPriority_WifiAdapterNormalization_AndSelfCheckFields()
    {
        // #146: True SMBIOS version takes priority over spoofed registry BIOSVersion (e.g. GalaxyBookMask),
        // while registry remains fallback when SMBIOS is empty.
        Assert.Equal("1.15", HardwarePassportCollector.FormatShortBiosVersion("1.15", "P04AJN.062.230519.PS"));
        Assert.Equal("1.15", HardwarePassportCollector.FormatShortBiosVersion("  1.15  ", "FAKE"));
        Assert.Equal("1.12", HardwarePassportCollector.FormatShortBiosVersion(null, "1.12"));
        Assert.Equal("1.12", HardwarePassportCollector.FormatShortBiosVersion("   ", "1.12"));
        Assert.Null(HardwarePassportCollector.FormatShortBiosVersion(null, null));

        // #147: Long Qualcomm/Intel Wi-Fi adapter names strip verbose Windows suffix and never cut mid-word.
        string? qcom = HardwarePassportCollector.NormalizeWifiAdapterLabel(
            "Qualcomm WCN685x Wi-Fi 6E Dual Band Simultaneous (DBS) WiFiCx Network Adapter");
        Assert.Equal("Qualcomm WCN685x Wi-Fi 6E Dual Band Simultaneous (DBS)", qcom);
        Assert.DoesNotContain("WiFiCx Ne", qcom!);
        Assert.True(qcom!.Length <= 80);

        Assert.Equal("Intel(R) Wi-Fi 6E AX211 160MHz", HardwarePassportCollector.NormalizeWifiAdapterLabel("Intel(R) Wi-Fi 6E AX211 160MHz"));
        Assert.Equal("MediaTek Wi-Fi 6E MT7922 (RZ616) 160MHz", HardwarePassportCollector.NormalizeWifiAdapterLabel("MediaTek Wi-Fi 6E MT7922 (RZ616) 160MHz Wireless Network Adapter"));

        // Very long unknown name (> 80 chars) truncates strictly on word boundary.
        string? longWifi = HardwarePassportCollector.NormalizeWifiAdapterLabel(
            "SuperLongVendor UltraWideband Wi-Fi 7 Tri-Band Multi-Link Operation Enterprise Edition Controller Module");
        Assert.NotNull(longWifi);
        Assert.True(longWifi!.Length <= 80);
        Assert.False(longWifi.EndsWith("Controlle", StringComparison.Ordinal));

        // #150: Self-check report prints BiosVersion and RamGb under [Hardware].
        var scSnap = new SelfCheckSnapshot(
            Version: "1.7.0",
            ProcessPath: @"C:\MagicTray\MagicTray.exe",
            Framework: ".NET 10.0",
            OsVersion: "Windows 11",
            IsAdmin: true,
            StartupRegistered: true,
            StartupPathTransient: false,
            StartupTargetPath: @"C:\MagicTray\MagicTray.exe",
            StartupMatchesCurrentExe: true,
            LogPath: @"C:\MagicTray\MagicTray.log",
            LogExists: true,
            LogSizeBytes: 1024,
            OtherMagicTrayProcesses: 0,
            ModelName: "FRI-HXX",
            BoardName: "FRI-HXX-PCB",
            CpuName: "AMD Ryzen 7 7840HS",
            CpuVendor: CpuVendor.Amd,
            IgpuVendor: IntegratedGpuVendor.Amd,
            Archetype: HonorArchetype.AmdIgpu,
            IsHonorDevice: true,
            HasHonorWmi: true,
            SupportsHonorWinModes: false,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: false,
            HasMagneticCamera: false,
            MinRefreshHz: 48,
            MaxRefreshHz: 60,
            CurrentRefreshHz: 60,
            SupportedRefreshRatesText: "48,60",
            HasDiscreteNvidiaGpu: false,
            DiscreteGpuName: "",
            DgpuPowerState: GpuController.DgpuPowerState.NotPresent,
            HasMonitorOnNvidia: false,
            DisplayCount: 1,
            BuiltInDisplayActive: true,
            BuiltInColorPipeline: ExtendedTools.DisplayColorPipelineState.Sdr,
            ColorMenuLabel: "SDR",
            BatteryLiveStatus: null,
            BatteryHealth: null,
            WebView2Available: true,
            WebView2RuntimePath: "",
            WebView2RuntimeType: 0,
            HasCachedSensors: false,
            CachedSensorsFresh: false,
            CachedCpuTempC: null,
            CachedBatteryTempC: null,
            CachedFan1Rpm: null,
            CachedFan2Rpm: null,
            CompetingSoftwareDetected: false,
            CompetingSoftwareName: "",
            CompetingSoftwareProcesses: "",
            PcManagerCompatMode: PcManagerCompatMode.Auto,
            YieldingFirmwareHotkeys: false,
            ElapsedMs: 120,
            WorkingSetMb: 40.0,
            Errors: [],
            BiosVersion: "1.15",
            RamGb: 16);
        string scText = SelfCheckService.FormatReport(scSnap);
        Assert.Contains("BiosVersion=1.15", scText);
        Assert.Contains("RamGb=16", scText);
    }

    [Fact]
    public void LiveTestPassRound21_CrossBrandPowerModeKey_AndFiveModeHonorDistinction()
    {
        // HONOR 3-mode (DRA-XX / FRI-HXX)
        Assert.Equal("HUNTER", LaptopCheckupService.ResolvePowerModeKey(true, false, null, true, false, null, null));
        Assert.Equal("Performance", LaptopCheckupService.ResolvePowerModeKey(true, false, null, false, true, null, null));
        Assert.Equal("Smart", LaptopCheckupService.ResolvePowerModeKey(true, false, null, false, false, null, null));

        // HONOR 5-mode (DRB-XX) preserves Ultimate HUNTER and Silent Performance distinctly
        Assert.Equal("Ultimate HUNTER", LaptopCheckupService.ResolvePowerModeKey(true, true, HonorBiosPowerMode.UltimateHunter, false, false, null, null));
        Assert.Equal("Silent Performance", LaptopCheckupService.ResolvePowerModeKey(true, true, HonorBiosPowerMode.SilentPerformance, false, false, null, null));
        Assert.Equal("HUNTER", LaptopCheckupService.ResolvePowerModeKey(true, true, HonorBiosPowerMode.Hunter, false, false, null, null));

        // Non-HONOR laptops (ASUS, Lenovo, MSI, HP, Dell, generic Windows) never emit HONOR's "Smart"
        Assert.Equal("Best Performance", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "BestPerformance", "Balanced"));
        Assert.Equal("Power Efficiency", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "BestPowerEfficiency", "Balanced"));
        Assert.Equal("Balanced", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "Balanced", "Сбалансированная"));
        Assert.Equal("High Performance", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "Balanced", "Высокая производительность"));
        Assert.Equal("Ultimate Performance", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "Balanced", "Ultimate Performance"));
        Assert.Equal("Power Saver", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "Balanced", "Power Saver"));
        Assert.Equal("Legion Performance", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "Balanced", "Legion Performance"));
        Assert.Equal("ROG Turbo", LaptopCheckupService.ResolvePowerModeKey(false, false, null, false, false, "BestPerformance", "ROG Turbo"));

        // NormalizePowerModeKey preserves cross-brand names without collapsing them into HONOR "Smart"/"Performance"
        Assert.Equal("Balanced", LaptopCheckupService.NormalizePowerModeKey("Balanced"));
        Assert.Equal("Best Performance", LaptopCheckupService.NormalizePowerModeKey("Best Performance"));
        Assert.Equal("Power Efficiency", LaptopCheckupService.NormalizePowerModeKey("Power Efficiency"));
        Assert.Equal("Legion Performance", LaptopCheckupService.NormalizePowerModeKey("Legion Performance"));
        Assert.Equal("Ultimate HUNTER", LaptopCheckupService.NormalizePowerModeKey("Ultimate HUNTER"));
        Assert.Equal("Silent Performance", LaptopCheckupService.NormalizePowerModeKey("Silent Performance"));
        Assert.Equal("Smart", LaptopCheckupService.NormalizePowerModeKey("Умный"));

        // TGP penalty exemption recognizes both HONOR Smart/Quiet and generic Balanced/Power Efficiency/Power Saver
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Smart"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Balanced"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Power Efficiency"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Power Saver"));
        Assert.True(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Silent Performance"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Best Performance"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("High Performance"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Ultimate HUNTER"));
        Assert.False(LaptopCheckupService.IsPowerSavingOrSmartPowerMode("Legion Performance"));
    }

    [Fact]
    public void LiveTestPassRound22_LeaderboardEntryPoints_ReportBranding_AndWhatsNewDialog()
    {
        // #158: Entry-point parity across TrayMenuVisibility, QuickHeaderOptions, and CustomHotkeyManager.
        var defaults = TrayMenuVisibility.ParseLayout(null);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["laptop_checkup"]);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["open_benchmark"]);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["open_leaderboard"]);
        Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => o.Id == "open_benchmark");
        Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => o.Id == "open_leaderboard");
        Assert.Contains(CustomHotkeyManager.GetHotkeyPickerActions(), a => a.Id == "open_leaderboard");

        // #157: WhatsNewDialog triggers strictly once after manual self-update (never portable / repeated / silent startup).
        Assert.True(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: null));
        Assert.True(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: "1.6"));
        Assert.False(WhatsNewDialog.ShouldShowAfterManualUpdate(false, isPortable: false, lastSeenVersion: null));
        Assert.False(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: true, lastSeenVersion: null));
        Assert.False(WhatsNewDialog.ShouldShowAfterManualUpdate(true, isPortable: false, lastSeenVersion: WhatsNewDialog.CurrentFeatureVersion));
        Assert.True(Program.ShouldShowWhatsNewOnStart(["--restart-after", "1234", Program.JustUpdatedArg]));
        Assert.False(Program.ShouldShowWhatsNewOnStart(["--restart-after", "1234"]));

        // #155: Report exports include subtle MagicTray vX.Y.Z by beskrov + GitHub + Leaderboard attribution without PII.
        var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
        var state = new LaptopCheckupState(snap);
        string brand = $"MagicTray v{LaptopCheckupService.GetAppVersionThreePart()} by beskrov";
        string txt = LaptopCheckupService.BuildPlainTextReport(state);
        Assert.Contains(brand, txt);
        Assert.Contains("github.com/Beskrov/MagicTray", txt);
        Assert.Contains("beskrov.github.io/MagicTray", txt);
        string html = LaptopCheckupService.BuildHtmlReport(state);
        Assert.Contains(brand, html);
        Assert.Contains(LaptopCheckupService.LeaderboardSiteUrl, html);
        string histHtml = LaptopCheckupService.BuildBenchmarkHistoryHtml(state, []);
        Assert.Contains(brand, histHtml);
        Assert.Contains(LaptopCheckupService.LeaderboardSiteUrl, histHtml);

        // #154 + #157 STA UI verification: Step 5 always shows btnThermalOpenLeaderboard, and WhatsNewDialog renders cleanly in RU/EN/ZH.
        Exception? uiErr = null;
        var sta = new Thread(() =>
        {
            try
            {
                ForAllLanguages(_ =>
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: false);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();
                    var btnOpenSite = wiz.Controls.Find("btnThermalOpenLeaderboard", true).OfType<Button>().Single();
                    Assert.True(btnOpenSite.Visible);
                    Assert.True(btnOpenSite.Enabled);
                    var btnTopBoard = wiz.Controls.Find("btnWizardTopLeaderboard", true).OfType<Button>().Single();
                    Assert.True(btnTopBoard.Visible);
                    Assert.True(btnTopBoard.Enabled);

                    using var wn = WhatsNewDialog.BuildDialogForTest();
                    wn.ShowInTaskbar = false;
                    wn.Opacity = 0;
                    wn.Show();
                    Application.DoEvents();
                    Assert.NotEmpty(wn.Controls.Find("cardWhatsNewCheckup", true));
                    Assert.NotEmpty(wn.Controls.Find("cardWhatsNewBenchmark", true));
                    Assert.NotEmpty(wn.Controls.Find("cardWhatsNewLeaderboard", true));
                    Assert.True(wn.Width <= Screen.PrimaryScreen!.WorkingArea.Width);
                    Assert.True(wn.Height <= Screen.PrimaryScreen!.WorkingArea.Height);
                });
            }
            catch (Exception ex) { uiErr = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        if (uiErr is not null)
            throw new Xunit.Sdk.XunitException($"Round 22 UI test failed: {uiErr}");
    }

    [Fact]
    public void LiveTestPassRound25_IntelIgcl_EfficiencyPtsPerWatt_OnboardDgpu_AndCanonical72Fields()
    {
        // #171: Intel IGCL telemetry parser (clock MHz, energy dE/dt -> W, activity dAct/dt -> %, temp C).
        var igcl = IntegratedGpuMonitor.ParseIntelIgclTelemetry(
            timestampSec: 102.0, prevTimestampSec: 100.0,
            energyJ: 7645.0, prevEnergyJ: 7585.0,
            clockMhzRaw: 2250.0, tempCRaw: null,
            activitySec: 914.3, prevActivitySec: 912.3);
        Assert.Equal(2250, igcl.ClockMhz);
        Assert.Equal(30.0, igcl.PowerWatts);
        Assert.Equal(100, igcl.LoadPercent);
        Assert.Null(igcl.TempC);

        // Guard against out-of-range dt or negative energy counter wrap.
        var igclWrap = IntegratedGpuMonitor.ParseIntelIgclTelemetry(
            timestampSec: 100.05, prevTimestampSec: 100.0,
            energyJ: 10.0, prevEnergyJ: 50.0,
            clockMhzRaw: 300.0, tempCRaw: 64.4,
            activitySec: 5.0, prevActivitySec: 4.9);
        Assert.Equal(300, igclWrap.ClockMhz);
        Assert.Equal(64, igclWrap.TempC);
        Assert.Null(igclWrap.PowerWatts);
        Assert.Null(igclWrap.LoadPercent);

        // #172: Efficiency (pts/W) helpers & honest iGPU SoC package base vs dGPU TGP base.
        Assert.Equal(135.4, LaptopCheckupService.ComputeEfficiencyPtsPerWatt(9585, 70.8));
        Assert.Equal(220.1, LaptopCheckupService.ComputeEfficiencyPtsPerWatt(21814, 99.1));
        Assert.Null(LaptopCheckupService.ComputeEfficiencyPtsPerWatt(9585, 0.4));
        Assert.Null(LaptopCheckupService.ComputeEfficiencyPtsPerWatt(null, 50.0));

        // dGPU always uses AvgGpuWatts (TGP); iGPU prefers GpuPackageWatts (SoC package) when present.
        Assert.Equal(99.1, LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(true, 99.1, 140.0));
        Assert.Equal(36.9, LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(false, 30.0, 36.9));
        Assert.Equal(37.2, LaptopCheckupService.ResolveEffectiveGpuWattsForEfficiency(false, 37.2, null));

        // Onboard dGPU detection populates for iGPU/CPU runs when laptop has discrete GPU, never for dGPU runs.
        var snapHybrid = LaptopCheckupService.CreateSyntheticSnapshotForTest() with
        {
            GpuSummary = "Intel Arc 8-Core + NVIDIA GeForce RTX 4060 Laptop GPU"
        };
        var (dgpuOnDgpu, stOnDgpu) = LaptopCheckupService.ResolveOnboardDgpuInfo(true, snapHybrid);
        Assert.Null(dgpuOnDgpu);
        Assert.Null(stOnDgpu);

        var (dgpuOnIgpu, stOnIgpu) = LaptopCheckupService.ResolveOnboardDgpuInfo(false, snapHybrid);
        Assert.NotNull(dgpuOnIgpu);
        Assert.Contains("RTX 4060", dgpuOnIgpu!, StringComparison.OrdinalIgnoreCase);
        Assert.True(stOnIgpu is "idle" or "disabled");

        // Canonical 72-key payload includes gpuPkgW, onboardDgpu, onboardDgpuState in alphabetical order and signs cleanly.
        var st = new LaptopCheckupState(snapHybrid);
        st.ThermalSlotResults[ThermalBaselineSlot.Gpu] = new ThermalLoadTestResult(
            DurationSeconds: 120, IdleCpuTempC: 45, PeakCpuTempC: 83, EndCpuTempC: 82,
            RamPeakTempC: null, Fan1MaxRpm: 3200, Fan2MaxRpm: 3100, ScoreMopsPerSec: 0,
            OnAcPower: true, BatteryDrainedOnAc: false, BatteryDeltaPercent: 0, CompletedFullDuration: true,
            LoadProfile: ThermalLoadProfile.GpuD3d11, Verdict: CoolingVerdict.Normal,
            GpuScore: 8325, AvgGpuWatts: 30.0, PeakGpuWatts: 31.2, GpuPackageWatts: 36.9,
            GpuAdapterName: "Intel Arc 8-Core (Xe-LPG, 128 EU)", GpuTargetIsDiscrete: false,
            MedianGpuClockMhz: 2250, PeakGpuClockMhz: 2250, CoolingScore: 95, CoolDownDropC: 25);
        st.ThermalResult = st.ThermalSlotResults[ThermalBaselineSlot.Gpu];
        var payload = LaptopCheckupService.BuildLeaderboardPayload(st, hmacKeyOverride: "r25-secret");
        Assert.Equal("iGPU", payload.GpuType);
        Assert.Equal(36.9, payload.GpuPkgW);
        Assert.NotNull(payload.OnboardDgpu);
        Assert.NotNull(payload.OnboardDgpuState);

        string canon = LaptopCheckupService.BuildCanonicalLeaderboardPayload(payload);
        using var doc = System.Text.Json.JsonDocument.Parse(canon);
        var keys = doc.RootElement.EnumerateObject().Select(pr => pr.Name).ToList();
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), keys);
        Assert.Equal(90, keys.Count);
        Assert.Contains("gpuPkgW", keys);
        Assert.Contains("onboardDgpu", keys);
        Assert.Contains("onboardDgpuState", keys);
        Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { GpuPkgW = 45.0 }, "r25-secret").Sig);
        Assert.NotEqual(payload.Sig, LaptopCheckupService.SignLeaderboardPayload(payload with { OnboardDgpu = "Other GPU" }, "r25-secret").Sig);
    }

    [Fact]
    public void Round26_LocalHistoryGrid_CleanTwoLineConditions_AndZeroVerticalClipping()
    {
        var prevLang = L.OverrideForTests;
        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            var comboEntry = new BenchmarkHistoryEntry(
                Id: "r26-combo",
                CapturedAtUtc: DateTime.UtcNow,
                ModelHint: "DRA-XX",
                Slot: ThermalBaselineSlot.CpuAndGpu,
                LoadProfile: ThermalLoadProfile.CpuAndGpu,
                DurationSeconds: 180,
                CpuScore: 9548,
                GpuScore: 21148,
                CoolingScore: 86,
                PeakCpuTempC: 101,
                SustainedCpuTempC: 101,
                PeakGpuTempC: 87,
                AvgGpuTempC: 85,
                SustainedCpuWatts: 70.3,
                PeakCpuWatts: 75.6,
                SustainedCpuGhz: 3.35,
                PeakCpuGhz: 3.37,
                AvgGpuWatts: 93.7,
                PeakGpuWatts: 113.9,
                FanMaxRpm: 4560,
                CoolDownDropC: 41,
                IsDiscreteGpu: true,
                GpuAdapterName: "NVIDIA GeForce RTX 4060 Laptop GPU",
                OnAcPower: true,
                PowerModeLabel: "HUNTER",
                VerdictLabel: "OK",
                MedianGpuClockMhz: 2520,
                GpuOcEnabled: false,
                GpuOcLabel: null,
                PresetLabel: "Deep",
                Note: null,
                CpuSingleScore: 958,
                CpuMultiScore: 9548,
                ComboScore: 12933,
                CpuStabilityPercent: 98.5,
                GpuStabilityPercent: 96.8,
                DisplayOutput: "External (dGPU)",
                BenchVersion: 1,
                PeakGpuClockMhz: 2670);

            string gridCond = LaptopCheckupService.FormatHistoryConditionsForGrid(comboEntry);
            string[] lines = gridCond.Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("⚡ AC · HUNTER", lines[0], StringComparison.Ordinal);
            Assert.False(lines[0].TrimEnd().EndsWith("•", StringComparison.Ordinal));
            Assert.False(lines[0].TrimEnd().EndsWith("·", StringComparison.Ordinal));
            Assert.Contains("Внешний", lines[1], StringComparison.Ordinal);
            Assert.Contains("Глубокий", lines[1], StringComparison.Ordinal);
            Assert.Contains("v1", lines[1], StringComparison.Ordinal);

            // Verify real WinForms grid column proportions, checkbox header padding, hidden reset button & non-clipped row heights.
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                try
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();

                    var btnSubHist = wiz.Controls.Find("btnStep5SubHistory", true).OfType<Button>().Single();
                    btnSubHist.PerformClick();
                    Application.DoEvents();

                    var btnReset = wiz.Controls.Find("btnResetHistoryFilters", true).OfType<Button>().Single();
                    Assert.False(btnReset.Visible);

                    var dgv = wiz.Controls.Find("dgvThermalHistory", true).OfType<DataGridView>().Single();
                    Assert.Equal(Padding.Empty, dgv.Columns["colHistCmp"]!.HeaderCell.Style.Padding);
                    Assert.True(dgv.Columns["colHistCmp"]!.Width >= 32, $"colHistCmp too narrow: {dgv.Columns["colHistCmp"]!.Width}");
                    Assert.True(dgv.Columns["colHistTelemetry"]!.Width >= 198, $"colHistTelemetry too narrow: {dgv.Columns["colHistTelemetry"]!.Width}");
                    foreach (DataGridViewRow row in dgv.Rows)
                    {
                        if (row.Cells["colHistTelemetry"].Value is string telTxt && !string.IsNullOrEmpty(telTxt))
                        {
                            var telPad = dgv.Columns["colHistTelemetry"]!.DefaultCellStyle.Padding;
                            int innerW = Math.Max(20, dgv.Columns["colHistTelemetry"]!.Width - telPad.Horizontal - 2);
                            int neededH = TextRenderer.MeasureText(telTxt, ThemePalette.SmallBoldFont, new Size(innerW, int.MaxValue),
                                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding).Height + telPad.Vertical;
                            Assert.True(row.Height >= neededH, $"Row {row.Index} height {row.Height} < measured telemetry height {neededH}");
                        }
                    }
                }
                catch (Exception ex) { uiErr = ex; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 26 history grid UI test failed: {uiErr}");
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void Round27_WizardTopTabBar_SurvivesMaximizeRestore_AndCompactsSingleRow()
    {
        var prevLang = L.OverrideForTests;
        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                var prevStaLang = L.OverrideForTests;
                L.OverrideForTests = AppLanguage.Russian;
                try
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(0, seedStep5Results: false);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.ClientSize = new Size(720, 620);
                    wiz.Show();
                    Application.DoEvents();

                    var topRow = wiz.Controls.Find("pnlWizardStepTopRow", true).Single();
                    var btnLb = wiz.Controls.Find("btnWizardTopLeaderboard", true).OfType<Button>().Single();
                    var stepBar = btnLb.Parent!;
                    var tabButtons = stepBar.Controls.OfType<Button>().ToList();
                    Assert.Equal(7, tabButtons.Count); // 6 steps + leaderboard

                    // 1. Narrow window: strictly 1 single row, compact numeric inactive tabs, globe-only leaderboard.
                    Assert.True(topRow.Visible);
                    Assert.InRange(topRow.Height, 28, 56);
                    Assert.Equal("🌐", btnLb.Text);
                    Assert.StartsWith("1.", tabButtons[0].Text, StringComparison.Ordinal); // active step keeps full label
                    Assert.StartsWith("2", tabButtons[1].Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("Экран", tabButtons[1].Text, StringComparison.Ordinal);
                    Assert.All(tabButtons, b => Assert.Equal(tabButtons[0].Top, b.Top)); // strictly single row

                    // 2. Maximize / widen: tab bar stays visible, single-row, expands all labels + full leaderboard text.
                    wiz.WindowState = FormWindowState.Maximized;
                    Application.DoEvents();
                    Assert.True(topRow.Visible);
                    Assert.InRange(topRow.Height, 28, 64);
                    Assert.True(topRow.Width >= 900, $"Expected maximized topRow width >= 900, got {topRow.Width}");
                    Assert.Contains("Таблица", btnLb.Text, StringComparison.Ordinal);
                    Assert.Contains("Экран", tabButtons[1].Text, StringComparison.Ordinal);
                    Assert.All(tabButtons, b => Assert.Equal(tabButtons[0].Top, b.Top));

                    // 3. Restore back to narrow: survives without vanishing and re-compacts cleanly to single row.
                    wiz.WindowState = FormWindowState.Normal;
                    wiz.ClientSize = new Size(720, 620);
                    Application.DoEvents();
                    Assert.True(topRow.Visible);
                    Assert.InRange(topRow.Height, 28, 56);
                    Assert.Equal("🌐", btnLb.Text);
                    Assert.All(tabButtons, b => Assert.Equal(tabButtons[0].Top, b.Top));
                }
                catch (Exception ex) { uiErr = ex; }
                finally { L.OverrideForTests = prevStaLang; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 27 tab bar test failed: {uiErr}");
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void Round28_VisualAuditFixes_AndBacklightOsdParity()
    {
        var prevLang = L.OverrideForTests;
        try
        {
            // Backlight OSD labels match menu/Deck terminology across RU / EN / ZH.
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal(("Сильная", ToastIconKind.BacklightHigh), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.High));
            Assert.Equal(("Слабая", ToastIconKind.BacklightLow), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.Low));
            Assert.Equal(("Выкл", ToastIconKind.BacklightOff), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.Off));

            L.OverrideForTests = AppLanguage.English;
            Assert.Equal(("Strong", ToastIconKind.BacklightHigh), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.High));
            Assert.Equal(("Weak", ToastIconKind.BacklightLow), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.Low));
            Assert.Equal(("Off", ToastIconKind.BacklightOff), MagicTrayContext.FormatKeyboardBacklightOsd(KeyboardBacklightLevel.Off));

            L.OverrideForTests = AppLanguage.Russian;
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                try
                {
                    // 1. DisplayHub is properly finalized (no longer 136x39 stub).
                    using (var dispHub = HubDialogs.BuildDisplayHubForTest())
                    {
                        dispHub.ShowInTaskbar = false;
                        dispHub.Opacity = 0;
                        dispHub.Show();
                        Application.DoEvents();
                        Assert.True(dispHub.Width >= 380 && dispHub.Height >= 300, $"DisplayHub too small: {dispHub.Width}x{dispHub.Height}");
                    }

                    // 2. DriverManagerForm opens at sane initial size (no longer 2123x1078 double-scaled).
                    using (var drv = new DriverManagerForm())
                    {
                        drv.ShowInTaskbar = false;
                        drv.Opacity = 0;
                        drv.Show();
                        Application.DoEvents();
                        Assert.True(drv.Width <= 1400, $"DriverManagerForm initial width too wide: {drv.Width}");
                    }

                    // 3. CustomHotkeys & PrivacyHistory use dark OwnerDraw headers and plain hint wording.
                    using (var hk = CustomHotkeyManager.BuildHotkeysDialogForTest())
                    {
                        var lv = EnumerateControls(hk).OfType<ListView>().Single();
                        Assert.True(lv.OwnerDraw);
                        Assert.DoesNotContain(EnumerateControls(hk).OfType<Label>(), l => l.Text.Contains("RegisterHotKey", StringComparison.OrdinalIgnoreCase));
                    }
                    using (var priv = PrivacyAccessHistoryDialog.BuildDialogForTest())
                    {
                        var lv = EnumerateControls(priv).OfType<ListView>().Single();
                        Assert.True(lv.OwnerDraw);
                    }

                    // 4. AppChangelog clears auto-selected blue text on Shown.
                    using (var cl = AppChangelog.BuildDialog())
                    {
                        cl.ShowInTaskbar = false;
                        cl.Opacity = 0;
                        cl.Show();
                        Application.DoEvents();
                        var tb = EnumerateControls(cl).OfType<TextBox>().Single();
                        Assert.Equal(0, tb.SelectionLength);
                    }
                }
                catch (Exception ex) { uiErr = ex; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 28 UI test failed: {uiErr}");
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }

    [Fact]
    public void Round29_Step6HeroCard_CleanCrashColor_AndExportsPolish()
    {
        var prevLang = L.OverrideForTests;
        L.OverrideForTests = AppLanguage.Russian;
        try
        {
            var snap = LaptopCheckupService.CreateSyntheticSnapshotForTest();
            var state = new LaptopCheckupState(snap)
            {
                ScreenOutcome = CheckStepOutcome.Passed,
                KeyboardOutcome = CheckStepOutcome.Passed,
                TestedKeysCount = 74,
                MediaOutcome = CheckStepOutcome.Passed,
                RamTestResult = new RamQuickTestResult(256, 0, 18.4, 0.2, true),
                SsdSpeedResult = new SsdSpeedTestResult(2745.5, 64, 0.02, false, false, null, IsNvmeDrive: true),
                ThermalResult = LaptopCheckupService.CreateSyntheticThermalResultForTest() with
                {
                    LoadProfile = ThermalLoadProfile.CpuAndGpu,
                    ComboScore = 13143,
                    CpuSingleScore = 963,
                    CpuMultiScore = 9578,
                    GpuScore = 21814,
                    CoolingScore = 87,
                    PeakCpuTempC = 101,
                    SustainedCpuTempC = 101,
                    SustainedCpuWatts = 70.8,
                    PeakGpuTempC = 86,
                    AvgGpuWatts = 99.1
                }
            };

            // 1. HTML report Page 1 uses localized RU units, spaced scores, and plain-Russian footer.
            string html = LaptopCheckupService.BuildHtmlReport(state);
            Assert.Contains("ГБ/с", html);
            Assert.Contains("МБ/с", html);
            Assert.True(html.Contains("13\u00A0143", StringComparison.Ordinal) || html.Contains("13&#160;143", StringComparison.Ordinal), "Expected formatted score 13 143 in HTML report");
            Assert.Contains("Обезличенный отчёт MagicTray", html);
            Assert.DoesNotContain("Санитизированный", html);

            // 2. Benchmark history HTML uses scroll wrapper, efficiency tag, and plain-Russian footer.
            var histEntry = new BenchmarkHistoryEntry(
                "r29-1", DateTime.UtcNow, "DRA-XX", ThermalBaselineSlot.CpuAndGpu, ThermalLoadProfile.CpuAndGpu,
                true, 120,
                CpuSingleScore: 963, CpuMultiScore: 9578, CpuScore: 9578, GpuScore: 21814, ComboScore: 13143, CoolingScore: 87,
                PeakCpuTempC: 101, SustainedCpuTempC: 101, PeakGpuTempC: 86, AvgGpuTempC: 84,
                SustainedCpuWatts: 70.8, AvgGpuWatts: 99.1, SustainedCpuGhz: 3.37, CoolDownDropC: 38,
                OnAcPower: true, PowerModeLabel: "HUNTER", VerdictLabel: "OK",
                PeakCpuWatts: 76.7, PeakGpuWatts: 103.4);
            string histHtml = LaptopCheckupService.BuildBenchmarkHistoryHtml(state, [histEntry]);
            Assert.Contains("tbl-scroll", histHtml);
            Assert.Contains("б/Вт", histHtml);
            Assert.Contains("Обезличенный экспорт MagicTray", histHtml);
            Assert.DoesNotContain("Санитизированный", histHtml);

            // 3. PNG passport renders without error and with valid dimensions.
            using (var png = LaptopCheckupService.RenderReportImage(state))
            {
                Assert.Equal(920, png.Width);
                Assert.True(png.Height >= 400);
            }

            // 3b. Portable mode never pops up the Safe Mode crash prompt on USB startup.
            Assert.False(SafeModeService.ResolveShouldOfferSafeMode(
                lastCrashDetected: true,
                previousSessionInProgress: true,
                anyExperimentalEnabled: true,
                forceSafeModeArg: false,
                isPortable: true));
            Assert.True(SafeModeService.ResolveShouldOfferSafeMode(
                lastCrashDetected: true,
                previousSessionInProgress: false,
                anyExperimentalEnabled: false,
                forceSafeModeArg: false,
                isPortable: false));

            // 3c. iGPU power mode formatting, local history conditions & signed leaderboard payload parity.
            Assert.Equal("Max Performance", LaptopCheckupService.FormatIgpuPowerMode(GpuController.IntegratedGpuPowerMode.MaxPerformance));
            Assert.Equal("Power Saving", LaptopCheckupService.FormatIgpuPowerMode(GpuController.IntegratedGpuPowerMode.MaxBattery));
            Assert.Equal("Производительность", LaptopCheckupService.FormatIgpuPowerModeLocalized("Max Performance"));
            var igpuEntry = histEntry with { IsDiscreteGpu = false, LoadProfile = ThermalLoadProfile.GpuD3d11, IgpuPowerMode = "Max Performance" };
            Assert.Contains("iGPU: Произв.", LaptopCheckupService.FormatHistoryConditionsForGrid(igpuEntry));
            Assert.Contains("iGPU: Производительность", LaptopCheckupService.FormatHistoryConditionsSummary(igpuEntry));
            var igpuPayload = LaptopCheckupService.BuildLeaderboardPayloadFromHistoryEntry(igpuEntry, snap, hmacKeyOverride: "r29-igpu-key");
            Assert.Equal("Max Performance", igpuPayload.IgpuPowerMode);
            Assert.Contains("\"igpuPowerMode\":\"Max Performance\"", LaptopCheckupService.BuildCanonicalLeaderboardPayload(igpuPayload));

            // 4. Step 6 renders Hero Card, score strip, step badges, and colors clean crash line green (not red).
            Exception? uiErr = null;
            var sta = new Thread(() =>
            {
                var prevStaLang = L.OverrideForTests;
                L.OverrideForTests = AppLanguage.Russian;
                try
                {
                    using var wiz = LaptopCheckupWizardForm.BuildDialogForTest(5);
                    wiz.ShowInTaskbar = false;
                    wiz.Opacity = 0;
                    wiz.Show();
                    Application.DoEvents();
                    var all = EnumerateControls(wiz).ToList();
                    Assert.Contains(all, c => c.Name == "pnlReportHeroCard");
                    Assert.Contains(all, c => c.Name == "lblReportHeroVerdict");
                    Assert.Contains(all, c => c.Name == "lblReportHeroSpec");
                    Assert.Contains(all, c => c.Name == "pnlReportScoreStrip");
                    Assert.Contains(all, c => c.Name == "pnlReportStepBadges");
                    var passportGrid = all.OfType<FlowLayoutPanel>().Single(c => c.Name == "pnlReportPassportGrid");
                    Assert.Equal(6, passportGrid.Controls.Count);
                    var rtb = all.OfType<RichTextBox>().Single(c => c.Name == "rtbCheckupReport");
                    int idx = rtb.Text.IndexOf("Чисто (критических сбоев", StringComparison.Ordinal);
                    Assert.True(idx >= 0, "Expected clean crash line in Step 6 RichTextBox");
                    rtb.Select(idx, 5);
                    var col = rtb.SelectionColor;
                    Assert.True(col.G > col.R, $"Expected green color for clean crash line, got {col}");

                    // 5. Real HONOR laptop + external monitor resolution/DPI matrix (1200p, 1600p, 3K, 3.5K, 24" 1080p, 27" 1440p, 32" 4K).
                    var displayMatrix = new (string Label, Rectangle Wa, float DpiScale)[]
                    {
                        ("HONOR 14\" 1200p @150%", new Rectangle(0, 0, 1920, 1140), 1.50f),
                        ("HONOR 16\" 1200p @125%", new Rectangle(0, 0, 1920, 1152), 1.25f),
                        ("HONOR 1600p @175%",     new Rectangle(0, 0, 2560, 1530), 1.75f),
                        ("HONOR 3K 3072x1920 @200%", new Rectangle(0, 0, 3072, 1840), 2.00f),
                        ("HONOR 3.5K 3456x2160 @250%", new Rectangle(0, 0, 3456, 2060), 2.50f),
                        ("Ext 24\" 1080p @100%",  new Rectangle(0, 0, 1920, 1040), 1.00f),
                        ("Ext 27\" 1440p @125%",  new Rectangle(0, 0, 2560, 1392), 1.25f),
                        ("Ext 32\" 4K @150%",     new Rectangle(0, 0, 3840, 2100), 1.50f),
                    };
                    var prevDpi = ThemePalette.DpiScaleOverrideForTest;
                    try
                    {
                        foreach (var (label, wa, scale) in displayMatrix)
                        {
                            ThemePalette.DpiScaleOverrideForTest = scale;
                            foreach (int step in new[] { 4, 5 })
                            {
                                using var w = LaptopCheckupWizardForm.BuildDialogForTest(step);
                                w.ShowInTaskbar = false;
                                w.Opacity = 0;
                                w.Show();
                                ThemePalette.EnsureFormFitsContent(w, workingAreaOverride: wa);
                                Application.DoEvents();
                                Assert.True(w.Width <= wa.Width, $"{label} step {step}: width {w.Width} > {wa.Width}");
                                Assert.True(w.Height <= wa.Height, $"{label} step {step}: height {w.Height} > {wa.Height}");
                                // Top step tabs must remain strictly single-row (no wrapped 2nd row).
                                var topRow = EnumerateControls(w).FirstOrDefault(c => c.Name == "pnlWizardStepTabs");
                                if (topRow is not null)
                                {
                                    var tabBtns = topRow.Controls.OfType<Button>().Where(b => b.Visible).ToList();
                                    if (tabBtns.Count >= 2)
                                    {
                                        int minTop = tabBtns.Min(b => b.Top);
                                        int maxTop = tabBtns.Max(b => b.Top);
                                        Assert.True(maxTop - minTop <= 8, $"{label} step {step}: wrapped tab bar ({minTop}..{maxTop})");
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        ThemePalette.DpiScaleOverrideForTest = prevDpi;
                    }
                }
                catch (Exception ex) { uiErr = ex; }
                finally { L.OverrideForTests = prevStaLang; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (uiErr is not null)
                throw new Xunit.Sdk.XunitException($"Round 29 UI test failed: {uiErr}");
        }
        finally
        {
            L.OverrideForTests = prevLang;
        }
    }
}
