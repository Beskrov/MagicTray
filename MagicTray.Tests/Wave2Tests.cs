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
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["hunter_mode"]);
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["office_license"]);
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["power_actions"]);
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
    public void DriverManagerForm_OptionalDrivers_ExcludedFromTopCountAndUpdateAll()
    {
        Assert.True(DriverManagerForm.IsOptionalComponent(38)); // OSD
        Assert.True(DriverManagerForm.IsOptionalComponent(78)); // Windows Studio Effects
        Assert.True(DriverManagerForm.IsOptionalComponent(56)); // Intel TXT
        Assert.False(DriverManagerForm.IsOptionalComponent(23)); // BIOS
        Assert.False(DriverManagerForm.IsOptionalComponent(3));  // Graphics
        Assert.False(DriverManagerForm.IsOptionalComponent(76)); // Camera

        var bios = new DriverComponent(23, "BIOS", "BIOS", "1.13", "DRA-XX");
        var wifi = new DriverComponent(15, "WiFi", "Wi-Fi", "23.70.0.6", string.Empty);
        var osd = new DriverComponent(38, "OSD", "HONOR OSD", "11.0.4.49", "APP");
        var mep = new DriverComponent(78, "MEP", "Windows Studio Effects", "1.0.41.0", string.Empty);
        DriverComponent[] components = [bios, wifi, osd, mep];

        DriverUpdate[] onlyOptionalUpdates =
        [
            new(osd, "11.0.4.69", "1", "https://example.invalid/osd.zip", 1024, null, "2026-04-23", true),
            new(mep, "3.0.6.0", "2", "https://example.invalid/mep.zip", 1024, null, "2026-05-26", true)
        ];

        var (req0, opt2) = DriverManagerForm.CountAvailableUpdates(components, onlyOptionalUpdates);
        Assert.Equal(0, req0);
        Assert.Equal(2, opt2);
        Assert.Empty(DriverManagerForm.FilterRequiredPendingUpdates(components, onlyOptionalUpdates));

        DriverUpdate[] mixedUpdates =
        [
            new(wifi, "23.90.0.1", "3", "https://example.invalid/wifi.zip", 1024, null, "2026-05-01", true),
            .. onlyOptionalUpdates
        ];

        var (req1, optAlso2) = DriverManagerForm.CountAvailableUpdates(components, mixedUpdates);
        Assert.Equal(1, req1);
        Assert.Equal(2, optAlso2);
        var batch = DriverManagerForm.FilterRequiredPendingUpdates(components, mixedUpdates);
        var single = Assert.Single(batch);
        Assert.Equal(15, single.Component.Id);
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
        Assert.Equal("open_cooling_check", ok.SuggestedActionId);
        Assert.Contains(L.T("охлаждени", "cooling", "散热"), ok.Details, StringComparison.OrdinalIgnoreCase);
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

    [Fact]
    public void ApplicationUpdateService_ReplaceBinaryCore_ReplacesSafelyAndRejectsUnsafePaths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MagicTray_UpdateTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var targetExe = Path.Combine(tempDir, "MagicTray.exe");
            var newExe = Path.Combine(tempDir, "MagicTray_new.exe");
            var backupExe = Path.Combine(tempDir, "MagicTray.exe.old");
            var nonExe = Path.Combine(tempDir, "payload.txt");

            File.WriteAllText(targetExe, "old-binary");
            File.WriteAllText(newExe, "new-binary");
            File.WriteAllText(nonExe, "not-exe");
            string newExeSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(newExe)));
            string wrongSha256 = new string('0', 64);

            Assert.False(ApplicationUpdateService.ReplaceBinaryCore("", targetExe, backupExe, newExeSha256));
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(nonExe, targetExe, backupExe, newExeSha256));
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(@"C:\Windows\System32\notepad.exe", targetExe, backupExe, newExeSha256));
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(Path.Combine(tempDir, "missing.exe"), targetExe, backupExe, newExeSha256));
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(newExe, targetExe, backupExe, null));
            Assert.False(ApplicationUpdateService.ReplaceBinaryCore(newExe, targetExe, backupExe, wrongSha256));

            Assert.True(ApplicationUpdateService.ReplaceBinaryCore(newExe, targetExe, backupExe, newExeSha256));
            Assert.Equal("new-binary", File.ReadAllText(targetExe));
            Assert.Equal("old-binary", File.ReadAllText(backupExe));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ApplicationUpdateService_SourceCode_ContainsNoPowerShellOrEncodedCommand()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? updaterPath = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Services", "ApplicationUpdateService.cs");
            if (File.Exists(candidate) && File.Exists(Path.Combine(dir.FullName, "MagicTray.csproj")))
            {
                updaterPath = candidate;
                break;
            }
            dir = dir.Parent;
        }

        if (updaterPath is null)
            return;

        string source = File.ReadAllText(updaterPath);
        Assert.DoesNotContain("powershell.exe", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-EncodedCommand", source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChargeTurboController_BuildSetCommandAndParseReadOutput_Match0x3306And0x3406()
    {
        Assert.Equal(0x00003406UL, ChargeTurboController.ReadChargeSpeedCommand);
        Assert.Equal(0x00003306UL, ChargeTurboController.SetChargeSpeedCommand);
        Assert.Equal(0x00013306UL, ChargeTurboController.BuildSetCommand(ChargeTurboController.SetChargeSpeedCommand, 1));
        Assert.Equal(0x00003306UL, ChargeTurboController.BuildSetCommand(ChargeTurboController.SetChargeSpeedCommand, 0));

        Assert.True(ChargeTurboController.ParseReadOutput([0x00, 0x01]));
        Assert.False(ChargeTurboController.ParseReadOutput([0x00, 0x00]));
        Assert.False(ChargeTurboController.ParseReadOutput([0x00, 0x02]));
        Assert.Null(ChargeTurboController.ParseReadOutput([0x01, 0x01]));
        Assert.Null(ChargeTurboController.ParseReadOutput(null));
    }

    [Fact]
    public void ChargeTurboController_ProbeAndRead_DetectsAndCachesProtocolWithoutRepeatedCalls()
    {
        // 1. Primary protocol (0x3406) succeeds -> returns ProtocolChargeSpeed06, only 0x3406 called.
        var calls1 = new List<ulong>();
        int? proto1 = ChargeTurboController.ProbeAndRead(
            null,
            cmd =>
            {
                calls1.Add(cmd);
                return [0x00, 0x01];
            },
            out var state1);
        Assert.Equal(ChargeTurboController.ProtocolChargeSpeed06, proto1);
        Assert.True(state1);
        Assert.Equal([ChargeTurboController.ReadChargeSpeedCommand], calls1);

        // 2. 0x3406 rejected by BIOS -> returns ProtocolUnsupported immediately, NEVER calls 0x1303/0x1203.
        var calls2 = new List<ulong>();
        int? proto2 = ChargeTurboController.ProbeAndRead(
            null,
            cmd =>
            {
                calls2.Add(cmd);
                throw new HonorWmiCommandException(1, "rejected");
            },
            out var state2);
        Assert.Equal(ChargeTurboController.ProtocolUnsupported, proto2);
        Assert.Null(state2);
        Assert.Equal([ChargeTurboController.ReadChargeSpeedCommand], calls2);

        // 3. Stale legacy cached protocol (2 from v1.0.1-v1.0.4) -> re-probes ONLY 0x3406 and migrates to ProtocolUnsupported when rejected.
        var calls3 = new List<ulong>();
        int? proto3 = ChargeTurboController.ProbeAndRead(
            2,
            cmd =>
            {
                calls3.Add(cmd);
                throw new HonorWmiCommandException(1, "rejected");
            },
            out var state3);
        Assert.Equal(ChargeTurboController.ProtocolUnsupported, proto3);
        Assert.Null(state3);
        Assert.Equal([ChargeTurboController.ReadChargeSpeedCommand], calls3);

        // 4. Cached ProtocolUnsupported -> invokes nothing, returns ProtocolUnsupported, state null.
        var calls4 = new List<ulong>();
        int? proto4 = ChargeTurboController.ProbeAndRead(
            ChargeTurboController.ProtocolUnsupported,
            cmd =>
            {
                calls4.Add(cmd);
                return [0x00, 0x01];
            },
            out var state4);
        Assert.Equal(ChargeTurboController.ProtocolUnsupported, proto4);
        Assert.Null(state4);
        Assert.Empty(calls4);
    }

    [Fact]
    public void BatteryProtectionController_FromThresholds_SupportsExactAndPcManagerRanges()
    {
        Assert.Equal(BatteryProtectionMode.Home, BatteryProtectionController.FromThresholds(40, 70));
        Assert.Equal(BatteryProtectionMode.Office, BatteryProtectionController.FromThresholds(70, 90));
        Assert.Equal(BatteryProtectionMode.Travel, BatteryProtectionController.FromThresholds(95, 100));
        Assert.Equal(BatteryProtectionMode.Disabled, BatteryProtectionController.FromThresholds(0, 100));
        Assert.Equal(BatteryProtectionMode.Disabled, BatteryProtectionController.FromThresholds(0, 0));

        Assert.Equal(BatteryProtectionMode.Home, BatteryProtectionController.FromThresholds(60, 70));
        Assert.Equal(BatteryProtectionMode.Home, BatteryProtectionController.FromThresholds(50, 75));
        Assert.Equal(BatteryProtectionMode.Office, BatteryProtectionController.FromThresholds(80, 90));
        Assert.Equal(BatteryProtectionMode.Office, BatteryProtectionController.FromThresholds(75, 85));
        Assert.Equal(BatteryProtectionMode.Travel, BatteryProtectionController.FromThresholds(90, 100));

        Assert.Null(BatteryProtectionController.FromThresholds(null, null));
        Assert.Null(BatteryProtectionController.FromThresholds(20, 40));
    }

    [Fact]
    public void GpuController_EffectiveSessionOverrides_ReflectTemporaryProfileAndClear()
    {
        var savedTurbo = GpuController.TurboBoostMode;
        var savedIgpu = GpuController.IgpuPowerMode;
        try
        {
            GpuController.SetSessionOverridesForTest(
                GpuController.CpuTurboMode.Efficient,
                2600,
                GpuController.IntegratedGpuPowerMode.MaxBattery);

            Assert.Equal(GpuController.CpuTurboMode.Efficient, GpuController.CurrentEffectiveTurboBoostMode);
            Assert.Equal(2600, GpuController.CurrentEffectiveCpuMaxFreqMhz);
            Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxBattery, GpuController.CurrentEffectiveIgpuPowerMode);

            GpuController.SetSessionOverridesForTest(null, null, null);
            Assert.Equal(savedTurbo, GpuController.CurrentEffectiveTurboBoostMode);
            Assert.Null(GpuController.CurrentEffectiveCpuMaxFreqMhz);
            Assert.Equal(savedIgpu, GpuController.CurrentEffectiveIgpuPowerMode);
        }
        finally
        {
            GpuController.SetSessionOverridesForTest(null, null, null);
        }
    }

    [Fact]
    public void CameraMuteController_ParseWindowsPrivacyDenied_HandlesDenyAllowAndNull()
    {
        Assert.True(CameraMuteController.ParseWindowsPrivacyDenied("Deny"));
        Assert.True(CameraMuteController.ParseWindowsPrivacyDenied("deny"));
        Assert.False(CameraMuteController.ParseWindowsPrivacyDenied("Allow"));
        Assert.False(CameraMuteController.ParseWindowsPrivacyDenied(string.Empty));
        Assert.False(CameraMuteController.ParseWindowsPrivacyDenied(null));
    }

    [Fact]
    public void DisplayColorManager_SupportsBuiltInPresets_HidesLhc90e2OnOtherNonIntelPanels()
    {
        Assert.True(ExtendedTools.DisplayColorManager.SupportsBuiltInPresets(isBuiltInPresetPanel: true, hasIntelControlLib: true));
        Assert.True(ExtendedTools.DisplayColorManager.SupportsBuiltInPresets(isBuiltInPresetPanel: true, hasIntelControlLib: false));
        Assert.True(ExtendedTools.DisplayColorManager.SupportsBuiltInPresets(isBuiltInPresetPanel: false, hasIntelControlLib: true));
        Assert.False(ExtendedTools.DisplayColorManager.SupportsBuiltInPresets(isBuiltInPresetPanel: false, hasIntelControlLib: false));
    }

    [Fact]
    public void GpuController_ShouldCommitCpuPowerPlan_SucceedsWithoutHybridClass1()
    {
        Assert.True(GpuController.ShouldCommitCpuPowerPlan(boostOk: true, freqOk: true));
        Assert.True(GpuController.ShouldCommitCpuPowerPlan(boostOk: true, freqOk: false));
        Assert.True(GpuController.ShouldCommitCpuPowerPlan(boostOk: false, freqOk: true));
        Assert.False(GpuController.ShouldCommitCpuPowerPlan(boostOk: false, freqOk: false));
    }

    [Fact]
    public void ApplicationUpdateWatcher_Publish_UpdatesAvailableAndRaisesChanged()
    {
        var previous = ApplicationUpdateWatcher.Available;
        int changedCount = 0;
        void OnChanged() => changedCount++;

        ApplicationUpdateWatcher.Changed += OnChanged;
        try
        {
            ApplicationUpdateWatcher.Publish(null);
            int baseline = changedCount;

            var update = new ApplicationUpdate(
                new Version(9, 9, 9),
                new Uri("https://github.com/Beskrov/MagicTray/releases/download/v9.9.9/MagicTray.exe"),
                new Uri("https://github.com/Beskrov/MagicTray/releases/tag/v9.9.9"),
                123456,
                null);

            ApplicationUpdateWatcher.Publish(update);
            Assert.NotNull(ApplicationUpdateWatcher.Available);
            Assert.Equal(new Version(9, 9, 9), ApplicationUpdateWatcher.Available!.Version);
            Assert.Equal(baseline + 1, changedCount);

            // Publishing the exact same version again must not raise Changed redundantly.
            ApplicationUpdateWatcher.Publish(update);
            Assert.Equal(baseline + 1, changedCount);
        }
        finally
        {
            ApplicationUpdateWatcher.Publish(previous);
            ApplicationUpdateWatcher.Changed -= OnChanged;
        }
    }

    [Fact]
    public void DisplayShadowBoostController_BuildRamp_IsMonotonicLiftsShadowsAndPreservesWhite()
    {
        ushort[] off = DisplayShadowBoostController.BuildRamp(ShadowBoostLevel.Off);
        ushort[] soft = DisplayShadowBoostController.BuildRamp(ShadowBoostLevel.Soft);
        ushort[] strong = DisplayShadowBoostController.BuildRamp(ShadowBoostLevel.Strong);

        Assert.Equal(768, off.Length);
        Assert.Equal(768, soft.Length);
        Assert.Equal(768, strong.Length);

        for (int ch = 0; ch < 3; ch++)
        {
            int offset = ch * 256;
            Assert.Equal((ushort)0, off[offset]);
            Assert.Equal((ushort)65535, off[offset + 255]);
            Assert.Equal((ushort)65535, soft[offset + 255]);
            Assert.Equal((ushort)65535, strong[offset + 255]);

            for (int i = 1; i < 256; i++)
            {
                Assert.True(soft[offset + i] >= soft[offset + i - 1]);
                Assert.True(strong[offset + i] >= strong[offset + i - 1]);
            }

            // Index 13 (~5% gray): Strong > Soft > Identity
            Assert.True(soft[offset + 13] > off[offset + 13]);
            Assert.True(strong[offset + 13] > soft[offset + 13]);
        }
    }

    [Fact]
    public void PcManagerCompatService_IsStartupInputGuardActive_BlocksAccidentalEarlyKeys()
    {
        Assert.True(PcManagerCompatService.IsStartupInputGuardActive(true, 10_000, 10_500));
        Assert.True(PcManagerCompatService.IsStartupInputGuardActive(true, 10_000, 11_999));
        Assert.False(PcManagerCompatService.IsStartupInputGuardActive(true, 10_000, 12_000));
        Assert.False(PcManagerCompatService.IsStartupInputGuardActive(false, 10_000, 10_500));
        Assert.False(PcManagerCompatService.IsStartupInputGuardActive(true, 0, 500));
    }

    [Fact]
    public void DriverUpdateService_AmdCatalogAndVisibility_HidesIntelSlotsEmptyPlaceholdersAndPcManager()
    {
        var amdCatalog = DriverUpdateService.AddMissingCatalogComponents([], CpuVendor.Amd);
        int[] intelOnlyIds = [2, 4, 6, 55, 56, 65, 73];
        foreach (int id in intelOnlyIds)
            Assert.DoesNotContain(amdCatalog, c => c.Id == id);

        var npuSlot = Assert.Single(amdCatalog, c => c.Id == 74);
        Assert.Equal("NPU", npuSlot.DisplayName);

        var installed = new DriverComponent(1, "Chipset", "Chipset", "6.0.0.1", "");
        var emptyPlaceholder = new DriverComponent(18, "EgisFingerPrint", "Fingerprint", "0", "");
        var missingDevice = new DriverComponent(-1, "MissingDevice", "PCI Device", "0", "PCI");
        var offeredMissingSlot = new DriverComponent(52, "NFC", "NFC", "0", "");
        var pcManagerPkg = new DriverComponent(999001, "HONOR PC Manager 17.0", "HONOR PC Manager", "17.0.0.1", "");

        var updates = new List<DriverUpdate>
        {
            new(offeredMissingSlot, "1.2.3.4", "1", "https://example.invalid/nfc.zip", 100, null)
        };
        var availableVersions = new Dictionary<int, string> { [52] = "1.2.3.4" };

        var visible = DriverUpdateService.FilterVisibleComponents(
            [installed, emptyPlaceholder, missingDevice, offeredMissingSlot],
            [pcManagerPkg],
            updates,
            availableVersions);

        Assert.Contains(visible, c => c.Id == 1);
        Assert.Contains(visible, c => c.Id == -1);
        Assert.Contains(visible, c => c.Id == 52);
        Assert.DoesNotContain(visible, c => c.Id == 18);
        Assert.DoesNotContain(visible, c => c.Id == 999001);

        Assert.True(DriverUpdateService.IsPcManagerPackage("HONOR PC Manager 17.0", "Software"));
        Assert.True(DriverUpdateService.IsPcManagerPackage("PCManager_17.0.0.1", "Tools"));
        Assert.True(DriverUpdateService.IsPcManagerPackage("荣耀电脑管家", "软件"));
        Assert.True(DriverUpdateService.IsPcManagerPackage("Диспетчер ПК", "ПО"));
        Assert.False(DriverUpdateService.IsPcManagerPackage("AMD Chipset Driver", "Chipset"));
        Assert.False(DriverUpdateService.IsPcManagerPackage("Innovation Platform Framework Manager", "DPTF"));
    }

    [Fact]
    public void DriverUpdateService_ScoreProduct_RequiresHardwareCodeAndPreventsCrossModelMatch()
    {
        var draHunter = new DriverUpdateService.MachineIdentity(
            DeviceName: "DRA-XX",
            CVersion: "C233",
            ProcessorName: "Intel(R) Core(TM) Ultra 7 155H",
            MemoryGb: 32,
            Identifiers: ["DRA-XX", "HONOR MagicBook", "C233", "M1040", "DRA-XX-PCB", "DRA"],
            HasDiscreteGpu: true);
        var art14 = new DriverUpdateService.SupportProduct("OFFE00395205", "HONOR MagicBook Art 14 Intel Ultra7 32GB+1T (MRB-A) MooreB-7211T");
        var dra72 = new DriverUpdateService.SupportProduct("OFFE00341625", "荣耀MagicBook Pro 16 HUNTER版 2024 Ultra7 独显32G+1T (DRA-72) DarwinA-7216");
        var mraTypo = new DriverUpdateService.SupportProduct("OFFE00354107", "荣耀MagicBook Art 14 2024 UItra7 集显 32GB+1TB (MRA-721) MooreA-7211");

        Assert.Equal(0, DriverUpdateService.ScoreProduct(art14, draHunter));
        Assert.Equal(0, DriverUpdateService.ScoreProduct(mraTypo, draHunter));
        Assert.True(DriverUpdateService.ScoreProduct(dra72, draHunter) >= 140);

        var lhcMachine = new DriverUpdateService.MachineIdentity(
            DeviceName: "LHC-X",
            CVersion: "C233",
            ProcessorName: "Intel(R) Core(TM) Ultra 5 325",
            MemoryGb: 16,
            Identifiers: ["LHC-X", "HONOR MagicBook", "C233", "LHC-X-PCB"],
            HasDiscreteGpu: false);
        var brgLite = new DriverUpdateService.SupportProduct("OFFE00437173", "HONOR MagicBook X16 2026 16 inch Lite MTL Ultra5 UMA 16GB 512GB (BRG-X) BornG-5651TF");
        var lhc512 = new DriverUpdateService.SupportProduct("OFFE00413225", "HONOR MagicBook 16 2026 16GB SSD 512GB (LHC-X) LinhaiC-5651F");

        Assert.Equal(0, DriverUpdateService.ScoreProduct(brgLite, lhcMachine));
        Assert.True(DriverUpdateService.ScoreProduct(lhc512, lhcMachine) >= 100);

        var briAmd = new DriverUpdateService.MachineIdentity(
            DeviceName: "BRI-XX",
            CVersion: "C233",
            ProcessorName: "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics",
            MemoryGb: 16,
            Identifiers: ["BRI-XX", "HONOR MagicBook", "C233", "BRI-XX-PCB"],
            HasDiscreteGpu: false);
        var briR7 = new DriverUpdateService.SupportProduct("OFFE00354523", "HONOR MagicBook X16 Plus 2024 16 inch R7 UMA 16GB 512GB (BRI-76) BornI-7651");
        var briR5 = new DriverUpdateService.SupportProduct("OFFE00999999", "HONOR MagicBook X16 Plus 2024 16 inch R5 UMA 16GB 512GB (BRI-56)");
        var gohR5 = new DriverUpdateService.SupportProduct("OFFE00400043", "HONOR MagicBook X16 2025 AMD 16 inch R5 UMA 16GB 512GB (GOH-X) GordonH-5651L");

        Assert.True(DriverUpdateService.ScoreProduct(briR7, briAmd) > DriverUpdateService.ScoreProduct(briR5, briAmd));
        Assert.Equal(0, DriverUpdateService.ScoreProduct(gohR5, briAmd));

        var mraMachine = new DriverUpdateService.MachineIdentity(
            DeviceName: "MRA-721",
            CVersion: "C233",
            ProcessorName: "Intel(R) Core(TM) Ultra 7 155H",
            MemoryGb: 32,
            Identifiers: ["MRA-721"],
            HasDiscreteGpu: false);
        Assert.True(DriverUpdateService.ScoreProduct(mraTypo, mraMachine) >= 150);
    }

    [Fact]
    public void DriverUpdateService_ExcludesDemoBios900AndSeparatesAmdSubDriversAndVendors()
    {
        Assert.True(DriverUpdateService.IsExcludedBiosPackage("BIOS 9.00_Firmware", "9.00", "9.00", "2.03"));
        Assert.True(DriverUpdateService.IsExcludedBiosPackage("BIOS 9.00_Firmware", "9.00", "9.00", "1.09"));
        Assert.True(DriverUpdateService.IsExcludedBiosPackage("BIOS 门店演示_Firmware", "2.05", "2.05", "2.03"));
        Assert.True(DriverUpdateService.IsExcludedBiosPackage("BIOS C735 Test", "2.05", "2.05", "2.03"));
        Assert.False(DriverUpdateService.IsExcludedBiosPackage("BIOS 2.04(Service)_ Firmware", "2.04(Service)", "2.04", "2.03"));
        Assert.False(DriverUpdateService.IsExcludedBiosPackage("BIOS 9.01_Firmware", "9.01", "9.01", "9.00"));

        Assert.Equal(74, DriverUpdateService.SupportComponentId("AMDMEP 10.106.8.80_Firmware", "631", "Chipset"));
        Assert.Equal(312, DriverUpdateService.SupportComponentId("AMDPPM 8.0.0.26_FirmwareADRG", "631", "Chipset"));
        Assert.Equal(311, DriverUpdateService.SupportComponentId("AMDPMF 23.5.9.0_FirmwareADRK", "631", "Chipset"));
        Assert.Equal(310, DriverUpdateService.SupportComponentId("AMDPSP 5.25.0.0_FirmwareADRE", "631", "Chipset"));
        Assert.Equal(313, DriverUpdateService.SupportComponentId("AMDI2C 1.2.0.124_FirmwareADRF", "631", "Chipset"));
        Assert.Equal(314, DriverUpdateService.SupportComponentId("AMDPEP 1.0.41.0_FirmwareADRJ", "631", "Chipset"));
        Assert.Equal(315, DriverUpdateService.SupportComponentId("AMDGPIO 2.2.0.130_Firmware", "631", "Chipset"));
        Assert.Equal(316, DriverUpdateService.SupportComponentId("AMDSFH 1.0.0.340_Firmware", "631", "Chipset"));
        Assert.Equal(317, DriverUpdateService.SupportComponentId("ACP 6.0.0.111 _Firmware", "6314", "Прочие"));
        Assert.Equal(318, DriverUpdateService.SupportComponentId("Retime 1.0.8.1_FirmwareADRR", "6314", "Прочие"));
        Assert.Equal(1, DriverUpdateService.SupportComponentId("AMDSMbus 2.0.0.14_FirmwareADRD", "631", "Chipset"));
        Assert.Equal(78, DriverUpdateService.SupportComponentId("MSFTMEP 1.0.14.0_FirmwareADRW", "6314", "Прочие"));
        Assert.Equal(78, DriverUpdateService.SupportComponentId("MEP 3.0.6.0 _ Firmware", "6314", "Прочие"));
        Assert.Equal(2, DriverUpdateService.SupportComponentId("CSME 2546.8.9.0_Firmware", "6314", "Прочие"));
        Assert.Equal(2, DriverUpdateService.SupportComponentId("Intel ME 2407.6.1.0_Firmware", "6314", "Прочие"));

        var intelWifi = new DriverComponent(15, "WiFi", "Wi-Fi", "24.80.0.2", "", "Intel(R) Wi-Fi 6 AX201 160MHz", null, "Intel", @"PCI\VEN_8086&DEV_7E40");
        var qualcommBt = new DriverComponent(16, "BT", "Bluetooth", "2.0.0.1051", "", "Qualcomm Bluetooth", null, "Qualcomm", @"USB\VID_0CF3&PID_E300");

        Assert.False(DriverUpdateService.IsVendorCompatible(intelWifi, "QualcommWIFI 2.0.0.1086_Firmware"));
        Assert.True(DriverUpdateService.IsVendorCompatible(intelWifi, "WLAN 24.30.1.1_Firmware"));
        Assert.True(DriverUpdateService.IsVendorCompatible(intelWifi, "Intel WLAN 24.30.1.1_Firmware"));
        Assert.False(DriverUpdateService.IsVendorCompatible(qualcommBt, "IntelBT 24.10.2.1_Firmware"));

        Assert.Equal("24.10.4.1", DriverUpdateService.ExtractSupportVersion(".10.4.1", "WLAN 24.10.4.1_Firmware"));
        Assert.Equal("24.30.1.1", DriverUpdateService.ExtractSupportVersion("LinhaiC-5611-WLAN 24.30.1.1", "WLAN 24.30.1.1_Firmware"));
    }

    [Fact]
    public void PcManagerCompatService_DetectsBackgroundOsdOnlyWhenPcManagerInstalled()
    {
        var osdOnly = PcManagerCompatService.DetectFromProcessNames(
            ["explorer", "OSD_Daemon", "osdservice"],
            officialManagerInstalled: false);
        Assert.False(osdOnly.Detected);

        var osdWithPcManager = PcManagerCompatService.DetectFromProcessNames(
            ["explorer", "OSD_Daemon", "osdservice"],
            officialManagerInstalled: true);
        Assert.True(osdWithPcManager.Detected);
        Assert.Contains("OSD_Daemon", osdWithPcManager.MatchedProcesses);
        Assert.Contains("osdservice", osdWithPcManager.MatchedProcesses);

        var connectivity = PcManagerCompatService.DetectFromProcessNames(
            ["explorer", "HiConnectivityService"],
            officialManagerInstalled: false);
        Assert.True(connectivity.Detected);

        var client = PcManagerCompatService.DetectFromProcessNames(
            ["explorer", "PCManager.Client.exe"],
            officialManagerInstalled: false);
        Assert.True(client.Detected);

        Assert.True(PcManagerCompatService.IsPcManagerDisplayName("HONOR PC Manager"));
        Assert.True(PcManagerCompatService.IsPcManagerDisplayName("PC Manager"));
        Assert.False(PcManagerCompatService.IsPcManagerDisplayName("OSD"));
        Assert.False(PcManagerCompatService.IsPcManagerDisplayName("MagicTray"));
    }

    [Fact]
    public void TrayIconFactory_CreateUpdateMenuBadgeBitmap_ReturnsValidBitmapAndNativeMenuDisposesCleanly()
    {
        IntPtr hbmp = TrayIconFactory.CreateUpdateMenuBadgeBitmap(16);
        Assert.NotEqual(IntPtr.Zero, hbmp);

        using var menu = new NativePopupMenu();
        int id = menu.AddItem("Обновить MagicTray до v1.0.6…", null, iconBitmap: hbmp);
        Assert.True(id >= 1000);
        Assert.Equal(1, menu.ItemCount);
    }

    [Fact]
    public void GpuController_ResolveFnKeyAction_AppliesDefaultsOnlyWhenUnset()
    {
        Assert.Equal(11, GpuController.ResolveFnKeyAction("F10", null));
        Assert.Equal(10, GpuController.ResolveFnKeyAction("F11", null));
        Assert.Equal(1, GpuController.ResolveFnKeyAction("F12", null));
        Assert.Equal(0, GpuController.ResolveFnKeyAction("F9", null));

        // Явный 0 («Выкл») и сохранённые действия пользователя при обновлении сохраняются.
        Assert.Equal(0, GpuController.ResolveFnKeyAction("F10", 0));
        Assert.Equal(0, GpuController.ResolveFnKeyAction("F11", 0));
        Assert.Equal(0, GpuController.ResolveFnKeyAction("F12", 0));
        Assert.Equal(5, GpuController.ResolveFnKeyAction("F10", 5));
        Assert.Equal(3, GpuController.ResolveFnKeyAction("F11", 3));
        Assert.Equal(2, GpuController.ResolveFnKeyAction("F12", 2));
        Assert.Equal(11, GpuController.ResolveFnKeyAction("F11", 11));
    }

    [Fact]
    public void TrayIconFactory_CreateInfoMenuBadgeBitmap_ReturnsValidBitmap()
    {
        IntPtr hbmp = TrayIconFactory.CreateInfoMenuBadgeBitmap(16);
        Assert.NotEqual(IntPtr.Zero, hbmp);

        using var menu = new NativePopupMenu();
        int id = menu.AddItem("Справка и контакты...", null, iconBitmap: hbmp);
        Assert.True(id >= 1000);
        Assert.Equal(1, menu.ItemCount);
    }

    [Fact]
    public void SettingsBackupService_SanitizeDiagnosticsLine_MasksUserProfilePath()
    {
        string raw = @"2026-12-06 10:00:00.000 [ERROR] Failed reading C:\Users\Alice\AppData\Local\MagicTray\MagicTray.log";
        string sanitized = SettingsBackupService.SanitizeDiagnosticsLine(raw);
        Assert.Contains(@"C:\Users\<user>\AppData\Local\MagicTray\MagicTray.log", sanitized);
        Assert.DoesNotContain("Alice", sanitized);

        string longLine = new('A', 260);
        string truncated = SettingsBackupService.SanitizeDiagnosticsLine(longLine);
        Assert.EndsWith("...", truncated);
        Assert.Equal(203, truncated.Length);
    }

    [Fact]
    public void SettingsBackupService_BuildDiagnosticsReport_IncludesRichFieldsWithoutSerialNumber()
    {
        string report = SettingsBackupService.BuildDiagnosticsReport();
        Assert.Contains("MagicTray:", report);
        Assert.Contains("Runtime:", report);
        Assert.Contains("Model:", report);
        Assert.Contains("Hardware:", report);
        Assert.Contains("Display:", report);
        Assert.Contains("dGPU:", report);
        Assert.Contains("Power:", report);
        Assert.Contains("BatteryLimit:", report);
        Assert.Contains("Input:", report);
        Assert.Contains("Camera:", report);
        Assert.Contains("OsdInstalled=", report);
        Assert.Contains("PcManagerCompat:", report);
        Assert.Contains("RecentErrors:", report);
        Assert.DoesNotContain("SerialNumber", report, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplicationUpdateService_WebRedirectHelpers_ParseTagAndSha256Sums()
    {
        Assert.True(ApplicationUpdateService.TryExtractTagFromReleaseUrl(
            new Uri("https://github.com/Beskrov/MagicTray/releases/tag/v1.0.7"), out var tag1));
        Assert.Equal("v1.0.7", tag1);

        Assert.True(ApplicationUpdateService.TryExtractTagFromReleaseUrl(
            new Uri("/Beskrov/MagicTray/releases/tag/v1.0.8/", UriKind.Relative), out var tag2));
        Assert.Equal("v1.0.8", tag2);

        Assert.False(ApplicationUpdateService.TryExtractTagFromReleaseUrl(
            new Uri("https://github.com/Beskrov/MagicTray/releases/latest"), out _));

        const string sums =
            "5603e00bd64be12a092348b28ab541d1bf9cf24f7d4008dcfabe698d3edf8f12  MagicTray.exe\n" +
            "52929bff37a15706b69eadd8c22b66e22c65f42ec130c080d6f9803689fc4ba1  MagicTray-lite-net10.exe\n";
        Assert.Equal(
            "5603e00bd64be12a092348b28ab541d1bf9cf24f7d4008dcfabe698d3edf8f12",
            ApplicationUpdateService.TryParseSha256FromSums(sums, "MagicTray.exe"));
        Assert.Null(ApplicationUpdateService.TryParseSha256FromSums(sums, "Missing.exe"));
    }

    [Fact]
    public void DriverUpdateService_MapsOsdIshGnaAndDeduplicatesOsd()
    {
        Assert.Equal(38, DriverUpdateService.SupportComponentId("OSD 11.0.4.4 9", "638", "Горячая кнопка"));
        Assert.Equal(38, DriverUpdateService.SupportComponentId("OSD", "638", "Горячая кнопка"));
        Assert.Equal(79, DriverUpdateService.SupportComponentId("ISH", "6314", "Прочие"));
        Assert.Equal(80, DriverUpdateService.SupportComponentId("GNA", "6314", "Прочие"));
    }

    [Fact]
    public void DriverManagerForm_OsdIsOptionalExtraAndDescriptionsExist()
    {
        // HONOR OSD — опциональный компонент (ДОП.): MagicTray сам заменяет F7–F12 и угловые уведомления.
        Assert.True(DriverManagerForm.GetPriorityRank(38) > 120);

        Assert.False(string.IsNullOrWhiteSpace(DriverManagerForm.GetComponentPurpose(38)));
        Assert.False(string.IsNullOrWhiteSpace(DriverManagerForm.GetComponentPurpose(79)));
        Assert.False(string.IsNullOrWhiteSpace(DriverManagerForm.GetComponentPurpose(80)));
    }

    [Fact]
    public void DriverUpdateService_MissingOsdWarning_IsNonUrgentAndLocalized()
    {
        // Красный срочный баннер «Важно: нет HONOR OSD» больше не показывается.
        Assert.False(DriverUpdateService.ShouldWarnMissingOsd(true, false, false));
        Assert.False(DriverUpdateService.ShouldWarnMissingOsd(true, true, false));
        Assert.False(DriverUpdateService.ShouldWarnMissingOsd(true, false, true));
        Assert.False(DriverUpdateService.ShouldWarnMissingOsd(false, false, false));

        // Клавиша F9 по умолчанию не привязана жёстко к Wi-Fi (у разных моделей кнопка разная).
        Assert.Equal(0, GpuController.GetDefaultFnKeyAction("F9"));

        var prev = L.OverrideForTests;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string shortMsg = DriverUpdateService.GetMissingOsdShortWarning();
                string detailMsg = DriverUpdateService.GetMissingOsdDetailedWarning();
                Assert.False(string.IsNullOrWhiteSpace(shortMsg));
                Assert.True(detailMsg.Length > shortMsg.Length);
                if (lang != AppLanguage.Russian)
                {
                    Assert.DoesNotContain(shortMsg, ch => ch >= '\u0400' && ch <= '\u04FF');
                    Assert.DoesNotContain(detailMsg, ch => ch >= '\u0400' && ch <= '\u04FF');
                }
            }
        }
        finally
        {
            L.OverrideForTests = prev;
        }
    }

    [Fact]
    public void TextLayoutSwitchService_ConvertLayout_HandlesEnToRuRuToEnPunctuationAndMixedTokens()
    {
        Assert.Equal("привет, мир.", TextLayoutSwitchService.ConvertLayout("ghbdtn? vbh/", out var t1));
        Assert.Equal(TargetKeyboardLayout.Russian, t1);
        Assert.Equal("ghbdtn? vbh/", TextLayoutSwitchService.ConvertLayout("привет, мир.", out var t1Back));
        Assert.Equal(TargetKeyboardLayout.English, t1Back);

        Assert.Equal("hello, world!", TextLayoutSwitchService.ConvertLayout("руддщб цщкдв!", out var t2));
        Assert.Equal(TargetKeyboardLayout.English, t2);
        Assert.Equal("руддщб цщкдв!", TextLayoutSwitchService.ConvertLayout("hello, world!", out var t2Back));
        Assert.Equal(TargetKeyboardLayout.Russian, t2Back);

        Assert.Equal("google.com", TextLayoutSwitchService.ConvertLayout("пщщпдуюсщь", out _));
        Assert.Equal("user@mail.com", TextLayoutSwitchService.ConvertLayout("гыук\"ьфшдюсщь", out _));
        Assert.Equal("жёлтый эхо подъезд", TextLayoutSwitchService.ConvertLayout(";`knsq '[j gjl]tpl", out _));
        Assert.Equal("привет hello", TextLayoutSwitchService.ConvertLayout("ghbdtn руддщ", out _));
    }

    [Fact]
    public void TextLayoutSwitchService_CycleCase_FixesInvertedCapsAndCyclesCleanly()
    {
        string s1 = TextLayoutSwitchService.CycleCase("пРИВЕТ МИР");
        Assert.Equal("Привет мир", s1);
        string s2 = TextLayoutSwitchService.CycleCase(s1);
        Assert.Equal("привет мир", s2);
        string s3 = TextLayoutSwitchService.CycleCase(s2);
        Assert.Equal("ПРИВЕТ МИР", s3);
        string s4 = TextLayoutSwitchService.CycleCase(s3);
        Assert.Equal("Привет мир", s4);

        Assert.Equal("Привет. Как дела?", TextLayoutSwitchService.CycleCase("пРИВЕТ. кАК ДЕЛА?"));
        Assert.Equal("Hello world", TextLayoutSwitchService.CycleCase("hELLO wORLD"));
    }

    [Fact]
    public void TextLayoutSwitchService_HotkeyRulesAndCustomActions_AreConsistent()
    {
        Assert.True(TextLayoutSwitchService.IsStandaloneKeyAllowed(System.Windows.Forms.Keys.Pause));
        Assert.True(TextLayoutSwitchService.IsStandaloneKeyAllowed(System.Windows.Forms.Keys.F12));
        Assert.False(TextLayoutSwitchService.IsStandaloneKeyAllowed(System.Windows.Forms.Keys.A));

        Assert.False(string.IsNullOrWhiteSpace(TextLayoutSwitchService.FormatHotkeyLabel(0, 0)));
        Assert.Contains("Pause", TextLayoutSwitchService.FormatHotkeyLabel(0, (uint)System.Windows.Forms.Keys.Pause));

        var ids = CustomHotkeyManager.Actions.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("text_layout_convert", ids);
        Assert.Contains("text_case_cycle", ids);
    }

    [Fact]
    public void DriverUpdateService_MatchPnpDrivers_DetectsAmdHonorX16PlusWindows11Components()
    {
        var drivers = new[]
        {
            new DriverUpdateService.PnpDriver("Контроллер AMD SMBus", @"PCI\VEN_1022&DEV_790B&SUBSYS_204D1EE7", "2.0.0.14", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD PSP 11.0 Device", @"PCI\VEN_1022&DEV_15C7", "5.25.0.0", "Advanced Micro Devices, Inc.", "SECURITYDEVICES"),
            new DriverUpdateService.PnpDriver("AMD PMF-8040Series Device", @"ACPI\AMDI0102\0", "23.5.9.0", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD PPM Provisioning File Driver", @"ROOT\AMDI0050\0", "8.0.0.26", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("Контроллер AMD I2C", @"ACPI\AMDI0010\0", "1.2.0.124", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD MicroPEP Device", @"ACPI\AMDI0007\0", "1.0.41.0", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("Контроллер AMD GPIO", @"ACPI\AMDI0030\0", "2.2.0.130", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD Sensor Fusion Hub", @"PCI\VEN_1022&DEV_15E4", "1.0.0.340", "Advanced Micro Devices, Inc.", "HIDCLASS"),
            new DriverUpdateService.PnpDriver("AMD Audio CoProcessor", @"PCI\VEN_1022&DEV_15E2", "6.0.0.111", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD IPU Device", @"PCI\VEN_1022&DEV_1502", "10.106.8.80", "Advanced Micro Devices, Inc.", "COMPUTEACCELERATOR"),
            new DriverUpdateService.PnpDriver("USB4 Host Router Retimer", @"ACPI\AMD_RETIMER", "1.0.8.1", "Advanced Micro Devices, Inc.", "SYSTEM"),
            new DriverUpdateService.PnpDriver("AMD Radeon(TM) 780M Graphics", @"PCI\VEN_1002&DEV_1900", "31.0.22042.4001", "Advanced Micro Devices, Inc.", "DISPLAY"),
            new DriverUpdateService.PnpDriver("Senary Audio", @"ACP\VEN_14F1&DEV_204D", "3.48.13.1003", "Senary", "MEDIA"),
            new DriverUpdateService.PnpDriver("Qualcomm FastConnect 6900 Wi-Fi 6E Dual Band Simultaneous", @"PCI\VEN_17CB&DEV_1103", "2.0.0.1086", "Qualcomm Communications Inc.", "NET"),
            new DriverUpdateService.PnpDriver("Windows Studio Effects", @"SWC\MEP_CAM", "1.0.14.0", "Microsoft", "SOFTWARECOMPONENT")
        };

        var matched = DriverUpdateService.MatchPnpDrivers(drivers, CpuVendor.Amd)
            .ToDictionary(c => c.Id);

        Assert.Equal("2.0.0.14", matched[1].CurrentVersion);
        Assert.Equal("31.0.22042.4001", matched[3].CurrentVersion);
        Assert.Equal("3.48.13.1003", matched[14].CurrentVersion);
        Assert.Equal("2.0.0.1086", matched[15].CurrentVersion);
        Assert.Equal("10.106.8.80", matched[74].CurrentVersion);
        Assert.Equal("1.0.14.0", matched[78].CurrentVersion);
        Assert.Equal("5.25.0.0", matched[310].CurrentVersion);
        Assert.Equal("23.5.9.0", matched[311].CurrentVersion);
        Assert.Equal("8.0.0.26", matched[312].CurrentVersion);
        Assert.Equal("1.2.0.124", matched[313].CurrentVersion);
        Assert.Equal("1.0.41.0", matched[314].CurrentVersion);
        Assert.Equal("2.2.0.130", matched[315].CurrentVersion);
        Assert.Equal("1.0.0.340", matched[316].CurrentVersion);
        Assert.Equal("6.0.0.111", matched[317].CurrentVersion);
        Assert.Equal("1.0.8.1", matched[318].CurrentVersion);

        Assert.False(DriverManagerForm.GetPriorityRank(310) > 40);
        Assert.False(string.IsNullOrWhiteSpace(DriverManagerForm.GetComponentPurpose(310)));
        Assert.False(string.IsNullOrWhiteSpace(DriverManagerForm.GetComponentPurpose(318)));
    }

    [Fact]
    public void DriverUpdateService_AddMissingCatalogComponents_GatesIntelVsAmdComponents()
    {
        var intelCatalog = DriverUpdateService.AddMissingCatalogComponents([], CpuVendor.Intel)
            .Select(c => c.Id).ToHashSet();
        Assert.Contains(2, intelCatalog);
        Assert.Contains(55, intelCatalog);
        Assert.DoesNotContain(310, intelCatalog);
        Assert.DoesNotContain(318, intelCatalog);

        var amdCatalog = DriverUpdateService.AddMissingCatalogComponents([], CpuVendor.Amd)
            .Select(c => c.Id).ToHashSet();
        Assert.DoesNotContain(2, amdCatalog);
        Assert.DoesNotContain(55, amdCatalog);
        Assert.Contains(310, amdCatalog);
        Assert.Contains(318, amdCatalog);
    }

    [Fact]
    public void ApplicationUpdateWatcher_Start_IsIdempotent()
    {
        using var watcher = new ApplicationUpdateWatcher();
        watcher.Start();
        watcher.Start();
    }

    private sealed class StubHttpHandler(Func<int, CancellationToken, Task<System.Net.Http.HttpResponseMessage>> responder)
        : System.Net.Http.HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            System.Threading.CancellationToken cancellationToken)
        {
            int attempt = Interlocked.Increment(ref _calls);
            return responder(attempt, cancellationToken);
        }
    }

    [Fact]
    public void DriverUpdateService_BuildSuggestedSaveFileInfo_SanitizesExeExtension()
    {
        var comp = new DriverComponent(23, "BIOS", "BIOS", "1.13", "DRA-72");
        var upd = new DriverUpdate(comp, "1.15", "", "https://iknow-dl.service.hihonor.com/dl/BIOS_1.15.zip", 0, null, "2025-11-25", true, "BIOS 1.15(Service)", true);
        var (fileName, ext) = DriverUpdateService.BuildSuggestedSaveFileInfo(upd);
        Assert.Equal(".exe", ext);
        Assert.EndsWith(".exe", fileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DriverUpdateService_DownloadFileWithRetry_RecoversAfterHeaderStall()
    {
        var handler = new StubHttpHandler(async (attempt, ct) =>
        {
            if (attempt == 1)
                await Task.Delay(TimeSpan.FromSeconds(5), ct);

            var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.ByteArrayContent([1, 2, 3, 4])
            };
            resp.Content.Headers.ContentLength = 4;
            return resp;
        });
        using var client = new System.Net.Http.HttpClient(handler);
        string tmp = Path.Combine(Path.GetTempPath(), $"magict_dl_retry_{Guid.NewGuid():N}.bin");
        try
        {
            await DriverUpdateService.DownloadFileWithRetryAsync(
                client,
                new Uri("https://example.invalid/test.zip"),
                tmp,
                progress: null,
                CancellationToken.None,
                headerTimeoutOverride: TimeSpan.FromMilliseconds(120),
                readStallTimeoutOverride: TimeSpan.FromSeconds(2));

            Assert.Equal(2, handler.Calls);
            Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(tmp));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public async Task DriverUpdateService_DownloadFileWithRetry_ThrowsTimeoutWhenAllAttemptsHang()
    {
        var handler = new StubHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK);
        });
        using var client = new System.Net.Http.HttpClient(handler);
        string tmp = Path.Combine(Path.GetTempPath(), $"magict_dl_fail_{Guid.NewGuid():N}.bin");
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => DriverUpdateService.DownloadFileWithRetryAsync(
                client,
                new Uri("https://example.invalid/test.zip"),
                tmp,
                progress: null,
                CancellationToken.None,
                headerTimeoutOverride: TimeSpan.FromMilliseconds(100),
                readStallTimeoutOverride: TimeSpan.FromSeconds(2)));
            Assert.Equal(2, handler.Calls);
            Assert.False(File.Exists(tmp));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void DriverManagerForm_TryGetExistingDownloadedPath_ReturnsExistingAndPrunesDeleted()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"magict_exist_{Guid.NewGuid():N}.exe");
        File.WriteAllText(tmp, "ok");
        try
        {
            var map = new Dictionary<(int ComponentId, string Version), string>
            {
                [(23, "1.15")] = tmp
            };

            Assert.True(DriverManagerForm.TryGetExistingDownloadedPath(map, 23, "1.15", out var found));
            Assert.Equal(tmp, found);

            File.Delete(tmp);
            Assert.False(DriverManagerForm.TryGetExistingDownloadedPath(map, 23, "1.15", out _));
            Assert.False(map.ContainsKey((23, "1.15")));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void HardwareSettings_ShouldResetBiosCapabilityCache_DetectsBiosUpdateAndFirstSeed()
    {
        Assert.True(HardwareSettings.ShouldResetBiosCapabilityCache(null, "1.15"));
        Assert.True(HardwareSettings.ShouldResetBiosCapabilityCache("", "1.15"));
        Assert.True(HardwareSettings.ShouldResetBiosCapabilityCache("1.13", "1.15"));
        Assert.False(HardwareSettings.ShouldResetBiosCapabilityCache("1.15", "1.15"));
        Assert.False(HardwareSettings.ShouldResetBiosCapabilityCache(" 1.15 ", "1.15"));
        Assert.False(HardwareSettings.ShouldResetBiosCapabilityCache("1.15", null));
        Assert.False(HardwareSettings.ShouldResetBiosCapabilityCache("1.15", "   "));
    }

    [Fact]
    public void SystemProfileService_ResolveScenariosEnabled_DefaultsFalseForFreshInstall()
    {
        Assert.False(SystemProfileService.ResolveScenariosEnabled(null));
        Assert.False(SystemProfileService.ResolveScenariosEnabled(0));
        Assert.True(SystemProfileService.ResolveScenariosEnabled(1));
    }

    [Fact]
    public void TrayCommandPopup_ShouldCloseOnDeactivate_RespectsPinSuppressionGraceAndSameProcess()
    {
        Assert.True(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: false,
            suppressDepth: 0,
            nowTickMs: 5000,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: false));

        Assert.False(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: true,
            suppressDepth: 0,
            nowTickMs: 5000,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: false));

        Assert.False(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: false,
            suppressDepth: 1,
            nowTickMs: 5000,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: false));

        Assert.False(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: false,
            suppressDepth: 0,
            nowTickMs: 3999,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: false));

        Assert.True(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: false,
            suppressDepth: 0,
            nowTickMs: 4000,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: false));

        Assert.False(TrayCommandPopup.ShouldCloseOnDeactivate(
            pinned: false,
            suppressDepth: 0,
            nowTickMs: 5000,
            suppressUntilTickMs: 4000,
            isForegroundOwnedByCurrentProcess: true));
    }

    [Fact]
    public void HardwareCapabilities_Classify_DetectsHuaweiMateBookAsHuaweiVendorWithSharedWmi()
    {
        var huawei = HardwareCapabilities.Classify(new HardwareProbeInput(
            ModelName: "HUAWEI MateBook X Pro",
            BoardName: "VGHH-XX",
            Manufacturer: "HUAWEI",
            CpuName: "Intel(R) Core(TM) Ultra 9 185H",
            HasDiscreteNvidiaGpu: false,
            HasHonorWmi: true,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: true,
            MinRefreshHz: 60,
            MaxRefreshHz: 120));
        Assert.Equal(LaptopVendor.Huawei, huawei.Vendor);
        Assert.True(huawei.IsHuaweiDevice);
        Assert.False(huawei.IsHonorDevice);
        Assert.True(huawei.IsHonorOrHuaweiDevice);
        Assert.Equal("HUAWEI", huawei.VendorBrandName);
        Assert.Equal(HonorArchetype.FlagshipIntelIgpu, huawei.Archetype);

        var honor = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        Assert.Equal(LaptopVendor.Honor, honor.Vendor);
        Assert.True(honor.IsHonorDevice);
        Assert.False(honor.IsHuaweiDevice);
        Assert.Equal("HONOR", honor.VendorBrandName);

        var generic = HardwareCapabilities.Classify(new HardwareProbeInput(
            ModelName: "ROG Zephyrus G14",
            BoardName: "GA403",
            Manufacturer: "ASUSTeK COMPUTER INC.",
            CpuName: "AMD Ryzen 9 8945HS",
            HasDiscreteNvidiaGpu: true,
            HasHonorWmi: false,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: false,
            MinRefreshHz: 60,
            MaxRefreshHz: 120));
        Assert.Equal(LaptopVendor.Generic, generic.Vendor);
        Assert.Equal("Windows", generic.VendorBrandName);
        Assert.Equal(HonorArchetype.GenericWindowsLaptop, generic.Archetype);
    }

    [Fact]
    public void DriverUpdateService_ResolvePlatformCheckUrls_AndOfficialHosts_SupportHuaweiAndHonor()
    {
        var huaweiCn = DriverUpdateService.ResolvePlatformCheckUrls(LaptopVendor.Huawei, "C001", "en-US");
        Assert.StartsWith("https://update-drcn.platform.hicloud.com/", huaweiCn[0]);
        Assert.Equal(4, huaweiCn.Count);

        var huaweiRu = DriverUpdateService.ResolvePlatformCheckUrls(LaptopVendor.Huawei, "C233", "ru-RU");
        Assert.StartsWith("https://update-drru.platform.dbankcloud.ru/", huaweiRu[0]);

        var huaweiEu = DriverUpdateService.ResolvePlatformCheckUrls(LaptopVendor.Huawei, "C233", "en-US");
        Assert.StartsWith("https://update-dre.platform.hicloud.com/", huaweiEu[0]);

        var honor = DriverUpdateService.ResolvePlatformCheckUrls(LaptopVendor.Honor, "C233", "ru-RU");
        Assert.Single(honor);
        Assert.StartsWith("https://update.platform.hihonorcloud.com/", honor[0]);

        Assert.True(DriverUpdateService.IsOfficialDownloadHost("update-drru.platform.dbankcloud.ru"));
        Assert.True(DriverUpdateService.IsOfficialDownloadHost("consumer.huawei.com"));
        Assert.True(DriverUpdateService.IsOfficialDownloadHost("update-dre.platform.hicloud.com"));
        Assert.True(DriverUpdateService.IsOfficialDownloadHost("iknow-dl.service.hihonor.com"));
        Assert.False(DriverUpdateService.IsOfficialDownloadHost("evil-huawei.com.attacker.net"));

        var huaweiZip = DriverUpdateService.GetDownloadUrl("https://update-drru.platform.dbankcloud.ru/TDS/data/files/p3/s15/G123/g1/v1");
        Assert.EndsWith("/full/update.zip", huaweiZip.AbsolutePath);
    }

    [Fact]
    public void PcManagerCompatService_DetectFromProcessNames_RecognizesHuaweiPcManager14()
    {
        var huawei = PcManagerCompatService.DetectFromProcessNames(["explorer", "MateBookService", "HwSettings", "FreeTouchUI"]);
        Assert.True(huawei.Detected);
        Assert.Equal("HUAWEI PC Manager", huawei.PrimaryAppName);
        Assert.Contains("MateBookService", huawei.MatchedProcesses);

        var honor = PcManagerCompatService.DetectFromProcessNames(["HonorPCManager", "OSD_Daemon"], officialManagerInstalled: true);
        Assert.True(honor.Detected);
        Assert.Equal("HONOR PC Manager", honor.PrimaryAppName);
    }

    [Fact]
    public void UniversalPowerTools_FormatHibernateAndEnergySaver_HandlesBoundaries()
    {
        Assert.False(string.IsNullOrWhiteSpace(ExtendedTools.UniversalPowerTools.FormatHibernateMinutes(0)));
        Assert.False(string.IsNullOrWhiteSpace(ExtendedTools.UniversalPowerTools.FormatHibernateMinutes(30)));
        Assert.False(string.IsNullOrWhiteSpace(ExtendedTools.UniversalPowerTools.FormatHibernateMinutes(60)));
        Assert.False(string.IsNullOrWhiteSpace(ExtendedTools.UniversalPowerTools.FormatHibernateMinutes(120)));

        Assert.Equal(0, ExtendedTools.UniversalPowerTools.NormalizeEnergySaverPreset(-5));
        Assert.Equal(20, ExtendedTools.UniversalPowerTools.NormalizeEnergySaverPreset(20));
        Assert.Equal(100, ExtendedTools.UniversalPowerTools.NormalizeEnergySaverPreset(150));
    }

    [Fact]
    public void MagicTrayContext_BuildAutoAcRestorePlan_RemembersManualDgpuOffAndExactHz()
    {
        var manualOff = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 165,
            currentRefreshHz: 60);
        Assert.False(manualOff.ShouldEnableDgpu);
        Assert.Equal(165, manualOff.TargetRefreshHz);

        var autoOff = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: true,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 120,
            currentRefreshHz: 60);
        Assert.True(autoOff.ShouldEnableDgpu);
        Assert.Equal(120, autoOff.TargetRefreshHz);

        var alreadyOn = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: true,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: true,
            previousRefreshHz: 120,
            currentRefreshHz: 60);
        Assert.False(alreadyOn.ShouldEnableDgpu);
        Assert.Equal(120, alreadyOn.TargetRefreshHz);

        var igpuHighHz = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: true,
            hasDiscreteGpu: false,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 120,
            currentRefreshHz: 60);
        Assert.False(igpuHighHz.ShouldEnableDgpu);
        Assert.Equal(120, igpuHighHz.TargetRefreshHz);

        var unchanged = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 0,
            currentRefreshHz: 60);
        Assert.False(unchanged.ShouldEnableDgpu);
        Assert.Equal(0, unchanged.TargetRefreshHz);
        Assert.Null(unchanged.TargetIgpuMode);

        var igpuRestore = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: false,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 0,
            currentRefreshHz: 60,
            previousIgpuMode: GpuController.IntegratedGpuPowerMode.MaxPerformance,
            currentIgpuMode: GpuController.IntegratedGpuPowerMode.MaxBattery);
        Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, igpuRestore.TargetIgpuMode);

        var igpuSame = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: false,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 0,
            currentRefreshHz: 60,
            previousIgpuMode: GpuController.IntegratedGpuPowerMode.MaxBattery,
            currentIgpuMode: GpuController.IntegratedGpuPowerMode.MaxBattery);
        Assert.Null(igpuSame.TargetIgpuMode);
    }

    [Fact]
    public void GpuController_BuildAutoPowerTooltip_ReflectsHardwareAndEnabledActions()
    {
        string full = GpuController.BuildAutoPowerTooltip(
            hasDgpu: true,
            hasMultiHz: true,
            disableDgpu: true,
            lowerHz: true,
            limitTurbo: true,
            limitIgpu: true);
        Assert.Contains("dGPU", full);
        Assert.Contains("60", full);
        Assert.Contains("Turbo Boost", full);
        Assert.Contains("iGPU", full);

        string igpu60 = GpuController.BuildAutoPowerTooltip(
            hasDgpu: false,
            hasMultiHz: false,
            disableDgpu: true,
            lowerHz: true,
            limitTurbo: true,
            limitIgpu: true);
        Assert.DoesNotContain("• Отключает dGPU", igpu60);
        Assert.DoesNotContain("Disables NVIDIA dGPU", igpu60);
        Assert.DoesNotContain("60", igpu60);
        Assert.Contains("Turbo Boost", igpu60);
        Assert.Contains("iGPU", igpu60);

        string none = GpuController.BuildAutoPowerTooltip(
            hasDgpu: true,
            hasMultiHz: true,
            disableDgpu: false,
            lowerHz: false,
            limitTurbo: false,
            limitIgpu: false);
        Assert.DoesNotContain("Turbo Boost", none);
        Assert.DoesNotContain("60", none);

        string rich = GpuController.BuildAutoPowerTooltip(
            hasDgpu: false,
            hasMultiHz: true,
            disableDgpu: false,
            lowerHz: true,
            limitTurbo: false,
            limitIgpu: false,
            supportsDrr: true,
            preferDrr: true,
            hasAls: true,
            enableAls: true,
            dimBrightness: true,
            brightnessDropPercent: 30);
        Assert.Contains("DRR", rich);
        Assert.Contains("ALS", rich);
        Assert.Contains("30%", rich);
    }

    [Fact]
    public void BrightnessController_ComputeRelativeDimTarget_ClampsSafelyAndNeverRaises()
    {
        Assert.Equal(-1, BrightnessController.ComputeRelativeDimTarget(-1, 20, 10));
        Assert.Equal(60, BrightnessController.ComputeRelativeDimTarget(80, 20, 10));
        Assert.Equal(10, BrightnessController.ComputeRelativeDimTarget(25, 20, 10));
        Assert.Equal(10, BrightnessController.ComputeRelativeDimTarget(15, 30, 10));
        Assert.Equal(15, BrightnessController.ComputeRelativeDimTarget(30, 30, 15));
        // Уже ниже минимального порога — никогда не повышает яркость
        Assert.Equal(8, BrightnessController.ComputeRelativeDimTarget(8, 20, 10));
    }

    [Fact]
    public void MagicTrayContext_BuildAutoAcRestorePlan_RestoresBrightnessAlsAndDrr()
    {
        var plan = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: false,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 0,
            currentRefreshHz: 60,
            autoEnabledDrrOnBattery: true,
            previousAdaptiveBrightness: false,
            previousBrightness: 75,
            currentBrightness: 55);
        Assert.True(plan.ShouldDisableDrr);
        Assert.Equal(false, plan.TargetAdaptiveBrightness);
        Assert.Equal(75, plan.TargetBrightness);

        var sameBrightness = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: false,
            hasDiscreteGpu: false,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 0,
            currentRefreshHz: 60,
            previousBrightness: 55,
            currentBrightness: 55);
        Assert.Equal(-1, sameBrightness.TargetBrightness);
    }

    [Fact]
    public void TrayCommandPopup_ShouldShowPcManagerCompatCard_HidesWhenUninstalledAndAuto()
    {
        Assert.False(TrayCommandPopup.ShouldShowPcManagerCompatCard(
            competingDetected: false,
            officialManagerInstalled: false,
            PcManagerCompatMode.Auto));

        Assert.True(TrayCommandPopup.ShouldShowPcManagerCompatCard(
            competingDetected: true,
            officialManagerInstalled: false,
            PcManagerCompatMode.Auto));

        Assert.True(TrayCommandPopup.ShouldShowPcManagerCompatCard(
            competingDetected: false,
            officialManagerInstalled: true,
            PcManagerCompatMode.Auto));

        Assert.True(TrayCommandPopup.ShouldShowPcManagerCompatCard(
            competingDetected: false,
            officialManagerInstalled: false,
            PcManagerCompatMode.FullControl));
    }

    [Fact]
    public void GpuController_MapLegacyFnActionToCustomId_MapsAllLegacyCodesToValidActions()
    {
        Assert.Null(GpuController.MapLegacyFnActionToCustomId(0));
        var validIds = CustomHotkeyManager.Actions.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        for (int code = 1; code <= 11; code++)
        {
            string? id = GpuController.MapLegacyFnActionToCustomId(code);
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.Contains(id!, validIds);
        }
    }

    [Fact]
    public void CustomHotkeyManager_Actions_IncludesNewActionsAndHasUniqueIds()
    {
        var ids = CustomHotkeyManager.Actions.Select(a => a.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        string[] expected =
        [
            "win_always_on_top",
            "win_apps_features",
            "win_appwiz",
            "win_devmgmt",
            "win_downloads_folder",
            "win_empty_recycle_bin",
            "display_als_brightness_toggle",
            "display_drr_toggle",
            "auto_battery_saver_dialog"
        ];
        foreach (string id in expected)
            Assert.Contains(id, ids);
    }

    [Fact]
    public void PowerModeEventService_DescribeFirmwareAlert_IncludesPowerSwitchRejected0x2A5()
    {
        string? msg = PowerModeEventService.DescribeFirmwareAlert(0x2A5);
        Assert.False(string.IsNullOrWhiteSpace(msg));
    }

    [Fact]
    public void FanNoiseDiagnosticsService_BuildSpikeMonitorFinalBanner_FormatsCompletedAndCaughtStates()
    {
        string empty = FanNoiseDiagnosticsService.BuildSpikeMonitorFinalBanner([]);
        Assert.Contains("30", empty);
        Assert.DoesNotContain("осталось 0", empty, StringComparison.OrdinalIgnoreCase);

        string caught = FanNoiseDiagnosticsService.BuildSpikeMonitorFinalBanner(["подключена зарядка AC"]);
        Assert.Contains("подключена зарядка AC", caught);
        Assert.DoesNotContain("осталось 0", caught, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SmartBacklightService_ResolveStartupBrightnessLevel_RespectsLidAndSchedule()
    {
        Assert.Null(SmartBacklightService.ResolveStartupBrightnessLevel(null, isLidClosed: false, scheduleEnabled: false));
        Assert.Equal(KeyboardBacklightLevel.Low, SmartBacklightService.ResolveStartupBrightnessLevel(KeyboardBacklightLevel.Low, isLidClosed: false, scheduleEnabled: false));
        Assert.Equal(KeyboardBacklightLevel.High, SmartBacklightService.ResolveStartupBrightnessLevel(KeyboardBacklightLevel.High, isLidClosed: false, scheduleEnabled: false));
        Assert.Equal(KeyboardBacklightLevel.Off, SmartBacklightService.ResolveStartupBrightnessLevel(KeyboardBacklightLevel.Off, isLidClosed: false, scheduleEnabled: false));

        // При закрытой крышке или включённом расписании стартовый уровень не перебивает их.
        Assert.Null(SmartBacklightService.ResolveStartupBrightnessLevel(KeyboardBacklightLevel.High, isLidClosed: true, scheduleEnabled: false));
        Assert.Null(SmartBacklightService.ResolveStartupBrightnessLevel(KeyboardBacklightLevel.High, isLidClosed: false, scheduleEnabled: true));
    }

    [Fact]
    public void CustomHotkeyManager_FormatKeyName_FormatsOemAndSpecialKeysReadably()
    {
        Assert.Equal("CapsLock", CustomHotkeyManager.FormatKeyName(Keys.Capital));
        Assert.Equal("CapsLock", CustomHotkeyManager.FormatKeyName(Keys.CapsLock));

        string tilde = CustomHotkeyManager.FormatKeyName(Keys.Oemtilde);
        Assert.Contains("`", tilde);
        Assert.DoesNotContain("Oemtilde", tilde, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("5", CustomHotkeyManager.FormatKeyName(Keys.D5));
        Assert.Equal("Enter", CustomHotkeyManager.FormatKeyName(Keys.Return));
        Assert.Equal("-", CustomHotkeyManager.FormatKeyName(Keys.OemMinus));

        Assert.Equal("Ctrl + CapsLock", TextLayoutSwitchService.FormatHotkeyLabel(0x0002, (uint)Keys.Capital));
        Assert.StartsWith("Ctrl + `", TextLayoutSwitchService.FormatHotkeyLabel(0x0002, (uint)Keys.Oemtilde));
    }

    [Fact]
    public void TrayCommandPopup_IsStandaloneProcessWindow_RecognizesDriversAndHelpForms()
    {
        using var helpForm = new ExtendedTools.InfoAndHelpForm();
        using var driverForm = new DriverManagerForm();
        using var genericForm = new Form();

        Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(helpForm));
        Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(driverForm));
        Assert.False(TrayCommandPopup.IsStandaloneProcessWindow(genericForm));
        Assert.False(TrayCommandPopup.IsStandaloneProcessWindow(null));
    }

    [Fact]
    public void ToastPopup_ComputeProgressPercent_ClampsAndRoundsAccurately()
    {
        Assert.Equal(0, ToastPopup.ComputeProgressPercent(0, 100));
        Assert.Equal(0, ToastPopup.ComputeProgressPercent(-5, 100));
        Assert.Equal(0, ToastPopup.ComputeProgressPercent(5, 0));
        Assert.Equal(50, ToastPopup.ComputeProgressPercent(1, 2));
        Assert.Equal(33, ToastPopup.ComputeProgressPercent(1, 3));
        Assert.Equal(100, ToastPopup.ComputeProgressPercent(100, 100));
        Assert.Equal(100, ToastPopup.ComputeProgressPercent(150, 100));
    }

    [Fact]
    public void ExtendedTools_WindowsSystemBackup_UsesCanonicalControlPanelTarget()
    {
        Assert.Equal("control.exe", ExtendedTools.WindowsSystemBackupCommand);
        Assert.Equal("/name Microsoft.BackupAndRestore", ExtendedTools.WindowsSystemBackupArguments);
    }

    [Fact]
    public void ThemePalette_Apply_InfoButtonTagAppliesSoftAccentStyle()
    {
        using var infoBtn = new Button { Text = "Help & Contacts", Tag = "info" };
        using var plainBtn = new Button { Text = "Plain" };

        ThemePalette.Apply(infoBtn);
        ThemePalette.Apply(plainBtn);

        Assert.Equal(1, infoBtn.FlatAppearance.BorderSize);
        Assert.NotEqual(plainBtn.BackColor, infoBtn.BackColor);
        Assert.NotEqual(plainBtn.ForeColor, infoBtn.ForeColor);
    }

    [Fact]
    public void DiagnosticsService_BuildCompactToolTip_OmitsKeyboardBacklightAndFitsLimit()
    {
        string tooltip = DiagnosticsService.BuildCompactToolTip();

        Assert.False(string.IsNullOrWhiteSpace(tooltip));
        Assert.True(tooltip.Length <= 127);
        Assert.DoesNotContain("Подсветка:", tooltip, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Backlight:", tooltip, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("背光：", tooltip, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HardwareSettings_AutoBatteryRestoreSnapshot_RoundTripsAndHandlesEmptyOrMalformed()
    {
        Assert.Equal(string.Empty, HardwareSettings.SerializeAutoBatteryRestore(HardwareSettings.AutoBatteryRestoreSnapshot.Empty));
        Assert.Equal(HardwareSettings.AutoBatteryRestoreSnapshot.Empty, HardwareSettings.ParseAutoBatteryRestore(null));
        Assert.Equal(HardwareSettings.AutoBatteryRestoreSnapshot.Empty, HardwareSettings.ParseAutoBatteryRestore("garbage;hz=abc;unknown=1"));

        var full = new HardwareSettings.AutoBatteryRestoreSnapshot(
            DisabledDgpu: true,
            PreviousRefreshHz: 165,
            PreviousIgpuMode: GpuController.IntegratedGpuPowerMode.Balanced,
            EnabledDrr: true,
            PreviousAdaptiveBrightness: false,
            PreviousBrightness: 78);

        string raw = HardwareSettings.SerializeAutoBatteryRestore(full);
        var parsed = HardwareSettings.ParseAutoBatteryRestore(raw);

        Assert.Equal(full, parsed);
        Assert.True(parsed.HasAnyPending);

        var onlyHz = new HardwareSettings.AutoBatteryRestoreSnapshot(false, 120, null, false, null, -1);
        Assert.Equal(onlyHz, HardwareSettings.ParseAutoBatteryRestore(HardwareSettings.SerializeAutoBatteryRestore(onlyHz)));
    }

    [Fact]
    public void MagicTrayContext_ShouldProcessPowerLineEvaluation_AllowsPendingAcRestoreWithoutStateFlip()
    {
        Assert.True(MagicTrayContext.ShouldProcessPowerLineEvaluation(stateChanged: true, onAc: false, hasPendingRestore: false));
        Assert.True(MagicTrayContext.ShouldProcessPowerLineEvaluation(stateChanged: true, onAc: true, hasPendingRestore: false));
        Assert.False(MagicTrayContext.ShouldProcessPowerLineEvaluation(stateChanged: false, onAc: true, hasPendingRestore: false));
        Assert.False(MagicTrayContext.ShouldProcessPowerLineEvaluation(stateChanged: false, onAc: false, hasPendingRestore: true));
        Assert.True(MagicTrayContext.ShouldProcessPowerLineEvaluation(stateChanged: false, onAc: true, hasPendingRestore: true));
    }

    [Fact]
    public void SettingsBackupService_Diagnostics_StandardModeExcludesAdminBlockAndClassifiesHelpers()
    {
        string report = SettingsBackupService.BuildDiagnosticsReport(includeAdminData: false);

        Assert.Contains("DiagMode=Standard", report);
        Assert.Contains("StartupMatchesExe=", report);
        Assert.Contains("AutoPower:", report);
        Assert.Contains("WinScheme=", report);
        Assert.Contains("Keyboard:", report);
        Assert.Contains("Profiles:", report);
        Assert.Contains("CachedSensors:", report);
        Assert.Contains("RecentEvents:", report);
        Assert.DoesNotContain("[AdminDiagnostics]", report);
        Assert.DoesNotContain("SerialNumber", report, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Balanced", SettingsBackupService.ClassifyWindowsPowerScheme(Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e")));
        Assert.Equal("HighPerformance", SettingsBackupService.ClassifyWindowsPowerScheme(Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")));
        Assert.Equal("PowerSaver", SettingsBackupService.ClassifyWindowsPowerScheme(Guid.Parse("a1841308-3541-4fab-bc81-f71556f20b4a")));
        Assert.Equal("UltimatePerformance", SettingsBackupService.ClassifyWindowsPowerScheme(Guid.Parse("e9a42b02-d5df-448d-aa00-03f14749eb61")));
        Assert.Equal("Custom", SettingsBackupService.ClassifyWindowsPowerScheme(Guid.Parse("11111111-2222-3333-4444-555555555555")));
        Assert.Equal("Unknown", SettingsBackupService.ClassifyWindowsPowerScheme(null));

        Assert.True(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-07 [INFO] AutoPower: battery saver applied"));
        Assert.True(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-07 [INFO] ChangeDisplaySettingsEx(\\\\.\\DISPLAY1, 165Hz) failed"));
        Assert.True(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-08 [INFO] NVAPI SetPstates20(+90, +300 MHz): OK"));
        Assert.False(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-07 [ERROR] AutoPower: failed"));
        Assert.False(SettingsBackupService.IsRelevantDiagnosticEventLine("2026-12-07 [INFO] Unrelated message"));
    }

    [Fact]
    public void InternalDisplayController_DecideAction_RestoresExtendWhenBuiltInIsInactive()
    {
        // После перезапуска MagicTray или Win+P -> «Только второй экран»:
        // встроенная матрица есть, но выключена, активен 1 внешний монитор, _externalOnlyActive=false.
        // Обязательно возвращаем Extend, а не вешаем чёрную шторку на внешний монитор!
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.RestoreExtend,
            InternalDisplayController.DecideAction(hasAnyBuiltInPanel: true, builtInPanelActive: false, activeScreenCount: 1, cachedExternalOnly: false));

        // 2 активных экрана (матрица + внешний) -> отключаем встроенную матрицу.
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.SwitchToExternalOnly,
            InternalDisplayController.DecideAction(hasAnyBuiltInPanel: true, builtInPanelActive: true, activeScreenCount: 2, cachedExternalOnly: false));

        // Только встроенный экран (1 экран) -> безопасная шторка + 0% яркости.
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.BlackoutSingleDisplay,
            InternalDisplayController.DecideAction(hasAnyBuiltInPanel: true, builtInPanelActive: true, activeScreenCount: 1, cachedExternalOnly: false));

        // Настольный ПК без встроенной матрицы (1 монитор) -> не пытается делать ложный RestoreExtend.
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.BlackoutSingleDisplay,
            InternalDisplayController.DecideAction(hasAnyBuiltInPanel: false, builtInPanelActive: false, activeScreenCount: 1, cachedExternalOnly: false));
    }

    [Fact]
    public void DriverTransferService_CollectColorProfileSourcePaths_IncludesHonorFactoryAndUserProfiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MagicTray_IccCollect_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string honorIcc = Path.Combine(tempDir, "HonorP3.icc");
            string factoryIcc = Path.Combine(tempDir, "BOE_display_factory_calibration.icm");
            string userIcm = Path.Combine(tempDir, "notebookcheck.icm");
            string unrelated = Path.Combine(tempDir, "sRGB Color Space Profile.icm");

            File.WriteAllText(honorIcc, "a");
            File.WriteAllText(factoryIcc, "b");
            File.WriteAllText(userIcm, "c");
            File.WriteAllText(unrelated, "d");

            var collected = DriverTransferService.CollectColorProfileSourcePaths(
                tempDir,
                ["notebookcheck.icm", "HonorP3.icc", "missing_profile.icc"]);

            var names = collected.Select(Path.GetFileName).ToList();
            Assert.Contains("HonorP3.icc", names);
            Assert.Contains("BOE_display_factory_calibration.icm", names);
            Assert.Contains("notebookcheck.icm", names);
            Assert.DoesNotContain("sRGB Color Space Profile.icm", names);
            Assert.Equal(3, names.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FanNoiseDiagnostics_SpikeMonitorTracker_DeduplicatesByCategoryAndKeepsPeaks()
    {
        static FanNoiseDiagnosticsService.FanDiagnosticSnapshot MakeSnap(bool onAc, double cpu, double watts, bool dgpuSleep)
            => new(
                OnAc: onAc,
                BatteryPercent: 60,
                BatteryWatts: watts,
                TotalCpuPercent: cpu,
                TopCpuProcesses: [],
                ActivePowerSchemeGuid: null,
                ActivePowerSchemeName: "Balanced",
                IsHighPerfPowerScheme: false,
                TurboBoostMode: GpuController.CpuTurboMode.Efficient,
                HasDiscreteNvidiaGpu: true,
                DgpuEnabled: true,
                DgpuSleeping: dgpuSleep,
                ActiveDgpuProcesses: [],
                HasHonorWmi: true,
                BiosModeLabel: "Balanced",
                IsHighPowerBiosMode: false,
                ChargeTurboActive: false,
                Fan1Rpm: null,
                Fan2Rpm: null,
                CpuTempC: null,
                BoardTempC: null,
                AcpiTempC: null,
                CapturedAt: DateTime.Now);

        var baseline = MakeSnap(onAc: false, cpu: 4.0, watts: -10.0, dgpuSleep: true);
        var tracker = new FanNoiseDiagnosticsService.SpikeMonitorTracker(baseline);

        tracker.RecordSample(MakeSnap(onAc: true, cpu: 22.4, watts: 45.0, dgpuSleep: true));
        tracker.RecordSample(MakeSnap(onAc: true, cpu: 38.7, watts: 62.5, dgpuSleep: false));
        tracker.RecordSample(MakeSnap(onAc: true, cpu: 19.1, watts: 51.0, dgpuSleep: false));

        var summary = tracker.GetSummaryEvents();
        // Должно быть ровно 4 уникальных категории (AC, заряд, CPU, dGPU), без дублей.
        Assert.Equal(4, summary.Count);
        Assert.Contains(summary, s => s.Contains("38.7") || s.Contains("38,7"));
        Assert.Contains(summary, s => s.Contains("62.5") || s.Contains("62,5"));
    }

    [Fact]
    public void NativePopupMenu_DisposingDetachedSubMenu_PreservesRootOwnedBitmaps()
    {
        using var bmp = new System.Drawing.Bitmap(16, 16);
        IntPtr hbmp = bmp.GetHbitmap();
        using var root = new NativePopupMenu();
        root.AddItem("Update", null, iconBitmap: hbmp);
        Assert.Equal(1, root.OwnedBitmapCount);

        using (var detached = root.CreateDetachedSubMenu())
        {
            Assert.Equal(0, detached.ItemCount);
        }

        // После Dispose пустого detached-подменю корневой значок обязан остаться в списке!
        Assert.Equal(1, root.OwnedBitmapCount);
    }

    [Fact]
    public void AppLog_And_WebView2_AreIsolatedInTestsAndByElevation()
    {
        Assert.Equal(TestLogIsolation.TestLogPath, AppLog.FilePath);
        Assert.Equal("MagicTray.Tests.log", Path.GetFileName(AppLog.FilePath));

        string userDir = NativeWebView2Host.GetUserDataFolder(isAdmin: false);
        string adminDir = NativeWebView2Host.GetUserDataFolder(isAdmin: true);
        Assert.NotEqual(userDir, adminDir);
        Assert.EndsWith("WebView2Search", userDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("WebView2Search_Admin", adminDir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplicationUpdateService_ValidateDownloadedApplication_RejectsMissingSha256()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "MagicTray_NoHashTest_" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            var payload = new byte[1024 * 1024 + 64];
            payload[0] = (byte)'M';
            payload[1] = (byte)'Z';
            await File.WriteAllBytesAsync(tempFile, payload);

            var updateWithoutHash = new ApplicationUpdate(
                new Version(9, 9, 9),
                new Uri("https://github.com/Beskrov/MagicTray/releases/download/v9.9.9/MagicTray.exe"),
                new Uri("https://github.com/Beskrov/MagicTray/releases/tag/v9.9.9"),
                payload.Length,
                Sha256: null);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ApplicationUpdateService.ValidateDownloadedApplicationAsync(tempFile, updateWithoutHash, CancellationToken.None));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void SettingsBackupService_ExcludesPrivateMachineKeys_AndDetectsExecutableEntries()
    {
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("TrayIconAutoPromotedPath"));
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("LastBiosVersion"));
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("LastProfilesHardwareKey"));
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("PowerModeMask"));
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("FnLockSupported"));
        Assert.True(SettingsBackupService.IsExcludedRegistryValue("AnyFutureFeatureSupported"));
        Assert.False(SettingsBackupService.IsExcludedRegistryValue("CpuTurboMode"));

        var dto = new SettingsBackupService.SettingsBackupDto
        {
            RegistryValues = new Dictionary<string, SettingsBackupService.RegistryEntryDto>
            {
                ["FnKey_F10_Exe"] = new() { Kind = "String", Value = @"C:\Tools\script.exe" },
                ["CpuTurboMode"] = new() { Kind = "DWord", Value = "2" }
            },
            CustomHotkeysJson = """[{"Modifiers":2,"Key":65,"ActionId":"run_app","ExePath":"C:\\Windows\\notepad.exe"}]""",
            SystemProfilesJson = """[{"Slot":1,"Name":"Work","LaunchApps":["C:\\Apps\\calc.exe"]}]"""
        };

        var execs = SettingsBackupService.FindExecutableEntriesInBackup(dto);
        Assert.Equal(3, execs.Count);
        Assert.Contains(execs, e => e.Contains("script.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(execs, e => e.Contains("notepad.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(execs, e => e.Contains("calc.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GpuOverclockController_PendingOcResetOnWake_TracksLifecycleCleanly()
    {
        GpuOverclockController.ClearPendingOcResetOnWake();
        Assert.False(GpuOverclockController.PendingOcResetOnWake);

        GpuOverclockController.MarkPendingOcResetOnWake();
        Assert.True(GpuOverclockController.PendingOcResetOnWake);

        GpuOverclockController.UpdateCachedOffsets(0, 0);
        Assert.True(GpuOverclockController.PendingOcResetOnWake);

        GpuOverclockController.UpdateCachedOffsets(90, 200);
        Assert.False(GpuOverclockController.PendingOcResetOnWake);

        GpuOverclockController.UpdateCachedOffsets(0, 0);
    }

    [Fact]
    public void ApplicationUpdateService_BuildFlavorDetection_AndVersionComparison_WorkAccurately()
    {
        // Framework-dependent (Lite) runtime path -> Lite
        Assert.Equal(
            AppBuildFlavor.Lite,
            ApplicationUpdateService.ClassifyBuildFlavor(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.15\", 2_400_000));

        // Self-contained (Standalone) temp extract path + ~49 MB exe -> Standalone
        Assert.Equal(
            AppBuildFlavor.Standalone,
            ApplicationUpdateService.ClassifyBuildFlavor(@"C:\Users\u\AppData\Local\Temp\.net\MagicTray\abc\", 49_900_000));

        // Fallback size check when runtime path is null/custom
        Assert.Equal(AppBuildFlavor.Lite, ApplicationUpdateService.ClassifyBuildFlavor(null, 2_500_000));
        Assert.Equal(AppBuildFlavor.Standalone, ApplicationUpdateService.ClassifyBuildFlavor(null, 48_000_000));

        // 3-part version comparison treats 1.4.3 and 1.4.3.0 as equal (critical for same-version flavor switch!)
        Assert.Equal(0, ApplicationUpdateService.CompareThreePartVersion(new Version(1, 4, 3), new Version(1, 4, 3, 0)));
        Assert.True(ApplicationUpdateService.CompareThreePartVersion(new Version(1, 4, 4), new Version(1, 4, 3, 0)) > 0);
        Assert.True(ApplicationUpdateService.CompareThreePartVersion(new Version(1, 4, 2), new Version(1, 4, 3, 0)) < 0);

        // Selecting update matching current flavor
        var standalone = new ApplicationUpdate(
            new Version(1, 4, 4),
            new Uri("https://example.com/MagicTray.exe"),
            new Uri("https://example.com/r"),
            49_000_000,
            new string('a', 64),
            AppBuildFlavor.Standalone,
            ApplicationUpdateService.StandaloneAssetName);
        var lite = new ApplicationUpdate(
            new Version(1, 4, 4),
            new Uri("https://example.com/MagicTray-lite-net10.exe"),
            new Uri("https://example.com/r"),
            2_400_000,
            new string('b', 64),
            AppBuildFlavor.Lite,
            ApplicationUpdateService.LiteAssetName);

        Assert.Equal(lite, ApplicationUpdateService.SelectUpdateForCurrentFlavor(AppBuildFlavor.Lite, hasDotNet10Desktop: true, standalone, lite));
        Assert.Equal(standalone, ApplicationUpdateService.SelectUpdateForCurrentFlavor(AppBuildFlavor.Standalone, hasDotNet10Desktop: true, standalone, lite));
        Assert.Equal(standalone, ApplicationUpdateService.SelectUpdateForCurrentFlavor(AppBuildFlavor.Lite, hasDotNet10Desktop: false, standalone, lite));
        Assert.Null(ApplicationUpdateService.SelectUpdateForCurrentFlavor(AppBuildFlavor.Lite, hasDotNet10Desktop: true, standalone, liteRelease: null));

        // Filename recovery: if an old updater overwrote MagicTray-lite-net10.exe with Standalone (~48 MB), heal back to Lite.
        Assert.Equal(
            AppBuildFlavor.Lite,
            ApplicationUpdateService.ResolveEffectiveFlavorForUpdate(
                AppBuildFlavor.Standalone,
                hasDotNet10Desktop: true,
                @"C:\Apps\MagicTray-lite-net10.exe",
                explicitPreferredFlavor: null));

        // Intentional user switch to Standalone stays Standalone even if exe still uses legacy filename.
        Assert.Equal(
            AppBuildFlavor.Standalone,
            ApplicationUpdateService.ResolveEffectiveFlavorForUpdate(
                AppBuildFlavor.Standalone,
                hasDotNet10Desktop: true,
                @"C:\Apps\MagicTray-lite-net10.exe",
                explicitPreferredFlavor: "Standalone"));

        // Running Lite always resolves to Lite.
        Assert.Equal(
            AppBuildFlavor.Lite,
            ApplicationUpdateService.ResolveEffectiveFlavorForUpdate(
                AppBuildFlavor.Lite,
                hasDotNet10Desktop: true,
                @"C:\Apps\CustomName.exe",
                explicitPreferredFlavor: null));

        // Directory check for .NET 10 Desktop Runtime
        string tempRoot = Path.Combine(Path.GetTempPath(), "MagicTray_DotNetDetect_" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(ApplicationUpdateService.HasDotNet10DesktopInDirectory(tempRoot, out _));

            // Only .NET 8 installed -> false
            string net8 = Path.Combine(tempRoot, "shared", "Microsoft.WindowsDesktop.App", "8.0.25");
            Directory.CreateDirectory(net8);
            File.WriteAllText(Path.Combine(net8, "System.Windows.Forms.dll"), "");
            Assert.False(ApplicationUpdateService.HasDotNet10DesktopInDirectory(tempRoot, out _));

            // .NET 10 installed -> true with exact highest version
            string net10a = Path.Combine(tempRoot, "shared", "Microsoft.WindowsDesktop.App", "10.0.11");
            string net10b = Path.Combine(tempRoot, "shared", "Microsoft.WindowsDesktop.App", "10.0.15");
            Directory.CreateDirectory(net10a);
            Directory.CreateDirectory(net10b);
            File.WriteAllText(Path.Combine(net10a, "System.Windows.Forms.dll"), "");
            File.WriteAllText(Path.Combine(net10b, "System.Windows.Forms.dll"), "");

            Assert.True(ApplicationUpdateService.HasDotNet10DesktopInDirectory(tempRoot, out string? foundVer));
            Assert.Equal("10.0.15", foundVer);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void StandaloneHonorOsd_DetectionAndHardwareKeyYield_PreventDoubleToggle()
    {
        Assert.True(PcManagerCompatService.DetectBackgroundOsdFromProcessNames(["explorer", "OSD_Daemon"]));
        Assert.True(PcManagerCompatService.DetectBackgroundOsdFromProcessNames(["osdservice.exe"]));
        Assert.False(PcManagerCompatService.DetectBackgroundOsdFromProcessNames(["explorer", "MagicTray"]));

        // Аппаратные клавиши F7/F8/F9 и WinLock уступаются работающему HONOR OSD.
        Assert.True(PowerModeEventService.IsStandaloneOsdHandledEvent(0x287)); // Mic (F7)
        Assert.True(PowerModeEventService.IsStandaloneOsdHandledEvent(0x288)); // Camera (F8)
        Assert.True(PowerModeEventService.IsStandaloneOsdHandledEvent(0x289)); // Wi-Fi (F9)
        Assert.True(PowerModeEventService.IsStandaloneOsdHandledEvent(0x28C)); // WinLock On
        Assert.True(PowerModeEventService.IsStandaloneOsdHandledEvent(0x28D)); // WinLock Off

        // Fn+F10/F11/F12, Fn+P и Fn+Space остаются в MagicTray даже при работающем HONOR OSD.
        Assert.False(PowerModeEventService.IsStandaloneOsdHandledEvent(0x28A)); // F10
        Assert.False(PowerModeEventService.IsStandaloneOsdHandledEvent(0x28B)); // F11
        Assert.False(PowerModeEventService.IsStandaloneOsdHandledEvent(0x28E)); // F12
        Assert.False(PowerModeEventService.IsStandaloneOsdHandledEvent(0x2A0)); // Fn+P Smart
        Assert.False(PowerModeEventService.IsStandaloneOsdHandledEvent(0x2B1)); // Backlight
    }

    [Fact]
    public void ToastPopup_CompactLayoutAndSmartPlacement_AvoidCoveringOpenDeck()
    {
        // Скрывает лишнюю шапку "MagicTray" у быстрых уведомлений, но показывает осмысленный заголовок и прогресс.
        Assert.False(ToastPopup.ShouldShowTitle("MagicTray", isProgressMode: false));
        Assert.False(ToastPopup.ShouldShowTitle("", isProgressMode: false));
        Assert.True(ToastPopup.ShouldShowTitle("Микрофон выключен", isProgressMode: false));
        Assert.True(ToastPopup.ShouldShowTitle("MagicTray — Бэкап драйверов", isProgressMode: true));

        // Короткие сообщения скрываются быстро, длинные — чуть дольше.
        Assert.Equal(ToastPopup.DefaultQuickDurationMs, ToastPopup.ComputeQuickDurationMs("Экран: 165 Гц"));
        Assert.True(ToastPopup.ComputeQuickDurationMs(new string('a', 100)) > ToastPopup.DefaultQuickDurationMs);
        Assert.True(ToastPopup.ComputeQuickDurationMs(new string('a', 200)) >= 3000);

        var wa = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var toastSize = new System.Drawing.Size(240, 32);

        // Без открытого Пульта — правый нижний угол.
        var bottomRight = ToastPopup.ComputeCornerLocation(wa, toastSize, margin: 10, openDeckBounds: null);
        Assert.Equal(new System.Drawing.Point(1920 - 240 - 10, 1040 - 32 - 10), bottomRight);

        // Когда Пульт открыт в правом нижнем углу — тост ставится аккуратно НАД Пультом без пересечения.
        var deck = new System.Drawing.Rectangle(1400, 420, 510, 610);
        var aboveDeck = ToastPopup.ComputeCornerLocation(wa, toastSize, margin: 10, openDeckBounds: deck);
        var toastRectAbove = new System.Drawing.Rectangle(aboveDeck, toastSize);
        Assert.False(toastRectAbove.IntersectsWith(deck));
        Assert.True(toastRectAbove.Bottom <= deck.Top);

        // Когда Пульт занимает почти всю высоту — тост уходит СЛЕВА от Пульта без пересечения.
        var tallDeck = new System.Drawing.Rectangle(1400, 10, 510, 1020);
        var leftOfDeck = ToastPopup.ComputeCornerLocation(wa, toastSize, margin: 10, openDeckBounds: tallDeck);
        var toastRectLeft = new System.Drawing.Rectangle(leftOfDeck, toastSize);
        Assert.False(toastRectLeft.IntersectsWith(tallDeck));
        Assert.True(toastRectLeft.Right <= tallDeck.Left);
    }

    [Fact]
    public void SystemProfileService_CpuTurboRecommendedTuning_AndEffectiveSummary_AreConsistent()
    {
        // "Вкл. (стандартный)" снимает потолок МГц (0) и ставит EPP=0.
        var enabledRec = SystemProfileService.GetRecommendedCpuTuningForTurboMode(GpuController.CpuTurboMode.Enabled, hasDiscreteGpu: true);
        Assert.Equal((0, 0, 100), enabledRec);

        // "Игровой" ставит адаптивный потолок (с dGPU) или -200 МГц (с iGPU).
        var gamingDgpu = SystemProfileService.GetRecommendedCpuTuningForTurboMode(GpuController.CpuTurboMode.GamingCap, hasDiscreteGpu: true, baseClockMhzOverride: 3000);
        var gamingIgpu = SystemProfileService.GetRecommendedCpuTuningForTurboMode(GpuController.CpuTurboMode.GamingCap, hasDiscreteGpu: false, baseClockMhzOverride: 3000);
        Assert.Equal((3600, 25, 100), gamingDgpu);
        Assert.Equal((3400, 20, 100), gamingIgpu);

        var gamingHighBaseDgpu = SystemProfileService.GetRecommendedCpuTuningForTurboMode(GpuController.CpuTurboMode.GamingCap, hasDiscreteGpu: true, baseClockMhzOverride: 3800);
        var gamingHighBaseIgpu = SystemProfileService.GetRecommendedCpuTuningForTurboMode(GpuController.CpuTurboMode.GamingCap, hasDiscreteGpu: false, baseClockMhzOverride: 3800);
        Assert.Equal((4400, 25, 100), gamingHighBaseDgpu);
        Assert.Equal((4200, 20, 100), gamingHighBaseIgpu);

        // Итоговая строка честно отражает приоритет поля МГц > 0 даже при режиме Enabled.
        string uncappedSummary = SystemProfileService.DescribeEffectiveCpuProfile(GpuController.CpuTurboMode.Enabled, 0, 0, 100);
        Assert.Contains("Aggressive", uncappedSummary);
        Assert.Contains("EPP 0", uncappedSummary);

        string overrideSummary = SystemProfileService.DescribeEffectiveCpuProfile(GpuController.CpuTurboMode.Enabled, 4200, 10, 100);
        Assert.Contains("4200", overrideSummary);

        string gamingZeroSummary = SystemProfileService.DescribeEffectiveCpuProfile(GpuController.CpuTurboMode.GamingCap, 0, 25, 100);
        Assert.Contains(GpuController.CurrentGamingCapAcMhz.ToString(), gamingZeroSummary);
    }

    [Fact]
    public void SystemProfileService_ResolveTargetBiosMode_AndDefaults_FallbackToPerformanceWithoutHunter()
    {
        var igpuHonor = new HardwareProfile(
            ModelName: "MagicBook Pro 16",
            BoardName: "DRA-W56",
            CpuName: "Intel Core Ultra 5 125H",
            CpuVendor: CpuVendor.Intel,
            IgpuVendor: IntegratedGpuVendor.Intel,
            HasDiscreteNvidiaGpu: false,
            IsHonorDevice: true,
            HasHonorWmi: true,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: true,
            HasMagneticCamera: false,
            MinRefreshHz: 60,
            MaxRefreshHz: 165,
            Archetype: HonorArchetype.FlagshipIntelIgpu,
            DiscreteGpuName: "",
            SupportsHonorWinModesOverride: false,
            Vendor: LaptopVendor.Honor);

        var defaultsIgpu = SystemProfileService.CreateHardwareDefaults(igpuHonor);
        Assert.Equal(ProfilePowerMode.Performance, defaultsIgpu[2].PowerMode); // Игровой
        Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, defaultsIgpu[2].IgpuMode);
        Assert.Equal(ProfilePowerMode.Performance, defaultsIgpu[3].PowerMode); // Максимум (Работа)

        // Даже если импортирован конфиг с HUNTER-ноутбука, без dGPU он мягко понижается до Performance.
        Assert.Equal(HonorBiosPowerMode.Performance, SystemProfileService.ResolveTargetBiosMode(ProfilePowerMode.Hunter, igpuHonor));
        Assert.Equal(HonorBiosPowerMode.Performance, SystemProfileService.ResolveTargetBiosMode(ProfilePowerMode.UltimateHunter, igpuHonor));

        var hunterHonor = igpuHonor with
        {
            HasDiscreteNvidiaGpu = true,
            Archetype = HonorArchetype.FlagshipNvidiaDgpu,
            DiscreteGpuName = "NVIDIA GeForce RTX 4060 Laptop GPU"
        };
        var defaultsHunter = SystemProfileService.CreateHardwareDefaults(hunterHonor);
        Assert.Equal(ProfilePowerMode.Hunter, defaultsHunter[2].PowerMode);
        Assert.Equal(GpuController.IntegratedGpuPowerMode.Balanced, defaultsHunter[2].IgpuMode);
        Assert.Equal(HonorBiosPowerMode.Hunter, SystemProfileService.ResolveTargetBiosMode(ProfilePowerMode.Hunter, hunterHonor));
    }

    [Fact]
    public void GpuController_IntegratedGpuMemoryAndControlAppDetection_AreAccurate()
    {
        // Форматирование пула памяти: 128 МБ фикс + 17.9 ГБ динамически
        var info = new GpuController.IgpuMemoryInfo(
            DedicatedBytes: 128UL * 1024UL * 1024UL,
            SharedBytes: 18366UL * 1024UL * 1024UL,
            IsFromD3dkmt: true);
        string summary = GpuController.FormatIntegratedGpuMemorySummary(info);
        Assert.Contains("128", summary);
        Assert.Contains("17.9", summary);

        // Запасной режим без D3DKMT (только 50% ОЗУ = 16 ГБ)
        var fallback = new GpuController.IgpuMemoryInfo(0, 16UL * 1024UL * 1024UL * 1024UL, false);
        string fallbackSummary = GpuController.FormatIntegratedGpuMemorySummary(fallback);
        Assert.Contains("16", fallbackSummary);

        // Поиск Intel Graphics Software / Store / AMD Adrenalin и возврат null при отсутствии
        var intelIgs = GpuController.DetectIntegratedGpuControlApp(
            IntegratedGpuVendor.Intel,
            path => path.EndsWith("IntelGraphicsSoftware.exe", StringComparison.OrdinalIgnoreCase),
            _ => null);
        Assert.NotNull(intelIgs);
        Assert.Equal("Intel Graphics Software", intelIgs.Value.DisplayName);

        var intelStore = GpuController.DetectIntegratedGpuControlApp(
            IntegratedGpuVendor.Intel,
            _ => false,
            prefix => prefix.StartsWith("AppUp.IntelGraphicsExperience_", StringComparison.OrdinalIgnoreCase)
                ? "AppUp.IntelGraphicsExperience_8j3eq9eme6ctt"
                : null);
        Assert.NotNull(intelStore);
        Assert.True(intelStore.Value.IsStoreApp);
        Assert.Contains("AppUp.IntelGraphicsExperience_8j3eq9eme6ctt!App", intelStore.Value.LaunchArguments);

        var amdAdrenalin = GpuController.DetectIntegratedGpuControlApp(
            IntegratedGpuVendor.Amd,
            path => path.EndsWith("RadeonSoftware.exe", StringComparison.OrdinalIgnoreCase),
            _ => null);
        Assert.NotNull(amdAdrenalin);
        Assert.Equal("AMD Adrenalin", amdAdrenalin.Value.DisplayName);

        var noneInstalled = GpuController.DetectIntegratedGpuControlApp(
            IntegratedGpuVendor.Amd,
            _ => false,
            _ => null);
        Assert.Null(noneInstalled);

        // Живой вызов на текущей машине не падает и возвращает ненулевой пул памяти.
        var live = GpuController.GetIntegratedGpuMemoryInfo();
        Assert.True(live.SharedBytes > 0);
    }

    [Fact]
    public void CameraMuteController_ResolveCameraOffState_AndIrFilter_AreAccurate()
    {
        // Если есть реальное PnP-состояние камеры — оно имеет приоритет над реестром.
        Assert.True(CameraMuteController.ResolveCameraOffState(pnpDisabled: true, hasHonorMft: true, honorCameraStatus: 1, windowsPrivacyDenied: false));
        Assert.False(CameraMuteController.ResolveCameraOffState(pnpDisabled: false, hasHonorMft: true, honorCameraStatus: 0, windowsPrivacyDenied: true));

        // Запасной путь без PnP-камеры: реестр HONOR MFT или приватность Windows.
        Assert.False(CameraMuteController.ResolveCameraOffState(pnpDisabled: null, hasHonorMft: true, honorCameraStatus: 1, windowsPrivacyDenied: false));
        Assert.True(CameraMuteController.ResolveCameraOffState(pnpDisabled: null, hasHonorMft: true, honorCameraStatus: 0, windowsPrivacyDenied: false));
        Assert.True(CameraMuteController.ResolveCameraOffState(pnpDisabled: null, hasHonorMft: false, honorCameraStatus: 1, windowsPrivacyDenied: true));

        // Фильтр ИК-камеры Windows Hello
        Assert.True(CameraMuteController.IsIrBiometricCameraName("Integrated IR Camera"));
        Assert.True(CameraMuteController.IsIrBiometricCameraName("Windows Hello Infrared"));
        Assert.False(CameraMuteController.IsIrBiometricCameraName("Honor Camera"));
        Assert.False(CameraMuteController.IsIrBiometricCameraName("Integrated Webcam"));

        // По умолчанию жёсткое PnP-отключение выключено на всех конфигурациях (включается только вручную).
        Assert.False(CameraMuteController.ResolveDefaultHardPnpDisable(hasSonixMft: true, hasMultipinMft: false, hasWindowsStudioEffects: false, hasCameraPnpDevice: true));
        Assert.False(CameraMuteController.ResolveDefaultHardPnpDisable(hasSonixMft: true, hasMultipinMft: false, hasWindowsStudioEffects: true, hasCameraPnpDevice: true));
        Assert.False(CameraMuteController.ResolveDefaultHardPnpDisable(hasSonixMft: false, hasMultipinMft: true, hasWindowsStudioEffects: false, hasCameraPnpDevice: true));
        Assert.False(CameraMuteController.ResolveDefaultHardPnpDisable(hasSonixMft: false, hasMultipinMft: true, hasWindowsStudioEffects: true, hasCameraPnpDevice: false));
    }

    [Fact]
    public void Program_ShouldTakeOverSingleInstance_AndTokenElevationCheck_Work()
    {
        Assert.True(Program.ShouldTakeOverSingleInstance(currentIsAdmin: true, otherNonAdminRunning: true));
        Assert.False(Program.ShouldTakeOverSingleInstance(currentIsAdmin: true, otherNonAdminRunning: false));
        Assert.False(Program.ShouldTakeOverSingleInstance(currentIsAdmin: false, otherNonAdminRunning: true));
        Assert.False(Program.ShouldTakeOverSingleInstance(currentIsAdmin: false, otherNonAdminRunning: false));

        Assert.True(NativeMethods.TryIsProcessElevated(Environment.ProcessId, out bool currentElevated));
        Assert.Equal(ExtendedTools.IsAdmin(), currentElevated);
        Assert.False(NativeMethods.TryIsProcessElevated(0, out _));
    }

    [Fact]
    public void KeyboardBacklightController_BacklightTimeout_ResolveHardwareTimeoutSeconds_DisablesEcTimeoutWhenMouseWakeEnabled()
    {
        foreach (ushort sec in new ushort[] { 0, 15, 30, 60, 300 })
        {
            Assert.Equal(sec, KeyboardBacklightController.ResolveHardwareTimeoutSeconds(sec, mouseWakeEnabled: false));
            Assert.Equal((ushort)0, KeyboardBacklightController.ResolveHardwareTimeoutSeconds(sec, mouseWakeEnabled: true));
        }
    }

    [Fact]
    public void HardwareSettings_BacklightTimeout_ResolveBacklightTimeoutSeconds_MigratesLegacyIdleAndFallsBackToDefault()
    {
        Assert.Equal((ushort)0, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: 0, legacySmartIdle: 60));
        Assert.Equal((ushort)300, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: 300, legacySmartIdle: 0));
        Assert.Equal((ushort)0, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: null, legacySmartIdle: 0));
        Assert.Equal((ushort)300, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: null, legacySmartIdle: 300));
        Assert.Equal((ushort)60, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: null, legacySmartIdle: null));
        Assert.Equal((ushort)60, HardwareSettings.ResolveBacklightTimeoutSeconds(hardwareTimeout: -5, legacySmartIdle: 999999));

        Assert.True(PrivilegedHardware.TryParseBacklightState("High,0", out var parsedLvl, out var parsedSec));
        Assert.Equal(KeyboardBacklightLevel.High, parsedLvl);
        Assert.Equal((ushort)0, parsedSec);
        Assert.False(PrivilegedHardware.TryParseBacklightState("Invalid", out _, out _));
    }

    [Fact]
    public void ProcessEfficiency_AndThemePalette_UiResponsivenessHelpersWork()
    {
        // Отказ от EcoQoS на UI-потоке и сброс кэша темы должны выполняться без исключений.
        _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
        ThemePalette.InvalidateThemeCache();
        var mode = ThemePalette.Mode;
        var current = ThemePalette.Current;
        Assert.True(Enum.IsDefined(typeof(AppThemeMode), mode));
        Assert.NotEqual(Color.Empty, current.Background);
        Assert.NotEqual(Color.Empty, current.Foreground);
    }

    [Fact]
    public void SmartBacklightService_AlsManualOffPauseReset_FollowsBrightLightAndLidOpen()
    {
        // При темноте (< offAbove) ручная пауза остаётся, пока свет не поднимется выше offAbove.
        Assert.True(SmartBacklightService.ResolveManualOffPausedAfterAlsReading(true, lux: 0f, turnOffAboveLux: 45f));
        Assert.True(SmartBacklightService.ResolveManualOffPausedAfterAlsReading(true, lux: 45f, turnOffAboveLux: 45f));
        Assert.False(SmartBacklightService.ResolveManualOffPausedAfterAlsReading(true, lux: 46f, turnOffAboveLux: 45f));
        Assert.False(SmartBacklightService.ResolveManualOffPausedAfterAlsReading(false, lux: 10f, turnOffAboveLux: 45f));

        // При открытии крышки ноутбука с активным ALS ручная пауза сбрасывается.
        Assert.True(SmartBacklightService.ShouldClearManualOffOnLidOpen(alsEnabled: true, manualOffPaused: true));
        Assert.False(SmartBacklightService.ShouldClearManualOffOnLidOpen(alsEnabled: false, manualOffPaused: true));
        Assert.False(SmartBacklightService.ShouldClearManualOffOnLidOpen(alsEnabled: true, manualOffPaused: false));
    }

    [Fact]
    public void CameraMuteController_DescribeCameraDiagnosticStatus_DetectsSmbiosModelMismatch()
    {
        Assert.True(CameraMuteController.IsMultipinModelAllowlisted("DRA-XX"));
        Assert.True(CameraMuteController.IsMultipinModelAllowlisted("mra-xxx-pcb"));
        Assert.False(CameraMuteController.IsMultipinModelAllowlisted("940XHA"));
        Assert.False(CameraMuteController.IsMultipinModelAllowlisted(null));

        string mismatch = CameraMuteController.DescribeCameraDiagnosticStatus(
            hasSonixMft: false, hasMultipinMft: true, studioEffectsActive: true, hardPnpEnabled: false, systemProductName: "940XHA");
        Assert.Contains("MultipinModelOk=False (940XHA", mismatch);
        Assert.Contains("StudioEffects=True", mismatch);

        string ok = CameraMuteController.DescribeCameraDiagnosticStatus(
            hasSonixMft: false, hasMultipinMft: true, studioEffectsActive: false, hardPnpEnabled: false, systemProductName: "DRA-XX");
        Assert.Contains("MultipinModelOk=True (DRA-XX)", ok);
    }

    [Fact]
    public void SafeModeService_ResolveShouldOfferSafeMode_RespectsCrashAndArgRules()
    {
        Assert.False(SafeModeService.ResolveShouldOfferSafeMode(lastCrashDetected: true, previousSessionInProgress: true, anyExperimentalEnabled: true, forceSafeModeArg: true));
        Assert.True(SafeModeService.ResolveShouldOfferSafeMode(lastCrashDetected: true, previousSessionInProgress: false, anyExperimentalEnabled: false, forceSafeModeArg: false));
        Assert.True(SafeModeService.ResolveShouldOfferSafeMode(lastCrashDetected: false, previousSessionInProgress: true, anyExperimentalEnabled: true, forceSafeModeArg: false));
        Assert.False(SafeModeService.ResolveShouldOfferSafeMode(lastCrashDetected: false, previousSessionInProgress: true, anyExperimentalEnabled: false, forceSafeModeArg: false));
        Assert.False(SafeModeService.ResolveShouldOfferSafeMode(lastCrashDetected: false, previousSessionInProgress: false, anyExperimentalEnabled: true, forceSafeModeArg: false));
    }

    [Fact]
    public void DeckLayoutSettings_ParseAndSerializeHiddenSet_RoundTripsCleanly()
    {
        var parsed = DeckLayoutSettings.ParseHiddenSet(" deck_dgpu ; deck_profiles ; ");
        Assert.Contains("deck_dgpu", parsed);
        Assert.Contains("deck_profiles", parsed);
        Assert.Equal("deck_dgpu;deck_profiles", DeckLayoutSettings.SerializeHiddenSet(parsed));
        Assert.Null(DeckLayoutSettings.SerializeHiddenSet([]));
    }

    [Fact]
    public void DeckLayoutSettings_PinnedActions_PreservesOrderFiltersSpecialActionsAndRoundTrips()
    {
        var list = DeckLayoutSettings.ParseActionList(" camera_mute_toggle ; win_devmgmt ; CAMERA_MUTE_TOGGLE ; ");
        Assert.Equal(2, list.Count);
        Assert.Equal("camera_mute_toggle", list[0]);
        Assert.Equal("win_devmgmt", list[1]);
        Assert.Equal("camera_mute_toggle;win_devmgmt", DeckLayoutSettings.SerializeActionList(list));
        Assert.Null(DeckLayoutSettings.SerializeActionList([]));

        var available = DeckLayoutSettings.GetAvailableDeckActions();
        var ids = available.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("camera_mute_toggle", ids);
        Assert.Contains("experimental_dialog", ids);
        Assert.Contains("win_devmgmt", ids);
        Assert.DoesNotContain("open_dashboard", ids);
        Assert.DoesNotContain("open_url", ids);
        Assert.DoesNotContain("run_exe", ids);
    }

    [Fact]
    public void CameraMuteController_ResolveRecommendedMultipinModel_MatchesExactAndFamilyPrefixes()
    {
        string[] models = ["FMI-XX", "BRI-XX", "FRI-GXXXA", "BRN-FXXC", "BRN-GXXXA", "DRA-XX", "MRA-XXX-PCB"];
        Assert.Equal("DRA-XX", CameraMuteController.ResolveRecommendedMultipinModel("DRA-XX", models));
        Assert.Equal("DRA-XX", CameraMuteController.ResolveRecommendedMultipinModel("DRA-72", models));
        Assert.Equal("MRA-XXX-PCB", CameraMuteController.ResolveRecommendedMultipinModel("MRA-721", models));
        Assert.Equal("BRN-FXXC", CameraMuteController.ResolveRecommendedMultipinModel("BRN-F56", models));
        Assert.Equal("BRN-GXXXA", CameraMuteController.ResolveRecommendedMultipinModel("BRN-G56", models));
        Assert.Null(CameraMuteController.ResolveRecommendedMultipinModel("940XHA", models));
    }

    [Fact]
    public void SmartBacklightService_ResolveEffectiveRequestedLevel_ForcesOffWhenLidClosed()
    {
        Assert.Equal(KeyboardBacklightLevel.Off, SmartBacklightService.ResolveEffectiveRequestedLevel(KeyboardBacklightLevel.Low, isLidClosed: true));
        Assert.Equal(KeyboardBacklightLevel.Off, SmartBacklightService.ResolveEffectiveRequestedLevel(KeyboardBacklightLevel.High, isLidClosed: true));
        Assert.Equal(KeyboardBacklightLevel.Low, SmartBacklightService.ResolveEffectiveRequestedLevel(KeyboardBacklightLevel.Low, isLidClosed: false));
        Assert.Equal(KeyboardBacklightLevel.High, SmartBacklightService.ResolveEffectiveRequestedLevel(KeyboardBacklightLevel.High, isLidClosed: false));
    }

    [Fact]
    public void CameraMuteController_AutoDetectsHonorHuaweiAndGenericPrivacyModes()
    {
        var huaweiPaths = CameraMuteController.ResolveActiveAsVidSettingsPaths(
            LaptopVendor.Huawei, hasHonorAsVidKey: false, hasHuaweiAsVidKey: true, hasMftDll: true);
        Assert.Equal([@"SOFTWARE\Huawei\ASvidDMFT\Settings"], huaweiPaths);
        Assert.Equal(
            CameraMuteController.CameraMuteMode.HuaweiAsVidMft,
            CameraMuteController.ResolveCameraMuteMode(false, true, LaptopVendor.Huawei, false, true, true));

        // Huawei with only shared MFT DLL (registry key not created yet) -> picks Huawei Settings path.
        var huaweiDllOnly = CameraMuteController.ResolveActiveAsVidSettingsPaths(
            LaptopVendor.Huawei, hasHonorAsVidKey: false, hasHuaweiAsVidKey: false, hasMftDll: true);
        Assert.Equal([@"SOFTWARE\Huawei\ASvidDMFT\Settings"], huaweiDllOnly);

        // Honor laptop -> picks HONOR Settings path.
        var honorPaths = CameraMuteController.ResolveActiveAsVidSettingsPaths(
            LaptopVendor.Honor, hasHonorAsVidKey: true, hasHuaweiAsVidKey: false, hasMftDll: true);
        Assert.Equal([@"SOFTWARE\HONOR\ASvidDMFT\Settings"], honorPaths);
        Assert.Equal(
            CameraMuteController.CameraMuteMode.HonorAsVidMft,
            CameraMuteController.ResolveCameraMuteMode(false, true, LaptopVendor.Honor, true, false, true));

        // Any other laptop (Generic) without HONOR/HUAWEI MFT -> falls back cleanly to WindowsPrivacy (or HardPnp if opted in).
        var genericPaths = CameraMuteController.ResolveActiveAsVidSettingsPaths(
            LaptopVendor.Generic, hasHonorAsVidKey: false, hasHuaweiAsVidKey: false, hasMftDll: false);
        Assert.Empty(genericPaths);
        Assert.Equal(
            CameraMuteController.CameraMuteMode.WindowsPrivacy,
            CameraMuteController.ResolveCameraMuteMode(false, true, LaptopVendor.Generic, false, false, false));
        Assert.Equal(
            CameraMuteController.CameraMuteMode.HardPnp,
            CameraMuteController.ResolveCameraMuteMode(true, true, LaptopVendor.Generic, false, false, false));
    }

    [Fact]
    public void FanCoolingController_SafetyFloor_EnforcesMinimumSpeedsUnderHighTemperature()
    {
        Assert.Equal(0, FanCoolingController.GetMinimumSafeSpeedPercent(50));
        Assert.Equal(30, FanCoolingController.GetMinimumSafeSpeedPercent(65));
        Assert.Equal(50, FanCoolingController.GetMinimumSafeSpeedPercent(75));
        Assert.Equal(75, FanCoolingController.GetMinimumSafeSpeedPercent(85));
        Assert.Equal(100, FanCoolingController.GetMinimumSafeSpeedPercent(90));

        // Попытка выставить нули на высоких температурах должна жёстко корректироваться предохранителем.
        FanCoolingController.FanCurvePoint[] unsafeCurve =
        [
            new(50, 0), new(65, 0), new(75, 10), new(85, 20), new(92, 30)
        ];
        var safe = FanCoolingController.EnforceSafetyFloor(unsafeCurve);
        Assert.True(FanCoolingController.IsValidMonotonicCurve(safe));
        Assert.True(safe[1].SpeedPercent >= 30);
        Assert.True(safe[2].SpeedPercent >= 50);
        Assert.True(safe[3].SpeedPercent >= 75);
        Assert.Equal(100, safe[4].SpeedPercent);

        string raw = FanCoolingController.SerializeCurve(safe);
        var reparsed = FanCoolingController.ParseCurve(raw);
        Assert.Equal(safe.Length, reparsed.Length);
        Assert.Equal(100, reparsed[^1].SpeedPercent);
    }

    [Fact]
    public void ExperimentalController_MouseFilter_AndWakeTimeParser_WorkAccurately()
    {
        Assert.True(ExperimentalController.IsExternalPhysicalMouseDeviceName(@"\\?\HID#VID_046D&PID_C548#7&1234&0&0000#{378de44c-56ef-11d1-bc8c-00a0c91405dd}"));
        Assert.True(ExperimentalController.IsExternalPhysicalMouseDeviceName(@"\\?\HID#BTHLEDevice#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d#8&1"));
        Assert.False(ExperimentalController.IsExternalPhysicalMouseDeviceName(@"\\?\HID#GXTP7863&Col02#5&1234&0&0001#{378de44c-56ef-11d1-bc8c-00a0c91405dd}"));
        Assert.False(ExperimentalController.IsExternalPhysicalMouseDeviceName(@"\\?\HID#ELAN0678&Col01#4&123#{378de44c}"));
        Assert.False(ExperimentalController.IsExternalPhysicalMouseDeviceName(@"\\?\ROOT#RDP_MOU#0000#{378de44c}"));
        Assert.False(ExperimentalController.IsExternalPhysicalMouseDeviceName(null));

        Assert.True(ExperimentalController.TryParseWakeTime("08:55", out int h, out int m));
        Assert.Equal((8, 55), (h, m));
        Assert.False(ExperimentalController.TryParseWakeTime("25:00", out _, out _));
        Assert.False(ExperimentalController.TryParseWakeTime("bad", out _, out _));

        float scale = ClipboardHistoryService.ResolveMonitorDpiScaleAtPoint(Cursor.Position, 96f);
        Assert.InRange(scale, 1.0f, 4.0f);

        var targetWa = ToastPopup.ResolveTargetWorkingArea(null, Cursor.Position);
        Assert.True(targetWa.Width > 0 && targetWa.Height > 0);
    }

    [Fact]
    public void PcManagerCompatService_ParseUninstallCommand_AndIsOsdDisplayName_WorkCleanly()
    {
        var unquoted = PcManagerCompatService.ParseUninstallCommand(@"C:\Program Files\HONOR\OSD\uninst.exe");
        Assert.NotNull(unquoted);
        Assert.Equal(@"C:\Program Files\HONOR\OSD\uninst.exe", unquoted!.Value.FileName);
        Assert.Equal(string.Empty, unquoted.Value.Arguments);

        var quotedWithArgs = PcManagerCompatService.ParseUninstallCommand("\"C:\\Program Files\\HONOR\\PCManager\\uninst.exe\" /S");
        Assert.NotNull(quotedWithArgs);
        Assert.Equal(@"C:\Program Files\HONOR\PCManager\uninst.exe", quotedWithArgs!.Value.FileName);
        Assert.Equal("/S", quotedWithArgs.Value.Arguments);

        var msi = PcManagerCompatService.ParseUninstallCommand("MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}");
        Assert.NotNull(msi);
        Assert.Equal("MsiExec.exe", msi!.Value.FileName);
        Assert.Equal("/X{12345678-1234-1234-1234-1234567890AB}", msi.Value.Arguments);

        Assert.Null(PcManagerCompatService.ParseUninstallCommand("   "));

        Assert.True(PcManagerCompatService.IsOsdDisplayName("OSD", "Honor Device Co., Ltd."));
        Assert.True(PcManagerCompatService.IsOsdDisplayName("HONOR OSD", null));
        Assert.True(PcManagerCompatService.IsOsdDisplayName("Huawei OSD", null));
        Assert.False(PcManagerCompatService.IsOsdDisplayName("OSD", "Unknown Vendor", hasOsdFolderOrService: false));
    }

    [Fact]
    public void PcManagerCompatService_HasInstalledOsdBinaries_IgnoresLeftoverTimestampedFiles()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "MagicTray_OsdTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(PcManagerCompatService.HasInstalledOsdBinaries(tempRoot));
            Directory.CreateDirectory(tempRoot);
            Assert.False(PcManagerCompatService.HasInstalledOsdBinaries(tempRoot));

            File.WriteAllText(Path.Combine(tempRoot, "uninst.exe20261209193856"), "leftover");
            File.WriteAllText(Path.Combine(tempRoot, "Utils.dll20261209193856"), "leftover");
            Assert.False(PcManagerCompatService.HasInstalledOsdBinaries(tempRoot));

            File.WriteAllText(Path.Combine(tempRoot, "OSD_Daemon.exe"), "active");
            Assert.True(PcManagerCompatService.HasInstalledOsdBinaries(tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DeckLayoutSettings_ExperimentalActions_MarkedWithCautionAndPinAllowed()
    {
        var available = DeckLayoutSettings.GetAvailableDeckActions(DeckLayoutSettings.DeckSupportSnapshot.AllSupported);
        var byId = available.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        string[] expectedExperimentalIds =
        [
            "exp_kvm_toggle",
            "exp_touchpad_auto_toggle",
            "exp_touchscreen_toggle",
            "exp_fan_full_speed_toggle",
            "exp_fan_curve_balanced",
            "exp_fan_curve_gaming",
            "exp_camera_bios_spoof_toggle",
            "exp_legacy_backlight_toggle",
            "fan_dust_clean",
            "office_license_fix"
        ];

        foreach (string id in expectedExperimentalIds)
        {
            Assert.True(DeckLayoutSettings.IsExperimentalAction(id), $"Expected {id} to be marked experimental");
            Assert.True(byId.TryGetValue(id, out var act), $"Expected {id} in GetAvailableDeckActions()");
            Assert.Contains("⚠", act.Label);
        }

        // Brightness step actions remain marked experimental in Hotkeys, but are excluded from the Control Deck list.
        Assert.True(DeckLayoutSettings.IsExperimentalAction("exp_bios_brightness_down"));
        Assert.True(DeckLayoutSettings.IsExperimentalAction("exp_bios_brightness_up"));
        Assert.False(byId.ContainsKey("exp_bios_brightness_down"));
        Assert.False(byId.ContainsKey("exp_bios_brightness_up"));

        Assert.False(DeckLayoutSettings.IsExperimentalAction("camera_mute_toggle"));
        Assert.False(DeckLayoutSettings.IsExperimentalAction("win_devmgmt"));
        Assert.Equal(108, CustomHotkeyManager.BuildLocalizedActions().Length);

        var bareSupport = new DeckLayoutSettings.DeckSupportSnapshot(
            HasHonorWmi: false,
            HasDiscreteNvidiaGpu: false,
            SupportsHunterMode: false,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: false,
            DustCleanSupported: false,
            CustomFanCurveSupported: false,
            ChargeTurboSupported: false,
            LidPowerOnSupported: false,
            HasAlsSensor: false,
            HasDisplayAdaptiveBrightness: false,
            HasDynamicRefreshRate: false,
            HasMultipleRefreshRates: false,
            HasTouchscreen: false,
            HasMultipinCameraMft: false,
            HasCompatTarget: false);
        var bareIds = DeckLayoutSettings.GetAvailableDeckActions(bareSupport).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("dgpu_toggle", bareIds);
        Assert.DoesNotContain("exp_touchscreen_toggle", bareIds);
        Assert.DoesNotContain("fan_dust_clean", bareIds);
        Assert.DoesNotContain("exp_camera_bios_spoof_toggle", bareIds);
        Assert.Contains("camera_mute_toggle", bareIds);
    }

    [Fact]
    public void TrayMenuVisibility_AllNewAppSectionsDefaultHidden_AndHuaweiOsdRecognized()
    {
        var defaults = TrayMenuVisibility.ParseLayout(null);
        string[] hiddenByDefaultNewIds =
        [
            "unified_backup",
            "shadow_boost",
            "blackout_curtain",
            "display_als_brightness",
            "display_drr",
            "mic_mute",
            "camera_mute",
            "power_actions",
            "win_quick_tools",
            "text_layout",
            "deck_constructor",
            "pc_manager_compat",
            "experimental",
            "kvm_station",
            "touchpad_auto",
            "touchscreen_toggle",
            "fan_full_speed",
            "charge_turbo",
            "remote_work",
            "builtin_display",
            "fn_keys",
            "custom_hotkeys",
            "audio_output_cycle",
            "audio_input_cycle",
            "cleaning_mode",
            "win_screen_record",
            "wifi_toggle",
            "theme_toggle",
            "bios_brightness"
        ];
        foreach (string id in hiddenByDefaultNewIds)
        {
            Assert.True(defaults.TryGetValue(id, out var place), $"Missing TrayMenuVisibility section: {id}");
            Assert.Equal(TrayMenuPlacement.Hidden, place);
        }

        Assert.Equal(TrayMenuPlacement.Extra, defaults["apps_uninstall"]);
        Assert.Equal(TrayMenuPlacement.Hidden, defaults["live_mini_monitor"]);
        Assert.DoesNotContain("reboot_bios", defaults.Keys);
        Assert.Contains("wifi_toggle", defaults.Keys);
        Assert.Contains("theme_toggle", defaults.Keys);
        Assert.Contains("bios_brightness", defaults.Keys);

        Assert.True(PcManagerCompatService.DetectBackgroundOsdFromProcessNames(["HwOSD.exe"]));
        Assert.True(PcManagerCompatService.DetectBackgroundOsdFromProcessNames(["OSDMainService"]));
        Assert.Equal(68, TrayMenuVisibility.Sections.Length);
    }

    [Fact]
    public void SmartBacklightService_AlsFiveLuxThreshold_AndTargetBrightnessResolution_WorkCleanly()
    {
        var (on5, off5) = SmartBacklightService.GetAlsHysteresisThresholds(5);
        Assert.Equal(5f, on5);
        Assert.Equal(12f, off5);
        Assert.True(SmartBacklightService.EvaluateAmbientLight(5.0f, currentlyOn: false, on5, off5));
        Assert.True(SmartBacklightService.EvaluateAmbientLight(0.0f, currentlyOn: false, on5, off5));
        Assert.True(SmartBacklightService.EvaluateAmbientLight(9.4f, currentlyOn: true, on5, off5));
        Assert.False(SmartBacklightService.EvaluateAmbientLight(9.4f, currentlyOn: true, on5, off5, forceStrictThreshold: true));
        Assert.False(SmartBacklightService.EvaluateAmbientLight(9.4f, currentlyOn: false, on5, off5));
        Assert.False(SmartBacklightService.EvaluateAmbientLight(13.0f, currentlyOn: true, on5, off5));

        // When Auto ALS is active, chosen SmartBacklightAlsLevel (Weak/Strong) wins over Startup/LastActive fallback.
        Assert.Equal(
            KeyboardBacklightLevel.High,
            SmartBacklightService.ResolveAlsTargetLevel(
                alsEnabled: true,
                alsLevel: KeyboardBacklightLevel.High,
                startupLevel: KeyboardBacklightLevel.Low,
                lastActiveLevel: KeyboardBacklightLevel.Low,
                currentLevel: KeyboardBacklightLevel.Off));

        Assert.Equal(
            KeyboardBacklightLevel.Low,
            SmartBacklightService.ResolveAlsTargetLevel(
                alsEnabled: true,
                alsLevel: KeyboardBacklightLevel.Low,
                startupLevel: KeyboardBacklightLevel.High,
                lastActiveLevel: KeyboardBacklightLevel.High,
                currentLevel: KeyboardBacklightLevel.Off));
    }

    [Fact]
    public void GpuOverclockController_ExtendedCaps_ScaleReasonablyBySeriesAndRespectHardLimits()
    {
        Assert.Equal(150, GpuOverclockController.GetEffectiveMaxCoreMhz("NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: false));
        Assert.Equal(300, GpuOverclockController.GetEffectiveMaxMemMhz("NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: false));
        Assert.Equal(255, GpuOverclockController.GetEffectiveMaxCoreMhz("NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: true));
        Assert.Equal(800, GpuOverclockController.GetEffectiveMaxMemMhz("NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: true));

        Assert.Equal(210, GpuOverclockController.GetEffectiveMaxCoreMhz("NVIDIA GeForce RTX 5070 Laptop GPU", extendedOverride: false));
        Assert.Equal(500, GpuOverclockController.GetEffectiveMaxMemMhz("NVIDIA GeForce RTX 5070 Laptop GPU", extendedOverride: false));
        Assert.Equal(300, GpuOverclockController.GetEffectiveMaxCoreMhz("NVIDIA GeForce RTX 5070 Laptop GPU", extendedOverride: true));
        Assert.Equal(1000, GpuOverclockController.GetEffectiveMaxMemMhz("NVIDIA GeForce RTX 5070 Laptop GPU", extendedOverride: true));

        Assert.Equal(210, GpuOverclockController.GetEffectiveMaxCoreMhz("NVIDIA GeForce RTX 3050 Laptop GPU", extendedOverride: true));
        Assert.Equal(600, GpuOverclockController.GetEffectiveMaxMemMhz("NVIDIA GeForce RTX 3050 Laptop GPU", extendedOverride: true));

        Assert.True(GpuOverclockController.IsSafeOffsetRequest(210, 500));
        Assert.True(GpuOverclockController.IsSafeOffsetRequest(255, 800));
        Assert.True(GpuOverclockController.IsSafeOffsetRequest(300, 1000));
        Assert.False(GpuOverclockController.IsSafeOffsetRequest(301, 0));
        Assert.False(GpuOverclockController.IsSafeOffsetRequest(0, 1001));
    }

    [Fact]
    public void ExperimentalFnTriggers_MatchesWmiAndHidExcludesStandardHotkeysAndChainsActions()
    {
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:group:fn_p", 0x2A0));
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:group:fn_p", 0x2A8));
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:group:fn_space", 0x2B2));
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:group:fn_win", 0x28C));
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:group:touchpad", 0x2A3));
        Assert.True(ExperimentalFnTriggers.MatchesWmiCode("wmi:0x02C5", 0x2C5));
        Assert.False(ExperimentalFnTriggers.MatchesWmiCode("wmi:0x02C5", 0x2C0));

        // F10/F11/F12 belong in the main Hotkeys tab, not Experimental Fn+ presets
        Assert.True(ExperimentalFnTriggers.IsStandardHotkeyTabWmiCode(0x28A));
        Assert.True(ExperimentalFnTriggers.IsStandardHotkeyTabWmiCode(0x28B));
        Assert.True(ExperimentalFnTriggers.IsStandardHotkeyTabWmiCode(0x28E));
        Assert.DoesNotContain(ExperimentalFnTriggers.KnownPresets, p =>
            p.Key.Contains("028A", StringComparison.OrdinalIgnoreCase)
            || p.Key.Contains("028B", StringComparison.OrdinalIgnoreCase)
            || p.Key.Contains("028E", StringComparison.OrdinalIgnoreCase));

        Assert.True(ExperimentalFnTriggers.IsSupportedHookVirtualKey(0xAE));  // VK_VOLUME_DOWN
        Assert.True(ExperimentalFnTriggers.IsSupportedHookVirtualKey(0xFF));  // Vendor Fn HID key
        Assert.False(ExperimentalFnTriggers.IsSupportedHookVirtualKey('A'));  // Never hook normal typing

        var rules = new List<ExperimentalFnTriggers.FnTriggerRule>
        {
            new()
            {
                TriggerKey = "wmi:group:fn_p",
                DisplayName = "Fn+P",
                Enabled = true,
                Actions =
                [
                    new() { ActionId = "refresh_rate_cycle" },
                    new() { ActionId = "color_cycle" },
                    new() { ActionId = "run_exe", ExePath = @"C:\Games\game.exe" }
                ]
            }
        };
        var roundTrip = ExperimentalFnTriggers.DeserializeRules(ExperimentalFnTriggers.SerializeRules(rules));
        Assert.Single(roundTrip);
        Assert.Equal(3, roundTrip[0].Actions.Count);

        var executed = new List<string>();
        ExperimentalFnTriggers.ExecuteStepsForTest("wmi:group:fn_p", roundTrip[0].Actions, (id, exe) =>
        {
            executed.Add(exe is null ? id : $"{id}:{exe}");
            // Re-entrant call for same trigger key must be ignored
            ExperimentalFnTriggers.ExecuteStepsForTest("wmi:group:fn_p", roundTrip[0].Actions, (id2, _) => executed.Add("REENTRANT:" + id2));
        });
        Assert.Equal(["refresh_rate_cycle", "color_cycle", @"run_exe:C:\Games\game.exe"], executed);
    }

    [Fact]
    public void AppProfileService_GpuOc_EvaluatesActiveDgpuAndClampsPerSeries()
    {
        Assert.False(AppProfileService.ShouldApplyGpuOc(hasDiscreteGpu: false, dgpuEnabled: true, gpuCoreMhz: 100, gpuMemMhz: 300));
        Assert.False(AppProfileService.ShouldApplyGpuOc(hasDiscreteGpu: true, dgpuEnabled: false, gpuCoreMhz: 100, gpuMemMhz: 300));
        Assert.False(AppProfileService.ShouldApplyGpuOc(hasDiscreteGpu: true, dgpuEnabled: true, gpuCoreMhz: null, gpuMemMhz: null));
        Assert.True(AppProfileService.ShouldApplyGpuOc(hasDiscreteGpu: true, dgpuEnabled: true, gpuCoreMhz: 90, gpuMemMhz: null));
        Assert.True(AppProfileService.ShouldApplyGpuOc(hasDiscreteGpu: true, dgpuEnabled: true, gpuCoreMhz: 0, gpuMemMhz: 0));

        // RTX 4060 Laptop standard caps: +150 / +300; extended caps: +255 / +800 (RTX 50: +300 / +1000)
        Assert.Equal((150, 300), AppProfileService.ClampProfileGpuOcTarget(999, 5000, "NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: false));
        Assert.Equal((255, 800), AppProfileService.ClampProfileGpuOcTarget(999, 5000, "NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: true));
        Assert.Equal((300, 1000), AppProfileService.ClampProfileGpuOcTarget(999, 5000, "NVIDIA GeForce RTX 5060 Laptop GPU", extendedOverride: true));
        // Negative values clamp cleanly to 0 for now
        Assert.Equal((0, 0), AppProfileService.ClampProfileGpuOcTarget(-120, -200, "NVIDIA GeForce RTX 4060 Laptop GPU", extendedOverride: false));

        var profile = new AppProfileService.AppProfile
        {
            ExeName = "Cyberpunk2077.exe",
            TurboMode = GpuController.CpuTurboMode.Enabled,
            EnableHunterOnAc = true,
            GpuCoreMhz = 90,
            GpuMemMhz = 400
        };
        string json = System.Text.Json.JsonSerializer.Serialize(profile);
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppProfileService.AppProfile>(json);
        Assert.NotNull(restored);
        Assert.Equal("Cyberpunk2077.exe", restored!.ExeName);
        Assert.Equal(90, restored.GpuCoreMhz);
        Assert.Equal(400, restored.GpuMemMhz);
        Assert.True(restored.EnableHunterOnAc);
    }

    [Fact]
    public void CustomHotkeyManager_SortedSearchableActions_SortsAlphabeticallyAndFiltersTokens()
    {
        Assert.True(CustomHotkeyManager.MatchesActionFilter("NVIDIA dGPU Overclock: Cycling", ""));
        Assert.True(CustomHotkeyManager.MatchesActionFilter("NVIDIA dGPU Overclock: Cycling", "nvidia cycling"));
        Assert.False(CustomHotkeyManager.MatchesActionFilter("NVIDIA dGPU Overclock: Cycling", "nvidia audio"));
        Assert.False(CustomHotkeyManager.MatchesActionFilter(null, "gpu"));

        var allWithNone = CustomHotkeyManager.GetSortedActionChoices(includeNone: true);
        Assert.NotEmpty(allWithNone);
        Assert.Null(allWithNone[0].Id);

        int runExeIdx = -1;
        int openUrlIdx = -1;
        for (int i = 0; i < allWithNone.Count; i++)
        {
            if (allWithNone[i].Id == "run_exe") runExeIdx = i;
            if (allWithNone[i].Id == "open_url") openUrlIdx = i;
        }
        int firstPinned = Math.Min(openUrlIdx, runExeIdx);
        Assert.True(openUrlIdx > 0 && runExeIdx > 0 && firstPinned > 1);
        Assert.Equal(allWithNone.Count - 2, firstPinned);

        // Regular items (between index 1 and firstPinned - 1) must be sorted alphabetically
        for (int i = 2; i < firstPinned; i++)
        {
            Assert.True(
                string.Compare(allWithNone[i - 1].Label, allWithNone[i].Label, StringComparison.CurrentCultureIgnoreCase) <= 0,
                $"Action order mismatch at {i}: '{allWithNone[i - 1].Label}' before '{allWithNone[i].Label}'");
        }

        // Token filtering keeps matching actions and preserves special pinned items when matched
        var gpuFiltered = CustomHotkeyManager.GetSortedActionChoices(includeNone: true, filter: "GPU");
        Assert.NotEmpty(gpuFiltered);
        Assert.All(gpuFiltered, item => Assert.Contains("gpu", item.Label, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(gpuFiltered, item => item.Id is null);
    }

    [Fact]
    public void HardwareSettings_DefaultOnEcoQoSAndHideUnsupported_FollowsSafeSemantics()
    {
        // UiEcoQoSOptOut, WmiWorkerEcoQoSOptOut, ExperimentalHideUnsupported default true (null/absent or 1 in registry);
        // only explicit 0 disables them.
        Assert.True(HardwareSettings.ResolveDefaultTrueFlag(null));
        Assert.True(HardwareSettings.ResolveDefaultTrueFlag(1));
        Assert.False(HardwareSettings.ResolveDefaultTrueFlag(0));
    }
}
