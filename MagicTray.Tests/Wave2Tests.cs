using Xunit;

namespace MagicTray.Tests;

public class Wave2Tests
{
    [Theory]
    [InlineData(0x28Cu, true)]
    [InlineData(0x28Du, true)]
    [InlineData(0x293u, true)]
    [InlineData(0x294u, true)]
    [InlineData(0x296u, true)]
    [InlineData(0x2A5u, true)]
    [InlineData(0x2BCu, true)]
    [InlineData(0x2BDu, true)]
    [InlineData(0x2C2u, true)]
    [InlineData(0x2E0u, true)]
    [InlineData(0x2E1u, true)]
    [InlineData(0x999u, false)]
    public void PowerModeEventService_DescribeFirmwareAlert_MapsKnownCodes(uint code, bool expectMessage)
    {
        var msg = PowerModeEventService.DescribeFirmwareAlert(code);
        Assert.Equal(expectMessage, !string.IsNullOrWhiteSpace(msg));
    }

    [Fact]
    public void TrayMenuVisibility_ParseAndSerializeHiddenSet_RoundTripsCaseInsensitive()
    {
        var parsed = TrayMenuVisibility.ParseHiddenSet(" drivers , touchpad,DRIVERS , ");
        Assert.Equal(2, parsed.Count);
        Assert.Contains("drivers", parsed);
        Assert.Contains("touchpad", parsed);

        var serialized = TrayMenuVisibility.SerializeHiddenSet(["touchpad", "drivers", "Touchpad", ""]);
        Assert.Equal("drivers,touchpad", serialized);
        Assert.Empty(TrayMenuVisibility.ParseHiddenSet(""));
    }

    [Fact]
    public void TrayMenuVisibility_Layout_SupportsThreeWayPlacementAndLegacyMigration()
    {
        // По умолчанию редкие инструменты скрыты, а базовые — в основном меню.
        var defaults = TrayMenuVisibility.ParseLayout(null);
        Assert.Equal(TrayMenuPlacement.Main, defaults["charge_limit"]);
        Assert.Equal(TrayMenuPlacement.Extra, defaults["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["office_license"]);
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["reboot_bios"]);
        Assert.Equal(string.Empty, TrayMenuVisibility.SerializeLayout(defaults));

        // Перемещение функций между Основным, Доп. и Скрыто + сериализация.
        defaults["hunter_mode"] = TrayMenuPlacement.Main;
        defaults["office_license"] = TrayMenuPlacement.Extra;
        defaults["drivers"] = TrayMenuPlacement.Hidden;
        string saved = TrayMenuVisibility.SerializeLayout(defaults);
        var restored = TrayMenuVisibility.ParseLayout(saved);
        Assert.Equal(TrayMenuPlacement.Main, restored["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Extra, restored["office_license"]);
        Assert.Equal(TrayMenuPlacement.Hidden, restored["drivers"]);

        // Миграция из старого списка скрытых разделов.
        var migrated = TrayMenuVisibility.ParseLayout(null, "touchpad,drivers");
        Assert.Equal(TrayMenuPlacement.Hidden, migrated["touchpad"]);
        Assert.Equal(TrayMenuPlacement.Hidden, migrated["drivers"]);
        Assert.Equal(TrayMenuPlacement.Main, migrated["charge_limit"]);
    }

    [Fact]
    public void CustomHotkeyManager_Actions_HaveUniqueNonEmptyIdsAndLabels()
    {
        Assert.True(CustomHotkeyManager.Actions.Length >= 55);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var act in CustomHotkeyManager.Actions)
        {
            Assert.False(string.IsNullOrWhiteSpace(act.Id));
            Assert.False(string.IsNullOrWhiteSpace(act.Label));
            Assert.True(ids.Add(act.Id), $"Duplicate action id: {act.Id}");
        }

        string[] requiredNewActions =
        [
            "bios_mode_cycle", "gpu_oc_gaming", "gpu_oc_reset", "kb_als_toggle",
            "touchpad_haptics_cycle", "refresh_rate_cycle", "printscreen_mode_toggle",
            "theme_toggle", "profiles_dialog", "keyboard_hub_dialog",
            "display_hub_dialog", "pc_manager_compat_dialog", "open_nvidia_panel"
        ];
        foreach (string req in requiredNewActions)
            Assert.Contains(req, ids);
    }

    [Fact]
    public void DriverManagerForm_PrioritySortAndDescriptions_OrderMostImportantFirst()
    {
        // BIOS -> Графика (iGPU) -> NVIDIA -> Чипсет -> DPTF -> Wi-Fi -> Аудио -> Камера -> NPU -> Watchdog -> NFC
        int[] expectedOrder = [23, 3, 301, 1, 6, 15, 14, 76, 74, 12, 52];
        for (int i = 1; i < expectedOrder.Length; i++)
        {
            Assert.True(
                DriverManagerForm.GetPriorityRank(expectedOrder[i - 1]) < DriverManagerForm.GetPriorityRank(expectedOrder[i]),
                $"Expected component {expectedOrder[i - 1]} to sort before {expectedOrder[i]}");
        }

        // У каждого известного компонента есть краткое человекопонятное описание.
        int[] allKnownIds = [23, 3, 301, 1, 6, 2, 15, 16, 14, 65, 4, 41, 76, 18, 74, 78, 55, 73, 12, 56, 52];
        foreach (int id in allKnownIds)
        {
            string purpose = DriverManagerForm.GetComponentPurpose(id);
            Assert.False(string.IsNullOrWhiteSpace(purpose));
            Assert.True(purpose.Length >= 15);
        }
    }

    [Fact]
    public void FanNoiseDiagnostics_FlagsHighMinProcessorStateAndDisabledPcieAspm()
    {
        var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true,
            BatteryPercent: 90,
            BatteryWatts: 0,
            TotalCpuPercent: 2.0,
            TopCpuProcesses: [],
            ActivePowerSchemeGuid: new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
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
            Fan1Rpm: 0,
            Fan2Rpm: 0,
            CpuTempC: 44,
            BoardTempC: 35,
            AcpiTempC: null,
            CapturedAt: DateTime.UtcNow,
            MinProcessorStatePercent: 80,
            PcieAspmMode: 0);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
        Assert.Contains(findings, f => f.SuggestedActionId == "fix_min_cpu_state" && f.Severity == FanFindingSeverity.Critical);
        Assert.Contains(findings, f => f.SuggestedActionId == "fix_pcie_aspm" && f.Severity == FanFindingSeverity.Warning);

        var fixes = FanNoiseDiagnosticsService.BuildFixOptions(snap, findings);
        Assert.Contains(fixes, o => o.Id == "fix_min_cpu_state" && !o.RequiresAdmin && o.DefaultChecked);
        Assert.Contains(fixes, o => o.Id == "fix_pcie_aspm" && !o.RequiresAdmin && o.DefaultChecked);
    }

    [Fact]
    public void FanNoiseDiagnostics_CleanIdleRecommendsDustCleaningAndThermalInterface()
    {
        var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
            OnAc: true,
            BatteryPercent: 95,
            BatteryWatts: 0,
            TotalCpuPercent: 1.5,
            TopCpuProcesses: [],
            ActivePowerSchemeGuid: new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
            ActivePowerSchemeName: "Balanced",
            IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Efficient,
            HasDiscreteNvidiaGpu: false,
            DgpuEnabled: false,
            DgpuSleeping: true,
            ActiveDgpuProcesses: [],
            HasHonorWmi: true,
            BiosModeLabel: "Smart",
            IsHighPowerBiosMode: false,
            ChargeTurboActive: false,
            Fan1Rpm: null,
            Fan2Rpm: null,
            CpuTempC: null,
            BoardTempC: null,
            AcpiTempC: null,
            CapturedAt: DateTime.UtcNow,
            MinProcessorStatePercent: 5,
            PcieAspmMode: 2,
            SensorsNeedAdmin: true);

        var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
        var ok = Assert.Single(findings);
        Assert.Equal(FanFindingSeverity.Ok, ok.Severity);
        Assert.Contains(L.T("пыл", "dust", "灰尘"), ok.Details, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(L.T("термоинтерфейс", "thermal interface", "导热界面"), ok.Details, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(L.T("администратора", "admin", "管理员"), ok.Details, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DriverUpdateService_WildcardModelDraXxMatchesHunterRtxOverUma()
    {
        var hunterMachine = new DriverUpdateService.MachineIdentity(
            DeviceName: "DRA-XX",
            CVersion: "C233",
            ProcessorName: "Intel(R) Core(TM) Ultra 7 155H",
            MemoryGb: 32,
            Identifiers: ["DRA-XX", "HONOR MagicBook", "C233", "DRA-XX-PCB"],
            HasDiscreteGpu: true);

        var hunterProd = new DriverUpdateService.SupportProduct("OFFE00341625", "荣耀MagicBook Pro 16 HUNTER版 2024 Ultra7 独显32G+1T (DRA-72) DarwinA-7216");
        var uma24Prod = new DriverUpdateService.SupportProduct("OFFE00363771", "HONOR MagicBook Pro 16 2024 16 inch MTL Ultra7 UMA 24GB SSD 1TB (DRA-74) DarwinA-7411");
        var uma16Prod = new DriverUpdateService.SupportProduct("OFFE00337489", "荣耀MagicBook Pro 16 2024 Ultra5 集显 16G+1T (DRA-56) DarwinA-5611");

        int sHunter = DriverUpdateService.ScoreProduct(hunterProd, hunterMachine);
        int sUma24 = DriverUpdateService.ScoreProduct(uma24Prod, hunterMachine);
        int sUma16 = DriverUpdateService.ScoreProduct(uma16Prod, hunterMachine);

        Assert.True(sHunter >= 140, $"Expected Hunter RTX product score >= 140, got {sHunter}");
        Assert.True(sUma24 < 100, $"Expected UMA 24GB score < 100 for RTX machine, got {sUma24}");
        Assert.True(sUma16 < 100, $"Expected Ultra5 UMA 16GB score < 100 for RTX machine, got {sUma16}");

        var umaMachine = new DriverUpdateService.MachineIdentity(
            DeviceName: "DRA-XX",
            CVersion: "C233",
            ProcessorName: "Intel(R) Core(TM) Ultra 7 155H",
            MemoryGb: 24,
            Identifiers: ["DRA-XX", "HONOR MagicBook", "C233"],
            HasDiscreteGpu: false);

        Assert.True(DriverUpdateService.ScoreProduct(uma24Prod, umaMachine) >= 140);
        Assert.True(DriverUpdateService.ScoreProduct(hunterProd, umaMachine) < 100);
    }

    [Fact]
    public void DriverUpdateService_MapsNvGraphicsSeparatelyAndIvpuToNpu()
    {
        Assert.Equal(301, DriverUpdateService.SupportComponentId("NvGraphics 32.0.15.6590_Firmware", "633", "Графическая плата"));
        Assert.Equal(3, DriverUpdateService.SupportComponentId("IntelGraphics 32.0.101.6078(BOE)_Firmware", "633", "Графическая плата"));
        Assert.Equal(74, DriverUpdateService.SupportComponentId("iVPU 32.0.100.3104_Firmware", "6314", "Прочие"));
    }

    [Fact]
    public void DriverUpdateService_VersionNormalizationAndComparison()
    {
        Assert.Equal("1.15", DriverUpdateService.NormalizeSupportVersion("DarwinA-5411-BIOS 1.15(Service)"));
        Assert.Equal("32.0.101.6078", DriverUpdateService.NormalizeSupportVersion("DarwinA-5411-IntelGraphics 32.0.101.6078(BOE)"));
        Assert.True(DriverUpdateService.IsNewerVersion("1.15", "1.13"));
        Assert.False(DriverUpdateService.IsNewerVersion("1.13", "1.13"));
        Assert.False(DriverUpdateService.IsNewerVersion("20240402", "10.1.2.3"));
        Assert.False(DriverUpdateService.IsNewerVersion("32.0.15.6590", "0"));
    }

    [Fact]
    public void LidPowerOnController_EncodesSploAndParsesGploCorrectly()
    {
        // Group 0x06, Cmd 0x1D (SPLO), Arg16: 1=ON / 0=OFF
        Assert.Equal(0x00011D06UL, LidPowerOnController.BuildSetCommand(true));
        Assert.Equal(0x00001D06UL, LidPowerOnController.BuildSetCommand(false));

        // Group 0x06, Cmd 0x1E (GPLO): output[0]=status(0), output[1]=LPST(1/0)
        Assert.True(LidPowerOnController.ParseGetOutput([0x00, 0x01]));
        Assert.False(LidPowerOnController.ParseGetOutput([0x00, 0x00]));
        Assert.Null(LidPowerOnController.ParseGetOutput([0x01, 0x01]));
        Assert.Null(LidPowerOnController.ParseGetOutput([0x00, 0x02]));
        Assert.Null(LidPowerOnController.ParseGetOutput(null));
    }

    [Fact]
    public void GpuController_ResolveNvidiaControlPanelLaunchTarget_PrefersClassicThenUwp()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "MagicTray_NvPanelTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var packagesDir = Path.Combine(tempRoot, "Packages");
            var uwpFolder = Path.Combine(packagesDir, "NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj");
            Directory.CreateDirectory(uwpFolder);

            var classicExe = Path.Combine(tempRoot, "nvcplui.exe");
            File.WriteAllText(classicExe, string.Empty);

            var classicResult = GpuController.ResolveNvidiaControlPanelLaunchTarget(classicExe, packagesDir);
            Assert.NotNull(classicResult);
            Assert.False(classicResult.Value.IsUwp);
            Assert.Equal(classicExe, classicResult.Value.FileName);

            File.Delete(classicExe);

            var uwpResult = GpuController.ResolveNvidiaControlPanelLaunchTarget(classicExe, packagesDir);
            Assert.NotNull(uwpResult);
            Assert.True(uwpResult.Value.IsUwp);
            Assert.Equal("explorer.exe", uwpResult.Value.FileName);
            Assert.Equal(
                @"shell:AppsFolder\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel",
                uwpResult.Value.Arguments);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
