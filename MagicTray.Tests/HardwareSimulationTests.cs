using Xunit;

namespace MagicTray.Tests;

public class HardwareSimulationTests
{
    private static bool IsGitHubActions =>
        string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void KnownModelArchetypes_AllClassifyToExpectedArchetype()
    {
        Assert.NotEmpty(HardwareCapabilities.KnownModelArchetypes);
        foreach (var spec in HardwareCapabilities.KnownModelArchetypes)
        {
            var profile = HardwareCapabilities.Classify(spec.Probe);
            Assert.Equal(spec.ExpectedArchetype, profile.Archetype);
            Assert.False(string.IsNullOrWhiteSpace(HardwareCapabilities.DescribeProfile(profile)));
        }
    }

    [Fact]
    public void BuildInitialMenuLayout_NvidiaFlagship_ExposesDgpuAndProfiles()
    {
        var flagship = HardwareCapabilities.Classify(
            HardwareCapabilities.KnownModelArchetypes[0].Probe);
        var layout = HardwareCapabilities.BuildInitialMenuLayout(flagship);

        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["dgpu"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["charge_limit"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["turbo_boost"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["igpu_mode"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["touchpad"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["drivers"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["clipboard_history"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["circle_search"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["live_mini_monitor"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["fan_noise_tester"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["gpu_oc"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["power_mode"]);
    }

    [Fact]
    public void BuildInitialMenuLayout_AmdIgpuLaptop_HidesNvidiaAndGoodix_PromotesCpuAndIgpu()
    {
        var amdSpec = HardwareCapabilities.KnownModelArchetypes
            .Single(s => s.DisplayName.Contains("8845HS"));
        var profile = HardwareCapabilities.Classify(amdSpec.Probe);
        var layout = HardwareCapabilities.BuildInitialMenuLayout(profile);

        Assert.Equal(CpuVendor.Amd, profile.CpuVendor);
        Assert.Equal(IntegratedGpuVendor.Amd, profile.IgpuVendor);
        Assert.True(profile.IsIgpuOnly);

        Assert.Equal(TrayMenuPlacement.Hidden, layout["dgpu"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["gpu_oc"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["touchpad"]);

        // На ноутбуках без dGPU Turbo Boost и iGPU выносятся в основное меню.
        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["turbo_boost"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["igpu_mode"]);
    }

    [Fact]
    public void BuildInitialMenuLayout_60HzIgpuLaptop_HidesAutoPower()
    {
        var classic60 = HardwareCapabilities.KnownModelArchetypes
            .Single(s => s.DisplayName.Contains("X14 / X16 Intel"));
        var profile = HardwareCapabilities.Classify(classic60.Probe);
        var layout = HardwareCapabilities.BuildInitialMenuLayout(profile);

        Assert.False(profile.HasHighRefreshDisplay);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["auto_power"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["igpu_mode"]);
    }

    [Fact]
    public void BuildInitialMenuLayout_GenericNonHonorLaptop_HidesHonorWmiItems()
    {
        var generic = HardwareCapabilities.KnownModelArchetypes
            .Single(s => s.ExpectedArchetype == HonorArchetype.GenericWindowsLaptop);
        var profile = HardwareCapabilities.Classify(generic.Probe);
        var layout = HardwareCapabilities.BuildInitialMenuLayout(profile);

        Assert.False(profile.HasHonorWmi);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["charge_limit"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["power_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["keyboard"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["drivers"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["lid_power_on"]);

        // Универсальные функции Windows доступны; без dGPU Turbo Boost и iGPU — в основном меню.
        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["turbo_boost"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["igpu_mode"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["color_profiles"]);
    }

    [Fact]
    public void SystemProfileDefaults_AdaptGamingAndBatteryPresetsPerHardware()
    {
        foreach (var spec in HardwareCapabilities.KnownModelArchetypes)
        {
            var hw = HardwareCapabilities.Classify(spec.Probe);
            var profiles = SystemProfileService.CreateHardwareDefaults(hw);

            Assert.Equal(SystemProfileService.MaxSlots, profiles.Count);
            var battery = profiles[0];
            var quiet = profiles[1];
            var gaming = profiles[2];
            var workMax = profiles[3];

            Assert.True(battery.CpuMaxThrottlePercent < quiet.CpuMaxThrottlePercent);
            Assert.True(quiet.CpuMaxThrottlePercent <= gaming.CpuMaxThrottlePercent);
            Assert.True(gaming.CpuMaxThrottlePercent <= workMax.CpuMaxThrottlePercent);
            Assert.Equal(GpuController.CpuTurboMode.Efficient, quiet.CpuTurboMode);
            Assert.Equal(SystemProfileService.ComputeQuietProfileMaxMhz(), quiet.CpuMaxFreqMhz);
            Assert.InRange(quiet.CpuMaxFreqMhz, 2400, 3200);
            Assert.All(profiles, p => Assert.Equal(ProfileTrigger.None, p.Triggers));
            Assert.Equal(100, quiet.CpuMaxThrottlePercent);
            if (hw.IgpuVendor != IntegratedGpuVendor.Unknown)
                Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, workMax.IgpuMode);
            else
                Assert.Null(workMax.IgpuMode);

            int expectedDgpuCap = (int)GpuController.CurrentGamingCapAcMhz;
            int expectedIgpuCap = Math.Max(2800, expectedDgpuCap - 200);
            if (hw.HasDiscreteNvidiaGpu)
            {
                Assert.True(gaming.ApplyGpuOc);
                Assert.Equal(ProfileDgpuAction.Enable, gaming.DgpuAction);
                Assert.Equal(expectedDgpuCap, gaming.CpuMaxFreqMhz);
                Assert.Equal(ProfileDgpuAction.Disable, battery.DgpuAction);
            }
            else
            {
                Assert.False(gaming.ApplyGpuOc);
                Assert.Equal(ProfileDgpuAction.Unchanged, gaming.DgpuAction);
                Assert.Equal(expectedIgpuCap, gaming.CpuMaxFreqMhz);
                Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, gaming.IgpuMode);
                Assert.Equal(ProfileDgpuAction.Unchanged, battery.DgpuAction);
            }

            Assert.Equal(GpuController.CpuTurboMode.Disabled, battery.CpuTurboMode);
            Assert.Equal(65, battery.CpuMaxThrottlePercent);
            Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxBattery, battery.IgpuMode);
            Assert.Equal(hw.HasMultipleRefreshRates ? -1 : 0, battery.RefreshRateHz);
            Assert.Equal(hw.HasMultipleRefreshRates ? -2 : 0, quiet.RefreshRateHz);

            var expectedPower = hw.SupportsHonorWinModes
                ? ProfilePowerMode.UltimateHunter
                : hw.SupportsHunterMode
                    ? ProfilePowerMode.Hunter
                    : (hw.HasHonorWmi ? ProfilePowerMode.Performance : ProfilePowerMode.Unchanged);
            Assert.Equal(expectedPower, gaming.PowerMode);
            Assert.Equal(expectedPower, workMax.PowerMode);
            Assert.False(battery.SuppressIdleGpuTriggers);
            Assert.True(quiet.SuppressIdleGpuTriggers);
            Assert.False(gaming.SuppressIdleGpuTriggers);
        }

        // Проверяем автомиграцию старого порядка профилей по нарастанию мощности.
        var legacy = new List<SystemProfileService.SystemProfile>
        {
            new() { SlotIndex = 0, Name = "Игровой", GpuCoreOffsetMhz = 105 },
            new() { SlotIndex = 1, Name = "От батареи (Офис)" },
            new() { SlotIndex = 2, Name = "Тихий" },
            new() { SlotIndex = 3, Name = "Максимум (Работа)" },
            new() { SlotIndex = 4, Name = "Свой профиль 5" }
        };
        Assert.True(SystemProfileService.TryMigrateLegacyPowerOrder(legacy));
        Assert.Equal("От батареи (Офис)", legacy[0].Name);
        Assert.Equal("Тихий", legacy[1].Name);
        Assert.Equal("Игровой", legacy[2].Name);
        Assert.Equal(105, legacy[2].GpuCoreOffsetMhz);
        Assert.Equal("Максимум (Работа)", legacy[3].Name);
        Assert.False(SystemProfileService.TryMigrateLegacyPowerOrder(legacy));
    }

    [Fact]
    public void SystemProfileTriggers_MatchEventsAndBatteryThreshold()
    {
        var hw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        var profiles = SystemProfileService.CreateHardwareDefaults(hw);
        Assert.All(profiles, p => Assert.Equal(ProfileTrigger.None, p.Triggers));
        profiles[0].Triggers = ProfileTrigger.OnBattery;
        profiles[3].Triggers = ProfileTrigger.OnAcConnected;
        profiles[2].Triggers = ProfileTrigger.OnLowBattery;
        profiles[2].LowBatteryThresholdPercent = 25;

        var bat = SystemProfileService.FindTriggeredProfile(profiles, ProfileTrigger.OnBattery);
        Assert.NotNull(bat);
        Assert.Equal(0, bat!.SlotIndex);

        var ac = SystemProfileService.FindTriggeredProfile(profiles, ProfileTrigger.OnAcConnected);
        Assert.NotNull(ac);
        Assert.Equal(3, ac!.SlotIndex);

        Assert.Null(SystemProfileService.FindTriggeredProfile(profiles, ProfileTrigger.OnLowBattery, 40));
        var low = SystemProfileService.FindTriggeredProfile(profiles, ProfileTrigger.OnLowBattery, 20);
        Assert.NotNull(low);
        Assert.Equal(2, low!.SlotIndex);

        // Отключённый слот не должен срабатывать.
        profiles[0].Enabled = false;
        Assert.Null(SystemProfileService.FindTriggeredProfile(profiles, ProfileTrigger.OnBattery));
    }

    [Fact]
    public void SystemProfileService_ProtectsCriticalSystemProcessesAndDetectsReboot()
    {
        Assert.False(SystemProfileService.IsSafeToCloseProcess("explorer.exe"));
        Assert.False(SystemProfileService.IsSafeToCloseProcess("csrss"));
        Assert.False(SystemProfileService.IsSafeToCloseProcess("MagicTray.exe"));
        Assert.True(SystemProfileService.IsSafeToCloseProcess("qbittorrent.exe"));
        Assert.True(SystemProfileService.IsSafeToCloseProcess("chrome"));

        Assert.False(SystemProfileService.IsFromPreviousBoot(1000, 1000));
        Assert.False(SystemProfileService.IsFromPreviousBoot(1000, 1001));
        Assert.True(SystemProfileService.IsFromPreviousBoot(1000, 1005));
    }

    [Fact]
    public void Constructor2_FilterAndDisableBackground_WorkAsExpected()
    {
        var baseline = TrayMenuVisibility.ParseLayout(null);
        var noBg = TrayMenuVisibility.HideAllBackgroundSections(baseline);

        foreach (var sec in TrayMenuVisibility.Sections)
        {
            Assert.False(string.IsNullOrWhiteSpace(TrayMenuVisibility.FormatRequirementTags(sec)));
            if (sec.RequiresBackground)
            {
                Assert.Equal(TrayMenuPlacement.Hidden, noBg[sec.Id]);
                Assert.True(TrayMenuVisibility.MatchesFilter(sec, ConstructorFilterMode.BackgroundOnly));
                Assert.False(TrayMenuVisibility.MatchesFilter(sec, ConstructorFilterMode.NoBackground));
            }
            else
            {
                Assert.True(TrayMenuVisibility.MatchesFilter(sec, ConstructorFilterMode.NoBackground));
            }
        }

        // Функции BIOS/Windows без фона не должны скрываться при отключении фоновой активности.
        Assert.Equal(TrayMenuPlacement.Main, noBg["charge_limit"]);
        Assert.Equal(TrayMenuPlacement.Hidden, noBg["power_mode"]);
        Assert.Equal(TrayMenuPlacement.Main, noBg["color_profiles"]);
    }

    [Fact]
    public void CustomHotkeys_IncludeAll5ProfileSlotsAndIgpuCycle()
    {
        var ids = CustomHotkeyManager.Actions.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(CustomHotkeyManager.Actions.Length, ids.Count);

        foreach (var expected in new[] { "profile_1", "profile_2", "profile_3", "profile_4", "profile_5", "profile_reset", "igpu_mode_cycle" })
            Assert.Contains(expected, ids);
    }

    [Fact]
    public void BuildInitialMenuLayout_X14Pro7840HS_ConfiguresAmdIgpuAndGamingDefaults()
    {
        var spec = HardwareCapabilities.KnownModelArchetypes
            .Single(s => s.DisplayName.Contains("7840HS"));
        var profile = HardwareCapabilities.Classify(spec.Probe);
        var layout = HardwareCapabilities.BuildInitialMenuLayout(profile);
        var presets = SystemProfileService.CreateHardwareDefaults(profile);

        Assert.Equal(HonorArchetype.AmdIgpu, profile.Archetype);
        Assert.Equal(CpuVendor.Amd, profile.CpuVendor);
        Assert.Equal(IntegratedGpuVendor.Amd, profile.IgpuVendor);
        Assert.True(profile.HasHighRefreshDisplay);

        Assert.Equal(TrayMenuPlacement.Hidden, layout["dgpu"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["gpu_oc"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["touchpad"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["turbo_boost"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["igpu_mode"]);

        Assert.False(presets[2].ApplyGpuOc);
        Assert.Equal(Math.Max(2800, (int)GpuController.CurrentGamingCapAcMhz - 200), presets[2].CpuMaxFreqMhz);
        Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, presets[2].IgpuMode);
        Assert.Equal(-2, presets[2].RefreshRateHz);
    }

    [Fact]
    public void PowerOverlayGuids_MapCorrectlyToIntegratedGpuModes()
    {
        Assert.Equal(
            GpuController.OverlayBestPowerEfficiencyGuid,
            GpuController.ResolvePowerOverlayGuid(GpuController.IntegratedGpuPowerMode.MaxBattery));
        Assert.Equal(
            GpuController.OverlayBalancedGuid,
            GpuController.ResolvePowerOverlayGuid(GpuController.IntegratedGpuPowerMode.Balanced));
        Assert.Equal(
            GpuController.OverlayBestPerformanceGuid,
            GpuController.ResolvePowerOverlayGuid(GpuController.IntegratedGpuPowerMode.MaxPerformance));
    }

    [Fact]
    public void SystemProfileService_HasActiveTriggerCoordinatesWithAutoPowerMode()
    {
        var hw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        var presets = SystemProfileService.CreateHardwareDefaults(hw);

        Assert.False(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnBattery));
        Assert.False(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnAcConnected));

        presets[0].Triggers = ProfileTrigger.OnBattery;
        presets[3].Triggers = ProfileTrigger.OnAcConnected;

        Assert.True(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnBattery));
        Assert.True(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnAcConnected));
        Assert.False(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnLowBattery));
        Assert.False(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.None));

        presets[0].Enabled = false;
        Assert.False(SystemProfileService.HasActiveTrigger(presets, ProfileTrigger.OnBattery));
    }

    [Fact]
    public void SourceCode_ContainsNoLegacyContextTypeName()
    {
        Assert.Null(typeof(MagicTrayContext).Assembly.GetType("MagicTray.HelperApplicationContext"));
        Assert.NotNull(typeof(MagicTrayContext).Assembly.GetType("MagicTray.MagicTrayContext"));
    }

    [Fact]
    public void SystemProfileService_FormatApplySummary_ReportsSkippedBiosMode()
    {
        string ok = SystemProfileService.FormatApplySummary("Игровой", null, ["Производительный", "CPU"], null);
        Assert.Contains("Производительный, CPU", ok);
        Assert.DoesNotContain("пропущен", ok);

        string skipped = SystemProfileService.FormatApplySummary(
            "Игровой",
            null,
            ["CPU", "iGPU"],
            "режим BIOS отклонён (подключите штатный БП)");
        Assert.Contains("CPU, iGPU", skipped);
        Assert.Contains("режим BIOS отклонён", skipped);
    }

    [Fact]
    public void NativeWindowMessages_TaskbarAndSingleInstanceIdsAreDistinctAndValid()
    {
        Assert.NotEqual(0u, NativeMethods.WmTaskbarCreated);
        Assert.NotEqual(0u, NativeMethods.WmActivateRunningInstance);
        Assert.NotEqual(NativeMethods.WmTaskbarCreated, NativeMethods.WmActivateRunningInstance);
    }

    [Fact]
    public void SystemProfileService_DescribeProfileShort_SummarizesKeyActions()
    {
        var rtxHw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        var rtxPresets = SystemProfileService.CreateHardwareDefaults(rtxHw);
        string rtxGamingDesc = SystemProfileService.DescribeProfileShort(rtxPresets[2], rtxHw);
        string expectedCapToken = GpuController.CurrentGamingCapAcMhz.ToString();
        Assert.Contains(expectedCapToken, rtxGamingDesc);
        Assert.Contains("HUNTER", rtxGamingDesc);
        Assert.Contains(L.T("Разгон GPU", "GPU OC", "显卡超频"), rtxGamingDesc);
        Assert.Contains(L.T("dGPU: Вкл.", "dGPU: On", "独显：开"), rtxGamingDesc);
        Assert.DoesNotContain($"• ≤{expectedCapToken}", rtxGamingDesc);

        var amdSpec = HardwareCapabilities.KnownModelArchetypes.Single(s => s.DisplayName.Contains("7840HS"));
        var amdHw = HardwareCapabilities.Classify(amdSpec.Probe);
        var amdPresets = SystemProfileService.CreateHardwareDefaults(amdHw);
        string amdBatteryDesc = SystemProfileService.DescribeProfileShort(amdPresets[0], amdHw);
        Assert.Contains(L.T("Турбобуст: Выкл.", "Turbo Boost: Off", "睿频：关闭"), amdBatteryDesc);
        Assert.Contains(L.T("Встройка (iGPU)", "iGPU", "核显"), amdBatteryDesc);
        Assert.DoesNotContain(L.T("Авто:", "Auto:", "自动触发"), amdBatteryDesc);
        amdPresets[0].Triggers = ProfileTrigger.OnBattery;
        Assert.Contains(
            L.T("Авто:", "Auto:", "自动触发"),
            SystemProfileService.DescribeProfileShort(amdPresets[0], amdHw));
        Assert.DoesNotContain("CPU: Выкл.", amdBatteryDesc);
        Assert.DoesNotContain("dGPU", amdBatteryDesc);
        Assert.DoesNotContain(L.T("Разгон GPU", "GPU OC", "显卡超频"), amdBatteryDesc);

        string emptyDesc = SystemProfileService.DescribeProfileShort(new SystemProfileService.SystemProfile(), rtxHw);
        Assert.False(string.IsNullOrWhiteSpace(emptyDesc));
    }

    [Fact]
    public void SmartBacklightService_AlsHysteresisThresholds_AvoidsFlicker()
    {
        foreach (int preset in new[] { 10, 20, 40 })
        {
            var (onBelow, offAbove) = SmartBacklightService.GetAlsHysteresisThresholds(preset);
            Assert.True(offAbove > onBelow + 15f);
            Assert.True(SmartBacklightService.EvaluateAmbientLight(onBelow - 2f, currentlyOn: false, onBelow, offAbove));
            Assert.False(SmartBacklightService.EvaluateAmbientLight(offAbove + 2f, currentlyOn: true, onBelow, offAbove));
            // Пограничная зона сохраняет текущее состояние (защита от мерцания).
            float mid = (onBelow + offAbove) / 2f;
            Assert.True(SmartBacklightService.EvaluateAmbientLight(mid, currentlyOn: true, onBelow, offAbove));
            Assert.False(SmartBacklightService.EvaluateAmbientLight(mid, currentlyOn: false, onBelow, offAbove));
        }
    }

    [Fact]
    public void ThemePalette_DarkColors_HaveCalmSoftContrast()
    {
        var dark = ThemePalette.DarkPaletteForTests;
        Assert.True(dark.IsDark);
        // Поверхность карточки светлее фона, а текст — мягкий (не ослепляющий #FFFFFF)
        Assert.True(dark.Surface.R > dark.Background.R);
        Assert.True(dark.Foreground.R < 235 && dark.Foreground.R > 210);
        Assert.True(dark.Border.R - dark.Surface.R < 25);
    }

    [Fact]
    public void WindowsClipboardHistoryBridge_FormatPreviewText_TruncatesCleanly()
    {
        string text = "Line 1\r\nLine 2\r\nLine 3\r\nLine 4 should be truncated";
        string formatted = WindowsClipboardHistoryBridge.FormatPreviewText(text, maxLines: 3, maxChars: 120);
        Assert.Contains("Line 1", formatted);
        Assert.Contains("Line 3", formatted);
        Assert.DoesNotContain("Line 4", formatted);
        Assert.EndsWith("…", formatted);
        Assert.Equal("", WindowsClipboardHistoryBridge.FormatPreviewText("   \r\n  "));
    }

    [Fact]
    public void WindowsClipboardHistoryBridge_CanQueryWindowsServiceWithoutThrowing()
    {
        bool enabled = WindowsClipboardHistoryBridge.IsHistoryEnabled();
        var (status, items) = WindowsClipboardHistoryBridge.ReadHistory(25);
        Assert.NotNull(items);
        if (enabled)
            Assert.Equal(WindowsHistoryStatus.Success, status);
        foreach (var item in items)
        {
            if (item.IsImage)
                Assert.True(item.ImageBytes is { Length: > 0 });
        }
    }

    [Fact]
    public void CustomHotkeys_IncludeOpenDashboardAndClipboardHistory()
    {
        var ids = CustomHotkeyManager.Actions.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("open_dashboard", ids);
        Assert.Contains("clipboard_history", ids);
        Assert.False(string.IsNullOrWhiteSpace(ClipboardHistoryService.FormatHotkeyLabel()));
    }

    [Fact]
    public void PowerUnlockMenu_IsPerformanceMenuChecked_NeverDuplicatesHunter()
    {
        Assert.False(PowerUnlockMenu.IsPerformanceMenuChecked(performanceActive: true, hunterActive: true));
        Assert.False(PowerUnlockMenu.IsPerformanceMenuChecked(performanceActive: false, hunterActive: true));
        Assert.True(PowerUnlockMenu.IsPerformanceMenuChecked(performanceActive: true, hunterActive: false));
        Assert.False(PowerUnlockMenu.IsPerformanceMenuChecked(performanceActive: false, hunterActive: false));
    }

    [Fact]
    public void SystemProfileService_ShouldResetGpuOcOnProfile_ResetsNonOcProfilesWhenActive()
    {
        // Активный разгон +90/+300 при переключении на Тихий / Офис / Максимум (ApplyGpuOc = false) -> нужно сбросить.
        Assert.True(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: false, currentCoreMhz: 90, currentMemMhz: 300));
        Assert.True(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: false, currentCoreMhz: 0, currentMemMhz: 300));
        Assert.True(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: false, currentCoreMhz: 90, currentMemMhz: 0));

        // Игровой профиль с разгоном, уже стоковые частоты (0/0) или ноутбук без dGPU -> сброс не нужен.
        Assert.False(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: true, currentCoreMhz: 90, currentMemMhz: 300));
        Assert.False(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: false, currentCoreMhz: 0, currentMemMhz: 0));
        Assert.False(SystemProfileService.ShouldResetGpuOcOnProfile(
            hasDiscreteNvidiaGpu: false, applyGpuOc: false, currentCoreMhz: 90, currentMemMhz: 300));
    }

    [Fact]
    public void TrayMenuVisibility_UnsupportedFeatures_ReflectsHardwareCapabilities()
    {
        var amdProfile = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook X 14 Pro", "BRN-XX", "HONOR", "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics",
            HasDiscreteNvidiaGpu: false, HasHonorWmi: true, HasGoodixTouchpad: false, HasSpatialAudioApo: false,
            MinRefreshHz: 60, MaxRefreshHz: 120));
        var amdSupport = new TrayMenuVisibility.SupportSnapshot(
            amdProfile,
            DustCleanSupported: false,
            CustomFanCurveSupported: false,
            ChargeTurboSupported: true,
            LidPowerOnSupported: true);

        Assert.NotNull(TrayMenuVisibility.GetUnsupportedReason("dgpu", amdSupport));
        Assert.NotNull(TrayMenuVisibility.GetUnsupportedReason("hunter_mode", amdSupport));
        Assert.NotNull(TrayMenuVisibility.GetUnsupportedReason("gpu_oc", amdSupport));
        Assert.NotNull(TrayMenuVisibility.GetUnsupportedReason("touchpad", amdSupport));
        Assert.NotNull(TrayMenuVisibility.GetUnsupportedReason("fan_dust_clean", amdSupport));
        Assert.Null(TrayMenuVisibility.GetUnsupportedReason("charge_limit", amdSupport));

        string amdSummary = TrayMenuVisibility.FormatUnsupportedSummary(amdSupport);
        Assert.Contains(L.T("Не поддерживается", "Not supported", "不支持"), amdSummary);

        var flagshipProfile = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: true, HasGoodixTouchpad: true, HasSpatialAudioApo: true,
            MinRefreshHz: 60, MaxRefreshHz: 165));
        var flagshipSupport = new TrayMenuVisibility.SupportSnapshot(
            flagshipProfile,
            DustCleanSupported: true,
            CustomFanCurveSupported: true,
            ChargeTurboSupported: true,
            LidPowerOnSupported: true);

        Assert.Null(TrayMenuVisibility.GetUnsupportedReason("dgpu", flagshipSupport));
        Assert.Null(TrayMenuVisibility.GetUnsupportedReason("hunter_mode", flagshipSupport));
        Assert.Null(TrayMenuVisibility.GetUnsupportedReason("fan_dust_clean", flagshipSupport));
        Assert.Contains(L.T("Все функции поддерживаются", "All features are supported", "支持全部功能"), TrayMenuVisibility.FormatUnsupportedSummary(flagshipSupport));
        Assert.Equal("Продувка вентиляторов от пыли", TrayMenuVisibility.ShortenSectionTitle("Продувка вентиляторов от пыли (BIOS)"));
    }

    [Fact]
    public void BiosPowerModeController_SupportMaskAndMapping_Handles3And5ModesCorrectly()
    {
        Assert.True(BiosPowerModeController.IsHonorWinFiveModeMask(0x1F));
        Assert.False(BiosPowerModeController.IsHonorWinFiveModeMask(0x0B));
        Assert.False(BiosPowerModeController.IsHonorWinFiveModeMask(0x03));
        Assert.False(BiosPowerModeController.IsHonorWinFiveModeMask(null));

        // 3-режимный HONOR HUNTER (0=Smart, 1=Performance, 3=HUNTER)
        Assert.Equal((byte)0, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Smart, isFiveMode: false));
        Assert.Equal((byte)1, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Performance, isFiveMode: false));
        Assert.Equal((byte)3, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Hunter, isFiveMode: false));
        Assert.Equal(HonorBiosPowerMode.Hunter, BiosPowerModeController.FromRawCode(3, isFiveMode: false));

        // 5-режимный HONOR Win (0=Smart, 4=SilentPerf, 1=HUNTER, 3=UltimateHUNTER, 5=Custom)
        Assert.Equal((byte)0, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Smart, isFiveMode: true));
        Assert.Equal((byte)4, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.SilentPerformance, isFiveMode: true));
        Assert.Equal((byte)1, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Hunter, isFiveMode: true));
        Assert.Equal((byte)3, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.UltimateHunter, isFiveMode: true));
        Assert.Equal((byte)5, BiosPowerModeController.ToRawCode(HonorBiosPowerMode.Custom, isFiveMode: true));

        Assert.Equal(HonorBiosPowerMode.SilentPerformance, BiosPowerModeController.FromRawCode(4, isFiveMode: true));
        Assert.Equal(HonorBiosPowerMode.Hunter, BiosPowerModeController.FromRawCode(1, isFiveMode: true));
        Assert.Equal(HonorBiosPowerMode.UltimateHunter, BiosPowerModeController.FromRawCode(3, isFiveMode: true));
        Assert.Equal(HonorBiosPowerMode.Custom, BiosPowerModeController.FromRawCode(5, isFiveMode: true));
    }

    [Fact]
    public void GpuOverclockController_AdaptiveGenerationOffsets_MatchesRtxSeries()
    {
        Assert.Equal((120, 400), GpuOverclockController.GetRecommendedGamingOffsets("NVIDIA GeForce RTX 5060 Laptop GPU"));
        Assert.Equal(500, GpuOverclockController.GetSafeMaxMemMhz("NVIDIA GeForce RTX 5060 Laptop GPU"));

        Assert.Equal((90, 300), GpuOverclockController.GetRecommendedGamingOffsets("NVIDIA GeForce RTX 4060 Laptop GPU"));
        Assert.Equal(300, GpuOverclockController.GetSafeMaxMemMhz("NVIDIA GeForce RTX 4060 Laptop GPU"));

        Assert.Equal((60, 200), GpuOverclockController.GetRecommendedGamingOffsets("NVIDIA GeForce RTX 3050 Laptop GPU"));
        Assert.Equal((60, 200), GpuOverclockController.GetRecommendedGamingOffsets("NVIDIA GeForce RTX 2050"));
        Assert.Equal((90, 300), GpuOverclockController.GetRecommendedGamingOffsets(""));
    }

    [Fact]
    public void SystemProfileService_CreateHardwareDefaults_AdaptsToHonorWinAndGpuGeneration()
    {
        var win5Profile = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook Pro 16 HUNTER 2025", "DRB-XX", "HONOR", "Intel(R) Core(TM) Ultra 9 285H",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: true, HasGoodixTouchpad: true, HasSpatialAudioApo: true,
            MinRefreshHz: 60, MaxRefreshHz: 165,
            DiscreteGpuName: "NVIDIA GeForce RTX 5060 Laptop GPU",
            SupportsHonorWinModesOverride: true));

        var winDefaults = SystemProfileService.CreateHardwareDefaults(win5Profile);
        Assert.Equal(ProfilePowerMode.UltimateHunter, winDefaults[2].PowerMode);
        Assert.Equal(ProfilePowerMode.UltimateHunter, winDefaults[3].PowerMode);
        Assert.True(winDefaults[2].ApplyGpuOc);
        Assert.Equal(120, winDefaults[2].GpuCoreOffsetMhz);
        Assert.Equal(400, winDefaults[2].GpuMemOffsetMhz);

        var rtx4060Profile = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: true, HasGoodixTouchpad: true, HasSpatialAudioApo: true,
            MinRefreshHz: 60, MaxRefreshHz: 165,
            DiscreteGpuName: "NVIDIA GeForce RTX 4060 Laptop GPU",
            SupportsHonorWinModesOverride: false));

        var pro16Defaults = SystemProfileService.CreateHardwareDefaults(rtx4060Profile);
        Assert.Equal(ProfilePowerMode.Hunter, pro16Defaults[2].PowerMode);
        Assert.Equal(ProfilePowerMode.Hunter, pro16Defaults[3].PowerMode);
        Assert.Equal(90, pro16Defaults[2].GpuCoreOffsetMhz);
        Assert.Equal(300, pro16Defaults[2].GpuMemOffsetMhz);

        var amdProfile = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook X 14 Pro", "BRN-XX", "HONOR", "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics",
            HasDiscreteNvidiaGpu: false, HasHonorWmi: true, HasGoodixTouchpad: false, HasSpatialAudioApo: false,
            MinRefreshHz: 60, MaxRefreshHz: 120));

        var amdDefaults = SystemProfileService.CreateHardwareDefaults(amdProfile);
        Assert.Equal(ProfilePowerMode.Performance, amdDefaults[2].PowerMode);
        Assert.Equal(ProfilePowerMode.Performance, amdDefaults[3].PowerMode);
        Assert.False(amdDefaults[2].ApplyGpuOc);
    }

    [Fact]
    public void ClipboardHistoryService_CalculateRightDrawerBounds_DocksFullHeightOnRight()
    {
        // 3K экран (200% DPI)
        var wa3k = new System.Drawing.Rectangle(0, 0, 3072, 1840);
        var r3k = ClipboardHistoryService.CalculateRightDrawerBounds(wa3k, minWidthPx: 960, maxWidthPx: 1360, marginPx: 20);
        Assert.Equal(wa3k.Right - 20, r3k.Right);
        Assert.Equal(20, r3k.Y);
        Assert.Equal(1800, r3k.Height);
        Assert.InRange(r3k.Width, 960, wa3k.Width / 2);

        // Full HD экран (100% DPI)
        var wa1080 = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var r1080 = ClipboardHistoryService.CalculateRightDrawerBounds(wa1080, minWidthPx: 480, maxWidthPx: 680, marginPx: 10);
        Assert.Equal(wa1080.Right - 10, r1080.Right);
        Assert.Equal(10, r1080.Y);
        Assert.Equal(1020, r1080.Height);
        Assert.InRange(r1080.Width, 480, 680);
    }

    [Fact]
    public void DisplayColorManager_BuiltInPanelDetection_ExcludesExternalOutputs()
    {
        Assert.True(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(0x80000000u)); // INTERNAL
        Assert.True(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(11u));         // eDP
        Assert.True(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(6u));          // LVDS

        Assert.False(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(5u));         // HDMI
        Assert.False(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(10u));        // External DisplayPort
        Assert.False(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(4u));         // DVI
        Assert.False(ExtendedTools.DisplayColorManager.IsBuiltInOutputTechnology(0u));         // VGA

        string? dev = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName();
        if (!string.IsNullOrWhiteSpace(dev))
            Assert.StartsWith(@"\\.\DISPLAY", dev, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FanNoiseDiagnosticsService_EvaluateFindings_DetectsAllRealTriggers()
    {
        // Кейс 1: Подключена зарядка + быстрая зарядка +55 Вт + MsMpEng 18% CPU + полный Turbo Boost
        var acTriggerSnap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 45, BatteryWatts: 55.0,
            TotalCpuPercent: 22.0,
            TopCpuProcesses: [new FanNoiseDiagnosticsService.CpuConsumer("MsMpEng", 412, 18.2, FanNoiseDiagnosticsService.DescribeKnownProcess("MsMpEng"))],
            ActivePowerSchemeGuid: Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"),
            ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Enabled,
            HasDiscreteNvidiaGpu: true, DgpuEnabled: true, DgpuSleeping: true, ActiveDgpuProcesses: [],
            HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 3100, Fan2Rpm: 3000, CpuTempC: 76, BoardTempC: 48, AcpiTempC: null,
            CapturedAt: DateTime.Now);

        var acFindings = FanNoiseDiagnosticsService.EvaluateFindings(acTriggerSnap);
        Assert.Equal(FanFindingSeverity.Critical, acFindings[0].Severity);
        Assert.Contains(acFindings, f => f.Details.Contains("MsMpEng", StringComparison.Ordinal));
        string chargeKeyword = L.T("заряд", "charg", "充电");
        Assert.Contains(acFindings, f => f.Details.Contains(chargeKeyword, StringComparison.OrdinalIgnoreCase) || f.Title.Contains(chargeKeyword, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(acFindings, f => f.SuggestedActionId == "limit_turbo");

        // Кейс 2: dGPU разбужена Discord + High Performance схема Windows
        var awakeDgpuSnap = acTriggerSnap with
        {
            BatteryWatts = 0,
            TotalCpuPercent = 4.0,
            TopCpuProcesses = [],
            IsHighPerfPowerScheme = true,
            ActivePowerSchemeName = "High Performance",
            DgpuSleeping = false,
            ActiveDgpuProcesses = ["Discord.exe"]
        };
        var awakeFindings = FanNoiseDiagnosticsService.EvaluateFindings(awakeDgpuSnap);
        Assert.Contains(awakeFindings, f => f.Details.Contains("Discord.exe", StringComparison.Ordinal) && f.SuggestedActionId == "quiet_profile");
        Assert.Contains(awakeFindings, f => f.Title.Contains("High Performance", StringComparison.Ordinal) && f.Severity == FanFindingSeverity.Critical);

        // Кейс 3: Чистый простой (2% CPU, dGPU спит), но 74°C и 3400 RPM -> пыль / термопаста / обдув
        var thermalSnap = acTriggerSnap with
        {
            OnAc = false,
            BatteryWatts = -9.0,
            TotalCpuPercent = 2.0,
            TopCpuProcesses = [],
            TurboBoostMode = GpuController.CpuTurboMode.Disabled,
            DgpuSleeping = true,
            CpuTempC = 74,
            Fan1Rpm = 3400
        };
        var thermalFindings = FanNoiseDiagnosticsService.EvaluateFindings(thermalSnap);
        Assert.Contains(thermalFindings, f => f.Severity == FanFindingSeverity.Critical && f.Title.Contains("74°C", StringComparison.Ordinal));

        // Кейс 4: Всё спокойно
        var cleanSnap = thermalSnap with { CpuTempC = 42, Fan1Rpm = 0, Fan2Rpm = 0 };
        var cleanFindings = FanNoiseDiagnosticsService.EvaluateFindings(cleanSnap);
        Assert.Single(cleanFindings);
        Assert.Equal(FanFindingSeverity.Ok, cleanFindings[0].Severity);
    }

    [Fact]
    public void FanNoiseDiagnosticsService_DescribeKnownProcess_And_FormatForumReport()
    {
        Assert.Contains("Defender", FanNoiseDiagnosticsService.DescribeKnownProcess("MsMpEng"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Windows Update", FanNoiseDiagnosticsService.DescribeKnownProcess("TiWorker"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", FanNoiseDiagnosticsService.DescribeKnownProcess("my_custom_app"));

        var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 80, BatteryWatts: 32.5,
            TotalCpuPercent: 14.0,
            TopCpuProcesses: [new FanNoiseDiagnosticsService.CpuConsumer("TiWorker", 900, 11.0, "Windows Update")],
            ActivePowerSchemeGuid: null, ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Efficient,
            HasDiscreteNvidiaGpu: false, DgpuEnabled: false, DgpuSleeping: true, ActiveDgpuProcesses: [],
            HasHonorWmi: false, BiosModeLabel: "-", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: null, Fan2Rpm: null, CpuTempC: null, BoardTempC: null, AcpiTempC: 58,
            CapturedAt: DateTime.Now);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
        string report = FanNoiseDiagnosticsService.FormatForumReport(snap, findings);
        Assert.Contains("Fan Noise Diagnostic Report", report);
        Assert.Contains("TiWorker", report);
        Assert.Contains("58°C", report);
    }

    [Fact]
    public void FanNoiseDiagnosticsService_FindKnownDgpuPollingProcesses_DetectsPresentMonAndNvContainer()
    {
        var found = FanNoiseDiagnosticsService.FindKnownDgpuPollingProcesses([
            "PresentMonService",
            "PresentMonService.exe",
            "IntelGraphicsSoftware.Service",
            "nvcontainer",
            "LiveWallpaperWindowsService",
            "notepad"
        ]);

        Assert.Equal(4, found.Count);
        Assert.Contains(found, s => s.Contains("PresentMonService", StringComparison.Ordinal));
        Assert.Contains(found, s => s.Contains("IntelGraphicsSoftware", StringComparison.Ordinal));
        Assert.Contains(found, s => s.Contains("nvcontainer", StringComparison.Ordinal));
        Assert.Contains(found, s => s.Contains("Wallpaper", StringComparison.Ordinal));
    }

    [Fact]
    public void FanNoiseDiagnosticsService_EvaluateFindings_FlagsDgpuWakePingPongWithCulprits()
    {
        var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 80, BatteryWatts: 0,
            TotalCpuPercent: 3.0, TopCpuProcesses: [],
            ActivePowerSchemeGuid: Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"),
            ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.GamingCap,
            HasDiscreteNvidiaGpu: true, DgpuEnabled: true, DgpuSleeping: false, ActiveDgpuProcesses: [],
            HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 1920, Fan2Rpm: 1680, CpuTempC: 68, BoardTempC: 32, AcpiTempC: null,
            CapturedAt: DateTime.Now,
            DgpuWakePingPong: true,
            SuspectedDgpuPollers: ["PresentMonService (Intel PresentMon)"]);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
        Assert.Contains(findings, f =>
            f.Severity == FanFindingSeverity.Critical
            && f.Title.Contains("D0 ↔ D3", StringComparison.Ordinal)
            && f.Details.Contains("PresentMonService", StringComparison.Ordinal));
    }

    [Fact]
    public void IdleTriggerService_TryParseCliSpec_EnforcesStrictWhitelist()
    {
        Assert.True(IdleTriggerService.TryParseCliSpec("stop:PresentMonSharedService,LiveWallpaperService", out bool startStop, out var stopSvcs));
        Assert.False(startStop);
        Assert.Equal(2, stopSvcs.Count);
        Assert.Contains("PresentMonSharedService", stopSvcs);
        Assert.Contains("LiveWallpaperService", stopSvcs);

        Assert.True(IdleTriggerService.TryParseCliSpec("start:PresentMonSharedService", out bool startFlag, out var startSvcs));
        Assert.True(startFlag);
        Assert.Single(startSvcs);

        Assert.False(IdleTriggerService.TryParseCliSpec("stop:spooler", out _, out _));
        Assert.False(IdleTriggerService.TryParseCliSpec("stop:", out _, out _));
        Assert.False(IdleTriggerService.TryParseCliSpec("restart:PresentMonSharedService", out _, out _));
        Assert.False(IdleTriggerService.TryParseCliSpec("", out _, out _));
    }

    [Fact]
    public void FanNoiseDiagnosticsService_IgpuOnlyLaptop_DetectsIdleLoadsAndBuildsSelectiveFixes()
    {
        var igpuSnap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 90, BatteryWatts: 0,
            TotalCpuPercent: 5.5, TopCpuProcesses: [],
            ActivePowerSchemeGuid: Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"),
            ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Efficient,
            HasDiscreteNvidiaGpu: false, DgpuEnabled: false, DgpuSleeping: true, ActiveDgpuProcesses: [],
            HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 2100, Fan2Rpm: null, CpuTempC: 61, BoardTempC: 34, AcpiTempC: null,
            CapturedAt: DateTime.Now,
            RunningIdleServices: ["LiveWallpaperService", "PresentMonSharedService"],
            TransparencyEnabled: true,
            GameDvrCaptureEnabled: true,
            IgpuPowerMode: GpuController.IntegratedGpuPowerMode.MaxPerformance,
            CurrentRefreshRateHz: 120);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(igpuSnap);
        Assert.Contains(findings, f => f.Title.Contains("iGPU", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Details.Contains("PresentMonSharedService", StringComparison.Ordinal));

        var opts = FanNoiseDiagnosticsService.BuildFixOptions(igpuSnap, findings);
        Assert.Contains(opts, o => o.TargetServiceName == "LiveWallpaperService" && o.DefaultChecked);
        Assert.Contains(opts, o => o.TargetServiceName == "PresentMonSharedService" && o.DefaultChecked);
        Assert.Contains(opts, o => o.Id == "fix_igpu_battery" && o.DefaultChecked);
        Assert.Contains(opts, o => o.Id == "fix_gamedvr" && o.DefaultChecked);
        Assert.Contains(opts, o => o.Id == "fix_transparency" && !o.RequiresAdmin);
        Assert.Contains(opts, o => o.Id == "fix_refresh_60" && !o.RequiresAdmin);
    }

    [Fact]
    public void FanNoiseDiagnosticsService_BuildFixOptions_MarksNvContainerOptInByDefault()
    {
        var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 80, BatteryWatts: 0,
            TotalCpuPercent: 2.0, TopCpuProcesses: [],
            ActivePowerSchemeGuid: null, ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.GamingCap,
            HasDiscreteNvidiaGpu: true, DgpuEnabled: true, DgpuSleeping: false, ActiveDgpuProcesses: [],
            HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 1900, Fan2Rpm: 1700, CpuTempC: 68, BoardTempC: 32, AcpiTempC: null,
            CapturedAt: DateTime.Now,
            DgpuWakePingPong: true,
            SuspectedDgpuPollers: ["PresentMonService", "nvcontainer"],
            RunningIdleServices: ["PresentMonSharedService", "NvContainerLocalSystem"]);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
        var opts = FanNoiseDiagnosticsService.BuildFixOptions(snap, findings);

        Assert.Contains(opts, o => o.TargetServiceName == "PresentMonSharedService" && o.DefaultChecked);
        Assert.Contains(opts, o => o.TargetServiceName == "NvContainerLocalSystem" && !o.DefaultChecked);
    }

    [Fact]
    public void SystemProfileService_DescribeProfileShort_NeverShows60HzAsMax()
    {
        var fallback60 = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: true, HasGoodixTouchpad: true, HasSpatialAudioApo: true,
            MinRefreshHz: 60, MaxRefreshHz: 60));

        var quietFallbackDesc = SystemProfileService.DescribeProfileShort(
            new SystemProfileService.SystemProfile { RefreshRateHz = -2 },
            fallback60);
        Assert.Contains(L.T("макс. Гц", "max Hz", "最高刷新率"), quietFallbackDesc);
        Assert.DoesNotContain(L.T("60 Гц (макс.)", "60 Hz (max)", "60 Hz（最高）"), quietFallbackDesc);

        var pro165 = HardwareCapabilities.Classify(new HardwareProbeInput(
            "HONOR MagicBook Pro 16", "DRA-XX", "HONOR", "Intel(R) Core(TM) Ultra 7 155H",
            HasDiscreteNvidiaGpu: true, HasHonorWmi: true, HasGoodixTouchpad: true, HasSpatialAudioApo: true,
            MinRefreshHz: 60, MaxRefreshHz: 165));

        var maxDesc = SystemProfileService.DescribeProfileShort(
            new SystemProfileService.SystemProfile { RefreshRateHz = -2 },
            pro165);
        var minDesc = SystemProfileService.DescribeProfileShort(
            new SystemProfileService.SystemProfile { RefreshRateHz = -1 },
            pro165);
        Assert.Contains(L.T("165 Гц (макс.)", "165 Hz (max)", "165 Hz（最高）"), maxDesc);
        Assert.Contains(L.T("60 Гц (мин.)", "60 Hz (min)", "60 Hz（最低）"), minDesc);
    }

    [Fact]
    public void CircleToSearch_UrlAndEngineResolution_RespectsUserDefaultAndPrivacy()
    {
        Assert.Equal("yandex", CircleToSearchService.DetectDefaultSearchEngineFromProgId("YandexHTML"));
        Assert.Equal("bing", CircleToSearchService.DetectDefaultSearchEngineFromProgId("MSEdgeHTM"));
        Assert.Equal("google", CircleToSearchService.DetectDefaultSearchEngineFromProgId("ChromeHTML"));
        Assert.Equal("google", CircleToSearchService.DetectDefaultSearchEngineFromProgId(""));

        Assert.Equal("https://yandex.ru/search/?text=honor%20win", CircleToSearchService.BuildTextSearchUrl("honor win", "yandex"));
        Assert.Equal("https://www.google.com/search?q=honor%20win", CircleToSearchService.BuildTextSearchUrl("honor win", "google"));
        Assert.Equal("https://www.bing.com/search?q=honor%20win", CircleToSearchService.BuildTextSearchUrl("honor win", "bing"));
        Assert.Equal("https://duckduckgo.com/?q=honor%20win", CircleToSearchService.BuildTextSearchUrl("honor win", "duckduckgo"));

        Assert.Contains("translate.yandex.ru", CircleToSearchService.BuildTranslateUrl("hello", "yandex"));
        Assert.Contains("translate.google.com", CircleToSearchService.BuildTranslateUrl("hello", "google"));
        Assert.Equal("https://yandex.ru/images/", CircleToSearchService.BuildImageSearchUrl("yandex"));
        Assert.Equal("https://lens.google.com/", CircleToSearchService.BuildImageSearchUrl("google"));

        var bounds = CircleToSearchService.ComputeSelectionBounds(
            [new System.Drawing.Point(-20, 50), new System.Drawing.Point(320, 240), new System.Drawing.Point(100, 120)],
            new System.Drawing.Size(1920, 1080));
        Assert.Equal(new System.Drawing.Rectangle(0, 50, 320, 190), bounds);
    }

    [Fact]
    public void WindowsOcrBridge_RecognizeBitmap_ReadsRenderedTextLocally()
    {
        if (IsGitHubActions && !WindowsOcrBridge.IsLanguageSupported("en-US"))
            return;

        using var bmp = new System.Drawing.Bitmap(460, 120, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new System.Drawing.Font("Segoe UI", 28f, System.Drawing.FontStyle.Bold);
            g.DrawString("MagicTray 2026", font, System.Drawing.Brushes.Black, 24f, 30f);
        }

        var (ok, text, err) = WindowsOcrBridge.RecognizeBitmap(bmp, "en-US");
        Assert.True(ok, err ?? "Windows OCR failed");
        Assert.Contains("MagicTray", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowsOcrBridge_RecognizeLinesWithBounds_ReturnsAccurateLineCoordinates()
    {
        if (IsGitHubActions && !WindowsOcrBridge.IsLanguageSupported("en-US"))
            return;

        using var bmp = new System.Drawing.Bitmap(560, 200, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new System.Drawing.Font("Segoe UI", 26f, System.Drawing.FontStyle.Bold);
            g.DrawString("Hello World", font, System.Drawing.Brushes.Black, 24f, 28f);
            g.DrawString("MagicTray Test", font, System.Drawing.Brushes.Black, 24f, 118f);
        }

        var (ok, lines, err) = WindowsOcrBridge.RecognizeLinesWithBounds(bmp, "en-US");
        Assert.True(ok, err ?? "Windows OCR RecognizeLinesWithBounds failed");
        Assert.True(lines.Count >= 2, $"Expected >= 2 lines, got {lines.Count}");

        var helloLine = lines.FirstOrDefault(l => l.Text.Contains("Hello", StringComparison.OrdinalIgnoreCase));
        var magicLine = lines.FirstOrDefault(l => l.Text.Contains("MagicTray", StringComparison.OrdinalIgnoreCase));

        Assert.False(string.IsNullOrEmpty(helloLine.Text));
        Assert.False(string.IsNullOrEmpty(magicLine.Text));
        Assert.InRange(helloLine.Bounds.Top, 10f, 75f);
        Assert.InRange(magicLine.Bounds.Top, 95f, 165f);
        Assert.True(helloLine.Bounds.Width > 60f);
        Assert.True(helloLine.Bounds.Bottom <= magicLine.Bounds.Top + 12f);
    }

    [Fact]
    public void ScreenTranslateService_Helpers_ParseFilterAndSampleColorsCorrectly()
    {
        const string sampleJson = "[[[\"Привет\\n\",\"Hello\\n\",null,null,10],[\"Мир\",\"World\",null,null,10]],null,\"en\"]";
        Assert.Equal("Привет\nМир", ScreenTranslateService.ParseGoogleTranslateResponse(sampleJson));
        Assert.Equal("", ScreenTranslateService.ParseGoogleTranslateResponse("{invalid"));

        Assert.False(ScreenTranslateService.ShouldTranslateLine(""));
        Assert.False(ScreenTranslateService.ShouldTranslateLine("12:34"));
        Assert.False(ScreenTranslateService.ShouldTranslateLine("100%"));
        Assert.False(ScreenTranslateService.ShouldTranslateLine("---"));
        Assert.True(ScreenTranslateService.ShouldTranslateLine("Settings"));
        Assert.True(ScreenTranslateService.ShouldTranslateLine("Окно"));
        Assert.True(ScreenTranslateService.ShouldTranslateLine("中文"));

        using var darkBmp = new System.Drawing.Bitmap(120, 60, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(darkBmp))
        {
            g.Clear(System.Drawing.Color.FromArgb(20, 24, 32));
            g.FillRectangle(System.Drawing.Brushes.White, 20, 15, 80, 30);
        }
        var darkBg = ScreenTranslateService.SampleEdgeBackgroundColor(darkBmp, new System.Drawing.RectangleF(20f, 15f, 80f, 30f));
        double darkLuma = 0.299 * darkBg.R + 0.587 * darkBg.G + 0.114 * darkBg.B;
        Assert.True(darkLuma < 60, $"Expected dark edge bg, got {darkBg}");
        var lightFg = ScreenTranslateService.PickContrastingTextColor(darkBg);
        Assert.True(lightFg.R > 200);

        using var lightBmp = new System.Drawing.Bitmap(120, 60, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(lightBmp))
        {
            g.Clear(System.Drawing.Color.White);
            g.FillRectangle(System.Drawing.Brushes.Black, 20, 15, 80, 30);
        }
        var lightBg = ScreenTranslateService.SampleEdgeBackgroundColor(lightBmp, new System.Drawing.RectangleF(20f, 15f, 80f, 30f));
        double lightLuma = 0.299 * lightBg.R + 0.587 * lightBg.G + 0.114 * lightBg.B;
        Assert.True(lightLuma > 220, $"Expected light edge bg, got {lightBg}");
        var darkFg = ScreenTranslateService.PickContrastingTextColor(lightBg);
        Assert.True(darkFg.R < 60);
    }

    [Fact]
    public void LiveRegionTranslateService_FingerprintAndCacheHelpers_WorkAccurately()
    {
        Assert.Equal("hello world", LiveRegionTranslateService.NormalizeCacheKey("  hello   world \t "));
        string sig = LiveRegionTranslateService.BuildOcrSignature(
        [
            new OcrLineBox("Hello   World", new System.Drawing.RectangleF(0, 0, 100, 20)),
            new OcrLineBox("Next Line", new System.Drawing.RectangleF(0, 30, 100, 20))
        ]);
        Assert.Equal("Hello World\nNext Line", sig);

        using var bmp1 = new System.Drawing.Bitmap(240, 160, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp1))
        {
            g.Clear(System.Drawing.Color.Black);
            g.FillRectangle(System.Drawing.Brushes.White, 40, 40, 80, 40);
        }
        using var bmp2 = (System.Drawing.Bitmap)bmp1.Clone();
        ulong fp1 = LiveRegionTranslateService.ComputeFrameFingerprint(bmp1);
        ulong fp2 = LiveRegionTranslateService.ComputeFrameFingerprint(bmp2);
        Assert.Equal(fp1, fp2);

        using (var g = System.Drawing.Graphics.FromImage(bmp2))
            g.FillRectangle(System.Drawing.Brushes.Cyan, 120, 80, 90, 50);
        ulong fp3 = LiveRegionTranslateService.ComputeFrameFingerprint(bmp2);
        Assert.NotEqual(fp1, fp3);
    }

    [Fact]
    public void NativeWebView2Host_FindsRuntimeAndInitializesOnSta()
    {
        string? dllPath = NativeWebView2Host.FindRuntimeDllPath(out _);
        if (IsGitHubActions && string.IsNullOrWhiteSpace(dllPath))
            return;
        Assert.False(string.IsNullOrWhiteSpace(dllPath), "Edge WebView2 Runtime DLL not found on this machine");
        Assert.True(System.IO.File.Exists(dllPath!), $"Missing DLL at {dllPath}");

        Exception? staException = null;
        bool initOk = false;
        bool readyAfterInit = false;

        var thread = new Thread(() =>
        {
            try
            {
                using var form = new System.Windows.Forms.Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    Opacity = 0,
                    Size = new System.Drawing.Size(360, 260),
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-2000, -2000)
                };
                form.Show();

                using var host = new NativeWebView2Host();
                string testProfileDir = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "MagicTrayWebView2Test_" + Guid.NewGuid().ToString("N"));
                try
                {
                    var initTask = host.InitializeAsync(form.Handle, form.ClientRectangle, "about:blank", testProfileDir);
                    long deadline = Environment.TickCount64 + 8000;
                    while (!initTask.IsCompleted && Environment.TickCount64 < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(15);
                    }

                    initOk = initTask.IsCompletedSuccessfully && initTask.Result;
                    readyAfterInit = host.IsReady;
                    if (initOk)
                    {
                        host.Resize(new System.Drawing.Rectangle(0, 0, 400, 300));
                        host.Navigate("about:blank");
                    }
                    form.Close();
                }
                finally
                {
                    try
                    {
                        if (System.IO.Directory.Exists(testProfileDir))
                            System.IO.Directory.Delete(testProfileDir, recursive: true);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(10_000);

        Assert.Null(staException);
        // В headless-сессии без Shell_TrayWnd (CI, SSH/агентский рабочий стол, планировщик)
        // CreateCoreWebView2Controller возвращает ERROR_INVALID_WINDOW_HANDLE (0x80070578).
        // В таком окружении проверяем обнаружение runtime DLL и отсутствие исключений.
        if ((IsGitHubActions || !StartupManager.IsInteractiveDesktopPresent()) && !initOk)
            return;
        Assert.True(initOk, "NativeWebView2Host failed to initialize");
        Assert.True(readyAfterInit, "NativeWebView2Host was not ready after initialization");
    }

    [Fact]
    public void CircleSearchShortcutService_CreatesValidIconAndLnkWithArguments()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MagicTrayShortcutTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            string icoPath = System.IO.Path.Combine(tempDir, "CircleSearch.ico");
            string lnkPath = System.IO.Path.Combine(tempDir, "CircleSearch.lnk");
            string targetExe = @"C:\Tools\MagicTray\MagicTray.exe";

            CircleSearchShortcutService.WriteCircleSearchIcon(icoPath);
            Assert.True(System.IO.File.Exists(icoPath));
            byte[] icoBytes = System.IO.File.ReadAllBytes(icoPath);
            Assert.True(icoBytes.Length > 200);
            Assert.Equal(0, icoBytes[0]);
            Assert.Equal(0, icoBytes[1]);
            Assert.Equal(1, icoBytes[2]); // Type = Icon
            Assert.Equal(0, icoBytes[3]);
            Assert.Equal(3, icoBytes[4]); // 3 image frames (32, 48, 256)

            CircleSearchShortcutService.CreateShortcutFile(
                lnkPath,
                targetExe,
                "--circle-search",
                icoPath,
                "Test Circle Search");
            Assert.True(System.IO.File.Exists(lnkPath));
            byte[] lnkBytes = System.IO.File.ReadAllBytes(lnkPath);
            Assert.True(lnkBytes.Length > 100);
            Assert.Equal(0x4C, lnkBytes[0]); // Shell Link HeaderSize = 0x4C

            var (readTarget, readArgs) = CircleSearchShortcutService.ReadShortcutInfo(lnkPath);
            Assert.Equal(targetExe, readTarget, ignoreCase: true);
            Assert.Equal("--circle-search", readArgs);
        }
        finally
        {
            try
            {
                if (System.IO.Directory.Exists(tempDir))
                    System.IO.Directory.Delete(tempDir, recursive: true);
            }
            catch { }
        }
    }

    [Fact]
    public void SystemProfileDefaults_QuietProfile_EnablesIdleGpuTriggerSuppression()
    {
        foreach (var spec in HardwareCapabilities.KnownModelArchetypes)
        {
            var hw = HardwareCapabilities.Classify(spec.Probe);
            var profiles = SystemProfileService.CreateHardwareDefaults(hw);
            Assert.True(profiles[1].SuppressIdleGpuTriggers);
        }
    }

    [Fact]
    public void ScreenTranslateService_CardPaletteSameTextAndChineseSupport_WorkCorrectly()
    {
        Assert.True(ScreenTranslateService.IsEffectivelySameText("Настройки:", "настройки"));
        Assert.True(ScreenTranslateService.IsEffectivelySameText("Magic Tray 2026!", "magictray2026"));
        Assert.False(ScreenTranslateService.IsEffectivelySameText("Settings", "Настройки"));

        var darkCard = ScreenTranslateService.BuildReadableCardPalette(System.Drawing.Color.FromArgb(40, 45, 55), false);
        Assert.True(darkCard.Fill.R < 40);
        Assert.True(darkCard.Text.R > 230);

        var lightCard = ScreenTranslateService.BuildReadableCardPalette(System.Drawing.Color.FromArgb(220, 225, 230), false);
        Assert.True(lightCard.Fill.R > 240);
        Assert.True(lightCard.Text.R < 40);

        Assert.Equal("en", CircleToSearchService.GetNextTargetLang("ru"));
        Assert.Equal("zh-CN", CircleToSearchService.GetNextTargetLang("en"));
        Assert.Equal("ru", CircleToSearchService.GetNextTargetLang("zh-CN"));
        Assert.Equal("→ 中文", CircleToSearchService.GetTargetLangBadge("zh-CN"));

        Assert.True(ScreenTranslateService.ShouldTranslateLine("你好"));
        Assert.True(ScreenTranslateService.ContainsCjk("中文翻译"));

        if (!IsGitHubActions || WindowsOcrBridge.IsLanguageSupported("en-US"))
            Assert.True(WindowsOcrBridge.IsLanguageSupported("en-US"));
        Assert.False(WindowsOcrBridge.IsLanguageSupported("xx-INVALID-99"));
    }

    [Fact]
    public void FanNoiseDiagnostics_KernelProcessSampler_ReadsSystemAndCurrentProcessWithoutAdmin()
    {
        var procs = FanNoiseDiagnosticsService.SampleKernelProcessTimes();
        Assert.True(procs.ContainsKey(4), "Kernel sampler should read SYSTEM process PID 4 even without elevation");
        Assert.True(procs[4].TotalTime100ns >= 0);
        Assert.True(procs.ContainsKey(Environment.ProcessId));
        Assert.Equal("System", procs[4].Name, ignoreCase: true);

        var moderateFanSnap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true, BatteryPercent: 100, BatteryWatts: 0,
            TotalCpuPercent: 2.0, TopCpuProcesses: [],
            ActivePowerSchemeGuid: null, ActivePowerSchemeName: "Balanced", IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Efficient,
            HasDiscreteNvidiaGpu: true, DgpuEnabled: true, DgpuSleeping: true, ActiveDgpuProcesses: [],
            HasHonorWmi: true, BiosModeLabel: "Smart", IsHighPowerBiosMode: false, ChargeTurboActive: false,
            Fan1Rpm: 2340, Fan2Rpm: 2220, CpuTempC: 58, BoardTempC: 32, AcpiTempC: null,
            CapturedAt: DateTime.Now);
        var fanFindings = FanNoiseDiagnosticsService.EvaluateFindings(moderateFanSnap);
        Assert.Contains(fanFindings, f => f.Severity == FanFindingSeverity.Warning && f.Title.Contains("2340 RPM", StringComparison.Ordinal));

        var hiddenSysSnap = moderateFanSnap with
        {
            Fan1Rpm = 0,
            Fan2Rpm = 0,
            CpuTempC = 48,
            TotalCpuPercent = 14.5,
            TopCpuProcesses =
            [
                new FanNoiseDiagnosticsService.CpuConsumer("System", 4, 4.5, FanNoiseDiagnosticsService.DescribeKnownProcess("System")),
                new FanNoiseDiagnosticsService.CpuConsumer("MsMpEng", 6432, 3.0, FanNoiseDiagnosticsService.DescribeKnownProcess("MsMpEng"))
            ]
        };
        var sysFindings = FanNoiseDiagnosticsService.EvaluateFindings(hiddenSysSnap);
        Assert.Contains(sysFindings, f => f.Details.Contains("System", StringComparison.Ordinal) && f.Details.Contains("MsMpEng", StringComparison.Ordinal));
    }

    [Fact]
    public void SystemProfileService_UpgradesLegacyQuietPreset_ToSmoothEfficientCap()
    {
        var list = new List<SystemProfileService.SystemProfile>
        {
            new() { SlotIndex = 0, Name = "От батареи (Офис)" },
            new()
            {
                SlotIndex = 1,
                Name = "Тихий",
                CpuTurboMode = GpuController.CpuTurboMode.Disabled,
                CpuMaxFreqMhz = 0,
                CpuMaxThrottlePercent = 75
            }
        };

        Assert.True(SystemProfileService.TryUpgradeLegacyQuietPreset(list));
        Assert.Equal(GpuController.CpuTurboMode.Efficient, list[1].CpuTurboMode);
        Assert.Equal(2600, list[1].CpuMaxFreqMhz);
        Assert.Equal(100, list[1].CpuMaxThrottlePercent);
        Assert.False(SystemProfileService.TryUpgradeLegacyQuietPreset(list));

        var custom = new List<SystemProfileService.SystemProfile>
        {
            new() { SlotIndex = 0, Name = "Battery" },
            new()
            {
                SlotIndex = 1,
                Name = "Тихий",
                CpuTurboMode = GpuController.CpuTurboMode.Disabled,
                CpuMaxFreqMhz = 1800,
                CpuMaxThrottlePercent = 60
            }
        };
        Assert.False(SystemProfileService.TryUpgradeLegacyQuietPreset(custom));
        Assert.Equal(1800, custom[1].CpuMaxFreqMhz);
    }

    [Fact]
    public void TrayCommandPopup_BuildRestartElevatedArgs_FormatsRestartAfterPid()
    {
        Assert.Equal("--restart-after 12345", TrayCommandPopup.BuildRestartElevatedArgs(12345));
    }

    [Fact]
    public void GpuController_ParseNvidiaSmiProcessInfos_ExtractsPidsAndProtectsSystemProcesses()
    {
        const string sample = """
            +-----------------------------------------------------------------------------------------+
            | Processes:                                                                              |
            |  GPU   GI   CI        PID   Type   Process name                              GPU Memory |
            |        ID   ID                                                               Usage      |
            |=========================================================================================|
            |    0   N/A  N/A      1200    C+G   C:\Windows\System32\dwm.exe                 N/A      |
            |    0   N/A  N/A      4242    C+G   D:\Games\Cyberpunk2077.exe                  4120MiB  |
            |    0   N/A  N/A      5151      C   C:\Apps\Blender\blender.exe                 N/A      |
            +-----------------------------------------------------------------------------------------+
            """;

        var infos = GpuController.ParseNvidiaSmiProcessInfos(sample);
        Assert.Equal(2, infos.Count);
        Assert.Contains(new GpuProcessInfo(4242, "Cyberpunk2077.exe"), infos);
        Assert.Contains(new GpuProcessInfo(5151, "blender.exe"), infos);

        Assert.True(GpuController.CanSafelyTerminateGpuProcess("Cyberpunk2077.exe", 4242));
        Assert.False(GpuController.CanSafelyTerminateGpuProcess("dwm.exe", 1200));
        Assert.False(GpuController.CanSafelyTerminateGpuProcess("explorer.exe", 2200));
        Assert.False(GpuController.CanSafelyTerminateGpuProcess("System", 4));
        Assert.False(GpuController.CanSafelyTerminateGpuProcess("MagicTray.exe", Environment.ProcessId));

        Assert.True(GpuController.ShouldSkipRedundantDgpuToggle(true, true));
        Assert.True(GpuController.ShouldSkipRedundantDgpuToggle(false, false));
        Assert.False(GpuController.ShouldSkipRedundantDgpuToggle(false, true));
    }

    [Fact]
    public void GpuOverclockController_RunCli_RejectsOutOfRangeOffsetsAndChecksWhitelist()
    {
        Assert.True(GpuOverclockController.IsSafeOffsetRequest(0, 0));
        Assert.True(GpuOverclockController.IsSafeOffsetRequest(90, 300));
        Assert.False(GpuOverclockController.IsSafeOffsetRequest(-10, 0));
        Assert.False(GpuOverclockController.IsSafeOffsetRequest(999, 0));
        Assert.False(GpuOverclockController.IsSafeOffsetRequest(0, 5000));

        Assert.Equal(2, GpuOverclockController.RunCli("999,0"));
        Assert.Equal(2, GpuOverclockController.RunCli("0,9999"));
        Assert.Equal(2, GpuOverclockController.RunCli("-50,100"));
        Assert.Equal(2, GpuOverclockController.RunCli("invalid"));

        Assert.True(PrivilegedHardware.IsAllowedPrivilegedCommand("--apply-gpu-oc"));
        Assert.True(PrivilegedHardware.IsAllowedPrivilegedCommand("--read-sensors"));
        Assert.False(PrivilegedHardware.IsAllowedPrivilegedCommand("--export-drivers"));
        Assert.False(PrivilegedHardware.IsAllowedPrivilegedCommand("--import-drivers"));
        Assert.False(PrivilegedHardware.IsAllowedPrivilegedCommand("--wdt-on"));
        Assert.False(PrivilegedHardware.IsAllowedPrivilegedCommand("cmd.exe"));
    }

    [Fact]
    public void SystemProfileService_ShouldApplyGpuOcOnProfile_RespectsSleepingDgpuOnAutoTriggers()
    {
        Assert.False(SystemProfileService.ShouldApplyGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: true,
            dgpuAction: ProfileDgpuAction.Unchanged,
            dgpuEnabled: true, dgpuSleeping: true, isAutoTrigger: true));

        Assert.True(SystemProfileService.ShouldApplyGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: true,
            dgpuAction: ProfileDgpuAction.Unchanged,
            dgpuEnabled: true, dgpuSleeping: true, isAutoTrigger: false));

        Assert.True(SystemProfileService.ShouldApplyGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: true,
            dgpuAction: ProfileDgpuAction.Enable,
            dgpuEnabled: true, dgpuSleeping: false, isAutoTrigger: true));

        Assert.False(SystemProfileService.ShouldApplyGpuOcOnProfile(
            hasDiscreteNvidiaGpu: true, applyGpuOc: true,
            dgpuAction: ProfileDgpuAction.Disable,
            dgpuEnabled: true, dgpuSleeping: false, isAutoTrigger: false));
    }

    [Fact]
    public void StartupManager_IsTemporaryOrDownloadsPath_DetectsTransientLocations()
    {
        Assert.True(StartupManager.IsTemporaryOrDownloadsPath(@"C:\Users\user\Downloads\MagicTray.exe"));
        Assert.True(StartupManager.IsTemporaryOrDownloadsPath(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MagicTray.exe")));
        Assert.False(StartupManager.IsTemporaryOrDownloadsPath(@"C:\Tools\MagicTray\MagicTray.exe"));
    }

    [Fact]
    public void DisplayColorManager_ClassifiesHdrAcmAndSdrPipelinesCorrectly()
    {
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Sdr, ExtendedTools.DisplayColorManager.ClassifyAdvancedColorModeV2(0));
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Acm, ExtendedTools.DisplayColorManager.ClassifyAdvancedColorModeV2(1));
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Hdr, ExtendedTools.DisplayColorManager.ClassifyAdvancedColorModeV2(2));

        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Sdr, ExtendedTools.DisplayColorManager.ClassifyLegacyAdvancedColorFlags(0x00u));
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Sdr, ExtendedTools.DisplayColorManager.ClassifyLegacyAdvancedColorFlags(0x01u));
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Hdr, ExtendedTools.DisplayColorManager.ClassifyLegacyAdvancedColorFlags(0x03u));
        Assert.Equal(ExtendedTools.DisplayColorPipelineState.Acm, ExtendedTools.DisplayColorManager.ClassifyLegacyAdvancedColorFlags(0x07u));
    }

    [Fact]
    public void SelfCheckService_ParseOutputPathArg_HandlesPositionalAndFlagForms()
    {
        Assert.Null(SelfCheckService.ParseOutputPathArg([]));
        Assert.Equal(@"C:\temp\check.txt", SelfCheckService.ParseOutputPathArg([@"C:\temp\check.txt"]));
        Assert.Equal(@"C:\temp\out.txt", SelfCheckService.ParseOutputPathArg(["--out", @"C:\temp\out.txt"]));
        Assert.Equal(@"C:\temp\eq.txt", SelfCheckService.ParseOutputPathArg([@"--out=C:\temp\eq.txt"]));
        Assert.Null(SelfCheckService.ParseOutputPathArg(["--unknown-flag"]));
    }

    [Fact]
    public void SelfCheckService_FormatReport_IncludesKeyHardwareGpuHdrAndPassFailSummary()
    {
        var passSnapshot = new SelfCheckSnapshot(
            Version: "1.13.5.0",
            ProcessPath: @"C:\Tools\MagicTray\MagicTray.exe",
            Framework: ".NET 10.0.0",
            OsVersion: "Microsoft Windows NT 10.0.26100.0",
            IsAdmin: false,
            StartupRegistered: true,
            StartupPathTransient: false,
            StartupTargetPath: @"C:\Tools\MagicTray\MagicTray.exe",
            StartupMatchesCurrentExe: true,
            LogPath: @"C:\Users\test\AppData\Local\MagicTray\MagicTray.log",
            LogExists: true,
            LogSizeBytes: 512,
            OtherMagicTrayProcesses: 0,
            ModelName: "HONOR MagicBook Pro 16",
            BoardName: "DRA-XX",
            CpuName: "Intel Core Ultra 7 155H",
            CpuVendor: CpuVendor.Intel,
            IgpuVendor: IntegratedGpuVendor.Intel,
            Archetype: HonorArchetype.FlagshipNvidiaDgpu,
            IsHonorDevice: true,
            HasHonorWmi: true,
            SupportsHonorWinModes: false,
            HasGoodixTouchpad: true,
            HasSpatialAudioApo: true,
            HasMagneticCamera: false,
            MinRefreshHz: 60,
            MaxRefreshHz: 165,
            CurrentRefreshHz: 165,
            SupportedRefreshRatesText: "60,165",
            HasDiscreteNvidiaGpu: true,
            DiscreteGpuName: "NVIDIA GeForce RTX 4060 Laptop GPU",
            DgpuPowerState: GpuController.DgpuPowerState.Sleeping,
            HasMonitorOnNvidia: false,
            DisplayCount: 1,
            BuiltInDisplayActive: true,
            BuiltInColorPipeline: ExtendedTools.DisplayColorPipelineState.Hdr,
            ColorMenuLabel: "Встроенный экран: активен HDR (SDR-профили отключены)",
            BatteryLiveStatus: new ExtendedTools.BatteryLiveStatus(true, false, false, 60000, 75000, 0),
            BatteryHealth: new ExtendedTools.BatteryHealthInfo(75000, 75000, 12),
            WebView2Available: true,
            WebView2RuntimePath: @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\1.0\EBWebView\x64\EmbeddedBrowserWebView.dll",
            WebView2RuntimeType: 0,
            HasCachedSensors: true,
            CachedSensorsFresh: true,
            CachedCpuTempC: 44,
            CachedBatteryTempC: 31,
            CachedFan1Rpm: 0,
            CachedFan2Rpm: 0,
            CompetingSoftwareDetected: false,
            CompetingSoftwareName: "",
            CompetingSoftwareProcesses: "",
            PcManagerCompatMode: PcManagerCompatMode.Auto,
            YieldingFirmwareHotkeys: false,
            ElapsedMs: 18,
            WorkingSetMb: 12.5,
            Errors: []);

        string passReport = SelfCheckService.FormatReport(passSnapshot);
        Assert.Contains("=== MagicTray Self-Check ===", passReport);
        Assert.Contains("Model=HONOR MagicBook Pro 16", passReport);
        Assert.Contains("DgpuPowerState=Sleeping (D3 passive)", passReport);
        Assert.Contains("HasMonitorOnNvidia=False", passReport);
        Assert.Contains("BuiltInColorPipeline=Hdr", passReport);
        Assert.Contains("[Compatibility]", passReport);
        Assert.Contains("PcManagerCompatMode=Auto", passReport);
        Assert.Contains("StartupMatchesCurrentExe=True", passReport);
        Assert.Contains("Result=PASS", passReport);

        var failSnapshot = passSnapshot with { Errors = ["GPU.Probe: InvalidOperationException: Simulated failure"] };
        string failReport = SelfCheckService.FormatReport(failSnapshot);
        Assert.Contains("ErrorsCount=1", failReport);
        Assert.Contains("Result=FAIL", failReport);
        Assert.Contains("Error=GPU.Probe: InvalidOperationException: Simulated failure", failReport);
    }

    [Fact]
    public void PcManagerCompatService_DetectFromProcessNames_IdentifiesVendorToolsCaseInsensitively()
    {
        var none = PcManagerCompatService.DetectFromProcessNames(["explorer", "chrome.exe", "MagicTray", "CustomTool.exe"]);
        Assert.False(none.Detected);
        Assert.Equal("", none.PrimaryAppName);
        Assert.Empty(none.MatchedProcesses);

        var pcm = PcManagerCompatService.DetectFromProcessNames(["explorer", "PCManager.exe", "MBAMessageCenter", "pcmanager"]);
        Assert.True(pcm.Detected);
        Assert.Equal("HONOR PC Manager", pcm.PrimaryAppName);
        Assert.Equal(2, pcm.MatchedProcesses.Count);

        var nav = PcManagerCompatService.DetectFromProcessNames(["HnFrontNavigator"]);
        Assert.True(nav.Detected);
        Assert.Equal("HONOR PC Manager", nav.PrimaryAppName);
    }

    [Fact]
    public void PcManagerCompatService_Policy_EvaluatesYieldAndStartupPromptCorrectly()
    {
        Assert.False(PcManagerCompatService.ShouldYieldForMode(PcManagerCompatMode.Auto, competingRunning: false));
        Assert.True(PcManagerCompatService.ShouldYieldForMode(PcManagerCompatMode.Auto, competingRunning: true));
        Assert.True(PcManagerCompatService.ShouldYieldForMode(PcManagerCompatMode.CompatAlways, competingRunning: false));
        Assert.False(PcManagerCompatService.ShouldYieldForMode(PcManagerCompatMode.FullControl, competingRunning: true));

        Assert.True(PcManagerCompatService.ShouldShowStartupPrompt(PcManagerCompatMode.Auto, noticeDismissed: false, competingRunning: true));
        Assert.False(PcManagerCompatService.ShouldShowStartupPrompt(PcManagerCompatMode.Auto, noticeDismissed: true, competingRunning: true));
        Assert.False(PcManagerCompatService.ShouldShowStartupPrompt(PcManagerCompatMode.Auto, noticeDismissed: false, competingRunning: false));
        Assert.False(PcManagerCompatService.ShouldShowStartupPrompt(PcManagerCompatMode.CompatAlways, noticeDismissed: false, competingRunning: true));
        Assert.False(PcManagerCompatService.ShouldShowStartupPrompt(PcManagerCompatMode.FullControl, noticeDismissed: false, competingRunning: true));
    }

    [Fact]
    public void StartupManager_ExtractExecutablePath_HandlesQuotedUnquotedAndArgs()
    {
        Assert.Null(StartupManager.ExtractExecutablePath(null));
        Assert.Null(StartupManager.ExtractExecutablePath("   "));
        Assert.Equal(@"C:\Tools\MagicTray\MagicTray.exe", StartupManager.ExtractExecutablePath("\"C:\\Tools\\MagicTray\\MagicTray.exe\""));
        Assert.Equal(@"C:\Tools\My Dir\MagicTray.exe", StartupManager.ExtractExecutablePath("\"C:\\Tools\\My Dir\\MagicTray.exe\" --minimized"));
        Assert.Equal(@"C:\Tools\MagicTray\MagicTray.exe", StartupManager.ExtractExecutablePath(@"C:\Tools\MagicTray\MagicTray.exe --arg"));
        Assert.Equal(@"C:\Tools\MagicTray", StartupManager.ExtractExecutablePath(@"C:\Tools\MagicTray"));
    }

    [Fact]
    public void StartupManager_EvaluateStartupSync_CoversMoveRepairAndDuplicateVersions()
    {
        var v1 = new Version(1, 13, 5);
        var v2 = new Version(1, 14, 0);

        Assert.Equal(StartupSyncAction.None, StartupManager.EvaluateStartupSync(
            @"C:\Tools\MagicTray\MagicTray.exe", @"C:\Tools\MagicTray\MagicTray.exe", true, v1, v1));

        Assert.Equal(StartupSyncAction.AutoRepairMovedPath, StartupManager.EvaluateStartupSync(
            @"C:\OldFolder\MagicTray.exe", @"D:\Apps\MagicTray\MagicTray.exe", registeredFileExists: false, v1, v1));

        Assert.Equal(StartupSyncAction.None, StartupManager.EvaluateStartupSync(
            @"C:\OldFolder\MagicTray.exe", @"C:\Users\test\Downloads\MagicTray.exe", registeredFileExists: false, v1, v1));

        Assert.Equal(StartupSyncAction.PromptDuplicateNewer, StartupManager.EvaluateStartupSync(
            @"C:\Tools\MagicTray\MagicTray.exe", @"C:\Users\test\Downloads\MagicTray.exe", registeredFileExists: true, v1, v2));

        Assert.Equal(StartupSyncAction.PromptDuplicateOlder, StartupManager.EvaluateStartupSync(
            @"C:\Tools\MagicTray\MagicTray.exe", @"D:\Backup\MagicTray.exe", registeredFileExists: true, v2, v1));

        Assert.Equal(StartupSyncAction.PromptDuplicateSameVersion, StartupManager.EvaluateStartupSync(
            @"C:\Tools\MagicTray\MagicTray.exe", @"D:\Copy\MagicTray.exe", registeredFileExists: true, v1, v1));
    }

    [Fact]
    public void MagicTrayContext_ShouldShowFirstRunClickHint_RequiresInteractiveDesktopAndUnshownFlag()
    {
        Assert.True(MagicTrayContext.ShouldShowFirstRunClickHint(alreadyShown: false, interactiveDesktopPresent: true));
        Assert.False(MagicTrayContext.ShouldShowFirstRunClickHint(alreadyShown: false, interactiveDesktopPresent: false));
        Assert.False(MagicTrayContext.ShouldShowFirstRunClickHint(alreadyShown: true, interactiveDesktopPresent: true));
        Assert.False(MagicTrayContext.ShouldShowFirstRunClickHint(alreadyShown: true, interactiveDesktopPresent: false));
    }

    [Fact]
    public void TrayCommandPopup_TabPosition_DefaultsToBottomCyclesAndExpandsLeftRail()
    {
        Assert.Equal(PopupTabPosition.Bottom, HardwareSettings.DefaultPopupTabPosition);
        Assert.Equal(PopupTabPosition.Left, TrayCommandPopup.NextTabPosition(PopupTabPosition.Bottom));
        Assert.Equal(PopupTabPosition.Top, TrayCommandPopup.NextTabPosition(PopupTabPosition.Left));
        Assert.Equal(PopupTabPosition.Bottom, TrayCommandPopup.NextTabPosition(PopupTabPosition.Top));

        var bottomSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Bottom);
        var topSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Top);
        var leftSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Left);
        Assert.Equal(bottomSize, topSize);
        Assert.True(leftSize.Width > bottomSize.Width);
        Assert.Equal(6, TrayCommandPopup.TabCount);
        Assert.Equal(4, TrayCommandPopup.HotkeysTabIndex);
        Assert.Equal(5, TrayCommandPopup.ToolsTabIndex);
    }

    [Fact]
    public void TrayCommandPopup_FormatActiveProfileStatus_ShowsStandardWhenNoneActiveAndNamedSlotWhenActive()
    {
        var hw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        var profiles = SystemProfileService.CreateHardwareDefaults(hw);

        string noneActive = TrayCommandPopup.FormatActiveProfileStatus(-1, profiles);
        Assert.Contains(L.T("Стандарт", "Standard", "标准"), noneActive);

        string slotActive = TrayCommandPopup.FormatActiveProfileStatus(2, profiles);
        Assert.Contains("3.", slotActive);
        Assert.Contains(profiles[2].Name, slotActive);
    }

    [Fact]
    public void TrayCommandPopup_ComputeTrackBarStepFromX_MapsStartMiddleAndMaxAccurately()
    {
        Assert.Equal(0, TrayCommandPopup.ComputeTrackBarStepFromX(12, 224, 0, 10, thumbMarginPx: 12));
        Assert.Equal(10, TrayCommandPopup.ComputeTrackBarStepFromX(212, 224, 0, 10, thumbMarginPx: 12));
        Assert.Equal(5, TrayCommandPopup.ComputeTrackBarStepFromX(112, 224, 0, 10, thumbMarginPx: 12));
        Assert.Equal(0, TrayCommandPopup.ComputeTrackBarStepFromX(-40, 224, 0, 10, thumbMarginPx: 12));
        Assert.Equal(10, TrayCommandPopup.ComputeTrackBarStepFromX(500, 224, 0, 10, thumbMarginPx: 12));
    }

    [Fact]
    public void ClipboardHistoryService_PickFirstAvailableHotkey_FallsBackWhenDefaultOccupied()
    {
        var primary = ClipboardHistoryService.PickFirstAvailableHotkey(
            ClipboardHistoryService.DefaultFallbackCombos,
            (_, _) => true);
        Assert.NotNull(primary);
        Assert.Equal((0x0003u, (uint)System.Windows.Forms.Keys.V, false), primary!.Value);

        var fallback = ClipboardHistoryService.PickFirstAvailableHotkey(
            ClipboardHistoryService.DefaultFallbackCombos,
            (mods, key) => !(mods == 0x0003u && key == (uint)System.Windows.Forms.Keys.V));
        Assert.NotNull(fallback);
        Assert.Equal((0x0007u, (uint)System.Windows.Forms.Keys.V, true), fallback!.Value);

        var none = ClipboardHistoryService.PickFirstAvailableHotkey(
            ClipboardHistoryService.DefaultFallbackCombos,
            (_, _) => false);
        Assert.Null(none);
    }

    [Fact]
    public void SmartBacklightAndSchedule_KeepBacklightOffWhenLidIsClosed()
    {
        Assert.False(SmartBacklightService.ShouldAllowAutoWake(
            isLidClosed: true, manualOffPaused: false, turnedOffByLock: false, lowBattery: false, tooBright: false));
        Assert.True(SmartBacklightService.ShouldAllowAutoWake(
            isLidClosed: false, manualOffPaused: false, turnedOffByLock: false, lowBattery: false, tooBright: false));
        Assert.False(SmartBacklightService.ShouldAllowAutoWake(
            isLidClosed: false, manualOffPaused: true, turnedOffByLock: false, lowBattery: false, tooBright: false));

        Assert.Equal(KeyboardBacklightLevel.Off,
            BacklightScheduleService.ResolveEffectiveLevel(KeyboardBacklightLevel.High, isLidClosed: true));
        Assert.Equal(KeyboardBacklightLevel.High,
            BacklightScheduleService.ResolveEffectiveLevel(KeyboardBacklightLevel.High, isLidClosed: false));
    }

    [Fact]
    public void ToastPopup_ResolveColors_ProvidesHighContrastInDarkAndLightThemes()
    {
        static double RelLum(System.Drawing.Color c)
        {
            static double Lin(double v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * Lin(c.R / 255.0) + 0.7152 * Lin(c.G / 255.0) + 0.0722 * Lin(c.B / 255.0);
        }

        static double Contrast(System.Drawing.Color fg, System.Drawing.Color bg)
        {
            double l1 = RelLum(fg);
            double l2 = RelLum(bg);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }

        var dark = ToastPopup.ResolveColors(ThemePalette.DarkPaletteForTests);
        Assert.NotEqual(System.Drawing.SystemColors.Control, dark.Back);
        Assert.True(RelLum(dark.Back) < 0.15);
        Assert.True(Contrast(dark.Title, dark.Back) >= 7.0);
        Assert.True(Contrast(dark.Body, dark.Back) >= 7.0);

        var light = ToastPopup.ResolveColors(ThemePalette.LightPaletteForTests);
        Assert.NotEqual(System.Drawing.SystemColors.Control, light.Back);
        Assert.True(RelLum(light.Back) > 0.85);
        Assert.True(Contrast(light.Title, light.Back) >= 7.0);
        Assert.True(Contrast(light.Body, light.Back) >= 7.0);
    }

    [Fact]
    public void StartupManager_MatchesNotifyIconPath_SupportsLiteralAndKnownFolderGuidPaths()
    {
        Assert.True(StartupManager.MatchesNotifyIconPath(
            @"C:\Tools\MagicTray\MagicTray.exe",
            @"c:\tools\magictray\magictray.exe"));

        Assert.True(StartupManager.MatchesNotifyIconPath(
            @"{6D809377-6AF0-444B-8957-A3773F02200E}\MagicTray\MagicTray.exe",
            @"C:\Program Files\MagicTray\MagicTray.exe",
            programFiles: @"C:\Program Files",
            programFilesX86: @"C:\Program Files (x86)"));

        Assert.True(StartupManager.MatchesNotifyIconPath(
            @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\MagicTray\MagicTray.exe",
            @"C:\Program Files (x86)\MagicTray\MagicTray.exe",
            programFiles: @"C:\Program Files",
            programFilesX86: @"C:\Program Files (x86)"));

        Assert.False(StartupManager.MatchesNotifyIconPath(
            @"C:\Other\App.exe",
            @"C:\Tools\MagicTray\MagicTray.exe"));
    }

    [Fact]
    public void MagicTrayContext_GetSectionsForPlacement_RoutesExtraSectionsToMoreSettings()
    {
        var layout = new Dictionary<string, TrayMenuPlacement>(StringComparer.OrdinalIgnoreCase);
        foreach (var sec in TrayMenuVisibility.Sections)
            layout[sec.Id] = sec.DefaultPlacement;

        var extra = MagicTrayContext.GetSectionsForPlacement(TrayMenuPlacement.Extra, layout);
        Assert.NotEmpty(extra);
        Assert.Contains(extra, s => s.Id == "drivers");
        Assert.Contains(extra, s => s.Id == "clipboard_history");
        Assert.Contains(extra, s => s.Id == "touchpad");
        Assert.DoesNotContain(extra, s => s.Id == "fan_noise_tester");
        Assert.DoesNotContain(extra, s => s.Id == "circle_search");
        Assert.DoesNotContain(extra, s => s.Id == "live_mini_monitor");

        layout["keyboard"] = TrayMenuPlacement.Extra;
        var extraUpdated = MagicTrayContext.GetSectionsForPlacement(TrayMenuPlacement.Extra, layout);
        Assert.Contains(extraUpdated, s => s.Id == "keyboard");
        Assert.DoesNotContain(
            MagicTrayContext.GetSectionsForPlacement(TrayMenuPlacement.Main, layout),
            s => s.Id == "keyboard");
    }
}
